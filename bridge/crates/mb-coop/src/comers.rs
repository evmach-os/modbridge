//! Quem o jogo de um só faz vir, e que tem de estar no de todos: um invasor, que o jogo só chama para quem cumpre a condição dele.
//!
//! O jogo diz quem está aqui ([`crate::Engine::comers`]). Enquanto ele estiver, isso é repetido à sala: quem chega depois, ou recarrega o mapa,
//! também o recebe. Quando vai embora vivo, é dito uma vez.

use std::collections::HashMap;

/// De quanto em quanto tempo se repete.
const AGAIN_MS: i64 = 3_000;

#[derive(Default)]
pub(crate) struct Comers {
    /// Está aqui ou já foi, e quando isso foi dito.
    seen: HashMap<u32, (bool, i64)>,
}

impl Comers {
    /// Uma leitura. Devolve o que dizer à sala.
    pub fn read(&mut self, all: Vec<(u32, bool)>, now: i64) -> Vec<(u32, bool)> {
        // Quem sumiu da leitura não foi embora: o mapa daqui recarregou.
        self.seen.retain(|id, _| all.iter().any(|(a, _)| a == id));
        let mut news = Vec::new();
        for (id, here) in all {
            let old = self.seen.get(&id).copied();
            let says = match old {
                Some((true, said)) => !here || now - said >= AGAIN_MS,
                _ => here,
            };
            if says {
                news.push((id, here));
            }
            if says || old.is_none() {
                self.seen.insert(id, (here, now));
            }
        }
        news
    }

    /// Um amigo disse que ele foi embora: não é novidade daqui.
    pub fn left(&mut self, id: u32, now: i64) {
        self.seen.insert(id, (false, now));
    }

    /// Fora da partida, ou fim da sala.
    pub fn leave(&mut self) {
        self.seen.clear();
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn who_is_here_is_said_again_and_who_left_only_once() {
        let mut c = Comers::default();
        assert_eq!(c.read(vec![(1, true), (2, false)], 0), [(1, true)]);
        assert!(c.read(vec![(1, true)], 100).is_empty());
        assert_eq!(c.read(vec![(1, true)], AGAIN_MS), [(1, true)]);
        assert_eq!(c.read(vec![(1, false)], AGAIN_MS + 1), [(1, false)]);
        assert!(c.read(vec![(1, false)], AGAIN_MS * 3).is_empty());
        assert_eq!(c.read(vec![(1, true)], AGAIN_MS * 3), [(1, true)], "voltou");
    }

    #[test]
    fn a_map_that_reloads_is_not_a_farewell() {
        let mut c = Comers::default();
        c.read(vec![(1, true)], 0);
        assert!(c.read(vec![], 10).is_empty());
        assert!(c.read(vec![(1, false)], 20).is_empty());
    }

    #[test]
    fn what_a_friend_said_is_not_said_back() {
        let mut c = Comers::default();
        c.read(vec![(1, true)], 0);
        c.left(1, 10);
        assert!(c.read(vec![(1, false)], 20).is_empty());
    }
}
