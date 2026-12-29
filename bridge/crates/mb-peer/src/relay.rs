//! A reserva: um servidor que repassa os pacotes quando os dois computadores não se alcançam. Ele só vê o que o QUIC já cifrou.
//!
//! Pacotes, com números em big-endian: `01` ENTRAR = cookie(8) contador(8) bilhete(16) mac(16); `02` DESAFIO = cookie(8);
//! `03` DENTRO = vaga(1); `04` DADOS = vaga(1) carga(até 1200); `05` FORA = motivo(1).

use std::net::SocketAddr;
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

use ring::hmac;

const ENTER: u8 = 0x01;
const CHALLENGE: u8 = 0x02;
const INSIDE: u8 = 0x03;
const DATA: u8 = 0x04;
const OUT: u8 = 0x05;
/// Motivo do FORA: outro bilhete tomou o lugar deste.
const REPLACED: u8 = 3;

/// Maior carga: o pacote do QUIC neste caminho não passa disto.
pub const MAX_DATA: usize = 1200;
const RENEW: Duration = Duration::from_secs(10);
const RETRY: Duration = Duration::from_secs(1);
/// Sem resposta por este tempo, a vaga já não existe.
const EXPIRES: Duration = Duration::from_secs(30);
/// Tentativas em cada endereço antes de passar ao próximo.
const TRIES: u32 = 4;

/// O que o servidor deu para entrar.
#[derive(Clone)]
pub struct RelayTicket {
    /// `endereço:porta`.
    pub addresses: Vec<String>,
    pub ticket: [u8; 16],
    pub key: [u8; 32],
}

impl std::fmt::Debug for RelayTicket {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("RelayTicket").finish_non_exhaustive() // é uma credencial
    }
}

/// O que um pacote do servidor quis dizer.
#[derive(Debug, PartialEq, Eq)]
pub enum Said<'a> {
    /// Responda com este pacote.
    Answer(Vec<u8>),
    /// Entramos agora.
    Entered,
    /// De outra pessoa da sala.
    Data(u8, &'a [u8]),
    /// Não estamos mais; verdadeiro = peça outro bilhete.
    Gone(bool),
    Nothing,
}

pub struct Relay {
    servers: Vec<SocketAddr>,
    at: usize,
    ticket: [u8; 16],
    key: hmac::Key,
    cookie: [u8; 8],
    counter: u64,
    sent: Option<Instant>,
    tries: u32,
    inside: Option<Instant>,
    gone: bool,
}

impl Relay {
    pub fn new(servers: Vec<SocketAddr>, ticket: &RelayTicket) -> Self {
        Self {
            servers,
            at: 0,
            ticket: ticket.ticket,
            key: hmac::Key::new(hmac::HMAC_SHA256, &ticket.key),
            cookie: [0; 8],
            counter: 0,
            sent: None,
            tries: 0,
            inside: None,
            gone: false,
        }
    }

    pub fn server(&self) -> Option<SocketAddr> {
        self.servers.get(self.at).copied()
    }

    pub fn is_inside(&self) -> bool {
        self.inside.is_some()
    }

    fn enter(&mut self, now: Instant) -> Vec<u8> {
        let clock = SystemTime::now().duration_since(UNIX_EPOCH);
        let clock = clock.map_or(0, |d| d.as_millis() as u64);
        self.counter = clock.max(self.counter + 1);
        self.sent = Some(now);
        self.packet(self.counter)
    }

    fn packet(&self, counter: u64) -> Vec<u8> {
        let mut out = Vec::with_capacity(49);
        out.push(ENTER);
        out.extend_from_slice(&self.cookie);
        out.extend_from_slice(&counter.to_be_bytes());
        out.extend_from_slice(&self.ticket);
        let mac = hmac::sign(&self.key, &out);
        out.extend_from_slice(&mac.as_ref()[..16]);
        out
    }

