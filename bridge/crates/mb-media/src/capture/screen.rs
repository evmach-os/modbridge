//! Captura de tela com Windows Graphics Capture → `Local\ModBridge.Frames` (CONTRACTS §8.1).
//!
//! Cada sessão de captura roda numa thread dedicada (COM MTA) que é dona de todos os objetos
//! Direct3D/WinRT. A thread consulta o frame pool (`CreateFreeThreaded` + `TryGetNextFrame`),
//! guarda só o quadro mais recente, copia-o para uma textura *staging*, reduz na CPU para no
//! máximo `max_width` x `max_height` e publica no mapeamento respeitando o `fps` pedido.
//! Com `on_demand = true` só publica quando [`ScreenManager::capture_frame`] pede.

use std::sync::Arc;
use std::sync::mpsc::{self, RecvTimeoutError, TryRecvError};
use std::thread::JoinHandle;
use std::time::{Duration, Instant};

use mb_proto::v1::StartScreenCaptureRequest;
use parking_lot::Mutex;
use tokio::sync::{oneshot, watch};
use tracing::{debug, info, warn};
use windows::Graphics::Capture::{
    Direct3D11CaptureFrame, Direct3D11CaptureFramePool, GraphicsCaptureItem, GraphicsCaptureSession,
};
use windows::Graphics::DirectX::Direct3D11::IDirect3DDevice;
use windows::Graphics::DirectX::DirectXPixelFormat;
use windows::Graphics::SizeInt32;
use windows::Win32::Foundation::HMODULE;
use windows::Win32::Graphics::Direct3D::{D3D_DRIVER_TYPE_HARDWARE, D3D_DRIVER_TYPE_WARP};
use windows::Win32::Graphics::Direct3D11::{
    D3D11_CPU_ACCESS_READ, D3D11_CREATE_DEVICE_BGRA_SUPPORT, D3D11_MAP_READ,
    D3D11_MAPPED_SUBRESOURCE, D3D11_SDK_VERSION, D3D11_TEXTURE2D_DESC, D3D11_USAGE_STAGING,
    D3D11CreateDevice, ID3D11Device, ID3D11DeviceContext, ID3D11Texture2D,
};
use windows::Win32::Graphics::Dxgi::Common::DXGI_SAMPLE_DESC;
use windows::Win32::Graphics::Dxgi::{IDXGIAdapter, IDXGIDevice};
use windows::Win32::System::WinRT::Direct3D11::{
    CreateDirect3D11DeviceFromDXGIDevice, IDirect3DDxgiInterfaceAccess,
};
use windows::Win32::System::WinRT::Graphics::Capture::IGraphicsCaptureItemInterop;
use windows::core::Interface;

use super::grab::RawFrame;
use super::scale::{Scaler, fit_bytes, fit_within};
use crate::MediaError;
use crate::shm::{FRAMES_MAPPING, FrameWriter, PublishedFrame};
use crate::util::{ComGuard, now_unix_us};
use crate::win;

/// Resolução máxima padrão.
pub(crate) const DEFAULT_MAX_W: u32 = 1280;
pub(crate) const DEFAULT_MAX_H: u32 = 720;
/// Taxa padrão de quadros publicados.
pub(crate) const DEFAULT_FPS: u32 = 30;
const MAX_DIM: u32 = 7680;
const MIN_DIM: u32 = 16;
const MAX_FPS: u32 = 240;
/// Intervalo de consulta do frame pool / comandos.
const POLL: Duration = Duration::from_millis(4);
pub(crate) const PIXEL_FORMAT: DirectXPixelFormat = DirectXPixelFormat::B8G8R8A8UIntNormalized;

/// Estado observável da captura (para `MediaStatus`).
#[derive(Debug, Clone, Default)]
pub(crate) struct ScreenStats {
    pub active: bool,
    pub target: String,
    pub width: u32,
    pub height: u32,
    pub fps: f64,
    pub frames_written: u64,
    /// Último erro (processamento de quadro ou motivo do fim da captura), para logs/diagnóstico.
    #[allow(dead_code)]
    pub last_error: Option<String>,
}

