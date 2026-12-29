//! Como dois computadores se acham sem VPN nem porta aberta: cada um descobre como é visto de fora (STUN), conta ao outro por um
//! canal de fora (o sinal, que esta crate só cifra e entrega a quem a usa) e os dois mandam pacotes um ao outro ao mesmo tempo, o que
//! abre passagem na maioria dos roteadores. Quando não abre, vai pelo relé. O QUIC não vê nada disto: para ele cada pessoa tem um
//! endereço só ([`place`]), e trocar de caminho não derruba a ligação.
//!
//! Aqui não há rede nem relógio: entram pacotes e instantes, saem pacotes. Quem liga isto aos soquetes é o `switch.rs`.

use std::collections::{BTreeMap, VecDeque};
use std::net::{IpAddr, Ipv4Addr, SocketAddr};
use std::time::{Duration, Instant};

use prost::Message;
use ring::{aead, hmac};

use crate::PeerError;
use crate::relay::{Relay, RelayTicket, Said};
use crate::stun;

/// Um pacote para mandar.
pub type Packet = (SocketAddr, Vec<u8>);

const PROBE: u8 = 0x10;
const PING: u8 = 1;
const PONG: u8 = 2;
const PROBE_LEN: usize = 28;

const HURRY: Duration = Duration::from_secs(10);
const PUNCH: Duration = Duration::from_millis(200);
const KEEP: Duration = Duration::from_millis(400);
const LOOK: Duration = Duration::from_secs(5);
/// Sem resposta por este tempo, o caminho direto não serve mais.
const SILENT: Duration = Duration::from_secs(2);
const STUN_RETRY: Duration = Duration::from_millis(500);
/// Menos que a memória dos roteadores (30 s nos piores): a porta aberta não pode fechar.
const STUN_KEEP: Duration = Duration::from_secs(20);
const TELL: Duration = Duration::from_secs(3);
const TELL_TRIES: u32 = 8;
const MAX_ADDRESSES: usize = 8;
/// Os que o outro contou mais os de onde os pacotes dele chegaram.
const MAX_CANDIDATES: usize = 12;

/// Os servidores que ajudam os dois a se achar.
#[derive(Debug, Clone, Default)]
pub struct ReachOptions {
    /// Servidores STUN, `endereço:porta`.
    pub stun: Vec<String>,
    pub relay: Option<RelayTicket>,
    /// Nunca direto: os outros não veem o endereço deste computador.
    pub relay_only: bool,
}

/// Por onde se fala com alguém.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Path {
    None,
    Direct,
    Relay,
}

/// O que contar a quem usa a sala.
#[derive(Debug, PartialEq, Eq)]
pub enum Event {
    /// Leve estes bytes à pessoa desta vaga.
    Signal(u8, Vec<u8>),
    /// O bilhete do relé não vale mais: peça outro.
    RelayLost,
}

#[derive(Clone, PartialEq, Message)]
struct Signal {
    #[prost(uint32, tag = "1")]
    seq: u32,
    /// O último sinal do outro que chegou aqui.
    #[prost(uint32, tag = "2")]
    ack: u32,
    /// A metade daqui da chave das sondas: nem os outros convidados a conhecem.
    #[prost(bytes = "vec", tag = "3")]
    nonce: Vec<u8>,
    /// IPv4 em 6 bytes, IPv6 em 18.
    #[prost(bytes = "vec", repeated, tag = "4")]
    addresses: Vec<Vec<u8>>,
    /// Só do host: a impressão do certificado dele.
    #[prost(bytes = "vec", tag = "5")]
    fingerprint: Vec<u8>,
}

struct Stun {
    server: SocketAddr,
    id: stun::Id,
    asked: Option<Instant>,
    seen: Option<SocketAddr>,
}

struct Candidate {
    address: SocketAddr,
    pinged: Option<Instant>,
    /// Uma sonda dele já veio daqui. Vem antes do `heard`: ele pode começar a falar assim que a resposta daqui chega lá.
    proved: bool,
    heard: Option<Instant>,
    rtt: Duration,
}

