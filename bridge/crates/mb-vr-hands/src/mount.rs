//! Onde cada arma fica presa no corpo quando não está na mão: coldre, colete, cinto.
//!
//! O lugar é contado a partir do osso que a carrega, então ela acompanha o tronco ou o quadril. A mão pega no mesmo ponto em que a
//! arma é vista. Eixos: X direita, Y cima, −Z frente, em metros.

use mb_vr::math::{Pose, Quat, Vec3};

/// O osso que carrega a arma.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Carrier {
    Chest,
    Hip,
}

/// Os ossos no mundo, já com os eixos daqui.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Bones {
    pub chest: Pose,
    pub hip: Pose,
}

/// Um lugar do corpo de quem é destro.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Mount {
    pub on: Carrier,
    /// Onde a mão pega.
    pub at: Vec3,
    /// Como a arma fica: identidade = apontada para a frente, em pé.
    pub turn: Quat,
    /// Até onde a mão a alcança.
    pub reach: f32,
}

/// A roupa em volta de um osso, vista de cima: meia volta de elipse na frente e outra atrás. Em metros, a partir do osso, medidos no
/// jogo.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Shell {
    /// Do osso até o lado do corpo.
    pub side: f32,
    /// Do osso até a frente e até as costas da roupa, na altura dele.
    pub front: f32,
    pub back: f32,
    /// Quanto a frente avança a cada metro para baixo: um casaco aberto se afasta do corpo. Para cima do osso, não recua.
    pub flare: f32,
}

/// Uma coisa encostada na roupa.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Worn {
    /// Em volta do corpo: 0 = no meio do peito, positivo para a direita, meia volta = nas costas. Em radianos.
    pub around: f32,
    /// A altura a partir do osso.
    pub up: f32,
    /// Como ela fica quando está no meio do peito: identidade = apontada para a frente, em pé.
    pub turn: Quat,
    /// Do meio dela até o lado que encosta.
    pub half: f32,
}

/// A folga entre a roupa e o que se prende nela: sem ela, a roupa que balança atravessaria o modelo.
const GAP: f32 = 0.006;

impl Shell {
    /// O lugar de `worn`, encostado: a coisa acompanha a curva do corpo.
    pub fn mount(&self, on: Carrier, worn: &Worn, reach: f32) -> Mount {
        let (sin, cos) = worn.around.sin_cos();
        let deep = if cos >= 0.0 {
            self.front + self.flare * (-worn.up).max(0.0)
        } else {
            self.back
        };
        let skin = Vec3::new(self.side * sin, worn.up, -deep * cos);
        // Para fora da elipse.
        let out = Vec3::new(sin / self.side, 0.0, -cos / deep);
        let out = out * (1.0 / out.length());
        Mount {
            on,
            at: skin + out * (worn.half + GAP),
            turn: (Quat::from_yaw((-out.x).atan2(-out.z)) * worn.turn).normalized(),
            reach,
        }
    }
}

/// Quem já está num lugar só sai dele um pouco depois: não treme no limite.
const STAY: f32 = 1.2;

impl Mount {
    /// O lugar no mundo. Para canhotos, o corpo no espelho.
    pub fn place(&self, bones: &Bones, left_handed: bool) -> Pose {
        let bone = match self.on {
            Carrier::Chest => bones.chest,
            Carrier::Hip => bones.hip,
        };
        let (at, turn) = if left_handed {
            let (p, q) = (self.at, self.turn);
            (Vec3::new(-p.x, p.y, p.z), Quat::new(q.x, -q.y, -q.z, q.w))
        } else {
            (self.at, self.turn)
        };
        let place = bone * Pose::new(at, turn);
        // O tronco dobra: abaixo do peito, a barriga segue a linha até o quadril, e não a do osso do peito.
        let spine = bones.hip.position - bones.chest.position;
        let bent = match self.on {
            Carrier::Chest if at.y < 0.0 && spine.length() > 0.01 => {
                let part = (-at.y / spine.length()).min(1.0);
                spine * part
                    - bone
                        .rotation
                        .rotate(Vec3::new(0.0, -part * spine.length(), 0.0))
            }
            _ => Vec3::ZERO,
        };
        Pose::new(place.position + bent, place.rotation)
    }
}