/// Parâmetros validados da requisição.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) struct Settings {
    pub max_w: u32,
    pub max_h: u32,
    pub fps: u32,
    pub on_demand: bool,
}

impl Settings {
    /// Ambos 0 → 1280x720; só um 0 → aquele lado fica livre (até 7680).
    pub(crate) fn from_request(req: &StartScreenCaptureRequest) -> Result<Self, MediaError> {
        let (max_w, max_h) = match (req.max_width, req.max_height) {
            (0, 0) => (DEFAULT_MAX_W, DEFAULT_MAX_H),
            (0, h) => (MAX_DIM, h),
            (w, 0) => (w, MAX_DIM),
            (w, h) => (w, h),
        };
        for (v, name) in [(max_w, "max_width"), (max_h, "max_height")] {
            if !(MIN_DIM..=MAX_DIM).contains(&v) {
                return Err(MediaError::invalid(format!(
                    "{name} deve estar entre {MIN_DIM} e {MAX_DIM} (recebido {v})"
                )));
            }
        }
        let fps = if req.fps == 0 { DEFAULT_FPS } else { req.fps };
        if fps > MAX_FPS {
            return Err(MediaError::invalid(format!(
                "fps deve estar entre 1 e {MAX_FPS} (recebido {fps})"
            )));
        }
        Ok(Settings {
            max_w,
            max_h,
            fps,
            on_demand: req.on_demand,
        })
    }

    /// Tamanho de slot para um alvo de `w` x `h`: o quadro reduzido dele (o writer garante o
    /// mínimo de 1280*720*4). Se o alvo crescer depois, os quadros são reduzidos para caber.
    fn slot_size_for(&self, w: u32, h: u32) -> u32 {
        let (tw, th) = fit_within(w.max(1), h.max(1), self.max_w, self.max_h);
        let bytes = tw as u64 * th as u64 * 4;
        bytes.min(u32::MAX as u64 / 4) as u32
    }
}

/// Alvo resolvido.
#[derive(Debug, Clone)]
pub(crate) enum Target {
    Window {
        hwnd: isize,
        pid: u32,
        title: String,
    },
    Monitor {
        index: u32,
        handle: isize,
        width: i32,
        height: i32,
    },
}

impl Target {
    /// Processo dono da janela (alvos de monitor não têm processo).
    pub(crate) fn pid(&self) -> Option<u32> {
        match self {
            Target::Window { pid, .. } if *pid > 0 => Some(*pid),
            _ => None,
        }
    }

    /// Mesmo alvo (mesma janela ou mesmo monitor)?
    pub(crate) fn same_as(&self, other: &Target) -> bool {
        match (self, other) {
            (Target::Window { hwnd: a, .. }, Target::Window { hwnd: b, .. }) => a == b,
            (Target::Monitor { handle: a, .. }, Target::Monitor { handle: b, .. }) => a == b,
            _ => false,
        }
    }

    pub(crate) fn describe(&self) -> String {
        match self {
            Target::Window { pid, title, .. } => format!("janela \"{title}\" (pid {pid})"),
            Target::Monitor {
                index,
                width,
                height,
                ..
            } => format!("monitor {index} ({width}x{height})"),
        }
    }
}

fn window_target(w: win::WindowInfo) -> Target {
    Target::Window {
        hwnd: w.hwnd,
        pid: w.pid,
        title: w.title,
    }
}

