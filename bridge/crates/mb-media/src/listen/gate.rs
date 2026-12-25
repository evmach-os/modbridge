//! Quando começa e quando termina uma fala: o volume é o primeiro filtro (barato) e o detector de
//! fala decide. Tudo em memória; o que não é fala é apagado na hora.
//!
//! ```text
//! silêncio ──volume ≥ disparo──▶ avaliando ──voz por tempo suficiente──▶ fala ──sem VOZ por
//!     ▲                             │                                      │    `end_silence`──▶ trecho
//!     └──volume abaixo do disparo───┴── ruído descartado                   └─ `max_ms` ▶ trecho e segue
//! ```
//!
//! O fim é por silêncio de FALA, não de volume: com ventilador ou música por baixo, o volume nunca
//! cairia e o trecho não acabaria.

use std::collections::VecDeque;

use super::dsp::{RATE, rms_db};
use super::vad::{FRAME, Vad};

/// Milissegundos por janela do detector.
pub(crate) const FRAME_MS: u32 = (FRAME as u32 * 1000) / RATE;
/// O volume só "fecha" este tanto abaixo do disparo (histerese).
const HYSTERESIS_DB: f32 = 6.0;
/// Janelas com volume baixo toleradas antes de fechar o filtro (~320 ms).
const VOLUME_HANG: u32 = 10;
/// Ruído contínuo vira um registro no histórico a cada tanto, não um só no fim.
const NOISE_REPORT_MS: u32 = 10_000;

