//! A sala: estado, host, convidado e o vaivém das mensagens.

use std::collections::{BTreeMap, HashMap};
use std::net::{Ipv4Addr, SocketAddr};
use std::sync::Arc;
use std::sync::atomic::{AtomicU64, Ordering};
use std::time::{Duration, Instant};

use mb_proto::v1::coop_update::Update;
use mb_proto::v1::{
    CoopClosed, CoopInviteInfo, CoopJoinAsked, CoopMessage, CoopPeer, CoopPoseFrame, CoopRole,
    CoopRoom, CoopUpdate,
};
use parking_lot::Mutex;
use quinn::{Connection, Endpoint};
use ring::rand::{SecureRandom, SystemRandom};
use tokio::sync::{broadcast, mpsc, oneshot};
use tracing::{debug, info, warn};

use crate::wire::{self, Body};
use crate::{DEFAULT_PORT, Invite, MAX_MESSAGE, MAX_PLAYERS, MAX_RULES, PeerError, pose, tls};

const HOST_ID: u32 = 1;
/// Quando o host não escolhe.
const DEFAULT_PLAYERS: u32 = 4;
const APPROVAL: Duration = Duration::from_secs(60);
const HELLO: Duration = Duration::from_secs(5);
/// Quanto tempo a vaga de quem caiu fica guardada.
const RESUME: Duration = Duration::from_secs(10);
/// Conexões ainda sem aprovação ao mesmo tempo (quem não tem o convite não enche a sala de pedidos).
const MAX_KNOCKING: usize = 8;
const OUT_QUEUE: usize = 1024;

/// Abrir uma sala.
#[derive(Debug, Clone, Default)]
pub struct HostOptions {
    pub session: String,
    pub name: String,
    pub port: u16,
    pub address: String,
    pub max_players: u32,
    pub requirements: HashMap<String, String>,
    /// Mais rápido que isto (m/s) é salto impossível, segundo o jogo do host (0 = 60; o teto é 150).
    pub max_speed: f32,
}

/// Bytes que passaram pela placa de rede com as ligações de agora (com o cabeçalho do QUIC, sem os 28 de IP e UDP).
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct Traffic {
    pub sent: u64,
    pub received: u64,
    pub datagrams_sent: u64,
}

/// Entrar numa sala.
#[derive(Debug, Clone, Default)]
pub struct JoinOptions {
    pub session: String,
    pub name: String,
    pub invite: String,
    pub requirements: HashMap<String, String>,
}

struct Member {
    name: String,
    resume: Vec<u8>,
    link: Option<Link>,
    lost_at: Option<Instant>,
    rtt_ms: u32,
    loss: f64,
}

#[derive(Clone)]
struct Link {
    connection: Connection,
    out: mpsc::Sender<Body>,
}

struct Room {
    generation: u64,
    role: CoopRole,
    session: String,
    self_id: u32,
    invite: String,
    secret: [u8; 16],
    port: u16,
    max_players: u32,
    max_speed: f32,
    rules: Vec<u8>,
    requirements: HashMap<String, String>,
    members: BTreeMap<u32, Member>,
    /// Quem está entrando. Aprovado (sem `answer`), o número continua reservado até ele estar em `members`.
    asking: HashMap<u32, Asking>,
    knocking: usize,
    endpoint: Endpoint,
}

type PoseSink = Box<dyn Fn(&str, CoopPoseFrame) + Send + Sync>;

/// O dono da sala deste bridge (no máximo uma).
pub struct PeerHub {
    room: Mutex<Option<Room>>,
    updates: broadcast::Sender<CoopUpdate>,
    /// Entrega as poses recebidas ao jogo da sessão.
    sink: PoseSink,
    generation: AtomicU64,
}

impl std::fmt::Debug for PeerHub {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("PeerHub").finish_non_exhaustive()
    }
}

/// Onde abrir a porta para falar com `address`: numa sala deste computador para ele mesmo (testes e medição), só nele, sem
/// expor nada à rede nem gerar o aviso do firewall.
fn listen_on(address: &str) -> Ipv4Addr {
    let here = address.eq_ignore_ascii_case("localhost")
        || address.parse::<Ipv4Addr>().is_ok_and(|ip| ip.is_loopback());
    if here {
        Ipv4Addr::LOCALHOST
    } else {
        Ipv4Addr::UNSPECIFIED
    }
}

fn random<const N: usize>() -> Result<[u8; N], PeerError> {
    let mut out = [0u8; N];
    SystemRandom::new()
        .fill(&mut out)
        .map_err(|_| PeerError::Internal("sem gerador aleatório".into()))?;
    Ok(out)
}

fn same(a: &[u8], b: &[u8]) -> bool {
    // Tempo constante: o tempo da resposta não conta quantos bytes do segredo acertaram.
    a.len() == b.len() && a.iter().zip(b).fold(0u8, |acc, (x, y)| acc | (x ^ y)) == 0
}

