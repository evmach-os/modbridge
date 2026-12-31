//! A sala inteira no mesmo capítulo: quem entra vai para o de quem hospeda, e quando um avança, os outros avançam junto. O adaptador diz em
//! que capítulo o jogo está e faz a troca, pelo caminho do próprio jogo; aqui se decide para qual ir e quando.
//!
//! Quem hospeda também pode levar a sala de volta a um capítulo. Cada volta começa uma **vez** nova da história: o que é de uma vez
//! anterior não vale mais, e o lugar é um número só ([`at`]), que cresce mesmo quando o capítulo é menor.

/// Quem está na mesma cena chega lá sozinho: só depois disto a troca é pedida.
const ALONE_MS: i64 = 6_000;
/// Quanto uma troca pode demorar antes de se pedir de novo, e quantas vezes se pede.
const AGAIN_MS: i64 = 90_000;
const TRIES: u8 = 2;
/// Depois de uma cena ou de um carregamento, quanto o jogo tem de ficar livre, sem parar: entre uma cena e a que a continua há um
/// instante livre, e uma troca pedida ali deixa a seguinte sem começar e o jogo preso.
const CALM_MS: i64 = 2_000;

/// A vez e o capítulo num número só: numa vez nova, qualquer capítulo está adiante de todos os da anterior.
pub const fn at(time: u32, chapter: u32) -> u32 {
    time << 16 | (chapter & 0xFFFF)
}

/// A vez e o capítulo deste lugar.
pub const fn split(place: u32) -> (u32, u32) {
    (place >> 16, place & 0xFFFF)
}

/// O capítulo é um número que cresce com a história.
#[derive(Default)]
pub struct Chapter {
    wish: Option<Wish>,
    /// A última vez que o jogo não estava livre.
    held: Option<i64>,
}

struct Wish {
    to: u32,
    since: i64,
    asked: Option<i64>,
    tries: u8,
}

#[derive(Debug, PartialEq, Eq)]
pub enum Go {
    /// Nada a fazer agora.
    Stay,
    /// Peça a troca para este.
    To(u32),
    /// O jogo não foi: avise a pessoa.
    Stuck(u32),
}

impl Chapter {
    /// Um amigo está neste. De vários, vale o mais adiantado: os de trás já passaram.
    pub fn friend_at(&mut self, chapter: u32, now: i64) {
        if self.wish.as_ref().is_none_or(|w| w.to < chapter) {
            self.wish = Some(Wish {
                to: chapter,
                since: now,
                asked: None,
                tries: 0,
            });
        }
    }

    /// Quem hospeda escolheu voltar: já, sem esperar que o jogo chegue lá sozinho.
    pub fn go_back(&mut self, to: u32, now: i64) {
        self.wish = Some(Wish {
            to,
            since: now - ALONE_MS,
            asked: None,
            tries: 0,
        });
    }

    /// Para onde vai.
    pub fn aim(&self) -> Option<u32> {
        self.wish.as_ref().map(|w| w.to)
    }

    /// Ainda vai trocar? Enquanto isso, o que é da história do outro capítulo espera.
    pub fn is_going(&self) -> bool {
        self.wish.is_some()
    }

    /// `here`: o capítulo de agora, ou `None` com o jogo carregando, em cena, com uma cena já pedida ou no menu.
    pub fn step(&mut self, here: Option<u32>, now: i64) -> Go {
        if here.is_none() {
            self.held = Some(now);
        }
        let Some((wish, here)) = self.wish.as_mut().zip(here) else {
            return Go::Stay;
        };
        let to = wish.to;
        if here == to {
            self.wish = None;
            return Go::Stay;
        }
        let since = wish.asked.map_or(wish.since + ALONE_MS, |a| a + AGAIN_MS);
        if now < since || self.held.is_some_and(|at| now < at + CALM_MS) {
            return Go::Stay;
        }
        if wish.tries >= TRIES {
            self.wish = None;
            return Go::Stuck(to);
        }
        wish.tries += 1;
        wish.asked = Some(now);
        Go::To(to)
    }

    /// Fim da sala.
    pub fn forget(&mut self) {
        self.wish = None;
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn who_enters_goes_to_the_chapter_of_the_room_even_back() {
        let mut c = Chapter::default();
        assert_eq!(c.step(Some(5), 0), Go::Stay);
        // Quem hospeda passou pelo 1 e está no 2: a pessoa, no 5, vai ao 2.
        c.friend_at(1, 0);
        c.friend_at(2, 0);
        c.friend_at(1, 0);
        assert!(c.is_going());
        assert_eq!(c.step(Some(5), 1_000), Go::Stay);
        assert_eq!(c.step(None, 7_000), Go::Stay, "numa cena");
        assert_eq!(c.step(Some(5), 9_000), Go::To(2));
        assert_eq!(c.step(Some(5), 10_000), Go::Stay, "já pediu");
        assert_eq!(c.step(Some(2), 30_000), Go::Stay);
        assert!(!c.is_going());
    }

    #[test]
    fn a_return_goes_at_once_and_wins_over_what_was_ahead() {
        let mut c = Chapter::default();
        c.go_back(at(1, 2), 50_000);
        assert_eq!(c.aim(), Some(at(1, 2)));
        // Um amigo que ainda estava na vez anterior não a desfaz.
        c.friend_at(at(0, 9), 50_000);
        assert_eq!(c.step(Some(at(0, 5)), 50_000), Go::To(at(1, 2)));
        assert_eq!(c.step(Some(at(1, 2)), 60_000), Go::Stay);
        assert_eq!(c.aim(), None);
        // E a sala volta a avançar dali.
        c.friend_at(at(1, 3), 70_000);
        assert_eq!(c.step(Some(at(1, 2)), 77_000), Go::To(at(1, 3)));
        assert_eq!(split(at(3, 7)), (3, 7));
    }

    #[test]
    fn who_gets_there_alone_is_not_pushed_and_a_stuck_game_is_told() {
        let mut c = Chapter::default();
        c.friend_at(3, 0);
        assert_eq!(c.step(Some(3), 5_000), Go::Stay);
        assert!(!c.is_going());
        c.friend_at(4, 10_000);
        assert_eq!(c.step(Some(3), 16_000), Go::To(4));
        assert_eq!(c.step(Some(3), 106_000), Go::To(4));
        assert_eq!(c.step(Some(3), 200_000), Go::Stuck(4));
        assert!(!c.is_going());
    }

    #[test]
    fn the_gap_between_two_scenes_is_not_the_time_to_go() {
        let mut c = Chapter::default();
        c.friend_at(1, 0);
        // Um filme de quase um minuto, um instante livre, e a cena seguinte.
        assert_eq!(c.step(None, 57_000), Go::Stay);
        assert_eq!(c.step(Some(2), 57_016), Go::Stay, "entre duas cenas");
        assert_eq!(c.step(None, 80_000), Go::Stay);
        assert_eq!(c.step(Some(2), 80_016), Go::Stay);
        assert_eq!(c.step(Some(2), 82_000), Go::To(1));
    }
}
