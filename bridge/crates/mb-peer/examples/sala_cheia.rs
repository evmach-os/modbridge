//! Mede uma sala cheia neste computador: o host é este processo e cada convidado é outro. Todos mandam a pose com cabeça,
//! mãos e dedos a cada 30 ms; o host manda também 40 inimigos (metade a cada 90 ms) e as mensagens de sempre.
//!
//! `cargo run --release -p mb-peer --example sala_cheia -- [pessoas] [segundos] [atraso_ms] [variação_ms] [perda_%]`
//!
//! Atraso e perda são de um caminho só, postos entre cada convidado e o host: imitam a internet.

use std::cmp::Reverse;
use std::collections::{BinaryHeap, HashMap};
use std::net::{SocketAddr, UdpSocket};
use std::process::{Child, Command};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

use mb_coop_pose::{Body, Hand, Limb, WireLimb};
use mb_peer::{HostOptions, Invite, JoinOptions, PeerHub};
use mb_proto::v1::coop_update::Update;
use mb_proto::v1::{CoopBody, CoopLimb, CoopPose, CoopPoseFrame};

const FRAME: Duration = Duration::from_millis(30);
const ENEMIES: u32 = 40;
/// Nada disto conta: a sala ainda está enchendo.
const WARM_UP: Duration = Duration::from_secs(3);

/// Relógio comum aos processos, em µs. Vai no `time_ms`, que a sala não lê.
fn micros() -> u32 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_micros() as u32
}

fn pose(key: u32, seq: u32, hands: bool) -> CoopPose {
    let t = seq as f32 * 0.03;
    let limb = |x: f32, y: f32| Limb {
        at: [x, y, -0.3 + 0.1 * t.sin()],
        turn: [0.1 * t.sin(), 0.2, 0.1, 0.9],
    };
    let hand = |x: f32| {
        Some(Hand {
            limb: limb(x, 1.2 + 0.2 * t.cos()),
            fingers: [0.2, 0.9, 0.8, 0.7, 0.6],
        })
    };
    let body = Body {
        head: limb(0.02, 1.7),
        left: hand(-0.3),
        right: hand(0.3),
    };
    let wire = |l: WireLimb| CoopLimb {
        x: l.x,
        y: l.y,
        z: l.z,
        turn: l.turn,
        fingers: l.fingers,
    };
    CoopPose {
        key,
        x: 1_500.0 + 3.0 * t.sin(),
        y: -900.0 + 3.0 * t.cos(),
        z: 24.5,
        yaw: (t * 20.0) % 360.0,
        pitch: 5.0,
        vx: 3.0 * t.cos(),
        vy: -3.0 * t.sin(),
        vz: 0.1,
        flags: 33,
        body: hands.then(|| body.pack()).flatten().map(|b| CoopBody {
            head: Some(wire(b.head)),
            left: b.left.map(wire),
            right: b.right.map(wire),
        }),
    }
}

/// O que se viu de um participante.
#[derive(Default, Clone)]
struct Seen {
    first: u32,
    last: u32,
    got: u32,
    longest_gap: u32,
    late_us: Vec<u32>,
}

type Table = Arc<Mutex<HashMap<u32, Seen>>>;

fn watcher(
    table: &Table,
    me_after: Instant,
) -> impl Fn(&str, CoopPoseFrame) + Send + Sync + 'static {
    let table = table.clone();
    move |_, f| {
        // Um quadro grande vem em pedaços: conta o que traz o jogador.
        if Instant::now() < me_after || !f.poses.iter().any(|p| p.key == f.peer << 24 | 1) {
            return;
        }
        let late = micros().wrapping_sub(f.time_ms);
        let mut table = table.lock().unwrap();
        let s = table.entry(f.peer).or_insert_with(|| Seen {
            first: f.seq,
            last: f.seq.wrapping_sub(1),
            ..Default::default()
        });
        s.longest_gap = s.longest_gap.max(f.seq.saturating_sub(s.last + 1));
        s.last = s.last.max(f.seq);
        s.got += 1;
        s.late_us.push(late);
    }
}

