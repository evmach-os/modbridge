//! Cliente Game Link (shim → bridge) em std puro, no molde do `GameLinkConnection` do Minecraft:
//!
//! - uma thread de conexão/leitura (`mb-shim-link`) conecta, manda o `Hello`, espera o `HelloAck` e lê
//!   `BridgeMessage` em laço; `LinkPing` vira `LinkPong` na frente da fila de saída (nunca espera o jogo);
//! - uma thread de escrita por conexão (`mb-shim-writer`) esvazia a fila de saída, manda o próprio `LinkPing`
//!   quando fica ociosa e solta os eventos que esperaram 50 ms sem snapshot num `TickSnapshot` só com eventos;
//! - reconexão com backoff 0,5 / 1 / 2 / 4 / 5 s (máximo), para sempre;
//! - filas com teto: comandos (4096; acima disso o comando volta `UNAVAILABLE`), saída (8192; descarta a mais
//!   antiga — se for snapshot, pede um completo ao jogo) e eventos pendentes (1024; descarta o mais antigo).
//!
//! Nenhum método público bloqueia além de um `Mutex` curto (exceto [`Link::shutdown`], que espera no máximo
//! ~1,5 s pelo `Goodbye`).
//!
//! Por que std e não tokio: são duas threads e um socket; o tokio só aumentaria a staticlib e o risco de conflito
//! com o processo do jogo, sem ganho.

use std::collections::{HashMap, VecDeque};
use std::io::{self, BufReader, BufWriter, Read, Write};
use std::net::{Shutdown, SocketAddr, TcpStream, ToSocketAddrs};
use std::sync::atomic::{AtomicBool, AtomicI32, Ordering};
use std::sync::{Arc, Condvar, Mutex, MutexGuard};
use std::thread::JoinHandle;
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

use prost::Message;
use tracing::{debug, info, warn};

use crate::state_shm::StatePublisher;
use crate::v1::{
    BridgeMessage, CapabilitiesUpdate, Capability, Command, CommandReply, CommandResult,
    CoopPoseFrame, CoopRequest, Event, Goodbye, Hello, LinkPing, LinkPong, ProtocolVersion,
    ResultCode, ShimMessage, Side, TickSnapshot, Value, VrFrame, VrRulesTable, bridge_message,
    command, command_result, coop_request, shim_message,
};
use crate::vr::VrOut;
use crate::vr_rules;

/// Versão do protocolo falada pelo mb-shim (igual a `MB_PROTOCOL_MAJOR/MINOR` do header).
pub const PROTOCOL_MAJOR: u32 = 1;
pub const PROTOCOL_MINOR: u32 = 15;

/// Estados (`MB_STATE_*`).
pub const STATE_DISCONNECTED: i32 = 0;
pub const STATE_CONNECTING: i32 = 1;
pub const STATE_CONNECTED: i32 = 2;
pub const STATE_REJECTED: i32 = 3;

const BACKOFF_MS: [u64; 5] = [500, 1000, 2000, 4000, 5000];
const CONNECT_TIMEOUT: Duration = Duration::from_secs(2);
const HELLO_ACK_TIMEOUT: Duration = Duration::from_secs(5);
const WRITE_TIMEOUT: Duration = Duration::from_secs(5);
const DEFAULT_HEARTBEAT: Duration = Duration::from_millis(1000);
const DEFAULT_LINK_TIMEOUT: Duration = Duration::from_millis(5000);
const DEFAULT_COMMAND_TIMEOUT_MS: u64 = 2000;
/// Eventos sem snapshot saem sozinhos depois deste tempo.
pub const EVENT_FLUSH: Duration = Duration::from_millis(50);
/// Logo depois de conectar, eventos esperam até este tempo pelo snapshot completo do jogo (um delta antes do
/// completo faz o bridge pedir `ResyncRequest` à toa).
const FIRST_SNAPSHOT_GRACE: Duration = Duration::from_secs(1);
/// Tempo máximo de espera no `shutdown` antes de fechar o socket na marra (e depois, de soltar a thread).
const SHUTDOWN_GOODBYE_WAIT: Duration = Duration::from_millis(1000);
const SHUTDOWN_FORCE_WAIT: Duration = Duration::from_millis(500);

pub const MAX_INBOUND: usize = 4096;
pub const MAX_OUTBOUND: usize = 8192;
pub const MAX_EVENTS: usize = 1024;
const MAX_PENDING: usize = 8192;
const MAX_WRITE_BATCH: usize = 256;
const MOST_DETAILS: u32 = 100;
/// Quadros de pose guardados à espera do jogo (~1 s com 3 amigos): os velhos não servem mais.
const MAX_COOP: usize = 128;
/// Com mais que isso na fila de saída, o quadro de VR fica de fora: o próximo já vem.
const MAX_QUEUE_FOR_VR: usize = 256;
/// Limite de frame (igual ao `DEFAULT_MAX_FRAME` do mb-gamelink).
pub const MAX_FRAME: usize = 16 * 1024 * 1024;

/// Identidade do shim (vai no `Hello`).
#[derive(Debug, Clone)]
pub struct Identity {
    pub game: String,
    pub game_version: String,
    pub shim_version: String,
    pub instance_id: String,
    pub side: Side,
    pub process_id: u32,
}

/// Comando na fila de entrada.
struct Received {
    command: Command,
    at: Instant,
}

#[derive(Default)]
struct DropWarn {
    last: Option<Instant>,
    count: u64,
}

struct Inner {
    connected: bool,
    generation: u64,
    session_id: String,
    heartbeat: Duration,
    link_timeout: Duration,
    /// Socket atual (também durante o handshake), para o `shutdown` conseguir fechá-lo.
    stream: Option<TcpStream>,
    capabilities: Vec<Capability>,
    caps_version: u64,
    caps_reason: String,
    hello_extra: HashMap<String, Value>,
    inbound: VecDeque<Received>,
    /// Comandos recebidos nesta conexão e ainda sem resposta (descarta resultados velhos/duplicados).
    pending: HashMap<u64, Instant>,
    outbound: VecDeque<ShimMessage>,
    coop: VecDeque<CoopPoseFrame>,
    events: VecDeque<Event>,
    events_since: Option<Instant>,
    seq: u64,
    last_game_time_ms: i64,
    connected_at: Instant,
    last_write: Instant,
    finished: bool,
    drop_warn: DropWarn,
    /// Quadros de pose que chegaram e saíram, para o registro detalhado.
    poses: [u32; 2],
    poses_since: Option<Instant>,
    /// Protocolo 1.12: o estado juntado, para quem lê neste PC (CONTRACTS §8.3).
    local_state: StatePublisher,
}

