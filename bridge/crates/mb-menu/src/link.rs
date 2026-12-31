//! A sala do co-op no menu, pela ligação com o ModBridge (CONTRACTS §26.14).

use mb_shim::v1::CoopMenu;

use crate::room::{Asks, Person, Room};

/// Os nomes vêm de outros computadores, e a linha tem fim.
const NAME: usize = 24;

/// Antes de o jogo se ligar ao ModBridge.
pub fn serve() {
    crate::room::connect(|wish| {
        let (action, peer) = wish.words();
        mb_shim::menu::ask(action, peer)
    });
    mb_shim::menu::serve(|room| {
        crate::set_room(room.map(read));
        if let Some(notice) = room.map(|r| r.notice.trim()).filter(|n| !n.is_empty()) {
            crate::note(notice);
        }
    });
}

fn read(told: &CoopMenu) -> Room {
    Room {
        open: told.open,
        people: (told.people.iter())
            .map(|p| Person {
                name: name(&p.name),
                ping: p.ping_ms,
                loss: p.loss,
                me: p.me,
            })
            .collect(),
        asks: (told.asks.iter())
            .map(|a| Asks {
                peer: a.peer.clone(),
                name: name(&a.name),
            })
            .collect(),
        can_open: told.can_open,
        can_invite: told.can_invite,
        can_copy: told.can_copy,
    }
}

fn name(told: &str) -> String {
    let clean: String = told.chars().filter(|c| !c.is_control()).collect();
    let clean = clean.trim();
    if clean.is_empty() {
        "Alguém".into()
    } else if clean.chars().count() <= NAME {
        clean.into()
    } else {
        clean.chars().take(NAME - 1).chain(['…']).collect()
    }
}

#[cfg(test)]
mod tests {
    use mb_shim::v1::{CoopMenuAsk, CoopMenuPerson};

    use super::*;

    #[test]
    fn names_from_other_computers_fit_the_line() {
        let person = |name: &str, ping_ms, me| CoopMenuPerson {
            name: name.into(),
            ping_ms,
            loss: ping_ms.map(|_| 0.005),
            me,
        };
        let room = read(&CoopMenu {
            open: true,
            people: vec![
                person("Ana", None, true),
                person(&"é".repeat(300), Some(75), false),
            ],
            asks: vec![CoopMenuAsk {
                peer: "7".into(),
                name: "Bia\n\u{7}".into(),
            }],
            can_copy: true,
            ..CoopMenu::default()
        });
        assert!(room.open && room.can_copy && !room.can_open && room.people[0].me);
        assert_eq!(room.people[1].name.chars().count(), NAME);
        assert_eq!(room.people[1].ping, Some(75));
        assert_eq!(room.people[1].loss, Some(0.005));
        assert_eq!((&*room.asks[0].peer, &*room.asks[0].name), ("7", "Bia"));
        assert_eq!(name(" \t"), "Alguém");
    }
}
