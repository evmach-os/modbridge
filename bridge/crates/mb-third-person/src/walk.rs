//! O andar em relação à câmera: para a frente é para onde ela olha.

use crate::look::shaped;
use crate::wrap;

/// Para onde ir, e com que força (de 0 a 1).
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Heading {
    pub yaw: f32,
    pub push: f32,
}

/// Para onde o analógico (ou o teclado) manda andar. `at` é `[direita, frente]`, de -1 a 1.
pub fn heading(view_yaw: f32, at: [f32; 2], dead: f32) -> Option<Heading> {
    let [x, y] = shaped(at, dead, 1.0);
    let push = x.hypot(y);
    (push > 0.0).then(|| Heading {
        yaw: wrap(view_yaw - x.atan2(y)),
        push,
    })
}

/// As quatro teclas de andar viram um analógico: duas opostas se anulam.
pub fn keys(forward: bool, back: bool, left: bool, right: bool) -> [f32; 2] {
    let axis = |plus: bool, minus: bool| f32::from(u8::from(plus)) - f32::from(u8::from(minus));
    let (x, y) = (axis(right, left), axis(forward, back));
    let size = x.hypot(y).max(1.0);
    [x / size, y / size]
}

/// Vira o corpo para `wanted`, no máximo `most` radianos neste quadro.
pub fn turn(yaw: f32, wanted: f32, most: f32) -> f32 {
    let left = wrap(wanted - yaw);
    wrap(yaw + left.clamp(-most, most))
}

/// Um passo que a parede não deixa dar inteiro escorrega por ela. `free` diz se dá para andar tanto assim em `x` e `z`.
pub fn slide(step: [f32; 2], mut free: impl FnMut([f32; 2]) -> bool) -> [f32; 2] {
    let only = [step, [step[0], 0.0], [0.0, step[1]]];
    only.into_iter()
        .find(|s| s[0].hypot(s[1]) > 1e-4 && free(*s))
        .unwrap_or_default()
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{direction, right};

    #[test]
    fn every_way_is_the_cameras() {
        let view = 0.8;
        let go = |at| direction(heading(view, at, 0.2).unwrap().yaw, 0.0);
        let near = |a: [f32; 3], b: [f32; 3]| (0..3).all(|i| (a[i] - b[i]).abs() < 1e-5);
        assert!(near(go([0.0, 1.0]), direction(view, 0.0)));
        assert!(near(go([1.0, 0.0]), right(view)));
        assert!(near(go([0.0, -1.0]), direction(view, 0.0).map(|v| -v)));
        assert_eq!(heading(view, [0.1, 0.1], 0.2), None);
    }

    #[test]
    fn opposite_keys_cancel_and_corners_are_not_faster() {
        assert_eq!(keys(true, true, false, false), [0.0, 0.0]);
        let corner = keys(true, false, false, true);
        assert!((corner[0].hypot(corner[1]) - 1.0).abs() < 1e-6);
    }

    #[test]
    fn the_body_turns_the_short_way_and_no_further() {
        assert!((turn(3.0, -3.0, 0.1) - 3.1).abs() < 1e-5);
        assert!((turn(0.0, 0.05, 0.1) - 0.05).abs() < 1e-6);
    }

    #[test]
    fn a_wall_lets_the_step_slide() {
        assert_eq!(slide([3.0, 4.0], |_| true), [3.0, 4.0]);
        assert_eq!(slide([3.0, 4.0], |s| s[0] == 0.0), [0.0, 4.0]);
        assert_eq!(slide([3.0, 4.0], |_| false), [0.0, 0.0]);
    }
}
