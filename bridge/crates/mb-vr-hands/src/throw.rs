//! Um arremesso: a mão leva algo, ganha velocidade e se abre. Só contas.
//!
//! O [`crate::moves`] reconhece o de uma granada tirada do peito e só diz que ela foi lançada. Aqui a direção também sai, para o
//! jogo que arremessa para onde se olha.

use std::time::{Duration, Instant};

use mb_vr::math::Vec3;

/// Mais devagar que isto (m/s), abrir a mão só larga.
const FAST: f32 = 1.6;
/// Quem arremessa abre a mão um pouco depois do ponto mais rápido.
const LATE: Duration = Duration::from_millis(150);
/// Um intervalo maior que este sem leituras: recomeça.
const GAP: Duration = Duration::from_millis(250);

/// Um controle leve, com a mão que para no meio da sala, não passa de uns 6 m/s: na vida real, a granada sairia com o dobro disso.
const STRONGER: f32 = 2.0;
/// Mais rápido que isto (m/s) ninguém arremessa: é um salto do rastreamento.
const FASTEST: f32 = 18.0;

/// Com que velocidade o objeto sai, para uma mão a `speed`, os dois em m/s.
pub fn launch(speed: Vec3) -> Vec3 {
    let out = speed * STRONGER;
    let length = out.length();
    if length > FASTEST {
        out * (FASTEST / length)
    } else {
        out
    }
}

/// Onde um objeto lançado de `from` está depois de `t` segundos, com a gravidade em m/s² (positiva para baixo).
pub fn along(from: Vec3, speed: Vec3, gravity: f32, t: f32) -> Vec3 {
    from + speed * t + Vec3::new(0.0, -0.5 * gravity * t * t, 0.0)
}

/// O que aconteceu ao abrir a mão.
#[derive(Debug, Clone, Copy, PartialEq)]
pub enum Let {
    /// A velocidade da mão, em m/s, no espaço em que ela foi lida.
    Thrown(Vec3),
    Dropped,
}

#[derive(Debug, Clone, Copy, Default)]
pub struct Throw {
    last: Option<(Instant, Vec3)>,
    speed: Vec3,
    /// O ponto mais rápido de há pouco.
    best: Option<(Instant, Vec3)>,
    held: bool,
}

impl Throw {
    /// `held` = a mão está fechada. `Some` só na leitura em que ela se abre.
    pub fn step(&mut self, now: Instant, hand: Vec3, held: bool) -> Option<Let> {
        let before = self.last.replace((now, hand));
        let before = before.filter(|(t, _)| now.saturating_duration_since(*t) <= GAP);
        let Some((then, from)) = before else {
            *self = Self {
                last: self.last,
                held,
                ..Self::default()
            };
            return None;
        };
        let dt = now.saturating_duration_since(then).as_secs_f32();
        if dt > 0.0 {
            // Média curta: um quadro torto do rastreamento não vira arremesso.
            let raw = (hand - from) * (1.0 / dt);
            self.speed = self.speed.lerp(raw, (dt / 0.03).min(1.0));
        }
        let fresh = |t: Instant| now.saturating_duration_since(t) < LATE;
        let beaten = self
            .best
            .is_none_or(|(t, v)| !fresh(t) || self.speed.length() > v.length());
        if beaten {
            self.best = Some((now, self.speed));
        }
        let opened = std::mem::replace(&mut self.held, held) && !held;
        opened.then(|| match self.best {
            Some((_, v)) if v.length() > FAST => Let::Thrown(v),
            _ => Let::Dropped,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// A mão anda `speed` por 300 ms, para, e se abre `late` ms depois.
    fn run(speed: Vec3, late: u64) -> Option<Let> {
        let (mut t, begin) = (Throw::default(), Instant::now());
        let mut out = None;
        for ms in (0..700).step_by(10) {
            let moved = speed * (ms.min(300) as f32 / 1000.0);
            let now = begin + Duration::from_millis(ms);
            let said = t.step(now, moved, ms < 300 + late);
            assert!(said.is_none() || out.is_none(), "uma vez só");
            out = out.or(said);
        }
        out
    }

    #[test]
    fn a_fast_hand_throws_the_way_it_went() {
        let Some(Let::Thrown(v)) = run(Vec3::new(0.0, 1.0, -3.0), 50) else {
            panic!("não arremessou")
        };
        assert!(v.z < -2.5 && v.y > 0.8, "{v:?}");
    }

    #[test]
    fn a_slow_or_stopped_hand_only_lets_go() {
        assert_eq!(run(Vec3::new(0.0, 0.0, -0.8), 20), Some(Let::Dropped));
        assert_eq!(run(Vec3::new(0.0, 0.0, -3.0), 300), Some(Let::Dropped));
    }

    #[test]
    fn a_stronger_hand_throws_farther_up_to_a_limit() {
        assert_eq!(launch(Vec3::new(0.0, 1.0, -3.0)), Vec3::new(0.0, 2.0, -6.0));
        let wild = launch(Vec3::new(0.0, 30.0, -40.0));
        assert!((wild.length() - 18.0).abs() < 1e-3 && wild.y > 0.0);
        // A 45°, a distância no plano é v²/g.
        let v = launch(Vec3::new(0.0, 3.0, -3.0));
        let t = 2.0 * v.y / 9.8;
        let end = along(Vec3::ZERO, v, 9.8, t);
        assert!(end.y.abs() < 1e-3 && (end.z + 7.35).abs() < 0.01, "{end:?}");
    }

    #[test]
    fn a_gap_starts_over() {
        let (mut t, now) = (Throw::default(), Instant::now());
        t.step(now, Vec3::ZERO, true);
        let later = now + Duration::from_secs(2);
        assert_eq!(t.step(later, Vec3::new(9.0, 0.0, 0.0), false), None);
    }
}
