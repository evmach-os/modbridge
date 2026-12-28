//! # mb-adapter-cyberpunk
//!
//! O lado do bridge do Cyberpunk 2077. A DLL que roda dentro do jogo é o crate `mb-cyberpunk-dll` (pasta `dll/`).
//! Ver `README.md`.

use std::sync::Arc;

use async_trait::async_trait;
use mb_core::{GameAdapter, RouteTarget};
use mb_proto::v1::command::Op;

/// ID do jogo (igual ao `Hello.game` da DLL).
pub const GAME_ID: &str = "cyberpunk";

// TODO(fase-11, cyberpunk): npc.animation (as animações do jogo são por cenário e por esqueleto, sem um nome geral que
// toque em qualquer personagem) e player.use_item, player.jump e player.movement (o caminho seguro é o comando do jogador,
// que hoje é da entrada do VR).
/// O que a DLL anuncia. Com ela desconectada, o bridge responde "indisponível" em vez de "não existe".
pub const CAPABILITIES: &[&str] = &[
    "player.query",
    "npc.query",
    "world.spawn",
    "world.despawn",
    "npc.move_to",
    "npc.follow",
    "npc.look_at",
    "npc.attack",
    "npc.say",
    "companion.spawn",
    "companion.control",
    "player.teleport",
    "player.inventory",
    "player.equip",
    "vr.status",
    "vr.pose",
    "vr.input",
    "vr.haptics",
    "vr.gesture",
    "vr.rules",
    // Só com o `coop.toml` ligado.
    "world.query",
    "world.objects",
    "player.chat",
    "coop.pose",
    "coop.puppet",
    "coop.combat",
];

/// Adaptador de Cyberpunk 2077.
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
    fn routes_everything_to_the_dll() {
        let a = CyberpunkAdapter;
        assert_eq!(a.game(), "cyberpunk");
        assert!(a.capabilities().contains(&"player.query"));
        assert_eq!(
            a.route(&Op::GetPlayers(Default::default())),
            RouteTarget::Any
        );
    }
}
