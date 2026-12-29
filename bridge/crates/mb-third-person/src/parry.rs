//! Aparar com a faca: por um instante depois do golpe, os ataques de perto não acertam. Quem aperta sem parar não fica protegido.

/// Em segundos: quanto a defesa dura, e quanto falta, depois dela, para a próxima.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Guard {
    pub open: f32,
    pub rest: f32,
}

#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct Parry {
    held: bool,
    open: f32,
    rest: f32,
}

impl Parry {
    pub const fn new() -> Self {
        Self {
            held: false,
            open: 0.0,
            rest: 0.0,
        }
    }

    /// Uma vez por quadro: o botão da faca, e se a pessoa manda no corpo. A resposta é se os ataques passam em branco.
    pub fn step(&mut self, how: &Guard, knife: bool, able: bool, dt: f32) -> bool {
        let pressed = knife && !self.held;
        self.held = knife;
        if !able {
            self.open = 0.0;
        } else if pressed {
            if self.rest <= 0.0 {
                self.open = how.open;
            }
            // Apertar antes da hora recomeça a espera.
            self.rest = how.open + how.rest;
        }
        let open = self.open > 0.0;
        self.open = (self.open - dt).max(0.0);
        self.rest = (self.rest - dt).max(0.0);
        open
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const HOW: Guard = Guard {
        open: 0.375,
        rest: 0.5,
    };
    const DT: f32 = 0.125;

    fn open_frames(presses: impl Fn(usize) -> bool, frames: usize) -> usize {
        let mut parry = Parry::new();
        (0..frames)
            .filter(|i| parry.step(&HOW, presses(*i), true, DT))
            .count()
    }

    #[test]
    fn one_press_guards_for_a_moment() {
        assert_eq!(open_frames(|i| i == 0, 20), 3);
        // Segurar não estende.
        assert_eq!(open_frames(|_| true, 20), 3);
    }

    #[test]
    fn mashing_does_not_guard() {
        assert_eq!(open_frames(|i| i % 2 == 0, 40), 3);
        // No tempo certo, a segunda vale.
        assert_eq!(open_frames(|i| i == 0 || i == 10, 20), 6);
    }

    #[test]
    fn a_blow_ends_it() {
        let mut parry = Parry::new();
        assert!(parry.step(&HOW, true, true, DT));
        assert!(!parry.step(&HOW, false, false, DT));
        assert!(!parry.step(&HOW, false, true, DT));
    }
}
