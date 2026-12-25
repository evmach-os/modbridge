//! # mb-loader
//!
//! Base comum do carregador **próprio** usado por Baldur's Gate 3, The Witcher 3 e
//! Cyberpunk 2077. Nada de extenders de terceiros (Script Extender, RED4ext, CET...):
//! o jogo carrega uma proxy DLL nossa, que carrega a DLL do ModBridge (shim +
//! adaptador do jogo), que encontra funções por assinatura de bytes e instala hooks
//! próprios.
//!
//! Estado: esqueleto (fase 0). O [`pattern_scan`] já é real e testado; [`proxy`] e
//! [`hooks`] têm os tipos e os pontos de extensão documentados.
//!
//! TODO(fase-8, comum): implementar a proxy DLL (cdylib) e os hooks inline x86-64.

pub mod hooks;
pub mod pattern_scan;
pub mod proxy;

pub use pattern_scan::{Pattern, PatternError, ScanError};
