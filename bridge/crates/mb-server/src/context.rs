//! Estado compartilhado pelos serviços gRPC.

use std::sync::Arc;

use mb_core::Core;
use mb_core::events::{EventFilter, SESSION_CLOSED};
use mb_media::Media;
use mb_peer::PeerHub;
use mb_proto::v1::command::Op;
use mb_proto::v1::{CommandReply, CommandResult};
use tokio_util::sync::CancellationToken;
use tonic::{Response, Status};

use crate::payload;
use crate::quality;
use crate::status::status_from_core;

/// Core + mídia (opcional). Barato de clonar.
#[derive(Clone)]
pub struct ControlContext {
    /// Núcleo do bridge.
    pub core: Arc<Core>,
    /// Input/captura; `None` com `--no-media`.
    pub media: Option<Arc<Media>>,
    /// A sala de co-op (protocolo 1.11).
    pub peers: Arc<PeerHub>,
    /// Cancelado quando o servidor encerra (termina os streams de eventos abertos).
    shutdown: CancellationToken,
}

impl std::fmt::Debug for ControlContext {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("ControlContext")
            .field("core", &self.core)
            .field("media", &self.media.is_some())
            .finish()
    }
}

impl ControlContext {
    /// Cria o contexto.
    pub fn new(core: Arc<Core>, media: Option<Arc<Media>>) -> Self {
        let game = Arc::downgrade(&core);
        let peers = PeerHub::new(move |session, frame| {
            if let Some(core) = game.upgrade() {
                core.send_coop_poses(session, frame);
            }
        });
        let room = Arc::downgrade(&peers);
        core.set_coop_sink(Box::new(move |session, frame| {
            if let Some(room) = room.upgrade() {
                room.poses(session, frame);
            }
        }));
        // Fechou o jogo: a sala espera ele voltar.
        if let Ok(runtime) = tokio::runtime::Handle::try_current() {
            let room = Arc::downgrade(&peers);
            let mut closed = core.events().subscribe(EventFilter {
                types: vec![SESSION_CLOSED.to_string()],
                ..EventFilter::all()
            });
            runtime.spawn(async move {
                while let Some(event) = closed.recv().await {
                    let Some(room) = room.upgrade() else { break };
                    room.session_closed(&event.session);
                }
            });
            let room = Arc::downgrade(&peers);
            let mut told = core.events().subscribe(EventFilter {
                types: vec![quality::TYPE.to_string()],
                ..EventFilter::all()
            });
            runtime.spawn(async move {
                let mut lines = quality::Lines::default();
                while let Some(event) = told.recv().await {
                    let Some(room) = room.upgrade() else { break };
                    if let Some(line) = lines.line(&event, &room.state()) {
                        tracing::info!("{line}");
                    }
                }
            });
        }
        Self {
            core,
            media,
            peers,
            shutdown: CancellationToken::new(),
        }
    }

    /// Token de encerramento do servidor.
    pub fn shutdown_token(&self) -> &CancellationToken {
        &self.shutdown
    }

    /// Executa uma operação de jogo na sessão.
    pub async fn run(&self, session: &str, op: Op) -> Result<CommandResult, Status> {
        self.core
            .execute(session, op)
            .await
            .map_err(status_from_core)
    }

    /// Executa e devolve o `CommandReply`.
    pub async fn reply(&self, session: &str, op: Op) -> Result<Response<CommandReply>, Status> {
        let result = self.run(session, op).await?;
        Ok(Response::new(payload::reply(result)))
    }

    /// Mídia ativa ou `UNAVAILABLE`.
    pub fn media(&self) -> Result<&Arc<Media>, Status> {
        self.media.as_ref().ok_or_else(|| {
            Status::unavailable("mb-media desativado (bridge iniciado com --no-media)")
        })
    }

    /// `process_id` da sessão pedida (para captura de janela/áudio do jogo).
    /// `session` vazio = sem alvo de sessão (`None`).
    pub fn target_pid(&self, session: &str) -> Result<Option<u32>, Status> {
        if session.trim().is_empty() {
            return Ok(None);
        }
        let info = self.core.session_info(session).map_err(status_from_core)?;
        Ok((info.process_id != 0).then_some(info.process_id))
    }
}
