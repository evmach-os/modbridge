//! Fonte de PCM s16 intercalado para as ferramentas (clipes de áudio e áudio do vídeo).
//!
//! * [`PcmKind::Process`]: *process loopback* do jogo (padrão, privacidade). Se não der para
//!   abrir, é erro — **nunca** cai para o áudio do sistema.
//! * [`PcmKind::System`]: loopback do dispositivo de saída padrão (só quando pedido).
//!
//! O WASAPI não entrega nada quando ninguém está tocando som; para o tempo continuar andando, a
//! fonte completa com silêncio quando o stream fica parado por 100 ms ou mais.

use std::time::{Duration, Instant};

use tracing::debug;
use windows::Win32::Foundation::{CloseHandle, E_INVALIDARG, WAIT_OBJECT_0};
use windows::Win32::Media::Audio::IMMDevice;
use windows::Win32::System::Threading::{OpenProcess, PROCESS_SYNCHRONIZE, WaitForSingleObject};

use super::audio::{
    Stream, open_echo_cancelled, open_endpoint, open_endpoint_loopback, open_process_loopback,
};
use crate::MediaError;
use crate::shm::layout::AUDIO_FORMAT_S16LE;

/// Tempo sem dados a partir do qual a fonte completa com silêncio.
const STARVATION: Duration = Duration::from_millis(100);

/// De onde vem o áudio.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum PcmKind {
    Process(u32),
    System,
    /// Um microfone (só a escuta abre: [`PcmSource::open_microphone`]).
    Microphone,
}

impl PcmKind {
    pub(crate) fn describe(&self) -> String {
        match self {
            PcmKind::Process(pid) => format!("processo {pid} (process loopback)"),
            PcmKind::System => "sistema (loopback do dispositivo padrão)".to_string(),
            PcmKind::Microphone => "microfone".to_string(),
        }
    }
}

/// Stream WASAPI aberto e iniciado, convertendo para s16.
pub(crate) struct PcmSource {
    kind: PcmKind,
    stream: Stream,
    pub sample_rate: u32,
    pub channels: u16,
    last_activity: Instant,
}

fn open_stream(kind: PcmKind) -> Result<Stream, MediaError> {
    let stream = match kind {
        PcmKind::Process(pid) => open_process_loopback(pid).map_err(|e| {
            MediaError::unavailable(format!(
                "não foi possível capturar o áudio do processo {pid} (process loopback requer \
                 Windows 10 2004+): {e}"
            ))
        })?,
        PcmKind::System => open_endpoint_loopback()?,
        PcmKind::Microphone => {
            return Err(MediaError::invalid(
                "o microfone só abre pela escuta (Listening)",
            ));
        }
    };
    stream.start()?;
    Ok(stream)
}

impl PcmSource {
    pub(crate) fn open(kind: PcmKind) -> Result<Self, MediaError> {
        Ok(Self::from_stream(kind, open_stream(kind)?))
    }

    /// Microfone já escolhido pela escuta (sem loopback: o que o dispositivo capta).
    /// `cancel_echo`: desconta o que está tocando, onde o Windows souber; senão, abre do jeito comum.
    /// O segundo valor diz se o eco está sendo cancelado.
    pub(crate) fn open_microphone(
        device: &IMMDevice,
        cancel_echo: bool,
    ) -> Result<(Self, bool), MediaError> {
        if cancel_echo {
            match open_echo_cancelled(device).and_then(|s| s.start().map(|()| s)) {
                Ok(stream) => return Ok((Self::from_stream(PcmKind::Microphone, stream), true)),
                Err(e) => debug!(error = %e, "sem cancelamento de eco do Windows neste microfone"),
            }
        }
        let stream = open_endpoint(device, 0)?;
        stream.start()?;
        Ok((Self::from_stream(PcmKind::Microphone, stream), false))
    }

    fn from_stream(kind: PcmKind, stream: Stream) -> Self {
        PcmSource {
            kind,
            sample_rate: stream.info.sample_rate,
            channels: stream.info.channels,
            stream,
            last_activity: Instant::now(),
        }
    }

    pub(crate) fn kind(&self) -> PcmKind {
        self.kind
    }

    /// Reabre o mesmo tipo de fonte (dispositivo trocado/removido). Erro se o formato mudar.
    pub(crate) fn reopen(&mut self) -> Result<(), MediaError> {
        let stream = open_stream(self.kind)?;
        if stream.info.sample_rate != self.sample_rate || stream.info.channels != self.channels {
            return Err(MediaError::unavailable(format!(
                "o formato do áudio mudou ({} Hz, {} canais → {} Hz, {} canais)",
                self.sample_rate, self.channels, stream.info.sample_rate, stream.info.channels
            )));
        }
        self.stream = stream;
        self.last_activity = Instant::now();
        Ok(())
    }

    /// Espera dados (até ~100 ms) e acrescenta o PCM s16 intercalado em `out`.
    pub(crate) fn read(&mut self, out: &mut Vec<i16>) -> Result<(), MediaError> {
        self.stream.wait();
        let s16 = self.stream.info.format == AUDIO_FORMAT_S16LE;
        let bytes_per_sample = if s16 { 2 } else { 4 };
        let before = out.len();
        self.stream
            .drain(&mut |data, len| match data {
                Some(bytes) => {
                    if s16 {
                        out.extend(
                            bytes
                                .chunks_exact(2)
                                .map(|b| i16::from_le_bytes([b[0], b[1]])),
                        );
                    } else {
                        out.extend(bytes.chunks_exact(4).map(|b| {
                            let v = f32::from_le_bytes([b[0], b[1], b[2], b[3]]);
                            (v.clamp(-1.0, 1.0) * 32767.0).round() as i16
                        }));
                    }
                }
                None => out.extend(std::iter::repeat_n(0i16, len / bytes_per_sample)),
            })
            .map_err(|e| MediaError::unavailable(format!("captura de áudio interrompida: {e}")))?;
        let now = Instant::now();
        if out.len() > before {
            self.last_activity = now;
        } else {
            let idle = now.duration_since(self.last_activity);
            if idle >= STARVATION {
                let frames = (idle.as_secs_f64() * self.sample_rate as f64).round() as usize;
                out.extend(std::iter::repeat_n(0i16, frames * self.channels as usize));
                self.last_activity = now;
            }
        }
        Ok(())
    }

    /// Para fontes de processo: o processo terminou?
    pub(crate) fn process_exited(&self) -> bool {
        match self.kind {
            PcmKind::Process(pid) => process_exited(pid),
            PcmKind::System | PcmKind::Microphone => false,
        }
    }
}

/// `true` se o processo não existe mais (na dúvida, `false`).
pub(crate) fn process_exited(pid: u32) -> bool {
    // SAFETY: só consulta o estado do processo; o handle é fechado logo depois.
    unsafe {
        match OpenProcess(PROCESS_SYNCHRONIZE, false, pid) {
            Ok(h) => {
                let exited = WaitForSingleObject(h, 0) == WAIT_OBJECT_0;
                let _ = CloseHandle(h);
                exited
            }
            Err(e) => {
                debug!(pid, error = %e, "OpenProcess falhou");
                e.code() == E_INVALIDARG
            }
        }
    }
}
