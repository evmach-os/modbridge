//! `Vr`: estado, poses, botões e vibração (protocolo 1.13), e as regras de gestos (1.14).

use std::time::Duration;

use mb_proto::v1::command::Op;
use mb_proto::v1::vr_server::Vr;
use mb_proto::v1::{
    CommandReply, VrFrame, VrFrameRequest, VrHand, VrHapticsRequest, VrRulesClearRequest,
    VrRulesQuery, VrRulesRequest, VrRulesState, VrStatus, VrStatusRequest, VrWatchRequest,
};
use tokio::sync::mpsc;
use tokio_stream::wrappers::ReceiverStream;
use tonic::{Request, Response, Status};

use crate::context::ControlContext;
use crate::status::status_from_core;

const MAX_HZ: u32 = 30;
const DEFAULT_HZ: u32 = 20;
const MAX_HAPTICS_MS: u32 = 5000;

/// Serviço `Vr`.
#[derive(Debug, Clone)]
pub struct VrService {
    ctx: ControlContext,
}

impl VrService {
    /// Cria o serviço.
    pub fn new(ctx: ControlContext) -> Self {
        Self { ctx }
    }
}

#[tonic::async_trait]
impl Vr for VrService {
    type WatchStream = ReceiverStream<Result<VrFrame, Status>>;

    async fn get_status(
        &self,
        request: Request<VrStatusRequest>,
    ) -> Result<Response<VrStatus>, Status> {
        let session = request.into_inner().session;
        self.ctx
            .core
            .vr_status(&session)
            .map(Response::new)
            .map_err(status_from_core)
    }

    async fn get_frame(
        &self,
        request: Request<VrFrameRequest>,
    ) -> Result<Response<VrFrame>, Status> {
        let session = request.into_inner().session;
        self.ctx
            .core
            .vr_frame(&session)
            .map(Response::new)
            .map_err(status_from_core)
    }

