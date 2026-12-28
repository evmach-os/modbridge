//! # mb-loader
//!
//! Base comum do carregador **próprio** usado por Baldur's Gate 3, The Witcher 3 e
//! Cyberpunk 2077. Nada de extenders de terceiros (Script Extender, RED4ext, CET...):
//! o jogo carrega uma proxy DLL nossa (`mb-proxy`), que carrega a DLL do ModBridge (shim +
//! adaptador do jogo), que encontra funções por assinatura de bytes e instala ganchos
//! próprios.
//!
//! - [`pattern_scan`]: busca por assinaturas;
//! - [`classes`]: classes e objetos únicos de um jogo em C++, pelo nome;
//! - [`hooks`]: gancho inline e de tabela virtual (Windows x86-64);
//! - [`memory`]: leitura da memória do jogo que nunca o derruba;
//! - [`offline`]: o jogo só fala com o próprio computador;
//! - [`saves`]: com o mod, os saves ficam numa pasta nossa;
//! - [`reloc`]: cópia do começo de uma função para outro endereço;
//! - [`pe`]: exports, imports e versão de um executável ou DLL;
//! - [`proxy`]: dados da proxy DLL e aviso de proxies de outros mods;
//! - [`filelog`]: log em arquivo, ao lado do jogo.
//!
//! Nada aqui conhece um jogo específico.

pub mod classes;
#[cfg(windows)]
pub mod filelog;
pub mod home;
pub mod hooks;
pub mod memory;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod offline;
pub mod pattern_scan;
pub mod pe;
pub mod proxy;
pub mod reloc;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod saves;
#[cfg(all(windows, target_arch = "x86_64"))]
mod win;

pub use pattern_scan::{Pattern, PatternError, ScanError};
