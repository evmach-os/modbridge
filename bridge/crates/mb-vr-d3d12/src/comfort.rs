//! A vinheta de conforto: as bordas escurecem quando o jogo gira ou anda e o corpo não. Mexer a cabeça não conta.

use std::time::{Duration, Instant};

use mb_vr::math::{Pose, Vec3};

/// Metros por segundo em que começa e em que chega ao máximo.
const WALK: [f32; 2] = [0.3, 2.5];
/// Radianos por segundo.
const TURN: [f32; 2] = [0.2, 1.2];
/// Um salto deste tamanho de uma vez é uma troca de lugar ou o giro por toque, que não enjoam.
const JUMP: (f32, f32) = (1.5, 0.2);
/// Sem mudança por este tempo, parou.
const STILL: Duration = Duration::from_millis(60);
/// Segundos para aparecer e para sumir.
const IN: f32 = 0.15;
const OUT: f32 = 0.35;

#[derive(Debug, Default)]
pub struct Motion {
    /// O último lugar diferente.
    last: Option<(Instant, Pose)>,
    stepped: Option<Instant>,
    /// O que o movimento pede agora, e o que está valendo, de 0 a 1.
    asked: f32,
    amount: f32,
}

impl Motion {
    /// `ground`: onde o jogo pôs a posição neutra da pessoa, no mundo dele, em metros. Devolve de 0 a 1.
    pub fn step(&mut self, now: Instant, ground: Option<Pose>) -> f32 {
        match (ground, self.last) {
            (None, _) => (self.last, self.asked) = (None, 0.0),
            (Some(g), None) => self.last = Some((now, g)),
            (Some(g), Some((at, before))) => {
                let seconds = (now - at).as_secs_f32();
                let walked = g.position.distance(before.position);
                let turned = angle(before, g);
                if walked > 1e-4 || turned > 1e-4 {
                    self.last = Some((now, g));
                    if walked < JUMP.0 && turned < JUMP.1 && seconds > 1e-3 {
                        let part =
                            |v: f32, [from, to]: [f32; 2]| (v / seconds - from) / (to - from);
                        self.asked = part(walked, WALK).max(part(turned, TURN)).clamp(0.0, 1.0);
                    }
                } else if now - at > STILL {
                    self.asked = 0.0;
                    self.last = Some((now, g));
                }
            }
        }
        let seconds = self
            .stepped
            .replace(now)
            .map_or(0.0, |t| (now - t).as_secs_f32());
        let toward = self.asked - self.amount;
        let time = if toward > 0.0 { IN } else { OUT };
        self.amount += toward * (1.0 - (-3.0 * seconds / time).exp());
        self.amount
    }
}

fn angle(a: Pose, b: Pose) -> f32 {
    // Pelo quanto dois eixos andaram: não perde precisão em ângulos pequenos.
    [Vec3::FORWARD, Vec3::RIGHT]
        .map(|v| a.rotation.rotate(v).distance(b.rotation.rotate(v)))
        .into_iter()
        .fold(0.0, f32::max)
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_vr::math::Quat;

    fn run(m: &mut Motion, from: Instant, place: impl Fn(f32) -> Option<Pose>) -> (Instant, f32) {
        let mut out = 0.0;
        let mut now = from;
        // O headset a 120 Hz e o jogo a 80.
        for i in 0..120 {
            now = from + Duration::from_micros(i * 8333);
            let game = (i as f32 / 120.0 * 80.0).floor() / 80.0;
            out = m.step(now, place(game));
        }
        (now, out)
    }

    #[test]
    fn so_o_movimento_do_jogo_escurece() {
        let at = |x: f32, yaw: f32| Some(Pose::new(Vec3::new(x, 0.0, 900.0), Quat::from_yaw(yaw)));
        let mut m = Motion::default();
        let start = Instant::now();
        let (now, parado) = run(&mut m, start, |_| at(5.0, 1.0));
        assert_eq!(parado, 0.0);
        let (now, correndo) = run(&mut m, now, |t| at(5.0 + 4.0 * t, 1.0));
        assert!(correndo > 0.95, "{correndo}");
        let (now, parou) = run(&mut m, now, |_| at(9.0, 1.0));
        assert!(parou < 0.01, "{parou}");
        let (now, girando) = run(&mut m, now, |t| at(9.0, 1.0 + 2.0 * t));
        assert!(girando > 0.95, "{girando}");
        let (now, _) = run(&mut m, now, |_| at(9.0, 3.0));
        // Um toque de 45° e uma viagem: nada.
        let (now, toque) = run(&mut m, now, |t| at(9.0, if t < 0.98 { 3.0 } else { 3.8 }));
        assert!(toque < 0.01, "{toque}");
        let (now, viagem) = run(&mut m, now, |t| at(if t < 0.98 { 9.0 } else { 700.0 }, 3.8));
        assert!(viagem < 0.01, "{viagem}");
        run(&mut m, now, |t| at(700.0 + 4.0 * t, 3.8));
        let (_, menu) = run(&mut m, now + Duration::from_secs(1), |_| None);
        assert!(menu < 0.01);
    }
}