fn clean_name(name: &str) -> String {
    let n: String = name.chars().filter(|c| !c.is_control()).take(32).collect();
    let n = n.trim();
    if n.is_empty() {
        "Jogador".into()
    } else {
        n.to_string()
    }
}

/// O que difere entre os dois lados, numa frase. `None` = tudo igual.
fn difference(host: &HashMap<String, String>, guest: &HashMap<String, String>) -> Option<String> {
    let mut keys: Vec<&String> = host.keys().chain(guest.keys()).collect();
    keys.sort();
    keys.dedup();
    let short =
        |v: Option<&String>| v.map_or("não tem".to_string(), |v| v.chars().take(80).collect());
    let list: Vec<String> = keys
        .into_iter()
        .filter(|k| host.get(*k) != guest.get(*k))
        .take(8)
        .map(|k| {
            format!(
                "{k} (host: {}; você: {})",
                short(host.get(k)),
                short(guest.get(k))
            )
        })
        .collect();
    (!list.is_empty()).then(|| {
        format!(
            "os dois jogos precisam estar iguais. Diferente: {}",
            list.join("; ")
        )
    })
}

/// Um pedido de entrada.
struct Asking {
    who: CoopJoinAsked,
    answer: Option<oneshot::Sender<Result<(), String>>>,
}

impl PeerHub {
    /// `sink(sessão, quadro)` entrega poses ao jogo; é chamada nas tarefas de rede e não pode bloquear.
    pub fn new(sink: impl Fn(&str, CoopPoseFrame) + Send + Sync + 'static) -> Arc<Self> {
        Arc::new(Self {
            room: Mutex::new(None),
            updates: broadcast::channel(1024).0,
            sink: Box::new(sink),
            generation: AtomicU64::new(1),
        })
    }

    /// Novidades da sala.
    pub fn watch(&self) -> broadcast::Receiver<CoopUpdate> {
        self.updates.subscribe()
    }

    /// As novidades, e antes delas os pedidos de entrada ainda sem resposta: quem começa a ouvir depois do pedido não o perde.
    pub fn watch_asks(&self) -> (Vec<CoopUpdate>, broadcast::Receiver<CoopUpdate>) {
        let room = self.room.lock();
        let asks = room
            .iter()
            .flat_map(|r| r.asking.values())
            .filter(|a| a.answer.is_some());
        let asks = asks
            .map(|a| CoopUpdate {
                update: Some(Update::JoinAsked(a.who.clone())),
            })
            .collect();
        (asks, self.updates.subscribe())
    }

    fn publish(&self, update: Update) {
        let _ = self.updates.send(CoopUpdate {
            update: Some(update),
        });
    }

    fn publish_room(&self) {
        self.publish(Update::Room(self.state()));
    }

    /// O estado agora.
    pub fn state(&self) -> CoopRoom {
        let guard = self.room.lock();
        let addresses = crate::addresses()
            .into_iter()
            .map(|(n, a)| format!("{n}: {a}"))
            .collect();
        let Some(room) = guard.as_ref() else {
            return CoopRoom {
                addresses,
                ..Default::default()
            };
        };
        CoopRoom {
            role: room.role as i32,
            invite: room.invite.clone(),
            peers: room
                .members
                .iter()
                .map(|(id, m)| CoopPeer {
                    id: *id,
                    name: m.name.clone(),
                    self_: *id == room.self_id,
                    ready: *id == room.self_id || m.lost_at.is_none(),
                    rtt_ms: m.rtt_ms,
                    loss: m.loss,
                })
                .collect(),
            addresses,
            port: u32::from(room.port),
            self_peer: room.self_id,
            max_players: room.max_players,
        }
    }

    /// Abre a sala (e a porta).
    pub async fn host(self: &Arc<Self>, o: HostOptions) -> Result<CoopRoom, PeerError> {
        if self.room.lock().is_some() {
            return Err(PeerError::Busy);
        }
        let port = if o.port == 0 { DEFAULT_PORT } else { o.port };
        let (config, fingerprint) = tls::server()?;
        let address = if o.address.trim().is_empty() {
            crate::addresses()
                .into_iter()
                .next()
                .map_or_else(|| "127.0.0.1".into(), |(_, a)| a)
        } else {
            o.address.trim().to_string()
        };
        let endpoint = Endpoint::server(config, SocketAddr::from((listen_on(&address), port)))
            .map_err(|e| PeerError::Port(port, e.to_string()))?;
        let port = endpoint.local_addr().map_or(port, |a| a.port());
        let secret = random::<16>()?;
        let invite = Invite {
            address,
            port,
            secret,
            fingerprint,
        }
        .encode();
        let generation = self.generation.fetch_add(1, Ordering::Relaxed);
        {
            let mut guard = self.room.lock();
            if guard.is_some() {
                endpoint.close(0u8.into(), b"");
                return Err(PeerError::Busy);
            }
            *guard = Some(Room {
                generation,
                role: CoopRole::Host,
                session: o.session,
                self_id: HOST_ID,
                invite,
                secret,
                port,
                max_players: if o.max_players == 0 {
                    DEFAULT_PLAYERS
                } else {
                    o.max_players.clamp(2, MAX_PLAYERS)
                },
                max_speed: o.max_speed,
                rules: Vec::new(),
                requirements: o.requirements,
                members: BTreeMap::from([(
                    HOST_ID,
                    Member::present(clean_name(&o.name), Vec::new(), None),
                )]),
                asking: HashMap::new(),
                knocking: 0,
                endpoint: endpoint.clone(),
            });
        }
        info!(port, "sala de co-op aberta");
        tokio::spawn(self.clone().accept(endpoint, generation));
        tokio::spawn(self.clone().housekeeping(generation));
        self.publish_room();
        Ok(self.state())
    }

