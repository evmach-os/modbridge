//! # mb-adapter-darksouls3
//!
//! O lado do bridge do Dark Souls III. A DLL que roda dentro do jogo é o crate `mb-darksouls3-dll` (pasta `dll/`).

use std::sync::Arc;

use async_trait::async_trait;
use mb_core::{GameAdapter, RouteTarget};
use mb_proto::v1::command::Op;

/// ID do jogo (igual ao `Hello.game` da DLL).
pub const GAME_ID: &str = "darksouls3";

/// O que a DLL anuncia. Com ela desconectada, o bridge responde "indisponível" em vez de "não existe".
///
/// TODO(fase-12, darksouls3): preencher conforme a DLL ler e agir no jogo.
pub const CAPABILITIES: &[&str] = &[];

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
