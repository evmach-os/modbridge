//! Abre o ModBridge de dentro do jogo.

use std::path::{Path, PathBuf};
use std::process::Command;

/// O arquivo, na pasta de dados, com o caminho inteiro do programa. Quem o escreve é o ModBridge, a cada vez que abre (`ProgramFile`).
pub const FILE_NAME: &str = "modbridge-programa.txt";

pub fn find(home: &Path) -> Option<PathBuf> {
    let text = std::fs::read_to_string(home.join(FILE_NAME)).ok()?;
    let exe = PathBuf::from(text.trim_start_matches('\u{feff}').trim());
    let is_exe = exe
        .extension()
        .is_some_and(|e| e.eq_ignore_ascii_case("exe"));
    (is_exe && exe.is_absolute() && exe.is_file()).then_some(exe)
}

/// Pelo Explorer, e não como filho do jogo: a Steam contaria o jogo como aberto enquanto o ModBridge estivesse.
pub fn open(exe: &Path) -> Result<(), String> {
    let windows = std::env::var_os("SystemRoot").unwrap_or_else(|| r"C:\Windows".into());
    let explorer = Path::new(&windows).join("explorer.exe");
    let started = Command::new(explorer).arg(exe).spawn();
    started.map(drop).map_err(|e| e.to_string())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_an_existing_program_is_opened() {
        let home = std::env::temp_dir().join(format!("mb-steam-{}", std::process::id()));
        std::fs::create_dir_all(&home).unwrap();
        assert_eq!(find(&home), None);
        let exe = home.join("ModBridge é este.exe");
        std::fs::write(&exe, "").unwrap();
        let file = home.join(FILE_NAME);
        std::fs::write(&file, format!("\u{feff}{}\r\n", exe.display())).unwrap();
        assert_eq!(find(&home), Some(exe));
        for wrong in [
            "",
            "ModBridge.exe",
            &file.display().to_string(),
            r"C:\nao\existe.exe",
        ] {
            std::fs::write(&file, wrong).unwrap();
            assert_eq!(find(&home), None, "{wrong}");
        }
        std::fs::remove_dir_all(&home).unwrap();
    }
}
