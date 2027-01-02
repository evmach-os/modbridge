//! # mb-vr-d3d12
//!
//! Leva a imagem de um jogo em Direct3D 12 para o headset, numa **tela virtual** ou nos **dois olhos**, de dentro do
//! processo do jogo.
//! **Não conhece nenhum jogo:** quem usa entrega só o caminho do `vr.toml` e um lugar para o log.
//!
//! | Módulo | Conteúdo |
//! | --- | --- |
//! | [`config`] | o `vr.toml` (chaves no README) |
//! | [`control`] | liga e desliga, pelos atalhos ou pelo arquivo |
//! | [`hotkeys`] | F8 + T, F8 + V e F8 |
//! | [`session`] | a thread de VR, no ritmo do headset |
//! | `monitor` | sem headset: a baixa latência e os quadros gerados no monitor |
//! | [`hooks`] | ganchos do DXGI e do D3D12 |
//! | [`capture`] | cópia da imagem do jogo no `Present` |
//! | [`color`], [`painter`] | conversão de cor e desenho na imagem do headset |
//! | [`stereo`] | o que cada olho recebe |
//! | [`cadence`] | o tempo dos quadros novos do jogo: percentil 99,9 e a parte abaixo de 20 ms |
//! | [`screen`] | posição, tamanho e curva da tela |
//!
//! Desligado (o padrão), não há gancho nem runtime OpenXR carregado. A DLL que contém este crate não pode ser
//! descarregada depois de o VR ter sido ligado uma vez.

#[cfg(all(test, windows, target_arch = "x86_64"))]
#[path = "../../mb-vr/examples/vr-teste/gpu.rs"]
#[allow(dead_code)]
mod gpu_de_teste;

/// Um teste da placa por vez. Defeito da placa por software do Windows (`d3d10warp.dll` 10.0.26100.10248), e não nosso: dois
/// desenhos enviados ao mesmo tempo, com um shader mais longo, derrubam uma thread interna dela. Acontece sem nada deste crate
/// (49 de 300; um por vez, 0 de 300). Numa placa de verdade, nunca.
#[cfg(all(test, windows, target_arch = "x86_64"))]
pub(crate) fn um_por_vez() -> std::sync::MutexGuard<'static, ()> {
    static UM: std::sync::Mutex<()> = std::sync::Mutex::new(());
    UM.lock().unwrap_or_else(std::sync::PoisonError::into_inner)
}

pub mod config;
pub mod screen;

#[cfg(all(windows, target_arch = "x86_64"))]
mod ahead;
mod aim;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod beam;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod begin;
#[cfg(all(windows, target_arch = "x86_64"))]
mod board;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod cadence;
#[cfg(windows)]
use mb_menu::canvas;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod capture;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod color;
mod comfort;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod control;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod fit;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod flat;
#[cfg(all(windows, target_arch = "x86_64"))]
mod gpu;
#[cfg(all(windows, target_arch = "x86_64"))]
mod guest;
mod halfway;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod hooks;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod hotkeys;
#[cfg(all(windows, target_arch = "x86_64"))]
mod intel;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod keep;
#[cfg(all(windows, target_arch = "x86_64"))]
mod layer;
pub mod lost;
#[cfg(all(windows, target_arch = "x86_64"))]
mod monitor;
#[cfg(all(windows, target_arch = "x86_64"))]
mod news;
#[cfg(windows)]
pub mod notice;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod one_eye;
#[cfg(all(windows, target_arch = "x86_64"))]
mod over;
pub mod pace;
#[cfg(windows)]
mod painter;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod panel;
#[cfg(all(windows, target_arch = "x86_64"))]
mod rebuild;
#[cfg_attr(not(windows), allow(dead_code))]
pub mod scope;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod session;
#[cfg(all(windows, target_arch = "x86_64"))]
mod settle;
#[cfg(all(windows, target_arch = "x86_64"))]
mod sheet;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod source;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod stereo;
#[cfg(all(windows, target_arch = "x86_64", debug_assertions))]
pub mod tape;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod two_eyes;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod whole;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod window;
#[cfg(all(windows, target_arch = "x86_64"))]
pub use gpu::wait;
#[cfg(windows)]
pub use window::Window;

pub mod bars;
pub mod style;
pub mod wrist;

#[cfg(all(windows, target_arch = "x86_64"))]
pub use config::{HoldWeapon, Reload, Walk};
#[cfg(all(windows, target_arch = "x86_64"))]
pub use control::{Options, Vr, start};
#[cfg(all(windows, target_arch = "x86_64"))]
#[cfg(debug_assertions)]
pub use halfway::SHOWN;
#[cfg(all(windows, target_arch = "x86_64"))]
pub use hotkeys::Command;
#[cfg(all(windows, target_arch = "x86_64"))]
pub use panel::Offer;
/// A lente da imagem de que saem os dois olhos.
pub use rebuild::lens_for;

use std::sync::Arc;

/// Para onde vão as linhas de log. Poucas: ligar, desligar, falhas e um resumo por minuto.
#[derive(Clone)]
pub struct Log(Arc<dyn Fn(&str) + Send + Sync>);

impl Log {
    pub fn new(write: impl Fn(&str) + Send + Sync + 'static) -> Self {
        Self(Arc::new(write))
    }

    pub fn line(&self, text: impl AsRef<str>) {
        (self.0)(text.as_ref());
    }
}

/// Como conectar ao runtime OpenXR.
#[cfg(all(windows, target_arch = "x86_64"))]
pub type Connect = Arc<dyn Fn() -> mb_vr::Result<mb_vr::openxr::OpenXrRuntime> + Send + Sync>;

/// O que está no headset.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Active {
    #[default]
    Off,
    /// O jogo numa tela parada.
    Screen,
    /// A câmera do jogo segue a cabeça.
    Vr,
}

/// Quem quer saber quando isso muda.
pub type OnChange = Arc<dyn Fn(Active) + Send + Sync>;

/// Quando o jogo leu a cabeça com que fez a imagem que está mostrando, se for possível saber.
pub type ImageRead = Arc<dyn Fn() -> Option<std::time::Instant> + Send + Sync>;

/// O olhar (de `mb_vr::head::SLOT`) com que o jogo fez a imagem que está mostrando, se for possível saber.
pub type ImageHead = Arc<dyn Fn() -> Option<mb_vr::math::Pose> + Send + Sync>;

/// Onde o jogo põe a pessoa parada: a posição e a rotação da câmera **sem** a cabeça, em metros. Só muda quando ela anda ou
/// gira pelos controles. `None` = agora não.
pub type Ground = Arc<dyn Fn() -> Option<mb_vr::math::Pose> + Send + Sync>;
/// A pessoa quer quadros entre os do jogo? Perguntada a cada quadro do headset, na thread de VR.
#[cfg(all(windows, target_arch = "x86_64"))]
pub type MoreFrames = Arc<dyn Fn() -> bool + Send + Sync>;

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Status {
    Off,
    /// Conectando, ou esperando a primeira imagem do jogo.
    Starting,
    /// Sem headset, ou depois de uma queda: tenta de novo sozinho.
    Waiting(String),
    /// Sessão aberta, com o headset fora da cabeça.
    Asleep,
    Showing,
    /// Não volta sozinho: desligar e ligar.
    Failed(String),
}
