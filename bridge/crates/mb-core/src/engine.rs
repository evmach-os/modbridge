//! O [`Core`]: sessões, links, roteamento de comandos, correlação de `request_id`,
//! ping de link, estado e eventos.

use std::collections::{HashMap, HashSet};
use std::sync::Arc;
use std::sync::atomic::{AtomicU64, Ordering};
use std::time::Duration;

use mb_proto::time::{now_unix_ms, now_unix_us};
use mb_proto::v1::bridge_message::Msg as BridgeMsg;
use mb_proto::v1::command::Op;
use mb_proto::v1::shim_message::Msg as ShimMsg;
use mb_proto::v1::{
    BridgeMessage, CapabilitiesUpdate, Capability, Command, CommandResult, CoopPoseFrame,
    EntityState, Event, Hello, HelloAck, LinkPing, LinkPong, ProtocolVersion, ResultCode,
    ResyncRequest, SessionInfo, ShimMessage, Side, TickSnapshot, Value, WorldState, event,
};
use mb_proto::{
    BRIDGE_VERSION, PROTOCOL_MAJOR, PROTOCOL_MINOR, bridge_message, data, protocol_version,
};
use parking_lot::RwLock;
use tracing::{debug, info, warn};

use crate::adapter::{AdapterRegistry, GameAdapter, RouteTarget};
use crate::capability;
use crate::error::CoreError;
use crate::events::{
    ENTITY_UPDATED, EventBus, SESSION_CAPABILITIES_CHANGED, SESSION_CLOSED, SESSION_OPENED,
};
use crate::link::{LinkId, LinkTransport};
use crate::normalize;
use crate::pending::PendingMap;
use crate::sides;
use crate::state::StateStore;

mod vr;
pub use vr::{VrReceiver, VrSeen};
mod vr_rules;
pub use vr_rules::VrRulesHold;

/// Bit alto reservado aos `nonce` dos pings de heartbeat do Game Link, para não
/// colidir com os pings do [`Core::ping`] (que começam em 1).
pub const HEARTBEAT_NONCE_BIT: u64 = 1 << 63;

/// Configuração do core.
#[derive(Debug, Clone)]
pub struct CoreConfig {
    /// Timeout padrão de comando (CONTRACTS §6: 2000 ms).
    pub command_timeout: Duration,
    /// Timeout do `LinkPing` do `Session.Ping` com sessão.
    pub ping_timeout: Duration,
    /// `HelloAck.heartbeat_interval_ms` (1000).
    pub heartbeat_interval_ms: u32,
    /// `HelloAck.link_timeout_ms` (5000).
    pub link_timeout_ms: u32,
    /// `HelloAck.bridge_version`.
    pub bridge_version: String,
    /// Eventos guardados por assinante lento antes de descartar.
    pub event_capacity: usize,
}

impl Default for CoreConfig {
    fn default() -> Self {
        Self {
            command_timeout: Duration::from_millis(2000),
            ping_timeout: Duration::from_millis(2000),
            heartbeat_interval_ms: 1000,
            link_timeout_ms: 5000,
            bridge_version: BRIDGE_VERSION.to_string(),
            event_capacity: 4096,
        }
    }
}

/// Resultado de [`Core::open_link`].
#[derive(Debug, Clone)]
pub struct LinkOpened {
    /// ID do novo link.
    pub link_id: LinkId,
    /// Sessão em que o link entrou.
    pub session_id: String,
    /// A sessão foi criada agora.
    pub new_session: bool,
    /// `HelloAck` (aceito) para mandar ao shim.
    pub ack: HelloAck,
}

/// O que fazer depois de entregar uma `ShimMessage` ao core.
#[derive(Debug, Clone, PartialEq)]
pub enum Dispatch {
    /// Nada.
    Nothing,
    /// Mandar esta mensagem de volta ao jogo (`LinkPong`, `ResyncRequest`).
    Reply(BridgeMessage),
    /// O jogo se despediu (`Goodbye`); fechar o link com este motivo.
    Close(String),
}

struct LinkEntry {
    id: LinkId,
    side: Side,
    capabilities: Vec<Capability>,
    transport: Arc<dyn LinkTransport>,
}

struct SessionData {
    id: String,
    game: String,
    instance_id: String,
    game_version: String,
    protocol_version: ProtocolVersion,
    process_id: u32,
    connected_at_ms: i64,
    extra: HashMap<String, Value>,
    adapter: Arc<dyn GameAdapter>,
    links: Vec<LinkEntry>,
    capabilities: Vec<Capability>,
    /// Tudo o que a sessão já soube fazer, mesmo que agora não possa.
    seen: HashSet<String>,
    state: StateStore,
    vr: vr::VrFeed,
    vr_rules: vr_rules::VrRules,
}

impl SessionData {
    fn info(&self) -> SessionInfo {
        SessionInfo {
            id: self.id.clone(),
            game: self.game.clone(),
            game_version: self.game_version.clone(),
            sides: self.links.iter().map(|l| l.side as i32).collect(),
            capabilities: self.capabilities.clone(),
            connected_at_ms: self.connected_at_ms,
            protocol_version: Some(self.protocol_version.clone()),
            instance_id: self.instance_id.clone(),
            process_id: self.process_id,
            extra: self.extra.clone(),
        }
    }

    fn recompute_capabilities(&mut self) {
        self.capabilities = capability::merge(self.links.iter().map(|l| l.capabilities.as_slice()));
        self.seen
            .extend(self.capabilities.iter().map(|c| c.name.clone()));
        if !capability::has(&self.capabilities, capability::names::VR_RULES) {
            // Quem as guardava saiu: os projetos mandam de novo quando ele voltar.
            self.vr_rules = vr_rules::VrRules::default();
        }
    }

    /// Algum link é só de um lado: o jogo divide cliente e servidor.
    fn is_split(&self) -> bool {
        self.links
            .iter()
            .any(|l| matches!(l.side, Side::Client | Side::Server))
    }

    /// O jogo divide os lados, e o lado de `op` não está aqui.
    fn lacks_side_of(&self, op: &Op) -> bool {
        self.is_split()
            && match sides::side_for(op) {
                Side::Both => false,
                side => self.link_of_side(side).is_none(),
            }
    }

    /// Escolhe o link para a rota. `SIDE_BOTH` atende qualquer lado.
    ///
    /// `Prefer(lado)`: o link desse lado; senão o primeiro link conectado que declarou a
    /// capacidade exigida por `op` (CONTRACTS §13.1).
    fn select_link(&self, route: RouteTarget, op: &Op) -> Option<&LinkEntry> {
        match route {
            RouteTarget::Any | RouteTarget::BySide | RouteTarget::Side(Side::Unspecified) => {
                self.links.first()
            }
            RouteTarget::Side(side) => self.link_of_side(side),
            RouteTarget::Prefer(side) => {
                let preferred = if side == Side::Unspecified {
                    None
                } else {
                    self.link_of_side(side)
                };
                preferred.or_else(|| {
                    self.links
                        .iter()
                        .find(|l| capability::satisfies(&l.capabilities, op))
                })
            }
            // Protocolo 1.7: `plan` trata `All` antes (manda a todos os links capazes); aqui, o
            // primeiro deles.
            RouteTarget::All => self
                .links
                .iter()
                .find(|l| capability::satisfies(&l.capabilities, op)),
            RouteTarget::Local => None,
        }
    }

    /// Link do lado pedido (ou um `SIDE_BOTH`).
    fn link_of_side(&self, side: Side) -> Option<&LinkEntry> {
        self.links
            .iter()
            .find(|l| l.side == side)
            .or_else(|| self.links.iter().find(|l| l.side == Side::Both))
    }
}

#[derive(Default)]
struct Registry {
    sessions: HashMap<String, SessionData>,
    by_instance: HashMap<(String, String), String>,
    links: HashMap<LinkId, String>,
    counters: HashMap<String, u64>,
}

impl Registry {
    /// Resolve `session` (vazio = a única sessão).
    fn resolve(&self, requested: &str) -> Result<&SessionData, CoreError> {
        let requested = requested.trim();
        if !requested.is_empty() {
            return self
                .sessions
                .get(requested)
                .ok_or_else(|| CoreError::SessionNotFound(requested.to_string()));
        }
        let mut iter = self.sessions.values();
        match (iter.next(), iter.next()) {
            (None, _) => Err(CoreError::NoSession),
            (Some(only), None) => Ok(only),
            (Some(_), Some(_)) => {
                let mut ids: Vec<&str> = self.sessions.keys().map(String::as_str).collect();
                ids.sort_unstable();
                Err(CoreError::AmbiguousSession {
                    count: self.sessions.len(),
                    ids: ids.join(", "),
                })
            }
        }
    }

    fn session_of_link(&self, link_id: LinkId) -> Option<&SessionData> {
        self.links
            .get(&link_id)
            .and_then(|sid| self.sessions.get(sid))
    }
}

enum Plan {
    Link {
        session_id: String,
        link_id: LinkId,
        transport: Arc<dyn LinkTransport>,
    },
    Local {
        session_id: String,
        adapter: Arc<dyn GameAdapter>,
    },
    /// Protocolo 1.7 ([`RouteTarget::All`]): o mesmo comando a vários links.
    Fanout {
        session_id: String,
        links: Vec<(LinkId, Arc<dyn LinkTransport>)>,
    },
}

/// Núcleo do bridge (compartilhado via `Arc`).
pub struct Core {
    config: CoreConfig,
    adapters: AdapterRegistry,
    registry: RwLock<Registry>,
    pending: PendingMap<CommandResult>,
    pings: PendingMap<Duration>,
    next_link: AtomicU64,
    bus: EventBus,
    /// Protocolo 1.11: para onde vão as poses que o jogo manda (a sala, se houver).
    coop_out: std::sync::OnceLock<CoopSink>,
}

/// Recebe `(sessão, quadro)` das poses do jogo. Chamada na leitura do link: não pode bloquear.
pub type CoopSink = Box<dyn Fn(&str, CoopPoseFrame) + Send + Sync>;

impl std::fmt::Debug for Core {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("Core")
            .field("config", &self.config)
            .field("adapters", &self.adapters)
            .field("sessions", &self.session_count())
            .field("pending", &self.pending.len())
            .finish()
    }
}

impl Core {
    /// Cria o core.
    pub fn new(config: CoreConfig, adapters: AdapterRegistry) -> Arc<Self> {
        let bus = EventBus::new(config.event_capacity);
        Arc::new(Self {
            config,
            adapters,
            registry: RwLock::new(Registry::default()),
            pending: PendingMap::new(),
            pings: PendingMap::new(),
            next_link: AtomicU64::new(1),
            bus,
            coop_out: std::sync::OnceLock::new(),
        })
    }

    /// Configuração.
    pub fn config(&self) -> &CoreConfig {
        &self.config
    }

    /// Registro de adaptadores.
    pub fn adapters(&self) -> &AdapterRegistry {
        &self.adapters
    }

    /// Barramento de eventos.
    pub fn events(&self) -> &EventBus {
        &self.bus
    }

    /// Protocolo 1.11: liga o destino das poses do jogo (uma vez; as seguintes são ignoradas).
    pub fn set_coop_sink(&self, sink: CoopSink) {
        let _ = self.coop_out.set(sink);
    }

    /// Protocolo 1.11: entrega poses de outro computador ao jogo, sem esperar resposta. Sem a sessão ou sem quem saiba
    /// (`coop.puppet`), descarta: a próxima vem em 30 ms.
    pub fn send_coop_poses(&self, session: &str, frame: CoopPoseFrame) {
        let link = {
            let reg = self.registry.read();
            reg.resolve(session).ok().and_then(|s| {
                s.links
                    .iter()
                    .find(|l| capability::has(&l.capabilities, capability::names::COOP_PUPPET))
                    .map(|l| l.transport.clone())
            })
        };
        if let Some(link) = link {
            let _ = link.send(bridge_message(BridgeMsg::CoopPoses(frame)));
        }
    }

    /// Comandos aguardando resposta.
    pub fn pending_commands(&self) -> usize {
        self.pending.len()
    }

