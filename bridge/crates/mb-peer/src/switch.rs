//! O soquete que o QUIC da sala usa. Por baixo há um UDP em IPv4, um em IPv6 e o relé; por cima, cada pessoa achada pelo sinal tem um
//! endereço só (`reach::place`). O que vem de um endereço desconhecido em IPv4 passa direto: é a rede local, a VPN e a porta aberta.

use std::collections::VecDeque;
use std::io::{self, IoSliceMut};
use std::net::{IpAddr, Ipv6Addr, SocketAddr};
use std::pin::Pin;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Weak};
use std::task::{Context, Poll, Waker};
use std::time::{Duration, Instant};

use parking_lot::Mutex;
use quinn::udp::{RecvMeta, Transmit};
use quinn::{AsyncUdpSocket, Runtime, UdpPoller};
use tokio::sync::mpsc;

use crate::PeerError;
use crate::reach::{self, Event, Packet, Path, Reach, ReachOptions};
use crate::relay::{self, Relay};

type Socket = Arc<dyn AsyncUdpSocket>;

/// De onde vêm os soquetes: da máquina ou, nos testes, de uma rede de mentira.
pub trait Net: Send + Sync + 'static {
    fn open(&self, at: SocketAddr) -> io::Result<Socket>;
}

/// A rede deste computador.
pub struct Machine;

impl Net for Machine {
    fn open(&self, at: SocketAddr) -> io::Result<Socket> {
        let socket = std::net::UdpSocket::bind(at)?;
        socket.set_nonblocking(true)?;
        let socket = quinn::TokioRuntime.wrap_udp_socket(socket)?;
        #[cfg(debug_assertions)]
        let socket = slow::wrap(socket);
        Ok(socket)
    }
}

/// `MODBRIDGE_PING_DE_TESTE=75`: cada lado atrasa o que manda em metade disto, com 3 ms de oscilação e sem trocar a ordem (fora de ordem, o
/// QUIC conta como perdido o que só atrasou). Só em compilação de desenvolvimento.
#[cfg(debug_assertions)]
mod slow {
    use std::sync::atomic::AtomicU64;

    use super::*;

    type Parcel = (Instant, SocketAddr, Vec<u8>, Option<usize>);

    #[derive(Debug)]
    struct Slow {
        inner: Socket,
        half_ms: u64,
        sent: AtomicU64,
        line: mpsc::UnboundedSender<Parcel>,
    }

    pub fn wrap(inner: Socket) -> Socket {
        let ping = std::env::var("MODBRIDGE_PING_DE_TESTE").ok();
        let Some(ping @ 1..=2_000) = ping.and_then(|p| p.parse::<u64>().ok()) else {
            return inner;
        };
        let (line, mut parcels) = mpsc::unbounded_channel::<Parcel>();
        let out = inner.clone();
        tokio::spawn(async move {
            while let Some((due, destination, raw, segment_size)) = parcels.recv().await {
                tokio::time::sleep_until(due.into()).await;
                let _ = out.try_send(&Transmit {
                    destination,
                    ecn: None,
                    contents: &raw,
                    segment_size,
                    src_ip: None,
                });
            }
        });
        Arc::new(Slow {
            inner,
            half_ms: ping / 2,
            sent: AtomicU64::new(0),
            line,
        })
    }

    impl AsyncUdpSocket for Slow {
        fn create_io_poller(self: Arc<Self>) -> Pin<Box<dyn UdpPoller>> {
            self.inner.clone().create_io_poller()
        }

        fn try_send(&self, t: &Transmit) -> io::Result<()> {
            let n = self.sent.fetch_add(1, Ordering::Relaxed);
            let wait = (self.half_ms + n * 5 % 7).saturating_sub(3);
            let due = Instant::now() + Duration::from_millis(wait);
            let parcel = (due, t.destination, t.contents.to_vec(), t.segment_size);
            let _ = self.line.send(parcel);
            Ok(())
        }

        fn poll_recv(
            &self,
            cx: &mut Context,
            bufs: &mut [IoSliceMut<'_>],
            meta: &mut [RecvMeta],
        ) -> Poll<io::Result<usize>> {
            self.inner.poll_recv(cx, bufs, meta)
        }

        fn local_addr(&self) -> io::Result<SocketAddr> {
            self.inner.local_addr()
        }

        fn max_transmit_segments(&self) -> usize {
            self.inner.max_transmit_segments()
        }

        fn max_receive_segments(&self) -> usize {
            self.inner.max_receive_segments()
        }

        fn may_fragment(&self) -> bool {
            self.inner.may_fragment()
        }
    }
}

pub struct Switch {
    net: Arc<dyn Net>,
    v4: Socket,
    v6: Mutex<Option<Socket>>,
    loopback: bool,
    reach: Mutex<Reach>,
    /// O que chegou misturado com pacotes da sala e ainda não foi entregue ao QUIC.
    ready: Mutex<VecDeque<(SocketAddr, Vec<u8>)>>,
    waker: Mutex<Option<Waker>>,
    turn: AtomicBool,
    events: mpsc::UnboundedSender<Event>,
}

impl std::fmt::Debug for Switch {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("Switch").finish_non_exhaustive()
    }
}