/// Ordem: processo da sessão (`target_pid`) → `process_id` → `window_title` → `monitor_index`.
pub(crate) fn resolve_target(
    req: &StartScreenCaptureRequest,
    target_pid: Option<u32>,
) -> Result<Target, MediaError> {
    if let Some(pid) = target_pid.filter(|p| *p > 0) {
        return win::find_main_window(pid)
            .map(window_target)
            .ok_or_else(|| {
                MediaError::unavailable(format!(
                    "o processo {pid} da sessão \"{}\" não tem janela visível",
                    req.session
                ))
            });
    }
    if !req.session.trim().is_empty() {
        warn!(
            session = %req.session,
            "a sessão não informou o processo do jogo; usando os outros critérios de alvo"
        );
    }
    if req.process_id > 0 {
        return win::find_main_window(req.process_id)
            .map(window_target)
            .ok_or_else(|| {
                MediaError::invalid(format!(
                    "o processo {} não tem janela visível",
                    req.process_id
                ))
            });
    }
    if !req.window_title.trim().is_empty() {
        return win::find_window_by_title(&req.window_title)
            .map(window_target)
            .ok_or_else(|| {
                MediaError::invalid(format!(
                    "nenhuma janela visível com título contendo \"{}\"",
                    req.window_title.trim()
                ))
            });
    }
    let monitors = win::monitors();
    let m = monitors.get(req.monitor_index as usize).ok_or_else(|| {
        MediaError::invalid(format!(
            "monitor_index {} inexistente ({} monitor(es); 0 = primário)",
            req.monitor_index,
            monitors.len()
        ))
    })?;
    Ok(Target::Monitor {
        index: req.monitor_index,
        handle: m.handle,
        width: m.width(),
        height: m.height(),
    })
}

/// `true` se o sistema suporta Windows Graphics Capture.
pub(crate) fn is_supported() -> bool {
    let probe = std::thread::Builder::new()
        .name("mb-media-wgc-probe".into())
        .spawn(|| {
            let _com = ComGuard::mta();
            GraphicsCaptureSession::IsSupported().unwrap_or(false)
        });
    match probe {
        Ok(handle) => handle.join().unwrap_or(false),
        Err(_) => false,
    }
}

enum Cmd {
    Stop,
    Frame(oneshot::Sender<Result<PublishedFrame, MediaError>>),
    /// Cópia do último quadro publicado (para `CaptureScreenshot` no mesmo alvo).
    Snapshot(oneshot::Sender<Option<ScreenSnapshot>>),
}

/// Último quadro publicado (já reduzido) e o tamanho do conteúdo de origem.
#[derive(Debug, Clone)]
pub(crate) struct ScreenSnapshot {
    pub frame: RawFrame,
    pub source_w: u32,
    pub source_h: u32,
}

struct Session {
    cmd: mpsc::Sender<Cmd>,
    thread: Option<JoinHandle<()>>,
    frames: watch::Receiver<PublishedFrame>,
    on_demand: bool,
}

/// Dono da sessão de captura de tela (no máximo uma por vez).
pub(crate) struct ScreenManager {
    session: tokio::sync::Mutex<Option<Session>>,
    stats: Arc<Mutex<ScreenStats>>,
    /// Alvo da captura em andamento (para as ferramentas de print/vídeo).
    active_target: Mutex<Option<Target>>,
}

impl ScreenManager {
    pub(crate) fn new() -> Self {
        ScreenManager {
            session: tokio::sync::Mutex::new(None),
            stats: Arc::new(Mutex::new(ScreenStats::default())),
            active_target: Mutex::new(None),
        }
    }

    /// Alvo da captura de tela ativa, se houver.
    pub(crate) fn active_target(&self) -> Option<Target> {
        if !self.stats.lock().active {
            return None;
        }
        self.active_target.lock().clone()
    }

    /// Último quadro publicado pela captura ativa (`None` sem captura ou sem quadro ainda).
    pub(crate) async fn snapshot(&self) -> Option<ScreenSnapshot> {
        let cmd = {
            let g = self.session.lock().await;
            g.as_ref()?.cmd.clone()
        };
        let (tx, rx) = oneshot::channel();
        cmd.send(Cmd::Snapshot(tx)).ok()?;
        match tokio::time::timeout(Duration::from_secs(1), rx).await {
            Ok(Ok(snap)) => snap,
            _ => None,
        }
    }

    pub(crate) fn stats(&self) -> ScreenStats {
        self.stats.lock().clone()
    }