    /// `HelloAck` de recusa (ex.: versão de protocolo incompatível).
    pub fn rejected_ack(&self, reason: &str) -> HelloAck {
        HelloAck {
            accepted: false,
            session_id: String::new(),
            reason: reason.to_string(),
            protocol_version: Some(protocol_version()),
            bridge_version: self.config.bridge_version.clone(),
            heartbeat_interval_ms: self.config.heartbeat_interval_ms,
            link_timeout_ms: self.config.link_timeout_ms,
        }
    }

    fn accepted_ack(&self, session_id: &str) -> HelloAck {
        HelloAck {
            accepted: true,
            session_id: session_id.to_string(),
            reason: String::new(),
            protocol_version: Some(protocol_version()),
            bridge_version: self.config.bridge_version.clone(),
            heartbeat_interval_ms: self.config.heartbeat_interval_ms,
            link_timeout_ms: self.config.link_timeout_ms,
        }
    }

    // ------------------------------------------------------------------
    // Links e sessões
    // ------------------------------------------------------------------

    /// Registra um link a partir do `Hello`. A primeira conexão de um
    /// `(game, instance_id)` cria a sessão `"<game>-<n>"`; as seguintes entram como
    /// novos lados. Erro = o shim deve receber `HelloAck { accepted: false }`.
    pub fn open_link(
        &self,
        hello: &Hello,
        transport: Arc<dyn LinkTransport>,
    ) -> Result<LinkOpened, CoreError> {
        let version = hello.protocol_version.clone().unwrap_or_default();
        if version.major != PROTOCOL_MAJOR {
            return Err(CoreError::InvalidArgument(format!(
                "versão de protocolo {}.{} incompatível: o bridge fala {}.{}",
                version.major, version.minor, PROTOCOL_MAJOR, PROTOCOL_MINOR
            )));
        }
        let game = hello.game.trim().to_string();
        if game.is_empty() {
            return Err(CoreError::InvalidArgument("Hello sem `game`".to_string()));
        }
        let side = hello.side();
        let link_id = self.next_link.fetch_add(1, Ordering::Relaxed);
        let instance_id = if hello.instance_id.trim().is_empty() {
            format!("link-{link_id}")
        } else {
            hello.instance_id.trim().to_string()
        };
        let now = now_unix_ms();
        let peer = transport.peer();
        let entry = LinkEntry {
            id: link_id,
            side,
            capabilities: hello.capabilities.clone(),
            transport,
        };

        let (info, new_session, adapter, change) = {
            let mut guard = self.registry.write();
            let reg = &mut *guard;
            let key = (game.clone(), instance_id.clone());
            let existing = reg.by_instance.get(&key).cloned();
            let (session_id, new_session) = match existing {
                Some(id) => (id, false),
                None => {
                    let counter = reg.counters.entry(game.clone()).or_insert(0);
                    *counter += 1;
                    let id = format!("{game}-{}", *counter);
                    let adapter = self.adapters.create_or_generic(&game);
                    reg.sessions.insert(
                        id.clone(),
                        SessionData {
                            id: id.clone(),
                            game: game.clone(),
                            instance_id: instance_id.clone(),
                            game_version: hello.game_version.clone(),
                            protocol_version: version.clone(),
                            process_id: hello.process_id,
                            connected_at_ms: now,
                            extra: hello.extra.clone(),
                            adapter,
                            links: Vec::new(),
                            capabilities: Vec::new(),
                            seen: HashSet::new(),
                            state: StateStore::new(),
                            vr: vr::VrFeed::new(),
                            vr_rules: vr_rules::VrRules::default(),
                        },
                    );
                    reg.by_instance.insert(key, id.clone());
                    (id, true)
                }
            };
            let session = reg.sessions.get_mut(&session_id).ok_or_else(|| {
                CoreError::Internal(format!("sessão {session_id} sumiu durante o registro"))
            })?;
            if !new_session {
                if session.game_version.is_empty() {
                    session.game_version = hello.game_version.clone();
                }
                if session.process_id == 0 {
                    session.process_id = hello.process_id;
                }
                for (k, v) in &hello.extra {
                    session.extra.entry(k.clone()).or_insert_with(|| v.clone());
                }
                if side != Side::Unspecified && session.links.iter().any(|l| l.side == side) {
                    warn!(
                        session = %session.id,
                        side = side.as_str_name(),
                        "a sessão já tinha um link deste lado; o novo link entra como lado adicional"
                    );
                }
            }
            let before = session.capabilities.clone();
            session.links.push(entry);
            session.recompute_capabilities();
            let change = if new_session {
                None
            } else {
                capability_change(&before, &session.capabilities)
            };
            let adapter = session.adapter.clone();
            let info = session.info();
            reg.links.insert(link_id, session_id);
            (info, new_session, adapter, change)
        };

        log_undeclared(adapter.as_ref(), &info.id, &hello.capabilities);
        adapter.on_link_opened(&info, side);
        info!(
            session = %info.id,
            game = %info.game,
            side = side.as_str_name(),
            link = link_id,
            peer = %peer,
            new_session,
            "link do jogo conectado"
        );
        if new_session {
            self.bus.publish(session_event(
                SESSION_OPENED,
                &info.id,
                &info.game,
                "link conectado",
            ));
        } else if let Some((added, removed)) = change {
            let why = format!("lado {} conectado", side.as_str_name());
            self.publish_capabilities_changed(&info.id, &info.game, added, removed, &why);
        }
        Ok(LinkOpened {
            link_id,
            session_id: info.id.clone(),
            new_session,
            ack: self.accepted_ack(&info.id),
        })
    }

    /// Tira o link da sessão (idempotente). Pedidos pendentes do link falham com
    /// `UNAVAILABLE`; a sessão fecha quando o último link sai.
    pub fn close_link(&self, link_id: LinkId, reason: &str) {
        let closed = {
            let mut guard = self.registry.write();
            let reg = &mut *guard;
            let Some(session_id) = reg.links.remove(&link_id) else {
                return;
            };
            match reg.sessions.get_mut(&session_id) {
                None => None,
                Some(session) => {
                    let side = session
                        .links
                        .iter()
                        .find(|l| l.id == link_id)
                        .map(|l| l.side)
                        .unwrap_or(Side::Unspecified);
                    let before = session.capabilities.clone();
                    session.links.retain(|l| l.id != link_id);
                    session.state.remove_link(link_id);
                    session.vr.remove_link(link_id);
                    session.recompute_capabilities();
                    let adapter = session.adapter.clone();
                    let game = session.game.clone();
                    let empty = session.links.is_empty();
                    let change = if empty {
                        None
                    } else {
                        capability_change(&before, &session.capabilities)
                    };
                    if empty {
                        if let Some(s) = reg.sessions.remove(&session_id) {
                            reg.by_instance
                                .remove(&(s.game.clone(), s.instance_id.clone()));
                        }
                    }
                    Some((session_id, side, adapter, game, empty, change))
                }
            }
        };

        let failed = self.pending.fail_link(link_id, || {
            CoreError::Unavailable(format!("o link do jogo caiu antes da resposta: {reason}"))
        });
        self.pings.fail_link(link_id, || {
            CoreError::Unavailable(format!("o link do jogo caiu antes do pong: {reason}"))
        });

        if let Some((session_id, side, adapter, game, empty, change)) = closed {
            adapter.on_link_closed(&session_id, side, reason);
            info!(
                session = %session_id,
                side = side.as_str_name(),
                link = link_id,
                failed_requests = failed,
                reason,
                "link do jogo desconectado"
            );
            if empty {
                info!(session = %session_id, "sessão encerrada");
                self.bus
                    .publish(session_event(SESSION_CLOSED, &session_id, &game, reason));
            } else if let Some((added, removed)) = change {
                let why = format!("lado {} desconectado: {reason}", side.as_str_name());
                self.publish_capabilities_changed(&session_id, &game, added, removed, &why);
            }
        }
    }

    /// `CapabilitiesUpdate` vindo do link (protocolo 1.1, CONTRACTS §13.1): substitui as
    /// capacidades declaradas pelo link, recalcula as da sessão (união dos links) e, se o
    /// conjunto da sessão mudou, publica `session.capabilities_changed` (data: `added`,
    /// `removed`, `reason`, `game`). Os nomes não são validados: a checagem de capacidade
    /// continua genérica (nome desconhecido do adaptador só gera log de debug).
    pub fn on_capabilities_update(&self, link_id: LinkId, update: CapabilitiesUpdate) {
        let CapabilitiesUpdate {
            capabilities,
            reason,
            ..
        } = update;
        let reason = match reason.trim() {
            "" => "CapabilitiesUpdate do jogo".to_string(),
            r => r.to_string(),
        };
        let declared_by_link = capabilities.len();
        let outcome = {
            let mut guard = self.registry.write();
            let reg = &mut *guard;
            let Some(session_id) = reg.links.get(&link_id).cloned() else {
                debug!(
                    link = link_id,
                    "CapabilitiesUpdate de link desconhecido ignorado"
                );
                return;
            };
            let Some(session) = reg.sessions.get_mut(&session_id) else {
                return;
            };
            log_undeclared(session.adapter.as_ref(), &session_id, &capabilities);
            let Some(link) = session.links.iter_mut().find(|l| l.id == link_id) else {
                return;
            };
            let side = link.side;
            link.capabilities = capabilities;
            let before = session.capabilities.clone();
            session.recompute_capabilities();
            let change = capability_change(&before, &session.capabilities);
            (session_id, session.game.clone(), side, change)
        };
        let (session_id, game, side, change) = outcome;
        info!(
            session = %session_id,
            side = side.as_str_name(),
            link = link_id,
            capabilities = declared_by_link,
            changed = change.is_some(),
            reason = %reason,
            "capacidades do link atualizadas (CapabilitiesUpdate)"
        );
        if let Some((added, removed)) = change {
            self.publish_capabilities_changed(&session_id, &game, added, removed, &reason);
        }
    }

    /// Junta `extra` ao `SessionInfo.extra` da sessão do link (as chaves recebidas substituem;
    /// as outras continuam). Usado por adaptadores em processo que acompanham o estado do jogo
    /// fora do `Hello` (ex.: o VRChat publica `osc_active`, `avatar_id`, `oscquery`). Devolve
    /// `false` se o link não pertence a nenhuma sessão.
    pub fn update_session_extra(&self, link_id: LinkId, extra: HashMap<String, Value>) -> bool {
        let mut guard = self.registry.write();
        let reg = &mut *guard;
        let Some(session_id) = reg.links.get(&link_id).cloned() else {
            return false;
        };
        let Some(session) = reg.sessions.get_mut(&session_id) else {
            return false;
        };
        session.extra.extend(extra);
        true
    }

    /// Publica `session.capabilities_changed` (e registra em info).
    fn publish_capabilities_changed(
        &self,
        session_id: &str,
        game: &str,
        added: Vec<String>,
        removed: Vec<String>,
        reason: &str,
    ) {
        info!(
            session = %session_id,
            added = ?added,
            removed = ?removed,
            reason = %reason,
            "capacidades da sessão mudaram"
        );
        self.bus.publish(Event {
            r#type: SESSION_CAPABILITIES_CHANGED.to_string(),
            session: session_id.to_string(),
            timestamp_ms: now_unix_ms(),
            source: None,
            target: None,
            data: data([
                ("game", Value::string(game)),
                ("reason", Value::string(reason)),
                ("added", Value::list(added)),
                ("removed", Value::list(removed)),
            ]),
            payload: None,
        });
    }

