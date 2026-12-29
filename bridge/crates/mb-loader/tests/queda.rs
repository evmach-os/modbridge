//! O relator de erros de um jogo não abre, e o despejo fica na nossa pasta. Com um programa de mentira do mesmo nome.
#![cfg(all(windows, target_arch = "x86_64"))]

use std::ffi::c_void;
use std::path::Path;
use std::process::Command;

use mb_loader::{crash, filelog::FileLog};

#[repr(C)]
struct Ask {
    size: u32,
    mask: u32,
    window: *mut c_void,
    verb: *const u16,
    file: *const u16,
    parameters: *const u16,
    folder: *const u16,
    show: i32,
    rest: [usize; 7],
}

#[link(name = "shell32")]
unsafe extern "system" {
    fn ShellExecuteExW(ask: *mut Ask) -> i32;
}

/// Como o jogo abre o dele: pelo shell, pedindo o processo de volta.
fn open(program: &Path, parameters: &str) -> i32 {
    let wide = |t: &str| t.encode_utf16().chain([0]).collect::<Vec<u16>>();
    let (file, parameters) = (wide(program.to_str().unwrap()), wide(parameters));
    let mut ask = Ask {
        size: size_of::<Ask>() as u32,
        // Sem janela de erro.
        mask: 0x440,
        window: std::ptr::null_mut(),
        verb: std::ptr::null(),
        file: file.as_ptr(),
        parameters: parameters.as_ptr(),
        folder: std::ptr::null(),
        show: 0,
        rest: [0; 7],
    };
    assert_eq!(ask.size, 0x70);
    // SAFETY: estrutura completa, e os textos vivem durante a chamada.
    unsafe { ShellExecuteExW(&mut ask) }
}

#[test]
fn the_reporter_does_not_open_and_a_small_dump_stays() {
    let dir = std::env::temp_dir().join(format!("mb-queda-{}", std::process::id()));
    std::fs::create_dir_all(&dir).unwrap();
    // Um programa que escreve um arquivo se abrir.
    let real = Path::new(r"C:\Windows\System32\cmd.exe");
    let (fake, other) = (dir.join("CrashReport.exe"), dir.join("Outro.exe"));
    for to in [&fake, &other] {
        std::fs::copy(real, to).unwrap();
    }
    let mark = |n: &str| dir.join(n);
    let line = |n: &str| format!("/c echo x>\"{}\"", mark(n).display());
    let wait = |n: &str| {
        (0..50).any(|_| {
            std::thread::sleep(std::time::Duration::from_millis(100));
            mark(n).exists()
        })
    };
    assert_eq!(open(&fake, &line("antes")), 1);
    assert!(wait("antes"), "sem a trava, o de mentira abre");

    let log = FileLog::open(&dir, "teste");
    let kept = dir.join("quedas");
    crash::instead_of("CrashReport.exe", kept.clone(), &log, |_| None).unwrap();

    assert_eq!(open(&fake, &line("shell")), 0);
    assert!(Command::new(&fake).arg("/c").arg("exit").status().is_err());
    assert!(!wait("shell"), "não abriu");
    assert_eq!(open(&other, &line("outro")), 1);
    assert!(wait("outro"), "os outros programas abrem");

    let dumps: Vec<_> = std::fs::read_dir(&kept).unwrap().flatten().collect();
    assert!(!dumps.is_empty());
    let bytes = std::fs::read(dumps[0].path()).unwrap();
    assert_eq!(&bytes[..4], b"MDMP");
    let said = std::fs::read_to_string(dir.join("modbridge.log")).unwrap();
    assert!(said.contains("CrashReport.exe não foi aberto"), "{said}");
    _ = std::fs::remove_dir_all(&dir);
}
