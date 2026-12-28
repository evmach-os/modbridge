//! Servidor TCP do Game Link: aceita conexões de shims, faz o handshake e liga cada
//! conexão ao [`Core`] como um link.

use std::io;
use std::net::{Ipv4Addr, SocketAddr, SocketAddrV4};
use std::sync::Arc;
use std::time::Duration;

use futures::{SinkExt, StreamExt};
use mb_core::link::goodbye;
use mb_core::{ChannelTransport, Core, Dispatch, HEARTBEAT_NONCE_BIT, LinkId, LinkTransport};
use mb_proto::bridge_message;
use mb_proto::time::now_unix_us;
use mb_proto::v1::bridge_message::Msg as BridgeMsg;
use mb_proto::v1::shim_message::Msg as ShimMsg;
use mb_proto::v1::{BridgeMessage, Hello, LinkPing, ShimMessage};
use tokio::net::tcp::{OwnedReadHalf, OwnedWriteHalf};
use tokio::net::{TcpListener, TcpStream};
use tokio::sync::mpsc;
use tokio::task::JoinHandle;
use tokio::time::MissedTickBehavior;
use tokio_util::codec::{FramedRead, FramedWrite};
use tokio_util::sync::CancellationToken;
use tokio_util::task::TaskTracker;
use tracing::{debug, info, warn};

use crate::codec::{BridgeCodec, DEFAULT_MAX_FRAME};

/// Endereço padrão do Game Link.
pub const DEFAULT_ADDR: SocketAddr = SocketAddr::V4(SocketAddrV4::new(Ipv4Addr::LOCALHOST, 47800));

type Reader = FramedRead<OwnedReadHalf, BridgeCodec>;
type Writer = FramedWrite<OwnedWriteHalf, BridgeCodec>;

/// Configuração do servidor.
#[derive(Debug, Clone)]
pub struct GameLinkConfig {
    /// Endereço de escuta (porta 0 = escolhida pelo sistema).
    pub bind: SocketAddr,
    /// Prazo para a primeira mensagem (`Hello`).
    pub hello_timeout: Duration,
    /// Tamanho máximo de frame.
    pub max_frame: usize,
}

impl Default for GameLinkConfig {
    fn default() -> Self {
        Self {
            bind: DEFAULT_ADDR,
            hello_timeout: Duration::from_secs(5),
            max_frame: DEFAULT_MAX_FRAME,
        }
    }
}

/// Servidor em execução.
pub struct GameLinkServer {
    local_addr: SocketAddr,
    cancel: CancellationToken,
    tracker: TaskTracker,
    accept_task: JoinHandle<()>,
}

impl std::fmt::Debug for GameLinkServer {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("GameLinkServer")
            .field("local_addr", &self.local_addr)
            .field("connections", &self.tracker.len())
            .finish()
    }
}

/// Abre o listener e começa a aceitar shims. Devolve o endereço real (útil com
/// porta 0).
pub async fn start(core: Arc<Core>, config: GameLinkConfig) -> io::Result<GameLinkServer> {
    let listener = TcpListener::bind(config.bind).await?;
    let local_addr = listener.local_addr()?;
    let cancel = CancellationToken::new();
    let tracker = TaskTracker::new();
    let accept_task = tokio::spawn(accept_loop(
        listener,
        core,
        Arc::new(config),
        cancel.clone(),
        tracker.clone(),
    ));
    info!(%local_addr, "Game Link ouvindo");
    Ok(GameLinkServer {
        local_addr,
        cancel,
        tracker,
        accept_task,
    })
}

impl GameLinkServer {
    /// Endereço real de escuta.
    pub fn local_addr(&self) -> SocketAddr {
        self.local_addr
    }

    /// Conexões abertas (tasks de conexão em andamento).
    pub fn connection_count(&self) -> usize {
        self.tracker.len()
    }

    /// Para de aceitar conexões, manda `Goodbye` aos shims conectados e espera as
    /// conexões terminarem (até 2 s).
    pub async fn shutdown(self) {
        self.cancel.cancel();
        self.tracker.close();
        if tokio::time::timeout(Duration::from_secs(2), self.tracker.wait())
            .await
            .is_err()
        {
            warn!("conexões do Game Link não terminaram em 2 s");
        }
        let _ = self.accept_task.await;
        info!("Game Link encerrado");
    }
}