    async fn accept(self: Arc<Self>, endpoint: Endpoint, generation: u64) {
        while let Some(incoming) = endpoint.accept().await {
            let allowed = self.with(generation, |r| {
                let ok = r.knocking < MAX_KNOCKING;
                if ok {
                    r.knocking += 1;
                }
                ok
            });
            match allowed {
                None => break,
                Some(false) => {
                    incoming.refuse();
                    continue;
                }
                Some(true) => {}
            }
            let hub = self.clone();
            tokio::spawn(async move {
                let entered = hub.greet(incoming, generation).await;
                hub.with(generation, |r| r.knocking = r.knocking.saturating_sub(1));
                match entered {
                    Ok((id, connection, input)) => {
                        hub.serve(generation, id, connection, input).await
                    }
                    Err(e) => debug!("entrada recusada: {e}"),
                }
            });
        }
    }

    /// Host: convite, versões, aprovação. Devolve o participante já na sala.
    async fn greet(
        &self,
        incoming: quinn::Incoming,
        generation: u64,
    ) -> Result<(u32, Connection, quinn::RecvStream), PeerError> {
        let lost = |e: &dyn std::fmt::Display| PeerError::Lost(e.to_string());
        let hello = async {
            let connection = incoming.await.map_err(|e| lost(&e))?;
            let (out, mut input) = connection.accept_bi().await.map_err(|e| lost(&e))?;
            match wire::read(&mut input).await? {
                Body::Join(j) => Ok((connection, out, input, j)),
                _ => Err(PeerError::Lost("esperava o pedido de entrada".into())),
            }
        };
        let (connection, mut out, input, join) = tokio::time::timeout(HELLO, hello)
            .await
            .map_err(|_| PeerError::Lost("demorou a se apresentar".into()))??;

        if join.peek {
            return Err(self.show(&connection, &mut out, &join, generation).await);
        }
        let name = clean_name(&join.name);
        // (id, resposta da aprovação); sem a segunda parte, está voltando de uma queda.
        let decision = self
            .with(
                generation,
                |r| -> Result<(u32, Option<oneshot::Receiver<Result<(), String>>>), String> {
                    invited(r, &join)?;
                    if let Some((id, _)) = r
                        .members
                        .iter()
                        .find(|(_, m)| !m.resume.is_empty() && same(&m.resume, &join.resume))
                    {
                        return Ok((*id, None));
                    }
                    if let Some(text) = difference(&r.requirements, &join.requirements) {
                        return Err(text);
                    }
                    let taken = |id: &u32| r.members.contains_key(id) || r.asking.contains_key(id);
                    let id = (2..=r.max_players)
                        .find(|id| !taken(id))
                        .ok_or("a sala está cheia")?;
                    let (tx, rx) = oneshot::channel();
                    let who = CoopJoinAsked {
                        peer: id,
                        name: name.clone(),
                        address: connection.remote_address().ip().to_string(),
                    };
                    // Com a sala trancada: ou quem ouve recebe agora, ou o acha em `watch_asks`.
                    self.publish(Update::JoinAsked(who.clone()));
                    r.asking.insert(
                        id,
                        Asking {
                            who,
                            answer: Some(tx),
                        },
                    );
                    Ok((id, Some(rx)))
                },
            )
            .ok_or(PeerError::NoRoom)?;
        let (id, answer) = match decision {
            Ok(v) => v,
            Err(text) => return Err(refuse(&connection, &mut out, text).await),
        };
        if let Some(answer) = answer {
            let verdict = tokio::select! {
                v = tokio::time::timeout(APPROVAL, answer) => match v {
                    Ok(Ok(v)) => v,
                    Ok(Err(_)) => Err("a sala foi fechada".into()),
                    Err(_) => Err("o host não respondeu".into()),
                },
                _ = connection.closed() => Err("desistiu".into()),
            };
            if let Err(text) = verdict {
                self.with(generation, |r| r.asking.remove(&id));
                return Err(refuse(&connection, &mut out, text).await);
            }
        }

        let resume = random::<16>()?.to_vec();
        let welcome = wire::write(
            &mut out,
            Body::Welcome(wire::Welcome {
                peer: id,
                resume: resume.clone(),
            }),
        )
        .await;
        if let Err(e) = welcome {
            self.with(generation, |r| r.asking.remove(&id));
            return Err(e);
        }
        let (tx, rx) = mpsc::channel(OUT_QUEUE);
        let link = Link {
            connection: connection.clone(),
            out: tx,
        };
        let old = self
            .with(generation, |r| {
                r.asking.remove(&id);
                r.members
                    .insert(id, Member::present(name.clone(), resume, Some(link)))
                    .and_then(|m| m.link)
            })
            .ok_or(PeerError::NoRoom)?;
        if let Some(old) = old {
            old.connection.close(0u8.into(), b"substituida");
        }
        tokio::spawn(writer(out, rx));
        info!(peer = id, "{name} entrou na sala");
        self.broadcast_roster(generation);
        self.publish_room();
        Ok((id, connection, input))
    }

