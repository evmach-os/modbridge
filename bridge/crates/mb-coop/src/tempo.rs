//! O ponto do movimento: o mesmo golpe, começado mais cedo num jogo, acerta mais cedo nele. Quem manda no inimigo conta em que ponto o
//! movimento está e quão depressa anda; quem copia acelera, freia ou pula até o mesmo ponto.

/// Um salto, se a diferença passa disto; abaixo, só muda a velocidade, que some com ela neste outro tempo.
const JUMP_S: f32 = 0.15;
const CATCH_S: f32 = 0.5;
const MOST: f32 = 0.3;
/// Sem notícia nova, o movimento segue sozinho até aqui.
const AHEAD_MS: f64 = 250.0;
const KEEP: usize = 24;
/// Quadros que não se veem: o que falta para não pular, e o menor passo que vale a pena.
const NEAR: f32 = 0.5;
const LEAST: f32 = 0.02;
/// O quadro mais demorado que conta: numa parada do jogo, a cópia não sai correndo.
const SLOWEST_S: f32 = 0.1;

/// Em que ponto o movimento está, e quanto anda por segundo, na unidade do jogo (quadros, por exemplo).
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Tempo {
    pub at: f32,
    pub pace: f32,
}

/// O que fazer com a cópia: pular a este ponto, e andar nesta velocidade.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Fix {
    pub jump: Option<f32>,
    pub pace: f32,
}

impl Tempo {
    /// `here` = o ponto em que a cópia está, de um movimento que vai até `end`.
    pub fn fix(&self, here: f32, end: f32) -> Fix {
        let calm = Fix {
            jump: None,
            pace: self.pace,
        };
        let fine = [self.at, self.pace, here, end]
            .iter()
            .all(|v| v.is_finite());
        // Passou do fim: ou acabou, ou deu a volta, e a próxima notícia diz.
        if !fine || self.pace <= 0.0 || end <= 0.0 || !(0.0..end).contains(&self.at) {
            return calm;
        }
        let mut late = self.at - here;
        // Um movimento que se repete: um já deu a volta, e o outro não.
        if late.abs() > end / 2.0 {
            late -= end.copysign(late);
        }
        let seconds = late / self.pace;
        if seconds.abs() > JUMP_S {
            return Fix {
                jump: Some(self.at),
                ..calm
            };
        }
        Fix {
            pace: self.pace * (1.0 + (seconds / CATCH_S).clamp(-MOST, MOST)),
            ..calm
        }
    }

    /// Para o jogo que não aceita a velocidade que se põe: em que quadro pôr a cópia agora, se ela anda sozinha a `own` quadros por segundo e
    /// passaram `passed` segundos. `resized` = o movimento acabou de mudar de tamanho, e o motor mudou o quadro junto. `None` = está bom.
    pub fn nudge(&self, here: f32, end: f32, own: f32, passed: f32, resized: bool) -> Option<f32> {
        let fix = self.fix(here, end);
        let far = (self.at - here).abs() > NEAR;
        if let Some(at) = fix.jump.or((resized && far).then_some(self.at)) {
            return (0.0..end).contains(&at).then_some(at);
        }
        let step = (fix.pace - own) * passed.clamp(0.0, SLOWEST_S);
        let at = here + step;
        (step.is_finite() && step.abs() > LEAST && (0.0..end).contains(&at)).then_some(at)
    }
}

/// De quem manda: mede a velocidade pelo que o movimento andou entre duas leituras.
#[derive(Default)]
pub(crate) struct Meter {
    last: Option<(u32, i64, f32)>,
    pace: f32,
}

impl Meter {
    /// `which` muda a cada movimento novo.
    pub fn see(&mut self, which: u32, at: Option<f32>, now: i64) -> Tempo {
        let Some(at) = at.filter(|v| v.is_finite()) else {
            *self = Self::default();
            return Tempo::default();
        };
        match self.last {
            Some((same, then, from)) if same == which => {
                if now <= then {
                    return Tempo {
                        at,
                        pace: self.pace,
                    };
                }
                let pace = (at - from) * 1000.0 / (now - then) as f32;
                // Para trás: deu a volta, e a velocidade é a de antes.
                if pace >= 0.0 {
                    let first = self.pace == 0.0;
                    self.pace += (pace - self.pace) * if first { 1.0 } else { 0.25 };
                }
            }
            _ => self.pace = 0.0,
        }
        self.last = Some((which, now, at));
        Tempo {
            at,
            pace: self.pace,
        }
    }
}

/// De quem copia: o que se ouviu, com a hora de quem mandou.
#[derive(Default)]
pub(crate) struct Heard(Vec<(i64, u32, Tempo)>);

