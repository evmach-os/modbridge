//! `Listening`: ouvir o microfone e o som do jogo (CONTRACTS §23), via `mb-media`.
//!
//! Toda chamada exige a chave que o Studio deu ao processo do bridge: script, IA e outros programas
//! que falam com o Control API recebem `PERMISSION_DENIED`. O áudio vai só para quem abriu a
//! chamada; o dispositivo fecha quando ela termina, por qualquer motivo.

use mb_proto::v1::listening_server::Listening;
use mb_proto::v1::{
    EntityRef, Event, HeardSpeech, ListAudioDevicesRequest, ListAudioDevicesResponse, ListenConfig,
    ListenSource, ListenUpdate, PublishHeardResponse, Value,
};
use tokio::sync::mpsc;
use tokio_stream::wrappers::ReceiverStream;
use tonic::{Request, Response, Status, Streaming};

use crate::context::ControlContext;
use crate::status::{status_from_core, status_from_media};

/// Metadado com a chave.
pub const KEY_METADATA: &str = "x-modbridge-audio-key";

/// Serviço `Listening`.
#[derive(Debug, Clone)]
pub struct ListeningService {
    ctx: ControlContext,
}

impl ListeningService {
    /// Cria o serviço.
    pub fn new(ctx: ControlContext) -> Self {
        Self { ctx }
    }

    fn authorize<T>(&self, request: &Request<T>) -> Result<(), Status> {
        let media = self.ctx.media()?;
        let key = request
            .metadata()
            .get(KEY_METADATA)
            .and_then(|v| v.to_str().ok());
        if media.config().listening.allows(key) {
            Ok(())
        } else {
            Err(Status::permission_denied(
                "ouvir o microfone ou o jogo só pode ser ligado pelo usuário, na tela Áudio do \
                 ModBridge Studio",
            ))
        }
    }
}

#[tonic::async_trait]
impl Listening for ListeningService {
    async fn list_audio_devices(
        &self,
        request: Request<ListAudioDevicesRequest>,
    ) -> Result<Response<ListAudioDevicesResponse>, Status> {
        self.authorize(&request)?;
        let microphones = self
            .ctx
            .media()?
            .microphones()
            .await
            .map_err(status_from_media)?;
        Ok(Response::new(ListAudioDevicesResponse { microphones }))
    }

    type ListenStream = ReceiverStream<Result<ListenUpdate, Status>>;

    async fn listen(
        &self,
        request: Request<Streaming<ListenConfig>>,
    ) -> Result<Response<Self::ListenStream>, Status> {
        self.authorize(&request)?;
        let mut configs = request.into_inner();
        let first = configs
            .message()
            .await?
            .ok_or_else(|| Status::invalid_argument("mande os ajustes da escuta primeiro"))?;
        let process_id = if first.source() == ListenSource::Game {
            let info = self
                .ctx
                .core
                .session_info(&first.session)
                .map_err(status_from_core)?;
            (info.process_id != 0).then_some(info.process_id)
        } else {
            None
        };
        let mut listener = self
            .ctx
            .media()?
            .listen(&first, process_id)
            .map_err(status_from_media)?;

        let (tx, rx) = mpsc::channel(32);
        let shutdown = self.ctx.shutdown_token().clone();
        // Ao sair daqui, por qualquer caminho, o `listener` cai e o dispositivo fecha.
        tokio::spawn(async move {
            loop {
                tokio::select! {
                    _ = shutdown.cancelled() => break,
                    _ = tx.closed() => break,
                    config = configs.message() => match config {
                        Ok(Some(config)) => {
                            if let Err(e) = listener.configure(&config) {
                                let _ = tx.send(Err(status_from_media(e))).await;
                                break;
                            }
                        }
                        // Quem abriu parou de mandar ou caiu: parar de ouvir.
                        Ok(None) | Err(_) => break,
                    },
                    update = listener.next() => match update {
                        Some(update) => {
                            if tx.send(Ok(update)).await.is_err() {
                                break;
                            }
                        }
                        None => break,
                    },
                }
            }
        });
        Ok(Response::new(ReceiverStream::new(rx)))
    }

    async fn publish_heard(
        &self,
        request: Request<HeardSpeech>,
    ) -> Result<Response<PublishHeardResponse>, Status> {
        self.authorize(&request)?;
        let heard = request.into_inner();
        let text = heard.text.trim();
        if text.is_empty() {
            return Err(Status::invalid_argument("fala sem texto"));
        }
        let kind = match heard.source() {
            ListenSource::Microphone => "player.voice",
            ListenSource::Game => "hearing.speech",
            ListenSource::Unspecified => {
                return Err(Status::invalid_argument("diga a fonte da fala"));
            }
        };
        let session = self
            .ctx
            .core
            .session_info(&heard.session)
            .map_err(status_from_core)?;
        let data = [
            ("text", Value::from(text)),
            ("confidence", Value::from(heard.confidence as f64)),
            ("duration_ms", Value::from(heard.duration_ms)),
            ("language", Value::from(heard.language.as_str())),
            (
                "push_to_talk",
                Value::from(heard.push_to_talk && heard.source() == ListenSource::Microphone),
            ),
        ];
        self.ctx.core.events().publish(Event {
            r#type: kind.to_string(),
            session: session.id,
            timestamp_ms: mb_proto::time::now_unix_ms(),
            source: (!heard.player_id.is_empty()).then(|| EntityRef {
                id: heard.player_id,
                ..Default::default()
            }),
            data: data.into_iter().map(|(k, v)| (k.to_string(), v)).collect(),
            ..Default::default()
        });
        Ok(Response::new(PublishHeardResponse {}))
    }
}
