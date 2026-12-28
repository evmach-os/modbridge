//! `Coop`: a sala entre computadores (CONTRACTS §26) e as primitivas de co-op no jogo.

use mb_peer::{HostOptions, JoinOptions, PeerError};
use mb_proto::v1::command::Op;
use mb_proto::v1::coop_request::Action;
use mb_proto::v1::coop_server::Coop;
use mb_proto::v1::coop_update::Update;
use mb_proto::v1::{
    Capability, CommandReply, CoopApproveRequest, CoopDescribeRequest, CoopHostRequest,
    CoopInviteInfo, CoopItem, CoopJoinRequest, CoopKickRequest, CoopLeaveRequest, CoopPeekRequest,
    CoopRequest, CoopRoom, CoopRoomRequest, CoopSendRequest, CoopUpdate, CoopWatchRequest,
    value::Kind,
};
use tokio::sync::broadcast::error::RecvError;
use tokio::sync::mpsc;
use tokio_stream::wrappers::ReceiverStream;
use tonic::{Request, Response, Status};

use crate::context::ControlContext;
use crate::status::status_from_core;

/// Parâmetro de `coop.pose`: a maior velocidade (m/s) que algo alcança neste jogo, veículos inclusive.
const MAX_SPEED: &str = "max_speed_mps";

/// Serviço `Coop`.
#[derive(Debug, Clone)]
pub struct CoopService {
    ctx: ControlContext,
}

impl CoopService {
    /// Cria o serviço.
    pub fn new(ctx: ControlContext) -> Self {
        Self { ctx }
    }

    /// A sessão existe e o jogo sabe fazer co-op. Devolve o id (o pedido pode vir vazio).
    fn session(&self, requested: &str) -> Result<String, Status> {
        let info = self
            .ctx
            .core
            .session_info(requested)
            .map_err(status_from_core)?;
        // Basta dividir o progresso: ver os outros é um extra.
        use mb_core::capability::names::{COOP_PROGRESS, COOP_PUPPET};
        if info
            .capabilities
            .iter()
            .any(|c| c.name == COOP_PUPPET || c.name == COOP_PROGRESS)
        {
            Ok(info.id)
        } else {
            Err(Status::unimplemented(format!(
                "{}: este jogo ainda não tem co-op pelo ModBridge",
                info.id
            )))
        }
    }
}

/// O que o jogo do host informa em `max_speed_mps` (0 = nada: vale o padrão da sala).
fn max_speed(capabilities: &[Capability]) -> f32 {
    let pose = capabilities
        .iter()
        .find(|c| c.name == mb_core::capability::names::COOP_POSE);
    match pose
        .and_then(|c| c.params.get(MAX_SPEED))
        .and_then(|v| v.kind.as_ref())
    {
        Some(Kind::DoubleValue(v)) => *v as f32,
        Some(Kind::IntValue(v)) => *v as f32,
        _ => 0.0,
    }
}

fn status(e: PeerError) -> Status {
    let text = e.to_string();
    match e {
        PeerError::BadInvite | PeerError::TooBig => Status::invalid_argument(text),
        PeerError::Busy | PeerError::NoRoom | PeerError::NotHost => {
            Status::failed_precondition(text)
        }
        PeerError::UnknownPeer(_) => Status::not_found(text),
        PeerError::Refused(_) => Status::permission_denied(text),
        PeerError::Port(..) | PeerError::Unreachable(_) | PeerError::Lost(_) => {
            Status::unavailable(text)
        }
        PeerError::Internal(_) => Status::internal(text),
    }
}

#[tonic::async_trait]
impl Coop for CoopService {
    async fn host(&self, request: Request<CoopHostRequest>) -> Result<Response<CoopRoom>, Status> {
        let r = request.into_inner();
        let port = u16::try_from(r.port)
            .map_err(|_| Status::invalid_argument("`port` vai de 0 a 65535"))?;
        let session = self.session(&r.session)?;
        let info = self
            .ctx
            .core
            .session_info(&session)
            .map_err(status_from_core)?;
        let options = HostOptions {
            max_speed: max_speed(&info.capabilities),
            session,
            name: r.player_name,
            port,
            address: r.address,
            max_players: r.max_players,
            requirements: r.requirements,
        };
        self.ctx
            .peers
            .host(options)
            .await
            .map(Response::new)
            .map_err(status)
    }

    async fn join(&self, request: Request<CoopJoinRequest>) -> Result<Response<CoopRoom>, Status> {
        let r = request.into_inner();
        let options = JoinOptions {
            session: self.session(&r.session)?,
            name: r.player_name,
            invite: r.invite,
            requirements: r.requirements,
        };
        self.ctx
            .peers
            .join(options)
            .await
            .map(Response::new)
            .map_err(status)
    }

