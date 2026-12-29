//! A pasta dos saves trocada, com as funções de arquivo de verdade do Windows. O desvio vale para o processo inteiro: um teste só por
//! programa mexe nele, e os outros usam pastas próprias.

#![cfg(all(windows, any(target_arch = "x86_64", target_arch = "x86")))]

use std::ffi::CString;
use std::fs;
use std::path::{Path, PathBuf};

use mb_loader::saves::{Folders, moved, prepare, redirect};

struct Temp(PathBuf);

impl Temp {
    fn new(name: &str) -> Self {
        let dir = std::env::temp_dir().join(format!("mb-saves-{}-{name}", std::process::id()));
        let _ = fs::remove_dir_all(&dir);
        fs::create_dir_all(&dir).unwrap();
        Self(dir)
    }

    fn folders(&self) -> Folders {
        Folders {
            original: self.0.join("Roaming").join("Jogo Ção"),
            ours: self.0.join("saves").join("jogo"),
            save: ".sl2",
        }
    }
}

impl Drop for Temp {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}

fn put(dir: &Path, name: &str, text: &str) {
    let file = dir.join(name);
    fs::create_dir_all(file.parent().unwrap()).unwrap();
    fs::write(file, text).unwrap();
}

fn read(dir: &Path, name: &str) -> String {
    fs::read_to_string(dir.join(name)).unwrap_or_else(|_| "—".into())
}

#[test]
fn the_first_time_brings_everything_and_only_once() {
    let t = Temp::new("primeira");
    let f = t.folders();
    put(&f.original, "0110/DS30000.SL2", "meu save");
    put(&f.original, "opcoes.xml", "janela");
    assert_eq!(prepare(&f), Ok(2));
    assert_eq!(read(&f.ours, "0110/DS30000.sl2"), "meu save");
    put(&f.ours, "0110/DS30000.sl2", "com o mod");
    put(&f.original, "0110/DS30000.SL2", "sem o mod");
    assert_eq!(prepare(&f), Ok(0));
    assert_eq!(read(&f.ours, "0110/DS30000.sl2"), "com o mod");
    assert_eq!(read(&f.original, "0110/DS30000.sl2"), "sem o mod");
}

#[test]
fn a_copy_that_stopped_halfway_is_made_again() {
    let t = Temp::new("metade");
    let f = t.folders();
    put(&f.original, "1/a.sl2", "um");
    put(&f.original, "2/b.sl2", "dois");
    // Parou no meio: um dos dois saves chegou.
    put(&f.ours.with_file_name("jogo.copiando"), "1/a.sl2", "u");
    // E a nossa pasta já tinha outra coisa, que não se perde.
    put(&f.ours, "nota.txt", "da pessoa");
    assert_eq!(prepare(&f), Ok(2));
    assert_eq!(read(&f.ours, "1/a.sl2"), "um");
    assert_eq!(read(&f.ours, "2/b.sl2"), "dois");
    assert!(!f.ours.with_file_name("jogo.copiando").exists());
    assert_eq!(
        read(&f.ours.with_file_name("jogo.antes-1"), "nota.txt"),
        "da pessoa"
    );
}

#[test]
fn without_saves_the_game_starts_from_zero() {
    let t = Temp::new("zero");
    let f = t.folders();
    assert_eq!(prepare(&f), Ok(0));
    assert!(f.ours.is_dir());
    put(&f.original, "opcoes.xml", "janela");
    assert_eq!(prepare(&f), Ok(1));
    assert_eq!(prepare(&f), Ok(0));
    // Os saves apareceram depois: ainda não há nenhum nosso.
    put(&f.original, "1/a.sl2", "um");
    assert_eq!(prepare(&f), Ok(2));
}

#[test]
fn what_cannot_be_copied_is_said() {
    let t = Temp::new("erros");
    let f = t.folders();
    put(&f.original, "1/a.sl2", "um");
    let same = Folders {
        ours: f.original.join("dentro"),
        ..f.clone()
    };
    assert!(prepare(&same).is_err());
    // Preso por outro programa.
    use std::os::windows::fs::OpenOptionsExt;
    let held = fs::OpenOptions::new()
        .read(true)
        .share_mode(0)
        .open(f.original.join("1/a.sl2"))
        .unwrap();
    assert!(prepare(&f).is_err());
    assert!(!f.ours.exists(), "pela metade não conta");
    drop(held);
    assert_eq!(prepare(&f), Ok(1));
}

