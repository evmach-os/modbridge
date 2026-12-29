//! O golpe que o jogo conta depois do movimento. Muitos jogos só ligam o acerto da lâmina no meio da animação do golpe, e aí a mão da
//! pessoa já passou por quem ela acertou. Enquanto o jogo conta, a lâmina que **ele** usa na conta refaz, de ida e volta, o caminho que
//! a mão fez; a que se vê continua na mão. O caminho é o de verdade: quem golpeia o ar não acerta ninguém.
//!
//! Repetir o caminho não tira vida a mais: um jogo que passa por aqui conta cada golpe uma vez por alvo.

use std::collections::VecDeque;
use std::time::{Duration, Instant};

use mb_vr::math::{Pose, Vec3};

use crate::limb::mix;

/// O gesto só é reconhecido com a mão já no caminho: o golpe começou um pouco antes.
const BEFORE: Duration = Duration::from_millis(120);
/// Quanto do movimento depois do gesto ainda é o golpe, e a que velocidade (m/s) ele acabou.
const AFTER: Duration = Duration::from_millis(200);
const REST: f32 = 0.6;
/// O jogo começa a contar até aqui depois do gesto, e nunca conta por mais que isto.
const STARTS: Duration = Duration::from_millis(300);
const LONGEST: Duration = Duration::from_millis(900);

/// O caminho da lâmina, e o golpe que está valendo.
#[derive(Debug, Default)]
pub struct Slash {
    path: VecDeque<(Instant, Pose)>,
    begun: Option<Instant>,
    /// O caminho está completo.
    closed: bool,
    /// O jogo já contou neste golpe.
    counted: bool,
}

impl Slash {
    /// Uma vez por quadro. `at` = a lâmina na mão, no mundo; `swung` = a pessoa golpeou agora; `counts` = o jogo está no golpe.
    /// Devolve onde a lâmina deve estar **para a conta do jogo**. `None` = na mão, como sempre.
    pub fn step(&mut self, now: Instant, at: Pose, swung: bool, counts: bool) -> Option<Pose> {
        if swung {
            // Um golpe logo depois do outro tem o caminho dele, e não o dos dois.
            let from = self.begun.filter(|_| self.closed).and(self.path.back());
            let from = from.map(|(t, _)| *t);
            self.path.retain(|(t, _)| from.is_none_or(|f| *t >= f));
            (self.begun, self.closed, self.counted) = (Some(now), false, false);
        }
        let Some(begun) = self.begun else {
            self.path.push_back((now, at));
            self.path.retain(|(t, _)| now - *t <= BEFORE);
            return None;
        };
        if !self.closed {
            let slow = self.path.back().is_some_and(|(t, p)| {
                let dt = (now - *t).as_secs_f32();
                !swung && dt > 0.0 && p.position.distance(at.position) / dt < REST
            });
            self.closed = slow || now - begun > AFTER;
            if !self.closed {
                self.path.push_back((now, at));
            }
        }
        self.counted |= counts;
        let since = now - begun;
        if since > LONGEST || !counts && (self.counted || since > STARTS) {
            self.rest();
            return None;
        }
        (self.closed && counts).then(|| self.again(since)).flatten()
    }

    /// Outra coisa na mão, ou fora do jogo.
    pub fn rest(&mut self) {
        *self = Self::default();
    }

    /// Onde a lâmina passa a esta altura, indo e voltando no tempo em que a mão foi.
    fn again(&self, since: Duration) -> Option<Pose> {
        let (first, last) = (self.path.front()?, self.path.back()?);
        let whole = (last.0 - first.0).as_secs_f32();
        if whole <= 0.0 {
            return None;
        }
        let round = since.as_secs_f32() % (2.0 * whole);
        let when = if round > whole {
            2.0 * whole - round
        } else {
            round
        };
        let next = (self.path.iter()).position(|(t, _)| (*t - first.0).as_secs_f32() >= when)?;
        let (t1, b) = self.path[next];
        let (t0, a) = self.path[next.saturating_sub(1)];
        let step = (t1 - t0).as_secs_f32();
        let part = if step > 0.0 {
            (when - (t0 - first.0).as_secs_f32()) / step
        } else {
            1.0
        };
        let way: Vec3 = a.position.lerp(b.position, part);
        Some(Pose::new(way, mix(a.rotation, b.rotation, part)))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_vr::math::Quat;

    const FRAME: u64 = 14;

    fn at(x: f32) -> Pose {
        Pose::new(Vec3::new(x, 1.3, -0.6), Quat::IDENTITY)
    }

    /// Da direita (0,4) à esquerda (-0,4) em 160 ms; o gesto sai no meio; o jogo conta de `counts.0` a `counts.1` ms depois dele.
    fn swing(slash: &mut Slash, start: Instant, counts: (u64, u64)) -> Vec<(u64, Pose)> {
        let mut seen = Vec::new();
        for i in 0..90 {
            let ms = i * FRAME;
            let x = 0.4 - 0.8 * (ms.saturating_sub(200) as f32 / 160.0).min(1.0);
            let swung = i == 20;
            let on = ms >= 280 + counts.0 && ms < 280 + counts.1;
            let to = slash.step(start + Duration::from_millis(ms), at(x), swung, on);
            seen.extend(to.map(|p| (ms, p)));
        }
        seen
    }

    #[test]
    fn a_late_count_still_meets_what_the_hand_went_through() {
        let seen = swing(&mut Slash::default(), Instant::now(), (30, 500));
        let xs: Vec<f32> = seen.iter().map(|(_, p)| p.position.x).collect();
        // Passa mais de uma vez pelo meio, onde estava o alvo, e não sai do caminho da mão.
        let crossed = xs.windows(2).filter(|w| w[0] * w[1] <= 0.0).count();
        assert!(crossed >= 2, "{xs:?}");
        assert!(xs.iter().all(|x| (-0.401..=0.401).contains(x)), "{xs:?}");
        assert!(xs.iter().any(|x| *x > 0.2) && xs.iter().any(|x| *x < -0.2));
    }

    #[test]
    fn the_blade_goes_back_to_the_hand_when_the_game_stops_counting() {
        let mut slash = Slash::default();
        let seen = swing(&mut slash, Instant::now(), (30, 300));
        assert!(seen.iter().all(|(ms, _)| *ms < 580), "{seen:?}");
        assert!(slash.begun.is_none());
    }

    #[test]
    fn a_game_that_never_counts_changes_nothing() {
        let mut slash = Slash::default();
        assert!(swing(&mut slash, Instant::now(), (0, 0)).is_empty());
        assert!(slash.begun.is_none());
        // E um jogo que conta para sempre não prende a lâmina.
        let seen = swing(&mut slash, Instant::now(), (0, 5000));
        assert!(seen.iter().all(|(ms, _)| *ms <= 280 + 900));
    }

    #[test]
    fn a_blow_of_the_game_without_a_gesture_is_not_ours() {
        let (mut slash, start) = (Slash::default(), Instant::now());
        for i in 0..60 {
            let now = start + Duration::from_millis(i * FRAME);
            assert_eq!(slash.step(now, at(0.0), false, true), None);
        }
        assert!(slash.path.len() < 12);
    }
}
