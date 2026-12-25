//! Transportes do Control API: TCP e, ao mesmo tempo, named pipe (Windows) ou socket
//! Unix (outras plataformas).

use std::io;
use std::net::{Ipv4Addr, SocketAddr, SocketAddrV4};
use std::time::Duration;

use tokio::task::JoinHandle;
use tokio_util::sync::CancellationToken;
use tonic::transport::server::TcpIncoming;
use tracing::{error, info, warn};

use crate::context::ControlContext;
use crate::services;

/// Nome padrão do named pipe (`\\.\pipe\modbridge-control`).
pub const DEFAULT_PIPE_NAME: &str = "modbridge-control";

/// Endereço TCP padrão.
pub const DEFAULT_TCP_ADDR: SocketAddr =
    SocketAddr::V4(SocketAddrV4::new(Ipv4Addr::LOCALHOST, 47900));

/// Prefixo dos named pipes locais do Windows.
pub const PIPE_PREFIX: &str = r"\\.\pipe\";

/// Caminho completo do pipe/socket a partir do nome configurado.
///
/// - Windows: `nome` → `\\.\pipe\nome` (um caminho que já começa com `\\.\pipe\` é
///   usado como está);
/// - outras plataformas: um nome com `/` é um caminho de socket Unix; senão,
///   `<tmp>/<nome>.sock`.
#[cfg(windows)]
pub fn pipe_path(name: &str) -> String {
    if name.starts_with(PIPE_PREFIX) {
        name.to_string()
    } else {
        format!("{PIPE_PREFIX}{name}")
    }
}

/// Caminho completo do pipe/socket a partir do nome configurado (ver a versão
/// Windows): um nome com `/` é um caminho de socket Unix; senão, `<tmp>/<nome>.sock`.
#[cfg(not(windows))]
pub fn pipe_path(name: &str) -> String {
    if name.contains('/') {
        name.to_string()
    } else {
        std::env::temp_dir()
            .join(format!("{name}.sock"))
            .to_string_lossy()
            .into_owned()
    }
}

/// Configuração dos transportes.
#[derive(Debug, Clone)]
pub struct ControlServerConfig {
    /// Endereço TCP (porta 0 = escolhida pelo sistema). `None` = sem TCP.
    pub tcp: Option<SocketAddr>,
    /// Nome do pipe (ou caminho do socket Unix). `None` = sem pipe.
    pub pipe: Option<String>,
}

impl Default for ControlServerConfig {
    fn default() -> Self {
        Self {
            tcp: Some(DEFAULT_TCP_ADDR),
            pipe: Some(DEFAULT_PIPE_NAME.to_string()),
        }
    }
}

/// Servidor do Control API em execução.
#[derive(Debug)]
pub struct ControlServer {
    tcp_addr: Option<SocketAddr>,
    pipe_name: Option<String>,
    pipe_path: Option<String>,
    cancel: CancellationToken,
    tasks: Vec<JoinHandle<()>>,
}

impl ControlServer {
    /// Endereço TCP real (com a porta escolhida, se pedida como 0).
    pub fn tcp_addr(&self) -> Option<SocketAddr> {
        self.tcp_addr
    }

    /// Nome do pipe como configurado (ex.: `modbridge-control`).
    pub fn pipe_name(&self) -> Option<&str> {
        self.pipe_name.as_deref()
    }

    /// Caminho completo do pipe/socket.
    pub fn pipe_path(&self) -> Option<&str> {
        self.pipe_path.as_deref()
    }

    /// Para os transportes e espera as tasks (até 2 s).
    pub async fn shutdown(self) {
        self.cancel.cancel();
        for task in self.tasks {
            match tokio::time::timeout(Duration::from_secs(2), task).await {
                Ok(_) => {}
                Err(_) => warn!("transporte do Control API não terminou em 2 s"),
            }
        }
        #[cfg(unix)]
        if let Some(path) = &self.pipe_path {
            let _ = std::fs::remove_file(path);
        }
        info!("Control API encerrado");
    }
}

