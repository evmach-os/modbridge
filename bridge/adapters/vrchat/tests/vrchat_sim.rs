//! Testes de integração do adaptador do VRChat contra o VRChat simulado (`sim`): o core real,
//! o adaptador real (sockets UDP em 127.0.0.1, sem OSCQuery/mDNS e sem detecção de processo,
//! para serem determinísticos) e o simulador fazendo o papel do jogo.

use std::net::{Ipv4Addr, SocketAddr};
use std::sync::Arc;
use std::time::Duration;

use mb_adapter_vrchat::sim::{OscType, VrchatSimulator};
use mb_adapter_vrchat::{GAME_ID, VrchatConfig, VrchatGame, factory, oscquery, start};
use mb_core::{AdapterRegistry, Core, CoreConfig, ErrorKind, EventFilter};
use mb_proto::v1::command::Op;
use mb_proto::v1::command_result::Payload;
use mb_proto::v1::{
    ChatRequest, EntityState, GetPlayersRequest, JumpRequest, LookRequest, PlayAnimationRequest,
    Rotation, SetEntityParametersRequest, SetMovementRequest, TeleportRequest, UseItemRequest,
    Value, look_request,
};
use tokio::io::{AsyncReadExt, AsyncWriteExt};
use tokio::net::TcpStream;

const WAIT: Duration = Duration::from_secs(3);
/// Prazo sem tráfego para fechar a sessão no teste de fechamento.
const SHORT_TIMEOUT: Duration = Duration::from_millis(800);
/// Prazo longo: a sessão não fecha no meio dos outros testes.
const LONG_TIMEOUT: Duration = Duration::from_secs(30);

fn test_config(sim: &VrchatSimulator, traffic_timeout: Duration) -> VrchatConfig {
    VrchatConfig {
        osc_send: sim.addr(),
        osc_listen: SocketAddr::from((Ipv4Addr::LOCALHOST, 0)),
        oscquery: false,
        detect_process: false,
        traffic_timeout,
        tick: Duration::from_millis(20),
        button_press: Duration::from_millis(60),
        emote_reset: Duration::from_millis(100),
        service_name: "ModBridge-teste".to_string(),
        ..VrchatConfig::default()
    }
}

async fn setup(traffic_timeout: Duration) -> (Arc<Core>, VrchatGame, VrchatSimulator) {
    let core = Core::new(
        CoreConfig::default(),
        AdapterRegistry::new().with(GAME_ID, factory),
    );
    let mut sim = VrchatSimulator::bind().await.expect("simulador");
    let game = start(core.clone(), test_config(&sim, traffic_timeout))
        .await
        .expect("o adaptador inicia");
    let listen = game.osc_listen_addr().expect("porta de recebimento aberta");
    assert!(
        game.oscquery_addr().is_none(),
        "OSCQuery desligado no teste"
    );
    sim.set_target(listen);
    (core, game, sim)
}

/// Espera a sessão abrir (o primeiro pacote do simulador abre).
async fn wait_session(game: &VrchatGame) -> String {
    tokio::time::timeout(WAIT, async {
        loop {
            if let Some(id) = game.session_id() {
                return id;
            }
            tokio::time::sleep(Duration::from_millis(10)).await;
        }
    })
    .await
    .expect("a sessão do VRChat abriu a tempo")
}

async fn eventually<F: Fn() -> bool>(what: &str, f: F) {
    tokio::time::timeout(WAIT, async {
        loop {
            if f() {
                return;
            }
            tokio::time::sleep(Duration::from_millis(10)).await;
        }
    })
    .await
    .unwrap_or_else(|_| panic!("não aconteceu a tempo: {what}"));
}

