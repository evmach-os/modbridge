//! Loop do adaptador: sockets OSC, OSCQuery, detecção do processo, sessão (link em processo),
//! comandos, timers (soltar botões/eixos) e snapshots/eventos a cada tick.

use std::collections::BTreeMap;
use std::net::{Ipv4Addr, SocketAddr};
use std::sync::{Arc, Mutex};
use std::time::Duration;

use mb_core::{Core, InProcessLink};
use mb_proto::data;
use mb_proto::v1::bridge_message::Msg as BridgeMsg;
use mb_proto::v1::command_result::Payload;
use mb_proto::v1::{BridgeMessage, Command, CommandResult, ResultCode, Side, TickSnapshot, Value};
use rosc::{OscMessage, OscType};
use tokio::net::UdpSocket;
use tokio::sync::mpsc;
use tokio::task::JoinHandle;
use tokio::time::{Instant, MissedTickBehavior};
use tokio_util::sync::CancellationToken;
use tracing::{debug, info, trace, warn};

use crate::commands::{self, Ctx, Plan, fail};
use crate::osc::{self, AVATAR_CHANGE, AVATAR_PARAMETERS_PREFIX, OscSender};
use crate::oscquery::{self, Mdns, OscQueryHttp};
use crate::process;
use crate::state::{AvatarState, TreeParam};
use crate::{VrchatConfig, VrchatError};

/// Intervalo mínimo entre dois `CapabilitiesUpdate` (lista `writable` do avatar).
const CAPS_UPDATE_MIN_INTERVAL: Duration = Duration::from_millis(1000);
/// Tempo máximo da leitura da árvore OSCQuery do VRChat.
const TREE_FETCH_TIMEOUT: Duration = Duration::from_secs(3);

/// Resultado da leitura da árvore do VRChat: `(avatar esperado, resultado)`.
type TreeFetch = (
    Option<String>,
    Result<(SocketAddr, Option<String>, Vec<TreeParam>), String>,
);

#[derive(Debug, Default)]
struct Shared {
    session_id: Mutex<Option<String>>,
}

impl Shared {
    fn set_session(&self, id: Option<String>) {
        if let Ok(mut guard) = self.session_id.lock() {
            *guard = id;
        }
    }

    fn session(&self) -> Option<String> {
        self.session_id.lock().ok().and_then(|g| g.clone())
    }
}

/// Adaptador do VRChat em execução (sockets, OSCQuery e o loop).
pub struct VrchatGame {
    cancel: CancellationToken,
    task: Option<JoinHandle<()>>,
    shared: Arc<Shared>,
    osc_send: SocketAddr,
    osc_listen: Option<SocketAddr>,
    oscquery_http: Option<SocketAddr>,
}

impl std::fmt::Debug for VrchatGame {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("VrchatGame")
            .field("osc_send", &self.osc_send)
            .field("osc_listen", &self.osc_listen)
            .field("oscquery_http", &self.oscquery_http)
            .field("session", &self.shared.session())
            .finish()
    }
}

impl VrchatGame {
    /// Destino do OSC (o VRChat).
    pub fn osc_send_addr(&self) -> SocketAddr {
        self.osc_send
    }

    /// Endereço real onde o OSC do VRChat é recebido (`None` = não foi possível abrir).
    pub fn osc_listen_addr(&self) -> Option<SocketAddr> {
        self.osc_listen
    }

    /// Endereço real do servidor HTTP do OSCQuery (`None` = OSCQuery desligado/indisponível).
    pub fn oscquery_addr(&self) -> Option<SocketAddr> {
        self.oscquery_http
    }

    /// Sessão aberta no momento (ex.: `vrchat-1`), se houver.
    pub fn session_id(&self) -> Option<String> {
        self.shared.session()
    }

    /// Para o adaptador: solta entradas pendentes, fecha a sessão e retira o anúncio OSCQuery.
    pub async fn stop(mut self) {
        self.cancel.cancel();
        if let Some(task) = self.task.take() {
            let _ = task.await;
        }
    }
}

