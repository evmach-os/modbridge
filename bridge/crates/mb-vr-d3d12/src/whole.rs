//! Imagens com partes de quadros diferentes não entram: cor de um e câmera, profundidade ou vetores de outro dão imagem dupla.

use std::sync::Arc;
use std::sync::atomic::{AtomicU32, AtomicUsize, Ordering::*};
use std::time::{Duration, Instant};

/// Tudo o que se disse da imagem que o jogo está mostrando é do quadro dela?
pub type ImageWhole = Arc<dyn Fn() -> bool + Send + Sync>;

/// Depois disto a parte que falta não vem mais: melhor uma imagem incompleta que uma parada.
const PATIENCE: Duration = Duration::from_millis(500);
/// Quem desistiu só volta a recusar depois de tantas inteiras seguidas.
const TRUST: u32 = 30;

/// Até aqui é o número de um quadro; acima, o endereço de um que não o disse (ver `mb_framegen::number_of`).
const NUMBERS: usize = u32::MAX as usize + 1;

/// O que se achou do quadro que o jogo está mostrando.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Found {
    pub camera: bool,
    pub depth: bool,
    pub motion: bool,
    /// É uma camada à parte: a falta dele só é contada.
    pub hud: bool,
}

/// Confere se cor, câmera, profundidade e vetores são do mesmo quadro. Só atômicos: serve no `Present`.
pub struct Parts {
    last: AtomicUsize,
    missing: [AtomicU32; 5],
}

impl Default for Parts {
    fn default() -> Self {
        Self::new()
    }
}

impl Parts {
    pub const fn new() -> Self {
        Self {
            last: AtomicUsize::new(0),
            missing: [const { AtomicU32::new(0) }; 5],
        }
    }

    /// `number`: o do quadro que o jogo está mostrando; 0 = desconhecido. `found` = `None` fora do mundo: qualquer imagem serve.
    pub fn whole(&self, number: usize, found: Option<Found>) -> bool {
        let last = self.last.swap(number, Relaxed);
        let Some(f) = found else {
            return true;
        };
        let world = [in_order(last, number), f.camera, f.depth, f.motion];
        for (part, count) in world.iter().chain(&[f.hud]).zip(&self.missing) {
            count.fetch_add((!part).into(), Relaxed);
        }
        world.iter().all(|part| *part)
    }

    /// Quantas vezes faltou cada parte.
    pub fn summary(&self) -> String {
        let [order, camera, depth, motion, hud] = self.missing.each_ref().map(|c| c.load(Relaxed));
        format!(
            "partes de outro quadro: ordem {order} câmera {camera} profundidade {depth} vetores {motion} HUD {hud}"
        )
    }
}

/// O aviso de "vou mostrar" pode chegar atrasado ou adiantado: aí o número repete ou pula.
fn in_order(last: usize, number: usize) -> bool {
    number != 0 && (number > NUMBERS || last == 0 || number == last + 1)
}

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

    const ALL: Found = Found {
        camera: true,
        depth: true,
        motion: true,
        hud: true,
    };

    #[test]
    fn so_o_mundo_recusa_a_imagem() {
        let parts = Parts::new();
        let mut number = 0;
        let mut whole = |found| {
            number += 1;
            parts.whole(number, found)
        };
        assert!(whole(Some(ALL)) && whole(Some(Found { hud: false, ..ALL })));
        assert!(!whole(Some(Found {
            camera: false,
            ..ALL
        })));
        assert!(!whole(Some(Found {
            depth: false,
            ..ALL
        })));
        assert!(!whole(Some(Found {
            motion: false,
            ..ALL
        })));
        assert!(whole(None));
        assert!(
            parts
                .summary()
                .ends_with("ordem 0 câmera 1 profundidade 1 vetores 1 HUD 1")
        );
    }

    #[test]
    fn o_numero_nao_repete_nem_pula() {
        assert!(in_order(0, 7) && in_order(7, 8));
        assert!(!in_order(7, 7) && !in_order(7, 9) && !in_order(7, 6) && !in_order(7, 0));
        // Só o endereço: não há ordem a conferir.
        assert!(in_order(0x7ff0_0000_0010, 0x7ff0_0000_0010));
    }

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
