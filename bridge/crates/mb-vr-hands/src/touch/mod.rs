//! Tocar com o dedo uma tela que está no mundo do jogo.
//!
//! O jogo entrega onde a tela está e em que ponto dela um raio cai; daqui saem o aperto e o arrasto.
//!
//! - [`glass`]: do dedo no mundo ao ponto na tela;
//! - [`finger`]: apertar, soltar e arrastar;
//! - [`tip`]: onde está a ponta do indicador;
//! - [`meter`]: quanto tempo isto toma de cada quadro.

pub mod finger;
pub mod glass;
pub mod meter;
pub mod tip;
