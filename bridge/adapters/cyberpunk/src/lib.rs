//! # mb-adapter-cyberpunk
//!
//! Adaptador de Cyberpunk 2077 — **stub** (fase 0): declara zero capacidades.
//!
//! Abordagem (só código próprio — sem RED4ext, red4ext-rs, redscript nem Cyber Engine
//! Tweaks): uma DLL própria em Rust, carregada por proxy DLL própria (`mb-loader`), que
//! acessa o RTTI da REDengine 4 diretamente (registro de tipos localizado por
//! assinatura de bytes). Ver `README.md`.
//!
//! Este crate também será compilado dentro da DLL do jogo (shim + adaptador num só
//! binário): TODO(fase-8, comum): integrar com o `mb-loader` (proxy DLL, pattern scan
//! e hooks compartilhados pelos três jogos).
//!
//! TODO(fase-11, cyberpunk): localizar o registro de tipos do RTTI.
//! TODO(fase-11, cyberpunk): ler player e NPCs.
//! TODO(fase-11, cyberpunk): spawn de NPC e animações.
//! TODO(fase-11, cyberpunk): preencher a tabela de capacidades do adaptador e escrever
//! um teste de fumaça que conecta, faz `Hello` e lista o player.

use std::sync::Arc;

use async_trait::async_trait;
use mb_core::{GameAdapter, RouteTarget};
use mb_proto::v1::command::Op;

/// ID do jogo (igual ao `Hello.game` da DLL).
pub const GAME_ID: &str = "cyberpunk";

/// Capacidades do adaptador.
///
/// TODO(fase-11, cyberpunk): preencher conforme o acesso via RTTI for implementado
/// (começar por `player.query`, `npc.query`).
pub const CAPABILITIES: &[&str] = &[];

/// Adaptador (stub) de Cyberpunk 2077.
#[derive(Debug, Default, Clone, Copy)]
pub struct CyberpunkAdapter;

#[async_trait]
impl GameAdapter for CyberpunkAdapter {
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
    Arc::new(CyberpunkAdapter)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn stub_declares_zero_capabilities() {
        let a = CyberpunkAdapter;
        assert_eq!(a.game(), "cyberpunk");
        assert!(a.capabilities().is_empty());
        assert_eq!(a.route(&Op::GetPlayers(Default::default())), RouteTarget::Any);
    }

    // TODO(fase-11, cyberpunk): teste de fumaça — conectar ao jogo pela DLL, fazer
    // `Hello` e listar o player via `Player.GetPlayers`.
}