/// Uma thread própria: o relógio do tokio no Windows anda de 15 em 15 ms.
fn send_poses(hub: Arc<PeerHub>, me: u32, until: Instant) -> std::thread::JoinHandle<()> {
    std::thread::spawn(move || {
        let mut next = Instant::now();
        let mut seq = 0;
        while Instant::now() < until {
            seq += 1;
            let mut poses = vec![pose(me << 24 | 1, seq, true)];
            if me == 1 {
                poses.extend(
                    (0..ENEMIES)
                        .filter(|n| n % 2 == 0 || seq % 3 == 0)
                        .map(|n| pose(1 << 24 | (0x100 + n), seq, false)),
                );
            }
            hub.poses(
                "jogo",
                CoopPoseFrame {
                    peer: 0,
                    seq,
                    time_ms: micros(),
                    world: "mapa-principal".into(),
                    poses,
                },
            );
            next += FRAME;
            std::thread::sleep(next.saturating_duration_since(Instant::now()));
        }
    })
}

/// Fica entre o convidado e o host e atrasa (sem trocar a ordem) e perde pacotes. Devolve a porta a usar.
fn bad_network(
    host: SocketAddr,
    delay_ms: f64,
    jitter_ms: f64,
    loss: f64,
    seed: u64,
) -> std::io::Result<u16> {
    type Late = Arc<Mutex<BinaryHeap<Reverse<(Instant, u64, bool, Vec<u8>)>>>>;
    let (inside, outside) = (
        UdpSocket::bind("127.0.0.1:0")?,
        UdpSocket::bind("127.0.0.1:0")?,
    );
    outside.connect(host)?;
    let port = inside.local_addr()?.port();
    let late = Late::default();
    let guest = Arc::new(Mutex::new(None));
    for to_host in [true, false] {
        let from = if to_host {
            inside.try_clone()?
        } else {
            outside.try_clone()?
        };
        let (late, guest) = (late.clone(), guest.clone());
        std::thread::spawn(move || {
            let mut dice = seed * 2 + u64::from(to_host) + 0x9E37_79B9;
            let mut roll = move || {
                dice ^= dice << 13;
                dice ^= dice >> 7;
                dice ^= dice << 17;
                (dice >> 11) as f64 / (1u64 << 53) as f64
            };
            let mut buffer = [0u8; 2_048];
            let mut last = Instant::now();
            for n in 0u64.. {
                let Ok((len, who)) = from.recv_from(&mut buffer) else {
                    continue;
                };
                if to_host {
                    *guest.lock().unwrap() = Some(who);
                }
                if roll() * 100.0 < loss {
                    continue;
                }
                let wait = (delay_ms + (roll() * 2.0 - 1.0) * jitter_ms).max(0.0);
                let due = last.max(Instant::now() + Duration::from_secs_f64(wait / 1_000.0));
                last = due;
                late.lock()
                    .unwrap()
                    .push(Reverse((due, n, to_host, buffer[..len].to_vec())));
            }
        });
    }
    std::thread::spawn(move || {
        loop {
            let ready = {
                let mut late = late.lock().unwrap();
                if late.peek().is_some_and(|l| l.0.0 <= Instant::now()) {
                    late.pop()
                } else {
                    None
                }
            };
            match (ready, *guest.lock().unwrap()) {
                (Some(Reverse((_, _, true, raw))), _) => drop(outside.send(&raw)),
                (Some(Reverse((_, _, false, raw))), Some(to)) => drop(inside.send_to(&raw, to)),
                _ => std::thread::sleep(Duration::from_micros(300)),
            }
        }
    });
    Ok(port)
}

/// Segundos de CPU que este processo já gastou.
#[cfg(windows)]
fn cpu_seconds() -> f64 {
    use windows_sys::Win32::Foundation::FILETIME;
    use windows_sys::Win32::System::Threading::{GetCurrentProcess, GetProcessTimes};
    let mut t = [FILETIME {
        dwLowDateTime: 0,
        dwHighDateTime: 0,
    }; 4];
    let [a, b, kernel, user] = &mut t;
    // SAFETY: os quatro ponteiros são de variáveis vivas desta função.
    unsafe { GetProcessTimes(GetCurrentProcess(), a, b, kernel, user) };
    [t[2], t[3]]
        .iter()
        .map(|f| ((f.dwHighDateTime as u64) << 32 | f.dwLowDateTime as u64) as f64 / 1.0e7)
        .sum()
}