struct Peer {
    mine: [u8; 16],
    theirs: Vec<u8>,
    probes: Option<hmac::Key>,
    fingerprint: Vec<u8>,
    candidates: Vec<Candidate>,
    direct: Option<SocketAddr>,
    /// Até quando insistir depressa.
    hurry: Instant,
    pings: VecDeque<(u64, SocketAddr, Instant)>,
    seq: u32,
    acked: u32,
    their_seq: u32,
    told: Option<Instant>,
    tries: u32,
    was: Path,
}

pub struct Reach {
    me: u8,
    secret: [u8; 16],
    /// Só no host.
    fingerprint: Vec<u8>,
    /// Sala só deste computador (testes e medição).
    loopback: bool,
    relay_only: bool,
    locals: Vec<SocketAddr>,
    stun: Vec<Stun>,
    relay: Option<Relay>,
    peers: BTreeMap<u8, Peer>,
    pub packets: Vec<Packet>,
    pub events: Vec<Event>,
}

/// O endereço de alguém para o QUIC: da faixa 240.0.0.0/4, que não existe na internet.
pub fn place(slot: u8) -> SocketAddr {
    SocketAddr::from((Ipv4Addr::new(240, 77, 66, slot), 1))
}

/// A vaga de um endereço feito por [`place`].
pub fn slot_of(address: SocketAddr) -> Option<u8> {
    match address.ip().to_canonical() {
        IpAddr::V4(ip) if ip.octets()[..3] == [240, 77, 66] => Some(ip.octets()[3]),
        _ => None,
    }
}

fn canonical(a: SocketAddr) -> SocketAddr {
    SocketAddr::new(a.ip().to_canonical(), a.port())
}

fn pack(a: SocketAddr) -> Vec<u8> {
    let mut out = match a.ip() {
        IpAddr::V4(ip) => ip.octets().to_vec(),
        IpAddr::V6(ip) => ip.octets().to_vec(),
    };
    out.extend_from_slice(&a.port().to_be_bytes());
    out
}

fn unpack(raw: &[u8]) -> Option<SocketAddr> {
    let (ip, port) = raw.split_at_checked(raw.len().checked_sub(2)?)?;
    let ip = match ip.len() {
        4 => IpAddr::from(<[u8; 4]>::try_from(ip).ok()?),
        16 => IpAddr::from(<[u8; 16]>::try_from(ip).ok()?),
        _ => return None,
    };
    Some(SocketAddr::new(ip, u16::from_be_bytes([port[0], port[1]])))
}

impl Reach {
    pub fn new(me: u8, secret: [u8; 16], fingerprint: Vec<u8>, loopback: bool) -> Self {
        Self {
            me,
            secret,
            fingerprint,
            loopback,
            relay_only: false,
            locals: Vec::new(),
            stun: Vec::new(),
            relay: None,
            peers: BTreeMap::new(),
            packets: Vec::new(),
            events: Vec::new(),
        }
    }

    /// `stun` e o endereço do relé já resolvidos; `locals` = os endereços deste computador na rede dele.
    pub fn configure(
        &mut self,
        stun: Vec<SocketAddr>,
        relay: Option<Relay>,
        relay_only: bool,
        locals: Vec<SocketAddr>,
        now: Instant,
    ) {
        self.stun = stun
            .into_iter()
            .take(4)
            .map(|server| Stun {
                server: canonical(server),
                id: [0; 12],
                asked: None,
                seen: None,
            })
            .collect();
        (self.relay, self.relay_only, self.locals) = (relay, relay_only, locals);
        self.retell(now);
    }

    /// Espera sinais desta vaga (ou, com `false`, esquece quem estava nela).
    pub fn expect(&mut self, slot: u8, yes: bool, now: Instant) -> Result<(), PeerError> {
        if !yes {
            self.peers.remove(&slot);
        } else if !self.peers.contains_key(&slot) {
            let peer = Peer::new(crate::random()?, now);
            self.peers.insert(slot, peer);
        }
        Ok(())
    }

