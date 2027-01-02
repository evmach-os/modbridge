//! De que lado cada grupo está. Um grupo (um clã, a polícia, os lobos) trata cada pessoa como amiga, neutra ou inimiga, pelos pontos dela: o
//! mesmo neutro pode gostar de uma e atacar a outra. Os grupos também brigam entre si, e um pode ser cada um por si.
//!
//! Onde o jogo tem facções e reputação, quem guarda os pontos no save é ele: o adaptador os lê ([`Sides::set`]) e só usa daqui a resposta.

use std::collections::{HashMap, HashSet};

/// Com estes pontos ou menos, é inimiga; e só deixa de ser acima do perdão. O mesmo para a amizade.
const HATED: i32 = -30;
const FORGIVEN: i32 = -10;
const LIKED: i32 = 50;
const COOLED: i32 = 30;
/// Ninguém vai além disto.
const MOST: i32 = 100;
/// O que se faz a um grupo conta também para os amigos dele, e ao contrário para os inimigos, nesta parte.
const SPREADS: i32 = 2;
const PLEASES: i32 = 3;

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum Stance {
    Friend,
    #[default]
    Neutral,
    Foe,
}

/// O que uma pessoa fez a alguém do grupo.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Act {
    Struck,
    Killed,
    /// Curou, libertou, deu algo.
    Helped,
    /// Derrubou quem o atacava.
    Defended,
}

impl Act {
    fn points(self) -> i32 {
        match self {
            Self::Struck => -15,
            Self::Killed => -45,
            Self::Helped => 20,
            Self::Defended => 30,
        }
    }
}

#[derive(Default)]
pub struct Sides {
    /// Como cada grupo começa com qualquer pessoa.
    starts: HashMap<String, i32>,
    loners: HashSet<String>,
    between: HashMap<(String, String), Stance>,
    people: HashMap<(String, u32), (i32, Stance)>,
}

fn next(now: Stance, points: i32) -> Stance {
    match now {
        _ if points <= HATED => Stance::Foe,
        _ if points >= LIKED => Stance::Friend,
        Stance::Foe if points <= FORGIVEN => Stance::Foe,
        Stance::Friend if points >= COOLED => Stance::Friend,
        _ => Stance::Neutral,
    }
}

impl Sides {
    /// Um grupo, e com quantos pontos ele começa com quem nunca viu. `alone` = cada um por si: atacam-se entre eles.
    pub fn group(&mut self, name: &str, starts: i32, alone: bool) {
        self.starts.insert(name.into(), starts.clamp(-MOST, MOST));
        if alone {
            self.loners.insert(name.into());
        } else {
            self.loners.remove(name);
        }
    }

    /// Como dois grupos se tratam, nos dois sentidos.
    pub fn relate(&mut self, a: &str, b: &str, stance: Stance) {
        self.between.insert((a.into(), b.into()), stance);
        self.between.insert((b.into(), a.into()), stance);
    }

    /// Os pontos que o próprio jogo diz.
    pub fn set(&mut self, group: &str, person: u32, points: i32) {
        let points = points.clamp(-MOST, MOST);
        let now = self.stance(group, person);
        let new = (points, next(now, points));
        self.people.insert((group.into(), person), new);
    }

    #[must_use]
    pub fn points(&self, group: &str, person: u32) -> i32 {
        let known = self.people.get(&(group.to_string(), person));
        known.map_or_else(
            || self.starts.get(group).copied().unwrap_or_default(),
            |k| k.0,
        )
    }

    /// A pessoa fez isto a alguém do grupo.
    pub fn did(&mut self, group: &str, person: u32, act: Act) {
        let much = act.points();
        let others = self.between.iter().filter(|((a, _), _)| a == group);
        let others = others.filter_map(|((_, b), s)| match s {
            _ if b == group => None,
            Stance::Friend => Some((b.clone(), much / SPREADS)),
            Stance::Foe => Some((b.clone(), -much / PLEASES)),
            Stance::Neutral => None,
        });
        let mut all: Vec<_> = others.collect();
        all.push((group.into(), much));
        for (name, much) in all {
            let points = self.points(&name, person) + much;
            self.set(&name, person, points);
        }
    }

    /// Como este grupo trata esta pessoa.
    #[must_use]
    pub fn stance(&self, group: &str, person: u32) -> Stance {
        let known = self.people.get(&(group.to_string(), person));
        known.map_or_else(
            || next(Stance::Neutral, self.points(group, person)),
            |k| k.1,
        )
    }

    /// Como alguém de um grupo trata alguém de outro, ou do mesmo.
    #[must_use]
    pub fn toward(&self, a: &str, b: &str) -> Stance {
        if a == b {
            return if self.loners.contains(a) {
                Stance::Foe
            } else {
                Stance::Friend
            };
        }
        let known = self.between.get(&(a.to_string(), b.to_string()));
        known.copied().unwrap_or_default()
    }

    /// Quem saiu da sala.
    pub fn forget(&mut self, person: u32) {
        self.people.retain(|(_, p), _| *p != person);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const ANA: u32 = 1;
    const BIA: u32 = 2;

    fn town() -> Sides {
        let mut s = Sides::default();
        s.group("aldeia", 0, false);
        s.group("guarda", 10, false);
        s.group("bandidos", -60, false);
        s.group("lobos", -60, true);
        s.relate("aldeia", "guarda", Stance::Friend);
        s.relate("aldeia", "bandidos", Stance::Foe);
        s
    }

    #[test]
    fn a_neutral_likes_one_person_and_attacks_the_other() {
        let mut s = town();
        assert_eq!(s.stance("aldeia", ANA), Stance::Neutral);
        s.did("aldeia", ANA, Act::Struck);
        assert_eq!(s.stance("aldeia", ANA), Stance::Neutral, "um acidente");
        s.did("aldeia", ANA, Act::Struck);
        assert_eq!(s.stance("aldeia", ANA), Stance::Foe);
        s.did("aldeia", BIA, Act::Defended);
        s.did("aldeia", BIA, Act::Helped);
        assert_eq!(s.stance("aldeia", BIA), Stance::Friend);
        assert_eq!(s.stance("aldeia", ANA), Stance::Foe);
    }

    #[test]
    fn what_is_done_to_a_group_reaches_its_friends_and_enemies() {
        let mut s = town();
        s.did("aldeia", ANA, Act::Killed);
        assert_eq!(s.points("guarda", ANA), 10 - 22);
        assert_eq!(s.points("bandidos", ANA), -60 + 15);
        assert_eq!(s.points("lobos", ANA), -60, "não são de ninguém");
    }

    #[test]
    fn a_stance_does_not_flicker() {
        let mut s = town();
        s.set("aldeia", ANA, -35);
        s.set("aldeia", ANA, -20);
        assert_eq!(s.stance("aldeia", ANA), Stance::Foe, "ainda não perdoou");
        s.set("aldeia", ANA, -5);
        assert_eq!(s.stance("aldeia", ANA), Stance::Neutral);
        s.forget(ANA);
        assert_eq!(s.points("aldeia", ANA), 0);
    }

    #[test]
    fn groups_fight_each_other_and_some_fight_themselves() {
        let s = town();
        assert_eq!(s.toward("bandidos", "aldeia"), Stance::Foe);
        assert_eq!(s.toward("aldeia", "aldeia"), Stance::Friend);
        assert_eq!(s.toward("lobos", "lobos"), Stance::Foe);
        assert_eq!(s.toward("lobos", "guarda"), Stance::Neutral);
    }
}
