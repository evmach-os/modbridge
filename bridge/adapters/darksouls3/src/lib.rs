//! # mb-adapter-darksouls3
//!
//! O lado do bridge do Dark Souls III. A DLL que roda dentro do jogo é o crate `mb-darksouls3-dll` (pasta `dll/`).

use std::sync::Arc;

use async_trait::async_trait;
use mb_core::capability::names;
use mb_core::{GameAdapter, RouteTarget};
use mb_proto::v1::command::Op;

/// ID do jogo (igual ao `Hello.game` da DLL).
pub const GAME_ID: &str = "darksouls3";

/// O que a DLL anuncia. Com ela desconectada, o bridge responde "indisponível" em vez de "não existe".
pub const CAPABILITIES: &[&str] = &[
    names::PLAYER_QUERY,
    names::PLAYER_INVENTORY,
    names::PLAYER_EQUIP,
    names::PLAYER_MOVEMENT,
    names::PLAYER_LOOK,
    names::PLAYER_JUMP,
    names::PLAYER_ATTACK,
    names::PLAYER_USE_ITEM,
    names::PLAYER_TELEPORT,
    names::PLAYER_CHAT,
    names::NPC_QUERY,
    names::NPC_MOVE_TO,
    names::NPC_FOLLOW,
    names::NPC_ATTACK,
    names::NPC_LOOK_AT,
    names::NPC_ANIMATION,
    names::NPC_SAY,
    names::WORLD_QUERY,
    names::ENTITY_PARAMETERS,
    names::EVENTS_ENTITY,
    names::EVENTS_QUEST,
    names::EVENTS_LOCATION,
    names::COOP_POSE,
    names::COOP_PUPPET,
    names::COOP_COMBAT,
    names::COOP_PROGRESS,
    names::COOP_INVITE,
];

/// Adaptador de Dark Souls III.
#[derive(Debug, Default, Clone, Copy)]
pub struct DarkSouls3Adapter;

#[async_trait]
impl GameAdapter for DarkSouls3Adapter {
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
    Arc::new(DarkSouls3Adapter)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn routes_everything_to_the_dll() {
        let a = DarkSouls3Adapter;
        assert_eq!(a.game(), "darksouls3");
        assert_eq!(
            a.route(&Op::GetPlayers(Default::default())),
            RouteTarget::Any
        );
    }
}
