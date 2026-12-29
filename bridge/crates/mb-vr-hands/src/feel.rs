//! O que a mão sente ao entrar num lugar do corpo: com o equipamento escondido, é o único aviso.

use std::time::{Duration, Instant};

/// Há algo ali: um toque firme.
pub fn full(since: Duration) -> f32 {
    if since.as_millis() < 50 { 0.3 } else { 0.0 }
}

/// Está vazio: um toque leve.
pub fn empty(since: Duration) -> f32 {
    if since.as_millis() < 40 { 0.1 } else { 0.0 }
}

/// Uma mão, para quem não usa [`crate::moves::Moves`].
#[derive(Debug, Clone, Copy, Default)]
pub struct Feel(Option<(usize, Instant)>);

impl Feel {
    /// `at`: o lugar em que a mão está, e se há algo nele. Devolve a força da vibração.
    pub fn step(&mut self, now: Instant, at: Option<(usize, bool)>) -> f32 {
        let Some((place, has)) = at else {
            self.0 = None;
            return 0.0;
        };
        let since = match self.0 {
            Some((old, since)) if old == place => now - since,
            _ => {
                self.0 = Some((place, now));
                Duration::ZERO
            }
        };
        if has { full(since) } else { empty(since) }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_place_is_felt_once_and_less_when_empty() {
        let (mut feel, start) = (Feel::default(), Instant::now());
        let at = |ms| start + Duration::from_millis(ms);
        let firm = feel.step(at(0), Some((1, true)));
        assert!(firm > 0.0 && feel.step(at(30), Some((1, true))) == firm);
        assert_eq!(feel.step(at(60), Some((1, true))), 0.0);
        let light = feel.step(at(70), Some((2, false)));
        assert!(light > 0.0 && light < firm);
        assert_eq!(feel.step(at(120), Some((2, false))), 0.0);
        assert_eq!(feel.step(at(130), None), 0.0);
        assert_eq!(feel.step(at(140), Some((1, true))), firm);
    }
}