    /// Inicia (ou reinicia) a captura.
    pub(crate) async fn start(
        &self,
        req: StartScreenCaptureRequest,
        target_pid: Option<u32>,
    ) -> Result<(), MediaError> {
        let settings = Settings::from_request(&req)?;
        let mut guard = self.session.lock().await;
        if let Some(old) = guard.take() {
            stop_session(old).await;
        }
        let target =
            tokio::task::spawn_blocking(move || resolve_target(&req, target_pid)).await??;
        let description = target.describe();
        *self.active_target.lock() = None;
        let target_copy = target.clone();
        *self.stats.lock() = ScreenStats {
            target: description.clone(),
            ..Default::default()
        };

        let (cmd_tx, cmd_rx) = mpsc::channel::<Cmd>();
        let (frame_tx, frame_rx) = watch::channel(PublishedFrame::default());
        let (ready_tx, ready_rx) = oneshot::channel::<Result<(), MediaError>>();
        let stats = self.stats.clone();
        let thread = std::thread::Builder::new()
            .name("mb-media-screen".into())
            .spawn(move || worker(target, settings, cmd_rx, frame_tx, ready_tx, stats))
            .map_err(|e| {
                MediaError::failed(format!("não foi possível criar a thread de captura: {e}"))
            })?;
        let session = Session {
            cmd: cmd_tx,
            thread: Some(thread),
            frames: frame_rx,
            on_demand: settings.on_demand,
        };
        match tokio::time::timeout(Duration::from_secs(10), ready_rx).await {
            Ok(Ok(Ok(()))) => {
                info!(
                    target = %description,
                    max_w = settings.max_w,
                    max_h = settings.max_h,
                    fps = settings.fps,
                    on_demand = settings.on_demand,
                    "captura de tela iniciada"
                );
                *guard = Some(session);
                *self.active_target.lock() = Some(target_copy);
                Ok(())
            }
            Ok(Ok(Err(e))) => {
                stop_session(session).await;
                Err(e)
            }
            Ok(Err(_)) => {
                stop_session(session).await;
                Err(MediaError::failed(
                    "a thread de captura terminou durante a inicialização",
                ))
            }
            Err(_) => {
                stop_session(session).await;
                Err(MediaError::failed("timeout ao iniciar a captura de tela"))
            }
        }
    }

    /// Para a captura (idempotente).
    pub(crate) async fn stop(&self) {
        let old = self.session.lock().await.take();
        *self.active_target.lock() = None;
        if let Some(s) = old {
            stop_session(s).await;
            info!("captura de tela parada");
        }
        let mut st = self.stats.lock();
        st.active = false;
        st.fps = 0.0;
    }

    /// Espera o próximo quadro publicado (contínuo) ou pede um (sob demanda).
    pub(crate) async fn capture_frame(
        &self,
        timeout: Duration,
    ) -> Result<PublishedFrame, MediaError> {
        let (cmd, mut frames, on_demand) = {
            let g = self.session.lock().await;
            match g.as_ref() {
                Some(s) => (s.cmd.clone(), s.frames.clone(), s.on_demand),
                None => {
                    return Err(MediaError::unavailable(
                        "a captura de tela não está ativa; chame StartScreenCapture",
                    ));
                }
            }
        };
        if on_demand {
            let (tx, rx) = oneshot::channel();
            cmd.send(Cmd::Frame(tx))
                .map_err(|_| MediaError::unavailable("a captura de tela foi encerrada"))?;
            return match tokio::time::timeout(timeout, rx).await {
                Ok(Ok(result)) => result,
                Ok(Err(_)) => Err(MediaError::unavailable("a captura de tela foi encerrada")),
                Err(_) => Err(MediaError::unavailable(format!(
                    "nenhum quadro capturado em {} ms",
                    timeout.as_millis()
                ))),
            };
        }
        let _ = frames.borrow_and_update();
        let changed = tokio::time::timeout(timeout, frames.changed()).await;
        let latest = *frames.borrow();
        match changed {
            Ok(Ok(())) => Ok(latest),
            // Tela estática (o WGC só entrega quadros quando algo muda): o último quadro publicado
            // continua sendo o estado atual.
            _ if latest.seq > 0 => Ok(latest),
            Ok(Err(_)) => Err(MediaError::unavailable("a captura de tela foi encerrada")),
            Err(_) => Err(MediaError::unavailable(format!(
                "nenhum quadro capturado em {} ms",
                timeout.as_millis()
            ))),
        }
    }
}

