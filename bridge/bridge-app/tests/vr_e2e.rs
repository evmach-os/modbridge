//! Protocolo 1.13 de ponta a ponta (CONTRACTS §27): estado, quadros, vibração e gestos do jogador de VR simulado, pelo
//! gRPC, com o bridge completo em processo (sessão `mock-1`).

use std::time::{Duration, Instant};

use mb_proto::v1::events_client::EventsClient;
use mb_proto::v1::player_client::PlayerClient;
use mb_proto::v1::vr_client::VrClient;
use mb_proto::v1::{
    ChatRequest, SubscribeRequest, Value, VrFrame, VrFrameRequest, VrHand, VrHapticsRequest,
    VrPosture, VrStatusRequest, VrWatchRequest,
};
use modbridge_bridge_app::{BridgeOptions, RunningBridge, start_bridge};
use tonic::Code;
use tonic::transport::{Channel, Endpoint};

async fn start() -> (RunningBridge, Channel) {
    let bridge = start_bridge(BridgeOptions::for_tests())
        .await
        .expect("o bridge inicia");
    let addr = bridge.control_tcp_addr().expect("Control API em TCP");
    let channel = Endpoint::from_shared(format!("http://{addr}"))
        .expect("URI")
        .connect()
        .await
        .expect("conecta");
    (bridge, channel)
}

async fn say(player: &mut PlayerClient<Channel>, text: &str) {
    player
        .chat(ChatRequest {
            message: text.into(),
            ..Default::default()
        })
        .await
        .expect("chat");
}

/// Próximo quadro que satisfaz `pred` (até 5 s).
async fn frame(frames: &mut tonic::Streaming<VrFrame>, pred: impl Fn(&VrFrame) -> bool) -> VrFrame {
    tokio::time::timeout(Duration::from_secs(5), async {
        loop {
            let f = frames.message().await.expect("sem erro").expect("aberto");
            if pred(&f) {
                return f;
            }
        }
    })
    .await
    .expect("quadro a tempo")
}

fn active(f: &VrFrame) -> bool {
    f.status.as_ref().is_some_and(|s| s.active)
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn status_frames_haptics_and_errors() {
    let (bridge, channel) = start().await;
    let mut vr = VrClient::new(channel.clone());
    let mut player = PlayerClient::new(channel);

    let mut frames = vr
        .watch(VrWatchRequest {
            max_hz: 30,
            ..Default::default()
        })
        .await
        .expect("watch")
        .into_inner();
    let first = frame(&mut frames, active).await;
    let head = first.head.expect("cabeça");
    assert!(head.tracked && head.world_position.is_some() && head.world_forward.is_some());
    assert!(first.captured_us > 0);
    let status = vr
        .get_status(VrStatusRequest::default())
        .await
        .expect("estado")
        .into_inner();
    assert!(status.active && status.failure.is_empty() && status.refresh_hz > 0.0);
    assert_eq!(status.posture(), VrPosture::Standing);

    // Botão.
    say(&mut player, "/mb vr press primary left").await;
    let pressed = |f: &VrFrame| {
        f.left
            .as_ref()
            .and_then(|h| h.input)
            .is_some_and(|i| i.primary)
    };
    frame(&mut frames, pressed).await;
    frame(&mut frames, |f| !pressed(f)).await;

    // Ritmo.
    let mut slow = vr
        .watch(VrWatchRequest {
            max_hz: 5,
            ..Default::default()
        })
        .await
        .expect("watch")
        .into_inner();
    let begin = Instant::now();
    for _ in 0..5 {
        frame(&mut slow, active).await;
    }
    assert!(
        begin.elapsed() >= Duration::from_millis(700),
        "5 Hz: {:?}",
        begin.elapsed()
    );
    let err = vr
        .watch(VrWatchRequest {
            max_hz: 31,
            ..Default::default()
        })
        .await
        .expect_err("rápido demais");
    assert_eq!(err.code(), Code::InvalidArgument);

    // Vibração.
    let buzz = |strength, duration_ms| VrHapticsRequest {
        hand: VrHand::Both as i32,
        strength,
        duration_ms,
        ..Default::default()
    };
    let reply = vr.haptics(buzz(0.5, 80)).await.expect("vibra").into_inner();
    assert_eq!(reply.data.get("hand").and_then(Value::as_str), Some("both"));
    vr.haptics(buzz(0.0, 0)).await.expect("parar");
    for bad in [
        buzz(1.5, 80),
        buzz(f32::NAN, 80),
        buzz(0.5, 0),
        buzz(0.5, 5001),
    ] {
        assert_eq!(
            vr.haptics(bad).await.expect_err("fora do limite").code(),
            Code::InvalidArgument
        );
    }

    // Sem headset: o estado diz por quê, o resto falha com o mesmo motivo.
    say(&mut player, "/mb vr off cabo solto").await;
    let off = frame(&mut frames, |f| !active(f)).await;
    assert_eq!(off.status.expect("estado").failure, "cabo solto");
    let status = vr
        .get_status(VrStatusRequest::default())
        .await
        .expect("não é erro")
        .into_inner();
    assert!(!status.active && status.failure == "cabo solto");
    for err in [
        vr.get_frame(VrFrameRequest::default())
            .await
            .expect_err("sem VR"),
        vr.haptics(buzz(0.5, 80)).await.expect_err("sem VR"),
    ] {
        assert_eq!(err.code(), Code::Unavailable);
        assert!(err.message().contains("cabo solto"), "{}", err.message());
    }
    say(&mut player, "/mb vr on").await;
    frame(&mut frames, active).await;
    vr.get_frame(VrFrameRequest::default())
        .await
        .expect("voltou");

    bridge.shutdown("fim do teste").await;
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn every_gesture_becomes_an_event() {
    let (bridge, channel) = start().await;
    let mut player = PlayerClient::new(channel.clone());
    let mut events = EventsClient::new(channel)
        .subscribe(SubscribeRequest {
            types: vec!["vr.gesture".into()],
            ..Default::default()
        })
        .await
        .expect("assinatura")
        .into_inner();
    for (i, gesture) in ["point", "wave", "beckon", "stop", "offer", "grab"]
        .into_iter()
        .enumerate()
    {
        let hand = if i % 2 == 0 { "left" } else { "right" };
        say(&mut player, &format!("/mb vr {gesture} {hand}")).await;
        let ev = tokio::time::timeout(Duration::from_secs(5), events.message())
            .await
            .unwrap_or_else(|_| panic!("{gesture} não chegou"))
            .expect("sem erro")
            .expect("aberto");
        let text = |k: &str| {
            ev.data
                .get(k)
                .and_then(Value::as_str)
                .unwrap_or_default()
                .to_string()
        };
        assert_eq!(
            (text("gesture").as_str(), text("hand").as_str()),
            (gesture, hand)
        );
        assert_eq!(
            ev.source.as_ref().map(|s| s.id.as_str()),
            Some("mock-player")
        );
        assert!(ev.data.contains_key("position") && ev.data.contains_key("direction"));
        // O movimento dura 2 s; os braços descem antes do próximo.
        tokio::time::sleep(Duration::from_millis(2300)).await;
    }
    bridge.shutdown("fim do teste").await;
}