impl Drop for VrchatGame {
    fn drop(&mut self) {
        self.cancel.cancel();
    }
}

/// OSCQuery ativo: servidor HTTP + daemon mDNS.
struct OscQueryStack {
    http: OscQueryHttp,
    mdns: Mdns,
}

/// Inicia o adaptador: abre os sockets (e o OSCQuery, se pedido) e o loop. A sessão só abre
/// quando o VRChat aparece (processo ou tráfego OSC).
///
/// Erro só se nem o socket de envio puder ser aberto; os outros problemas (porta de
/// recebimento ocupada, mDNS indisponível) viram avisos no log.
pub async fn start(core: Arc<Core>, config: VrchatConfig) -> Result<VrchatGame, VrchatError> {
    let sender = OscSender::bind(config.osc_send).await?;
    let cancel = CancellationToken::new();
    let (discovery_tx, discovery_rx) = mpsc::unbounded_channel::<Vec<SocketAddr>>();
    let (tree_tx, tree_rx) = mpsc::unbounded_channel::<TreeFetch>();
    let service_name = config.effective_service_name();

    let mut receiver: Option<UdpSocket> = None;
    let mut oscquery: Option<OscQueryStack> = None;
    // Com a detecção de processo ligada (padrão), o OSCQuery (mDNS + HTTP) só sobe quando o VRChat
    // aparece: quem não usa VRChat não abre porta de rede nem recebe aviso do firewall. Sem detecção
    // (testes com o simulador), sobe já.
    let lazy_oscquery = config.oscquery && config.detect_process;
    if config.oscquery && !lazy_oscquery {
        match start_oscquery(&service_name, discovery_tx.clone(), cancel.clone()).await {
            Ok((socket, stack)) => {
                receiver = Some(socket);
                oscquery = Some(stack);
            }
            Err(e) => warn!(
                error = %e,
                listen = %config.osc_listen,
                "VRChat: OSCQuery indisponível; recebendo OSC na porta fixa"
            ),
        }
    }
    if receiver.is_none() {
        match UdpSocket::bind(config.osc_listen).await {
            Ok(socket) => receiver = Some(socket),
            Err(e) => warn!(
                error = %e,
                listen = %config.osc_listen,
                "VRChat: não foi possível abrir a porta de recebimento OSC (outro app OSC?); \
                 a sessão só abre pela detecção do processo e nada do avatar será recebido"
            ),
        }
    }
    let osc_listen = receiver.as_ref().and_then(|s| s.local_addr().ok());
    let oscquery_http = oscquery.as_ref().map(|q| q.http.local_addr());
    info!(
        send = %config.osc_send,
        listen = ?osc_listen,
        oscquery = ?oscquery_http,
        "VRChat: adaptador OSC iniciado (sem mod; ative o OSC no Menu de Ação do VRChat)"
    );
    if let (Some(http), Some(listen)) = (oscquery_http, osc_listen) {
        info!(
            name = %service_name,
            osc_port = listen.port(),
            http_port = http.port(),
            "VRChat: OSCQuery anunciado por mDNS (_osc._udp e _oscjson._tcp)"
        );
    }

    let shared = Arc::new(Shared::default());
    let osc_send = config.osc_send;
    let rt = Runtime {
        core,
        sender,
        receiver,
        fixed_receiver: None,
        oscquery,
        shared: shared.clone(),
        link: None,
        session_id: String::new(),
        avatar: AvatarState::new(),
        timers: Timers::default(),
        vrchat_pid: None,
        last_traffic: None,
        session_started: None,
        seq: 0,
        force_full: true,
        instances: 0,
        bridge_goodbye: false,
        oscquery_failed: false,
        vrchat_oscquery: Vec::new(),
        tree_tx,
        _discovery_tx: discovery_tx,
        reported_extra: None,
        declared_writable: Vec::new(),
        last_caps_update: None,
        osc_send,
        config,
    };
    let task = tokio::spawn(run(rt, discovery_rx, tree_rx, cancel.clone()));
    Ok(VrchatGame {
        cancel,
        task: Some(task),
        shared,
        osc_send,
        osc_listen,
        oscquery_http,
    })
}

