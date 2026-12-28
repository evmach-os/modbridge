//! OSC: codificação/decodificação (`rosc`), envio por UDP e conversão entre `OscType` e o
//! [`Value`] do protocolo.

use std::net::{Ipv4Addr, Ipv6Addr, SocketAddr};

use mb_proto::v1::Value;
use mb_proto::v1::value::Kind;
use rosc::{OscMessage, OscPacket, OscType};
use tokio::net::UdpSocket;
use tracing::trace;

/// Prefixo dos parâmetros do avatar.
pub(crate) const AVATAR_PARAMETERS_PREFIX: &str = "/avatar/parameters/";
/// Troca de avatar (argumento: id do avatar).
pub(crate) const AVATAR_CHANGE: &str = "/avatar/change";
/// Andar para frente (+1) / para trás (-1).
pub(crate) const INPUT_VERTICAL: &str = "/input/Vertical";
/// Andar para a direita (+1) / esquerda (-1).
pub(crate) const INPUT_HORIZONTAL: &str = "/input/Horizontal";
/// Correr (botão, int 1/0).
pub(crate) const INPUT_RUN: &str = "/input/Run";
/// Girar para a direita (+1) / esquerda (-1).
pub(crate) const INPUT_LOOK_HORIZONTAL: &str = "/input/LookHorizontal";
/// Pular (botão, int 1/0).
pub(crate) const INPUT_JUMP: &str = "/input/Jump";
/// Usar com a mão direita (botão).
pub(crate) const INPUT_USE_RIGHT: &str = "/input/UseRight";
/// Usar com a mão esquerda (botão).
pub(crate) const INPUT_USE_LEFT: &str = "/input/UseLeft";
/// Chatbox: `s` texto, `b` enviar já (sem abrir o teclado), `b` tocar o som de notificação.
pub(crate) const CHATBOX_INPUT: &str = "/chatbox/input";

/// Tipo de um parâmetro de avatar no OSC do VRChat.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum ParamKind {
    /// `T`/`F`.
    Bool,
    /// `i` (0–255 no VRChat).
    Int,
    /// `f` (-1..1 nos parâmetros sincronizados).
    Float,
}

impl ParamKind {
    /// Tipo a partir da string de tipo do OSCQuery (`"T"`, `"F"`, `"i"`, `"f"`).
    pub(crate) fn from_type_tag(tag: &str) -> Option<Self> {
        match tag.trim() {
            "T" | "F" => Some(ParamKind::Bool),
            "i" => Some(ParamKind::Int),
            "f" => Some(ParamKind::Float),
            _ => None,
        }
    }

    /// Tipo a partir do valor do protocolo (`bool`, `int`, `double`).
    pub(crate) fn from_value(value: &Value) -> Option<Self> {
        match value.kind.as_ref()? {
            Kind::BoolValue(_) => Some(ParamKind::Bool),
            Kind::IntValue(_) => Some(ParamKind::Int),
            Kind::DoubleValue(_) => Some(ParamKind::Float),
            _ => None,
        }
    }

    /// Nome para mensagens.
    pub(crate) fn name(self) -> &'static str {
        match self {
            ParamKind::Bool => "bool",
            ParamKind::Int => "int",
            ParamKind::Float => "float",
        }
    }
}

/// Monta um pacote com uma mensagem.
pub(crate) fn message(addr: &str, args: Vec<OscType>) -> OscPacket {
    OscPacket::Message(OscMessage {
        addr: addr.to_string(),
        args,
    })
}

/// Codifica um pacote.
pub(crate) fn encode(packet: &OscPacket) -> Result<Vec<u8>, String> {
    rosc::encoder::encode(packet).map_err(|e| e.to_string())
}

/// Decodifica um datagrama e achata os bundles numa lista de mensagens.
pub(crate) fn decode(datagram: &[u8]) -> Result<Vec<OscMessage>, String> {
    let (_rest, packet) = rosc::decoder::decode_udp(datagram).map_err(|e| e.to_string())?;
    let mut out = Vec::new();
    flatten(packet, &mut out);
    Ok(out)
}

fn flatten(packet: OscPacket, out: &mut Vec<OscMessage>) {
    match packet {
        OscPacket::Message(m) => out.push(m),
        OscPacket::Bundle(b) => {
            for p in b.content {
                flatten(p, out);
            }
        }
    }
}

