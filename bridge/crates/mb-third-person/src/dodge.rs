//! O desvio: um passo rápido para onde a pessoa aponta, e um intervalo antes do próximo.

/// Na medida do jogo e em segundos.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Dash {
    pub distance: f32,
    pub time: f32,
    /// Do fim de um ao começo do outro.
    pub rest: f32,
}

/// Um botão que também corre: solto antes disto, era o desvio.
const TAP: f32 = 0.22;

#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct Dodge {
    /// Para onde, e há quanto tempo.
    going: Option<(f32, f32)>,
    rest: f32,
    held: Option<f32>,
}

impl Dodge {
    pub const fn new() -> Self {
        Self {
            going: None,
            rest: 0.0,
            held: None,
        }
    }

    pub fn active(&self) -> bool {
        self.going.is_some()
    }

    /// O botão de correr pediu o desvio? Mirando, onde não se corre, ele responde ao apertar; andando, ao soltar depressa.
    pub fn tapped(&mut self, held: bool, aiming: bool, dt: f32) -> bool {
        match (held, self.held) {
            (true, None) => {
                // Depois de responder, só conta outra vez quando for solto.
                self.held = Some(if aiming { TAP } else { 0.0 });
                aiming
            }
            (true, Some(time)) => {
                self.held = Some(time + dt);
                false
            }
            (false, time) => {
                self.held = None;
                time.is_some_and(|t| t < TAP)
            }
        }
    }

    /// Começa um para `yaw`, se der.
    pub fn ask(&mut self, yaw: f32) {
        if self.going.is_none() && self.rest <= 0.0 {
            self.going = Some((yaw, 0.0));
        }
    }

    /// Algo tirou o corpo da pessoa: um golpe, uma cena.
    pub fn stop(&mut self) {
        self.going = None;
    }

    /// O que andar neste quadro, em `x` e `z`. Sai depressa e freia.
    pub fn step(&mut self, how: &Dash, dt: f32) -> Option<[f32; 2]> {
        let Some((yaw, before)) = self.going else {
            self.rest = (self.rest - dt).max(0.0);
            return None;
        };
        let now = before + dt;
        let gone = |t: f32| 1.0 - (1.0 - (t / how.time).clamp(0.0, 1.0)).powi(2);
        let far = how.distance * (gone(now) - gone(before));
        self.going = (now < how.time).then_some((yaw, now));
        if self.going.is_none() {
            self.rest = how.rest;
        }
        Some([yaw.sin() * far, yaw.cos() * far])
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const HOW: Dash = Dash {
        distance: 1200.0,
        time: 0.3,
        rest: 0.8,
    };

    fn run(dodge: &mut Dodge, dt: f32, seconds: f32) -> [f32; 2] {
        let mut at = [0.0; 2];
        for _ in 0..(seconds / dt).round() as u32 {
            let [x, z] = dodge.step(&HOW, dt).unwrap_or_default();
            at = [at[0] + x, at[1] + z];
        }
        at
    }

    #[test]
    fn it_goes_the_same_way_at_any_frame_rate() {
        for dt in [1.0 / 30.0, 1.0 / 60.0, 1.0 / 144.0] {
            let mut dodge = Dodge::new();
            dodge.ask(std::f32::consts::FRAC_PI_2);
            let [x, z] = run(&mut dodge, dt, 0.5);
            assert!((x - 1200.0).abs() < 1.0 && z.abs() < 1.0, "{dt}: {x} {z}");
        }
    }

    #[test]
    fn another_waits_for_the_rest() {
        let mut dodge = Dodge::new();
        dodge.ask(0.0);
        run(&mut dodge, 1.0 / 60.0, 0.5);
        dodge.ask(0.0);
        assert!(!dodge.active());
        run(&mut dodge, 1.0 / 60.0, 0.8);
        dodge.ask(0.0);
        assert!(dodge.active());
    }

    #[test]
    fn a_tap_dodges_and_a_hold_runs() {
        let mut dodge = Dodge::new();
        assert!(!dodge.tapped(true, false, 0.1));
        assert!(dodge.tapped(false, false, 0.1));
        for _ in 0..5 {
            assert!(!dodge.tapped(true, false, 0.1));
        }
        assert!(!dodge.tapped(false, false, 0.1));
        // Mirando, na hora, e uma vez só.
        assert!(dodge.tapped(true, true, 0.1));
        assert!(!dodge.tapped(true, true, 0.1) && !dodge.tapped(false, true, 0.1));
    }
}
