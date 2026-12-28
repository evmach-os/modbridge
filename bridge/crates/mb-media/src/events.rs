//! Eventos das ferramentas de mídia (CONTRACTS §15).
//!
//! O `mb-media` não conhece o barramento de eventos do `mb-core`: ele publica [`MediaEvent`]s
//! num `tokio::sync::broadcast` ([`crate::Media::subscribe_media_events`]) e o `mb-server`
//! repassa cada um para `core.events().publish(...)` com [`MediaEvent::into_event`].
//!
//! Tipos (`kind`): `media.screenshot`, `media.audio_clip`, `media.video_clip`,
//! `media.replay_saved` e `media.error`. `session = None` quando a fonte é o sistema (sem
//! sessão); os campos de `data` seguem a tabela de CONTRACTS §15.

use mb_proto::v1::{Event, Value};
use tokio::sync::broadcast;

/// Tipos de evento emitidos pelas ferramentas de mídia.
pub mod kind {
    /// Print salvo (`path`, `width`, `height`, `format`, `size_bytes`).
    pub const SCREENSHOT: &str = "media.screenshot";
    /// Clipe de áudio salvo (`path`, `duration_ms`, `reason`, `rms_db`, `peak_db`,
    /// `sample_rate`, `channels`, `size_bytes`, `data` opcional).
    pub const AUDIO_CLIP: &str = "media.audio_clip";
    /// Clipe de vídeo contínuo salvo (`path`, `duration_ms`, `width`, `height`, `fps`,
    /// `has_audio`, `size_bytes`).
    pub const VIDEO_CLIP: &str = "media.video_clip";
    /// Replay salvo (como `media.video_clip` + `label`).
    pub const REPLAY_SAVED: &str = "media.replay_saved";
    /// Falha em segundo plano (`tool`: `screenshot` | `audio_clips` | `video`; `message`).
    pub const ERROR: &str = "media.error";
}

/// Evento de uma ferramenta de mídia, pronto para virar um `mb_proto::v1::Event`.
#[derive(Debug, Clone, PartialEq)]
pub struct MediaEvent {
    /// Tipo (`media.screenshot`, `media.audio_clip`...; veja [`kind`]).
    pub kind: String,
    /// Sessão de origem; `None` quando a fonte é o sistema.
    pub session: Option<String>,
    /// Unix epoch, em milissegundos.
    pub timestamp_ms: i64,
    /// Campos do evento (CONTRACTS §15), na ordem em que foram montados.
    pub data: Vec<(String, Value)>,
}

impl MediaEvent {
    /// Cria um evento com o instante atual.
    pub fn new(kind: &str, session: Option<String>, data: Vec<(String, Value)>) -> Self {
        MediaEvent {
            kind: kind.to_string(),
            session: session.filter(|s| !s.trim().is_empty()),
            timestamp_ms: mb_proto::time::now_unix_ms(),
            data,
        }
    }

    /// Valor de um campo de `data`, se houver.
    pub fn get(&self, key: &str) -> Option<&Value> {
        self.data.iter().find(|(k, _)| k == key).map(|(_, v)| v)
    }

    /// Converte para o `Event` do protocolo (`type`, `session`, `timestamp_ms`, `data`).
    pub fn into_event(self) -> Event {
        Event {
            r#type: self.kind,
            session: self.session.unwrap_or_default(),
            timestamp_ms: self.timestamp_ms,
            data: self.data.into_iter().collect(),
            ..Default::default()
        }
    }
}

impl From<MediaEvent> for Event {
    fn from(ev: MediaEvent) -> Self {
        ev.into_event()
    }
}

/// Eventos guardados por assinante lento antes de `Lagged`.
const CHANNEL_CAPACITY: usize = 256;

/// Lado emissor (clonável, usado pelas threads das ferramentas).
#[derive(Debug, Clone)]
pub(crate) struct EventSink {
    tx: broadcast::Sender<MediaEvent>,
}

#[cfg_attr(not(windows), allow(dead_code))]
impl EventSink {
    pub(crate) fn new() -> Self {
        let (tx, _rx) = broadcast::channel(CHANNEL_CAPACITY);
        EventSink { tx }
    }

    pub(crate) fn subscribe(&self) -> broadcast::Receiver<MediaEvent> {
        self.tx.subscribe()
    }

    /// Publica (sem assinantes, o evento é descartado).
    pub(crate) fn emit(&self, ev: MediaEvent) {
        let _ = self.tx.send(ev);
    }

    /// Publica `media.error` (`tool`, `message`).
    pub(crate) fn error(&self, tool: &str, session: Option<String>, message: impl Into<String>) {
        let message = message.into();
        self.emit(MediaEvent::new(
            kind::ERROR,
            session,
            vec![
                ("tool".to_string(), Value::from(tool)),
                ("message".to_string(), Value::from(message)),
            ],
        ));
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn into_event_keeps_fields() {
        let ev = MediaEvent::new(
            kind::SCREENSHOT,
            Some("mock-1".to_string()),
            vec![
                ("path".to_string(), Value::from("C:\\x.png")),
                ("width".to_string(), Value::from(640u32)),
            ],
        );
        assert_eq!(ev.get("width").and_then(Value::as_i64), Some(640));
        let e = ev.clone().into_event();
        assert_eq!(e.r#type, "media.screenshot");
        assert_eq!(e.session, "mock-1");
        assert_eq!(e.timestamp_ms, ev.timestamp_ms);
        assert_eq!(
            e.data.get("path").and_then(Value::as_str),
            Some("C:\\x.png")
        );
    }

    #[test]
    fn empty_session_is_none() {
        let ev = MediaEvent::new(kind::ERROR, Some("  ".to_string()), Vec::new());
        assert_eq!(ev.session, None);
        assert_eq!(ev.into_event().session, "");
    }

    #[tokio::test]
    async fn sink_broadcasts_errors() {
        let sink = EventSink::new();
        let mut rx = sink.subscribe();
        sink.error("video", None, "falhou");
        let ev = rx.recv().await.unwrap();
        assert_eq!(ev.kind, kind::ERROR);
        assert_eq!(ev.get("tool").and_then(Value::as_str), Some("video"));
        assert_eq!(ev.get("message").and_then(Value::as_str), Some("falhou"));
    }
}
