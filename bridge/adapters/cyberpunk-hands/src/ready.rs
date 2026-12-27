//! A arma de fogo pronta na mão. Depois de um tempo sem atirar o jogo a baixa, e o próximo aperto curto só a levanta: o tiro se perde.
//! No VR quem baixa a arma é o braço do usuário. Nada aqui toca no gatilho: encostar o dedo nunca pode dar um tiro.

use std::time::{Duration, Instant};

/// `gamePSMRangedWeaponStates`.
const READY: i64 = 5;
const LOWERED: i64 = 6;
/// Bem menos que o tempo do jogo.
const EVERY: Duration = Duration::from_secs(1);
/// A arma leva 0,3 s para subir. Se não subiu até aqui, o jogo não deixa.
const RISES: Duration = Duration::from_secs(1);

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Step {
    /// Dizer ao jogo que a arma está em uso, para ele não a baixar.
    Keep,
    /// Pedir que ele a levante.
    Raise,
    /// Desfazer o pedido: subiu, ou não vai subir.
    Settle,
}

#[derive(Debug, Default)]
pub(crate) struct Ready {
    kept: Option<Instant>,
    /// O pedido para levantar que está valendo.
    raising: Option<Instant>,
    /// Este dedo no gatilho já pediu.
    asked: bool,
}

impl Ready {
    /// Pronta, ela continua pronta. Já baixada (o jogo a sacou assim, ou a baixou numa cena), sobe quando o dedo encosta no
    /// gatilho, uma vez só: se o jogo não deixa, não insistimos.
    pub fn step(&mut self, now: Instant, state: i64, on_trigger: bool) -> Option<Step> {
        self.asked &= on_trigger && state == LOWERED;
        if let Some(since) = self.raising {
            if state == LOWERED && now - since < RISES {
                return None;
            }
            self.raising = None;
            // A próxima volta já a mantém pronta.
            self.kept = None;
            return Some(Step::Settle);
        }
        match state {
            READY if self.kept.is_none_or(|at| now - at >= EVERY) => {
                self.kept = Some(now);
                Some(Step::Keep)
            }
            LOWERED if on_trigger && !self.asked => {
                (self.asked, self.raising) = (true, Some(now));
                Some(Step::Raise)
            }
            _ => None,
        }
    }

    /// Esquece tudo. Havia um pedido valendo?
    pub fn stop(&mut self) -> bool {
        std::mem::take(self).raising.is_some()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_ready_gun_stays_ready_and_a_lowered_one_waits_for_the_finger() {
        let (t, mut ready) = (Instant::now(), Ready::default());
        let ms = |n| t + Duration::from_millis(n);
        assert_eq!(ready.step(ms(0), READY, false), Some(Step::Keep));
        assert_eq!(
            ready.step(ms(900), READY, true),
            None,
            "uma vez por segundo"
        );
        assert_eq!(ready.step(ms(1000), READY, false), Some(Step::Keep));
        assert_eq!(ready.step(ms(1100), LOWERED, false), None);
        assert_eq!(ready.step(ms(1200), LOWERED, true), Some(Step::Raise));
        assert_eq!(ready.step(ms(1400), LOWERED, true), None);
        assert_eq!(ready.step(ms(1500), READY, true), Some(Step::Settle));
        assert_eq!(ready.step(ms(1600), READY, true), Some(Step::Keep));
        for other in [-1, 0, 1, 2, 3, 4, 7, 8] {
            assert_eq!(ready.step(ms(9000), other, true), None, "{other}");
        }
    }

    #[test]
    fn where_the_game_forbids_guns_the_request_is_undone_and_not_repeated() {
        let (t, mut ready) = (Instant::now(), Ready::default());
        let ms = |n| t + Duration::from_millis(n);
        assert_eq!(ready.step(ms(0), LOWERED, true), Some(Step::Raise));
        assert_eq!(ready.step(ms(1000), LOWERED, true), Some(Step::Settle));
        for later in [1100, 9000] {
            assert_eq!(ready.step(ms(later), LOWERED, true), None);
        }
        assert_eq!(ready.step(ms(9100), LOWERED, false), None);
        assert_eq!(ready.step(ms(9200), LOWERED, true), Some(Step::Raise));
        // A arma foi guardada no meio, ou o VR desligou: o pedido não fica para trás.
        assert_eq!(ready.step(ms(9300), 0, false), Some(Step::Settle));
        assert_eq!(ready.step(ms(9400), LOWERED, true), Some(Step::Raise));
        assert!(ready.stop() && !ready.stop());
    }
}
