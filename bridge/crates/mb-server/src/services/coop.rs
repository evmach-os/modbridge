//! `Coop`: a sala entre computadores (CONTRACTS §26) e as primitivas de co-op no jogo.

use std::collections::HashMap;

use mb_peer::{
    AttachOptions, HostOptions, INCOMPLETE, JoinOptions, Meeting, PeerError, ReachOptions,
    RelayTicket,
};
use mb_proto::v1::command::Op;
use mb_proto::v1::coop_request::Action;
use mb_proto::v1::coop_server::Coop;
use mb_proto::v1::coop_update::Update;
use mb_proto::v1::{
    Capability, CommandReply, CoopApproveRequest, CoopAttachRequest, CoopDescribeRequest,
    CoopExpect, CoopHostRequest, CoopIdentity, CoopInviteInfo, CoopItem, CoopJoinRequest,
    CoopKickRequest, CoopLeaveRequest, CoopPeekRequest, CoopReach, CoopRequest, CoopRoom,
    CoopRoomRequest, CoopSendRequest, CoopSignal, CoopUpdate, CoopWatchRequest, value::Kind,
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
    /// A sessão da sala e a velocidade que o jogo informa; vazia = o jogo está fechado.
    fn game(
        &self,
        requested: &str,
        requirements: &HashMap<String, String>,
    ) -> Result<(String, f32), Status> {
        if without_game(requested, requirements) {
            return Ok((String::new(), 0.0));
        }
        let session = self.session(requested)?;
        let info = (self.ctx.core.session_info(&session)).map_err(status_from_core)?;
        Ok((session, max_speed(&info.capabilities)))
    }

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

/// Pedido para uma sala com o jogo ainda fechado?
fn without_game(session: &str, requirements: &HashMap<String, String>) -> bool {
    session.is_empty() && requirements.contains_key(INCOMPLETE)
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

/// Um sinal tem uns 300 bytes.
const MAX_SIGNAL: usize = 2048;

fn wrong(field: &str) -> Status {
    Status::invalid_argument(format!("{field} inválido"))
}

fn slot(value: u32) -> Result<u8, Status> {
    u8::try_from(value).map_err(|_| wrong("`slot`"))
}

fn fingerprint(hex: &str) -> Option<[u8; 32]> {
    let mut out = [0u8; 32];
    if hex.len() != 64 || !hex.is_ascii() {
        return None;
    }
    for (i, b) in out.iter_mut().enumerate() {
        *b = u8::from_str_radix(&hex[2 * i..2 * i + 2], 16).ok()?;
    }
    Some(out)
}

fn reach(r: CoopReach) -> Result<ReachOptions, Status> {
    let relay = r.relay.map(|t| {
        Ok::<_, Status>(RelayTicket {
            addresses: t.addresses,
            ticket: t.ticket.try_into().map_err(|_| wrong("`ticket`"))?,
            key: t.key.try_into().map_err(|_| wrong("`key`"))?,
        })
    });
    Ok(ReachOptions {
        stun: r.stun,
        relay: relay.transpose()?,
        relay_only: r.relay_only,
    })
}

fn meeting(m: mb_proto::v1::CoopMeeting) -> Result<Meeting, Status> {
    Ok(Meeting {
        slot: slot(m.slot)?,
        secret: m.key.try_into().map_err(|_| wrong("`key`"))?,
        reach: reach(m.reach.unwrap_or_default())?,
    })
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
        PeerError::Port(..)
        | PeerError::Unreachable
        | PeerError::NoPath(_)
        | PeerError::Lost(_) => Status::unavailable(text),
        PeerError::Internal(_) => Status::internal(text),
    }
}

#[tonic::async_trait]
impl Coop for CoopService {
    async fn host(&self, request: Request<CoopHostRequest>) -> Result<Response<CoopRoom>, Status> {
        let r = request.into_inner();
        let port = u16::try_from(r.port)
            .map_err(|_| Status::invalid_argument("`port` vai de 0 a 65535"))?;
        let (session, max_speed) = self.game(&r.session, &r.requirements)?;
        let options = HostOptions {
            max_speed,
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
            session: self.game(&r.session, &r.requirements)?.0,
            name: r.player_name,
            invite: r.invite,
            requirements: r.requirements,
            meeting: r.meeting.map(meeting).transpose()?,
        };
        self.ctx
            .peers
            .join(options)
            .await
            .map(Response::new)
            .map_err(status)
    }

    async fn identify(
        &self,
        _request: Request<CoopRoomRequest>,
    ) -> Result<Response<CoopIdentity>, Status> {
        let fingerprint = self.ctx.peers.identify().map_err(status)?;
        Ok(Response::new(CoopIdentity { fingerprint }))
    }

    async fn reach(&self, request: Request<CoopReach>) -> Result<Response<CoopRoom>, Status> {
        let options = reach(request.into_inner())?;
        let room = self.ctx.peers.reach(options).await;
        room.map(Response::new).map_err(status)
    }

    async fn expect(&self, request: Request<CoopExpect>) -> Result<Response<CoopRoom>, Status> {
        let r = request.into_inner();
        let print = match r.fingerprint.as_str() {
            "" => None,
            hex => Some(fingerprint(hex).ok_or_else(|| wrong("`fingerprint`"))?),
        };
        let room = self.ctx.peers.expect(slot(r.slot)?, print);
        room.map(Response::new).map_err(status)
    }

    async fn signal(&self, request: Request<CoopSignal>) -> Result<Response<CoopRoom>, Status> {
        let r = request.into_inner();
        if r.data.len() > MAX_SIGNAL {
            return Err(status(PeerError::TooBig));
        }
        let done = self.ctx.peers.signal(slot(r.slot)?, &r.data);
        done.map_err(status)?;
        Ok(Response::new(CoopRoom::default()))
    }

    async fn attach(
        &self,
        request: Request<CoopAttachRequest>,
    ) -> Result<Response<CoopRoom>, Status> {
        let r = request.into_inner();
        let (session, max_speed) = self.game(&r.session, &r.requirements)?;
        let options = AttachOptions {
            session,
            requirements: r.requirements,
            max_speed,
        };
        self.ctx
            .peers
            .attach(options)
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
/// Quantos cabem num grupo.
const MAX_MEMBERS: usize = 64;
const MAX_NOTICE: usize = 1024;
const MAX_KEY: usize = 128;
const MAX_INVITE: usize = 255;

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
        Some(Action::Respawn(a)) if a.place.len() > MAX_KEY || a.fallen.len() > MAX_MARKS => {
            Some("`place` tem até 128 bytes, e `fallen`, até 256 chaves")
        }
        Some(Action::Terms(a))
            if [a.foe_health, a.boss_health]
                .iter()
                .any(|n| !(*n == 0.0 || (0.1..=10.0).contains(n))) =>
        {
            Some("`foe_health` e `boss_health` vão de 0.1 a 10, ou zero")
        }
        Some(Action::Terms(a)) if a.difficulty.len() > MAX_KEY => {
            Some("`difficulty` tem até 128 bytes")
        }
        Some(Action::Confirmed(a))
            if [&a.places, &a.coming, &a.entity_ids, &a.refused]
                .iter()
                .any(|l| l.len() > MAX_MARKS || l.iter().any(|t| t.len() > MAX_KEY)) =>
        {
            Some("cada lista de `confirmed` tem até 256 textos de até 128 bytes")
        }
        Some(Action::Summon(a)) => entity(&a.entity_id),
        Some(Action::Invite(a)) if a.send.len() > MAX_INVITE => Some("`send` tem até 255 bytes"),
        Some(Action::Menu(a)) if a.notice.len() > MAX_NOTICE => Some("`notice` tem até 1024 bytes"),
        Some(Action::Menu(a))
            if a.people.len() > MAX_MEMBERS
                || a.asks.len() > MAX_MEMBERS
                || a.people.iter().any(|p| p.name.len() > MAX_KEY)
                || (a.asks.iter()).any(|q| q.name.len() > MAX_KEY || q.peer.len() > MAX_KEY) =>
        {
            Some("`people` e `asks` têm até 64 pessoas, com até 128 bytes em cada texto")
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
        Some(Action::ProgressApply(a))
            if a.marks.iter().any(|m| {
                m.choice.len() > MAX_KEY
                    || m.once.len() > MAX_KEY
                    || m.members.len() > MAX_MEMBERS
                    || (m.members.iter()).any(|m| m.id.trim().is_empty() || m.id.len() > MAX_KEY)
            }) =>
        {
            Some("`choice` e `once` têm até 128 bytes, e `members`, até 64 pessoas com `id`")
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
                    ..Default::default()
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
