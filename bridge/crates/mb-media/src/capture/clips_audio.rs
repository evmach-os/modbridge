//! Clipes de áudio (CONTRACTS §15): captura WASAPI própria (process loopback do jogo por
//! padrão), segmentação ([`super::segment`]), WAV na pasta de mídia e evento `media.audio_clip`.
//!
//! Uma thread dedicada (COM MTA) captura, segmenta e grava. Independe de `StartAudioCapture`.

use std::sync::Arc;
use std::sync::atomic::{AtomicBool, Ordering};
use std::thread::JoinHandle;
use std::time::{Duration, Instant};

use mb_proto::v1::Value;
use parking_lot::Mutex;
use tokio::sync::oneshot;
use tracing::{debug, info, warn};

use super::pcm::{PcmKind, PcmSource};
use super::segment::{AudioClip, Segmenter, level_db};
use super::settings::{AudioClipSettings, AudioSource};
use super::wav::wav_bytes;
use crate::MediaError;
use crate::events::{EventSink, MediaEvent, kind};
use crate::media_store::{MediaKind, MediaStore};
use crate::util::ComGuard;

const TOOL: &str = "audio_clips";

/// Estado observável (para `MediaToolsStatus`).
#[derive(Debug, Clone, Default)]
pub(crate) struct AudioClipsStats {
    pub active: bool,
    /// "processo 1234 (process loopback)" ou "sistema (...)".
    pub source: String,
    pub clips_written: u64,
}

struct Session {
    stop: Arc<AtomicBool>,
    thread: Option<JoinHandle<()>>,
}

impl Drop for Session {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Release);
    }
}

/// Dono da sessão de clipes de áudio (no máximo uma por vez).
pub(crate) struct AudioClipsManager {
    session: tokio::sync::Mutex<Option<Session>>,
    stats: Arc<Mutex<AudioClipsStats>>,
}

/// Contexto da thread de captura.
struct WorkerCtx {
    kind: PcmKind,
    settings: AudioClipSettings,
    session: Option<String>,
    store: MediaStore,
    events: EventSink,
    stop: Arc<AtomicBool>,
    stats: Arc<Mutex<AudioClipsStats>>,
}

impl AudioClipsManager {
    pub(crate) fn new() -> Self {
        AudioClipsManager {
            session: tokio::sync::Mutex::new(None),
            stats: Arc::new(Mutex::new(AudioClipsStats::default())),
        }
    }

    pub(crate) fn stats(&self) -> AudioClipsStats {
        self.stats.lock().clone()
    }

    /// Inicia (ou reinicia) os clipes.
    pub(crate) async fn start(
        &self,
        settings: AudioClipSettings,
        session: Option<String>,
        store: MediaStore,
        events: EventSink,
    ) -> Result<(), MediaError> {
        let kind = match settings.source {
            AudioSource::Process(pid) => PcmKind::Process(pid),
            AudioSource::System => PcmKind::System,
        };
        let mut guard = self.session.lock().await;
        if let Some(old) = guard.take() {
            stop_session(old).await;
        }
        *self.stats.lock() = AudioClipsStats::default();

        let stop = Arc::new(AtomicBool::new(false));
        let (ready_tx, ready_rx) = oneshot::channel::<Result<(), MediaError>>();
        let ctx = WorkerCtx {
            kind,
            settings,
            session,
            store,
            events,
            stop: stop.clone(),
            stats: self.stats.clone(),
        };
        let thread = std::thread::Builder::new()
            .name("mb-media-audio-clips".into())
            .spawn(move || worker(ctx, ready_tx))
            .map_err(|e| {
                MediaError::failed(format!("não foi possível criar a thread de clipes: {e}"))
            })?;
        let s = Session {
            stop,
            thread: Some(thread),
        };
        match tokio::time::timeout(Duration::from_secs(10), ready_rx).await {
            Ok(Ok(Ok(()))) => {
                info!(source = %kind.describe(), "clipes de áudio iniciados");
                *guard = Some(s);
                Ok(())
            }
            Ok(Ok(Err(e))) => {
                stop_session(s).await;
                Err(e)
            }
            Ok(Err(_)) => {
                stop_session(s).await;
                Err(MediaError::failed(
                    "a thread de clipes de áudio terminou durante a inicialização",
                ))
            }
            Err(_) => {
                stop_session(s).await;
                Err(MediaError::failed("timeout ao iniciar os clipes de áudio"))
            }
        }
    }

    /// Para (idempotente). O clipe em andamento é salvo com motivo `stop`.
    pub(crate) async fn stop(&self) {
        let old = self.session.lock().await.take();
        if let Some(s) = old {
            stop_session(s).await;
            let written = self.stats.lock().clips_written;
            info!(clips = written, "clipes de áudio parados");
        }
        self.stats.lock().active = false;
    }
}

async fn stop_session(mut s: Session) {
    s.stop.store(true, Ordering::Release);
    if let Some(t) = s.thread.take() {
        let join = tokio::task::spawn_blocking(move || {
            let _ = t.join();
        });
        if tokio::time::timeout(Duration::from_secs(10), join)
            .await
            .is_err()
        {
            warn!("a thread de clipes de áudio não terminou em 10 s; seguindo sem esperar");
        }
    }
}

