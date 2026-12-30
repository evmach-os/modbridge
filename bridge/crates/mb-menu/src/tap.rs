//! O aperto da tecla do ModBridge: um toque, ou segurar até o fim da contagem. Só as contas do tempo.

use std::time::{Duration, Instant};

/// Solta antes disto, é um toque.
pub const TAP: Duration = Duration::from_millis(600);
/// Segurada por este tempo, troca entre o monitor e o VR.
pub const SWAP: Duration = Duration::from_secs(3);

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Said {
    Nothing,
    /// Soltou depressa.
    Tap,
    /// Segue segurando: quanto falta para trocar.
    Left(Duration),
    /// Chegou ao fim. Uma vez por aperto.
    Swap,
    /// Havia contagem, e ela acabou sem trocar.
    Canceled,
}

/// Começa como apertada: o que já estava assim, ou desceu com outra janela na frente, não conta.
#[derive(Debug)]
pub struct Press {
    down: bool,
    since: Option<Instant>,
    counting: bool,
}

impl Default for Press {
    fn default() -> Self {
        Self {
            down: true,
            since: None,
            counting: false,
        }
    }
}

impl Press {
    /// `front`: o jogo está na frente. `other`: outra tecla do ModBridge foi usada neste aperto, e ele já serviu para isso.
    pub fn step(&mut self, now: Instant, down: bool, front: bool, other: bool) -> Said {
        let was = std::mem::replace(&mut self.down, down);
        if down && !was && front {
            self.since = Some(now);
        }
        let Some(since) = self.since else {
            return Said::Nothing;
        };
        let held = now.saturating_duration_since(since);
        if other || !front {
            return self.end(Said::Nothing);
        }
        if !down {
            return self.end(if held < TAP { Said::Tap } else { Said::Nothing });
        }
        if held >= SWAP {
            self.counting = false;
            return self.end(Said::Swap);
        }
        if held < TAP {
            return Said::Nothing;
        }
        self.counting = true;
        Said::Left(SWAP - held)
    }

    /// Este aperto ainda pode virar um toque ou uma troca.
    pub fn live(&self) -> bool {
        self.since.is_some()
    }

    fn end(&mut self, said: Said) -> Said {
        self.since = None;
        if std::mem::take(&mut self.counting) {
            return Said::Canceled;
        }
        said
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    struct Hand(Press, Instant);

    impl Hand {
        fn new() -> Self {
            let mut hand = Self(Press::default(), Instant::now());
            hand.keep(20, false, true);
            hand
        }

        /// Segue assim por `ms`, olhando a cada 10. Só o que não é nada nem contagem.
        fn keep(&mut self, ms: u64, down: bool, front: bool) -> Vec<Said> {
            let look = |_| {
                self.1 += Duration::from_millis(10);
                self.0.step(self.1, down, front, false)
            };
            let all = (0..ms / 10).map(look);
            all.filter(|s| !matches!(s, Said::Nothing | Said::Left(_)))
                .collect()
        }
    }

    #[test]
    fn a_quick_press_is_a_tap_and_a_long_one_swaps_once() {
        let mut h = Hand::new();
        assert!(h.keep(580, true, true).is_empty());
        assert_eq!(h.keep(10, false, true), [Said::Tap]);
        assert!(h.keep(2990, true, true).is_empty());
        assert_eq!(
            h.keep(9000, true, true),
            [Said::Swap],
            "a repetição do teclado não conta"
        );
        assert!(
            h.keep(50, false, true).is_empty(),
            "soltar depois não abre nada"
        );
    }

    #[test]
    fn letting_go_in_between_cancels_both() {
        let mut h = Hand::new();
        h.keep(1500, true, true);
        assert_eq!(
            h.0.step(h.1, true, true, false),
            Said::Left(Duration::from_millis(1510))
        );
        assert_eq!(h.keep(10, false, true), [Said::Canceled]);
        assert!(h.keep(4000, false, true).is_empty());
    }

    #[test]
    fn a_letter_or_another_window_ends_it() {
        let mut h = Hand::new();
        h.keep(100, true, true);
        assert_eq!(h.0.step(h.1, true, true, true), Said::Nothing);
        assert!(h.keep(5000, true, true).is_empty() && h.keep(10, false, true).is_empty());
        h.keep(1000, true, true);
        assert_eq!(
            h.0.step(h.1, true, true, true),
            Said::Canceled,
            "a contagem some"
        );
        h.keep(10, false, true);
        h.keep(1000, true, true);
        assert_eq!(h.keep(10, true, false), [Said::Canceled]);
        assert!(
            h.keep(5000, true, true).is_empty(),
            "voltar ao jogo ainda segurando"
        );
        h.keep(10, false, false);
        assert!(h.keep(5000, true, false).is_empty(), "em outro programa");
        assert!(Press::default().step(h.1, true, true, false) == Said::Nothing);
    }
}