    /// O pacote da vez, se houver.
    pub fn tick(&mut self, now: Instant) -> Option<(SocketAddr, Vec<u8>)> {
        if self.gone || self.servers.is_empty() {
            return None;
        }
        if self.inside.is_some_and(|t| now - t > EXPIRES) {
            self.inside = None;
        }
        let wait = if self.is_inside() { RENEW } else { RETRY };
        // Dentro e com a renovação sem resposta, insiste mais depressa.
        let late = self.inside.is_some_and(|t| now - t > RENEW + RETRY);
        if self
            .sent
            .is_some_and(|t| now - t < if late { RETRY } else { wait })
        {
            return None;
        }
        if !self.is_inside() {
            self.tries += 1;
            if self.tries > TRIES {
                self.at = (self.at + 1) % self.servers.len();
                (self.tries, self.cookie) = (1, [0; 8]);
            }
        }
        let packet = self.enter(now);
        self.server().map(|to| (to, packet))
    }

    /// Lê um pacote que veio do endereço do servidor.
    pub fn read<'a>(&mut self, raw: &'a [u8], now: Instant) -> Said<'a> {
        match raw {
            [CHALLENGE, cookie @ ..] if cookie.len() == 8 && !self.gone => {
                self.cookie.copy_from_slice(cookie);
                Said::Answer(self.enter(now))
            }
            [INSIDE, _] if !self.gone => {
                self.tries = 0;
                match self.inside.replace(now) {
                    None => Said::Entered,
                    Some(_) => Said::Nothing,
                }
            }
            [DATA, slot, data @ ..] if !data.is_empty() && data.len() <= MAX_DATA => {
                Said::Data(*slot, data)
            }
            [OUT, reason] if !self.gone => {
                (self.gone, self.inside) = (true, None);
                Said::Gone(*reason == REPLACED)
            }
            _ => Said::Nothing,
        }
    }
}

pub fn data(slot: u8, payload: &[u8]) -> Vec<u8> {
    let mut out = Vec::with_capacity(payload.len() + 2);
    out.extend_from_slice(&[DATA, slot]);
    out.extend_from_slice(payload);
    out
}

#[cfg(test)]
pub mod tests {
    use super::*;

    pub fn ticket(slot: u8) -> RelayTicket {
        RelayTicket {
            addresses: vec!["203.0.113.50:3479".into()],
            ticket: [slot; 16],
            key: [slot ^ 0x5A; 32],
        }
    }

    /// O servidor de mentira: quem está em cada vaga.
    #[derive(Default)]
    pub struct Server {
        pub inside: std::collections::HashMap<u8, SocketAddr>,
        pub forwarded: usize,
        counters: std::collections::HashMap<u8, u64>,
    }

    impl Server {
        fn cookie(from: SocketAddr) -> [u8; 8] {
            let mut c = [9; 8];
            c[..2].copy_from_slice(&from.port().to_be_bytes());
            c
        }

        pub fn receive(&mut self, raw: &[u8], from: SocketAddr) -> Option<(SocketAddr, Vec<u8>)> {
            match raw {
                [ENTER, rest @ ..] if rest.len() == 48 => {
                    let slot = rest[16];
                    let key = hmac::Key::new(hmac::HMAC_SHA256, &ticket(slot).key);
                    let mac = hmac::sign(&key, &raw[..33]);
                    if rest[32..] != mac.as_ref()[..16] || rest[16..32] != [slot; 16] {
                        return None;
                    }
                    let counter = u64::from_be_bytes(rest[8..16].try_into().unwrap());
                    if counter <= self.counters.insert(slot, counter).unwrap_or(0) {
                        return None;
                    }
                    if rest[..8] != Self::cookie(from) {
                        let mut out = vec![CHALLENGE];
                        out.extend_from_slice(&Self::cookie(from));
                        return Some((from, out));
                    }
                    self.inside.insert(slot, from);
                    Some((from, vec![INSIDE, slot]))
                }
                [DATA, to, payload @ ..] if payload.len() <= MAX_DATA => {
                    let me = *self.inside.iter().find(|(_, a)| **a == from)?.0;
                    if me != 1 && *to != 1 {
                        return None; // estrela
                    }
                    self.forwarded += 1;
                    Some((*self.inside.get(to)?, data(me, payload)))
                }
                _ => None,
            }
        }
    }