/// Abre os transportes configurados e serve o Control API em todos.
pub async fn start(ctx: ControlContext, config: ControlServerConfig) -> io::Result<ControlServer> {
    // O mesmo token encerra os transportes e os streams de `Events.Subscribe`.
    let cancel = ctx.shutdown_token().clone();
    let mut tasks = Vec::new();

    let mut tcp_addr = None;
    if let Some(addr) = config.tcp {
        let listener = tokio::net::TcpListener::bind(addr).await?;
        let local = listener.local_addr()?;
        let incoming = TcpIncoming::from(listener).with_nodelay(Some(true));
        let router = services::router(&ctx);
        let token = cancel.clone();
        tasks.push(tokio::spawn(async move {
            let result = router
                .serve_with_incoming_shutdown(incoming, async move { token.cancelled().await })
                .await;
            if let Err(e) = result {
                error!(error = %e, "servidor gRPC (TCP) terminou com erro");
            }
        }));
        info!(addr = %local, "Control API ouvindo (TCP)");
        tcp_addr = Some(local);
    }

    let mut pipe_name = None;
    let mut full_path = None;
    if let Some(name) = config.pipe {
        let path = pipe_path(&name);
        match serve_local(&ctx, &path, &cancel, &mut tasks).await {
            Ok(()) => {
                info!(pipe = %path, "Control API ouvindo (pipe local)");
                pipe_name = Some(name);
                full_path = Some(path);
            }
            Err(e) => {
                cancel.cancel();
                return Err(io::Error::new(
                    e.kind(),
                    format!("não foi possível abrir o pipe {path}: {e}"),
                ));
            }
        }
    }

    Ok(ControlServer {
        tcp_addr,
        pipe_name,
        pipe_path: full_path,
        cancel,
        tasks,
    })
}

#[cfg(windows)]
async fn serve_local(
    ctx: &ControlContext,
    path: &str,
    cancel: &CancellationToken,
    tasks: &mut Vec<JoinHandle<()>>,
) -> io::Result<()> {
    use tokio::sync::mpsc;
    use tokio_stream::wrappers::ReceiverStream;

    let first = pipe::create_first(path)?;
    let (tx, rx) = mpsc::channel::<io::Result<pipe::PipeConnection>>(16);
    tasks.push(tokio::spawn(pipe::accept_loop(
        path.to_string(),
        first,
        tx,
        cancel.clone(),
    )));
    let incoming = ReceiverStream::new(rx);
    let router = services::router(ctx);
    let token = cancel.clone();
    tasks.push(tokio::spawn(async move {
        let result = router
            .serve_with_incoming_shutdown(incoming, async move { token.cancelled().await })
            .await;
        if let Err(e) = result {
            error!(error = %e, "servidor gRPC (named pipe) terminou com erro");
        }
    }));
    Ok(())
}

#[cfg(unix)]
async fn serve_local(
    ctx: &ControlContext,
    path: &str,
    cancel: &CancellationToken,
    tasks: &mut Vec<JoinHandle<()>>,
) -> io::Result<()> {
    use tokio_stream::wrappers::UnixListenerStream;

    // Socket antigo de uma execução anterior.
    let _ = std::fs::remove_file(path);
    let listener = tokio::net::UnixListener::bind(path)?;
    let incoming = UnixListenerStream::new(listener);
    let router = services::router(ctx);
    let token = cancel.clone();
    tasks.push(tokio::spawn(async move {
        let result = router
            .serve_with_incoming_shutdown(incoming, async move { token.cancelled().await })
            .await;
        if let Err(e) = result {
            error!(error = %e, "servidor gRPC (socket Unix) terminou com erro");
        }
    }));
    Ok(())
}

#[cfg(not(any(windows, unix)))]
async fn serve_local(
    _ctx: &ControlContext,
    _path: &str,
    _cancel: &CancellationToken,
    _tasks: &mut Vec<JoinHandle<()>>,
) -> io::Result<()> {
    Err(io::Error::new(
        io::ErrorKind::Unsupported,
        "pipe local não suportado nesta plataforma",
    ))
}

/// Named pipe do Windows adaptado ao `serve_with_incoming` do tonic.
#[cfg(windows)]
mod pipe {
    use std::io;
    use std::pin::Pin;
    use std::task::{Context, Poll};
    use std::time::Duration;

    use tokio::io::{AsyncRead, AsyncWrite, ReadBuf};
    use tokio::net::windows::named_pipe::{NamedPipeServer, ServerOptions};
    use tokio::sync::mpsc;
    use tokio_util::sync::CancellationToken;
    use tonic::transport::server::Connected;
    use tracing::{debug, warn};

    /// Informação de conexão (o pipe é local; não há endereço).
    #[derive(Debug, Clone)]
    pub struct PipeConnectInfo;

    /// Uma instância conectada do named pipe.
    pub struct PipeConnection(NamedPipeServer);