#[cfg(not(windows))]
fn cpu_seconds() -> f64 {
    f64::NAN
}

fn report(name: &str, seen: &[Seen]) {
    let mut late: Vec<u32> = seen
        .iter()
        .flat_map(|s| s.late_us.iter().copied())
        .collect();
    late.sort_unstable();
    let at = |p: f64| {
        late.get(((late.len().max(1) - 1) as f64 * p) as usize)
            .map_or(f64::NAN, |v| f64::from(*v) / 1_000.0)
    };
    let sent: u32 = seen.iter().map(|s| s.last + 1 - s.first).sum();
    let got: u32 = seen.iter().map(|s| s.got).sum();
    let gap = seen.iter().map(|s| s.longest_gap).max().unwrap_or(0);
    println!(
        "| {name} | {:.2} | {:.2} | {:.2} | {:.2} | {:.2} % | {gap} | {got} |",
        at(0.5),
        at(0.95),
        at(0.99),
        at(1.0),
        100.0 * f64::from(sent - got) / f64::from(sent.max(1))
    );
}

#[tokio::main]
async fn main() -> Result<(), Box<dyn std::error::Error>> {
    let args: Vec<String> = std::env::args().skip(1).collect();
    if args.first().is_some_and(|a| a == "convidado") {
        return guest(&args[1..]).await;
    }
    let number = |i: usize, or: f64| {
        args.get(i)
            .and_then(|a| a.parse::<f64>().ok())
            .unwrap_or(or)
    };
    let (people, seconds) = (number(0, 8.0) as u32, number(1, 60.0));
    let network: Vec<String> = (2..5).map(|i| number(i, 0.0).to_string()).collect();

    let table = Table::default();
    let hub = PeerHub::new(watcher(&table, Instant::now() + WARM_UP));
    let port = UdpSocket::bind("127.0.0.1:0")?.local_addr()?.port();
    let mut updates = hub.watch();
    let room = hub
        .host(HostOptions {
            session: "jogo".into(),
            name: "Host".into(),
            port,
            address: "127.0.0.1".into(),
            max_players: people,
            ..Default::default()
        })
        .await?;
    let total = WARM_UP + Duration::from_secs_f64(seconds);
    let started = Instant::now();
    let mut children: Vec<Child> = Vec::new();
    for n in 2..=people {
        let mut child = Command::new(std::env::current_exe()?);
        child
            .args([
                "convidado",
                &room.invite,
                &n.to_string(),
                &total.as_millis().to_string(),
            ])
            .args(&network);
        children.push(child.spawn()?);
    }
    let sending = send_poses(hub.clone(), 1, started + total);

    let note = vec![b'x'; 220];
    let lives = vec![b'x'; 600];
    let mut tick = tokio::time::interval(Duration::from_millis(100));
    let mut results: Vec<(u32, u32, Seen)> = Vec::new();
    let (mut before, mut after) = (None, None);
    let (mut fell, mut most) = (0u32, 0usize);
    // Folga para os resultados chegarem.
    while started.elapsed() < total + Duration::from_secs(5)
        && results.len() < ((people - 1) * (people - 1)) as usize
    {
        tokio::select! {
            _ = tick.tick() => {
                let now = started.elapsed();
                if now >= WARM_UP && before.is_none() {
                    before = Some((Instant::now(), cpu_seconds(), hub.traffic()));
                }
                if now >= total && after.is_none() {
                    after = Some((Instant::now(), cpu_seconds(), hub.traffic()));
                }
                if now < total {
                    let _ = hub.send(0, "lives", lives.clone());
                }
            }
            update = updates.recv() => match update?.update {
                Some(Update::JoinAsked(a)) => drop(hub.approve(a.peer, true, "")?),
                Some(Update::Room(r)) => {
                    most = most.max(r.peers.len());
                    fell += r.peers.iter().filter(|p| !p.ready).count() as u32;
                }
                Some(Update::Message(m)) if m.topic == "where" => {
                    for p in hub.state().peers.iter().filter(|p| p.id != 1 && p.id != m.peer) {
                        let _ = hub.send(p.id, "where", note.clone());
                    }
                }
                Some(Update::Message(m)) if m.topic == "resultado" => {
                    let v: Vec<u32> = m.data.chunks_exact(4).map(|b| u32::from_le_bytes([b[0], b[1], b[2], b[3]])).collect();
                    results.push((m.peer, v[0], Seen { first: v[1], last: v[2], got: v[3], longest_gap: v[4], late_us: v[5..].to_vec() }));
                }
                _ => {}
            },
        }
    }
    drop(sending.join());
    hub.leave("fim da medição");
    for mut c in children {
        c.wait()?;
    }

    let (Some((t0, cpu0, net0)), Some((t1, cpu1, net1))) = (before, after) else {
        return Err("tempo curto demais".into());
    };
    let took = (t1 - t0).as_secs_f64();
    let on_wire = |bytes: u64, datagrams: u64| (bytes + 28 * datagrams) as f64 / 1_000.0 / took;
    println!(
        "\n{people} pessoas, {took:.0} s, atraso/variação/perda por caminho: {}",
        network.join(" / ")
    );
    println!("entraram: {most}; quedas vistas: {fell}");
    println!(
        "host envia {:.0} KB/s ({:.1} Mbit/s), {:.0} pacotes/s; recebe {:.0} KB/s (sem os 28 bytes de IP/UDP)",
        on_wire(
            net1.sent - net0.sent,
            net1.datagrams_sent - net0.datagrams_sent
        ),
        on_wire(
            net1.sent - net0.sent,
            net1.datagrams_sent - net0.datagrams_sent
        ) * 8.0
            / 1_000.0,
        (net1.datagrams_sent - net0.datagrams_sent) as f64 / took,
        (net1.received - net0.received) as f64 / 1_000.0 / took
    );
    println!(
        "CPU do processo do host: {:.1} % de um núcleo\n",
        100.0 * (cpu1 - cpu0) / took
    );
    println!(
        "| Caminho (ms) | p50 | p95 | p99 | máx. | perda | maior falha seguida (quadros) | amostras |"
    );
    println!("| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |");
    let mine: Vec<Seen> = table.lock().unwrap().values().cloned().collect();
    report("convidado → host", &mine);
    let of = |from_host: bool| {
        results
            .iter()
            .filter(|r| (r.1 == 1) == from_host)
            .map(|r| r.2.clone())
            .collect::<Vec<_>>()
    };
    report("host → convidado", &of(true));
    if people > 2 {
        report("convidado → host → convidado", &of(false));
    }
    Ok(())
}

