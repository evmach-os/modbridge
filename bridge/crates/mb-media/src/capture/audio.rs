//! Captura de áudio com WASAPI loopback → `Local\ModBridge.Audio` (CONTRACTS §8.2).
//!
//! * Padrão: loopback do dispositivo de saída padrão (o que se ouve nas caixas/fones), pedindo
//!   f32le estéreo na taxa do mix (com `AUTOCONVERTPCM`); se o driver recusar, usa o formato do
//!   mix (f32 ou s16).
//! * `process_only` com PID: *process loopback* (`ActivateAudioInterfaceAsync` com
//!   `AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK`, Windows 10 2004+), s16le 48 kHz estéreo e
//!   modo por evento. Se falhar, cai para o loopback do dispositivo (com log).
//!
//! Uma thread dedicada (COM MTA) é dona dos objetos WASAPI e escreve no buffer circular.

use std::sync::Arc;
use std::sync::atomic::{AtomicBool, Ordering};
use std::thread::JoinHandle;
use std::time::Duration;

use mb_proto::v1::StartAudioCaptureRequest;
use parking_lot::Mutex;
use tokio::sync::oneshot;
use tracing::{debug, info, warn};
use windows::Win32::Foundation::{CloseHandle, HANDLE};
use windows::Win32::Media::Audio::{
    AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM,
    AUDCLNT_STREAMFLAGS_EVENTCALLBACK, AUDCLNT_STREAMFLAGS_LOOPBACK,
    AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY, AUDIO_DUCKING_OPTIONS_DO_NOT_DUCK_OTHER_STREAMS,
    AUDIOCLIENT_ACTIVATION_PARAMS, AUDIOCLIENT_ACTIVATION_PARAMS_0,
    AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK, AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS,
    ActivateAudioInterfaceAsync, AudioCategory_Communications, AudioClientProperties,
    IAcousticEchoCancellationControl, IActivateAudioInterfaceAsyncOperation,
    IActivateAudioInterfaceCompletionHandler, IActivateAudioInterfaceCompletionHandler_Impl,
    IAudioCaptureClient, IAudioClient, IAudioClient2, IAudioClientDuckingControl, IMMDevice,
    IMMDeviceEnumerator, MMDeviceEnumerator, PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE,
    VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK, WAVEFORMATEX, WAVEFORMATEXTENSIBLE, eConsole, eRender,
};
use windows::Win32::System::Com::StructuredStorage::{PROPVARIANT, PROPVARIANT_0_0};
use windows::Win32::System::Com::{BLOB, CLSCTX_ALL, CoCreateInstance, CoTaskMemFree};
use windows::Win32::System::Threading::{CreateEventW, WaitForSingleObject};
use windows::Win32::System::Variant::VT_BLOB;
use windows::core::{GUID, HRESULT, IUnknown, Interface, PCWSTR};

use crate::MediaError;
use crate::shm::layout::{AUDIO_FORMAT_F32LE, AUDIO_FORMAT_S16LE};
use crate::shm::{AUDIO_MAPPING, AudioWriter};
use crate::util::{ComGuard, now_unix_us};

/// Duração do buffer do cliente WASAPI (100 ns): 200 ms.
const BUFFER_HNS: i64 = 2_000_000;
/// `AUDCLNT_BUFFERFLAGS_SILENT`.
const FLAG_SILENT: u32 = 0x2;
const WAVE_FORMAT_PCM_TAG: u16 = 1;
const WAVE_FORMAT_IEEE_FLOAT_TAG: u16 = 3;
const WAVE_FORMAT_EXTENSIBLE_TAG: u16 = 0xFFFE;
const KSDATAFORMAT_SUBTYPE_PCM: GUID = GUID::from_u128(0x00000001_0000_0010_8000_00aa00389b71);
const KSDATAFORMAT_SUBTYPE_IEEE_FLOAT: GUID =
    GUID::from_u128(0x00000003_0000_0010_8000_00aa00389b71);

/// Estado observável da captura (para `MediaStatus`).
#[derive(Debug, Clone, Default)]
pub(crate) struct AudioStats {
    pub active: bool,
    pub sample_rate: u32,
    pub channels: u16,
    /// "f32le" | "s16le"
    pub format: String,
    pub bytes_written: u64,
    /// "endpoint" ou "process <pid>".
    #[allow(dead_code)]
    pub mode: String,
    #[allow(dead_code)]
    pub last_error: Option<String>,
}

