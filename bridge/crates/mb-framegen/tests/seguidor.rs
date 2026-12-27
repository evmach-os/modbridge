//! A thread que segue o pedido: instala sozinha quando dá, e devolve ao ser solta.
#![cfg(all(windows, target_arch = "x86_64"))]

mod falsa;

use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

use falsa::*;
use mb_framegen::Follower;

fn wait(what: &str, mut done: impl FnMut() -> bool) {
    let start = Instant::now();
    while !done() {
        assert!(start.elapsed() < Duration::from_secs(10), "{what}");
        std::thread::sleep(Duration::from_millis(5));
    }
}

#[test]
fn follower_retries_and_gives_back() {
    let dll = Dll::load("seguidor", "dlss", "sl.interposer.dll");
    let lines = Arc::new(Mutex::new(Vec::<String>::new()));
    let log = lines.clone();
    let has = |text: &str| lines.lock().unwrap().iter().any(|l| l.contains(text));
    let follower = Follower::start(move |l| log.lock().unwrap().push(l.into())).unwrap();
    follower.set(false);
    follower.set(true);
    wait("motivo no log", || has("DLSS: não carregada pelo jogo"));

    // Carregada, mas sem nenhum quadro: não há certeza.
    dll.call1("pronta", 1);
    wait("aviso", || has("aviso"));
    let set = dlss_function(&dll);
    let frame = || {
        dlss_set(set, &dlss_options(1, 5));
        dll.is_on()
    };
    wait("desligar", || !frame());
    wait("confirmação no log", || {
        has("DLSS: desligada (volta ao sair)")
    });
    follower.set(false);
    wait("voltar", frame);
    wait("volta no log", || has("DLSS: ligada pelo jogo"));

    follower.set(true);
    wait("desligar de novo", || !frame());
    drop(follower);
    wait("voltar ao soltar", frame);
    println!("{}", lines.lock().unwrap().join("\n"));
}