/// Abre o OSCQuery: daemon mDNS, socket UDP próprio (só no loopback, porta escolhida pelo sistema), servidor HTTP e
/// os anúncios. Nota (visto no VRChat real): o VRChat manda os parâmetros para o endereço do anúncio mDNS — o da rede,
/// que este socket só no loopback não recebe — **e** para a saída padrão dele, `127.0.0.1:9001`. Por isso a porta
/// fixa continua aberta ao lado deste socket (`fixed_receiver`); o OSCQuery serve para o VRChat nos achar e para lermos
/// os tipos dos parâmetros do avatar.
async fn start_oscquery(
    name: &str,
    discovery_tx: mpsc::UnboundedSender<Vec<SocketAddr>>,
    cancel: CancellationToken,
) -> Result<(UdpSocket, OscQueryStack), String> {
    let mut mdns = Mdns::new()?;
    // Só localhost: o VRChat roda na mesma máquina e anunciamos OSC_IP = 127.0.0.1 no HOST_INFO; assim a
    // entrada OSC (parâmetros do avatar) não fica exposta à rede.
    let socket = match UdpSocket::bind(SocketAddr::from((Ipv4Addr::LOCALHOST, 0))).await {
        Ok(s) => s,
        Err(e) => {
            mdns.shutdown();
            return Err(format!("porta UDP do OSCQuery: {e}"));
        }
    };
    let osc_addr = match socket.local_addr() {
        Ok(a) => a,
        Err(e) => {
            mdns.shutdown();
            return Err(format!("porta UDP do OSCQuery: {e}"));
        }
    };
    let http =
        match OscQueryHttp::start(SocketAddr::from((Ipv4Addr::UNSPECIFIED, 0)), name, osc_addr)
            .await
        {
            Ok(h) => h,
            Err(e) => {
                mdns.shutdown();
                return Err(format!("servidor HTTP do OSCQuery: {e}"));
            }
        };
    if let Err(e) = mdns.advertise(name, osc_addr.port(), http.local_addr().port()) {
        mdns.shutdown();
        http.stop().await;
        return Err(e);
    }
    if let Err(e) = mdns.browse_vrchat(discovery_tx, cancel) {
        // O anúncio funciona; só não vamos achar o OSCQuery do VRChat (tipos dos parâmetros).
        warn!(error = %e, "VRChat: procura do OSCQuery do jogo indisponível");
    }
    Ok((socket, OscQueryStack { http, mdns }))
}

/// Timers de "soltar": um valor por endereço OSC, mandado no prazo.
#[derive(Debug, Default)]
struct Timers {
    pending: BTreeMap<String, (Instant, OscType)>,
}

impl Timers {
    fn schedule(&mut self, addr: String, value: OscType, at: Instant) {
        self.pending.insert(addr, (at, value));
    }

    fn cancel(&mut self, addr: &str) -> Option<OscType> {
        self.pending.remove(addr).map(|(_, v)| v)
    }

    fn next_deadline(&self) -> Option<Instant> {
        self.pending.values().map(|(at, _)| *at).min()
    }

    fn take_due(&mut self, now: Instant) -> Vec<(String, OscType)> {
        let due: Vec<String> = self
            .pending
            .iter()
            .filter(|(_, (at, _))| *at <= now)
            .map(|(k, _)| k.clone())
            .collect();
        due.into_iter()
            .filter_map(|k| self.pending.remove(&k).map(|(_, v)| (k, v)))
            .collect()
    }

    fn take_all(&mut self) -> Vec<(String, OscType)> {
        std::mem::take(&mut self.pending)
            .into_iter()
            .map(|(k, (_, v))| (k, v))
            .collect()
    }
}

