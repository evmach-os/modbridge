//! Imagens com partes de quadros diferentes não entram: cor de um e câmera, profundidade ou vetores de outro dão imagem dupla.

use std::sync::Arc;
use std::time::{Duration, Instant};

/// Tudo o que se disse da imagem que o jogo está mostrando é do quadro dela?
pub type ImageWhole = Arc<dyn Fn() -> bool + Send + Sync>;

/// Depois disto a parte que falta não vem mais: melhor uma imagem incompleta que uma parada.
const PATIENCE: Duration = Duration::from_millis(500);
/// Quem desistiu só volta a recusar depois de tantas inteiras seguidas.
const TRUST: u32 = 30;

#[derive(Default)]
pub(crate) struct Gate {
    since: Option<Instant>,
    gave_up: bool,
    run: u32,
}

impl Gate {
    /// Segurar esta imagem?
    pub fn refuses(&mut self, whole: bool, now: Instant) -> bool {
        if whole {
            self.since = None;
            self.run = self.run.saturating_add(1);
            self.gave_up &= self.run < TRUST;
            return false;
        }
        self.run = 0;
        let since = *self.since.get_or_insert(now);
        self.gave_up |= now.saturating_duration_since(since) >= PATIENCE;
        !self.gave_up
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn segura_as_incompletas_mas_nao_para_a_imagem() {
        let start = Instant::now();
        let at = |i: u64| start + Duration::from_millis(i * 16);
        let mut g = Gate::default();
        assert!(!g.refuses(true, at(0)));
        assert!(g.refuses(false, at(1)) && g.refuses(false, at(2)));
        assert!(!g.refuses(true, at(3)));
        // Uma parte que sumiu de vez: meio segundo parado, uma vez só.
        let held = (4..200).filter(|i| g.refuses(false, at(*i))).count();
        assert_eq!(held, 32);
        assert!(!g.refuses(true, at(200)) && !g.refuses(false, at(201)));
        assert!((202..240).all(|i| !g.refuses(true, at(i))));
        assert!(g.refuses(false, at(240)));
    }
}
