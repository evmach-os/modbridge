//! O adaptador comum com um jogo de dois lados: cada operação vai ao lado certo, com relé e com um lado faltando.

use std::sync::Arc;

use mb_core::RouteTarget;
use mb_core::capability::names;
use mb_core::capability::{GAME_CAPABILITIES, requirement};
use mb_core::sides::{route_for, side_for};
use mb_core::{AdapterRegistry, ChannelTransport, Core, CoreConfig, CoreError};
use mb_proto::protocol_version;
use mb_proto::v1::Side;
use mb_proto::v1::bridge_message::Msg as BridgeMsg;
use mb_proto::v1::command::Op;
use mb_proto::v1::control_companion_request::Action as CompanionAction;
use mb_proto::v1::player_task_request::Action as PlayerTaskAction;
use mb_proto::v1::{
    CapabilitiesUpdate, ChatRequest, CommandResult, CompanionAppearance, CompanionBreakBlock,
    CompanionCraft, CompanionEquip, CompanionExplore, CompanionExpression, CompanionInteract,
    CompanionMine, CompanionObtain, CompanionPlace, CompanionRename, CompanionStaircase,
    CompanionWait, CompanionWalk, ControlCompanionRequest, GetPlayersRequest, Hello, JumpRequest,
    ListNpcsRequest, ResultCode, SetMovementRequest, SetTimeRequest,
};

const GAME_ID: &str = "dois-lados";

/// Capacidades do lado cliente.
const CLIENT_CAPABILITIES: &[&str] = &[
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
const SERVER_CAPABILITIES: &[&str] = &[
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
    let client: Vec<&str> = all_ops()
        .iter()
        .filter(|op| route_for(op) == RouteTarget::Side(Side::Client))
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
        assert_ne!(route_for(&op), RouteTarget::Any);
        assert_ne!(route_for(&op), RouteTarget::Local);
        // Protocolo 1.1: operações de servidor preferem o servidor (relé pelo cliente).
        if side_for(&op) == Side::Server {
            assert_eq!(
                route_for(&op),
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
        side_for(&Op::SetEntityParameters(Default::default())),
        Side::Server
    );
    // Protocolo 1.8: nenhuma capacidade de um lado satisfaz uma ação aposentada.
    for op in retired_ops() {
        assert!(requirement(&op).is_retired());
        assert!(!requirement(&op).is_satisfied_by(|c| GAME_CAPABILITIES.contains(&c)));
    }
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
    let core = Core::new(CoreConfig::default(), AdapterRegistry::new());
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
    assert_eq!(server.session_id, "dois-lados-1");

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
    assert_eq!(client.session_id, "dois-lados-1");
    assert!(!client.new_session);
    let info = core.session_info("dois-lados-1").expect("sessão");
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
    let core = Core::new(CoreConfig::default(), AdapterRegistry::new());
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
    PlayerActivate, PlayerCollect, PlayerEat, PlayerMineBlock, PlayerPath, PlayerPlace, PlayerScan,
    PlayerSmelt, PlayerStop, PlayerTaskRequest, PlayerWalk,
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
    for op in autopilot_ops() {
        assert_eq!(side_for(&op), Side::Client);
        assert_eq!(route_for(&op), RouteTarget::Side(Side::Client));
        assert!(requirement(&op).is_satisfied_by(|c| CLIENT_CAPABILITIES.contains(&c)));
        assert!(!requirement(&op).is_satisfied_by(|c| SERVER_CAPABILITIES.contains(&c)));
    }
    for op in server_task_ops() {
        assert_eq!(side_for(&op), Side::Server);
        // Com relé: o cliente num servidor remoto atende se o servidor conceder player.tasks.
        assert_eq!(route_for(&op), RouteTarget::Prefer(Side::Server));
        assert!(requirement(&op).is_satisfied_by(|c| SERVER_CAPABILITIES.contains(&c)));
        assert!(!requirement(&op).is_satisfied_by(|c| CLIENT_CAPABILITIES.contains(&c)));
    }
    // stop (e o pedido sem ação): os dois lados.
    let empty = Op::PlayerTask(PlayerTaskRequest::default());
    for op in [stop_op(), empty] {
        assert_eq!(side_for(&op), Side::Both);
        assert_eq!(route_for(&op), RouteTarget::All);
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
    let core = Core::new(CoreConfig::default(), AdapterRegistry::new());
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

/// Um jogo de um link só recebe tudo nele. O que ele já soube fazer e perdeu (de volta ao menu) é "agora não"; o que ele
/// nunca anunciou é "não sabe".
#[tokio::test]
async fn a_single_link_gets_everything_and_what_it_lost_is_only_unavailable() {
    let core = Core::new(CoreConfig::default(), AdapterRegistry::new());
    let (transport, rx) = ChannelTransport::new("jogo");
    let link = core
        .open_link(
            &hello(Side::Both, &[names::PLAYER_JUMP, names::NPC_QUERY]),
            transport,
        )
        .expect("jogo");
    let count = Arc::new(AtomicUsize::new(0));
    let answers = spawn_counter(core.clone(), link.link_id, rx, "jogo", count.clone());
    for op in [
        Op::Jump(JumpRequest::default()),
        Op::ListNpcs(ListNpcsRequest::default()),
    ] {
        assert_eq!(core.execute("", op).await.expect("sabe").message, "jogo");
    }
    core.on_capabilities_update(
        link.link_id,
        CapabilitiesUpdate {
            capabilities: mb_core::capability::capabilities(&[names::PLAYER_JUMP]),
            reason: "menu".into(),
            extra: Default::default(),
        },
    );
    let lost = core.execute("", Op::ListNpcs(ListNpcsRequest::default()));
    assert!(matches!(lost.await, Err(CoreError::Unavailable(_))));
    let never = core.execute("", Op::SetTime(SetTimeRequest::default()));
    assert!(matches!(never.await, Err(CoreError::Unsupported(_))));
    answers.abort();
}