async fn stop_session(mut s: Session) {
    let _ = s.cmd.send(Cmd::Stop);
    if let Some(t) = s.thread.take() {
        let join = tokio::task::spawn_blocking(move || {
            let _ = t.join();
        });
        if tokio::time::timeout(Duration::from_secs(5), join)
            .await
            .is_err()
        {
            warn!("a thread de captura de tela não terminou em 5 s; seguindo sem esperar");
        }
    }
}

fn worker(
    target: Target,
    settings: Settings,
    cmd_rx: mpsc::Receiver<Cmd>,
    frame_tx: watch::Sender<PublishedFrame>,
    ready_tx: oneshot::Sender<Result<(), MediaError>>,
    stats: Arc<Mutex<ScreenStats>>,
) {
    // Declarado primeiro: COM é desinicializado só depois de todos os objetos abaixo.
    let _com = ComGuard::mta();
    let mut capture = match Capture::new(&target, settings) {
        Ok(c) => c,
        Err(e) => {
            warn!(error = %e, target = %target.describe(), "falha ao iniciar a captura de tela");
            let _ = ready_tx.send(Err(e));
            return;
        }
    };
    {
        let mut s = stats.lock();
        s.active = true;
        s.target = capture.description.clone();
        s.last_error = None;
    }
    let _ = ready_tx.send(Ok(()));
    let end = capture.run(&cmd_rx, &frame_tx, &stats);
    capture.close();
    let mut s = stats.lock();
    s.active = false;
    s.fps = 0.0;
    if let Some(reason) = end {
        info!(%reason, "captura de tela encerrada");
        s.last_error = Some(reason);
    }
}

pub(crate) fn create_device() -> Result<(ID3D11Device, ID3D11DeviceContext), MediaError> {
    let mut last_err = String::new();
    for driver in [D3D_DRIVER_TYPE_HARDWARE, D3D_DRIVER_TYPE_WARP] {
        let mut device: Option<ID3D11Device> = None;
        let mut context: Option<ID3D11DeviceContext> = None;
        // SAFETY: ponteiros de saída para Options locais; sem adaptador explícito (padrão).
        let r = unsafe {
            D3D11CreateDevice(
                None::<&IDXGIAdapter>,
                driver,
                HMODULE::default(),
                D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                None,
                D3D11_SDK_VERSION,
                Some(&mut device as *mut _),
                None,
                Some(&mut context as *mut _),
            )
        };
        match (r, device, context) {
            (Ok(()), Some(d), Some(c)) => return Ok((d, c)),
            (Err(e), _, _) => last_err = e.to_string(),
            _ => last_err = "D3D11CreateDevice não devolveu o dispositivo".to_string(),
        }
    }
    Err(MediaError::failed(format!(
        "não foi possível criar o dispositivo Direct3D 11: {last_err}"
    )))
}

/// Objetos de uma sessão de captura (vivem só na thread `worker`).
struct Capture {
    device: ID3D11Device,
    context: ID3D11DeviceContext,
    d3d_device: IDirect3DDevice,
    _item: GraphicsCaptureItem,
    pool: Direct3D11CaptureFramePool,
    session: GraphicsCaptureSession,
    last_size: SizeInt32,
    staging: Option<(ID3D11Texture2D, u32, u32)>,
    writer: FrameWriter,
    scaler: Scaler,
    buf: Vec<u8>,
    settings: Settings,
    window: Option<isize>,
    description: String,
    /// (largura, altura) do último quadro publicado e (largura, altura) do conteúdo de origem.
    last_dims: Option<(u32, u32, u32, u32)>,
    last_timestamp_us: i64,
}

