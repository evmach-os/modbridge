//! # mb-adapter-re4
//!
//! O lado do bridge do Resident Evil 4 (remake). A DLL que roda dentro do jogo é o crate `mb-re4-dll` (pasta `dll/`).

use std::sync::Arc;

use async_trait::async_trait;
use mb_core::capability::names;
use mb_core::{GameAdapter, RouteTarget};
use mb_proto::v1::command::Op;

/// ID do jogo (igual ao `Hello.game` da DLL).
pub const GAME_ID: &str = "re4";

/// O que a DLL anuncia. Com ela desconectada, o bridge responde "indisponível" em vez de "não existe".
pub const CAPABILITIES: &[&str] = &[
    names::PLAYER_QUERY,
    names::PLAYER_INVENTORY,
    names::PLAYER_EQUIP,
    names::PLAYER_TELEPORT,
    names::NPC_QUERY,
    names::NPC_MOVE_TO,
    names::NPC_ATTACK,
    names::WORLD_QUERY,
    names::WORLD_SPAWN,
    names::WORLD_DESPAWN,
    names::ENTITY_PARAMETERS,
    names::EVENTS_ENTITY,
];

/// Adaptador de Resident Evil 4 (remake).
#[derive(Debug, Default, Clone, Copy)]
pub struct Re4Adapter;

#[async_trait]
impl GameAdapter for Re4Adapter {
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
    Arc::new(Re4Adapter)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn routes_everything_to_the_dll() {
        let a = Re4Adapter;
        assert_eq!(a.game(), "re4");
        assert_eq!(
            a.route(&Op::GetPlayers(Default::default())),
            RouteTarget::Any
        );
    }
}
