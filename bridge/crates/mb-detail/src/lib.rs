//! O registro detalhado: uma escolha só, em Jogar › Registro, que vale para todo jogo, também com ele aberto.
//!
//! O programa grava [`FILE`] na pasta de dados do ModBridge. Dentro do jogo, uma thread o relê a cada [`EACH`]; quem escreve pergunta a
//! [`on`], que só lê um número. Sem o arquivo, vale o registro de sempre.

use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, Ordering::Relaxed};
use std::sync::{Mutex, Once, PoisonError};
use std::time::Duration;

/// O arquivo, na pasta de dados. Tem de acompanhar o `LogDetail.cs`, do host.
pub const FILE: &str = "registro.txt";
/// O que está escrito nele quando a pessoa liga.
const DETAILED: &str = "detalhado";
/// O mesmo nome do `mb-loader` (`home`).
const HOME_FILE: &str = "modbridge-dados.txt";
const EACH: Duration = Duration::from_secs(2);

type Told = Box<dyn FnMut(bool) + Send>;

static ON: AtomicBool = AtomicBool::new(false);
static TOLD: Mutex<Vec<(Option<bool>, Told)>> = Mutex::new(Vec::new());

/// O registro detalhado está ligado?
pub fn on() -> bool {
    ON.load(Relaxed)
}

/// Lê a escolha agora. `beside`: a pasta das DLLs.
pub fn read(beside: &Path) -> bool {
    homes(beside).iter().any(|home| chosen(home))
}

/// Passa a seguir a escolha. `told` roda noutra thread: uma vez se já estiver ligado, e a cada mudança.
pub fn watch(beside: &Path, told: impl FnMut(bool) + Send + 'static) {
    static ONCE: Once = Once::new();
    let mut all = TOLD.lock().unwrap_or_else(PoisonError::into_inner);
    all.push((None, Box::new(told)));
    drop(all);
    ONCE.call_once(|| {
        ON.store(read(beside), Relaxed);
        let beside = beside.to_path_buf();
        let name = std::thread::Builder::new().name("modbridge registro".into());
        _ = name.spawn(move || {
            loop {
                let now = read(&beside);
                ON.store(now, Relaxed);
                tell(
                    &mut TOLD.lock().unwrap_or_else(PoisonError::into_inner),
                    now,
                );
                std::thread::sleep(EACH);
            }
        });
    });
}

fn tell(all: &mut [(Option<bool>, Told)], now: bool) {
    for (last, told) in all {
        if last.replace(now).unwrap_or(false) != now {
            told(now);
        }
    }
}

fn chosen(home: &Path) -> bool {
    let text = std::fs::read_to_string(home.join(FILE));
    text.is_ok_and(|t| t.trim_start_matches('\u{feff}').trim() == DETAILED)
}

/// A pasta dita ao lado das DLLs. Sem ela, como num mod que não usa a nossa proxy, as de costume.
fn homes(beside: &Path) -> Vec<PathBuf> {
    if let Ok(text) = std::fs::read_to_string(beside.join(HOME_FILE)) {
        return vec![text.trim_start_matches('\u{feff}').trim().into()];
    }
    let of = |name| std::env::var_os(name).filter(|v| !v.is_empty());
    if let Some(home) = of("MODBRIDGE_HOME") {
        return vec![home.into()];
    }
    let shared = of("ProgramData").map(|d| PathBuf::from(d).join("Evmach").join("ModBridge"));
    let own = of("LOCALAPPDATA").map(|d| PathBuf::from(d).join("ModBridge"));
    // A mesma ordem do programa: a comum, se existe; senão, a do perfil.
    let first = shared.into_iter().chain(own).find(|d| d.is_dir());
    first.into_iter().collect()
}