async fn accept_loop(
    listener: TcpListener,
    core: Arc<Core>,
    config: Arc<GameLinkConfig>,
    cancel: CancellationToken,
    tracker: TaskTracker,
) {
    loop {
        let accepted = tokio::select! {
            _ = cancel.cancelled() => break,
            r = listener.accept() => r,
        };
        match accepted {
            Ok((stream, peer)) => {
                debug!(%peer, "conexão do Game Link aceita");
                tracker.spawn(handle_connection(
                    stream,
                    peer,
                    core.clone(),
                    config.clone(),
                    cancel.clone(),
                ));
            }
            Err(e) => {
                warn!(error = %e, "falha ao aceitar conexão do Game Link");
                tokio::time::sleep(Duration::from_millis(50)).await;
            }
        }
    }
    debug!("loop de accept do Game Link encerrado");
}

async fn handle_connection(
    stream: TcpStream,
    peer: SocketAddr,
    core: Arc<Core>,
    config: Arc<GameLinkConfig>,
    server_cancel: CancellationToken,
) {
    if let Err(e) = stream.set_nodelay(true) {
        debug!(%peer, error = %e, "não foi possível ativar TCP_NODELAY");
    }
    let (rd, wr) = stream.into_split();
    let mut reader: Reader = FramedRead::new(rd, BridgeCodec::new(config.max_frame));
    let mut writer: Writer = FramedWrite::new(wr, BridgeCodec::new(config.max_frame));

    // 1. Hello obrigatório em até `hello_timeout`.
    let first = tokio::select! {
        _ = server_cancel.cancelled() => return,
        r = tokio::time::timeout(config.hello_timeout, reader.next()) => r,
    };
    let hello: Hello = match first {
        Err(_) => {
            warn!(%peer, "o shim não mandou Hello em {} ms; fechando", config.hello_timeout.as_millis());
            return;
        }
        Ok(None) => {
            debug!(%peer, "conexão fechada antes do Hello");
            return;
        }
        Ok(Some(Err(e))) => {
            warn!(%peer, error = %e, "frame inválido antes do Hello");
            return;
        }
        Ok(Some(Ok(ShimMessage {
            msg: Some(ShimMsg::Hello(h)),
        }))) => h,
        Ok(Some(Ok(_))) => {
            warn!(%peer, "a primeira mensagem não é Hello; fechando");
            reject(
                &mut writer,
                &core,
                "a primeira mensagem do shim deve ser Hello",
            )
            .await;
            return;
        }
    };

    // 2. Registro no core e HelloAck.
    let (transport, outbox) = ChannelTransport::new(peer.to_string());
    let opened = match core.open_link(&hello, transport.clone()) {
        Ok(o) => o,
        Err(e) => {
            warn!(%peer, game = %hello.game, error = %e, "Hello recusado");
            reject(&mut writer, &core, &e.to_string()).await;
            return;
        }
    };
    let link_id = opened.link_id;
    if let Err(e) = writer
        .send(bridge_message(BridgeMsg::HelloAck(opened.ack)))
        .await
    {
        warn!(%peer, error = %e, "falha ao mandar HelloAck");
        core.close_link(link_id, "falha ao mandar HelloAck");
        return;
    }

    // 3. Escrita em task própria (fila + heartbeat); leitura aqui.
    let link_cancel = server_cancel.child_token();
    let heartbeat = Duration::from_millis(u64::from(core.config().heartbeat_interval_ms.max(1)));
    let link_timeout = Duration::from_millis(u64::from(core.config().link_timeout_ms.max(1)));
    let writer_task = tokio::spawn(writer_loop(
        writer,
        outbox,
        link_cancel.clone(),
        server_cancel.clone(),
        heartbeat,
    ));

    let reason = reader_loop(
        &mut reader,
        &core,
        link_id,
        transport.as_ref(),
        &link_cancel,
        link_timeout,
    )
    .await;
    debug!(%peer, link = link_id, %reason, "conexão do Game Link terminando");
    link_cancel.cancel();
    core.close_link(link_id, &reason);
    let _ = writer_task.await;
}

/// Manda `HelloAck { accepted: false }` e fecha a escrita.
async fn reject(writer: &mut Writer, core: &Core, reason: &str) {
    let ack = core.rejected_ack(reason);
    if let Err(e) = writer.send(bridge_message(BridgeMsg::HelloAck(ack))).await {
        debug!(error = %e, "falha ao mandar HelloAck de recusa");
    }
    let _ = writer.close().await;
}

