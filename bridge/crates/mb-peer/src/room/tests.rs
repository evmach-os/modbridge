//! Salas de verdade em 127.0.0.1, cada uma na sua porta.

use mb_proto::v1::{CoopBody, CoopLimb, CoopPose};

use super::*;

type Seen = Arc<Mutex<Vec<CoopPoseFrame>>>;

fn hub() -> (Arc<PeerHub>, Seen) {
    let seen = Seen::default();
    let to = seen.clone();
    (PeerHub::new(move |_, frame| to.lock().push(frame)), seen)
}

async fn host(max_players: u32, max_speed: f32) -> (Arc<PeerHub>, Seen, String) {
    let (hub, seen) = hub();
    let mut tries = 0;
    let invite = loop {
        let free = std::net::UdpSocket::bind("127.0.0.1:0").unwrap();
        let options = HostOptions {
            session: "jogo".into(),
            name: "Ana".into(),
            port: free.local_addr().unwrap().port(),
            address: "127.0.0.1".into(),
            max_players,
            max_speed,
            ..Default::default()
        };
        drop(free);
        match hub.host(options).await {
            Ok(room) => break room.invite,
            // Outro teste pode pegar a porta neste meio-tempo.
            Err(e) if tries == 5 => panic!("{e}"),
            Err(_) => tries += 1,
        }
    };
    let (approver, mut updates) = (hub.clone(), hub.watch());
    tokio::spawn(async move {
        while let Ok(u) = updates.recv().await {
            if let Some(Update::JoinAsked(a)) = u.update {
                let _ = approver.approve(a.peer, true, "");
            }
        }
    });
    (hub, seen, invite)
}

async fn guest(invite: &str) -> Result<(Arc<PeerHub>, Seen, u32), PeerError> {
    let (hub, seen) = hub();
    let options = JoinOptions {
        session: "jogo".into(),
        name: "Bia".into(),
        invite: invite.into(),
        ..Default::default()
    };
    let room = hub.join(options).await?;
    Ok((hub, seen, room.self_peer))
}

pub async fn until(what: &str, ok: impl Fn() -> bool) {
    for _ in 0..500 {
        if ok() {
            return;
        }
        tokio::time::sleep(Duration::from_millis(10)).await;
    }
    panic!("não aconteceu: {what}");
}

fn limb(x: i32, y: i32) -> Option<CoopLimb> {
    Some(CoopLimb {
        x,
        y,
        z: 0,
        turn: mb_coop_pose::pack_turn([0.0, 0.0, 0.0, 1.0]).unwrap(),
        fingers: 0,
    })
}

pub fn frame(peer: u32, seq: u32, x: f32, body: Option<CoopBody>) -> CoopPoseFrame {
    let poses = vec![CoopPose {
        key: peer << 24 | 1,
        x,
        body,
        ..Default::default()
    }];
    CoopPoseFrame {
        peer: 0,
        seq,
        time_ms: seq * 30,
        world: "mapa".into(),
        poses,
    }
}

#[tokio::test(flavor = "multi_thread")]
async fn eight_people_see_each_other_and_the_ninth_waits_outside() {
    let (host_hub, host_seen, invite) = host(8, 0.0).await;
    let entering: Vec<_> = (0..7)
        .map(|_| {
            tokio::spawn({
                let i = invite.clone();
                async move { guest(&i).await }
            })
        })
        .collect();
    let mut guests = Vec::new();
    for e in entering {
        guests.push(e.await.unwrap().unwrap());
    }
    let mut ids: Vec<u32> = guests.iter().map(|g| g.2).collect();
    ids.sort_unstable();
    assert_eq!(ids, [2, 3, 4, 5, 6, 7, 8]);
    assert!(
        guest(&invite)
            .await
            .is_err_and(|e| e.to_string().contains("cheia"))
    );

    // Uns com mãos, outros só com o corpo, na mesma sala.
    for (hub, _, id) in &guests {
        let body = (id % 2 == 0).then(|| CoopBody {
            head: limb(0, 1_700),
            left: limb(-300, 1_200),
            right: None,
        });
        until("a pose chegar a todos", || {
            hub.poses("jogo", frame(*id, 1, 1.0, body));
            let all = guests
                .iter()
                .filter(|g| g.2 != *id)
                .map(|g| &g.1)
                .chain([&host_seen]);
            all.into_iter().all(|s| {
                s.lock()
                    .iter()
                    .any(|f| f.peer == *id && f.poses[0].body == body)
            })
        })
        .await;
    }
    until("a lista chegar", || {
        guests
            .iter()
            .all(|g| g.0.state().peers.len() == 8 && g.0.state().max_players == 8)
    })
    .await;
    assert!(host_hub.traffic().sent > 0);
    host_hub.leave("fim");
}