    /// Entrega uma mensagem do jogo ao core.
    pub fn dispatch(&self, link_id: LinkId, msg: ShimMessage) -> Dispatch {
        match msg.msg {
            None => Dispatch::Nothing,
            Some(ShimMsg::Hello(_)) => {
                warn!(link = link_id, "Hello repetido ignorado");
                Dispatch::Nothing
            }
            Some(ShimMsg::Result(result)) => {
                self.on_command_result(link_id, result);
                Dispatch::Nothing
            }
            Some(ShimMsg::Snapshot(snapshot)) => {
                if self.on_snapshot(link_id, snapshot) {
                    Dispatch::Reply(bridge_message(BridgeMsg::Resync(ResyncRequest {})))
                } else {
                    Dispatch::Nothing
                }
            }
            Some(ShimMsg::Ping(ping)) => {
                Dispatch::Reply(bridge_message(BridgeMsg::Pong(LinkPong {
                    nonce: ping.nonce,
                    sent_us: ping.sent_us,
                })))
            }
            Some(ShimMsg::Pong(pong)) => {
                self.on_pong(link_id, &pong);
                Dispatch::Nothing
            }
            Some(ShimMsg::Goodbye(bye)) => Dispatch::Close(if bye.reason.is_empty() {
                "Goodbye do jogo".to_string()
            } else {
                bye.reason
            }),
            Some(ShimMsg::Capabilities(update)) => {
                self.on_capabilities_update(link_id, update);
                Dispatch::Nothing
            }
            Some(ShimMsg::CoopPoses(frame)) => {
                if let Some(sink) = self.coop_out.get() {
                    let session = self.registry.read().links.get(&link_id).cloned();
                    if let Some(session) = session {
                        sink(&session, frame);
                    }
                }
                Dispatch::Nothing
            }
            Some(ShimMsg::VrFrame(frame)) => {
                self.on_vr_frame(link_id, frame);
                Dispatch::Nothing
            }
        }
    }

    /// Resultado de comando vindo do link.
    pub fn on_command_result(&self, link_id: LinkId, mut result: CommandResult) {
        let ids = {
            let reg = self.registry.read();
            reg.session_of_link(link_id)
                .map(|s| (s.id.clone(), s.game.clone()))
        };
        if let Some((session_id, game)) = &ids {
            normalize::result(&mut result, game, session_id);
        }
        let request_id = result.request_id;
        if !self.pending.complete(request_id, link_id, result) {
            debug!(
                request_id,
                link = link_id,
                "CommandResult sem pedido pendente (expirado ou de outro link)"
            );
        }
    }

    /// `TickSnapshot` vindo do link: junta no estado, publica os eventos do tick e os
    /// `entity.updated` (se alguém pediu). Devolve `true` se é preciso mandar
    /// `ResyncRequest`.
    pub fn on_snapshot(&self, link_id: LinkId, mut snapshot: TickSnapshot) -> bool {
        let (session_id, game, adapter, resync) = {
            let mut guard = self.registry.write();
            let reg = &mut *guard;
            let Some(session_id) = reg.links.get(&link_id).cloned() else {
                return false;
            };
            let Some(session) = reg.sessions.get_mut(&session_id) else {
                return false;
            };
            for e in &mut snapshot.entities {
                normalize::entity(e, &session.game, &session_id);
            }
            let outcome = session.state.apply(link_id, &snapshot);
            (
                session_id,
                session.game.clone(),
                session.adapter.clone(),
                outcome.resync_needed,
            )
        };

        adapter.on_snapshot(&session_id, &snapshot);

        let now = now_unix_ms();
        for mut ev in std::mem::take(&mut snapshot.events) {
            normalize::event(&mut ev, &game, &session_id, now);
            self.bus.publish(ev);
        }
        if self.bus.wants_entity_updates() {
            for entity in &snapshot.entities {
                self.bus
                    .publish_entity_update(entity_update_event(&session_id, entity, now));
            }
        }
        if resync {
            debug!(session = %session_id, link = link_id, "pedindo snapshot completo (ResyncRequest)");
        }
        resync
    }

    /// `LinkPong` vindo do link.
    pub fn on_pong(&self, link_id: LinkId, pong: &LinkPong) {
        if pong.nonce & HEARTBEAT_NONCE_BIT != 0 {
            return;
        }
        if !self
            .pings
            .complete_with(pong.nonce, link_id, |started| started.elapsed())
        {
            debug!(
                nonce = pong.nonce,
                link = link_id,
                "LinkPong sem ping pendente"
            );
        }
    }

    /// Manda `Goodbye` para todos os links (encerramento do bridge).
    pub fn shutdown(&self, reason: &str) {
        let transports: Vec<Arc<dyn LinkTransport>> = {
            let reg = self.registry.read();
            reg.sessions
                .values()
                .flat_map(|s| s.links.iter().map(|l| l.transport.clone()))
                .collect()
        };
        info!(links = transports.len(), reason, "encerrando links do jogo");
        for t in transports {
            t.close(reason);
        }
    }

    // ------------------------------------------------------------------
    // Consultas
    // ------------------------------------------------------------------

    /// Sessões conectadas, em ordem de conexão.
    pub fn list_sessions(&self) -> Vec<SessionInfo> {
        let reg = self.registry.read();
        let mut out: Vec<SessionInfo> = reg.sessions.values().map(SessionData::info).collect();
        out.sort_by(|a, b| {
            a.connected_at_ms
                .cmp(&b.connected_at_ms)
                .then_with(|| a.id.cmp(&b.id))
        });
        out
    }

    /// Quantidade de sessões.
    pub fn session_count(&self) -> usize {
        self.registry.read().sessions.len()
    }

    /// Resolve `session` (vazio = a única sessão) e devolve o ID.
    pub fn resolve_session(&self, session: &str) -> Result<String, CoreError> {
        let reg = self.registry.read();
        reg.resolve(session).map(|s| s.id.clone())
    }

    /// `SessionInfo` da sessão (vazio = a única).
    pub fn session_info(&self, session: &str) -> Result<SessionInfo, CoreError> {
        let reg = self.registry.read();
        reg.resolve(session).map(SessionData::info)
    }

    /// Capacidades da sessão (união dos links).
    pub fn capabilities(&self, session: &str) -> Result<Vec<Capability>, CoreError> {
        let reg = self.registry.read();
        reg.resolve(session).map(|s| s.capabilities.clone())
    }

    /// Entidades conhecidas pelo estado da sessão (a partir dos snapshots).
    pub fn entities(&self, session: &str) -> Result<Vec<EntityState>, CoreError> {
        let reg = self.registry.read();
        reg.resolve(session).map(|s| s.state.entities())
    }

    /// Uma entidade do estado da sessão.
    pub fn entity(&self, session: &str, id: &str) -> Result<Option<EntityState>, CoreError> {
        let reg = self.registry.read();
        reg.resolve(session).map(|s| s.state.entity(id).cloned())
    }

    /// Último `WorldState` recebido pela sessão.
    pub fn world(&self, session: &str) -> Result<Option<WorldState>, CoreError> {
        let reg = self.registry.read();
        reg.resolve(session).map(|s| s.state.world().cloned())
    }

    // ------------------------------------------------------------------
    // Comandos e ping
    // ------------------------------------------------------------------

    fn plan(&self, session: &str, op: &Op) -> Result<Plan, CoreError> {
        let reg = self.registry.read();
        let s = reg.resolve(session)?;
        capability::check(&s.capabilities, op).map_err(|e| match e {
            // Protocolo 1.8: ação aposentada é UNIMPLEMENTED sempre (a mensagem diz o que usar).
            CoreError::Unsupported(msg) if capability::requirement(op).is_retired() => {
                CoreError::Unsupported(msg)
            }
            CoreError::Unsupported(msg) => {
                // O jogo sabe fazer, mas não agora: o adaptador declara a capacidade, ela já
                // esteve nesta sessão, ou o lado que a implementa não conectou (ex.: lado cliente
                // fora de um mundo). É indisponibilidade temporária, não falta de suporte.
                let declared = s.adapter.capabilities();
                let known = |name: &str| declared.contains(&name) || s.seen.contains(name);
                if s.lacks_side_of(op) || capability::requirement(op).is_satisfied_by(known) {
                    CoreError::Unavailable(format!(
                        "{}: o lado do jogo que implementa `{}` não está conectado",
                        s.id,
                        capability::op_name(op)
                    ))
                } else {
                    CoreError::Unsupported(format!("{}: {msg}", s.id))
                }
            }
            other => other,
        })?;
        let route = match s.adapter.route(op) {
            RouteTarget::BySide if s.is_split() => sides::route_for(op),
            route => route,
        };
        if route == RouteTarget::Local {
            return Ok(Plan::Local {
                session_id: s.id.clone(),
                adapter: s.adapter.clone(),
            });
        }
        if route == RouteTarget::All {
            let mut links: Vec<(LinkId, Arc<dyn LinkTransport>)> = s
                .links
                .iter()
                .filter(|l| capability::satisfies(&l.capabilities, op))
                .map(|l| (l.id, l.transport.clone()))
                .collect();
            return match links.len() {
                0 => Err(CoreError::Unavailable(format!(
                    "a sessão {} não tem link conectado que declare {} (exigido por `{}`)",
                    s.id,
                    capability::requirement(op).describe(),
                    capability::op_name(op)
                ))),
                1 => {
                    let (link_id, transport) = links.remove(0);
                    Ok(Plan::Link {
                        session_id: s.id.clone(),
                        link_id,
                        transport,
                    })
                }
                _ => Ok(Plan::Fanout {
                    session_id: s.id.clone(),
                    links,
                }),
            };
        }
        match s.select_link(route, op) {
            Some(link) => {
                if let RouteTarget::Prefer(side) = route {
                    if link.side != side && link.side != Side::Both {
                        debug!(
                            session = %s.id,
                            op = capability::op_name(op),
                            preferred = side.as_str_name(),
                            used = link.side.as_str_name(),
                            link = link.id,
                            "lado preferido ausente; usando o link que declarou a capacidade"
                        );
                    }
                }
                Ok(Plan::Link {
                    session_id: s.id.clone(),
                    link_id: link.id,
                    transport: link.transport.clone(),
                })
            }
            None => Err(CoreError::Unavailable(match route {
                RouteTarget::Side(side) => format!(
                    "a sessão {} não tem o lado {} conectado (exigido por `{}`)",
                    s.id,
                    side.as_str_name(),
                    capability::op_name(op)
                ),
                RouteTarget::Prefer(side) => format!(
                    "a sessão {} não tem o lado {} conectado nem outro link que declare {} (exigido por `{}`)",
                    s.id,
                    side.as_str_name(),
                    capability::requirement(op).describe(),
                    capability::op_name(op)
                ),
                _ => format!("a sessão {} não tem link conectado", s.id),
            })),
        }
    }

    /// Executa uma operação na sessão com o timeout padrão (o `look` ganha o tempo da mira
    /// suave, protocolo 1.3: ver [`command_timeout_for`]).
    pub async fn execute(&self, session: &str, op: Op) -> Result<CommandResult, CoreError> {
        let timeout = command_timeout_for(&op, self.config.command_timeout);
        self.execute_with_timeout(session, op, timeout).await
    }

    /// Executa uma operação na sessão: resolve a sessão, confere a capacidade, escolhe
    /// o link pelo adaptador, manda o `Command` e espera o `CommandResult`.
    ///
    /// Resultado com código diferente de OK vira [`CoreError::Game`].
    pub async fn execute_with_timeout(
        &self,
        session: &str,
        op: Op,
        timeout: Duration,
    ) -> Result<CommandResult, CoreError> {
        let name = capability::op_name(&op);
        let timeout_ms = i64::try_from(timeout.as_millis()).unwrap_or(i64::MAX);
        match self.plan(session, &op)? {
            Plan::Local {
                session_id,
                adapter,
            } => {
                let command = Command {
                    request_id: 0,
                    timeout_ms,
                    op: Some(op),
                };
                let fut = adapter.execute_local(self, &session_id, &command);
                match tokio::time::timeout(timeout, fut).await {
                    Err(_) => Err(CoreError::Timeout(format!(
                        "o adaptador da sessão {session_id} não respondeu `{name}` em {timeout_ms} ms"
                    ))),
                    Ok(None) => Err(CoreError::Unsupported(format!(
                        "o adaptador da sessão {session_id} não executa `{name}`"
                    ))),
                    Ok(Some(result)) => finish(result),
                }
            }
            Plan::Link {
                session_id,
                link_id,
                transport,
            } => {
                let (request_id, rx) = self.pending.register(link_id);
                let _guard = self.pending.guard(request_id);
                let command = Command {
                    request_id,
                    timeout_ms,
                    op: Some(op),
                };
                if transport
                    .send(bridge_message(BridgeMsg::Command(command)))
                    .is_err()
                {
                    return Err(CoreError::Unavailable(format!(
                        "o link da sessão {session_id} está fechado"
                    )));
                }
                match tokio::time::timeout(timeout, rx).await {
                    Err(_) => {
                        debug!(session = %session_id, request_id, op = name, "comando expirou");
                        Err(CoreError::Timeout(format!(
                            "a sessão {session_id} não respondeu `{name}` em {timeout_ms} ms"
                        )))
                    }
                    Ok(Err(_closed)) => Err(CoreError::Unavailable(format!(
                        "o link da sessão {session_id} caiu antes da resposta"
                    ))),
                    Ok(Ok(Err(e))) => Err(e),
                    Ok(Ok(Ok(result))) => finish(result),
                }
            }
            Plan::Fanout { session_id, links } => {
                self.execute_fanout(&session_id, name, op, links, timeout, timeout_ms)
                    .await
            }
        }
    }

