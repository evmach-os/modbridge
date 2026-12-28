//! Ouvir o microfone e o som do jogo (CONTRACTS §23): capta em memória, separa o que é fala e
//! entrega os trechos a quem abriu a escuta. Nada vai para o disco nem para os eventos do bridge.
//!
//! O dispositivo só fica aberto enquanto existir um [`Listener`] sem mudo: soltar o `Listener`
//! fecha o dispositivo em até ~100 ms.

mod dsp;
mod gate;
mod input;
mod settings;
#[cfg(test)]
mod tests;
mod vad;

use std::path::PathBuf;
use std::sync::Arc;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::mpsc::{Receiver, Sender, TryRecvError};
use std::time::{Duration, Instant};

use mb_proto::v1::listen_update::Kind;
use mb_proto::v1::{
    AudioDevice, ListenConfig, ListenDiscarded, ListenLevel, ListenOpened, ListenSegment,
    ListenSource, ListenState, ListenUpdate,
};
use tokio::sync::mpsc;
use tracing::{info, warn};

use self::dsp::{FLOOR_DB, Gain, ToMono16k, to_db};
use self::gate::{DiscardReason, EndReason, Gate, GateEvent, GateState, Segment};
use self::input::{Input, Opener};
use self::settings::ListenSettings;
use self::vad::FRAME;
use crate::MediaError;

/// Intervalo do medidor.
const LEVEL_EVERY: Duration = Duration::from_millis(100);
/// Espera entre tentativas de reabrir o dispositivo.
const RETRY_EVERY: Duration = Duration::from_secs(1);
const POLL: Duration = Duration::from_millis(50);
/// Mensagens guardadas se quem ouve atrasar; os medidores são os primeiros a cair.
const CHANNEL: usize = 128;

/// Quem pode ouvir e, em testes, de onde (CONTRACTS §23).
#[derive(Clone, Default)]
pub struct ListeningConfig {
    /// Chave exigida em cada chamada. `None` = ninguém ouve por este bridge.
    pub key: Option<String>,
    /// WAV no lugar do microfone (testes: nenhum dispositivo é aberto).
    pub fake_microphone: Option<PathBuf>,
    /// WAV no lugar do som do jogo.
    pub fake_game: Option<PathBuf>,
}

impl std::fmt::Debug for ListeningConfig {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("ListeningConfig")
            .field("key", &self.key.as_ref().map(|_| "***"))
            .field("fake_microphone", &self.fake_microphone)
            .field("fake_game", &self.fake_game)
            .finish()
    }
}

impl ListeningConfig {
    /// `MODBRIDGE_AUDIO_KEY`, `MODBRIDGE_AUDIO_FAKE_MIC` e `MODBRIDGE_AUDIO_FAKE_GAME`.
    pub fn from_env() -> Self {
        let var = |name| std::env::var_os(name).filter(|v| !v.is_empty());
        ListeningConfig {
            key: var("MODBRIDGE_AUDIO_KEY").and_then(|v| v.into_string().ok()),
            fake_microphone: var("MODBRIDGE_AUDIO_FAKE_MIC").map(PathBuf::from),
            fake_game: var("MODBRIDGE_AUDIO_FAKE_GAME").map(PathBuf::from),
        }
    }

    /// A chave confere? Compara sem atalho, para o tempo não revelar o prefixo certo.
    pub fn allows(&self, key: Option<&str>) -> bool {
        let (Some(expected), Some(key)) = (self.key.as_deref(), key) else {
            return false;
        };
        expected.len() == key.len()
            && expected
                .bytes()
                .zip(key.bytes())
                .fold(0, |acc, (a, b)| acc | (a ^ b))
                == 0
    }
}

/// Uma escuta por vez de cada fonte.
#[derive(Default)]
pub(crate) struct Listening {
    microphone: Arc<AtomicBool>,
    game: Arc<AtomicBool>,
}

/// Uma escuta aberta. Soltar encerra e fecha o dispositivo.
pub struct Listener {
    source: ListenSource,
    settings: Sender<ListenSettings>,
    updates: mpsc::Receiver<ListenUpdate>,
    stop: Arc<AtomicBool>,
}

impl Drop for Listener {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Release);
    }
}

impl Listener {
    /// Próxima novidade; `None` quando a escuta terminou (o jogo fechou).
    pub async fn next(&mut self) -> Option<ListenUpdate> {
        self.updates.recv().await
    }

    /// Troca os ajustes na hora (volume, disparo, mudo, dispositivo...).
    pub fn configure(&self, config: &ListenConfig) -> Result<(), MediaError> {
        let settings = ListenSettings::from_config(config)?;
        if settings.source != self.source {
            return Err(MediaError::invalid("a fonte de uma escuta aberta não muda"));
        }
        let _ = self.settings.send(settings);
        Ok(())
    }
}