    pub fn path(&self, slot: u8, now: Instant) -> Path {
        let Some(peer) = self.peers.get(&slot) else {
            return Path::None;
        };
        let relay = self.relay.as_ref().is_some_and(Relay::is_inside);
        match peer.direct {
            // Sem reserva, um caminho calado ainda é melhor que nenhum.
            Some(d) if !relay || peer.alive(d, now) => Path::Direct,
            _ if relay => Path::Relay,
            _ => Path::None,
        }
    }

    /// Onde entregar um pacote do QUIC, e a vaga se for pelo relé.
    pub fn target(&self, slot: u8, now: Instant) -> Option<(SocketAddr, Option<u8>)> {
        match self.path(slot, now) {
            Path::None => None,
            Path::Direct => self.peers.get(&slot)?.direct.map(|d| (d, None)),
            Path::Relay => self.relay.as_ref()?.server().map(|s| (s, Some(slot))),
        }
    }

    /// De quem é um pacote do QUIC que veio deste endereço; só vale se uma sonda dele já o provou.
    pub fn owner(&self, from: SocketAddr) -> Option<u8> {
        let from = canonical(from);
        let known = |p: &Peer| {
            let mut c = p.candidates.iter();
            c.any(|c| c.address == from && c.proved)
        };
        self.peers.iter().find(|(_, p)| known(p)).map(|(s, _)| *s)
    }

    /// A impressão do certificado do host, que veio dentro do sinal cifrado.
    pub fn fingerprint_of(&self, slot: u8) -> Option<[u8; 32]> {
        self.peers
            .get(&slot)?
            .fingerprint
            .as_slice()
            .try_into()
            .ok()
    }

    /// O que se sabe deste lado, para o log e o texto do erro. Sem endereço nenhum.
    pub fn progress(&self) -> String {
        let yes = |b: bool| if b { "sim" } else { "não" };
        let relay = match &self.relay {
            None => "sem",
            Some(r) if r.is_inside() => "dentro",
            Some(_) => "não respondeu",
        };
        format!(
            "endereço visto de fora: IPv4 {}, IPv6 {}; sinal do outro lado: {}; servidor de passagem: {relay}",
            yes(self
                .stun
                .iter()
                .any(|s| s.seen.is_some_and(|a| a.is_ipv4()))),
            yes(self
                .stun
                .iter()
                .any(|s| s.seen.is_some_and(|a| a.is_ipv6()))),
            yes(self.peers.values().any(|p| p.probes.is_some())),
        )
    }

    // ---------------------------------------------------------------- o sinal

    fn seal_key(&self) -> Option<aead::LessSafeKey> {
        let key = hmac::sign(
            &hmac::Key::new(hmac::HMAC_SHA256, &self.secret),
            b"modbridge sinal 1",
        );
        let key = aead::UnboundKey::new(&aead::CHACHA20_POLY1305, key.as_ref()).ok()?;
        Some(aead::LessSafeKey::new(key))
    }

    fn addresses(&self) -> Vec<SocketAddr> {
        if self.relay_only {
            return Vec::new();
        }
        let mut list: Vec<SocketAddr> = self.stun.iter().filter_map(|s| s.seen).collect();
        list.extend(&self.locals);
        let mut unique = Vec::new();
        for a in list {
            if !unique.contains(&a) {
                unique.push(a);
            }
        }
        unique.truncate(MAX_ADDRESSES);
        unique
    }

