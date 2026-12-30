//! O que é comprido demais para um quadro só. Perguntar a um jogo por milhares de coisas de uma vez atrasa o quadro, e a cada meio segundo a
//! imagem engasga. Aqui a lista é lida aos poucos, com um tempo certo por quadro, e quem pergunta usa a última resposta de cada uma.

use std::collections::{HashMap, HashSet};
use std::time::{Duration, Instant};

/// Um relógio: verdadeiro quando já passou `limit` desde agora.
pub fn spent(limit: Duration) -> impl FnMut() -> bool {
    let begun = Instant::now();
    move || begun.elapsed() >= limit
}

/// As coisas carregadas, cada uma pelo endereço dela no jogo, e o que se leu de cada uma.
///
/// O jogo solta uma coisa sem avisar: quem usa um endereço daqui chama [`Roster::meet`] antes, no mesmo quadro, e confere que ele ainda é de
/// quem era.
pub struct Roster<T> {
    here: Vec<usize>,
    /// `None`: lida, e não interessa ou ainda não está pronta.
    all: HashMap<usize, Option<T>>,
    fresh: Vec<usize>,
    next: usize,
}

impl<T> Default for Roster<T> {
    fn default() -> Self {
        Self {
            here: Vec::new(),
            all: HashMap::new(),
            fresh: Vec::new(),
            next: 0,
        }
    }
}

impl<T> Roster<T> {
    /// A lista do jogo agora. Quem saiu dela some daqui na hora.
    pub fn meet(&mut self, now: Vec<usize>) {
        if now == self.here {
            return;
        }
        let still: HashSet<usize> = now.iter().copied().collect();
        self.all.retain(|at, _| still.contains(at));
        self.fresh = still
            .into_iter()
            .filter(|at| !self.all.contains_key(at))
            .collect();
        self.here = now;
    }

    /// Lê até acabar o tempo, e nunca menos de uma: primeiro as que acabaram de chegar, depois as outras, em roda. No máximo uma volta.
    pub fn read(
        &mut self,
        mut one: impl FnMut(usize) -> Option<T>,
        mut spent: impl FnMut() -> bool,
    ) {
        for _ in 0..self.here.len() {
            let at = self.fresh.pop().unwrap_or_else(|| {
                let at = self.here[self.next % self.here.len()];
                self.next = (self.next + 1) % self.here.len();
                at
            });
            self.all.insert(at, one(at));
            if spent() {
                return;
            }
        }
    }

    /// Todas as que estão na lista já foram lidas ao menos uma vez: só assim se sabe que uma não está.
    pub fn is_whole(&self) -> bool {
        self.fresh.is_empty()
    }

    pub fn iter(&self) -> impl Iterator<Item = (usize, &T)> {
        let one = |(at, seen): (&usize, _)| Some((*at, Option::as_ref(seen)?));
        self.all.iter().filter_map(one)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Um relógio que deixa ler `n` por quadro.
    fn after(n: usize) -> impl FnMut() -> bool {
        let mut left = n;
        move || {
            left -= 1;
            left == 0
        }
    }

    #[test]
    fn a_long_list_never_costs_more_than_its_time_in_one_frame() {
        let mut all = Roster::default();
        let mut most = 0;
        let mut frames = 0;
        while !all.is_whole() || frames == 0 {
            all.meet((1..=1000).collect());
            let mut read = 0;
            let one = |at| {
                read += 1;
                Some(at * 2)
            };
            all.read(one, after(40));
            (most, frames) = (most.max(read), frames + 1);
        }
        assert_eq!((most, frames), (40, 25));
        assert_eq!(all.iter().count(), 1000);
        assert!(all.iter().all(|(at, twice)| *twice == at * 2));
    }

    #[test]
    fn what_left_the_game_is_gone_at_once_and_what_came_is_read_first() {
        let mut all = Roster::default();
        all.meet(vec![1, 2, 3]);
        all.read(Some, || false);
        all.meet(vec![1, 3, 0, 9]);
        assert!(!all.is_whole(), "ainda não se sabe o que chegou");
        let mut here: Vec<_> = all.iter().map(|(at, _)| at).collect();
        here.sort_unstable();
        assert_eq!(here, [1, 3], "nenhum endereço de quem saiu");
        let mut first = Vec::new();
        let one = |at| {
            first.push(at);
            (at != 0).then_some(at)
        };
        all.read(one, after(2));
        first.sort_unstable();
        assert_eq!(first, [0, 9]);
        assert!(all.is_whole());
        assert_eq!(all.iter().count(), 3, "um lugar vago não conta");
    }

    #[test]
    fn a_change_is_seen_within_one_turn() {
        let mut all = Roster::default();
        let mut on = 0;
        for frame in 0..20 {
            all.meet((1..=30).collect());
            all.read(|at| Some(at == 7 && on == 1), after(3));
            if frame == 9 {
                assert!(all.is_whole() && all.iter().all(|(_, on)| !on));
                on = 1;
            }
        }
        assert!(all.iter().any(|(at, on)| at == 7 && *on));
    }

    #[test]
    fn nothing_loaded_is_not_an_error() {
        let mut all = Roster::<u8>::default();
        all.meet(Vec::new());
        all.read(|_| unreachable!(), || false);
        assert!(all.is_whole() && all.iter().next().is_none());
    }
}