/// Que lugar a mão alcança: o mais perto, com alguma preferência por aquele em que ela já estava. `places` = onde está cada um agora, com o alcance; `None` = vazio. `now` é onde ela já
/// estava.
pub fn reached(hand: Vec3, places: &[Option<(Pose, f32)>], now: Option<usize>) -> Option<usize> {
    let near = |i: usize| {
        let (place, reach) = places[i]?;
        // Para quem já estava ali, a distância conta menos: não treme no limite, nem entre dois vizinhos.
        let part = if now == Some(i) { STAY } else { 1.0 };
        let far = hand.distance(place.position) / part;
        (far < reach).then_some((i, far))
    };
    let all = (0..places.len()).filter_map(near);
    all.min_by(|a, b| a.1.total_cmp(&b.1)).map(|(i, _)| i)
}

/// Quantas aparecem no corpo: as que a pessoa tem, menos a que está na mão, até `room`.
pub fn shown(owned: u32, in_hand: bool, room: u32) -> u32 {
    owned.saturating_sub(u32::from(in_hand)).min(room)
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::f32::consts::{FRAC_PI_2, PI};

    #[test]
    fn what_hangs_below_the_chest_follows_the_spine() {
        let hang = Mount {
            on: Carrier::Chest,
            at: Vec3::new(0.0, -0.2, -0.15),
            turn: Quat::IDENTITY,
            reach: 0.1,
        };
        let at = |hip: Vec3| {
            let chest = Pose::new(Vec3::new(0.0, 1.4, 0.0), Quat::IDENTITY);
            let hip = Pose::new(hip, Quat::IDENTITY);
            hang.place(&Bones { chest, hip }, false).position
        };
        let near = |a: Vec3, b: Vec3| a.distance(b) < 1e-4;
        assert!(near(
            at(Vec3::new(0.0, 1.0, 0.0)),
            Vec3::new(0.0, 1.2, -0.15)
        ));
        // O quadril 0,3 m atrás e 0,4 abaixo: a 0,2 do peito, a barriga já recuou 0,12.
        assert!(near(
            at(Vec3::new(0.0, 1.0, 0.3)),
            Vec3::new(0.0, 1.24, -0.03)
        ));
    }

    #[test]
    fn a_nearer_neighbour_takes_the_hand() {
        let at = |x: f32| Some((Pose::new(Vec3::new(x, 0.0, 0.0), Quat::IDENTITY), 0.17));
        let places = [at(0.0), at(0.2)];
        let hand = |x: f32, now| reached(Vec3::new(x, 0.0, 0.0), &places, now);
        assert_eq!(hand(0.19, Some(0)), Some(1), "em cima do outro");
        assert_eq!(
            [hand(0.105, Some(0)), hand(0.105, None)],
            [Some(0), Some(1)]
        );
    }

    const HOLSTER: Mount = Mount {
        on: Carrier::Hip,
        at: Vec3::new(0.2, 0.0, 0.0),
        // Cano para baixo e um pouco para fora.
        turn: Quat::new(-0.5, 0.1, 0.1, 0.85),
        reach: 0.12,
    };

    fn bones(turn: f32, lean: f32) -> Bones {
        let turn = Quat::from_yaw(turn);
        let lean = Quat::from_axis_angle(Vec3::new(1.0, 0.0, 0.0), lean);
        Bones {
            chest: Pose::new(Vec3::new(5.0, 1.3, 2.0), turn * lean),
            hip: Pose::new(Vec3::new(5.0, 1.0, 2.0), turn),
        }
    }

    fn near(a: Vec3, b: Vec3) {
        assert!(a.distance(b) < 1e-4, "{a:?} {b:?}");
    }

    #[test]
    fn it_goes_with_the_bone_that_carries_it() {
        let at = |turn| HOLSTER.place(&bones(turn, 0.0), false).position;
        near(at(0.0), Vec3::new(5.2, 1.0, 2.0));
        // Um quarto de volta para a esquerda: a direita passa a ser −Z.
        near(at(FRAC_PI_2), Vec3::new(5.0, 1.0, 1.8));
        // Curvar o peito não mexe no cinto, mas mexe no colete.
        let vest = Mount {
            on: Carrier::Chest,
            at: Vec3::new(-0.1, 0.1, -0.15),
            ..HOLSTER
        };
        assert_eq!(
            HOLSTER.place(&bones(0.0, 0.0), false),
            HOLSTER.place(&bones(0.0, -0.4), false)
        );
        let [straight, bent] = [0.0, -0.4].map(|l| vest.place(&bones(0.0, l), false));
        assert!(bent.position.z < straight.position.z && bent.rotation != straight.rotation);
    }

    #[test]
    fn a_left_handed_body_is_the_mirror() {
        let [right, left] = [false, true].map(|l| HOLSTER.place(&bones(0.0, 0.0), l));
        near(left.position, Vec3::new(4.8, 1.0, 2.0));
        // Cada direção da arma é a outra vista no espelho.
        for v in [Vec3::FORWARD, Vec3::new(0.0, 1.0, 0.0)] {
            let (a, b) = (right.rotation.rotate(v), left.rotation.rotate(v));
            let size = right.rotation.rotate(v).length();
            near(Vec3::new(-a.x, a.y, a.z) * (1.0 / size), b * (1.0 / size));
        }
    }

    #[test]
    fn the_hand_takes_what_it_sees() {
        let bones = bones(0.7, 0.0);
        let there = HOLSTER.place(&bones, false);
        let other = HOLSTER.place(&bones, true);
        let all = [Some((there, 0.12)), None, Some((other, 0.12))];
        assert_eq!(reached(there.position, &all, None), Some(0));
        assert_eq!(reached(other.position, &all, None), Some(2));
        let edge = there.position + Vec3::new(0.0, 0.13, 0.0);
        assert_eq!(reached(edge, &all, None), None);
        assert_eq!(reached(edge, &all, Some(0)), Some(0));
        // O que saiu do corpo não se pega mais ali.
        assert_eq!(reached(there.position, &[None], Some(0)), None);
    }

    #[test]
    fn what_is_worn_touches_the_clothes_and_follows_their_curve() {
        let shell = Shell {
            side: 0.15,
            front: 0.2,
            back: 0.12,
            flare: 0.5,
        };
        let worn = |around, up| Worn {
            around,
            up,
            turn: Quat::IDENTITY,
            half: 0.02,
        };
        let at = |around, up| shell.mount(Carrier::Chest, &worn(around, up), 0.1);
        let off = 0.02 + GAP;
        near(at(0.0, 0.0).at, Vec3::new(0.0, 0.0, -0.2 - off));
        near(at(0.0, -0.1).at, Vec3::new(0.0, -0.1, -0.25 - off));
        near(at(PI, -0.1).at, Vec3::new(0.0, -0.1, 0.12 + off));
        near(at(FRAC_PI_2, 0.1).at, Vec3::new(0.15 + off, 0.1, 0.0));
        // De qualquer lado, ela olha para fora, e a distância até a roupa é sempre a mesma.
        for around in [-2.5, -0.8, 0.4, 1.2, 3.0_f32] {
            let mount = at(around, 0.0);
            let out = mount.turn.rotate(Vec3::FORWARD);
            let skin = mount.at - out * off;
            let deep = if around.cos() >= 0.0 { 0.2 } else { 0.12 };
            let on = (skin.x / 0.15).powi(2) + (skin.z / deep).powi(2);
            assert!((on - 1.0).abs() < 1e-3, "{around}: {on}");
        }
    }

    #[test]
    fn only_what_the_person_has() {
        assert_eq!(shown(0, false, 3), 0);
        assert_eq!(shown(1, true, 3), 0);
        assert_eq!(shown(1, false, 3), 1);
        assert_eq!(shown(9, true, 3), 3);
    }
}
