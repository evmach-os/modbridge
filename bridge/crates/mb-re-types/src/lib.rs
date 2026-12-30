//! # mb-re-types
//!
//! A RE Engine, dos Resident Evil novos, leva dentro do executável um banco com todos os tipos, funções e campos do jogo, com os
//! nomes. Este crate o lê e chama as funções pelo nome. **Não conhece nenhum jogo.**
//!
//! - [`db`]: o banco: achar um tipo, uma função e um campo;
//! - [`engine`]: onde o motor guarda o que é preciso para chamar as funções dele;
//! - [`stages`]: as etapas de cada quadro, e como entrar antes e depois de uma.
//! - [`camera`]: a câmera que o jogo está mostrando;
//! - [`joints`]: as juntas de um corpo;
//! - [`layers`]: os movimentos de um corpo: ler, contar num texto curto e tocar em outro;
//! - [`object`]: chamar uma função pelo nome, e ler um texto, uma lista e a classe de um objeto;
//! - [`rate`]: o limite de quadros do jogo, mais alto enquanto o mundo está em 3D;
//! - [`virtuals`]: trocar uma função virtual de uma classe;
//! - [`words`]: textos novos, e a classe de um nome.
//!
//! Hoje só a versão 71 do banco, a do Resident Evil 4. As outras são recusadas.
//!
//! Nada aqui muda o código do jogo: as etapas são trocadas numa lista que o motor guarda em dados. Assim a conferência que ele faz do
//! próprio código não vê nada.
//!
//! O formato foi estudado com a ajuda do REFramework, de praydog (licença MIT). O código é nosso.

#[cfg(all(windows, target_arch = "x86_64", debug_assertions))]
pub mod ask;
#[cfg(all(windows, target_arch = "x86_64"))]
mod beat;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod blend;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod camera;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod cost;
pub mod db;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod engine;
pub mod find;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod joints;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod layers;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod list;
pub mod morphs;
pub mod name;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod object;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod rate;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod stages;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod virtuals;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod words;
