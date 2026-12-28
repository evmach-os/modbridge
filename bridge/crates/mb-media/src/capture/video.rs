//! Clipes de vídeo contínuos + replay buffer (CONTRACTS §15).
//!
//! Pipeline (uma thread "mb-media-video", COM MTA, dona de todos os objetos WGC/MF):
//!
//! 1. WGC ([`Grabber`]) → quadro mais recente → redução na CPU (≤ `max_w` x `max_h`, lados
//!    pares) → NV12.
//! 2. A cada 1/fps s o NV12 mais recente vai para o encoder H.264 (taxa constante: o último
//!    quadro é repetido quando a tela não muda, então o GOP de `fps` quadros = keyframe a cada
//!    1 s). Encoder de hardware quando houver; cai para o de software se falhar.
//! 3. Áudio do jogo (opcional): outra thread faz o process loopback (48 kHz, estéreo, s16) e
//!    manda o PCM com tempo; aqui ele vira AAC (128 kbit/s).
//! 4. Cada amostra codificada vai (a) para o replay buffer em memória e (b) para a fila dos
//!    clipes contínuos, escritos em MP4 por um `IMFSinkWriter` em passthrough, girando de arquivo
//!    no primeiro keyframe depois de `clip_seconds`. A fila espera 0,5 s para o áudio alcançar.
//!
//! `SaveReplay` copia o trecho do anel (a partir do keyframe mais próximo do corte) e grava o
//! MP4 em passthrough numa thread própria, sem parar a captura.
//!
//! Redimensionamento do alvo: depois de 0,5 s estável no tamanho novo, o pipeline reinicia
//! (fecha o clipe atual, limpa o anel, recria o encoder). Janela fechada: encerra a captura,
//! mas o replay buffer continua disponível até o próximo Start/Stop.

use std::collections::VecDeque;
use std::path::PathBuf;
use std::sync::Arc;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::mpsc::{self, Receiver, TryRecvError};
use std::thread::JoinHandle;
use std::time::{Duration, Instant};

use mb_proto::v1::{MediaFile, Value};
use parking_lot::Mutex;
use tokio::sync::oneshot;
use tracing::{debug, info, warn};

use super::color::{bgra_to_nv12, video_size};
use super::grab::Grabber;
use super::mf::{self, AacEncoder, AudioFormat, H264Encoder, Mp4Writer, VideoFormat};
use super::pcm::{PcmKind, PcmSource};
use super::replay::{
    EncodedSample, HNS_PER_SEC, ReplayRing, Selection, annexb_sequence_header, should_rotate,
};
use super::scale::Scaler;
use super::screen::Target;
use super::settings::VideoSettings;
use crate::MediaError;
use crate::events::{EventSink, MediaEvent, kind};
use crate::media_store::{MediaKind, MediaStore};
use crate::util::{ComGuard, now_unix_us, run_on_thread};

const TOOL: &str = "video";
/// Formato fixo do process loopback.
const AUDIO_RATE: u32 = 48_000;
const AUDIO_CHANNELS: u16 = 2;
/// Atraso da fila dos clipes (o áudio chega um pouco depois do vídeo).
const CLIP_HORIZON_HNS: i64 = HNS_PER_SEC / 2;
/// Tamanho novo precisa ficar estável por esse tempo antes de reiniciar o pipeline.
const RESIZE_DEBOUNCE: Duration = Duration::from_millis(500);
/// Desvio tolerado entre o relógio do áudio e o do sistema (80 ms).
const AUDIO_DRIFT_HNS: i64 = 800_000;
/// Limite de memória do replay buffer.
const REPLAY_MAX_BYTES: usize = 768 * 1024 * 1024;

/// Estado observável (para `MediaToolsStatus`).
#[derive(Debug, Clone, Default)]
pub(crate) struct VideoStats {
    pub active: bool,
    pub target: String,
    pub width: u32,
    pub height: u32,
    pub fps: u32,
    pub encoder: String,
    pub has_audio: bool,
    pub clips_written: u64,
}