    /// Host: mostra a sala a quem tem o convite e ainda não quer entrar.
    async fn show(
        &self,
        connection: &Connection,
        out: &mut quinn::SendStream,
        join: &wire::Join,
        generation: u64,
    ) -> PeerError {
        let card = self.with(generation, |r| {
            invited(r, join).map(|()| wire::Card {
                host_name: r
                    .members
                    .get(&HOST_ID)
                    .map(|m| m.name.clone())
                    .unwrap_or_default(),
                players: r.members.len() as u32,
                max_players: r.max_players,
                rules: r.rules.clone(),
            })
        });
        match card {
            None => PeerError::NoRoom,
            Some(Err(text)) => refuse(connection, out, text).await,
            Some(Ok(card)) => {
                last_word(connection, out, Body::Card(card)).await;
                PeerError::Refused("só olhou a sala".into())
            }
        }
    }

    /// Host: lê um convidado até ele cair.
    async fn serve(
        self: Arc<Self>,
        generation: u64,
        id: u32,
        connection: Connection,
        mut input: quinn::RecvStream,
    ) {
        let poses = {
            let (hub, connection) = (self.clone(), connection.clone());
            let max_speed = self.with(generation, |r| r.max_speed).unwrap_or_default();
            tokio::spawn(async move {
                let mut motion = pose::Motion::new(max_speed);
                while let Ok(raw) = connection.read_datagram().await {
                    let Some(mut frame) = pose::accept(&raw, id) else {
                        continue;
                    };
                    motion.check(&mut frame, Instant::now());
                    if frame.poses.is_empty() {
                        continue;
                    }
                    frame.peer = id;
                    let Some((session, others)) =
                        hub.with(generation, |r| (r.session.clone(), r.links_except(id)))
                    else {
                        break;
                    };
                    send_poses(&others, &frame);
                    (hub.sink)(&session, frame);
                }
            })
        };
        let left = loop {
            match wire::read(&mut input).await {
                Ok(Body::Payload(p)) => {
                    self.publish(Update::Message(CoopMessage {
                        peer: id,
                        topic: p.topic,
                        data: p.data,
                    }));
                }
                Ok(Body::Bye(_)) => break true,
                Ok(_) => {}
                Err(e) => {
                    debug!(peer = id, "ligação encerrada: {e}");
                    break false;
                }
            }
        };
        poses.abort();
        let current = self.with(generation, |r| {
            let Some(m) = r.members.get_mut(&id) else {
                return false;
            };
            // Voltou por outra conexão enquanto esta morria: nada a fazer.
            if m.link
                .as_ref()
                .is_none_or(|l| l.connection.stable_id() != connection.stable_id())
            {
                return false;
            }
            if left {
                r.members.remove(&id);
            } else {
                m.link = None;
                m.lost_at = Some(Instant::now());
            }
            true
        });
        if current == Some(true) {
            self.broadcast_roster(generation);
            self.publish_room();
        }
    }

