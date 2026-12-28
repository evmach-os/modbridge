//! # mb-proto
//!
//! Código gerado a partir de `proto/modbridge/v1/*.proto` (mensagens prost, clientes e
//! servidores tonic) mais utilitários pequenos para montar mensagens comuns
//! ([`Value`](v1::Value), [`Vec3`](v1::Vec3), [`EntityRef`](v1::EntityRef)...).
//!
//! O módulo [`v1`] reexporta o pacote protobuf `modbridge.v1`.

/// Pacote protobuf `modbridge.v1` (gerado no build).
pub mod v1 {
    #![allow(clippy::all, clippy::pedantic, missing_docs)]
    #![allow(rustdoc::all)]
    tonic::include_proto!("modbridge.v1");
}

pub mod math;
pub mod time;
pub mod value;

pub use value::data;

/// Versão maior do protocolo (mudanças incompatíveis sobem este número).
pub const PROTOCOL_MAJOR: u32 = 1;
/// Versão menor do protocolo.
///
/// 1.1 (aditivo, CONTRACTS §13.1): `ShimMessage.capabilities` (`CapabilitiesUpdate`), o evento
/// `session.capabilities_changed` e o roteamento com preferência de lado.
///
/// 1.2 (aditivo, CONTRACTS §14.1): `EntityState.parameters` (parâmetros ajustáveis da entidade),
/// `World.SetEntityParameters` / `Command.set_entity_parameters`, a capacidade
/// `entity.parameters` e o evento `entity.parameters_changed`.
///
/// 1.3 (aditivo): inventário do protagonista (`Player.GetInventory` / `SelectSlot` /
/// `SwapHands`, `Command.get_inventory` / `select_slot` / `swap_hands`,
/// `CommandResult.inventory`, capacidades `player.inventory` e `player.equip`) e a mira suave
/// (`LookRequest.duration_ms`, opcional).
///
/// 1.4 (aditivo): equipamento, inventário e mineração do companheiro
/// (`Companion.GetCompanionInventory` / `Command.get_companion_inventory`, com o resultado no
/// mesmo `CommandResult.inventory`; ações `equip` e `mine` do `ControlCompanionRequest`;
/// capacidades `companion.inventory` e `companion.mine`; evento `companion.item_received` e
/// `companion.action_finished` com `action = "mine"`).
///
/// 1.5 (aditivo): nome do companheiro (ação `rename` do `ControlCompanionRequest`, com
/// `CompanionRename`; exige `companion.control`; vazio tira o nome visível).
///
/// 1.6 (aditivo): parceiro autônomo e aparência — ações `craft`, `place`, `explore`, `obtain`,
/// `staircase` e `expression` do `ControlCompanionRequest` (`CompanionCraft`, `CompanionPlace`,
/// `CompanionExplore`, `CompanionObtain`, `CompanionStaircase`, `CompanionExpression`);
/// capacidades `companion.craft` (craft, place) e `companion.explore` (explore, obtain,
/// staircase), a `expression` com `companion.control`; eventos `companion.task_progress`,
/// `companion.healed`, `companion.shutdown` e `companion.rebooted`; `EntityState.extra.powered`.
///
/// 1.7 (aditivo): piloto automático do protagonista — `Player.Task` (`PlayerTaskRequest`, op
/// `player_task` do `Command`) com as ações `path`, `walk`, `mine_block`, `place`, `eat`,
/// `collect`, `craft`, `smelt`, `scan` e `stop`; capacidades `player.autopilot` (lado cliente:
/// walk, mine_block, place, eat, collect) e `player.tasks` (lado servidor: path, craft, smelt,
/// scan), o `stop` vai a todos os lados que declaram uma das duas; eventos
/// `player.task_progress` e `player.task_finished`.
///
/// 1.8 (aditivo nas mensagens; aposenta ações): primitivas para o host decidir — `World.GetBlocks`
/// (`GetBlocksRequest` / `BlocksResponse` / `BlockInfo`, op `get_blocks` do `Command`, resultado em
/// `CommandResult.blocks`, capacidade `world.blocks`), as ações `break_block` (capacidade
/// `companion.dig`) e `walk` (`companion.control`) do `ControlCompanionRequest` e a `face` do
/// `CompanionPlace`. Aposentadas (os campos continuam no proto, mas ninguém implementa:
/// `UNIMPLEMENTED`): as ações `mine`, `explore`, `obtain` e `staircase` do companheiro (e as
/// capacidades `companion.mine` / `companion.explore`), a ação `scan` do `Player.Task`; o
/// `PlayerPath.allow_build` / `allow_dig` passam a ser ignorados.
///
/// 1.9 (aditivo; Skyrim + regra dos dois jogos): ações `wait`, `interact` (capacidade
/// `companion.interact`), `use_ability` (`companion.abilities`) e `appearance`
/// (`companion.appearance`) do `ControlCompanionRequest`; ação `activate` do `Player.Task`;
/// eventos `companion.control_released` / `control_restored` / `downed` / `recovered` / `lost`
/// (`events.companion`), `dialogue.line` (`events.dialogue`), `quest.updated` (`events.quest`) e
/// `location.changed` (`events.location`).
///
/// 1.10 (aditivo): voz da companheira pelo jogo — ação `voice` (`CompanionVoiceChunk`) do
/// `ControlCompanionRequest`, capacidade `companion.voice`.
///
/// 1.11 (aditivo, CONTRACTS §26): co-op — `Command.coop` (`CoopRequest`), poses sem resposta
/// (`ShimMessage.coop_poses` / `BridgeMessage.coop_poses`), serviço `Coop` (a sala entre computadores),
/// capacidades `coop.pose`, `coop.puppet` e `coop.combat`; `CompanionVoiceChunk.mouth` / `emotion`.
/// 1.12 (aditivo, CONTRACTS §8.3): hora da captura no `TickSnapshot` e o estado do jogo em memória compartilhada.
/// 1.13 (aditivo, CONTRACTS §27): realidade virtual — `ShimMessage.vr_frame`, `Command.vr_haptics`, serviço `Vr`, evento
/// `vr.gesture` e as capacidades `vr.status`, `vr.pose`, `vr.input`, `vr.haptics` e `vr.gesture`.
/// 1.14 (aditivo, CONTRACTS §27.6): regras de gestos do VR por projeto — `Vr.SetRules` / `ClearRules` / `GetRules`,
/// `Command.vr_rules`, evento `vr.rule` e a capacidade `vr.rules`.
/// 1.15 (aditivo, CONTRACTS §26.8): progresso dividido no co-op — `CoopRequest.progress_watch` / `progress_apply`, evento
/// `coop.progress` e a capacidade `coop.progress`.
///
/// O bridge aceita shims de qualquer `minor` com o mesmo `major` (1.0–1.15; um shim antigo só
/// não usa as novidades).
pub const PROTOCOL_MINOR: u32 = 15;

/// Versão dos componentes Rust do ModBridge: a da tag, que chega por `MODBRIDGE_VERSAO` (docs/VERSOES.md).
pub const BRIDGE_VERSION: &str = match option_env!("MODBRIDGE_VERSAO") {
    Some(versao) => versao,
    None => "0.0.0-dev",
};

/// Monta a [`ProtocolVersion`](v1::ProtocolVersion) falada por este bridge.
pub fn protocol_version() -> v1::ProtocolVersion {
    v1::ProtocolVersion {
        major: PROTOCOL_MAJOR,
        minor: PROTOCOL_MINOR,
    }
}

/// Monta um [`BridgeMessage`](v1::BridgeMessage) a partir da variante.
pub fn bridge_message(msg: v1::bridge_message::Msg) -> v1::BridgeMessage {
    v1::BridgeMessage { msg: Some(msg) }
}

/// Monta um [`ShimMessage`](v1::ShimMessage) a partir da variante.
pub fn shim_message(msg: v1::shim_message::Msg) -> v1::ShimMessage {
    v1::ShimMessage { msg: Some(msg) }
}
