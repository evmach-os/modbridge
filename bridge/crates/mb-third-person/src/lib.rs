//! # mb-third-person
//!
//! O controle de terceira pessoa de hoje, para um jogo que não o tem: a câmera livre sobre o ombro ([`camera`]), o andar para onde o
//! analógico ou o teclado aponta ([`walk`]), o desvio ([`dodge`]), o olhar com o mouse ou o controle ([`look`]) os passos de quem mira andando ([`legs`]) e atirar, golpear
//! e recarregar com um botão só ([`quick`]), e um menu sem ponteiro pelo mouse ([`menu`]). São só contas: o adaptador lê e escreve no
//! jogo. Nada aqui conhece um jogo.
//!
//! ## Medidas
//!
//! O alto é `y`. O giro é `atan2(x, z)`: 0 olha para `z`, e virar para a **direita** diminui. A direita de quem olha é
//! `(-cos, 0, sen)`. A inclinação é positiva para cima. As distâncias são as do jogo, e os tempos são em segundos. Um jogo com outra
//! convenção a converte no adaptador.

pub mod camera;
pub mod dodge;
pub mod foes;
pub mod legs;
pub mod look;
pub mod menu;
pub mod parry;
pub mod quick;
pub mod walk;

pub type Vec3 = [f32; 3];

/// Uma volta e pouco vira o ângulo mais curto, entre -π e π.
pub fn wrap(angle: f32) -> f32 {
    use std::f32::consts::{PI, TAU};
    let a = (angle + PI).rem_euclid(TAU) - PI;
    if a.is_finite() { a } else { 0.0 }
}

/// Quanto se anda até o destino num quadro: igual em qualquer taxa de quadros. `time` é o tempo para percorrer quase dois terços.
pub fn ease(dt: f32, time: f32) -> f32 {
    if time <= 0.0 {
        1.0
    } else {
        1.0 - (-dt / time).exp()
    }
}

/// Para onde se olha.
pub fn direction(yaw: f32, pitch: f32) -> Vec3 {
    let flat = pitch.cos();
    [flat * yaw.sin(), pitch.sin(), flat * yaw.cos()]
}

/// A direita de quem olha.
pub fn right(yaw: f32) -> Vec3 {
    [-yaw.cos(), 0.0, yaw.sin()]
}

/// O giro e a inclinação de quem olha de um ponto para outro.
pub fn toward(from: Vec3, to: Vec3) -> Option<(f32, f32)> {
    let d: Vec3 = std::array::from_fn(|i| to[i] - from[i]);
    let flat = d[0].hypot(d[2]);
    (flat.hypot(d[1]) > 1e-3).then(|| (d[0].atan2(d[2]), d[1].atan2(flat)))
}

pub(crate) fn along(from: Vec3, direction: Vec3, distance: f32) -> Vec3 {
    std::array::from_fn(|i| from[i] + direction[i] * distance)
}

pub(crate) fn between(a: f32, b: f32, share: f32) -> f32 {
    a + (b - a) * share
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::f32::consts::{FRAC_PI_2, PI};

    #[test]
    fn angles_take_the_short_way() {
        assert!((wrap(PI + 0.1) - (0.1 - PI)).abs() < 1e-5);
        assert!((wrap(-20.0) - (-20.0 + 6.0 * PI)).abs() < 1e-4);
        assert_eq!(wrap(f32::NAN), 0.0);
    }

    #[test]
    fn the_measures_agree() {
        // Olhando para z, a direita é -x, e virar para ela diminui o giro.
        assert!((right(0.0)[0] + 1.0).abs() < 1e-6);
        let turned = direction(-FRAC_PI_2, 0.0);
        assert!((turned[0] + 1.0).abs() < 1e-6);
        let (yaw, pitch) = toward(
            [1.0, 2.0, 3.0],
            along([1.0, 2.0, 3.0], direction(0.7, 0.3), 5.0),
        )
        .unwrap();
        assert!((yaw - 0.7).abs() < 1e-5 && (pitch - 0.3).abs() < 1e-5);
        assert_eq!(toward([1.0; 3], [1.0; 3]), None);
    }

    #[test]
    fn easing_does_not_depend_on_the_frame_rate() {
        let run = |fps: u32| (0..fps).fold(0.0, |v, _| v + (1.0 - v) * ease(1.0 / fps as f32, 0.4));
        assert!((run(30) - run(120)).abs() < 1e-3);
    }
}
