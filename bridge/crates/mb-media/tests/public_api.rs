//! Testes da API pública que não geram input real nem dependem de drivers:
//! validação de argumentos, estado inicial e comportamento fora do Windows.

use mb_media::{Media, MediaConfig, MediaError};
use mb_proto::v1::{
    CaptureFrameRequest, GamepadState, KeyAction, KeyActionType, MouseAction, MouseActionType,
    SendGamepadRequest, SendKeysRequest, SendMouseRequest,
};

fn test_config() -> MediaConfig {
    MediaConfig {
        interactive: false,
        home_dir: std::env::temp_dir().join(format!("mb-media-api-test-{}", std::process::id())),
        listening: Default::default(),
    }
}

#[test]
fn error_display_is_descriptive() {
    let e = MediaError::InvalidArgument("tecla X".into());
    assert!(e.to_string().contains("tecla X"));
    let e = MediaError::Unavailable("driver".into());
    assert!(e.to_string().contains("driver"));
    let boxed: Box<dyn std::error::Error + Send + Sync> = Box::new(MediaError::Failed("x".into()));
    assert!(boxed.to_string().contains('x'));
}

#[test]
fn media_is_send_sync() {
    fn check<T: Send + Sync>() {}
    check::<Media>();
    check::<std::sync::Arc<Media>>();
}

#[test]
fn default_config_has_home() {
    let c = MediaConfig::default();
    assert!(!c.home_dir.as_os_str().is_empty());
    assert!(!c.interactive);
}

#[test]
fn status_mapping_names() {
    let media = Media::new(test_config());
    let st = media.media_status();
    assert_eq!(st.frames_mapping, "Local\\ModBridge.Frames");
    assert_eq!(st.audio_mapping, "Local\\ModBridge.Audio");
    assert!(!st.screen_active);
    assert!(!st.audio_active);
}

#[cfg(windows)]
mod windows_only {
    use super::*;

    #[test]
    fn capabilities_include_keyboard_mouse_audio() {
        let media = Media::new(test_config());
        let names: Vec<String> = media.capabilities().into_iter().map(|c| c.name).collect();
        assert!(names.contains(&"input.keyboard".to_string()));
        assert!(names.contains(&"input.mouse".to_string()));
        assert!(names.contains(&"media.audio".to_string()));
        // antes do init, o controle virtual ainda não foi detectado
        assert!(!names.contains(&"input.gamepad".to_string()));
        for c in media.capabilities() {
            assert_eq!(c.version, 1);
        }
        let st = media.input_status();
        assert!(st.keyboard && st.mouse);
        assert!(!st.gamepad);
        assert!(!st.gamepad_reason.is_empty());
    }

    #[tokio::test]
    async fn invalid_keys_are_rejected_before_sending() {
        let media = Media::new(test_config());
        let req = SendKeysRequest {
            actions: vec![KeyAction {
                key: "TECLA_QUE_NAO_EXISTE".into(),
                r#type: KeyActionType::Tap as i32,
                hold_ms: 0,
                ..Default::default()
            }],
            ..Default::default()
        };
        assert!(matches!(
            media.send_keys(req).await,
            Err(MediaError::InvalidArgument(_))
        ));
        let req = SendKeysRequest {
            interval_ms: -10,
            ..Default::default()
        };
        assert!(matches!(
            media.send_keys(req).await,
            Err(MediaError::InvalidArgument(_))
        ));
        // requisição vazia: nada a fazer
        assert!(media.send_keys(SendKeysRequest::default()).await.is_ok());
    }

    #[tokio::test]
    async fn invalid_mouse_is_rejected_before_sending() {
        let media = Media::new(test_config());
        let req = SendMouseRequest {
            actions: vec![MouseAction {
                r#type: MouseActionType::ButtonTap as i32,
                button: "quinto-botao".into(),
                ..Default::default()
            }],
            ..Default::default()
        };
        assert!(matches!(
            media.send_mouse(req).await,
            Err(MediaError::InvalidArgument(_))
        ));
        // ponto absoluto muito fora da área de trabalho
        let req = SendMouseRequest {
            actions: vec![MouseAction {
                r#type: MouseActionType::MoveAbsolute as i32,
                x: -1_000_000,
                y: -1_000_000,
                ..Default::default()
            }],
            ..Default::default()
        };
        assert!(matches!(
            media.send_mouse(req).await,
            Err(MediaError::InvalidArgument(_))
        ));
    }

    #[tokio::test]
    async fn invalid_gamepad_is_rejected_before_connecting() {
        let media = Media::new(test_config());
        let req = SendGamepadRequest {
            pad_index: 9,
            ..Default::default()
        };
        assert!(matches!(
            media.send_gamepad(req).await,
            Err(MediaError::InvalidArgument(_))
        ));
        let req = SendGamepadRequest {
            pad_index: 0,
            state: Some(GamepadState {
                buttons: vec!["BOTAO_INEXISTENTE".into()],
                ..Default::default()
            }),
            ..Default::default()
        };
        assert!(matches!(
            media.send_gamepad(req).await,
            Err(MediaError::InvalidArgument(_))
        ));
    }

    #[tokio::test]
    async fn capture_frame_without_capture_is_unavailable() {
        let media = Media::new(test_config());
        let r = media
            .capture_frame(CaptureFrameRequest {
                timeout_ms: 10,
                ..Default::default()
            })
            .await;
        assert!(matches!(r, Err(MediaError::Unavailable(_))));
        let r = media
            .capture_frame(CaptureFrameRequest {
                timeout_ms: -1,
                ..Default::default()
            })
            .await;
        assert!(matches!(r, Err(MediaError::InvalidArgument(_))));
        // parar sem ter iniciado é inofensivo
        assert!(media.stop_screen_capture().await.is_ok());
        assert!(media.stop_audio_capture().await.is_ok());
    }

    #[test]
    fn detect_does_not_panic() {
        let st = mb_media::gamepad_setup::detect();
        if !st.is_ready() {
            assert!(!st.reason.is_empty());
        }
    }
}

#[cfg(not(windows))]
mod other_platforms {
    use super::*;

    #[tokio::test]
    async fn everything_is_unsupported() {
        let media = Media::new(test_config());
        media.init().await;
        assert!(media.capabilities().is_empty());
        assert!(matches!(
            media.send_keys(SendKeysRequest::default()).await,
            Err(MediaError::Unsupported(_))
        ));
        assert!(matches!(
            media.send_mouse(SendMouseRequest::default()).await,
            Err(MediaError::Unsupported(_))
        ));
        assert!(matches!(
            media.send_gamepad(SendGamepadRequest::default()).await,
            Err(MediaError::Unsupported(_))
        ));
        assert!(matches!(
            media.capture_frame(CaptureFrameRequest::default()).await,
            Err(MediaError::Unsupported(_))
        ));
        assert!(matches!(
            mb_media::gamepad_setup::run_setup(&test_config().home_dir, true).await,
            Err(MediaError::Unsupported(_))
        ));
        assert!(!mb_media::gamepad_setup::detect().is_ready());
        let _ = (
            GamepadState::default(),
            KeyAction::default(),
            MouseAction::default(),
        );
        let _ = (KeyActionType::Tap, MouseActionType::Wheel);
    }
}
