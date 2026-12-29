//! A sala entre casas diferentes, pela internet de mentira.

use std::sync::atomic::AtomicUsize;

use super::tests::{frame, until};
use super::*;
use crate::fake_net::{At, Internet, Nat, RELAY, STUN4, STUN6};
use crate::relay::tests::ticket;

const CONE: (Nat, bool) = (Nat::Cone, false);
const SYMMETRIC: (Nat, bool) = (Nat::Symmetric, false);

struct World {
    net: Arc<Internet>,
    host: Arc<PeerHub>,
    guests: HashMap<u8, Arc<PeerHub>>,
    /// Quem recebeu poses de quem.
    seen: Arc<Mutex<Vec<(u8, u32)>>>,
    closed: Arc<AtomicUsize>,
    relay_only: bool,
}

fn reach(slot: u8, relay_only: bool) -> ReachOptions {
    ReachOptions {
        stun: vec![format!("stun:{STUN4}"), STUN6.into()],
        relay: Some(ticket(slot)),
        relay_only,
    }
}

impl World {
    async fn new(homes: &[(Nat, bool)]) -> Self {
        Self::with(homes, false).await
    }

    async fn with(homes: &[(Nat, bool)], relay_only: bool) -> Self {
        assert_eq!(ticket(1).addresses, [RELAY]);
        let net = Internet::new(homes);
        let seen = Arc::<Mutex<Vec<(u8, u32)>>>::default();
        let host = Self::hub(&net, 1, &seen);
        let room = HostOptions {
            session: "jogo".into(),
            name: "Ana".into(),
            address: "10.0.0.1".into(),
            max_players: 8,
            ..Default::default()
        };
        host.host(room).await.unwrap();
        host.reach(reach(1, relay_only)).await.unwrap();
        let world = Self {
            net,
            host,
            guests: HashMap::new(),
            seen,
            closed: Arc::default(),
            relay_only,
        };
        world.watch_end(&world.host);
        world
    }

    fn hub(net: &Arc<Internet>, slot: u8, seen: &Arc<Mutex<Vec<(u8, u32)>>>) -> Arc<PeerHub> {
        let seen = seen.clone();
        PeerHub::on(
            Arc::new(At(net.clone(), usize::from(slot) - 1)),
            move |_, f| {
                seen.lock().push((slot, f.peer));
            },
        )
    }

    fn watch_end(&self, hub: &Arc<PeerHub>) {
        let (mut updates, closed) = (hub.watch(), self.closed.clone());
        tokio::spawn(async move {
            while let Ok(u) = updates.recv().await {
                if matches!(u.update, Some(Update::Closed(_))) {
                    closed.fetch_add(1, Ordering::Relaxed);
                }
            }
        });
    }

    /// O serviço que leva os sinais: devagar e perdendo um em cada quatro.
    fn carry(from: &Arc<PeerHub>, from_slot: u8, to: &Arc<PeerHub>, to_slot: u8) {
        let (mut updates, to, mut count) = (from.watch(), to.clone(), 0);
        tokio::spawn(async move {
            while let Ok(u) = updates.recv().await {
                if let Some(Update::Signal(s)) = u.update
                    && s.slot == u32::from(to_slot)
                {
                    assert!(s.data.len() <= 1024, "{} bytes", s.data.len());
                    count += 1;
                    tokio::time::sleep(Duration::from_millis(120)).await;
                    if count % 4 != 1 {
                        let _ = to.signal(from_slot, &s.data);
                    }
                }
            }
        });
    }

    async fn enter(&mut self, slot: u8) -> Result<CoopRoom, PeerError> {
        self.enter_as(slot, None).await
    }