/// Replay buffer e os formatos para remontar o MP4.
pub(crate) struct ReplayState {
    ring: ReplayRing,
    video: Option<VideoFormat>,
    audio: Option<AudioFormat>,
    t0_unix_us: i64,
    session: Option<String>,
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

/// Dono da sessão de vídeo (no máximo uma por vez) e do replay buffer.
pub(crate) struct VideoManager {
    session: tokio::sync::Mutex<Option<Session>>,
    stats: Arc<Mutex<VideoStats>>,
    replay: Arc<Mutex<Option<ReplayState>>>,
}

struct WorkerCtx {
    target: Target,
    settings: VideoSettings,
    session: Option<String>,
    store: MediaStore,
    events: EventSink,
    stop: Arc<AtomicBool>,
    stats: Arc<Mutex<VideoStats>>,
    replay: Arc<Mutex<Option<ReplayState>>>,
}

impl VideoManager {
    pub(crate) fn new() -> Self {
        VideoManager {
            session: tokio::sync::Mutex::new(None),
            stats: Arc::new(Mutex::new(VideoStats::default())),
            replay: Arc::new(Mutex::new(None)),
        }
    }

    pub(crate) fn stats(&self) -> VideoStats {
        self.stats.lock().clone()
    }

    /// Segundos já guardados no replay buffer.
    pub(crate) fn replay_buffered_seconds(&self) -> u32 {
        self.replay
            .lock()
            .as_ref()
            .map(|r| (r.ring.buffered_hns() / HNS_PER_SEC) as u32)
            .unwrap_or(0)
    }

    /// Inicia (ou reinicia) os clipes/replay. O replay buffer anterior é descartado.
    pub(crate) async fn start(
        &self,
        target: Target,
        settings: VideoSettings,
        session: Option<String>,
        store: MediaStore,
        events: EventSink,
    ) -> Result<(), MediaError> {
        let mut guard = self.session.lock().await;
        if let Some(old) = guard.take() {
            stop_session(old).await;
        }
        *self.replay.lock() = None;
        *self.stats.lock() = VideoStats::default();

        let description = target.describe();
        let stop = Arc::new(AtomicBool::new(false));
        let (ready_tx, ready_rx) = oneshot::channel::<Result<(), MediaError>>();
        let ctx = WorkerCtx {
            target,
            settings,
            session,
            store,
            events,
            stop: stop.clone(),
            stats: self.stats.clone(),
            replay: self.replay.clone(),
        };
        let thread = std::thread::Builder::new()
            .name("mb-media-video".into())
            .spawn(move || worker(ctx, ready_tx))
            .map_err(|e| {
                MediaError::failed(format!("não foi possível criar a thread de vídeo: {e}"))
            })?;
        let s = Session {
            stop,
            thread: Some(thread),
        };
        match tokio::time::timeout(Duration::from_secs(20), ready_rx).await {
            Ok(Ok(Ok(()))) => {
                info!(
                    target = %description,
                    fps = settings.fps,
                    clip_seconds = settings.clip_seconds,
                    replay_seconds = settings.replay_seconds,
                    include_audio = settings.include_audio,
                    "clipes de vídeo iniciados"
                );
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
                    "a thread de vídeo terminou durante a inicialização",
                ))
            }
            Err(_) => {
                stop_session(s).await;
                Err(MediaError::failed("timeout ao iniciar os clipes de vídeo"))
            }
        }
    }

    /// Para (idempotente): fecha o clipe em andamento e descarta o replay buffer.
    pub(crate) async fn stop(&self) {
        let old = self.session.lock().await.take();
        if let Some(s) = old {
            stop_session(s).await;
            let st = self.stats.lock().clone();
            info!(
                clips = st.clips_written,
                encoder = %st.encoder,
                has_audio = st.has_audio,
                "clipes de vídeo parados"
            );
        }
        *self.replay.lock() = None;
        self.stats.lock().active = false;
    }

    /// Salva os últimos `seconds` do replay buffer (0 = tudo) num MP4.
    pub(crate) async fn save_replay(
        &self,
        seconds: u32,
        label: &str,
        store: &MediaStore,
        events: &EventSink,
    ) -> Result<MediaFile, MediaError> {
        let (sel, video_fmt, audio_fmt, t0_unix_us, session) = {
            let g = self.replay.lock();
            let r = g.as_ref().ok_or_else(|| {
                MediaError::unavailable(
                    "o replay buffer não está ativo; chame StartVideoClips com replay_seconds > 0",
                )
            })?;
            let video_fmt = r
                .video
                .clone()
                .ok_or_else(|| MediaError::unavailable("o replay buffer ainda está vazio"))?;
            let sel = r
                .ring
                .select(seconds)
                .ok_or_else(|| MediaError::unavailable("o replay buffer ainda está vazio"))?;
            (
                sel,
                video_fmt,
                r.audio.clone(),
                r.t0_unix_us,
                r.session.clone(),
            )
        };
        let audio_fmt = if sel.audio.is_empty() {
            None
        } else {
            audio_fmt
        };
        let has_audio = audio_fmt.is_some();
        let (width, height, fps) = (video_fmt.width, video_fmt.height, video_fmt.fps);
        let start = sel.start;
        let label = label.trim().to_string();
        let label_for_name = (!label.is_empty()).then(|| label.clone());
        let session_for_path = session.clone();
        let store_for_thread = store.clone();
        let (path, duration_hns, size) = run_on_thread("mb-media-replay", move || {
            write_replay_file(
                &store_for_thread,
                session_for_path.as_deref(),
                label_for_name.as_deref(),
                &video_fmt,
                audio_fmt.as_ref(),
                &sel,
            )
        })
        .await??;
        let path_str = path.to_string_lossy().into_owned();
        let duration_ms = duration_hns / 10_000;
        info!(path = %path_str, duration_ms, "replay salvo");
        events.emit(MediaEvent::new(
            kind::REPLAY_SAVED,
            session,
            vec![
                ("path".to_string(), Value::from(path_str.clone())),
                ("duration_ms".to_string(), Value::from(duration_ms)),
                ("width".to_string(), Value::from(width)),
                ("height".to_string(), Value::from(height)),
                ("fps".to_string(), Value::from(fps)),
                ("has_audio".to_string(), Value::from(has_audio)),
                ("size_bytes".to_string(), Value::from(size)),
                ("label".to_string(), Value::from(label)),
            ],
        ));
        Ok(MediaFile {
            path: path_str,
            kind: "replay".to_string(),
            start_us: t0_unix_us + start / 10,
            duration_ms,
            width,
            height,
            size_bytes: size,
            has_audio,
        })
    }
}

