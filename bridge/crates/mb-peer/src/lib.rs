//! A sala de co-op entre computadores (CONTRACTS §26). Uma porta UDP, aberta só enquanto a sala existe; QUIC cifrado; entra
//! quem tem o convite **e** foi aprovado pelo host.
//!
//! Esta crate não conhece jogo nem regra: leva poses (sem garantia) e mensagens opacas (com garantia, em ordem). O host é
//! o centro: um convidado só fala com ele, e é ele que repassa.

#[cfg(test)]
mod fake_net;
mod invite;
mod pace;
mod pose;
mod reach;
mod relay;
mod room;
mod rough;
mod stun;
mod switch;
mod tls;
mod watch;
mod wire;

pub use invite::Invite;
pub use reach::ReachOptions;
pub use relay::RelayTicket;
pub use room::{AttachOptions, HostOptions, INCOMPLETE, JoinOptions, Meeting, PeerHub, Traffic};
pub use rough::Rough;

/// Porta UDP padrão.
pub const DEFAULT_PORT: u16 = 47810;
/// Maior mensagem do `Coop.Send`.
pub const MAX_MESSAGE: usize = 64 * 1024;
/// Quantos cabem numa sala, contando o host (docs/benchmarks/2026-12-26-coop-8-pessoas.md).
pub const MAX_PLAYERS: u32 = 8;
/// Maior descrição da sala (`Coop.Describe`).
pub const MAX_RULES: usize = 4 * 1024;

/// Falhas da sala, com texto para mostrar.
#[derive(Debug, Clone, thiserror::Error)]
pub enum PeerError {
    /// Convite ilegível.
    #[error("o convite está incompleto ou errado: copie de novo, inteiro")]
    BadInvite,
    /// Já existe uma sala.
    #[error("já existe uma sala aberta neste computador: saia dela antes")]
    Busy,
    /// Sem sala.
    #[error("nenhuma sala aberta")]
    NoRoom,
    /// Só o host pode.
    #[error("só o host da sala pode fazer isso")]
    NotHost,
    /// Participante desconhecido.
    #[error("o participante {0} não está na sala")]
    UnknownPeer(u32),
    /// Porta ocupada etc.
    #[error("não foi possível abrir a porta UDP {0}: {1}")]
    Port(u16, String),
    /// Endereço do convite inalcançável.
    #[error(
        "não consegui falar com o host deste convite: confira se os dois estão na mesma VPN e se o firewall dele libera o ModBridge"
    )]
    Unreachable,
    /// Os dois computadores não se acharam pelo sinal.
    #[error("não consegui ligar os dois computadores ({0})")]
    NoPath(String),
    /// O host recusou.
    #[error("{0}")]
    Refused(String),
    /// Mensagem grande demais.
    #[error("mensagem grande demais (o máximo é 64 KiB)")]
    TooBig,
    /// A ligação caiu.
    #[error("a ligação caiu: {0}")]
    Lost(String),
    /// Falha interna.
    #[error("falha interna da sala: {0}")]
    Internal(String),
}

fn random<const N: usize>() -> Result<[u8; N], PeerError> {
    let mut out = [0u8; N];
    ring::rand::SecureRandom::fill(&ring::rand::SystemRandom::new(), &mut out)
        .map_err(|_| PeerError::Internal("sem gerador aleatório".into()))?;
    Ok(out)
}

fn same(a: &[u8], b: &[u8]) -> bool {
    // Tempo constante: o tempo da resposta não conta quantos bytes do segredo acertaram.
    a.len() == b.len() && a.iter().zip(b).fold(0u8, |acc, (x, y)| acc | (x ^ y)) == 0
}

/// Endereços IPv4 deste computador que servem num convite, os de VPN primeiro, como (nome da placa, endereço).
pub fn addresses() -> Vec<(String, String)> {
    let mut list: Vec<(u8, String, String)> = if_addrs::get_if_addrs()
        .unwrap_or_default()
        .into_iter()
        .filter(|i| !i.is_loopback())
        .filter_map(|i| match i.ip() {
            std::net::IpAddr::V4(ip) if !ip.is_link_local() => {
                let name = i.name.to_lowercase();
                // Radmin usa 26.0.0.0/8 e Hamachi 25.0.0.0/8, mesmo quando o nome da placa não ajuda.
                let (rank, label) = if ip.octets()[0] == 26 || name.contains("radmin") {
                    (0, "Radmin VPN".to_string())
                } else if ip.octets()[0] == 25 || name.contains("hamachi") {
                    (0, "Hamachi".to_string())
                } else if ip.is_private() {
                    (1, "rede local".to_string())
                } else {
                    (2, i.name.clone())
                };
                Some((rank, label, ip.to_string()))
            }
            _ => None,
        })
        .collect();
    list.sort();
    list.into_iter().map(|(_, n, a)| (n, a)).collect()
}