impl Inner {
    /// A cada 10 segundos, no registro detalhado.
    fn count_poses(&mut self) {
        let since = *self.poses_since.get_or_insert_with(Instant::now);
        if since.elapsed() >= Duration::from_secs(10) {
            let [came, went] = std::mem::take(&mut self.poses);
            self.poses_since = Some(Instant::now());
            if came + went > 0 {
                let took = since.elapsed().as_secs();
                detail(|| format!("poses em {took} s: {came} chegaram, {went} saíram"));
            }
        }
    }
}

pub(crate) struct Shared {
    id: Identity,
    address: String,
    state: AtomicI32,
    stop: AtomicBool,
    resync: AtomicBool,
    inner: Mutex<Inner>,
    cv: Condvar,
    /// Protocolo 1.13. Trava própria, sempre pega antes de `inner`: o quadro de VR não espera a gravação do estado.
    vr: Mutex<VrOut>,
    /// Protocolo 1.14: a tabela de regras de gestos, para a thread do quadro.
    vr_rules: Arc<mb_vr_rules::Slot>,
}

impl Shared {
    fn lock(&self) -> MutexGuard<'_, Inner> {
        self.inner.lock().unwrap_or_else(|e| e.into_inner())
    }

    fn vr(&self) -> MutexGuard<'_, VrOut> {
        self.vr.lock().unwrap_or_else(|e| e.into_inner())
    }

    fn stopping(&self) -> bool {
        self.stop.load(Ordering::SeqCst)
    }

    fn set_state(&self, s: i32) {
        self.state.store(s, Ordering::SeqCst);
    }

    pub(crate) fn connected(&self) -> bool {
        self.state.load(Ordering::SeqCst) == STATE_CONNECTED
    }

    pub(crate) fn emit(&self, mut event: Event) {
        detail(|| format!("aviso {}: {}", event.r#type, mb_detail::plain(&event.data)));
        if event.timestamp_ms == 0 {
            event.timestamp_ms = unix_ms();
        }
        let mut g = self.lock();
        if g.events.len() >= MAX_EVENTS {
            g.events.pop_front();
            note_drop(
                &mut g.drop_warn,
                "fila de eventos cheia; evento mais antigo descartado",
            );
        }
        g.events.push_back(event);
        if g.events_since.is_none() {
            g.events_since = Some(Instant::now());
        }
        self.cv.notify_all();
    }

    /// Enfileira na saída com teto: cheia → descarta a mais antiga (se for snapshot, pede resync ao jogo).
    fn push_outbound(&self, g: &mut Inner, msg: ShimMessage, front: bool) {
        if g.outbound.len() >= MAX_OUTBOUND
            && let Some(old) = g.outbound.pop_front()
        {
            if matches!(old.msg, Some(shim_message::Msg::Snapshot(_))) {
                self.resync.store(true, Ordering::SeqCst);
            }
            note_drop(
                &mut g.drop_warn,
                "fila de saída cheia; mensagem mais antiga descartada",
            );
        }
        if front {
            g.outbound.push_front(msg);
        } else {
            g.outbound.push_back(msg);
        }
        self.cv.notify_all();
    }
}

/// Um pedido que só lê, e que o programa repete o tempo todo.
fn only_asks(op: &command::Op) -> bool {
    use command::Op;
    matches!(
        op,
        Op::GetPlayers(_)
            | Op::GetWorld(_)
            | Op::ListNpcs(_)
            | Op::GetNpc(_)
            | Op::ListCompanions(_)
            | Op::GetInventory(_)
            | Op::GetCompanionInventory(_)
            | Op::GetPerception(_)
            | Op::GetBlocks(_)
            | Op::GetObjects(_)
    )
}

/// Uma linha do registro detalhado. Até [`MOST_DETAILS`] por segundo: passou disso, diz quantas ficaram de fora.
fn detail(text: impl FnOnce() -> String) {
    static SAID: Mutex<Option<(Instant, u32)>> = Mutex::new(None);
    if !mb_detail::on() {
        return;
    }
    let mut said = SAID.lock().unwrap_or_else(|e| e.into_inner());
    let (since, count) = said.get_or_insert_with(|| (Instant::now(), 0));
    let left = count.saturating_sub(MOST_DETAILS);
    let over = since.elapsed() >= Duration::from_secs(1);
    if over {
        (*since, *count) = (Instant::now(), 0);
    }
    *count += 1;
    let fits = *count <= MOST_DETAILS;
    drop(said);
    if over && left > 0 {
        debug!("{left} linhas a mais no último segundo ficaram de fora");
    }
    if fits {
        debug!("{}", text());
    }
}

fn note_drop(w: &mut DropWarn, what: &str) {
    w.count += 1;
    let now = Instant::now();
    if w.last
        .is_none_or(|t| now.duration_since(t) >= Duration::from_secs(10))
    {
        warn!("{what} ({} descartes até agora)", w.count);
        w.last = Some(now);
    }
}

fn unix_ms() -> i64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_millis() as i64)
        .unwrap_or(0)
}

pub(crate) fn unix_us() -> i64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_micros() as i64)
        .unwrap_or(0)
}

fn msg(m: shim_message::Msg) -> ShimMessage {
    ShimMessage { msg: Some(m) }
}

/// `CommandResult` sem payload.
pub fn plain_result(request_id: u64, code: ResultCode, message: &str) -> CommandResult {
    CommandResult {
        request_id,
        code: code as i32,
        message: message.to_string(),
        payload: None,
    }
}

/// Valor string do `Value`.
pub fn string_value(s: &str) -> Value {
    Value {
        kind: Some(crate::v1::value::Kind::StringValue(s.to_string())),
    }
}

