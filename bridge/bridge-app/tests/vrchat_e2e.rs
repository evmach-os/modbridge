//! Ponta a ponta do VRChat: bridge completo em processo, configurado pelas flags da CLI
//! (`--vrchat-osc-send` apontando para o VRChat simulado, `--vrchat-osc-listen 127.0.0.1:0`,
//! `--vrchat-no-oscquery` para ser determinístico), clientes gRPC gerados e o simulador
//! (`mb_adapter_vrchat::sim`) fazendo o papel do jogo.

use std::time::Duration;

use clap::Parser;
use mb_adapter_vrchat::sim::{OscType, VrchatSimulator};
use mb_proto::v1::events_client::EventsClient;
use mb_proto::v1::npc_client::NpcClient;
use mb_proto::v1::player_client::PlayerClient;
use mb_proto::v1::session_client::SessionClient;
use mb_proto::v1::world_client::WorldClient;
use mb_proto::v1::{
    ChatRequest, Event, GetCapabilitiesRequest, GetPlayersRequest, JumpRequest, ListNpcsRequest,
    ListSessionsRequest, LookRequest, PlayAnimationRequest, ResultCode, Rotation,
    SetEntityParametersRequest, SetMovementRequest, Side, SubscribeRequest, TeleportRequest, Value,
    Vec3, look_request,
};
use modbridge_bridge_app::{RunningBridge, ServeArgs, start_bridge};
use tonic::Code;
use tonic::transport::{Channel, Endpoint};

const SESSION: &str = "vrchat-1";
const WAIT: Duration = Duration::from_secs(5);

#[derive(Debug, Parser)]
struct Cli {
    #[command(flatten)]
    serve: ServeArgs,
}

async fn start(sim: &mut VrchatSimulator) -> (RunningBridge, Channel) {
    let send = sim.addr().to_string();
    let cli = Cli::parse_from([
        "modbridge-bridge",
        "--control-tcp",
        "127.0.0.1:0",
        "--gamelink",
        "127.0.0.1:0",
        "--no-control-pipe",
        "--no-media",
        "--no-prompt",
        "--vrchat-osc-send",
        send.as_str(),
        "--vrchat-osc-listen",
        "127.0.0.1:0",
        "--vrchat-no-oscquery",
    ]);
    let mut opts = cli.serve.to_options().await.expect("opções da CLI");
    {
        let vrchat = opts.vrchat.as_mut().expect("VRChat ligado por padrão");
        assert_eq!(vrchat.osc_send, sim.addr());
        assert!(!vrchat.oscquery);
        // Determinismo: a sessão abre só pelo tráfego do simulador, mesmo que o VRChat de
        // verdade esteja aberto nesta máquina.
        vrchat.detect_process = false;
        vrchat.tick = Duration::from_millis(20);
        vrchat.traffic_timeout = Duration::from_secs(30);
    }
    let bridge = start_bridge(opts).await.expect("o bridge inicia");
    let listen = bridge
        .vrchat()
        .and_then(|v| v.osc_listen_addr())
        .expect("porta de recebimento do VRChat");
    assert!(bridge.vrchat().and_then(|v| v.oscquery_addr()).is_none());
    sim.set_target(listen);
    let addr = bridge.control_tcp_addr().expect("Control API em TCP");
    let channel = Endpoint::from_shared(format!("http://{addr}"))
        .expect("URI")
        .connect()
        .await
        .expect("cliente conecta");
    (bridge, channel)
}

