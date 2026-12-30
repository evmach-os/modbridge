//! # mb-d3d9
//!
//! Um jogo em DirectX 9, por dentro. Ele pede o DirectX 9 e recebe o 9Ex ([`device`]), que divide imagens com outros programas e com o
//! DirectX 11: é por aí que passam o DLSS e a geração de quadros. O 9Ex não tem a memória gerenciada do 9; trocamos o pedido pela que
//! ele tem no lugar. A tela cheia vira uma janela sem borda do tamanho do monitor. [`picture`] traz a imagem para a memória, e
//! [`mark`] põe nela a marca de mira, e [`menu`], o menu do ModBridge.
//!
//! [`send`] entrega cada quadro ao programa de 64 bits que faz o DLSS e os quadros gerados, pelo caminho de [`link`]. Quando ele precisa
//! da cena, [`scene`] separa o HUD, abre a profundidade à leitura e descobre a lente. Nada aqui conhece um jogo.

#![cfg(all(windows, any(target_arch = "x86_64", target_arch = "x86")))]

pub mod device;
pub mod link;
pub mod mark;
pub mod menu;
pub mod picture;
pub mod scene;
pub mod send;
#[cfg(debug_assertions)]
pub mod trace;