/// O cliente. Solto (`Drop`) = [`Link::shutdown`] com motivo "destruído".
pub struct Link {
    shared: Arc<Shared>,
    thread: Option<JoinHandle<()>>,
}

impl Link {
    /// Cria e (se `enabled`) começa a conectar em segundo plano. Não bloqueia.
    pub fn start(
        id: Identity,
        address: String,
        enabled: bool,
        capabilities: Vec<Capability>,
        hello_extra: HashMap<String, Value>,
    ) -> Link {
        let now = Instant::now();
        let local_state = StatePublisher::new(&id.instance_id);
        let vr = Mutex::new(VrOut::new(local_state.vr()));
        let shared = Arc::new(Shared {
            id,
            address,
            state: AtomicI32::new(STATE_DISCONNECTED),
            stop: AtomicBool::new(false),
            resync: AtomicBool::new(true),
            inner: Mutex::new(Inner {
                connected: false,
                generation: 0,
                session_id: String::new(),
                heartbeat: DEFAULT_HEARTBEAT,
                link_timeout: DEFAULT_LINK_TIMEOUT,
                stream: None,
                capabilities: announce(capabilities),
                caps_version: 0,
                caps_reason: String::new(),
                hello_extra,
                inbound: VecDeque::new(),
                pending: HashMap::new(),
                outbound: VecDeque::new(),
                coop: VecDeque::new(),
                events: VecDeque::new(),
                events_since: None,
                seq: 0,
                last_game_time_ms: 0,
                connected_at: now,
                last_write: now,
                finished: !enabled,
                drop_warn: DropWarn::default(),
                poses: [0; 2],
                poses_since: None,
                local_state,
            }),
            cv: Condvar::new(),
            vr,
            vr_rules: Arc::default(),
        });
        crate::menu::attach(&shared);
        let thread = if enabled {
            shared.set_state(STATE_CONNECTING);
            let s = shared.clone();
            match std::thread::Builder::new()
                .name("mb-shim-link".into())
                .spawn(move || supervisor(s))
            {
                Ok(h) => Some(h),
                Err(e) => {
                    warn!("não foi possível criar a thread de rede: {e}");
                    shared.set_state(STATE_DISCONNECTED);
                    shared.lock().finished = true;
                    None
                }
            }
        } else {
            info!("Game Link desligado ([link] enabled = false); o mb-shim não vai conectar");
            None
        };
        Link { shared, thread }
    }

    /// A versão do conector, como vai no `Hello`.
    pub(crate) fn version(&self) -> &str {
        &self.shared.id.shim_version
    }

    /// `MB_STATE_*`.
    pub fn state(&self) -> i32 {
        self.shared.state.load(Ordering::SeqCst)
    }

    /// Id de sessão do `HelloAck` ("" se não conectado).
    pub fn session_id(&self) -> String {
        let g = self.shared.lock();
        if g.connected {
            g.session_id.clone()
        } else {
            String::new()
        }
    }

    /// Troca as capacidades (próximo `Hello`; se conectado, manda `CapabilitiesUpdate`).
    pub fn set_capabilities(&self, capabilities: Vec<Capability>, reason: &str) {
        let mut g = self.shared.lock();
        g.capabilities = announce(capabilities);
        g.caps_reason = reason.to_string();
        g.caps_version += 1;
        if g.connected {
            let update = caps_update(&g);
            self.shared.push_outbound(&mut g, update, false);
        }
    }

    /// Troca o `Hello.extra` (vale a partir do próximo `Hello`).
    // TODO(fase-8, comum): mandar a troca na hora pelo CapabilitiesUpdate.extra quando o bridge passar a juntar esse
    // campo ao SessionInfo.extra (hoje o mb-core só usa as capacidades do CapabilitiesUpdate).
    pub fn set_hello_extra(&self, extra: HashMap<String, Value>) {
        self.shared.lock().hello_extra = extra;
    }

    /// Próximo comando. Comandos que passaram do `timeout_ms` na fila são respondidos aqui com
    /// `RESULT_CODE_TIMEOUT` (o bridge já desistiu deles) e pulados.
    pub fn poll_command(&self) -> Option<Command> {
        let mut g = self.shared.lock();
        while let Some(r) = g.inbound.pop_front() {
            let timeout_ms = u64::try_from(r.command.timeout_ms)
                .ok()
                .filter(|t| *t > 0)
                .unwrap_or(DEFAULT_COMMAND_TIMEOUT_MS);
            if r.at.elapsed() > Duration::from_millis(timeout_ms) {
                let id = r.command.request_id;
                g.pending.remove(&id);
                let result = plain_result(
                    id,
                    ResultCode::Timeout,
                    "comando expirou na fila antes do frame do jogo",
                );
                debug!(request_id = id, "comando expirou na fila");
                self.shared
                    .push_outbound(&mut g, msg(shim_message::Msg::Result(result)), false);
                continue;
            }
            drop(g);
            if let Some(op) = r.command.op.as_ref().filter(|op| !only_asks(op)) {
                let id = r.command.request_id;
                detail(|| format!("pedido {id}: {}", mb_detail::plain(op)));
            }
            return Some(r.command);
        }
        None
    }

    /// Protocolo 1.11: o próximo quadro de poses de outro computador.
    pub fn poll_coop_poses(&self) -> Option<CoopPoseFrame> {
        let mut g = self.shared.lock();
        let frame = g.coop.pop_front();
        g.poses[0] += u32::from(frame.is_some());
        g.count_poses();
        frame
    }

    /// Protocolo 1.11: manda as poses locais. Passa na frente do que espera (atrasada não serve); desconectado, descarta.
    pub fn send_coop_poses(&self, frame: CoopPoseFrame) {
        let mut g = self.shared.lock();
        if g.connected {
            g.poses[1] += 1;
            self.shared
                .push_outbound(&mut g, msg(shim_message::Msg::CoopPoses(frame)), true);
        }
    }