    fn tell(&mut self, slot: u8, now: Instant) {
        let addresses = self.addresses();
        let Some(key) = self.seal_key() else { return };
        let Some(peer) = self.peers.get_mut(&slot) else {
            return;
        };
        (peer.told, peer.tries) = (Some(now), peer.tries + 1);
        let mut raw = Signal {
            seq: peer.seq,
            ack: peer.their_seq,
            nonce: peer.mine.to_vec(),
            addresses: addresses.into_iter().map(pack).collect(),
            fingerprint: self.fingerprint.clone(),
        }
        .encode_to_vec();
        let Ok(nonce) = crate::random::<12>() else {
            return;
        };
        let aad = aead::Aad::from([self.me, slot]);
        let sealing = aead::Nonce::assume_unique_for_key(nonce);
        if key.seal_in_place_append_tag(sealing, aad, &mut raw).is_ok() {
            let mut out = nonce.to_vec();
            out.append(&mut raw);
            self.events.push(Event::Signal(slot, out));
        }
    }

    // Algo mudou deste lado: todos precisam saber.
    fn retell(&mut self, now: Instant) {
        for peer in self.peers.values_mut() {
            peer.seq += 1;
            (peer.told, peer.tries) = (None, 0);
            peer.hurry = now + HURRY;
        }
    }

    /// Lê um sinal. Falso = não é desta sala, ou é velho.
    pub fn signal(&mut self, slot: u8, raw: &[u8], now: Instant) -> bool {
        let Some((nonce, sealed)) = raw.split_at_checked(12) else {
            return false;
        };
        let (Some(key), Ok(nonce)) = (
            self.seal_key(),
            aead::Nonce::try_assume_unique_for_key(nonce),
        ) else {
            return false;
        };
        let mut sealed = sealed.to_vec();
        let aad = aead::Aad::from([slot, self.me]);
        let Some(signal) = key
            .open_in_place(nonce, aad, &mut sealed)
            .ok()
            .and_then(|raw| Signal::decode(&*raw).ok())
            .filter(|s| s.nonce.len() == 16)
        else {
            return false;
        };
        let (secret, me, loopback) = (self.secret, self.me, self.loopback);
        let Some(peer) = self.peers.get_mut(&slot) else {
            return false;
        };
        if peer.theirs != signal.nonce {
            // Primeiro sinal, ou ele recomeçou: a chave das sondas é outra.
            let (host, guest) = if me < slot {
                (peer.mine.as_slice(), signal.nonce.as_slice())
            } else {
                (signal.nonce.as_slice(), peer.mine.as_slice())
            };
            let mut mix = hmac::Context::with_key(&hmac::Key::new(hmac::HMAC_SHA256, &secret));
            mix.update(b"modbridge sonda 1");
            mix.update(host);
            mix.update(guest);
            peer.probes = Some(hmac::Key::new(hmac::HMAC_SHA256, mix.sign().as_ref()));
            peer.theirs = signal.nonce;
            peer.candidates.clear();
            peer.pings.clear();
            (peer.direct, peer.their_seq) = (None, 0);
        } else if signal.seq < peer.their_seq {
            return false;
        }
        peer.acked = peer.acked.max(signal.ack);
        if signal.seq > peer.their_seq {
            peer.their_seq = signal.seq;
            peer.hurry = now + HURRY;
            peer.fingerprint = signal.fingerprint;
            for address in signal.addresses.iter().take(MAX_ADDRESSES) {
                if let Some(a) = unpack(address).filter(|a| usable(a, loopback)) {
                    peer.add(a);
                }
            }
            // Ele precisa saber que chegou; se o daqui ainda não saiu, vai junto.
            (peer.told, peer.tries) = (None, 0);
            self.tell(slot, now);
        }
        true
    }

    // ---------------------------------------------------------------- os pacotes

    fn probe(key: &hmac::Key, kind: u8, me: u8, to: u8, id: [u8; 8]) -> Vec<u8> {
        let mut out = vec![PROBE, b'M', kind, me];
        out.extend_from_slice(&id);
        let mut mac = hmac::Context::with_key(key);
        mac.update(&out);
        mac.update(&[to]);
        out.extend_from_slice(&mac.sign().as_ref()[..16]);
        out
    }

