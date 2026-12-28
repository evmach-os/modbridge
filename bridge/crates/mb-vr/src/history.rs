//! Com que cabeça cada câmera foi montada: da câmera que está numa imagem de volta à pose do headset.

use std::time::{Duration, Instant};

use crate::coords::EngineAxes;
use crate::math::{Pose, Quat, Vec3};

/// Quadros guardados: bem mais do que o jogo tem em andamento.
const KEPT: usize = 32;
/// Distância entre as pontas dos vetores para ser a mesma câmera: perto de 0,1°.
const SAME: f32 = 0.002;

#[derive(Debug, Clone, Copy)]
struct Entry {
    at: Instant,
    /// O olhar inteiro, sem a entrada suave.
    head: Pose,
    /// Quanto a câmera foi para o lado, até o olho principal.
    aside: f32,
    forward: Vec3,
    up: Vec3,
}

#[derive(Debug)]
pub struct History {
    entries: [Option<Entry>; KEPT],
    next: usize,
}

impl Default for History {
    fn default() -> Self {
        Self::new()
    }
}

impl History {
    pub const fn new() -> Self {
        Self {
            entries: [None; KEPT],
            next: 0,
        }
    }

    /// `camera` é a rotação final entregue ao jogo, nos eixos dele.
    pub fn push(&mut self, at: Instant, head: Pose, aside: f32, camera: Quat, axes: &EngineAxes) {
        self.entries[self.next] = Some(Entry {
            at,
            head,
            aside,
            forward: camera.rotate(axes.direction_to_engine(Vec3::FORWARD)),
            up: camera.rotate(axes.direction_to_engine(Vec3::UP)),
        });
        self.next = (self.next + 1) % KEPT;
    }

    /// A cabeça da câmera que aponta assim, quanto ela foi para o lado e há quanto tempo foi lida. Entre iguais, a mais
    /// nova.
    pub fn find(&self, now: Instant, forward: Vec3, up: Vec3) -> Option<(Pose, f32, Duration)> {
        let mut best: Option<(f32, &Entry)> = None;
        for back in 1..=KEPT {
            let Some(e) = &self.entries[(self.next + KEPT - back) % KEPT] else {
                break;
            };
            let far = e.forward.distance(forward).max(e.up.distance(up));
            if far <= SAME && best.is_none_or(|(b, _)| far < b) {
                best = Some((far, e));
            }
        }
        best.map(|(_, e)| (e.head, e.aside, now.saturating_duration_since(e.at)))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn acha_a_cabeca_da_imagem_mesmo_atrasada() {
        let start = Instant::now();
        let ms = |n| start + Duration::from_millis(n);
        // Virando 90° por segundo a 80 quadros por segundo.
        let yaw = |i: u64| Quat::from_axis_angle(Vec3::new(0.0, 0.0, 1.0), i as f32 * 0.02);
        let head = |i: u64| Pose::new(Vec3::new(i as f32, 0.0, 0.0), Quat::from_yaw(0.0));
        let mut h = History::new();
        let look = |i| yaw(i).rotate(Vec3::new(0.0, 1.0, 0.0));
        let up = Vec3::new(0.0, 0.0, 1.0);
        assert!(h.find(ms(0), look(0), up).is_none());
        (0..100).for_each(|i| h.push(ms(i * 12), head(i), 0.03, yaw(i), &EngineAxes::Z_UP));
        let (found, aside, age) = h.find(ms(99 * 12), look(96), up).unwrap();
        assert_eq!((found, aside), (head(96), 0.03));
        assert_eq!(age, Duration::from_millis(36));
        assert!(h.find(ms(0), look(10), up).is_none(), "já saiu da lista");
        assert!(h.find(ms(0), look(96) * -1.0, up).is_none(), "outra câmera");
    }
}
