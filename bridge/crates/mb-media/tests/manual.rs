//! Testes manuais (`#[ignore]`): mexem no sistema de verdade (capturam a tela, o áudio, criam um
//! controle virtual). Rode um por vez, conscientemente:
//!
//! ```text
//! cargo test -p mb-media --test manual -- --ignored --nocapture screen_capture_monitor0
//! cargo test -p mb-media --test manual -- --ignored --nocapture audio_capture_default_device
//! cargo test -p mb-media --test manual -- --ignored --nocapture gamepad_press_a
//! cargo test -p mb-media --test manual -- --ignored --nocapture keyboard_types_in_notepad
//! ```

#![cfg(windows)]

use std::time::Duration;

use mb_media::{Media, MediaConfig};
use mb_proto::v1::{
    CaptureFrameRequest, GamepadState, SendGamepadRequest, SendKeysRequest,
    StartAudioCaptureRequest, StartScreenCaptureRequest,
};

fn media() -> Media {
    Media::new(MediaConfig {
        interactive: false,
        home_dir: std::env::temp_dir().join("mb-media-manual"),
        listening: Default::default(),
    })
}

/// Captura o monitor primário por ~2 s a 10 fps e confere que quadros foram publicados.
#[tokio::test(flavor = "multi_thread")]
#[ignore]
async fn screen_capture_monitor0() {
    let m = media();
    let st = m
        .start_screen_capture(
            StartScreenCaptureRequest {
                monitor_index: 0,
                fps: 10,
                ..Default::default()
            },
            None,
        )
        .await
        .expect("start_screen_capture");
    println!("iniciada: {st:?}");
    let f = m
        .capture_frame(CaptureFrameRequest {
            timeout_ms: 3000,
            ..Default::default()
        })
        .await
        .expect("capture_frame");
    println!("quadro: {f:?}");
    assert!(f.seq > 0 && f.width > 0 && f.height > 0);
    assert!(f.width <= 1280 && f.height <= 720);
    tokio::time::sleep(Duration::from_secs(2)).await;
    let st = m.media_status();
    println!("status: {st:?}");
    assert!(st.screen_active);
    assert!(st.frames_written >= 1);
    let st = m.stop_screen_capture().await.unwrap();
    assert!(!st.screen_active);
}

/// Captura sob demanda: só publica quando pedido.
#[tokio::test(flavor = "multi_thread")]
#[ignore]
async fn screen_capture_on_demand() {
    let m = media();
    m.start_screen_capture(
        StartScreenCaptureRequest {
            on_demand: true,
            max_width: 640,
            max_height: 360,
            ..Default::default()
        },
        None,
    )
    .await
    .expect("start");
    let a = m
        .capture_frame(CaptureFrameRequest {
            timeout_ms: 3000,
            ..Default::default()
        })
        .await
        .expect("primeiro quadro");
    let b = m
        .capture_frame(CaptureFrameRequest {
            timeout_ms: 3000,
            ..Default::default()
        })
        .await
        .expect("segundo quadro");
    println!("{a:?} {b:?}");
    assert!(b.seq > a.seq);
    assert!(a.width <= 640 && a.height <= 360);
    m.stop_screen_capture().await.unwrap();
}

/// Captura o áudio do dispositivo padrão por 2 s (toque algo para ver bytes não nulos).
#[tokio::test(flavor = "multi_thread")]
#[ignore]
async fn audio_capture_default_device() {
    let m = media();
    let st = m
        .start_audio_capture(StartAudioCaptureRequest::default(), None)
        .await
        .expect("start_audio_capture");
    println!("iniciada: {st:?}");
    assert!(st.audio_active);
    assert!(st.sample_rate > 0 && st.channels > 0);
    tokio::time::sleep(Duration::from_secs(2)).await;
    let st = m.media_status();
    println!("status: {st:?}");
    assert!(st.audio_bytes_written > 0);
    let st = m.stop_audio_capture().await.unwrap();
    assert!(!st.audio_active);
}

/// Cria o controle virtual 0 e aperta A por 300 ms (precisa do ViGEmBus instalado).
#[tokio::test(flavor = "multi_thread")]
#[ignore]
async fn gamepad_press_a() {
    let m = media();
    m.init().await;
    println!("{:?}", m.input_status());
    m.send_gamepad(SendGamepadRequest {
        pad_index: 0,
        state: Some(GamepadState {
            buttons: vec!["A".into()],
            left_x: 0.5,
            ..Default::default()
        }),
        hold_ms: 300,
        release_after: true,
        ..Default::default()
    })
    .await
    .expect("send_gamepad");
}

/// Abra o Bloco de Notas antes: foca a janela e digita um texto.
#[tokio::test(flavor = "multi_thread")]
#[ignore]
async fn keyboard_types_in_notepad() {
    let m = media();
    m.send_keys(SendKeysRequest {
        text: "Olá do ModBridge! ção\n".into(),
        focus_window: "Bloco de Notas".into(),
        ..Default::default()
    })
    .await
    .expect("send_keys");
}
