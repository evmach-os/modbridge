//! # mb-fsr2
//!
//! Lê o que um jogo entrega ao FSR 2 dele, em Direct3D 12, e deixa outro ampliador fazer o trabalho. **Não conhece nenhum jogo.**
//!
//! ```text
//!  cor + profundidade + movimento + tremor ─► (o do jogo, ou o nosso) ─► a mesma imagem grande do jogo
//! ```
//!
//! - Serve aos jogos que têm o FSR 2 dentro do próprio motor, sem a biblioteca da AMD: os passos são reconhecidos pelos nomes que os
//!   programas trazem, e o que cada um lê, pelas tabelas do Direct3D, anotadas desde o começo.
//! - [`watch`] tem de vir antes de o jogo criar a placa. Sem [`hand_to`], ou quando o nosso não está pronto, vale o do jogo.
//! - [`dlss::draw`] é o DLSS do ModBridge pronto para [`hand_to`].

#![cfg(all(windows, target_arch = "x86_64"))]

pub mod between;
pub mod dlss;
mod feed;
mod hooks;
mod lack;
mod layout;
mod own;
mod passes;
mod programs;
#[cfg(debug_assertions)]
mod proof;
mod uploads;
mod views;

pub use feed::{Frame, Scene, Upscale, count, hand_to};
pub use lack::{tell, told};
pub use passes::Constants;
pub use programs::name_scene;
#[cfg(debug_assertions)]
pub use proof::note;

/// Passa a anotar o que o jogo cria na placa. Quanto antes, melhor. `false` = ele já tinha criado o device.
pub fn watch() -> Result<bool, String> {
    #[cfg(debug_assertions)]
    proof::start();
    hooks::install()
}