/// Grava o trecho do replay num MP4 (thread própria, COM MTA). Devolve (caminho, duração em
/// 100 ns, bytes).
fn write_replay_file(
    store: &MediaStore,
    session: Option<&str>,
    label: Option<&str>,
    video_fmt: &VideoFormat,
    audio_fmt: Option<&AudioFormat>,
    sel: &Selection,
) -> Result<(PathBuf, i64, u64), MediaError> {
    let _com = ComGuard::mta();
    mf::ensure_started()?;
    let path = store
        .new_file_path(session, MediaKind::Replay, "mp4", label)
        .map_err(|e| MediaError::failed(format!("pasta de mídia: {e}")))?;
    match mf::write_mp4(
        &path, video_fmt, audio_fmt, &sel.video, &sel.audio, sel.start,
    ) {
        Ok(duration) => {
            let size = std::fs::metadata(&path).map(|m| m.len()).unwrap_or(0);
            // Retenção (pode apagar arquivos antigos): fora das threads do runtime.
            store.file_added(size);
            Ok((path, duration, size))
        }
        Err(e) => {
            let _ = std::fs::remove_file(&path);
            Err(e)
        }
    }
}

async fn stop_session(mut s: Session) {
    s.stop.store(true, Ordering::Release);
    if let Some(t) = s.thread.take() {
        let join = tokio::task::spawn_blocking(move || {
            let _ = t.join();
        });
        if tokio::time::timeout(Duration::from_secs(15), join)
            .await
            .is_err()
        {
            warn!("a thread de vídeo não terminou em 15 s; seguindo sem esperar");
        }
    }
}

fn hns_since(t0: Instant, now: Instant) -> i64 {
    (now.saturating_duration_since(t0).as_nanos() / 100) as i64
}

// ---------------------------------------------------------------------------------------------
// Áudio do jogo para o vídeo
// ---------------------------------------------------------------------------------------------

enum AudioMsg {
    Pcm { time: i64, samples: Vec<i16> },
    Error(String),
}

/// Thread do process loopback; para e é aguardada no `Drop`.
struct AudioThread {
    stop: Arc<AtomicBool>,
    rx: Receiver<AudioMsg>,
    thread: Option<JoinHandle<()>>,
}

impl Drop for AudioThread {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Release);
        if let Some(t) = self.thread.take() {
            let _ = t.join();
        }
    }
}

