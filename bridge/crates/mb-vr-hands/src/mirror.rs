//! O corpo no espelho, para o canhoto de um jogo que só tem animações de destro: cada braço faz o que o outro fazia.
//!
//! Vale para esqueletos em que os ossos de um lado são o espelho dos do outro no eixo X. O que está na mão não é espelhado (a escrita
//! ficaria ao contrário): só o jeito de segurar ([`pose`]).

use mb_vr::math::{Pose, Quat, Vec3};

use crate::limb::Bone;

pub fn turn(q: Quat) -> Quat {
    Quat::new(q.x, -q.y, -q.z, q.w)
}

pub fn pose(p: Pose) -> Pose {
    let at = p.position;
    Pose::new(Vec3::new(-at.x, at.y, at.z), turn(p.rotation))
}

/// Troca os dois braços. `arms` = onde começa cada um na lista; `each` = quantos ossos seguidos tem, na mesma ordem nos dois, cada
/// um contado a partir do de cima.
pub fn swap(bones: &mut [Bone], [left, right]: [usize; 2], each: usize) {
    let flip = |mut b: Bone| {
        let [x, y, z, w] = b.rotation;
        b.position[0] = -b.position[0];
        b.rotation = [x, -y, -z, w];
        b
    };
    for i in 0..each {
        let (a, b) = (bones[left + i], bones[right + i]);
        (bones[left + i], bones[right + i]) = (flip(b), flip(a));
    }
}

/// Os dois braços são mesmo o espelho um do outro? `bones` = na pose de repouso.
pub fn fits(bones: &[Bone], [left, right]: [usize; 2], each: usize) -> bool {
    (0..each).all(|i| {
        let ([a, b, c, _], [d, e, f, _]) = (bones[left + i].position, bones[right + i].position);
        (a + d).abs() + (b - e).abs() + (c - f).abs() < 0.01
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::limb::model;

    fn bone(at: [f32; 3], q: Quat) -> Bone {
        Bone {
            position: [at[0], at[1], at[2], 1.0],
            rotation: [q.x, q.y, q.z, q.w],
            scale: [1.0; 4],
        }
    }

    #[test]
    fn each_hand_goes_where_the_other_was_in_the_mirror() {
        let bend = |x, y| {
            Quat::from_axis_angle(Vec3::new(1.0, 0.0, 0.0), x) * Quat::from_axis_angle(Vec3::UP, y)
        };
        // O peito, e de cada lado ombro e mão.
        let mut bones = vec![
            bone([0.0, 1.4, 0.0], Quat::IDENTITY),
            bone([0.2, 0.1, 0.0], bend(0.3, 0.1)),
            bone([0.5, 0.0, 0.0], bend(-0.2, 0.7)),
            bone([-0.2, 0.1, 0.0], bend(1.1, -0.6)),
            bone([-0.5, 0.0, 0.0], bend(0.4, 0.2)),
        ];
        let parents = [-1, 0, 1, 0, 3];
        assert!(fits(&bones, [1, 3], 2));
        let was = [2, 4].map(|i| model(&bones, &parents, i).unwrap());
        swap(&mut bones, [1, 3], 2);
        let now = [2, 4].map(|i| model(&bones, &parents, i).unwrap());
        for (now, was) in [(now[0], was[1]), (now[1], was[0])] {
            let wanted = pose(was);
            assert!(now.position.distance(wanted.position) < 1e-4);
            let v = Vec3::new(0.3, 0.5, -0.8);
            let apart = now.rotation.rotate(v) - wanted.rotation.rotate(v);
            assert!(apart.length() < 1e-4);
        }
        swap(&mut bones, [1, 3], 2);
        let back = model(&bones, &parents, 4).unwrap();
        assert!(back.position.distance(was[1].position) < 1e-4);
    }
}
