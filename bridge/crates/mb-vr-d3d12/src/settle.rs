//! Centralizar sozinho ao entrar no mundo: espera a cabeça parar por um instante, para a frente ser para onde a pessoa olha.

use std::time::{Duration, Instant};

use mb_vr::math::{Pose, Vec3};

const STILL: Duration = Duration::from_millis(400);
/// Quem não para de olhar em volta não fica esperando.
const LIMIT: Duration = Duration::from_secs(4);
/// Metros, e quanto a ponta de um metro de olhar anda.
const MOVED: f32 = 0.04;

pub struct Settle {
    asked: Instant,
    since: Instant,
    at: Option<Pose>,
}

impl Settle {
    pub fn new(now: Instant) -> Self {
        Self {
            asked: now,
            since: now,
            at: None,
        }
    }

    /// `true` = agora.
    pub fn step(&mut self, now: Instant, head: Pose) -> bool {
        let far = |old: Pose| {
            let look = |p: Pose| p.rotation.rotate(Vec3::FORWARD);
            old.position.distance(head.position) > MOVED || look(old).distance(look(head)) > MOVED
        };
        if self.at.is_none_or(far) {
            (self.at, self.since) = (Some(head), now);
        }
        now - self.since >= STILL || now - self.asked >= LIMIT
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_vr::math::Quat;

    #[test]
    fn espera_a_cabeca_parar_mas_nao_para_sempre() {
        let start = Instant::now();
        let at = |ms| start + Duration::from_millis(ms);
        let turned = |yaw| Pose::new(Vec3::ZERO, Quat::from_yaw(yaw));
        let mut s = Settle::new(start);
        for i in 0..10 {
            assert!(!s.step(at(i * 100), turned(i as f32 * 0.1)));
        }
        // Parou em 900 ms; tremer um pouco não conta.
        assert!(!s.step(at(1200), turned(0.91)));
        assert!(s.step(at(1310), turned(0.9)));
        let mut s = Settle::new(start);
        let last = (0..).find(|&i| s.step(at(i * 100), turned(i as f32)));
        assert_eq!(last, Some(40));
    }
}
