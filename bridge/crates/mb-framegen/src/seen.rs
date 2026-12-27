//! O que os desvios contam para quem lê o estado. Uma palavra atômica: escrever não trava, não aloca e não falha.

use std::sync::atomic::{AtomicU64, Ordering::*};

use crate::{State, is_forced};

/// Por que um desvio não agiu.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Problem {
    /// Versão da estrutura que não conhecemos.
    Version(i16),
    /// Conteúdo fora do esperado.
    Layout,
    /// A biblioteca recusou, com este código.
    Refused(i16),
}

/// `época (32) | detalhe (16) | problema (8) | o jogo quer (8)`
#[derive(Debug, Default)]
pub struct Seen(AtomicU64);

/// Cabe em 16 bits ou vira o limite: é só para o log.
pub fn short(code: i64) -> i16 {
    code.clamp(i16::MIN.into(), i16::MAX.into()) as i16
}

impl Seen {
    pub const fn new() -> Self {
        Self(AtomicU64::new(0))
    }

    /// O jogo passou por aqui durante `epoch`.
    pub fn record(&self, epoch: u32, game_wants: bool, problem: Option<Problem>) {
        let (kind, detail) = match problem {
            None => (0, 0),
            Some(Problem::Version(v)) => (1, v),
            Some(Problem::Layout) => (2, 0),
            Some(Problem::Refused(code)) => (3, code),
        };
        let word = u64::from(epoch) << 32
            | u64::from(detail as u16) << 16
            | kind << 8
            | u64::from(game_wants);
        self.0.store(word, Release);
    }

    pub fn state(&self, now: u32) -> State {
        let word = self.0.load(Acquire);
        if (word >> 32) as u32 != now {
            return State::Waiting;
        }
        let detail = (word >> 16) as u16 as i16;
        let game_wants = word & 0xFF != 0;
        match (word >> 8) & 0xFF {
            1 => State::Unavailable(format!("versão {detail} da estrutura, que não conheço")),
            2 => State::Unavailable("estrutura com conteúdo inesperado".into()),
            3 => State::Unavailable(format!("a biblioteca recusou (código {detail})")),
            _ if is_forced(now) => State::Off { game_wants },
            _ => State::Game { on: game_wants },
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_the_current_epoch_counts() {
        let seen = Seen::new();
        assert_eq!(seen.state(1), State::Waiting);
        seen.record(1, true, None);
        assert_eq!(seen.state(1), State::Off { game_wants: true });
        assert_eq!(seen.state(2), State::Waiting);
        seen.record(2, true, None);
        assert_eq!(seen.state(2), State::Game { on: true });
    }

    #[test]
    fn negative_codes_survive() {
        let seen = Seen::new();
        seen.record(u32::MAX, false, Some(Problem::Refused(short(-1000))));
        let State::Unavailable(reason) = seen.state(u32::MAX) else {
            panic!()
        };
        assert!(reason.contains("-1000"), "{reason}");
        assert_eq!(short(1 << 40), i16::MAX);
    }
}
