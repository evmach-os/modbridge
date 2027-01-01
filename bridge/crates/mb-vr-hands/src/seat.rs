//! Quem é levado por outra coisa (um barco, um vagonete, uma moto) continua nos olhos do personagem.
//!
//! O jogo mostra o veículo por fora. Aqui o lugar dos olhos é contado **a partir do corpo**: o que o veículo anda e vira leva a pessoa
//! junto, no mesmo quadro, e o que só a animação balança não chega à vista. A cabeça é sempre dela: a frente gira com o veículo, como o
//! banco em que ela está, e nunca sozinha.

use std::f32::consts::{PI, TAU};
use std::time::{Duration, Instant};

use mb_vr::math::{Pose, Quat, Vec3};

/// O tronco balança isto na animação sem levar a vista junto, em metros.
const SWAY: f32 = 0.06;
/// Em quanto tempo a vista chega aonde o corpo se ajeitou no banco.
const SETTLES: f32 = 0.25;
/// Ao subir, a pessoa pode estar olhando para o lado do veículo: mais que isto, em radianos, e a frente dele vem para diante dela, uma vez.
const ASIDE: f32 = 0.35;
/// Ao baixar a arma, o corpo leva até isto para voltar a olhar para a frente do veículo.
const RETURNS: Duration = Duration::from_secs(2);
/// A esta distância do rumo de antes, em radianos, ele já voltou.
const BACK: f32 = 0.1;

/// Uma vez por viagem; largue ao descer. Os rumos vêm prontos, em radianos.
#[derive(Debug, Clone, Copy)]
pub struct Seat {
    last: Instant,
    /// Os olhos a partir do corpo, sem o giro dele.
    eyes: Vec3,
    /// O mesmo, no mundo.
    at: Vec3,
    front: f32,
    /// Quando a arma esteve erguida pela última vez, até o corpo voltar.
    aimed: Option<Instant>,
}

fn wrap(angle: f32) -> f32 {
    (angle + PI).rem_euclid(TAU) - PI
}

impl Seat {
    /// `body` = o lugar do corpo no mundo; `front` = o rumo dele; `eyes` = onde estão os olhos do personagem.
    pub fn new(body: Vec3, front: f32, eyes: Vec3, now: Instant) -> Self {
        Self {
            last: now,
            eyes: Quat::from_yaw(-front).rotate(eyes - body),
            at: eyes,
            front,
            aimed: None,
        }
    }

    /// Quanto girar a frente da pessoa ao subir. `look` = para onde ela olha.
    pub fn faces(&self, look: f32) -> f32 {
        let away = wrap(self.front - look);
        if away.abs() > ASIDE { away } else { 0.0 }
    }

    /// O rumo que serve para [`Seat::step`], a partir do rumo do corpo. Com a arma erguida (`aims`), o corpo vira para a mira, e a mira segue
    /// a vista: seguindo-o, ela rodaria sem parar. Até ele voltar ao banco, vale o rumo de antes.
    pub fn steady(&mut self, front: f32, aims: bool, now: Instant) -> f32 {
        if aims {
            self.aimed = Some(now);
        }
        let Some(then) = self.aimed else {
            return front;
        };
        let back = !aims && (wrap(front - self.front).abs() < BACK || now - then > RETURNS);
        if back {
            self.aimed = None;
            return front;
        }
        self.front
    }

    /// Uma vez por quadro. Devolve quanto o veículo virou, para a frente da pessoa ir junto.
    pub fn step(&mut self, body: Vec3, front: f32, eyes: Vec3, now: Instant) -> f32 {
        let part = 1.0 - (-(now - self.last).as_secs_f32() / SETTLES).exp();
        self.last = now;
        let turned = wrap(front - self.front);
        self.front = front;
        let way = Quat::from_yaw(-front).rotate(eyes - body) - self.eyes;
        let far = way.length();
        if far > SWAY {
            self.eyes = self.eyes + way * ((far - SWAY) / far * part);
        }
        self.at = body + Quat::from_yaw(front).rotate(self.eyes);
        turned
    }

    /// De onde a cabeça da pessoa parte.
    pub fn viewpoint(&self) -> Vec3 {
        self.at
    }
}

/// Para onde virar a câmera do jogo, que está longe dos olhos, para a mira dela cair no que a pessoa aponta. `far` = a distância em que as
/// duas linhas se cruzam.
pub fn converge(camera: Vec3, eyes: Vec3, way: Quat, far: f32) -> Quat {
    let target = eyes + way.rotate(Vec3::FORWARD) * far;
    crate::aim::onto(Pose::new(camera, way), target)
}

#[cfg(test)]
mod tests {
    use std::time::Duration;

    use super::*;

    const FRAME: Duration = Duration::from_millis(11);

