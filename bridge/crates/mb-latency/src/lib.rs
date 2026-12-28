//! # mb-latency
//!
//! A baixa latência do ModBridge: segura o começo de cada quadro até pouco antes de a placa precisar dele. O jogo lê os comandos mais tarde,
//! e eles aparecem mais cedo. O jogo não precisa ter Reflex. **Não conhece nenhum jogo.** Direct3D 11 e 12.
//!
//! ```text
//!  começo do quadro ─► begin (espera) ─► comandos, jogo, desenho ─► before_present ─► Present
//! ```
//!
//! - Numa placa NVIDIA quem espera é o driver ([`driver`]). Nas outras, a conta é nossa ([`queue`]).
//! - Se o jogo tem o Reflex dele, os dois nunca valem juntos: quem usa retém os pedidos do jogo enquanto a nossa estiver ligada.

#![cfg(all(windows, target_arch = "x86_64"))]

pub mod driver;
pub mod own;
pub mod queue;
pub mod service;

use windows::Win32::Graphics::Direct3D11::ID3D11Device;
use windows::Win32::Graphics::Direct3D12::{ID3D12CommandQueue, ID3D12Device};
use windows::core::{IUnknown, Interface, Result};

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Mode {
    Off,
    On,
    /// E pede à placa a frequência máxima. Só muda algo quando quem segura o jogo é o processador.
    Boost,
}

/// Por onde o jogo desenha.
#[derive(Clone, PartialEq, Eq)]
pub enum Gpu {
    D3d11(ID3D11Device),
    /// A fila que apresenta.
    D3d12(ID3D12Device, ID3D12CommandQueue),
}

impl Gpu {
    fn device(&self) -> Result<IUnknown> {
        match self {
            Self::D3d11(d) => d.cast(),
            Self::D3d12(d, _) => d.cast(),
        }
    }
}
