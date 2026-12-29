//! Os arquivos de quem grava pela nuvem da Steam, na nossa pasta: o que [`crate::steam_saves`] e [`crate::steam_saves_16`] têm em comum.

use std::ffi::{CStr, CString};
use std::fs;
use std::io;
use std::path::{Path, PathBuf};
use std::sync::{Mutex, PoisonError};

use crate::saves;

/// O maior arquivo que trazemos da nuvem.
pub const LARGEST: usize = 256 << 20;
/// Uma gravação de cada vez.
static DISK: Mutex<()> = Mutex::new(());

/// Um arquivo na nossa pasta. Nomes que saem dela não valem.
pub fn place(root: &Path, name: &CStr) -> Option<PathBuf> {
    let name = name.to_str().ok()?;
    let mut path = root.to_path_buf();
    let mut some = false;
    // Há jogos que pedem `./pasta/arquivo`.
    for part in name.split(['/', '\\']).filter(|p| !matches!(*p, "" | ".")) {
        if part == ".." || part.contains(':') {
            return None;
        }
        path.push(part);
        some = true;
    }
    some.then_some(path)
}

pub fn write(path: &Path, content: &[u8]) -> io::Result<()> {
    let _one = DISK.lock().unwrap_or_else(PoisonError::into_inner);
    if let Some(parent) = path.parent() {
        fs::create_dir_all(parent)?;
    }
    // Um save pela metade não pode tomar o lugar do inteiro.
    let half = saves::beside(path, "modbridge");
    let mut file = fs::File::create(&half)?;
    io::Write::write_all(&mut file, content)?;
    file.sync_all()?;
    drop(file);
    fs::rename(&half, path)
}

/// Os arquivos da nossa pasta, com os nomes e tamanhos que a Steam daria.
pub fn list(root: &Path) -> Vec<(CString, i32)> {
    let (mut todo, mut all) = (vec![root.to_path_buf()], Vec::new());
    while let Some(dir) = todo.pop() {
        for entry in fs::read_dir(dir).into_iter().flatten().flatten() {
            let Ok(meta) = entry.metadata() else { continue };
            if meta.is_dir() {
                todo.push(entry.path());
                continue;
            }
            let path = entry.path();
            let name = path.strip_prefix(root).ok().and_then(Path::to_str);
            let name = name.filter(|n| !n.ends_with(".modbridge"));
            let name = name.and_then(|n| CString::new(n.replace('\\', "/")).ok());
            if let Some(name) = name {
                all.push((name, i32::try_from(meta.len()).unwrap_or(i32::MAX)));
            }
        }
    }
    all.sort();
    all
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn names_stay_inside_our_folder() {
        let root = Path::new("saves");
        let at = |name: &CStr| place(root, name);
        let inside = Some(root.join("win64_save").join("data.bin"));
        assert_eq!(at(c"win64_save/data.bin"), inside);
        // Há jogos que pedem assim.
        assert_eq!(at(c"./win64_save\\data.bin"), inside);
        for bad in [
            c"",
            c".",
            c"./",
            c"../data.bin",
            c"a/../../b",
            c"C:/data.bin",
        ] {
            assert_eq!(at(bad), None, "{bad:?}");
        }
    }
}
