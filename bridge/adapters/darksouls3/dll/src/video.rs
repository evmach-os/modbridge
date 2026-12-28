//! O modo de tela e a resolução que o jogo lê ao abrir. Com "Cheia, sem bordas", ele abre em janela, na resolução do monitor ou na que o
//! DLSS vai ampliar até ela. O que a pessoa tinha escolhido fica guardado, e volta quando ela desliga a opção.
//!
//! Só mexemos no arquivo da nossa pasta de saves, nunca no do jogo sem o mod.

use std::fs;
use std::io;
use std::path::Path;

use mb_d3d11::{full, service};
use mb_loader::filelog::FileLog;

const FILE: &str = "GraphicsConfig.xml";
/// Na pasta de dados: as escolhas de antes, no mesmo formato.
const BEFORE: &str = "tela-de-antes.xml";
const NVIDIA: &str = "nvngx_dlss.dll";

/// Os tamanhos que o jogo oferece, da tabela dele.
const SIZES: [[u32; 2]; 12] = [
    [800, 450],
    [1024, 576],
    [1152, 648],
    [1280, 720],
    [1440, 810],
    [1600, 900],
    [1680, 945],
    [1920, 1080],
    [2048, 1152],
    [2560, 1440],
    [3200, 1800],
    [3840, 2160],
];

const MODE: &str = "ScreenMode";
const WIDTH: &str = "Resolution-WindowScreenWidth";
const HEIGHT: &str = "Resolution-WindowScreenHeight";
const TAGS: [&str; 3] = [MODE, WIDTH, HEIGHT];

/// O arquivo que o jogo cria na primeira vez.
const FIRST: &str = "<?xml version=\"1.0\" encoding=\"UTF-16\" ?>\r
<config><ScreenMode>FULLSCREEN</ScreenMode>\r
<Resolution-WindowScreenWidth>1920</Resolution-WindowScreenWidth>\r
<Resolution-WindowScreenHeight>1080</Resolution-WindowScreenHeight>\r
<Resolution-FullScreenWidth>1920</Resolution-FullScreenWidth>\r
<Resolution-FullScreenHeight>1080</Resolution-FullScreenHeight>\r
<Auto-detectBestRenderingSettings>ON</Auto-detectBestRenderingSettings>\r
<QualitySetting>HIGH</QualitySetting>\r
<TextureQuality>HIGH</TextureQuality>\r
<Antialiasing>ON</Antialiasing>\r
<SSAO>HIGH</SSAO>\r
<DepthOfField>HIGH</DepthOfField>\r
<MotionBlur>HIGH</MotionBlur>\r
<ShadowQuality>HIGH</ShadowQuality>\r
<LightingQuality>HIGH</LightingQuality>\r
<EffectsQuality>HIGH</EffectsQuality>\r
<ReflectionQuality>HIGH</ReflectionQuality>\r
<WaterSurfaceQuality>HIGH</WaterSurfaceQuality>\r
<ShadeQuality>HIGH</ShadeQuality>\r
</config>\r
";

/// Chame antes de o jogo ler o arquivo. `saves`: a nossa pasta; `dir`: a de dados deste jogo; `folders`: onde está o DLSS.
pub fn prepare(saves: &Path, dir: &Path, folders: &[std::path::PathBuf], log: &FileLog) {
    let choice = service::chosen(dir);
    let mut size = None;
    if choice.fill {
        full::claim();
        // Sem o arquivo da NVIDIA ninguém ampliaria: o jogo desenha no tamanho do monitor.
        let ready = folders.iter().any(|f| f.join(NVIDIA).is_file());
        let mode = service::upscale(&choice).filter(|_| ready);
        size = full::main_screen().and_then(|s| full::image_for(s, mode, &SIZES));
        if size.is_none() {
            log.line("não sei a resolução do monitor: a do jogo fica como está");
            return;
        }
    }
    match put(&saves.join(FILE), &dir.join(BEFORE), size) {
        Ok(Some(what)) => log.line(format!("vídeo do jogo: {what}")),
        Ok(None) => {}
        Err(e) => log.line(format!("a resolução do jogo fica como está: {e}")),
    }
}

