//! O corpo do usuário a partir da cabeça, e os lugares dele onde as mãos pegam coisas.
//!
//! Medidas em metros a partir dos olhos: direita, cima e frente do corpo.

use mb_vr::math::{Pose, Quat, Vec3};
use mb_vr_rules::PLACES as SHARED;

/// Lugares do corpo. "Da arma" é a mão direita, ou a esquerda no modo canhoto.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum Place {
    /// Costas, no lado da mão da arma.
    Shoulder,
    /// Costas, no outro lado.
    OtherShoulder,
    /// Quadril, no lado da mão da arma.
    Hip,
    OtherHip,
    /// Peito, no lado da mão da arma: injetor.
    Chest,
    /// Peito, no outro lado: granada.
    OtherChest,
    /// Ao lado da cabeça, em qualquer dos lados: scanner.
    Temple,
    /// Pescoço ou a outra ponta do peito: onde se aplica o injetor.
    Neck,
}

/// Ajustes do usuário.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Fit {
    /// Multiplica as distâncias para baixo: menor que 1 para quem joga sentado.
    pub height: f32,
    /// Multiplica as distâncias para os lados.
    pub width: f32,
    pub left_handed: bool,
    /// Deixar largar a arma no chão por gesto.
    pub can_drop: bool,
}

impl Fit {
    /// Os mesmos ajustes para as regras dos projetos.
    pub fn rules(&self) -> mb_vr_rules::Fit {
        mb_vr_rules::Fit {
            height: self.height,
            width: self.width,
            left_handed: self.left_handed,
        }
    }
}

impl Default for Fit {
    fn default() -> Self {
        Self {
            height: 1.0,
            width: 1.0,
            left_handed: false,
            can_drop: false,
        }
    }
}

/// Lugar, centro e raio: os mesmos números das regras dos projetos. A ordem é a de quem ganha quando dois servem.
const PLACES: [(Place, [f32; 3], f32); 7] = [
    named(Place::Temple, 0),
    named(Place::Shoulder, 2),
    named(Place::OtherShoulder, 3),
    named(Place::Chest, 4),
    named(Place::OtherChest, 5),
    named(Place::Hip, 6),
    named(Place::OtherHip, 7),
];
const NECK: ([f32; 3], f32) = (SHARED[1].1.at, SHARED[1].1.radius);

/// `i`: a posição em [`mb_vr_rules::PLACES`]. Os testes conferem os nomes.
const fn named(place: Place, i: usize) -> (Place, [f32; 3], f32) {
    (place, SHARED[i].1.at, SHARED[i].1.radius)
}

/// Quem já está num lugar só sai dele um pouco depois: não treme no limite.
const STAY: f32 = 1.2;
/// O ombro fica atrás da linha da cabeça; à frente dela a mão está na têmpora, no ouvido ou erguida.
const BEHIND: f32 = -0.04;

/// Virar a cabeça até aqui não vira o corpo.
const NECK_TURN: f32 = 0.6;
/// Em quanto tempo o corpo alcança a cabeça, em segundos.
const FOLLOW: f32 = 1.5;

/// Para onde o corpo está virado. O headset só mostra a cabeça: o corpo a segue com calma.
#[derive(Debug, Clone, Copy, Default)]
pub struct Body {
    yaw: Option<f32>,
}

impl Body {
    pub const fn new() -> Self {
        Self { yaw: None }
    }

    /// `seen`: para onde o tronco está virado, se alguém o vê, e quanto isso vale de 0 a 1.
    pub fn step(&mut self, head: Pose, seen: Option<(f32, f32)>, dt: f32) {
        self.guess(head, dt);
        // Entra na própria estimativa: quando ninguém mais o vê, ela continua dali.
        if let Some((yaw, (seen, weight))) = self.yaw.zip(seen) {
            self.yaw = Some(wrap(yaw + wrap(seen - yaw) * weight));
        }
    }

    fn guess(&mut self, head: Pose, dt: f32) {
        // Olhando quase reto para cima ou para baixo, o lado da cabeça diz pouco: fica o de antes.
        let front = head.rotation.rotate(Vec3::FORWARD);
        let Some(yaw) = self.yaw else {
            self.yaw = Some(head.rotation.heading());
            return;
        };
        if front.y.abs() > 0.9 {
            return;
        }
        let turn = wrap(head.rotation.heading() - yaw);
        let extra = turn - turn.clamp(-NECK_TURN, NECK_TURN);
        let slow = (turn - extra) * (dt / FOLLOW).clamp(0.0, 1.0);
        self.yaw = Some(wrap(yaw + extra + slow));
    }

    /// Para onde o corpo está virado no espaço do headset, em radianos. Positivo = esquerda.
    pub fn yaw(&self) -> f32 {
        self.yaw.unwrap_or_default()
    }

    /// Um ponto do espaço do headset, em direita, cima e frente a partir dos olhos.
    pub fn local(&self, head: Pose, point: Vec3) -> Vec3 {
        let turn = Quat::from_yaw(-self.yaw.unwrap_or_default());
        let p = turn.rotate(point - head.position);
        Vec3::new(p.x, p.y, -p.z)
    }
}