async fn players(core: &Core, session: &str) -> Vec<EntityState> {
    let r = core
        .execute(session, Op::GetPlayers(GetPlayersRequest::default()))
        .await
        .expect("get_players");
    match r.payload {
        Some(Payload::Players(p)) => p.players,
        other => panic!("esperava players, veio {other:?}"),
    }
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn session_opens_on_traffic_and_closes_after_timeout() {
    let (core, game, sim) = setup(SHORT_TIMEOUT).await;
    let mut closed = core.events().subscribe(EventFilter {
        types: vec!["session.closed".into()],
        ..Default::default()
    });
    tokio::time::sleep(Duration::from_millis(100)).await;
    assert_eq!(
        core.session_count(),
        0,
        "sem tráfego e sem processo, sem sessão"
    );

    sim.send_avatar_change("avtr_sim").await.expect("envio");
    let session = wait_session(&game).await;
    assert_eq!(session, "vrchat-1");
    let info = core.session_info(&session).expect("sessão");
    assert_eq!(info.game, "vrchat");
    let names: Vec<&str> = info.capabilities.iter().map(|c| c.name.as_str()).collect();
    assert!(names.contains(&"entity.parameters"), "{names:?}");
    assert!(names.contains(&"player.look"));
    assert!(!names.contains(&"world.query"));
    let look = info
        .capabilities
        .iter()
        .find(|c| c.name == "player.look")
        .expect("player.look");
    assert_eq!(
        look.params.get("convention").and_then(Value::as_str),
        Some("relative-only")
    );

    // `extra` da sessão acompanha o estado (avatar, tráfego, OSCQuery).
    eventually("extra com avatar_id", || {
        core.session_info(&session)
            .map(|i| {
                i.extra.get("avatar_id").and_then(Value::as_str) == Some("avtr_sim")
                    && i.extra.get("osc_active").and_then(Value::as_bool) == Some(true)
                    && i.extra.get("oscquery").and_then(Value::as_bool) == Some(false)
            })
            .unwrap_or(false)
    })
    .await;

    // Sem processo e sem tráfego por `traffic_timeout`, a sessão fecha.
    let ev = tokio::time::timeout(WAIT, closed.recv())
        .await
        .expect("session.closed a tempo")
        .expect("evento");
    assert_eq!(ev.session, "vrchat-1");
    assert_eq!(core.session_count(), 0);
    eventually("o adaptador esquece a sessão", || {
        game.session_id().is_none()
    })
    .await;

    // Tráfego de novo: nova sessão.
    sim.send_parameter("Wave", OscType::Bool(true))
        .await
        .expect("envio");
    let again = wait_session(&game).await;
    assert_eq!(again, "vrchat-2");
    game.stop().await;
    assert_eq!(core.session_count(), 0, "parar o adaptador fecha a sessão");
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn incoming_parameters_show_in_get_players_and_events() {
    let (core, game, sim) = setup(LONG_TIMEOUT).await;
    let mut events = core.events().subscribe(EventFilter {
        types: vec!["entity.parameters_changed".into()],
        ..Default::default()
    });
    sim.send_avatar(
        "avtr_1",
        &[
            ("Wave", OscType::Bool(true)),
            ("VRCEmote", OscType::Int(0)),
            ("Color", OscType::Float(0.5)),
            ("VelocityX", OscType::Float(1.5)),
            ("Grounded", OscType::Bool(true)),
        ],
    )
    .await
    .expect("envio");
    let session = wait_session(&game).await;

    // Os eventos são agrupados por tick: junta até ver Wave e o id do avatar.
    let mut saw_avatar = false;
    let mut saw_wave = false;
    tokio::time::timeout(WAIT, async {
        while !(saw_avatar && saw_wave) {
            let ev = events.recv().await.expect("evento");
            assert_eq!(ev.session, session);
            assert_eq!(
                ev.source.as_ref().map(|s| s.id.as_str()),
                Some("vrchat-local")
            );
            if ev.data.get("avatar_id").and_then(Value::as_str) == Some("avtr_1") {
                saw_avatar = true;
            }
            if let Some(changed) = ev.data.get("changed").and_then(Value::as_map) {
                if changed.get("Wave") == Some(&Value::bool(true)) {
                    saw_wave = true;
                }
            }
        }
    })
    .await
    .expect("entity.parameters_changed com avatar e Wave");

    let list = players(&core, &session).await;
    assert_eq!(list.len(), 1);
    let p = &list[0];
    assert_eq!(
        p.r#ref.as_ref().map(|r| r.id.as_str()),
        Some("vrchat-local")
    );
    assert_eq!(p.parameters.get("Wave"), Some(&Value::bool(true)));
    assert_eq!(p.parameters.get("VRCEmote"), Some(&Value::int(0)));
    assert_eq!(p.parameters.get("Color"), Some(&Value::double(0.5)));
    assert!(
        !p.parameters.contains_key("VelocityX"),
        "só leitura fica em extra"
    );
    assert_eq!(p.extra.get("VelocityX"), Some(&Value::double(1.5)));
    assert_eq!(p.velocity.as_ref().map(|v| v.x), Some(1.5));
    assert_eq!(p.pose, "standing");
    assert!(p.position.is_none());

    // A capacidade entity.parameters passa a listar os graváveis conhecidos.
    eventually("writable em entity.parameters", || {
        core.capabilities(&session)
            .ok()
            .and_then(|caps| caps.into_iter().find(|c| c.name == "entity.parameters"))
            .and_then(|c| c.params.get("writable").cloned())
            .and_then(|v| {
                v.as_list().map(|l| {
                    let names: Vec<&str> = l.iter().filter_map(Value::as_str).collect();
                    names.contains(&"Wave")
                        && names.contains(&"Color")
                        && !names.contains(&"VelocityX")
                })
            })
            .unwrap_or(false)
    })
    .await;

    // O estado do core (snapshots) também tem o jogador com os parâmetros.
    eventually("entidade no estado do core", || {
        core.entity(&session, "vrchat-local")
            .ok()
            .flatten()
            .is_some_and(|e| e.parameters.get("Wave") == Some(&Value::bool(true)))
    })
    .await;
    game.stop().await;
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn commands_produce_the_right_osc_messages() {
    let (core, game, mut sim) = setup(LONG_TIMEOUT).await;
    sim.send_parameter("Wave", OscType::Bool(false))
        .await
        .expect("envio");
    let session = wait_session(&game).await;
    let s = session.as_str();

    // Movimento com duração: eixo em 1 e depois solto (0). Os "soltar" saem em ordem de
    // endereço (Horizontal, Run, Vertical).
    core.execute(
        s,
        Op::SetMovement(SetMovementRequest {
            forward: 1.0,
            sprint: true,
            duration_ms: 150,
            ..Default::default()
        }),
    )
    .await
    .expect("set_movement");
    assert!(
        sim.expect_value("/input/Vertical", &OscType::Float(1.0), WAIT)
            .await
            .is_some()
    );
    assert!(
        sim.expect_value("/input/Run", &OscType::Int(1), WAIT)
            .await
            .is_some()
    );
    assert!(
        sim.expect_value("/input/Run", &OscType::Int(0), WAIT)
            .await
            .is_some()
    );
    assert!(
        sim.expect_value("/input/Vertical", &OscType::Float(0.0), WAIT)
            .await
            .is_some()
    );

    // Pulo: botão 1 → 0.
    core.execute(s, Op::Jump(JumpRequest::default()))
        .await
        .expect("jump");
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

    // Chat → chatbox (texto, enviar já, sem som).
    core.execute(
        s,
        Op::Chat(ChatRequest {
            message: "olá do ModBridge".into(),
            ..Default::default()
        }),
    )
    .await
    .expect("chat");
    let m = sim
        .expect("/chatbox/input", WAIT)
        .await
        .expect("/chatbox/input");
    assert_eq!(
        m.args,
        vec![
            OscType::String("olá do ModBridge".into()),
            OscType::Bool(true),
            OscType::Bool(false)
        ]
    );

    // Usar com a mão esquerda.
    core.execute(
        s,
        Op::UseItem(UseItemRequest {
            hand: "off".into(),
            ..Default::default()
        }),
    )
    .await
    .expect("use_item");
    assert!(
        sim.expect_value("/input/UseLeft", &OscType::Int(1), WAIT)
            .await
            .is_some()
    );
    assert!(
        sim.expect_value("/input/UseLeft", &OscType::Int(0), WAIT)
            .await
            .is_some()
    );

    // Olhar relativo: eixo por um tempo calibrado (9° a 90 °/s = 100 ms).
    core.execute(
        s,
        Op::Look(LookRequest {
            target: Some(look_request::Target::Delta(Rotation::new(9.0, 0.0))),
            ..Default::default()
        }),
    )
    .await
    .expect("look");
    assert!(
        sim.expect_value("/input/LookHorizontal", &OscType::Float(1.0), WAIT)
            .await
            .is_some()
    );
    assert!(
        sim.expect_value("/input/LookHorizontal", &OscType::Float(0.0), WAIT)
            .await
            .is_some()
    );

    // Parâmetros: Wave tem tipo conhecido (bool, recebido do "jogo"); Emote vem do valor (int).
    let r = core
        .execute(
            s,
            Op::SetEntityParameters(SetEntityParametersRequest {
                session: session.clone(),
                entity_id: String::new(),
                parameters: [
                    ("Wave".to_string(), Value::bool(true)),
                    ("Emote".to_string(), Value::int(3)),
                ]
                .into_iter()
                .collect(),
            }),
        )
        .await
        .expect("set_entity_parameters");
    let entity = match r.payload {
        Some(Payload::Reply(reply)) => reply.entity.expect("jogador na resposta"),
        other => panic!("esperava reply, veio {other:?}"),
    };
    assert_eq!(entity.parameters.get("Emote"), Some(&Value::int(3)));
    let m = sim
        .expect("/avatar/parameters/Emote", WAIT)
        .await
        .expect("Emote");
    assert_eq!(m.args, vec![OscType::Int(3)]);
    let m = sim
        .expect("/avatar/parameters/Wave", WAIT)
        .await
        .expect("Wave");
    assert_eq!(m.args, vec![OscType::Bool(true)]);

    // Emote do próprio jogador: VRCEmote = n e volta a 0.
    core.execute(
        s,
        Op::PlayAnimation(PlayAnimationRequest {
            animation: "emote:4".into(),
            ..Default::default()
        }),
    )
    .await
    .expect("play_animation");
    assert!(
        sim.expect_value("/avatar/parameters/VRCEmote", &OscType::Int(4), WAIT)
            .await
            .is_some()
    );
    assert!(
        sim.expect_value("/avatar/parameters/VRCEmote", &OscType::Int(0), WAIT)
            .await
            .is_some()
    );
    game.stop().await;
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn absolute_look_and_unsupported_ops_are_rejected() {
    let (core, game, mut sim) = setup(LONG_TIMEOUT).await;
    sim.send_parameter("Wave", OscType::Bool(false))
        .await
        .expect("envio");
    let session = wait_session(&game).await;

    let err = core
        .execute(
            &session,
            Op::Look(LookRequest {
                target: Some(look_request::Target::Rotation(Rotation::new(90.0, 0.0))),
                ..Default::default()
            }),
        )
        .await
        .expect_err("rotação absoluta");
    assert_eq!(err.kind(), ErrorKind::InvalidArgument);
    assert!(err.to_string().contains("relativo"), "{err}");

    // Capacidade não declarada: o core recusa antes do adaptador (UNIMPLEMENTED).
    let err = core
        .execute(&session, Op::Teleport(TeleportRequest::default()))
        .await
        .expect_err("teleporte");
    assert_eq!(err.kind(), ErrorKind::Unimplemented);

    // Outro jogador: NOT_FOUND.
    let err = core
        .execute(
            &session,
            Op::Jump(JumpRequest {
                player_id: "alguem".into(),
                ..Default::default()
            }),
        )
        .await
        .expect_err("outro jogador");
    assert_eq!(err.kind(), ErrorKind::NotFound);

    // Nada foi mandado ao "jogo" por esses comandos.
    tokio::time::sleep(Duration::from_millis(100)).await;
    let sent: Vec<String> = sim.drain().into_iter().map(|m| m.addr).collect();
    assert!(
        !sent.iter().any(|a| a.starts_with("/input/")),
        "nenhuma entrada enviada: {sent:?}"
    );
    game.stop().await;
}

/// Cliente HTTP mínimo sobre `TcpStream` (o servidor fecha a conexão depois da resposta).
async fn raw_get(addr: SocketAddr, path: &str) -> (u16, String) {
    let mut stream = TcpStream::connect(addr).await.expect("conecta");
    let request = format!("GET {path} HTTP/1.1\r\nHost: {addr}\r\nConnection: close\r\n\r\n");
    stream.write_all(request.as_bytes()).await.expect("envia");
    let mut raw = Vec::new();
    tokio::time::timeout(WAIT, stream.read_to_end(&mut raw))
        .await
        .expect("resposta a tempo")
        .expect("lê");
    let text = String::from_utf8(raw).expect("utf-8");
    let (head, body) = text.split_once("\r\n\r\n").expect("cabeçalho HTTP");
    let status: u16 = head
        .split_whitespace()
        .nth(1)
        .and_then(|s| s.parse().ok())
        .expect("status");
    assert!(
        head.to_ascii_lowercase()
            .contains("content-type: application/json")
            || status != 200,
        "{head}"
    );
    (status, body.to_string())
}

#[tokio::test]
async fn oscquery_http_endpoint_returns_valid_json_and_host_info() {
    let osc = SocketAddr::from((Ipv4Addr::LOCALHOST, 9123));
    let server = oscquery::OscQueryHttp::start(
        SocketAddr::from((Ipv4Addr::LOCALHOST, 0)),
        "ModBridge-teste",
        osc,
    )
    .await
    .expect("servidor OSCQuery");
    let addr = server.local_addr();

    let (status, body) = raw_get(addr, "/?HOST_INFO").await;
    assert_eq!(status, 200);
    let info: serde_json::Value = serde_json::from_str(&body).expect("HOST_INFO é JSON");
    assert_eq!(info["NAME"], "ModBridge-teste");
    assert_eq!(info["OSC_IP"], "127.0.0.1");
    assert_eq!(info["OSC_PORT"], 9123);
    assert_eq!(info["OSC_TRANSPORT"], "UDP");
    assert!(info["EXTENSIONS"].is_object());

    let (status, body) = raw_get(addr, "/").await;
    assert_eq!(status, 200);
    let tree: serde_json::Value = serde_json::from_str(&body).expect("árvore é JSON");
    assert_eq!(tree["FULL_PATH"], "/");
    assert_eq!(tree["CONTENTS"]["avatar"]["FULL_PATH"], "/avatar");
    assert_eq!(
        tree["CONTENTS"]["avatar"]["CONTENTS"]["change"]["FULL_PATH"],
        "/avatar/change"
    );

    let (status, body) = raw_get(addr, "/avatar").await;
    assert_eq!(status, 200);
    let node: serde_json::Value = serde_json::from_str(&body).expect("nó é JSON");
    assert_eq!(node["FULL_PATH"], "/avatar");

    let (status, _) = raw_get(addr, "/input").await;
    assert_eq!(status, 404);
    server.stop().await;
}

/// Adaptador completo com OSCQuery (mDNS de verdade na rede local): o `HOST_INFO` aponta para
/// a porta UDP própria em que o adaptador recebe. Ignorado por padrão (depende de multicast).
#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
#[ignore = "usa mDNS na rede local; rode com --ignored"]
async fn full_adapter_with_oscquery_advertises_host_info() {
    let core = Core::new(
        CoreConfig::default(),
        AdapterRegistry::new().with(GAME_ID, factory),
    );
    let mut sim = VrchatSimulator::bind().await.expect("simulador");
    let config = VrchatConfig {
        oscquery: true,
        ..test_config(&sim, LONG_TIMEOUT)
    };
    let game = start(core.clone(), config).await.expect("adaptador");
    let http = game.oscquery_addr().expect("OSCQuery ativo");
    let listen = game.osc_listen_addr().expect("porta OSC");
    let (status, body) = raw_get(
        SocketAddr::from((Ipv4Addr::LOCALHOST, http.port())),
        "/?HOST_INFO",
    )
    .await;
    assert_eq!(status, 200);
    let info: serde_json::Value = serde_json::from_str(&body).expect("JSON");
    assert_eq!(info["OSC_PORT"], listen.port());
    // O OSC mandado para a porta anunciada abre a sessão.
    sim.set_target(SocketAddr::from((Ipv4Addr::LOCALHOST, listen.port())));
    sim.send_avatar_change("avtr_q").await.expect("envio");
    let session = wait_session(&game).await;
    assert!(session.starts_with("vrchat-"));
    game.stop().await;
}
