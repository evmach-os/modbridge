//! A hora de mandar cada quadro de poses. Contar "já passou o período?" a partir do último envio soma o atraso de cada volta do laço: com um
//! laço de 16 ms, 20 ms viram 32. Aqui a hora do próximo já está marcada, e o atraso de um não empurra os seguintes.

/// De quanto em quanto tempo quem joga manda onde está, se a sala não disser outra coisa.
pub const PERIOD_MS: i64 = 20;

#[derive(Debug, Default, Clone, Copy)]
pub struct Beat {
    next: Option<i64>,
}

impl Beat {
    /// É hora de mandar? Quem perdeu mais de um período não manda os que faltaram.
    pub fn due(&mut self, now_ms: i64, period_ms: i64) -> bool {
        // Longe demais: o relógio recomeçou, ou o período era outro.
        let sane = |next: &i64| *next - now_ms <= period_ms;
        let next = self.next.filter(sane).unwrap_or(now_ms);
        if now_ms < next {
            return false;
        }
        self.next = Some(if now_ms - next >= period_ms {
            now_ms + period_ms
        } else {
            next + period_ms
        });
        true
    }

    /// Quanto falta para o próximo.
    pub fn left(&self, now_ms: i64) -> i64 {
        self.next.map_or(0, |next| (next - now_ms).max(0))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Os instantes de envio, com um laço de `step` ms.
    fn sent(step: f64) -> Vec<i64> {
        let mut beat = Beat::default();
        let all = (0..600).map(|i| 1_000 + (f64::from(i) * step) as i64);
        all.filter(|now| beat.due(*now, PERIOD_MS)).collect()
    }

    #[test]
    fn the_mean_is_the_period_whatever_the_loop() {
        for step in [1.0, 5.0, 12.0, 14.0, 16.7] {
            let all = sent(step);
            let mean = (all[all.len() - 1] - all[0]) as f64 / (all.len() - 1) as f64;
            assert!((mean - 20.0).abs() < 0.5, "laço de {step}: {mean}");
            let worst = all.windows(2).map(|w| w[1] - w[0]).max().unwrap();
            assert!(worst <= 20 + step.ceil() as i64, "laço de {step}: {worst}");
        }
    }

    #[test]
    fn a_slow_game_sends_once_per_frame_and_never_in_bursts() {
        assert!(sent(33.3).windows(2).all(|w| w[1] - w[0] <= 34));
        let mut beat = Beat::default();
        assert!(beat.due(0, 20) && !beat.due(19, 20) && beat.due(20, 20));
        assert_eq!((beat.left(25), beat.left(90)), (15, 0));
        // Parou meio segundo: um só, e não os que faltaram.
        assert!(beat.due(500, 20) && !beat.due(510, 20));
        assert!(beat.due(520, 20));
        assert!(beat.due(5, 20), "o relógio recomeçou");
    }
}