impl Switch {
    /// `me` = a vaga daqui; `fingerprint` = a impressão do certificado (vazia no convidado).
    pub fn open(
        net: Arc<dyn Net>,
        at: SocketAddr,
        me: u8,
        secret: [u8; 16],
        fingerprint: Vec<u8>,
    ) -> io::Result<(Arc<Self>, mpsc::UnboundedReceiver<Event>)> {
        let (events, receiver) = mpsc::unbounded_channel();
        let loopback = at.ip().is_loopback();
        let switch = Arc::new(Self {
            v4: net.open(at)?,
            net,
            v6: Mutex::new(None),
            loopback,
            reach: Mutex::new(Reach::new(me, secret, fingerprint, loopback)),
            ready: Mutex::default(),
            waker: Mutex::default(),
            turn: AtomicBool::new(false),
            events,
        });
        tokio::spawn(drive(Arc::downgrade(&switch)));
        Ok((switch, receiver))
    }

    pub async fn configure(&self, options: ReachOptions) {
        let mut stun = Vec::new();
        for server in &options.stun {
            stun.extend(resolve(server.trim_start_matches("stun:")).await);
        }
        let mut servers = Vec::new();
        for server in options.relay.iter().flat_map(|r| &r.addresses) {
            servers.extend(resolve(server).await);
        }
        if stun.iter().chain(&servers).any(SocketAddr::is_ipv6) {
            self.open_v6();
        }
        let locals = if options.relay_only {
            Vec::new()
        } else {
            self.locals()
        };
        let relay = options.relay.as_ref().map(|r| Relay::new(servers, r));
        self.with(|r, now| r.configure(stun, relay, options.relay_only, locals, now));
    }

    fn open_v6(&self) {
        let mut v6 = self.v6.lock();
        if v6.is_none() && !self.loopback {
            // Sem IPv6 neste computador, segue só com IPv4.
            *v6 = self
                .net
                .open(SocketAddr::from((Ipv6Addr::UNSPECIFIED, 0)))
                .ok();
            if let Some(w) = self.waker.lock().take() {
                w.wake(); // quem está esperando pacotes ainda não olha este soquete
            }
        }
    }

    // Na mesma casa, muitos roteadores não deixam um chegar ao outro pelo endereço de fora.
    fn locals(&self) -> Vec<SocketAddr> {
        let Ok(me) = self.v4.local_addr() else {
            return Vec::new();
        };
        if !me.ip().is_unspecified() {
            return vec![me];
        }
        crate::addresses()
            .into_iter()
            .filter_map(|(_, a)| a.parse::<IpAddr>().ok())
            .map(|ip| SocketAddr::new(ip, me.port()))
            .collect()
    }

    pub fn expect(&self, slot: u8, yes: bool) -> Result<(), PeerError> {
        self.with(|r, now| r.expect(slot, yes, now))
    }

    pub fn signal(&self, slot: u8, raw: &[u8]) -> bool {
        self.with(|r, now| r.signal(slot, raw, now))
    }

    pub fn path(&self, slot: u8) -> Path {
        self.reach.lock().path(slot, Instant::now())
    }

    /// O caminho de agora até a vaga é direto e por IPv6.
    pub fn is_v6(&self, slot: u8) -> bool {
        let to = self.reach.lock().target(slot, Instant::now());
        to.is_some_and(|(a, relay)| relay.is_none() && a.is_ipv6())
    }

    pub fn fingerprint_of(&self, slot: u8) -> Option<[u8; 32]> {
        self.reach.lock().fingerprint_of(slot)
    }

    pub fn progress(&self) -> String {
        self.reach.lock().progress()
    }

    /// Mexe no estado e leva o que ele pediu para mandar e contar.
    fn with<T>(&self, f: impl FnOnce(&mut Reach, Instant) -> T) -> T {
        let (out, packets, events) = {
            let mut reach = self.reach.lock();
            let out = f(&mut reach, Instant::now());
            (
                out,
                std::mem::take(&mut reach.packets),
                std::mem::take(&mut reach.events),
            )
        };
        for packet in packets {
            self.post(&packet);
        }
        for event in events {
            let _ = self.events.send(event);
        }
        out
    }

    // Um pacote da sala: perdido, vai outro depois.
    fn post(&self, (to, raw): &Packet) {
        let _ = self.send(&Transmit {
            destination: *to,
            ecn: None,
            contents: raw,
            segment_size: None,
            src_ip: None,
        });
    }

    fn send(&self, t: &Transmit<'_>) -> io::Result<()> {
        if t.destination.is_ipv4() {
            return self.v4.try_send(t);
        }
        let v6 = self.v6.lock().clone();
        // Cheio ou sem IPv6: conta como perda, para não prender o QUIC esperando pelo soquete errado.
        let _ = v6.map(|s| s.try_send(t));
        Ok(())
    }

