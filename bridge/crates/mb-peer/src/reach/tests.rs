use super::*;

const SECRET: [u8; 16] = [3; 16];

fn signals(r: &mut Reach) -> Vec<Vec<u8>> {
    let events = std::mem::take(&mut r.events).into_iter();
    events
        .filter_map(|e| match e {
            Event::Signal(_, raw) => Some(raw),
            Event::RelayLost => None,
        })
        .collect()
}

/// Host e convidado que já trocaram o primeiro sinal.
fn pair(now: Instant) -> (Reach, Reach) {
    let mut host = Reach::new(1, SECRET, vec![9; 32], false);
    let mut guest = Reach::new(2, SECRET, Vec::new(), false);
    let place = |s: &str| vec![s.parse().unwrap()];
    host.configure(Vec::new(), None, false, place("192.168.0.1:5"), now);
    guest.configure(Vec::new(), None, false, place("192.168.0.2:6"), now);
    host.expect(2, true, now).unwrap();
    guest.expect(1, true, now).unwrap();
    host.tick(now);
    guest.tick(now);
    for raw in signals(&mut guest) {
        assert!(host.signal(2, &raw, now));
    }
    for raw in signals(&mut host) {
        assert!(guest.signal(1, &raw, now));
    }
    (host, guest)
}

#[test]
fn a_signal_only_opens_for_who_it_was_meant() {
    let now = Instant::now();
    let (mut host, mut guest) = pair(now);
    assert_eq!(guest.fingerprint_of(1), Some([9; 32]));
    guest.configure(Vec::new(), None, false, Vec::new(), now);
    guest.tick(now);
    let raw = signals(&mut guest).remove(0);
    assert!(!raw.windows(4).any(|w| w == [192, 168, 0, 2]), "cifrado");

    let mut touched = raw.clone();
    *touched.last_mut().unwrap() ^= 1;
    assert!(!host.signal(2, &touched, now), "alterado no caminho");
    assert!(!host.signal(3, &raw, now), "de outra vaga");
    let mut stranger = Reach::new(1, [4; 16], Vec::new(), false);
    stranger.expect(2, true, now).unwrap();
    assert!(!stranger.signal(2, &raw, now), "de outra sala");
    assert!(host.signal(2, &raw, now));
    for junk in [&[][..], &[1; 11], &[1; 40]] {
        assert!(!host.signal(2, junk, now));
    }
}

#[test]
fn an_address_is_only_used_after_it_answers() {
    let now = Instant::now();
    let (mut host, mut guest) = pair(now);
    let (at_host, at_guest): (SocketAddr, SocketAddr) = (
        "192.168.0.1:5".parse().unwrap(),
        "192.168.0.2:6".parse().unwrap(),
    );
    host.tick(now);
    let (to, ping) = host.packets.pop().unwrap();
    assert_eq!((to, host.path(2, now)), (at_guest, Path::None));
    assert_eq!(host.owner(at_guest), None);

    let mut forged = ping.clone();
    forged[5] ^= 1;
    guest.packets.clear();
    guest.receive(at_host, &forged, now);
    assert!(guest.packets.is_empty(), "sonda forjada não tem resposta");
    guest.receive(at_host, &ping, now);
    let (_, pong) = guest.packets.pop().unwrap();
    assert!(
        pong.len() <= ping.len(),
        "nunca responde mais do que recebeu"
    );

    host.receive("198.51.100.9:1".parse().unwrap(), &pong, now);
    assert_eq!(host.path(2, now), Path::None, "veio de outro lugar");
    host.receive(at_guest, &pong, now);
    assert_eq!(
        (host.path(2, now), host.owner(at_guest)),
        (Path::Direct, Some(2))
    );
    assert_eq!(host.target(2, now), Some((at_guest, None)));
}

#[test]
fn useless_or_dangerous_addresses_are_not_tried() {
    let ok = |s: &str| usable(&s.parse().unwrap(), false);
    for good in [
        "192.168.0.4:1",
        "26.1.2.3:9",
        "100.64.0.1:9",
        "[2001:db8::1]:9",
    ] {
        assert!(ok(good), "{good}");
    }
    for bad in [
        "127.0.0.1:9",
        "0.0.0.0:9",
        "224.0.0.1:9",
        "255.255.255.255:9",
        "169.254.1.1:9",
        "240.77.66.2:1",
        "8.8.8.8:0",
        "[::1]:9",
        "[fe80::1]:9",
        "[fd00::1]:9",
        "[ff02::1]:9",
        "[::ffff:127.0.0.1]:9",
    ] {
        assert!(!ok(bad), "{bad}");
    }
}
