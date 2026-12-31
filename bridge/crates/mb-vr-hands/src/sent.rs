//! O que vai pela rede do corpo de um amigo: a cabeça e as mãos de quem joga em VR, e para onde aponta a arma de quem joga no monitor. Tudo é a
//! partir do corpo ou da arma dele, e não do mapa: chega igual com o corpo virado para outro lado.

use mb_coop_pose::{Body, Hand as Told, Limb};
use mb_vr::math::{Pose, Vec3};

use crate::puppet::{aim, around, axis, pack, space, turned, unpack};

/// O que o jogo de um amigo faz com a arma dele por cima da animação. Vai com a pose dele, em `blend`, no `mb-coop`, que um conector
/// antigo não lê. A ordem é fixa, e não é a dos inimigos, que vão no mesmo campo; só se acrescenta no fim:
///
/// 0. quanto o cano aponta mais para cima que a câmera dele, em radianos;
/// 1. quanto aponta para o lado da frente do corpo dele, em radianos;
/// 2. a força da mão esquerda na arma, de 0 a 1;
/// 3. a 5. o lugar dessa mão a partir da arma, em metros;
/// 6. a 8. o giro dela a partir da arma: o eixo vezes o ângulo, em radianos.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Points {
    /// O lado a partir do corpo e a altura a partir da câmera. `None` = corre, tem a arma solta, joga em VR ou é um conector antigo: vale
    /// a animação e, mirando, a altura da câmera dele.
    pub barrel: Option<[f32; 2]>,
    /// Com que força a mão esquerda segura a arma, e onde. `None` = está solta.
    pub grip: Option<(f32, Pose)>,
}

impl Points {
    /// `yaw` = o giro do corpo, e `pitch`, a altura da câmera, em graus.
    pub fn of(ahead: Option<Vec3>, [yaw, pitch]: [f32; 2], grip: Option<(f32, Pose)>) -> Self {
        let barrel = ahead.and_then(aim);
        let from =
            |[side, up]: [f32; 2]| [around(side - yaw.to_radians()), up - pitch.to_radians()];
        Self {
            barrel: barrel.map(from),
            grip,
        }
    }

    /// A força vai sempre, mesmo zero: um valor que não vai deixa valer o último.
    pub fn write(&self) -> Vec<f32> {
        let [side, up] = self.barrel.unwrap_or([f32::NAN; 2]);
        let mut all = vec![up, side, self.grip.map_or(0.0, |g| g.0)];
        if let Some((_, at)) = self.grip {
            let (p, [x, y, z]) = (at.position, axis(at.rotation));
            all.extend([p.x, p.y, p.z, x, y, z]);
        }
        all
    }

    /// Vem de outro computador: o que não faz sentido fica de fora.
    pub fn read(values: &[f32]) -> Self {
        let get = |i: usize| values.get(i).copied().filter(|v| v.abs() < 4.0);
        let grip = || {
            let force = get(2).filter(|f| *f > 0.0)?.min(1.0);
            let (at, turn) = ([get(3)?, get(4)?, get(5)?], [get(6)?, get(7)?, get(8)?]);
            let [x, y, z] = at;
            Some((force, Pose::new(Vec3::new(x, y, z), turned(turn))))
        };
        Self {
            barrel: get(1).zip(get(0)).map(|(side, up)| [side, up]),
            grip: grip(),
        }
    }
}

/// O corpo de quem joga aqui em VR, no mundo, como acabou de ser desenhado.
pub struct Mine {
    pub feet: Vec3,
    /// Para onde a frente (+Z) da raiz do corpo está virada: em VR ele acompanha a pessoa, e não o jogo.
    pub heading: f32,
    /// Os olhos.
    pub head: Pose,
    /// A palma ([`crate::friend::shown`]), e quanto fecham o polegar, o indicador e os outros. `None` = o headset não a vê.
    pub hands: [Option<(Pose, [f32; 3])>; 2],
    pub left_handed: bool,
}

/// O mesmo, como vai para os amigos.
#[derive(Clone, Copy)]
pub struct Shown {
    pub yaw: f32,
    pub body: Body,
    pub left_handed: bool,
}

pub fn limb(space: Pose, p: Pose) -> Limb {
    let (at, turn) = pack(space, p);
    Limb { at, turn }
}

pub fn world(space: Pose, l: &Limb) -> Pose {
    unpack(space, l.at, l.turn)
}

