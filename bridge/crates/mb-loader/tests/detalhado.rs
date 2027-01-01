//! O registro detalhado, ligado e desligado com o jogo aberto, e a falha que ele conta. O "jogo" é este mesmo programa, noutro processo.
#![cfg(all(windows, any(target_arch = "x86_64", target_arch = "x86")))]

use std::path::Path;
use std::process::Command;
use std::time::Duration;

use mb_loader::filelog::{FILE_NAME, FileLog};
use mb_loader::home;

const CHILD: &str = "MODBRIDGE_DETALHADO_FILHO";

#[test]
fn child() {
    let Ok(dir) = std::env::var(CHILD) else {
        return;
    };
    let dir = Path::new(&dir);
    let choice = dir.join("dados").join(mb_detail::FILE);
    let until = |on: bool| {
        for _ in 0..200 {
            if mb_detail::on() == on {
                // Quem foi avisado ainda escreve a linha dele.
                return std::thread::sleep(Duration::from_millis(300));
            }
            std::thread::sleep(Duration::from_millis(50));
        }
        panic!("a escolha não chegou");
    };
    let log = FileLog::open(dir, "jogo").in_background();
    log.detail(|| -> &str { unreachable!("desligado, o texto nem é feito") });
    std::fs::write(&choice, "detalhado").unwrap();
    until(true);
    log.detail(|| "com detalhe");
    std::fs::write(&choice, "normal").unwrap();
    until(false);
    log.detail(|| -> &str { unreachable!("desligado de novo") });
    std::fs::write(&choice, "detalhado").unwrap();
    until(true);
    // SAFETY: é para cair aqui mesmo.
    unsafe { std::ptr::null_mut::<u32>().write_volatile(1) };
}

#[test]
fn it_follows_the_choice_and_says_where_the_game_fell() {
    let dir = std::env::temp_dir().join(format!("mb-detalhado-{}", std::process::id()));
    std::fs::create_dir_all(dir.join("dados")).unwrap();
    std::fs::write(
        dir.join(home::FILE_NAME),
        dir.join("dados").to_str().unwrap(),
    )
    .unwrap();
    let me = std::env::current_exe().unwrap();
    let done = Command::new(&me)
        .args(["--exact", "child", "--test-threads=1"])
        .env(CHILD, &dir)
        .output()
        .unwrap();
    let said = std::fs::read_to_string(dir.join(FILE_NAME)).unwrap();
    assert!(!done.status.success(), "a falha continua sendo do jogo");
    let program = me.file_name().unwrap().to_str().unwrap();
    let order = [
        "registro detalhado ligado",
        "com detalhe",
        "registro detalhado desligado",
        "registro detalhado ligado",
        &format!("falha 0xc0000005 em {program}+0x"),
    ];
    let mut rest = said.as_str();
    for one in order {
        rest = rest
            .split_once(one)
            .unwrap_or_else(|| panic!("falta {one}: {said}"))
            .1;
    }
    assert!(rest.contains("KB de pilha"), "quem chamava quem: {said}");
    assert!(!said.contains(":\\"), "nenhuma pasta: {said}");
    std::fs::remove_dir_all(&dir).unwrap();
}
