//! O DLSS, os quadros gerados, a baixa latência e a janela sem bordas num jogo em DirectX 11, conforme a parte `[monitor]` do `vr.toml`. O arquivo pode mudar com
//! o jogo aberto.

use std::path::{Path, PathBuf};
use std::time::{Duration, Instant, SystemTime};

use mb_dlss::Mode as Dlss;
use mb_latency::Mode;
use mb_latency::service::{self as latency, Place};
use mb_menu::keys::Listener;
use mb_menu::settings::{self, Setting};
use mb_vr_d3d12::Log;
use mb_vr_d3d12::config::{self, MonitorConfig, MonitorFrames, VrConfig};
use mb_vr_d3d12::flat::Show;

use crate::feed::{self, Options};
use crate::full::{self, Full};
use crate::headset::{self, Headset, Turn};

const LOOK_AGAIN: Duration = Duration::from_secs(1);
const CALM: Duration = Duration::from_millis(250);
/// O jogo já devia ter mostrado alguma coisa.
const LATE: Duration = Duration::from_secs(45);

/// O que impede a nossa imagem de aparecer, dito uma vez a cada mudança.
struct Watch {
    began: Instant,
    exclusive: bool,
    blind: bool,
}

impl Watch {
    fn new() -> Self {
        Self {
            began: Instant::now(),
            exclusive: false,
            blind: false,
        }
    }

    fn news(&mut self, frames: u64, exclusive: bool) -> Option<&'static str> {
        if frames == 0 && !self.blind && self.began.elapsed() > LATE {
            self.blind = true;
            return Some(
                "não vejo a imagem do jogo: os avisos, o DLSS e os quadros gerados não aparecem. Outro programa que desenha por cima do jogo pode ser a causa",
            );
        }
        if frames > 0 && self.blind {
            self.blind = false;
            return Some("a imagem do jogo apareceu");
        }
        if exclusive == self.exclusive {
            return None;
        }
        self.exclusive = exclusive;
        Some(if exclusive {
            "o jogo está na tela cheia exclusiva: o DLSS e os quadros gerados ficam parados até ele voltar à janela"
        } else {
            "o jogo saiu da tela cheia exclusiva"
        })
    }
}

/// O arquivo e a última versão lida dele.
struct Wish {
    path: PathBuf,
    changed: Option<SystemTime>,
    looked: Option<Instant>,
}

impl Wish {
    /// As escolhas, se o arquivo mudou. Sem arquivo, tudo fica como o jogo faz.
    fn news(&mut self, log: &Log) -> Option<VrConfig> {
        let first = self.looked.is_none();
        if self.looked.is_some_and(|at| at.elapsed() < LOOK_AGAIN) {
            return None;
        }
        self.looked = Some(Instant::now());
        let changed = std::fs::metadata(&self.path)
            .and_then(|m| m.modified())
            .ok();
        if !first && changed == self.changed {
            return None;
        }
        self.changed = changed;
        let Ok(text) = std::fs::read_to_string(&self.path) else {
            return Some(VrConfig::default());
        };
        match VrConfig::parse(&text) {
            Ok((config, warnings)) => {
                warnings.iter().for_each(|w| log.line(w));
                Some(config)
            }
            Err(e) => {
                log.line(format!("vr.toml: {e}"));
                None
            }
        }
    }
}

fn all_chosen(dir: &Path) -> VrConfig {
    std::fs::read_to_string(dir.join("vr.toml"))
        .ok()
        .and_then(|text| VrConfig::parse(&text).ok())
        .map_or_else(VrConfig::default, |(config, _)| config)
}

/// As escolhas de agora, para quem precisa delas antes de o jogo abrir a janela.
pub fn chosen(dir: &Path) -> MonitorConfig {
    all_chosen(dir).monitor
}

/// O DLSS do mod. O jogo em DirectX 11 raramente tem o dele, mas a escolha é a mesma.
pub fn upscale(c: &MonitorConfig) -> Option<Dlss> {
    mode(c.dlss.filter(|_| c.own_dlss))
}