/// Converte o primeiro argumento de uma mensagem do VRChat num [`Value`] (com o tipo OSC).
pub(crate) fn osc_to_value(arg: &OscType) -> Option<(Value, ParamKind)> {
    match arg {
        OscType::Bool(b) => Some((Value::bool(*b), ParamKind::Bool)),
        OscType::Int(i) => Some((Value::int(i64::from(*i)), ParamKind::Int)),
        OscType::Long(i) => Some((Value::int(*i), ParamKind::Int)),
        OscType::Float(f) => Some((Value::double(f64::from(*f)), ParamKind::Float)),
        OscType::Double(d) => Some((Value::double(f64::from(*d as f32)), ParamKind::Float)),
        _ => None,
    }
}

/// Converte um [`Value`] para o tipo OSC do parâmetro. Sem tipo conhecido, usa o tipo do valor
/// (`bool` → `T/F`, `int` → `i`, `double` → `f`). Devolve também o valor normalizado (como o
/// VRChat o devolveria: `float` em precisão simples) e o tipo usado.
pub(crate) fn value_to_osc(
    value: &Value,
    known: Option<ParamKind>,
) -> Result<(OscType, Value, ParamKind), String> {
    let kind = match known {
        Some(k) => k,
        None => ParamKind::from_value(value)
            .ok_or_else(|| "tipo não suportado (use bool, int ou double)".to_string())?,
    };
    match kind {
        ParamKind::Bool => {
            let b = match value.kind.as_ref() {
                Some(Kind::BoolValue(b)) => *b,
                Some(Kind::IntValue(0)) => false,
                Some(Kind::IntValue(1)) => true,
                Some(Kind::DoubleValue(d)) if *d == 0.0 => false,
                Some(Kind::DoubleValue(d)) if *d == 1.0 => true,
                _ => return Err("esperado bool (ou 0/1)".to_string()),
            };
            Ok((OscType::Bool(b), Value::bool(b), ParamKind::Bool))
        }
        ParamKind::Int => {
            let i = match value.kind.as_ref() {
                Some(Kind::BoolValue(b)) => i64::from(*b),
                _ => value.as_i64().ok_or_else(|| {
                    "esperado int (real sem parte fracionária é aceito)".to_string()
                })?,
            };
            let i = i32::try_from(i).map_err(|_| format!("int fora do intervalo: {i}"))?;
            Ok((OscType::Int(i), Value::int(i64::from(i)), ParamKind::Int))
        }
        ParamKind::Float => {
            let f = match value.kind.as_ref() {
                Some(Kind::BoolValue(b)) => {
                    if *b {
                        1.0
                    } else {
                        0.0
                    }
                }
                _ => value
                    .as_f64()
                    .ok_or_else(|| "esperado float (double ou int)".to_string())?,
            };
            if !f.is_finite() {
                return Err("float não finito".to_string());
            }
            let single = f as f32;
            Ok((
                OscType::Float(single),
                Value::double(f64::from(single)),
                ParamKind::Float,
            ))
        }
    }
}

/// Envia OSC por UDP para um destino fixo.
#[derive(Debug)]
pub(crate) struct OscSender {
    socket: UdpSocket,
    target: SocketAddr,
}

impl OscSender {
    /// Abre o socket de envio (porta escolhida pelo sistema, na família do destino).
    pub(crate) async fn bind(target: SocketAddr) -> std::io::Result<Self> {
        let local = if target.ip().is_loopback() {
            // Só neste computador: não abre nada para a rede, e o firewall não pergunta.
            SocketAddr::new(target.ip(), 0)
        } else if target.is_ipv4() {
            SocketAddr::from((Ipv4Addr::UNSPECIFIED, 0))
        } else {
            SocketAddr::from((Ipv6Addr::UNSPECIFIED, 0))
        };
        let socket = UdpSocket::bind(local).await?;
        Ok(Self { socket, target })
    }

    /// Destino.
    pub(crate) fn target(&self) -> SocketAddr {
        self.target
    }

    /// Envia uma mensagem.
    pub(crate) async fn send(&self, addr: &str, args: Vec<OscType>) -> std::io::Result<()> {
        let packet = message(addr, args);
        let bytes = encode(&packet)
            .map_err(|e| std::io::Error::new(std::io::ErrorKind::InvalidInput, e))?;
        trace!(dest = %self.target, packet = ?packet, "OSC → VRChat");
        self.socket.send_to(&bytes, self.target).await.map(|_| ())
    }
}
