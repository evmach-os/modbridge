//! A arma de fogo pronta na mão. Há jogos que a baixam depois de um tempo sem atirar, e o próximo aperto curto só a levanta: o tiro se perde.
//! No VR quem baixa a arma é o braço do usuário. Nada aqui toca no gatilho: encostar o dedo nunca pode dar um tiro.

use std::time::{Duration, Instant};

/// Como o jogo está com a arma.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Gun {
    Ready,
    Lowered,
    /// Atirando, recarregando, guardada.
    Other,
}

/// Bem menos que o tempo do jogo.
const EVERY: Duration = Duration::from_secs(1);
/// A arma leva 0,3 s para subir. Se não subiu até aqui, o jogo não deixa.
const RISES: Duration = Duration::from_secs(1);

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Step {
    /// Dizer ao jogo que a arma está em uso, para ele não a baixar.
    Keep,
    /// Pedir que ele a levante.
    Raise,
    /// Desfazer o pedido: subiu, ou não vai subir.
    Settle,
}

#[derive(Debug, Default)]
pub struct Ready {
    kept: Option<Instant>,
    /// O pedido para levantar que está valendo.
    raising: Option<Instant>,
    /// Este dedo no gatilho já pediu.
    asked: bool,
}

impl Ready {
    /// Pronta, ela continua pronta. Já baixada (o jogo a sacou assim, ou a baixou numa cena), sobe quando o dedo encosta no
    /// gatilho, uma vez só: se o jogo não deixa, não insistimos.
    pub fn step(&mut self, now: Instant, state: Gun, on_trigger: bool) -> Option<Step> {
        self.asked &= on_trigger && state == Gun::Lowered;
        if let Some(since) = self.raising {
            if state == Gun::Lowered && now - since < RISES {
                return None;
            }
            self.raising = None;
            // A próxima volta já a mantém pronta.
            self.kept = None;
            return Some(Step::Settle);
        }
        match state {
            Gun::Ready if self.kept.is_none_or(|at| now - at >= EVERY) => {
                self.kept = Some(now);
                Some(Step::Keep)
            }
            Gun::Lowered if on_trigger && !self.asked => {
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

/// Mirar é coisa do braço: a arma está mesmo erguida? Para jogos que têm um estado de mira, com andar lento, avisos escondidos e inimigos
/// que reagem. A meia altura vale o que já valia. Correndo, nunca.
#[derive(Debug, Default, Clone, Copy)]
pub struct Lift {
    up: bool,
    running: bool,
}

/// A mão abaixo dos olhos, em metros: menos que o primeiro ergue, mais que o segundo abaixa.
const RAISED: f32 = 0.42;
const LOWERED: f32 = 0.5;
/// O cano para baixo, como a altura da frente dele: de 1 (para o chão) a -1.
const LEVEL: f32 = 0.5;
const DROPPED: f32 = 0.65;

impl Lift {
    pub const fn new() -> Self {
        Self {
            up: false,
            running: false,
        }
    }

    /// Uma vez por leitura do controle. `below` = quanto a mão está abaixo dos olhos; `down` = quanto o cano aponta para baixo; `run` = a
    /// pessoa pediu para correr agora; `walks` = ela anda pelo analógico.
    pub fn step(&mut self, below: f32, down: f32, run: bool, walks: bool) -> bool {
        self.running = walks && (self.running || run);
        let (far, steep) = if self.up {
            (LOWERED, DROPPED)
        } else {
            (RAISED, LEVEL)
        };
        self.up = below < far && down < steep;
        self.up && !self.running
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_gun_aims_when_the_arm_lifts_it_and_never_on_the_run() {
        let mut lift = Lift::new();
        assert!(!lift.step(0.7, 0.0, false, false), "no quadril");
        assert!(lift.step(0.2, 0.0, false, false));
        // A meia altura vale o que já valia.
        assert!(lift.step(0.46, 0.55, false, false));
        assert!(!lift.step(0.2, 0.9, false, false), "para o chão");
        assert!(!lift.step(0.46, 0.55, false, false));
        // Um clique corre até o analógico voltar ao meio.
        assert!(!lift.step(0.2, 0.0, true, true));
        assert!(!lift.step(0.2, 0.0, false, true));
        assert!(lift.step(0.2, 0.0, false, false));
    }

    #[test]
    fn a_ready_gun_stays_ready_and_a_lowered_one_waits_for_the_finger() {
        let (t, mut ready) = (Instant::now(), Ready::default());
        let ms = |n| t + Duration::from_millis(n);
        assert_eq!(ready.step(ms(0), Gun::Ready, false), Some(Step::Keep));
        assert_eq!(
            ready.step(ms(900), Gun::Ready, true),
            None,
            "uma vez por segundo"
        );
        assert_eq!(ready.step(ms(1000), Gun::Ready, false), Some(Step::Keep));
        assert_eq!(ready.step(ms(1100), Gun::Lowered, false), None);
        assert_eq!(ready.step(ms(1200), Gun::Lowered, true), Some(Step::Raise));
        assert_eq!(ready.step(ms(1400), Gun::Lowered, true), None);
        assert_eq!(ready.step(ms(1500), Gun::Ready, true), Some(Step::Settle));
        assert_eq!(ready.step(ms(1600), Gun::Ready, true), Some(Step::Keep));
        assert_eq!(ready.step(ms(9000), Gun::Other, true), None);
    }

    #[test]
    fn where_the_game_forbids_guns_the_request_is_undone_and_not_repeated() {
        let (t, mut ready) = (Instant::now(), Ready::default());
        let ms = |n| t + Duration::from_millis(n);
        assert_eq!(ready.step(ms(0), Gun::Lowered, true), Some(Step::Raise));
        assert_eq!(ready.step(ms(1000), Gun::Lowered, true), Some(Step::Settle));
        for later in [1100, 9000] {
            assert_eq!(ready.step(ms(later), Gun::Lowered, true), None);
        }
        assert_eq!(ready.step(ms(9100), Gun::Lowered, false), None);
        assert_eq!(ready.step(ms(9200), Gun::Lowered, true), Some(Step::Raise));
        // A arma foi guardada no meio, ou o VR desligou: o pedido não fica para trás.
        assert_eq!(ready.step(ms(9300), Gun::Other, false), Some(Step::Settle));
        assert_eq!(ready.step(ms(9400), Gun::Lowered, true), Some(Step::Raise));
        assert!(ready.stop() && !ready.stop());
    }
}