struct Runtime {
    core: Arc<Core>,
    config: VrchatConfig,
    sender: OscSender,
    receiver: Option<UdpSocket>,
    /// Porta fixa (`127.0.0.1:9001`) mantida quando o OSCQuery sobe depois (modo preguiçoso). O VRChat sempre manda
    /// para a saída padrão dele (9001) além do serviço achado por mDNS — e o endereço que o mDNS anuncia é o da rede
    /// (o socket do OSCQuery só escuta no loopback), então é por aqui que os parâmetros do avatar chegam.
    fixed_receiver: Option<UdpSocket>,
    oscquery: Option<OscQueryStack>,
    shared: Arc<Shared>,
    link: Option<InProcessLink>,
    session_id: String,
    avatar: AvatarState,
    timers: Timers,
    vrchat_pid: Option<u32>,
    last_traffic: Option<Instant>,
    session_started: Option<Instant>,
    seq: u64,
    force_full: bool,
    instances: u64,
    bridge_goodbye: bool,
    vrchat_oscquery: Vec<SocketAddr>,
    /// O OSCQuery já falhou ao subir (não tenta de novo a cada detecção do processo).
    oscquery_failed: bool,
    tree_tx: mpsc::UnboundedSender<TreeFetch>,
    _discovery_tx: mpsc::UnboundedSender<Vec<SocketAddr>>,
    reported_extra: Option<(bool, String, bool)>,
    declared_writable: Vec<String>,
    last_caps_update: Option<Instant>,
    osc_send: SocketAddr,
}

async fn recv_osc(
    socket: Option<&UdpSocket>,
    buf: &mut [u8],
) -> std::io::Result<(usize, SocketAddr)> {
    match socket {
        Some(s) => s.recv_from(buf).await,
        None => std::future::pending().await,
    }
}

async fn recv_link(link: &mut Option<InProcessLink>) -> Option<BridgeMessage> {
    match link {
        Some(l) => l.recv().await,
        None => std::future::pending().await,
    }
}

async fn sleep_until_opt(at: Option<Instant>) {
    match at {
        Some(at) => tokio::time::sleep_until(at).await,
        None => std::future::pending::<()>().await,
    }
}

async fn run(
    mut rt: Runtime,
    mut discovery_rx: mpsc::UnboundedReceiver<Vec<SocketAddr>>,
    mut tree_rx: mpsc::UnboundedReceiver<TreeFetch>,
    cancel: CancellationToken,
) {
    let mut tick = tokio::time::interval(rt.config.tick.max(Duration::from_millis(5)));
    tick.set_missed_tick_behavior(MissedTickBehavior::Skip);
    let mut poll = tokio::time::interval(rt.config.process_poll.max(Duration::from_millis(100)));
    poll.set_missed_tick_behavior(MissedTickBehavior::Skip);
    let detect = rt.config.detect_process;
    let mut buf = vec![0u8; 65_536];
    let mut buf2 = vec![0u8; 65_536];
    loop {
        let next_timer = rt.timers.next_deadline();
        tokio::select! {
            _ = cancel.cancelled() => break,
            _ = tick.tick() => rt.on_tick().await,
            _ = poll.tick(), if detect => {
                let pid = process::find_vrchat().await;
                if pid.is_some() {
                    rt.ensure_oscquery(&cancel).await;
                }
                rt.on_process(pid);
            }
            received = recv_osc(rt.receiver.as_ref(), &mut buf) => {
                match received {
                    Ok((n, from)) => rt.on_datagram(&buf[..n], from),
                    Err(e) => {
                        debug!(error = %e, "VRChat: erro ao receber OSC");
                        tokio::time::sleep(Duration::from_millis(10)).await;
                    }
                }
            }
            received = recv_osc(rt.fixed_receiver.as_ref(), &mut buf2) => {
                match received {
                    Ok((n, from)) => rt.on_datagram(&buf2[..n], from),
                    Err(e) => {
                        debug!(error = %e, "VRChat: erro ao receber OSC (porta fixa)");
                        tokio::time::sleep(Duration::from_millis(10)).await;
                    }
                }
            }
            msg = recv_link(&mut rt.link) => rt.on_bridge_message(msg).await,
            Some(addrs) = discovery_rx.recv() => rt.on_vrchat_found(addrs),
            Some(fetched) = tree_rx.recv() => rt.on_tree(fetched),
            _ = sleep_until_opt(next_timer) => rt.fire_timers().await,
        }
    }
    rt.shutdown("adaptador do VRChat parado").await;
}

