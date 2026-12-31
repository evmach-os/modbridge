//! A cópia da profundidade trocada com a fila parada: quem manda é a placa, e não o relógio.
//!
//! Num processo só dele, e com uma thread só. O D3D12 tem um device por placa em cada processo, e uma fila parada por uma cerca que
//! nós abrimos trava os vizinhos: criar ou soltar uma fila em outra thread espera a placa com a tranca do device, e abrir a cerca
//! precisa dessa mesma tranca. Visto nas pilhas, com os outros testes rodando ao lado; às vezes o Windows reinicia a placa.
#![cfg(windows)]

#[path = "../../mb-vr/examples/vr-teste/gpu.rs"]
#[allow(dead_code)]
mod gpu;

use std::time::{Duration, Instant};

use gpu::{Gpu, donos};
use mb_vr_d3d12::keep::DepthCopies;
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::core::Interface;

#[test]
fn a_copia_trocada_espera_a_placa_e_nao_o_relogio() {
    let mut gpu = Gpu::nova(None, std::env::var_os("MB_VR_DEPURAR").is_some()).unwrap();
    println!("placa: {}", gpu.nome);
    let estado = D3D12_RESOURCE_STATE_COMMON;
    let marcas = D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL;
    let [uma, outra] = [(64, 32), (128, 32)].map(|tamanho| {
        gpu.textura(tamanho, DXGI_FORMAT_R32_TYPELESS, marcas, estado, None)
            .unwrap()
    });
    let copias = DepthCopies::new();
    let copiar = |gpu: &mut Gpu, de: &ID3D12Resource, quadro| {
        let mut foi = false;
        // SAFETY: lista aberta e textura viva, no estado certo.
        gpu.enviar(|l| unsafe {
            foi = copias.copy(l.as_raw(), de.as_raw(), estado.0 as u32, [0; 4], quadro);
        })
        .unwrap();
        foi
    };
    assert!(!copiar(&mut gpu, &uma, 1), "ainda sem lugar");
    copias.prepare().unwrap();
    gpu.esperar().unwrap();
    // SAFETY: device e fila vivos.
    let porta: ID3D12Fence = unsafe {
        let porta = gpu.device.CreateFence(0, D3D12_FENCE_FLAG_NONE).unwrap();
        gpu.queue.Wait(&porta, 1).unwrap();
        porta
    };
    assert!(copiar(&mut gpu, &uma, 2));
    let (textura, _) = copias.of(2).unwrap();
    // O jogo muda de tamanho: as de antes saem, e a lista passa a segurar a cópia nova. Agora só a marca segura a velha.
    assert!(!copiar(&mut gpu, &outra, 3));
    copias.prepare().unwrap();
    assert!(copiar(&mut gpu, &outra, 4));
    // Mais do que os prazos todos.
    std::thread::sleep(Duration::from_millis(3500));
    assert!(donos(&textura) > 1, "a placa nem começou");
    // SAFETY: cerca viva.
    unsafe { porta.Signal(1) }.unwrap();
    gpu.esperar().unwrap();
    let comeco = Instant::now();
    while donos(&textura) > 1 {
        assert!(comeco.elapsed().as_secs() < 5, "ficou para trás");
        std::thread::sleep(Duration::from_millis(20));
    }
    assert_eq!(gpu.avisos(), [""; 0]);
}