fn spawn_audio(pid: u32, t0: Instant) -> Result<AudioThread, MediaError> {
    let stop = Arc::new(AtomicBool::new(false));
    let (tx, rx) = mpsc::channel::<AudioMsg>();
    let (ready_tx, ready_rx) = mpsc::channel::<Result<(), MediaError>>();
    let stop2 = stop.clone();
    let thread = std::thread::Builder::new()
        .name("mb-media-video-audio".into())
        .spawn(move || audio_worker(pid, t0, stop2, tx, ready_tx))
        .map_err(|e| {
            MediaError::failed(format!("não foi possível criar a thread de áudio: {e}"))
        })?;
    match ready_rx.recv_timeout(Duration::from_secs(10)) {
        Ok(Ok(())) => Ok(AudioThread {
            stop,
            rx,
            thread: Some(thread),
        }),
        Ok(Err(e)) => {
            stop.store(true, Ordering::Release);
            let _ = thread.join();
            Err(e)
        }
        Err(_) => {
            // Não espera a thread (pode estar presa na ativação); ela termina sozinha.
            stop.store(true, Ordering::Release);
            Err(MediaError::failed("timeout ao abrir o áudio do jogo"))
        }
    }
}

fn audio_worker(
    pid: u32,
    t0: Instant,
    stop: Arc<AtomicBool>,
    tx: mpsc::Sender<AudioMsg>,
    ready: mpsc::Sender<Result<(), MediaError>>,
) {
    let _com = ComGuard::mta();
    let mut src = match PcmSource::open(PcmKind::Process(pid)) {
        Ok(s) => s,
        Err(e) => {
            let _ = ready.send(Err(e));
            return;
        }
    };
    if src.sample_rate != AUDIO_RATE || src.channels != AUDIO_CHANNELS {
        let _ = ready.send(Err(MediaError::Unsupported(format!(
            "formato do process loopback inesperado ({} Hz, {} canais)",
            src.sample_rate, src.channels
        ))));
        return;
    }
    let _ = ready.send(Ok(()));
    let rate = AUDIO_RATE as i64;
    let ch = AUDIO_CHANNELS as usize;
    let mut buf: Vec<i16> = Vec::new();
    let mut base: Option<i64> = None;
    let mut frames: i64 = 0;
    while !stop.load(Ordering::Acquire) {
        buf.clear();
        if let Err(e) = src.read(&mut buf) {
            if tx.send(AudioMsg::Error(e.to_string())).is_err() {
                return;
            }
            loop {
                if stop.load(Ordering::Acquire) {
                    return;
                }
                std::thread::sleep(Duration::from_millis(500));
                if src.reopen().is_ok() {
                    break;
                }
            }
            continue;
        }
        let n = (buf.len() / ch) as i64;
        if n == 0 {
            continue;
        }
        let chunk_hns = n * HNS_PER_SEC / rate;
        // Início provável deste pedaço no relógio do vídeo.
        let expected = hns_since(t0, Instant::now()) - chunk_hns;
        let b = *base.get_or_insert(expected);
        let mut time = b + frames * HNS_PER_SEC / rate;
        if time + AUDIO_DRIFT_HNS < expected {
            // Áudio atrasado (relógio do dispositivo mais lento): completa com silêncio.
            let gap = ((expected - time) * rate / HNS_PER_SEC) as usize;
            if tx
                .send(AudioMsg::Pcm {
                    time,
                    samples: vec![0; gap * ch],
                })
                .is_err()
            {
                return;
            }
            frames += gap as i64;
            time = b + frames * HNS_PER_SEC / rate;
        } else if time > expected + AUDIO_DRIFT_HNS {
            // Adiantado: descarta este pedaço para o relógio do vídeo alcançar.
            continue;
        }
        if tx
            .send(AudioMsg::Pcm {
                time,
                samples: buf.clone(),
            })
            .is_err()
        {
            return;
        }
        frames += n;
    }
}

// ---------------------------------------------------------------------------------------------
// Pipeline
// ---------------------------------------------------------------------------------------------

fn worker(ctx: WorkerCtx, ready_tx: oneshot::Sender<Result<(), MediaError>>) {
    // Declarado primeiro: COM é desinicializado só depois de todos os objetos WGC/MF.
    let _com = ComGuard::mta();
    let mut pipeline = match Pipeline::new(ctx) {
        Ok(p) => p,
        Err(e) => {
            warn!(error = %e, "falha ao iniciar os clipes de vídeo");
            let _ = ready_tx.send(Err(e));
            return;
        }
    };
    let _ = ready_tx.send(Ok(()));
    let end = pipeline.run();
    pipeline.finish(end);
}

enum End {
    Stop,
    WindowClosed,
    Failed(MediaError),
}

enum FrameOutcome {
    Ready,
    Resize((u32, u32)),
    Failed,
}

struct ClipState {
    writer: Mp4Writer,
    path: PathBuf,
    start: i64,
}