    /// Entra numa sala; volta quando o host aprovar ou recusar.
    pub async fn join(self: &Arc<Self>, o: JoinOptions) -> Result<CoopRoom, PeerError> {
        if self.room.lock().is_some() {
            return Err(PeerError::Busy);
        }
        let invite = Invite::decode(&o.invite)?;
        let mut endpoint = Endpoint::client(SocketAddr::from((listen_on(&invite.address), 0)))
            .map_err(|e| PeerError::Port(0, e.to_string()))?;
        endpoint.set_default_client_config(tls::client(invite.fingerprint)?);
        let mut hello = wire::Join {
            secret: invite.secret.to_vec(),
            name: clean_name(&o.name),
            requirements: o.requirements,
            resume: Vec::new(),
            protocol_minor: mb_proto::PROTOCOL_MINOR,
            peek: false,
        };
        let entered = match knock(&endpoint, &invite, hello.clone(), APPROVAL + HELLO).await {
            Ok(e) => e,
            Err(e) => {
                endpoint.close(0u8.into(), b"");
                return Err(e);
            }
        };
        hello.resume = entered.welcome.resume.clone();
        let generation = self.generation.fetch_add(1, Ordering::Relaxed);
        {
            let mut guard = self.room.lock();
            if guard.is_some() {
                endpoint.close(0u8.into(), b"");
                return Err(PeerError::Busy);
            }
            let id = entered.welcome.peer;
            *guard = Some(Room {
                generation,
                role: CoopRole::Guest,
                session: o.session,
                self_id: id,
                invite: String::new(),
                secret: [0; 16],
                port: 0,
                max_players: 0,
                max_speed: 0.0,
                rules: Vec::new(),
                requirements: HashMap::new(),
                members: BTreeMap::from([
                    (
                        HOST_ID,
                        Member::present("Host".into(), Vec::new(), Some(entered.link.clone())),
                    ),
                    (id, Member::present(hello.name.clone(), Vec::new(), None)),
                ]),
                asking: HashMap::new(),
                knocking: 0,
                endpoint: endpoint.clone(),
            });
        }
        tokio::spawn(
            self.clone()
                .follow(generation, endpoint, invite, hello, entered),
        );
        tokio::spawn(self.clone().housekeeping(generation));
        self.publish_room();
        Ok(self.state())
    }

    /// Olha a sala de um convite sem entrar nela e sem avisar o host.
    pub async fn peek(&self, invite: &str) -> Result<CoopInviteInfo, PeerError> {
        let invite = Invite::decode(invite)?;
        let mut endpoint = Endpoint::client(SocketAddr::from((listen_on(&invite.address), 0)))
            .map_err(|e| PeerError::Port(0, e.to_string()))?;
        endpoint.set_default_client_config(tls::client(invite.fingerprint)?);
        let ask = wire::Join {
            secret: invite.secret.to_vec(),
            protocol_minor: mb_proto::PROTOCOL_MINOR,
            peek: true,
            ..Default::default()
        };
        let answer = tokio::time::timeout(HELLO, talk(&endpoint, &invite, ask, HELLO)).await;
        endpoint.close(0u8.into(), b"");
        match answer
            .map_err(|_| PeerError::Unreachable(format!("{}:{}", invite.address, invite.port)))??
            .1
        {
            Body::Card(c) if c.rules.len() <= MAX_RULES => Ok(CoopInviteInfo {
                host_name: clean_name(&c.host_name),
                players: c.players,
                max_players: c.max_players,
                rules: c.rules,
            }),
            _ => Err(unexpected()),
        }
    }

    /// Host: o que [`Self::peek`] mostra das regras.
    pub fn describe(&self, rules: Vec<u8>) -> Result<CoopRoom, PeerError> {
        if rules.len() > MAX_RULES {
            return Err(PeerError::TooBig);
        }
        {
            let mut guard = self.room.lock();
            let room = guard.as_mut().ok_or(PeerError::NoRoom)?;
            if room.role != CoopRole::Host {
                return Err(PeerError::NotHost);
            }
            room.rules = rules;
        }
        Ok(self.state())
    }

    /// Quanto a sala gastou de rede até agora.
    pub fn traffic(&self) -> Traffic {
        let guard = self.room.lock();
        let links = guard
            .iter()
            .flat_map(|r| r.members.values())
            .filter_map(|m| m.link.as_ref());
        links
            .map(|l| l.connection.stats())
            .fold(Traffic::default(), |t, s| Traffic {
                sent: t.sent + s.udp_tx.bytes,
                received: t.received + s.udp_rx.bytes,
                datagrams_sent: t.datagrams_sent + s.udp_tx.datagrams,
            })
    }