impl Runtime {
    fn osc_active(&self, now: Instant) -> bool {
        self.last_traffic
            .is_some_and(|t| now.saturating_duration_since(t) < self.config.traffic_timeout)
    }

    // ------------------------------------------------------------------
    // Sessão
    // ------------------------------------------------------------------

    fn open_session(&mut self, reason: &str) {
        if self.link.is_some() || self.bridge_goodbye {
            return;
        }
        self.instances += 1;
        let instance = format!("vrchat-osc-{}", self.instances);
        let hello = crate::hello(
            &instance,
            self.vrchat_pid.unwrap_or(0),
            &self.config,
            self.oscquery.is_some(),
        );
        match InProcessLink::connect(&self.core, &hello) {
            Ok((link, ack)) => {
                info!(session = %ack.session_id, reason, "VRChat: sessão aberta");
                self.session_id = ack.session_id.clone();
                self.shared.set_session(Some(ack.session_id));
                self.link = Some(link);
                self.seq = 0;
                self.force_full = true;
                self.session_started = Some(Instant::now());
                self.reported_extra = None;
                self.declared_writable = Vec::new();
                self.last_caps_update = None;
                self.avatar.clear_pending();
                self.avatar.mark_dirty();
            }
            Err(e) => warn!(error = %e, "VRChat: não foi possível abrir a sessão"),
        }
    }

    fn clear_session(&mut self) {
        self.link = None;
        self.session_id.clear();
        self.shared.set_session(None);
        self.session_started = None;
        self.avatar.clear_pending();
    }

    async fn close_session(&mut self, reason: &str) {
        self.release_inputs().await;
        if let Some(mut link) = self.link.take() {
            link.close(reason);
            info!(session = %self.session_id, reason, "VRChat: sessão encerrada");
        }
        self.clear_session();
    }

    fn link_lost(&mut self, reason: &str) {
        if self.link.take().is_some() {
            info!(session = %self.session_id, reason, "VRChat: link da sessão caiu");
        }
        self.clear_session();
    }

    // ------------------------------------------------------------------
    // Entradas
    // ------------------------------------------------------------------

    /// Sobe o OSCQuery na primeira vez que o VRChat é visto (modo preguiçoso; ver `start`). O socket do
    /// OSCQuery passa a ser o de recebimento (o VRChat manda os parâmetros para a porta anunciada).
    async fn ensure_oscquery(&mut self, cancel: &CancellationToken) {
        if !self.config.oscquery || self.oscquery.is_some() || self.oscquery_failed {
            return;
        }
        let name = self.config.effective_service_name();
        match start_oscquery(&name, self._discovery_tx.clone(), cancel.clone()).await {
            Ok((socket, stack)) => {
                let listen = socket.local_addr().ok();
                let http = stack.http.local_addr();
                info!(
                    name = %name,
                    osc = ?listen,
                    http = %http,
                    "VRChat detectado: OSCQuery anunciado por mDNS (_osc._udp e _oscjson._tcp)"
                );
                // Não fecha a porta fixa: o VRChat continua mandando para ela (visto no VRChat real — os dados não
                // chegavam depois que o OSCQuery subia, porque esta troca fechava a 9001).
                if let Some(fixed) = self.receiver.take() {
                    self.fixed_receiver = Some(fixed);
                }
                self.receiver = Some(socket);
                self.oscquery = Some(stack);
            }
            Err(e) => {
                self.oscquery_failed = true;
                warn!(error = %e, "VRChat: OSCQuery indisponível; recebendo OSC na porta fixa");
            }
        }
    }