    async fn peek(
        &self,
        request: Request<CoopPeekRequest>,
    ) -> Result<Response<CoopInviteInfo>, Status> {
        self.ctx
            .peers
            .peek(&request.into_inner().invite)
            .await
            .map(Response::new)
            .map_err(status)
    }

    async fn describe(
        &self,
        request: Request<CoopDescribeRequest>,
    ) -> Result<Response<CoopRoom>, Status> {
        self.ctx
            .peers
            .describe(request.into_inner().rules)
            .map(Response::new)
            .map_err(status)
    }

    async fn approve(
        &self,
        request: Request<CoopApproveRequest>,
    ) -> Result<Response<CoopRoom>, Status> {
        let r = request.into_inner();
        self.ctx
            .peers
            .approve(r.peer, r.accept, &r.reason)
            .map(Response::new)
            .map_err(status)
    }

    async fn kick(&self, request: Request<CoopKickRequest>) -> Result<Response<CoopRoom>, Status> {
        let r = request.into_inner();
        self.ctx
            .peers
            .kick(r.peer, &r.reason)
            .map(Response::new)
            .map_err(status)
    }

    async fn leave(
        &self,
        request: Request<CoopLeaveRequest>,
    ) -> Result<Response<CoopRoom>, Status> {
        Ok(Response::new(
            self.ctx.peers.leave(&request.into_inner().reason),
        ))
    }

    async fn get_room(
        &self,
        _request: Request<CoopRoomRequest>,
    ) -> Result<Response<CoopRoom>, Status> {
        Ok(Response::new(self.ctx.peers.state()))
    }

    async fn send(&self, request: Request<CoopSendRequest>) -> Result<Response<CoopRoom>, Status> {
        let r = request.into_inner();
        self.ctx
            .peers
            .send(r.peer, &r.topic, r.data)
            .map_err(status)?;
        Ok(Response::new(CoopRoom::default()))
    }

    async fn control(
        &self,
        request: Request<CoopRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let r = request.into_inner();
        validate(&r)?;
        let session = r.session.clone();
        self.ctx.reply(&session, Op::Coop(r)).await
    }

    type WatchStream = ReceiverStream<Result<CoopUpdate, Status>>;

    async fn watch(
        &self,
        _request: Request<CoopWatchRequest>,
    ) -> Result<Response<Self::WatchStream>, Status> {
        let (asks, mut updates) = self.ctx.peers.watch_asks();
        let mut first = vec![CoopUpdate {
            update: Some(Update::Room(self.ctx.peers.state())),
        }];
        first.extend(asks);
        let shutdown = self.ctx.shutdown_token().clone();
        let (tx, rx) = mpsc::channel(256);
        tokio::spawn(async move {
            for update in first {
                if tx.send(Ok(update)).await.is_err() {
                    return;
                }
            }
            loop {
                let update = tokio::select! {
                    _ = shutdown.cancelled() => break,
                    _ = tx.closed() => break,
                    u = updates.recv() => u,
                };
                let item = match update {
                    Ok(u) => Ok(u),
                    // Perder mensagem de regra (dano, loot) em silêncio desencontraria os jogos: quem ouve recomeça.
                    Err(RecvError::Lagged(n)) => {
                        Err(Status::data_loss(format!("{n} novidades da sala perdidas")))
                    }
                    Err(RecvError::Closed) => break,
                };
                let failed = item.is_err();
                if tx.send(item).await.is_err() || failed {
                    break;
                }
            }
        });
        Ok(Response::new(ReceiverStream::new(rx)))
    }
}

/// Marcas de progresso por pedido, e o tamanho da chave.
const MAX_MARKS: usize = 256;
const MAX_KEY: usize = 128;

const ITEMS: &str = "cada item exige `id` e `count` > 0";

fn bad_items(items: &[CoopItem]) -> bool {
    items.iter().any(|i| i.count <= 0 || i.id.is_empty())
}

