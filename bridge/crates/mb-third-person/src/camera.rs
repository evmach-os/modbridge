//! A câmera sobre o ombro. Ela gira em volta de um ponto ao lado da cabeça, e não do corpo: a pessoa fica sempre no mesmo lugar da
//! tela. Uma parede a aproxima depressa e a solta devagar.

use crate::{Vec3, along, between, direction, ease, look::Look, right};

/// Onde a câmera fica, em relação aos pés da pessoa.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Spot {
    /// Do lado do ombro direito, e do esquerdo: quem segura a arma com a direita ocupa mais o outro lado.
    pub side: f32,
    pub left: f32,
    pub height: f32,
    /// Atrás, ao longo do olhar.
    pub back: f32,
    /// A abertura, na medida do jogo.
    pub fov: f32,
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Setup {
    pub walking: Spot,
    pub aiming: Spot,
    /// Segundos para ir de uma à outra.
    pub raise: f32,
    /// Quanto a câmera fica longe de uma parede.
    pub skin: f32,
    /// A menor altura do olho acima dos pés.
    pub floor: f32,
}

/// O que mostrar neste quadro.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct View {
    pub eye: Vec3,
    pub target: Vec3,
    pub fov: f32,
    /// Quanto da distância a parede deixou, de 0 a 1: perto de 0, o corpo tampa a vista.
    pub room: f32,
}

/// Entre um quadro e outro.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Camera {
    pub look: Look,
    /// 0 é andando, 1 é mirando.
    aim: f32,
    /// 1 é o ombro direito, -1 o esquerdo.
    side: f32,
    /// Sem valor, a câmera acabou de aparecer: nada desliza.
    room: Option<f32>,
}

impl Camera {
    pub fn new(look: Look) -> Self {
        Self {
            look,
            aim: 0.0,
            side: 1.0,
            room: None,
        }
    }

    /// Quanto a câmera já foi para o lugar de mirar, de 0 a 1.
    pub fn aimed(&self) -> f32 {
        smooth(self.aim)
    }

    /// `wall` diz onde a linha entre dois pontos bate, se bater.
    pub fn place(
        &mut self,
        feet: Vec3,
        setup: &Setup,
        aiming: bool,
        left: bool,
        dt: f32,
        mut wall: impl FnMut(Vec3, Vec3) -> Option<Vec3>,
    ) -> View {
        let step = if setup.raise > 0.0 {
            dt / setup.raise
        } else {
            1.0
        };
        self.aim = (self.aim + if aiming { step } else { -step }).clamp(0.0, 1.0);
        let wanted = if left { -1.0 } else { 1.0 };
        self.side += (wanted - self.side) * ease(dt, 0.08);

        let share = self.aimed();
        let mix =
            |pick: fn(&Spot) -> f32| between(pick(&setup.walking), pick(&setup.aiming), share);
        let head = [feet[0], feet[1] + mix(|s| s.height), feet[2]];
        let look = direction(self.look.yaw, self.look.pitch);
        // O ombro não pode entrar na parede ao lado: a linha dali até o olho bateria logo de saída.
        let beside = along(
            head,
            right(self.look.yaw),
            shoulder(mix(|s| s.side), mix(|s| s.left), self.side),
        );
        let pivot = short(head, beside, setup.skin, &mut wall).0;

        let far = along(pivot, look, -mix(|s| s.back));
        let (_, allowed) = short(pivot, far, setup.skin, &mut wall);
        let room = match self.room {
            None => allowed,
            Some(now) => {
                let time = if allowed < now { 0.05 } else { 0.45 };
                // Nunca atrás da parede, nem enquanto se aproxima.
                (now + (allowed - now) * ease(dt, time)).min(allowed)
            }
        };
        self.room = Some(room);
        let mut eye: Vec3 = std::array::from_fn(|i| between(pivot[i], far[i], room));
        eye[1] = eye[1].max(feet[1] + setup.floor);
        View {
            eye,
            target: along(eye, look, 1000.0),
            fov: mix(|s| s.fov),
            room,
        }
    }

    /// A pessoa mudou de lugar de repente, ou uma cena acabou.
    pub fn cut(&mut self, look: Look) {
        *self = Self {
            side: self.side,
            ..Self::new(look)
        };
    }
}

/// Quanto para a direita, entre um ombro e outro.
fn shoulder(right: f32, left: f32, at: f32) -> f32 {
    at * if at < 0.0 { left } else { right }
}

fn smooth(t: f32) -> f32 {
    t * t * (3.0 - 2.0 * t)
}