    /// Convidado: lê o host; se cair, tenta voltar por alguns segundos.
    async fn follow(
        self: Arc<Self>,
        generation: u64,
        endpoint: Endpoint,
        invite: Invite,
        mut hello: wire::Join,
        mut entered: Entered,
    ) {
        loop {
            let poses = {
                let (hub, connection) = (self.clone(), entered.link.connection.clone());
                tokio::spawn(async move {
                    while let Ok(raw) = connection.read_datagram().await {
                        // Tudo vem do host, que já conferiu quem mandou o quê.
                        let Some(frame) = pose::accept(&raw, HOST_ID) else {
                            continue;
                        };
                        let Some((session, me)) =
                            hub.with(generation, |r| (r.session.clone(), r.self_id))
                        else {
                            break;
                        };
                        if frame.peer != me {
                            (hub.sink)(&session, frame);
                        }
                    }
                })
            };
            let bye = loop {
                match wire::read(&mut entered.input).await {
                    Ok(Body::Payload(p)) => {
                        self.publish(Update::Message(CoopMessage {
                            peer: HOST_ID,
                            topic: p.topic,
                            data: p.data,
                        }));
                    }
                    Ok(Body::Roster(roster)) => {
                        self.with(generation, |r| r.apply(roster));
                        self.publish_room();
                    }
                    Ok(Body::Bye(reason)) => break Some(reason),
                    Ok(_) => {}
                    Err(e) => {
                        debug!("ligação com o host caiu: {e}");
                        break None;
                    }
                }
            };
            poses.abort();
            if let Some(reason) = bye {
                self.end(generation, &reason);
                return;
            }
            let lost = self.with(generation, |r| {
                if let Some(host) = r.members.get_mut(&HOST_ID) {
                    host.link = None;
                    host.lost_at = Some(Instant::now());
                }
            });
            if lost.is_none() {
                return;
            }
            self.publish_room();
            let deadline = Instant::now() + RESUME;
            entered = loop {
                match knock(&endpoint, &invite, hello.clone(), Duration::from_secs(3)).await {
                    Ok(e) => break e,
                    Err(PeerError::Refused(reason)) => return self.end(generation, &reason),
                    Err(_) if Instant::now() >= deadline => {
                        return self.end(generation, "o host saiu ou a rede caiu");
                    }
                    Err(_) => tokio::time::sleep(Duration::from_millis(500)).await,
                }
                if self.with(generation, |_| ()).is_none() {
                    return;
                }
            };
            hello.resume = entered.welcome.resume.clone();
            let link = entered.link.clone();
            let back = self.with(generation, |r| {
                if let Some(host) = r.members.get_mut(&HOST_ID) {
                    host.link = Some(link);
                    host.lost_at = None;
                }
            });
            if back.is_none() {
                return;
            }
            info!("voltou para a sala");
            self.publish_room();
        }
    }

    /// Atraso e perda; vaga de quem não voltou.
    async fn housekeeping(self: Arc<Self>, generation: u64) {
        let mut tick = tokio::time::interval(Duration::from_secs(1));
        loop {
            tick.tick().await;
            let Some(host) = self.with(generation, |r| {
                for m in r.members.values_mut() {
                    if let Some(l) = &m.link {
                        let path = l.connection.stats().path;
                        m.rtt_ms =
                            u32::try_from(l.connection.rtt().as_millis()).unwrap_or(u32::MAX);
                        m.loss = path.lost_packets as f64 / path.sent_packets.max(1) as f64;
                    }
                }
                let host = r.role == CoopRole::Host;
                if host {
                    r.members
                        .retain(|_, m| m.lost_at.is_none_or(|t| t.elapsed() < RESUME));
                }
                host
            }) else {
                return;
            };
            if host {
                self.broadcast_roster(generation);
            }
            self.publish_room();
        }
    }

    /// Responde a um pedido de entrada.
    pub fn approve(&self, peer: u32, accept: bool, reason: &str) -> Result<CoopRoom, PeerError> {
        let answer = {
            let mut guard = self.room.lock();
            let room = guard.as_mut().ok_or(PeerError::NoRoom)?;
            if room.role != CoopRole::Host {
                return Err(PeerError::NotHost);
            }
            room.asking
                .get_mut(&peer)
                .and_then(|a| a.answer.take())
                .ok_or(PeerError::UnknownPeer(peer))?
        };
        let reason = if reason.trim().is_empty() {
            "o host não aceitou a entrada"
        } else {
            reason
        };
        let _ = answer.send(if accept {
            Ok(())
        } else {
            Err(reason.to_string())
        });
        Ok(self.state())
    }

    /// Tira alguém da sala.
    pub fn kick(&self, peer: u32, reason: &str) -> Result<CoopRoom, PeerError> {
        let (generation, link) = {
            let mut guard = self.room.lock();
            let room = guard.as_mut().ok_or(PeerError::NoRoom)?;
            if room.role != CoopRole::Host {
                return Err(PeerError::NotHost);
            }
            if peer == HOST_ID {
                return Err(PeerError::UnknownPeer(peer));
            }
            (
                room.generation,
                room.members
                    .remove(&peer)
                    .ok_or(PeerError::UnknownPeer(peer))?
                    .link,
            )
        };
        if let Some(link) = link {
            goodbye(
                link,
                if reason.trim().is_empty() {
                    "o host tirou você da sala"
                } else {
                    reason
                },
            );
        }
        self.broadcast_roster(generation);
        self.publish_room();
        Ok(self.state())
    }

    /// Sai (convidado) ou encerra a sala (host). Sem sala, não faz nada.
    pub fn leave(&self, reason: &str) -> CoopRoom {
        let generation = self.room.lock().as_ref().map(|r| r.generation);
        if let Some(g) = generation {
            self.end(
                g,
                if reason.trim().is_empty() {
                    "a sala foi encerrada"
                } else {
                    reason
                },
            );
        }
        self.state()
    }

