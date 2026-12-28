//! `modbridge_darksouls3.dll`: roda dentro do Dark Souls III. Quem a carrega é a proxy (`mb-proxy`, como `dinput8.dll`).
//!
//! A primeira coisa que ela faz é fechar a internet para o jogo: no online, qualquer arquivo a mais pode custar a conta. Sem essa
//! garantia ela se desliga, sem tocar em nada.

#![cfg(windows)]

#[cfg(debug_assertions)]
mod console;
mod objects;
mod pad;
mod session;
mod texts;
mod world;

use std::path::{Path, PathBuf};

use mb_loader::filelog::FileLog;
use mb_loader::offline;
use mb_loader::pe::{Pe, Version};

const EXECUTABLE: &str = "DarkSoulsIII.exe";
/// Versão do arquivo e nome das versões que conhecemos.
const KNOWN_VERSIONS: &[([u16; 4], &str)] = &[([1, 15, 2, 0], "1.15.2")];

const ON: u32 = 0;
const OFF: u32 = 1;
const PANICKED: u32 = 2;

/// Chamada pela proxy, fora do `DllMain`.
#[unsafe(no_mangle)]
pub extern "system" fn modbridge_start() -> u32 {
    std::panic::catch_unwind(start).unwrap_or(PANICKED)
}

fn start() -> u32 {
    let Ok(exe) = std::env::current_exe() else {
        return OFF;
    };
    let log = FileLog::open(exe.parent().unwrap_or(Path::new(".")), "darksouls3");
    match turn_on(&exe, &log) {
        Ok(()) => ON,
        Err(reason) => {
            log.line(format!("desligado: {reason}"));
            OFF
        }
    }
}

fn turn_on(exe: &Path, log: &FileLog) -> Result<(), String> {
    let name = exe.file_name().and_then(|n| n.to_str()).unwrap_or_default();
    if !name.eq_ignore_ascii_case(EXECUTABLE) {
        return Err(format!("{name} não é o {EXECUTABLE}"));
    }
    offline::stay_offline()?;
    log.line("a internet está fechada para o jogo enquanto o ModBridge estiver nele");
    let file = std::fs::read(exe).map_err(|e| format!("não li o executável: {e}"))?;
    let version = Pe::parse(&file).ok().and_then(|pe| pe.version());
    let version = check(version.as_ref())?;
    drop(file);
    log.line(format!("Dark Souls III {version}: versão conhecida"));
    let dir = data_dir().ok_or("sem a pasta LOCALAPPDATA")?;
    objects::watch(log.clone())?;
    if let Err(e) = pad::start() {
        log.line(format!("sem os comandos de andar e atacar: {e}"));
    }
    session::start(&dir, version)?;
    #[cfg(debug_assertions)]
    console::start(log, &dir);
    Ok(())
}

fn check(version: Option<&Version>) -> Result<&'static str, String> {
    let version = version.ok_or("o executável não informa a versão")?;
    let known = KNOWN_VERSIONS
        .iter()
        .find(|(file, _)| *file == version.file);
    known.map(|(_, name)| *name).ok_or_else(|| {
        let [a, b, c, d] = version.file;
        format!("versão desconhecida do jogo: {a}.{b}.{c}.{d}")
    })
}

/// Onde ficam a configuração e os logs.
fn data_dir() -> Option<PathBuf> {
    let dir = PathBuf::from(std::env::var_os("LOCALAPPDATA")?)
        .join("ModBridge")
        .join("darksouls3");
    let _ = std::fs::create_dir_all(&dir);
    Some(dir)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_known_versions_are_accepted() {
        let version = |file| Version {
            file,
            product: file,
            company: Default::default(),
            description: Default::default(),
        };
        assert_eq!(check(Some(&version([1, 15, 2, 0]))), Ok("1.15.2"));
        assert!(check(Some(&version([1, 4, 1, 0]))).is_err());
        assert!(check(None).is_err());
    }
}