/// Limiares do detector de fala.
#[derive(Debug, Clone, Copy, PartialEq)]
pub(crate) struct Thresholds {
    /// Probabilidade a partir da qual uma janela conta como voz.
    pub on: f32,
    /// Abaixo disto a voz parou.
    pub off: f32,
    /// Voz somada mínima para o trecho valer.
    pub min_speech_ms: u32,
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub(crate) struct GateSettings {
    pub trigger_db: f32,
    pub thresholds: Thresholds,
    pub pre_roll_ms: u32,
    pub end_silence_ms: u32,
    pub max_ms: u32,
    /// Apertar para falar: a tecla abre e fecha o trecho (o detector só confere se houve voz).
    pub push_to_talk: bool,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum GateState {
    Silence,
    /// Há volume, mas o detector diz que não é fala.
    Noise,
    Speech,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum EndReason {
    Silence,
    MaxDuration,
    KeyReleased,
    Stopped,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum DiscardReason {
    /// Passou do volume, mas não era voz.
    Noise,
    /// Voz curta demais.
    TooShort,
    /// Apertou para falar e não falou.
    NoSpeech,
}

#[derive(Debug, Clone, PartialEq)]
pub(crate) struct Segment {
    /// 16 kHz mono, já com o volume de captação.
    pub samples: Vec<f32>,
    pub reason: EndReason,
    pub voiced_ms: u32,
    /// Média do detector nas janelas com voz.
    pub probability: f32,
    pub rms_db: f32,
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub(crate) struct Discarded {
    pub reason: DiscardReason,
    pub duration_ms: u32,
    /// Maior probabilidade de voz vista no trecho.
    pub probability: f32,
    pub rms_db: f32,
}

#[derive(Debug, Clone, PartialEq)]
pub(crate) enum GateEvent {
    Segment(Segment),
    Discarded(Discarded),
}

/// O que se acumulou desde que o volume abriu.
#[derive(Default)]
struct Open {
    frames: u32,
    voiced: u32,
    voiced_probability: f32,
    max_probability: f32,
    max_rms_db: f32,
    /// Janelas seguidas sem voz.
    unvoiced_run: u32,
}

pub(crate) struct Gate {
    settings: GateSettings,
    vad: Vad,
    state: GateState,
    /// Últimas janelas (pré-gravação) e, falando, o trecho inteiro.
    pre_roll: VecDeque<Vec<f32>>,
    segment: Vec<f32>,
    /// A tecla está abrindo um trecho.
    keyed: bool,
    open: Option<Open>,
    volume_low_run: u32,
    probability: f32,
}

fn frames(ms: u32) -> u32 {
    ms.div_ceil(FRAME_MS)
}

impl Gate {
    pub(crate) fn new(settings: GateSettings) -> Self {
        Gate {
            settings,
            vad: Vad::new(),
            state: GateState::Silence,
            pre_roll: VecDeque::new(),
            segment: Vec::new(),
            keyed: false,
            open: None,
            volume_low_run: 0,
            probability: 0.0,
        }
    }

    /// Troca os ajustes sem perder o que está sendo ouvido.
    pub(crate) fn set_settings(&mut self, settings: GateSettings) {
        if settings.push_to_talk != self.settings.push_to_talk {
            self.clear();
        }
        self.settings = settings;
    }

    pub(crate) fn state(&self) -> GateState {
        self.state
    }

    /// Última probabilidade de voz (0 com o volume fechado: o detector nem roda).
    pub(crate) fn probability(&self) -> f32 {
        self.probability
    }

    /// Apaga tudo o que está em memória (mudo, troca de dispositivo).
    pub(crate) fn clear(&mut self) {
        self.vad.reset();
        self.state = GateState::Silence;
        self.pre_roll.clear();
        self.segment = Vec::new();
        self.keyed = false;
        self.open = None;
        self.volume_low_run = 0;
        self.probability = 0.0;
    }

    /// Uma janela de [`FRAME`] amostras (já com o volume de captação aplicado). `key_down` só conta
    /// no modo apertar-para-falar.
    pub(crate) fn push(&mut self, frame: &[f32], key_down: bool) -> Option<GateEvent> {
        let level = rms_db(frame);
        if self.settings.push_to_talk {
            return self.push_keyed(frame, level, key_down);
        }

        if self.open.is_none() {
            if level < self.settings.trigger_db {
                self.remember(frame);
                return None;
            }
            self.start_open(level);
            // O detector tem memória: recomeça e ouve a pré-gravação antes, para não errar o começo.
            if !self.pre_roll.is_empty() {
                self.vad.reset();
            }
            for earlier in &self.pre_roll {
                self.vad.probability(earlier);
            }
        }

        let p = self.vad.probability(frame);
        self.probability = p;
        let voiced = self.track(p, level);
        if level < self.settings.trigger_db - HYSTERESIS_DB {
            self.volume_low_run += 1;
        } else {
            self.volume_low_run = 0;
        }
        if self.state == GateState::Speech {
            self.segment.extend_from_slice(frame);
            return self.continue_speech();
        }

        self.remember(frame);
        if voiced {
            // Começo de fala: tudo o que está na pré-gravação entra no trecho.
            self.state = GateState::Speech;
            self.segment = self.pre_roll.drain(..).flatten().collect();
            let open = self.open.as_mut().expect("aberto");
            // Ruído anterior no mesmo volume não conta na duração da fala.
            open.frames = 1;
            open.max_rms_db = level;
            return None;
        }
        self.state = GateState::Noise;
        let open = self.open.as_ref().expect("aberto");
        let closed = self.volume_low_run >= VOLUME_HANG;
        if closed || open.frames >= frames(NOISE_REPORT_MS) {
            let event = self.discard(DiscardReason::Noise);
            if !closed {
                self.start_open(level);
            }
            return Some(event);
        }
        None
    }

    /// Fecha o que estiver aberto (parar de ouvir): entrega a fala em andamento, se houver.
    pub(crate) fn finish(&mut self) -> Option<GateEvent> {
        let event = (self.state == GateState::Speech).then(|| self.close(EndReason::Stopped));
        self.clear();
        event
    }

    fn start_open(&mut self, level: f32) {
        self.open = Some(Open {
            max_rms_db: level,
            ..Default::default()
        });
        self.volume_low_run = 0;
    }

    fn remember(&mut self, frame: &[f32]) {
        self.pre_roll.push_back(frame.to_vec());
        // Além da pré-gravação pedida, a própria janela em que a voz foi reconhecida.
        while self.pre_roll.len() > frames(self.settings.pre_roll_ms) as usize + 1 {
            self.pre_roll.pop_front();
        }
    }

    fn track(&mut self, p: f32, level: f32) -> bool {
        let t = self.settings.thresholds;
        let speaking = self.state == GateState::Speech;
        let open = self.open.as_mut().expect("aberto");
        open.frames += 1;
        open.max_probability = open.max_probability.max(p);
        open.max_rms_db = open.max_rms_db.max(level);
        let voiced = p >= t.on || (speaking && p >= t.off);
        if voiced {
            open.voiced += 1;
            open.voiced_probability += p;
            open.unvoiced_run = 0;
        } else {
            open.unvoiced_run += 1;
        }
        voiced
    }

    fn continue_speech(&mut self) -> Option<GateEvent> {
        let open = self.open.as_ref().expect("aberto");
        let length = self.segment.len() as u64 * 1000 / RATE as u64;
        if open.unvoiced_run >= frames(self.settings.end_silence_ms) {
            Some(self.close(EndReason::Silence))
        } else if length >= self.settings.max_ms as u64 {
            Some(self.close(EndReason::MaxDuration))
        } else {
            None
        }
    }

    fn push_keyed(&mut self, frame: &[f32], level: f32, key_down: bool) -> Option<GateEvent> {
        if !self.keyed {
            self.remember(frame);
            if !key_down {
                return None;
            }
            self.keyed = true;
            self.state = GateState::Speech;
            self.start_open(level);
            self.vad.reset();
            let earlier: Vec<Vec<f32>> = self.pre_roll.drain(..).collect();
            for f in &earlier {
                self.probability = self.vad.probability(f);
                self.track(self.probability, rms_db(f));
                self.segment.extend_from_slice(f);
            }
            return None;
        }
        self.probability = self.vad.probability(frame);
        self.track(self.probability, level);
        self.segment.extend_from_slice(frame);
        let length = self.segment.len() as u64 * 1000 / RATE as u64;
        if !key_down {
            self.keyed = false;
            Some(self.close(EndReason::KeyReleased))
        } else if length >= self.settings.max_ms as u64 {
            let event = self.close(EndReason::MaxDuration);
            self.state = GateState::Speech;
            self.start_open(level);
            Some(event)
        } else {
            None
        }
    }

    /// Termina o trecho em andamento: entrega, ou descarta se faltou voz.
    fn close(&mut self, reason: EndReason) -> GateEvent {
        let open = self.open.as_ref().expect("aberto");
        let voiced_ms = open.voiced * FRAME_MS;
        if voiced_ms < self.settings.thresholds.min_speech_ms {
            return self.discard(if reason == EndReason::KeyReleased && open.voiced == 0 {
                DiscardReason::NoSpeech
            } else {
                DiscardReason::TooShort
            });
        }
        let probability = open.voiced_probability / open.voiced as f32;
        let samples = std::mem::take(&mut self.segment);
        let event = GateEvent::Segment(Segment {
            rms_db: rms_db(&samples),
            samples,
            reason,
            voiced_ms,
            probability,
        });
        self.rest();
        event
    }

    fn discard(&mut self, reason: DiscardReason) -> GateEvent {
        let open = self.open.as_ref().expect("aberto");
        let event = GateEvent::Discarded(Discarded {
            reason,
            duration_ms: open.frames * FRAME_MS,
            probability: open.max_probability,
            rms_db: open.max_rms_db,
        });
        self.segment = Vec::new();
        self.rest();
        event
    }

    fn rest(&mut self) {
        self.open = None;
        self.volume_low_run = 0;
        self.state = GateState::Silence;
        self.probability = 0.0;
    }
}