    fn end(&self, generation: u64, reason: &str) {
        let room = {
            let mut guard = self.room.lock();
            if guard.as_ref().is_none_or(|r| r.generation != generation) {
                return;
            }
            guard.take()
        };
        let Some(room) = room else { return };
        info!("sala de co-op encerrada: {reason}");
        let runtime = tokio::runtime::Handle::try_current();
        for link in room.members.into_values().filter_map(|m| m.link) {
            goodbye(link, reason);
        }
        // Deixa o adeus sair antes de fechar a porta.
        if let Ok(rt) = runtime {
            let endpoint = room.endpoint;
            rt.spawn(async move {
                tokio::time::sleep(Duration::from_millis(400)).await;
                endpoint.close(0u8.into(), b"fim");
            });
        }
        self.publish(Update::Closed(CoopClosed {
            reason: reason.to_string(),
        }));
        self.publish_room();
    }

    /// Mensagem com garantia (0 = todos os outros).
    pub fn send(&self, peer: u32, topic: &str, data: Vec<u8>) -> Result<(), PeerError> {
        if data.len() > MAX_MESSAGE || topic.len() > 64 {
            return Err(PeerError::TooBig);
        }
        let links = {
            let guard = self.room.lock();
            let room = guard.as_ref().ok_or(PeerError::NoRoom)?;
            if room.role == CoopRole::Guest && peer > HOST_ID {
                return Err(PeerError::NotHost);
            }
            if peer == 0 {
                room.links_except(room.self_id)
            } else {
                let member = room
                    .members
                    .get(&peer)
                    .ok_or(PeerError::UnknownPeer(peer))?;
                vec![
                    member
                        .link
                        .clone()
                        .ok_or_else(|| PeerError::Lost(format!("{} caiu", member.name)))?,
                ]
            }
        };
        for link in links {
            let body = Body::Payload(wire::Payload {
                topic: topic.to_string(),
                data: data.clone(),
            });
            if link.out.try_send(body).is_err() {
                // Fila cheia: a rede dele parou. Cair e voltar é melhor que perder uma mensagem no meio em silêncio.
                warn!("um participante não acompanha a sala; reiniciando a ligação dele");
                link.connection.close(1u8.into(), b"fila cheia");
            }
        }
        Ok(())
    }

    /// Poses do jogo local (da sessão da sala) para os outros.
    pub fn poses(&self, session: &str, mut frame: CoopPoseFrame) {
        let links = {
            let guard = self.room.lock();
            let Some(room) = guard.as_ref().filter(|r| r.session == session) else {
                return;
            };
            frame.peer = room.self_id;
            room.links_except(room.self_id)
        };
        send_poses(&links, &frame);
    }

    /// A sessão do jogo caiu: sem jogo não há sala.
    pub fn session_closed(&self, session: &str) {
        let generation = self
            .room
            .lock()
            .as_ref()
            .filter(|r| r.session == session)
            .map(|r| r.generation);
        if let Some(g) = generation {
            self.end(g, "o jogo foi fechado");
        }
    }

    fn with<T>(&self, generation: u64, f: impl FnOnce(&mut Room) -> T) -> Option<T> {
        let mut guard = self.room.lock();
        guard.as_mut().filter(|r| r.generation == generation).map(f)
    }

    fn broadcast_roster(&self, generation: u64) {
        let _ = self.with(generation, |r| {
            let roster = wire::Roster {
                max_players: r.max_players,
                members: r
                    .members
                    .iter()
                    .map(|(id, m)| wire::Member {
                        id: *id,
                        name: m.name.clone(),
                        ready: m.lost_at.is_none(),
                        rtt_ms: m.rtt_ms,
                        loss: m.loss,
                    })
                    .collect(),
            };
            for link in r.links_except(HOST_ID) {
                let _ = link.out.try_send(Body::Roster(roster.clone()));
            }
        });
    }
}

impl Member {
    fn present(name: String, resume: Vec<u8>, link: Option<Link>) -> Self {
        Self {
            name,
            resume,
            link,
            lost_at: None,
            rtt_ms: 0,
            loss: 0.0,
        }
    }
}

impl Room {
    fn links_except(&self, id: u32) -> Vec<Link> {
        self.members
            .iter()
            .filter(|(k, _)| **k != id)
            .filter_map(|(_, m)| m.link.clone())
            .collect()
    }

    /// Convidado: a lista que o host mandou, sem perder a ligação com ele.
    fn apply(&mut self, roster: wire::Roster) {
        let mut link = self.members.get_mut(&HOST_ID).and_then(|m| m.link.take());
        self.max_players = roster.max_players.min(MAX_PLAYERS);
        let rtt = self
            .members
            .get(&HOST_ID)
            .map_or((0, 0.0), |m| (m.rtt_ms, m.loss));
        self.members = roster
            .members
            .into_iter()
            .take(MAX_PLAYERS as usize)
            .map(|m| {
                let host = m.id == HOST_ID;
                let mut member = Member::present(
                    clean_name(&m.name),
                    Vec::new(),
                    if host { link.take() } else { None },
                );
                (member.rtt_ms, member.loss) = if host { rtt } else { (m.rtt_ms, m.loss) };
                member.lost_at = (!m.ready).then(Instant::now);
                (m.id, member)
            })
            .collect();
        if let Some(link) = link {
            // Lista sem o host: não confie nela para perder a ligação.
            self.members.insert(
                HOST_ID,
                Member::present("Host".into(), Vec::new(), Some(link)),
            );
        }
    }
}