    /// Protocolo 1.13: cabeça, mãos e botões. Chame a cada quadro com o VR ligado, e uma vez quando ele desligar ou
    /// falhar (`status.active = false`). Desconectado, só guarda o último para mandar ao conectar.
    pub fn send_vr_frame(&self, mut frame: VrFrame) {
        if frame.captured_us == 0 {
            frame.captured_us = unix_us();
        }
        let mut vr = self.shared.vr();
        if self.state() != STATE_CONNECTED {
            vr.last = Some(frame);
            return;
        }
        vr.publisher.publish(&frame);
        for event in vr.gestures(&frame) {
            self.emit_event(event);
        }
        if vr.due(&frame) {
            let mut g = self.shared.lock();
            if g.connected && g.outbound.len() < MAX_QUEUE_FOR_VR {
                self.shared.push_outbound(
                    &mut g,
                    msg(shim_message::Msg::VrFrame(frame.clone())),
                    false,
                );
            }
        }
        vr.last = Some(frame);
    }

    /// Protocolo 1.13: liga o reconhecedor de gestos nos quadros de [`Self::send_vr_frame`]; cada gesto vira um evento
    /// `vr.gesture` deste jogador. `None` desliga (padrão): o jogo que quer dizer o alvo usa o `mb-gesture` direto.
    pub fn recognize_vr_gestures(&self, player_id: Option<&str>) {
        self.shared.vr().set_gestures(player_id);
    }

    /// Protocolo 1.14: as regras de gestos dos projetos. O link confere e guarda a tabela sozinho, contra o que a capacidade
    /// `vr.rules` declarou, e volta aos gestos padrão quando a conexão cai. O jogo só a lê, a cada quadro, com o
    /// `mb_vr_rules::Follow` e o `mb_vr_rules::Reader`; os eventos saem com [`crate::vr_rules::event`].
    pub fn vr_rules(&self) -> Arc<mb_vr_rules::Slot> {
        self.shared.vr_rules.clone()
    }

    /// Envia um resultado. Ignorado se desconectado ou se o `request_id` não é de um comando pendente desta
    /// conexão (resposta atrasada de antes de uma reconexão, ou duplicada).
    pub fn send_result(&self, result: CommandResult) {
        // O estado que alguém só perguntou não entra: seriam dezenas de linhas por segundo.
        let code = result.code();
        if code != ResultCode::Ok {
            detail(|| {
                format!(
                    "resposta {}: {code:?}, {}",
                    result.request_id, result.message
                )
            });
        } else if matches!(result.payload, Some(command_result::Payload::Reply(_))) {
            detail(|| format!("resposta {}: feito", result.request_id));
        }
        let mut g = self.shared.lock();
        if !g.connected {
            return;
        }
        if g.pending.remove(&result.request_id).is_none() {
            debug!(
                request_id = result.request_id,
                "resultado sem comando pendente nesta conexão; descartado"
            );
            return;
        }
        self.shared
            .push_outbound(&mut g, msg(shim_message::Msg::Result(result)), false);
    }

    /// Envia um snapshot. O mb-shim preenche `seq` (crescente por conexão), `side` (se vazio) e junta os eventos
    /// pendentes. Desconectado: descarta e marca resync (o próximo, depois de conectar, deve ser completo).
    pub fn send_snapshot(&self, mut snapshot: TickSnapshot) {
        let mut g = self.shared.lock();
        if snapshot.captured_us == 0 {
            snapshot.captured_us = unix_us();
        }
        if !g.connected {
            g.local_state.close();
            self.shared.resync.store(true, Ordering::SeqCst);
            return;
        }
        g.seq += 1;
        snapshot.seq = g.seq;
        if snapshot.side == Side::Unspecified as i32 {
            snapshot.side = self.shared.id.side as i32;
        }
        g.local_state.apply(&snapshot);
        snapshot.events.extend(g.events.drain(..));
        g.events_since = None;
        g.last_game_time_ms = snapshot.game_time_ms;
        self.shared
            .push_outbound(&mut g, msg(shim_message::Msg::Snapshot(snapshot)), false);
    }

    /// Protocolo 1.12: o jogo conferiu o estado em `captured_us` e nada mudou (não há snapshot a mandar). Quem lê a
    /// memória compartilhada passa a saber que o último estado ainda vale.
    pub fn state_unchanged(&self, captured_us: i64) {
        let g = self.shared.lock();
        if g.connected {
            g.local_state.confirm(if captured_us == 0 {
                unix_us()
            } else {
                captured_us
            });
        }
    }

    /// Enfileira um evento (sai no próximo snapshot ou, em 50 ms, num snapshot só com eventos).
    /// `timestamp_ms` vazio é preenchido com a hora atual.
    pub fn emit_event(&self, event: Event) {
        self.shared.emit(event);
    }

    /// Uma vez por segundo, `make` diz se há algo a mandar. Roda numa thread própria até a conexão ser desfeita; sem ninguém do outro
    /// lado, o que ele devolver é descartado.
    pub(crate) fn every_second(
        &self,
        mut make: impl FnMut() -> Option<Event> + Send + 'static,
    ) -> io::Result<()> {
        let shared = self.shared.clone();
        let work = move || {
            while !shared.stopping() {
                std::thread::sleep(Duration::from_secs(1));
                let event = make();
                if shared.state.load(Ordering::SeqCst) == STATE_CONNECTED
                    && let Some(event) = event
                {
                    shared.emit(event);
                }
            }
        };
        let thread = std::thread::Builder::new().name("mb-shim-quadros".into());
        thread.spawn(work).map(drop)
    }

    /// Lê e zera o pedido de snapshot completo.
    pub fn take_resync(&self) -> bool {
        self.shared.resync.swap(false, Ordering::SeqCst)
    }