/// Formato efetivo de um stream.
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct StreamInfo {
    pub(crate) sample_rate: u32,
    pub(crate) channels: u16,
    /// AUDIO_FORMAT_F32LE | AUDIO_FORMAT_S16LE
    pub(crate) format: u16,
    pub(crate) mode: String,
}

fn format_name(format: u16) -> &'static str {
    if format == AUDIO_FORMAT_S16LE {
        "s16le"
    } else {
        "f32le"
    }
}

struct Session {
    stop: Arc<AtomicBool>,
    thread: Option<JoinHandle<()>>,
}

impl Drop for Session {
    /// Garante que a thread de áudio termine mesmo se o `Media` for destruído sem `stop`.
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Release);
    }
}

/// Dono da sessão de captura de áudio (no máximo uma por vez).
pub(crate) struct AudioManager {
    session: tokio::sync::Mutex<Option<Session>>,
    stats: Arc<Mutex<AudioStats>>,
}

impl AudioManager {
    pub(crate) fn new() -> Self {
        AudioManager {
            session: tokio::sync::Mutex::new(None),
            stats: Arc::new(Mutex::new(AudioStats::default())),
        }
    }

    pub(crate) fn stats(&self) -> AudioStats {
        self.stats.lock().clone()
    }

    /// Inicia (ou reinicia) a captura.
    pub(crate) async fn start(
        &self,
        req: StartAudioCaptureRequest,
        target_pid: Option<u32>,
    ) -> Result<(), MediaError> {
        let pid = if req.process_id > 0 {
            req.process_id
        } else {
            target_pid.unwrap_or(0)
        };
        if req.process_only && pid == 0 {
            return Err(MediaError::invalid(
                "process_only exige process_id (ou uma sessão com processo conhecido)",
            ));
        }
        let process = if req.process_only { Some(pid) } else { None };

        let mut guard = self.session.lock().await;
        if let Some(old) = guard.take() {
            stop_session(old).await;
        }
        *self.stats.lock() = AudioStats::default();

        let stop = Arc::new(AtomicBool::new(false));
        let (ready_tx, ready_rx) = oneshot::channel::<Result<StreamInfo, MediaError>>();
        let stats = self.stats.clone();
        let stop2 = stop.clone();
        let thread = std::thread::Builder::new()
            .name("mb-media-audio".into())
            .spawn(move || worker(process, stop2, ready_tx, stats))
            .map_err(|e| {
                MediaError::failed(format!("não foi possível criar a thread de áudio: {e}"))
            })?;
        let session = Session {
            stop,
            thread: Some(thread),
        };
        match tokio::time::timeout(Duration::from_secs(10), ready_rx).await {
            Ok(Ok(Ok(info))) => {
                info!(
                    sample_rate = info.sample_rate,
                    channels = info.channels,
                    audio_format = format_name(info.format),
                    mode = %info.mode,
                    "captura de áudio iniciada"
                );
                *guard = Some(session);
                Ok(())
            }
            Ok(Ok(Err(e))) => {
                stop_session(session).await;
                Err(e)
            }
            Ok(Err(_)) => {
                stop_session(session).await;
                Err(MediaError::failed(
                    "a thread de áudio terminou durante a inicialização",
                ))
            }
            Err(_) => {
                stop_session(session).await;
                Err(MediaError::failed("timeout ao iniciar a captura de áudio"))
            }
        }
    }