struct Pipeline {
    ctx: WorkerCtx,
    clip_hns: i64,
    bitrate: u32,
    grab: Grabber,
    enc: H264Encoder,
    aac: Option<AacEncoder>,
    audio: Option<AudioThread>,
    t0: Instant,
    out_w: u32,
    out_h: u32,
    scaler: Scaler,
    scaled: Vec<u8>,
    nv12: Vec<u8>,
    have_frame: bool,
    pending_resize: Option<((u32, u32), Instant)>,
    video_fmt: Option<VideoFormat>,
    clip: Option<ClipState>,
    clip_failures: u32,
    queue_video: VecDeque<EncodedSample>,
    queue_audio: VecDeque<EncodedSample>,
    no_output_frames: u32,
}

impl Pipeline {
    fn new(ctx: WorkerCtx) -> Result<Self, MediaError> {
        ctx.store.ensure_ready();
        mf::ensure_started()?;
        let settings = ctx.settings;
        let bitrate = settings.bitrate_kbps.saturating_mul(1000);
        let grab = Grabber::new(&ctx.target)?;
        let (sw, sh) = grab.size();
        let (out_w, out_h) = video_size(sw, sh, settings.max_w, settings.max_h);
        let enc = match H264Encoder::new(out_w, out_h, settings.fps, bitrate, true) {
            Ok(e) => e,
            Err(e) => {
                grab.close();
                return Err(e);
            }
        };
        let t0 = Instant::now();
        let t0_unix_us = now_unix_us();

        let (aac, audio) = if settings.include_audio {
            match ctx.target.pid() {
                Some(pid) => match AacEncoder::new(AUDIO_RATE, AUDIO_CHANNELS as u32) {
                    Ok(a) => match spawn_audio(pid, t0) {
                        Ok(th) => (Some(a), Some(th)),
                        Err(e) => {
                            warn!(error = %e, "vídeo sem áudio: process loopback indisponível");
                            ctx.events.error(
                                TOOL,
                                ctx.session.clone(),
                                format!("vídeo sem áudio do jogo: {e}"),
                            );
                            (None, None)
                        }
                    },
                    Err(e) => {
                        warn!(error = %e, "vídeo sem áudio: encoder AAC indisponível");
                        ctx.events.error(
                            TOOL,
                            ctx.session.clone(),
                            format!("vídeo sem áudio (encoder AAC): {e}"),
                        );
                        (None, None)
                    }
                },
                None => {
                    info!("alvo sem processo (monitor): vídeo sem áudio");
                    (None, None)
                }
            }
        } else {
            (None, None)
        };

        if settings.replay_seconds > 0 {
            *ctx.replay.lock() = Some(ReplayState {
                ring: ReplayRing::new(settings.replay_seconds, REPLAY_MAX_BYTES),
                video: None,
                audio: aac.as_ref().map(|a| a.format.clone()),
                t0_unix_us,
                session: ctx.session.clone(),
            });
        }
        {
            let mut st = ctx.stats.lock();
            st.active = true;
            st.target = ctx.target.describe();
            st.width = out_w;
            st.height = out_h;
            st.fps = settings.fps;
            st.encoder = enc.name().to_string();
            st.has_audio = aac.is_some();
        }
        Ok(Pipeline {
            clip_hns: settings.clip_seconds as i64 * HNS_PER_SEC,
            bitrate,
            ctx,
            grab,
            enc,
            aac,
            audio,
            t0,
            out_w,
            out_h,
            scaler: Scaler::default(),
            scaled: Vec::new(),
            nv12: Vec::new(),
            have_frame: false,
            pending_resize: None,
            video_fmt: None,
            clip: None,
            clip_failures: 0,
            queue_video: VecDeque::new(),
            queue_audio: VecDeque::new(),
            no_output_frames: 0,
        })
    }