    async fn enter_as(&mut self, slot: u8, shown: Option<&str>) -> Result<CoopRoom, PeerError> {
        let hub = Self::hub(&self.net, slot, &self.seen);
        let print = hub.identify().unwrap();
        self.host
            .expect(slot, bytes(shown.unwrap_or(&print)))
            .unwrap();
        Self::carry(&hub, slot, &self.host, 1);
        Self::carry(&self.host, 1, &hub, slot);
        let room = hub
            .join(JoinOptions {
                session: "jogo".into(),
                name: format!("G{slot}"),
                meeting: Some(Meeting {
                    slot,
                    secret: self.host.state().key.try_into().unwrap(),
                    reach: reach(slot, self.relay_only),
                }),
                ..Default::default()
            })
            .await?;
        self.watch_end(&hub);
        self.guests.insert(slot, hub);
        Ok(room)
    }

    fn path(&self, slot: u8) -> CoopPath {
        let peers = self.guests[&slot].state().peers;
        peers.iter().find(|p| p.id == HOST_ID).unwrap().path()
    }

    /// Todos se veem, nos dois sentidos.
    async fn together(&self) {
        self.seen.lock().clear();
        let ids: Vec<(u8, u32)> = self
            .guests
            .iter()
            .map(|(s, h)| (*s, h.state().self_peer))
            .collect();
        let mut seq = 1_000_000 + self.net.state.lock().crossed as u32;
        for _ in 0..200 {
            seq += 1;
            self.host.poses("jogo", frame(1, seq, 1.0, None));
            for (slot, id) in &ids {
                self.guests[slot].poses("jogo", frame(*id, seq, 1.0, None));
            }
            tokio::time::sleep(Duration::from_millis(20)).await;
            let seen = self.seen.lock();
            let all = ids.iter().chain([&(1, 1)]);
            if all
                .clone()
                .all(|a| all.clone().all(|b| a == b || seen.contains(&(a.0, b.1))))
            {
                return;
            }
        }
        panic!(
            "nem todos se veem: {:?}",
            self.seen
                .lock()
                .iter()
                .collect::<std::collections::BTreeSet<_>>()
        );
    }
}

fn bytes(hex: &str) -> Option<[u8; 32]> {
    let digits = (0..64).step_by(2);
    let raw: Vec<u8> = digits
        .map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap())
        .collect();
    raw.try_into().ok()
}

#[tokio::test(flavor = "multi_thread")]
async fn common_routers_open_the_way_even_with_a_bad_net() {
    let mut w = World::new(&[CONE, CONE]).await;
    {
        let mut s = w.net.state.lock();
        (s.delay, s.jitter, s.loss, s.relay_up) = (75, 15, 3, false);
    }
    let room = w.enter(2).await.unwrap();
    assert_eq!(room.peers.len(), 2);
    assert_eq!(w.path(2), CoopPath::Direct);
    w.together().await;
    until("o atraso medido", || {
        let peers = w.guests[&2].state().peers;
        peers
            .iter()
            .any(|p| p.id == 1 && (130..=230).contains(&p.rtt_ms))
    })
    .await;
}

#[tokio::test(flavor = "multi_thread")]
async fn hard_routers_go_through_the_relay() {
    let mut w = World::new(&[SYMMETRIC, SYMMETRIC]).await;
    w.enter(2).await.unwrap();
    assert_eq!(w.path(2), CoopPath::Relay);
    w.together().await;
    assert_eq!(w.net.state.lock().crossed, 0);
    // Uma mensagem grande atravessa também.
    let mut updates = w.guests[&2].watch();
    w.host.send(0, "grande", vec![7; 60_000]).unwrap();
    let got = async {
        loop {
            if let Some(Update::Message(m)) = updates.recv().await.unwrap().update {
                return m.data.len();
            }
        }
    };
    assert_eq!(
        tokio::time::timeout(Duration::from_secs(5), got)
            .await
            .unwrap(),
        60_000
    );
}