async fn guest(args: &[String]) -> Result<(), Box<dyn std::error::Error>> {
    let number = |i: usize| args[i].parse::<f64>().unwrap_or(0.0);
    let mut invite = Invite::decode(&args[0])?;
    let (delay, jitter, loss) = (number(3), number(4), number(5));
    if delay + jitter + loss > 0.0 {
        let host = SocketAddr::new(invite.address.parse()?, invite.port);
        invite.port = bad_network(host, delay, jitter, loss, number(1) as u64)?;
    }
    let started = Instant::now();
    let until = started + Duration::from_millis(number(2) as u64);
    let table = Table::default();
    let hub = PeerHub::new(watcher(&table, started + WARM_UP));
    let options = JoinOptions {
        session: "jogo".into(),
        name: format!("Convidado {}", args[1]),
        invite: invite.encode(),
        ..Default::default()
    };
    let me = hub.join(options).await?.self_peer;
    let sending = send_poses(hub.clone(), me, until);
    let mut second = tokio::time::interval(Duration::from_secs(1));
    while Instant::now() < until {
        second.tick().await;
        let _ = hub.send(1, "where", vec![b'x'; 220]);
    }
    drop(sending.join());
    tokio::time::sleep(Duration::from_millis(500)).await;
    let seen = table.lock().unwrap().clone();
    for (peer, s) in seen {
        // Até 15 mil amostras por mensagem de 64 KiB; o resto fica de fora por igual.
        let step = s.late_us.len() / 15_000 + 1;
        let numbers = [peer, s.first, s.last, s.got, s.longest_gap]
            .into_iter()
            .chain(s.late_us.into_iter().step_by(step));
        hub.send(1, "resultado", numbers.flat_map(u32::to_le_bytes).collect())?;
    }
    tokio::time::sleep(Duration::from_secs(2)).await;
    hub.leave("");
    Ok(())
}
