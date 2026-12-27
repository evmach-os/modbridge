//! O jogo perde a placa de vídeo com o VR ligado. Num processo só dele: o D3D12 tem um device por placa em cada
//! processo, e perdê-lo derrubaria os outros testes.
#![cfg(windows)]

#[path = "../tela/apoio.rs"]
#[allow(dead_code)]
mod apoio;
#[path = "../../../mb-vr/examples/vr-teste/gpu.rs"]
#[allow(dead_code)]
mod gpu;
#[path = "../tela/jogo.rs"]
#[allow(dead_code)]
mod jogo;
#[path = "../../../mb-vr/tests/openxr_c/runtime.rs"]
#[allow(dead_code)]
mod runtime;

use apoio::{Mesa, ate};
use gpu::Gpu;
use jogo::{Jogo, Video};
use windows::Win32::Graphics::Direct3D12::ID3D12Device5;
use windows::core::Interface;

#[test]
fn placa_perdida_e_solta_e_a_tela_volta() {
    let mut mesa = Mesa::nova("perda");
    let jogo = Jogo::abrir(Video::default());
    mesa.configurar("enabled = true\n");
    let vr = mesa.iniciar();
    mesa.mostrando(&vr, &jogo);
    mesa.gpu = None;

    // SAFETY: device vivo; simula a perda só neste processo.
    unsafe { jogo.device.cast::<ID3D12Device5>().unwrap().RemoveDevice() };
    ate("o jogo ver a perda", || {
        !jogo.erros.lock().unwrap().is_empty()
    });
    drop(jogo);
    // O D3D12 devolve o mesmo device perdido enquanto alguém o segura: se fôssemos nós, o jogo nunca voltaria.
    ate("um device novo", || {
        Gpu::nova(None, false).is_ok_and(|g| {
            // SAFETY: device vivo.
            unsafe { g.device.GetDeviceRemovedReason() }.is_ok()
        })
    });
    assert!(mesa.disse("perdeu a placa de vídeo"));

    mesa.gpu = Some(Gpu::nova(None, false).unwrap());
    let jogo = Jogo::abrir(Video::default());
    mesa.mostrando(&vr, &jogo);
    let certo = [[255, 0, 0], [0, 255, 0], [0, 0, 255], [128, 64, 191]];
    mesa.foto().conferir((640, 360), certo, 0);
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}
