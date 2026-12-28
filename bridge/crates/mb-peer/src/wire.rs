//! O que trafega entre os bridges: mensagens com tamanho na frente, na conexão QUIC. As poses vão em datagramas
//! (`CoopPoseFrame` puro).

use std::collections::HashMap;

use prost::Message;

use crate::PeerError;

/// Maior mensagem da sala (o limite do `Coop.Send` mais o envelope).
pub const MAX_WIRE: usize = 72 * 1024;

#[derive(Clone, PartialEq, Message)]
pub struct Join {
    #[prost(bytes = "vec", tag = "1")]
    pub secret: Vec<u8>,
    #[prost(string, tag = "2")]
    pub name: String,
    #[prost(map = "string, string", tag = "3")]
    pub requirements: HashMap<String, String>,
    /// Voltando depois de uma queda: a senha recebida no Welcome.
    #[prost(bytes = "vec", tag = "4")]
    pub resume: Vec<u8>,
    #[prost(uint32, tag = "5")]
    pub protocol_minor: u32,
    /// Só quer ver a sala: a resposta é um `Card` e a ligação acaba. Dentro do pedido de entrada para que uma versão antiga
    /// responda com o motivo da recusa.
    #[prost(bool, tag = "6")]
    pub peek: bool,
}

#[derive(Clone, PartialEq, Message)]
pub struct Card {
    #[prost(string, tag = "1")]
    pub host_name: String,
    #[prost(uint32, tag = "2")]
    pub players: u32,
    #[prost(uint32, tag = "3")]
    pub max_players: u32,
    #[prost(bytes = "vec", tag = "4")]
    pub rules: Vec<u8>,
}

#[derive(Clone, PartialEq, Message)]
pub struct Welcome {
    #[prost(uint32, tag = "1")]
    pub peer: u32,
    #[prost(bytes = "vec", tag = "2")]
    pub resume: Vec<u8>,
}

#[derive(Clone, PartialEq, Message)]
pub struct Member {
    #[prost(uint32, tag = "1")]
    pub id: u32,
    #[prost(string, tag = "2")]
    pub name: String,
    #[prost(bool, tag = "3")]
    pub ready: bool,
    #[prost(uint32, tag = "4")]
    pub rtt_ms: u32,
    #[prost(double, tag = "5")]
    pub loss: f64,
}

#[derive(Clone, PartialEq, Message)]
pub struct Roster {
    #[prost(message, repeated, tag = "1")]
    pub members: Vec<Member>,
    #[prost(uint32, tag = "2")]
    pub max_players: u32,
}

#[derive(Clone, PartialEq, Message)]
pub struct Payload {
    #[prost(string, tag = "1")]
    pub topic: String,
    #[prost(bytes = "vec", tag = "2")]
    pub data: Vec<u8>,
}

#[derive(Clone, PartialEq, Message)]
pub struct Envelope {
    #[prost(oneof = "Body", tags = "1, 2, 3, 4, 5, 6")]
    pub body: Option<Body>,
}

#[derive(Clone, PartialEq, prost::Oneof)]
pub enum Body {
    #[prost(message, tag = "1")]
    Join(Join),
    #[prost(message, tag = "2")]
    Welcome(Welcome),
    #[prost(message, tag = "3")]
    Roster(Roster),
    #[prost(message, tag = "4")]
    Payload(Payload),
    /// Recusado, expulso ou sala encerrada: o motivo, para mostrar.
    #[prost(string, tag = "5")]
    Bye(String),
    #[prost(message, tag = "6")]
    Card(Card),
}

pub async fn write(out: &mut quinn::SendStream, body: Body) -> Result<(), PeerError> {
    let raw = Envelope { body: Some(body) }.encode_to_vec();
    let len = u32::try_from(raw.len()).map_err(|_| PeerError::TooBig)?;
    out.write_all(&len.to_be_bytes())
        .await
        .map_err(|e| PeerError::Lost(e.to_string()))?;
    out.write_all(&raw)
        .await
        .map_err(|e| PeerError::Lost(e.to_string()))
}

pub async fn read(input: &mut quinn::RecvStream) -> Result<Body, PeerError> {
    let mut len = [0u8; 4];
    input
        .read_exact(&mut len)
        .await
        .map_err(|e| PeerError::Lost(e.to_string()))?;
    let len = u32::from_be_bytes(len) as usize;
    if len > MAX_WIRE {
        return Err(PeerError::TooBig);
    }
    let mut raw = vec![0u8; len];
    input
        .read_exact(&mut raw)
        .await
        .map_err(|e| PeerError::Lost(e.to_string()))?;
    Envelope::decode(raw.as_slice())
        .ok()
        .and_then(|e| e.body)
        .ok_or_else(|| PeerError::Lost("mensagem inválida".into()))
}