    async fn watch(
        &self,
        request: Request<VrWatchRequest>,
    ) -> Result<Response<Self::WatchStream>, Status> {
        let req = request.into_inner();
        let hz = match req.max_hz {
            0 => DEFAULT_HZ,
            hz @ 1..=MAX_HZ => hz,
            _ => {
                return Err(Status::invalid_argument(format!(
                    "Vr.Watch: `max_hz` vai de 1 a {MAX_HZ}"
                )));
            }
        };
        let mut frames = self
            .ctx
            .core
            .watch_vr(&req.session)
            .map_err(status_from_core)?;
        frames.mark_changed(); // o que já existe sai primeiro
        let shutdown = self.ctx.shutdown_token().clone();
        // Um só à espera: cliente lento recebe o mais novo, não uma fila de velhos.
        let (tx, rx) = mpsc::channel(1);
        tokio::spawn(async move {
            let mut pace = tokio::time::interval(Duration::from_secs(1) / hz);
            pace.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Delay);
            loop {
                let next = async {
                    pace.tick().await;
                    let slot = tx.reserve().await.ok()?;
                    Some((slot, frames.changed().await))
                };
                let (slot, changed) = tokio::select! {
                    _ = shutdown.cancelled() => break,
                    _ = tx.closed() => break,
                    next = next => match next {
                        Some(next) => next,
                        None => break,
                    },
                };
                if changed.is_err() {
                    slot.send(Err(Status::unavailable("a sessão do jogo fechou")));
                    break;
                }
                let frame = frames
                    .borrow_and_update()
                    .as_ref()
                    .map(|seen| seen.frame.clone());
                if let Some(frame) = frame {
                    slot.send(Ok(frame));
                }
            }
        });
        Ok(Response::new(ReceiverStream::new(rx)))
    }

    async fn haptics(
        &self,
        request: Request<VrHapticsRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        validate(&req)?;
        self.ctx
            .core
            .check_vr_haptics(&req.session)
            .map_err(status_from_core)?;
        let session = req.session.clone();
        self.ctx.reply(&session, Op::VrHaptics(req)).await
    }

    type SetRulesStream = ReceiverStream<Result<VrRulesState, Status>>;

    async fn set_rules(
        &self,
        request: Request<VrRulesRequest>,
    ) -> Result<Response<Self::SetRulesStream>, Status> {
        let core = self.ctx.core.clone();
        let shutdown = self.ctx.shutdown_token().clone();
        let (tx, rx) = mpsc::channel(4);
        // Em tarefa própria: se quem pediu cair no meio, a tabela que o jogo aceitou ainda precisa sair.
        tokio::spawn(async move {
            let mut hold = match core.set_vr_rules(request.into_inner()).await {
                Ok(hold) => hold,
                Err(e) => {
                    let _ = tx.send(Err(status_from_core(e))).await;
                    return;
                }
            };
            while let Some(state) = core.held_vr_rules(&hold).await {
                // Quem não lê também não segura a fila dos outros: só o aviso se perde.
                if let Err(mpsc::error::TrySendError::Closed(_)) = tx.try_send(Ok(state)) {
                    break;
                }
                let changed = tokio::select! {
                    _ = shutdown.cancelled() => false,
                    _ = tx.closed() => false,
                    changed = hold.changed() => changed,
                };
                if !changed {
                    break;
                }
            }
            core.release_vr_rules(&hold).await;
        });
        Ok(Response::new(ReceiverStream::new(rx)))
    }

    async fn clear_rules(
        &self,
        request: Request<VrRulesClearRequest>,
    ) -> Result<Response<VrRulesState>, Status> {
        let r = request.into_inner();
        let core = self.ctx.core.clone();
        let task = tokio::spawn(async move { core.clear_vr_rules(&r.session, &r.holder).await });
        match task.await {
            Ok(done) => done.map(Response::new).map_err(status_from_core),
            Err(e) => Err(Status::internal(format!("Vr.ClearRules: {e}"))),
        }
    }

    async fn get_rules(
        &self,
        request: Request<VrRulesQuery>,
    ) -> Result<Response<VrRulesState>, Status> {
        let session = request.into_inner().session;
        let state = self.ctx.core.vr_rules(&session).await;
        state.map(Response::new).map_err(status_from_core)
    }
}

fn validate(req: &VrHapticsRequest) -> Result<(), Status> {
    if !matches!(
        VrHand::try_from(req.hand),
        Ok(VrHand::Left | VrHand::Right | VrHand::Both)
    ) {
        return Err(Status::invalid_argument(
            "Vr.Haptics exige `hand` (esquerda, direita ou as duas)",
        ));
    }
    if !(0.0..=1.0).contains(&req.strength) {
        return Err(Status::invalid_argument(
            "Vr.Haptics: `strength` vai de 0 a 1",
        ));
    }
    if req.strength > 0.0 && !(1..=MAX_HAPTICS_MS).contains(&req.duration_ms) {
        return Err(Status::invalid_argument(format!(
            "Vr.Haptics: `duration_ms` vai de 1 a {MAX_HAPTICS_MS}"
        )));
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn haptics_limits() {
        let ok = |hand: VrHand, strength, duration_ms| {
            validate(&VrHapticsRequest {
                hand: hand as i32,
                strength,
                duration_ms,
                ..Default::default()
            })
            .is_ok()
        };
        assert!(ok(VrHand::Left, 0.5, 100) && ok(VrHand::Both, 1.0, 5000));
        assert!(ok(VrHand::Right, 0.0, 0), "0 = parar");
        assert!(!ok(VrHand::Unspecified, 0.5, 100));
        assert!(
            !ok(VrHand::Left, 1.1, 100)
                && !ok(VrHand::Left, -0.1, 100)
                && !ok(VrHand::Left, f32::NAN, 100)
        );
        assert!(!ok(VrHand::Left, 0.5, 0) && !ok(VrHand::Left, 0.5, 5001));
    }
}
