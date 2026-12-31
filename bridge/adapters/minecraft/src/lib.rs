//! # mb-adapter-minecraft
//!
//! Adaptador do Minecraft (v0.1). O mod Fabric abre duas conexões Game Link com o
//! mesmo `instance_id` (CONTRACTS §6 "Minecraft: lados"):
//!
//! - `SIDE_CLIENT` (há `LocalPlayer` num mundo): controla o protagonista —
//!   `set_movement`, `look`, `jump`, `use_item`, `attack`, `chat` e, no protocolo 1.3, o
//!   inventário (`get_inventory`, `select_slot`, `swap_hands`);
//! - `SIDE_SERVER` (servidor integrado ou dedicado): todo o resto — consulta de
//!   jogadores, teleporte, mundo, NPCs, companheiro (inclusive, no protocolo 1.4, o
//!   inventário/equipamento e a mineração do companheiro: `get_companion_inventory` e as ações
//!   `equip`; no protocolo 1.5, a ação `rename`; no protocolo 1.6, `craft`/`place`
//!   (`companion.craft`) e a ação `expression` da viseira/antena/cores do corpo
//!   (`companion.control`); no protocolo 1.8, as primitivas `break_block` (`companion.dig`) e
//!   `walk` (`companion.control`)), a leitura de blocos (`get_blocks`, `world.blocks`), percepção
//!   e eventos.
//!
//! Protocolo 1.9 (CONTRACTS §22, regra dos dois jogos): o lado servidor declara
//! `companion.interact` (ação `interact`: porta, alçapão, portão, alavanca, botão, baú) e
//! `companion.appearance` (ação `appearance`: presets de cores do corpo); a `wait` usa
//! `companion.control`; o `activate` do protagonista é do lado cliente (`player.autopilot`).
//! O Minecraft não declara `companion.abilities`, `events.dialogue`, `events.quest` nem
//! `events.location` nesta entrega. Complemento do 1.9: o lado servidor declara `world.objects`
//! (`get_objects`: portas, baús, estações de fabricação num raio).
//!
//! Protocolo 1.8: as macros do companheiro (`mine`, `explore`, `obtain`, `staircase`) e o `scan`
//! do protagonista foram aposentados (o core responde `UNIMPLEMENTED`); o mod não declara mais
//! `companion.mine` nem `companion.explore`.
//!
//! Roteamento (protocolo 1.1, CONTRACTS §13.1–13.2): as ações do protagonista vão sempre para
//! o lado cliente (`RouteTarget::Side(Client)`); as operações de servidor usam
//! `RouteTarget::Prefer(Server)` — o link servidor se estiver conectado (singleplayer/LAN ou
//! servidor dedicado); senão o link cliente, se ele declarou a capacidade (relé num servidor
//! remoto com ModBridge, que concede capacidades por `CapabilitiesUpdate`); senão o core
//! responde `UNAVAILABLE`.
//!
//! Protocolo 1.7 (piloto automático, CONTRACTS §20): o `player_task` é roteado pela ação —
//! `walk`, `mine_block`, `place`, `eat` e `collect` dirigem o personagem com teclas e mira (lado
//! cliente, `player.autopilot`); `path`, `craft` e `smelt` calculam e mexem no inventário
//! no servidor (`player.tasks`, `Prefer(Server)`, com relé); o `stop` vai a todos os links que
//! declaram uma das duas (`RouteTarget::All`: solta as teclas no cliente e larga as tarefas no
//! servidor).

use async_trait::async_trait;
use mb_core::capability::names;
use mb_core::{GameAdapter, RouteTarget};
use mb_proto::v1::command::Op;
use mb_proto::v1::player_task_request::Action as PlayerTaskAction;
use mb_proto::v1::{SessionInfo, Side};
use std::sync::Arc;
use tracing::{debug, info};

/// ID do jogo (igual ao `Hello.game` do mod).
pub const GAME_ID: &str = "minecraft";

/// Capacidades do lado cliente.
pub const CLIENT_CAPABILITIES: &[&str] = &[
    names::PLAYER_MOVEMENT,
    names::PLAYER_LOOK,
    names::PLAYER_JUMP,
    names::PLAYER_USE_ITEM,
    names::PLAYER_ATTACK,
    names::PLAYER_CHAT,
    // Protocolo 1.3: inventário do protagonista (lado cliente, o próprio personagem).
    names::PLAYER_INVENTORY,
    names::PLAYER_EQUIP,
    // Protocolo 1.7: piloto automático (teclas e mira: walk, mine_block, place, eat, collect, stop;
    // protocolo 1.9: activate).
    names::PLAYER_AUTOPILOT,
];