fn worker(ctx: WorkerCtx, ready_tx: oneshot::Sender<Result<(), MediaError>>) {
    // Declarado primeiro: COM é desinicializado só depois dos objetos WASAPI.
    let _com = ComGuard::mta();
    ctx.store.ensure_ready();
    let mut src = match PcmSource::open(ctx.kind) {
        Ok(s) => s,
        Err(e) => {
            let _ = ready_tx.send(Err(e));
            return;
        }
    };
    let mut seg = Segmenter::new(ctx.settings.segment, src.sample_rate, src.channels);
    {
        let mut st = ctx.stats.lock();
        st.active = true;
        st.source = src.kind().describe();
    }
    let _ = ready_tx.send(Ok(()));

    let mut buf: Vec<i16> = Vec::new();
    let mut last_pid_check = Instant::now();
    'main: while !ctx.stop.load(Ordering::Acquire) {
        buf.clear();
        if let Err(e) = src.read(&mut buf) {
            warn!(error = %e, "clipes de áudio: captura interrompida; reabrindo");
            ctx.events.error(TOOL, ctx.session.clone(), e.to_string());
            loop {
                if ctx.stop.load(Ordering::Acquire) {
                    break 'main;
                }
                std::thread::sleep(Duration::from_millis(500));
                match src.reopen() {
                    Ok(()) => {
                        info!("clipes de áudio: captura retomada");
                        break;
                    }
                    Err(MediaError::Unavailable(msg)) if msg.contains("formato") => {
                        // Formato novo: fecha o clipe atual e recomeça a segmentação.
                        if let Some(clip) = seg.finish() {
                            save_clip(&ctx, clip);
                        }
                        match PcmSource::open(ctx.kind) {
                            Ok(s) => {
                                src = s;
                                seg = Segmenter::new(
                                    ctx.settings.segment,
                                    src.sample_rate,
                                    src.channels,
                                );
                                break;
                            }
                            Err(e) => warn!(error = %e, "clipes de áudio: fonte indisponível"),
                        }
                    }
                    Err(_) => {}
                }
            }
            continue;
        }
        for clip in seg.push(&buf) {
            save_clip(&ctx, clip);
        }
        if last_pid_check.elapsed() >= Duration::from_secs(2) {
            last_pid_check = Instant::now();
            if src.process_exited() {
                let msg = "o processo do jogo terminou; clipes de áudio encerrados";
                info!("{msg}");
                ctx.events.error(TOOL, ctx.session.clone(), msg);
                break;
            }
        }
    }
    if let Some(clip) = seg.finish() {
        save_clip(&ctx, clip);
    }
    drop(src);
    ctx.stats.lock().active = false;
}

/// Grava o WAV, aplica a retenção e emite `media.audio_clip`.
fn save_clip(ctx: &WorkerCtx, clip: AudioClip) {
    let bytes = wav_bytes(&clip.samples, clip.sample_rate, clip.channels);
    let path = match ctx
        .store
        .new_file_path(ctx.session.as_deref(), MediaKind::Audio, "wav", None)
    {
        Ok(p) => p,
        Err(e) => {
            warn!(error = %e, "não foi possível criar o arquivo do clipe de áudio");
            ctx.events
                .error(TOOL, ctx.session.clone(), format!("pasta de mídia: {e}"));
            return;
        }
    };
    if let Err(e) = std::fs::write(&path, &bytes) {
        warn!(error = %e, path = %path.display(), "falha ao gravar o clipe de áudio");
        let _ = std::fs::remove_file(&path);
        ctx.events.error(
            TOOL,
            ctx.session.clone(),
            format!("falha ao gravar o WAV: {e}"),
        );
        return;
    }
    let size = bytes.len() as u64;
    debug!(
        path = %path.display(),
        start_frame = clip.start_frame,
        reason = clip.reason.as_str(),
        "clipe de áudio salvo"
    );
    ctx.store.file_added(size);
    ctx.stats.lock().clips_written += 1;
    let (rms_db, peak_db) = level_db(&clip.samples);
    let mut data: Vec<(String, Value)> = vec![
        (
            "path".to_string(),
            Value::from(path.to_string_lossy().into_owned()),
        ),
        ("duration_ms".to_string(), Value::from(clip.duration_ms())),
        ("reason".to_string(), Value::from(clip.reason.as_str())),
        ("rms_db".to_string(), Value::from(rms_db as f64)),
        ("peak_db".to_string(), Value::from(peak_db as f64)),
        ("sample_rate".to_string(), Value::from(clip.sample_rate)),
        ("channels".to_string(), Value::from(clip.channels as u32)),
        ("size_bytes".to_string(), Value::from(size)),
    ];
    if ctx.settings.include_data {
        data.push(("data".to_string(), Value::bytes(bytes)));
    }
    ctx.events
        .emit(MediaEvent::new(kind::AUDIO_CLIP, ctx.session.clone(), data));
}