    fn run(&mut self) -> End {
        let fps = self.ctx.settings.fps.max(1);
        let interval = Duration::from_secs_f64(1.0 / fps as f64);
        let mut next_tick = Instant::now();
        let mut last_alive_check = Instant::now();
        loop {
            if self.ctx.stop.load(Ordering::Acquire) {
                return End::Stop;
            }
            if last_alive_check.elapsed() >= Duration::from_millis(500) {
                last_alive_check = Instant::now();
                if !self.grab.window_alive() {
                    return End::WindowClosed;
                }
            }
            if self.grab.poll() || self.grab.has_frame() {
                self.on_new_frame();
            }
            self.pump_audio();

            let now = Instant::now();
            let step = if now >= next_tick {
                next_tick += interval;
                if next_tick + interval < now {
                    next_tick = now + interval;
                }
                if self.have_frame {
                    self.encode_tick(now)
                } else {
                    Ok(())
                }
            } else {
                self.poll_encoder()
            };
            if let Err(e) = step {
                if self.enc.hardware {
                    warn!(error = %e, encoder = %self.enc.name(), "encoder de hardware falhou; usando o de software");
                    if let Err(e2) = self.restart(self.out_w, self.out_h, false) {
                        return End::Failed(e2);
                    }
                } else {
                    return End::Failed(e);
                }
            }

            if let Err(e) = self.flush_clips(false) {
                debug!(error = %e, "falha na fila dos clipes");
            }

            if let Some(((w, h), since)) = self.pending_resize {
                if since.elapsed() >= RESIZE_DEBOUNCE {
                    self.pending_resize = None;
                    if let Err(e) = self.restart(w, h, true) {
                        return End::Failed(e);
                    }
                }
            }

            let wait = next_tick
                .saturating_duration_since(Instant::now())
                .min(Duration::from_millis(5));
            if !wait.is_zero() {
                std::thread::sleep(wait);
            }
        }
    }

    /// Converte o quadro guardado para NV12 (ou detecta redimensionamento) e o libera.
    fn on_new_frame(&mut self) {
        let (max_w, max_h) = (self.ctx.settings.max_w, self.ctx.settings.max_h);
        let (ow, oh) = (self.out_w, self.out_h);
        let scaler = &mut self.scaler;
        let scaled = &mut self.scaled;
        let nv12 = &mut self.nv12;
        let result = self.grab.with_frame(|src, cw, ch, pitch| {
            let want = video_size(cw, ch, max_w, max_h);
            if want != (ow, oh) {
                return FrameOutcome::Resize(want);
            }
            if !scaler.scale(src, cw, ch, pitch, ow, oh, scaled) {
                return FrameOutcome::Failed;
            }
            if !bgra_to_nv12(scaled, ow, oh, ow as usize * 4, nv12) {
                return FrameOutcome::Failed;
            }
            FrameOutcome::Ready
        });
        self.grab.release_frame();
        match result {
            Ok(Some(FrameOutcome::Ready)) => {
                self.have_frame = true;
                self.pending_resize = None;
            }
            Ok(Some(FrameOutcome::Resize(want))) => {
                let same = matches!(self.pending_resize, Some((w, _)) if w == want);
                if !same {
                    debug!(w = want.0, h = want.1, "alvo do vídeo mudou de tamanho");
                    self.pending_resize = Some((want, Instant::now()));
                }
            }
            Ok(Some(FrameOutcome::Failed)) | Ok(None) => {}
            Err(e) => debug!(error = %e, "falha ao ler o quadro do vídeo"),
        }
    }

    fn encode_tick(&mut self, now: Instant) -> Result<(), MediaError> {
        let time = hns_since(self.t0, now);
        let mut out = Vec::new();
        self.enc.encode(&self.nv12, time, &mut out)?;
        if out.is_empty() {
            self.no_output_frames += 1;
            let limit = self.ctx.settings.fps.max(1) * 3;
            if self.enc.hardware && self.no_output_frames > limit {
                return Err(MediaError::failed(
                    "o encoder de hardware não produziu quadros em 3 s",
                ));
            }
        } else {
            self.no_output_frames = 0;
        }
        for s in out {
            self.on_video_sample(s);
        }
        Ok(())
    }

    fn poll_encoder(&mut self) -> Result<(), MediaError> {
        let mut out = Vec::new();
        self.enc.poll(&mut out)?;
        if !out.is_empty() {
            self.no_output_frames = 0;
        }
        for s in out {
            self.on_video_sample(s);
        }
        Ok(())
    }

    fn on_video_sample(&mut self, s: EncodedSample) {
        if self.video_fmt.is_none() {
            if !s.keyframe {
                return;
            }
            let seq = self
                .enc
                .sequence_header()
                .filter(|h| !h.is_empty())
                .or_else(|| annexb_sequence_header(&s.data));
            let Some(seq_header) = seq else {
                debug!("keyframe sem SPS/PPS; aguardando o próximo");
                return;
            };
            let fmt = VideoFormat {
                width: self.out_w,
                height: self.out_h,
                fps: self.ctx.settings.fps,
                bitrate: self.bitrate,
                seq_header,
            };
            if let Some(r) = self.ctx.replay.lock().as_mut() {
                r.video = Some(fmt.clone());
            }
            self.video_fmt = Some(fmt);
        }
        if let Some(r) = self.ctx.replay.lock().as_mut() {
            r.ring.push_video(s.clone());
        }
        if self.clip_hns > 0 {
            self.queue_video.push_back(s);
        }
    }