    /// Separa o que é da sala do que é do QUIC. Verdadeiro = `bufs` e `meta` já servem para ele como estão.
    fn sort(&self, bufs: &[IoSliceMut<'_>], meta: &mut [RecvMeta], v6: bool) -> bool {
        let plain = {
            let reach = self.reach.lock();
            meta.iter_mut().zip(bufs).all(|(m, buf)| {
                let ours = |raw: &[u8]| Reach::is_ours(raw);
                if m.len == 0 || buf[..m.len].chunks(m.stride.max(1)).any(ours) {
                    return false;
                }
                match reach.owner(m.addr) {
                    Some(slot) => m.addr = reach::place(slot),
                    None if v6 => return false,
                    None => {}
                }
                true
            })
        };
        if plain {
            return true;
        }
        for (m, buf) in meta.iter().zip(bufs) {
            for raw in buf[..m.len].chunks(m.stride.max(1)) {
                self.one(m.addr, raw, v6);
            }
        }
        false
    }

    fn one(&self, from: SocketAddr, raw: &[u8], v6: bool) {
        let packet = if reach::slot_of(from).is_some() {
            Some((from, raw.to_vec())) // já traduzido por `sort`
        } else if Reach::is_ours(raw) {
            let inner = self.with(|r, now| {
                let inner = r.receive(from, raw, now);
                inner.map(|(slot, data)| (reach::place(slot), data.to_vec()))
            });
            inner.filter(|(_, data)| !Reach::is_ours(data))
        } else {
            let owner = self.reach.lock().owner(from).map(reach::place);
            owner
                .or((!v6).then_some(from))
                .map(|from| (from, raw.to_vec()))
        };
        if let Some(packet) = packet {
            self.ready.lock().push_back(packet);
        }
    }
}

async fn resolve(server: &str) -> Vec<SocketAddr> {
    let found = tokio::time::timeout(Duration::from_secs(3), tokio::net::lookup_host(server)).await;
    let Ok(Ok(found)) = found else {
        tracing::warn!("um servidor que ajuda a ligar os computadores não foi encontrado");
        return Vec::new();
    };
    // Um de cada família basta.
    let mut list: Vec<SocketAddr> = Vec::new();
    for a in found {
        if list.iter().all(|l| l.is_ipv4() != a.is_ipv4()) {
            list.push(a);
        }
    }
    list
}

async fn drive(switch: Weak<Switch>) {
    let mut tick = tokio::time::interval(Duration::from_millis(100));
    tick.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Delay);
    loop {
        tick.tick().await;
        let Some(switch) = switch.upgrade() else {
            return; // a sala acabou
        };
        switch.with(|r, now| r.tick(now));
    }
}

impl AsyncUdpSocket for Switch {
    fn create_io_poller(self: Arc<Self>) -> Pin<Box<dyn UdpPoller>> {
        self.v4.clone().create_io_poller()
    }

    fn try_send(&self, t: &Transmit) -> io::Result<()> {
        let Some(slot) = reach::slot_of(t.destination) else {
            return self.send(t);
        };
        let target = self.reach.lock().target(slot, Instant::now());
        let Some((destination, by_relay)) = target else {
            return Ok(()); // ainda sem caminho: o QUIC repete
        };
        let wrapped = by_relay.map(|slot| relay::data(slot, t.contents));
        self.send(&Transmit {
            destination,
            ecn: None,
            contents: wrapped.as_deref().unwrap_or(t.contents),
            segment_size: None,
            src_ip: None,
        })
    }

    fn poll_recv(
        &self,
        cx: &mut Context,
        bufs: &mut [IoSliceMut<'_>],
        meta: &mut [RecvMeta],
    ) -> Poll<io::Result<usize>> {
        loop {
            if let Some((from, raw)) = self.ready.lock().pop_front() {
                let len = raw.len().min(bufs[0].len());
                bufs[0][..len].copy_from_slice(&raw[..len]);
                meta[0] = RecvMeta {
                    addr: from,
                    len,
                    stride: len,
                    ecn: None,
                    dst_ip: None,
                };
                return Poll::Ready(Ok(1));
            }
            *self.waker.lock() = Some(cx.waker().clone());
            // Um de cada vez na frente, para o IPv6 não ficar sem vez.
            let v6 = self.v6.lock().clone().map(|s| (s, true));
            let mut sockets = [Some((self.v4.clone(), false)), v6];
            if self.turn.fetch_xor(true, Ordering::Relaxed) {
                sockets.reverse();
            }
            let mut got = false;
            for (socket, is_v6) in sockets.into_iter().flatten() {
                match socket.poll_recv(cx, bufs, meta) {
                    Poll::Ready(Ok(n)) => {
                        if self.sort(&bufs[..n], &mut meta[..n], is_v6) {
                            return Poll::Ready(Ok(n));
                        }
                        got = true;
                        break;
                    }
                    Poll::Ready(Err(e)) if !is_v6 => return Poll::Ready(Err(e)),
                    _ => {}
                }
            }
            if !got {
                return Poll::Pending;
            }
        }
    }

    fn local_addr(&self) -> io::Result<SocketAddr> {
        self.v4.local_addr()
    }

    fn may_fragment(&self) -> bool {
        self.v4.may_fragment()
    }

    fn max_receive_segments(&self) -> usize {
        self.v4.max_receive_segments()
    }
}