async fn next_event(stream: &mut tonic::Streaming<Event>, ty: &str) -> Event {
    tokio::time::timeout(WAIT, async {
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
    .unwrap_or_else(|_| panic!("evento {ty} não chegou a tempo"))
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn vrchat_session_from_simulated_traffic_end_to_end() {
    let mut sim = VrchatSimulator::bind().await.expect("simulador");
    let (bridge, channel) = start(&mut sim).await;

    let mut session = SessionClient::new(channel.clone());
    let before = session
        .list_sessions(ListSessionsRequest {})
        .await
        .expect("sessões")
        .into_inner()
        .sessions;
    assert!(before.is_empty(), "sem tráfego, sem sessão: {before:?}");

    let mut events = EventsClient::new(channel.clone());
    let mut stream = events
        .subscribe(SubscribeRequest {
            session: SESSION.into(),
            types: vec!["session.opened".into(), "entity.parameters_changed".into()],
            ..Default::default()
        })
        .await
        .expect("assinatura")
        .into_inner();

    // O "jogo" troca de avatar e manda os parâmetros: a sessão abre.
    sim.send_avatar(
        "avtr_e2e",
        &[
            ("Wave", OscType::Bool(true)),
            ("VRCEmote", OscType::Int(0)),
            ("VelocityX", OscType::Float(2.0)),
            ("Grounded", OscType::Bool(true)),
        ],
    )
    .await
    .expect("envio do simulador");
    let opened = next_event(&mut stream, "session.opened").await;
    assert_eq!(
        opened.data.get("game").and_then(Value::as_str),
        Some("vrchat")
    );
    tokio::time::timeout(WAIT, async {
        loop {
            let ev = next_event(&mut stream, "entity.parameters_changed").await;
            let wave = ev
                .data
                .get("changed")
                .and_then(Value::as_map)
                .and_then(|m| m.get("Wave"))
                .and_then(Value::as_bool);
            if wave == Some(true) {
                assert_eq!(
                    ev.source.as_ref().map(|s| s.id.as_str()),
                    Some("vrchat-local")
                );
                return;
            }
        }
    })
    .await
    .expect("entity.parameters_changed com Wave");

    // Sessão e capacidades.
    let sessions = session
        .list_sessions(ListSessionsRequest {})
        .await
        .expect("sessões")
        .into_inner()
        .sessions;
    let info = sessions
        .iter()
        .find(|s| s.id == SESSION)
        .expect("vrchat-1 listada");
    assert_eq!(info.game, "vrchat");
    assert_eq!(info.sides, vec![Side::Both as i32]);
    let caps = session
        .get_capabilities(GetCapabilitiesRequest {
            session: SESSION.into(),
        })
        .await
        .expect("capacidades")
        .into_inner()
        .capabilities;
    let names: Vec<&str> = caps.iter().map(|c| c.name.as_str()).collect();
    for expected in [
        "player.query",
        "player.movement",
        "player.look",
        "player.jump",
        "player.chat",
        "player.use_item",
        "entity.parameters",
        "npc.animation",
    ] {
        assert!(names.contains(&expected), "falta {expected}: {names:?}");
    }
    assert!(!names.contains(&"world.query") && !names.contains(&"npc.query"));
    let look = caps
        .iter()
        .find(|c| c.name == "player.look")
        .expect("player.look");
    assert_eq!(
        look.params.get("convention").and_then(Value::as_str),
        Some("relative-only")
    );

    // GetPlayers: o jogador local com parâmetros, velocidade e os de leitura em extra.
    let mut player = PlayerClient::new(channel.clone());
    let players = player
        .get_players(GetPlayersRequest {
            session: SESSION.into(),
        })
        .await
        .expect("jogadores")
        .into_inner()
        .players;
    assert_eq!(players.len(), 1);
    let me = &players[0];
    assert_eq!(
        me.r#ref.as_ref().map(|r| r.id.as_str()),
        Some("vrchat-local")
    );
    assert_eq!(me.r#ref.as_ref().map(|r| r.session.as_str()), Some(SESSION));
    assert_eq!(
        me.parameters.get("Wave").and_then(Value::as_bool),
        Some(true)
    );
    assert_eq!(me.extra.get("VelocityX").and_then(Value::as_f64), Some(2.0));
    assert_eq!(
        me.extra.get("avatar_id").and_then(Value::as_str),
        Some("avtr_e2e")
    );
    assert_eq!(me.velocity.as_ref().map(|v| v.x), Some(2.0));

    // Movimento → /input/Vertical 1 e, depois da duração, 0.
    let reply = player
        .set_movement(SetMovementRequest {
            session: SESSION.into(),
            forward: 1.0,
            duration_ms: 100,
            ..Default::default()
        })
        .await
        .expect("movimento")
        .into_inner();
    assert_eq!(reply.code, ResultCode::Ok as i32);
    assert!(
        sim.expect_value("/input/Vertical", &OscType::Float(1.0), WAIT)
            .await
            .is_some()
    );
    assert!(
        sim.expect_value("/input/Vertical", &OscType::Float(0.0), WAIT)
            .await
            .is_some()
    );

    // Pulo → /input/Jump 1 → 0.
    player
        .jump(JumpRequest {
            session: SESSION.into(),
            ..Default::default()
        })
        .await
        .expect("pulo");
    assert!(
        sim.expect_value("/input/Jump", &OscType::Int(1), WAIT)
            .await
            .is_some()
    );
    assert!(
        sim.expect_value("/input/Jump", &OscType::Int(0), WAIT)
            .await
            .is_some()
    );

    // Chat → chatbox.
    player
        .chat(ChatRequest {
            session: SESSION.into(),
            message: "oi VRChat".into(),
            ..Default::default()
        })
        .await
        .expect("chat");
    let m = sim
        .expect("/chatbox/input", WAIT)
        .await
        .expect("/chatbox/input");
    assert_eq!(
        m.args,
        vec![
            OscType::String("oi VRChat".into()),
            OscType::Bool(true),
            OscType::Bool(false)
        ]
    );

    // Parâmetros do avatar (protocolo 1.2).
    let mut world = WorldClient::new(channel.clone());
    let reply = world
        .set_entity_parameters(SetEntityParametersRequest {
            session: SESSION.into(),
            entity_id: String::new(),
            parameters: [("Emote".to_string(), Value::int(5))].into_iter().collect(),
        })
        .await
        .expect("set_entity_parameters")
        .into_inner();
    assert_eq!(
        reply
            .entity
            .as_ref()
            .and_then(|e| e.parameters.get("Emote"))
            .and_then(Value::as_i64),
        Some(5)
    );
    let m = sim
        .expect("/avatar/parameters/Emote", WAIT)
        .await
        .expect("/avatar/parameters/Emote");
    assert_eq!(m.args, vec![OscType::Int(5)]);
    let err = world
        .set_entity_parameters(SetEntityParametersRequest {
            session: SESSION.into(),
            entity_id: String::new(),
            parameters: [("VelocityX".to_string(), Value::double(1.0))]
                .into_iter()
                .collect(),
        })
        .await
        .expect_err("parâmetro só de leitura");
    assert_eq!(err.code(), Code::InvalidArgument);

    // Emote do próprio jogador por PlayAnimation.
    let mut npc = NpcClient::new(channel.clone());
    npc.play_animation(PlayAnimationRequest {
        session: SESSION.into(),
        npc_id: "vrchat-local".into(),
        animation: "emote:2".into(),
        ..Default::default()
    })
    .await
    .expect("emote");
    assert!(
        sim.expect_value("/avatar/parameters/VRCEmote", &OscType::Int(2), WAIT)
            .await
            .is_some()
    );

    // Olhar absoluto → INVALID_ARGUMENT; sem capacidade → UNIMPLEMENTED.
    let err = player
        .look(LookRequest {
            session: SESSION.into(),
            target: Some(look_request::Target::Rotation(Rotation::new(90.0, 0.0))),
            ..Default::default()
        })
        .await
        .expect_err("rotação absoluta");
    assert_eq!(err.code(), Code::InvalidArgument);
    let err = player
        .look(LookRequest {
            session: SESSION.into(),
            target: Some(look_request::Target::Position(Vec3::new(0.0, 0.0, 0.0))),
            ..Default::default()
        })
        .await
        .expect_err("olhar para posição");
    assert_eq!(err.code(), Code::InvalidArgument);
    let err = player
        .teleport(TeleportRequest {
            session: SESSION.into(),
            position: Some(Vec3::new(0.0, 0.0, 0.0)),
            ..Default::default()
        })
        .await
        .expect_err("teleporte");
    assert_eq!(err.code(), Code::Unimplemented);
    let err = npc
        .list_npcs(ListNpcsRequest {
            session: SESSION.into(),
            ..Default::default()
        })
        .await
        .expect_err("NPCs");
    assert_eq!(err.code(), Code::Unimplemented);

    // `extra` da sessão: avatar atual e tráfego OSC.
    let sessions = session
        .list_sessions(ListSessionsRequest {})
        .await
        .expect("sessões")
        .into_inner()
        .sessions;
    let info = sessions.iter().find(|s| s.id == SESSION).expect("vrchat-1");
    assert_eq!(
        info.extra.get("avatar_id").and_then(Value::as_str),
        Some("avtr_e2e")
    );
    assert_eq!(
        info.extra.get("osc_active").and_then(Value::as_bool),
        Some(true)
    );
    assert_eq!(
        info.extra.get("oscquery").and_then(Value::as_bool),
        Some(false)
    );

    bridge.shutdown("fim do teste").await;
}

/// `--no-vrchat` desliga o adaptador (nenhuma porta UDP aberta).
#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn no_vrchat_flag_disables_the_adapter() {
    let cli = Cli::parse_from([
        "modbridge-bridge",
        "--control-tcp",
        "127.0.0.1:0",
        "--gamelink",
        "127.0.0.1:0",
        "--no-control-pipe",
        "--no-media",
        "--no-prompt",
        "--no-vrchat",
    ]);
    let opts = cli.serve.to_options().await.expect("opções");
    assert!(opts.vrchat.is_none());
    let bridge = start_bridge(opts).await.expect("o bridge inicia");
    assert!(bridge.vrchat().is_none());
    bridge.shutdown("fim do teste").await;
}
