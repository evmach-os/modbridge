//! Uma internet de mentira para os testes: roteadores, STUN, relé, atraso, perda e ordem trocada.

use std::collections::{HashMap, HashSet, VecDeque};
use std::io::{self, IoSliceMut};
use std::net::{IpAddr, Ipv4Addr, Ipv6Addr, SocketAddr};
use std::pin::Pin;
use std::sync::{Arc, Weak};
use std::task::{Context, Poll, Waker};
use std::time::Duration;

use parking_lot::Mutex;
use quinn::udp::{RecvMeta, Transmit};
use quinn::{AsyncUdpSocket, UdpPoller};

use crate::relay::tests::Server;
use crate::stun;
use crate::switch::Net;

pub const STUN4: &str = "203.0.113.1:3478";
pub const STUN6: &str = "[2001:db8:ffff::1]:3478";
pub const RELAY: &str = "203.0.113.50:3479";

/// Como o roteador de uma casa se comporta.
#[derive(Clone, Copy, PartialEq, Eq)]
pub enum Nat {
    /// A mesma porta de fora para todos, mas só entra resposta.
    Cone,
    /// Uma porta de fora para cada destino.
    Symmetric,
}

pub struct Internet {
    pub state: Mutex<State>,
    me: Weak<Self>,
}

pub struct State {
    homes: Vec<Home>,
    pub relay: Server,
    pub delay: u64,
    pub jitter: u64,
    /// De 100.
    pub loss: u64,
    /// As casas se alcançam sem o relé.
    pub direct: bool,
    pub relay_up: bool,
    /// Pacotes entregues de casa para casa.
    pub crossed: usize,
    dice: u64,
}

struct Home {
    nat: Nat,
    v6: bool,
    sockets: HashMap<(bool, u16), Arc<Socket>>,
    /// (porta de dentro, destino se simétrico) → porta de fora.
    ports: HashMap<(u16, Option<SocketAddr>), u16>,
    open: HashSet<(u16, SocketAddr)>,
}

/// O computador de uma casa.
pub struct At(pub Arc<Internet>, pub usize);

#[derive(Default)]
struct Inbox {
    packets: VecDeque<(SocketAddr, Vec<u8>)>,
    waker: Option<Waker>,
}

struct Socket {
    net: Weak<Internet>,
    home: usize,
    local: SocketAddr,
    inbox: Mutex<Inbox>,
}

impl std::fmt::Debug for Socket {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str("Socket")
    }
}

fn outside(home: usize, v6: bool) -> IpAddr {
    if v6 {
        Ipv6Addr::new(0x2001, 0xdb8, 0, 0, 0, 0, 0, home as u16 + 1).into()
    } else {
        Ipv4Addr::new(198, 51, 100, home as u8 + 1).into()
    }
}

impl State {
    fn roll(&mut self) -> u64 {
        self.dice = self
            .dice
            .wrapping_mul(6_364_136_223_846_793_005)
            .wrapping_add(1_442_695_040_888_963_407);
        self.dice >> 33
    }

    /// Sai de casa: o endereço que os outros veem.
    fn leave(&mut self, home: usize, port: u16, to: SocketAddr) -> SocketAddr {
        let h = &mut self.homes[home];
        let ext = if to.is_ipv6() {
            port
        } else {
            let next = 20_000 + h.ports.len() as u16 * 7;
            let per = (h.nat == Nat::Symmetric).then_some(to);
            *h.ports.entry((port, per)).or_insert(next)
        };
        h.open.insert((ext, to));
        SocketAddr::new(outside(home, to.is_ipv6()), ext)
    }

    /// Chega a um endereço: o soquete, se o roteador deixar entrar.
    fn arrive(&mut self, from: SocketAddr, to: SocketAddr) -> Option<Arc<Socket>> {
        let v6 = to.is_ipv6();
        let home = (0..self.homes.len()).find(|h| outside(*h, v6) == to.ip())?;
        let h = &self.homes[home];
        if !h.open.contains(&(to.port(), from)) {
            return None;
        }
        let port = if v6 {
            to.port()
        } else {
            h.ports.iter().find(|(_, ext)| **ext == to.port())?.0.0
        };
        let socket = h.sockets.get(&(v6, port)).cloned();
        let server = |s: &str| s.parse::<SocketAddr>().unwrap() == from;
        if ![STUN4, STUN6, RELAY].iter().any(|s| server(s)) {
            if !self.direct {
                return None;
            }
            self.crossed += 1;
        }
        socket
    }
}

