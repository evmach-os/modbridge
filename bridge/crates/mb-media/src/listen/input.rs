//! De onde vem o som da escuta, por trás de uma interface: o microfone e o jogo (WASAPI) ou um WAV
//! no lugar deles (testes e demonstração, sem tocar em dispositivo nenhum).

use std::path::{Path, PathBuf};
use std::time::{Duration, Instant};

use mb_proto::v1::{AudioDevice, ListenSource};

use super::settings::ListenSettings;
use crate::MediaError;

/// Um som aberto, entregue em PCM s16 intercalado.
pub(crate) trait Input {
    fn sample_rate(&self) -> u32;
    fn channels(&self) -> u16;
    /// `(id, nome)` para a tela.
    fn device(&self) -> (String, String);
    /// Espera até ~100 ms e acrescenta o que chegou.
    fn read(&mut self, out: &mut Vec<i16>) -> Result<(), MediaError>;
    /// Precisa reabrir (o dispositivo padrão do Windows mudou)?
    fn outdated(&self) -> bool {
        false
    }
    /// Acabou de vez (o jogo fechou)?
    fn ended(&self) -> bool {
        false
    }
}

/// Abre a fonte. É chamado na thread da escuta, e de novo a cada reconexão.
pub(crate) type Opener =
    Box<dyn FnMut(&ListenSettings) -> Result<Box<dyn Input>, MediaError> + Send>;

/// Escolhe quem abre a fonte: o WAV de teste, se configurado, ou o WASAPI.
pub(crate) fn opener(
    source: ListenSource,
    process_id: Option<u32>,
    fake: Option<PathBuf>,
) -> Opener {
    if let Some(path) = fake {
        return Box::new(move |_| Ok(Box::new(WavInput::open(&path)?)));
    }
    #[cfg(windows)]
    {
        Box::new(move |settings| match source {
            ListenSource::Game => {
                let pid = process_id.ok_or_else(|| {
                    MediaError::unavailable("o jogo conectado não informou o processo dele")
                })?;
                Ok(Box::new(wasapi::GameInput::open(pid)?))
            }
            _ => Ok(Box::new(wasapi::MicrophoneInput::open(
                &settings.device_id,
                settings.cancel_echo,
            )?)),
        })
    }
    #[cfg(not(windows))]
    {
        let _ = (source, process_id);
        Box::new(|_| Err(MediaError::unsupported_platform()))
    }
}

/// Um WAV PCM 16 bits tocado em tempo real, uma vez, seguido de silêncio.
pub(crate) struct WavInput {
    name: String,
    rate: u32,
    channels: u16,
    samples: Vec<i16>,
    position: usize,
    next: Instant,
}

const FAKE_BLOCK: Duration = Duration::from_millis(20);

impl WavInput {
    pub(crate) fn open(path: &Path) -> Result<Self, MediaError> {
        let bytes = std::fs::read(path).map_err(|e| {
            MediaError::unavailable(format!("WAV de teste {}: {e}", path.display()))
        })?;
        let (rate, channels, samples) = read_wav(&bytes)
            .ok_or_else(|| MediaError::invalid("o WAV de teste precisa ser PCM de 16 bits"))?;
        Ok(WavInput {
            name: path
                .file_name()
                .unwrap_or_default()
                .to_string_lossy()
                .into_owned(),
            rate,
            channels,
            samples,
            position: 0,
            next: Instant::now(),
        })
    }
}

/// `(taxa, canais, amostras)` de um WAV PCM 16 bits.
pub(crate) fn read_wav(bytes: &[u8]) -> Option<(u32, u16, Vec<i16>)> {
    let u16_at = |at: usize| Some(u16::from_le_bytes(bytes.get(at..at + 2)?.try_into().ok()?));
    let u32_at = |at: usize| Some(u32::from_le_bytes(bytes.get(at..at + 4)?.try_into().ok()?));
    if bytes.get(..4)? != b"RIFF" || bytes.get(8..12)? != b"WAVE" {
        return None;
    }
    let (mut at, mut format) = (12, None);
    loop {
        let (id, len) = (bytes.get(at..at + 4)?, u32_at(at + 4)? as usize);
        let body = at + 8;
        match id {
            b"fmt " => {
                let bits = u16_at(body + 14)?;
                format = (bits == 16).then_some((u32_at(body + 4)?, u16_at(body + 2)?));
                format?;
            }
            b"data" => {
                let (rate, channels) = format?;
                let data = &bytes[body..(body + len).min(bytes.len())];
                let samples = data
                    .chunks_exact(2)
                    .map(|b| i16::from_le_bytes([b[0], b[1]]))
                    .collect();
                return (rate > 0 && channels > 0).then_some((rate, channels, samples));
            }
            _ => {}
        }
        at = body + len + (len & 1);
    }
}