struct Entered {
    welcome: wire::Welcome,
    link: Link,
    input: quinn::RecvStream,
}

/// O que o convite e a versão precisam ter, para entrar ou só olhar.
fn invited(room: &Room, join: &wire::Join) -> Result<(), String> {
    if !same(&join.secret, &room.secret) {
        return Err("este convite não é desta sala: peça um novo".into());
    }
    if join.protocol_minor != mb_proto::PROTOCOL_MINOR {
        return Err("os dois precisam da mesma versão do ModBridge".into());
    }
    Ok(())
}

fn unexpected() -> PeerError {
    PeerError::Lost("resposta inesperada do host".into())
}

/// Liga para o host do convite, faz o pedido e espera a primeira resposta.
async fn talk(
    endpoint: &Endpoint,
    invite: &Invite,
    hello: wire::Join,
    wait: Duration,
) -> Result<(Connection, Body, quinn::SendStream, quinn::RecvStream), PeerError> {
    let place = format!("{}:{}", invite.address, invite.port);
    let unreachable = || PeerError::Unreachable(place.clone());
    let address = tokio::net::lookup_host(&place)
        .await
        .ok()
        .and_then(|mut a| a.find(SocketAddr::is_ipv4))
        .ok_or_else(unreachable)?;
    let connecting = endpoint
        .connect(address, tls::SERVER_NAME)
        .map_err(|_| unreachable())?;
    let connection = tokio::time::timeout(HELLO, connecting)
        .await
        .map_err(|_| unreachable())?
        .map_err(|_| unreachable())?;
    let talk = async {
        let (mut out, mut input) = connection
            .open_bi()
            .await
            .map_err(|e| PeerError::Lost(e.to_string()))?;
        wire::write(&mut out, Body::Join(hello)).await?;
        match wire::read(&mut input).await? {
            Body::Bye(reason) => Err(PeerError::Refused(reason)),
            body => Ok((body, out, input)),
        }
    };
    let (body, out, input) = tokio::time::timeout(wait, talk)
        .await
        .map_err(|_| PeerError::Refused("o host não respondeu ao pedido".into()))??;
    Ok((connection, body, out, input))
}

async fn knock(
    endpoint: &Endpoint,
    invite: &Invite,
    hello: wire::Join,
    wait: Duration,
) -> Result<Entered, PeerError> {
    let (connection, body, out, input) = talk(endpoint, invite, hello, wait).await?;
    let Body::Welcome(welcome) = body else {
        return Err(unexpected());
    };
    if !(2..=MAX_PLAYERS).contains(&welcome.peer) {
        return Err(unexpected());
    }
    let (tx, rx) = mpsc::channel(OUT_QUEUE);
    tokio::spawn(writer(out, rx));
    Ok(Entered {
        welcome,
        link: Link {
            connection,
            out: tx,
        },
        input,
    })
}

async fn writer(mut out: quinn::SendStream, mut queue: mpsc::Receiver<Body>) {
    while let Some(body) = queue.recv().await {
        let last = matches!(body, Body::Bye(_));
        if wire::write(&mut out, body).await.is_err() || last {
            break;
        }
    }
    let _ = out.finish();
}

async fn refuse(connection: &Connection, out: &mut quinn::SendStream, reason: String) -> PeerError {
    last_word(connection, out, Body::Bye(reason.clone())).await;
    PeerError::Refused(reason)
}

async fn last_word(connection: &Connection, out: &mut quinn::SendStream, body: Body) {
    let _ = wire::write(out, body).await;
    let _ = out.finish();
    // Espera ele ler e fechar; se não fechar, fecha daqui.
    let _ = tokio::time::timeout(Duration::from_secs(1), connection.closed()).await;
    connection.close(0u8.into(), b"fim");
}

fn goodbye(link: Link, reason: &str) {
    let _ = link.out.try_send(Body::Bye(reason.to_string()));
    if let Ok(rt) = tokio::runtime::Handle::try_current() {
        rt.spawn(async move {
            tokio::time::sleep(Duration::from_millis(300)).await;
            link.connection.close(0u8.into(), b"fim");
        });
    }
}

fn send_poses(links: &[Link], frame: &CoopPoseFrame) {
    if links.is_empty() || frame.poses.is_empty() {
        return;
    }
    for raw in pose::split(frame) {
        let raw: bytes_of::Bytes = raw.into();
        for link in links {
            let _ = link.connection.send_datagram(raw.clone());
        }
    }
}

#[cfg(test)]
mod tests;

/// O tipo de bytes que o quinn usa, sem dependência direta.
mod bytes_of {
    pub use prost::bytes::Bytes;
}