    /// Manda `Goodbye` (se conectado) e para as threads. Espera no máximo ~1,5 s; depois disso solta a thread
    /// (ela termina sozinha quando o socket fechar). Idempotente.
    pub fn shutdown(&mut self, reason: &str) {
        let shared = self.shared.clone();
        if shared.stop.swap(true, Ordering::SeqCst) {
            return;
        }
        {
            let mut g = shared.lock();
            if g.connected {
                let bye = msg(shim_message::Msg::Goodbye(Goodbye {
                    reason: reason.to_string(),
                }));
                shared.push_outbound(&mut g, bye, false);
            } else if let Some(s) = g.stream.as_ref() {
                let _ = s.shutdown(Shutdown::Both);
            }
            shared.cv.notify_all();
        }
        let finished = wait_finished(&shared, SHUTDOWN_GOODBYE_WAIT) || {
            if let Some(s) = shared.lock().stream.as_ref() {
                let _ = s.shutdown(Shutdown::Both);
            }
            shared.cv.notify_all();
            wait_finished(&shared, SHUTDOWN_FORCE_WAIT)
        };
        if let Some(h) = self.thread.take() {
            if finished {
                let _ = h.join();
            } else {
                warn!("a thread de rede não terminou a tempo; seguindo sem esperar");
            }
        }
        shared.set_state(STATE_DISCONNECTED);
        info!("mb-shim parado ({reason})");
    }
}

impl Drop for Link {
    fn drop(&mut self) {
        self.shutdown("destruído");
    }
}

fn wait_finished(shared: &Shared, timeout: Duration) -> bool {
    let deadline = Instant::now() + timeout;
    let mut g = shared.lock();
    while !g.finished {
        let now = Instant::now();
        if now >= deadline {
            return false;
        }
        g = shared
            .cv
            .wait_timeout(g, deadline - now)
            .unwrap_or_else(|e| e.into_inner())
            .0;
    }
    true
}

fn caps_update(g: &Inner) -> ShimMessage {
    msg(shim_message::Msg::Capabilities(CapabilitiesUpdate {
        capabilities: g.capabilities.clone(),
        reason: g.caps_reason.clone(),
        extra: HashMap::new(),
    }))
}

// ------------------------------------------------------------------ thread de conexão / leitura

/// O que o jogo sabe fazer, mais o que este crate atende por ele.
fn announce(capabilities: Vec<Capability>) -> Vec<Capability> {
    crate::menu::announce(crate::invite::announce(capabilities))
}

enum Outcome {
    Failed(String),
    Rejected,
    SessionEnded,
}

fn supervisor(shared: Arc<Shared>) {
    let s = shared.clone();
    let r = std::panic::catch_unwind(std::panic::AssertUnwindSafe(move || run_loop(&s)));
    if r.is_err() {
        tracing::error!("pânico na thread de rede do mb-shim; o link para de tentar");
    }
    let mut g = shared.lock();
    g.connected = false;
    g.local_state.close();
    g.stream = None;
    g.finished = true;
    shared.set_state(STATE_DISCONNECTED);
    shared.cv.notify_all();
}

fn run_loop(shared: &Arc<Shared>) {
    info!(
        "mb-shim {} conectando ao bridge em {} ({} {}, instância {})",
        crate::VERSION,
        shared.address,
        shared.id.game,
        shared.id.game_version,
        shared.id.instance_id
    );
    let mut failures = 0usize;
    let mut down_logged = false;
    while !shared.stopping() {
        if shared.state.load(Ordering::SeqCst) != STATE_REJECTED {
            shared.set_state(STATE_CONNECTING);
        }
        let outcome = connect_once(shared);
        if shared.stopping() {
            break;
        }
        match outcome {
            Outcome::SessionEnded => {
                failures = 0;
                down_logged = false;
                shared.set_state(STATE_DISCONNECTED);
            }
            Outcome::Rejected => shared.set_state(STATE_REJECTED),
            Outcome::Failed(reason) => {
                if shared.state.load(Ordering::SeqCst) != STATE_REJECTED {
                    shared.set_state(STATE_DISCONNECTED);
                }
                if !down_logged {
                    down_logged = true;
                    info!(
                        "bridge indisponível em {} ({reason}); o mb-shim continua tentando em segundo plano",
                        shared.address
                    );
                } else {
                    debug!("tentativa de conexão falhou: {reason}");
                }
            }
        }
        let delay = Duration::from_millis(BACKOFF_MS[failures.min(BACKOFF_MS.len() - 1)]);
        failures += 1;
        let deadline = Instant::now() + delay;
        let mut g = shared.lock();
        while !shared.stopping() {
            let now = Instant::now();
            if now >= deadline {
                break;
            }
            g = shared
                .cv
                .wait_timeout(g, deadline - now)
                .unwrap_or_else(|e| e.into_inner())
                .0;
        }
    }
    debug!("thread de rede do mb-shim terminou");
}

fn resolve(address: &str) -> io::Result<Vec<SocketAddr>> {
    let addrs: Vec<SocketAddr> = address.to_socket_addrs()?.collect();
    if addrs.is_empty() {
        return Err(io::Error::new(io::ErrorKind::NotFound, "endereço sem IP"));
    }
    Ok(addrs)
}

fn connect(address: &str) -> io::Result<TcpStream> {
    let mut last = None;
    for addr in resolve(address)? {
        match TcpStream::connect_timeout(&addr, CONNECT_TIMEOUT) {
            Ok(s) => return Ok(s),
            Err(e) => last = Some(e),
        }
    }
    Err(last.unwrap_or_else(|| io::Error::other("sem endereço")))
}

fn describe(e: &io::Error) -> String {
    match e.kind() {
        io::ErrorKind::ConnectionRefused => "conexão recusada".into(),
        io::ErrorKind::TimedOut | io::ErrorKind::WouldBlock => "tempo esgotado".into(),
        io::ErrorKind::UnexpectedEof => "conexão fechada".into(),
        _ => e.to_string(),
    }
}

fn build_hello(shared: &Shared, g: &Inner) -> Hello {
    let mut extra = g.hello_extra.clone();
    extra
        .entry("mb_shim".to_string())
        .or_insert_with(|| string_value(crate::VERSION));
    Hello {
        protocol_version: Some(ProtocolVersion {
            major: PROTOCOL_MAJOR,
            minor: PROTOCOL_MINOR,
        }),
        game: shared.id.game.clone(),
        game_version: shared.id.game_version.clone(),
        side: shared.id.side as i32,
        instance_id: shared.id.instance_id.clone(),
        capabilities: g.capabilities.clone(),
        shim_version: shared.id.shim_version.clone(),
        process_id: shared.id.process_id,
        extra,
    }
}