impl Input for WavInput {
    fn sample_rate(&self) -> u32 {
        self.rate
    }

    fn channels(&self) -> u16 {
        self.channels
    }

    fn device(&self) -> (String, String) {
        ("wav".to_string(), format!("Áudio de teste ({})", self.name))
    }

    fn read(&mut self, out: &mut Vec<i16>) -> Result<(), MediaError> {
        std::thread::sleep(self.next.saturating_duration_since(Instant::now()));
        self.next += FAKE_BLOCK;
        let count = (self.rate as usize / 50) * self.channels as usize;
        let end = (self.position + count).min(self.samples.len());
        out.extend_from_slice(&self.samples[self.position..end]);
        out.extend(std::iter::repeat_n(0, count - (end - self.position)));
        self.position = end;
        Ok(())
    }
}

/// Microfones ativos do Windows (só lista: não abre nenhum).
pub(crate) fn microphones() -> Result<Vec<AudioDevice>, MediaError> {
    #[cfg(windows)]
    {
        wasapi::microphones()
    }
    #[cfg(not(windows))]
    {
        Err(MediaError::unsupported_platform())
    }
}

/// A tecla está apertada agora, com qualquer janela em foco?
pub(crate) fn key_down(key: u32) -> bool {
    #[cfg(windows)]
    {
        use windows::Win32::UI::Input::KeyboardAndMouse::GetAsyncKeyState;
        // SAFETY: só consulta o estado do teclado; códigos fora da faixa nem chegam aqui.
        (1..=0xFE).contains(&key) && unsafe { GetAsyncKeyState(key as i32) } < 0
    }
    #[cfg(not(windows))]
    {
        let _ = key;
        false
    }
}

#[cfg(windows)]
mod wasapi {
    use std::cell::Cell;
    use std::time::{Duration, Instant};

    use mb_proto::v1::AudioDevice;
    use windows::Win32::Devices::FunctionDiscovery::PKEY_Device_FriendlyName;
    use windows::Win32::Foundation::E_ACCESSDENIED;
    use windows::Win32::Media::Audio::{
        DEVICE_STATE_ACTIVE, IMMDevice, IMMDeviceEnumerator, MMDeviceEnumerator, eCapture,
        eCommunications,
    };
    use windows::Win32::System::Com::{CLSCTX_ALL, CoCreateInstance, CoTaskMemFree, STGM_READ};
    use windows::core::{HSTRING, IUnknown};

    use super::Input;
    use crate::MediaError;
    use crate::capture::pcm::{PcmKind, PcmSource};
    use crate::util::ComGuard;

    /// De quanto em quanto tempo confere se o microfone padrão mudou.
    const DEFAULT_CHECK: Duration = Duration::from_secs(2);

    fn enumerator() -> windows::core::Result<IMMDeviceEnumerator> {
        // SAFETY: chamado em thread com COM inicializado.
        unsafe { CoCreateInstance(&MMDeviceEnumerator, None::<&IUnknown>, CLSCTX_ALL) }
    }

    fn id_of(device: &IMMDevice) -> windows::core::Result<String> {
        // SAFETY: GetId devolve uma string do COM, copiada e liberada aqui.
        unsafe {
            let id = device.GetId()?;
            let text = id.to_string().unwrap_or_default();
            CoTaskMemFree(Some(id.0 as *const _));
            Ok(text)
        }
    }

    fn name_of(device: &IMMDevice) -> String {
        // SAFETY: leitura de uma propriedade; o PROPVARIANT se libera sozinho.
        unsafe {
            device
                .OpenPropertyStore(STGM_READ)
                .and_then(|store| store.GetValue(&PKEY_Device_FriendlyName))
                .map(|value| value.to_string())
                .ok()
                .filter(|name| !name.is_empty())
                .unwrap_or_else(|| "Microfone".to_string())
        }
    }

    fn default_microphone(e: &IMMDeviceEnumerator) -> windows::core::Result<IMMDevice> {
        // SAFETY: chamada COM simples.
        unsafe { e.GetDefaultAudioEndpoint(eCapture, eCommunications) }
    }