    /// Para a captura (idempotente).
    pub(crate) async fn stop(&self) {
        let old = self.session.lock().await.take();
        if let Some(s) = old {
            stop_session(s).await;
            info!("captura de áudio parada");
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
        if tokio::time::timeout(Duration::from_secs(5), join)
            .await
            .is_err()
        {
            warn!("a thread de áudio não terminou em 5 s; seguindo sem esperar");
        }
    }
}

fn worker(
    process: Option<u32>,
    stop: Arc<AtomicBool>,
    ready_tx: oneshot::Sender<Result<StreamInfo, MediaError>>,
    stats: Arc<Mutex<AudioStats>>,
) {
    // Declarado primeiro: COM é desinicializado só depois dos objetos WASAPI.
    let _com = ComGuard::mta();
    let mut stream = match open_stream(process) {
        Ok(s) => s,
        Err(e) => {
            let _ = ready_tx.send(Err(e));
            return;
        }
    };
    let mut writer = match AudioWriter::create(
        AUDIO_MAPPING,
        stream.info.sample_rate,
        stream.info.channels,
        stream.info.format,
    ) {
        Ok(w) => w,
        Err(e) => {
            let _ = ready_tx.send(Err(e));
            return;
        }
    };
    if let Err(e) = stream.start() {
        let _ = ready_tx.send(Err(e));
        return;
    }
    set_stats_info(&stats, &stream.info);
    let _ = ready_tx.send(Ok(stream.info.clone()));

    while !stop.load(Ordering::Acquire) {
        stream.wait();
        let result = stream.drain(&mut |data, len| {
            let ts = now_unix_us();
            match data {
                Some(bytes) => writer.write(bytes, ts),
                None => writer.write_silence(len, ts),
            }
            stats.lock().bytes_written += len as u64;
        });
        if let Err(e) = result {
            warn!(error = %e, "captura de áudio interrompida; reabrindo o dispositivo");
            stats.lock().last_error = Some(e.to_string());
            // Dispositivo trocado/removido: tenta reabrir até conseguir ou até pedirem parada.
            drop(stream);
            loop {
                if stop.load(Ordering::Acquire) {
                    stats.lock().active = false;
                    return;
                }
                std::thread::sleep(Duration::from_millis(500));
                match open_stream(process) {
                    Ok(s) => {
                        if let Err(e) = s.start() {
                            debug!(error = %e, "falha ao reiniciar o stream de áudio");
                            continue;
                        }
                        if !writer.same_format(s.info.sample_rate, s.info.channels, s.info.format) {
                            match AudioWriter::create(
                                AUDIO_MAPPING,
                                s.info.sample_rate,
                                s.info.channels,
                                s.info.format,
                            ) {
                                Ok(w) => {
                                    // libera o mapeamento antigo antes de trocar
                                    drop(std::mem::replace(&mut writer, w));
                                }
                                Err(e) => {
                                    warn!(error = %e, "falha ao recriar o mapeamento de áudio");
                                    continue;
                                }
                            }
                        }
                        set_stats_info(&stats, &s.info);
                        info!(mode = %s.info.mode, "captura de áudio retomada");
                        stream = s;
                        break;
                    }
                    Err(e) => debug!(error = %e, "dispositivo de áudio ainda indisponível"),
                }
            }
        }
    }
    stream.stop();
    stats.lock().active = false;
}

fn set_stats_info(stats: &Mutex<AudioStats>, info: &StreamInfo) {
    let mut s = stats.lock();
    s.active = true;
    s.sample_rate = info.sample_rate;
    s.channels = info.channels;
    s.format = format_name(info.format).to_string();
    s.mode = info.mode.clone();
    s.last_error = None;
}

/// Stream WASAPI pronto para capturar.
pub(crate) struct Stream {
    client: IAudioClient,
    capture: IAudioCaptureClient,
    /// Evento do modo por evento (process loopback); `None` = consulta periódica.
    event: Option<HANDLE>,
    pub(crate) block_align: usize,
    pub(crate) info: StreamInfo,
}

impl Stream {
    pub(crate) fn start(&self) -> Result<(), MediaError> {
        // SAFETY: cliente inicializado.
        unsafe { self.client.Start() }
            .map_err(|e| MediaError::failed(format!("IAudioClient::Start: {e}")))
    }

    pub(crate) fn stop(&self) {
        // SAFETY: cliente inicializado; parar um stream parado é inofensivo.
        let _ = unsafe { self.client.Stop() };
    }

    /// Espera dados: evento (até 100 ms) ou 10 ms de pausa.
    pub(crate) fn wait(&self) {
        match self.event {
            // SAFETY: evento válido enquanto o Stream existir.
            Some(ev) => unsafe {
                let _ = WaitForSingleObject(ev, 100);
            },
            None => std::thread::sleep(Duration::from_millis(10)),
        }
    }