fn connect_once(shared: &Arc<Shared>) -> Outcome {
    let stream = match connect(&shared.address) {
        Ok(s) => s,
        Err(e) => return Outcome::Failed(describe(&e)),
    };
    let _ = stream.set_nodelay(true);
    let _ = stream.set_write_timeout(Some(WRITE_TIMEOUT));

    let (hello, caps_version_at_hello) = {
        let mut g = shared.lock();
        if shared.stopping() {
            return Outcome::Failed("parando".into());
        }
        match stream.try_clone() {
            Ok(c) => g.stream = Some(c),
            Err(e) => return Outcome::Failed(describe(&e)),
        }
        (build_hello(shared, &g), g.caps_version)
    };

    let outcome = handshake_and_run(shared, &stream, hello, caps_version_at_hello);

    // Fim da conexão (qualquer que seja o motivo).
    let was_connected;
    {
        let mut g = shared.lock();
        was_connected = g.connected;
        g.connected = false;
        g.local_state.close();
        g.session_id.clear();
        g.stream = None;
        g.inbound.clear();
        g.pending.clear();
        g.outbound.clear();
        g.coop.clear();
        shared.cv.notify_all();
    }
    shared.vr().publisher.close();
    shared.vr_rules.clear();
    crate::menu::lost();
    let _ = stream.shutdown(Shutdown::Both);
    if let (true, Ok(reason)) = (was_connected, &outcome) {
        info!("desconectado do bridge: {reason}");
    }
    match outcome {
        Ok(_) => Outcome::SessionEnded,
        Err(o) => o,
    }
}

/// `Ok(motivo)` = a sessão existiu e acabou; `Err(Failed | Rejected)` = não chegou a conectar.
fn handshake_and_run(
    shared: &Arc<Shared>,
    stream: &TcpStream,
    hello: Hello,
    caps_version_at_hello: u64,
) -> Result<String, Outcome> {
    let fail = |e: io::Error| Outcome::Failed(describe(&e));
    {
        let mut w = BufWriter::new(stream);
        write_frame(&mut w, &msg(shim_message::Msg::Hello(hello))).map_err(fail)?;
        w.flush().map_err(fail)?;
    }
    let _ = stream.set_read_timeout(Some(HELLO_ACK_TIMEOUT));
    let read_half = stream.try_clone().map_err(fail)?;
    let mut reader = FrameReader::new(read_half);
    let first = match reader.read::<BridgeMessage>() {
        Ok(Some(m)) => m,
        Ok(None) => return Err(Outcome::Failed("conexão fechada antes do HelloAck".into())),
        Err(e) if is_timeout(&e) => {
            return Err(Outcome::Failed(
                "tempo esgotado esperando o HelloAck".into(),
            ));
        }
        Err(e) => return Err(fail(e)),
    };
    let Some(bridge_message::Msg::HelloAck(ack)) = first.msg else {
        return Err(Outcome::Failed(format!(
            "esperava HelloAck, veio {:?}",
            first.msg.map(|m| msg_name(&m))
        )));
    };
    if !ack.accepted {
        warn!(
            "Hello rejeitado pelo bridge em {}: {} (nova tentativa mais tarde)",
            shared.address, ack.reason
        );
        return Err(Outcome::Rejected);
    }

    let heartbeat = if ack.heartbeat_interval_ms > 0 {
        Duration::from_millis(u64::from(ack.heartbeat_interval_ms))
    } else {
        DEFAULT_HEARTBEAT
    };
    let link_timeout = if ack.link_timeout_ms > 0 {
        Duration::from_millis(u64::from(ack.link_timeout_ms))
    } else {
        DEFAULT_LINK_TIMEOUT
    };
    let generation = {
        let mut g = shared.lock();
        if shared.stopping() {
            return Err(Outcome::Failed("parando".into()));
        }
        g.generation += 1;
        g.connected = true;
        g.session_id = ack.session_id.clone();
        g.heartbeat = heartbeat;
        g.link_timeout = link_timeout;
        g.inbound.clear();
        g.pending.clear();
        g.outbound.clear();
        g.coop.clear();
        g.seq = 0;
        let now = Instant::now();
        g.connected_at = now;
        g.last_write = now;
        if g.caps_version != caps_version_at_hello {
            // As capacidades mudaram entre o Hello e o HelloAck: manda a lista atual.
            let update = caps_update(&g);
            shared.push_outbound(&mut g, update, false);
        }
        shared.resync.store(true, Ordering::SeqCst);
        shared.set_state(STATE_CONNECTED);
        g.generation
    };
    {
        // O bridge novo ainda não sabe do VR (ligado, ou por que não ligou).
        let vr = shared.vr();
        if let Some(frame) = vr.last.clone() {
            let mut g = shared.lock();
            shared.push_outbound(&mut g, msg(shim_message::Msg::VrFrame(frame)), false);
        }
    }
    let pv = ack.protocol_version.unwrap_or_default();
    info!(
        "conectado a {} (sessão {}, bridge {}, protocolo {}.{}, heartbeat {} ms, timeout {} ms)",
        shared.address,
        ack.session_id,
        ack.bridge_version,
        pv.major,
        pv.minor,
        heartbeat.as_millis(),
        link_timeout.as_millis()
    );

    let writer = {
        let s = shared.clone();
        let out = stream.try_clone().map_err(fail)?;
        std::thread::Builder::new()
            .name("mb-shim-writer".into())
            .spawn(move || writer_loop(&s, out, generation))
            .map_err(|e| {
                Outcome::Failed(format!("não foi possível criar a thread de escrita: {e}"))
            })?
    };

    let _ = stream.set_read_timeout(Some(link_timeout));
    let reason = read_loop(shared, &mut reader, link_timeout);
    {
        let mut g = shared.lock();
        g.connected = false;
        g.local_state.close();
        shared.cv.notify_all();
    }
    let _ = stream.shutdown(Shutdown::Both);
    let _ = writer.join();
    Ok(reason)
}

fn is_timeout(e: &io::Error) -> bool {
    matches!(
        e.kind(),
        io::ErrorKind::TimedOut | io::ErrorKind::WouldBlock
    )
}

