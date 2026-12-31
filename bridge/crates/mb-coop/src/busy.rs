//! A peça que só uma pessoa usa de cada vez (um canhão, uma metralhadora fixa): enquanto um amigo está nela, o botão dela não vale nos
//! outros jogos. O jogo diz que peça a pessoa daqui usa, e prende e solta as que aqui se mandar.

use std::collections::BTreeSet;

const WORD: &str = "usa:";

/// Para os amigos: a peça que a pessoa daqui usa.
pub fn write(piece: u32) -> String {
    format!("{WORD}{piece}")
}

/// A peça que um amigo usa.
pub fn read(text: &str) -> Option<u32> {
    let mut all = text.split(' ').filter_map(|w| w.strip_prefix(WORD));
    all.find_map(|n| n.parse().ok())
}

/// As que estão presas aqui por causa de um amigo.
#[derive(Default)]
pub struct Busy {
    held: BTreeSet<u32>,
}

impl Busy {
    /// Uma vez por quadro. Devolve as que ficam presas, ditas sempre porque o jogo pode soltá-las, e as que se soltam agora. A que a
    /// pessoa daqui já usa nunca se prende: os dois sentaram juntos, e ninguém é tirado dela.
    pub fn step(
        &mut self,
        mine: Option<u32>,
        friends: impl IntoIterator<Item = u32>,
    ) -> (Vec<u32>, Vec<u32>) {
        let now: BTreeSet<_> = (friends.into_iter()).filter(|p| Some(*p) != mine).collect();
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
        assert_eq!(busy.step(None, [7]), (vec![7], vec![]));
        assert_eq!(
            busy.step(None, [7]),
            (vec![7], vec![]),
            "o jogo pode soltar"
        );
        // Saiu, caiu ou perdeu a conexão: nos três ele não está mais na lista.
        assert_eq!(busy.step(None, []), (vec![], vec![7]));
        assert_eq!(busy.step(None, []), (vec![], vec![]));
    }

    #[test]
    fn who_sat_at_the_same_moment_is_not_thrown_out() {
        let mut busy = Busy::default();
        assert_eq!(busy.step(Some(7), [7, 9]), (vec![9], vec![]));
    }

    #[test]
    fn what_a_friend_uses_is_found_among_the_rest() {
        assert_eq!(
            read(&format!("5,1 {} area:3", write(537_594_689))),
            Some(537_594_689)
        );
        assert_eq!(read("5,1 usa:x"), None);
    }
}