impl Capture {
    fn new(target: &Target, settings: Settings) -> Result<Self, MediaError> {
        let (device, context) = create_device()?;
        let dxgi: IDXGIDevice = device.cast()?;
        // SAFETY: `dxgi` é um IDXGIDevice válido do dispositivo recém-criado.
        let inspectable = unsafe { CreateDirect3D11DeviceFromDXGIDevice(&dxgi) }?;
        let d3d_device: IDirect3DDevice = inspectable.cast()?;

        let interop = windows::core::factory::<GraphicsCaptureItem, IGraphicsCaptureItemInterop>()?;
        let (item, window) = match target {
            Target::Window { hwnd, .. } => {
                // SAFETY: HWND de janela existente (resolvida agora há pouco).
                let item = unsafe {
                    interop.CreateForWindow::<GraphicsCaptureItem>(win::hwnd_from(*hwnd))
                }
                .map_err(|e| {
                    MediaError::failed(format!(
                        "não foi possível capturar a janela (elevada ou protegida?): {e}"
                    ))
                })?;
                (item, Some(*hwnd))
            }
            Target::Monitor { handle, .. } => {
                // SAFETY: HMONITOR obtido de EnumDisplayMonitors.
                let item = unsafe {
                    interop.CreateForMonitor::<GraphicsCaptureItem>(win::hmonitor_from(*handle))
                }
                .map_err(|e| {
                    MediaError::failed(format!("não foi possível capturar o monitor: {e}"))
                })?;
                (item, None)
            }
        };
        let size = item.Size()?;
        if size.Width <= 0 || size.Height <= 0 {
            return Err(MediaError::unavailable(
                "o alvo da captura tem tamanho zero (janela minimizada?)",
            ));
        }
        let writer = FrameWriter::create(
            FRAMES_MAPPING,
            settings.slot_size_for(size.Width as u32, size.Height as u32),
        )?;
        let pool =
            Direct3D11CaptureFramePool::CreateFreeThreaded(&d3d_device, PIXEL_FORMAT, 2, size)?;
        let session = pool.CreateCaptureSession(&item)?;
        // Opcionais (Windows 10 2004+/11): sem borda amarela e sem cursor. Erros são ignorados.
        if let Err(e) = session.SetIsBorderRequired(false) {
            debug!(error = %e, "IsBorderRequired indisponível");
        }
        if let Err(e) = session.SetIsCursorCaptureEnabled(false) {
            debug!(error = %e, "IsCursorCaptureEnabled indisponível");
        }
        session.StartCapture()?;
        Ok(Capture {
            device,
            context,
            d3d_device,
            _item: item,
            pool,
            session,
            last_size: size,
            staging: None,
            writer,
            scaler: Scaler::default(),
            buf: Vec::new(),
            settings,
            window,
            description: target.describe(),
            last_dims: None,
            last_timestamp_us: 0,
        })
    }

    /// Cópia do último quadro publicado (`self.buf` guarda o quadro reduzido).
    fn snapshot(&self) -> Option<ScreenSnapshot> {
        let (w, h, sw, sh) = self.last_dims?;
        if self.buf.len() != w as usize * h as usize * 4 {
            return None;
        }
        Some(ScreenSnapshot {
            frame: RawFrame {
                data: self.buf.clone(),
                width: w,
                height: h,
                timestamp_us: self.last_timestamp_us,
            },
            source_w: sw,
            source_h: sh,
        })
    }