/// O mesmo, com o headset: lá a escolha é outra.
pub fn upscale_in_vr(c: &VrConfig) -> Option<Dlss> {
    mode(c.dlss.filter(|_| c.own_dlss))
}

fn mode(chosen: Option<config::Dlss>) -> Option<Dlss> {
    Some(match chosen? {
        config::Dlss::Dlaa => Dlss::Dlaa,
        config::Dlss::Quality => Dlss::Quality,
        config::Dlss::Balanced => Dlss::Balanced,
        config::Dlss::Performance => Dlss::Performance,
        config::Dlss::Ultra => Dlss::Ultra,
    })
}

const NVIDIA: &str = "nvngx_dlss.dll";
/// Na pasta de dados: com que arquivo da NVIDIA o DLSS não abriu, e por quê.
const REFUSED: &str = "dlss-recusado.txt";

/// O tamanho do arquivo da NVIDIA que seria usado. Um arquivo novo merece outra tentativa.
fn library(folders: &[PathBuf]) -> Option<u64> {
    let size = |f: &PathBuf| std::fs::metadata(f.join(NVIDIA)).ok().map(|m| m.len());
    folders.iter().find_map(size)
}

/// Guarda que o DLSS não abriu aqui. Sem o arquivo, não há o que guardar: a falta dele se vê.
fn remember(dir: &Path, folders: &[PathBuf], why: &str) {
    if let Some(size) = library(folders) {
        let _ = std::fs::write(dir.join(REFUSED), format!("{size}\n{why}\n"));
    }
}

/// O DLSS com que se pode contar antes de o jogo abrir: o escolhido, se há o arquivo da NVIDIA e se ele não foi recusado da outra vez.
/// É o que decide a resolução em que o jogo desenha: sem ninguém para ampliar, é a do monitor.
pub fn expected(dir: &Path, folders: &[PathBuf]) -> Option<Dlss> {
    usable(dir, folders, upscale(&chosen(dir)))
}

/// O mesmo que [`expected`], para o jogo que abre com o VR ligado.
pub fn expected_in_vr(dir: &Path, folders: &[PathBuf]) -> Option<Dlss> {
    usable(dir, folders, upscale_in_vr(&all_chosen(dir)))
}

fn usable(dir: &Path, folders: &[PathBuf], mode: Option<Dlss>) -> Option<Dlss> {
    let size = library(folders)?;
    let refused = std::fs::read_to_string(dir.join(REFUSED)).ok();
    let same = refused.is_some_and(|t| t.lines().next() == Some(&*size.to_string()));
    mode.filter(|_| !same)
}

/// Com quadros gerados a placa trabalha mais, e uma fila cheia atrasa os dois: sem escolha da pessoa, a espera liga junto.
fn waits(c: &MonitorConfig) -> Option<Mode> {
    let ours = c.latency.ours();
    ours.or((c.frames != MonitorFrames::Game).then_some(Mode::On))
}

/// O menu do F8, com as escolhas de imagem que todo jogo em DirectX 11 tem. `mods` e `room`: o que só este tem.
fn menu(path: &Path, mods: Vec<Setting>, room: bool, log: &Log) {
    let image = settings::Image {
        dlss: true,
        latency: true,
        panel: true,
        ..Default::default()
    };
    let catalog = mb_menu::Catalog {
        room,
        mods,
        monitor: settings::monitor(image),
        ..Default::default()
    };
    // O arquivo é relido aqui mesmo, e a imagem é olhada a cada quadro: não há a quem avisar.
    mb_menu::pace::counts();
    mb_menu::setup(path.to_path_buf(), catalog, |_| {});
    match Listener::start(Vec::new()) {
        Ok(listener) => listener.forever(),
        Err(e) => log.line(format!("sem o menu do F8: {e}")),
    }
}