    /// O pacote é da sala, e não do QUIC? O QUIC sempre tem este bit ligado (a sala não deixa que ele o embaralhe).
    pub fn is_ours(raw: &[u8]) -> bool {
        raw.first().is_none_or(|b| b & 0x40 == 0)
    }

    /// Lê um pacote. Devolve o do QUIC que veio dentro de um do relé, e de quem.
    pub fn receive<'a>(
        &mut self,
        from: SocketAddr,
        raw: &'a [u8],
        now: Instant,
    ) -> Option<(u8, &'a [u8])> {
        let from = canonical(from);
        if let Some(relay) = self.relay.as_mut().filter(|r| r.server() == Some(from)) {
            match relay.read(raw, now) {
                Said::Answer(packet) => self.packets.push((from, packet)),
                Said::Data(slot, data) if self.peers.contains_key(&slot) => {
                    return Some((slot, data));
                }
                Said::Gone(true) => self.events.push(Event::RelayLost),
                _ => {}
            }
        }
        if raw.first() == Some(&PROBE) {
            self.probed(from, raw, now);
        } else if let Some((id, seen)) = stun::read(raw) {
            self.seen(from, id, seen, now);
        }
        None
    }

    fn seen(&mut self, from: SocketAddr, id: stun::Id, seen: SocketAddr, now: Instant) {
        let mine = |s: &&mut Stun| s.server == from && s.id == id && s.asked.is_some();
        let Some(stun) = self.stun.iter_mut().find(mine) else {
            return;
        };
        let seen = canonical(seen);
        if stun.seen.replace(seen) != Some(seen) {
            self.retell(now);
        }
    }

    fn probed(&mut self, from: SocketAddr, raw: &[u8], now: Instant) {
        let (me, relay_only) = (self.me, self.relay_only);
        if raw.len() != PROBE_LEN || relay_only {
            return;
        }
        let slot = raw[3];
        let Some(peer) = self.peers.get_mut(&slot) else {
            return;
        };
        let Some(key) = peer.probes.clone() else {
            return;
        };
        let id: [u8; 8] = raw[4..12].try_into().unwrap_or_default();
        if !crate::same(raw, &Self::probe(&key, raw[2], slot, me, id)) {
            return;
        }
        match raw[2] {
            PING => {
                self.packets
                    .push((from, Self::probe(&key, PONG, me, slot, id)));
                peer.add(from); // o roteador dele pode ter dado outra porta para falar com a gente
                if let Some(c) = peer.candidates.iter_mut().find(|c| c.address == from) {
                    c.proved = true;
                }
            }
            PONG => {
                let id = u64::from_be_bytes(id);
                let Some(at) = peer.pings.iter().position(|p| p.0 == id && p.1 == from) else {
                    return;
                };
                let rtt = peer.pings.remove(at).map_or(Duration::ZERO, |p| now - p.2);
                if let Some(c) = peer.candidates.iter_mut().find(|c| c.address == from) {
                    (c.proved, c.heard, c.rtt) = (true, Some(now), rtt);
                }
                peer.choose(now);
            }
            _ => {}
        }
    }

    /// Chame a cada 100 ms.
    pub fn tick(&mut self, now: Instant) {
        for s in &mut self.stun {
            let wait = if s.seen.is_some() {
                STUN_KEEP
            } else {
                STUN_RETRY
            };
            if s.asked.is_none_or(|t| now - t >= wait) {
                let Ok(id) = crate::random() else { return };
                (s.id, s.asked) = (id, Some(now));
                self.packets.push((s.server, stun::ask(&id)));
            }
        }
        if let Some(packet) = self.relay.as_mut().and_then(|r| r.tick(now)) {
            self.packets.push(packet);
        }

        let mut tell = Vec::new();
        for (slot, peer) in &mut self.peers {
            peer.choose(now);
            if let Some(key) = peer.probes.clone().filter(|_| !self.relay_only) {
                peer.ping(&key, self.me, *slot, now, &mut self.packets);
            }
            if peer.acked < peer.seq
                && peer.tries < TELL_TRIES
                && peer.told.is_none_or(|t| now - t >= TELL)
            {
                tell.push(*slot);
            }
        }
        for slot in tell {
            self.tell(slot, now);
        }

        let slots: Vec<u8> = self.peers.keys().copied().collect();
        for slot in slots {
            let path = self.path(slot, now);
            if let Some(peer) = self.peers.get_mut(&slot).filter(|p| p.was != path) {
                peer.was = path;
                tracing::info!(slot, ?path, "caminho até um participante mudou");
            }
        }
    }
}