    impl Connected for PipeConnection {
        type ConnectInfo = PipeConnectInfo;

        fn connect_info(&self) -> Self::ConnectInfo {
            PipeConnectInfo
        }
    }

    impl AsyncRead for PipeConnection {
        fn poll_read(
            self: Pin<&mut Self>,
            cx: &mut Context<'_>,
            buf: &mut ReadBuf<'_>,
        ) -> Poll<io::Result<()>> {
            Pin::new(&mut self.get_mut().0).poll_read(cx, buf)
        }
    }

    impl AsyncWrite for PipeConnection {
        fn poll_write(
            self: Pin<&mut Self>,
            cx: &mut Context<'_>,
            buf: &[u8],
        ) -> Poll<io::Result<usize>> {
            Pin::new(&mut self.get_mut().0).poll_write(cx, buf)
        }

        fn poll_flush(self: Pin<&mut Self>, cx: &mut Context<'_>) -> Poll<io::Result<()>> {
            Pin::new(&mut self.get_mut().0).poll_flush(cx)
        }

        fn poll_shutdown(self: Pin<&mut Self>, cx: &mut Context<'_>) -> Poll<io::Result<()>> {
            Pin::new(&mut self.get_mut().0).poll_shutdown(cx)
        }

        fn poll_write_vectored(
            self: Pin<&mut Self>,
            cx: &mut Context<'_>,
            bufs: &[io::IoSlice<'_>],
        ) -> Poll<io::Result<usize>> {
            Pin::new(&mut self.get_mut().0).poll_write_vectored(cx, bufs)
        }

        fn is_write_vectored(&self) -> bool {
            self.0.is_write_vectored()
        }
    }

    /// Cria a primeira instância (falha se outro processo já tem o pipe).
    pub fn create_first(path: &str) -> io::Result<NamedPipeServer> {
        ServerOptions::new().first_pipe_instance(true).create(path)
    }

    fn create_next(path: &str) -> io::Result<NamedPipeServer> {
        ServerOptions::new().create(path)
    }

    /// Espera clientes; cada conexão vira um item do stream de entrada do tonic e uma
    /// nova instância do pipe é criada antes de entregar a anterior.
    pub async fn accept_loop(
        path: String,
        first: NamedPipeServer,
        tx: mpsc::Sender<io::Result<PipeConnection>>,
        cancel: CancellationToken,
    ) {
        let mut server = first;
        loop {
            let connected = tokio::select! {
                _ = cancel.cancelled() => None,
                r = server.connect() => Some(r),
            };
            match connected {
                None => break,
                Some(Ok(())) => {
                    let next = match create_next(&path) {
                        Ok(next) => next,
                        Err(e) => {
                            warn!(error = %e, "falha ao criar nova instância do pipe");
                            // Entrega a conexão atual e tenta de novo depois.
                            let _ = tx.send(Ok(PipeConnection(server))).await;
                            match retry_create(&path, &cancel).await {
                                Some(s) => {
                                    server = s;
                                    continue;
                                }
                                None => break,
                            }
                        }
                    };
                    let conn = std::mem::replace(&mut server, next);
                    debug!("cliente conectado ao pipe do Control API");
                    if tx.send(Ok(PipeConnection(conn))).await.is_err() {
                        break;
                    }
                }
                Some(Err(e)) => {
                    warn!(error = %e, "falha ao aceitar cliente no pipe");
                    match retry_create(&path, &cancel).await {
                        Some(s) => server = s,
                        None => break,
                    }
                }
            }
        }
        debug!("loop de accept do pipe encerrado");
    }

    async fn retry_create(path: &str, cancel: &CancellationToken) -> Option<NamedPipeServer> {
        loop {
            if cancel.is_cancelled() {
                return None;
            }
            match create_next(path) {
                Ok(s) => return Some(s),
                Err(e) => {
                    warn!(error = %e, "nova tentativa de criar instância do pipe em 200 ms");
                    tokio::time::sleep(Duration::from_millis(200)).await;
                }
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn pipe_path_from_name() {
        let p = pipe_path("modbridge-control");
        #[cfg(windows)]
        assert_eq!(p, r"\\.\pipe\modbridge-control");
        #[cfg(not(windows))]
        assert!(p.ends_with("modbridge-control.sock"));
        #[cfg(windows)]
        assert_eq!(pipe_path(r"\\.\pipe\x"), r"\\.\pipe\x");
    }
}