/// Lê mensagens do shim até o link acabar; devolve o motivo.
async fn reader_loop(
    reader: &mut Reader,
    core: &Core,
    link_id: LinkId,
    transport: &ChannelTransport,
    cancel: &CancellationToken,
    link_timeout: Duration,
) -> String {
    loop {
        let next = tokio::select! {
            _ = cancel.cancelled() => return "link encerrado pelo bridge".to_string(),
            r = tokio::time::timeout(link_timeout, reader.next()) => r,
        };
        let msg = match next {
            Err(_) => {
                let reason = format!(
                    "timeout do link: nenhuma mensagem em {} ms",
                    link_timeout.as_millis()
                );
                transport.close(&reason);
                return reason;
            }
            Ok(None) => return "conexão fechada pelo jogo".to_string(),
            Ok(Some(Err(e))) => {
                let reason = format!("erro de leitura/frame inválido: {e}");
                transport.close(&reason);
                return reason;
            }
            Ok(Some(Ok(m))) => m,
        };
        match core.dispatch(link_id, msg) {
            Dispatch::Nothing => {}
            Dispatch::Reply(reply) => {
                if transport.send(reply).is_err() {
                    return "fila de saída fechada".to_string();
                }
            }
            Dispatch::Close(reason) => return format!("Goodbye do jogo: {reason}"),
        }
    }
}