/// Capacidades do lado servidor.
pub const SERVER_CAPABILITIES: &[&str] = &[
    names::PLAYER_QUERY,
    names::PLAYER_TELEPORT,
    // Protocolo 1.7: tarefas do piloto automático no servidor (path, craft, smelt, stop).
    names::PLAYER_TASKS,
    names::WORLD_QUERY,
    names::WORLD_TIME,
    names::WORLD_WEATHER,
    names::WORLD_BLOCK,
    // Protocolo 1.8: leitura de blocos de uma região.
    names::WORLD_BLOCKS,
    // Protocolo 1.9 (complemento): objetos por perto (portas, baús, estações...).
    names::WORLD_OBJECTS,
    names::WORLD_SPAWN,
    names::WORLD_DESPAWN,
    names::NPC_QUERY,
    names::NPC_GOALS,
    names::NPC_MOVE_TO,
    names::NPC_FOLLOW,
    names::NPC_ATTACK,
    names::NPC_LOOK_AT,
    names::NPC_ANIMATION,
    names::NPC_SAY,
    names::COMPANION_SPAWN,
    names::COMPANION_CONTROL,
    // Protocolo 1.4: inventário/equipamento do companheiro (lado servidor).
    names::COMPANION_INVENTORY,
    // Protocolo 1.8: quebrar um bloco (break_block).
    names::COMPANION_DIG,
    // Protocolo 1.6: fabricar/colocar.
    names::COMPANION_CRAFT,
    // Protocolo 1.9: interagir com portas/baús e trocar a aparência (lado servidor).
    names::COMPANION_INTERACT,
    names::COMPANION_APPEARANCE,
    // Protocolo 1.10: tocar a fala dela na posição dela (o servidor manda aos clientes).
    names::COMPANION_VOICE,
    names::PERCEPTION_VISION,
    names::PERCEPTION_HEARING,
    names::EVENTS_ENTITY,
    names::EVENTS_PERCEPTION,
    names::EVENTS_COMPANION,
];

/// Todas as capacidades do adaptador (união dos dois lados).
pub const CAPABILITIES: &[&str] = &[
    // cliente
    names::PLAYER_MOVEMENT,
    names::PLAYER_LOOK,
    names::PLAYER_JUMP,
    names::PLAYER_USE_ITEM,
    names::PLAYER_ATTACK,
    names::PLAYER_CHAT,
    names::PLAYER_INVENTORY,
    names::PLAYER_EQUIP,
    names::PLAYER_AUTOPILOT,
    // servidor
    names::PLAYER_QUERY,
    names::PLAYER_TELEPORT,
    // Protocolo 1.7: tarefas do piloto automático no servidor (path, craft, smelt, stop).
    names::PLAYER_TASKS,
    names::WORLD_QUERY,
    names::WORLD_TIME,
    names::WORLD_WEATHER,
    names::WORLD_BLOCK,
    // Protocolo 1.8: leitura de blocos de uma região.
    names::WORLD_BLOCKS,
    // Protocolo 1.9 (complemento): objetos por perto (portas, baús, estações...).
    names::WORLD_OBJECTS,
    names::WORLD_SPAWN,
    names::WORLD_DESPAWN,
    names::NPC_QUERY,
    names::NPC_GOALS,
    names::NPC_MOVE_TO,
    names::NPC_FOLLOW,
    names::NPC_ATTACK,
    names::NPC_LOOK_AT,
    names::NPC_ANIMATION,
    names::NPC_SAY,
    names::COMPANION_SPAWN,
    names::COMPANION_CONTROL,
    // Protocolo 1.4: inventário/equipamento do companheiro (lado servidor).
    names::COMPANION_INVENTORY,
    // Protocolo 1.8: quebrar um bloco (break_block).
    names::COMPANION_DIG,
    // Protocolo 1.6: fabricar/colocar (lado servidor).
    names::COMPANION_CRAFT,
    // Protocolo 1.9: interagir com portas/baús e trocar a aparência (lado servidor).
    names::COMPANION_INTERACT,
    names::COMPANION_APPEARANCE,
    // Protocolo 1.10: tocar a fala dela na posição dela (o servidor manda aos clientes).
    names::COMPANION_VOICE,
    names::PERCEPTION_VISION,
    names::PERCEPTION_HEARING,
    names::EVENTS_ENTITY,
    names::EVENTS_PERCEPTION,
    names::EVENTS_COMPANION,
];

/// Protocolo 1.7: lado da ação do `player_task` — o que dirige o personagem no cliente, o que
/// calcula no servidor e o `stop` (ou o pedido sem ação) nos dois (`SIDE_BOTH`).
pub fn player_task_side(action: Option<&PlayerTaskAction>) -> Side {
    match action {
        Some(
            PlayerTaskAction::Walk(_)
            | PlayerTaskAction::MineBlock(_)
            | PlayerTaskAction::Place(_)
            | PlayerTaskAction::Eat(_)
            | PlayerTaskAction::Collect(_)
            // Protocolo 1.9: mira e clique direito (o personagem aperta o botão).
            | PlayerTaskAction::Activate(_),
        ) => Side::Client,
        Some(
            PlayerTaskAction::Path(_)
            | PlayerTaskAction::Craft(_)
            | PlayerTaskAction::Smelt(_)
            | PlayerTaskAction::Scan(_),
        ) => Side::Server,
        Some(PlayerTaskAction::Stop(_)) | None => Side::Both,
    }
}

