//! A pasta de dados do ModBridge, vista de dentro do jogo.
//!
//! Quem a escolhe é a pessoa, no ModBridge: ao lado do programa ou no perfil do computador. O jogo é aberto pela Steam e não herda
//! essa escolha, então o ModBridge a escreve num arquivo ao lado das DLLs, ao instalar e a cada vez que abre o jogo.

use std::path::{Path, PathBuf};

/// O arquivo, em UTF-8, com o caminho inteiro da pasta.
pub const FILE_NAME: &str = "modbridge-dados.txt";

/// A pasta de dados escolhida. `beside` é a pasta das DLLs.
///
/// Sem o arquivo ou sem a pasta, é erro: gravar noutro lugar espalharia os dados e esconderia os saves da pessoa.
pub fn find(beside: &Path) -> Result<PathBuf, String> {
    let text = std::fs::read_to_string(beside.join(FILE_NAME))
        .map_err(|_| "não sei onde o ModBridge guarda os dados: abra o jogo pelo ModBridge")?;
    let home = PathBuf::from(text.trim_start_matches('\u{feff}').trim());
    if !home.is_absolute() || !home.is_dir() {
        return Err(format!(
            "a pasta de dados do ModBridge não está em {}: abra o jogo pelo ModBridge",
            home.display()
        ));
    }
    Ok(home)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_an_existing_folder_is_accepted() {
        let dir = std::env::temp_dir().join(format!("modbridge-home-{}", std::process::id()));
        let home = dir.join("dados é aqui");
        std::fs::create_dir_all(&home).unwrap();
        assert!(find(&dir).is_err());
        let file = dir.join(FILE_NAME);
        std::fs::write(&file, format!("\u{feff}{}\r\n", home.display())).unwrap();
        assert_eq!(find(&dir).unwrap(), home);
        for wrong in ["", "dados", &dir.join("sumiu").display().to_string()] {
            std::fs::write(&file, wrong).unwrap();
            assert!(find(&dir).is_err(), "{wrong}");
        }
        std::fs::remove_dir_all(&dir).unwrap();
    }
}
