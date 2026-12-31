//! Testes do jogo simulado.

use super::*;
use mb_core::{AdapterRegistry, CoreConfig, EventFilter};
use mb_proto::v1::command::Op;
use mb_proto::v1::command_result::Payload;
use mb_proto::v1::control_companion_request::Action;
use mb_proto::v1::{
    ChatRequest, Command, CommandResult, CompanionCraft, CompanionEquip, CompanionExpression,
    CompanionGive, CompanionMoveTo, CompanionPickUp, CompanionPlace, CompanionRename,
    ControlCompanionRequest, GetCompanionInventoryRequest, GetInventoryRequest, GetNpcRequest,
    GetPerceptionRequest, GetPlayersRequest, GetWorldRequest, InventoryState,
    ListCompanionsRequest, ListNpcsRequest, LookRequest, MoveToRequest, PerceptionParams,
    ResultCode, Rotation, SelectSlotRequest, SetBlockRequest, SetEntityParametersRequest,
    SetMovementRequest, SetPerceptionParamsRequest, SpawnCompanionRequest, SpawnEntityRequest,
    SwapHandsRequest, TeleportRequest, UseItemRequest, Value, Vec3, look_request,
};

fn cmd(op: Op) -> Command {
    Command {
        request_id: 7,
        timeout_ms: 2000,
        op: Some(op),
    }
}

fn run(world: &mut MockWorld, op: Op) -> CommandResult {
    let r = world.apply(cmd(op));
    assert_eq!(r.request_id, 7, "request_id é preservado");
    r
}

fn ticks(world: &mut MockWorld, n: usize) {
    for _ in 0..n {
        world.tick(TICK_MS);
    }
}

fn position(world: &MockWorld, id: &str) -> Vec3 {
    world
        .entity_state(id)
        .and_then(|e| e.position)
        .expect("entidade com posição")
}

fn take_events(world: &mut MockWorld) -> Vec<mb_proto::v1::Event> {
    world.take_snapshot().map(|s| s.events).unwrap_or_default()
}

#[test]
fn capabilities_are_all_game_capabilities() {
    // Protocolo 1.7: + player.autopilot e player.tasks. Protocolo 1.8: + world.blocks e
    // companion.dig, − companion.mine e companion.explore. Protocolo 1.9: + companion.interact,
    // companion.abilities, companion.appearance, events.dialogue, events.quest, events.location;
    // complemento do 1.9: + world.objects. Protocolo 1.10: + companion.voice.
    // Protocolo 1.11: + coop.pose, coop.puppet, coop.combat.
    // Protocolo 1.13: + vr.status, vr.pose, vr.input, vr.haptics, vr.gesture. Protocolo 1.14: + vr.rules.
    // Protocolo 1.15: + coop.progress, coop.invite, coop.menu.
    assert_eq!(CAPABILITIES.len(), 58);
    assert!(CAPABILITIES.contains(&"world.objects"));
    assert!(CAPABILITIES.contains(&"player.autopilot"));
    assert!(CAPABILITIES.contains(&"player.tasks"));
    // Protocolo 1.3: inventário do protagonista.
    assert!(CAPABILITIES.contains(&"player.inventory"));
    assert!(CAPABILITIES.contains(&"player.equip"));
    // Protocolo 1.4: equipamento do companheiro.
    assert!(CAPABILITIES.contains(&"companion.inventory"));
    // Protocolo 1.6: fabricar/colocar.
    assert!(CAPABILITIES.contains(&"companion.craft"));
    // Protocolo 1.8: leitura de blocos e quebrar um bloco; mine/explore aposentadas.
    assert!(CAPABILITIES.contains(&"world.blocks"));
    assert!(CAPABILITIES.contains(&"companion.dig"));
    assert!(!CAPABILITIES.contains(&"companion.mine"));
    assert!(!CAPABILITIES.contains(&"companion.explore"));
    assert!(
        CAPABILITIES
            .iter()
            .all(|c| !c.starts_with("input.") && !c.starts_with("media."))
    );
    let h = hello("x");
    assert_eq!(h.game, "mock");
    assert_eq!(h.side(), Side::Both);
    let look = h
        .capabilities
        .iter()
        .find(|c| c.name == "player.look")
        .expect("player.look");
    assert!(look.params.contains_key("convention"));
    // Protocolo 1.2: entity.parameters com a lista de nomes graváveis.
    let params = h
        .capabilities
        .iter()
        .find(|c| c.name == "entity.parameters")
        .expect("entity.parameters");
    let writable: Vec<&str> = params
        .params
        .get("writable")
        .and_then(Value::as_list)
        .map(|l| l.iter().filter_map(Value::as_str).collect())
        .unwrap_or_default();
    assert_eq!(writable, vec!["Emote", "Wave", "Color"]);
}

fn set_params(world: &mut MockWorld, entity_id: &str, pairs: &[(&str, Value)]) -> CommandResult {
    run(
        world,
        Op::SetEntityParameters(SetEntityParametersRequest {
            session: String::new(),
            entity_id: entity_id.to_string(),
            parameters: pairs
                .iter()
                .map(|(k, v)| ((*k).to_string(), v.clone()))
                .collect(),
        }),
    )
}