/// Lado que executa a operação: ações do protagonista no cliente; o resto no
/// servidor. Protocolo 1.7: o `player_task` depende da ação ([`player_task_side`]; `stop` =
/// `SIDE_BOTH`, os dois lados).
pub fn side_for(op: &Op) -> Side {
    match op {
        Op::PlayerTask(r) => player_task_side(r.action.as_ref()),
        Op::SetMovement(_)
        | Op::Look(_)
        | Op::Jump(_)
        | Op::UseItem(_)
        | Op::Attack(_)
        | Op::Chat(_)
        // Protocolo 1.3: inventário do protagonista.
        | Op::GetInventory(_)
        | Op::SelectSlot(_)
        | Op::SwapHands(_) => Side::Client,
        Op::GetPlayers(_)
        | Op::Teleport(_)
        | Op::GetWorld(_)
        | Op::SetTime(_)
        | Op::SetWeather(_)
        | Op::SetBlock(_)
        // Protocolo 1.8: leitura de blocos (o servidor conhece o mundo; relé pelo cliente).
        | Op::GetBlocks(_)
        // Protocolo 1.9 (complemento): objetos por perto (idem; relé pelo cliente).
        | Op::GetObjects(_)
        | Op::SpawnEntity(_)
        | Op::Despawn(_)
        // Protocolo 1.2: o mod ainda não declara `entity.parameters`; se um dia declarar, o
        // lado servidor é quem conhece as entidades.
        | Op::SetEntityParameters(_)
        | Op::ListNpcs(_)
        | Op::GetNpc(_)
        | Op::MoveTo(_)
        | Op::Follow(_)
        | Op::AttackTarget(_)
        | Op::LookAt(_)
        | Op::PlayAnimation(_)
        | Op::Say(_)
        | Op::SpawnCompanion(_)
        | Op::ListCompanions(_)
        // Todas as ações do companheiro (inclusive as do protocolo 1.6: craft, place e
        // expression; as primitivas do 1.8: break_block e walk; e as do 1.9: wait, interact,
        // use_ability e appearance; e a voice do 1.10).
        | Op::ControlCompanion(_)
        | Op::DespawnCompanion(_)
        // Protocolo 1.4: o companheiro é uma entidade do servidor.
        | Op::GetCompanionInventory(_)
        | Op::GetPerception(_)
        | Op::SetPerceptionParams(_)
        | Op::Coop(_)
        | Op::VrHaptics(_)
        | Op::VrRules(_) => Side::Server,
    }
}

/// Rota da operação: ações do protagonista só no cliente; operações de servidor preferem o
/// lado servidor e, sem ele, vão para o link (cliente em relé) que declarou a capacidade.
/// Protocolo 1.7: o `stop` do piloto automático (`SIDE_BOTH`) vai a todos os links que declaram
/// `player.autopilot` ou `player.tasks` (`RouteTarget::All`).
pub fn route_for(op: &Op) -> RouteTarget {
    match side_for(op) {
        Side::Client => RouteTarget::Side(Side::Client),
        Side::Both => RouteTarget::All,
        side => RouteTarget::Prefer(side),
    }
}

/// Adaptador do Minecraft.
#[derive(Debug, Default, Clone, Copy)]
pub struct MinecraftAdapter;

#[async_trait]
impl GameAdapter for MinecraftAdapter {
    fn game(&self) -> &str {
        GAME_ID
    }

    fn capabilities(&self) -> &'static [&'static str] {
        CAPABILITIES
    }

    fn route(&self, op: &Op) -> RouteTarget {
        route_for(op)
    }

    fn on_link_opened(&self, session: &SessionInfo, side: Side) {
        let sides: Vec<&str> = session
            .sides
            .iter()
            .map(|s| Side::try_from(*s).map(|s| s.as_str_name()).unwrap_or("?"))
            .collect();
        info!(
            session = %session.id,
            side = side.as_str_name(),
            sides = ?sides,
            "Minecraft: lado conectado"
        );
    }

    fn on_link_closed(&self, session_id: &str, side: Side, reason: &str) {
        debug!(session = %session_id, side = side.as_str_name(), reason, "Minecraft: lado desconectado");
    }
}