    /// Laço principal; devolve o motivo do fim quando não foi um pedido de parada.
    fn run(
        &mut self,
        cmd_rx: &mpsc::Receiver<Cmd>,
        frame_tx: &watch::Sender<PublishedFrame>,
        stats: &Mutex<ScreenStats>,
    ) -> Option<String> {
        let min_interval = Duration::from_secs_f64(1.0 / self.settings.fps.max(1) as f64);
        let mut held: Option<Direct3D11CaptureFrame> = None;
        let mut pending: Vec<oneshot::Sender<Result<PublishedFrame, MediaError>>> = Vec::new();
        let mut last_write: Option<Instant> = None;
        let mut fps_start = Instant::now();
        let mut fps_count = 0u32;
        let mut last_alive_check = Instant::now();
        let mut error_streak = 0u32;

        loop {
            // 1) comandos (a espera aqui é o "tick" do laço)
            match cmd_rx.recv_timeout(POLL) {
                Ok(Cmd::Stop) | Err(RecvTimeoutError::Disconnected) => return None,
                Ok(Cmd::Frame(tx)) => pending.push(tx),
                Ok(Cmd::Snapshot(tx)) => {
                    let _ = tx.send(self.snapshot());
                }
                Err(RecvTimeoutError::Timeout) => {}
            }
            loop {
                match cmd_rx.try_recv() {
                    Ok(Cmd::Stop) | Err(TryRecvError::Disconnected) => return None,
                    Ok(Cmd::Frame(tx)) => pending.push(tx),
                    Ok(Cmd::Snapshot(tx)) => {
                        let _ = tx.send(self.snapshot());
                    }
                    Err(TryRecvError::Empty) => break,
                }
            }

            // 2) a janela ainda existe?
            if let Some(h) = self.window {
                if last_alive_check.elapsed() >= Duration::from_millis(500) {
                    last_alive_check = Instant::now();
                    if !win::is_window_alive(h) {
                        let reason = "a janela capturada foi fechada".to_string();
                        for tx in pending.drain(..) {
                            let _ = tx.send(Err(MediaError::unavailable(reason.clone())));
                        }
                        return Some(reason);
                    }
                }
            }

            // 3) quadros novos: fica só com o mais recente
            loop {
                match self.pool.TryGetNextFrame() {
                    Ok(frame) => {
                        if let Some(old) = held.replace(frame) {
                            let _ = old.Close();
                        }
                    }
                    Err(e) => {
                        // Sem quadro disponível = erro "vazio" (HRESULT 0).
                        if e.code().is_err() {
                            debug!(error = %e, "TryGetNextFrame falhou");
                        }
                        break;
                    }
                }
            }

            // 4) redimensionamento do alvo → recria o pool com o novo tamanho
            if let Some(frame) = held.as_ref() {
                if let Ok(size) = frame.ContentSize() {
                    if size.Width > 0
                        && size.Height > 0
                        && (size.Width != self.last_size.Width
                            || size.Height != self.last_size.Height)
                    {
                        debug!(w = size.Width, h = size.Height, "alvo redimensionado");
                        match self.pool.Recreate(&self.d3d_device, PIXEL_FORMAT, 2, size) {
                            Ok(()) => self.last_size = size,
                            Err(e) => warn!(error = %e, "falha ao recriar o frame pool"),
                        }
                    }
                }
            }

            // 5) publicação
            let due = if self.settings.on_demand {
                !pending.is_empty()
            } else {
                last_write.is_none_or(|t| t.elapsed() >= min_interval)
            };
            if due {
                if let Some(frame) = held.as_ref() {
                    let result = self.process(frame);
                    match &result {
                        Ok(p) => {
                            last_write = Some(Instant::now());
                            fps_count += 1;
                            error_streak = 0;
                            frame_tx.send_replace(*p);
                            let mut s = stats.lock();
                            s.frames_written += 1;
                            s.width = p.width;
                            s.height = p.height;
                            s.last_error = None;
                        }
                        Err(e) => {
                            error_streak += 1;
                            if error_streak == 1 || error_streak % 100 == 0 {
                                warn!(error = %e, "falha ao processar quadro capturado");
                            }
                            stats.lock().last_error = Some(e.to_string());
                        }
                    }
                    for tx in pending.drain(..) {
                        let _ = tx.send(result.clone());
                    }
                    if !self.settings.on_demand {
                        if let Some(f) = held.take() {
                            let _ = f.Close();
                        }
                    }
                }
            }

            // 6) fps medido (janela de 1 s)
            let elapsed = fps_start.elapsed();
            if elapsed >= Duration::from_secs(1) {
                stats.lock().fps = fps_count as f64 / elapsed.as_secs_f64();
                fps_count = 0;
                fps_start = Instant::now();
            }
        }
    }

    fn ensure_staging(
        &mut self,
        desc: &D3D11_TEXTURE2D_DESC,
    ) -> Result<ID3D11Texture2D, MediaError> {
        if let Some((tex, w, h)) = &self.staging {
            if *w == desc.Width && *h == desc.Height {
                return Ok(tex.clone());
            }
        }
        let sdesc = D3D11_TEXTURE2D_DESC {
            Width: desc.Width,
            Height: desc.Height,
            MipLevels: 1,
            ArraySize: 1,
            Format: desc.Format,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            Usage: D3D11_USAGE_STAGING,
            BindFlags: 0,
            CPUAccessFlags: D3D11_CPU_ACCESS_READ.0 as u32,
            MiscFlags: 0,
        };
        let mut tex: Option<ID3D11Texture2D> = None;
        // SAFETY: descrição válida; ponteiro de saída para Option local.
        unsafe {
            self.device
                .CreateTexture2D(&sdesc, None, Some(&mut tex as *mut _))
        }?;
        let tex =
            tex.ok_or_else(|| MediaError::failed("CreateTexture2D não devolveu a textura"))?;
        self.staging = Some((tex.clone(), desc.Width, desc.Height));
        Ok(tex)
    }

