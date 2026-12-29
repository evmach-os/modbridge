//! Uma internet de mentira na frente de uma sala deste computador: `fio CONVITE [PING]`. Escreve o convite que o convidado deve usar e fica
//! aberto até a entrada fechar. Serve a qualquer jogo: quem hospeda e quem entra não sabem que ela existe.

use std::net::SocketAddr;

use mb_peer::{Invite, Rough};

fn main() {
    let mut args = std::env::args().skip(1);
    let mut invite =
        Invite::decode(&args.next().expect("uso: fio CONVITE [PING]")).expect("convite");
    let ping = args
        .next()
        .map_or(75.0, |p| p.parse().expect("o ping, em ms"));
    let host = SocketAddr::new(invite.address.parse().expect("um ip"), invite.port);
    assert!(host.ip().is_loopback(), "só neste computador");
    let mut net = Rough::wired(ping);
    // `MODBRIDGE_FIO=PERDA_% ENGASGO_MS A_CADA_MS`: uma internet pior que a de costume.
    let worse = std::env::var("MODBRIDGE_FIO").unwrap_or_default();
    let worse: Vec<f64> = worse
        .split_whitespace()
        .filter_map(|n| n.parse().ok())
        .collect();
    if let [loss, hiccup, every] = worse[..] {
        (net.loss, net.hiccup_ms, net.hiccup_every_ms) = (loss, hiccup, every);
    }
    invite.port = net.stand_before(host, 7).expect("porta livre");
    println!("{}", invite.encode());
    std::io::copy(&mut std::io::stdin(), &mut std::io::sink()).ok();
}