/// Um endereço que o outro contou e que faz sentido tentar.
fn usable(a: &SocketAddr, loopback: bool) -> bool {
    a.port() != 0
        && match a.ip() {
            IpAddr::V4(ip) if ip.is_loopback() => loopback,
            IpAddr::V4(ip) => {
                !(ip.is_unspecified()
                    || ip.is_multicast()
                    || ip.is_broadcast()
                    || ip.is_link_local()
                    || ip.octets()[0] >= 240)
            }
            // Só os que valem na internet inteira (2000::/3).
            IpAddr::V6(ip) => ip.segments()[0] & 0xE000 == 0x2000,
        }
}

impl Peer {
    fn new(mine: [u8; 16], now: Instant) -> Self {
        Self {
            mine,
            theirs: Vec::new(),
            probes: None,
            fingerprint: Vec::new(),
            candidates: Vec::new(),
            direct: None,
            hurry: now + HURRY,
            pings: VecDeque::new(),
            seq: 1,
            acked: 0,
            their_seq: 0,
            told: None,
            tries: 0,
            was: Path::None,
        }
    }

    fn add(&mut self, address: SocketAddr) {
        if self.candidates.iter().any(|c| c.address == address) {
            return;
        }
        if self.candidates.len() >= MAX_CANDIDATES {
            // Sai o mais antigo que nunca respondeu.
            let Some(at) = self.candidates.iter().position(|c| c.heard.is_none()) else {
                return;
            };
            self.candidates.remove(at);
        }
        self.candidates.push(Candidate {
            address,
            pinged: None,
            proved: false,
            heard: None,
            rtt: Duration::ZERO,
        });
    }

    fn alive(&self, address: SocketAddr, now: Instant) -> bool {
        let mut list = self.candidates.iter();
        list.any(|c| c.address == address && c.heard.is_some_and(|t| now - t < SILENT))
    }

    /// Fica no caminho de agora enquanto ele responder; senão, o que responde mais depressa.
    fn choose(&mut self, now: Instant) {
        if self.direct.is_some_and(|d| self.alive(d, now)) {
            return;
        }
        let best = self
            .candidates
            .iter()
            .filter(|c| c.heard.is_some_and(|t| now - t < SILENT))
            .min_by_key(|c| c.rtt);
        if let Some(best) = best {
            self.direct = Some(best.address);
        } else if self.direct.is_some() && now >= self.hurry + HURRY {
            self.hurry = now + HURRY; // calou: volta a insistir depressa, de tempos em tempos
        }
    }

    fn ping(&mut self, key: &hmac::Key, me: u8, slot: u8, now: Instant, out: &mut Vec<Packet>) {
        let alive = self.direct.is_some_and(|d| self.alive(d, now));
        for c in &mut self.candidates {
            let wait = if alive {
                if self.direct == Some(c.address) {
                    KEEP
                } else {
                    LOOK
                }
            } else if now < self.hurry {
                PUNCH
            } else {
                LOOK
            };
            if c.pinged.is_some_and(|t| now - t < wait) {
                continue;
            }
            let Ok(id) = crate::random::<8>() else { return };
            c.pinged = Some(now);
            self.pings
                .push_back((u64::from_be_bytes(id), c.address, now));
            out.push((c.address, Reach::probe(key, PING, me, slot, id)));
        }
        while self.pings.len() > 256 {
            self.pings.pop_front();
        }
    }
}

#[cfg(test)]
mod tests;