/// O fim da linha, aquém da parede, e quanto dela sobrou.
fn short(
    from: Vec3,
    to: Vec3,
    skin: f32,
    wall: &mut impl FnMut(Vec3, Vec3) -> Option<Vec3>,
) -> (Vec3, f32) {
    let length = distance(from, to);
    if length < 1e-3 {
        return (to, 1.0);
    }
    let share = wall(from, to).map_or(1.0, |hit| {
        ((distance(from, hit) - skin) / length).clamp(0.0, 1.0)
    });
    (
        std::array::from_fn(|i| between(from[i], to[i], share)),
        share,
    )
}

fn distance(a: Vec3, b: Vec3) -> f32 {
    (0..3).map(|i| (a[i] - b[i]).powi(2)).sum::<f32>().sqrt()
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::toward;

    const SETUP: Setup = Setup {
        walking: Spot {
            side: 300.0,
            left: 350.0,
            height: 1500.0,
            back: 1500.0,
            fov: 50.0,
        },
        aiming: Spot {
            side: 400.0,
            left: 600.0,
            height: 1550.0,
            back: 750.0,
            fov: 45.0,
        },
        raise: 0.25,
        skin: 150.0,
        floor: 250.0,
    };
    const DT: f32 = 1.0 / 60.0;

    fn open(_: Vec3, _: Vec3) -> Option<Vec3> {
        None
    }

    /// Uma parede em `z`, dos dois lados.
    fn wall_at(z: f32) -> impl Fn(Vec3, Vec3) -> Option<Vec3> {
        move |a, b| {
            let t = (z - a[2]) / (b[2] - a[2]);
            (0.0..=1.0)
                .contains(&t)
                .then(|| std::array::from_fn(|i| between(a[i], b[i], t)))
        }
    }

    #[test]
    fn it_looks_exactly_where_the_person_looks() {
        for (yaw, pitch) in [(0.0, 0.0), (2.0, 0.5), (-1.0, -0.4)] {
            let mut camera = Camera::new(Look { yaw, pitch });
            let view = camera.place([10.0, 0.0, 20.0], &SETUP, false, false, DT, open);
            let (y, p) = toward(view.eye, view.target).unwrap();
            assert!((y - yaw).abs() < 1e-3 && (p - pitch).abs() < 1e-3);
        }
    }

    #[test]
    fn the_person_stays_on_the_left_and_the_shoulder_can_change() {
        let mut camera = Camera::new(Look::default());
        let view = camera.place([0.0; 3], &SETUP, false, false, DT, open);
        // Olhando para z, a direita é -x: a câmera está à direita e atrás.
        assert!((view.eye[0] + 300.0).abs() < 1.0 && (view.eye[2] + 1500.0).abs() < 1.0);
        for _ in 0..60 {
            camera.place([0.0; 3], &SETUP, false, true, DT, open);
        }
        let view = camera.place([0.0; 3], &SETUP, false, true, DT, open);
        assert!((view.eye[0] - 350.0).abs() < 2.0);
    }

    #[test]
    fn aiming_comes_closer_and_goes_back() {
        let mut camera = Camera::new(Look::default());
        for _ in 0..30 {
            camera.place([0.0; 3], &SETUP, true, false, DT, open);
        }
        assert_eq!(camera.aimed(), 1.0);
        let view = camera.place([0.0; 3], &SETUP, true, false, DT, open);
        assert!((view.eye[2] + 750.0).abs() < 1.0 && view.fov == 45.0);
        for _ in 0..30 {
            camera.place([0.0; 3], &SETUP, false, false, DT, open);
        }
        assert_eq!(camera.aimed(), 0.0);
    }

    #[test]
    fn a_wall_is_never_crossed_and_lets_go_slowly() {
        let mut camera = Camera::new(Look::default());
        camera.place([0.0; 3], &SETUP, false, false, DT, open);
        let view = camera.place([0.0; 3], &SETUP, false, false, DT, wall_at(-600.0));
        assert!(view.eye[2] >= -451.0, "{view:?}");
        // A parede sai: a câmera não salta para trás num quadro.
        let view = camera.place([0.0; 3], &SETUP, false, false, DT, open);
        assert!(view.eye[2] > -600.0, "{view:?}");
        for _ in 0..240 {
            camera.place([0.0; 3], &SETUP, false, false, DT, open);
        }
        let view = camera.place([0.0; 3], &SETUP, false, false, DT, open);
        assert!(view.eye[2] < -1490.0);
    }

    #[test]
    fn looking_up_does_not_enter_the_floor() {
        let mut camera = Camera::new(Look {
            yaw: 0.0,
            pitch: 1.3,
        });
        let view = camera.place([0.0, 100.0, 0.0], &SETUP, false, false, DT, open);
        assert!(view.eye[1] >= 350.0);
        let (_, pitch) = toward(view.eye, view.target).unwrap();
        assert!((pitch - 1.3).abs() < 1e-2);
    }
}
