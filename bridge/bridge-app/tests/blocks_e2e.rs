//! Protocolo 1.8 de ponta a ponta: `World.GetBlocks` e as primitivas do companheiro
//! (`break_block`, `walk`) pelo gRPC, com o bridge completo em processo (sessão `mock-1`), e as
//! ações aposentadas respondendo `UNIMPLEMENTED`.

use std::time::Duration;

use mb_proto::v1::companion_client::CompanionClient;
use mb_proto::v1::control_companion_request::Action;
use mb_proto::v1::events_client::EventsClient;
use mb_proto::v1::world_client::WorldClient;
use mb_proto::v1::{
    CompanionBreakBlock, CompanionExplore, CompanionMine, CompanionObtain, CompanionStaircase,
    CompanionWalk, ControlCompanionRequest, EntityState, Event, GetBlocksRequest,
    SpawnCompanionRequest, SubscribeRequest, Value, Vec3,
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

async fn next_finished(stream: &mut tonic::Streaming<Event>, action: &str) -> Event {
    tokio::time::timeout(Duration::from_secs(10), async {
        loop {
            let ev = stream
                .message()
                .await
                .expect("stream sem erro")
                .expect("stream aberto");
            if ev.r#type == "companion.action_finished"
                && ev.data.get("action").and_then(Value::as_str) == Some(action)
            {
                return ev;
            }
        }
    })
    .await
    .unwrap_or_else(|_| panic!("{action} não terminou em 10 s"))
}

fn id_of(e: &EntityState) -> String {
    e.r#ref.as_ref().map(|r| r.id.clone()).unwrap_or_default()
}

fn region(min: Vec3, max: Vec3, include_info: bool) -> GetBlocksRequest {
    GetBlocksRequest {
        session: MOCK.into(),
        world: String::new(),
        min: Some(min),
        max: Some(max),
        include_info,
    }
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn get_blocks_break_block_walk_and_retired_actions() {
    let (bridge, channel) = start().await;
    let mut world = WorldClient::new(channel.clone());
    let mut companion = CompanionClient::new(channel.clone());
    let mut events = EventsClient::new(channel);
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

    // GetBlocks: a ponta da parede de pedra (x = 10), cantos trocados, com a tabela de info.
    let blocks = world
        .get_blocks(region(
            Vec3::new(10.0, 65.0, -3.0),
            Vec3::new(9.0, 63.0, -3.0),
            true,
        ))
        .await
        .expect("get_blocks")
        .into_inner();
    assert_eq!(blocks.world, "mock:overworld");
    assert_eq!(blocks.origin, Some(Vec3::new(9.0, 63.0, -3.0)));
    assert_eq!((blocks.size_x, blocks.size_y, blocks.size_z), (2, 3, 1));
    assert_eq!(blocks.palette[0], "mock:air");
    let ids: Vec<&str> = blocks
        .cells
        .iter()
        .map(|&c| blocks.palette[c as usize].as_str())
        .collect();
    assert_eq!(
        ids,
        vec![
            "mock:dirt",
            "mock:dirt",
            "mock:air",
            "mock:coal_ore",
            "mock:air",
            "mock:iron_ore"
        ]
    );
    assert_eq!(blocks.info.len(), blocks.palette.len());
    let iron = blocks
        .palette
        .iter()
        .position(|p| p == "mock:iron_ore")
        .expect("ferro");
    assert_eq!(blocks.info[iron].tool, "pickaxe");
    assert_eq!(blocks.info[iron].drop, "mock:raw_iron");

    // Volume acima de 32768 células e região sem cantos: INVALID_ARGUMENT.
    for req in [
        region(Vec3::new(0.0, 0.0, 0.0), Vec3::new(32.0, 31.0, 31.0), false),
        GetBlocksRequest {
            session: MOCK.into(),
            ..Default::default()
        },
    ] {
        let err = world.get_blocks(req).await.expect_err("região inválida");
        assert_eq!(err.code(), Code::InvalidArgument, "{}", err.message());
    }

    // Companheiro no spawn do dono; quebra a terra sob os pés (não pede ferramenta) e cai 1.
    let spawned = companion
        .spawn_companion(SpawnCompanionRequest {
            session: MOCK.into(),
            ..Default::default()
        })
        .await
        .expect("spawn")
        .into_inner();
    let cid = id_of(&spawned);
    let pos = spawned.position.expect("posição");
    let control = |action: Action| ControlCompanionRequest {
        session: MOCK.into(),
        companion_id: cid.clone(),
        action: Some(action),
    };
    let under = Vec3::new(pos.x.floor() + 0.5, 63.5, pos.z.floor() + 0.5);
    let reply = companion
        .control_companion(control(Action::BreakBlock(CompanionBreakBlock {
            position: Some(under),
            collect: true,
            ..Default::default()
        })))
        .await
        .expect("break_block")
        .into_inner();
    assert_eq!(
        reply.data.get("action").and_then(Value::as_str),
        Some("break_block")
    );
    assert_eq!(
        reply.data.get("block").and_then(Value::as_str),
        Some("mock:dirt")
    );
    let done = next_finished(&mut stream, "break_block").await;
    assert_eq!(
        done.data.get("success").and_then(Value::as_bool),
        Some(true),
        "{:?}",
        done.data
    );
    assert_eq!(
        done.data.get("drop").and_then(Value::as_str),
        Some("mock:dirt x1")
    );
    assert_eq!(
        done.data.get("collected").and_then(Value::as_bool),
        Some(true)
    );
    let after = world
        .get_blocks(region(under, under, false))
        .await
        .expect("get_blocks")
        .into_inner();
    assert_eq!(
        after.palette[after.cells[0] as usize], "mock:air",
        "o chão cavado virou ar"
    );
    // Ar não se quebra: NOT_FOUND.
    let err = companion
        .control_companion(control(Action::BreakBlock(CompanionBreakBlock {
            position: Some(under),
            collect: true,
            ..Default::default()
        })))
        .await
        .expect_err("ar");
    assert_eq!(err.code(), Code::NotFound);

    // walk: sai do buraco (sobe 1) e anda 2 pontos, com progresso por ponto.
    let goal = Vec3::new(pos.x.floor() + 0.5, 64.0, pos.z.floor() + 3.5);
    let reply = companion
        .control_companion(control(Action::Walk(CompanionWalk {
            points: vec![
                Vec3::new(pos.x.floor() + 0.5, 64.0, pos.z.floor() + 1.5),
                goal,
            ],
            arrive_m: 0.0,
            speed: 0.0,
        })))
        .await
        .expect("walk")
        .into_inner();
    assert_eq!(
        reply.data.get("action").and_then(Value::as_str),
        Some("walk")
    );
    let done = next_finished(&mut stream, "walk").await;
    assert_eq!(
        done.data.get("success").and_then(Value::as_bool),
        Some(true),
        "{:?}",
        done.data
    );
    assert_eq!(done.data.get("reached").and_then(Value::as_i64), Some(2));
    let at = done
        .data
        .get("position")
        .and_then(Value::as_vec3)
        .cloned()
        .expect("position");
    assert!(at.distance_xz(&goal) <= 0.6 && at.y == 64.0, "{at:?}");
    let err = companion
        .control_companion(control(Action::Walk(CompanionWalk::default())))
        .await
        .expect_err("sem pontos");
    assert_eq!(err.code(), Code::InvalidArgument);

    // Ações aposentadas: UNIMPLEMENTED com a dica.
    for (action, hint) in [
        (Action::Mine(CompanionMine::default()), "use break_block"),
        (
            Action::Explore(CompanionExplore::default()),
            "decisão do host: get_blocks + break_block + place + walk",
        ),
        (
            Action::Obtain(CompanionObtain::default()),
            "decisão do host: get_blocks + break_block + place + walk",
        ),
        (
            Action::Staircase(CompanionStaircase::default()),
            "decisão do host: get_blocks + break_block + place + walk",
        ),
    ] {
        let err = companion
            .control_companion(control(action))
            .await
            .expect_err("aposentada");
        assert_eq!(err.code(), Code::Unimplemented, "{}", err.message());
        assert_eq!(
            err.message(),
            format!("ação aposentada no protocolo 1.8: {hint}")
        );
    }

    bridge.shutdown("fim do teste").await;
}
