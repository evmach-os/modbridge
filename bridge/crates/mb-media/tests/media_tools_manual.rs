//! Testes manuais das ferramentas de mídia (CONTRACTS §15). Precisam de uma sessão de desktop
//! interativa (capturam o monitor primário):
//!
//! ```text
//! cargo test -p mb-media --test media_tools_manual -- --ignored --nocapture --test-threads=1
//! ```
//!
//! Os arquivos ficam em `%TEMP%\mb-media-manual-*\media\sistema\...` (ou em
//! `MODBRIDGE_MEDIA_DIR`, se definido).

#![cfg(windows)]

use std::path::{Path, PathBuf};
use std::time::Duration;

use mb_media::{Media, MediaConfig, MediaEvent, media_event_kind};
use mb_proto::v1::{
    CaptureScreenshotRequest, ImageFormat, SaveReplayRequest, StartVideoClipsRequest,
};
use tokio::sync::broadcast;

fn temp_home(tag: &str) -> PathBuf {
    std::env::temp_dir().join(format!("mb-media-manual-{tag}-{}", std::process::id()))
}

fn media(tag: &str) -> Media {
    Media::new(MediaConfig {
        interactive: false,
        home_dir: temp_home(tag),
        listening: Default::default(),
    })
}

fn has_clips(media: &Media) -> bool {
    media.capabilities().iter().any(|c| c.name == "media.clips")
}

/// Junta os eventos de um tipo até ficar `idle` sem nada novo.
async fn collect(
    rx: &mut broadcast::Receiver<MediaEvent>,
    kind: &str,
    idle: Duration,
) -> Vec<MediaEvent> {
    let mut out = Vec::new();
    while let Ok(Ok(ev)) = tokio::time::timeout(idle, rx.recv()).await {
        if ev.kind == kind {
            out.push(ev);
        }
    }
    out
}

fn event_path(ev: &MediaEvent) -> PathBuf {
    PathBuf::from(
        ev.get("path")
            .and_then(|v| v.as_str())
            .expect("evento sem path"),
    )
}

fn is_mp4(path: &Path) -> bool {
    let bytes = std::fs::read(path).unwrap_or_default();
    bytes.len() > 12 && &bytes[4..8] == b"ftyp"
}

#[tokio::test(flavor = "multi_thread")]
#[ignore = "manual: precisa de desktop interativo"]
async fn screenshot_of_desktop_png_and_jpeg() {
    let media = media("shot");
    media.init().await;
    let mut events = media.subscribe_media_events();

    let png = media
        .capture_screenshot(
            CaptureScreenshotRequest {
                format: ImageFormat::Png as i32,
                max_width: 1280,
                max_height: 720,
                include_data: true,
                save_file: true,
                ..Default::default()
            },
            None,
        )
        .await
        .expect("print PNG");
    println!(
        "PNG {}x{} {} bytes em {}",
        png.width, png.height, png.size_bytes, png.path
    );
    assert!(png.width > 0 && png.width <= 1280 && png.height > 0 && png.height <= 720);
    assert_eq!(&png.data[..8], b"\x89PNG\r\n\x1a\n");
    assert!(Path::new(&png.path).exists());
    let evs = collect(
        &mut events,
        media_event_kind::SCREENSHOT,
        Duration::from_secs(1),
    )
    .await;
    assert_eq!(evs.len(), 1);
    assert_eq!(event_path(&evs[0]), PathBuf::from(&png.path));

    // Sem save_file e sem include_data: os bytes voltam na resposta, nada é gravado.
    let jpg = media
        .capture_screenshot(
            CaptureScreenshotRequest {
                format: ImageFormat::Jpeg as i32,
                jpeg_quality: 70,
                ..Default::default()
            },
            None,
        )
        .await
        .expect("print JPEG");
    println!("JPEG {}x{} {} bytes", jpg.width, jpg.height, jpg.size_bytes);
    assert!(jpg.path.is_empty());
    assert_eq!(&jpg.data[..3], &[0xFF, 0xD8, 0xFF]);
}