#[tokio::test(flavor = "multi_thread")]
async fn a_room_for_this_computer_is_not_open_to_the_network() {
    let (host_hub, _, invite) = host(2, 0.0).await;
    let (hub, _, _) = guest(&invite).await.unwrap();
    for h in [&host_hub, &hub] {
        assert!(
            h.room
                .lock()
                .as_ref()
                .unwrap()
                .endpoint
                .local_addr()
                .unwrap()
                .ip()
                .is_loopback()
        );
    }
    for (address, here) in [
        ("localhost", true),
        ("26.1.2.3", false),
        ("192.168.0.9", false),
        ("pc-da-ana", false),
    ] {
        assert_eq!(listen_on(address).is_loopback(), here);
    }
    host_hub.leave("");
}

#[tokio::test(flavor = "multi_thread")]
async fn the_host_chooses_the_size() {
    for (asked, fits) in [(0, 4), (1, 2), (2, 2), (4, 4), (8, 8), (99, 8)] {
        let (hub, _, _) = host(asked, 0.0).await;
        assert_eq!(hub.state().max_players, fits);
        hub.leave("");
    }
}

#[tokio::test(flavor = "multi_thread")]
async fn an_impossible_hand_is_dropped_and_the_room_goes_on() {
    let (host_hub, seen, invite) = host(2, 0.0).await;
    let (hub, _, id) = guest(&invite).await.unwrap();
    let ghost = CoopBody {
        head: limb(0, 1_700),
        left: limb(-9_000, 1_200),
        right: None,
    };
    for seq in 1..20 {
        hub.poses("jogo", frame(id, seq, 1.0, Some(ghost)));
    }
    until("a pose boa chegar", || {
        hub.poses("jogo", frame(id, 99, 1.0, None));
        !seen.lock().is_empty()
    })
    .await;
    assert!(seen.lock().iter().all(|f| f.poses[0].body.is_none()));
    assert!(host_hub.state().peers.iter().all(|p| p.ready));
    host_hub.leave("");
}

#[tokio::test(flavor = "multi_thread")]
async fn a_faster_game_gets_a_higher_limit() {
    for (max_speed, passes) in [(0.0, false), (120.0, true)] {
        let (host_hub, seen, invite) = host(2, max_speed).await;
        let (hub, _, id) = guest(&invite).await.unwrap();
        until("a primeira pose", || {
            hub.poses("jogo", frame(id, 1, 0.0, None));
            !seen.lock().is_empty()
        })
        .await;
        // 85 m em 0,8 s: 68 m na folga de 120 m/s, demais para 60 m/s.
        tokio::time::sleep(Duration::from_millis(800)).await;
        hub.poses("jogo", frame(id, 2, 85.0, None));
        tokio::time::sleep(Duration::from_millis(100)).await;
        assert_eq!(seen.lock().iter().any(|f| f.poses[0].x == 85.0), passes);
        host_hub.leave("");
    }
}

#[tokio::test(flavor = "multi_thread")]
async fn whoever_has_the_invite_sees_the_rules_before_entering() {
    let (host_hub, _, invite) = host(8, 0.0).await;
    let mut updates = host_hub.watch();
    let (visitor, _) = hub();
    host_hub.describe(b"{\"loot\":\"Each\"}".to_vec()).unwrap();
    let info = visitor.peek(&invite).await.unwrap();
    assert_eq!(
        (info.host_name.as_str(), info.players, info.max_players),
        ("Ana", 1, 8)
    );
    assert_eq!(info.rules, b"{\"loot\":\"Each\"}");
    host_hub.describe(b"outra".to_vec()).unwrap();
    assert_eq!(visitor.peek(&invite).await.unwrap().rules, b"outra");
    assert_eq!(host_hub.state().peers.len(), 1, "olhar não é entrar");
    while let Ok(u) = updates.try_recv() {
        assert!(
            !matches!(u.update, Some(Update::JoinAsked(_))),
            "olhar não incomoda o host"
        );
    }

    // Sem o segredo certo não se vê nada.
    let mut wrong = Invite::decode(&invite).unwrap();
    wrong.secret[0] ^= 1;
    assert!(
        visitor
            .peek(&wrong.encode())
            .await
            .is_err_and(|e| e.to_string().contains("não é desta sala"))
    );
    assert!(visitor.peek("MB1-X").await.is_err());
    assert!(matches!(
        visitor.describe(Vec::new()),
        Err(PeerError::NoRoom)
    ));
    assert!(matches!(
        host_hub.describe(vec![0; MAX_RULES + 1]),
        Err(PeerError::TooBig)
    ));
    let (hub, _, _) = guest(&invite).await.unwrap();
    assert!(matches!(hub.describe(Vec::new()), Err(PeerError::NotHost)));
    host_hub.leave("");
}

