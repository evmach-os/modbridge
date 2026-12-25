//! Conexão de cliente ao Control API (usada por `modbridge status` e por ferramentas).
//!
//! `MODBRIDGE_CONTROL` aceita `pipe://<nome>` ou `tcp://host:porta`; sem a variável,
//! tenta o pipe padrão e cai para o TCP padrão (mesma regra do host C#).

use std::fmt;
use std::time::Duration;

use anyhow::{Context, anyhow, bail};
use mb_server::{DEFAULT_PIPE_NAME, DEFAULT_TCP_ADDR};
use tonic::transport::{Channel, Endpoint};
use tracing::debug;

/// Para onde conectar.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum ControlTarget {
    /// Named pipe (Windows) ou socket Unix, pelo nome.
    Pipe(String),
    /// TCP `host:porta`.
    Tcp(String),
}

impl ControlTarget {
    /// Interpreta `pipe://nome` ou `tcp://host:porta`.
    pub fn parse(text: &str) -> anyhow::Result<Self> {
        let text = text.trim();
        if let Some(name) = text.strip_prefix("pipe://") {
            if name.is_empty() {
                bail!("pipe:// sem nome");
            }
            return Ok(ControlTarget::Pipe(name.to_string()));
        }
        if let Some(addr) = text.strip_prefix("tcp://") {
            if addr.is_empty() {
                bail!("tcp:// sem endereço");
            }
            return Ok(ControlTarget::Tcp(addr.to_string()));
        }
        bail!("endereço do Control API inválido: {text} (use pipe://<nome> ou tcp://<host:porta>)")
    }
}

impl fmt::Display for ControlTarget {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            ControlTarget::Pipe(name) => write!(f, "pipe://{name}"),
            ControlTarget::Tcp(addr) => write!(f, "tcp://{addr}"),
        }
    }
}

/// Conecta a um alvo.
pub async fn connect(target: &ControlTarget) -> anyhow::Result<Channel> {
    match target {
        ControlTarget::Tcp(addr) => {
            let endpoint = Endpoint::from_shared(format!("http://{addr}"))
                .with_context(|| format!("endereço inválido: {addr}"))?
                .connect_timeout(Duration::from_secs(2))
                .tcp_nodelay(true);
            endpoint
                .connect()
                .await
                .with_context(|| format!("não foi possível conectar em tcp://{addr}"))
        }
        ControlTarget::Pipe(name) => connect_pipe(name).await,
    }
}

/// Conecta como o host faria: `explicit` (ex.: `--control`), senão
/// `MODBRIDGE_CONTROL`, senão pipe padrão e depois TCP padrão.
pub async fn connect_default(explicit: Option<&str>) -> anyhow::Result<(ControlTarget, Channel)> {
    let configured = explicit
        .map(str::to_string)
        .or_else(|| std::env::var("MODBRIDGE_CONTROL").ok())
        .filter(|s| !s.trim().is_empty());
    if let Some(text) = configured {
        let target = ControlTarget::parse(&text)?;
        let channel = connect(&target).await?;
        return Ok((target, channel));
    }
    let pipe = ControlTarget::Pipe(DEFAULT_PIPE_NAME.to_string());
    match connect(&pipe).await {
        Ok(channel) => return Ok((pipe, channel)),
        Err(e) => debug!(error = %e, "pipe padrão indisponível; tentando TCP"),
    }
    let tcp = ControlTarget::Tcp(DEFAULT_TCP_ADDR.to_string());
    let channel = connect(&tcp).await.map_err(|e| {
        anyhow!("bridge não encontrado (pipe://{DEFAULT_PIPE_NAME} nem tcp://{DEFAULT_TCP_ADDR}): {e:#}")
    })?;
    Ok((tcp, channel))
}

#[cfg(windows)]
async fn connect_pipe(name: &str) -> anyhow::Result<Channel> {
    use hyper_util::rt::TokioIo;
    use tonic::transport::Uri;

    let path = mb_server::pipe_path(name);
    let connector_path = path.clone();
    let channel = Endpoint::from_static("http://modbridge.pipe")
        .connect_with_connector(tower::service_fn(move |_: Uri| {
            let path = connector_path.clone();
            async move {
                let client = open_pipe(&path).await?;
                Ok::<_, std::io::Error>(TokioIo::new(client))
            }
        }))
        .await
        .with_context(|| format!("não foi possível conectar ao pipe {path}"))?;
    Ok(channel)
}

/// Abre o pipe, esperando até 2 s se todas as instâncias estiverem ocupadas.
#[cfg(windows)]
async fn open_pipe(
    path: &str,
) -> std::io::Result<tokio::net::windows::named_pipe::NamedPipeClient> {
    use tokio::net::windows::named_pipe::ClientOptions;
    // Código Win32 ERROR_PIPE_BUSY.
    const ERROR_PIPE_BUSY: i32 = 231;
    let deadline = tokio::time::Instant::now() + Duration::from_secs(2);
    loop {
        match ClientOptions::new().open(path) {
            Ok(client) => return Ok(client),
            Err(e)
                if e.raw_os_error() == Some(ERROR_PIPE_BUSY)
                    && tokio::time::Instant::now() < deadline => {}
            Err(e) => return Err(e),
        }
        tokio::time::sleep(Duration::from_millis(20)).await;
    }
}

#[cfg(unix)]
async fn connect_pipe(name: &str) -> anyhow::Result<Channel> {
    use hyper_util::rt::TokioIo;
    use tonic::transport::Uri;

    let path = mb_server::pipe_path(name);
    let connector_path = path.clone();
    let channel = Endpoint::from_static("http://modbridge.sock")
        .connect_with_connector(tower::service_fn(move |_: Uri| {
            let path = connector_path.clone();
            async move {
                let stream = tokio::net::UnixStream::connect(path).await?;
                Ok::<_, std::io::Error>(TokioIo::new(stream))
            }
        }))
        .await
        .with_context(|| format!("não foi possível conectar ao socket {path}"))?;
    Ok(channel)
}

#[cfg(not(any(windows, unix)))]
async fn connect_pipe(name: &str) -> anyhow::Result<Channel> {
    bail!("pipe local não suportado nesta plataforma: {name}")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_targets() {
        assert_eq!(
            ControlTarget::parse("pipe://modbridge-control").expect("pipe"),
            ControlTarget::Pipe("modbridge-control".into())
        );
        assert_eq!(
            ControlTarget::parse(" tcp://127.0.0.1:47900 ").expect("tcp"),
            ControlTarget::Tcp("127.0.0.1:47900".into())
        );
        assert!(ControlTarget::parse("http://x").is_err());
        assert!(ControlTarget::parse("pipe://").is_err());
        assert_eq!(
            ControlTarget::Tcp("h:1".into()).to_string(),
            "tcp://h:1"
        );
    }
}
