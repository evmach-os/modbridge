//! Teste de ponta a ponta: bridge completo em processo (Control API em TCP com porta
//! livre, Game Link em porta livre, sem pipe, sem mídia), sessão `mock-1` e clientes
//! gRPC gerados. Também conecta um shim falso pelo Game Link.

use std::time::Duration;

use futures::{SinkExt, StreamExt};
use mb_gamelink::ShimCodec;
use mb_proto::v1::bridge_message::Msg as BridgeMsg;
use mb_proto::v1::command::Op;
use mb_proto::v1::command_result::Payload;
use mb_proto::v1::companion_client::CompanionClient;
use mb_proto::v1::control_companion_request::Action;
use mb_proto::v1::events_client::EventsClient;
use mb_proto::v1::input_client::InputClient;
use mb_proto::v1::media_client::MediaClient;
use mb_proto::v1::npc_client::NpcClient;
use mb_proto::v1::perception_client::PerceptionClient;
use mb_proto::v1::player_client::PlayerClient;
use mb_proto::v1::session_client::SessionClient;
use mb_proto::v1::shim_message::Msg as ShimMsg;
use mb_proto::v1::world_client::WorldClient;
use mb_proto::v1::{
    BridgeMessage, CapabilitiesUpdate, ChatRequest, CommandResult, CompanionBreakBlock,
    CompanionCraft, CompanionEquip, CompanionExpression, CompanionMoveTo, CompanionPickUp,
    CompanionPlace, CompanionRename, ControlCompanionRequest, DespawnCompanionRequest, EntityRef,
    EntityState, Event, GetCapabilitiesRequest, GetCompanionInventoryRequest, GetInventoryRequest,
    GetMediaStatusRequest, GetNpcRequest, GetPerceptionRequest, GetPlayersRequest,
    GetPlayersResponse, GetWorldRequest, Hello, LinkPong, ListCompanionsRequest, ListNpcsRequest,
    ListSessionsRequest, LookRequest, MoveToRequest, PerceptionParams, PingRequest, ResultCode,
    Rotation, SelectSlotRequest, SendKeysRequest, SetBlockRequest, SetEntityParametersRequest,
    SetMovementRequest, SetPerceptionParamsRequest, Side, SpawnCompanionRequest,
    SpawnEntityRequest, SubscribeRequest, SwapHandsRequest, Value, Vec3, look_request,
};
use mb_proto::{protocol_version, shim_message};
use modbridge_bridge_app::{BridgeOptions, RunningBridge, start_bridge};
use tokio::net::TcpStream;
use tokio_util::codec::{FramedRead, FramedWrite};
use tonic::Code;
use tonic::transport::{Channel, Endpoint};

const MOCK: &str = "mock-1";

async fn start() -> (RunningBridge, Channel) {
    let bridge = start_bridge(BridgeOptions::for_tests())
        .await
        .expect("o bridge inicia");
    let addr = bridge.control_tcp_addr().expect("Control API em TCP");
    let channel = Endpoint::from_shared(format!("http://{addr}"))
        .expect("URI")
        .connect()
        .await
        .expect("cliente conecta");
    (bridge, channel)
}

async fn next_event(stream: &mut tonic::Streaming<Event>, ty: &str) -> Event {
    tokio::time::timeout(Duration::from_secs(5), async {
        loop {
            let ev = stream
                .message()
                .await
                .expect("stream sem erro")
                .expect("stream aberto");
            if ev.r#type == ty {
                return ev;
            }
        }
    })
    .await
    .unwrap_or_else(|_| panic!("evento {ty} não chegou em 5 s"))
}

