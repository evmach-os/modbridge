//! Um Dark Souls III de mentira para testar o co-op sem o jogo: `almas_falsas 127.0.0.1:PORTA NOME X`.
//!
//! Pela entrada, uma ordem por linha: `anda X`, `vai X Y Z SEGUNDOS`, `poe ID X Y Z`, `mapa NOME`, `carrega 0|1`, `golpe ID VIDA`, `marca ID` (a pessoa fez aquilo
//! no mundo dela), `volta` (carregou um save anterior: nada foi feito) e `ver`, que escreve o mundo numa linha de JSON. O fim da
//! entrada fecha o jogo.

#[path = "../tests/falso/mod.rs"]
mod falso;

use std::io::BufRead;
use std::time::Duration;

use falso::{Game, start};

/// As mesmas da DLL.
const CAPABILITIES: [&str; 8] = [
    "player.query",
    "player.chat",
    "npc.query",
    "world.query",
    "coop.pose",
    "coop.puppet",
    "coop.combat",
    "coop.progress",
];

fn main() {
    let args: Vec<String> = std::env::args().collect();
    let [_, address, name, x] = &args[..] else {
        eprintln!("uso: almas_falsas 127.0.0.1:PORTA NOME X");
        std::process::exit(2);
    };
    assert!(address.starts_with("127.0.0.1:"), "só neste computador");
    let game = Game::open(
        address.clone(),
        &CAPABILITIES,
        start(name, x.parse().expect("X")),
    );
    // Um chefe a mais, para quem já derrotou o primeiro no save de teste.
    let boss = (true, "Vordt do Vale Boreal".to_string(), false);
    game.fake.world().marks.insert(13_000_800, boss);
    // E um inimigo longe de tudo, para o teste com o jogo de verdade.
    let mut far = game.fake.world().people[&falso::HOLLOW].clone();
    far.at[0] = 500.0;
    game.fake.world().people.insert(0x1004_002E, far);
    for line in std::io::stdin().lock().lines().map_while(Result::ok) {
        let words: Vec<&str> = line.split_whitespace().collect();
        let number = |i: usize| words.get(i).and_then(|w| w.parse::<f32>().ok());
        let whole = |i: usize| words.get(i).and_then(|w| w.parse::<u32>().ok());
        let mut w = game.fake.world();
        match words.first().copied() {
            Some("anda") => w.me().at[0] = number(1).unwrap_or(0.0),
            Some("vai") => {
                let from = w.me().at;
                drop(w);
                let steps = (number(4).unwrap_or(1.0) * 60.0).max(1.0);
                for i in 1..=steps as u32 {
                    let t = i as f32 / steps;
                    let to = |k: usize| number(k + 1).unwrap_or(from[k]);
                    let at = std::array::from_fn(|k| from[k] + (to(k) - from[k]) * t);
                    game.fake.world().me().at = at;
                    std::thread::sleep(Duration::from_millis(16));
                }
            }
            Some("poe") => {
                let at = std::array::from_fn(|k| number(k + 2).unwrap_or(0.0));
                let who = whole(1).and_then(|id| w.people.get_mut(&id));
                if let Some(p) = who {
                    p.at = at;
                }
            }
            Some("mapa") => w.place = words.get(1).copied().unwrap_or_default().into(),
            Some("carrega") => w.loading = whole(1) == Some(1),
            Some("golpe") => w.strike(whole(1).unwrap_or(0), number(2).unwrap_or(0.0) as i32),
            Some("ataca") => {
                w.me().striking = true;
                drop(w);
                std::thread::sleep(Duration::from_millis(500));
                game.fake.world().me().striking = false;
            }
            Some("marca") => {
                let mark = whole(1).and_then(|id| w.marks.get_mut(&id));
                if let Some(mark) = mark {
                    mark.2 = true;
                }
            }
            Some("volta") => w.marks.values_mut().for_each(|m| m.2 = false),
            Some("ver") => println!("{}", json(&w)),
            _ => {}
        }
    }
}

fn json(w: &falso::World) -> String {
    let people = w.people.iter().map(|(id, p)| {
        format!(
            "{{\"id\":{id},\"name\":{:?},\"x\":{},\"health\":{},\"friend\":{},\"made\":{},\"z\":{},\"strikes\":{}}}",
            p.name, p.at[0], p.health[0], p.friend, p.made, p.at[2], p.strikes
        )
    });
    let marks = w.marks.iter().filter(|(_, m)| m.2).map(|(id, _)| id);
    let far = w.far.iter().filter(|(_, on)| **on).map(|(id, _)| id);
    let marks = marks.chain(far).map(u32::to_string);
    let said = w.said.iter().map(|t| format!("{t:?}"));
    format!(
        "{{\"people\":[{}],\"marks\":[{}],\"said\":[{}]}}",
        people.collect::<Vec<_>>().join(","),
        marks.collect::<Vec<_>>().join(","),
        said.collect::<Vec<_>>().join(",")
    )
}