    fn pump_audio(&mut self) {
        let mut msgs = Vec::new();
        let mut disconnected = false;
        if let Some(a) = self.audio.as_ref() {
            loop {
                match a.rx.try_recv() {
                    Ok(m) => msgs.push(m),
                    Err(TryRecvError::Empty) => break,
                    Err(TryRecvError::Disconnected) => {
                        disconnected = true;
                        break;
                    }
                }
            }
        }
        if disconnected {
            self.audio = None;
        }
        for m in msgs {
            match m {
                AudioMsg::Pcm { time, samples } => {
                    let Some(aac) = self.aac.as_mut() else {
                        continue;
                    };
                    let mut out = Vec::new();
                    if let Err(e) = aac.encode(&samples, time, &mut out) {
                        warn!(error = %e, "encoder AAC falhou; o vídeo segue sem áudio");
                        self.ctx.events.error(
                            TOOL,
                            self.ctx.session.clone(),
                            format!("áudio do vídeo desativado: {e}"),
                        );
                        self.aac = None;
                        self.audio = None;
                        return;
                    }
                    for s in out {
                        self.on_audio_sample(s);
                    }
                }
                AudioMsg::Error(msg) => {
                    warn!(%msg, "áudio do jogo interrompido; tentando reabrir");
                    self.ctx.events.error(
                        TOOL,
                        self.ctx.session.clone(),
                        format!("áudio do jogo interrompido: {msg}"),
                    );
                }
            }
        }
    }

    fn on_audio_sample(&mut self, s: EncodedSample) {
        if let Some(r) = self.ctx.replay.lock().as_mut() {
            r.ring.push_audio(s.clone());
        }
        if self.clip_hns > 0 && self.video_fmt.is_some() {
            self.queue_audio.push_back(s);
        }
    }

    /// Escreve na fila dos clipes o que já passou do horizonte (tudo, se `final`).
    fn flush_clips(&mut self, final_flush: bool) -> Result<(), MediaError> {
        if self.clip_hns <= 0 {
            return Ok(());
        }
        let Some(vf) = self.video_fmt.clone() else {
            self.queue_audio.clear();
            return Ok(());
        };
        let horizon = if final_flush {
            i64::MAX
        } else {
            match self.queue_video.back() {
                Some(b) => b.time - CLIP_HORIZON_HNS,
                None => return Ok(()),
            }
        };
        while self.queue_video.front().is_some_and(|f| f.time <= horizon) {
            let Some(s) = self.queue_video.pop_front() else {
                break;
            };
            let rotate = match &self.clip {
                Some(c) => should_rotate(c.start, &s, self.clip_hns),
                None => true,
            };
            if rotate {
                if !s.keyframe {
                    // Sem clipe aberto: espera o próximo keyframe.
                    continue;
                }
                if self.clip.is_some() {
                    self.write_audio_until(s.time);
                    self.close_clip();
                }
                self.open_clip(&vf, s.time);
            }
            self.write_audio_until(s.time);
            let failed = match self.clip.as_mut() {
                Some(c) => c.writer.write_video(&s).err(),
                None => None,
            };
            if let Some(e) = failed {
                self.abort_clip(e);
            }
        }
        if final_flush {
            self.write_audio_until(i64::MAX);
        }
        Ok(())
    }

    fn write_audio_until(&mut self, t: i64) {
        while self.queue_audio.front().is_some_and(|a| a.time < t) {
            let Some(a) = self.queue_audio.pop_front() else {
                break;
            };
            if let Some(c) = self.clip.as_mut() {
                if a.time >= c.start {
                    if let Err(e) = c.writer.write_audio(&a) {
                        debug!(error = %e, "falha ao escrever áudio no clipe");
                    }
                }
            }
        }
    }

    fn clip_error(&mut self, message: String) {
        self.clip_failures += 1;
        if self.clip_failures == 1 || self.clip_failures % 10 == 0 {
            warn!(%message, "clipe de vídeo");
            self.ctx
                .events
                .error(TOOL, self.ctx.session.clone(), message);
        }
    }