    /// Um veículo a `speed` m/s, virando `turn` rad/s: a maior distância, em cada quadro, entre a vista e os olhos do corpo.
    fn drive(speed: f32, turn: f32, sway: f32) -> (f32, f32, Seat) {
        let mut now = Instant::now();
        let (mut body, mut front) = (Vec3::new(5.0, 1.0, -3.0), 3.0);
        let own = Vec3::new(0.05, 1.2, -0.1);
        let eyes = |body: Vec3, front: f32| body + Quat::from_yaw(front).rotate(own);
        let mut seat = Seat::new(body, front, eyes(body, front), now);
        let (mut worst, mut turned) = (0.0f32, 0.0);
        for i in 0..400 {
            now += FRAME;
            front += turn * FRAME.as_secs_f32();
            let ahead = Quat::from_yaw(front).rotate(Vec3::FORWARD);
            body = body + ahead * (speed * FRAME.as_secs_f32());
            let shaken = Vec3::new(sway * (i as f32 * 0.5).sin(), 0.0, 0.0);
            turned += seat.step(body, front, eyes(body, front) + shaken, now);
            worst = worst.max(seat.viewpoint().distance(eyes(body, front)));
        }
        (worst, turned, seat)
    }

    #[test]
    fn a_fast_vehicle_does_not_leave_the_view_behind() {
        let (worst, turned, _) = drive(25.0, 0.0, 0.0);
        assert!(worst < 0.01, "{worst}");
        assert_eq!(turned, 0.0);
    }

    #[test]
    fn the_front_turns_with_the_vehicle_and_nothing_else() {
        // Passa da volta inteira, sem salto.
        let (worst, turned, _) = drive(8.0, 1.5, 0.0);
        assert!(worst < 0.01, "{worst}");
        let whole = 1.5 * FRAME.as_secs_f32() * 400.0;
        assert!((turned - whole).abs() < 1e-2, "{turned} {whole}");
    }

    #[test]
    fn the_swaying_of_the_animation_does_not_reach_the_view() {
        let (worst, _, _) = drive(10.0, 0.4, 0.05);
        assert!(worst < 0.01, "{worst}");
    }

    #[test]
    fn who_settles_in_the_seat_takes_the_view_along_without_a_jump() {
        let (mut now, body) = (Instant::now(), Vec3::ZERO);
        let [up, down] = [1.7, 1.1].map(|y| Vec3::new(0.0, y, 0.0));
        let mut seat = Seat::new(body, 0.0, up, now);
        let mut fastest = 0.0f32;
        for _ in 0..200 {
            now += FRAME;
            let before = seat.viewpoint();
            seat.step(body, 0.0, down, now);
            fastest = fastest.max(before.distance(seat.viewpoint()));
        }
        assert!(seat.viewpoint().distance(down) < SWAY + 0.01);
        assert!(fastest < 0.05, "{fastest}");
    }

    #[test]
    fn a_raised_weapon_does_not_spin_the_view() {
        let (mut now, mut view) = (Instant::now(), 1.0f32);
        let mut seat = Seat::new(Vec3::ZERO, view, Vec3::UP, now);
        let mut body = view;
        let mut frame = |body: f32, aims: bool, view: &mut f32| {
            now += FRAME;
            let front = seat.steady(body, aims, now);
            *view += seat.step(Vec3::ZERO, front, Vec3::UP, now);
        };
        // O corpo vira sempre um pouco além da vista, como no jogo.
        for _ in 0..500 {
            body = view + 0.5;
            frame(body, true, &mut view);
        }
        assert_eq!(view, 1.0);
        // Baixou a arma: o corpo volta aos poucos, sem levar a vista.
        while body > 1.0 {
            body -= 0.02;
            frame(body, false, &mut view);
            assert!((view - 1.0).abs() < BACK + 0.01, "{view}");
        }
        // E o veículo volta a levá-la.
        for _ in 0..50 {
            body += 0.02;
            frame(body, false, &mut view);
        }
        assert!((view - body).abs() < 1e-3, "{view} {body}");
    }

    #[test]
    fn a_vehicle_that_turned_meanwhile_is_faced_again() {
        let now = Instant::now();
        let mut seat = Seat::new(Vec3::ZERO, 1.0, Vec3::UP, now);
        assert_eq!(seat.steady(2.0, true, now), 1.0);
        assert_eq!(seat.steady(2.0, false, now + RETURNS / 2), 1.0);
        assert_eq!(seat.steady(2.0, false, now + RETURNS + FRAME), 2.0);
    }

    #[test]
    fn who_boards_looking_aside_faces_the_vehicle_once() {
        let seat = Seat::new(Vec3::ZERO, 3.0, Vec3::UP, Instant::now());
        assert_eq!(seat.faces(2.8), 0.0);
        assert!((seat.faces(1.5) - 1.5).abs() < 1e-5);
        // Pelo lado mais curto.
        assert!((seat.faces(-2.5) - (3.0 + 2.5 - TAU)).abs() < 1e-5);
    }

    #[test]
    fn the_game_aims_at_what_the_person_points_to() {
        let eyes = Vec3::new(0.0, 1.5, 0.0);
        let camera = Vec3::new(1.0, 2.5, 4.0);
        let way = Quat::from_yaw(0.6);
        let there = eyes + way.rotate(Vec3::FORWARD) * 20.0;
        let seen = (there - camera).normalized().unwrap();
        let game = converge(camera, eyes, way, 20.0).rotate(Vec3::FORWARD);
        assert!(game.distance(seen) < 1e-3, "{game:?} {seen:?}");
    }
}
