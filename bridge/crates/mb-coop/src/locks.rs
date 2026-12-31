//! Que marcas do mundo destrancam uma passagem. Muitos jogos não guardam "destrancada" na porta: cada tranca tem regras que olham marcas de
//! outras coisas (o buraco da chave, a barra do outro lado, uma porta que alguém abriu). Quem divide só as coisas que conhece pelo nome
//! deixa uma tranca de fora sem saber. Aqui a lista sai das próprias regras: o jogo as lê, e a sala divide toda marca que só destranca.
//!
//! A chave usada num jogo liga a marca dele; a marca passa aos outros, e a chave de cada um fica com ele: ninguém a gasta duas vezes nem fica
//! sem a que ainda precisa. O que já estava destrancado num save antigo não é novidade, e não passa.

use std::collections::{BTreeMap, BTreeSet};

/// Uma regra de uma tranca.
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct Rule {
    /// Quando ela vale, a passagem fica trancada; senão, livre.
    pub locks: bool,
    /// As marcas que ela olha, e como cada uma tem de estar para ela valer.
    pub looks: Vec<(u32, bool)>,
}

/// O que se achou nas regras de todas as trancas.
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct Found {
    /// Ligada, só destranca: divide-se.
    pub opens: BTreeSet<u32>,
    /// Ligada, tranca alguma passagem: dividida, prenderia quem ainda não passou. Fica para o jogo decidir por outra regra.
    pub shuts: BTreeSet<u32>,
}

pub fn find<'a>(all: impl IntoIterator<Item = &'a Rule>) -> Found {
    let mut found = Found::default();
    for rule in all {
        for (mark, on) in &rule.looks {
            // "Trancada enquanto desligada" e "livre quando ligada" são a mesma coisa.
            match rule.locks == *on {
                true => found.shuts.insert(*mark),
                false => found.opens.insert(*mark),
            };
        }
    }
    found.opens.retain(|mark| !found.shuts.contains(mark));
    found
}

/// Como está cada marca que destranca. As desligadas também contam: só se nota a que se liga jogando de quem já era conhecida desligada.
#[derive(Debug, Default)]
pub struct Locks {
    marks: BTreeMap<u32, bool>,
    asked: BTreeSet<u32>,
}

impl Locks {
    pub fn new(opens: &BTreeSet<u32>) -> Self {
        Self {
            marks: opens.iter().map(|m| (*m, false)).collect(),
            asked: BTreeSet::new(),
        }
    }

    pub fn has(&self, mark: u32) -> bool {
        self.marks.contains_key(&mark)
    }

    /// Uma leitura do jogo.
    pub fn read(&mut self, mark: u32, on: bool) {
        if let Some(now) = self.marks.get_mut(&mark) {
            *now = on;
            if on {
                self.asked.remove(&mark);
            }
        }
    }

    pub fn all(&self) -> impl Iterator<Item = (u32, bool)> {
        self.marks.iter().map(|(m, on)| (*m, *on))
    }

    /// Um amigo a ligou jogando. Verdadeiro = é uma das nossas, e o jogo tem de a ligar aqui, com o lugar dela carregado ou não.
    pub fn ask(&mut self, mark: u32) -> bool {
        let ours = self.marks.get(&mark);
        if ours == Some(&false) {
            self.asked.insert(mark);
        }
        ours.is_some()
    }

    /// As que um amigo ligou e o jogo daqui ainda não mostrou ligadas: pedir de novo não faz mal.
    pub fn owed(&self) -> impl Iterator<Item = u32> {
        self.asked.iter().copied()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn rule(locks: bool, looks: &[(u32, bool)]) -> Rule {
        Rule {
            locks,
            looks: looks.to_vec(),
        }
    }

    #[test]
    fn a_mark_that_only_unlocks_is_shared() {
        let all = [
            rule(true, &[(1, false)]),
            rule(true, &[(2, false), (3, false)]),
            rule(false, &[(4, true)]),
            // Trancada quando ligada: a porta que se fecha atrás de quem passou.
            rule(true, &[(5, true)]),
            // Destranca uma e tranca outra.
            rule(true, &[(6, false)]),
            rule(true, &[(6, true)]),
            rule(false, &[(7, false)]),
        ];
        let found = find(&all);
        assert_eq!(found.opens, BTreeSet::from([1, 2, 3, 4]));
        assert_eq!(found.shuts, BTreeSet::from([5, 6, 7]));
    }

    #[test]
    fn a_friend_unlocks_and_it_is_asked_until_the_game_shows_it() {
        let mut locks = Locks::new(&BTreeSet::from([1, 2]));
        locks.read(2, true);
        let all: Vec<_> = locks.all().collect();
        assert_eq!(all, [(1, false), (2, true)], "a desligada também é dita");
        assert!(!locks.ask(9), "não é de tranca nenhuma");
        assert!(locks.ask(1) && locks.ask(1) && locks.ask(2));
        assert_eq!(locks.owed().collect::<Vec<_>>(), [1]);
        locks.read(1, false);
        assert_eq!(locks.owed().count(), 1, "o jogo ainda não a mostrou");
        locks.read(1, true);
        assert_eq!(locks.owed().count(), 0);
        // O save voltou atrás: nada fica devendo do que era de antes.
        locks.read(1, false);
        assert_eq!(locks.owed().count(), 0);
    }

    #[test]
    fn what_was_unlocked_in_an_old_save_is_not_news() {
        use crate::progress::{Mark, Progress};
        let marks = |locks: &Locks| -> Vec<Mark> {
            let one = |(id, on)| Mark {
                id,
                milestone: false,
                name: String::new(),
                on,
            };
            locks.all().map(one).collect()
        };
        let mut progress = Progress::new(|_| false);
        progress.watching = true;
        let mut locks = Locks::new(&BTreeSet::from([1, 2]));
        locks.read(2, true);
        assert!(progress.read(marks(&locks), 0).is_empty());
        // A chave usada agora, longe ou perto: esta passa.
        locks.read(1, true);
        assert_eq!(progress.read(marks(&locks), 10).len(), 1);
    }
}
