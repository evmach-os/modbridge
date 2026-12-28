//! VRChat simulado (só OSC/UDP), para testes e demonstrações sem o jogo.
//!
//! - Faz o papel da porta de entrada do VRChat (`9000`): recebe o que o bridge manda
//!   (`/input/*`, `/chatbox/*`, `/avatar/parameters/*`) e guarda numa fila ([`recv`],
//!   [`expect`]).
//! - Manda para a porta de recebimento do adaptador (`9001` ou a porta do OSCQuery) o que o
//!   VRChat mandaria: `/avatar/change` e `/avatar/parameters/*` ([`send_avatar_change`],
//!   [`send_parameter`], [`send_avatar`]).
//!
//! Uso típico: `VrchatSimulator::bind()` → passar [`addr`](VrchatSimulator::addr) como
//! `--vrchat-osc-send` (ou `VrchatConfig::osc_send`) → [`set_target`] com a porta de
//! recebimento do adaptador → mandar pacotes; o primeiro pacote abre a sessão `vrchat-<n>`.
//!
//! [`recv`]: VrchatSimulator::recv
//! [`expect`]: VrchatSimulator::expect
//! [`send_avatar_change`]: VrchatSimulator::send_avatar_change
//! [`send_parameter`]: VrchatSimulator::send_parameter
//! [`send_avatar`]: VrchatSimulator::send_avatar
//! [`set_target`]: VrchatSimulator::set_target

use std::io;
use std::net::{Ipv4Addr, SocketAddr};
use std::sync::Arc;
use std::time::Duration;

pub use rosc::{OscMessage, OscType};
use tokio::net::UdpSocket;
use tokio::sync::mpsc;
use tokio::task::JoinHandle;
use tokio::time::Instant;

use crate::osc;

/// VRChat simulado.
#[derive(Debug)]
pub struct VrchatSimulator {
    socket: Arc<UdpSocket>,
    local: SocketAddr,
    target: Option<SocketAddr>,
    rx: mpsc::UnboundedReceiver<OscMessage>,
    task: JoinHandle<()>,
}

impl VrchatSimulator {
    /// Abre o simulador em `127.0.0.1` numa porta livre.
    pub async fn bind() -> io::Result<Self> {
        Self::bind_on(SocketAddr::from((Ipv4Addr::LOCALHOST, 0))).await
    }

    /// Abre o simulador num endereço específico (ex.: `127.0.0.1:9000`, como o jogo).
    pub async fn bind_on(addr: SocketAddr) -> io::Result<Self> {
        let socket = Arc::new(UdpSocket::bind(addr).await?);
        let local = socket.local_addr()?;
        let (tx, rx) = mpsc::unbounded_channel();
        let reader = socket.clone();
        let task = tokio::spawn(async move {
            let mut buf = vec![0u8; 65_536];
            loop {
                match reader.recv_from(&mut buf).await {
                    Ok((n, _from)) => {
                        if let Ok(messages) = osc::decode(&buf[..n]) {
                            for m in messages {
                                if tx.send(m).is_err() {
                                    return;
                                }
                            }
                        }
                    }
                    // No Windows, um ICMP "porta inalcançável" aparece como erro no próximo
                    // recv; só seguimos em frente.
                    Err(_) => tokio::time::sleep(Duration::from_millis(5)).await,
                }
            }
        });
        Ok(Self {
            socket,
            local,
            target: None,
            rx,
            task,
        })
    }

    /// Onde o simulador recebe (o "9000" do VRChat): use como destino do adaptador.
    pub fn addr(&self) -> SocketAddr {
        self.local
    }

    /// Porta de recebimento do adaptador (para onde o simulador manda os dados do avatar).
    pub fn set_target(&mut self, adapter_listen: SocketAddr) {
        self.target = Some(adapter_listen);
    }

    /// Manda uma mensagem OSC ao adaptador.
    pub async fn send(&self, addr: &str, args: Vec<OscType>) -> io::Result<()> {
        let target = self.target.ok_or_else(|| {
            io::Error::new(
                io::ErrorKind::NotConnected,
                "VrchatSimulator: chame set_target com a porta do adaptador",
            )
        })?;
        let bytes = osc::encode(&osc::message(addr, args))
            .map_err(|e| io::Error::new(io::ErrorKind::InvalidData, e))?;
        self.socket.send_to(&bytes, target).await.map(|_| ())
    }

    /// `/avatar/change <id>`.
    pub async fn send_avatar_change(&self, avatar_id: &str) -> io::Result<()> {
        self.send(
            "/avatar/change",
            vec![OscType::String(avatar_id.to_string())],
        )
        .await
    }

    /// `/avatar/parameters/<nome> <valor>`.
    pub async fn send_parameter(&self, name: &str, value: OscType) -> io::Result<()> {
        self.send(&format!("/avatar/parameters/{name}"), vec![value])
            .await
    }

    /// Troca de avatar seguida dos valores de todos os parâmetros (como o VRChat faz).
    pub async fn send_avatar(&self, avatar_id: &str, params: &[(&str, OscType)]) -> io::Result<()> {
        self.send_avatar_change(avatar_id).await?;
        for (name, value) in params {
            self.send_parameter(name, value.clone()).await?;
        }
        Ok(())
    }

    /// Próxima mensagem recebida do bridge (ou `None` no prazo).
    pub async fn recv(&mut self, timeout: Duration) -> Option<OscMessage> {
        tokio::time::timeout(timeout, self.rx.recv())
            .await
            .ok()
            .flatten()
    }

    /// Primeira mensagem com este endereço no prazo (as outras são descartadas).
    pub async fn expect(&mut self, addr: &str, timeout: Duration) -> Option<OscMessage> {
        self.expect_with(addr, |_| true, timeout).await
    }

    /// Primeira mensagem com este endereço e este primeiro argumento no prazo.
    pub async fn expect_value(
        &mut self,
        addr: &str,
        value: &OscType,
        timeout: Duration,
    ) -> Option<OscMessage> {
        self.expect_with(addr, |m| m.args.first() == Some(value), timeout)
            .await
    }

    /// Primeira mensagem com este endereço que satisfaz `pred` no prazo.
    pub async fn expect_with(
        &mut self,
        addr: &str,
        pred: impl Fn(&OscMessage) -> bool,
        timeout: Duration,
    ) -> Option<OscMessage> {
        let deadline = Instant::now() + timeout;
        loop {
            let remaining = deadline.saturating_duration_since(Instant::now());
            if remaining.is_zero() {
                return None;
            }
            match tokio::time::timeout(remaining, self.rx.recv()).await {
                Ok(Some(m)) => {
                    if m.addr == addr && pred(&m) {
                        return Some(m);
                    }
                }
                Ok(None) | Err(_) => return None,
            }
        }
    }

    /// Tudo o que já chegou (sem esperar).
    pub fn drain(&mut self) -> Vec<OscMessage> {
        let mut out = Vec::new();
        while let Ok(m) = self.rx.try_recv() {
            out.push(m);
        }
        out
    }
}

impl Drop for VrchatSimulator {
    fn drop(&mut self) {
        self.task.abort();
    }
}
