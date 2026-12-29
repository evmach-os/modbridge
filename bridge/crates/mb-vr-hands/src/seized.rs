//! Quem é agarrado continua nos próprios olhos.
//!
//! O jogo mostra o agarrão por fora, ou pela cabeça da animação, que balança: em VR os dois enjoam. Aqui os olhos ficam tão longe dos pés
//! do personagem como estavam antes, acompanham devagar o corpo empurrado, e só a pessoa vira a própria cabeça.

use std::f32::consts::{PI, TAU};
use std::time::{Duration, Instant};

use mb_vr::math::Vec3;

/// O corpo leva um instante para se virar para quem agarrou.
const FACES: Duration = Duration::from_millis(250);
/// Mais que isto, em radianos, quem agarrou está fora da vista: a frente da pessoa gira para ele, de uma vez só.
const UNSEEN: f32 = 0.9;
/// Em quanto tempo a vista chega perto de onde o corpo foi empurrado.
const DRAGGED: f32 = 0.12;

/// Uma vez por agarrão; largue ao soltar-se. Vale em qualquer eixo e unidade: os rumos vêm prontos, em radianos.
#[derive(Debug, Clone, Copy)]
pub struct Seized {
    since: Instant,
    last: Instant,
    /// Dos pés aos olhos.
    up: Vec3,
    at: Vec3,
    faced: bool,
}

impl Seized {
    /// `eyes` = onde a vista estava no quadro anterior.
    pub fn new(feet: Vec3, eyes: Vec3, now: Instant) -> Self {
        Self {
            since: now,
            last: now,
            up: eyes - feet,
            at: eyes,
            faced: false,
        }
    }

    /// De onde a cabeça da pessoa parte.
    pub fn eyes(&self) -> Vec3 {
        self.at
    }

    /// Uma vez por quadro. `body` = o rumo do corpo no jogo; `look` = o de quem olha. Devolve quanto girar a frente da pessoa.
    pub fn step(&mut self, feet: Vec3, body: f32, look: f32, now: Instant) -> f32 {
        let part = 1.0 - (-(now - self.last).as_secs_f32() / DRAGGED).exp();
        self.last = now;
        self.at = self.at.lerp(feet + self.up, part);
        if self.faced || now - self.since < FACES {
            return 0.0;
        }
        self.faced = true;
        let away = (body - look + PI).rem_euclid(TAU) - PI;
        if away.abs() > UNSEEN { away } else { 0.0 }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_view_stays_over_the_feet_and_turns_once() {
        let mut now = Instant::now();
        let (feet, eyes) = (Vec3::new(1.0, 0.0, 2.0), Vec3::new(1.1, 1.7, 2.0));
        let mut seized = Seized::new(feet, eyes, now);
        assert_eq!(seized.eyes(), eyes);
        let pushed = feet + Vec3::new(0.8, 0.0, 0.0);
        let (mut turned, mut turns, mut fastest) = (0.0, 0, 0.0f32);
        for _ in 0..90 {
            now += Duration::from_millis(11);
            let before = seized.eyes();
            let turn = seized.step(pushed, 3.0, -3.0 - turned, now);
            turned += turn;
            turns += u32::from(turn != 0.0);
            fastest = fastest.max((seized.eyes() - before).length());
        }
        // Chega onde o corpo foi parar, na mesma altura, sem pular de uma vez.
        assert!((seized.eyes() - eyes - Vec3::new(0.8, 0.0, 0.0)).length() < 0.01);
        assert!(fastest < 0.1, "{fastest}");
        // De 3 a -3 radianos faltam só 0,28: quem agarrou já estava à vista.
        assert_eq!(turns, 0);

        let mut seized = Seized::new(feet, eyes, now);
        assert_eq!(seized.step(feet, 2.0, 0.0, now), 0.0);
        now += FACES;
        assert!((seized.step(feet, 2.0, 0.0, now) - 2.0).abs() < 1e-5);
        assert_eq!(seized.step(feet, 2.0, 0.0, now), 0.0);
    }
}
