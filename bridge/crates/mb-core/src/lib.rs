//! # mb-core
//!
//! Núcleo do bridge, independente de jogo. Aqui ficam:
//!
//! - a trait [`GameAdapter`] e o [`AdapterRegistry`] (fábricas por id de jogo; quem
//!   registra os adaptadores é o `bridge-app` — o core nunca cita um jogo pelo nome);
//! - a tabela de [capacidades](capability) (operação → capacidade exigida; no protocolo 1.4 o
//!   `control_companion` exige conforme a ação: `equip` → `companion.inventory`, `mine` →
//!   `companion.mine`, as demais → `companion.control`, inclusive a `rename` do protocolo 1.5;
//!   no protocolo 1.6, `craft`/`place` → `companion.craft`, `explore`/`obtain`/`staircase` →
//!   `companion.explore` e a `expression` → `companion.control`; no protocolo 1.7, o
//!   `player_task` exige conforme a ação: `walk`/`mine_block`/`place`/`eat`/`collect` →
//!   `player.autopilot`, `path`/`craft`/`smelt`/`scan` → `player.tasks`, `stop` → uma das duas);
//! - o [`Core`]: sessões `(game, instance_id)`, links por lado, roteamento de comandos
//!   (inclusive com preferência de lado, [`RouteTarget::Prefer`], e a todos os links capazes,
//!   [`RouteTarget::All`], protocolo 1.7), capacidades por link
//!   trocadas em tempo de execução (`CapabilitiesUpdate`, protocolo 1.1, com o evento
//!   `session.capabilities_changed`), correlação de `request_id` com timeout (o `look` ganha o
//!   tempo da mira suave, protocolo 1.3: [`engine::command_timeout_for`]), ping de link;
//! - o [barramento de eventos](events) com filtros do `Events.Subscribe`;
//! - o [armazenamento de estado](state) que junta os `TickSnapshot` (deltas), inclusive os
//!   `EntityState.parameters` do protocolo 1.2 (capacidade `entity.parameters`, evento
//!   `entity.parameters_changed`).
//!
//! Os comandos chegam a um jogo por um [`LinkTransport`]: pode ser uma conexão TCP do
//! Game Link (crate `mb-gamelink`) ou um link em processo ([`InProcessLink`]), usado
//! por adaptadores que simulam um jogo (ex.: o adaptador mock).

pub mod adapter;
pub mod capability;
pub mod engine;
pub mod error;
pub mod events;
pub mod link;
pub mod normalize;
pub mod pending;
pub mod sides;
pub mod state;

pub use crate::adapter::{
    AdapterFactory, AdapterRegistry, GameAdapter, GenericAdapter, RouteTarget,
};
pub use crate::engine::{
    Core, CoreConfig, Dispatch, HEARTBEAT_NONCE_BIT, LinkOpened, VrReceiver, VrRulesHold, VrSeen,
};
pub use crate::error::{CoreError, ErrorKind};
pub use crate::events::{BusEvent, EventBus, EventFilter, Subscription};
pub use crate::link::{ChannelTransport, InProcessLink, LinkClosed, LinkId, LinkTransport};
pub use crate::state::StateStore;

/// Reexporta o crate de protocolo para os adaptadores.
pub use mb_proto as proto;