/// Devolve a vaga da fonte quando a thread termina de verdade (dispositivo já fechado).
struct Slot(Arc<AtomicBool>);

impl Drop for Slot {
    fn drop(&mut self) {
        self.0.store(false, Ordering::Release);
    }
}

impl Listening {
    pub(crate) fn listen(
        &self,
        env: &ListeningConfig,
        config: &ListenConfig,
        process_id: Option<u32>,
    ) -> Result<Listener, MediaError> {
        let source = config.source();
        let fake = match source {
            ListenSource::Game => env.fake_game.clone(),
            _ => env.fake_microphone.clone(),
        };
        self.listen_to(
            config,
            input::opener(source, process_id, fake),
            input::key_down,
        )
    }

    fn listen_to(
        &self,
        config: &ListenConfig,
        opener: Opener,
        key_down: fn(u32) -> bool,
    ) -> Result<Listener, MediaError> {
        let settings = ListenSettings::from_config(config)?;
        let source = settings.source;
        let slot = match source {
            ListenSource::Game => &self.game,
            _ => &self.microphone,
        };
        if slot.swap(true, Ordering::AcqRel) {
            return Err(MediaError::unavailable("esta fonte já está sendo ouvida"));
        }
        let slot = Slot(slot.clone());
        let (settings_tx, settings_rx) = std::sync::mpsc::channel();
        let (updates_tx, updates) = mpsc::channel(CHANNEL);
        let stop = Arc::new(AtomicBool::new(false));
        let worker = Worker {
            gate: Gate::new(settings.gate),
            gain: Gain::new(settings.gain_db),
            settings,
            incoming: settings_rx,
            updates: updates_tx,
            stop: stop.clone(),
            opener,
            key_down,
            problem: String::new(),
        };
        std::thread::Builder::new()
            .name("mb-media-listen".into())
            .spawn(move || {
                let _slot = slot;
                #[cfg(windows)]
                let _com = crate::util::ComGuard::mta();
                worker.run();
            })
            .map_err(|e| {
                MediaError::failed(format!("não foi possível criar a thread da escuta: {e}"))
            })?;
        Ok(Listener {
            source,
            settings: settings_tx,
            updates,
            stop,
        })
    }
}

pub(crate) fn microphones() -> Result<Vec<AudioDevice>, MediaError> {
    input::microphones()
}

struct Worker {
    settings: ListenSettings,
    gate: Gate,
    gain: Gain,
    incoming: Receiver<ListenSettings>,
    updates: mpsc::Sender<ListenUpdate>,
    stop: Arc<AtomicBool>,
    opener: Opener,
    key_down: fn(u32) -> bool,
    /// Último aviso mandado (não repete o mesmo a cada tentativa).
    problem: String,
}

/// O que o medidor junta entre um envio e outro.
struct Meter {
    peak: f32,
    power: f32,
    samples: usize,
    limited: bool,
    sent: Instant,
}

impl Meter {
    fn new() -> Self {
        Meter {
            peak: 0.0,
            power: 0.0,
            samples: 0,
            limited: false,
            sent: Instant::now(),
        }
    }
}

impl Worker {
    fn run(mut self) {
        info!(source = ?self.settings.source, "escuta aberta");
        while !self.done() {
            if self.settings.muted {
                self.wait(ListenState::Muted);
                continue;
            }
            match (self.opener)(&self.settings) {
                Ok(input) => {
                    self.problem.clear();
                    let (device_id, device_name) = input.device();
                    info!(source = ?self.settings.source, device = %device_name, "ouvindo");
                    self.send(Kind::Opened(ListenOpened {
                        device_id,
                        device_name,
                    }));
                    let ended = self.capture(input);
                    self.gate.clear();
                    if ended {
                        break;
                    }
                }
                Err(e) => {
                    self.report(e.to_string());
                    let until = Instant::now() + RETRY_EVERY;
                    while Instant::now() < until && !self.done() && !self.settings.muted {
                        self.wait(ListenState::WaitingDevice);
                    }
                }
            }
        }
        info!(source = ?self.settings.source, "escuta encerrada; dispositivo solto");
    }