impl Internet {
    pub fn new(homes: &[(Nat, bool)]) -> Arc<Self> {
        let homes = homes.iter().map(|(nat, v6)| Home {
            nat: *nat,
            v6: *v6,
            sockets: HashMap::new(),
            ports: HashMap::new(),
            open: HashSet::new(),
        });
        let state = State {
            homes: homes.collect(),
            relay: Server::default(),
            delay: 0,
            jitter: 0,
            loss: 0,
            direct: true,
            relay_up: true,
            crossed: 0,
            dice: 42,
        };
        Arc::new_cyclic(|me| Self {
            state: Mutex::new(state),
            me: me.clone(),
        })
    }

    fn later(&self, act: impl FnOnce(&Self) + Send + 'static) {
        let wait = {
            let mut s = self.state.lock();
            if s.roll() % 100 < s.loss {
                return;
            }
            let swing = s.roll() % (2 * s.jitter + 1);
            (s.delay + swing).saturating_sub(s.jitter)
        };
        let Some(me) = self.me.upgrade() else { return };
        tokio::spawn(async move {
            if wait > 0 {
                tokio::time::sleep(Duration::from_millis(wait)).await;
            }
            act(&me);
        });
    }

    fn send(&self, home: usize, local: SocketAddr, to: SocketAddr, raw: Vec<u8>) {
        let from = self.state.lock().leave(home, local.port(), to);
        self.later(move |net| net.land(from, to, raw));
    }

    fn land(&self, from: SocketAddr, to: SocketAddr, raw: Vec<u8>) {
        if to == STUN4.parse().unwrap() || to == STUN6.parse().unwrap() {
            if let Some(answer) = stun::answer(&raw, from) {
                self.later(move |net| net.land(to, from, answer));
            }
        } else if to == RELAY.parse().unwrap() {
            let out = {
                let mut s = self.state.lock();
                if s.relay_up {
                    s.relay.receive(&raw, from)
                } else {
                    None
                }
            };
            if let Some((dest, raw)) = out {
                self.later(move |net| net.land(to, dest, raw));
            }
        } else {
            let socket = self.state.lock().arrive(from, to);
            if let Some(socket) = socket {
                let mut inbox = socket.inbox.lock();
                inbox.packets.push_back((from, raw));
                if let Some(w) = inbox.waker.take() {
                    w.wake();
                }
            }
        }
    }
}

impl Net for At {
    fn open(&self, at: SocketAddr) -> io::Result<Arc<dyn AsyncUdpSocket>> {
        let mut state = self.0.state.lock();
        let home = &mut state.homes[self.1];
        if at.is_ipv6() && !home.v6 {
            return Err(io::ErrorKind::AddrNotAvailable.into());
        }
        let port = match at.port() {
            0 => 50_000 + home.sockets.len() as u16,
            p => p,
        };
        let socket = Arc::new(Socket {
            net: Arc::downgrade(&self.0),
            home: self.1,
            local: SocketAddr::new(at.ip(), port),
            inbox: Mutex::default(),
        });
        home.sockets.insert((at.is_ipv6(), port), socket.clone());
        Ok(socket)
    }
}

#[derive(Debug)]
struct Always;

impl UdpPoller for Always {
    fn poll_writable(self: Pin<&mut Self>, _: &mut Context) -> Poll<io::Result<()>> {
        Poll::Ready(Ok(()))
    }
}

impl AsyncUdpSocket for Socket {
    fn create_io_poller(self: Arc<Self>) -> Pin<Box<dyn UdpPoller>> {
        Box::pin(Always)
    }

    fn try_send(&self, t: &Transmit) -> io::Result<()> {
        assert!(t.contents.len() <= 1202, "{} bytes", t.contents.len());
        if let Some(net) = self.net.upgrade() {
            net.send(self.home, self.local, t.destination, t.contents.to_vec());
        }
        Ok(())
    }

    fn poll_recv(
        &self,
        cx: &mut Context,
        bufs: &mut [IoSliceMut<'_>],
        meta: &mut [RecvMeta],
    ) -> Poll<io::Result<usize>> {
        let mut inbox = self.inbox.lock();
        let Some((from, raw)) = inbox.packets.pop_front() else {
            inbox.waker = Some(cx.waker().clone());
            return Poll::Pending;
        };
        bufs[0][..raw.len()].copy_from_slice(&raw);
        meta[0] = RecvMeta {
            addr: from,
            len: raw.len(),
            stride: raw.len(),
            ecn: None,
            dst_ip: None,
        };
        Poll::Ready(Ok(1))
    }

    fn local_addr(&self) -> io::Result<SocketAddr> {
        Ok(self.local)
    }
}