#[tokio::test(flavor = "multi_thread")]
#[ignore = "manual: precisa de desktop interativo e de encoder H.264"]
async fn video_clips_for_5_seconds() {
    let media = media("clips");
    if !has_clips(&media) {
        eprintln!("sem a capacidade media.clips neste sistema; pulando");
        return;
    }
    let mut events = media.subscribe_media_events();
    let status = media
        .start_video_clips(
            StartVideoClipsRequest {
                clip_seconds: 2,
                fps: 15,
                include_audio: true,
                ..Default::default()
            },
            None,
        )
        .await
        .expect("StartVideoClips");
    println!(
        "vídeo: {} {}x{} @ {} fps",
        status.video_target, status.video_width, status.video_height, status.video_fps
    );
    assert!(status.video_active);
    assert!(status.video_width <= 1280 && status.video_height <= 720);
    assert_eq!(status.video_width % 2, 0);
    assert_eq!(status.video_height % 2, 0);

    tokio::time::sleep(Duration::from_secs(5)).await;
    media.stop_video_clips().await.expect("StopVideoClips");

    let clips = collect(
        &mut events,
        media_event_kind::VIDEO_CLIP,
        Duration::from_secs(2),
    )
    .await;
    println!("{} clipe(s)", clips.len());
    assert!(clips.len() >= 2, "esperava pelo menos 2 clipes de ~2 s");
    for c in &clips {
        let path = event_path(c);
        println!("  {} ({:?} ms)", path.display(), c.get("duration_ms"));
        assert!(is_mp4(&path), "{} não parece um MP4", path.display());
        // monitor (sem processo): sem áudio
        assert_eq!(c.get("has_audio").and_then(|v| v.as_bool()), Some(false));
    }
}

#[tokio::test(flavor = "multi_thread")]
#[ignore = "manual: precisa de desktop interativo e de encoder H.264"]
async fn replay_buffer_save() {
    let media = media("replay");
    if !has_clips(&media) {
        eprintln!("sem a capacidade media.clips neste sistema; pulando");
        return;
    }
    let mut events = media.subscribe_media_events();
    media
        .start_video_clips(
            StartVideoClipsRequest {
                replay_seconds: 10,
                ..Default::default()
            },
            None,
        )
        .await
        .expect("StartVideoClips");
    tokio::time::sleep(Duration::from_secs(5)).await;
    let buffered = media.media_tools_status().replay_seconds_buffered;
    println!("replay com {buffered} s");
    assert!(buffered >= 3);

    let file = media
        .save_replay(SaveReplayRequest {
            seconds: 3,
            label: "teste manual".to_string(),
        })
        .await
        .expect("SaveReplay");
    println!(
        "replay: {} ({} ms, {}x{}, {} bytes)",
        file.path, file.duration_ms, file.width, file.height, file.size_bytes
    );
    assert_eq!(file.kind, "replay");
    assert!(
        file.duration_ms >= 2_500,
        "pelo menos o pedido (começa num keyframe anterior)"
    );
    assert!(file.duration_ms <= 5_000);
    assert!(is_mp4(Path::new(&file.path)));
    assert!(file.path.contains("teste_manual"));

    let saved = collect(
        &mut events,
        media_event_kind::REPLAY_SAVED,
        Duration::from_secs(1),
    )
    .await;
    assert_eq!(saved.len(), 1);
    assert_eq!(
        saved[0].get("label").and_then(|v| v.as_str()),
        Some("teste manual")
    );

    media.stop_video_clips().await.expect("StopVideoClips");
    assert_eq!(media.media_tools_status().replay_seconds_buffered, 0);
    assert!(
        media
            .save_replay(SaveReplayRequest::default())
            .await
            .is_err()
    );
}