/// `size` = em janela, neste tamanho; `None` = como a pessoa tinha deixado. Devolve o que mudou.
fn put(file: &Path, before: &Path, size: Option<[u32; 2]>) -> io::Result<Option<String>> {
    let old = read(before)?;
    let now = read(file)?;
    let Some([width, height]) = size else {
        let (Some(old), Some(now)) = (old, now) else {
            return Ok(None);
        };
        let mut new = now;
        for tag in TAGS {
            new = with(&new, tag, value(&old, tag)?)?;
        }
        write(file, &new)?;
        fs::remove_file(before)?;
        return Ok(Some("como era antes".into()));
    };
    let now = now.unwrap_or_else(|| FIRST.into());
    let mut new = with(&now, MODE, "WINDOW")?;
    new = with(&new, WIDTH, &width.to_string())?;
    new = with(&new, HEIGHT, &height.to_string())?;
    if old.is_none() {
        write(before, &now)?;
    }
    if new != now || !file.exists() {
        write(file, &new)?;
    }
    Ok(Some(format!("{width}x{height}, em janela")))
}

fn strange(what: &str) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidData, what.to_owned())
}

/// Onde está o valor de `tag`.
fn spot(text: &str, tag: &str) -> io::Result<std::ops::Range<usize>> {
    let open = format!("<{tag}>");
    let from = text.find(&open).map(|i| i + open.len());
    let from = from.ok_or_else(|| strange(&format!("não achei {tag} em {FILE}")))?;
    let len = (text[from..].find("</")).ok_or_else(|| strange("arquivo de vídeo cortado"))?;
    Ok(from..from + len)
}

fn value<'a>(text: &'a str, tag: &str) -> io::Result<&'a str> {
    Ok(&text[spot(text, tag)?])
}

fn with(text: &str, tag: &str, value: &str) -> io::Result<String> {
    let mut new = text.to_owned();
    new.replace_range(spot(text, tag)?, value);
    Ok(new)
}

/// `None` = não existe. O jogo grava em UTF-16, sem a marca do começo; ela é mantida se houver.
fn read(file: &Path) -> io::Result<Option<String>> {
    let bytes = match fs::read(file) {
        Err(e) if e.kind() == io::ErrorKind::NotFound => return Ok(None),
        bytes => bytes?,
    };
    let (units, rest) = bytes.as_chunks::<2>();
    let units: Vec<u16> = units.iter().map(|u| u16::from_le_bytes(*u)).collect();
    let text = String::from_utf16(&units).ok().filter(|_| rest.is_empty());
    text.map(Some)
        .ok_or_else(|| strange("arquivo de vídeo ilegível"))
}

fn write(file: &Path, text: &str) -> io::Result<()> {
    let bytes: Vec<u8> = text.encode_utf16().flat_map(u16::to_le_bytes).collect();
    let half = file.with_extension("modbridge");
    fs::write(&half, bytes)?;
    fs::rename(half, file)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_choice_of_the_player_comes_back() {
        let dir = std::env::temp_dir().join(format!("mb-ds3-video-{}", std::process::id()));
        fs::create_dir_all(&dir).unwrap();
        let (file, before) = (dir.join(FILE), dir.join(BEFORE));
        let theirs = with(FIRST, "ShadowQuality", "LOW").unwrap();
        write(&file, &theirs).unwrap();
        // Desligado desde sempre: nada muda.
        assert_eq!(put(&file, &before, None).unwrap(), None);
        put(&file, &before, Some([2560, 1440])).unwrap();
        let now = read(&file).unwrap().unwrap();
        let all = TAGS.map(|t| value(&now, t).unwrap());
        assert_eq!(all, ["WINDOW", "2560", "1440"]);
        assert_eq!(value(&now, "ShadowQuality").unwrap(), "LOW");
        // Outro modo do DLSS: o guardado continua sendo o da pessoa. O que ela mudou depois, fora da tela, fica.
        put(&file, &before, Some([1680, 945])).unwrap();
        let now = read(&file).unwrap().unwrap();
        write(&file, &with(&now, "SSAO", "OFF").unwrap()).unwrap();
        put(&file, &before, None).unwrap();
        let back = read(&file).unwrap().unwrap();
        assert_eq!(back, with(&theirs, "SSAO", "OFF").unwrap());
        assert!(!before.exists());
        // Na primeira vez ainda não há arquivo; um que não conhecemos fica como está.
        fs::remove_file(&file).unwrap();
        put(&file, &before, Some([1280, 720])).unwrap();
        assert_eq!(
            value(&read(&file).unwrap().unwrap(), WIDTH).unwrap(),
            "1280"
        );
        write(&file, "<config></config>").unwrap();
        assert!(put(&file, &before, Some([1280, 720])).is_err());
        assert_eq!(read(&file).unwrap().unwrap(), "<config></config>");
        fs::remove_dir_all(dir).unwrap();
    }
}
