//! # mb-loader
//!
//! Base comum do carregador **próprio** usado por Baldur's Gate 3, The Witcher 3 e
//! Cyberpunk 2077. Nada de extenders de terceiros (Script Extender, RED4ext, CET...):
//! o jogo carrega uma proxy DLL nossa (`mb-proxy`), que carrega a DLL do ModBridge (shim +
//! adaptador do jogo), que encontra funções por assinatura de bytes e instala ganchos
//! próprios.
//!
//! - [`pattern_scan`]: busca por assinaturas;
//! - [`choices`]: as escolhas do jogo na tela Jogar;
//! - [`classes`]: classes e objetos únicos de um jogo em C++, pelo nome;
//! - [`cost`]: quanto tempo do jogo cada gancho nosso gasta por quadro;
//! - [`crash`]: só nos testes, um despejo mínimo no lugar do relator de erros do jogo;
//! - [`fault`]: no registro detalhado, onde o jogo falhou e quem chamava quem;
//! - [`fake`]: uma memória de mentira, para testes;
//! - [`frame`]: a fila do que só pode rodar dentro de um quadro do jogo;
//! - [`who`]: só para testes, quem chamou uma função e quem grava num endereço;
//! - [`hang`]: se o jogo parar de fazer quadros, anota onde cada thread parou;
//! - [`hooks`]: gancho inline e de tabela virtual (Windows, 32 e 64 bits);
//! - [`imports`]: troca de uma função que o jogo importa;
//! - [`keys`]: uma tecla, com o jogo na frente;
//! - [`memory`]: leitura da memória do jogo que nunca o derruba;
//! - [`mouse`]: um mouse que só o jogo vê;
//! - [`offline`]: o jogo só fala com o próprio computador;
//! - [`saves`]: com o mod, os saves ficam numa pasta nossa;
//! - [`steam_saves`]: o mesmo, para o jogo que grava pela nuvem da Steam;
//! - [`steam_saves_16`]: o mesmo, para a versão da nuvem dos jogos mais novos, que não esperam a gravação;
//! - [`pad`]: o controle que o jogo lê pelo Windows, com o nosso por cima;
//! - [`reloc`]: cópia do começo de uma função para outro endereço;
//! - [`pe`]: exports, imports e versão de um executável ou DLL;
//! - [`proxy`]: dados da proxy DLL e aviso de proxies de outros mods;
//! - [`filelog`]: log em arquivo, ao lado do jogo.
//!
//! Nada aqui conhece um jogo específico.

pub mod choices;
pub mod classes;
mod cloud_files;
#[cfg(all(windows, any(target_arch = "x86_64", target_arch = "x86")))]
pub mod confine;
pub mod cost;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod crash;
pub mod fake;
#[cfg(all(windows, any(target_arch = "x86_64", target_arch = "x86")))]
pub mod fault;
#[cfg(windows)]
pub mod filelog;
pub mod frame;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod hang;
pub mod home;
pub mod hooks;
#[cfg(all(windows, any(target_arch = "x86_64", target_arch = "x86")))]
pub mod imports;
#[cfg(windows)]
pub mod keys;
pub mod laps;
pub mod later;
pub mod memory;
#[cfg(all(windows, any(target_arch = "x86_64", target_arch = "x86")))]
pub mod mouse;
#[cfg(all(windows, any(target_arch = "x86_64", target_arch = "x86")))]
pub mod offline;
pub mod pad;
pub mod pattern_scan;
pub mod pe;
pub mod proxy;
#[cfg(all(windows, any(target_arch = "x86_64", target_arch = "x86")))]
pub mod quiet;
pub mod reloc;
#[cfg(all(windows, any(target_arch = "x86_64", target_arch = "x86")))]
pub mod saves;
#[cfg(all(windows, any(target_arch = "x86_64", target_arch = "x86")))]
pub mod steam_saves;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod steam_saves_16;
#[cfg(all(windows, target_arch = "x86_64"))]
pub mod who;
#[cfg(all(windows, any(target_arch = "x86_64", target_arch = "x86")))]
mod win;

pub use pattern_scan::{Pattern, PatternError, ScanError};
