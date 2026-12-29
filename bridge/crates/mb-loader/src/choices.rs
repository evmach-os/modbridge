//! As escolhas de um jogo na tela Jogar: `chave = "valor"` na parte `[game]` do `vr.toml`. Quem grava é o `DllGameInstaller`, do host.

use std::path::Path;

/// O valor escolhido; `None` = a pessoa não escolheu, ou não há arquivo.
pub fn read(dir: &Path, key: &str) -> Option<String> {
    find(&std::fs::read_to_string(dir.join("vr.toml")).ok()?, key)
}

fn find(text: &str, key: &str) -> Option<String> {
    let mut ours = false;
    for line in text.trim_start_matches('\u{feff}').lines().map(str::trim) {
        if let Some(name) = line.strip_prefix('[') {
            ours = name.split(']').next().map(str::trim) == Some("game");
        } else if ours
            && let Some((name, value)) = line.split_once('=')
            && name.trim() == key
        {
            let value = value.trim().strip_prefix('"')?;
            return value.split('"').next().map(str::to_owned);
        }
    }
    None
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_its_own_part_counts() {
        let text = "\u{feff}controls = \"a\"\r\n[monitor]\r\ncontrols = \"b\"\r\n[ game ] # x\r\n#controls = \"c\"\r\ncontrols = \"classic\" # y\r\n";
        assert_eq!(find(text, "controls").as_deref(), Some("classic"));
        assert_eq!(find(text, "foes"), None);
        assert_eq!(find("[game]\nfoes = 3", "foes"), None);
    }
}