/// Fábrica para o `AdapterRegistry`.
pub fn factory() -> Arc<dyn GameAdapter> {
    Arc::new(MinecraftAdapter)
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_core::capability::{GAME_CAPABILITIES, requirement};
    use mb_core::{AdapterRegistry, ChannelTransport, Core, CoreConfig, CoreError};
    use mb_proto::protocol_version;
    use mb_proto::v1::bridge_message::Msg as BridgeMsg;
    use mb_proto::v1::control_companion_request::Action as CompanionAction;
    use mb_proto::v1::{
        CapabilitiesUpdate, ChatRequest, CommandResult, CompanionAppearance, CompanionBreakBlock,
        CompanionCraft, CompanionEquip, CompanionExplore, CompanionExpression, CompanionInteract,
        CompanionMine, CompanionObtain, CompanionPlace, CompanionRename, CompanionStaircase,
        CompanionWait, CompanionWalk, ControlCompanionRequest, GetPlayersRequest, Hello,
        JumpRequest, ListNpcsRequest, ResultCode, SetMovementRequest, SetTimeRequest,
    };

    /// As ações do protocolo 1.6 (fabricar/colocar e expressão) e as primitivas do 1.8.
    fn autonomy_ops() -> Vec<Op> {
        vec![
            control_companion(CompanionAction::Craft(CompanionCraft::default())),
            control_companion(CompanionAction::Place(CompanionPlace::default())),
            control_companion(CompanionAction::Expression(CompanionExpression::default())),
            control_companion(CompanionAction::BreakBlock(CompanionBreakBlock::default())),
            control_companion(CompanionAction::Walk(CompanionWalk::default())),
            // Protocolo 1.9: as ações da regra dos dois jogos que o Minecraft implementa.
            control_companion(CompanionAction::Wait(CompanionWait::default())),
            control_companion(CompanionAction::Interact(CompanionInteract::default())),
            control_companion(CompanionAction::Appearance(CompanionAppearance::default())),
            control_companion(CompanionAction::Voice(Default::default())),
        ]
    }

    /// Protocolo 1.8: ações aposentadas (o core responde UNIMPLEMENTED; nenhum lado declara).
    fn retired_ops() -> Vec<Op> {
        vec![
            control_companion(CompanionAction::Mine(CompanionMine::default())),
            control_companion(CompanionAction::Explore(CompanionExplore::default())),
            control_companion(CompanionAction::Obtain(CompanionObtain::default())),
            control_companion(CompanionAction::Staircase(CompanionStaircase::default())),
            player_task(PlayerTaskAction::Scan(PlayerScan::default())),
        ]
    }

    /// `ControlCompanion` com a ação dada (protocolo 1.4: a capacidade exigida depende dela).
    fn control_companion(action: CompanionAction) -> Op {
        Op::ControlCompanion(ControlCompanionRequest {
            companion_id: "companion-1".into(),
            action: Some(action),
            ..Default::default()
        })
    }

    fn all_ops() -> Vec<Op> {
        let mut ops = vec![
            Op::GetPlayers(Default::default()),
            Op::SetMovement(Default::default()),
            Op::Look(Default::default()),
            Op::Jump(Default::default()),
            Op::Teleport(Default::default()),
            Op::UseItem(Default::default()),
            Op::Attack(Default::default()),
            Op::Chat(Default::default()),
            Op::GetInventory(Default::default()),
            Op::SelectSlot(Default::default()),
            Op::SwapHands(Default::default()),
            Op::GetWorld(Default::default()),
            Op::SetTime(Default::default()),
            Op::SetWeather(Default::default()),
            Op::SetBlock(Default::default()),
            Op::GetBlocks(Default::default()),
            Op::SpawnEntity(Default::default()),
            Op::Despawn(Default::default()),
            Op::ListNpcs(Default::default()),
            Op::GetNpc(Default::default()),
            Op::MoveTo(Default::default()),
            Op::Follow(Default::default()),
            Op::AttackTarget(Default::default()),
            Op::LookAt(Default::default()),
            Op::PlayAnimation(Default::default()),
            Op::Say(Default::default()),
            Op::SpawnCompanion(Default::default()),
            Op::ListCompanions(Default::default()),
            Op::ControlCompanion(Default::default()),
            Op::DespawnCompanion(Default::default()),
            Op::GetCompanionInventory(Default::default()),
            control_companion(CompanionAction::Equip(CompanionEquip::default())),
            control_companion(CompanionAction::Rename(CompanionRename::default())),
            Op::GetPerception(Default::default()),
            Op::SetPerceptionParams(Default::default()),
        ];
        ops.extend(autonomy_ops());
        ops
    }

    #[test]
    fn routing_matches_contract() {
        let a = MinecraftAdapter;
        let client: Vec<&str> = all_ops()
            .iter()
            .filter(|op| a.route(op) == RouteTarget::Side(Side::Client))
            .map(mb_core::capability::op_name)
            .collect();
        assert_eq!(
            client,
            vec![
                "set_movement",
                "look",
                "jump",
                "use_item",
                "attack",
                "chat",
                "get_inventory",
                "select_slot",
                "swap_hands"
            ]
        );
        for op in all_ops() {
            assert_ne!(a.route(&op), RouteTarget::Any);
            assert_ne!(a.route(&op), RouteTarget::Local);
            // Protocolo 1.1: operações de servidor preferem o servidor (relé pelo cliente).
            if side_for(&op) == Side::Server {
                assert_eq!(
                    a.route(&op),
                    RouteTarget::Prefer(Side::Server),
                    "{}",
                    mb_core::capability::op_name(&op)
                );
            }
        }
    }

    #[test]
    fn capability_sides_are_consistent() {
        // Cada operação exige uma capacidade do mesmo lado para onde é roteada.
        for op in all_ops() {
            let side = side_for(&op);
            let caps = if side == Side::Client {
                CLIENT_CAPABILITIES
            } else {
                SERVER_CAPABILITIES
            };
            assert!(
                requirement(&op).is_satisfied_by(|c| caps.contains(&c)),
                "{} vai para {:?} mas a capacidade não é desse lado",
                mb_core::capability::op_name(&op),
                side
            );
        }
        assert_eq!(
            CAPABILITIES.len(),
            CLIENT_CAPABILITIES.len() + SERVER_CAPABILITIES.len()
        );
        let mut all: Vec<&str> = CAPABILITIES.to_vec();
        all.sort_unstable();
        // Protocolo 1.2: `entity.parameters` ainda não é declarada pelo mod do Minecraft.
        // Protocolo 1.9: nem as capacidades só de RPG (habilidades, diálogo, missões, lugares).
        let not_declared = [
            names::ENTITY_PARAMETERS,
            names::COMPANION_ABILITIES,
            names::EVENTS_DIALOGUE,
            names::EVENTS_QUEST,
            names::EVENTS_LOCATION,
            // Protocolo 1.11: o co-op entre computadores é só do Skyrim (o Minecraft já tem multiplayer).
            names::COOP_POSE,
            names::COOP_PUPPET,
            names::COOP_COMBAT,
            names::COOP_PROGRESS,
            names::COOP_INVITE,
            names::COOP_MENU,
            // Protocolo 1.13: o mod do Minecraft não tem VR.
            names::VR_STATUS,
            names::VR_POSE,
            names::VR_INPUT,
            names::VR_HAPTICS,
            names::VR_GESTURE,
            names::VR_RULES,
        ];
        let mut expected: Vec<&str> = GAME_CAPABILITIES
            .iter()
            .copied()
            .filter(|c| !not_declared.contains(c))
            .collect();
        expected.sort_unstable();
        assert_eq!(all, expected);
        assert_eq!(
            side_for(&Op::SetEntityParameters(Default::default())),
            Side::Server
        );
        // Protocolo 1.8: nenhuma capacidade de um lado satisfaz uma ação aposentada.
        for op in retired_ops() {
            assert!(requirement(&op).is_retired());
            assert!(!requirement(&op).is_satisfied_by(|c| CAPABILITIES.contains(&c)));
        }
        assert!(!CAPABILITIES.contains(&names::COMPANION_MINE));
        assert!(!CAPABILITIES.contains(&names::COMPANION_EXPLORE));
        assert!(SERVER_CAPABILITIES.contains(&names::WORLD_BLOCKS));
        assert!(SERVER_CAPABILITIES.contains(&names::WORLD_OBJECTS));
        assert_eq!(
            route_for(&Op::GetObjects(Default::default())),
            RouteTarget::Prefer(Side::Server)
        );
        assert!(SERVER_CAPABILITIES.contains(&names::COMPANION_DIG));
        assert_eq!(
            route_for(&Op::GetBlocks(Default::default())),
            RouteTarget::Prefer(Side::Server)
        );
    }

    fn hello(side: Side, caps: &[&str]) -> Hello {
        Hello {
            protocol_version: Some(protocol_version()),
            game: GAME_ID.into(),
            game_version: "26.4.1".into(),
            side: side as i32,
            instance_id: "jvm-1".into(),
            capabilities: mb_core::capability::capabilities(caps),
            shim_version: "test".into(),
            process_id: 99,
            extra: Default::default(),
        }
    }

    #[tokio::test]
    async fn two_links_one_session_and_missing_side_is_unavailable() {
        let core = Core::new(
            CoreConfig::default(),
            AdapterRegistry::new().with(GAME_ID, factory),
        );
        // Só o lado servidor, declarando (por engano) também uma capacidade de cliente.
        let (server_t, mut server_rx) = ChannelTransport::new("server");
        let server = core
            .open_link(
                &hello(
                    Side::Server,
                    &[SERVER_CAPABILITIES, &["player.jump"]].concat(),
                ),
                server_t,
            )
            .expect("servidor");
        assert_eq!(server.session_id, "minecraft-1");

        let err = core
            .execute("", Op::Jump(JumpRequest::default()))
            .await
            .expect_err("sem cliente");
        assert!(matches!(err, CoreError::Unavailable(_)), "{err:?}");
        let err = core
            .execute("", Op::SetMovement(SetMovementRequest::default()))
            .await
            .expect_err("sem lado cliente");
        // O adaptador declara player.movement (lado cliente), que ainda não conectou:
        // indisponível, não "sem suporte" (docs/CONTRACTS.md §4).
        assert!(matches!(err, CoreError::Unavailable(_)), "{err:?}");

        // O cliente entra na mesma sessão.
        let (client_t, mut client_rx) = ChannelTransport::new("client");
        let client = core
            .open_link(&hello(Side::Client, CLIENT_CAPABILITIES), client_t)
            .expect("cliente");
        assert_eq!(client.session_id, "minecraft-1");
        assert!(!client.new_session);
        let info = core.session_info("minecraft-1").expect("sessão");
        assert_eq!(info.sides.len(), 2);

        // Responde os comandos de cada lado com o nome do lado.
        let c1 = core.clone();
        let client_id = client.link_id;
        tokio::spawn(async move {
            while let Some(m) = client_rx.recv().await {
                if let Some(BridgeMsg::Command(cmd)) = m.msg {
                    c1.on_command_result(
                        client_id,
                        CommandResult {
                            request_id: cmd.request_id,
                            code: ResultCode::Ok as i32,
                            message: "client".into(),
                            payload: None,
                        },
                    );
                }
            }
        });
        let c2 = core.clone();
        let server_id = server.link_id;
        tokio::spawn(async move {
            while let Some(m) = server_rx.recv().await {
                if let Some(BridgeMsg::Command(cmd)) = m.msg {
                    c2.on_command_result(
                        server_id,
                        CommandResult {
                            request_id: cmd.request_id,
                            code: ResultCode::Ok as i32,
                            message: "server".into(),
                            payload: None,
                        },
                    );
                }
            }
        });

        let r = core
            .execute("", Op::Chat(ChatRequest::default()))
            .await
            .expect("chat");
        assert_eq!(r.message, "client");
        // Protocolo 1.3: o inventário do protagonista é do lado cliente.
        for op in [
            Op::GetInventory(Default::default()),
            Op::SelectSlot(Default::default()),
            Op::SwapHands(Default::default()),
        ] {
            let name = mb_core::capability::op_name(&op);
            let r = core.execute("", op).await.expect(name);
            assert_eq!(r.message, "client", "{name}");
        }
        let r = core
            .execute("", Op::GetPlayers(GetPlayersRequest::default()))
            .await
            .expect("players");
        assert_eq!(r.message, "server");
        let r = core
            .execute("", Op::ListNpcs(ListNpcsRequest::default()))
            .await
            .expect("npcs");
        assert_eq!(r.message, "server");
        // Protocolo 1.4: inventário e equip do companheiro são do lado servidor (e o rename do
        // protocolo 1.5, craft/place/expressão do 1.6, as primitivas e o get_blocks do 1.8).
        let mut companion_ops = vec![
            Op::GetCompanionInventory(Default::default()),
            control_companion(CompanionAction::Equip(CompanionEquip::default())),
            control_companion(CompanionAction::Rename(CompanionRename::default())),
            Op::GetBlocks(Default::default()),
            Op::GetObjects(Default::default()),
        ];
        companion_ops.extend(autonomy_ops());
        for op in companion_ops {
            let name = mb_core::capability::op_name(&op);
            let r = core.execute("", op).await.expect(name);
            assert_eq!(r.message, "server", "{name}");
        }
        // Protocolo 1.8: aposentadas → UNIMPLEMENTED (nem chegam ao jogo), com a dica.
        for op in retired_ops() {
            let err = core.execute("", op).await.expect_err("aposentada");
            assert!(matches!(err, CoreError::Unsupported(_)), "{err:?}");
            assert!(
                err.to_string()
                    .starts_with("ação aposentada no protocolo 1.8: "),
                "{err}"
            );
        }

        core.close_link(server.link_id, "servidor parou");
        let err = core
            .execute("", Op::GetPlayers(GetPlayersRequest::default()))
            .await
            .expect_err("sem servidor");
        // Sem o lado servidor, player.query some da sessão, mas o adaptador a declara:
        // o lado servidor está fora do ar → UNAVAILABLE.
        assert!(matches!(err, CoreError::Unavailable(_)), "{err:?}");
        core.close_link(client.link_id, "cliente saiu");
        assert_eq!(core.session_count(), 0);
    }

    #[tokio::test]
    async fn relay_client_serves_granted_server_ops() {
        let core = Core::new(
            CoreConfig::default(),
            AdapterRegistry::new().with(GAME_ID, factory),
        );
        // Servidor remoto com ModBridge: só o lado cliente, com as capacidades concedidas.
        let granted: Vec<&str> = [
            CLIENT_CAPABILITIES,
            &[names::NPC_QUERY, names::COMPANION_SPAWN],
        ]
        .concat();
        let (client_t, mut client_rx) = ChannelTransport::new("client");
        let client = core
            .open_link(&hello(Side::Client, &granted), client_t)
            .expect("cliente");
        let c1 = core.clone();
        let client_id = client.link_id;
        tokio::spawn(async move {
            while let Some(m) = client_rx.recv().await {
                if let Some(BridgeMsg::Command(cmd)) = m.msg {
                    c1.on_command_result(
                        client_id,
                        CommandResult {
                            request_id: cmd.request_id,
                            code: ResultCode::Ok as i32,
                            message: "client".into(),
                            payload: None,
                        },
                    );
                }
            }
        });

        // Concedida: Prefer(Server) sem servidor → o link cliente (relé).
        let r = core
            .execute("", Op::ListNpcs(ListNpcsRequest::default()))
            .await
            .expect("npcs pelo relé");
        assert_eq!(r.message, "client");
        // Não concedida: o adaptador declara, nenhum link conectado → UNAVAILABLE.
        let err = core
            .execute("", Op::SetTime(SetTimeRequest::default()))
            .await
            .expect_err("sem world.time");
        assert!(matches!(err, CoreError::Unavailable(_)), "{err:?}");
        // Ações do protagonista continuam no cliente.
        let r = core
            .execute("", Op::Jump(JumpRequest::default()))
            .await
            .expect("jump");
        assert_eq!(r.message, "client");
        // Protocolo 1.8: sem `companion.dig` concedida (o admin desligou a permissão), o
        // break_block fica indisponível; o adaptador a declara, então é UNAVAILABLE, não
        // UNIMPLEMENTED. Idem para fabricar (1.6) e ler blocos (1.8).
        for op in [
            control_companion(CompanionAction::BreakBlock(CompanionBreakBlock::default())),
            control_companion(CompanionAction::Craft(CompanionCraft::default())),
            Op::GetBlocks(Default::default()),
        ] {
            let name = mb_core::capability::op_name(&op);
            let err = core.execute("", op).await.expect_err(name);
            assert!(matches!(err, CoreError::Unavailable(_)), "{err:?}");
        }
        // Concedidas pelo servidor remoto: inventário, equip, break_block e get_blocks vão pelo
        // relé (companion.mine / companion.explore concedidos por um servidor antigo não liberam
        // as aposentadas).
        core.on_capabilities_update(
            client.link_id,
            CapabilitiesUpdate {
                capabilities: mb_core::capability::capabilities(
                    &[
                        CLIENT_CAPABILITIES,
                        &[
                            names::NPC_QUERY,
                            names::COMPANION_SPAWN,
                            names::COMPANION_CONTROL,
                            names::COMPANION_INVENTORY,
                            names::COMPANION_MINE,
                            names::COMPANION_DIG,
                            names::COMPANION_CRAFT,
                            names::COMPANION_EXPLORE,
                            names::WORLD_BLOCKS,
                            names::WORLD_OBJECTS,
                            names::COMPANION_INTERACT,
                            names::COMPANION_APPEARANCE,
                            names::COMPANION_VOICE,
                        ],
                    ]
                    .concat(),
                ),
                reason: "permissão companion.mine".into(),
                extra: Default::default(),
            },
        );
        let mut granted_ops = vec![
            Op::GetCompanionInventory(Default::default()),
            control_companion(CompanionAction::Equip(CompanionEquip::default())),
            Op::GetBlocks(Default::default()),
            Op::GetObjects(Default::default()),
        ];
        granted_ops.extend(autonomy_ops());
        for op in granted_ops {
            let name = mb_core::capability::op_name(&op);
            let r = core.execute("", op).await.expect(name);
            assert_eq!(r.message, "client", "{name}");
        }
        for op in retired_ops() {
            let err = core.execute("", op).await.expect_err("aposentada");
            assert!(matches!(err, CoreError::Unsupported(_)), "{err:?}");
        }

        // Saiu do servidor: volta só às capacidades de cliente.
        core.on_capabilities_update(
            client.link_id,
            CapabilitiesUpdate {
                capabilities: mb_core::capability::capabilities(CLIENT_CAPABILITIES),
                reason: "saiu do servidor".into(),
                extra: Default::default(),
            },
        );
        let err = core
            .execute("", Op::ListNpcs(ListNpcsRequest::default()))
            .await
            .expect_err("relé desligado");
        assert!(matches!(err, CoreError::Unavailable(_)), "{err:?}");

        core.close_link(client.link_id, "fim");
        assert_eq!(core.session_count(), 0);
    }

    // ------------------------------------------------------------------
    // Protocolo 1.7: piloto automático do protagonista
    // ------------------------------------------------------------------

    use mb_proto::v1::{
        PlayerActivate, PlayerCollect, PlayerEat, PlayerMineBlock, PlayerPath, PlayerPlace,
        PlayerScan, PlayerSmelt, PlayerStop, PlayerTaskRequest, PlayerWalk,
    };
    use std::sync::atomic::{AtomicUsize, Ordering};

    fn player_task(action: PlayerTaskAction) -> Op {
        Op::PlayerTask(PlayerTaskRequest {
            action: Some(action),
            ..Default::default()
        })
    }

    /// As ações do cliente (teclas e mira).
    fn autopilot_ops() -> Vec<Op> {
        vec![
            player_task(PlayerTaskAction::Walk(PlayerWalk::default())),
            player_task(PlayerTaskAction::MineBlock(PlayerMineBlock::default())),
            player_task(PlayerTaskAction::Place(PlayerPlace::default())),
            player_task(PlayerTaskAction::Eat(PlayerEat::default())),
            player_task(PlayerTaskAction::Collect(PlayerCollect::default())),
            // Protocolo 1.9.
            player_task(PlayerTaskAction::Activate(PlayerActivate::default())),
        ]
    }

    /// As ações do servidor (cálculo e inventário).
    fn server_task_ops() -> Vec<Op> {
        vec![
            player_task(PlayerTaskAction::Path(PlayerPath::default())),
            player_task(PlayerTaskAction::Craft(CompanionCraft::default())),
            player_task(PlayerTaskAction::Smelt(PlayerSmelt::default())),
        ]
    }

    fn stop_op() -> Op {
        player_task(PlayerTaskAction::Stop(PlayerStop {}))
    }

    #[test]
    fn player_task_routing_protocol_1_7() {
        let a = MinecraftAdapter;
        for op in autopilot_ops() {
            assert_eq!(side_for(&op), Side::Client);
            assert_eq!(a.route(&op), RouteTarget::Side(Side::Client));
            assert!(requirement(&op).is_satisfied_by(|c| CLIENT_CAPABILITIES.contains(&c)));
            assert!(!requirement(&op).is_satisfied_by(|c| SERVER_CAPABILITIES.contains(&c)));
        }
        for op in server_task_ops() {
            assert_eq!(side_for(&op), Side::Server);
            // Com relé: o cliente num servidor remoto atende se o servidor conceder player.tasks.
            assert_eq!(a.route(&op), RouteTarget::Prefer(Side::Server));
            assert!(requirement(&op).is_satisfied_by(|c| SERVER_CAPABILITIES.contains(&c)));
            assert!(!requirement(&op).is_satisfied_by(|c| CLIENT_CAPABILITIES.contains(&c)));
        }
        // stop (e o pedido sem ação): os dois lados.
        let empty = Op::PlayerTask(PlayerTaskRequest::default());
        for op in [stop_op(), empty] {
            assert_eq!(side_for(&op), Side::Both);
            assert_eq!(a.route(&op), RouteTarget::All);
            assert!(requirement(&op).is_satisfied_by(|c| CLIENT_CAPABILITIES.contains(&c)));
            assert!(requirement(&op).is_satisfied_by(|c| SERVER_CAPABILITIES.contains(&c)));
        }
        assert!(CLIENT_CAPABILITIES.contains(&names::PLAYER_AUTOPILOT));
        assert!(SERVER_CAPABILITIES.contains(&names::PLAYER_TASKS));
        assert!(!CLIENT_CAPABILITIES.contains(&names::PLAYER_TASKS));
        assert!(!SERVER_CAPABILITIES.contains(&names::PLAYER_AUTOPILOT));
    }

    /// Responde todo comando OK com a mensagem `label` e conta quantos recebeu.
    fn spawn_counter(
        core: Arc<Core>,
        link_id: mb_core::LinkId,
        mut rx: tokio::sync::mpsc::UnboundedReceiver<mb_proto::v1::BridgeMessage>,
        label: &'static str,
        count: Arc<AtomicUsize>,
    ) -> tokio::task::JoinHandle<()> {
        tokio::spawn(async move {
            while let Some(m) = rx.recv().await {
                if let Some(BridgeMsg::Command(cmd)) = m.msg {
                    count.fetch_add(1, Ordering::SeqCst);
                    core.on_command_result(
                        link_id,
                        CommandResult {
                            request_id: cmd.request_id,
                            code: ResultCode::Ok as i32,
                            message: label.into(),
                            payload: None,
                        },
                    );
                }
            }
        })
    }

    #[tokio::test]
    async fn player_task_goes_to_the_side_of_the_action_and_stop_to_both() {
        let core = Core::new(
            CoreConfig::default(),
            AdapterRegistry::new().with(GAME_ID, factory),
        );
        let (client_t, client_rx) = ChannelTransport::new("client");
        let client = core
            .open_link(&hello(Side::Client, CLIENT_CAPABILITIES), client_t)
            .expect("cliente");
        let (server_t, server_rx) = ChannelTransport::new("server");
        let server = core
            .open_link(&hello(Side::Server, SERVER_CAPABILITIES), server_t)
            .expect("servidor");
        let client_count = Arc::new(AtomicUsize::new(0));
        let server_count = Arc::new(AtomicUsize::new(0));
        let hc = spawn_counter(
            core.clone(),
            client.link_id,
            client_rx,
            "client",
            client_count.clone(),
        );
        let hs = spawn_counter(
            core.clone(),
            server.link_id,
            server_rx,
            "server",
            server_count.clone(),
        );

        for op in autopilot_ops() {
            let r = core.execute("", op).await.expect("ação do cliente");
            assert_eq!(r.message, "client");
        }
        for op in server_task_ops() {
            let r = core.execute("", op).await.expect("ação do servidor");
            assert_eq!(r.message, "server");
        }
        assert_eq!(client_count.load(Ordering::SeqCst), 6);
        assert_eq!(server_count.load(Ordering::SeqCst), 3);
        // stop: os dois lados recebem.
        core.execute("", stop_op()).await.expect("stop");
        assert_eq!(client_count.load(Ordering::SeqCst), 7);
        assert_eq!(server_count.load(Ordering::SeqCst), 4);

        // Sem o servidor: o stop vai só ao cliente; path fica indisponível (o adaptador declara).
        core.close_link(server.link_id, "servidor parou");
        hs.abort();
        let r = core
            .execute("", stop_op())
            .await
            .expect("stop só no cliente");
        assert_eq!(r.message, "client");
        assert_eq!(client_count.load(Ordering::SeqCst), 8);
        let err = core
            .execute(
                "",
                player_task(PlayerTaskAction::Path(PlayerPath::default())),
            )
            .await
            .expect_err("sem servidor");
        assert!(matches!(err, CoreError::Unavailable(_)), "{err:?}");

        // Relé: o servidor remoto concede player.tasks ao cliente; path e stop vão a ele (uma vez).
        core.on_capabilities_update(
            client.link_id,
            CapabilitiesUpdate {
                capabilities: mb_core::capability::capabilities(
                    &[CLIENT_CAPABILITIES, &[names::PLAYER_TASKS]].concat(),
                ),
                reason: "relé".into(),
                extra: Default::default(),
            },
        );
        let r = core
            .execute(
                "",
                player_task(PlayerTaskAction::Path(PlayerPath::default())),
            )
            .await
            .expect("path pelo relé");
        assert_eq!(r.message, "client");
        core.execute("", stop_op()).await.expect("stop");
        assert_eq!(client_count.load(Ordering::SeqCst), 10);

        core.close_link(client.link_id, "fim");
        hc.abort();
        assert_eq!(core.session_count(), 0);
    }
}
