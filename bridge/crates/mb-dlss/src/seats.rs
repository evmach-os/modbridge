//! Uma vaga para cada vista do jogo: a cena e, por exemplo, um modelo girando num menu são desenhados no mesmo quadro, em tamanhos
//! diferentes. Cada uma fica com o que é dela, em vez de as duas trocarem a mesma coisa sem parar.
//!
//! Aqui só se decide quem fica. O que sai é devolvido a quem chama, que o solta quando a placa terminar: ver [`crate::later`].

/// Vistas ao mesmo tempo. Cada uma ocupa memória de vídeo.
pub const SEATS: usize = 3;
/// Usos das outras sem nenhum desta: a imagem anterior dela já é velha.
const BREAK: u64 = 8;
/// O mesmo, para a vaga ser desocupada: uns dez segundos.
const FORGET: u64 = 600;

struct Seat<K, T> {
    key: K,
    what: T,
    last: u64,
}

pub struct Seats<K, T> {
    all: Vec<Seat<K, T>>,
    turn: u64,
}

impl<K: PartialEq, T> Default for Seats<K, T> {
    fn default() -> Self {
        Self::new()
    }
}

impl<K: PartialEq, T> Seats<K, T> {
    pub const fn new() -> Self {
        Self {
            all: Vec::new(),
            turn: 0,
        }
    }

    pub fn has(&self, key: &K) -> bool {
        self.all.iter().any(|s| s.key == *key)
    }

    /// Conta um uso. O segundo valor diz se ela ficou parada enquanto as outras andavam: o passado dela não vale.
    pub fn find(&mut self, key: &K) -> Option<(&mut T, bool)> {
        self.turn += 1;
        let seat = self.all.iter_mut().find(|s| s.key == *key)?;
        let away = self.turn - seat.last > BREAK;
        seat.last = self.turn;
        Some((&mut seat.what, away))
    }

    /// As que ninguém usa há muito tempo saem.
    pub fn forgotten(&mut self) -> Vec<T> {
        let turn = self.turn;
        let gone = self.all.extract_if(.., |s| turn - s.last > FORGET);
        gone.map(|s| s.what).collect()
    }

    /// Abre lugar para mais uma: sai a que está sem uso há mais tempo.
    pub fn room(&mut self) -> Option<T> {
        if self.all.len() < SEATS {
            return None;
        }
        let oldest = (0..self.all.len()).min_by_key(|i| self.all[*i].last)?;
        Some(self.all.swap_remove(oldest).what)
    }

    /// Depois de [`Self::room`].
    pub fn put(&mut self, key: K, what: T) {
        let last = self.turn;
        self.all.push(Seat { key, what, last });
    }

    pub fn iter_mut(&mut self) -> impl Iterator<Item = &mut T> {
        self.all.iter_mut().map(|s| &mut s.what)
    }

    pub fn take(&mut self) -> Vec<T> {
        std::mem::take(&mut self.all)
            .into_iter()
            .map(|s| s.what)
            .collect()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Quantas vezes cada vista foi feita, quantas saíram, e em que usos o passado não valia.
    fn run(views: impl IntoIterator<Item = u32>) -> (Vec<u32>, usize, Vec<usize>) {
        let mut seats = Seats::new();
        let (mut made, mut gone, mut away) = (Vec::new(), 0, Vec::new());
        for (i, view) in views.into_iter().enumerate() {
            gone += seats.forgotten().len();
            if !seats.has(&view) {
                gone += usize::from(seats.room().is_some());
                seats.put(view, ());
                made.push(view);
            }
            if seats.find(&view).unwrap().1 {
                away.push(i);
            }
            assert!(seats.all.len() <= SEATS);
        }
        (made, gone, away)
    }

    #[test]
    fn views_that_take_turns_are_made_once_each() {
        assert_eq!(run((0..2000).map(|i| i % 2)), (vec![0, 1], 0, vec![]));
        assert_eq!(run((0..2000).map(|i| i % 3)), (vec![0, 1, 2], 0, vec![]));
    }

    #[test]
    fn the_past_does_not_survive_a_break() {
        // A cena, um menu por alguns quadros, e a cena de novo.
        let views = [vec![0; 5], vec![1; 20], vec![0; 5]].concat();
        assert_eq!(run(views), (vec![0, 1], 0, vec![25]));
    }

    #[test]
    fn a_view_no_one_uses_gives_up_its_seat() {
        let views = [vec![0], vec![1; 700], vec![0]].concat();
        assert_eq!(run(views), (vec![0, 1, 0], 1, vec![]));
        // Um tamanho novo a cada vez: sai sempre a mais antiga.
        assert_eq!(run(0..10).1, 10 - SEATS);
    }
}