fn msg_name(m: &bridge_message::Msg) -> &'static str {
    match m {
        bridge_message::Msg::HelloAck(_) => "HelloAck",
        bridge_message::Msg::Command(_) => "Command",
        bridge_message::Msg::Ping(_) => "LinkPing",
        bridge_message::Msg::Pong(_) => "LinkPong",
        bridge_message::Msg::Resync(_) => "ResyncRequest",
        bridge_message::Msg::Goodbye(_) => "Goodbye",
        bridge_message::Msg::CoopPoses(_) => "CoopPoses",
    }
}

/// Responde aqui mesmo: não depende da thread do jogo.
fn set_vr_rules(
    shared: &Shared,
    g: &Inner,
    request_id: u64,
    table: &VrRulesTable,
) -> CommandResult {
    let Some(capability) = g
        .capabilities
        .iter()
        .find(|c| c.name == vr_rules::CAPABILITY)
    else {
        return plain_result(
            request_id,
            ResultCode::Unsupported,
            "este jogo não aceita regras de gestos",
        );
    };
    match vr_rules::build(capability, table) {
        Ok(rules) => {
            shared.vr_rules.set(rules);
            CommandResult {
                payload: Some(command_result::Payload::Reply(CommandReply::default())),
                ..plain_result(request_id, ResultCode::Ok, "")
            }
        }
        Err(why) => plain_result(request_id, ResultCode::InvalidArgument, &why),
    }
}

/// Lê mensagens até a conexão cair. Devolve o motivo.
fn read_loop(shared: &Arc<Shared>, reader: &mut FrameReader, link_timeout: Duration) -> String {
    loop {
        let m = match reader.read::<BridgeMessage>() {
            Ok(Some(m)) => m,
            Ok(None) => {
                return if shared.stopping() {
                    "parado".into()
                } else {
                    "conexão fechada pelo bridge".into()
                };
            }
            Err(_) if shared.stopping() => return "parado".into(),
            Err(e) if is_timeout(&e) => {
                return format!(
                    "nenhuma mensagem do bridge em {} ms (link timeout)",
                    link_timeout.as_millis()
                );
            }
            Err(e) => return describe(&e),
        };
        match m.msg {
            Some(bridge_message::Msg::Ping(LinkPing { nonce, sent_us })) => {
                let mut g = shared.lock();
                let pong = msg(shim_message::Msg::Pong(LinkPong { nonce, sent_us }));
                shared.push_outbound(&mut g, pong, true);
            }
            Some(bridge_message::Msg::Command(Command {
                request_id,
                op: Some(command::Op::VrRules(table)),
                ..
            })) => {
                let mut g = shared.lock();
                let r = set_vr_rules(shared, &g, request_id, &table);
                shared.push_outbound(&mut g, msg(shim_message::Msg::Result(r)), false);
            }
            Some(bridge_message::Msg::Command(Command {
                request_id,
                op:
                    Some(command::Op::Coop(CoopRequest {
                        action: Some(coop_request::Action::Invite(ask)),
                        ..
                    })),
                ..
            })) => {
                let r = crate::invite::answer(request_id, &ask);
                let mut g = shared.lock();
                shared.push_outbound(&mut g, msg(shim_message::Msg::Result(r)), false);
            }
            Some(bridge_message::Msg::Command(Command {
                request_id,
                op:
                    Some(command::Op::Coop(CoopRequest {
                        action: Some(coop_request::Action::Menu(room)),
                        ..
                    })),
                ..
            })) => {
                let r = crate::menu::answer(request_id, &room);
                let mut g = shared.lock();
                shared.push_outbound(&mut g, msg(shim_message::Msg::Result(r)), false);
            }
            Some(bridge_message::Msg::Command(command)) => {
                let mut g = shared.lock();
                let id = command.request_id;
                if g.inbound.len() >= MAX_INBOUND {
                    let r = plain_result(
                        id,
                        ResultCode::Unavailable,
                        "fila de comandos do shim cheia",
                    );
                    shared.push_outbound(&mut g, msg(shim_message::Msg::Result(r)), false);
                } else {
                    let now = Instant::now();
                    if g.pending.len() >= MAX_PENDING {
                        // O jogo não respondeu muitos comandos: esquece os mais velhos que 2 min.
                        g.pending
                            .retain(|_, at| now.duration_since(*at) < Duration::from_secs(120));
                    }
                    g.pending.insert(id, now);
                    g.inbound.push_back(Received { command, at: now });
                }
            }
            Some(bridge_message::Msg::Resync(_)) => {
                debug!("bridge pediu snapshot completo (ResyncRequest)");
                shared.resync.store(true, Ordering::SeqCst);
            }
            Some(bridge_message::Msg::CoopPoses(frame)) => {
                let mut g = shared.lock();
                if g.coop.len() >= MAX_COOP {
                    g.coop.pop_front();
                }
                g.coop.push_back(frame);
            }
            Some(bridge_message::Msg::Goodbye(bye)) => {
                return format!("Goodbye do bridge: {}", bye.reason);
            }
            Some(bridge_message::Msg::Pong(_)) | Some(bridge_message::Msg::HelloAck(_)) | None => {}
        }
    }
}

// ------------------------------------------------------------------ thread de escrita

enum Work {
    Batch(Vec<ShimMessage>),
    Ping,
}

/// Quando os eventos pendentes devem sair sozinhos (se saírem).
fn events_deadline(g: &Inner) -> Option<Instant> {
    let since = g.events_since?;
    if g.events.is_empty() {
        return None;
    }
    let mut at = since + EVENT_FLUSH;
    if g.seq == 0 {
        at = at.max(g.connected_at + FIRST_SNAPSHOT_GRACE);
    }
    Some(at)
}

