//! A peça que só uma pessoa usa de cada vez (um canhão, uma metralhadora fixa): enquanto um amigo está nela, o botão dela não vale nos
//! outros jogos. A que um inimigo usa no jogo de quem hospeda vale igual para todos. O jogo diz quem usa cada peça, e prende e solta as
//! que aqui se mandar.

use std::collections::BTreeSet;

const WORD: &str = "usa:";

/// Quem está numa peça, no jogo daqui.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum User {
    Me,
    Foe,
}

/// Para os amigos: as peças ocupadas daqui. As dos inimigos, só quem hospeda conta: nos outros jogos eles são cópias dos dele.
pub fn write(used: &[(u32, User)], hosts: bool) -> Option<String> {
    let told = used.iter().filter(|(_, by)| *by == User::Me || hosts);
    let words: Vec<_> = told.map(|(piece, _)| format!("{WORD}{piece}")).collect();
    (!words.is_empty()).then(|| words.join(" "))
}

/// As peças ocupadas no jogo de um amigo.
pub fn read(text: &str) -> Vec<u32> {
    let all = text.split(' ').filter_map(|w| w.strip_prefix(WORD));
    all.filter_map(|n| n.parse().ok()).collect()
}

/// As que estão presas aqui por causa de um amigo.
#[derive(Default)]
pub struct Busy {
    held: BTreeSet<u32>,
}

impl Busy {
    /// Uma vez por quadro. Devolve as que ficam presas, ditas sempre porque o jogo pode soltá-las, e as que se soltam agora. A que a
    /// já tem alguém daqui, pessoa ou inimigo, nunca se prende: os dois sentaram juntos, e ninguém é tirado dela.
    pub fn step(
        &mut self,
        used: &[(u32, User)],
        friends: impl IntoIterator<Item = u32>,
    ) -> (Vec<u32>, Vec<u32>) {
        let now: BTreeSet<_> = (friends.into_iter())
            .filter(|p| used.iter().all(|(n, _)| n != p))
            .collect();
        let free = self.held.difference(&now).copied().collect();
        self.held = now;
        (self.held.iter().copied().collect(), free)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_piece_is_held_while_a_friend_is_on_it_and_then_given_back() {
        let mut busy = Busy::default();
        assert_eq!(busy.step(&[], [7]), (vec![7], vec![]));
        assert_eq!(busy.step(&[], [7]), (vec![7], vec![]), "o jogo pode soltar");
        // Saiu, caiu ou perdeu a conexão: nos três ele não está mais na lista.
        assert_eq!(busy.step(&[], []), (vec![], vec![7]));
        assert_eq!(busy.step(&[], []), (vec![], vec![]));
    }

    #[test]
    fn who_sat_at_the_same_moment_is_not_thrown_out() {
        let mut busy = Busy::default();
        assert_eq!(busy.step(&[(7, User::Me)], [7, 9]), (vec![9], vec![]));
        assert_eq!(busy.step(&[(7, User::Foe)], [7]), (vec![], vec![9]));
    }

    #[test]
    fn what_a_foe_uses_is_told_only_by_the_host() {
        let used = [(7, User::Foe), (9, User::Me)];
        assert_eq!(write(&used, true).as_deref(), Some("usa:7 usa:9"));
        assert_eq!(write(&used, false).as_deref(), Some("usa:9"));
        assert_eq!(write(&used[..1], false), None);
        assert_eq!(read("5,1 usa:7 usa:9 area:3"), [7, 9]);
    }

    #[test]
    fn what_a_friend_uses_is_found_among_the_rest() {
        assert_eq!(read("5,1 usa:537594689 area:3"), [537_594_689]);
        assert!(read("5,1 usa:x").is_empty());
    }
}