    /// Protocolo 1.7 ([`RouteTarget::All`]): manda o comando a cada link e espera todos (mesmo
    /// prazo). Resultado: a primeira resposta OK, na ordem dos links, com o `data` das outras
    /// respostas OK somado (sem sobrescrever chaves); se nenhuma for OK, o primeiro erro.
    async fn execute_fanout(
        &self,
        session_id: &str,
        name: &str,
        op: Op,
        links: Vec<(LinkId, Arc<dyn LinkTransport>)>,
        timeout: Duration,
        timeout_ms: i64,
    ) -> Result<CommandResult, CoreError> {
        let deadline = tokio::time::Instant::now() + timeout;
        let mut waiting = Vec::with_capacity(links.len());
        // Os guardas tiram os pedidos pendentes no fim (ou se a chamada for cancelada no meio).
        let mut _guards = Vec::with_capacity(links.len());
        for (link_id, transport) in links {
            let (request_id, rx) = self.pending.register(link_id);
            _guards.push(self.pending.guard(request_id));
            let command = Command {
                request_id,
                timeout_ms,
                op: Some(op.clone()),
            };
            if transport
                .send(bridge_message(BridgeMsg::Command(command)))
                .is_err()
            {
                self.pending.remove(request_id);
                waiting.push((request_id, None));
            } else {
                waiting.push((request_id, Some(rx)));
            }
        }
        let mut ok: Option<CommandResult> = None;
        let mut first_err: Option<CoreError> = None;
        for (request_id, rx) in waiting {
            let outcome = match rx {
                None => Err(CoreError::Unavailable(format!(
                    "o link da sessão {session_id} está fechado"
                ))),
                Some(rx) => match tokio::time::timeout_at(deadline, rx).await {
                    Err(_) => {
                        debug!(session = %session_id, request_id, op = name, "comando expirou");
                        Err(CoreError::Timeout(format!(
                            "a sessão {session_id} não respondeu `{name}` em {timeout_ms} ms"
                        )))
                    }
                    Ok(Err(_closed)) => Err(CoreError::Unavailable(format!(
                        "o link da sessão {session_id} caiu antes da resposta"
                    ))),
                    Ok(Ok(Err(e))) => Err(e),
                    Ok(Ok(Ok(result))) => finish(result),
                },
            };
            match outcome {
                Ok(result) => match ok.as_mut() {
                    None => ok = Some(result),
                    Some(first) => merge_reply_data(first, result),
                },
                Err(e) => {
                    if first_err.is_none() {
                        first_err = Some(e);
                    }
                }
            }
        }
        match (ok, first_err) {
            (Some(result), _) => Ok(result),
            (None, Some(e)) => Err(e),
            (None, None) => Err(CoreError::Unavailable(format!(
                "a sessão {session_id} não tem link conectado para `{name}`"
            ))),
        }
    }

    /// `LinkPing` até o jogo (primeiro link da sessão) e espera o `LinkPong`.
    /// Devolve `(session_id, rtt)`.
    pub async fn ping(&self, session: &str) -> Result<(String, Duration), CoreError> {
        let (session_id, link_id, transport) = {
            let reg = self.registry.read();
            let s = reg.resolve(session)?;
            let link = s.links.first().ok_or_else(|| {
                CoreError::Unavailable(format!("a sessão {} não tem link conectado", s.id))
            })?;
            (s.id.clone(), link.id, link.transport.clone())
        };
        let (nonce, rx) = self.pings.register(link_id);
        let _guard = self.pings.guard(nonce);
        let ping = LinkPing {
            nonce,
            sent_us: now_unix_us(),
        };
        if transport
            .send(bridge_message(BridgeMsg::Ping(ping)))
            .is_err()
        {
            return Err(CoreError::Unavailable(format!(
                "o link da sessão {session_id} está fechado"
            )));
        }
        match tokio::time::timeout(self.config.ping_timeout, rx).await {
            Err(_) => Err(CoreError::Timeout(format!(
                "a sessão {session_id} não respondeu o LinkPing em {} ms",
                self.config.ping_timeout.as_millis()
            ))),
            Ok(Err(_closed)) => Err(CoreError::Unavailable(format!(
                "o link da sessão {session_id} caiu antes do pong"
            ))),
            Ok(Ok(Err(e))) => Err(e),
            Ok(Ok(Ok(rtt))) => Ok((session_id, rtt)),
        }
    }
}

/// Folga do prazo de um `look` sem `duration_ms` (mira automática pelo ângulo; no Minecraft,
/// 100 a 250 ms). Protocolo 1.3.
pub const LOOK_AUTO_EXTRA: Duration = Duration::from_millis(250);

/// Maior tempo de mira suave aceito (`LookRequest.duration_ms`, em ms). Protocolo 1.3.
pub const LOOK_MAX_DURATION_MS: i64 = 5000;

/// Protocolo 1.7: folga do prazo das ações do `Player.Task` que calculam no servidor (`path` e
/// `scan`: busca de caminho/lugares; e o `smelt`, além do tempo por item).
pub const PLAYER_TASK_SEARCH_EXTRA: Duration = Duration::from_millis(8000);

/// Protocolo 1.7: tempo por item do `smelt` (a fornalha do Minecraft leva 10 s por item).
pub const PLAYER_SMELT_ITEM_MS: u64 = 10_500;

/// Protocolo 1.7: itens do `smelt` considerados no prazo, no máximo (uma pilha).
pub const PLAYER_SMELT_MAX_ITEMS: u64 = 64;

/// Protocolo 1.8: folga do prazo do `get_blocks` (região de até 32768 células).
pub const GET_BLOCKS_EXTRA: Duration = Duration::from_millis(2000);

/// Protocolo 1.9 (complemento): folga do prazo do `get_objects` (raio de até 64 m).
pub const GET_OBJECTS_EXTRA: Duration = Duration::from_millis(1000);

/// Folga do prazo do `spawn_entity`: há jogos que só respondem quando a entidade termina de carregar.
pub const SPAWN_EXTRA: Duration = Duration::from_millis(6000);

/// Prazo de um comando a partir do prazo padrão `base`.
///
/// Protocolo 1.3: a resposta do `look` só chega quando a mira suave termina, então o prazo
/// dele ganha o tempo do giro: `base + duration_ms` quando `duration_ms > 0` (limitado a
/// [`LOOK_MAX_DURATION_MS`]), `base` quando `duration_ms = 0` (instantâneo) ou negativo e
/// `base +` [`LOOK_AUTO_EXTRA`] quando ausente (automático). As demais operações usam `base`
/// (inclusive o `mine` do companheiro, protocolo 1.4: a resposta é imediata, "aceito", e o fim
/// vem pelo evento `companion.action_finished`, como o `pick_up`; idem para `craft`, `place`,
/// `explore`, `obtain` e `staircase` do protocolo 1.6, com o andamento em
/// `companion.task_progress`).
///
/// Protocolo 1.8: o `get_blocks` ganha [`GET_BLOCKS_EXTRA`]; `break_block` e `walk` do
/// companheiro respondem na hora (fim por `companion.action_finished`) e usam `base`.
/// Protocolo 1.9 (complemento): o `get_objects` ganha [`GET_OBJECTS_EXTRA`].
///
/// Protocolo 1.7 (`Player.Task`): `path` ganha [`PLAYER_TASK_SEARCH_EXTRA`]; o `smelt`
/// (a resposta vem quando a fornalha termina) ganha essa folga mais [`PLAYER_SMELT_ITEM_MS`] por
/// item (`count` 0 = 1; no máximo [`PLAYER_SMELT_MAX_ITEMS`]); `craft` e o `stop` usam `base`; as
/// ações longas do cliente (`walk`, `mine_block`, `collect`, `eat`) respondem na hora ("aceito") e o
/// fim vem pelo evento `player.task_finished`, então também usam `base` (o `place` é rápido).
pub fn command_timeout_for(op: &Op, base: Duration) -> Duration {
    use mb_proto::v1::coop_request::Action as CoopAction;
    use mb_proto::v1::player_task_request::Action as TaskAction;
    match op {
        Op::PlayerTask(task) => match &task.action {
            Some(TaskAction::Path(_)) => base + PLAYER_TASK_SEARCH_EXTRA,
            Some(TaskAction::Smelt(smelt)) => {
                let items = u64::try_from(smelt.count.max(1))
                    .unwrap_or(1)
                    .min(PLAYER_SMELT_MAX_ITEMS);
                base + PLAYER_TASK_SEARCH_EXTRA
                    + Duration::from_millis(items * PLAYER_SMELT_ITEM_MS)
            }
            _ => base,
        },
        Op::Look(look) => match look.duration_ms {
            None => base + LOOK_AUTO_EXTRA,
            Some(ms) if ms > 0 => {
                let ms = u64::try_from(ms.min(LOOK_MAX_DURATION_MS)).unwrap_or(0);
                base + Duration::from_millis(ms)
            }
            Some(_) => base,
        },
        // Protocolo 1.8: a leitura de blocos pode ser grande (até 32768 células).
        Op::GetBlocks(_) => base + GET_BLOCKS_EXTRA,
        // Protocolo 1.9 (complemento): a busca de objetos varre um raio de até 64 m.
        Op::GetObjects(_) => base + GET_OBJECTS_EXTRA,
        Op::SpawnEntity(_) => base + SPAWN_EXTRA,
        // O boneco do co-op também é uma entidade nova.
        Op::Coop(c) if matches!(c.action, Some(CoopAction::PuppetSpawn(_))) => base + SPAWN_EXTRA,
        _ => base,
    }
}

/// Protocolo 1.7 ([`RouteTarget::All`]): soma ao `CommandReply` de `into` as chaves do `data` da
/// resposta `other` que ele ainda não tem (a primeira resposta OK manda).
fn merge_reply_data(into: &mut CommandResult, other: CommandResult) {
    use mb_proto::v1::command_result::Payload;
    let Some(Payload::Reply(extra)) = other.payload else {
        return;
    };
    match into.payload.as_mut() {
        Some(Payload::Reply(reply)) => {
            for (k, v) in extra.data {
                reply.data.entry(k).or_insert(v);
            }
        }
        None => into.payload = Some(Payload::Reply(extra)),
        Some(_) => {}
    }
}

/// Converte o `CommandResult` em erro quando o código não é OK.
fn finish(result: CommandResult) -> Result<CommandResult, CoreError> {
    match ResultCode::try_from(result.code) {
        Ok(ResultCode::Ok) => Ok(result),
        Ok(code) => Err(CoreError::from_result(code, result.message)),
        Err(_) => Err(CoreError::from_result(
            ResultCode::Error,
            format!(
                "código de resultado desconhecido ({}): {}",
                result.code, result.message
            ),
        )),
    }
}

/// Registra (debug) capacidades declaradas por um link que não constam da tabela do adaptador.
fn log_undeclared(adapter: &dyn GameAdapter, session_id: &str, caps: &[Capability]) {
    let declared = adapter.capabilities();
    if declared.is_empty() {
        return;
    }
    for cap in caps {
        if !declared.contains(&cap.name.as_str()) {
            debug!(
                session = %session_id,
                capability = %cap.name,
                "capacidade declarada pelo shim não consta da tabela do adaptador"
            );
        }
    }
}

