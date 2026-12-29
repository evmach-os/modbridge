//! O laser dos menus vira o ponteiro do jogo, sem brigar com o analógico: quem usa um botão ou o analógico fica com o controle, até a
//! mão apontar para outro lugar de propósito.

use std::time::{Duration, Instant};

/// Depois de um botão, por quanto tempo o laser espera.
const YIELD: Duration = Duration::from_millis(400);
/// Quanto a mão precisa andar para o laser voltar a valer, em partes da imagem.
const WAKES: f32 = 0.04;
/// Um tremor menor que isto não move o ponteiro.
const STILL: f32 = 0.0015;
/// O ponteiro acompanha a mão neste tempo, em segundos.
const SMOOTH: f32 = 0.04;
/// O jogo precisa ver o ponteiro em cima do item antes do clique, e o botão apertado por um instante.
const SETTLES: Duration = Duration::from_millis(60);

/// O que o jogo deve ver agora.
#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct Shows {
    /// Onde pôr o ponteiro, se mudou: 0 a 1 na imagem.
    pub at: Option<[f32; 2]>,
    /// O botão do ponteiro.
    pub down: bool,
    /// O laser vale: o gatilho é dele, e não do controle.
    pub rules: bool,
}

#[derive(Debug, Clone, Copy, Default)]
pub struct Pointer {
    /// Onde o ponteiro está, e desde quando.
    at: Option<([f32; 2], Instant)>,
    told: Option<[f32; 2]>,
    /// A pessoa usou o controle: quando, e onde a mão apontava.
    yielded: Option<(Instant, [f32; 2])>,
    pulled: Option<Instant>,
    /// O gatilho já estava apertado quando a tela abriu.
    stale: bool,
}

fn far(a: [f32; 2], b: [f32; 2]) -> f32 {
    (a[0] - b[0]).hypot(a[1] - b[1])
}

impl Pointer {
    pub const fn new() -> Self {
        Self {
            at: None,
            told: None,
            yielded: None,
            pulled: None,
            stale: false,
        }
    }

    /// `seen` = onde a mão aponta e se o gatilho está apertado; `pad` = a pessoa usa outro botão ou o analógico.
    pub fn step(&mut self, now: Instant, seen: Option<([f32; 2], bool)>, pad: bool) -> Shows {
        let Some((to, pulled)) = seen else {
            *self = Self::new();
            return Shows::default();
        };
        if self.at.is_none() {
            self.stale = pulled;
        }
        self.stale &= pulled;
        if pad {
            self.yielded = Some((now, to));
        }
        if let Some((when, from)) = self.yielded {
            let back = now - when > YIELD && far(from, to) > WAKES || pulled && !self.stale && !pad;
            if !back {
                self.at = Some((to, now));
                self.pulled = None;
                return Shows::default();
            }
            self.yielded = None;
            self.told = None;
        }
        let at = match self.at {
            Some((at, then)) => {
                let dt = now.saturating_duration_since(then).as_secs_f32();
                let part = 1.0 - (-dt / SMOOTH).exp();
                [0, 1].map(|i| at[i] + (to[i] - at[i]) * part)
            }
            None => to,
        };
        self.at = Some((at, now));
        if pulled && !self.stale {
            self.pulled.get_or_insert(now);
        } else {
            self.pulled = None;
        }
        let moved = self.told.is_none_or(|told| far(told, at) > STILL);
        if moved {
            self.told = Some(at);
        }
        Shows {
            at: moved.then_some(at),
            down: self.pulled.is_some_and(|t| now - t >= SETTLES),
            rules: true,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn ms(n: u64) -> Duration {
        Duration::from_millis(n)
    }

    #[test]
    fn a_steady_hand_does_not_shake_the_pointer() {
        let (mut p, t) = (Pointer::new(), Instant::now());
        assert_eq!(
            p.step(t, Some(([0.5, 0.5], false)), false).at,
            Some([0.5, 0.5])
        );
        for k in 1..40 {
            let shake = if k % 2 == 0 { 0.001 } else { -0.001 };
            let shows = p.step(t + ms(k * 11), Some(([0.5 + shake, 0.5], false)), false);
            assert_eq!((shows.at, shows.rules), (None, true));
        }
    }

    #[test]
    fn the_click_waits_for_the_pointer() {
        let (mut p, t) = (Pointer::new(), Instant::now());
        p.step(t, Some(([0.5; 2], false)), false);
        assert!(!p.step(t + ms(11), Some(([0.5; 2], true)), false).down);
        assert!(p.step(t + ms(80), Some(([0.5; 2], true)), false).down);
        assert!(!p.step(t + ms(91), Some(([0.5; 2], false)), false).down);
    }

    #[test]
    fn the_stick_takes_over_until_the_hand_moves() {
        let (mut p, t) = (Pointer::new(), Instant::now());
        p.step(t, Some(([0.5; 2], false)), false);
        assert!(!p.step(t + ms(11), Some(([0.5; 2], false)), true).rules);
        assert!(!p.step(t + ms(900), Some(([0.51, 0.5], false)), false).rules);
        let back = p.step(t + ms(911), Some(([0.6, 0.5], false)), false);
        assert!(back.rules && back.at.is_some());
        // O gatilho também traz o laser de volta, e diz onde ele está.
        p.step(t + ms(950), Some(([0.6, 0.5], false)), true);
        let back = p.step(t + ms(990), Some(([0.6, 0.5], true)), false);
        assert!(back.rules && back.at.is_some());
    }

    #[test]
    fn a_trigger_held_from_the_fight_does_not_click() {
        let (mut p, t) = (Pointer::new(), Instant::now());
        for k in 0..50 {
            assert!(!p.step(t + ms(k * 11), Some(([0.5; 2], true)), false).down);
        }
        p.step(t + ms(600), Some(([0.5; 2], false)), false);
        p.step(t + ms(611), Some(([0.5; 2], true)), false);
        assert!(p.step(t + ms(700), Some(([0.5; 2], true)), false).down);
        assert_eq!(p.step(t + ms(711), None, false), Shows::default());
    }
}