impl Mine {
    pub fn tell(&self) -> Shown {
        let space = space(self.feet, self.heading);
        let hand = |side: usize| {
            self.hands[side].map(|(at, [thumb, index, rest])| Told {
                limb: limb(space, at),
                fingers: [thumb, index, rest, rest, rest],
            })
        };
        Shown {
            yaw: -self.heading.to_degrees(),
            body: Body {
                head: limb(space, self.head),
                left: hand(0),
                right: hand(1),
            },
            left_handed: self.left_handed,
        }
    }
}

#[cfg(test)]
mod tests {
    use mb_vr::math::Quat;

    use super::*;

    #[test]
    fn the_hands_are_in_the_same_place_from_the_friends_body() {
        // Virado para −X, que neste jogo são 90 graus.
        let heading = -std::f32::consts::FRAC_PI_2;
        let mine = Mine {
            feet: Vec3::new(5.0, 2.0, -3.0),
            heading,
            head: Pose::new(Vec3::new(4.9, 3.7, -3.0), Quat::from_yaw(1.4)),
            hands: [
                None,
                Some((
                    Pose::new(Vec3::new(4.4, 3.3, -3.2), Quat::IDENTITY),
                    [1.0, 0.0, 1.0],
                )),
            ],
            left_handed: false,
        };
        let shown = mine.tell();
        assert!((shown.yaw - 90.0).abs() < 1e-3, "{}", shown.yaw);
        let hand = shown.body.right.unwrap();
        // 60 cm à frente, do lado direito de quem olha para −X.
        assert!((hand.limb.at[2] + 0.6).abs() < 1e-4, "{:?}", hand.limb.at);
        assert!((hand.limb.at[0] - 0.2).abs() < 1e-4, "{:?}", hand.limb.at);

        // No outro jogo, o corpo é posto com este mesmo giro.
        let there = space(mine.feet, -shown.yaw.to_radians());
        let back = world(there, &hand.limb);
        let was = mine.hands[1].unwrap().0;
        assert!(back.position.distance(was.position) < 1e-4);
        assert!(back.rotation.rotate(Vec3::FORWARD).distance(Vec3::FORWARD) < 1e-4);
        assert!(shown.body.pack().is_some_and(|b| b.left.is_none()));
    }

    /// O que se diz da arma chega igual com o corpo virado para outro lado, e um conector antigo, que nada diz, não prende nem vira nada.
    #[test]
    fn where_the_barrel_points_goes_with_the_body() {
        let barrel = Vec3::new(-1.0, -0.5, 0.2);
        let turn = Quat::new(0.2761, 0.1155, 0.9410, -0.1578).normalized();
        let at = Pose::new(Vec3::new(0.0712, -0.0213, 0.3864), turn);
        let sent = Points::of(Some(barrel), [-80.0, -20.0], Some((1.0, at)));
        let back = Points::read(&sent.write());
        let (force, held) = back.grip.unwrap();
        assert!(force == 1.0 && held.position.distance(at.position) < 1e-4);
        let ahead = |q: Quat| q.rotate(Vec3::new(0.3, 0.5, 0.8));
        assert!(ahead(held.rotation).distance(ahead(turn)) < 1e-3);
        // De quem manda a força sem o lugar não se prende nada.
        assert!(Points::read(&[0.1, 0.1, 1.0]).grip.is_none());
        let [side, up] = back.barrel.unwrap();
        let world = around(side + (-80f32).to_radians());
        assert!((world - barrel.x.atan2(barrel.z)).abs() < 1e-5);
        let up = up + (-20f32).to_radians();
        assert!((up - (-0.5f32).atan2(1f32.hypot(0.2))).abs() < 1e-5);
        // Virado para trás, o lado não dá a volta inteira.
        let back = Points::of(Some(Vec3::new(-0.05, 0.0, -1.0)), [179.0, 0.0], None);
        assert!(back.barrel.unwrap()[0].abs() < 0.1, "{back:?}");
        // Em VR, ou ao guardar a arma, o que vai desfaz o último que se ouviu.
        assert_eq!(Points::default().write()[2], 0.0);
        assert_eq!(Points::read(&[]), Points::default());
        // Sem mirar, só a mão.
        let still = Points::read(&Points::of(None, [10.0, 0.0], Some((0.4, at))).write());
        assert!(still.barrel.is_none() && still.grip.is_some_and(|g| g.0 == 0.4));
        assert_eq!(Points::read(&[9.0e5, 0.1, 7.0]), Points::default());
    }
}
