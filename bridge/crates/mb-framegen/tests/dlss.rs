//! O caminho do DLSS, com um Streamline falso.
#![cfg(all(windows, target_arch = "x86_64"))]

mod falsa;

use std::sync::atomic::{AtomicBool, Ordering::SeqCst};

use falsa::*;
use mb_framegen::{Library::Dlss, State, restore, status, suspend};

/// Um teste só: o estado é do processo, e a ordem faz parte do que se confere.
#[test]
fn dlss_from_first_suspend_to_restore() {
    let dll = Dll::load("dlss", "dlss", "sl.interposer.dll");

    // Biblioteca presente, mas sem a geração de quadros: não mexe, e tenta de novo depois.
    assert_eq!(*status().get(Dlss), State::Untouched);
    assert_eq!(*suspend().get(Dlss), State::Idle);
    assert!(!status().in_doubt(), "desligada no menu não merece aviso");
    restore();
    dll.call1("pronta", 1);
    let set = dlss_function(&dll);
    let clean = bytes(set);

    // Antes do primeiro pedido que funcione, nada foi enganchado.
    restore();
    assert_eq!(dlss_set(set, &dlss_options(1, 5)), 0);
    assert_eq!(bytes(set), clean);
    assert!(dll.is_on());

    assert_eq!(*suspend().get(Dlss), State::Waiting);
    assert!(status().in_doubt());
    assert_ne!(bytes(set), clean);
    let sum = dll.sum();
    dlss_set(set, &dlss_options(1, 5));
    assert!(!dll.is_on());
    assert_eq!(dll.sum(), sum, "só o modo muda");
    assert_eq!(*status().get(Dlss), State::Off { game_wants: true });
    assert!(status().confirmed());

    // Repetir não muda nada: um `restore` basta.
    suspend();
    suspend();
    assert_eq!(*restore().get(Dlss), State::Waiting);
    dlss_set(set, &dlss_options(1, 5));
    assert!(dll.is_on());
    assert_eq!(*restore().get(Dlss), State::Game { on: true });

    // O jogo muda a opção durante a suspensão: vale a nova, nos dois sentidos.
    suspend();
    dlss_set(set, &dlss_options(1, 5));
    dlss_set(set, &dlss_options(0, 5));
    assert_eq!(*status().get(Dlss), State::Off { game_wants: false });
    restore();
    dlss_set(set, &dlss_options(0, 5));
    assert!(!dll.is_on());
    assert_eq!(*status().get(Dlss), State::Game { on: false });
    suspend();
    dlss_set(set, &dlss_options(3, 5));
    assert!(!dll.is_on());
    restore();
    dlss_set(set, &dlss_options(3, 5));
    assert_eq!(dll.call1("estado", 0), 3, "o modo dinâmico volta como era");

    // Estrutura que não conhecemos: passa como veio, com o motivo.
    suspend();
    let mut strange = dlss_options(1, 5);
    strange[2] ^= 1;
    for (options, text) in [
        (dlss_options(1, 6), "versão 6"),
        (strange, "inesperado"),
        (dlss_options(9, 5), "inesperado"),
    ] {
        dlss_set(set, &options);
        assert_eq!(dll.call1("estado", 0), options[8].into());
        let State::Unavailable(reason) = status().get(Dlss).clone() else {
            panic!()
        };
        assert!(reason.contains(text), "{reason}");
    }
    for version in 1..=5 {
        dlss_set(set, &dlss_options(1, version));
        assert!(!dll.is_on(), "versão {version}");
    }
    restore();

    // Ligar e desligar sem parar, com o jogo chamando a cada quadro.
    let stop = AtomicBool::new(false);
    let before = dll.calls();
    std::thread::scope(|s| {
        s.spawn(|| {
            while !stop.load(SeqCst) {
                assert_eq!(dlss_set(set, &dlss_options(1, 5)), 0);
            }
        });
        for _ in 0..2000 {
            suspend();
            restore();
        }
        stop.store(true, SeqCst);
    });
    assert!(dll.calls() > before);
    dlss_set(set, &dlss_options(1, 5));
    assert!(dll.is_on());
    println!("{} quadros durante 2000 trocas", dll.calls() - before);
}
