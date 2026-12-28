//! Ferramentas de mídia (CONTRACTS §15): prints, clipes de áudio, clipes de vídeo e replay.
//!
//! Resolução do alvo (print e vídeo), na ordem: processo da sessão (`target_pid`) →
//! `process_id` → `window_title` → `monitor_index` > 0 → (nada informado) alvo da captura de tela
//! ativa → monitor primário. O mb-server, quando `session` vem vazio e há uma única sessão (e a
//! captura de tela não está ativa, no caso do print), preenche `session`/`target_pid` com ela.

use std::path::PathBuf;
use std::time::Duration;

use mb_proto::v1::{
    CaptureScreenshotRequest, ImageFormat, MediaFile, MediaToolsStatus, SaveReplayRequest,
    Screenshot, StartAudioClipsRequest, StartScreenCaptureRequest, StartVideoClipsRequest, Value,
};

use crate::MediaError;
use crate::capture::clips_audio::AudioClipsManager;
use crate::capture::grab::{RawFrame, downscale, grab_once};
use crate::capture::image::encode_image;
use crate::capture::scale::fit_within;
use crate::capture::screen::{ScreenManager, Target, resolve_target};
use crate::capture::settings::{
    ScreenshotSettings, audio_clip_settings, screenshot_settings, video_settings,
};
use crate::capture::video::VideoManager;
use crate::events::{EventSink, MediaEvent, kind};
use crate::media_store::{MediaKind, MediaStore};
use crate::util::{ComGuard, run_on_thread};

/// Tempo máximo esperando o primeiro quadro de um print avulso.
const SCREENSHOT_TIMEOUT: Duration = Duration::from_secs(2);

fn non_empty(s: &str) -> Option<String> {
    let t = s.trim();
    (!t.is_empty()).then(|| t.to_string())
}

/// 0 = sem limite.
fn limit(v: u32) -> u32 {
    if v == 0 { u32::MAX } else { v }
}

/// Dono das ferramentas (no máximo uma sessão de clipes de áudio e uma de vídeo).
pub(crate) struct ToolsManager {
    store: MediaStore,
    events: EventSink,
    audio_clips: AudioClipsManager,
    video: VideoManager,
    clips_supported: bool,
}

impl ToolsManager {
    pub(crate) fn new(store: MediaStore, events: EventSink, clips_supported: bool) -> Self {
        ToolsManager {
            store,
            events,
            audio_clips: AudioClipsManager::new(),
            video: VideoManager::new(),
            clips_supported,
        }
    }

    pub(crate) fn clips_supported(&self) -> bool {
        self.clips_supported
    }

    /// `Media.CaptureScreenshot`.
    pub(crate) async fn capture_screenshot(
        &self,
        req: CaptureScreenshotRequest,
        target_pid: Option<u32>,
        screen: &ScreenManager,
    ) -> Result<Screenshot, MediaError> {
        let s = screenshot_settings(&req)?;
        let target = resolve_tool_target(
            &req.session,
            req.process_id,
            &req.window_title,
            req.monitor_index,
            target_pid,
            screen,
        )
        .await?;
        // Mesmo alvo da captura contínua: usa o último quadro dela, se a resolução bastar.
        let reuse = match screen.active_target() {
            Some(t) if t.same_as(&target) => screen
                .snapshot()
                .await
                .filter(|snap| {
                    let native =
                        snap.frame.width == snap.source_w && snap.frame.height == snap.source_h;
                    let (want_w, want_h) =
                        fit_within(snap.source_w, snap.source_h, limit(s.max_w), limit(s.max_h));
                    native || (want_w <= snap.frame.width && want_h <= snap.frame.height)
                })
                .map(|snap| snap.frame),
            _ => None,
        };
        let session = non_empty(&req.session);
        let session_for_path = session.clone();
        let store = self.store.clone();
        let shot = run_on_thread("mb-media-screenshot", move || {
            render_screenshot(&target, reuse, s, &store, session_for_path.as_deref())
        })
        .await??;
        let RenderedShot {
            width,
            height,
            timestamp_us,
            bytes,
            path,
        } = shot;
        let size = bytes.len() as u64;
        let path_str = path
            .map(|p| p.to_string_lossy().into_owned())
            .unwrap_or_default();
        if !path_str.is_empty() {
            self.events.emit(MediaEvent::new(
                kind::SCREENSHOT,
                session,
                vec![
                    ("path".to_string(), Value::from(path_str.clone())),
                    ("width".to_string(), Value::from(width)),
                    ("height".to_string(), Value::from(height)),
                    ("format".to_string(), Value::from(s.format_name())),
                    ("size_bytes".to_string(), Value::from(size)),
                ],
            ));
        }
        Ok(Screenshot {
            path: path_str,
            data: if s.include_data { bytes } else { Vec::new() },
            width,
            height,
            format: if s.jpeg {
                ImageFormat::Jpeg as i32
            } else {
                ImageFormat::Png as i32
            },
            timestamp_us,
            size_bytes: size,
        })
    }