    pub(super) fn microphones() -> Result<Vec<AudioDevice>, MediaError> {
        let _com = ComGuard::mta();
        let e = enumerator()?;
        let default = default_microphone(&e)
            .and_then(|d| id_of(&d))
            .unwrap_or_default();
        // SAFETY: enumeração COM; índices dentro de GetCount.
        let devices: Vec<IMMDevice> = unsafe {
            let list = e.EnumAudioEndpoints(eCapture, DEVICE_STATE_ACTIVE)?;
            (0..list.GetCount()?)
                .filter_map(|i| list.Item(i).ok())
                .collect()
        };
        Ok(devices
            .iter()
            .filter_map(|d| {
                let id = id_of(d).ok()?;
                Some(AudioDevice {
                    is_default: id == default,
                    name: name_of(d),
                    id,
                })
            })
            .collect())
    }

    pub(super) struct MicrophoneInput {
        source: PcmSource,
        id: String,
        name: String,
        /// Acompanhando o padrão do Windows (nenhum dispositivo escolhido).
        follow: Option<IMMDeviceEnumerator>,
        checked: Cell<Instant>,
    }

    impl MicrophoneInput {
        /// `wanted` vazio = o padrão. O escolhido que sumiu dá erro: nunca abre outro no lugar.
        pub(super) fn open(wanted: &str, cancel_echo: bool) -> Result<Self, MediaError> {
            let e = enumerator()?;
            let device = if wanted.is_empty() {
                default_microphone(&e)
                    .map_err(|_| MediaError::unavailable("nenhum microfone conectado"))?
            } else {
                // SAFETY: id em HSTRING válido durante a chamada.
                unsafe { e.GetDevice(&HSTRING::from(wanted)) }.map_err(|_| {
                    MediaError::unavailable("o microfone escolhido não está conectado")
                })?
            };
            let denied = format!("{:08X}", E_ACCESSDENIED.0 as u32);
            let (source, cancels_echo) = PcmSource::open_microphone(&device, cancel_echo).map_err(|e| {
                MediaError::unavailable(if e.to_string().contains(&denied) {
                    "o Windows negou o microfone: libere em Configurações, Privacidade e segurança, \
                     Microfone (inclusive para aplicativos da área de trabalho)"
                        .to_string()
                } else {
                    format!("não deu para abrir o microfone: {e}")
                })
            })?;
            tracing::info!(cancels_echo, "microfone aberto");
            Ok(MicrophoneInput {
                source,
                id: id_of(&device)?,
                name: name_of(&device),
                follow: wanted.is_empty().then_some(e),
                checked: Cell::new(Instant::now()),
            })
        }
    }

    impl Input for MicrophoneInput {
        fn sample_rate(&self) -> u32 {
            self.source.sample_rate
        }

        fn channels(&self) -> u16 {
            self.source.channels
        }

        fn device(&self) -> (String, String) {
            (self.id.clone(), self.name.clone())
        }

        fn read(&mut self, out: &mut Vec<i16>) -> Result<(), MediaError> {
            self.source.read(out)
        }

        fn outdated(&self) -> bool {
            let Some(e) = &self.follow else { return false };
            if self.checked.get().elapsed() < DEFAULT_CHECK {
                return false;
            }
            self.checked.set(Instant::now());
            default_microphone(e)
                .and_then(|d| id_of(&d))
                .is_ok_and(|id| id != self.id)
        }
    }

    pub(super) struct GameInput {
        source: PcmSource,
        pid: u32,
    }

    impl GameInput {
        pub(super) fn open(pid: u32) -> Result<Self, MediaError> {
            // Só o processo do jogo; sem isso é erro, nunca o som do sistema.
            Ok(GameInput {
                source: PcmSource::open(PcmKind::Process(pid))?,
                pid,
            })
        }
    }

    impl Input for GameInput {
        fn sample_rate(&self) -> u32 {
            self.source.sample_rate
        }

        fn channels(&self) -> u16 {
            self.source.channels
        }

        fn device(&self) -> (String, String) {
            (self.pid.to_string(), "Som do jogo".to_string())
        }

        fn read(&mut self, out: &mut Vec<i16>) -> Result<(), MediaError> {
            self.source.read(out)
        }

        fn ended(&self) -> bool {
            self.source.process_exited()
        }
    }
}
