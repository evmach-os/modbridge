//! Ajustes de cada fonte: padrões, limites e a sensibilidade da fala (medida à parte para o
//! microfone e para o som do jogo, onde há música por baixo da voz).

use mb_proto::v1::{ListenConfig, ListenSource, SpeechSensitivity};

use super::gate::{GateSettings, Thresholds};
use crate::MediaError;

const DEFAULT_PRE_ROLL_MS: u32 = 300;
const DEFAULT_END_SILENCE_MS: u32 = 700;
const DEFAULT_MAX_MS: u32 = 15_000;

#[derive(Debug, Clone, PartialEq)]
pub(crate) struct ListenSettings {
    pub source: ListenSource,
    pub device_id: String,
    pub gain_db: f32,
    pub gate: GateSettings,
    /// Tecla virtual do Windows para falar (0 = nenhuma).
    pub talk_key: u32,
    pub muted: bool,
    /// Só microfone: descontar o que este computador está tocando.
    pub cancel_echo: bool,
}

pub(crate) fn thresholds(source: ListenSource, sensitivity: SpeechSensitivity) -> Thresholds {
    use SpeechSensitivity::{High, Low};
    let game = source == ListenSource::Game;
    let (on, min_speech_ms) = match (sensitivity, game) {
        (Low, false) => (0.75, 250),
        (High, false) => (0.35, 90),
        (_, false) => (0.5, 160),
        (Low, true) => (0.85, 450),
        (High, true) => (0.5, 250),
        (_, true) => (0.7, 350),
    };
    Thresholds {
        on,
        off: on - 0.15,
        min_speech_ms,
    }
}

fn number(
    value: Option<f32>,
    default: f32,
    min: f32,
    max: f32,
    name: &str,
) -> Result<f32, MediaError> {
    let v = value.unwrap_or(default);
    if !v.is_finite() || !(min..=max).contains(&v) {
        return Err(MediaError::invalid(format!(
            "{name} vai de {min} a {max} dB (recebido {v})"
        )));
    }
    Ok(v)
}

fn time(
    value: Option<u32>,
    default: u32,
    min: u32,
    max: u32,
    name: &str,
) -> Result<u32, MediaError> {
    let v = value.unwrap_or(default);
    if !(min..=max).contains(&v) {
        return Err(MediaError::invalid(format!(
            "{name} vai de {min} a {max} ms (recebido {v})"
        )));
    }
    Ok(v)
}

impl ListenSettings {
    pub(crate) fn from_config(c: &ListenConfig) -> Result<Self, MediaError> {
        let source = c.source();
        if source == ListenSource::Unspecified {
            return Err(MediaError::invalid(
                "diga a fonte: microfone ou som do jogo",
            ));
        }
        let mut thresholds = thresholds(source, c.sensitivity());
        if c.min_speech_ms.is_some() {
            thresholds.min_speech_ms = time(c.min_speech_ms, 0, 0, 3_000, "min_speech_ms")?;
        }
        Ok(ListenSettings {
            source,
            device_id: c.device_id.trim().to_string(),
            gain_db: number(c.gain_db, 0.0, -30.0, 30.0, "gain_db")?,
            gate: GateSettings {
                trigger_db: number(c.trigger_db, -45.0, -80.0, 0.0, "trigger_db")?,
                thresholds,
                pre_roll_ms: time(c.pre_roll_ms, DEFAULT_PRE_ROLL_MS, 0, 2_000, "pre_roll_ms")?,
                end_silence_ms: time(
                    c.end_silence_ms,
                    DEFAULT_END_SILENCE_MS,
                    200,
                    5_000,
                    "end_silence_ms",
                )?,
                max_ms: time(c.max_ms, DEFAULT_MAX_MS, 1_000, 28_000, "max_ms")?,
                // Apertar para falar é só do microfone.
                push_to_talk: c.push_to_talk && source == ListenSource::Microphone,
            },
            talk_key: c.talk_key,
            muted: c.muted,
            cancel_echo: c.cancel_echo && source == ListenSource::Microphone,
        })
    }
}
