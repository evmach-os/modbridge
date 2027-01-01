//! # mb-d3d11
//!
//! Um jogo em DirectX 11 no monitor: DLSS, quadros gerados e baixa latência ([`service`]), com a imagem entregue à geração, que é em
//! DirectX 12 ([`feed`]). Para conhecer um jogo novo: cada quadro mostrado ([`present`]), a imagem na memória ([`picture`]) e como o
//! quadro é feito ([`trace`]). Avisos de texto na tela: [`notice`]. Nada aqui conhece um jogo.

#![cfg(windows)]

pub mod feed;
pub mod full;
mod grow;
pub mod headset;
pub mod notice;
pub mod picture;
pub mod present;
#[cfg(debug_assertions)]
pub mod probe;
pub mod service;
pub mod targets;
pub mod trace;
mod views;