    fn open_clip(&mut self, vf: &VideoFormat, start: i64) {
        let path = match self.ctx.store.new_file_path(
            self.ctx.session.as_deref(),
            MediaKind::Video,
            "mp4",
            None,
        ) {
            Ok(p) => p,
            Err(e) => {
                self.clip_error(format!("pasta de mídia: {e}"));
                return;
            }
        };
        let af = self.aac.as_ref().map(|a| a.format.clone());
        match Mp4Writer::create(&path, vf, af.as_ref(), start) {
            Ok(writer) => {
                self.clip = Some(ClipState {
                    writer,
                    path,
                    start,
                });
                self.clip_failures = 0;
            }
            Err(e) => {
                let _ = std::fs::remove_file(&path);
                self.clip_error(format!("não foi possível criar o MP4: {e}"));
            }
        }
    }

    fn abort_clip(&mut self, e: MediaError) {
        if let Some(c) = self.clip.take() {
            let path = c.path.clone();
            drop(c);
            let _ = std::fs::remove_file(&path);
        }
        self.clip_error(format!("falha ao gravar o clipe: {e}"));
    }

    /// Finaliza o clipe atual e emite `media.video_clip`.
    fn close_clip(&mut self) {
        let Some(c) = self.clip.take() else {
            return;
        };
        let ClipState { writer, path, .. } = c;
        let has_audio = writer.has_audio();
        let frames = writer.video_samples();
        match writer.finish() {
            Ok(duration_hns) if frames > 0 => {
                let size = std::fs::metadata(&path).map(|m| m.len()).unwrap_or(0);
                self.ctx.store.file_added(size);
                self.ctx.stats.lock().clips_written += 1;
                let path_str = path.to_string_lossy().into_owned();
                let duration_ms = duration_hns / 10_000;
                debug!(path = %path_str, duration_ms, "clipe de vídeo salvo");
                self.ctx.events.emit(MediaEvent::new(
                    kind::VIDEO_CLIP,
                    self.ctx.session.clone(),
                    vec![
                        ("path".to_string(), Value::from(path_str)),
                        ("duration_ms".to_string(), Value::from(duration_ms)),
                        ("width".to_string(), Value::from(self.out_w)),
                        ("height".to_string(), Value::from(self.out_h)),
                        ("fps".to_string(), Value::from(self.ctx.settings.fps)),
                        ("has_audio".to_string(), Value::from(has_audio)),
                        ("size_bytes".to_string(), Value::from(size)),
                    ],
                ));
            }
            Ok(_) => {
                let _ = std::fs::remove_file(&path);
            }
            Err(e) => {
                let _ = std::fs::remove_file(&path);
                self.clip_error(format!("falha ao finalizar o MP4: {e}"));
            }
        }
    }

    /// Recria o encoder (tamanho novo ou troca hardware → software).
    fn restart(&mut self, w: u32, h: u32, allow_hardware: bool) -> Result<(), MediaError> {
        info!(w, h, allow_hardware, "reiniciando o pipeline de vídeo");
        let _ = self.flush_clips(true);
        self.close_clip();
        self.queue_video.clear();
        self.queue_audio.clear();
        let fps = self.ctx.settings.fps;
        self.enc = H264Encoder::new(w, h, fps, self.bitrate, allow_hardware)?;
        if (w, h) != (self.out_w, self.out_h) {
            self.nv12.clear();
            self.have_frame = false;
        }
        self.out_w = w;
        self.out_h = h;
        self.video_fmt = None;
        self.no_output_frames = 0;
        if let Some(r) = self.ctx.replay.lock().as_mut() {
            r.ring.clear();
            r.video = None;
        }
        let mut st = self.ctx.stats.lock();
        st.width = w;
        st.height = h;
        st.encoder = self.enc.name().to_string();
        Ok(())
    }

    fn finish(mut self, end: End) {
        if let Err(e) = self.flush_clips(true) {
            debug!(error = %e, "falha ao esvaziar a fila dos clipes");
        }
        self.close_clip();
        self.audio = None;
        match end {
            End::Stop => {}
            End::WindowClosed => {
                let msg = "a janela capturada foi fechada; clipes de vídeo encerrados (o replay \
                           buffer continua disponível)";
                info!("{msg}");
                self.ctx.events.error(TOOL, self.ctx.session.clone(), msg);
            }
            End::Failed(e) => {
                warn!(error = %e, "pipeline de vídeo encerrado por erro");
                self.ctx.events.error(
                    TOOL,
                    self.ctx.session.clone(),
                    format!("pipeline de vídeo encerrado: {e}"),
                );
            }
        }
        self.ctx.stats.lock().active = false;
        self.grab.close();
    }
}