fn writer_loop(shared: &Arc<Shared>, stream: TcpStream, generation: u64) {
    let mut out = BufWriter::with_capacity(1 << 16, &stream);
    let mut nonce: u64 = 0;
    loop {
        let work = {
            let mut g = shared.lock();
            loop {
                if g.generation != generation || !g.connected {
                    return;
                }
                if !g.outbound.is_empty() {
                    let n = g.outbound.len().min(MAX_WRITE_BATCH);
                    break Work::Batch(g.outbound.drain(..n).collect());
                }
                let now = Instant::now();
                let mut wake = g.last_write + g.heartbeat;
                if let Some(at) = events_deadline(&g) {
                    if now >= at {
                        g.seq += 1;
                        let snapshot = TickSnapshot {
                            seq: g.seq,
                            game_time_ms: g.last_game_time_ms,
                            full: false,
                            side: shared.id.side as i32,
                            events: g.events.drain(..).collect(),
                            ..Default::default()
                        };
                        g.events_since = None;
                        g.outbound
                            .push_back(msg(shim_message::Msg::Snapshot(snapshot)));
                        continue;
                    }
                    wake = wake.min(at);
                }
                if now >= g.last_write + g.heartbeat {
                    break Work::Ping;
                }
                g = shared
                    .cv
                    .wait_timeout(g, wake - now)
                    .unwrap_or_else(|e| e.into_inner())
                    .0;
            }
        };
        let mut goodbye = false;
        let result = match work {
            Work::Batch(batch) => {
                let mut r = Ok(());
                for m in &batch {
                    if let Err(e) = write_frame(&mut out, m) {
                        r = Err(e);
                        break;
                    }
                    if matches!(m.msg, Some(shim_message::Msg::Goodbye(_))) {
                        goodbye = true;
                        break;
                    }
                }
                r.and_then(|_| out.flush())
            }
            Work::Ping => {
                nonce += 1;
                let ping = msg(shim_message::Msg::Ping(LinkPing {
                    nonce,
                    sent_us: unix_us(),
                }));
                write_frame(&mut out, &ping).and_then(|_| out.flush())
            }
        };
        if let Err(e) = result {
            // Falha de escrita derruba a conexão; a thread de leitura percebe e reconecta.
            debug!("falha de escrita no Game Link: {}", describe(&e));
            let _ = stream.shutdown(Shutdown::Both);
            return;
        }
        shared.lock().last_write = Instant::now();
        if goodbye {
            // Só fecha a escrita: o bridge recebe o Goodbye inteiro e fecha do lado dele (a leitura vê o EOF).
            let _ = stream.shutdown(Shutdown::Write);
            return;
        }
    }
}

// ------------------------------------------------------------------ framing (varint + protobuf)

/// Escreve `msg` com prefixo de tamanho varint (`encode_length_delimited`, igual ao `writeDelimitedTo` do Java).
pub fn write_frame<W: Write, M: Message>(w: &mut W, m: &M) -> io::Result<()> {
    let len = m.encoded_len();
    if len > MAX_FRAME {
        return Err(io::Error::new(
            io::ErrorKind::InvalidData,
            format!("mensagem de {len} bytes excede o limite de {MAX_FRAME} bytes"),
        ));
    }
    w.write_all(&m.encode_length_delimited_to_vec())
}

/// Leitor de frames delimitados por varint sobre um stream bloqueante.
pub struct FrameReader<R: Read = TcpStream> {
    inner: BufReader<R>,
    buf: Vec<u8>,
}

impl<R: Read> FrameReader<R> {
    pub fn new(r: R) -> Self {
        Self {
            inner: BufReader::with_capacity(1 << 16, r),
            buf: Vec::new(),
        }
    }

    /// Lê o próximo frame. `Ok(None)` = EOF limpo entre frames.
    pub fn read<M: Message + Default>(&mut self) -> io::Result<Option<M>> {
        let mut len: u64 = 0;
        for i in 0..10 {
            let mut b = [0u8; 1];
            match self.inner.read(&mut b) {
                Ok(0) if i == 0 => return Ok(None),
                Ok(0) => return Err(io::ErrorKind::UnexpectedEof.into()),
                Ok(_) => {}
                Err(e) if e.kind() == io::ErrorKind::Interrupted => continue,
                Err(e) => return Err(e),
            }
            len |= u64::from(b[0] & 0x7f) << (7 * i);
            if b[0] & 0x80 == 0 {
                let len = usize::try_from(len).unwrap_or(usize::MAX);
                if len > MAX_FRAME {
                    return Err(io::Error::new(
                        io::ErrorKind::InvalidData,
                        format!("frame de {len} bytes excede o limite de {MAX_FRAME} bytes"),
                    ));
                }
                self.buf.resize(len, 0);
                self.inner.read_exact(&mut self.buf)?;
                return M::decode(&self.buf[..]).map(Some).map_err(|e| {
                    io::Error::new(
                        io::ErrorKind::InvalidData,
                        format!("protobuf inválido: {e}"),
                    )
                });
            }
        }
        Err(io::Error::new(
            io::ErrorKind::InvalidData,
            "varint com mais de 10 bytes",
        ))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn frames_roundtrip_and_eof() {
        let a = msg(shim_message::Msg::Ping(LinkPing {
            nonce: 7,
            sent_us: 9,
        }));
        let b = msg(shim_message::Msg::Goodbye(Goodbye {
            reason: "x".repeat(300),
        }));
        let mut bytes = Vec::new();
        write_frame(&mut bytes, &a).unwrap();
        write_frame(&mut bytes, &b).unwrap();
        write_frame(&mut bytes, &ShimMessage::default()).unwrap();
        let mut r = FrameReader::new(&bytes[..]);
        assert_eq!(r.read::<ShimMessage>().unwrap(), Some(a));
        assert_eq!(r.read::<ShimMessage>().unwrap(), Some(b));
        assert_eq!(
            r.read::<ShimMessage>().unwrap(),
            Some(ShimMessage::default())
        );
        assert_eq!(r.read::<ShimMessage>().unwrap(), None);

        let mut cut = Vec::new();
        write_frame(
            &mut cut,
            &msg(shim_message::Msg::Goodbye(Goodbye {
                reason: "abc".into(),
            })),
        )
        .unwrap();
        cut.pop();
        assert!(FrameReader::new(&cut[..]).read::<ShimMessage>().is_err());
        assert!(
            FrameReader::new(&[0xFFu8; 11][..])
                .read::<ShimMessage>()
                .is_err()
        );
    }
}