#[test]
fn player_parameters_are_settable_and_emit_event() {
    let mut w = MockWorld::new(1, "mock-1");
    let _ = w.take_snapshot();
    let player = w.entity_state(PLAYER_ID).expect("jogador");
    assert_eq!(
        player.parameters.get("Emote").and_then(Value::as_i64),
        Some(0)
    );
    assert_eq!(
        player.parameters.get("Wave").and_then(Value::as_bool),
        Some(false)
    );
    assert_eq!(
        player.parameters.get("Color").and_then(Value::as_f64),
        Some(0.0)
    );
    let npc = w.entity_state("mock-npc-1").expect("npc");
    assert!(npc.parameters.is_empty(), "só o jogador tem parâmetros");

    // entity_id vazio = jogador; double sem fração vira int; int vira double.
    let r = set_params(
        &mut w,
        "",
        &[
            ("Emote", Value::double(3.0)),
            ("Wave", Value::bool(true)),
            ("Color", Value::int(1)),
        ],
    );
    assert_eq!(r.code, ResultCode::Ok as i32, "{}", r.message);
    let player = w.entity_state(PLAYER_ID).expect("jogador");
    assert_eq!(player.parameters.get("Emote"), Some(&Value::int(3)));
    assert_eq!(player.parameters.get("Wave"), Some(&Value::bool(true)));
    assert_eq!(player.parameters.get("Color"), Some(&Value::double(1.0)));

    let snap = w.take_snapshot().expect("snapshot com a mudança");
    let ev = snap
        .events
        .iter()
        .find(|e| e.r#type == "entity.parameters_changed")
        .expect("evento entity.parameters_changed");
    assert_eq!(ev.source.as_ref().map(|s| s.id.as_str()), Some(PLAYER_ID));
    let changed = ev
        .data
        .get("changed")
        .and_then(Value::as_map)
        .expect("changed");
    assert_eq!(changed.len(), 3);
    assert_eq!(changed.get("Emote"), Some(&Value::int(3)));
    assert!(
        snap.entities.iter().any(
            |e| e.r#ref.as_ref().is_some_and(|r| r.id == PLAYER_ID) && !e.parameters.is_empty()
        ),
        "o delta leva o jogador com os parâmetros"
    );

    // Mesmo valor: OK sem evento.
    let r = set_params(&mut w, PLAYER_ID, &[("Wave", Value::bool(true))]);
    assert_eq!(r.code, ResultCode::Ok as i32);
    assert!(
        !take_events(&mut w)
            .iter()
            .any(|e| e.r#type == "entity.parameters_changed")
    );
}

#[test]
fn invalid_parameters_are_rejected() {
    let mut w = MockWorld::new(1, "mock-1");
    let r = set_params(&mut w, "", &[("Nope", Value::int(1))]);
    assert_eq!(r.code, ResultCode::InvalidArgument as i32);
    assert!(r.message.contains("Nope"), "{}", r.message);
    let r = set_params(&mut w, "", &[("Emote", Value::double(1.5))]);
    assert_eq!(
        r.code,
        ResultCode::InvalidArgument as i32,
        "int não aceita fração"
    );
    let r = set_params(&mut w, "", &[("Wave", Value::string("sim"))]);
    assert_eq!(r.code, ResultCode::InvalidArgument as i32);
    let r = set_params(&mut w, "mock-npc-1", &[("Emote", Value::int(1))]);
    assert_eq!(
        r.code,
        ResultCode::InvalidArgument as i32,
        "NPC sem parâmetros"
    );
    let r = set_params(&mut w, "nao-existe", &[("Emote", Value::int(1))]);
    assert_eq!(r.code, ResultCode::NotFound as i32);
    // Tudo ou nada: o valor válido do mesmo pedido não foi aplicado.
    let r = set_params(
        &mut w,
        "",
        &[("Emote", Value::int(2)), ("Nope", Value::int(1))],
    );
    assert_eq!(r.code, ResultCode::InvalidArgument as i32);
    let player = w.entity_state(PLAYER_ID).expect("jogador");
    assert_eq!(player.parameters.get("Emote"), Some(&Value::int(0)));
}

#[test]
fn first_snapshot_is_full_and_then_deltas() {
    let mut w = MockWorld::new(1, "mock-1");
    let first = w.take_snapshot().expect("snapshot inicial");
    assert!(first.full);
    assert_eq!(first.seq, 1);
    assert!(first.world.is_some());
    let ids: Vec<String> = first
        .entities
        .iter()
        .filter_map(|e| e.r#ref.as_ref().map(|r| r.id.clone()))
        .collect();
    for id in [
        PLAYER_ID,
        "mock-npc-1",
        "mock-npc-2",
        "mock-npc-3",
        "mock-npc-4",
        "mock-item-1",
    ] {
        assert!(ids.iter().any(|i| i == id), "falta {id}");
    }
    let npc = first
        .entities
        .iter()
        .find(|e| e.r#ref.as_ref().is_some_and(|r| r.id == "mock-npc-1"))
        .expect("npc");
    assert!(!npc.goals.is_empty(), "snapshot completo traz goals");
    assert_eq!(
        npc.r#ref.as_ref().map(|r| r.session.as_str()),
        Some("mock-1")
    );

    ticks(&mut w, 40);
    let delta = w.take_snapshot().expect("NPCs andando geram delta");
    assert!(!delta.full);
    assert_eq!(delta.seq, 2);

    w.request_full_snapshot();
    assert!(w.take_snapshot().expect("resync").full);
}

#[test]
fn same_seed_same_world() {
    let mut a = MockWorld::new(99, "s");
    let mut b = MockWorld::new(99, "s");
    ticks(&mut a, 200);
    ticks(&mut b, 200);
    for id in ["mock-npc-1", "mock-npc-3", "mock-npc-4"] {
        assert_eq!(position(&a, id), position(&b, id));
    }
}

#[test]
fn set_movement_moves_player_and_duration_releases() {
    let mut w = MockWorld::new(1, "s");
    let start = position(&w, PLAYER_ID);
    let r = run(
        &mut w,
        Op::SetMovement(SetMovementRequest {
            forward: 1.0,
            duration_ms: 500,
            ..Default::default()
        }),
    );
    assert_eq!(r.code, ResultCode::Ok as i32);
    ticks(&mut w, 10);
    let moved = position(&w, PLAYER_ID);
    // yaw 0 = +Z: ~4.3 m/s por 0,5 s.
    assert!(moved.z - start.z > 1.5, "andou para +Z: {moved:?}");
    ticks(&mut w, 10);
    let after = position(&w, PLAYER_ID);
    assert!((after.z - moved.z).abs() < 1e-9, "duração acabou, parou");
}

#[test]
fn look_and_teleport() {
    let mut w = MockWorld::new(1, "s");
    let r = run(
        &mut w,
        Op::Look(LookRequest {
            target: Some(look_request::Target::Position(Vec3::new(
                -10.0,
                64.0 + 1.62,
                0.0,
            ))),
            ..Default::default()
        }),
    );
    assert_eq!(r.code, ResultCode::Ok as i32);
    let rot = w
        .entity_state(PLAYER_ID)
        .and_then(|e| e.rotation)
        .expect("rotação");
    assert!(
        (rot.yaw - 90.0).abs() < 0.5,
        "olhar para -X é yaw 90: {}",
        rot.yaw
    );

    let r = run(&mut w, Op::Look(LookRequest::default()));
    assert_eq!(r.code, ResultCode::InvalidArgument as i32);

    let r = run(
        &mut w,
        Op::Teleport(TeleportRequest {
            position: Some(Vec3::new(5.0, 64.0, 5.0)),
            ..Default::default()
        }),
    );
    assert_eq!(r.code, ResultCode::Ok as i32);
    assert_eq!(position(&w, PLAYER_ID), Vec3::new(5.0, 64.0, 5.0));
}

#[test]
fn players_and_npcs_queries() {
    let mut w = MockWorld::new(1, "s");
    match run(&mut w, Op::GetPlayers(GetPlayersRequest::default())).payload {
        Some(Payload::Players(p)) => {
            assert_eq!(p.players.len(), 1);
            assert!(p.players[0].tags.iter().any(|t| t == "local"));
        }
        other => panic!("payload inesperado {other:?}"),
    }
    match run(&mut w, Op::ListNpcs(ListNpcsRequest::default())).payload {
        Some(Payload::Npcs(n)) => {
            assert_eq!(n.npcs.len(), 4);
            assert!(n.npcs.iter().all(|e| e.tags.iter().any(|t| t == "npc")));
            assert!(
                n.npcs.iter().all(|e| e.goals.is_empty()),
                "goals só com include_goals"
            );
        }
        other => panic!("payload inesperado {other:?}"),
    }
    match run(
        &mut w,
        Op::ListNpcs(ListNpcsRequest {
            near: Some(Vec3::new(0.0, 64.0, 0.0)),
            radius_m: 9.0,
            limit: 2,
            include_goals: true,
            ..Default::default()
        }),
    )
    .payload
    {
        Some(Payload::Npcs(n)) => {
            assert_eq!(n.npcs.len(), 2);
            assert!(n.npcs.iter().all(|e| !e.goals.is_empty()));
        }
        other => panic!("payload inesperado {other:?}"),
    }
    let r = run(
        &mut w,
        Op::GetNpc(GetNpcRequest {
            npc_id: "nao-existe".into(),
            ..Default::default()
        }),
    );
    assert_eq!(r.code, ResultCode::NotFound as i32);
}

#[test]
fn move_to_walks_and_reports_goal() {
    let mut w = MockWorld::new(1, "s");
    let target = Vec3::new(6.0, 64.0, 10.0);
    let r = run(
        &mut w,
        Op::MoveTo(MoveToRequest {
            npc_id: "mock-npc-1".into(),
            position: Some(target.clone()),
            speed: 1.0,
            stop_distance_m: 0.5,
            ..Default::default()
        }),
    );
    assert_eq!(r.code, ResultCode::Ok as i32);
    ticks(&mut w, 2);
    let goals = w.entity_state("mock-npc-1").expect("npc").goals;
    assert!(goals.iter().any(|g| g.name == "move_to" && g.running));
    // ~55 ticks para chegar (2 m/s); depois o aldeão espera 1 s antes de vagar de novo.
    ticks(&mut w, 62);
    let p = position(&w, "mock-npc-1");
    assert!(p.distance_xz(&target) <= 0.6, "chegou: {p:?}");
    let goals = w.entity_state("mock-npc-1").expect("npc").goals;
    assert!(goals.iter().any(|g| g.name == "move_to" && !g.running));
    let events = take_events(&mut w);
    assert!(events.iter().any(|e| e.r#type == "entity.goal_changed"));
}

#[test]
fn wandering_npc_does_not_freeze_at_the_wall() {
    for seed in 1..=10 {
        let mut w = MockWorld::new(seed, "s");
        run(
            &mut w,
            Op::Teleport(TeleportRequest {
                entity_id: "mock-npc-1".into(),
                position: Some(Vec3::new(8.0, 64.0, 0.5)),
                keep_rotation: true,
                ..Default::default()
            }),
        );
        let (mut last, mut still) = (position(&w, "mock-npc-1"), 0);
        for _ in 0..180_000 / TICK_MS {
            ticks(&mut w, 1);
            let now = position(&w, "mock-npc-1");
            still = if now.distance_xz(&last) < 1e-6 {
                still + TICK_MS
            } else {
                0
            };
            assert!(still < 20_000, "semente {seed}: parado em {now:?}");
            last = now;
        }
    }
}

#[test]
fn companion_lifecycle_with_action_events() {
    let mut w = MockWorld::new(1, "s");
    let state = match run(&mut w, Op::SpawnCompanion(SpawnCompanionRequest::default())).payload {
        Some(Payload::Entity(e)) => e,
        other => panic!("payload inesperado {other:?}"),
    };
    assert!(state.tags.iter().any(|t| t == "companion"));
    assert_eq!(state.r#type, COMPANION_TYPE);
    let cid = state.r#ref.expect("ref").id;
    let events = take_events(&mut w);
    assert!(events.iter().any(|e| e.r#type == "entity.spawned"));

    // move_to → action_finished(success)
    let r = run(
        &mut w,
        Op::ControlCompanion(ControlCompanionRequest {
            companion_id: cid.clone(),
            action: Some(Action::MoveTo(CompanionMoveTo {
                position: Some(Vec3::new(4.0, 64.0, 4.0)),
                speed: 1.0,
            })),
            ..Default::default()
        }),
    );
    assert_eq!(r.code, ResultCode::Ok as i32);
    ticks(&mut w, 60);
    let events = take_events(&mut w);
    let finished = events
        .iter()
        .find(|e| e.r#type == "companion.action_finished")
        .expect("action_finished");
    assert_eq!(
        finished.data.get("action").and_then(|v| v.as_str()),
        Some("move_to")
    );
    assert_eq!(
        finished.data.get("success").and_then(|v| v.as_bool()),
        Some(true)
    );

    // pick_up da maçã → inventário; give → jogador recebe.
    let r = run(
        &mut w,
        Op::ControlCompanion(ControlCompanionRequest {
            companion_id: cid.clone(),
            action: Some(Action::PickUp(CompanionPickUp {
                item: "apple".into(),
                ..Default::default()
            })),
            ..Default::default()
        }),
    );
    assert_eq!(r.code, ResultCode::Ok as i32);
    ticks(&mut w, 80);
    assert!(w.entity_state("mock-item-1").is_none(), "a maçã foi pega");
    let r = run(
        &mut w,
        Op::ControlCompanion(ControlCompanionRequest {
            companion_id: cid.clone(),
            action: Some(Action::Give(CompanionGive::default())),
            ..Default::default()
        }),
    );
    assert_eq!(r.code, ResultCode::Ok as i32);
    ticks(&mut w, 80);
    let player = w.entity_state(PLAYER_ID).expect("jogador");
    let inv = player
        .extra
        .get("inventory")
        .and_then(|v| v.as_list().map(|l| l.len()))
        .unwrap_or(0);
    assert_eq!(inv, 1, "o jogador recebeu a maçã");

    // Ação sem item no inventário.
    let r = run(
        &mut w,
        Op::ControlCompanion(ControlCompanionRequest {
            companion_id: cid,
            action: Some(Action::Give(CompanionGive::default())),
            ..Default::default()
        }),
    );
    assert_eq!(r.code, ResultCode::InvalidArgument as i32);
}

#[test]
fn perception_sees_hears_and_respects_walls() {
    let mut w = MockWorld::new(1, "s");
    // Jogador em (0, 64, 0) olhando para +Z; aldeão em (6, 64, 4) fica fora de 120°? Não:
    // ângulo ~56°, dentro de 60°.
    let report = w.perception(PLAYER_ID).expect("relatório");
    assert!(
        report
            .seen
            .iter()
            .any(|s| s.entity.as_ref().is_some_and(|r| r.id == "mock-npc-1"))
    );
    assert!(report.params.is_some());

    // Parede em x = 10: atrás dela o jogador não vê.
    run(
        &mut w,
        Op::Teleport(TeleportRequest {
            entity_id: "mock-npc-2".into(),
            position: Some(Vec3::new(14.0, 64.0, 0.0)),
            ..Default::default()
        }),
    );
    run(
        &mut w,
        Op::Look(LookRequest {
            target: Some(look_request::Target::Position(Vec3::new(14.0, 65.0, 0.0))),
            ..Default::default()
        }),
    );
    let report = w.perception(PLAYER_ID).expect("relatório");
    assert!(
        !report
            .seen
            .iter()
            .any(|s| s.entity.as_ref().is_some_and(|r| r.id == "mock-npc-2")),
        "a parede bloqueia a visão"
    );
    // Sem oclusão, aparece com line_of_sight = false.
    run(
        &mut w,
        Op::SetPerceptionParams(SetPerceptionParamsRequest {
            observer_id: PLAYER_ID.into(),
            params: Some(PerceptionParams {
                fov_deg: 120.0,
                vision_range_m: 32.0,
                hearing_range_m: 16.0,
                occlusion: false,
                hearing_threshold: 0.05,
            }),
            ..Default::default()
        }),
    );
    let report = w.perception(PLAYER_ID).expect("relatório");
    let guard = report
        .seen
        .iter()
        .find(|s| s.entity.as_ref().is_some_and(|r| r.id == "mock-npc-2"))
        .expect("visto sem oclusão");
    assert!(!guard.line_of_sight);

    // Audição: uma fala do aldeão é ouvida pelo jogador, com atenuação.
    run(
        &mut w,
        Op::Say(mb_proto::v1::SayRequest {
            npc_id: "mock-npc-1".into(),
            text: "olá".into(),
            ..Default::default()
        }),
    );
    let report = match run(
        &mut w,
        Op::GetPerception(GetPerceptionRequest {
            observer_id: PLAYER_ID.into(),
            ..Default::default()
        }),
    )
    .payload
    {
        Some(Payload::Perception(p)) => p,
        other => panic!("payload inesperado {other:?}"),
    };
    let voice = report
        .heard
        .iter()
        .find(|h| h.sound == "mock:voice")
        .expect("ouviu a fala");
    assert!(voice.volume > 0.0 && voice.volume < voice.source_volume);
    assert_eq!(voice.category, "voice");

    // Parâmetros inválidos.
    let r = run(
        &mut w,
        Op::SetPerceptionParams(SetPerceptionParamsRequest {
            params: Some(PerceptionParams {
                fov_deg: 0.0,
                ..Default::default()
            }),
            ..Default::default()
        }),
    );
    assert_eq!(r.code, ResultCode::InvalidArgument as i32);
}

#[test]
fn npcs_emit_sounds_and_perception_changes() {
    let mut w = MockWorld::new(3, "s");
    ticks(&mut w, 300);
    let events = take_events(&mut w);
    assert!(events.iter().any(|e| e.r#type == "sound.played"));
    assert!(events.iter().any(|e| e.r#type == "perception.changed"));
}

#[test]
fn chat_emits_event_and_commands_do_not() {
    let mut w = MockWorld::new(1, "s");
    take_events(&mut w);
    run(
        &mut w,
        Op::Chat(ChatRequest {
            message: "olá mundo".into(),
            ..Default::default()
        }),
    );
    run(
        &mut w,
        Op::Chat(ChatRequest {
            message: "/time set day".into(),
            ..Default::default()
        }),
    );
    let chats: Vec<_> = take_events(&mut w)
        .into_iter()
        .filter(|e| e.r#type == "player.chat")
        .collect();
    assert_eq!(chats.len(), 1);
    assert_eq!(
        chats[0].data.get("message").and_then(|v| v.as_str()),
        Some("olá mundo")
    );
}

#[test]
fn set_block_and_world() {
    let mut w = MockWorld::new(1, "s");
    let r = run(
        &mut w,
        Op::SetBlock(SetBlockRequest {
            position: Some(Vec3::new(1.5, 64.0, 1.5)),
            block: "mock:stone".into(),
            ..Default::default()
        }),
    );
    assert_eq!(r.code, ResultCode::Ok as i32);
    assert!(w.blocks.contains_key(&(1, 64, 1)));
    let r = run(
        &mut w,
        Op::SetBlock(SetBlockRequest {
            position: Some(Vec3::new(1.5, 64.0, 1.5)),
            block: "air".into(),
            ..Default::default()
        }),
    );
    assert_eq!(r.code, ResultCode::Ok as i32);
    assert!(!w.blocks.contains_key(&(1, 64, 1)));
}

/// Protocolo 1.3: o `WorldState` traz a identidade estável do save, a mesma em qualquer mundo.
#[test]
fn world_state_has_save_identity() {
    let mut w = MockWorld::new(1, "s");
    for world in ["", "mock:caves"] {
        let r = run(
            &mut w,
            Op::GetWorld(GetWorldRequest {
                world: world.into(),
                ..Default::default()
            }),
        );
        assert_eq!(r.code, ResultCode::Ok as i32, "{}", r.message);
        match r.payload {
            Some(Payload::World(state)) => {
                assert_eq!(state.save_id, "mock-world");
                assert_eq!(state.save_name, "Mundo do mock");
            }
            other => panic!("esperava world, veio {other:?}"),
        }
    }
}

// ---- Protocolo 1.3: inventário do protagonista e mira suave ----------------

fn inventory(world: &mut MockWorld) -> InventoryState {
    match run(world, Op::GetInventory(GetInventoryRequest::default())).payload {
        Some(Payload::Inventory(inv)) => inv,
        other => panic!("esperava inventory, veio {other:?}"),
    }
}

/// Dados do `CommandReply` de uma resposta OK.
fn reply_data(r: &CommandResult) -> std::collections::HashMap<String, Value> {
    assert_eq!(r.code, ResultCode::Ok as i32, "{}", r.message);
    match &r.payload {
        Some(Payload::Reply(reply)) => reply.data.clone(),
        other => panic!("esperava reply, veio {other:?}"),
    }
}

fn select(world: &mut MockWorld, slot: i32) -> CommandResult {
    run(
        world,
        Op::SelectSlot(SelectSlotRequest {
            slot,
            ..Default::default()
        }),
    )
}

fn use_hand(world: &mut MockWorld, hand: &str, hold_ms: i64) -> CommandResult {
    run(
        world,
        Op::UseItem(UseItemRequest {
            hand: hand.into(),
            hold_ms,
            ..Default::default()
        }),
    )
}

#[test]
fn inventory_starts_as_in_the_contract() {
    let mut w = MockWorld::new(1, "s");
    let inv = inventory(&mut w);
    assert_eq!(inv.player.as_ref().map(|p| p.id.as_str()), Some(PLAYER_ID));
    let ids: Vec<&str> = inv.hotbar.iter().map(|i| i.id.as_str()).collect();
    assert_eq!(
        ids,
        vec![
            "minecraft:diamond_sword",
            "minecraft:bow",
            "minecraft:cooked_beef",
            "minecraft:shield",
            "",
            "",
            "",
            "",
            ""
        ]
    );
    for (n, item) in inv.hotbar.iter().enumerate() {
        assert_eq!(item.slot, n as i32, "slot preenchido também quando vazio");
    }
    assert_eq!(inv.hotbar[4].count, 0);
    assert_eq!(inv.hotbar[0].kinds, vec!["sword", "melee", "weapon"]);
    assert_eq!(inv.hotbar[1].kinds, vec!["bow", "ranged", "weapon"]);
    assert_eq!(inv.hotbar[3].kinds, vec!["shield"]);
    let beef = &inv.hotbar[2];
    assert_eq!((beef.count, beef.max_count), (8, 64));
    assert_eq!(beef.kinds, vec!["food"]);
    assert_eq!(beef.extra.get("nutrition").and_then(Value::as_i64), Some(8));
    assert_eq!(
        beef.extra.get("saturation").and_then(Value::as_f64),
        Some(12.8)
    );

    assert_eq!(inv.selected_slot, 0);
    let main = inv.main_hand.as_ref().expect("main_hand");
    assert_eq!(
        (main.slot, main.id.as_str()),
        (0, "minecraft:diamond_sword")
    );
    let off = inv.off_hand.as_ref().expect("off_hand");
    assert_eq!((off.slot, off.id.as_str(), off.count), (-1, "", 0));
    assert!(inv.armor.is_empty());

    assert_eq!(inv.backpack.len(), 1, "a mochila só traz slots ocupados");
    let arrows = &inv.backpack[0];
    assert_eq!(
        (arrows.slot, arrows.id.as_str(), arrows.count),
        (9, "minecraft:arrow", 32)
    );
    assert_eq!(arrows.kinds, vec!["ammo", "arrow"]);

    assert_eq!((inv.food, inv.max_food, inv.saturation), (14.0, 20.0, 0.0));
    assert_eq!((START_FOOD, MAX_FOOD), (14.0, 20.0));
}

#[test]
fn select_slot_changes_main_hand_and_rejects_invalid_slot() {
    let mut w = MockWorld::new(1, "s");
    let d = reply_data(&select(&mut w, 1));
    assert_eq!(d.get("slot").and_then(Value::as_i64), Some(1));
    assert_eq!(d.get("item").and_then(Value::as_str), Some("minecraft:bow"));
    let inv = inventory(&mut w);
    assert_eq!(inv.selected_slot, 1);
    let main = inv.main_hand.as_ref().expect("main_hand");
    assert_eq!((main.slot, main.id.as_str()), (1, "minecraft:bow"));

    // Slot vazio: mão principal vazia (com o slot preenchido).
    let d = reply_data(&select(&mut w, 8));
    assert_eq!(d.get("item").and_then(Value::as_str), Some(""));
    let main = inventory(&mut w).main_hand.expect("main_hand");
    assert_eq!((main.slot, main.id.as_str(), main.count), (8, "", 0));

    for slot in [-1, 9, 35] {
        let r = select(&mut w, slot);
        assert_eq!(r.code, ResultCode::InvalidArgument as i32, "slot {slot}");
    }
    assert_eq!(
        inventory(&mut w).selected_slot,
        8,
        "slot inválido não muda a seleção"
    );
}

#[test]
fn swap_hands_swaps_main_and_off_hand() {
    let mut w = MockWorld::new(1, "s");
    reply_data(&select(&mut w, 3));
    let d = reply_data(&run(&mut w, Op::SwapHands(SwapHandsRequest::default())));
    assert_eq!(d.get("main_hand").and_then(Value::as_str), Some(""));
    assert_eq!(
        d.get("off_hand").and_then(Value::as_str),
        Some("minecraft:shield")
    );
    let inv = inventory(&mut w);
    assert_eq!(
        (inv.hotbar[3].slot, inv.hotbar[3].id.as_str()),
        (3, ""),
        "o escudo saiu da barra"
    );
    let off = inv.off_hand.as_ref().expect("off_hand");
    assert_eq!((off.slot, off.id.as_str()), (-1, "minecraft:shield"));
    assert_eq!(inv.main_hand.as_ref().map(|i| i.id.as_str()), Some(""));

    // Com a espada na mão: espada vai para a secundária e o escudo volta para o slot 0.
    reply_data(&select(&mut w, 0));
    let d = reply_data(&run(&mut w, Op::SwapHands(SwapHandsRequest::default())));
    assert_eq!(
        d.get("main_hand").and_then(Value::as_str),
        Some("minecraft:shield")
    );
    assert_eq!(
        d.get("off_hand").and_then(Value::as_str),
        Some("minecraft:diamond_sword")
    );
    let inv = inventory(&mut w);
    assert_eq!(inv.hotbar[0].id, "minecraft:shield");
    assert_eq!(
        inv.off_hand.map(|i| i.id),
        Some("minecraft:diamond_sword".to_string())
    );
}

#[test]
fn eating_raises_food_and_spends_one() {
    let mut w = MockWorld::new(1, "s");
    reply_data(&select(&mut w, 2));

    // Segurou pouco: não come nem gasta.
    let d = reply_data(&use_hand(&mut w, "main", EAT_HOLD_MS - 1));
    assert_eq!(d.get("eaten").and_then(Value::as_bool), Some(false));
    let inv = inventory(&mut w);
    assert_eq!((inv.food, inv.hotbar[2].count), (14.0, 8));

    let d = reply_data(&use_hand(&mut w, "main", 1600));
    assert_eq!(
        d.get("item").and_then(Value::as_str),
        Some("minecraft:cooked_beef")
    );
    assert_eq!(d.get("eaten").and_then(Value::as_bool), Some(true));
    assert_eq!(d.get("nutrition").and_then(Value::as_i64), Some(8));
    assert_eq!(d.get("count").and_then(Value::as_i64), Some(7));
    let inv = inventory(&mut w);
    assert_eq!(inv.food, 20.0, "14 + 8, limitado a 20");
    assert_eq!(inv.saturation, 12.8);
    assert_eq!(inv.hotbar[2].count, 7);
    assert_eq!(inv.main_hand.map(|i| i.count), Some(7));

    // A mão usada é a que come: bife na secundária, espada na principal.
    reply_data(&run(&mut w, Op::SwapHands(SwapHandsRequest::default())));
    reply_data(&select(&mut w, 0));
    let d = reply_data(&use_hand(&mut w, "off", EAT_HOLD_MS));
    assert_eq!(d.get("eaten").and_then(Value::as_bool), Some(true));
    assert_eq!(d.get("count").and_then(Value::as_i64), Some(6));
    let inv = inventory(&mut w);
    assert_eq!(inv.off_hand.map(|i| i.count), Some(6));
    assert_eq!(inv.hotbar[0].id, "minecraft:diamond_sword");
}

#[test]
fn shooting_spends_an_arrow_and_shield_blocks() {
    let mut w = MockWorld::new(1, "s");
    reply_data(&select(&mut w, 1));
    let d = reply_data(&use_hand(&mut w, "main", 1000));
    assert_eq!(d.get("item").and_then(Value::as_str), Some("minecraft:bow"));
    assert_eq!(d.get("shot").and_then(Value::as_bool), Some(true));
    assert_eq!(d.get("arrows").and_then(Value::as_i64), Some(31));
    let inv = inventory(&mut w);
    assert_eq!((inv.backpack[0].slot, inv.backpack[0].count), (9, 31));

    // Sem flechas: não atira, e a pilha some da mochila.
    for _ in 0..31 {
        reply_data(&use_hand(&mut w, "main", 1000));
    }
    let d = reply_data(&use_hand(&mut w, "main", 1000));
    assert_eq!(d.get("shot").and_then(Value::as_bool), Some(false));
    assert_eq!(d.get("arrows").and_then(Value::as_i64), Some(0));
    assert!(inventory(&mut w).backpack.is_empty());

    // Escudo na mão secundária: bloqueia pelo tempo segurado.
    reply_data(&select(&mut w, 3));
    reply_data(&run(&mut w, Op::SwapHands(SwapHandsRequest::default())));
    let d = reply_data(&use_hand(&mut w, "off", 1500));
    assert_eq!(d.get("hand").and_then(Value::as_str), Some("off"));
    assert_eq!(
        d.get("item").and_then(Value::as_str),
        Some("minecraft:shield")
    );
    assert_eq!(d.get("blocking").and_then(Value::as_bool), Some(true));
    assert_eq!(d.get("blocking_ms").and_then(Value::as_i64), Some(1500));
}

#[test]
fn look_accepts_duration_and_turns_at_once() {
    let mut w = MockWorld::new(1, "s");
    let d = reply_data(&run(
        &mut w,
        Op::Look(LookRequest {
            target: Some(look_request::Target::Rotation(Rotation::new(45.0, 10.0))),
            duration_ms: Some(800),
            ..Default::default()
        }),
    ));
    assert_eq!(
        d.get("duration_ms").and_then(Value::as_i64),
        Some(0),
        "o mock gira na hora"
    );
    let rot = w
        .entity_state(PLAYER_ID)
        .and_then(|e| e.rotation)
        .expect("rotação");
    assert!(
        (rot.yaw - 45.0).abs() < 1e-3 && (rot.pitch - 10.0).abs() < 1e-3,
        "{rot:?}"
    );
}

// ---- Protocolo 1.4: equipamento, inventário e mineração do companheiro ----

fn spawn_companion(world: &mut MockWorld) -> String {
    match run(world, Op::SpawnCompanion(SpawnCompanionRequest::default())).payload {
        Some(Payload::Entity(e)) => e.r#ref.expect("ref").id,
        other => panic!("esperava entity, veio {other:?}"),
    }
}

fn control(world: &mut MockWorld, cid: &str, action: Action) -> CommandResult {
    run(
        world,
        Op::ControlCompanion(ControlCompanionRequest {
            companion_id: cid.to_string(),
            action: Some(action),
            ..Default::default()
        }),
    )
}

fn companion_inventory(world: &mut MockWorld, cid: &str) -> InventoryState {
    let r = run(
        world,
        Op::GetCompanionInventory(GetCompanionInventoryRequest {
            companion_id: cid.to_string(),
            ..Default::default()
        }),
    );
    match r.payload {
        Some(Payload::Inventory(inv)) => inv,
        other => panic!("esperava inventory, veio {other:?} ({})", r.message),
    }
}

/// Cria um item no chão a 1 m do companheiro, manda ele pegar e devolve os eventos até o fim.
fn pick_up_new(
    world: &mut MockWorld,
    cid: &str,
    ty: &str,
    extra: std::collections::HashMap<String, Value>,
) -> Vec<mb_proto::v1::Event> {
    let pos = position(world, cid);
    let r = run(
        world,
        Op::SpawnEntity(SpawnEntityRequest {
            r#type: ty.to_string(),
            position: Some(Vec3::new(pos.x + 1.0, pos.y, pos.z)),
            extra,
            ..Default::default()
        }),
    );
    let item_id = match r.payload {
        Some(Payload::Entity(e)) => e.r#ref.expect("ref").id,
        other => panic!("esperava entity, veio {other:?}"),
    };
    let r = control(
        world,
        cid,
        Action::PickUp(CompanionPickUp {
            entity_id: item_id.clone(),
            ..Default::default()
        }),
    );
    assert_eq!(r.code, ResultCode::Ok as i32, "{}", r.message);
    ticks(world, 20);
    assert!(world.entity_state(&item_id).is_none(), "{ty} foi pego");
    take_events(world)
}

/// O `companion.action_finished` da ação `action`.
fn finished<'a>(events: &'a [mb_proto::v1::Event], action: &str) -> &'a mb_proto::v1::Event {
    events
        .iter()
        .find(|e| {
            e.r#type == "companion.action_finished"
                && e.data.get("action").and_then(Value::as_str) == Some(action)
        })
        .unwrap_or_else(|| panic!("sem companion.action_finished de {action}"))
}

fn strings(v: Option<&Value>) -> Vec<String> {
    v.and_then(Value::as_list)
        .map(|l| {
            l.iter()
                .filter_map(Value::as_str)
                .map(str::to_string)
                .collect()
        })
        .unwrap_or_default()
}

#[test]
fn companion_inventory_and_equip() {
    let mut w = MockWorld::new(1, "s");
    let cid = spawn_companion(&mut w);
    let inv = companion_inventory(&mut w, &cid);
    assert_eq!(
        inv.player.as_ref().map(|p| p.id.as_str()),
        Some(cid.as_str())
    );
    assert!(inv.hotbar.is_empty());
    assert_eq!((inv.food, inv.max_food), (0.0, 0.0));
    let main = inv.main_hand.as_ref().expect("main_hand");
    assert_eq!((main.slot, main.id.as_str(), main.count), (-1, "", 0));
    assert!(inv.armor.is_empty() && inv.backpack.is_empty());

    // Arma na mão, armadura no corpo, o resto na mochila.
    for item in [
        "mock:item/iron_sword",
        "mock:item/iron_pickaxe",
        "mock:item/iron_helmet",
        "mock:item/apple",
    ] {
        pick_up_new(&mut w, &cid, item, std::collections::HashMap::new());
    }
    let inv = companion_inventory(&mut w, &cid);
    let main = inv.main_hand.as_ref().expect("main_hand");
    assert_eq!(main.id, "mock:item/iron_sword");
    assert_eq!(main.kinds, vec!["sword", "melee", "weapon"]);
    assert_eq!(main.extra.get("slot").and_then(Value::as_str), Some("main"));
    assert_eq!(inv.armor.len(), 1);
    assert_eq!(inv.armor[0].id, "mock:item/iron_helmet");
    assert_eq!(
        inv.armor[0].extra.get("slot").and_then(Value::as_str),
        Some("head")
    );
    let backpack: Vec<&str> = inv.backpack.iter().map(|i| i.id.as_str()).collect();
    assert_eq!(backpack, vec!["mock:item/iron_pickaxe", "mock:item/apple"]);
    assert_eq!((inv.backpack[0].slot, inv.backpack[1].slot), (0, 1));
    assert_eq!(inv.backpack[0].durability, 250);

    // equip: a picareta na mão principal; a espada vai para a mochila.
    let d = reply_data(&control(
        &mut w,
        &cid,
        Action::Equip(CompanionEquip {
            item: "iron_pickaxe".into(),
            slot: "main".into(),
        }),
    ));
    assert_eq!(d.get("slot").and_then(Value::as_str), Some("main"));
    assert_eq!(
        d.get("item").and_then(Value::as_str),
        Some("mock:item/iron_pickaxe")
    );
    let inv = companion_inventory(&mut w, &cid);
    assert_eq!(
        inv.main_hand.map(|i| i.id),
        Some("mock:item/iron_pickaxe".to_string())
    );
    assert!(inv.backpack.iter().any(|i| i.id == "mock:item/iron_sword"));
    let events = take_events(&mut w);
    assert_eq!(
        finished(&events, "equip")
            .data
            .get("success")
            .and_then(Value::as_bool),
        Some(true)
    );

    // equip sem item: escolhe sozinho (a espada volta para a mão).
    let d = reply_data(&control(
        &mut w,
        &cid,
        Action::Equip(CompanionEquip::default()),
    ));
    assert_eq!(
        d.get("item").and_then(Value::as_str),
        Some("mock:item/iron_sword")
    );

    // Item que ele não carrega → NOT_FOUND; slot incompatível ou desconhecido → INVALID_ARGUMENT.
    let r = control(
        &mut w,
        &cid,
        Action::Equip(CompanionEquip {
            item: "diamond_hoe".into(),
            slot: String::new(),
        }),
    );
    assert_eq!(r.code, ResultCode::NotFound as i32, "{}", r.message);
    for slot in ["head", "rabo"] {
        let r = control(
            &mut w,
            &cid,
            Action::Equip(CompanionEquip {
                item: "iron_sword".into(),
                slot: slot.into(),
            }),
        );
        assert_eq!(r.code, ResultCode::InvalidArgument as i32, "slot {slot}");
    }

    // O estado da entidade lista o que ele carrega e a mão principal.
    let state = w.entity_state(&cid).expect("companheiro");
    assert_eq!(
        state.extra.get("main_hand").and_then(Value::as_str),
        Some("mock:item/iron_sword")
    );
    assert_eq!(strings(state.extra.get("inventory")).len(), 4);

    // Só companheiros têm esse inventário.
    let r = run(
        &mut w,
        Op::GetCompanionInventory(GetCompanionInventoryRequest {
            companion_id: "mock-npc-1".into(),
            ..Default::default()
        }),
    );
    assert_eq!(r.code, ResultCode::InvalidArgument as i32);
    let r = run(
        &mut w,
        Op::GetCompanionInventory(GetCompanionInventoryRequest {
            companion_id: "nao-existe".into(),
            ..Default::default()
        }),
    );
    assert_eq!(r.code, ResultCode::NotFound as i32);
}

#[test]
fn give_without_item_hands_over_the_last_collected_not_the_sword() {
    let mut w = MockWorld::new(1, "s");
    let cid = spawn_companion(&mut w);
    pick_up_new(
        &mut w,
        &cid,
        "mock:item/iron_sword",
        std::collections::HashMap::new(),
    );
    // A maçã do mundo não tira a espada da mão.
    let r = control(
        &mut w,
        &cid,
        Action::PickUp(CompanionPickUp {
            item: "apple".into(),
            ..Default::default()
        }),
    );
    assert_eq!(r.code, ResultCode::Ok as i32, "{}", r.message);
    ticks(&mut w, 60);
    let inv = companion_inventory(&mut w, &cid);
    assert_eq!(
        inv.main_hand.as_ref().map(|i| i.id.as_str()),
        Some("mock:item/iron_sword")
    );
    assert_eq!(
        inv.extra.get("last_collected").and_then(Value::as_str),
        Some("mock:item/apple")
    );
    let _ = take_events(&mut w);

    // give sem item: entrega a maçã (o último coletado), não a espada.
    let r = control(&mut w, &cid, Action::Give(CompanionGive::default()));
    assert_eq!(r.code, ResultCode::Ok as i32, "{}", r.message);
    ticks(&mut w, 80);
    let events = take_events(&mut w);
    assert_eq!(
        finished(&events, "give")
            .data
            .get("success")
            .and_then(Value::as_bool),
        Some(true)
    );
    let inv = companion_inventory(&mut w, &cid);
    assert_eq!(
        inv.main_hand.as_ref().map(|i| i.id.as_str()),
        Some("mock:item/iron_sword"),
        "a espada ficou na mão"
    );
    assert!(inv.backpack.is_empty(), "a maçã foi entregue");
    let player = w.entity_state(PLAYER_ID).expect("jogador");
    assert_eq!(
        strings(player.extra.get("inventory")),
        vec!["mock:item/apple x1"]
    );
}

#[test]
fn item_received_by_click_and_by_thrown_item() {
    let mut w = MockWorld::new(1, "s");
    let cid = spawn_companion(&mut w);
    // Agachado, com a espada na mão (slot 0), mirando o companheiro.
    reply_data(&run(
        &mut w,
        Op::SetMovement(SetMovementRequest {
            sneak: true,
            ..Default::default()
        }),
    ));
    let cpos = position(&w, &cid);
    reply_data(&run(
        &mut w,
        Op::Look(LookRequest {
            target: Some(look_request::Target::Position(Vec3::new(
                cpos.x,
                cpos.y + 0.9,
                cpos.z,
            ))),
            ..Default::default()
        }),
    ));
    let _ = take_events(&mut w);
    let d = reply_data(&use_hand(&mut w, "main", 250));
    assert_eq!(d.get("given").and_then(Value::as_bool), Some(true));
    assert_eq!(d.get("slot").and_then(Value::as_str), Some("main"));
    assert_eq!(d.get("equipped").and_then(Value::as_bool), Some(true));
    let events = take_events(&mut w);
    let ev = events
        .iter()
        .find(|e| e.r#type == "companion.item_received")
        .expect("companion.item_received");
    assert_eq!(ev.source.as_ref().map(|s| s.id.as_str()), Some(PLAYER_ID));
    assert_eq!(
        ev.target.as_ref().map(|t| t.id.as_str()),
        Some(cid.as_str())
    );
    assert_eq!(
        ev.data.get("item").and_then(Value::as_str),
        Some("minecraft:diamond_sword")
    );
    assert_eq!(ev.data.get("count").and_then(Value::as_i64), Some(1));
    assert_eq!(ev.data.get("from").and_then(Value::as_str), Some(PLAYER_ID));
    assert_eq!(ev.data.get("source").and_then(Value::as_str), Some("click"));
    assert_eq!(ev.data.get("slot").and_then(Value::as_str), Some("main"));
    assert_eq!(ev.data.get("equipped").and_then(Value::as_bool), Some(true));
    assert!(
        !events.iter().any(|e| e.r#type == "companion.interact"),
        "passar um item não é o clique de relatório"
    );
    assert_eq!(
        inventory(&mut w).hotbar[0].id,
        "",
        "a espada saiu da mão do jogador"
    );
    assert_eq!(
        companion_inventory(&mut w, &cid).main_hand.map(|i| i.id),
        Some("minecraft:diamond_sword".to_string())
    );

    // Agachado com a mão vazia: continua sendo o companion.interact.
    let d = reply_data(&use_hand(&mut w, "main", 250));
    assert!(d.get("given").is_none());
    let events = take_events(&mut w);
    assert!(events.iter().any(|e| e.r#type == "companion.interact"));
    assert!(!events.iter().any(|e| e.r#type == "companion.item_received"));

    // Item jogado (extra thrown_by): ao pegar, item_received com source "thrown".
    let thrown = mb_proto::data([
        ("thrown_by", Value::from(PLAYER_ID)),
        ("count", Value::int(3)),
    ]);
    let events = pick_up_new(&mut w, &cid, "mock:item/bread", thrown);
    let ev = events
        .iter()
        .find(|e| e.r#type == "companion.item_received")
        .expect("companion.item_received (thrown)");
    assert_eq!(
        ev.data.get("item").and_then(Value::as_str),
        Some("mock:item/bread")
    );
    assert_eq!(ev.data.get("count").and_then(Value::as_i64), Some(3));
    assert_eq!(
        ev.data.get("source").and_then(Value::as_str),
        Some("thrown")
    );
    assert_eq!(
        ev.data.get("slot").and_then(Value::as_str),
        Some("backpack")
    );
    assert_eq!(
        ev.data.get("equipped").and_then(Value::as_bool),
        Some(false)
    );
    // Item do chão sem dono: sem evento.
    let events = pick_up_new(
        &mut w,
        &cid,
        "mock:item/stick",
        std::collections::HashMap::new(),
    );
    assert!(!events.iter().any(|e| e.r#type == "companion.item_received"));
}

// ---- Protocolo 1.5: nome do companheiro ------------------------------------

/// O nome do companheiro `cid` como o `ListCompanions` mostra.
fn listed_name(world: &mut MockWorld, cid: &str) -> String {
    let r = run(world, Op::ListCompanions(ListCompanionsRequest::default()));
    match r.payload {
        Some(Payload::Companions(list)) => list
            .companions
            .into_iter()
            .find(|c| c.r#ref.as_ref().is_some_and(|r| r.id == cid))
            .map(|c| c.name)
            .unwrap_or_else(|| panic!("{cid} não está no ListCompanions")),
        other => panic!("esperava companions, veio {other:?}"),
    }
}

fn rename(world: &mut MockWorld, cid: &str, name: &str) -> CommandResult {
    control(
        world,
        cid,
        Action::Rename(CompanionRename {
            name: name.to_string(),
        }),
    )
}

#[test]
fn rename_changes_the_listed_name() {
    let mut w = MockWorld::new(1, "s");
    let cid = spawn_companion(&mut w);
    assert_eq!(listed_name(&mut w, &cid), "Companheiro");
    let _ = take_events(&mut w);

    let d = reply_data(&rename(&mut w, &cid, "Nova"));
    assert_eq!(d.get("action").and_then(Value::as_str), Some("rename"));
    assert_eq!(d.get("name").and_then(Value::as_str), Some("Nova"));
    assert_eq!(listed_name(&mut w, &cid), "Nova");
    assert_eq!(
        w.entity_state(&cid).map(|e| e.name).as_deref(),
        Some("Nova")
    );
    // O estado novo sai no próximo snapshot.
    let snapshot = w.take_snapshot().expect("snapshot");
    assert!(
        snapshot
            .entities
            .iter()
            .any(|e| e.r#ref.as_ref().is_some_and(|r| r.id == cid) && e.name == "Nova"),
        "o snapshot traz o nome novo"
    );

    // Espaços nas pontas não contam; 32 caracteres (não bytes) cabem.
    let d = reply_data(&rename(&mut w, &cid, "  Órion  "));
    assert_eq!(d.get("name").and_then(Value::as_str), Some("Órion"));
    let longest = "Á".repeat(32);
    reply_data(&rename(&mut w, &cid, &longest));
    assert_eq!(listed_name(&mut w, &cid), longest);
}

#[test]
fn rename_rejects_long_names_and_empty_removes_the_name() {
    let mut w = MockWorld::new(1, "s");
    let cid = spawn_companion(&mut w);
    reply_data(&rename(&mut w, &cid, "Nova"));

    // Mais de 32 caracteres: INVALID_ARGUMENT e o nome fica como estava.
    let r = rename(&mut w, &cid, &"x".repeat(33));
    assert_eq!(r.code, ResultCode::InvalidArgument as i32, "{}", r.message);
    assert_eq!(listed_name(&mut w, &cid), "Nova");

    // Vazio (ou só espaços) tira o nome.
    let d = reply_data(&rename(&mut w, &cid, "   "));
    assert_eq!(d.get("name").and_then(Value::as_str), Some(""));
    assert_eq!(listed_name(&mut w, &cid), "");

    // Companheiro que não existe: NOT_FOUND.
    let r = rename(&mut w, "mock-companion-999", "Kai");
    assert_eq!(r.code, ResultCode::NotFound as i32, "{}", r.message);
}

// ---- Protocolo 1.6: parceiro autônomo e aparência ----------------------------

/// Põe um item direto no equipamento do companheiro (sem passar pelo chão).
fn give(world: &mut MockWorld, cid: &str, id: &str, count: i32) {
    world
        .entities
        .get_mut(cid)
        .and_then(|e| e.gear.as_mut())
        .expect("companheiro com equipamento")
        .store(crate::world::InvItem::from_id(id, "", count))
        .expect("o item cabe");
}

/// Quantas unidades do item `id` (ID exato) o companheiro carrega.
fn carries(world: &MockWorld, cid: &str, id: &str) -> i32 {
    world
        .entities
        .get(cid)
        .and_then(|e| e.gear.as_ref())
        .map_or(0, |g| g.count_of(id))
}

fn craft(world: &mut MockWorld, cid: &str, item: &str, count: i32) -> CommandResult {
    control(
        world,
        cid,
        Action::Craft(CompanionCraft {
            item: item.to_string(),
            count,
            station: String::new(),
        }),
    )
}

fn place(
    world: &mut MockWorld,
    cid: &str,
    block: &str,
    position: Option<Vec3>,
    pick_up_after: bool,
) -> CommandResult {
    control(
        world,
        cid,
        Action::Place(CompanionPlace {
            block: block.to_string(),
            position,
            pick_up_after,
            face: String::new(),
        }),
    )
}

fn express(
    world: &mut MockWorld,
    cid: &str,
    face: &str,
    duration_ms: i64,
    antenna: &str,
) -> CommandResult {
    control(
        world,
        cid,
        Action::Expression(CompanionExpression {
            face: face.to_string(),
            duration_ms,
            antenna: antenna.to_string(),
            skin: String::new(),
        }),
    )
}

/// `expression` só com as cores do corpo (face e antena vazias: não mudam).
fn express_skin(world: &mut MockWorld, cid: &str, skin: &str) -> CommandResult {
    control(
        world,
        cid,
        Action::Expression(CompanionExpression {
            skin: skin.to_string(),
            ..Default::default()
        }),
    )
}

/// O `extra.skin` do companheiro `cid` como o `ListCompanions` mostra.
fn listed_skin(world: &mut MockWorld, cid: &str) -> Option<String> {
    let r = run(world, Op::ListCompanions(ListCompanionsRequest::default()));
    match r.payload {
        Some(Payload::Companions(list)) => list
            .companions
            .into_iter()
            .find(|c| c.r#ref.as_ref().is_some_and(|r| r.id == cid))
            .and_then(|c| {
                c.extra
                    .get("skin")
                    .and_then(Value::as_str)
                    .map(str::to_string)
            }),
        other => panic!("esperava companions, veio {other:?}"),
    }
}

/// As etapas (`step`) dos `companion.task_progress`, na ordem.
fn progress_steps(events: &[mb_proto::v1::Event]) -> Vec<String> {
    events
        .iter()
        .filter(|e| e.r#type == "companion.task_progress")
        .filter_map(|e| {
            e.data
                .get("step")
                .and_then(Value::as_str)
                .map(str::to_string)
        })
        .collect()
}

/// Avança até sair o `companion.action_finished` da ação (no máximo `max_ticks`) e devolve todos
/// os eventos do caminho.
fn run_until_finished(
    world: &mut MockWorld,
    action: &str,
    max_ticks: usize,
) -> Vec<mb_proto::v1::Event> {
    let mut events = Vec::new();
    let mut elapsed = 0;
    while elapsed < max_ticks {
        ticks(world, 10);
        elapsed += 10;
        events.extend(take_events(world));
        let done = events.iter().any(|e| {
            e.r#type == "companion.action_finished"
                && e.data.get("action").and_then(Value::as_str) == Some(action)
        });
        if done {
            return events;
        }
    }
    panic!(
        "{action} não terminou em {max_ticks} ticks; etapas: {:?}",
        progress_steps(&events)
    );
}

/// Um texto de `EntityState.extra` do companheiro.
fn extra_str(world: &MockWorld, id: &str, key: &str) -> Option<String> {
    world
        .entity_state(id)
        .and_then(|e| e.extra.get(key).and_then(Value::as_str).map(str::to_string))
}

#[test]
fn craft_uses_fixed_recipes_and_reports_what_is_missing() {
    let mut w = MockWorld::new(1, "s");
    let cid = spawn_companion(&mut w);
    give(&mut w, &cid, "mock:oak_log", 3);
    let _ = take_events(&mut w);

    // Tábuas: 1 tronco → 4; 12 pedem 3 fabricações. A resposta é imediata e o fim vem por evento.
    let d = reply_data(&craft(&mut w, &cid, "oak_planks", 12));
    assert_eq!(d.get("action").and_then(Value::as_str), Some("craft"));
    let events = take_events(&mut w);
    let f = finished(&events, "craft");
    assert_eq!(f.source.as_ref().map(|s| s.id.as_str()), Some(cid.as_str()));
    assert_eq!(f.data.get("success").and_then(Value::as_bool), Some(true));
    assert_eq!(
        f.data.get("crafted").and_then(Value::as_str),
        Some("mock:oak_planks x12")
    );
    assert_eq!(f.data.get("table").and_then(Value::as_str), Some("none"));
    assert_eq!(carries(&w, &cid, "mock:oak_log"), 0);

    // Picareta sem gravetos e sem mesa: falha com a lista do que falta.
    reply_data(&craft(&mut w, &cid, "wooden_pickaxe", 1));
    let events = take_events(&mut w);
    let f = finished(&events, "craft");
    assert_eq!(f.data.get("success").and_then(Value::as_bool), Some(false));
    assert_eq!(
        f.data.get("reason").and_then(Value::as_str),
        Some("missing_materials")
    );
    assert_eq!(
        strings(f.data.get("missing")),
        vec!["mock:item/stick x2", "mock:crafting_table x1"]
    );
    assert_eq!(carries(&w, &cid, "mock:oak_planks"), 12, "nada foi gasto");

    // Gravetos e mesa (2x2); a picareta (3x3) usa a mesa que ele carrega: coloca e recolhe.
    let mut tables = Vec::new();
    for (item, crafted) in [
        ("stick", "mock:item/stick x4"),
        ("crafting_table", "mock:crafting_table x1"),
        ("wooden_pickaxe", "mock:item/wooden_pickaxe x1"),
    ] {
        reply_data(&craft(&mut w, &cid, item, 1));
        let events = take_events(&mut w);
        let f = finished(&events, "craft");
        assert_eq!(
            f.data.get("success").and_then(Value::as_bool),
            Some(true),
            "{item}"
        );
        assert_eq!(f.data.get("crafted").and_then(Value::as_str), Some(crafted));
        tables.push(
            f.data
                .get("table")
                .and_then(Value::as_str)
                .unwrap_or("")
                .to_string(),
        );
    }
    assert_eq!(tables, vec!["none", "none", "placed"]);
    assert_eq!(
        carries(&w, &cid, "mock:crafting_table"),
        1,
        "recolheu a mesa"
    );
    assert_eq!(carries(&w, &cid, "mock:item/wooden_pickaxe"), 1);
    assert_eq!(carries(&w, &cid, "mock:oak_planks"), 12 - 2 - 4 - 3);
    assert_eq!(carries(&w, &cid, "mock:item/stick"), 2);

    // Receita que o mock não conhece.
    reply_data(&craft(&mut w, &cid, "diamond_sword", 1));
    let events = take_events(&mut w);
    let f = finished(&events, "craft");
    assert_eq!(
        f.data.get("reason").and_then(Value::as_str),
        Some("unknown_recipe")
    );
    // Pedidos inválidos.
    for (item, count) in [("", 1), ("stick", -1)] {
        let r = craft(&mut w, &cid, item, count);
        assert_eq!(
            r.code,
            ResultCode::InvalidArgument as i32,
            "{item} x{count}"
        );
    }
}

#[test]
fn place_puts_a_carried_block_on_the_grid() {
    let mut w = MockWorld::new(1, "s");
    let cid = spawn_companion(&mut w);
    give(&mut w, &cid, "mock:crafting_table", 1);
    give(&mut w, &cid, "mock:cobblestone", 8);
    give(&mut w, &cid, "mock:item/stick", 2);
    let _ = take_events(&mut w);
    let cpos = position(&w, &cid);

    // A mesa a 2 m: sai da mochila e vai para a grade.
    let spot = Vec3::new(cpos.x + 2.0, 64.0, cpos.z);
    let key = crate::world::block_key(&spot);
    let d = reply_data(&place(
        &mut w,
        &cid,
        "crafting_table",
        Some(spot.clone()),
        false,
    ));
    assert_eq!(d.get("action").and_then(Value::as_str), Some("place"));
    let events = take_events(&mut w);
    let f = finished(&events, "place");
    assert_eq!(f.data.get("success").and_then(Value::as_bool), Some(true));
    assert_eq!(
        f.data.get("block").and_then(Value::as_str),
        Some("mock:crafting_table")
    );
    assert_eq!(
        f.data.get("picked_up").and_then(Value::as_bool),
        Some(false)
    );
    let corner = f
        .data
        .get("position")
        .and_then(Value::as_vec3)
        .cloned()
        .expect("position");
    assert_eq!((corner.x as i64, corner.y as i64, corner.z as i64), key);
    assert_eq!(
        w.blocks.get(&key).map(String::as_str),
        Some("mock:crafting_table")
    );
    assert_eq!(carries(&w, &cid, "mock:crafting_table"), 0);

    // Com a mesa da grade por perto, a picareta de pedra sai sem ele carregar mesa.
    reply_data(&craft(&mut w, &cid, "stone_pickaxe", 1));
    let events = take_events(&mut w);
    let f = finished(&events, "craft");
    assert_eq!(f.data.get("success").and_then(Value::as_bool), Some(true));
    assert_eq!(f.data.get("table").and_then(Value::as_str), Some("nearby"));
    assert_eq!(carries(&w, &cid, "mock:cobblestone"), 5);

    // Não carrega mais mesa: missing_item. Lugar ocupado: occupied.
    for (block, reason) in [
        ("crafting_table", "missing_item"),
        ("cobblestone", "occupied"),
    ] {
        reply_data(&place(&mut w, &cid, block, Some(spot.clone()), false));
        let events = take_events(&mut w);
        let f = finished(&events, "place");
        assert_eq!(
            f.data.get("success").and_then(Value::as_bool),
            Some(false),
            "{block}"
        );
        assert_eq!(
            f.data.get("reason").and_then(Value::as_str),
            Some(reason),
            "{block}"
        );
    }

    // pick_up_after: coloca e recolhe; nada muda.
    let spot2 = Vec3::new(cpos.x, 64.0, cpos.z + 2.0);
    let key2 = crate::world::block_key(&spot2);
    reply_data(&place(&mut w, &cid, "cobblestone", Some(spot2), true));
    let events = take_events(&mut w);
    let f = finished(&events, "place");
    assert_eq!(f.data.get("success").and_then(Value::as_bool), Some(true));
    assert_eq!(f.data.get("picked_up").and_then(Value::as_bool), Some(true));
    assert!(!w.blocks.contains_key(&key2));
    assert_eq!(carries(&w, &cid, "mock:cobblestone"), 5);

    // Sem posição: à frente dele, no chão.
    reply_data(&place(&mut w, &cid, "cobblestone", None, false));
    let events = take_events(&mut w);
    let f = finished(&events, "place");
    assert_eq!(f.data.get("success").and_then(Value::as_bool), Some(true));
    let corner = f
        .data
        .get("position")
        .and_then(Value::as_vec3)
        .cloned()
        .expect("position");
    assert_eq!(corner.y, 64.0);
    let front = (corner.x as i64, 64, corner.z as i64);
    assert_eq!(
        w.blocks.get(&front).map(String::as_str),
        Some("mock:cobblestone")
    );
    let center = Vec3::new(corner.x + 0.5, 64.0, corner.z + 0.5);
    assert!(center.distance_xz(&position(&w, &cid)) < 2.0, "{corner:?}");
    assert_eq!(carries(&w, &cid, "mock:cobblestone"), 4);

    // `block` vazio: INVALID_ARGUMENT.
    let r = place(&mut w, &cid, " ", None, false);
    assert_eq!(r.code, ResultCode::InvalidArgument as i32, "{}", r.message);
}

#[test]
fn expression_sets_face_and_antenna_in_the_state() {
    let mut w = MockWorld::new(1, "s");
    let cid = spawn_companion(&mut w);
    // Padrão: face automática (parado = neutral), antena desligada e ligado.
    assert_eq!(extra_str(&w, &cid, "face").as_deref(), Some("neutral"));
    assert_eq!(extra_str(&w, &cid, "antenna").as_deref(), Some("off"));
    assert_eq!(
        w.entity_state(&cid)
            .and_then(|e| e.extra.get("powered").and_then(Value::as_bool)),
        Some(true)
    );
    // Seguindo o dono: happy (automático).
    reply_data(&control(&mut w, &cid, Action::Follow(Default::default())));
    assert_eq!(extra_str(&w, &cid, "face").as_deref(), Some("happy"));

    // Força thinking por 500 ms com a antena piscando; a resposta traz o estado.
    let d = reply_data(&express(&mut w, &cid, "thinking", 500, "blink"));
    assert_eq!(d.get("action").and_then(Value::as_str), Some("expression"));
    assert_eq!(d.get("face").and_then(Value::as_str), Some("thinking"));
    assert_eq!(d.get("antenna").and_then(Value::as_str), Some("blink"));
    assert_eq!(extra_str(&w, &cid, "face").as_deref(), Some("thinking"));
    assert_eq!(extra_str(&w, &cid, "antenna").as_deref(), Some("blink"));
    // O snapshot leva a mudança.
    let snapshot = w.take_snapshot().expect("snapshot");
    assert!(
        snapshot.entities.iter().any(|e| {
            e.r#ref.as_ref().is_some_and(|r| r.id == cid)
                && e.extra.get("face").and_then(Value::as_str) == Some("thinking")
        }),
        "o snapshot traz a face nova"
    );
    // Passado o tempo, volta ao automático; a antena fica.
    ticks(&mut w, 11);
    assert_eq!(extra_str(&w, &cid, "face").as_deref(), Some("happy"));
    assert_eq!(extra_str(&w, &cid, "antenna").as_deref(), Some("blink"));

    // Sem duração: fica até mudar. `auto` volta ao automático; vazio não muda.
    reply_data(&express(&mut w, &cid, "love", 0, ""));
    ticks(&mut w, 40);
    assert_eq!(extra_str(&w, &cid, "face").as_deref(), Some("love"));
    assert_eq!(extra_str(&w, &cid, "antenna").as_deref(), Some("blink"));
    let d = reply_data(&express(&mut w, &cid, "auto", 0, "on"));
    assert_eq!(d.get("face").and_then(Value::as_str), Some("happy"));
    assert_eq!(d.get("antenna").and_then(Value::as_str), Some("on"));
    let d = reply_data(&express(&mut w, &cid, "", 0, "off"));
    assert_eq!(d.get("face").and_then(Value::as_str), Some("happy"));
    assert_eq!(d.get("antenna").and_then(Value::as_str), Some("off"));

    // Inválidos: face ou antena desconhecida, duração negativa.
    for (face, duration_ms, antenna) in [("sleepy", 0, ""), ("happy", -1, ""), ("", 0, "maybe")] {
        let r = express(&mut w, &cid, face, duration_ms, antenna);
        assert_eq!(
            r.code,
            ResultCode::InvalidArgument as i32,
            "{face} {duration_ms} {antenna}"
        );
    }
}

#[test]
fn expression_sets_the_skin_in_the_state() {
    let mut w = MockWorld::new(1, "s");
    let cid = spawn_companion(&mut w);
    // Padrão: `extra.skin` vazio (azul).
    assert_eq!(extra_str(&w, &cid, "skin").as_deref(), Some(""));
    assert_eq!(listed_skin(&mut w, &cid).as_deref(), Some(""));

    // Uma paleta (sem diferenciar maiúsculas): a resposta e o estado trazem o nome; face e
    // antena não mudam.
    let d = reply_data(&express_skin(&mut w, &cid, " Vermelho "));
    assert_eq!(d.get("action").and_then(Value::as_str), Some("expression"));
    assert_eq!(d.get("skin").and_then(Value::as_str), Some("vermelho"));
    assert_eq!(d.get("face").and_then(Value::as_str), Some("neutral"));
    assert_eq!(d.get("antenna").and_then(Value::as_str), Some("off"));
    assert_eq!(extra_str(&w, &cid, "skin").as_deref(), Some("vermelho"));
    assert_eq!(listed_skin(&mut w, &cid).as_deref(), Some("vermelho"));
    // O snapshot leva a mudança.
    let snapshot = w.take_snapshot().expect("snapshot");
    assert!(
        snapshot.entities.iter().any(|e| {
            e.r#ref.as_ref().is_some_and(|r| r.id == cid)
                && e.extra.get("skin").and_then(Value::as_str) == Some("vermelho")
        }),
        "o snapshot traz a cor nova"
    );

    // Persiste: outra `expression` sem `skin` e o tempo passando não mudam a cor.
    reply_data(&express(&mut w, &cid, "happy", 500, "blink"));
    ticks(&mut w, 20);
    assert_eq!(extra_str(&w, &cid, "skin").as_deref(), Some("vermelho"));

    // Desconhecida: INVALID_ARGUMENT e nada muda (nem a face pedida junto).
    let r = control(
        &mut w,
        &cid,
        Action::Expression(CompanionExpression {
            face: "love".to_string(),
            skin: "xadrez".to_string(),
            ..Default::default()
        }),
    );
    assert_eq!(r.code, ResultCode::InvalidArgument as i32, "{}", r.message);
    assert_eq!(extra_str(&w, &cid, "skin").as_deref(), Some("vermelho"));
    assert_ne!(extra_str(&w, &cid, "face").as_deref(), Some("love"));

    // `default` volta ao padrão: `extra.skin` vazio.
    let d = reply_data(&express_skin(&mut w, &cid, "default"));
    assert_eq!(d.get("skin").and_then(Value::as_str), Some(""));
    assert_eq!(extra_str(&w, &cid, "skin").as_deref(), Some(""));
    assert_eq!(listed_skin(&mut w, &cid).as_deref(), Some(""));

    // Todas as paletas são aceitas.
    for skin in crate::autonomy::SKINS {
        let d = reply_data(&express_skin(&mut w, &cid, skin));
        assert_eq!(d.get("skin").and_then(Value::as_str), Some(*skin));
    }
}

#[tokio::test]
async fn runs_as_core_session() {
    let core = Core::new(
        CoreConfig::default(),
        AdapterRegistry::new().with(GAME_ID, factory),
    );
    let mut events = core.events().subscribe(EventFilter {
        types: vec!["player.chat".into()],
        ..Default::default()
    });
    let game = start(core.clone(), MockConfig::default())
        .await
        .expect("mock inicia");
    assert_eq!(game.session_id(), "mock-1");

    let info = core.session_info("").expect("sessão");
    assert_eq!(info.game, "mock");
    assert_eq!(info.capabilities.len(), 58);

    let r = core
        .execute("", Op::GetPlayers(GetPlayersRequest::default()))
        .await
        .expect("players");
    assert!(matches!(r.payload, Some(Payload::Players(_))));

    // Protocolo 1.3: inventário pelo core, com a referência do jogador completa.
    let r = core
        .execute("", Op::GetInventory(GetInventoryRequest::default()))
        .await
        .expect("get_inventory");
    match r.payload {
        Some(Payload::Inventory(inv)) => {
            assert_eq!(inv.hotbar.len(), HOTBAR_SLOTS);
            let player = inv.player.expect("player");
            assert_eq!(
                (player.game.as_str(), player.session.as_str()),
                ("mock", "mock-1")
            );
            assert_eq!(player.id, PLAYER_ID);
        }
        other => panic!("esperava inventory, veio {other:?}"),
    }

    // Protocolo 1.4: inventário do companheiro pelo core, com a referência dele completa.
    let companion = match core
        .execute("", Op::SpawnCompanion(SpawnCompanionRequest::default()))
        .await
        .expect("spawn_companion")
        .payload
    {
        Some(Payload::Entity(e)) => e.r#ref.expect("ref").id,
        other => panic!("esperava entity, veio {other:?}"),
    };
    let r = core
        .execute(
            "",
            Op::GetCompanionInventory(GetCompanionInventoryRequest {
                companion_id: companion.clone(),
                ..Default::default()
            }),
        )
        .await
        .expect("get_companion_inventory");
    match r.payload {
        Some(Payload::Inventory(inv)) => {
            let owner = inv.player.expect("player = o companheiro");
            assert_eq!(owner.id, companion);
            assert_eq!(
                (owner.game.as_str(), owner.session.as_str()),
                ("mock", "mock-1")
            );
            assert!(inv.hotbar.is_empty());
            assert_eq!(inv.max_food, 0.0);
        }
        other => panic!("esperava inventory, veio {other:?}"),
    }

    let (sid, _rtt) = core.ping("mock-1").await.expect("ping");
    assert_eq!(sid, "mock-1");

    // Protocolo 1.2: SetEntityParameters pelo core, com o evento no barramento.
    let mut param_events = core.events().subscribe(EventFilter {
        types: vec!["entity.parameters_changed".into()],
        ..Default::default()
    });
    let r = core
        .execute(
            "mock-1",
            Op::SetEntityParameters(SetEntityParametersRequest {
                session: "mock-1".into(),
                entity_id: String::new(),
                parameters: [("Wave".to_string(), Value::bool(true))]
                    .into_iter()
                    .collect(),
            }),
        )
        .await
        .expect("set_entity_parameters");
    assert_eq!(r.code, ResultCode::Ok as i32);
    let ev = tokio::time::timeout(Duration::from_secs(2), param_events.recv())
        .await
        .expect("evento a tempo")
        .expect("evento");
    assert_eq!(ev.session, "mock-1");
    assert_eq!(ev.source.as_ref().map(|s| s.game.as_str()), Some("mock"));

    core.execute(
        "mock-1",
        Op::Chat(ChatRequest {
            message: "oi".into(),
            ..Default::default()
        }),
    )
    .await
    .expect("chat");
    let ev = tokio::time::timeout(Duration::from_secs(2), events.recv())
        .await
        .expect("evento a tempo")
        .expect("evento");
    assert_eq!(ev.r#type, "player.chat");
    assert_eq!(ev.session, "mock-1");

    // O estado do core é alimentado pelos snapshots.
    tokio::time::sleep(Duration::from_millis(150)).await;
    assert!(core.entities("mock-1").map(|e| e.len()).unwrap_or(0) >= 7);

    game.stop().await;
    assert_eq!(core.session_count(), 0);
}

// ---- Protocolo 1.8: leitura de blocos e primitivas do companheiro -----------

fn get_blocks(
    world: &mut MockWorld,
    min: Vec3,
    max: Vec3,
    include_info: bool,
) -> mb_proto::v1::BlocksResponse {
    let r = run(
        world,
        Op::GetBlocks(mb_proto::v1::GetBlocksRequest {
            min: Some(min),
            max: Some(max),
            include_info,
            ..Default::default()
        }),
    );
    match r.payload {
        Some(Payload::Blocks(b)) => b,
        other => panic!("esperava blocks, veio {other:?} ({})", r.message),
    }
}

/// O id do bloco na célula, lido pelo `GetBlocks` (1 célula).
fn block_id(world: &mut MockWorld, x: i64, y: i64, z: i64) -> String {
    let p = Vec3::new(x as f64, y as f64, z as f64);
    let b = get_blocks(world, p, p, false);
    b.palette[b.cells[0] as usize].clone()
}

/// Põe o companheiro (parado) na posição.
fn put(world: &mut MockWorld, cid: &str, pos: Vec3) {
    let e = world.entities.get_mut(cid).expect("companheiro");
    e.pos = pos;
    e.behavior = crate::world::Behavior::Idle;
}

fn break_block(
    world: &mut MockWorld,
    cid: &str,
    x: i64,
    y: i64,
    z: i64,
    collect: bool,
) -> CommandResult {
    control(
        world,
        cid,
        Action::BreakBlock(mb_proto::v1::CompanionBreakBlock {
            position: Some(Vec3::new(x as f64 + 0.5, y as f64 + 0.5, z as f64 + 0.5)),
            collect,
            ..Default::default()
        }),
    )
}

fn walk(world: &mut MockWorld, cid: &str, points: Vec<Vec3>) -> CommandResult {
    control(
        world,
        cid,
        Action::Walk(mb_proto::v1::CompanionWalk {
            points,
            arrive_m: 0.0,
            speed: 0.0,
        }),
    )
}

fn data_str(e: &mb_proto::v1::Event, k: &str) -> String {
    e.data
        .get(k)
        .and_then(Value::as_str)
        .unwrap_or_default()
        .to_string()
}

fn data_bool(e: &mb_proto::v1::Event, k: &str) -> bool {
    e.data.get(k).and_then(Value::as_bool).unwrap_or(false)
}

#[test]
fn get_blocks_palette_order_and_info() {
    let mut w = MockWorld::new(1, "s");
    // Cantos trocados e fracionários: x 9..10, y 63..65, z -3 (a ponta da parede de x = 10).
    let b = get_blocks(
        &mut w,
        Vec3::new(10.9, 65.99, -2.01),
        Vec3::new(9.0, 63.0, -3.0),
        true,
    );
    assert_eq!(b.world, "mock:overworld");
    assert_eq!(b.origin, Some(Vec3::new(9.0, 63.0, -3.0)));
    assert_eq!((b.size_x, b.size_y, b.size_z), (2, 3, 1));
    assert_eq!(
        b.palette,
        vec!["mock:air", "mock:dirt", "mock:coal_ore", "mock:iron_ore"]
    );
    // i = x + size_x * (z + size_z * y): y = 63 (terra), 64 (ar, carvão), 65 (ar, ferro).
    assert_eq!(b.cells, vec![1, 1, 0, 2, 0, 3]);
    assert_eq!(b.info.len(), b.palette.len());
    let air = &b.info[0];
    assert!(!air.solid && air.passable && air.replaceable && air.tool.is_empty());
    let dirt = &b.info[1];
    assert!(dirt.solid && !dirt.passable);
    assert_eq!(
        (dirt.tool.as_str(), dirt.tier, dirt.drop.as_str()),
        ("shovel", 0, "mock:dirt")
    );
    let coal = &b.info[2];
    assert_eq!(
        (coal.tool.as_str(), coal.tier, coal.drop.as_str()),
        ("pickaxe", 1, "mock:coal")
    );
    assert!(
        coal.tags.contains(&"mock:ores".to_string())
            && coal.tags.contains(&"mock:coal_ores".to_string())
    );
    let iron = &b.info[3];
    assert_eq!(
        (iron.tier, iron.drop.as_str(), iron.hardness),
        (2, "mock:raw_iron", 3.0)
    );
    assert!(iron.tags.contains(&"mock:iron_ores".to_string()));

    // Sem include_info: info vazio. Chão fundo é pedra (drop pedregulho).
    let b = get_blocks(
        &mut w,
        Vec3::new(0.0, 50.0, 0.0),
        Vec3::new(0.0, 50.0, 0.0),
        true,
    );
    assert_eq!(b.palette, vec!["mock:air", "mock:stone"]);
    assert_eq!(b.cells, vec![1]);
    let stone = &b.info[1];
    assert_eq!((stone.tier, stone.drop.as_str()), (1, "mock:cobblestone"));
    assert!(
        stone
            .tags
            .contains(&"mock:base_stone_overworld".to_string())
    );
    assert!(
        get_blocks(&mut w, Vec3::ZERO, Vec3::ZERO, false)
            .info
            .is_empty()
    );

    // Id desconhecido: sólido, picareta, tier 0, cai como ele mesmo. Tronco: machado.
    reply_data(&run(
        &mut w,
        Op::SetBlock(SetBlockRequest {
            position: Some(Vec3::new(3.0, 64.0, 3.0)),
            block: "mock:weird".into(),
            ..Default::default()
        }),
    ));
    let b = get_blocks(
        &mut w,
        Vec3::new(3.0, 64.0, 3.0),
        Vec3::new(3.0, 64.0, 3.0),
        true,
    );
    let weird = &b.info[1];
    assert!(weird.solid);
    assert_eq!(
        (weird.tool.as_str(), weird.tier, weird.drop.as_str()),
        ("pickaxe", 0, "mock:weird")
    );
    let b = get_blocks(
        &mut w,
        Vec3::new(-18.0, 64.0, 14.0),
        Vec3::new(-18.0, 64.0, 14.0),
        true,
    );
    assert_eq!(b.palette[1], "mock:oak_log");
    assert_eq!(b.info[1].tool, "axe");
    assert!(b.info[1].tags.contains(&"mock:logs".to_string()));
}

#[test]
fn get_blocks_limits_worlds_and_dug_ground() {
    let mut w = MockWorld::new(1, "s");
    // 32x32x32 cabe; 33x32x32 não.
    let b = get_blocks(
        &mut w,
        Vec3::new(0.0, 48.0, 0.0),
        Vec3::new(31.0, 79.0, 31.0),
        false,
    );
    assert_eq!(b.cells.len(), 32_768);
    let r = run(
        &mut w,
        Op::GetBlocks(mb_proto::v1::GetBlocksRequest {
            min: Some(Vec3::new(0.0, 48.0, 0.0)),
            max: Some(Vec3::new(32.0, 79.0, 31.0)),
            ..Default::default()
        }),
    );
    assert_eq!(r.code, ResultCode::InvalidArgument as i32, "{}", r.message);
    let r = run(
        &mut w,
        Op::GetBlocks(mb_proto::v1::GetBlocksRequest::default()),
    );
    assert_eq!(r.code, ResultCode::InvalidArgument as i32);
    // Mundo sem grade no mock: tudo "" (não carregado); mundo desconhecido: NOT_FOUND.
    let r = run(
        &mut w,
        Op::GetBlocks(mb_proto::v1::GetBlocksRequest {
            world: "mock:caves".into(),
            min: Some(Vec3::ZERO),
            max: Some(Vec3::new(1.0, 0.0, 0.0)),
            include_info: true,
            ..Default::default()
        }),
    );
    match r.payload {
        Some(Payload::Blocks(b)) => {
            assert_eq!(b.palette, vec!["mock:air", ""]);
            assert_eq!(b.cells, vec![1, 1]);
            assert!(!b.info[1].solid && !b.info[1].passable && b.info[1].hardness < 0.0);
        }
        other => panic!("esperava blocks, veio {other:?}"),
    }
    let r = run(
        &mut w,
        Op::GetBlocks(mb_proto::v1::GetBlocksRequest {
            world: "mock:nether".into(),
            min: Some(Vec3::ZERO),
            max: Some(Vec3::ZERO),
            ..Default::default()
        }),
    );
    assert_eq!(r.code, ResultCode::NotFound as i32);

    // Chão cavado (SetBlock ar abaixo de y = 64) vira ar e fica lembrado; pôr bloco de volta vale.
    assert_eq!(block_id(&mut w, 2, 63, 2), "mock:dirt");
    let d = reply_data(&run(
        &mut w,
        Op::SetBlock(SetBlockRequest {
            position: Some(Vec3::new(2.0, 63.0, 2.0)),
            block: "air".into(),
            ..Default::default()
        }),
    ));
    assert_eq!(d.get("previous").and_then(Value::as_str), Some("mock:dirt"));
    assert_eq!(block_id(&mut w, 2, 63, 2), "mock:air");
    assert!(
        !w.is_solid(&Vec3::new(2.5, 63.5, 2.5)),
        "a colisão concorda com a leitura"
    );
    assert!(w.is_solid(&Vec3::new(2.5, 62.5, 2.5)));
    reply_data(&run(
        &mut w,
        Op::SetBlock(SetBlockRequest {
            position: Some(Vec3::new(2.0, 63.0, 2.0)),
            block: "mock:cobblestone".into(),
            ..Default::default()
        }),
    ));
    assert_eq!(block_id(&mut w, 2, 63, 2), "mock:cobblestone");
}

#[test]
fn break_block_with_the_right_pickaxe_collects_the_drop() {
    let mut w = MockWorld::new(1, "s");
    let cid = spawn_companion(&mut w);
    give(&mut w, &cid, "mock:item/stone_pickaxe", 1);
    put(&mut w, &cid, Vec3::new(8.5, 64.0, 0.5));
    let _ = take_events(&mut w);
    let d = reply_data(&break_block(&mut w, &cid, 10, 64, 0, true));
    assert_eq!(d.get("action").and_then(Value::as_str), Some("break_block"));
    assert_eq!(d.get("accepted").and_then(Value::as_bool), Some(true));
    assert_eq!(d.get("block").and_then(Value::as_str), Some("mock:stone"));
    let events = run_until_finished(&mut w, "break_block", 60);
    assert_eq!(progress_steps(&events), vec!["quebrando"]);
    let f = finished(&events, "break_block");
    assert!(data_bool(f, "success"), "{:?}", f.data);
    assert_eq!(data_str(f, "block"), "mock:stone");
    assert_eq!(
        f.data.get("position").and_then(Value::as_vec3),
        Some(&Vec3::new(10.0, 64.0, 0.0))
    );
    assert_eq!(data_str(f, "drop"), "mock:cobblestone x1");
    assert!(data_bool(f, "collected"));
    assert_eq!(data_str(f, "tool"), "mock:item/stone_pickaxe");
    assert!(!f.data.contains_key("reason"));
    assert_eq!(carries(&w, &cid, "mock:cobblestone"), 1);
    assert_eq!(block_id(&mut w, 10, 64, 0), "mock:air");
    // A picareta ficou na mão e gastou 1.
    let inv = companion_inventory(&mut w, &cid);
    let pick = inv.main_hand.expect("mão");
    assert_eq!(
        (pick.id.as_str(), pick.durability, pick.max_durability),
        ("mock:item/stone_pickaxe", 130, 131)
    );

    // Sem collect: o drop cai no chão como item.
    reply_data(&break_block(&mut w, &cid, 10, 65, 0, false));
    let events = run_until_finished(&mut w, "break_block", 60);
    let f = finished(&events, "break_block");
    assert!(data_bool(f, "success") && !data_bool(f, "collected"));
    assert!(
        w.entities
            .values()
            .any(|e| e.type_name == "mock:cobblestone")
    );
}

#[test]
fn break_block_failures_missing_tool_too_far_air_and_interrupt() {
    let mut w = MockWorld::new(1, "s");
    let cid = spawn_companion(&mut w);
    put(&mut w, &cid, Vec3::new(8.5, 64.0, -2.5));
    let _ = take_events(&mut w);
    // Minério de ferro pede picareta de pedra (tier 2); com a de madeira não dá.
    give(&mut w, &cid, "mock:item/wooden_pickaxe", 1);
    reply_data(&break_block(&mut w, &cid, 10, 65, -3, true));
    let events = run_until_finished(&mut w, "break_block", 20);
    let f = finished(&events, "break_block");
    assert!(!data_bool(f, "success"));
    assert_eq!(data_str(f, "reason"), "missing_tool");
    assert_eq!(data_str(f, "needed"), "stone_pickaxe");
    assert_eq!(data_str(f, "block"), "mock:iron_ore");
    assert_eq!(block_id(&mut w, 10, 65, -3), "mock:iron_ore");

    // Longe (não anda): too_far.
    put(&mut w, &cid, Vec3::new(0.5, 64.0, 0.5));
    reply_data(&break_block(&mut w, &cid, 10, 64, 0, true));
    let events = run_until_finished(&mut w, "break_block", 20);
    assert_eq!(
        data_str(finished(&events, "break_block"), "reason"),
        "too_far"
    );
    assert_eq!(position(&w, &cid), Vec3::new(0.5, 64.0, 0.5), "não andou");

    // Ar: NOT_FOUND na resposta, sem evento.
    let r = break_block(&mut w, &cid, 0, 70, 0, true);
    assert_eq!(r.code, ResultCode::NotFound as i32, "{}", r.message);
    let r = control(
        &mut w,
        &cid,
        Action::BreakBlock(mb_proto::v1::CompanionBreakBlock::default()),
    );
    assert_eq!(r.code, ResultCode::InvalidArgument as i32);

    // Interrompido no meio da quebra (terra debaixo dos pés: não pede ferramenta).
    reply_data(&break_block(&mut w, &cid, 0, 63, 0, true));
    ticks(&mut w, 3);
    reply_data(&control(&mut w, &cid, Action::Stop(Default::default())));
    let events = take_events(&mut w);
    let f = finished(&events, "break_block");
    assert_eq!(data_str(f, "reason"), "interrupted");
    assert_eq!(data_str(f, "detail"), "stop");
    assert_eq!(block_id(&mut w, 0, 63, 0), "mock:dirt", "não quebrou");
}

#[test]
fn break_block_digs_the_ground_under_the_feet_and_falls() {
    let mut w = MockWorld::new(1, "s");
    let cid = spawn_companion(&mut w);
    put(&mut w, &cid, Vec3::new(2.5, 64.0, 2.5));
    let _ = take_events(&mut w);
    reply_data(&break_block(&mut w, &cid, 2, 63, 2, true));
    let events = run_until_finished(&mut w, "break_block", 60);
    let f = finished(&events, "break_block");
    assert!(data_bool(f, "success"), "{:?}", f.data);
    assert_eq!(data_str(f, "block"), "mock:dirt");
    assert_eq!(data_str(f, "tool"), "", "terra sai na mão");
    assert_eq!(carries(&w, &cid, "mock:dirt"), 1);
    assert_eq!(block_id(&mut w, 2, 63, 2), "mock:air");
    assert_eq!(position(&w, &cid).y, 63.0, "caiu no buraco");
}

#[test]
fn walk_follows_points_with_progress_and_steps_up_one_block() {
    let mut w = MockWorld::new(1, "s");
    let cid = spawn_companion(&mut w);
    put(&mut w, &cid, Vec3::new(0.5, 64.0, 0.5));
    // Um degrau de 1 bloco no caminho.
    reply_data(&run(
        &mut w,
        Op::SetBlock(SetBlockRequest {
            position: Some(Vec3::new(2.0, 64.0, 0.0)),
            block: "mock:cobblestone".into(),
            ..Default::default()
        }),
    ));
    let _ = take_events(&mut w);
    let d = reply_data(&walk(
        &mut w,
        &cid,
        vec![
            Vec3::new(2.5, 65.0, 0.5),
            Vec3::new(4.5, 64.0, 0.5),
            Vec3::new(4.5, 64.0, 3.5),
        ],
    ));
    assert_eq!(d.get("action").and_then(Value::as_str), Some("walk"));
    assert_eq!(d.get("points").and_then(Value::as_i64), Some(3));
    let mut max_y: f64 = 0.0;
    let mut events = Vec::new();
    for _ in 0..200 {
        ticks(&mut w, 1);
        max_y = max_y.max(position(&w, &cid).y);
        events.extend(take_events(&mut w));
        if events
            .iter()
            .any(|e| e.r#type == "companion.action_finished")
        {
            break;
        }
    }
    assert_eq!(max_y, 65.0, "subiu no degrau");
    let details: Vec<String> = events
        .iter()
        .filter(|e| e.r#type == "companion.task_progress")
        .map(|e| data_str(e, "detail"))
        .collect();
    assert_eq!(details, vec!["1/3", "2/3", "3/3"]);
    let f = finished(&events, "walk");
    assert!(data_bool(f, "success"), "{:?}", f.data);
    assert_eq!(f.data.get("reached").and_then(Value::as_i64), Some(3));
    assert_eq!(f.data.get("points").and_then(Value::as_i64), Some(3));
    let pos = position(&w, &cid);
    assert!(
        pos.distance_xz(&Vec3::new(4.5, 64.0, 3.5)) <= 0.5 && pos.y == 64.0,
        "{pos:?}"
    );
}

#[test]
fn walk_gets_stuck_on_walls_and_refuses_unsafe_drops() {
    let mut w = MockWorld::new(1, "s");
    let cid = spawn_companion(&mut w);
    // Parede de 2 blocos em x = 10: stuck.
    put(&mut w, &cid, Vec3::new(8.5, 64.0, 0.5));
    let _ = take_events(&mut w);
    reply_data(&walk(&mut w, &cid, vec![Vec3::new(12.5, 64.0, 0.5)]));
    let events = run_until_finished(&mut w, "walk", 100);
    let f = finished(&events, "walk");
    assert_eq!(data_str(f, "reason"), "stuck");
    assert_eq!(f.data.get("reached").and_then(Value::as_i64), Some(0));
    assert!(position(&w, &cid).x < 10.0);

    // Poço de 5 blocos no caminho: unsafe (cai no máximo 3).
    for y in 59..=63 {
        reply_data(&run(
            &mut w,
            Op::SetBlock(SetBlockRequest {
                position: Some(Vec3::new(4.0, y as f64, 4.0)),
                block: "air".into(),
                ..Default::default()
            }),
        ));
    }
    put(&mut w, &cid, Vec3::new(2.5, 64.0, 4.5));
    reply_data(&walk(&mut w, &cid, vec![Vec3::new(6.5, 64.0, 4.5)]));
    let events = run_until_finished(&mut w, "walk", 100);
    assert_eq!(data_str(finished(&events, "walk"), "reason"), "unsafe");
    assert_eq!(position(&w, &cid).y, 64.0);

    // Pedidos inválidos.
    let r = walk(&mut w, &cid, Vec::new());
    assert_eq!(r.code, ResultCode::InvalidArgument as i32);

    // Outra ação interrompe o walk.
    reply_data(&walk(&mut w, &cid, vec![Vec3::new(0.5, 64.0, 8.5)]));
    ticks(&mut w, 2);
    reply_data(&control(&mut w, &cid, Action::Stop(Default::default())));
    let events = take_events(&mut w);
    let f = finished(&events, "walk");
    assert_eq!(data_str(f, "reason"), "interrupted");
}

#[test]
fn place_validates_the_face_and_fills_dug_ground() {
    let mut w = MockWorld::new(1, "s");
    let cid = spawn_companion(&mut w);
    give(&mut w, &cid, "mock:dirt", 2);
    let place_face = |w: &mut MockWorld, face: &str, pos: Vec3| {
        control(
            w,
            &cid,
            Action::Place(CompanionPlace {
                block: "mock:dirt".into(),
                position: Some(pos),
                pick_up_after: false,
                face: face.into(),
            }),
        )
    };
    let r = place_face(&mut w, "diagonal", Vec3::new(3.0, 64.0, 3.0));
    assert_eq!(r.code, ResultCode::InvalidArgument as i32, "{}", r.message);
    let _ = take_events(&mut w);
    reply_data(&place_face(&mut w, "Up", Vec3::new(3.0, 64.0, 3.0)));
    let events = take_events(&mut w);
    let f = finished(&events, "place");
    assert!(data_bool(f, "success"));
    assert_eq!(data_str(f, "face"), "up");
    // Chão inteiro: ocupado; chão cavado: aceita.
    reply_data(&place_face(&mut w, "", Vec3::new(3.0, 63.0, 3.0)));
    let events = take_events(&mut w);
    assert_eq!(data_str(finished(&events, "place"), "reason"), "occupied");
    w.remove_block((3, 63, 3));
    reply_data(&place_face(&mut w, "", Vec3::new(3.0, 63.0, 3.0)));
    let events = take_events(&mut w);
    assert!(data_bool(finished(&events, "place"), "success"));
    assert_eq!(block_id(&mut w, 3, 63, 3), "mock:dirt");
}

#[test]
fn retired_actions_are_unsupported_in_the_mock() {
    let mut w = MockWorld::new(1, "s");
    let cid = spawn_companion(&mut w);
    for action in [
        Action::Mine(Default::default()),
        Action::Explore(Default::default()),
        Action::Obtain(Default::default()),
        Action::Staircase(Default::default()),
    ] {
        let r = control(&mut w, &cid, action);
        assert_eq!(r.code, ResultCode::Unsupported as i32);
        assert!(
            r.message.starts_with("ação aposentada no protocolo 1.8: "),
            "{}",
            r.message
        );
    }
    let r = run(
        &mut w,
        Op::PlayerTask(mb_proto::v1::PlayerTaskRequest {
            action: Some(mb_proto::v1::player_task_request::Action::Scan(
                Default::default(),
            )),
            ..Default::default()
        }),
    );
    assert_eq!(r.code, ResultCode::Unsupported as i32);
}

#[tokio::test]
async fn retired_actions_are_unimplemented_through_the_core() {
    let core = Core::new(
        CoreConfig::default(),
        AdapterRegistry::new().with(GAME_ID, factory),
    );
    let game = start(core.clone(), MockConfig::default())
        .await
        .expect("mock inicia");
    let err = core
        .execute(
            "",
            Op::ControlCompanion(ControlCompanionRequest {
                companion_id: "x".into(),
                action: Some(Action::Mine(Default::default())),
                ..Default::default()
            }),
        )
        .await
        .expect_err("aposentada");
    assert_eq!(err.kind(), mb_core::ErrorKind::Unimplemented);
    assert_eq!(
        err.to_string(),
        "ação aposentada no protocolo 1.8: use break_block"
    );
    // get_blocks passa pelo core (world.blocks declarada).
    let r = core
        .execute(
            "",
            Op::GetBlocks(mb_proto::v1::GetBlocksRequest {
                min: Some(Vec3::new(10.0, 64.0, 0.0)),
                max: Some(Vec3::new(10.0, 64.0, 0.0)),
                ..Default::default()
            }),
        )
        .await
        .expect("get_blocks");
    match r.payload {
        Some(Payload::Blocks(b)) => assert_eq!(b.palette, vec!["mock:air", "mock:stone"]),
        other => panic!("esperava blocks, veio {other:?}"),
    }
    game.stop().await;
}

// ---- Protocolo 1.9: companheira humana e RPGs (módulo `rpg`) ----

mod rpg_1_9 {
    use super::*;
    use crate::rpg::{ABILITIES, AVATARS, CHEST_ID, DOOR_ID, HEAL_COST, MAGICKA_MAX};
    use mb_proto::v1::{
        CompanionAppearance, CompanionInteract, CompanionStop, CompanionUseAbility, CompanionWait,
        Event, PlayerActivate, PlayerTaskRequest, player_task_request,
    };

    /// Roda até `max` ticks juntando os eventos; para no primeiro que satisfaz `pred`.
    fn events_until(
        world: &mut MockWorld,
        max: usize,
        pred: impl Fn(&Event) -> bool,
    ) -> Vec<Event> {
        let mut all = take_events(world);
        if all.iter().any(&pred) {
            return all;
        }
        for _ in 0..max {
            world.tick(TICK_MS);
            let evs = take_events(world);
            let done = evs.iter().any(&pred);
            all.extend(evs);
            if done {
                break;
            }
        }
        all
    }

    fn finished<'a>(events: &'a [Event], ty: &str, action: &str) -> Option<&'a Event> {
        events.iter().find(|e| {
            e.r#type == ty && e.data.get("action").and_then(Value::as_str) == Some(action)
        })
    }

    fn s(e: &Event, key: &str) -> String {
        e.data
            .get(key)
            .and_then(Value::as_str)
            .unwrap_or_default()
            .to_string()
    }

    fn chat(world: &mut MockWorld, text: &str) -> CommandResult {
        run(
            world,
            Op::Chat(ChatRequest {
                message: text.into(),
                ..Default::default()
            }),
        )
    }

    fn activate(world: &mut MockWorld, a: PlayerActivate) -> CommandResult {
        run(
            world,
            Op::PlayerTask(PlayerTaskRequest {
                action: Some(player_task_request::Action::Activate(a)),
                ..Default::default()
            }),
        )
    }

    fn extra(world: &MockWorld, id: &str, key: &str) -> String {
        world
            .entity_state(id)
            .and_then(|e| {
                e.extra
                    .get(key)
                    .and_then(|v| v.as_str().map(str::to_string))
            })
            .unwrap_or_default()
    }

    /// Protocolo 1.10: a voz não mexe na ação, vale com a companheira caída e confere a ordem.
    #[test]
    fn voice_is_only_sound() {
        let mut w = MockWorld::new(7, "mock-1");
        let cid = spawn_companion(&mut w);
        let voice = |utterance, seq| {
            Action::Voice(mb_proto::v1::CompanionVoiceChunk {
                utterance,
                seq,
                data: vec![0; 100].into(),
                sample_rate: 24_000,
                volume: 1.0,
                ..Default::default()
            })
        };
        assert_eq!(
            control(&mut w, &cid, voice(1, 2)).code,
            ResultCode::Unavailable as i32
        );
        for seq in [0, 1, 1, 0, 2] {
            let r = control(&mut w, &cid, voice(1, seq));
            assert_eq!(r.code, ResultCode::Ok as i32, "{seq}: {}", r.message);
        }
        chat(&mut w, "/mb downed");
        assert_eq!(
            control(&mut w, &cid, voice(2, 0)).code,
            ResultCode::Ok as i32
        );
    }

    #[test]
    fn hello_declares_lists_of_abilities_and_avatars() {
        let h = hello("x");
        let list = |cap: &str, key: &str| -> Vec<String> {
            h.capabilities
                .iter()
                .find(|c| c.name == cap)
                .and_then(|c| c.params.get(key))
                .and_then(Value::as_list)
                .map(|l| {
                    l.iter()
                        .filter_map(|v| v.as_str().map(str::to_string))
                        .collect()
                })
                .unwrap_or_default()
        };
        assert_eq!(list("companion.abilities", "list"), ABILITIES);
        assert_eq!(list("companion.appearance", "avatars"), AVATARS);
        for cap in [
            "companion.interact",
            "events.dialogue",
            "events.quest",
            "events.location",
        ] {
            assert!(CAPABILITIES.contains(&cap), "{cap}");
        }
    }

    #[test]
    fn wait_stays_or_wanders_in_the_radius() {
        let mut w = MockWorld::new(1, "mock-1");
        let cid = spawn_companion(&mut w);
        let start = position(&w, &cid);
        let d = reply_data(&control(
            &mut w,
            &cid,
            Action::Wait(CompanionWait::default()),
        ));
        assert_eq!(d["mode"].as_str(), Some("stay"));
        ticks(&mut w, 40);
        assert!(position(&w, &cid).distance(&start) < 0.01, "parada");
        assert_eq!(extra(&w, &cid, "action"), "wait");

        let d = reply_data(&control(
            &mut w,
            &cid,
            Action::Wait(CompanionWait {
                sandbox: true,
                radius_m: 3.0,
                position: None,
            }),
        ));
        assert_eq!(d["mode"].as_str(), Some("sandbox"));
        let mut moved = false;
        for _ in 0..200 {
            w.tick(TICK_MS);
            let p = position(&w, &cid);
            assert!(p.distance_xz(&start) <= 3.0 + 0.5, "{p:?} fora do raio");
            moved |= p.distance(&start) > 0.2;
        }
        assert!(moved, "sandbox passeia");
        // Outra ordem encerra a espera.
        control(&mut w, &cid, Action::Stop(CompanionStop::default()));
        let evs = take_events(&mut w);
        assert!(finished(&evs, "companion.action_finished", "wait").is_some());
    }

    #[test]
    fn interact_opens_and_closes_the_chest() {
        let mut w = MockWorld::new(1, "mock-1");
        let cid = spawn_companion(&mut w);
        let interact = |entity_id: &str| {
            Action::Interact(CompanionInteract {
                entity_id: entity_id.into(),
                position: None,
            })
        };
        let d = reply_data(&control(&mut w, &cid, interact(CHEST_ID)));
        assert_eq!(d["accepted"].as_bool(), Some(true));
        assert_eq!(d["kind"].as_str(), Some("container"));
        let evs = events_until(&mut w, 200, |e| e.r#type == "companion.action_finished");
        let fin = finished(&evs, "companion.action_finished", "interact").expect("fim");
        assert_eq!(fin.data["success"].as_bool(), Some(true), "{fin:?}");
        assert_eq!(s(fin, "target"), CHEST_ID);
        assert_eq!(s(fin, "kind"), "container");
        assert_eq!(s(fin, "state"), "open");
        // De novo, pela posição do bloco: fecha.
        control(
            &mut w,
            &cid,
            Action::Interact(CompanionInteract {
                entity_id: String::new(),
                position: Some(Vec3::new(2.0, 64.0, -3.0)),
            }),
        );
        let evs = events_until(&mut w, 200, |e| e.r#type == "companion.action_finished");
        let fin = finished(&evs, "companion.action_finished", "interact").expect("fim");
        assert_eq!(s(fin, "state"), "closed");
        // A porta.
        control(&mut w, &cid, interact(DOOR_ID));
        let evs = events_until(&mut w, 300, |e| e.r#type == "companion.action_finished");
        let fin = finished(&evs, "companion.action_finished", "interact").expect("fim");
        assert_eq!(s(fin, "kind"), "door");
        assert_eq!(s(fin, "state"), "open");
        // Alvo que não existe: aceita e termina com not_found.
        reply_data(&control(&mut w, &cid, interact("mock:nada")));
        let evs = events_until(&mut w, 5, |e| e.r#type == "companion.action_finished");
        let fin = finished(&evs, "companion.action_finished", "interact").expect("fim");
        assert_eq!(fin.data["success"].as_bool(), Some(false));
        assert_eq!(s(fin, "reason"), "not_found");
    }

    #[test]
    fn use_ability_heals_burns_and_spends_magicka() {
        let mut w = MockWorld::new(1, "mock-1");
        let cid = spawn_companion(&mut w);
        let ability = |name: &str, target: &str| {
            Action::UseAbility(CompanionUseAbility {
                ability: name.into(),
                target_id: target.into(),
                position: None,
            })
        };
        w.entities.get_mut(&cid).unwrap().health = 10.0;
        let d = reply_data(&control(&mut w, &cid, ability("heal", "")));
        assert_eq!(d["target"].as_str(), Some(cid.as_str()));
        let evs = events_until(&mut w, 40, |e| e.r#type == "companion.action_finished");
        let fin = finished(&evs, "companion.action_finished", "use_ability").expect("fim");
        assert_eq!(fin.data["success"].as_bool(), Some(true), "{fin:?}");
        assert_eq!(w.entities[&cid].health, 15.0);
        let mana = crate::rpg::magicka(&w.entities[&cid]);
        assert!(mana < MAGICKA_MAX - HEAL_COST + 1.0, "{mana}");

        // flames no lobo: anda até o alcance e fere 4.
        let wolf = "mock-npc-3";
        let before = w.entities[wolf].health;
        control(&mut w, &cid, ability("flames", wolf));
        let evs = events_until(&mut w, 200, |e| e.r#type == "companion.action_finished");
        let fin = finished(&evs, "companion.action_finished", "use_ability").expect("fim");
        assert_eq!(fin.data["success"].as_bool(), Some(true), "{fin:?}");
        assert_eq!(w.entities[wolf].health, before - 4.0);

        // Sem magia, habilidade desconhecida e sem alvo.
        w.entities
            .get_mut(&cid)
            .unwrap()
            .parameters
            .insert("magicka".into(), Value::double(0.0));
        for (action, reason) in [
            (ability("heal", ""), "no_magicka"),
            (ability("teleporte", ""), "unknown_ability"),
            (ability("flames", ""), "no_target"),
        ] {
            reply_data(&control(&mut w, &cid, action));
            let evs = events_until(&mut w, 5, |e| e.r#type == "companion.action_finished");
            let fin = finished(&evs, "companion.action_finished", "use_ability").expect("fim");
            assert_eq!(s(fin, "reason"), reason);
        }
        // A magia volta com o tempo (+5/s).
        ticks(&mut w, 20);
        let mana = crate::rpg::magicka(&w.entities[&cid]);
        assert!((4.0..=6.0).contains(&mana), "{mana}");
    }

    #[test]
    fn appearance_accepts_only_declared_avatars() {
        let mut w = MockWorld::new(1, "mock-1");
        let cid = spawn_companion(&mut w);
        assert_eq!(extra(&w, &cid, "avatar"), "default");
        let set = |avatar: &str| {
            Action::Appearance(CompanionAppearance {
                avatar: avatar.into(),
            })
        };
        let d = reply_data(&control(&mut w, &cid, set("Red")));
        assert_eq!(d["avatar"].as_str(), Some("red"));
        assert_eq!(extra(&w, &cid, "avatar"), "red");
        let r = control(&mut w, &cid, set("dourado"));
        assert_eq!(r.code, ResultCode::InvalidArgument as i32);
        assert!(r.message.starts_with("unknown_avatar"), "{}", r.message);
        let d = reply_data(&control(&mut w, &cid, set("")));
        assert_eq!(d["avatar"].as_str(), Some("default"));
    }

    #[test]
    fn dialogue_takes_control_and_gives_it_back() {
        let mut w = MockWorld::new(1, "mock-1");
        let cid = spawn_companion(&mut w);
        control(&mut w, &cid, Action::Wait(CompanionWait::default()));
        take_events(&mut w);
        reply_data(&chat(&mut w, "/mb dialogue Bom dia"));
        let evs = take_events(&mut w);
        let line = evs
            .iter()
            .find(|e| e.r#type == "dialogue.line")
            .expect("fala");
        assert_eq!(s(line, "text"), "Bom dia");
        assert_eq!(line.data["choice"].as_bool(), Some(false));
        let rel = evs
            .iter()
            .find(|e| e.r#type == "companion.control_released")
            .expect("released");
        assert_eq!(s(rel, "cause"), "dialogue");
        // A espera em andamento foi interrompida.
        let fin = finished(&evs, "companion.action_finished", "wait").expect("interrompida");
        assert_eq!(s(fin, "reason"), "interrupted");
        assert_eq!(extra(&w, &cid, "control"), "game");
        assert_eq!(extra(&w, &cid, "control_cause"), "dialogue");
        let r = control(&mut w, &cid, Action::Stop(CompanionStop::default()));
        assert_eq!(r.code, ResultCode::Unavailable as i32);
        assert!(r.message.contains("(dialogue)"), "{}", r.message);

        let evs = events_until(&mut w, 40, |e| e.r#type == "companion.control_restored");
        let back = evs
            .iter()
            .find(|e| e.r#type == "companion.control_restored")
            .expect("restored");
        assert_eq!(s(back, "cause"), "dialogue");
        assert_eq!(extra(&w, &cid, "control"), "host");
        reply_data(&control(
            &mut w,
            &cid,
            Action::Stop(CompanionStop::default()),
        ));
        // Ninguém retomou a espera sozinho.
        assert_eq!(extra(&w, &cid, "action"), "");
    }

    #[test]
    fn downed_and_scene() {
        let mut w = MockWorld::new(1, "mock-1");
        let cid = spawn_companion(&mut w);
        reply_data(&chat(&mut w, "/mb downed"));
        let evs = take_events(&mut w);
        let down = evs
            .iter()
            .find(|e| e.r#type == "companion.downed")
            .expect("downed");
        assert_eq!(s(down, "cause"), "damage");
        assert!(down.data.contains_key("health"));
        assert!(
            evs.iter()
                .any(|e| e.r#type == "companion.control_released" && s(e, "cause") == "downed")
        );
        let evs = events_until(&mut w, 30, |e| e.r#type == "companion.recovered");
        assert!(
            !evs.iter().any(|e| e.r#type == "companion.recovered"),
            "antes de 2 s"
        );
        let evs = events_until(&mut w, 30, |e| e.r#type == "companion.control_restored");
        let pos = |ty: &str| evs.iter().position(|e| e.r#type == ty).expect(ty);
        assert!(pos("companion.recovered") <= pos("companion.control_restored"));

        reply_data(&chat(&mut w, "/mb scene 500"));
        assert_eq!(extra(&w, &cid, "control_cause"), "scene");
        let evs = events_until(&mut w, 20, |e| e.r#type == "companion.control_restored");
        assert!(
            evs.iter()
                .any(|e| e.r#type == "companion.control_restored" && s(e, "cause") == "scene")
        );
        assert_eq!(
            chat(&mut w, "/mb scene x").code,
            ResultCode::InvalidArgument as i32
        );
        assert_eq!(
            chat(&mut w, "/mb voar").code,
            ResultCode::InvalidArgument as i32
        );
    }

    #[test]
    fn quest_and_location_events() {
        let mut w = MockWorld::new(1, "mock-1");
        reply_data(&chat(&mut w, "/mb quest mock:q1 10"));
        let evs = take_events(&mut w);
        let q = evs
            .iter()
            .find(|e| e.r#type == "quest.updated")
            .expect("quest");
        assert_eq!(s(q, "quest"), "mock:q1");
        assert_eq!(q.data["stage"].as_i64(), Some(10));
        assert_eq!(s(q, "state"), "objective");

        reply_data(&chat(&mut w, "/mb location mock:cave dungeon"));
        let evs = take_events(&mut w);
        let l = evs
            .iter()
            .find(|e| e.r#type == "location.changed")
            .expect("lugar");
        assert_eq!(s(l, "location"), "mock:cave");
        assert_eq!(s(l, "kind"), "dungeon");
        assert_eq!(s(l, "previous"), "mock:town");
        assert_eq!(l.data["discovered"].as_bool(), Some(true));
        assert_eq!(
            chat(&mut w, "/mb location mock:x castelo").code,
            ResultCode::InvalidArgument as i32
        );

        // Cruzar x = 100 sai sozinho.
        w.entities.get_mut(PLAYER_ID).unwrap().pos.x = 150.0;
        ticks(&mut w, 1);
        let evs = take_events(&mut w);
        let l = evs
            .iter()
            .find(|e| e.r#type == "location.changed")
            .expect("ermos");
        assert_eq!(s(l, "location"), "mock:wilds");
        assert_eq!(s(l, "kind"), "wilderness");
        w.entities.get_mut(PLAYER_ID).unwrap().pos.x = 0.0;
        ticks(&mut w, 1);
        let evs = take_events(&mut w);
        let l = evs
            .iter()
            .find(|e| e.r#type == "location.changed")
            .expect("cidade");
        assert_eq!(s(l, "location"), "mock:town");
        assert_eq!(l.data["discovered"].as_bool(), Some(false));
    }

    #[test]
    fn player_activate_in_reach_or_too_far() {
        let mut w = MockWorld::new(1, "mock-1");
        let d = reply_data(&activate(
            &mut w,
            PlayerActivate {
                entity_id: CHEST_ID.into(),
                position: None,
            },
        ));
        assert_eq!(d["accepted"].as_bool(), Some(true));
        let evs = events_until(&mut w, 20, |e| e.r#type == "player.task_finished");
        let fin = finished(&evs, "player.task_finished", "activate").expect("fim");
        assert_eq!(fin.data["success"].as_bool(), Some(true), "{fin:?}");
        assert_eq!(s(fin, "kind"), "container");
        assert_eq!(s(fin, "state"), "open");
        // A porta está a mais de 4,5 m.
        activate(
            &mut w,
            PlayerActivate {
                entity_id: DOOR_ID.into(),
                position: None,
            },
        );
        let evs = events_until(&mut w, 5, |e| e.r#type == "player.task_finished");
        let fin = finished(&evs, "player.task_finished", "activate").expect("fim");
        assert_eq!(s(fin, "reason"), "too_far");
    }
}

// ---- Complemento do protocolo 1.9: objetos, itens obtidos, estação, unlock e light_torch ----

mod rpg_1_9_complement {
    use super::*;
    use crate::gear::CompanionGear;
    use crate::rpg::{
        BRAZIER_ID, CHEST_ID, DOOR_ID, FORGE_ID, GATE_ID, GOLD_ITEM, LOCKPICK_ID, ORE_ID, ORE_ITEM,
        STRONGBOX_ID,
    };
    use crate::world::InvItem;
    use mb_proto::v1::{
        CompanionInteract, CompanionUseAbility, Event, GetObjectsRequest, ObjectsResponse,
        PlayerActivate, PlayerTaskRequest, WorldObject, player_task_request,
    };

    fn objects(world: &mut MockWorld, r: GetObjectsRequest) -> ObjectsResponse {
        let res = run(world, Op::GetObjects(r));
        assert_eq!(res.code, ResultCode::Ok as i32, "{}", res.message);
        match res.payload {
            Some(Payload::Objects(o)) => o,
            other => panic!("esperava objects, veio {other:?}"),
        }
    }

    fn find<'a>(o: &'a ObjectsResponse, id: &str) -> Option<&'a WorldObject> {
        o.objects.iter().find(|x| x.id == id)
    }

    /// Roda até o próximo evento `ty` com `action` (até `max` ticks).
    fn finish(world: &mut MockWorld, max: usize, ty: &str, action: &str) -> Event {
        for _ in 0..=max {
            if let Some(e) = take_events(world).into_iter().find(|e| {
                e.r#type == ty && e.data.get("action").and_then(Value::as_str) == Some(action)
            }) {
                return e;
            }
            world.tick(TICK_MS);
        }
        panic!("{ty}/{action}: nada em {max} ticks");
    }

    fn s(e: &Event, key: &str) -> String {
        e.data
            .get(key)
            .and_then(Value::as_str)
            .unwrap_or_default()
            .to_string()
    }

    fn items(e: &Event) -> Vec<String> {
        e.data
            .get("items")
            .and_then(Value::as_list)
            .map(|l| {
                l.iter()
                    .filter_map(|v| v.as_str().map(str::to_string))
                    .collect()
            })
            .unwrap_or_default()
    }

    fn give(world: &mut MockWorld, cid: &str, id: &str, n: i32) {
        world
            .entities
            .get_mut(cid)
            .unwrap()
            .gear
            .get_or_insert_with(CompanionGear::default)
            .store(InvItem::from_id(id, "", n))
            .expect("cabe");
    }

    fn interact(world: &mut MockWorld, cid: &str, id: &str) -> Event {
        reply_data(&control(
            world,
            cid,
            Action::Interact(CompanionInteract {
                entity_id: id.into(),
                position: None,
            }),
        ));
        finish(world, 600, "companion.action_finished", "interact")
    }

    fn ability(world: &mut MockWorld, cid: &str, name: &str, target: &str) -> Event {
        reply_data(&control(
            world,
            cid,
            Action::UseAbility(CompanionUseAbility {
                ability: name.into(),
                target_id: target.into(),
                position: None,
            }),
        ));
        finish(world, 600, "companion.action_finished", "use_ability")
    }

    fn activate(world: &mut MockWorld, id: &str) -> Event {
        reply_data(&run(
            world,
            Op::PlayerTask(PlayerTaskRequest {
                action: Some(player_task_request::Action::Activate(PlayerActivate {
                    entity_id: id.into(),
                    position: None,
                })),
                ..Default::default()
            }),
        ));
        finish(world, 100, "player.task_finished", "activate")
    }

    #[test]
    fn get_objects_lists_nearby_objects_sorted_and_filtered() {
        let mut w = MockWorld::new(1, "mock-1");
        let all = objects(&mut w, GetObjectsRequest::default());
        assert_eq!(all.world, "mock:overworld");
        assert!(!all.truncated);
        for id in [
            DOOR_ID,
            CHEST_ID,
            ORE_ID,
            FORGE_ID,
            STRONGBOX_ID,
            GATE_ID,
            BRAZIER_ID,
        ] {
            assert!(find(&all, id).is_some(), "{id}");
        }
        let d: Vec<f64> = all.objects.iter().map(|o| o.distance_m).collect();
        assert!(d.windows(2).all(|p| p[0] <= p[1]), "{d:?}");
        let forge = find(&all, FORGE_ID).unwrap();
        assert_eq!(forge.kind, "station");
        assert_eq!(forge.extra["station"].as_str(), Some("forge"));
        let ore = find(&all, ORE_ID).unwrap();
        assert_eq!(ore.kind, "ore_vein");
        assert_eq!(ore.extra["ore"].as_str(), Some(ORE_ITEM));
        let strongbox = find(&all, STRONGBOX_ID).unwrap();
        assert!(strongbox.locked);
        assert_eq!(strongbox.lock_level, "adept");
        assert_eq!(strongbox.state, "closed");
        assert_eq!(find(&all, BRAZIER_ID).unwrap().state, "unlit");
        assert_eq!(find(&all, DOOR_ID).unwrap().base, "mock:door");

        // kinds, limite e raio.
        let stations = objects(
            &mut w,
            GetObjectsRequest {
                kinds: vec!["station".into()],
                ..Default::default()
            },
        );
        assert_eq!(stations.objects.len(), 1);
        assert_eq!(stations.objects[0].id, FORGE_ID);
        let two = objects(
            &mut w,
            GetObjectsRequest {
                limit: 2,
                ..Default::default()
            },
        );
        assert_eq!(two.objects.len(), 2);
        assert!(two.truncated);
        let near = objects(
            &mut w,
            GetObjectsRequest {
                center: Some(Vec3::new(8.5, 64.5, 8.5)),
                radius_m: 1.0,
                ..Default::default()
            },
        );
        assert_eq!(near.objects.len(), 1);
        assert!(near.objects[0].distance_m < 0.01);

        // Item no chão aparece como `item`.
        run(
            &mut w,
            Op::SpawnEntity(SpawnEntityRequest {
                r#type: "mock:item/apple".into(),
                position: Some(Vec3::new(1.0, 64.0, 1.0)),
                ..Default::default()
            }),
        );
        let only_items = objects(
            &mut w,
            GetObjectsRequest {
                kinds: vec!["item".into()],
                ..Default::default()
            },
        );
        assert!(
            only_items
                .objects
                .iter()
                .any(|o| o.kind == "item" && o.extra["item"].as_str() == Some("mock:item/apple x1")),
            "{only_items:?}"
        );

        // Outro mundo existe, mas não tem objetos; mundo desconhecido e pedidos inválidos.
        let caves = objects(
            &mut w,
            GetObjectsRequest {
                world: "mock:caves".into(),
                ..Default::default()
            },
        );
        assert!(caves.objects.is_empty());
        let r = run(
            &mut w,
            Op::GetObjects(GetObjectsRequest {
                world: "mock:nada".into(),
                ..Default::default()
            }),
        );
        assert_eq!(r.code, ResultCode::NotFound as i32);
        for bad in [
            GetObjectsRequest {
                radius_m: 65.0,
                ..Default::default()
            },
            GetObjectsRequest {
                limit: 300,
                ..Default::default()
            },
        ] {
            let r = run(&mut w, Op::GetObjects(bad));
            assert_eq!(r.code, ResultCode::InvalidArgument as i32);
        }
    }

    #[test]
    fn mining_the_vein_needs_a_pickaxe_and_gives_ore() {
        let mut w = MockWorld::new(1, "mock-1");
        let cid = spawn_companion(&mut w);
        let fin = interact(&mut w, &cid, ORE_ID);
        assert_eq!(fin.data["success"].as_bool(), Some(false), "{fin:?}");
        assert_eq!(s(&fin, "reason"), "missing_tool");
        assert_eq!(s(&fin, "needed"), "pickaxe");
        assert_eq!(s(&fin, "kind"), "ore_vein");

        give(&mut w, &cid, "mock:item/iron_pickaxe", 1);
        let fin = interact(&mut w, &cid, ORE_ID);
        assert_eq!(fin.data["success"].as_bool(), Some(true), "{fin:?}");
        assert_eq!(items(&fin), vec![format!("{ORE_ITEM} x1")]);
        assert_eq!(carries(&w, &cid, ORE_ITEM), 1);
        // Uma porta não dá nada, mas `items` vem sempre.
        let fin = interact(&mut w, &cid, DOOR_ID);
        assert_eq!(fin.data["success"].as_bool(), Some(true));
        assert!(fin.data.contains_key("items"));
        assert!(items(&fin).is_empty());
    }

    #[test]
    fn unlock_then_loot_the_strongbox() {
        let mut w = MockWorld::new(1, "mock-1");
        let cid = spawn_companion(&mut w);
        // Trancado: interact falha com locked + lock_level.
        let fin = interact(&mut w, &cid, STRONGBOX_ID);
        assert_eq!(s(&fin, "reason"), "locked");
        assert_eq!(s(&fin, "lock_level"), "adept");
        // Sem gazua, fechadura mestre e o que não está trancado.
        let fin = ability(&mut w, &cid, "unlock", STRONGBOX_ID);
        assert_eq!(s(&fin, "reason"), "no_lockpick");
        give(&mut w, &cid, LOCKPICK_ID, 2);
        let fin = ability(&mut w, &cid, "unlock", GATE_ID);
        assert_eq!(s(&fin, "reason"), "too_hard");
        let fin = ability(&mut w, &cid, "unlock", DOOR_ID);
        assert_eq!(s(&fin, "reason"), "not_locked");
        let fin = ability(&mut w, &cid, "unlock", "mock:nada");
        assert_eq!(s(&fin, "reason"), "no_target");

        let fin = ability(&mut w, &cid, "unlock", STRONGBOX_ID);
        assert_eq!(fin.data["success"].as_bool(), Some(true), "{fin:?}");
        assert_eq!(fin.data["locked"].as_bool(), Some(false));
        assert_eq!(s(&fin, "lock_level"), "adept");
        let fin = interact(&mut w, &cid, STRONGBOX_ID);
        assert_eq!(fin.data["success"].as_bool(), Some(true), "{fin:?}");
        assert_eq!(s(&fin, "state"), "open");
        assert_eq!(items(&fin), vec![format!("{GOLD_ITEM} x3")]);
        assert_eq!(carries(&w, &cid, GOLD_ITEM), 3);
        // Fecha vazio.
        let fin = interact(&mut w, &cid, STRONGBOX_ID);
        assert_eq!(s(&fin, "state"), "closed");
        assert!(items(&fin).is_empty());
        let listed = objects(&mut w, GetObjectsRequest::default());
        let sb = find(&listed, STRONGBOX_ID).unwrap();
        assert!(!sb.locked);
        assert_eq!(sb.extra["empty"].as_bool(), Some(true));
    }

    #[test]
    fn light_torch_in_hand_or_on_a_brazier() {
        let mut w = MockWorld::new(1, "mock-1");
        let cid = spawn_companion(&mut w);
        let fin = ability(&mut w, &cid, "light_torch", "");
        assert_eq!(fin.data["success"].as_bool(), Some(true), "{fin:?}");
        assert_eq!(s(&fin, "state"), "lit");
        let torch = w
            .entity_state(&cid)
            .and_then(|e| e.extra.get("torch").and_then(Value::as_bool));
        assert_eq!(torch, Some(true));
        let fin = ability(&mut w, &cid, "light_torch", BRAZIER_ID);
        assert_eq!(fin.data["success"].as_bool(), Some(true), "{fin:?}");
        assert_eq!(s(&fin, "state"), "lit");
        let listed = objects(&mut w, GetObjectsRequest::default());
        assert_eq!(find(&listed, BRAZIER_ID).unwrap().state, "lit");
        let fin = ability(&mut w, &cid, "light_torch", FORGE_ID);
        assert_eq!(s(&fin, "reason"), "no_target");
    }

    #[test]
    fn craft_picks_or_refuses_the_station() {
        let mut w = MockWorld::new(1, "mock-1");
        let cid = spawn_companion(&mut w);
        give(&mut w, &cid, ORE_ITEM, 2);
        let craft_at = |w: &mut MockWorld, item: &str, station: &str| {
            reply_data(&control(
                w,
                &cid,
                Action::Craft(CompanionCraft {
                    item: item.into(),
                    count: 1,
                    station: station.into(),
                }),
            ));
            finish(w, 2, "companion.action_finished", "craft")
        };
        // Vazio = a forja mais perto (a até 32 m).
        let fin = craft_at(&mut w, "iron_dagger", "");
        assert_eq!(fin.data["success"].as_bool(), Some(true), "{fin:?}");
        assert_eq!(s(&fin, "station"), "forge");
        assert_eq!(carries(&w, &cid, "mock:item/iron_dagger"), 1);
        // Pelo id do objeto também serve.
        let fin = craft_at(&mut w, "iron_dagger", FORGE_ID);
        assert_eq!(fin.data["success"].as_bool(), Some(true), "{fin:?}");
        // Estação que não serve a receita.
        for (item, station) in [
            ("iron_dagger", "crafting_table"),
            ("iron_dagger", "smelter"),
            ("planks", "forge"),
        ] {
            let fin = craft_at(&mut w, item, station);
            assert_eq!(s(&fin, "reason"), "no_station", "{item} @ {station}");
        }
        // Longe da forja.
        give(&mut w, &cid, ORE_ITEM, 1);
        w.entities.get_mut(&cid).unwrap().pos = Vec3::new(60.0, 64.0, 60.0);
        let fin = craft_at(&mut w, "iron_dagger", "");
        assert_eq!(s(&fin, "reason"), "no_station");
    }

    #[test]
    fn player_activate_mines_with_a_pickaxe_and_crafts_at_the_forge() {
        let mut w = MockWorld::new(1, "mock-1");
        w.entities.get_mut(PLAYER_ID).unwrap().pos = Vec3::new(-6.5, 64.0, -6.5);
        let fin = activate(&mut w, ORE_ID);
        assert_eq!(s(&fin, "reason"), "missing_tool", "{fin:?}");
        {
            let inv = w
                .entities
                .get_mut(PLAYER_ID)
                .unwrap()
                .player_inventory
                .as_mut()
                .unwrap();
            assert!(crate::player_tasks::add_item(
                inv,
                InvItem::from_id("mock:item/iron_pickaxe", "", 1)
            ));
        }
        let fin = activate(&mut w, ORE_ID);
        assert_eq!(fin.data["success"].as_bool(), Some(true), "{fin:?}");
        assert_eq!(items(&fin), vec![format!("{ORE_ITEM} x1")]);

        // craft do jogador perto da forja.
        w.entities.get_mut(PLAYER_ID).unwrap().pos = Vec3::new(6.0, 64.0, 6.0);
        let d = reply_data(&run(
            &mut w,
            Op::PlayerTask(PlayerTaskRequest {
                action: Some(player_task_request::Action::Craft(CompanionCraft {
                    item: "iron_dagger".into(),
                    count: 1,
                    station: "forge".into(),
                })),
                ..Default::default()
            }),
        ));
        assert_eq!(d["success"].as_bool(), Some(true), "{d:?}");
        assert_eq!(d["station"].as_str(), Some("forge"));
        let d = reply_data(&run(
            &mut w,
            Op::PlayerTask(PlayerTaskRequest {
                action: Some(player_task_request::Action::Craft(CompanionCraft {
                    item: "stick".into(),
                    count: 1,
                    station: "forge".into(),
                })),
                ..Default::default()
            }),
        ));
        assert_eq!(d["reason"].as_str(), Some("no_station"));
    }
}

#[test]
fn vr_points_at_who_is_in_front() {
    let mut w = MockWorld::new(1, "mock-1");
    let p = position(&w, PLAYER_ID);
    let player = w.entities.get_mut(PLAYER_ID).expect("jogador");
    player.yaw = 90.0; // olha para -X
    let npc = w.entities.get_mut("mock-npc-1").expect("npc");
    (npc.pos.x, npc.pos.y, npc.pos.z) = (p.x - 5.0, p.y, p.z);
    take_events(&mut w);
    w.vr_command("point right").expect("gesto");
    w.tick(1000);
    let ev = take_events(&mut w)
        .into_iter()
        .find(|e| e.r#type == "vr.gesture")
        .expect("evento");
    assert_eq!(ev.target.map(|t| t.id).as_deref(), Some("mock-npc-1"));
    let dir = ev.data["direction"].as_vec3().expect("direção");
    assert!(dir.x < -0.9, "aponta para onde o jogador olha: {dir:?}");
    let frame = w.take_vr_frame().expect("quadro");
    let head = frame.head.and_then(|h| h.world_position).expect("cabeça");
    assert!((head.x - p.x).abs() < 0.01 && (head.y - p.y - 1.7).abs() < 0.01);
    // A mão direita de quem olha para -X fica para -Z.
    let hand = frame
        .right
        .and_then(|h| h.pose)
        .and_then(|h| h.world_position)
        .expect("mão");
    assert!(hand.z < p.z && hand.x < p.x, "{hand:?}");
    assert!(w.vr_command("dançar").is_err() && w.vr_command("press nada").is_err());
}
