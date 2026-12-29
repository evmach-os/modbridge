//! A trava dos testes, com as funções de arquivo de verdade. Vale para o processo inteiro: um teste só.

#![cfg(all(windows, any(target_arch = "x86_64", target_arch = "x86")))]

use std::fs::{self, OpenOptions};
use std::os::windows::ffi::OsStrExt;
use std::path::{Path, PathBuf};

use mb_loader::confine::{refused, start, take_refused};
use mb_loader::saves::Folders;

unsafe extern "system" {
    fn CopyFileW(from: *const u16, to: *const u16, keep: i32) -> i32;
    fn SetFileAttributesW(name: *const u16, flags: u32) -> i32;
}

fn wide(path: &Path) -> Vec<u16> {
    path.as_os_str().encode_wide().chain([0]).collect()
}

/// O que está de verdade no disco: outro processo não é desviado nem preso.
fn truth(dir: &Path, args: &str) -> String {
    let out = std::process::Command::new("cmd");
    let out = { out }.args(["/d", "/c", args]).current_dir(dir).output();
    String::from_utf8_lossy(&out.unwrap().stdout)
        .trim()
        .to_string()
}

#[test]
fn nothing_is_written_outside_the_copy() {
    let top = std::env::temp_dir().join(format!("mb-preso-{}", std::process::id()));
    let _ = fs::remove_dir_all(&top);
    let person = top.join("Usuário/Saved Games/Jogo");
    let options = top.join("Usuário/Local/Jogo");
    let other = top.join("Usuário/Documentos");
    let area = top.join("area");
    let log = top.join("jogo/mod.log");
    for dir in [&person, &options, &other, &area, log.parent().unwrap()] {
        fs::create_dir_all(dir).unwrap();
    }
    for name in ["saves", "opcoes"] {
        fs::create_dir_all(area.join(name)).unwrap();
    }
    fs::create_dir(person.join("AutoSave-1")).unwrap();
    fs::write(person.join("AutoSave-1/sav.dat"), "da pessoa").unwrap();
    fs::write(person.join("user.gls"), "da pessoa").unwrap();
    fs::write(options.join("UserSettings.json"), "da pessoa").unwrap();
    fs::write(other.join("carta.txt"), "da pessoa").unwrap();
    fs::write(area.join("saves/user.gls"), "copia").unwrap();
    // A última linha é o espaço livre do disco, que muda sozinho.
    let files = || {
        let all = truth(&top.join("Usuário"), "dir /s /a /-c /t:w");
        all.rsplit_once('\n').unwrap().0.to_string()
    };
    let before = files();

    let pair = |original: &Path, name: &str| Folders {
        original: original.to_path_buf(),
        ours: area.join(name),
        save: "",
    };
    let pairs = [pair(&person, "saves"), pair(&options, "opcoes")];
    start(&pairs, std::slice::from_ref(&log)).unwrap();

    // Saves e opções: o jogo acha que mudou, e quem mudou foi a cópia.
    assert_eq!(
        fs::read_to_string(person.join("user.gls")).unwrap(),
        "copia"
    );
    fs::write(person.join("user.gls"), "do teste").unwrap();
    fs::create_dir(person.join("QuickSave-0")).unwrap();
    fs::write(person.join("QuickSave-0/tmp"), "novo").unwrap();
    fs::rename(
        person.join("QuickSave-0/tmp"),
        person.join("QuickSave-0/sav.dat"),
    )
    .unwrap();
    fs::write(options.join("UserSettings.json"), "do teste").unwrap();
    assert!(
        fs::remove_file(person.join("AutoSave-1/sav.dat")).is_err(),
        "não está na cópia"
    );
    assert_eq!(
        fs::read_to_string(area.join("saves/user.gls")).unwrap(),
        "do teste"
    );
    assert_eq!(
        fs::read_to_string(area.join("saves/QuickSave-0/sav.dat")).unwrap(),
        "novo"
    );
    assert_eq!(
        fs::read_to_string(area.join("opcoes/UserSettings.json")).unwrap(),
        "do teste"
    );
    fs::write(&log, "linha").unwrap();
    assert_eq!((refused(), take_refused()), (0, vec![]));

    // Fora dali: ler pode; gravar, criar, acrescentar, mover, ligar, copiar, mudar os atributos e apagar, não.
    let letter = other.join("carta.txt");
    assert_eq!(fs::read_to_string(&letter).unwrap(), "da pessoa");
    fs::create_dir_all(&other).unwrap();
    let mine = area.join("saves/user.gls");
    assert!(fs::write(&letter, "x").is_err());
    assert!(OpenOptions::new().append(true).open(&letter).is_err());
    assert!(
        OpenOptions::new()
            .create_new(true)
            .write(true)
            .open(other.join("n"))
            .is_err()
    );
    assert!(fs::create_dir(other.join("nova")).is_err());
    assert!(fs::rename(&letter, other.join("b.txt")).is_err());
    assert!(fs::rename(&letter, area.join("levada.txt")).is_err());
    assert!(fs::rename(&mine, other.join("trazida.txt")).is_err());
    assert!(fs::hard_link(&mine, other.join("ligada.txt")).is_err());
    assert!(fs::remove_file(&letter).is_err());
    assert!(fs::remove_dir_all(&other).is_err());
    // SAFETY: textos terminados em zero.
    unsafe {
        assert_eq!(
            CopyFileW(wide(&mine).as_ptr(), wide(&letter).as_ptr(), 0),
            0
        );
        assert_eq!(SetFileAttributesW(wide(&letter).as_ptr(), 1), 0);
    }
    // Com outra letra, barra normal, prefixo longo e a partir da pasta atual.
    let shout = letter.to_string_lossy().to_uppercase().replace('\\', "/");
    assert!(fs::write(shout, "x").is_err());
    let long = PathBuf::from(format!(r"\\?\{}", letter.display()));
    assert!(fs::write(long, "x").is_err());
    std::env::set_current_dir(&other).unwrap();
    assert!(fs::write("carta.txt", "x").is_err());
    assert!(fs::write("nova.txt", "x").is_err());
    std::env::set_current_dir(std::env::temp_dir()).unwrap();
    // Um vizinho de nome parecido com o que pode.
    assert!(fs::write(top.join("jogo/mod.log2"), "x").is_err());

    assert!(refused() >= 15, "{}", refused());
    assert!(take_refused().iter().any(|n| n.ends_with("carta.txt")));
    // Conexões continuam.
    std::net::TcpListener::bind("127.0.0.1:0").unwrap();

    // A da pessoa, vista por fora, não mudou em nada.
    assert_eq!(files(), before);
    assert_eq!(truth(&person, "type user.gls"), "da pessoa");
    assert_eq!(truth(&options, "type UserSettings.json"), "da pessoa");
    let _ = truth(
        &std::env::temp_dir(),
        &format!("rd /s /q \"{}\"", top.display()),
    );
}