fn wrap(angle: f32) -> f32 {
    use std::f32::consts::{PI, TAU};
    (angle + PI).rem_euclid(TAU) - PI
}

/// O lugar onde a mão está. `now` é onde ela já estava.
pub fn place(local: Vec3, fit: &Fit, now: Option<Place>) -> Option<Place> {
    let side = if fit.left_handed { -1.0 } else { 1.0 };
    let p = Vec3::new(local.x * side / fit.width, local.y, local.z);
    let inside = |(place, center, radius): &(Place, [f32; 3], f32)| {
        let [x, y, z] = *center;
        // A altura do usuário só muda o que fica abaixo do pescoço.
        let y = if y < -0.2 { y * fit.height } else { y };
        let radius = radius * if now == Some(*place) { STAY } else { 1.0 };
        let shoulder = matches!(place, Place::Shoulder | Place::OtherShoulder);
        let x = if *place == Place::Temple {
            x * p.x.signum()
        } else {
            x
        };
        (!shoulder || p.z < BEHIND) && p.distance(Vec3::new(x, y, z)) < radius
    };
    let stay = PLACES.iter().find(|z| now == Some(z.0) && inside(z));
    stay.or_else(|| PLACES.iter().find(|z| inside(z)))
        .map(|z| z.0)
}

/// A mão está abaixo do quadril e à frente das pernas, onde se larga uma arma?
pub fn at_floor(local: Vec3, fit: &Fit) -> bool {
    local.y < -0.72 * fit.height && local.z > 0.25 && local.x.abs() < 0.4 * fit.width
}

/// À frente do peito, longe do corpo o bastante para não ser um bolso dele, e abaixo de quem se protege num soco.
pub fn at_front(local: Vec3, fit: &Fit) -> bool {
    let y = (-0.6 * fit.height)..(-0.15 * fit.height);
    local.z > 0.18 && y.contains(&local.y) && local.x.abs() < 0.25 * fit.width
}

/// A mão está no pescoço, onde se aplica o injetor?
pub fn at_neck(local: Vec3) -> bool {
    let ([x, y, z], radius) = NECK;
    local.distance(Vec3::new(x, y, z)) < radius
}

#[cfg(test)]
mod tests {
    use super::*;

    fn at(x: f32, y: f32, z: f32) -> Option<Place> {
        place(Vec3::new(x, y, z), &Fit::default(), None)
    }

    #[test]
    fn each_place_is_where_people_wear_things() {
        assert_eq!(at(0.22, -0.7, 0.02), Some(Place::Hip));
        assert_eq!(at(-0.25, -0.6, 0.05), Some(Place::OtherHip));
        assert_eq!(at(0.18, -0.1, -0.2), Some(Place::Shoulder));
        assert_eq!(at(-0.12, -0.35, 0.12), Some(Place::OtherChest));
        assert_eq!(at(0.14, 0.0, 0.05), Some(Place::Temple));
        assert_eq!(at(-0.14, 0.0, 0.05), Some(Place::Temple));
        // Mãos à frente, como quem segura uma arma, não estão em lugar nenhum.
        assert_eq!(at(0.15, -0.25, 0.45), None);
        assert_eq!(at(0.0, -0.4, 0.35), None);
    }

    /// As regras dos projetos têm conta própria: um gesto padrão e uma regra no mesmo lugar têm de concordar.
    #[test]
    fn projects_see_the_same_places_and_the_same_body() {
        let names = [
            (Place::Temple, "temple"),
            (Place::Neck, "neck"),
            (Place::Shoulder, "shoulder"),
            (Place::OtherShoulder, "other_shoulder"),
            (Place::Chest, "chest"),
            (Place::OtherChest, "other_chest"),
            (Place::Hip, "hip"),
            (Place::OtherHip, "other_hip"),
        ];
        for (i, (place, name)) in names.into_iter().enumerate() {
            assert_eq!(SHARED[i].0, name);
            let ours = PLACES.iter().find(|z| z.0 == place).map(|z| (z.1, z.2));
            let shared = (SHARED[i].1.at, SHARED[i].1.radius);
            assert_eq!(ours.unwrap_or(NECK), shared, "{name}");
        }
        let fits = [(1.0, 1.0, false), (0.7, 1.2, true)].map(|(height, width, left_handed)| Fit {
            height,
            width,
            left_handed,
            can_drop: false,
        });
        for (fit, i) in fits.iter().flat_map(|f| (0..8000).map(move |i| (f, i))) {
            let [x, y, z] = [i % 20, i / 20 % 20, i / 400].map(|n| n as f32);
            let p = Vec3::new(x * 0.0413 - 0.4, y * 0.0417 - 0.85, z * 0.0291 - 0.26);
            let theirs = names.iter().zip(&SHARED).filter(|((place, _), (_, spot))| {
                *place != Place::Neck && spot.contains([p.x, p.y, p.z], &fit.rules(), 1.0)
            });
            let theirs: Vec<_> = theirs.map(|((place, _), _)| *place).collect();
            match place(p, fit, None) {
                Some(place) => assert!(theirs.contains(&place), "{p:?} {place:?}"),
                None => assert_eq!(theirs, [], "{p:?}"),
            }
        }

        let (mut ours, mut theirs) = (Body::new(), mb_vr_rules::Body::default());
        for i in 0..2000 {
            let t = i as f32 / 90.0;
            let up = Quat::from_axis_angle(Vec3::new(1.0, 0.0, 0.0), (t * 1.3).sin() * 1.5);
            let r = Quat::from_yaw((t * 0.7).sin() * 2.5) * up;
            let head = Pose::new(Vec3::new(t.sin() * 0.2, 1.7, 0.0), r);
            let same = mb_gesture::Pose {
                position: [t.sin() * 0.2, 1.7, 0.0],
                rotation: [r.x, r.y, r.z, r.w],
            };
            let seen = (i > 1000).then(|| (t.cos(), (i % 100) as f32 / 100.0));
            ours.step(head, seen, 1.0 / 90.0);
            theirs.step(&same, seen, 1.0 / 90.0);
            let a = ours.local(head, Vec3::new(0.3, 1.0, -0.4));
            let b = theirs.local(&same, [0.3, 1.0, -0.4]);
            assert!(
                a.distance(Vec3::new(b[0], b[1], b[2])) < 1e-3,
                "{i}: {a:?} {b:?}"
            );
        }
    }