#[tokio::test(flavor = "multi_thread")]
async fn an_ask_from_before_the_host_listens_is_not_lost() {
    let (host_hub, _) = hub();
    let port = std::net::UdpSocket::bind("127.0.0.1:0")
        .unwrap()
        .local_addr()
        .unwrap()
        .port();
    let options = HostOptions {
        session: "jogo".into(),
        name: "Ana".into(),
        port,
        address: "127.0.0.1".into(),
        max_players: 2,
        ..Default::default()
    };
    let invite = host_hub.host(options).await.unwrap().invite;
    let joining = tokio::spawn(async move { guest(&invite).await.map(|(hub, _, id)| (hub, id)) });
    until("o pedido chegou", || {
        host_hub
            .room
            .lock()
            .as_ref()
            .is_some_and(|r| !r.asking.is_empty())
    })
    .await;

    let (asks, _) = host_hub.watch_asks();
    let [
        CoopUpdate {
            update: Some(Update::JoinAsked(ask)),
        },
    ] = &asks[..]
    else {
        panic!("{asks:?}")
    };
    assert_eq!((ask.peer, ask.name.as_str()), (2, "Bia"));
    host_hub.approve(ask.peer, true, "").unwrap();
    assert!(host_hub.watch_asks().0.is_empty(), "já respondido");
    assert_eq!(joining.await.unwrap().unwrap().1, 2);
    host_hub.leave("");
}

#[tokio::test(flavor = "multi_thread")]
async fn another_version_is_told_why_and_the_room_goes_on() {
    let (host_hub, _, invite) = host(4, 0.0).await;
    let invite_data = Invite::decode(&invite).unwrap();
    let mut endpoint = Endpoint::client(SocketAddr::from((Ipv4Addr::LOCALHOST, 0))).unwrap();
    endpoint.set_default_client_config(
        tls::client(
            invite_data.fingerprint,
            &tls::Identity::new().unwrap(),
            false,
        )
        .unwrap(),
    );
    for peek in [false, true] {
        let old = wire::Join {
            secret: invite_data.secret.to_vec(),
            protocol_minor: mb_proto::PROTOCOL_MINOR - 1,
            peek,
            ..Default::default()
        };
        let answer = talk(&endpoint, &invite_data, old, HELLO).await;
        assert!(answer.is_err_and(|e| e.to_string().contains("mesma versão")));
    }
    assert!(guest(&invite).await.is_ok());
    host_hub.leave("");
}

#[tokio::test(flavor = "multi_thread")]
async fn the_room_outlives_the_game_and_takes_it_back() {
    let (host_hub, host_seen, invite) = host(4, 0.0).await;
    let (bia, bia_seen, id) = guest(&invite).await.unwrap();
    host_hub.session_closed("outro jogo");
    assert_eq!(host_hub.state().session, "jogo");

    host_hub.session_closed("jogo");
    bia.session_closed("jogo");
    let room = host_hub.state();
    assert_eq!((room.session.as_str(), room.peers.len()), ("", 2));
    host_hub.send(id, "oi", vec![1]).unwrap();
    for _ in 0..5 {
        bia.poses("", frame(id, 1, 1.0, None));
        bia.poses("jogo", frame(id, 1, 1.0, None));
        tokio::time::sleep(Duration::from_millis(20)).await;
    }
    assert!(host_seen.lock().is_empty(), "sem jogo não há pose");

    // A Bia reabre primeiro; o host ainda não tem a quem entregar.
    let open = |session: &str| AttachOptions {
        session: session.into(),
        ..Default::default()
    };
    bia.attach(open("jogo-2")).unwrap();
    bia.poses("jogo-2", frame(id, 2, 1.0, None));
    tokio::time::sleep(Duration::from_millis(100)).await;
    assert!(host_seen.lock().is_empty());
    host_hub.attach(open("jogo-3")).unwrap();
    until("as poses de volta, nos dois sentidos", || {
        bia.poses("jogo-2", frame(id, 3, 1.0, None));
        host_hub.poses("jogo-3", frame(1, 3, 1.0, None));
        !host_seen.lock().is_empty() && !bia_seen.lock().is_empty()
    })
    .await;

    host_hub.leave("");
    assert!(host_hub.attach(open("jogo")).is_err());
}

#[test]
fn a_closed_game_is_compared_only_by_what_both_know() {
    let list = |all: &[(&str, &str)]| -> HashMap<String, String> {
        (all.iter().map(|(k, v)| (k.to_string(), v.to_string()))).collect()
    };
    let open = list(&[("jogo", "x"), ("versão do jogo", "2"), ("ModBridge", "1")]);
    let closed = list(&[("jogo", "x"), ("ModBridge", "1"), (INCOMPLETE, "sim")]);
    assert_eq!(difference(&open, &closed), None);
    assert_eq!(difference(&closed, &open), None);
    let other = list(&[("jogo", "y"), ("ModBridge", "1"), (INCOMPLETE, "sim")]);
    assert!(difference(&open, &other).unwrap().contains("jogo (host: x"));
    // Com os dois abertos, o que falta continua contando.
    assert!(difference(&open, &list(&[("jogo", "x")])).is_some());
}