/// O que há num valor, sem o que pode ser pessoal. Dos textos, ficam os nomes dos campos e o que é código do jogo: `scene:1:10153`,
/// `0:1000.160.0.0.0 a:40200`. Dos outros, só o tamanho.
pub fn plain(value: &impl std::fmt::Debug) -> String {
    const MOST: usize = 600;
    let all = format!("{value:?}");
    let mut out = String::new();
    let mut rest = all.as_str();
    while let Some(start) = rest.find('"') {
        out += &rest[..start];
        let inside = &rest[start + 1..];
        let mut skip = false;
        let end = inside.find(|c| {
            let ends = c == '"' && !skip;
            skip = c == '\\' && !skip;
            ends
        });
        let end = end.unwrap_or(inside.len());
        let text = &inside[..end];
        rest = inside.get(end + 1..).unwrap_or_default();
        let field =
            rest.starts_with(": ") && text.chars().all(|c| c.is_ascii_lowercase() || c == '_');
        if text.is_empty() {
            out += "\"\"";
        } else if field || text.split([' ', ',', ';', '|']).all(of_the_game) {
            out += text;
        } else {
            out += &format!("<texto de {}>", text.chars().count());
        }
    }
    out += rest;
    // O embrulho dos valores do protocolo não diz nada.
    for kind in ["String", "Int", "Double", "Bool", "List"] {
        out = out.replace(&format!("Value {{ kind: Some({kind}Value("), "{ ");
    }
    out = out.replace(")) }", " }");
    if let Some((at, _)) = out.char_indices().nth(MOST) {
        out.truncate(at);
        out.push('…');
    }
    out
}

/// Um código do jogo: partes de números, com um tipo na frente ou não. Nomes, endereços, convites e contas não têm esta forma.
fn of_the_game(text: &str) -> bool {
    let number = |p: &str| {
        let digits = p.chars().filter(char::is_ascii_digit).count();
        (1..15).contains(&digits)
            && p.chars()
                .all(|c| c.is_ascii_digit() || matches!(c, '.' | '-' | '+' | '/'))
            && p.parse::<std::net::Ipv4Addr>().is_err()
    };
    let kind = |p: &str| {
        p.starts_with(|c: char| c.is_ascii_lowercase())
            && p.chars()
                .all(|c| c.is_ascii_lowercase() || c.is_ascii_digit() || c == '_')
    };
    match text.split_once(':') {
        Some((first, rest)) => (kind(first) || number(first)) && rest.split(':').all(number),
        None => text.is_empty() || number(text),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_choice_is_read_where_the_program_wrote_it() {
        let dir = std::env::temp_dir().join(format!("mb-detail-{}", std::process::id()));
        let home = dir.join("dados é aqui");
        std::fs::create_dir_all(&home).unwrap();
        std::fs::write(
            dir.join(HOME_FILE),
            format!("\u{feff}{}\r\n", home.display()),
        )
        .unwrap();
        assert!(!read(&dir), "sem o arquivo, o de sempre");
        for (text, is) in [
            ("detalhado", true),
            ("\u{feff}detalhado\r\n", true),
            ("normal", false),
            ("", false),
        ] {
            std::fs::write(home.join(FILE), text).unwrap();
            assert_eq!(read(&dir), is, "{text:?}");
        }
        std::fs::remove_dir_all(&dir).unwrap();
    }

    #[test]
    fn each_one_is_told_once_per_change() {
        let (send, heard) = std::sync::mpsc::channel();
        let mut all: Vec<(Option<bool>, Told)> =
            vec![(None, Box::new(move |on| send.send(on).unwrap()))];
        for now in [false, false, true, true, false] {
            tell(&mut all, now);
        }
        assert_eq!(heard.try_iter().collect::<Vec<_>>(), [true, false]);
    }

    #[test]
    fn nothing_personal_goes_to_the_log() {
        for no in [
            "Ana \\ \"B\"",
            "192.168.0.1:59983",
            "192.168.0.1",
            "steam:76561190000000000",
            "76561190000000000",
            "ana",
            "door:ana",
            "0:1000 ana a:3",
            "modbridge://convite/x1",
        ] {
            let text = plain(&(no, 7));
            assert!(
                text.starts_with("(<texto de ") && text.ends_with(", 7)"),
                "{no}: {text}"
            );
        }
        // O nome de alguém como campo também não.
        assert!(!plain(&std::collections::HashMap::from([("Ana", 1)])).contains("Ana"));
        assert!(plain(&vec![7; 9_000]).chars().count() <= 601);
    }

    /// Visto em 31/12/2026, no Resident Evil 4: a ação do amigo virou `<texto de 247>`, e o registro não serviu.
    #[test]
    fn the_codes_of_the_game_stay() {
        for yes in [
            "scene:1:10153",
            "0:1000.160.0.0.0 a:40200 d:537658119 l:0",
            "re4:200000",
            "-199.82,9.27,85.17",
        ] {
            let all = std::collections::HashMap::from([("anim", yes)]);
            assert_eq!(plain(&all), format!("{{anim: {yes}}}"));
        }
    }
}