/// O mesmo que [`start`], com VR. Em `vr` o jogo diz as opções dele ([`mb_vr_d3d12::Options`]); as imagens, daqui, entram sozinhas, e o menu
/// do F8 passa a ser o do VR, que também tem as escolhas do monitor. Soltar o que volta desliga o VR.
pub fn start_with_vr(
    dir: &Path,
    options: Options,
    mut vr: mb_vr_d3d12::Options,
    log: Log,
) -> Result<mb_vr_d3d12::Vr, String> {
    let game = feed::start(options)?;
    full::start()?;
    mb_menu::pace::counts();
    vr.feed = Some(std::sync::Arc::new(Headset));
    follow(dir, game, log)?;
    mb_vr_d3d12::start(vr).map_err(|e| e.to_string())
}

/// Liga. `dir`: a pasta do `vr.toml`. `mods`: as escolhas que só este jogo tem ([`settings::of_manifest`]). `room`: ele tem co-op. Não
/// chame da thread de desenho do jogo.
pub fn start(
    dir: &Path,
    options: Options,
    mods: Vec<Setting>,
    room: bool,
    log: Log,
) -> Result<(), String> {
    let game = feed::start(options)?;
    full::start()?;
    menu(&dir.join("vr.toml"), mods, room, &log);
    follow(dir, game, log)
}