    /// Lê todos os pacotes disponíveis. `sink(Some(bytes), len)` ou `sink(None, len)` (silêncio).
    pub(crate) fn drain(
        &self,
        sink: &mut dyn FnMut(Option<&[u8]>, usize),
    ) -> windows::core::Result<()> {
        loop {
            // SAFETY: cliente de captura válido.
            let packet = unsafe { self.capture.GetNextPacketSize() }?;
            if packet == 0 {
                return Ok(());
            }
            let mut data: *mut u8 = std::ptr::null_mut();
            let mut frames: u32 = 0;
            let mut flags: u32 = 0;
            // SAFETY: ponteiros de saída locais; o buffer devolvido é válido até ReleaseBuffer.
            unsafe {
                self.capture
                    .GetBuffer(&mut data, &mut frames, &mut flags, None, None)
            }?;
            let len = frames as usize * self.block_align;
            if frames > 0 {
                if flags & FLAG_SILENT != 0 || data.is_null() {
                    sink(None, len);
                } else {
                    // SAFETY: GetBuffer garante `frames * nBlockAlign` bytes legíveis em `data`.
                    let bytes = unsafe { std::slice::from_raw_parts(data, len) };
                    sink(Some(bytes), len);
                }
            }
            // SAFETY: devolve exatamente o que foi obtido.
            unsafe { self.capture.ReleaseBuffer(frames) }?;
        }
    }
}

impl Drop for Stream {
    fn drop(&mut self) {
        self.stop();
        if let Some(ev) = self.event.take() {
            // SAFETY: handle criado por CreateEventW e fechado uma única vez.
            unsafe {
                let _ = CloseHandle(ev);
            }
        }
    }
}

/// Libera memória alocada pelo COM (GetMixFormat).
struct CoTaskMem(*mut WAVEFORMATEX);

impl Drop for CoTaskMem {
    fn drop(&mut self) {
        if !self.0.is_null() {
            // SAFETY: ponteiro devolvido por GetMixFormat (CoTaskMemAlloc), liberado uma vez.
            unsafe { CoTaskMemFree(Some(self.0 as *const core::ffi::c_void)) };
        }
    }
}

fn wave_format(tag: u16, sample_rate: u32, channels: u16, bits: u16) -> WAVEFORMATEX {
    let block_align = channels * (bits / 8);
    WAVEFORMATEX {
        wFormatTag: tag,
        nChannels: channels,
        nSamplesPerSec: sample_rate,
        nAvgBytesPerSec: sample_rate * block_align as u32,
        nBlockAlign: block_align,
        wBitsPerSample: bits,
        cbSize: 0,
    }
}

/// Classifica um WAVEFORMATEX(EXTENSIBLE) como f32le/s16le.
///
/// # Safety
/// `ptr` precisa apontar para um WAVEFORMATEX válido (e para a extensão, se `cbSize >= 22`).
unsafe fn classify(ptr: *const WAVEFORMATEX) -> Option<(u32, u16, u16, u16)> {
    // SAFETY: garantido pelo chamador; leitura desalinhada porque a estrutura é packed.
    let wf = unsafe { std::ptr::read_unaligned(ptr) };
    let tag = wf.wFormatTag;
    let bits = wf.wBitsPerSample;
    let rate = wf.nSamplesPerSec;
    let channels = wf.nChannels;
    let block = wf.nBlockAlign;
    let cb = wf.cbSize;
    let (is_float, is_pcm) = if tag == WAVE_FORMAT_EXTENSIBLE_TAG && cb >= 22 {
        // SAFETY: cbSize >= 22 garante a extensão completa.
        let ext = unsafe { std::ptr::read_unaligned(ptr.cast::<WAVEFORMATEXTENSIBLE>()) };
        let sub = ext.SubFormat;
        (
            sub == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT,
            sub == KSDATAFORMAT_SUBTYPE_PCM,
        )
    } else {
        (
            tag == WAVE_FORMAT_IEEE_FLOAT_TAG,
            tag == WAVE_FORMAT_PCM_TAG,
        )
    };
    let format = if is_float && bits == 32 {
        AUDIO_FORMAT_F32LE
    } else if is_pcm && bits == 16 {
        AUDIO_FORMAT_S16LE
    } else {
        return None;
    };
    Some((rate, channels, format, block))
}

fn open_stream(process: Option<u32>) -> Result<Stream, MediaError> {
    if let Some(pid) = process {
        match open_process_loopback(pid) {
            Ok(s) => return Ok(s),
            Err(e) => warn!(
                pid,
                error = %e,
                "process loopback indisponível; usando o loopback do dispositivo padrão"
            ),
        }
    }
    open_endpoint_loopback()
}

pub(crate) fn open_endpoint_loopback() -> Result<Stream, MediaError> {
    // SAFETY: chamadas COM numa thread MTA inicializada.
    let device = unsafe {
        let enumerator: IMMDeviceEnumerator =
            CoCreateInstance(&MMDeviceEnumerator, None::<&IUnknown>, CLSCTX_ALL)?;
        enumerator
            .GetDefaultAudioEndpoint(eRender, eConsole)
            .map_err(|e| {
                MediaError::unavailable(format!("nenhum dispositivo de saída de áudio padrão: {e}"))
            })?
    };
    open_endpoint(&device, AUDCLNT_STREAMFLAGS_LOOPBACK)
}

/// Microfone com o cancelamento de eco do Windows 11: o que sai pela saída padrão (a companheira, o jogo) é descontado
/// do que o microfone capta. `Err` = este Windows ou este dispositivo não oferece; quem chama abre do jeito comum.
///
/// Um stream de "comunicação" faria o Windows baixar o volume do jogo: sem poder recusar isso, também é erro.
pub(crate) fn open_echo_cancelled(device: &IMMDevice) -> Result<Stream, MediaError> {
    // SAFETY: chamadas COM numa thread MTA inicializada; as estruturas vivem durante as chamadas.
    unsafe {
        let client: IAudioClient2 = device.Activate(CLSCTX_ALL, None)?;
        client.SetClientProperties(&AudioClientProperties {
            cbSize: std::mem::size_of::<AudioClientProperties>() as u32,
            eCategory: AudioCategory_Communications,
            ..Default::default()
        })?;
        // Em modo de comunicação o formato do mix pode mudar: vale o lido depois das propriedades.
        let mix = CoTaskMem(client.GetMixFormat()?);
        if mix.0.is_null() {
            return Err(MediaError::failed("GetMixFormat devolveu nulo"));
        }
        let mix_wf = std::ptr::read_unaligned(mix.0);
        let (sample_rate, channels) = (mix_wf.nSamplesPerSec, mix_wf.nChannels.clamp(1, 2));
        let want = wave_format(WAVE_FORMAT_IEEE_FLOAT_TAG, sample_rate, channels, 32);
        client.Initialize(
            AUDCLNT_SHAREMODE_SHARED,
            AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY,
            BUFFER_HNS,
            0,
            &want,
            None,
        )?;
        client
            .GetService::<IAudioClientDuckingControl>()?
            .SetDuckingOptionsForCurrentStream(AUDIO_DUCKING_OPTIONS_DO_NOT_DUCK_OTHER_STREAMS)?;
        // Nulo = a saída padrão, acompanhando a troca. Quem não tem o controle não cancela eco.
        client
            .GetService::<IAcousticEchoCancellationControl>()?
            .SetEchoCancellationRenderEndpoint(PCWSTR::null())?;
        let capture: IAudioCaptureClient = client.GetService()?;
        Ok(Stream {
            client: client.cast()?,
            capture,
            event: None,
            block_align: channels as usize * 4,
            info: StreamInfo {
                sample_rate,
                channels,
                format: AUDIO_FORMAT_F32LE,
                mode: "endpoint".to_string(),
            },
        })
    }
}

/// Abre um dispositivo em modo compartilhado: saída com `LOOPBACK`, ou microfone com `source = 0`.
pub(crate) fn open_endpoint(device: &IMMDevice, source: u32) -> Result<Stream, MediaError> {
    // SAFETY: chamadas COM numa thread MTA inicializada; ponteiros de formato liberados pelo
    // guard CoTaskMem; estruturas de formato vivas durante Initialize.
    unsafe {
        let client: IAudioClient = device.Activate(CLSCTX_ALL, None)?;
        let mix = CoTaskMem(client.GetMixFormat()?);
        if mix.0.is_null() {
            return Err(MediaError::failed("GetMixFormat devolveu nulo"));
        }
        let mix_wf = std::ptr::read_unaligned(mix.0);
        let mix_rate = mix_wf.nSamplesPerSec;
        let mix_channels = mix_wf.nChannels;

        // 1) f32le estéreo (ou mono) na taxa do mix, convertido pelo WASAPI.
        let want_channels = mix_channels.clamp(1, 2);
        let want = wave_format(WAVE_FORMAT_IEEE_FLOAT_TAG, mix_rate, want_channels, 32);
        let flags =
            source | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
        match client.Initialize(AUDCLNT_SHAREMODE_SHARED, flags, BUFFER_HNS, 0, &want, None) {
            Ok(()) => {
                let capture: IAudioCaptureClient = client.GetService()?;
                return Ok(Stream {
                    client,
                    capture,
                    event: None,
                    block_align: want_channels as usize * 4,
                    info: StreamInfo {
                        sample_rate: mix_rate,
                        channels: want_channels,
                        format: AUDIO_FORMAT_F32LE,
                        mode: "endpoint".to_string(),
                    },
                });
            }
            Err(e) => {
                debug!(error = %e, "formato f32 convertido recusado; usando o formato do mix")
            }
        }

        // 2) formato do mix, como está (precisa de um cliente novo).
        let (rate, channels, format, block) = classify(mix.0).ok_or_else(|| {
            MediaError::Unsupported(format!(
                "formato de mix não suportado ({} bits, tag 0x{:04X})",
                { mix_wf.wBitsPerSample },
                { mix_wf.wFormatTag }
            ))
        })?;
        let client: IAudioClient = device.Activate(CLSCTX_ALL, None)?;
        client.Initialize(AUDCLNT_SHAREMODE_SHARED, source, BUFFER_HNS, 0, mix.0, None)?;
        let capture: IAudioCaptureClient = client.GetService()?;
        Ok(Stream {
            client,
            capture,
            event: None,
            block_align: block as usize,
            info: StreamInfo {
                sample_rate: rate,
                channels,
                format,
                mode: "endpoint".to_string(),
            },
        })
    }
}

/// Handler de conclusão do `ActivateAudioInterfaceAsync` (ágil: IAgileObject automático).
#[windows_core::implement(IActivateAudioInterfaceCompletionHandler)]
struct ActivationHandler {
    done: std::sync::mpsc::SyncSender<()>,
}

impl IActivateAudioInterfaceCompletionHandler_Impl for ActivationHandler_Impl {
    fn ActivateCompleted(
        &self,
        _operation: windows_core::Ref<'_, IActivateAudioInterfaceAsyncOperation>,
    ) -> windows_core::Result<()> {
        let _ = self.done.try_send(());
        Ok(())
    }
}

pub(crate) fn open_process_loopback(pid: u32) -> Result<Stream, MediaError> {
    let mut params = AUDIOCLIENT_ACTIVATION_PARAMS {
        ActivationType: AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK,
        Anonymous: AUDIOCLIENT_ACTIVATION_PARAMS_0 {
            ProcessLoopbackParams: AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS {
                TargetProcessId: pid,
                ProcessLoopbackMode: PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE,
            },
        },
    };
    // `ManuallyDrop`: o `Drop` do PROPVARIANT chama `PropVariantClear`, que liberaria o BLOB com
    // `CoTaskMemFree` — e o BLOB aponta para `params`, na pilha.
    let mut pv = std::mem::ManuallyDrop::new(PROPVARIANT::default());
    // SAFETY: monta um PROPVARIANT VT_BLOB apontando para `params`, que vive até o fim da função
    // (a ativação termina antes disso). O PROPVARIANT nunca é liberado (ManuallyDrop).
    unsafe {
        let inner: &mut PROPVARIANT_0_0 = &mut pv.Anonymous.Anonymous;
        inner.vt = VT_BLOB;
        inner.Anonymous.blob = BLOB {
            cbSize: std::mem::size_of::<AUDIOCLIENT_ACTIVATION_PARAMS>() as u32,
            pBlobData: (&mut params as *mut AUDIOCLIENT_ACTIVATION_PARAMS).cast::<u8>(),
        };
    }

    let (tx, rx) = std::sync::mpsc::sync_channel::<()>(1);
    let handler: IActivateAudioInterfaceCompletionHandler = ActivationHandler { done: tx }.into();
    // SAFETY: PROPVARIANT e parâmetros válidos durante a chamada e a espera; handler ágil.
    let operation = unsafe {
        ActivateAudioInterfaceAsync(
            VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK,
            &IAudioClient::IID,
            Some(&*pv as *const PROPVARIANT),
            &handler,
        )
    }
    .map_err(|e| MediaError::failed(format!("ActivateAudioInterfaceAsync: {e}")))?;
    rx.recv_timeout(Duration::from_secs(5))
        .map_err(|_| MediaError::failed("timeout na ativação do process loopback"))?;

    let mut hr = HRESULT(0);
    let mut unknown: Option<IUnknown> = None;
    // SAFETY: a operação terminou (handler chamado); ponteiros de saída locais.
    unsafe { operation.GetActivateResult(&mut hr, &mut unknown) }?;
    hr.ok()
        .map_err(|e| MediaError::failed(format!("ativação do process loopback falhou: {e}")))?;
    let client: IAudioClient = unknown
        .ok_or_else(|| MediaError::failed("ativação do process loopback não devolveu interface"))?
        .cast()?;
    // `params`/`pv` precisam viver até aqui.
    let _ = (&params, &pv);

    // GetMixFormat não é suportado neste modo: formato fixo (mesmo do exemplo oficial).
    let (rate, channels) = (48_000u32, 2u16);
    let fmt = wave_format(WAVE_FORMAT_PCM_TAG, rate, channels, 16);
    // SAFETY: evento sem nome, auto-reset; fechado no Drop do Stream (ou abaixo em erro).
    let event = unsafe { CreateEventW(None, false, false, PCWSTR::null()) }?;
    let init = (|| -> windows::core::Result<IAudioCaptureClient> {
        // SAFETY: cliente recém-ativado; formato válido durante a chamada.
        unsafe {
            client.Initialize(
                AUDCLNT_SHAREMODE_SHARED,
                AUDCLNT_STREAMFLAGS_LOOPBACK
                    | AUDCLNT_STREAMFLAGS_EVENTCALLBACK
                    | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM
                    | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY,
                BUFFER_HNS,
                0,
                &fmt,
                None,
            )?;
            client.SetEventHandle(event)?;
            client.GetService()
        }
    })();
    let capture = match init {
        Ok(c) => c,
        Err(e) => {
            // SAFETY: evento criado acima e ainda não entregue a ninguém.
            unsafe {
                let _ = CloseHandle(event);
            }
            return Err(MediaError::failed(format!(
                "inicialização do process loopback falhou: {e}"
            )));
        }
    };
    Ok(Stream {
        client,
        capture,
        event: Some(event),
        block_align: channels as usize * 2,
        info: StreamInfo {
            sample_rate: rate,
            channels,
            format: AUDIO_FORMAT_S16LE,
            mode: format!("process {pid}"),
        },
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn classify_formats() {
        let f = wave_format(WAVE_FORMAT_IEEE_FLOAT_TAG, 48_000, 2, 32);
        // SAFETY: ponteiro para estrutura local válida.
        let c = unsafe { classify(&f) };
        assert_eq!(c, Some((48_000, 2, AUDIO_FORMAT_F32LE, 8)));
        let p = wave_format(WAVE_FORMAT_PCM_TAG, 44_100, 2, 16);
        // SAFETY: idem.
        assert_eq!(
            unsafe { classify(&p) },
            Some((44_100, 2, AUDIO_FORMAT_S16LE, 4))
        );
        let p24 = wave_format(WAVE_FORMAT_PCM_TAG, 44_100, 2, 24);
        // SAFETY: idem.
        assert_eq!(unsafe { classify(&p24) }, None);
        assert_eq!(format_name(AUDIO_FORMAT_S16LE), "s16le");
        assert_eq!(format_name(AUDIO_FORMAT_F32LE), "f32le");
    }
}