fn validate(r: &CoopRequest) -> Result<(), Status> {
    let key = |k: u32| (k == 0).then_some("exige `key` > 0");
    let entity = |id: &str| id.trim().is_empty().then_some("exige `entity_id`");
    let finite = |v: &Option<mb_proto::v1::Vec3>| {
        v.as_ref()
            .is_some_and(|v| !(v.x.is_finite() && v.y.is_finite() && v.z.is_finite()))
            .then_some("posição inválida")
    };
    let problem = match &r.action {
        None => Some("exige uma ação"),
        Some(Action::Stream(s))
            if s.enabled && s.period_ms != 0 && !(10..=1000).contains(&s.period_ms) =>
        {
            Some("`period_ms` vai de 10 a 1000")
        }
        Some(Action::Share(a)) => key(a.key),
        Some(Action::Unshare(a)) => key(a.key),
        Some(Action::PuppetSpawn(a)) => key(a.key).or(finite(&a.position)),
        Some(Action::PuppetBind(a)) => key(a.key).or(entity(&a.entity_id)),
        Some(Action::PuppetRemove(a)) => key(a.key),
        Some(Action::PuppetEquip(a)) => key(a.key),
        Some(Action::PuppetAction(a)) => key(a.key),
        Some(Action::Life(a))
            if ![a.health, a.max_health, a.damage]
                .iter()
                .all(|v| v.is_finite() && *v >= 0.0) =>
        {
            Some("vida e dano são números finitos >= 0")
        }
        Some(Action::Guard(a)) => entity(&a.entity_id),
        Some(Action::LootRead(a)) => entity(&a.entity_id),
        Some(Action::LootLock(a)) => entity(&a.entity_id),
        Some(Action::Door(a)) => entity(&a.entity_id),
        Some(Action::LootTake(a)) if bad_items(&a.items) => Some(ITEMS),
        Some(Action::LootRemove(a)) if bad_items(&a.items) => Some(ITEMS),
        Some(Action::LootRemove(a)) => entity(&a.entity_id),
        Some(Action::Experience(a)) if !(a.amount.is_finite() && a.amount > 0.0) => {
            Some("`amount` é um número finito > 0")
        }
        Some(Action::ProgressApply(a)) if a.marks.is_empty() || a.marks.len() > MAX_MARKS => {
            Some("`marks` leva de 1 a 256 marcas")
        }
        Some(Action::ProgressApply(a))
            if a.marks
                .iter()
                .any(|m| m.key.trim().is_empty() || m.key.len() > MAX_KEY || m.state == 0) =>
        {
            Some("cada marca exige `key` (até 128 bytes) e `state` > 0")
        }
        _ => None,
    };
    problem.map_or(Ok(()), |p| {
        Err(Status::invalid_argument(format!("`coop`: {p}")))
    })
}

#[cfg(test)]
mod tests {
    use mb_proto::v1::{CoopExperience, CoopLootRemove, Value};

    use super::*;

    #[test]
    fn the_speed_limit_comes_from_the_game() {
        let pose = |kind| Capability {
            name: "coop.pose".into(),
            version: 1,
            params: [(MAX_SPEED.to_string(), Value { kind })].into(),
        };
        assert_eq!(max_speed(&[pose(Some(Kind::DoubleValue(110.0)))]), 110.0);
        assert_eq!(max_speed(&[pose(Some(Kind::IntValue(90)))]), 90.0);
        assert_eq!(
            max_speed(&[pose(Some(Kind::StringValue("muito".into())))]),
            0.0
        );
        assert_eq!(max_speed(&[]), 0.0);
    }

    #[test]
    fn progress_marks_are_checked() {
        let ok = |marks: Vec<(&str, u32)>| {
            let marks = marks
                .into_iter()
                .map(|(key, state)| mb_proto::v1::CoopProgressMark {
                    key: key.into(),
                    state,
                })
                .collect();
            validate(&CoopRequest {
                session: String::new(),
                action: Some(Action::ProgressApply(mb_proto::v1::CoopProgressApply {
                    marks,
                })),
            })
            .is_ok()
        };
        assert!(ok(vec![("porta:1", 1), ("chefe:1", 2)]));
        assert!(!ok(vec![]));
        assert!(!ok(vec![("porta:1", 0)]), "nada volta ao começo");
        assert!(!ok(vec![(" ", 1)]));
        assert!(!ok(vec![(&"x".repeat(129), 1)]));
        assert!(!ok(vec![("a", 1); 257]));
    }

    #[test]
    fn loot_remove_and_experience_are_checked() {
        let ask = |action| {
            validate(&CoopRequest {
                session: String::new(),
                action: Some(action),
            })
            .is_ok()
        };
        let items = |count| {
            vec![CoopItem {
                id: "ouro".into(),
                count,
                ..Default::default()
            }]
        };
        assert!(ask(Action::LootRemove(CoopLootRemove {
            entity_id: "1".into(),
            items: items(2)
        })));
        assert!(!ask(Action::LootRemove(CoopLootRemove {
            entity_id: "1".into(),
            items: items(0)
        })));
        assert!(!ask(Action::LootRemove(CoopLootRemove {
            entity_id: String::new(),
            items: items(2)
        })));
        assert!(ask(Action::Experience(CoopExperience {
            entity_id: String::new(),
            amount: 50.0
        })));
        for amount in [0.0, -1.0, f64::NAN, f64::INFINITY] {
            assert!(!ask(Action::Experience(CoopExperience {
                entity_id: String::new(),
                amount
            })));
        }
    }
}