fn id_of(e: &EntityState) -> String {
    e.r#ref.as_ref().map(|r| r.id.clone()).unwrap_or_default()
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn ready_line_and_ping() {
    let (bridge, channel) = start().await;
    let line = bridge.ready_line();
    assert!(
        line.starts_with("MODBRIDGE_READY control_pipe=- control_tcp=127.0.0.1:"),
        "{line}"
    );
    assert!(line.contains(" gamelink=127.0.0.1:"), "{line}");
    assert!(
        !line.contains(":0 ") && !line.ends_with(":0"),
        "portas reais: {line}"
    );

    let mut session = SessionClient::new(channel);
    let direct = session
        .ping(PingRequest {
            session: String::new(),
            client_time_us: 42,
            payload: vec![1, 2, 3],
        })
        .await
        .expect("ping direto")
        .into_inner();
    assert_eq!(direct.client_time_us, 42);
    assert_eq!(direct.payload, vec![1, 2, 3]);
    assert!(direct.bridge_time_us > 0);
    assert_eq!(direct.session, "");
    assert_eq!(direct.link_rtt_us, 0);

    let linked = session
        .ping(PingRequest {
            session: MOCK.into(),
            client_time_us: 1,
            payload: Vec::new(),
        })
        .await
        .expect("ping até o jogo")
        .into_inner();
    assert_eq!(linked.session, MOCK);
    assert!(linked.link_rtt_us > 0);

    bridge.shutdown("fim do teste").await;
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn sessions_and_capabilities() {
    let (bridge, channel) = start().await;
    let mut session = SessionClient::new(channel);
    let sessions = session
        .list_sessions(ListSessionsRequest {})
        .await
        .expect("sessões")
        .into_inner()
        .sessions;
    assert_eq!(sessions.len(), 1);
    let info = &sessions[0];
    assert_eq!(info.id, MOCK);
    assert_eq!(info.game, "mock");
    assert_eq!(info.sides, vec![Side::Both as i32]);
    assert!(info.process_id > 0);
    assert_eq!(info.protocol_version, Some(protocol_version()));

    let caps = session
        .get_capabilities(GetCapabilitiesRequest {
            session: String::new(),
        })
        .await
        .expect("capacidades")
        .into_inner();
    assert_eq!(caps.session, MOCK);
    let names: Vec<&str> = caps.capabilities.iter().map(|c| c.name.as_str()).collect();
    assert!(names.contains(&"player.movement"));
    assert!(names.contains(&"perception.hearing"));
    assert!(
        !names.iter().any(|n| n.starts_with("input.")),
        "sem mídia: {names:?}"
    );
    assert!(names.contains(&"player.inventory") && names.contains(&"player.equip"));
    // Protocolo 1.4: equipamento do companheiro.
    assert!(names.contains(&"companion.inventory"));
    // Protocolo 1.6: fabricar/colocar. Protocolo 1.8: mine/explore aposentadas, primitivas novas.
    assert!(names.contains(&"companion.craft"));
    assert!(!names.contains(&"companion.mine") && !names.contains(&"companion.explore"));
    assert!(names.contains(&"world.blocks") && names.contains(&"companion.dig"));
    // Protocolo 1.7: piloto automático do protagonista.
    assert!(names.contains(&"player.autopilot") && names.contains(&"player.tasks"));
    // Protocolo 1.9: companheira humana e RPGs.
    for n in [
        "companion.interact",
        "companion.abilities",
        "companion.appearance",
        "events.dialogue",
        "events.quest",
        "events.location",
        // Complemento do 1.9.
        "world.objects",
        // Protocolo 1.10.
        "companion.voice",
        // Protocolo 1.11.
        "coop.pose",
        "coop.puppet",
        "coop.combat",
        // Protocolo 1.15.
        "coop.progress",
        "coop.invite",
        "coop.menu",
        // Protocolo 1.13.
        "vr.status",
        "vr.pose",
        "vr.input",
        "vr.haptics",
        "vr.gesture",
        // Protocolo 1.14.
        "vr.rules",
    ] {
        assert!(names.contains(&n), "{n}");
    }
    assert_eq!(names.len(), 58);

    bridge.shutdown("fim do teste").await;
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn player_moves_with_set_movement() {
    let (bridge, channel) = start().await;
    let mut player = PlayerClient::new(channel.clone());
    let before = player
        .get_players(GetPlayersRequest::default())
        .await
        .expect("jogadores")
        .into_inner()
        .players;
    assert_eq!(before.len(), 1);
    assert_eq!(id_of(&before[0]), "mock-player");
    assert!(before[0].tags.iter().any(|t| t == "local"));
    let z0 = before[0].position.as_ref().map(|p| p.z).unwrap_or_default();

    let reply = player
        .set_movement(SetMovementRequest {
            session: MOCK.into(),
            forward: 1.0,
            duration_ms: 400,
            ..Default::default()
        })
        .await
        .expect("movimento")
        .into_inner();
    assert_eq!(reply.code, ResultCode::Ok as i32);
    tokio::time::sleep(Duration::from_millis(700)).await;

    let after = player
        .get_players(GetPlayersRequest::default())
        .await
        .expect("jogadores")
        .into_inner()
        .players;
    let z1 = after[0].position.as_ref().map(|p| p.z).unwrap_or_default();
    assert!(z1 - z0 > 0.5, "o jogador andou para +Z: {z0} → {z1}");

    let mut world = WorldClient::new(channel);
    let w = world
        .get_world(GetWorldRequest::default())
        .await
        .expect("mundo")
        .into_inner();
    assert_eq!(w.day_length_ms, 1_200_000);
    // Protocolo 1.3: identidade estável do save.
    assert_eq!(w.save_id, "mock-world");
    assert_eq!(w.save_name, "Mundo do mock");

    bridge.shutdown("fim do teste").await;
}

/// Protocolo 1.3: inventário do protagonista (`Player.GetInventory` / `SelectSlot` /
/// `SwapHands`) e `look` com `duration_ms`, pela Control API.
#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn player_inventory_and_smooth_look() {
    let (bridge, channel) = start().await;
    let mut player = PlayerClient::new(channel);

    let inv = player
        .get_inventory(GetInventoryRequest::default())
        .await
        .expect("inventário")
        .into_inner();
    assert_eq!(inv.hotbar.len(), 9);
    assert_eq!(inv.selected_slot, 0);
    assert_eq!(
        inv.main_hand.as_ref().map(|i| i.id.as_str()),
        Some("minecraft:diamond_sword")
    );
    assert_eq!((inv.food, inv.max_food), (14.0, 20.0));
    assert_eq!(inv.player.as_ref().map(|p| p.session.as_str()), Some(MOCK));

    let reply = player
        .select_slot(SelectSlotRequest {
            session: MOCK.into(),
            slot: 3,
            ..Default::default()
        })
        .await
        .expect("select_slot")
        .into_inner();
    assert_eq!(reply.code, ResultCode::Ok as i32);
    assert_eq!(
        reply.data.get("item").and_then(Value::as_str),
        Some("minecraft:shield")
    );

    let reply = player
        .swap_hands(SwapHandsRequest::default())
        .await
        .expect("swap_hands")
        .into_inner();
    assert_eq!(
        reply.data.get("off_hand").and_then(Value::as_str),
        Some("minecraft:shield")
    );
    let inv = player
        .get_inventory(GetInventoryRequest::default())
        .await
        .expect("inventário")
        .into_inner();
    assert_eq!(
        inv.off_hand.as_ref().map(|i| i.id.as_str()),
        Some("minecraft:shield")
    );

    for slot in [9, -1] {
        let err = player
            .select_slot(SelectSlotRequest {
                slot,
                ..Default::default()
            })
            .await
            .expect_err("slot fora da barra");
        assert_eq!(err.code(), Code::InvalidArgument, "slot {slot}");
    }

    let reply = player
        .look(LookRequest {
            target: Some(look_request::Target::Rotation(Rotation::new(30.0, 0.0))),
            duration_ms: Some(300),
            ..Default::default()
        })
        .await
        .expect("look com duration_ms")
        .into_inner();
    assert_eq!(reply.code, ResultCode::Ok as i32);

    bridge.shutdown("fim do teste").await;
}

/// Protocolo 1.2: `World.SetEntityParameters` no jogador do mock, com o evento
/// `entity.parameters_changed` e os valores em `EntityState.parameters`.
#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn mock_entity_parameters_end_to_end() {
    let (bridge, channel) = start().await;
    let mut events = EventsClient::new(channel.clone());
    let mut stream = events
        .subscribe(SubscribeRequest {
            session: MOCK.into(),
            types: vec!["entity.parameters_changed".into()],
            ..Default::default()
        })
        .await
        .expect("assinatura")
        .into_inner();

    let mut world = WorldClient::new(channel.clone());
    let reply = world
        .set_entity_parameters(SetEntityParametersRequest {
            session: MOCK.into(),
            entity_id: String::new(),
            parameters: [
                ("Emote".to_string(), Value::int(4)),
                ("Color".to_string(), Value::double(0.25)),
            ]
            .into_iter()
            .collect(),
        })
        .await
        .expect("set_entity_parameters")
        .into_inner();
    assert_eq!(reply.code, ResultCode::Ok as i32);
    let entity = reply.entity.expect("estado do jogador na resposta");
    assert_eq!(
        entity.parameters.get("Emote").and_then(Value::as_i64),
        Some(4)
    );

    let ev = next_event(&mut stream, "entity.parameters_changed").await;
    assert_eq!(
        ev.source.as_ref().map(|s| s.id.as_str()),
        Some("mock-player")
    );
    let changed = ev
        .data
        .get("changed")
        .and_then(Value::as_map)
        .expect("changed");
    assert_eq!(changed.get("Color").and_then(Value::as_f64), Some(0.25));

    let mut player = PlayerClient::new(channel.clone());
    let players = player
        .get_players(GetPlayersRequest::default())
        .await
        .expect("jogadores")
        .into_inner()
        .players;
    assert_eq!(
        players[0].parameters.get("Emote").and_then(Value::as_i64),
        Some(4)
    );

    // Parâmetro desconhecido → INVALID_ARGUMENT; pedido vazio é recusado no servidor.
    let err = world
        .set_entity_parameters(SetEntityParametersRequest {
            session: MOCK.into(),
            entity_id: String::new(),
            parameters: [("Nope".to_string(), Value::int(1))].into_iter().collect(),
        })
        .await
        .expect_err("parâmetro desconhecido");
    assert_eq!(err.code(), Code::InvalidArgument);
    let err = world
        .set_entity_parameters(SetEntityParametersRequest {
            session: MOCK.into(),
            ..Default::default()
        })
        .await
        .expect_err("sem parâmetros");
    assert_eq!(err.code(), Code::InvalidArgument);

    bridge.shutdown("fim do teste").await;
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn npcs_list_and_move_to() {
    let (bridge, channel) = start().await;
    let mut npc = NpcClient::new(channel);
    let npcs = npc
        .list_npcs(ListNpcsRequest {
            include_goals: true,
            ..Default::default()
        })
        .await
        .expect("NPCs")
        .into_inner()
        .npcs;
    assert!(npcs.len() >= 4);
    assert!(npcs.iter().all(|e| e.tags.iter().any(|t| t == "npc")));
    assert!(npcs.iter().all(|e| !e.goals.is_empty()));

    let start_pos = npc
        .get_npc(GetNpcRequest {
            session: MOCK.into(),
            npc_id: "mock-npc-1".into(),
        })
        .await
        .expect("NPC")
        .into_inner()
        .position
        .expect("posição");
    let target = Vec3::new(start_pos.x + 2.5, start_pos.y, start_pos.z);
    let reply = npc
        .move_to(MoveToRequest {
            session: MOCK.into(),
            npc_id: "mock-npc-1".into(),
            position: Some(target.clone()),
            speed: 1.0,
            stop_distance_m: 0.5,
        })
        .await
        .expect("move_to")
        .into_inner();
    assert_eq!(reply.code, ResultCode::Ok as i32);

    let mut arrived = false;
    for _ in 0..40 {
        tokio::time::sleep(Duration::from_millis(100)).await;
        let p = npc
            .get_npc(GetNpcRequest {
                session: MOCK.into(),
                npc_id: "mock-npc-1".into(),
            })
            .await
            .expect("NPC")
            .into_inner()
            .position
            .expect("posição");
        if p.distance_xz(&target) <= 0.8 {
            arrived = true;
            break;
        }
    }
    assert!(arrived, "o NPC chegou perto do alvo");

    let err = npc
        .get_npc(GetNpcRequest {
            session: MOCK.into(),
            npc_id: "nao-existe".into(),
        })
        .await
        .expect_err("NPC inexistente");
    assert_eq!(err.code(), Code::NotFound);

    bridge.shutdown("fim do teste").await;
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn companion_spawn_control_and_events() {
    let (bridge, channel) = start().await;
    let mut events = EventsClient::new(channel.clone());
    let mut stream = events
        .subscribe(SubscribeRequest {
            session: MOCK.into(),
            types: vec!["companion.*".into()],
            ..Default::default()
        })
        .await
        .expect("assinatura")
        .into_inner();

    let mut companion = CompanionClient::new(channel);
    let spawned = companion
        .spawn_companion(SpawnCompanionRequest {
            session: MOCK.into(),
            name: "Ajudante".into(),
            ..Default::default()
        })
        .await
        .expect("spawn")
        .into_inner();
    assert!(spawned.tags.iter().any(|t| t == "companion"));
    assert_eq!(spawned.name, "Ajudante");
    let cid = id_of(&spawned);

    let list = companion
        .list_companions(ListCompanionsRequest {
            session: MOCK.into(),
        })
        .await
        .expect("lista")
        .into_inner()
        .companions;
    assert!(list.iter().any(|c| id_of(c) == cid));

    let pos = spawned.position.expect("posição");
    let reply = companion
        .control_companion(ControlCompanionRequest {
            session: MOCK.into(),
            companion_id: cid.clone(),
            action: Some(Action::MoveTo(CompanionMoveTo {
                position: Some(Vec3::new(pos.x + 2.0, pos.y, pos.z)),
                speed: 1.0,
            })),
        })
        .await
        .expect("controle")
        .into_inner();
    assert_eq!(reply.code, ResultCode::Ok as i32);

    let finished = next_event(&mut stream, "companion.action_finished").await;
    assert_eq!(
        finished.source.as_ref().map(|s| s.id.as_str()),
        Some(cid.as_str())
    );
    assert_eq!(
        finished.data.get("action").and_then(|v| v.as_str()),
        Some("move_to")
    );
    assert_eq!(
        finished.data.get("success").and_then(|v| v.as_bool()),
        Some(true)
    );

    companion
        .despawn_companion(DespawnCompanionRequest {
            session: MOCK.into(),
            companion_id: cid.clone(),
        })
        .await
        .expect("despawn");
    let err = companion
        .control_companion(ControlCompanionRequest {
            session: MOCK.into(),
            companion_id: cid,
            action: Some(Action::Stop(Default::default())),
        })
        .await
        .expect_err("companheiro removido");
    assert_eq!(err.code(), Code::NotFound);

    bridge.shutdown("fim do teste").await;
}

/// O próximo `companion.action_finished` da ação `action` (pula os das outras ações).
async fn next_finished(stream: &mut tonic::Streaming<Event>, action: &str) -> Event {
    loop {
        let ev = next_event(stream, "companion.action_finished").await;
        if ev.data.get("action").and_then(Value::as_str) == Some(action) {
            return ev;
        }
    }
}

/// Protocolo 1.4: `Companion.GetCompanionInventory` e as ações `equip` e (1.8) `break_block` do mock, pela
/// Control API.
#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn companion_inventory_equip_and_mine() {
    let (bridge, channel) = start().await;
    let mut events = EventsClient::new(channel.clone());
    let mut stream = events
        .subscribe(SubscribeRequest {
            session: MOCK.into(),
            types: vec!["companion.action_finished".into()],
            ..Default::default()
        })
        .await
        .expect("assinatura")
        .into_inner();
    let mut companion = CompanionClient::new(channel.clone());
    let mut world = WorldClient::new(channel);

    let spawned = companion
        .spawn_companion(SpawnCompanionRequest {
            session: MOCK.into(),
            name: "Minerador".into(),
            ..Default::default()
        })
        .await
        .expect("spawn")
        .into_inner();
    let cid = id_of(&spawned);
    let pos = spawned.position.expect("posição");
    let inventory_request = GetCompanionInventoryRequest {
        session: MOCK.into(),
        companion_id: cid.clone(),
    };

    // Começa sem nada; `player` é a referência completa do companheiro.
    let inv = companion
        .get_companion_inventory(inventory_request.clone())
        .await
        .expect("inventário do companheiro")
        .into_inner();
    let owner = inv.player.as_ref().expect("player");
    assert_eq!(
        (
            owner.id.as_str(),
            owner.session.as_str(),
            owner.game.as_str()
        ),
        (cid.as_str(), MOCK, "mock")
    );
    assert!(inv.hotbar.is_empty() && inv.backpack.is_empty() && inv.armor.is_empty());
    assert_eq!(inv.main_hand.as_ref().map(|i| i.id.as_str()), Some(""));
    assert_eq!(inv.max_food, 0.0);
    let err = companion
        .get_companion_inventory(GetCompanionInventoryRequest::default())
        .await
        .expect_err("sem companion_id");
    assert_eq!(err.code(), Code::InvalidArgument);

    // Pega uma espada (vai para a mão) e uma picareta (vai para a mochila).
    for item in ["mock:item/iron_sword", "mock:item/iron_pickaxe"] {
        let ground = world
            .spawn_entity(SpawnEntityRequest {
                session: MOCK.into(),
                r#type: item.into(),
                position: Some(Vec3::new(pos.x + 1.0, pos.y, pos.z)),
                ..Default::default()
            })
            .await
            .expect("item no chão")
            .into_inner();
        let reply = companion
            .control_companion(ControlCompanionRequest {
                session: MOCK.into(),
                companion_id: cid.clone(),
                action: Some(Action::PickUp(CompanionPickUp {
                    entity_id: id_of(&ground),
                    ..Default::default()
                })),
            })
            .await
            .expect("pick_up")
            .into_inner();
        assert_eq!(reply.code, ResultCode::Ok as i32);
        let done = next_finished(&mut stream, "pick_up").await;
        assert_eq!(
            done.data.get("success").and_then(Value::as_bool),
            Some(true),
            "{item}"
        );
    }
    let inv = companion
        .get_companion_inventory(inventory_request.clone())
        .await
        .expect("inventário")
        .into_inner();
    assert_eq!(
        inv.main_hand.as_ref().map(|i| i.id.as_str()),
        Some("mock:item/iron_sword")
    );
    assert!(
        inv.backpack
            .iter()
            .any(|i| i.id == "mock:item/iron_pickaxe")
    );

    // equip: a picareta na mão principal.
    let reply = companion
        .control_companion(ControlCompanionRequest {
            session: MOCK.into(),
            companion_id: cid.clone(),
            action: Some(Action::Equip(CompanionEquip {
                item: "iron_pickaxe".into(),
                slot: "main".into(),
            })),
        })
        .await
        .expect("equip")
        .into_inner();
    assert_eq!(reply.data.get("slot").and_then(Value::as_str), Some("main"));
    assert_eq!(
        reply.data.get("item").and_then(Value::as_str),
        Some("mock:item/iron_pickaxe")
    );
    // Slot que não aceita o item → INVALID_ARGUMENT; item que ele não tem → NOT_FOUND.
    for (item, slot, code) in [
        ("iron_sword", "head", Code::InvalidArgument),
        ("diamond_hoe", "auto", Code::NotFound),
    ] {
        let err = companion
            .control_companion(ControlCompanionRequest {
                session: MOCK.into(),
                companion_id: cid.clone(),
                action: Some(Action::Equip(CompanionEquip {
                    item: item.into(),
                    slot: slot.into(),
                })),
            })
            .await
            .expect_err("equip inválido");
        assert_eq!(err.code(), code, "{item} em {slot}");
    }

    // break_block (protocolo 1.8): minério de ferro ao lado dele; a resposta é imediata e o fim
    // vem por evento. Ele escolhe a picareta sozinho.
    let here = companion
        .list_companions(ListCompanionsRequest {
            session: MOCK.into(),
        })
        .await
        .expect("list")
        .into_inner()
        .companions
        .into_iter()
        .find(|c| id_of(c) == cid)
        .and_then(|c| c.position)
        .expect("posição atual");
    let ore = Vec3::new((here.x + 1.0).floor(), 64.0, here.z.floor());
    world
        .set_block(SetBlockRequest {
            session: MOCK.into(),
            position: Some(ore.clone()),
            block: "minecraft:iron_ore".into(),
            ..Default::default()
        })
        .await
        .expect("set_block");
    let reply = companion
        .control_companion(ControlCompanionRequest {
            session: MOCK.into(),
            companion_id: cid.clone(),
            action: Some(Action::BreakBlock(CompanionBreakBlock {
                position: Some(Vec3::new(ore.x + 0.5, 64.5, ore.z + 0.5)),
                collect: true,
                ..Default::default()
            })),
        })
        .await
        .expect("break_block")
        .into_inner();
    assert_eq!(reply.code, ResultCode::Ok as i32);
    assert_eq!(
        reply.data.get("action").and_then(Value::as_str),
        Some("break_block")
    );
    let done = next_finished(&mut stream, "break_block").await;
    assert_eq!(
        done.source.as_ref().map(|s| s.id.as_str()),
        Some(cid.as_str())
    );
    assert_eq!(
        done.data.get("success").and_then(Value::as_bool),
        Some(true),
        "{:?}",
        done.data
    );
    assert_eq!(
        done.data.get("drop").and_then(Value::as_str),
        Some("minecraft:raw_iron x1")
    );

    // O drop ficou na mochila; a picareta está na mão.
    let inv = companion
        .get_companion_inventory(inventory_request)
        .await
        .expect("inventário")
        .into_inner();
    assert_eq!(
        inv.main_hand.as_ref().map(|i| i.id.as_str()),
        Some("mock:item/iron_pickaxe")
    );
    assert!(
        inv.backpack
            .iter()
            .any(|i| i.id == "minecraft:raw_iron" && i.count == 1)
    );

    bridge.shutdown("fim do teste").await;
}

/// Protocolo 1.5: a ação `rename` do companheiro pela Control API; o `ListCompanions` mostra o
/// nome novo; mais de 32 caracteres é `INVALID_ARGUMENT`.
#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn companion_rename() {
    let (bridge, channel) = start().await;
    let mut companion = CompanionClient::new(channel);
    let spawned = companion
        .spawn_companion(SpawnCompanionRequest {
            session: MOCK.into(),
            name: "Parceiro".into(),
            ..Default::default()
        })
        .await
        .expect("spawn")
        .into_inner();
    let cid = id_of(&spawned);
    let rename = |name: &str| ControlCompanionRequest {
        session: MOCK.into(),
        companion_id: cid.clone(),
        action: Some(Action::Rename(CompanionRename { name: name.into() })),
    };

    let reply = companion
        .control_companion(rename("Nova"))
        .await
        .expect("rename")
        .into_inner();
    assert_eq!(reply.code, ResultCode::Ok as i32);
    assert_eq!(
        reply.data.get("action").and_then(Value::as_str),
        Some("rename")
    );
    assert_eq!(reply.data.get("name").and_then(Value::as_str), Some("Nova"));
    let listed = companion
        .list_companions(ListCompanionsRequest {
            session: MOCK.into(),
        })
        .await
        .expect("list")
        .into_inner();
    let me = listed
        .companions
        .iter()
        .find(|c| id_of(c) == cid)
        .expect("o companheiro está na lista");
    assert_eq!(me.name, "Nova");

    let err = companion
        .control_companion(rename(&"x".repeat(33)))
        .await
        .expect_err("nome longo");
    assert_eq!(err.code(), Code::InvalidArgument);

    bridge.shutdown("fim do teste").await;
}

/// Protocolo 1.6: as ações novas do companheiro pela Control API (mock simplificado) —
/// `expression` (reflete em `EntityState.extra`), `craft`, `place`, `staircase`, `obtain` e
/// `explore`, com o andamento em `companion.task_progress`.
#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn companion_autonomy_and_appearance() {
    let (bridge, channel) = start().await;
    let mut events = EventsClient::new(channel.clone());
    let mut stream = events
        .subscribe(SubscribeRequest {
            session: MOCK.into(),
            types: vec![
                "companion.action_finished".into(),
                "companion.task_progress".into(),
            ],
            ..Default::default()
        })
        .await
        .expect("assinatura")
        .into_inner();
    let mut companion = CompanionClient::new(channel.clone());
    let mut world = WorldClient::new(channel);

    let spawned = companion
        .spawn_companion(SpawnCompanionRequest {
            session: MOCK.into(),
            name: "Parceiro".into(),
            ..Default::default()
        })
        .await
        .expect("spawn")
        .into_inner();
    let cid = id_of(&spawned);
    let pos = spawned.position.clone().expect("posição");
    // O estado traz a viseira, a antena e `powered`.
    assert_eq!(
        spawned.extra.get("face").and_then(Value::as_str),
        Some("neutral")
    );
    assert_eq!(
        spawned.extra.get("antenna").and_then(Value::as_str),
        Some("off")
    );
    assert_eq!(
        spawned.extra.get("powered").and_then(Value::as_bool),
        Some(true)
    );
    // Cores do corpo: vazio = padrão (azul).
    assert_eq!(spawned.extra.get("skin").and_then(Value::as_str), Some(""));
    let control = |action: Action| ControlCompanionRequest {
        session: MOCK.into(),
        companion_id: cid.clone(),
        action: Some(action),
    };

    // expression: responde na hora; o ListCompanions mostra a face, a antena e as cores.
    let reply = companion
        .control_companion(control(Action::Expression(CompanionExpression {
            face: "thinking".into(),
            duration_ms: 0,
            antenna: "on".into(),
            skin: "verde".into(),
        })))
        .await
        .expect("expression")
        .into_inner();
    assert_eq!(
        reply.data.get("action").and_then(Value::as_str),
        Some("expression")
    );
    assert_eq!(
        reply.data.get("face").and_then(Value::as_str),
        Some("thinking")
    );
    assert_eq!(
        reply.data.get("skin").and_then(Value::as_str),
        Some("verde")
    );
    let listed = companion
        .list_companions(ListCompanionsRequest {
            session: MOCK.into(),
        })
        .await
        .expect("list")
        .into_inner();
    let me = listed
        .companions
        .iter()
        .find(|c| id_of(c) == cid)
        .expect("o companheiro está na lista");
    assert_eq!(
        me.extra.get("face").and_then(Value::as_str),
        Some("thinking")
    );
    assert_eq!(me.extra.get("antenna").and_then(Value::as_str), Some("on"));
    assert_eq!(me.extra.get("skin").and_then(Value::as_str), Some("verde"));
    let err = companion
        .control_companion(control(Action::Expression(CompanionExpression {
            face: "sleepy".into(),
            ..Default::default()
        })))
        .await
        .expect_err("face desconhecida");
    assert_eq!(err.code(), Code::InvalidArgument);
    let err = companion
        .control_companion(control(Action::Expression(CompanionExpression {
            skin: "xadrez".into(),
            ..Default::default()
        })))
        .await
        .expect_err("cor desconhecida");
    assert_eq!(err.code(), Code::InvalidArgument);

    // craft sem material: a resposta é imediata e o fim vem por evento com o que falta.
    let reply = companion
        .control_companion(control(Action::Craft(CompanionCraft {
            item: "stick".into(),
            count: 1,
            station: String::new(),
        })))
        .await
        .expect("craft")
        .into_inner();
    assert_eq!(
        reply.data.get("action").and_then(Value::as_str),
        Some("craft")
    );
    let done = next_finished(&mut stream, "craft").await;
    assert_eq!(
        done.data.get("success").and_then(Value::as_bool),
        Some(false)
    );
    assert_eq!(
        done.data.get("reason").and_then(Value::as_str),
        Some("missing_materials")
    );
    let missing: Vec<&str> = done
        .data
        .get("missing")
        .and_then(Value::as_list)
        .map(|l| l.iter().filter_map(Value::as_str).collect())
        .unwrap_or_default();
    assert_eq!(missing, vec!["mock:oak_planks x2"]);

    // Pega 2 troncos do chão e fabrica 8 tábuas.
    let ground = world
        .spawn_entity(SpawnEntityRequest {
            session: MOCK.into(),
            r#type: "mock:item/oak_log".into(),
            position: Some(Vec3::new(pos.x + 1.0, pos.y, pos.z)),
            extra: [("count".to_string(), Value::from(2))]
                .into_iter()
                .collect(),
            ..Default::default()
        })
        .await
        .expect("troncos no chão")
        .into_inner();
    companion
        .control_companion(control(Action::PickUp(CompanionPickUp {
            entity_id: id_of(&ground),
            ..Default::default()
        })))
        .await
        .expect("pick_up");
    let done = next_finished(&mut stream, "pick_up").await;
    assert_eq!(
        done.data.get("success").and_then(Value::as_bool),
        Some(true)
    );
    companion
        .control_companion(control(Action::Craft(CompanionCraft {
            item: "planks".into(),
            count: 8,
            station: String::new(),
        })))
        .await
        .expect("craft");
    let done = next_finished(&mut stream, "craft").await;
    assert_eq!(
        done.data.get("success").and_then(Value::as_bool),
        Some(true)
    );
    assert_eq!(
        done.data.get("crafted").and_then(Value::as_str),
        Some("mock:oak_planks x8")
    );

    // place: uma tábua a 2 m (fora do caminho até o paredão).
    companion
        .control_companion(control(Action::Place(CompanionPlace {
            block: "oak_planks".into(),
            position: Some(Vec3::new(pos.x, 64.0, pos.z + 2.0)),
            pick_up_after: false,
            face: String::new(),
        })))
        .await
        .expect("place");
    let done = next_finished(&mut stream, "place").await;
    assert_eq!(
        done.data.get("success").and_then(Value::as_bool),
        Some(true)
    );
    assert_eq!(
        done.data.get("block").and_then(Value::as_str),
        Some("mock:oak_planks")
    );

    bridge.shutdown("fim do teste").await;
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn perception_report_and_params() {
    let (bridge, channel) = start().await;
    let mut perception = PerceptionClient::new(channel);
    let report = perception
        .get_perception(GetPerceptionRequest {
            session: MOCK.into(),
            observer_id: "mock-npc-1".into(),
        })
        .await
        .expect("percepção")
        .into_inner();
    assert_eq!(
        report.observer.as_ref().map(|o| o.id.as_str()),
        Some("mock-npc-1")
    );
    assert_eq!(
        report.observer.as_ref().map(|o| o.session.as_str()),
        Some(MOCK)
    );
    assert!(report.params.is_some());

    perception
        .set_perception_params(SetPerceptionParamsRequest {
            session: MOCK.into(),
            observer_id: String::new(),
            params: Some(PerceptionParams {
                fov_deg: 90.0,
                vision_range_m: 20.0,
                hearing_range_m: 20.0,
                occlusion: true,
                hearing_threshold: 0.1,
            }),
        })
        .await
        .expect("parâmetros");
    let report = perception
        .get_perception(GetPerceptionRequest {
            session: MOCK.into(),
            observer_id: String::new(),
        })
        .await
        .expect("percepção do jogador")
        .into_inner();
    assert_eq!(report.params.map(|p| p.fov_deg), Some(90.0));

    let err = perception
        .set_perception_params(SetPerceptionParamsRequest {
            session: MOCK.into(),
            observer_id: String::new(),
            params: Some(PerceptionParams {
                fov_deg: -1.0,
                ..Default::default()
            }),
        })
        .await
        .expect_err("parâmetros inválidos");
    assert_eq!(err.code(), Code::InvalidArgument);

    bridge.shutdown("fim do teste").await;
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn subscribe_receives_chat_and_filters_session() {
    let (bridge, channel) = start().await;
    let mut events = EventsClient::new(channel.clone());
    let mut chat_stream = events
        .subscribe(SubscribeRequest {
            types: vec!["player.chat".into()],
            ..Default::default()
        })
        .await
        .expect("assinatura")
        .into_inner();
    let mut other_session = events
        .subscribe(SubscribeRequest {
            session: "outra-1".into(),
            ..Default::default()
        })
        .await
        .expect("assinatura")
        .into_inner();

    let mut player = PlayerClient::new(channel);
    player
        .chat(ChatRequest {
            session: MOCK.into(),
            message: "olá, mundo".into(),
            ..Default::default()
        })
        .await
        .expect("chat");

    let ev = next_event(&mut chat_stream, "player.chat").await;
    assert_eq!(ev.session, MOCK);
    assert_eq!(
        ev.data.get("message").and_then(|v| v.as_str()),
        Some("olá, mundo")
    );
    assert_eq!(ev.source.map(|s| s.id), Some("mock-player".to_string()));
    assert!(ev.timestamp_ms > 0);

    let nothing = tokio::time::timeout(Duration::from_millis(300), other_session.message()).await;
    assert!(
        nothing.is_err(),
        "o filtro de sessão bloqueia eventos de mock-1"
    );

    bridge.shutdown("fim do teste").await;
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn errors_map_to_grpc_codes() {
    let (bridge, channel) = start().await;
    let mut player = PlayerClient::new(channel.clone());
    let err = player
        .get_players(GetPlayersRequest {
            session: "nao-existe-1".into(),
        })
        .await
        .expect_err("sessão inexistente");
    assert_eq!(err.code(), Code::NotFound);

    let mut input = InputClient::new(channel.clone());
    let err = input
        .send_keys(SendKeysRequest::default())
        .await
        .expect_err("sem mídia");
    assert_eq!(err.code(), Code::Unavailable);

    let mut media = MediaClient::new(channel);
    let err = media
        .get_media_status(GetMediaStatusRequest {})
        .await
        .expect_err("sem mídia");
    assert_eq!(err.code(), Code::Unavailable);

    bridge.shutdown("fim do teste").await;
}

// ---------------------------------------------------------------------------
// Shim falso pelo Game Link
// ---------------------------------------------------------------------------

type ShimReader = FramedRead<tokio::net::tcp::OwnedReadHalf, ShimCodec>;
type ShimWriter = FramedWrite<tokio::net::tcp::OwnedWriteHalf, ShimCodec>;

fn fake_hello(major: u32, caps: &[&str]) -> mb_proto::v1::ShimMessage {
    let mut pv = protocol_version();
    pv.major = major;
    shim_message(ShimMsg::Hello(Hello {
        protocol_version: Some(pv),
        game: "fake".into(),
        game_version: "1.0".into(),
        side: Side::Both as i32,
        instance_id: "fake-instance".into(),
        capabilities: mb_core::capability::capabilities(caps),
        shim_version: "teste".into(),
        process_id: 1234,
        extra: Default::default(),
    }))
}

async fn connect_shim(addr: std::net::SocketAddr) -> (ShimReader, ShimWriter) {
    let stream = TcpStream::connect(addr)
        .await
        .expect("conecta no Game Link");
    stream.set_nodelay(true).expect("nodelay");
    let (rd, wr) = stream.into_split();
    (
        FramedRead::new(rd, ShimCodec::default()),
        FramedWrite::new(wr, ShimCodec::default()),
    )
}

async fn read_bridge(reader: &mut ShimReader) -> BridgeMessage {
    tokio::time::timeout(Duration::from_secs(5), reader.next())
        .await
        .expect("resposta do bridge a tempo")
        .expect("conexão aberta")
        .expect("frame válido")
}

/// Responde comandos como um shim simples: `get_players` com um jogador; o resto
/// `UNSUPPORTED`. Responde pings.
async fn run_fake_shim(mut rd: ShimReader, mut wr: ShimWriter) {
    while let Some(Ok(msg)) = rd.next().await {
        let reply = match msg.msg {
            Some(BridgeMsg::Command(cmd)) => {
                let result = match cmd.op {
                    Some(Op::GetPlayers(_)) => CommandResult {
                        request_id: cmd.request_id,
                        code: ResultCode::Ok as i32,
                        message: String::new(),
                        payload: Some(Payload::Players(GetPlayersResponse {
                            players: vec![EntityState {
                                r#ref: Some(EntityRef::new("", "", "fake-player")),
                                r#type: "fake:player".into(),
                                tags: vec!["player".into(), "local".into()],
                                alive: true,
                                ..Default::default()
                            }],
                        })),
                    },
                    _ => CommandResult {
                        request_id: cmd.request_id,
                        code: ResultCode::Unsupported as i32,
                        message: "não suportado pelo shim falso".into(),
                        payload: None,
                    },
                };
                Some(shim_message(ShimMsg::Result(result)))
            }
            Some(BridgeMsg::Ping(p)) => Some(shim_message(ShimMsg::Pong(LinkPong {
                nonce: p.nonce,
                sent_us: p.sent_us,
            }))),
            Some(BridgeMsg::Goodbye(_)) => break,
            _ => None,
        };
        if let Some(reply) = reply {
            if wr.send(reply).await.is_err() {
                break;
            }
        }
    }
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn gamelink_fake_shim_end_to_end() {
    let (bridge, channel) = start().await;
    let addr = bridge.gamelink_addr();

    // Versão incompatível é recusada.
    let (mut bad_rd, mut bad_wr) = connect_shim(addr).await;
    bad_wr.send(fake_hello(2, &[])).await.expect("hello");
    match read_bridge(&mut bad_rd).await.msg {
        Some(BridgeMsg::HelloAck(ack)) => {
            assert!(!ack.accepted);
            assert!(!ack.reason.is_empty());
        }
        other => panic!("esperava HelloAck, veio {other:?}"),
    }

    // Shim válido.
    let (mut rd, mut wr) = connect_shim(addr).await;
    wr.send(fake_hello(1, &["player.query"]))
        .await
        .expect("hello");
    let ack = match read_bridge(&mut rd).await.msg {
        Some(BridgeMsg::HelloAck(ack)) => ack,
        other => panic!("esperava HelloAck, veio {other:?}"),
    };
    assert!(ack.accepted, "{}", ack.reason);
    assert_eq!(ack.session_id, "fake-1");
    assert_eq!(ack.heartbeat_interval_ms, 1000);
    assert_eq!(ack.link_timeout_ms, 5000);
    let shim = tokio::spawn(run_fake_shim(rd, wr));

    let mut session = SessionClient::new(channel.clone());
    let sessions = session
        .list_sessions(ListSessionsRequest {})
        .await
        .expect("sessões")
        .into_inner()
        .sessions;
    assert_eq!(sessions.len(), 2);

    // Comando roteado até o shim e de volta.
    let mut player = PlayerClient::new(channel.clone());
    let players = player
        .get_players(GetPlayersRequest {
            session: "fake-1".into(),
        })
        .await
        .expect("players do shim")
        .into_inner()
        .players;
    assert_eq!(players.len(), 1);
    let r = players[0].r#ref.clone().expect("ref");
    assert_eq!(
        (r.game.as_str(), r.session.as_str(), r.id.as_str()),
        ("fake", "fake-1", "fake-player")
    );

    // Capacidade não declarada → UNIMPLEMENTED (sem chegar ao shim).
    let err = player
        .set_movement(SetMovementRequest {
            session: "fake-1".into(),
            forward: 1.0,
            ..Default::default()
        })
        .await
        .expect_err("sem player.movement");
    assert_eq!(err.code(), Code::Unimplemented);

    // Duas sessões e `session` vazio → FAILED_PRECONDITION.
    let err = player
        .get_players(GetPlayersRequest::default())
        .await
        .expect_err("ambíguo");
    assert_eq!(err.code(), Code::FailedPrecondition);

    // Ping até o shim pelo Game Link.
    let pong = session
        .ping(PingRequest {
            session: "fake-1".into(),
            client_time_us: 0,
            payload: Vec::new(),
        })
        .await
        .expect("ping do link")
        .into_inner();
    assert_eq!(pong.session, "fake-1");
    assert!(pong.link_rtt_us > 0);

    // O shim cai: a sessão fecha.
    shim.abort();
    let _ = shim.await;
    let mut closed = false;
    for _ in 0..50 {
        let n = session
            .list_sessions(ListSessionsRequest {})
            .await
            .expect("sessões")
            .into_inner()
            .sessions
            .len();
        if n == 1 {
            closed = true;
            break;
        }
        tokio::time::sleep(Duration::from_millis(100)).await;
    }
    assert!(closed, "a sessão fake-1 fecha quando o link cai");

    drop((bad_rd, bad_wr));
    bridge.shutdown("fim do teste").await;
}

fn capabilities_update(caps: &[&str], reason: &str) -> mb_proto::v1::ShimMessage {
    shim_message(ShimMsg::Capabilities(CapabilitiesUpdate {
        capabilities: mb_core::capability::capabilities(caps),
        reason: reason.into(),
        extra: Default::default(),
    }))
}

fn names_in(ev: &Event, key: &str) -> Vec<String> {
    ev.data
        .get(key)
        .and_then(|v| v.as_list())
        .unwrap_or_default()
        .iter()
        .filter_map(|v| v.as_str())
        .map(str::to_string)
        .collect()
}

async fn capability_names(session: &mut SessionClient<Channel>, id: &str) -> Vec<String> {
    session
        .get_capabilities(GetCapabilitiesRequest { session: id.into() })
        .await
        .expect("capacidades")
        .into_inner()
        .capabilities
        .into_iter()
        .map(|c| c.name)
        .collect()
}

/// Protocolo 1.1: um shim (1.0 no Hello, mesmo major) troca as capacidades do link em
/// tempo de execução; o host vê o evento `session.capabilities_changed` e o resultado em
/// `GetCapabilities`, e a checagem de capacidade dos comandos acompanha.
#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn gamelink_capabilities_update_end_to_end() {
    let (bridge, channel) = start().await;
    let addr = bridge.gamelink_addr();

    let mut events = EventsClient::new(channel.clone());
    let mut changes = events
        .subscribe(SubscribeRequest {
            session: "fake-1".into(),
            types: vec!["session.capabilities_changed".into()],
            ..Default::default()
        })
        .await
        .expect("assinatura")
        .into_inner();

    let (mut rd, mut wr) = connect_shim(addr).await;
    let mut hello = fake_hello(1, &["player.query"]);
    if let Some(ShimMsg::Hello(h)) = hello.msg.as_mut() {
        h.protocol_version = Some(mb_proto::v1::ProtocolVersion { major: 1, minor: 0 });
    }
    wr.send(hello).await.expect("hello");
    let ack = match read_bridge(&mut rd).await.msg {
        Some(BridgeMsg::HelloAck(ack)) => ack,
        other => panic!("esperava HelloAck, veio {other:?}"),
    };
    assert!(ack.accepted, "{}", ack.reason);
    assert_eq!(ack.session_id, "fake-1");
    assert_eq!(ack.protocol_version, Some(protocol_version()));
    assert_eq!(protocol_version().minor, mb_proto::PROTOCOL_MINOR);

    let mut session = SessionClient::new(channel.clone());
    assert_eq!(
        capability_names(&mut session, "fake-1").await,
        vec!["player.query".to_string()]
    );

    // Ganha world.time e npc.query.
    wr.send(capabilities_update(
        &["player.query", "world.time", "npc.query"],
        "entrou no servidor de teste",
    ))
    .await
    .expect("update");
    let ev = next_event(&mut changes, "session.capabilities_changed").await;
    assert_eq!(ev.session, "fake-1");
    assert_eq!(
        names_in(&ev, "added"),
        vec!["world.time".to_string(), "npc.query".to_string()]
    );
    assert!(names_in(&ev, "removed").is_empty());
    assert_eq!(
        ev.data.get("reason").and_then(|v| v.as_str()),
        Some("entrou no servidor de teste")
    );
    assert_eq!(ev.data.get("game").and_then(|v| v.as_str()), Some("fake"));
    let names = capability_names(&mut session, "fake-1").await;
    assert_eq!(
        names,
        vec![
            "player.query".to_string(),
            "world.time".to_string(),
            "npc.query".to_string()
        ]
    );
    let listed = session
        .list_sessions(ListSessionsRequest {})
        .await
        .expect("sessões")
        .into_inner()
        .sessions;
    let fake = listed
        .iter()
        .find(|s| s.id == "fake-1")
        .expect("fake-1 listada");
    assert_eq!(
        fake.capabilities.len(),
        3,
        "SessionInfo acompanha a mudança"
    );

    // Perde tudo: player.query some e o comando é recusado no bridge (UNIMPLEMENTED: o
    // jogo "fake" não tem adaptador que declare a capacidade).
    wr.send(capabilities_update(&[], "permissões revogadas"))
        .await
        .expect("update");
    let ev = next_event(&mut changes, "session.capabilities_changed").await;
    assert!(names_in(&ev, "added").is_empty());
    assert_eq!(
        names_in(&ev, "removed"),
        vec![
            "player.query".to_string(),
            "world.time".to_string(),
            "npc.query".to_string()
        ]
    );
    assert!(capability_names(&mut session, "fake-1").await.is_empty());
    let mut player = PlayerClient::new(channel.clone());
    let err = player
        .get_players(GetPlayersRequest {
            session: "fake-1".into(),
        })
        .await
        .expect_err("sem player.query");
    assert_eq!(err.code(), Code::Unimplemented);

    // Volta a declarar player.query: o comando chega ao shim de novo.
    wr.send(capabilities_update(
        &["player.query"],
        "permissões restauradas",
    ))
    .await
    .expect("update");
    let _ = next_event(&mut changes, "session.capabilities_changed").await;
    let shim = tokio::spawn(run_fake_shim(rd, wr));
    let players = player
        .get_players(GetPlayersRequest {
            session: "fake-1".into(),
        })
        .await
        .expect("players do shim")
        .into_inner()
        .players;
    assert_eq!(players.len(), 1);

    shim.abort();
    let _ = shim.await;
    bridge.shutdown("fim do teste").await;
}
