//! # mb-adapter-bg3
//!
//! Adaptador de Baldur's Gate 3 — **stub** (fase 0): declara zero capacidades.
//!
//! Abordagem (só código próprio, sem Script Extender nem outro extender de terceiros):
//! uma DLL própria em Rust, carregada por uma proxy DLL própria (`mb-loader`), que se
//! conecta ao Osiris (motor de scripts de história do jogo) e às estruturas de
//! entidade. Templates de personagem para o companheiro vêm do Larian Toolkit
//! (ferramenta oficial). Ver `README.md`.
//!
//! Este crate também será compilado dentro da DLL do jogo (shim + adaptador num só
//! binário): TODO(fase-8, comum): integrar com o `mb-loader` (proxy DLL, pattern scan
//! e hooks compartilhados pelos três jogos).
//!
//! TODO(fase-9, bg3): mapear personagens, status e eventos do Osiris para `Npc` e
//! `Events`.
//! TODO(fase-9, bg3): NPC novo a partir de templates do Larian Toolkit para
//! `Companion`.
//! TODO(fase-9, bg3): preencher a tabela de capacidades do adaptador e escrever um
//! teste de fumaça que conecta, faz `Hello` e lista o player.

use std::sync::Arc;

use async_trait::async_trait;
use mb_core::{GameAdapter, RouteTarget};
use mb_proto::v1::command::Op;

/// ID do jogo (igual ao `Hello.game` da DLL).
pub const GAME_ID: &str = "bg3";

/// Capacidades do adaptador.
///
/// TODO(fase-9, bg3): preencher conforme as funções forem implementadas na DLL
/// (começar por `player.query`, `npc.query`, `events.entity`).
pub const CAPABILITIES: &[&str] = &[];

/// Adaptador (stub) de Baldur's Gate 3.
#[derive(Debug, Default, Clone, Copy)]
pub struct Bg3Adapter;

#[async_trait]
impl GameAdapter for Bg3Adapter {
    fn game(&self) -> &str {
        GAME_ID
    }

    fn capabilities(&self) -> &'static [&'static str] {
        CAPABILITIES
    }

    /// BG3 terá uma única conexão (a DLL é shim e adaptador ao mesmo tempo).
    fn route(&self, _op: &Op) -> RouteTarget {
        RouteTarget::Any
    }
}

/// Fábrica para o `AdapterRegistry`.
pub fn factory() -> Arc<dyn GameAdapter> {
    Arc::new(Bg3Adapter)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn stub_declares_zero_capabilities() {
        let a = Bg3Adapter;
        assert_eq!(a.game(), "bg3");
        assert!(a.capabilities().is_empty());
        assert_eq!(
            a.route(&Op::GetPlayers(Default::default())),
            RouteTarget::Any
        );
    }

    // TODO(fase-9, bg3): teste de fumaça — conectar ao jogo pela DLL, fazer `Hello`
    // e listar o player via `Player.GetPlayers`.
}
