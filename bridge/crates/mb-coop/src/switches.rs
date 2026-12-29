//! O que vai e volta no mundo de cada um: elevadores, pontes que giram, alavancas de dois lados. Não é progresso, que só cresce: o último
//! que mexe vale para todos.
//!
//! O jogo diz em que lado está cada um ([`crate::Engine::switches`]). O que muda aqui é contado à sala; o que vem dela é pedido ao jogo e,
//! até ele chegar lá, a leitura antiga não conta como novidade.

use std::collections::HashMap;

/// O jogo pode estar terminando um movimento antes de começar o pedido.
const ARRIVE_MS: i64 = 20_000;

#[derive(Default)]
pub(crate) struct Switches {
    seen: HashMap<u32, bool>,
    /// Pedidos por um amigo, ainda a caminho: o lado, e até quando esperar.
    asked: HashMap<u32, (bool, i64)>,
}

impl Switches {
    /// Uma leitura. Devolve o que a pessoa acaba de mudar.
    pub fn read(&mut self, all: Vec<(u32, bool)>, now: i64) -> Vec<(u32, bool)> {
        let mut news = Vec::new();
        for (id, on) in all {
            if let Some((wanted, until)) = self.asked.get(&id).copied() {
                if on != wanted && now < until {
                    continue;
                }
                self.asked.remove(&id);
                self.seen.insert(id, on);
                continue;
            }
            // O primeiro lado visto é o ponto de partida.
            if self.seen.insert(id, on).is_some_and(|old| old != on) {
                news.push((id, on));
            }
        }
        news
    }

    /// Um amigo mexeu.
    pub fn asked(&mut self, id: u32, on: bool, now: i64) {
        self.asked.insert(id, (on, now + ARRIVE_MS));
    }

    /// Fora da partida, ou fim da sala.
    pub fn leave(&mut self) {
        self.seen.clear();
        self.asked.clear();
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_what_moves_here_is_told() {
        let mut s = Switches::default();
        assert!(s.read(vec![(1, true), (2, false)], 0).is_empty());
        assert_eq!(s.read(vec![(1, false), (2, false)], 1), [(1, false)]);
        assert!(s.read(vec![(1, false)], 2).is_empty());
        // Vai e volta: conta de novo.
        assert_eq!(s.read(vec![(1, true)], 3), [(1, true)]);
        s.leave();
        assert!(s.read(vec![(1, false)], 4).is_empty(), "outro save");
    }

    #[test]
    fn what_a_friend_moved_is_not_told_back() {
        let mut s = Switches::default();
        s.read(vec![(1, false)], 0);
        s.asked(1, true, 0);
        assert!(s.read(vec![(1, false)], 50).is_empty(), "ainda a caminho");
        assert!(s.read(vec![(1, true)], 100).is_empty(), "chegou");
        assert_eq!(s.read(vec![(1, false)], 200), [(1, false)], "a pessoa");
        // O jogo não obedeceu: depois do prazo, vale o que ele diz, sem contar.
        s.asked(1, true, 300);
        assert!(s.read(vec![(1, false)], 300 + ARRIVE_MS).is_empty());
        assert_eq!(s.read(vec![(1, true)], 301 + ARRIVE_MS), [(1, true)]);
    }
}