    /// Lê até precisar reabrir (`false`) ou acabar de vez (`true`). Ao sair, `input` fecha.
    fn capture(&mut self, mut input: Box<dyn Input>) -> bool {
        let mut convert = ToMono16k::new(input.sample_rate(), input.channels());
        let (mut pcm, mut mono) = (Vec::new(), Vec::new());
        let mut meter = Meter::new();
        let mut checked = Instant::now();
        let device = self.settings.device_id.clone();
        let cancel_echo = self.settings.cancel_echo;
        loop {
            if self.done() {
                if let Some(event) = self.gate.finish() {
                    self.deliver(event);
                }
                return true;
            }
            if self.settings.muted
                || self.settings.device_id != device
                || self.settings.cancel_echo != cancel_echo
            {
                return false;
            }
            pcm.clear();
            if let Err(e) = input.read(&mut pcm) {
                warn!(error = %e, "escuta: dispositivo perdido; reabrindo");
                self.report(e.to_string());
                return false;
            }
            convert.push(&pcm, &mut mono);
            let key = self.settings.gate.push_to_talk && (self.key_down)(self.settings.talk_key);
            let mut start = 0;
            while mono.len() - start >= FRAME {
                let frame = &mut mono[start..start + FRAME];
                start += FRAME;
                meter.limited |= self.gain.apply(frame);
                meter.peak = frame.iter().fold(meter.peak, |p, v| p.max(v.abs()));
                meter.power += frame.iter().map(|v| v * v).sum::<f32>();
                meter.samples += FRAME;
                if let Some(event) = self.gate.push(frame, key) {
                    self.deliver(event);
                }
            }
            mono.drain(..start);
            if meter.sent.elapsed() >= LEVEL_EVERY && meter.samples > 0 {
                let state = match self.gate.state() {
                    GateState::Silence => ListenState::Silence,
                    GateState::Noise => ListenState::Noise,
                    GateState::Speech => ListenState::Speech,
                };
                self.level(ListenLevel {
                    rms_db: to_db((meter.power / meter.samples as f32).sqrt()),
                    peak_db: to_db(meter.peak),
                    state: state as i32,
                    speech_probability: self.gate.probability(),
                    limited: meter.limited,
                });
                meter = Meter::new();
            }
            if input.outdated() {
                return false;
            }
            if checked.elapsed() >= Duration::from_secs(1) {
                checked = Instant::now();
                if input.ended() {
                    self.report("o jogo fechou".to_string());
                    return true;
                }
            }
        }
    }

    /// Aplica os ajustes que chegaram; `true` = parar.
    fn done(&mut self) -> bool {
        loop {
            match self.incoming.try_recv() {
                Ok(settings) => {
                    self.gain.set_db(settings.gain_db);
                    self.gate.set_settings(settings.gate);
                    self.settings = settings;
                }
                Err(TryRecvError::Empty) => break,
                Err(TryRecvError::Disconnected) => return true,
            }
        }
        self.stop.load(Ordering::Acquire) || self.updates.is_closed()
    }

    /// Sem dispositivo aberto (mudo ou esperando): só mantém a tela informada.
    fn wait(&mut self, state: ListenState) {
        self.level(ListenLevel {
            rms_db: FLOOR_DB,
            peak_db: FLOOR_DB,
            state: state as i32,
            ..Default::default()
        });
        std::thread::sleep(POLL);
    }

    fn deliver(&mut self, event: GateEvent) {
        match event {
            GateEvent::Segment(s) => self.send(Kind::Segment(segment(s))),
            GateEvent::Discarded(d) => self.send(Kind::Discarded(ListenDiscarded {
                reason: match d.reason {
                    DiscardReason::Noise => "noise",
                    DiscardReason::TooShort => "too_short",
                    DiscardReason::NoSpeech => "no_speech",
                }
                .to_string(),
                duration_ms: d.duration_ms,
                speech_probability: d.probability,
                rms_db: d.rms_db,
            })),
        }
    }

    fn report(&mut self, problem: String) {
        if problem != self.problem {
            self.send(Kind::Problem(problem.clone()));
            self.problem = problem;
        }
    }

    fn level(&self, level: ListenLevel) {
        // Atrasado, o medidor é o primeiro a cair: as falas precisam do espaço.
        if self.updates.capacity() > CHANNEL / 2 {
            self.send(Kind::Level(level));
        }
    }

    fn send(&self, kind: Kind) {
        if let Err(mpsc::error::TrySendError::Full(_)) =
            self.updates.try_send(ListenUpdate { kind: Some(kind) })
        {
            warn!("escuta: quem ouve está atrasado; uma mensagem foi descartada");
        }
    }
}

fn segment(s: Segment) -> ListenSegment {
    ListenSegment {
        duration_ms: (s.samples.len() as u64 * 1000 / dsp::RATE as u64) as u32,
        pcm: s
            .samples
            .iter()
            .flat_map(|v| ((v.clamp(-1.0, 1.0) * 32767.0).round() as i16).to_le_bytes())
            .collect(),
        voiced_ms: s.voiced_ms,
        speech_probability: s.probability,
        rms_db: s.rms_db,
        reason: match s.reason {
            EndReason::Silence => "silence",
            EndReason::MaxDuration => "max_duration",
            EndReason::KeyReleased => "key_released",
            EndReason::Stopped => "stopped",
        }
        .to_string(),
    }
}
