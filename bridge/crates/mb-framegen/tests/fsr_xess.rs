//! FSR e XeSS com bibliotecas falsas, e nenhum DLSS no processo.
#![cfg(all(windows, target_arch = "x86_64"))]

mod falsa;

use falsa::*;
use mb_framegen::Library::{Dlss, Fsr, Xess};
use mb_framegen::{State, restore, status, suspend};

#[repr(align(8))]
struct Request([u8; 0x90]);

fn configure(function: usize, enabled: u8, only: u8) {
    let mut r = Request(std::array::from_fn(|i| i as u8));
    r.0[..8].copy_from_slice(&0x2_0002u64.to_le_bytes());
    (r.0[0x38], r.0[0x74]) = (enabled, only);
    let before = r.0;
    // SAFETY: mesma assinatura, e um pedido do tamanho certo.
    let f = unsafe {
        std::mem::transmute::<usize, extern "C" fn(usize, *const Request) -> u32>(function)
    };
    assert_eq!(f(0, &r), 0);
    assert_eq!(r.0, before, "a estrutura do jogo não pode mudar");
}

fn call2(function: usize, a: usize, b: u32) -> i32 {
    // SAFETY: funções do XeSS falso, com esta assinatura.
    unsafe { std::mem::transmute::<usize, extern "C" fn(usize, u32) -> i32>(function)(a, b) }
}

#[test]
fn libraries_that_arrive_later_and_restore() {
    // Nada carregado: não mexe em nada, e repetir não muda isso.
    for _ in 0..3 {
        let report = suspend();
        assert!(
            report.libraries.iter().all(|(_, s)| *s == State::Absent),
            "{report}"
        );
        assert!(!report.confirmed());
    }

    let ffx = Dll::load("fsr_xess", "fsr", "amd_fidelityfx_loader_dx12.dll");
    let xe = Dll::load("fsr_xess", "xess", "libxess_fg.dll");
    let ffx_configure = ffx.address("ffxConfigure");
    let (set, present, destroy) = (
        xe.address("xefgSwapChainSetEnabled"),
        xe.address("xefgSwapChainSetPresentId"),
        xe.address("xefgSwapChainDestroy"),
    );
    // O XeSS já estava ligado antes do primeiro gancho.
    call2(set, 7, 1);
    assert!(xe.is_on());
    let report = suspend();
    assert_eq!(*report.get(Dlss), State::Absent);
    assert_eq!(
        (report.get(Fsr), report.get(Xess)),
        (&State::Waiting, &State::Waiting)
    );

    // ---- FSR ----
    configure(ffx_configure, 1, 0);
    assert!(!ffx.is_on());
    let sum = ffx.sum();
    configure(ffx_configure, 0, 0);
    assert_eq!(ffx.sum(), sum, "só o que liga a geração muda");
    configure(ffx_configure, 1, 1);
    assert_eq!(*status().get(Fsr), State::Off { game_wants: true });
    // Outro tipo de pedido passa direto.
    let other = 0x1_0001u64;
    // SAFETY: a função só lê o tipo.
    unsafe {
        std::mem::transmute::<usize, extern "C" fn(usize, *const u64) -> u32>(ffx_configure)(
            0, &other,
        )
    };
    assert_eq!(ffx.call1("estado", 0), -1);
    configure(ffx_configure, 5, 0);
    assert!(matches!(status().get(Fsr), State::Unavailable(_)));

    // ---- XeSS ----
    call2(present, 7, 1);
    assert!(!xe.is_on(), "desliga no quadro, sem o jogo mudar a opção");
    assert_eq!(xe.sum(), 8, "o quadro do jogo passou");
    assert_eq!(*status().get(Xess), State::Off { game_wants: true });
    let calls = xe.calls();
    call2(present, 7, 2);
    assert_eq!(xe.calls(), calls, "não repete a cada quadro");

    restore();
    call2(present, 7, 3);
    assert!(xe.is_on());
    assert_eq!(*status().get(Xess), State::Game { on: true });
    configure(ffx_configure, 1, 0);
    assert!(ffx.is_on());

    // O jogo desliga durante a suspensão, e fica desligado.
    suspend();
    call2(present, 7, 4);
    call2(set, 7, 0);
    restore();
    call2(present, 7, 5);
    assert!(!xe.is_on());
    // E liga durante outra: só vale depois.
    suspend();
    call2(present, 7, 6);
    call2(set, 7, 1);
    assert!(!xe.is_on());
    call2(present, 7, 7);
    restore();
    call2(present, 7, 8);
    assert!(xe.is_on());

    // Contexto destruído durante a suspensão: um novo no mesmo endereço nasce desligado e assim fica.
    suspend();
    call2(present, 7, 9);
    call2(destroy, 7, 0);
    call2(present, 7, 10);
    restore();
    call2(present, 7, 11);
    assert!(!xe.is_on());

    // A biblioteca recusa: o motivo aparece.
    suspend();
    call2(set, 666, 1);
    let State::Unavailable(reason) = status().get(Xess).clone() else {
        panic!()
    };
    assert!(reason.contains("-8"), "{reason}");
    call2(destroy, 666, 0);
    restore();

    for i in 0..2000 {
        call2(set, 7, 1);
        suspend();
        call2(present, 7, i);
        assert!(!xe.is_on());
        restore();
        call2(present, 7, i);
        assert!(xe.is_on());
    }
}