    #[test]
    fn the_shoulder_needs_the_hand_behind_the_head() {
        assert_ne!(at(0.2, -0.12, 0.0), Some(Place::Shoulder));
    }

    #[test]
    fn left_handed_mirrors_and_seated_raises_the_hips() {
        let mirrored = Fit {
            left_handed: true,
            ..Fit::default()
        };
        assert_eq!(
            place(Vec3::new(-0.22, -0.66, 0.0), &mirrored, None),
            Some(Place::Hip)
        );
        let seated = Fit {
            height: 0.7,
            ..Fit::default()
        };
        let near = Vec3::new(0.22, -0.46, 0.0);
        assert_eq!(place(near, &seated, None), Some(Place::Hip));
        assert_ne!(place(near, &Fit::default(), None), Some(Place::Hip));
    }

    #[test]
    fn a_hand_at_the_edge_does_not_flicker() {
        let edge = Vec3::new(0.22 + 0.18, -0.66, 0.0);
        assert_eq!(place(edge, &Fit::default(), None), None);
        assert_eq!(
            place(edge, &Fit::default(), Some(Place::Hip)),
            Some(Place::Hip)
        );
    }

    /// Por que o pescoço para em 34 graus: quem vira o corpo inteiro de uma vez ainda acha o coldre.
    #[test]
    fn a_quick_turn_of_the_whole_body_still_finds_the_holsters() {
        let missed = |turn: f32, x: f32, y: f32, z: f32| {
            let p = Quat::from_yaw(turn).rotate(Vec3::new(x, y, -z));
            at(p.x, p.y, -p.z)
        };
        for turn in [-NECK_TURN, NECK_TURN] {
            assert_eq!(missed(turn, 0.22, -0.66, 0.0), Some(Place::Hip));
            assert_eq!(missed(turn, -0.22, -0.66, 0.0), Some(Place::OtherHip));
        }
        assert_eq!(missed(50f32.to_radians(), 0.22, -0.66, 0.0), None);
    }

    /// Com o tronco à vista, olhar para trás não leva o corpo; sem ele, a conta de sempre segue de onde estava.
    #[test]
    fn a_seen_torso_wins_over_the_guess() {
        let look = |yaw| Pose::new(Vec3::ZERO, Quat::from_yaw(yaw));
        let mut body = Body::new();
        for _ in 0..200 {
            body.step(look(1.4), Some((0.2, 1.0)), 0.01);
        }
        assert!((body.yaw() - 0.2).abs() < 1e-4);
        body.step(look(0.5), None, 0.01);
        assert!((body.yaw() - 0.2).abs() < 0.01);
    }

    #[test]
    fn glancing_aside_leaves_the_body_and_turning_takes_it() {
        let look = |yaw| Pose::new(Vec3::new(1.0, 1.7, 2.0), Quat::from_yaw(yaw));
        let mut body = Body::new();
        body.step(look(0.0), None, 0.01);
        let hip = Vec3::new(1.22, 1.04, 2.0);
        body.step(look(0.5), None, 0.01);
        assert!(
            body.local(look(0.5), hip)
                .distance(Vec3::new(0.22, -0.66, 0.0))
                < 0.01
        );
        // Meia-volta: o que estava à direita fica à esquerda.
        for _ in 0..1000 {
            body.step(look(std::f32::consts::PI), None, 0.01);
        }
        assert!(
            body.local(look(0.0), hip)
                .distance(Vec3::new(-0.22, -0.66, 0.0))
                < 0.02
        );
    }
}