#[tokio::test(flavor = "multi_thread")]
async fn ipv6_opens_what_ipv4_cannot() {
    let mut w = World::new(&[(Nat::Symmetric, true), (Nat::Symmetric, true)]).await;
    w.net.state.lock().relay_up = false;
    w.enter(2).await.unwrap();
    assert_eq!(w.path(2), CoopPath::Direct);
    w.together().await;
}

#[tokio::test(flavor = "multi_thread")]
async fn losing_the_direct_way_keeps_the_room_and_it_comes_back() {
    let mut w = World::new(&[CONE, CONE]).await;
    w.net.state.lock().delay = 20;
    w.enter(2).await.unwrap();
    until("direto", || w.path(2) == CoopPath::Direct).await;
    until("o relé pronto dos dois lados", || {
        w.net.state.lock().relay.inside.len() == 2
    })
    .await;

    w.net.state.lock().direct = false;
    let since = Instant::now();
    tokio::time::sleep(Duration::from_millis(200)).await;
    w.together().await;
    println!(
        "sem o caminho direto, todos se veem de novo em {:?}",
        since.elapsed()
    );
    until("pelo relé", || w.path(2) == CoopPath::Relay).await;

    w.net.state.lock().direct = true;
    until("direto de novo", || w.path(2) == CoopPath::Direct).await;
    w.net.state.lock().relay_up = false;
    w.together().await;
    assert_eq!(w.closed.load(Ordering::Relaxed), 0, "a sala é a mesma");
}

#[tokio::test(flavor = "multi_thread")]
async fn eight_people_in_every_kind_of_house() {
    let v6 = (Nat::Symmetric, true);
    let mut w = World::new(&[
        (Nat::Cone, true),
        CONE,
        SYMMETRIC,
        v6,
        CONE,
        SYMMETRIC,
        v6,
        CONE,
    ])
    .await;
    {
        let mut s = w.net.state.lock();
        (s.delay, s.jitter, s.loss) = (75, 10, 1);
    }
    for slot in 2..=8 {
        w.enter(slot).await.unwrap();
    }
    w.together().await;
    assert_eq!(w.path(2), CoopPath::Direct);
    assert_eq!(w.path(4), CoopPath::Direct, "IPv6");
    let six = |slot: u8| w.guests[&slot].state().peers.iter().any(|p| p.ipv6);
    assert_eq!((six(2), six(3), six(4)), (false, false, true));
    assert_eq!(w.path(3), CoopPath::Relay);
}

#[tokio::test(flavor = "multi_thread")]
async fn hiding_the_address_never_goes_direct() {
    let mut w = World::with(&[CONE, CONE], true).await;
    w.enter(2).await.unwrap();
    w.together().await;
    tokio::time::sleep(Duration::from_secs(1)).await;
    assert_eq!(w.path(2), CoopPath::Relay);
    assert_eq!(w.net.state.lock().crossed, 0);
}

#[tokio::test(flavor = "multi_thread")]
async fn only_the_approved_certificate_enters() {
    let mut w = World::new(&[CONE, CONE]).await;
    let other = "ab".repeat(32);
    let entered = w.enter_as(2, Some(&other)).await;
    assert!(entered.is_err(), "o servidor aprovou outro certificado");
    assert_eq!(w.host.state().peers.len(), 1);
    // O mesmo lugar, agora com a pessoa certa.
    w.enter(2).await.unwrap();
    w.together().await;
    // Depois de tirada, não volta pelo mesmo caminho.
    w.host.kick(2, "").unwrap();
    until("ela saiu", || w.guests[&2].state().role == 0).await;
}

#[tokio::test(flavor = "multi_thread")]
async fn no_way_at_all_says_where_it_stopped() {
    let mut w = World::new(&[SYMMETRIC, SYMMETRIC]).await;
    w.net.state.lock().relay_up = false;
    let text = w.enter(2).await.unwrap_err().to_string();
    assert!(
        text.contains("endereço visto de fora: IPv4 sim, IPv6 não; sinal do outro lado: sim; servidor de passagem: não respondeu"),
        "{text}"
    );
}