/// A thread do monitor.
fn follow(dir: &Path, game: feed::Game, log: Log) -> Result<(), String> {
    let mut wish = Wish {
        path: dir.join("vr.toml"),
        changed: None,
        looked: None,
    };
    let data = dir.to_path_buf();
    let run = move || {
        let mut worked = false;
        let mut now = MonitorConfig::default();
        let mut all = VrConfig::default();
        // O DLSS e a nitidez em uso: os do monitor ou os do headset.
        let mut picture = None;
        let mut show = Show::default();
        let mut window = Full::default();
        let mut watch = Watch::new();
        loop {
            if let Some(new) = wish.news(&log) {
                all = new;
            }
            let turn = headset::turn();
            let in_vr = turn == Turn::Headset;
            let (mode, sharp) = if in_vr {
                (upscale_in_vr(&all), all.sharpness)
            } else {
                let usual = mb_dlss::crisp::USUAL;
                (
                    upscale(&all.monitor),
                    all.monitor.sharpness.unwrap_or(usual),
                )
            };
            if picture != Some((mode, sharp)) {
                picture = Some((mode, sharp));
                feed::upscale(mode);
                mb_dlss::service::sharpen(sharp);
                if in_vr {
                    log.line(format!("DLSS do mod no headset: {mode:?}"));
                }
            }
            if let Some(new) = Some(all.monitor).filter(|n| *n != now) {
                log.line(format!(
                    "DLSS do mod: {:?}; quadros gerados: {:?}; baixa latência: {}",
                    upscale(&new),
                    new.frames,
                    new.latency.name()
                ));
                latency::choose(waits(&new).map(|m| (m, Place::AfterPresent)));
                if new.frames != now.frames || upscale(&new) != upscale(&now) {
                    show.stop(&game);
                }
                now = new;
            }
            if let Some(why) = feed::refused() {
                log.line(format!("sem o DLSS do mod: {why}"));
                if !worked {
                    remember(&data, &mb_dlss::service::folders(), &why);
                }
            }
            if !worked && feed::enlarges() {
                worked = true;
                let _ = std::fs::remove_file(data.join(REFUSED));
            }
            match turn {
                Turn::Monitor => {}
                Turn::Leave => {
                    show.stop(&game);
                    headset::give();
                }
                Turn::Headset => {
                    std::thread::sleep(CALM);
                    continue;
                }
                Turn::Back => show.stop(&game),
            }
            window.turn(now.fill, &log);
            if let Some(why) = crate::notice::trouble() {
                log.line(format!(
                    "os avisos do ModBridge não aparecem na tela: {why}"
                ));
            }
            if let Some(why) = mb_menu::trouble() {
                log.line(format!("menu do F8: {why}"));
            }
            let exclusive = full::is_exclusive();
            if let Some(news) = watch.news(crate::present::frames(), exclusive) {
                log.line(news);
                if exclusive {
                    // Nada nosso aparece por cima: o jogo volta a mostrar tudo sozinho, com o HUD.
                    show.stop(&game);
                }
            }
            if exclusive || now.frames == MonitorFrames::Game && upscale(&now).is_none() {
                std::thread::sleep(CALM);
            } else {
                show.turn(&game, now.frames, &log);
            }
        }
    };
    std::thread::Builder::new()
        .name("modbridge-monitor".into())
        .spawn(run)
        .map(drop)
        .map_err(|e| e.to_string())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_card_without_dlss_is_not_counted_on_the_next_time() {
        let dir = std::env::temp_dir().join(format!("mb-d3d11-dlss-{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        std::fs::write(
            dir.join("vr.toml"),
            "[monitor]\ndlss = \"quality\"\ndlss_from = \"mod\"\n",
        )
        .unwrap();
        let folders = [dir.join("nada"), dir.clone()];
        assert_eq!(expected(&dir, &folders), None); // sem o arquivo da NVIDIA
        remember(&dir, &folders, "falta o arquivo");
        std::fs::write(dir.join(NVIDIA), "um").unwrap();
        assert_eq!(expected(&dir, &folders), Some(Dlss::Quality));
        remember(&dir, &folders, "esta placa não tem DLSS");
        assert_eq!(expected(&dir, &folders), None);
        std::fs::write(dir.join(NVIDIA), "outro").unwrap();
        assert_eq!(expected(&dir, &folders), Some(Dlss::Quality));
        std::fs::remove_dir_all(dir).unwrap();
    }

    /// Cada um tem a sua escolha, e a do monitor não vale no headset.
    #[test]
    fn the_headset_has_its_own_dlss() {
        let text = "[dlss]\nmode = \"quality\"\nfrom = \"mod\"\n[monitor]\ndlss = \"dlaa\"\ndlss_from = \"mod\"\n";
        let c = VrConfig::parse(text).unwrap().0;
        assert_eq!(upscale(&c.monitor), Some(Dlss::Dlaa));
        assert_eq!(upscale_in_vr(&c), Some(Dlss::Quality));
        assert_eq!(upscale_in_vr(&VrConfig::default()), None);
    }

    #[test]
    fn made_frames_bring_the_wait_unless_refused() {
        let with = |text: &str| waits(&VrConfig::parse(text).unwrap().0.monitor);
        assert_eq!(with(""), None);
        assert_eq!(with("[monitor]\nframes = \"nvidia\"\n"), Some(Mode::On));
        let refused = "[monitor]\nframes = \"nvidia\"\nlatency = \"off\"\n";
        assert_eq!(with(refused), Some(Mode::Off));
    }

    #[test]
    fn what_hides_our_image_is_told_once_each_time() {
        let mut w = Watch::new();
        assert_eq!(w.news(0, false), None);
        w.began = Instant::now().checked_sub(2 * LATE).unwrap();
        assert!(w.news(0, false).unwrap().starts_with("não vejo"));
        assert_eq!(w.news(0, false), None);
        assert!(w.news(1, false).is_some());
        assert!(w.news(2, true).unwrap().contains("exclusiva"));
        assert_eq!(w.news(3, true), None);
        assert!(w.news(4, false).is_some());
        assert_eq!(w.news(5, false), None);
    }

    #[test]
    fn the_file_is_read_again_only_when_it_changes() {
        let log = Log::new(|_| {});
        let path = std::env::temp_dir().join(format!("mb-d3d11-{}.toml", std::process::id()));
        std::fs::write(&path, "[monitor]\nframes = \"reprojection\"\n").unwrap();
        let mut wish = Wish {
            path: path.clone(),
            changed: None,
            looked: None,
        };
        let first = wish.news(&log).unwrap();
        assert_eq!(first.monitor.frames, MonitorFrames::Reprojection);
        wish.looked = Some(Instant::now() - 2 * LOOK_AGAIN);
        assert_eq!(wish.news(&log), None);
        std::fs::remove_file(&path).unwrap();
        wish.looked = Some(Instant::now() - 2 * LOOK_AGAIN);
        assert_eq!(wish.news(&log), Some(VrConfig::default()));
    }
}