    fn on_process(&mut self, pid: Option<u32>) {
        match (self.vrchat_pid, pid) {
            (None, Some(p)) => info!(pid = p, "VRChat detectado (VRChat.exe)"),
            (Some(old), None) => info!(pid = old, "VRChat.exe não está mais rodando"),
            (Some(old), Some(new)) if old != new => {
                info!(old, new, "VRChat.exe reiniciado (novo processo)");
            }
            _ => {}
        }
        self.vrchat_pid = pid;
        if pid.is_some() {
            self.open_session("processo VRChat.exe detectado");
        }
    }

    fn on_datagram(&mut self, bytes: &[u8], from: SocketAddr) {
        let messages = match osc::decode(bytes) {
            Ok(m) => m,
            Err(e) => {
                debug!(%from, error = %e, "VRChat: pacote OSC inválido ignorado");
                return;
            }
        };
        let now = Instant::now();
        if !self.osc_active(now) {
            info!(%from, "VRChat: tráfego OSC recebido");
        }
        self.last_traffic = Some(now);
        self.open_session("tráfego OSC do VRChat");
        for m in messages {
            self.on_osc_message(m);
        }
    }

    fn on_osc_message(&mut self, m: OscMessage) {
        if m.addr == AVATAR_CHANGE {
            let id = match m.args.first() {
                Some(OscType::String(s)) => s.clone(),
                _ => String::new(),
            };
            info!(avatar = %id, "VRChat: avatar trocado");
            self.avatar.change_avatar(&id);
            self.force_full = true;
            self.schedule_tree_fetch(self.config.tree_refresh_delay, Some(id));
        } else if let Some(name) = m.addr.strip_prefix(AVATAR_PARAMETERS_PREFIX) {
            if name.is_empty() {
                return;
            }
            match m.args.first().and_then(osc::osc_to_value) {
                Some((value, kind)) => {
                    self.avatar.apply_incoming(name, value, kind);
                }
                None => debug!(addr = %m.addr, "VRChat: parâmetro sem valor reconhecido"),
            }
        } else {
            trace!(addr = %m.addr, "VRChat: endereço OSC ignorado");
        }
    }

    async fn on_bridge_message(&mut self, msg: Option<BridgeMessage>) {
        let Some(msg) = msg else {
            self.link_lost("canal do link fechado");
            return;
        };
        match msg.msg {
            Some(BridgeMsg::Command(command)) => {
                let result = self.execute(command).await;
                let sent = match self.link.as_mut() {
                    Some(link) => link.send_result(result),
                    None => false,
                };
                if !sent {
                    self.link_lost("link fechado ao responder um comando");
                }
            }
            Some(BridgeMsg::Ping(ping)) => {
                if let Some(link) = self.link.as_mut() {
                    link.send_pong(ping.nonce, ping.sent_us);
                }
            }
            Some(BridgeMsg::Resync(_)) => self.force_full = true,
            Some(BridgeMsg::Goodbye(bye)) => {
                debug!(reason = %bye.reason, "VRChat: Goodbye do bridge");
                self.bridge_goodbye = true;
                let reason = format!("Goodbye do bridge: {}", bye.reason);
                self.close_session(&reason).await;
            }
            Some(BridgeMsg::HelloAck(_))
            | Some(BridgeMsg::Pong(_))
            | Some(BridgeMsg::CoopPoses(_))
            | None => {}
        }
    }

    fn on_vrchat_found(&mut self, addrs: Vec<SocketAddr>) {
        if addrs.is_empty() || addrs == self.vrchat_oscquery {
            return;
        }
        self.vrchat_oscquery = addrs;
        self.schedule_tree_fetch(Duration::ZERO, None);
    }

    fn schedule_tree_fetch(&self, delay: Duration, expected_avatar: Option<String>) {
        if self.vrchat_oscquery.is_empty() {
            return;
        }
        let addrs = self.vrchat_oscquery.clone();
        let tx = self.tree_tx.clone();
        tokio::spawn(async move {
            if !delay.is_zero() {
                tokio::time::sleep(delay).await;
            }
            let fetched = oscquery::fetch_vrchat_avatar(&addrs, TREE_FETCH_TIMEOUT).await;
            let _ = tx.send((expected_avatar, fetched));
        });
    }

