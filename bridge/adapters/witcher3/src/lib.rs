//! # mb-adapter-witcher3
//!
//! Adaptador de The Witcher 3 — **stub** (fase 0): declara zero capacidades.
//!
//! Abordagem (só código próprio, sem extenders de terceiros): WitcherScript próprio
//! (`.ws`, compilado pelo próprio jogo) para a lógica dentro do motor, mais uma DLL
//! própria em Rust, carregada por proxy DLL própria (`mb-loader`), para rede e hooks.
//! A DLL expõe funções nativas ao WitcherScript. Conteúdo com o REDkit (oficial).
//! Ver `README.md`.
//!
//! Este crate também será compilado dentro da DLL do jogo (shim + adaptador num só
//! binário): TODO(fase-8, comum): integrar com o `mb-loader` (proxy DLL, pattern scan
//! e hooks compartilhados pelos três jogos).
//!
//! TODO(fase-10, witcher3): funções nativas expostas ao WitcherScript pela DLL.
//! TODO(fase-10, witcher3): mapear NPCs, IA e animações.
//! TODO(fase-10, witcher3): preencher a tabela de capacidades do adaptador e escrever
//! um teste de fumaça que conecta, faz `Hello` e lista o player.

use std::sync::Arc;

use async_trait::async_trait;
use mb_core::{GameAdapter, RouteTarget};
use mb_proto::v1::command::Op;

/// ID do jogo (igual ao `Hello.game` da DLL).
pub const GAME_ID: &str = "witcher3";

/// Capacidades do adaptador.
///
/// TODO(fase-10, witcher3): preencher conforme as funções nativas forem expostas ao
/// WitcherScript (começar por `player.query`, `npc.query`, `events.entity`).
pub const CAPABILITIES: &[&str] = &[];

/// Adaptador (stub) de The Witcher 3.
#[derive(Debug, Default, Clone, Copy)]
pub struct Witcher3Adapter;

#[async_trait]
impl GameAdapter for Witcher3Adapter {
    fn game(&self) -> &str {
        GAME_ID
    }

    fn capabilities(&self) -> &'static [&'static str] {
        CAPABILITIES
    }

    /// Uma única conexão (a DLL é shim e adaptador ao mesmo tempo).
    fn route(&self, _op: &Op) -> RouteTarget {
        RouteTarget::Any
    }
}

/// Fábrica para o `AdapterRegistry`.
pub fn factory() -> Arc<dyn GameAdapter> {
    Arc::new(Witcher3Adapter)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn stub_declares_zero_capabilities() {
        let a = Witcher3Adapter;
        assert_eq!(a.game(), "witcher3");
        assert!(a.capabilities().is_empty());
        assert_eq!(
            a.route(&Op::GetPlayers(Default::default())),
            RouteTarget::Any
        );
    }

    // TODO(fase-10, witcher3): teste de fumaça — conectar ao jogo pela DLL, fazer
    // `Hello` e listar o player via `Player.GetPlayers`.
}
