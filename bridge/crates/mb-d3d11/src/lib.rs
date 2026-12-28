//! # mb-d3d11
//!
//! Acompanha a imagem de um jogo em DirectX 11: avisa a cada quadro mostrado ([`present`]) e copia a imagem para a memória
//! ([`picture`]). Nada aqui conhece um jogo.

#![cfg(windows)]

pub mod picture;
pub mod present;