/// Escreve a fila de saída e os pings de heartbeat. Termina ao escrever um
/// `Goodbye`, em erro de escrita ou quando o link é cancelado.
async fn writer_loop(
    mut writer: Writer,
    mut outbox: mpsc::UnboundedReceiver<BridgeMessage>,
    link_cancel: CancellationToken,
    server_cancel: CancellationToken,
    heartbeat: Duration,
) {
    let mut ticker = tokio::time::interval_at(tokio::time::Instant::now() + heartbeat, heartbeat);
    ticker.set_missed_tick_behavior(MissedTickBehavior::Delay);
    let mut nonce: u64 = 0;
    loop {
        tokio::select! {
            biased;
            msg = outbox.recv() => {
                let Some(msg) = msg else { break };
                let is_goodbye = matches!(msg.msg, Some(BridgeMsg::Goodbye(_)));
                if let Err(e) = writer.send(msg).await {
                    debug!(error = %e, "falha de escrita no Game Link");
                    break;
                }
                if is_goodbye {
                    break;
                }
            }
            _ = ticker.tick() => {
                nonce = nonce.wrapping_add(1);
                let ping = LinkPing {
                    nonce: HEARTBEAT_NONCE_BIT | (nonce & !HEARTBEAT_NONCE_BIT),
                    sent_us: now_unix_us(),
                };
                if let Err(e) = writer.send(bridge_message(BridgeMsg::Ping(ping))).await {
                    debug!(error = %e, "falha ao mandar heartbeat");
                    break;
                }
            }
            _ = link_cancel.cancelled() => {
                if server_cancel.is_cancelled() {
                    let _ = writer.send(goodbye("bridge encerrando")).await;
                }
                break;
            }
        }
    }
    link_cancel.cancel();
    let _ = writer.close().await;
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::codec::ShimCodec;
    use mb_core::capability;
    use mb_core::{AdapterRegistry, CoreConfig};
    use mb_proto::protocol_version;
    use mb_proto::shim_message;
    use mb_proto::v1::command::Op;
    use mb_proto::v1::command_result::Payload;
    use mb_proto::v1::{
        CapabilitiesUpdate, CommandResult, EntityRef, EntityState, GetPlayersRequest,
        GetPlayersResponse, ProtocolVersion, ResultCode, Side,
    };

    type ShimReader = FramedRead<OwnedReadHalf, ShimCodec>;
    type ShimWriter = FramedWrite<OwnedWriteHalf, ShimCodec>;

    async fn start_test_server(link_timeout_ms: u32) -> (Arc<Core>, GameLinkServer) {
        let core = Core::new(
            CoreConfig {
                link_timeout_ms,
                ..CoreConfig::default()
            },
            AdapterRegistry::new(),
        );
        let server = start(
            core.clone(),
            GameLinkConfig {
                bind: "127.0.0.1:0".parse().expect("endereço"),
                hello_timeout: Duration::from_millis(500),
                max_frame: DEFAULT_MAX_FRAME,
            },
        )
        .await
        .expect("servidor");
        (core, server)
    }

    async fn connect(addr: SocketAddr) -> (ShimReader, ShimWriter) {
        let stream = TcpStream::connect(addr).await.expect("conectar");
        let (rd, wr) = stream.into_split();
        (
            FramedRead::new(rd, ShimCodec::default()),
            FramedWrite::new(wr, ShimCodec::default()),
        )
    }

    fn hello(major: u32, caps: &[&str]) -> ShimMessage {
        let mut pv = protocol_version();
        pv.major = major;
        shim_message(ShimMsg::Hello(Hello {
            protocol_version: Some(pv),
            game: "fake".into(),
            game_version: "1.0".into(),
            side: Side::Both as i32,
            instance_id: "inst".into(),
            capabilities: capability::capabilities(caps),
            shim_version: "test".into(),
            process_id: 1,
            extra: Default::default(),
        }))
    }

    async fn next_msg(reader: &mut ShimReader) -> BridgeMessage {
        tokio::time::timeout(Duration::from_secs(3), reader.next())
            .await
            .expect("sem resposta do bridge")
            .expect("conexão fechou")
            .expect("frame válido")
    }

    #[tokio::test]
    async fn handshake_command_and_goodbye() {
        let (core, server) = start_test_server(5000).await;
        let (mut rd, mut wr) = connect(server.local_addr()).await;
        wr.send(hello(1, &["player.query"])).await.expect("hello");

        let ack = match next_msg(&mut rd).await.msg {
            Some(BridgeMsg::HelloAck(a)) => a,
            other => panic!("esperava HelloAck, veio {other:?}"),
        };
        assert!(ack.accepted);
        assert_eq!(ack.session_id, "fake-1");
        assert_eq!(ack.heartbeat_interval_ms, 1000);
        assert_eq!(ack.link_timeout_ms, 5000);
        assert_eq!(
            ack.protocol_version,
            Some(ProtocolVersion {
                major: 1,
                minor: 15
            })
        );

        // O shim responde comandos enquanto o core executa.
        let shim = tokio::spawn(async move {
            loop {
                let msg = next_msg(&mut rd).await;
                match msg.msg {
                    Some(BridgeMsg::Command(cmd)) => {
                        assert!(matches!(cmd.op, Some(Op::GetPlayers(_))));
                        let result = CommandResult {
                            request_id: cmd.request_id,
                            code: ResultCode::Ok as i32,
                            message: String::new(),
                            payload: Some(Payload::Players(GetPlayersResponse {
                                players: vec![EntityState {
                                    r#ref: Some(EntityRef::new("", "", "p1")),
                                    ..Default::default()
                                }],
                            })),
                        };
                        wr.send(shim_message(ShimMsg::Result(result)))
                            .await
                            .expect("result");
                    }
                    Some(BridgeMsg::Ping(p)) => {
                        wr.send(shim_message(ShimMsg::Pong(mb_proto::v1::LinkPong {
                            nonce: p.nonce,
                            sent_us: p.sent_us,
                        })))
                        .await
                        .expect("pong");
                    }
                    Some(BridgeMsg::Goodbye(_)) => return (rd, wr),
                    _ => {}
                }
            }
        });

        let result = core
            .execute("fake-1", Op::GetPlayers(GetPlayersRequest::default()))
            .await
            .expect("resposta do shim");
        match result.payload {
            Some(Payload::Players(p)) => {
                assert_eq!(p.players.len(), 1);
                let r = p.players[0].r#ref.clone().expect("ref");
                assert_eq!(
                    (r.game.as_str(), r.session.as_str(), r.id.as_str()),
                    ("fake", "fake-1", "p1")
                );
            }
            other => panic!("payload inesperado: {other:?}"),
        }

        let (sid, _rtt) = core.ping("fake-1").await.expect("ping do link");
        assert_eq!(sid, "fake-1");

        core.shutdown("teste encerrado");
        let (_rd, _wr) = shim.await.expect("shim");
        for _ in 0..100 {
            if core.session_count() == 0 {
                break;
            }
            tokio::time::sleep(Duration::from_millis(10)).await;
        }
        assert_eq!(core.session_count(), 0);
        server.shutdown().await;
    }

    #[tokio::test]
    async fn rejects_wrong_major_version() {
        let (core, server) = start_test_server(5000).await;
        let (mut rd, mut wr) = connect(server.local_addr()).await;
        wr.send(hello(2, &[])).await.expect("hello");
        match next_msg(&mut rd).await.msg {
            Some(BridgeMsg::HelloAck(a)) => {
                assert!(!a.accepted);
                // O helper só troca o major; o minor é o do bridge.
                let shim_version = format!("2.{}", mb_proto::PROTOCOL_MINOR);
                assert!(a.reason.contains(&shim_version), "motivo: {}", a.reason);
            }
            other => panic!("esperava HelloAck, veio {other:?}"),
        }
        let end = tokio::time::timeout(Duration::from_secs(2), rd.next())
            .await
            .expect("fecha");
        assert!(end.is_none(), "a conexão deve fechar");
        assert_eq!(core.session_count(), 0);
        server.shutdown().await;
    }

    #[tokio::test]
    async fn first_message_must_be_hello() {
        let (_core, server) = start_test_server(5000).await;
        let (mut rd, mut wr) = connect(server.local_addr()).await;
        wr.send(shim_message(ShimMsg::Ping(LinkPing {
            nonce: 1,
            sent_us: 0,
        })))
        .await
        .expect("ping");
        match next_msg(&mut rd).await.msg {
            Some(BridgeMsg::HelloAck(a)) => assert!(!a.accepted),
            other => panic!("esperava HelloAck de recusa, veio {other:?}"),
        }
        server.shutdown().await;
    }

    #[tokio::test]
    async fn shim_ping_is_answered_and_silence_times_out() {
        let (core, server) = start_test_server(300).await;
        let (mut rd, mut wr) = connect(server.local_addr()).await;
        wr.send(hello(1, &[])).await.expect("hello");
        let _ack = next_msg(&mut rd).await;
        wr.send(shim_message(ShimMsg::Ping(LinkPing {
            nonce: 77,
            sent_us: 5,
        })))
        .await
        .expect("ping");
        match next_msg(&mut rd).await.msg {
            Some(BridgeMsg::Pong(p)) => {
                assert_eq!(p.nonce, 77);
                assert_eq!(p.sent_us, 5);
            }
            other => panic!("esperava LinkPong, veio {other:?}"),
        }
        assert_eq!(core.session_count(), 1);
        // Silêncio do shim por mais que link_timeout_ms: o bridge derruba o link.
        let mut saw_goodbye = false;
        loop {
            match tokio::time::timeout(Duration::from_secs(3), rd.next()).await {
                Ok(Some(Ok(BridgeMessage {
                    msg: Some(BridgeMsg::Goodbye(_)),
                }))) => saw_goodbye = true,
                Ok(Some(Ok(_))) => {}
                Ok(Some(Err(_))) | Ok(None) => break,
                Err(_) => panic!("o bridge não derrubou o link silencioso"),
            }
        }
        assert!(saw_goodbye, "o bridge avisa o motivo com Goodbye");
        assert_eq!(core.session_count(), 0);
        server.shutdown().await;
    }

    #[tokio::test]
    async fn shim_1_0_is_accepted_and_capabilities_update_reaches_core() {
        let (core, server) = start_test_server(5000).await;
        let mut changes = core.events().subscribe(mb_core::EventFilter {
            types: vec![mb_core::events::SESSION_CAPABILITIES_CHANGED.to_string()],
            ..Default::default()
        });
        let (mut rd, mut wr) = connect(server.local_addr()).await;

        // Shim 1.0 (mesmo major): aceito; o HelloAck informa a versão do bridge (1.8).
        let mut old = hello(1, &["player.query"]);
        if let Some(ShimMsg::Hello(h)) = old.msg.as_mut() {
            h.protocol_version = Some(ProtocolVersion { major: 1, minor: 0 });
        }
        wr.send(old).await.expect("hello");
        match next_msg(&mut rd).await.msg {
            Some(BridgeMsg::HelloAck(a)) => {
                assert!(a.accepted, "{}", a.reason);
                assert_eq!(
                    a.protocol_version,
                    Some(ProtocolVersion {
                        major: 1,
                        minor: 15
                    })
                );
            }
            other => panic!("esperava HelloAck, veio {other:?}"),
        }

        // CapabilitiesUpdate pelo TCP: decodificado e entregue ao core.
        wr.send(shim_message(ShimMsg::Capabilities(CapabilitiesUpdate {
            capabilities: capability::capabilities(&["player.query", "world.time"]),
            reason: "entrou no servidor".into(),
            extra: Default::default(),
        })))
        .await
        .expect("update");
        let ev = tokio::time::timeout(Duration::from_secs(3), changes.recv())
            .await
            .expect("evento a tempo")
            .expect("barramento aberto");
        assert_eq!(ev.session, "fake-1");
        assert_eq!(
            ev.data.get("reason").and_then(|v| v.as_str()),
            Some("entrou no servidor")
        );
        let names: Vec<String> = core
            .capabilities("fake-1")
            .expect("sessão")
            .into_iter()
            .map(|c| c.name)
            .collect();
        assert_eq!(
            names,
            vec!["player.query".to_string(), "world.time".to_string()]
        );

        drop((rd, wr));
        server.shutdown().await;
    }
}