    /// `Media.StartAudioClips`.
    pub(crate) async fn start_audio_clips(
        &self,
        req: StartAudioClipsRequest,
        target_pid: Option<u32>,
    ) -> Result<(), MediaError> {
        let settings = audio_clip_settings(&req, target_pid)?;
        self.audio_clips
            .start(
                settings,
                non_empty(&req.session),
                self.store.clone(),
                self.events.clone(),
            )
            .await
    }

    /// `Media.StopAudioClips` (idempotente).
    pub(crate) async fn stop_audio_clips(&self) {
        self.audio_clips.stop().await;
    }

    /// `Media.StartVideoClips`.
    pub(crate) async fn start_video_clips(
        &self,
        req: StartVideoClipsRequest,
        target_pid: Option<u32>,
        screen: &ScreenManager,
    ) -> Result<(), MediaError> {
        if !self.clips_supported {
            return Err(MediaError::Unsupported(
                "Media Foundation sem encoder H.264 neste sistema (capacidade media.clips \
                 indisponível)"
                    .to_string(),
            ));
        }
        let settings = video_settings(&req)?;
        let target = resolve_tool_target(
            &req.session,
            req.process_id,
            &req.window_title,
            req.monitor_index,
            target_pid,
            screen,
        )
        .await?;
        self.video
            .start(
                target,
                settings,
                non_empty(&req.session),
                self.store.clone(),
                self.events.clone(),
            )
            .await
    }

    /// `Media.StopVideoClips` (idempotente).
    pub(crate) async fn stop_video_clips(&self) {
        self.video.stop().await;
    }

    /// `Media.SaveReplay`.
    pub(crate) async fn save_replay(
        &self,
        req: SaveReplayRequest,
    ) -> Result<MediaFile, MediaError> {
        self.video
            .save_replay(req.seconds, &req.label, &self.store, &self.events)
            .await
    }

    /// `Media.GetMediaToolsStatus`.
    pub(crate) fn status(&self) -> MediaToolsStatus {
        let a = self.audio_clips.stats();
        let v = self.video.stats();
        MediaToolsStatus {
            audio_clips_active: a.active,
            audio_clips_source: if a.active { a.source } else { String::new() },
            video_active: v.active,
            video_target: v.target,
            video_width: v.width,
            video_height: v.height,
            video_fps: v.fps,
            replay_seconds_buffered: self.video.replay_buffered_seconds(),
            output_dir: self.store.root().to_string_lossy().into_owned(),
            disk_used_bytes: self.store.used_bytes(),
            disk_limit_bytes: self.store.limit_bytes(),
        }
    }

    /// Para tudo (encerramento do bridge).
    pub(crate) async fn shutdown(&self) {
        self.audio_clips.stop().await;
        self.video.stop().await;
    }
}

/// Print pronto (thread própria).
struct RenderedShot {
    width: u32,
    height: u32,
    timestamp_us: i64,
    bytes: Vec<u8>,
    path: Option<PathBuf>,
}

/// Captura (ou reaproveita), codifica e, se pedido, grava o print. Roda numa thread com COM MTA.
fn render_screenshot(
    target: &Target,
    reuse: Option<RawFrame>,
    s: ScreenshotSettings,
    store: &MediaStore,
    session: Option<&str>,
) -> Result<RenderedShot, MediaError> {
    let _com = ComGuard::mta();
    let frame = match reuse {
        Some(f) => downscale(f, s.max_w, s.max_h)?,
        None => grab_once(target, s.max_w, s.max_h, SCREENSHOT_TIMEOUT)?,
    };
    let bytes = encode_image(&frame, s.jpeg, s.quality)?;
    let path = if s.save_file {
        let p = store
            .new_file_path(session, MediaKind::Screenshot, s.extension(), None)
            .map_err(|e| MediaError::failed(format!("pasta de mídia: {e}")))?;
        if let Err(e) = std::fs::write(&p, &bytes) {
            let _ = std::fs::remove_file(&p);
            return Err(MediaError::failed(format!("falha ao gravar o print: {e}")));
        }
        // Retenção (pode apagar arquivos antigos): fora das threads do runtime.
        store.file_added(bytes.len() as u64);
        Some(p)
    } else {
        None
    };
    Ok(RenderedShot {
        width: frame.width,
        height: frame.height,
        timestamp_us: frame.timestamp_us,
        bytes,
        path,
    })
}

/// Alvo das ferramentas de imagem (veja a documentação do módulo).
async fn resolve_tool_target(
    session: &str,
    process_id: u32,
    window_title: &str,
    monitor_index: u32,
    target_pid: Option<u32>,
    screen: &ScreenManager,
) -> Result<Target, MediaError> {
    let explicit = target_pid.is_some()
        || process_id > 0
        || !window_title.trim().is_empty()
        || monitor_index > 0;
    if !explicit {
        if let Some(t) = screen.active_target() {
            return Ok(t);
        }
    }
    let req = StartScreenCaptureRequest {
        session: session.to_string(),
        process_id,
        window_title: window_title.to_string(),
        monitor_index,
        ..Default::default()
    };
    tokio::task::spawn_blocking(move || resolve_target(&req, target_pid)).await?
}