    fn bytes(hex: &str) -> Vec<u8> {
        let digits = (0..hex.len()).step_by(2);
        digits
            .map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap())
            .collect()
    }

    /// Os mesmos pacotes que o servidor confere nos testes dele.
    #[test]
    fn the_packets_are_the_ones_the_server_expects() {
        let ticket = RelayTicket {
            addresses: Vec::new(),
            ticket: std::array::from_fn(|i| i as u8),
            key: std::array::from_fn(|i| i as u8 + 0x20),
        };
        let mut relay = Relay::new(Vec::new(), &ticket);
        assert_eq!(
            relay.packet(1),
            bytes(
                "0100000000000000000000000000000001000102030405060708090a0b0c0d0e0f1c50eeddb9b11aa012ff6e923d4b58d3"
            )
        );
        relay.read(&bytes("02a1b2c3d4e5f60718"), Instant::now());
        assert_eq!(
            relay.packet(1_798_556_400_123),
            bytes(
                "01a1b2c3d4e5f60718000001a2c250b9fb000102030405060708090a0b0c0d0e0f83bf9a2713821546d70c0cbed295efaf"
            )
        );
        assert_eq!(relay.read(&bytes("0302"), Instant::now()), Said::Entered);
        assert_eq!(data(2, &[0xCA, 0xFE]), bytes("0402cafe"));
        let back = bytes("0401cafe");
        assert_eq!(
            relay.read(&back, Instant::now()),
            Said::Data(1, &[0xCA, 0xFE])
        );
        assert_eq!(
            relay.read(&bytes("0502"), Instant::now()),
            Said::Gone(false)
        );
    }

    #[test]
    fn enters_renews_and_tries_the_next_address() {
        let (a, b): (SocketAddr, SocketAddr) = (
            "203.0.113.50:1".parse().unwrap(),
            "203.0.113.51:1".parse().unwrap(),
        );
        let me: SocketAddr = "198.51.100.1:7".parse().unwrap();
        let mut relay = Relay::new(vec![a, b], &ticket(2));
        let mut now = Instant::now();
        for _ in 0..TRIES {
            assert_eq!(relay.tick(now).unwrap().0, a);
            assert!(relay.tick(now).is_none(), "uma por segundo");
            now += RETRY;
        }
        let (to, ask) = relay.tick(now).unwrap();
        assert_eq!((to, ask.len()), (b, 49), "o primeiro não respondeu");

        let mut server = Server::default();
        let (_, challenge) = server.receive(&ask, me).unwrap();
        let Said::Answer(again) = relay.read(&challenge, now) else {
            panic!("devia responder ao desafio");
        };
        assert_eq!(server.receive(&ask, me), None, "contador repetido");
        let (_, inside) = server.receive(&again, me).unwrap();
        assert_eq!(relay.read(&inside, now), Said::Entered);
        assert!(relay.tick(now + RETRY).is_none());
        assert!(relay.tick(now + RENEW).is_some());
        relay.tick(now + EXPIRES + RETRY);
        assert!(!relay.is_inside(), "o servidor calou");

        assert_eq!(relay.read(&[OUT, REPLACED], now), Said::Gone(true));
        assert!(relay.tick(now + EXPIRES * 2).is_none());
        assert_eq!(relay.read(&[DATA, 1], now), Said::Nothing, "vazio");
        assert_eq!(relay.read(&[DATA, 1, 8], now), Said::Data(1, &[8]));
    }
}