    /// Copia o quadro para a CPU, reduz e publica.
    fn process(&mut self, frame: &Direct3D11CaptureFrame) -> Result<PublishedFrame, MediaError> {
        let surface = frame.Surface()?;
        let access: IDirect3DDxgiInterfaceAccess = surface.cast()?;
        // SAFETY: a superfície de um quadro WGC é uma textura D3D11 do nosso dispositivo.
        let texture: ID3D11Texture2D = unsafe { access.GetInterface() }?;
        let mut desc = D3D11_TEXTURE2D_DESC::default();
        // SAFETY: ponteiro para estrutura local.
        unsafe { texture.GetDesc(&mut desc) };
        if desc.Width == 0 || desc.Height == 0 {
            return Err(MediaError::failed("quadro com textura vazia"));
        }
        let content = frame.ContentSize()?;
        let cw = (content.Width.max(1) as u32).min(desc.Width);
        let ch = (content.Height.max(1) as u32).min(desc.Height);

        let staging = self.ensure_staging(&desc)?;
        let mut mapped = D3D11_MAPPED_SUBRESOURCE::default();
        // SAFETY: recursos do mesmo dispositivo, mesmas dimensões e formato; Map/Unmap pareados.
        unsafe {
            self.context.CopyResource(&staging, &texture);
            self.context
                .Map(&staging, 0, D3D11_MAP_READ, 0, Some(&mut mapped as *mut _))?;
        }

        let (tw, th) = fit_within(cw, ch, self.settings.max_w, self.settings.max_h);
        let (tw, th) = fit_bytes(tw, th, self.writer.slot_size() as usize);
        let pitch = mapped.RowPitch as usize;
        let ok = if mapped.pData.is_null() || pitch < cw as usize * 4 {
            false
        } else {
            let len = pitch * (ch as usize - 1) + cw as usize * 4;
            // SAFETY: após Map, pData é legível por RowPitch * Height bytes até o Unmap; `len`
            // não passa disso porque ch <= Height e cw * 4 <= RowPitch.
            let src = unsafe { std::slice::from_raw_parts(mapped.pData as *const u8, len) };
            self.scaler.scale(src, cw, ch, pitch, tw, th, &mut self.buf)
        };
        // SAFETY: par do Map acima.
        unsafe { self.context.Unmap(&staging, 0) };
        if !ok {
            self.last_dims = None;
            return Err(MediaError::failed(format!(
                "não foi possível reduzir o quadro {cw}x{ch} para {tw}x{th}"
            )));
        }
        let ts = now_unix_us();
        self.last_dims = Some((tw, th, cw, ch));
        self.last_timestamp_us = ts;
        self.writer.write_frame(tw, th, tw * 4, &self.buf, ts)
    }

    fn close(self) {
        let _ = self.session.Close();
        let _ = self.pool.Close();
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn settings_defaults_and_limits() {
        let s = Settings::from_request(&StartScreenCaptureRequest::default()).unwrap();
        assert_eq!(
            s,
            Settings {
                max_w: 1280,
                max_h: 720,
                fps: 30,
                on_demand: false
            }
        );
        let req = StartScreenCaptureRequest {
            max_width: 1920,
            ..Default::default()
        };
        let s = Settings::from_request(&req).unwrap();
        assert_eq!((s.max_w, s.max_h), (1920, MAX_DIM));
        let req = StartScreenCaptureRequest {
            fps: 1000,
            ..Default::default()
        };
        assert!(Settings::from_request(&req).is_err());
        let req = StartScreenCaptureRequest {
            max_width: 4,
            max_height: 4,
            ..Default::default()
        };
        assert!(Settings::from_request(&req).is_err());
    }
}