    fn on_tree(&mut self, (expected, fetched): TreeFetch) {
        match fetched {
            Ok((addr, avatar_id, params)) => {
                if let (Some(expected), Some(got)) = (&expected, &avatar_id) {
                    if expected != got {
                        debug!(%expected, %got, "VRChat: árvore OSCQuery ainda é do avatar anterior; ignorada");
                        return;
                    }
                }
                if let Some(id) = avatar_id {
                    if id != self.avatar.avatar_id() {
                        info!(avatar = %id, "VRChat: avatar atual (lido do OSCQuery)");
                        self.avatar.change_avatar(&id);
                        self.force_full = true;
                    }
                }
                let changed = self.avatar.learn_tree(&params);
                info!(
                    %addr,
                    parametros = params.len(),
                    changed,
                    "VRChat: parâmetros do avatar lidos do OSCQuery do jogo"
                );
            }
            Err(e) => debug!(error = %e, "VRChat: não foi possível ler o OSCQuery do jogo"),
        }
    }

    // ------------------------------------------------------------------
    // Tick: eventos, snapshot, extra, capacidades, fechamento
    // ------------------------------------------------------------------

    async fn on_tick(&mut self) {
        if self.link.is_none() {
            return;
        }
        let now = Instant::now();
        let active = self.osc_active(now);
        if self.vrchat_pid.is_none() && !active {
            let reason = format!(
                "VRChat fechado e sem tráfego OSC há {} s",
                self.config.traffic_timeout.as_secs_f32()
            );
            self.close_session(&reason).await;
            return;
        }
        self.update_session_extra(active);
        self.update_capabilities(now);
        self.send_snapshot(active);
    }

    fn update_session_extra(&mut self, active: bool) {
        let current = (
            active,
            self.avatar.avatar_id().to_string(),
            self.oscquery.is_some(),
        );
        if self.reported_extra.as_ref() == Some(&current) {
            return;
        }
        let previous_active = self.reported_extra.as_ref().map(|r| r.0);
        if previous_active == Some(true) && !active {
            info!(
                session = %self.session_id,
                "VRChat: sem tráfego OSC (o OSC do jogo está ligado?)"
            );
        }
        if previous_active != Some(active) {
            self.avatar.mark_dirty();
        }
        if let Some(link) = self.link.as_ref() {
            link.update_session_extra(data([
                ("osc_active", Value::bool(current.0)),
                ("avatar_id", Value::string(current.1.clone())),
                ("oscquery", Value::bool(current.2)),
            ]));
        }
        self.reported_extra = Some(current);
    }

    fn update_capabilities(&mut self, now: Instant) {
        let writable = self.avatar.writable_names();
        if writable == self.declared_writable {
            return;
        }
        if let Some(last) = self.last_caps_update {
            if now.saturating_duration_since(last) < CAPS_UPDATE_MIN_INTERVAL {
                return;
            }
        }
        let caps = crate::capabilities(&self.config, Some(writable.as_slice()));
        let count = writable.len();
        let sent = match self.link.as_mut() {
            Some(link) => {
                link.send_capabilities(caps, "parâmetros do avatar do VRChat atualizados")
            }
            None => false,
        };
        if sent {
            debug!(
                writable = count,
                "VRChat: capacidade entity.parameters atualizada"
            );
            self.declared_writable = writable;
            self.last_caps_update = Some(now);
        }
    }

    fn send_snapshot(&mut self, active: bool) {
        if self.link.is_none() {
            return;
        }
        let mut events = Vec::new();
        if let Some(ev) = self.avatar.take_event(&self.session_id) {
            events.push(ev);
        }
        let dirty = self.avatar.take_dirty();
        let full = std::mem::take(&mut self.force_full);
        if !full && !dirty && events.is_empty() {
            return;
        }
        let entities = if full || dirty {
            vec![self.avatar.player_state(&self.session_id, active)]
        } else {
            Vec::new()
        };
        self.seq += 1;
        let game_time_ms = self
            .session_started
            .map(|t| i64::try_from(t.elapsed().as_millis()).unwrap_or(i64::MAX))
            .unwrap_or(0);
        let snapshot = TickSnapshot {
            seq: self.seq,
            game_time_ms,
            full,
            entities,
            removed: Vec::new(),
            world: None,
            events,
            side: Side::Both as i32,
            ..Default::default()
        };
        let sent = match self.link.as_mut() {
            Some(link) => link.send_snapshot(snapshot),
            None => false,
        };
        if !sent {
            self.link_lost("link fechado ao mandar o snapshot");
        }
    }

