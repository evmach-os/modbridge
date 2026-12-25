//! Protocolo 1.7 de ponta a ponta: piloto automático do protagonista (`Player.Task`) pelo gRPC,
//! com o bridge completo em processo (Control API em TCP, sessão `mock-1`) e os eventos
//! `player.task_progress`/`player.task_finished` pelo `Events.Subscribe`.

use std::time::Duration;

use mb_proto::v1::events_client::EventsClient;
use mb_proto::v1::player_client::PlayerClient;
use mb_proto::v1::player_task_request::Action;
use mb_proto::v1::session_client::SessionClient;
use mb_proto::v1::{
    CommandReply, CompanionCraft, Event, GetCapabilitiesRequest, PlayerMineBlock, PlayerPath,
    PlayerPlace, PlayerScan, PlayerStop, PlayerTaskRequest, PlayerWalk, SubscribeRequest, Value,
    Vec3,
};
use modbridge_bridge_app::{BridgeOptions, RunningBridge, start_bridge};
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

async fn next_event(stream: &mut tonic::Streaming<Event>, ty: &str, secs: u64) -> Event {
    tokio::time::timeout(Duration::from_secs(secs), async {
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
    .unwrap_or_else(|_| panic!("evento {ty} não chegou em {secs} s"))
}

fn task(action: Action) -> PlayerTaskRequest {
    PlayerTaskRequest {
        session: MOCK.into(),
        action: Some(action),
    }
}

fn flag(reply: &CommandReply, key: &str) -> bool {
    reply
        .data
        .get(key)
        .and_then(Value::as_bool)
        .unwrap_or_else(|| panic!("{key}: {:?}", reply.data))
}

fn text(data: &std::collections::HashMap<String, Value>, key: &str) -> String {
    data.get(key)
        .and_then(Value::as_str)
        .unwrap_or_default()
        .to_string()
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn player_autopilot_over_grpc() {
    let (bridge, channel) = start().await;

    // O mock declara as duas capacidades novas.
    let caps = SessionClient::new(channel.clone())
        .get_capabilities(GetCapabilitiesRequest {
            session: MOCK.into(),
        })
        .await
        .expect("capacidades")
        .into_inner();
    let names: Vec<&str> = caps.capabilities.iter().map(|c| c.name.as_str()).collect();
    assert!(names.contains(&"player.autopilot"), "{names:?}");
    assert!(names.contains(&"player.tasks"), "{names:?}");

    let mut events = EventsClient::new(channel.clone())
        .subscribe(SubscribeRequest {
            session: MOCK.into(),
            types: vec!["player.task_*".into()],
            ..Default::default()
        })
        .await
        .expect("subscribe")
        .into_inner();
    let mut player = PlayerClient::new(channel.clone());

    // Validação no bridge (antes do jogo).
    let err = player
        .task(PlayerTaskRequest {
            session: MOCK.into(),
            action: None,
        })
        .await
        .expect_err("sem ação");
    assert_eq!(err.code(), Code::InvalidArgument);
    let err = player
        .task(task(Action::Walk(PlayerWalk::default())))
        .await
        .expect_err("walk sem pontos");
    assert_eq!(err.code(), Code::InvalidArgument);
    let err = player
        .task(task(Action::Place(PlayerPlace {
            position: Some(Vec3::new(1.0, 64.0, 1.0)),
            block: "minecraft:dirt".into(),
            face: "diagonal".into(),
        })))
        .await
        .expect_err("face desconhecida");
    assert_eq!(err.code(), Code::InvalidArgument);

    // path (servidor): caminho livre até um ponto perto do spawn.
    let target = Vec3::new(-6.5, 64.0, -3.5);
    let path = player
        .task(task(Action::Path(PlayerPath {
            target: Some(target.clone()),
            arrive_m: 0.0,
            allow_build: false,
            allow_dig: false,
        })))
        .await
        .expect("path")
        .into_inner();
    assert!(flag(&path, "reachable"), "{:?}", path.data);
    assert!(!flag(&path, "needs_build"));
    let points: Vec<Vec3> = path
        .data
        .get("points")
        .and_then(Value::as_list)
        .expect("points")
        .iter()
        .map(|v| v.as_vec3().cloned().expect("vec3"))
        .collect();
    assert!(!points.is_empty());
    let length = path
        .data
        .get("length")
        .and_then(Value::as_f64)
        .expect("length");
    assert!(length > 7.0, "{length}");

    // walk (cliente): responde na hora; andamento e fim chegam por evento.
    let walk = player
        .task(task(Action::Walk(PlayerWalk {
            points: points.clone(),
            arrive_m: 0.5,
            sprint: true,
        })))
        .await
        .expect("walk")
        .into_inner();
    assert!(flag(&walk, "accepted"));
    let progress = next_event(&mut events, "player.task_progress", 10).await;
    assert_eq!(text(&progress.data, "action"), "walk");
    assert_eq!(text(&progress.data, "step"), "ponto");
    assert_eq!(
        progress.source.as_ref().map(|s| s.id.as_str()),
        Some("mock-player")
    );
    let finished = next_event(&mut events, "player.task_finished", 15).await;
    assert_eq!(text(&finished.data, "action"), "walk");
    assert_eq!(
        finished.data.get("success").and_then(Value::as_bool),
        Some(true),
        "{:?}",
        finished.data
    );
    let at = finished
        .data
        .get("position")
        .and_then(Value::as_vec3)
        .cloned()
        .expect("position");
    assert!(at.distance_xz(&target) <= 0.6, "{at:?}");

    // scan foi aposentado no protocolo 1.8: UNIMPLEMENTED com a dica (use World.GetBlocks).
    let err = player
        .task(task(Action::Scan(PlayerScan {
            target: "iron".into(),
            max_distance_m: 0.0,
            sites: true,
        })))
        .await
        .expect_err("scan aposentado");
    assert_eq!(err.code(), Code::Unimplemented);
    assert_eq!(
        err.message(),
        "ação aposentada no protocolo 1.8: use World.GetBlocks"
    );

    // craft (servidor): sem material, a resposta é OK com success = false e o que falta.
    let craft = player
        .task(task(Action::Craft(CompanionCraft {
            item: "stick".into(),
            count: 4,
            station: String::new(),
        })))
        .await
        .expect("craft")
        .into_inner();
    assert!(!flag(&craft, "success"));
    assert_eq!(text(&craft.data, "reason"), "missing_materials");

    // mine_block sem bloco na posição: NOT_FOUND vindo do jogo.
    let err = player
        .task(task(Action::MineBlock(PlayerMineBlock {
            position: Some(Vec3::new(0.0, 64.0, 5.0)),
            collect: true,
        })))
        .await
        .expect_err("sem bloco");
    assert_eq!(err.code(), Code::NotFound);

    // stop: termina a ação em andamento (reason = "stopped") e solta as teclas.
    player
        .task(task(Action::Walk(PlayerWalk {
            points: vec![Vec3::new(-6.5, 64.0, 12.5)],
            arrive_m: 0.0,
            sprint: false,
        })))
        .await
        .expect("walk longo");
    let stop = player
        .task(task(Action::Stop(PlayerStop {})))
        .await
        .expect("stop")
        .into_inner();
    assert_eq!(text(&stop.data, "stopped"), "walk");
    let finished = next_event(&mut events, "player.task_finished", 5).await;
    assert_eq!(text(&finished.data, "reason"), "stopped");
    let stop = player
        .task(task(Action::Stop(PlayerStop {})))
        .await
        .expect("stop sem ação")
        .into_inner();
    assert_eq!(text(&stop.data, "stopped"), "");

    bridge.shutdown("fim do teste").await;
}