#[test]
fn the_loss_is_of_the_last_packets_and_waits_for_enough_of_them() {
    let mut loss = super::Loss::default();
    loss.see(9, 1);
    assert_eq!(loss.told(), super::Loss::UNKNOWN);
    loss.see(200, 2);
    assert_eq!(loss.told(), 0.01);
    loss.see(300, 90); // ainda juntando os próximos
    assert_eq!(loss.told(), 0.01);
    loss.see(400, 102);
    assert_eq!(loss.told(), 0.5);
    loss.see(600, 102);
    assert_eq!(loss.told(), 0.0);
    // Caiu e voltou: outra ligação, outra conta.
    loss.see(5, 0);
    assert_eq!(loss.told(), super::Loss::UNKNOWN);
    // O que o host conta dos outros; um valor sem sentido não passa.
    assert_eq!(super::Loss::heard(0.25).told(), 0.25);
    assert_eq!(super::Loss::heard(-1.0).told(), super::Loss::UNKNOWN);
    assert_eq!(super::Loss::heard(f64::NAN).told(), super::Loss::UNKNOWN);
}

/// Uma medida, e não uma prova: `cargo test -p mb-peer -- --ignored --nocapture quanto_custa`. O que chega das poses em redes cada vez piores.
#[tokio::test(flavor = "multi_thread")]
#[ignore = "medida, leva um minuto"]
async fn quanto_custa_uma_rede_ruim() {
    let wired = crate::Rough::wired(200.0);
    let nets = [
        ("200 ms, boa", wired),
        ("perda de 5 %", crate::Rough { loss: 5.0, ..wired }),
        (
            "perda de 20 %",
            crate::Rough {
                loss: 20.0,
                ..wired
            },
        ),
        (
            "engasgo de 800 ms a cada 4 s",
            crate::Rough {
                hiccup_ms: 800.0,
                hiccup_every_ms: 4_000.0,
                ..wired
            },
        ),
        (
            "some por 8 s a cada 13 s",
            crate::Rough {
                hiccup_ms: 8_000.0,
                hiccup_every_ms: 13_000.0,
                loss: 3.0,
                ..wired
            },
        ),
    ];
    for (name, net) in nets {
        let (a, _, invite) = host(2, 0.0).await;
        let mut far = Invite::decode(&invite).unwrap();
        let to = SocketAddr::new(far.address.parse().unwrap(), far.port);
        far.port = net.stand_before(to, 7).unwrap();
        let asked = Instant::now();
        let (b, seen, _) = match guest(&far.encode()).await {
            Ok(b) => b,
            Err(e) => {
                println!("{name}: poses 0, não entrou em {:?}: {e}", asked.elapsed());
                continue;
            }
        };
        let (begun, mut sent, mut told) = (Instant::now(), 0u32, 0u32);
        let mut updates = b.watch();
        let heard = tokio::spawn(async move {
            let (mut n, mut worst) = (0u32, 0u128);
            let end = tokio::time::Instant::now() + Duration::from_secs(32);
            while let Ok(Ok(u)) = tokio::time::timeout_at(end, updates.recv()).await {
                if let Some(Update::Message(m)) = u.update {
                    let at: u128 = std::str::from_utf8(&m.data).unwrap().parse().unwrap();
                    (n, worst) = (n + 1, worst.max(begun.elapsed().as_millis() - at));
                }
            }
            (n, worst)
        });
        let mut tick = tokio::time::interval(Duration::from_millis(33));
        while begun.elapsed() < Duration::from_secs(25) {
            tick.tick().await;
            a.poses("jogo", frame(HOST_ID, sent + 1, 0.0, None));
            sent += 1;
            if sent % 6 == 0
                && a.send(0, "t", begun.elapsed().as_millis().to_string().into_bytes())
                    .is_ok()
            {
                told += 1;
            }
        }
        tokio::time::sleep(Duration::from_secs(1)).await;
        let line = b.room.lock().as_ref().and_then(|r| {
            let link = r.members.get(&HOST_ID)?.link.as_ref()?;
            Some(link.watch.lock().line())
        });
        let got = seen.lock().len();
        let (n, worst) = heard.await.unwrap();
        println!(
            "{name}: poses {got} de {sent}; avisos {n} de {told}, o mais lento {worst} ms; {line:?}"
        );
    }
}