    // ------------------------------------------------------------------
    // Comandos e timers
    // ------------------------------------------------------------------

    async fn execute(&mut self, command: Command) -> CommandResult {
        let request_id = command.request_id;
        let mut result = match command.op {
            None => fail(ResultCode::InvalidArgument, "comando sem operação"),
            Some(op) => {
                let now = Instant::now();
                let plan = {
                    let ctx = Ctx {
                        avatar: &self.avatar,
                        config: &self.config,
                        session_id: &self.session_id,
                        osc_active: self.osc_active(now),
                    };
                    commands::plan(op, &ctx)
                };
                self.apply_plan(plan, now).await
            }
        };
        result.request_id = request_id;
        result
    }

    async fn apply_plan(&mut self, plan: Plan, now: Instant) -> CommandResult {
        let Plan {
            mut result,
            sends,
            timers,
            params,
            reply_with_player,
        } = plan;
        if result.code != ResultCode::Ok as i32 {
            return result;
        }
        let mut error: Option<std::io::Error> = None;
        for (addr, args) in sends {
            // Um botão/eixo com "soltar" pendente é solto antes do novo valor (o VRChat só
            // reage a botões que voltaram a 0).
            if let Some(reset) = self.timers.cancel(&addr) {
                if args.first() != Some(&reset) {
                    if let Err(e) = self.sender.send(&addr, vec![reset]).await {
                        if error.is_none() {
                            error = Some(e);
                        }
                    }
                }
            }
            if let Err(e) = self.sender.send(&addr, args).await {
                if error.is_none() {
                    error = Some(e);
                }
            }
        }
        if let Some(e) = error {
            warn!(dest = %self.osc_send, error = %e, "VRChat: falha ao enviar OSC");
            return fail(
                ResultCode::Error,
                format!("falha ao enviar OSC para {}: {e}", self.osc_send),
            );
        }
        for (addr, value, delay) in timers {
            self.timers.schedule(addr, value, now + delay);
        }
        for (name, value, kind) in params {
            self.avatar.apply_local(&name, value, kind);
        }
        if reply_with_player {
            let state = self
                .avatar
                .player_state(&self.session_id, self.osc_active(now));
            if let Some(Payload::Reply(reply)) = result.payload.as_mut() {
                reply.entity = Some(state);
            }
        }
        result
    }

    async fn send_reset(&mut self, addr: String, value: OscType) {
        if let Err(e) = self.sender.send(&addr, vec![value.clone()]).await {
            debug!(%addr, error = %e, "VRChat: falha ao soltar entrada OSC");
        }
        if let Some(name) = addr.strip_prefix(AVATAR_PARAMETERS_PREFIX) {
            if let Some((v, kind)) = osc::osc_to_value(&value) {
                self.avatar.apply_local(name, v, kind);
            }
        }
    }

    async fn fire_timers(&mut self) {
        let due = self.timers.take_due(Instant::now());
        for (addr, value) in due {
            self.send_reset(addr, value).await;
        }
    }

    async fn release_inputs(&mut self) {
        let pending = self.timers.take_all();
        for (addr, value) in pending {
            self.send_reset(addr, value).await;
        }
    }

    async fn shutdown(mut self, reason: &str) {
        self.close_session(reason).await;
        if let Some(stack) = self.oscquery.take() {
            stack.mdns.shutdown();
            stack.http.stop().await;
            info!("VRChat: anúncio OSCQuery retirado");
        }
        debug!(dest = %self.sender.target(), "VRChat: adaptador parado");
    }
}
