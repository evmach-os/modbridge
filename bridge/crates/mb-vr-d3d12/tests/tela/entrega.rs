//! Um jogo que não é em DirectX 12: as imagens chegam prontas, por [`Feed`], e nenhum gancho entra.

use std::sync::atomic::{AtomicBool, AtomicU64, Ordering::*};
use std::sync::{Arc, Mutex};
use std::time::Duration;

use mb_vr_d3d12::capture::{Image, Picture, Taken};
use mb_vr_d3d12::color::Source as Color;
use mb_vr_d3d12::flat::Feed;
use mb_vr_d3d12::window::Window;
use mb_vr_d3d12::{Status, hooks};
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::core::Result;

use crate::apoio::{Mesa, ate};
use crate::gpu::{Gpu, transicao};
use crate::runtime::estado;

const TAMANHO: (u32, u32) = (320, 180);

struct Entrega {
    device: ID3D12Device,
    textura: ID3D12Resource,
    lida: ID3D12Fence,
    /// O device só aparece depois de alguém querer as imagens e preparar, como no DirectX 11.
    quer: AtomicBool,
    pronta: AtomicBool,
    leituras: AtomicU64,
    /// Emprestada agora, e o maior número que a placa vai sinalizar.
    fora: AtomicBool,
    usada: Mutex<u64>,
}

impl Entrega {
    fn nova(gpu: &mut Gpu, cor: [f32; 4]) -> Result<Self> {
        let textura = gpu.textura(
            TAMANHO,
            DXGI_FORMAT_R8G8B8A8_UNORM,
            D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET,
            D3D12_RESOURCE_STATE_RENDER_TARGET,
            None,
        )?;
        let alvos = gpu.descritores(D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1)?;
        // SAFETY: tudo do mesmo device e vivo até `esperar`.
        let (alvo, lida) = unsafe {
            let alvo = alvos.GetCPUDescriptorHandleForHeapStart();
            gpu.device.CreateRenderTargetView(&textura, None, alvo);
            (alvo, gpu.device.CreateFence(0, D3D12_FENCE_FLAG_NONE)?)
        };
        gpu.enviar(|l| {
            // SAFETY: idem; a textura está em `RENDER_TARGET`.
            unsafe { l.ClearRenderTargetView(alvo, &cor, None) };
            let (de, para) = (
                D3D12_RESOURCE_STATE_RENDER_TARGET,
                D3D12_RESOURCE_STATE_COMMON,
            );
            transicao(l, &textura, de, para);
        })?;
        gpu.esperar()?;
        Ok(Self {
            device: gpu.device.clone(),
            textura,
            lida,
            quer: AtomicBool::new(false),
            pronta: AtomicBool::new(false),
            leituras: AtomicU64::new(0),
            fora: AtomicBool::new(false),
            usada: Mutex::default(),
        })
    }
}

impl Feed for Entrega {
    fn device(&self) -> Option<ID3D12Device> {
        self.pronta.load(SeqCst).then(|| self.device.clone())
    }

    fn window(&self) -> Option<Window> {
        None
    }

    fn set_want(&self, want: bool) {
        self.quer.store(want, SeqCst);
    }

    fn prepare(&self) -> Result<()> {
        if self.quer.load(SeqCst) {
            self.pronta.store(true, SeqCst);
        }
        Ok(())
    }

    fn take(&self) -> Option<Picture> {
        if !self.quer.load(SeqCst) || self.fora.swap(true, SeqCst) {
            return None;
        }
        let valor = self.leituras.fetch_add(1, SeqCst) + 1;
        let image = Image {
            width: TAMANHO.0,
            height: TAMANHO.1,
            format: DXGI_FORMAT_R8G8B8A8_UNORM,
        };
        let color = Color {
            format: image.format,
            declared: None,
            hdr_output: false,
        };
        let read = (self.lida.clone(), valor);
        let left = Taken::from_elsewhere(self.textura.clone(), image, color, read, 0);
        Some(Picture { left, right: None })
    }

    fn give_back(&self, picture: Picture, used: bool) {
        assert!(self.fora.swap(false, SeqCst), "devolvida duas vezes");
        if used {
            *self.usada.lock().unwrap() = picture.left.value;
        }
    }
}

#[test]
fn imagem_entregue_por_fora_chega_ao_headset_sem_ganchos() {
    let mut mesa = Mesa::nova("entrega");
    let entrega =
        Arc::new(Entrega::nova(mesa.gpu.as_mut().unwrap(), [1.0, 0.0, 0.0, 1.0]).unwrap());
    mesa.entrega = Some(entrega.clone());
    mesa.configurar("enabled = true\n");
    let vr = mesa.iniciar();
    ate("a imagem no headset", || vr.status() == Status::Showing);
    let quadros = estado().quadros;
    ate("mais quadros", || estado().quadros > quadros + 6);
    assert_eq!(hooks::installed(), 0, "nada entra no DirectX 12");
    let foto = mesa.foto();
    foto.gravar("entrega.png");
    foto.conferir(TAMANHO, [[255, 0, 0]; 4], 0);

    mesa.configurar("enabled = false\n");
    ate("desligar", || vr.status() == Status::Off);
    assert!(!entrega.quer.load(SeqCst), "ninguém mais quer as imagens");
    // A placa termina de ler tudo o que foi emprestado.
    std::thread::sleep(Duration::from_millis(50));
    let usada = *entrega.usada.lock().unwrap();
    // SAFETY: fence viva.
    assert!(usada > 0 && unsafe { entrega.lida.GetCompletedValue() } >= usada);

    // E liga de novo, com a mesma entrega.
    mesa.configurar("enabled = true\n");
    ate("a imagem de volta", || vr.status() == Status::Showing);
    drop(vr);
    mesa.conferir_limpo();
}