impl Heard {
    pub fn push(&mut self, ms: i64, which: u32, tempo: Tempo) {
        if self.0.last().is_some_and(|(last, ..)| *last >= ms) {
            return;
        }
        self.0.push((ms, which, tempo));
        let old = self.0.len().saturating_sub(KEEP);
        self.0.drain(..old);
    }

    pub fn clear(&mut self) {
        self.0.clear();
    }

    /// O ponto do movimento neste instante de quem mandou.
    pub fn at(&self, when: f64) -> Option<Tempo> {
        let next = self.0.partition_point(|(ms, ..)| *ms as f64 <= when);
        let (ms, _, tempo) = self.0.get(next.checked_sub(1)?)?;
        let past = (when - *ms as f64).min(AHEAD_MS) as f32 / 1000.0;
        (tempo.pace > 0.0).then_some(Tempo {
            at: tempo.at + tempo.pace * past,
            pace: tempo.pace,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const SIXTY: f32 = 60.0;

    #[test]
    fn a_game_that_ignores_the_speed_still_catches_up() {
        // Lá o movimento anda a 66 por segundo; aqui, sempre a 60, e começou 6 quadros atrás.
        let (mut here, mut there) = (4.0f32, 10.0f32);
        for i in 0..150 {
            let tempo = Tempo {
                at: there,
                pace: 66.0,
            };
            let before = here;
            here = tempo
                .nudge(here, 300.0, SIXTY, 1.0 / SIXTY, false)
                .unwrap_or(here);
            assert!(
                here >= before && here - before < 1.0,
                "{i}: sem pulo, sem volta"
            );
            (here, there) = (here + 1.0, there + 1.1);
        }
        assert!((there - here).abs() < 0.3, "{there} {here}");
    }

    #[test]
    fn a_movement_that_changed_its_size_goes_straight_to_the_frame() {
        let tempo = Tempo {
            at: 11.3,
            pace: SIXTY,
        };
        assert_eq!(tempo.nudge(7.6, 139.0, SIXTY, 0.016, true), Some(11.3));
        // Já está nele: não se mexe. E nunca além do fim.
        assert_eq!(tempo.nudge(11.3, 139.0, SIXTY, 0.016, true), None);
        assert_eq!(tempo.nudge(7.6, 9.0, SIXTY, 0.016, true), None);
        let odd = Tempo {
            at: f32::NAN,
            pace: SIXTY,
        };
        assert_eq!(odd.nudge(7.6, 139.0, f32::NAN, 0.016, true), None);
    }

    #[test]
    fn a_copy_that_starts_late_strikes_at_the_same_time() {
        // A cópia começa 100 ms depois: chega ao golpe, no quadro 60, quase junto.
        let (mut here, mut most) = (0.0f32, 0.0f32);
        for i in 0..60 {
            let there = 6.0 + i as f32;
            let fix = Tempo {
                at: there,
                pace: SIXTY,
            }
            .fix(here, 120.0);
            here = fix.jump.unwrap_or(here) + fix.pace / SIXTY;
            most = most.max(fix.pace);
        }
        assert!((here - 66.0).abs() < 1.5, "{here}");
        assert!(most <= SIXTY * (1.0 + MOST) + 0.1);
    }

    #[test]
    fn far_apart_it_jumps_and_a_loop_goes_by_the_short_way() {
        let at = |at| Tempo { at, pace: SIXTY };
        assert_eq!(at(50.0).fix(10.0, 120.0).jump, Some(50.0));
        let near = at(1.0).fix(118.0, 120.0);
        assert!(near.jump.is_none() && near.pace > SIXTY, "deu a volta");
        assert_eq!(at(130.0).fix(119.0, 120.0).jump, None, "acabou");
        assert_eq!(at(f32::NAN).fix(1.0, 120.0).jump, None);
    }

    #[test]
    fn the_pace_is_measured_and_the_time_between_news_is_filled() {
        let mut meter = Meter::default();
        let mut heard = Heard::default();
        for i in 0..20i64 {
            let tempo = meter.see(1, Some(i as f32 * 0.6), i * 20);
            heard.push(i * 20, 1, tempo);
        }
        let now = heard.at(395.0).unwrap();
        assert!((now.pace - 30.0).abs() < 0.5, "câmera lenta: {now:?}");
        assert!((now.at - 11.85).abs() < 0.2, "{now:?}");
        assert_eq!(meter.see(2, Some(0.0), 400).pace, 0.0, "outro movimento");
        assert_eq!(meter.see(2, None, 420), Tempo::default());
    }
}