unsafe extern "system" {
    fn CreateFileA(
        name: *const i8,
        access: u32,
        share: u32,
        security: *const u8,
        how: u32,
        flags: u32,
        like: isize,
    ) -> isize;
    fn CloseHandle(handle: isize) -> i32;
    fn CopyFileW(from: *const u16, to: *const u16, keep: i32) -> i32;
    fn ReplaceFileW(
        old: *const u16,
        new: *const u16,
        backup: *const u16,
        flags: u32,
        a: *const u8,
        b: *const u8,
    ) -> i32;
}

fn wide(path: &Path) -> Vec<u16> {
    use std::os::windows::ffi::OsStrExt;
    path.as_os_str().encode_wide().chain([0]).collect()
}

/// O único que liga o desvio.
#[test]
fn everything_asked_of_the_original_happens_in_ours() {
    let t = Temp::new("desvio");
    let f = t.folders();
    let (old, new) = (&f.original, &f.ours);
    // O que está de verdade em cada pasta, por outro caminho até a original.
    put(old, "1/a.sl2", "original");
    prepare(&f).unwrap();
    assert!(redirect(&f, || false).is_err(), "o jogo já leu");
    let near = old.with_file_name("Jogo Çãozinho");
    put(&near, "x.sl2", "de outro");

    // Outro processo não é desviado: é por ele que se vê a pasta original.
    let truth = |args: &str| {
        let out = std::process::Command::new("cmd")
            .args(["/d", "/c", args])
            .current_dir(old)
            .output()
            .unwrap();
        String::from_utf8_lossy(&out.stdout).trim().to_string()
    };
    assert_eq!(truth("type 1\\a.sl2"), "original");
    redirect(&f, || true).unwrap();

    // Ler, gravar, criar, listar, mover, trocar e apagar.
    fs::write(old.join("1/a.sl2"), "com o mod").unwrap();
    assert_eq!(read(new, "1/a.sl2"), "com o mod");
    assert_eq!(read(old, "1/a.sl2"), "com o mod");
    let shout = PathBuf::from(old.to_string_lossy().to_uppercase().replace('\\', "/"));
    assert_eq!(read(&shout, "1/A.SL2"), "com o mod");
    fs::create_dir(old.join("2")).unwrap();
    fs::write(old.join("2/tmp"), "novo").unwrap();
    fs::rename(old.join("2/tmp"), old.join("2/b.sl2")).unwrap();
    assert_eq!(read(new, "2/b.sl2"), "novo");
    let outside = t.0.join("fora");
    fs::write(&outside, "de fora").unwrap();
    fs::rename(&outside, old.join("2/c.sl2")).unwrap();
    assert_eq!(read(new, "2/c.sl2"), "de fora");
    let names: Vec<_> = fs::read_dir(old.join("2"))
        .unwrap()
        .map(|e| e.unwrap().file_name().into_string().unwrap())
        .collect();
    assert_eq!(names, ["b.sl2", "c.sl2"]);
    assert_eq!(fs::metadata(old.join("2/b.sl2")).unwrap().len(), 4);
    let (a, b, c) = (old.join("1/a.sl2"), old.join("2/b.sl2"), old.join("2/bak"));
    // SAFETY: textos terminados em zero.
    unsafe {
        assert_ne!(CopyFileW(wide(&a).as_ptr(), wide(&c).as_ptr(), 1), 0);
        let none = std::ptr::null();
        let done = ReplaceFileW(
            wide(&a).as_ptr(),
            wide(&b).as_ptr(),
            none,
            0,
            none.cast(),
            none.cast(),
        );
        assert_ne!(done, 0);
    }
    assert_eq!(
        (read(new, "1/a.sl2"), read(new, "2/bak")),
        ("novo".into(), "com o mod".into())
    );
    fs::remove_file(old.join("2/c.sl2")).unwrap();
    assert!(!new.join("2/c.sl2").exists());
    fs::remove_dir_all(old.join("2")).unwrap();
    assert!(!new.join("2").exists());
    // A função antiga, com o texto de um byte por letra.
    let plain = CString::new(t.0.join("Roaming").to_string_lossy().as_bytes()).unwrap();
    // SAFETY: texto terminado em zero.
    unsafe {
        let handle = CreateFileA(
            plain.as_ptr(),
            0x8000_0000,
            7,
            std::ptr::null(),
            3,
            0x0200_0000,
            0,
        );
        assert_ne!(handle, -1);
        CloseHandle(handle);
    }
    // A vizinha de nome parecido não muda.
    assert_eq!(read(&near, "x.sl2"), "de outro");
    assert!(moved() > 10);

    // A original não mudou em nada.
    assert_eq!(truth("type 1\\a.sl2"), "original");
    assert_eq!(truth("dir /b /s /a-d").lines().count(), 1);
    assert!(redirect(&f, || true).is_err(), "uma vez só");
}
