//! # mb-vr
//!
//! Sessão de VR por OpenXR, com Direct3D 12. **Não conhece nenhum jogo**: o adaptador entrega o
//! device e a fila do jogo, desenha os olhos e decide o que as mãos fazem.
//!
//! | Módulo | Conteúdo |
//! | --- | --- |
//! | [`session`] | estados, ciclo do quadro, imagens dos olhos, camadas, recentralizar |
//! | [`openxr`] | o runtime de verdade (só Windows), com o loader da Khronos embutido |
//! | [`fake`] | runtime falso, para testar sem headset |
//! | [`runtime`] | o que a sessão espera de um runtime |
//! | [`math`], [`coords`], [`origin`] | projeção, poses, eixos do motor, postura |
//! | [`lens`] | lentes do headset nos números de uma câmera de jogo |
//! | [`camera`], [`history`] | a câmera do jogo com a cabeça, e com que cabeça cada imagem foi feita |
//! | [`hud`], [`pairs`] | o HUD num painel diante dos olhos, e de que quadro ele é |
//! | [`gesture`] | velocidade da mão, zonas e segurar para acionar |
//! | [`head`] | a cabeça e os olhos do usuário para a câmera de um jogo |
//! | [`hands`] | as mãos para o jogo e a vibração de volta |
//! | [`body`] | o corpo da pessoa, pelo headset ou por rastreadores |
//! | [`png`] | gravar uma imagem em PNG |

pub mod body;
pub mod camera;
pub mod coords;
pub mod error;
pub mod fake;
pub mod gesture;
pub mod hands;
pub mod head;
pub mod history;
pub mod hud;
pub mod lens;
pub mod math;
#[cfg(windows)]
pub mod openxr;
pub mod origin;
pub mod pairs;
pub mod png;
pub mod runtime;
pub mod session;

pub use error::{Result, VrError};
pub use runtime::{
    Alpha, Backend, Eye, Hand, HandInput, InputState, QuadSpace, Runtime, RuntimeInfo, Texture,
    Vibration, View,
};
pub use session::{EndReason, Frame, Layer, Phase, QuadId, SessionConfig, TargetImage, VrSession};