/// `Some((adicionadas, removidas))` se o conjunto de capacidades mudou.
fn capability_change(
    before: &[Capability],
    after: &[Capability],
) -> Option<(Vec<String>, Vec<String>)> {
    if capability::same_set(before, after) {
        None
    } else {
        Some(capability::diff(before, after))
    }
}

fn session_event(kind: &str, session_id: &str, game: &str, reason: &str) -> Event {
    Event {
        r#type: kind.to_string(),
        session: session_id.to_string(),
        timestamp_ms: now_unix_ms(),
        source: None,
        target: None,
        data: data([("game", game), ("reason", reason)]),
        payload: None,
    }
}

fn entity_update_event(session_id: &str, entity: &EntityState, now: i64) -> Event {
    Event {
        r#type: ENTITY_UPDATED.to_string(),
        session: session_id.to_string(),
        timestamp_ms: now,
        source: entity.r#ref.clone(),
        target: None,
        data: HashMap::new(),
        payload: Some(event::Payload::Entity(entity.clone())),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::adapter::GameAdapter;
    use crate::events::EventFilter;
    use crate::link::{ChannelTransport, InProcessLink};
    use mb_proto::v1::{
        ChatRequest, CommandReply, EntityRef, GetPlayersRequest, GetWorldRequest, LookRequest,
        SetMovementRequest, SetTimeRequest, command_result,
    };
    use tokio::sync::mpsc::UnboundedReceiver;

    #[test]
    fn look_timeout_adds_aim_duration_protocol_1_3() {
        let base = Duration::from_millis(2000);
        let look = |duration_ms: Option<i64>| {
            Op::Look(LookRequest {
                duration_ms,
                ..Default::default()
            })
        };
        // Ausente = automático: base + 250 ms.
        assert_eq!(
            command_timeout_for(&look(None), base),
            Duration::from_millis(2250)
        );
        // > 0 = esse tempo.
        assert_eq!(
            command_timeout_for(&look(Some(800)), base),
            Duration::from_millis(2800)
        );
        assert_eq!(
            command_timeout_for(&look(Some(1)), base),
            Duration::from_millis(2001)
        );
        // Limitado a 5000 ms.
        assert_eq!(
            command_timeout_for(&look(Some(5000)), base),
            Duration::from_millis(7000)
        );
        assert_eq!(
            command_timeout_for(&look(Some(60_000)), base),
            Duration::from_millis(7000)
        );
        assert_eq!(
            command_timeout_for(&look(Some(i64::MAX)), base),
            Duration::from_millis(7000)
        );
        // 0 = instantâneo; negativo não soma nada.
        assert_eq!(command_timeout_for(&look(Some(0)), base), base);
        assert_eq!(command_timeout_for(&look(Some(-5)), base), base);
        // Outras operações: só o prazo padrão.
        assert_eq!(
            command_timeout_for(&Op::Chat(ChatRequest::default()), base),
            base
        );
        assert_eq!(
            command_timeout_for(&Op::SetMovement(SetMovementRequest::default()), base),
            base
        );
        // Protocolo 1.4: o `mine` responde na hora (o fim vem por evento): prazo padrão.
        let mine = Op::ControlCompanion(mb_proto::v1::ControlCompanionRequest {
            action: Some(mb_proto::v1::control_companion_request::Action::Mine(
                mb_proto::v1::CompanionMine {
                    target: "ore".into(),
                    count: 64,
                    radius_m: 16.0,
                },
            )),
            ..Default::default()
        });
        assert_eq!(command_timeout_for(&mine, base), base);
    }

    #[test]
    fn player_task_timeouts_protocol_1_7() {
        use mb_proto::v1::player_task_request::Action;
        use mb_proto::v1::{
            CompanionCraft, PlayerPath, PlayerScan, PlayerSmelt, PlayerStop, PlayerTaskRequest,
            PlayerWalk,
        };
        let base = Duration::from_millis(2000);
        let task = |action: Action| {
            Op::PlayerTask(PlayerTaskRequest {
                action: Some(action),
                ..Default::default()
            })
        };
        let search = base + PLAYER_TASK_SEARCH_EXTRA;
        assert_eq!(
            command_timeout_for(&task(Action::Path(PlayerPath::default())), base),
            search
        );
        // Protocolo 1.8: o `scan` foi aposentado (nem chega ao jogo): prazo padrão.
        assert_eq!(
            command_timeout_for(&task(Action::Scan(PlayerScan::default())), base),
            base
        );
        let smelt = |count: i32| {
            command_timeout_for(
                &task(Action::Smelt(PlayerSmelt {
                    item: "raw_iron".into(),
                    count,
                })),
                base,
            )
        };
        assert_eq!(smelt(0), search + Duration::from_millis(10_500));
        assert_eq!(smelt(3), search + Duration::from_millis(3 * 10_500));
        assert_eq!(smelt(1000), search + Duration::from_millis(64 * 10_500));
        // Ações que respondem na hora (o fim das longas vem por evento).
        assert_eq!(
            command_timeout_for(&task(Action::Walk(PlayerWalk::default())), base),
            base
        );
        assert_eq!(
            command_timeout_for(&task(Action::Craft(CompanionCraft::default())), base),
            base
        );
        assert_eq!(
            command_timeout_for(&task(Action::Stop(PlayerStop {})), base),
            base
        );
        // Protocolo 1.8: get_blocks ganha a folga da leitura.
        let blocks = Op::GetBlocks(mb_proto::v1::GetBlocksRequest::default());
        assert_eq!(command_timeout_for(&blocks, base), base + GET_BLOCKS_EXTRA);
        // Protocolo 1.9 (complemento): get_objects ganha a folga da busca.
        let objects = Op::GetObjects(mb_proto::v1::GetObjectsRequest::default());
        assert_eq!(
            command_timeout_for(&objects, base),
            base + GET_OBJECTS_EXTRA
        );
        let spawn = Op::SpawnEntity(mb_proto::v1::SpawnEntityRequest::default());
        assert_eq!(command_timeout_for(&spawn, base), base + SPAWN_EXTRA);
        let puppet = Op::Coop(mb_proto::v1::CoopRequest {
            action: Some(mb_proto::v1::coop_request::Action::PuppetSpawn(
                Default::default(),
            )),
            ..Default::default()
        });
        assert_eq!(command_timeout_for(&puppet, base), base + SPAWN_EXTRA);
    }

    fn hello(game: &str, instance: &str, side: Side, caps: &[&str]) -> Hello {
        Hello {
            protocol_version: Some(protocol_version()),
            game: game.to_string(),
            game_version: "1.0".to_string(),
            side: side as i32,
            instance_id: instance.to_string(),
            capabilities: capability::capabilities(caps),
            shim_version: "test".to_string(),
            process_id: 4242,
            extra: HashMap::new(),
        }
    }

    fn core_with(timeout_ms: u64, adapters: AdapterRegistry) -> Arc<Core> {
        Core::new(
            CoreConfig {
                command_timeout: Duration::from_millis(timeout_ms),
                ping_timeout: Duration::from_millis(timeout_ms),
                ..CoreConfig::default()
            },
            adapters,
        )
    }

    /// Responde todo `Command` com OK (mensagem = `label`) e todo `LinkPing` com pong.
    fn spawn_responder(
        core: Arc<Core>,
        link_id: LinkId,
        mut rx: UnboundedReceiver<BridgeMessage>,
        label: &'static str,
        code: ResultCode,
    ) -> tokio::task::JoinHandle<()> {
        tokio::spawn(async move {
            while let Some(msg) = rx.recv().await {
                match msg.msg {
                    Some(BridgeMsg::Command(cmd)) => core.on_command_result(
                        link_id,
                        CommandResult {
                            request_id: cmd.request_id,
                            code: code as i32,
                            message: label.to_string(),
                            payload: Some(command_result::Payload::Reply(CommandReply {
                                code: code as i32,
                                message: label.to_string(),
                                data: HashMap::new(),
                                entity: Some(EntityState {
                                    r#ref: Some(EntityRef::new("", "", "e-1")),
                                    ..Default::default()
                                }),
                            })),
                        },
                    ),
                    Some(BridgeMsg::Ping(p)) => core.on_pong(
                        link_id,
                        &LinkPong {
                            nonce: p.nonce,
                            sent_us: p.sent_us,
                        },
                    ),
                    Some(BridgeMsg::Goodbye(_)) => break,
                    _ => {}
                }
            }
        })
    }

    struct SplitAdapter;

    #[async_trait::async_trait]
    impl GameAdapter for SplitAdapter {
        fn game(&self) -> &str {
            "split"
        }
        fn capabilities(&self) -> &'static [&'static str] {
            &["player.chat", "world.query"]
        }
        fn route(&self, op: &Op) -> RouteTarget {
            match op {
                Op::Chat(_) => RouteTarget::Side(Side::Client),
                _ => RouteTarget::Side(Side::Server),
            }
        }
    }

    /// Chat no cliente; o resto prefere o servidor (como o adaptador do Minecraft no 1.1).
    struct PreferAdapter;

    #[async_trait::async_trait]
    impl GameAdapter for PreferAdapter {
        fn game(&self) -> &str {
            "prefer"
        }
        fn capabilities(&self) -> &'static [&'static str] {
            &["player.chat", "world.query", "world.time"]
        }
        fn route(&self, op: &Op) -> RouteTarget {
            match op {
                Op::Chat(_) => RouteTarget::Side(Side::Client),
                _ => RouteTarget::Prefer(Side::Server),
            }
        }
    }

    /// Lista de textos em `data[key]` (vazia se ausente).
    fn data_list(ev: &Event, key: &str) -> Vec<String> {
        ev.data
            .get(key)
            .and_then(Value::as_list)
            .unwrap_or_default()
            .iter()
            .filter_map(Value::as_str)
            .map(str::to_string)
            .collect()
    }

    struct LocalAdapter;

    #[async_trait::async_trait]
    impl GameAdapter for LocalAdapter {
        fn game(&self) -> &str {
            "local"
        }
        fn capabilities(&self) -> &'static [&'static str] {
            &["player.query"]
        }
        fn route(&self, _op: &Op) -> RouteTarget {
            RouteTarget::Local
        }
        async fn execute_local(
            &self,
            _core: &Core,
            _session_id: &str,
            command: &Command,
        ) -> Option<CommandResult> {
            match command.op {
                Some(Op::GetPlayers(_)) => Some(CommandResult {
                    request_id: command.request_id,
                    code: ResultCode::Ok as i32,
                    message: "local".into(),
                    payload: None,
                }),
                _ => None,
            }
        }
    }

    #[test]
    fn session_ids_merge_and_resolution() {
        let core = core_with(100, AdapterRegistry::new());
        assert_eq!(core.resolve_session(""), Err(CoreError::NoSession));

        let (t1, _r1) = ChannelTransport::new("a");
        let a = core
            .open_link(
                &hello("g", "inst-1", Side::Client, &["player.movement"]),
                t1,
            )
            .expect("link aceito");
        assert_eq!(a.session_id, "g-1");
        assert!(a.new_session);
        assert!(a.ack.accepted);
        assert_eq!(a.ack.heartbeat_interval_ms, 1000);
        assert_eq!(a.ack.link_timeout_ms, 5000);

        let (t2, _r2) = ChannelTransport::new("b");
        let b = core
            .open_link(&hello("g", "inst-1", Side::Server, &["world.query"]), t2)
            .expect("segundo lado");
        assert_eq!(
            b.session_id, "g-1",
            "mesmo (game, instance_id) = mesma sessão"
        );
        assert!(!b.new_session);

        let info = core.session_info("").expect("única sessão");
        assert_eq!(info.sides.len(), 2);
        let caps: Vec<&str> = info.capabilities.iter().map(|c| c.name.as_str()).collect();
        assert_eq!(caps, vec!["player.movement", "world.query"]);
        assert_eq!(info.process_id, 4242);

        let (t3, _r3) = ChannelTransport::new("c");
        let c = core
            .open_link(&hello("g", "inst-2", Side::Both, &[]), t3)
            .expect("outra instância");
        assert_eq!(c.session_id, "g-2");
        assert!(matches!(
            core.resolve_session(""),
            Err(CoreError::AmbiguousSession { count: 2, .. })
        ));
        assert_eq!(
            core.resolve_session("nada-1"),
            Err(CoreError::SessionNotFound("nada-1".into()))
        );
        assert_eq!(core.resolve_session(" g-2 ").as_deref(), Ok("g-2"));

        core.close_link(a.link_id, "teste");
        assert_eq!(core.session_count(), 2, "g-1 ainda tem o lado servidor");
        core.close_link(b.link_id, "teste");
        assert_eq!(core.session_count(), 1);
        core.close_link(b.link_id, "de novo");
        assert_eq!(core.resolve_session("").as_deref(), Ok("g-2"));
    }

    #[test]
    fn rejects_incompatible_protocol_and_missing_game() {
        let core = core_with(100, AdapterRegistry::new());
        let mut h = hello("g", "i", Side::Both, &[]);
        h.protocol_version = Some(ProtocolVersion { major: 2, minor: 0 });
        let (t, _r) = ChannelTransport::new("x");
        assert!(matches!(
            core.open_link(&h, t),
            Err(CoreError::InvalidArgument(_))
        ));
        let h = hello("", "i", Side::Both, &[]);
        let (t, _r) = ChannelTransport::new("x");
        assert!(matches!(
            core.open_link(&h, t),
            Err(CoreError::InvalidArgument(_))
        ));
        assert_eq!(core.session_count(), 0);
        assert!(!core.rejected_ack("motivo").accepted);
    }

    #[tokio::test]
    async fn routes_by_side_and_reports_missing_side() {
        let adapters =
            AdapterRegistry::new().with("split", || Arc::new(SplitAdapter) as Arc<dyn GameAdapter>);
        let core = core_with(500, adapters);
        let (tc, rc) = ChannelTransport::new("client");
        let client = core
            .open_link(&hello("split", "i", Side::Client, &["player.chat"]), tc)
            .expect("cliente");
        let (ts, rs) = ChannelTransport::new("server");
        let server = core
            .open_link(&hello("split", "i", Side::Server, &["world.query"]), ts)
            .expect("servidor");
        let hc = spawn_responder(core.clone(), client.link_id, rc, "client", ResultCode::Ok);
        let hs = spawn_responder(core.clone(), server.link_id, rs, "server", ResultCode::Ok);

        let r = core
            .execute("", Op::Chat(ChatRequest::default()))
            .await
            .expect("chat");
        assert_eq!(r.message, "client");
        let r = core
            .execute("", Op::GetWorld(GetWorldRequest::default()))
            .await
            .expect("world");
        assert_eq!(r.message, "server");
        // O shim mandou EntityRef só com id; o core completa game/sessão.
        match r.payload {
            Some(command_result::Payload::Reply(reply)) => {
                let er = reply.entity.and_then(|e| e.r#ref).expect("ref");
                assert_eq!(er.game, "split");
                assert_eq!(er.session, "split-1");
            }
            other => panic!("payload inesperado: {other:?}"),
        }

        core.close_link(client.link_id, "cliente saiu");
        let err = core
            .execute("split-1", Op::Chat(ChatRequest::default()))
            .await
            .expect_err("sem lado cliente");
        // O adaptador declara player.chat; o lado que o traz caiu → indisponível, não "sem suporte".
        assert!(
            matches!(err, CoreError::Unavailable(_)),
            "lado cliente ausente: {err:?}"
        );

        core.shutdown("fim");
        let _ = hs.await;
        hc.abort();
    }

    #[tokio::test]
    async fn missing_side_is_unavailable_when_capability_present() {
        let adapters =
            AdapterRegistry::new().with("split", || Arc::new(SplitAdapter) as Arc<dyn GameAdapter>);
        let core = core_with(500, adapters);
        // O lado servidor declara player.chat, mas o adaptador manda chat para o cliente.
        let (ts, _rs) = ChannelTransport::new("server");
        core.open_link(&hello("split", "i", Side::Server, &["player.chat"]), ts)
            .expect("servidor");
        let err = core
            .execute("", Op::Chat(ChatRequest::default()))
            .await
            .expect_err("sem cliente");
        assert!(matches!(err, CoreError::Unavailable(_)), "{err:?}");
    }

    #[tokio::test]
    async fn missing_capability_is_unsupported() {
        let core = core_with(500, AdapterRegistry::new());
        let (t, _r) = ChannelTransport::new("x");
        core.open_link(&hello("g", "i", Side::Both, &["player.query"]), t)
            .expect("link");
        let err = core
            .execute("", Op::SetMovement(SetMovementRequest::default()))
            .await
            .expect_err("sem capacidade");
        assert_eq!(err.kind(), crate::ErrorKind::Unimplemented);
        assert_eq!(core.pending_commands(), 0);
    }

    #[tokio::test]
    async fn silent_game_times_out_and_cleans_pending() {
        let core = core_with(60, AdapterRegistry::new());
        let (t, mut r) = ChannelTransport::new("x");
        core.open_link(&hello("g", "i", Side::Both, &["player.query"]), t)
            .expect("link");
        let err = core
            .execute("", Op::GetPlayers(GetPlayersRequest::default()))
            .await
            .expect_err("timeout");
        assert!(matches!(err, CoreError::Timeout(_)), "{err:?}");
        assert_eq!(core.pending_commands(), 0);
        // O comando chegou ao link com request_id e timeout preenchidos.
        match r.try_recv().ok().and_then(|m| m.msg) {
            Some(BridgeMsg::Command(cmd)) => {
                assert!(cmd.request_id > 0);
                assert_eq!(cmd.timeout_ms, 60);
            }
            other => panic!("esperava Command, veio {other:?}"),
        }
    }

    #[tokio::test]
    async fn link_drop_fails_in_flight_command() {
        let core = core_with(5000, AdapterRegistry::new());
        let (t, _r) = ChannelTransport::new("x");
        let opened = core
            .open_link(&hello("g", "i", Side::Both, &["player.query"]), t)
            .expect("link");
        let c2 = core.clone();
        let task = tokio::spawn(async move {
            c2.execute("g-1", Op::GetPlayers(GetPlayersRequest::default()))
                .await
        });
        // Espera o comando ficar pendente.
        for _ in 0..100 {
            if core.pending_commands() == 1 {
                break;
            }
            tokio::time::sleep(Duration::from_millis(5)).await;
        }
        core.close_link(opened.link_id, "conexão perdida");
        let res = task.await.expect("task");
        assert!(matches!(res, Err(CoreError::Unavailable(_))), "{res:?}");
    }

    #[tokio::test]
    async fn game_error_codes_propagate() {
        let core = core_with(500, AdapterRegistry::new());
        let (t, r) = ChannelTransport::new("x");
        let opened = core
            .open_link(&hello("g", "i", Side::Both, &["player.query"]), t)
            .expect("link");
        let _h = spawn_responder(
            core.clone(),
            opened.link_id,
            r,
            "não achei",
            ResultCode::NotFound,
        );
        let err = core
            .execute("", Op::GetPlayers(GetPlayersRequest::default()))
            .await
            .expect_err("NOT_FOUND");
        assert_eq!(err.kind(), crate::ErrorKind::NotFound);
        assert_eq!(err.to_string(), "não achei");
    }

    #[tokio::test]
    async fn result_from_other_link_is_ignored() {
        let core = core_with(80, AdapterRegistry::new());
        let (t1, mut r1) = ChannelTransport::new("a");
        let l1 = core
            .open_link(&hello("g", "a", Side::Both, &["player.query"]), t1)
            .expect("a");
        let (t2, _r2) = ChannelTransport::new("b");
        let l2 = core
            .open_link(&hello("h", "b", Side::Both, &[]), t2)
            .expect("b");
        let c2 = core.clone();
        let task = tokio::spawn(async move {
            c2.execute("g-1", Op::GetPlayers(GetPlayersRequest::default()))
                .await
        });
        let cmd = loop {
            if let Some(BridgeMsg::Command(cmd)) = r1.recv().await.and_then(|m| m.msg) {
                break cmd;
            }
        };
        // Link errado responde: ignorado; o pedido expira.
        core.on_command_result(
            l2.link_id,
            CommandResult {
                request_id: cmd.request_id,
                code: ResultCode::Ok as i32,
                ..Default::default()
            },
        );
        let res = task.await.expect("task");
        assert!(matches!(res, Err(CoreError::Timeout(_))), "{res:?}");
        let _ = l1;
    }

    #[tokio::test]
    async fn ping_measures_rtt() {
        let core = core_with(500, AdapterRegistry::new());
        let (t, r) = ChannelTransport::new("x");
        let opened = core
            .open_link(&hello("g", "i", Side::Both, &[]), t)
            .expect("link");
        let _h = spawn_responder(core.clone(), opened.link_id, r, "", ResultCode::Ok);
        let (sid, rtt) = core.ping("").await.expect("pong");
        assert_eq!(sid, "g-1");
        assert!(rtt < Duration::from_millis(500));
    }

    #[tokio::test]
    async fn local_route_uses_adapter() {
        let adapters =
            AdapterRegistry::new().with("local", || Arc::new(LocalAdapter) as Arc<dyn GameAdapter>);
        let core = core_with(500, adapters);
        let (t, _r) = ChannelTransport::new("x");
        core.open_link(&hello("local", "i", Side::Both, &["player.query"]), t)
            .expect("link");
        let r = core
            .execute("", Op::GetPlayers(GetPlayersRequest::default()))
            .await
            .expect("local");
        assert_eq!(r.message, "local");
    }

    #[tokio::test]
    async fn session_events_and_snapshot_events() {
        let core = core_with(500, AdapterRegistry::new());
        let mut all = core.events().subscribe(EventFilter::all());
        let mut updates = core.events().subscribe(EventFilter {
            include_entity_updates: true,
            types: vec!["none".into()],
            ..Default::default()
        });

        let (mut link, ack) =
            InProcessLink::connect(&core, &hello("g", "i", Side::Both, &[])).expect("link");
        assert!(ack.accepted);
        let opened = all.recv().await.expect("session.opened");
        assert_eq!(opened.r#type, "session.opened");
        assert_eq!(opened.session, "g-1");
        assert_eq!(opened.data.get("game").and_then(Value::as_str), Some("g"));

        let snapshot = TickSnapshot {
            seq: 1,
            game_time_ms: 50,
            full: true,
            entities: vec![EntityState {
                r#ref: Some(EntityRef::new("", "", "npc-1")),
                ..Default::default()
            }],
            removed: vec![],
            world: Some(WorldState {
                weather: "clear".into(),
                ..Default::default()
            }),
            events: vec![Event {
                r#type: "entity.spawned".into(),
                source: Some(EntityRef::new("", "", "npc-1")),
                ..Default::default()
            }],
            side: Side::Both as i32,
            ..Default::default()
        };
        assert!(link.send_snapshot(snapshot));
        let spawned = all.recv().await.expect("evento do tick");
        assert_eq!(spawned.r#type, "entity.spawned");
        assert_eq!(spawned.session, "g-1");
        assert!(spawned.timestamp_ms > 0);
        assert_eq!(spawned.source.map(|s| s.game), Some("g".to_string()));

        let upd = updates.recv().await.expect("entity.updated");
        assert_eq!(upd.r#type, "entity.updated");
        assert_eq!(upd.source.map(|s| s.id), Some("npc-1".to_string()));

        assert_eq!(core.entities("").map(|e| e.len()), Ok(1));
        assert_eq!(
            core.world("").ok().flatten().map(|w| w.weather),
            Some("clear".to_string())
        );

        // Delta sem snapshot completo antes num link novo pede resync.
        let (mut other, _) =
            InProcessLink::connect(&core, &hello("g", "i", Side::Client, &[])).expect("lado 2");
        assert!(other.send_snapshot(TickSnapshot {
            seq: 9,
            ..Default::default()
        }));
        match other.try_recv().and_then(|m| m.msg) {
            Some(BridgeMsg::Resync(_)) => {}
            other => panic!("esperava ResyncRequest, veio {other:?}"),
        }

        // Ping do jogo é respondido pelo core.
        assert!(link.send(mb_proto::shim_message(ShimMsg::Ping(LinkPing {
            nonce: 7,
            sent_us: 1
        }))));
        match link.try_recv().and_then(|m| m.msg) {
            Some(BridgeMsg::Pong(p)) => assert_eq!(p.nonce, 7),
            other => panic!("esperava LinkPong, veio {other:?}"),
        }

        drop(other);
        link.close("fim do teste");
        let closed = loop {
            let ev = all.recv().await.expect("evento");
            if ev.r#type == "session.closed" {
                break ev;
            }
        };
        assert_eq!(closed.session, "g-1");
        assert_eq!(core.session_count(), 0);
    }

    #[tokio::test]
    async fn vr_frames_status_and_errors() {
        use mb_proto::v1::{VrFrame, VrStatus};
        let core = core_with(100, AdapterRegistry::new());
        let (t, _r) = ChannelTransport::new("sem-vr");
        let flat = core
            .open_link(&hello("g", "a", Side::Both, &["player.query"]), t)
            .expect("link");
        for err in [
            core.vr_status("g-1").err(),
            core.vr_frame("g-1").err(),
            core.watch_vr("g-1").err(),
            core.check_vr_haptics("g-1").err(),
        ] {
            assert!(
                matches!(&err, Some(CoreError::Unsupported(m)) if m.contains("vr.")),
                "{err:?}"
            );
        }
        core.close_link(flat.link_id, "fim");

        let (t, _r) = ChannelTransport::new("vr");
        let caps = ["vr.status", "vr.pose", "vr.haptics"];
        let link = core
            .open_link(&hello("g", "b", Side::Both, &caps), t)
            .expect("link");
        assert!(
            !core.vr_status("").expect("status").failure.is_empty(),
            "ainda sem quadro"
        );
        let mut watch = core.watch_vr("").expect("acompanha");
        let send = |active: bool, failure: &str| {
            let status = VrStatus {
                active,
                failure: failure.into(),
                ..Default::default()
            };
            let frame = VrFrame {
                captured_us: 5,
                status: Some(status),
                ..Default::default()
            };
            core.dispatch(
                link.link_id,
                mb_proto::shim_message(ShimMsg::VrFrame(frame)),
            );
        };
        send(false, "headset desligado");
        assert_eq!(
            core.vr_status("").expect("status").failure,
            "headset desligado"
        );
        let err = core.vr_frame("").expect_err("desligado");
        assert!(
            matches!(&err, CoreError::Unavailable(m) if m.contains("headset desligado")),
            "{err:?}"
        );
        assert!(matches!(
            core.check_vr_haptics(""),
            Err(CoreError::Unavailable(_))
        ));

        send(true, "");
        assert_eq!(core.vr_frame("").expect("quadro").captured_us, 5);
        assert_eq!(core.check_vr_haptics(""), Ok(()));
        watch.changed().await.expect("mudou");
        assert!(watch.borrow_and_update().is_some());

        tokio::time::sleep(Duration::from_millis(1100)).await;
        assert!(!core.vr_status("").expect("status").active, "o jogo parou");
        assert!(core.vr_frame("").is_err());

        core.close_link(link.link_id, "fim");
        tokio::time::timeout(Duration::from_secs(1), async {
            while watch.changed().await.is_ok() {}
        })
        .await
        .expect("a sessão fechou: quem acompanha fica sabendo");
    }

    #[test]
    fn accepts_older_minor_and_acks_current_version() {
        assert_eq!((PROTOCOL_MAJOR, PROTOCOL_MINOR), (1, 15));
        let core = core_with(100, AdapterRegistry::new());
        let mut h = hello("g", "i", Side::Both, &[]);
        h.protocol_version = Some(ProtocolVersion { major: 1, minor: 0 });
        let (t, _r) = ChannelTransport::new("x");
        let opened = core
            .open_link(&h, t)
            .expect("shim 1.0 é aceito (mesmo major)");
        assert!(opened.ack.accepted);
        assert_eq!(
            opened.ack.protocol_version,
            Some(ProtocolVersion {
                major: 1,
                minor: 15
            })
        );
        // A sessão guarda a versão que o shim falou.
        assert_eq!(
            core.session_info("").map(|i| i.protocol_version),
            Ok(Some(ProtocolVersion { major: 1, minor: 0 }))
        );
        // Shim 1.1 também é aceito.
        let mut h11 = hello("g", "i2", Side::Both, &[]);
        h11.protocol_version = Some(ProtocolVersion { major: 1, minor: 1 });
        let (t2, _r2) = ChannelTransport::new("y");
        assert!(
            core.open_link(&h11, t2)
                .expect("shim 1.1 é aceito")
                .ack
                .accepted
        );
        // Shim 1.2 também é aceito.
        let mut h12 = hello("g", "i3", Side::Both, &[]);
        h12.protocol_version = Some(ProtocolVersion { major: 1, minor: 2 });
        let (t3, _r3) = ChannelTransport::new("z");
        assert!(
            core.open_link(&h12, t3)
                .expect("shim 1.2 é aceito")
                .ack
                .accepted
        );
        // Shim 1.3 também é aceito.
        let mut h13 = hello("g", "i4", Side::Both, &[]);
        h13.protocol_version = Some(ProtocolVersion { major: 1, minor: 3 });
        let (t4, _r4) = ChannelTransport::new("w");
        assert!(
            core.open_link(&h13, t4)
                .expect("shim 1.3 é aceito")
                .ack
                .accepted
        );
        // Shim 1.4 também é aceito.
        let mut h14 = hello("g", "i5", Side::Both, &[]);
        h14.protocol_version = Some(ProtocolVersion { major: 1, minor: 4 });
        let (t5, _r5) = ChannelTransport::new("v");
        assert!(
            core.open_link(&h14, t5)
                .expect("shim 1.4 é aceito")
                .ack
                .accepted
        );
        // Shim 1.5 também é aceito.
        let mut h15 = hello("g", "i6", Side::Both, &[]);
        h15.protocol_version = Some(ProtocolVersion { major: 1, minor: 5 });
        let (t6, _r6) = ChannelTransport::new("u");
        assert!(
            core.open_link(&h15, t6)
                .expect("shim 1.5 é aceito")
                .ack
                .accepted
        );
        // Shim 1.6 também é aceito (protocolo 1.7: o bridge fala 1.7).
        let mut h16 = hello("g", "i7", Side::Both, &[]);
        h16.protocol_version = Some(ProtocolVersion { major: 1, minor: 6 });
        let (t7, _r7) = ChannelTransport::new("s");
        assert!(
            core.open_link(&h16, t7)
                .expect("shim 1.6 é aceito")
                .ack
                .accepted
        );
        // Shim 1.7 também é aceito (protocolo 1.8: o bridge fala 1.8).
        let mut h17 = hello("g", "i8", Side::Both, &[]);
        h17.protocol_version = Some(ProtocolVersion { major: 1, minor: 7 });
        let (t8, _r8) = ChannelTransport::new("r");
        assert!(
            core.open_link(&h17, t8)
                .expect("shim 1.7 é aceito")
                .ack
                .accepted
        );
        // Shim 1.8 também é aceito (protocolo 1.9: o bridge fala 1.9).
        let mut h18 = hello("g", "i9", Side::Both, &[]);
        h18.protocol_version = Some(ProtocolVersion { major: 1, minor: 8 });
        let (t9, _r9) = ChannelTransport::new("q");
        assert!(
            core.open_link(&h18, t9)
                .expect("shim 1.8 é aceito")
                .ack
                .accepted
        );
    }

    #[test]
    fn update_session_extra_merges_keys() {
        let core = core_with(100, AdapterRegistry::new());
        let mut h = hello("g", "i", Side::Both, &[]);
        h.extra = data([("a", Value::int(1)), ("b", Value::bool(false))]);
        let (t, _r) = ChannelTransport::new("x");
        let opened = core.open_link(&h, t).expect("link");
        assert!(core.update_session_extra(
            opened.link_id,
            data([("b", Value::bool(true)), ("c", Value::string("z"))])
        ));
        let info = core.session_info(&opened.session_id).expect("sessão");
        assert_eq!(info.extra.get("a").and_then(Value::as_i64), Some(1));
        assert_eq!(info.extra.get("b").and_then(Value::as_bool), Some(true));
        assert_eq!(info.extra.get("c").and_then(Value::as_str), Some("z"));
        assert!(
            !core.update_session_extra(9999, HashMap::new()),
            "link desconhecido"
        );
    }

    #[tokio::test]
    async fn capabilities_update_replaces_link_caps_and_emits_event() {
        let core = core_with(500, AdapterRegistry::new());
        let mut events = core.events().subscribe(EventFilter {
            types: vec!["session.*".into()],
            ..Default::default()
        });
        let (mut client, _) = InProcessLink::connect(
            &core,
            &hello("g", "i", Side::Client, &["player.movement", "player.chat"]),
        )
        .expect("cliente");
        let opened = events.recv().await.expect("session.opened");
        assert_eq!(opened.r#type, SESSION_OPENED);

        // O lado cliente entrou num servidor com relé: ganha world.time, perde player.chat.
        assert!(client.send_capabilities(
            capability::capabilities(&["player.movement", "world.time"]),
            "entrou no servidor X",
        ));
        let ev = events.recv().await.expect("session.capabilities_changed");
        assert_eq!(ev.r#type, SESSION_CAPABILITIES_CHANGED);
        assert_eq!(ev.r#type, "session.capabilities_changed");
        assert_eq!(ev.session, "g-1");
        assert!(ev.timestamp_ms > 0);
        assert_eq!(data_list(&ev, "added"), vec!["world.time".to_string()]);
        assert_eq!(data_list(&ev, "removed"), vec!["player.chat".to_string()]);
        assert_eq!(
            ev.data.get("reason").and_then(Value::as_str),
            Some("entrou no servidor X")
        );
        assert_eq!(ev.data.get("game").and_then(Value::as_str), Some("g"));
        let names: Vec<String> = core
            .capabilities("g-1")
            .expect("capacidades")
            .into_iter()
            .map(|c| c.name)
            .collect();
        assert_eq!(
            names,
            vec!["player.movement".to_string(), "world.time".to_string()]
        );
        let info = core.session_info("g-1").expect("sessão");
        assert_eq!(
            info.capabilities.len(),
            2,
            "SessionInfo acompanha a mudança"
        );

        // Mesma lista (outra ordem): nada muda, nenhum evento.
        assert!(client.send_capabilities(
            capability::capabilities(&["world.time", "player.movement"]),
            "permissões recarregadas",
        ));
        assert!(events.try_recv().is_none(), "sem mudança, sem evento");

        // Um segundo lado entra com capacidades novas: também é mudança da sessão.
        let (server, _) = InProcessLink::connect(
            &core,
            &hello("g", "i", Side::Server, &["world.time", "world.query"]),
        )
        .expect("servidor");
        let joined = events.recv().await.expect("mudança na entrada do lado");
        assert_eq!(joined.r#type, SESSION_CAPABILITIES_CHANGED);
        assert_eq!(data_list(&joined, "added"), vec!["world.query".to_string()]);
        assert!(data_list(&joined, "removed").is_empty());
        assert!(
            joined
                .data
                .get("reason")
                .and_then(Value::as_str)
                .is_some_and(|r| r.contains("SIDE_SERVER")),
            "{joined:?}"
        );

        // O cliente perde world.time, mas o lado servidor continua declarando: sem mudança.
        assert!(client.send_capabilities(capability::capabilities(&["player.movement"]), ""));
        assert!(
            events.try_recv().is_none(),
            "world.time ainda vem do lado servidor"
        );

        // Lista vazia: perde player.movement; motivo vazio vira um texto padrão.
        assert!(client.send_capabilities(Vec::new(), "  "));
        let ev = events.recv().await.expect("remoção");
        assert!(data_list(&ev, "added").is_empty());
        assert_eq!(
            data_list(&ev, "removed"),
            vec!["player.movement".to_string()]
        );
        assert!(
            ev.data
                .get("reason")
                .and_then(Value::as_str)
                .is_some_and(|r| !r.trim().is_empty())
        );

        // O lado servidor sai e a sessão continua (cliente): o que ele trazia some.
        drop(server);
        let ev = events.recv().await.expect("saída do lado servidor");
        assert_eq!(ev.r#type, SESSION_CAPABILITIES_CHANGED);
        assert_eq!(
            data_list(&ev, "removed"),
            vec!["world.time".to_string(), "world.query".to_string()]
        );
        assert_eq!(core.capabilities("g-1").map(|c| c.len()), Ok(0));

        // Link desconhecido: ignorado sem pânico e sem evento.
        core.on_capabilities_update(424_242, CapabilitiesUpdate::default());
        assert!(events.try_recv().is_none());

        client.close("fim do teste");
        let closed = events.recv().await.expect("session.closed");
        assert_eq!(closed.r#type, SESSION_CLOSED);
    }

    /// Protocolo 1.7: o `Player.Task` do `stop` vai a todos os links capazes (`RouteTarget::All`);
    /// as demais ações, ao lado da capacidade.
    struct FanoutAdapter;

    #[async_trait::async_trait]
    impl GameAdapter for FanoutAdapter {
        fn game(&self) -> &str {
            "fanout"
        }
        fn capabilities(&self) -> &'static [&'static str] {
            &["player.autopilot", "player.tasks"]
        }
        fn route(&self, op: &Op) -> RouteTarget {
            use mb_proto::v1::player_task_request::Action;
            match op {
                Op::PlayerTask(r) => match r.action {
                    Some(Action::Stop(_)) => RouteTarget::All,
                    Some(Action::Walk(_)) => RouteTarget::Side(Side::Client),
                    _ => RouteTarget::Prefer(Side::Server),
                },
                _ => RouteTarget::Any,
            }
        }
    }

    /// Responde todo `Command` com `code`, mensagem = `label` e `data` `{side: label, <label>: true}`;
    /// conta os comandos recebidos.
    fn spawn_counting_responder(
        core: Arc<Core>,
        link_id: LinkId,
        mut rx: UnboundedReceiver<BridgeMessage>,
        label: &'static str,
        code: ResultCode,
        count: Arc<AtomicU64>,
    ) -> tokio::task::JoinHandle<()> {
        tokio::spawn(async move {
            while let Some(msg) = rx.recv().await {
                match msg.msg {
                    Some(BridgeMsg::Command(cmd)) => {
                        count.fetch_add(1, Ordering::SeqCst);
                        let ok = code == ResultCode::Ok;
                        core.on_command_result(
                            link_id,
                            CommandResult {
                                request_id: cmd.request_id,
                                code: code as i32,
                                message: label.to_string(),
                                payload: ok.then(|| {
                                    command_result::Payload::Reply(CommandReply {
                                        code: code as i32,
                                        message: label.to_string(),
                                        data: data([
                                            ("side", Value::from(label)),
                                            (label, Value::from(true)),
                                        ]),
                                        entity: None,
                                    })
                                }),
                            },
                        );
                    }
                    Some(BridgeMsg::Goodbye(_)) => break,
                    _ => {}
                }
            }
        })
    }

    fn player_task(action: mb_proto::v1::player_task_request::Action) -> Op {
        Op::PlayerTask(mb_proto::v1::PlayerTaskRequest {
            action: Some(action),
            ..Default::default()
        })
    }

    #[tokio::test]
    async fn route_all_fans_out_to_every_capable_link_protocol_1_7() {
        use mb_proto::v1::player_task_request::Action;
        use mb_proto::v1::{PlayerStop, PlayerWalk};
        let adapters = AdapterRegistry::new()
            .with("fanout", || Arc::new(FanoutAdapter) as Arc<dyn GameAdapter>);
        let core = core_with(500, adapters);
        let stop = || player_task(Action::Stop(PlayerStop {}));

        // Só o servidor: o stop vai a ele (um link só).
        let (ts, rs) = ChannelTransport::new("server");
        let server = core
            .open_link(&hello("fanout", "i", Side::Server, &["player.tasks"]), ts)
            .expect("servidor");
        let server_count = Arc::new(AtomicU64::new(0));
        let hs = spawn_counting_responder(
            core.clone(),
            server.link_id,
            rs,
            "server",
            ResultCode::Ok,
            server_count.clone(),
        );
        let r = core.execute("", stop()).await.expect("stop no servidor");
        assert_eq!(r.message, "server");
        assert_eq!(server_count.load(Ordering::SeqCst), 1);
        // walk exige o lado cliente (player.autopilot), que o adaptador declara: UNAVAILABLE.
        let err = core
            .execute("", player_task(Action::Walk(PlayerWalk::default())))
            .await
            .expect_err("sem cliente");
        assert!(matches!(err, CoreError::Unavailable(_)), "{err:?}");

        // O cliente entra (e responde erro): o stop vai aos dois e a resposta OK do servidor vale.
        let (tc, rc) = ChannelTransport::new("client");
        let client = core
            .open_link(
                &hello("fanout", "i", Side::Client, &["player.autopilot"]),
                tc,
            )
            .expect("cliente");
        let client_count = Arc::new(AtomicU64::new(0));
        let hc = spawn_counting_responder(
            core.clone(),
            client.link_id,
            rc,
            "client",
            ResultCode::Error,
            client_count.clone(),
        );
        let r = core.execute("", stop()).await.expect("stop: um OK basta");
        assert_eq!(r.message, "server");
        assert_eq!(server_count.load(Ordering::SeqCst), 2);
        assert_eq!(client_count.load(Ordering::SeqCst), 1);
        assert_eq!(core.pending_commands(), 0, "nenhum pedido pendente sobra");
        core.close_link(client.link_id, "troca");
        hc.abort();

        // Cliente que responde OK: a primeira resposta OK (ordem dos links) manda e o data junta.
        let (tc, rc) = ChannelTransport::new("client2");
        let client = core
            .open_link(
                &hello("fanout", "i", Side::Client, &["player.autopilot"]),
                tc,
            )
            .expect("cliente");
        let hc = spawn_counting_responder(
            core.clone(),
            client.link_id,
            rc,
            "client",
            ResultCode::Ok,
            client_count.clone(),
        );
        let r = core.execute("", stop()).await.expect("stop nos dois");
        assert_eq!(r.message, "server");
        assert_eq!(client_count.load(Ordering::SeqCst), 2);
        match r.payload {
            Some(command_result::Payload::Reply(reply)) => {
                assert_eq!(
                    reply.data.get("side").and_then(Value::as_str),
                    Some("server")
                );
                assert_eq!(
                    reply.data.get("server").and_then(Value::as_bool),
                    Some(true)
                );
                assert_eq!(
                    reply.data.get("client").and_then(Value::as_bool),
                    Some(true)
                );
            }
            other => panic!("payload inesperado: {other:?}"),
        }
        // walk agora vai só ao cliente.
        let r = core
            .execute("", player_task(Action::Walk(PlayerWalk::default())))
            .await
            .expect("walk");
        assert_eq!(r.message, "client");
        assert_eq!(server_count.load(Ordering::SeqCst), 3);

        core.shutdown("fim");
        let _ = hs.await;
        let _ = hc.await;
    }

    #[tokio::test]
    async fn route_all_fails_only_when_every_link_fails() {
        use mb_proto::v1::PlayerStop;
        use mb_proto::v1::player_task_request::Action;
        let adapters = AdapterRegistry::new()
            .with("fanout", || Arc::new(FanoutAdapter) as Arc<dyn GameAdapter>);
        let core = core_with(300, adapters);
        let (tc, rc) = ChannelTransport::new("client");
        let client = core
            .open_link(
                &hello("fanout", "i", Side::Client, &["player.autopilot"]),
                tc,
            )
            .expect("cliente");
        let (ts, _rs) = ChannelTransport::new("server");
        // O servidor nunca responde (expira); o cliente responde NOT_FOUND.
        let _server = core
            .open_link(&hello("fanout", "i", Side::Server, &["player.tasks"]), ts)
            .expect("servidor");
        let count = Arc::new(AtomicU64::new(0));
        let hc = spawn_counting_responder(
            core.clone(),
            client.link_id,
            rc,
            "client",
            ResultCode::NotFound,
            count.clone(),
        );
        let err = core
            .execute("", player_task(Action::Stop(PlayerStop {})))
            .await
            .expect_err("todos falharam");
        // O primeiro erro, na ordem dos links (o cliente conectou antes).
        assert_eq!(err.kind(), crate::ErrorKind::NotFound, "{err:?}");
        assert_eq!(count.load(Ordering::SeqCst), 1);
        assert_eq!(core.pending_commands(), 0);
        core.shutdown("fim");
        let _ = hc.await;
    }

    #[tokio::test]
    async fn prefer_side_falls_back_to_link_that_declares_capability() {
        let adapters = AdapterRegistry::new()
            .with("prefer", || Arc::new(PreferAdapter) as Arc<dyn GameAdapter>);
        let core = core_with(500, adapters);

        // Só o lado cliente (ex.: Minecraft num servidor remoto com relé), declarando world.query.
        let (tc, rc) = ChannelTransport::new("client");
        let client = core
            .open_link(
                &hello("prefer", "i", Side::Client, &["player.chat", "world.query"]),
                tc,
            )
            .expect("cliente");
        let hc = spawn_responder(core.clone(), client.link_id, rc, "client", ResultCode::Ok);

        // Prefer(Server) sem lado servidor: vai para o cliente, que declarou world.query.
        let r = core
            .execute("", Op::GetWorld(GetWorldRequest::default()))
            .await
            .expect("world pelo cliente");
        assert_eq!(r.message, "client");

        // world.time: o adaptador declara, mas nenhum link conectado → UNAVAILABLE.
        let err = core
            .execute("", Op::SetTime(SetTimeRequest::default()))
            .await
            .expect_err("ninguém conectado declara world.time");
        assert!(matches!(err, CoreError::Unavailable(_)), "{err:?}");

        // player.movement: nem a sessão nem o adaptador declaram → UNIMPLEMENTED.
        let err = core
            .execute("", Op::SetMovement(SetMovementRequest::default()))
            .await
            .expect_err("sem player.movement");
        assert_eq!(err.kind(), crate::ErrorKind::Unimplemented);

        // O cliente ganha world.time pelo CapabilitiesUpdate: passa a ser atendido por ele.
        core.on_capabilities_update(
            client.link_id,
            CapabilitiesUpdate {
                capabilities: capability::capabilities(&[
                    "player.chat",
                    "world.query",
                    "world.time",
                ]),
                reason: "permissão concedida".into(),
                extra: HashMap::new(),
            },
        );
        let r = core
            .execute("", Op::SetTime(SetTimeRequest::default()))
            .await
            .expect("time pelo cliente");
        assert_eq!(r.message, "client");

        // O lado servidor conecta: vira o preferido, mesmo o cliente declarando as capacidades.
        let (ts, rs) = ChannelTransport::new("server");
        let server = core
            .open_link(
                &hello("prefer", "i", Side::Server, &["world.query", "world.time"]),
                ts,
            )
            .expect("servidor");
        let hs = spawn_responder(core.clone(), server.link_id, rs, "server", ResultCode::Ok);
        let r = core
            .execute("", Op::GetWorld(GetWorldRequest::default()))
            .await
            .expect("world pelo servidor");
        assert_eq!(r.message, "server");
        let r = core
            .execute("", Op::Chat(ChatRequest::default()))
            .await
            .expect("chat continua no cliente");
        assert_eq!(r.message, "client");

        // O cliente sai do servidor remoto (volta só a player.chat) e o servidor cai:
        // world.query some da sessão, o adaptador a declara → UNAVAILABLE.
        core.on_capabilities_update(
            client.link_id,
            CapabilitiesUpdate {
                capabilities: capability::capabilities(&["player.chat"]),
                reason: "saiu do servidor".into(),
                extra: HashMap::new(),
            },
        );
        core.close_link(server.link_id, "servidor parou");
        let err = core
            .execute("", Op::GetWorld(GetWorldRequest::default()))
            .await
            .expect_err("ninguém declara world.query");
        assert!(matches!(err, CoreError::Unavailable(_)), "{err:?}");

        core.shutdown("fim");
        let _ = hc.await;
        hs.abort();
    }
}
