//! Para onde a pessoa olha: o mouse, direto, ou o analógico, por velocidade.

use crate::wrap;

/// O quanto se pode olhar para cima e para baixo.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Limits {
    pub down: f32,
    pub up: f32,
}

impl Default for Limits {
    fn default() -> Self {
        Self {
            down: -1.0,
            up: 0.9,
        }
    }
}

#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct Look {
    pub yaw: f32,
    pub pitch: f32,
}

/// Como o analógico vira o olhar.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Stick {
    /// Radianos por segundo no fim do curso, de lado e para cima.
    pub speed: [f32; 2],
    /// A parte do meio que não conta.
    pub dead: f32,
    /// Quanto maior, mais fino é o começo do curso; 1 é proporcional.
    pub curve: f32,
}

impl Default for Stick {
    fn default() -> Self {
        Self {
            speed: [3.0, 1.8],
            dead: 0.15,
            curve: 1.6,
        }
    }
}

impl Look {
    fn turn(&mut self, right: f32, up: f32, limits: Limits) {
        self.yaw = wrap(self.yaw - right);
        self.pitch = (self.pitch + up).clamp(limits.down, limits.up);
    }

    /// O que o mouse andou desde a última vez, em contagens (para baixo é positivo), e os radianos de cada uma. Um para um: sem
    /// aceleração, sem suavização, e sem depender do tempo do quadro.
    pub fn mouse(&mut self, moved: [i32; 2], each: f32, limits: Limits) {
        self.turn(moved[0] as f32 * each, -(moved[1] as f32) * each, limits);
    }

    /// O analógico, de -1 a 1 (para cima é positivo), durante `dt` segundos.
    pub fn stick(&mut self, at: [f32; 2], how: Stick, dt: f32, limits: Limits) {
        let [x, y] = shaped(at, how.dead, how.curve);
        self.turn(x * how.speed[0] * dt, y * how.speed[1] * dt, limits);
    }
}

/// O gosto da pessoa, das escolhas da tela Jogar.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Taste {
    /// Quantas vezes mais rápido que o normal, com o mouse e com o analógico.
    pub mouse: f32,
    pub stick: f32,
    /// Empurrar para cima olha para baixo.
    pub upside_down: bool,
}

impl Taste {
    pub const NORMAL: Self = Self {
        mouse: 1.0,
        stick: 1.0,
        upside_down: false,
    };

    /// As velocidades vêm em porcentagem; o que não se entende vale o normal.
    pub fn new(mouse: Option<&str>, stick: Option<&str>, upside_down: bool) -> Self {
        let share = |text: Option<&str>| {
            let percent = text.and_then(|t| t.parse::<f32>().ok());
            percent
                .filter(|p| (10.0..=500.0).contains(p))
                .map_or(1.0, |p| p / 100.0)
        };
        Self {
            mouse: share(mouse),
            stick: share(stick),
            upside_down,
        }
    }

    fn up(self, v: f32) -> f32 {
        if self.upside_down { -v } else { v }
    }

    /// O que o mouse andou, do jeito da pessoa: `each` são os radianos de uma contagem no normal.
    pub fn mouse(self, look: &mut Look, moved: [i32; 2], each: f32, limits: Limits) {
        let each = each * self.mouse;
        look.turn(
            moved[0] as f32 * each,
            self.up(-(moved[1] as f32) * each),
            limits,
        );
    }

    pub fn stick(self, look: &mut Look, at: [f32; 2], how: Stick, dt: f32, limits: Limits) {
        let how = Stick {
            speed: how.speed.map(|v| v * self.stick),
            ..how
        };
        look.stick([at[0], self.up(at[1])], how, dt, limits);
    }
}

/// O analógico sem a folga do meio, que é redonda: na diagonal ele não prende num eixo.
pub fn shaped(at: [f32; 2], dead: f32, curve: f32) -> [f32; 2] {
    let size = at[0].hypot(at[1]);
    if !size.is_finite() || size <= dead {
        return [0.0; 2];
    }
    let share = ((size.min(1.0) - dead) / (1.0 - dead)).powf(curve);
    at.map(|v| v / size * share)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_same_mouse_movement_turns_the_same_at_any_frame_rate() {
        let free = Limits::default();
        let run = |frames: i32| {
            let mut look = Look::default();
            for _ in 0..frames {
                look.mouse([1200 / frames, 240 / frames], 0.0005, free);
            }
            look
        };
        let (a, b) = (run(30), run(120));
        assert!((a.yaw - b.yaw).abs() < 1e-4 && (a.pitch - b.pitch).abs() < 1e-4);
        // Para a direita o giro diminui; para baixo, a inclinação também.
        assert!((a.yaw + 0.6).abs() < 1e-4 && (a.pitch + 0.12).abs() < 1e-4);
    }

    #[test]
    fn each_person_looks_at_their_own_pace() {
        let free = Limits::default();
        let turned = |taste: Taste| {
            let (mut a, mut b) = (Look::default(), Look::default());
            taste.mouse(&mut a, [100, 100], 0.001, free);
            taste.stick(&mut b, [1.0, 1.0], Stick::default(), 0.1, free);
            [a.yaw, a.pitch, b.yaw, b.pitch]
        };
        let normal = turned(Taste::new(None, Some("muito"), false));
        assert_eq!(normal, turned(Taste::NORMAL));
        let other = turned(Taste::new(Some("200"), Some("50"), true));
        let expected = [2.0, -2.0, 0.5, -0.5];
        for i in 0..4 {
            assert!((other[i] - normal[i] * expected[i]).abs() < 1e-5);
        }
    }

    #[test]
    fn the_view_stops_at_the_limits() {
        let limits = Limits::default();
        let mut look = Look::default();
        look.mouse([0, -1_000_000], 0.001, limits);
        assert_eq!(look.pitch, limits.up);
        look.mouse([0, 1_000_000], 0.001, limits);
        assert_eq!(look.pitch, limits.down);
    }

    #[test]
    fn the_stick_rests_in_the_middle_and_reaches_the_end() {
        assert_eq!(shaped([0.1, 0.1], 0.15, 1.6), [0.0; 2]);
        let end = shaped([1.0, 0.0], 0.15, 1.6);
        assert!((end[0] - 1.0).abs() < 1e-6);
        // Um canto passa de 1 nos dois eixos juntos, e nem por isso vira mais rápido.
        let corner = shaped([1.0, 1.0], 0.15, 1.6);
        assert!((corner[0].hypot(corner[1]) - 1.0).abs() < 1e-5);
    }
}
