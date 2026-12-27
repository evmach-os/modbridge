//! O que o dedo fez na tela: apertar, soltar e arrastar.
//!
//! Aperta quando atravessa a tela, vindo de fora, e só volta a apertar depois de sair 2 cm: a mão tremendo no vidro não
//! aperta duas vezes. Numa lista que rola, o toque só vira aperto quando o dedo sai, porque antes pode virar arrasto.

use crate::glass::Sample;

/// Metros até a tela em que o toque vale.
const PRESS: f32 = 0.004;
/// Metros que o dedo tem de se afastar para acabar o toque.
const RELEASE: f32 = 0.02;
/// Daqui para a frente ou para trás, o dedo não está nesta tela.
const FRONT: f32 = 0.14;
const BEHIND: f32 = -0.1;
/// Quanto o dedo anda na lista antes de o toque virar arrasto.
const SLOP: f32 = 0.008;
/// Mais que isto sem ver o dedo, em segundos: começa de novo.
const MAX_GAP: f32 = 0.25;

#[derive(Debug, Clone, Copy, PartialEq)]
pub enum Act {
    /// Encostou numa lista, ainda sem saber se é aperto ou arrasto.
    Down,
    Press([f32; 2]),
    /// Arrasta a lista que está em `on`; `moved` é quanto o dedo desceu desde que começou.
    Drag {
        on: [f32; 2],
        moved: f32,
    },
}

#[derive(Debug, Default)]
pub struct Finger {
    screen: u64,
    armed: bool,
    before: Option<Sample>,
    touch: Option<Touch>,
}

#[derive(Debug)]
struct Touch {
    at: [f32; 2],
    list: bool,
    dragged_from: Option<f32>,
}

impl Finger {
    /// Um quadro. `sample` é a tela e o lugar do dedo nela; `list` diz se há uma lista que rola naquele ponto.
    pub fn step(
        &mut self,
        dt: f32,
        sample: Option<(u64, Sample)>,
        list: impl FnOnce([f32; 2]) -> bool,
    ) -> Option<Act> {
        let seen = sample.filter(|(_, s)| dt <= MAX_GAP && (BEHIND..=FRONT).contains(&s.depth));
        let Some((screen, s)) = seen else {
            *self = Self::default();
            return None;
        };
        if screen != self.screen {
            *self = Self {
                screen,
                ..Self::default()
            };
        }
        let before = self.before.replace(s);
        if s.depth >= RELEASE {
            self.armed = true;
            let tap = self.touch.take();
            return tap
                .filter(|t| t.list && t.dragged_from.is_none())
                .map(|t| Act::Press(t.at));
        }
        if let Some(t) = &mut self.touch {
            if !t.list {
                return None;
            }
            if t.dragged_from.is_none() && (s.at[1] - t.at[1]).abs() > SLOP * s.per_metre {
                t.dragged_from = Some(s.at[1]);
            }
            return t.dragged_from.map(|from| Act::Drag {
                on: t.at,
                moved: s.at[1] - from,
            });
        }
        let b = before.filter(|b| self.armed && b.depth > PRESS && s.depth <= PRESS)?;
        self.armed = false;
        // O ponto em que o dedo cruzou a tela, e não onde ele parou depois dela.
        let part = (b.depth - PRESS) / (b.depth - s.depth);
        let at = [0, 1].map(|i| b.at[i] + (s.at[i] - b.at[i]) * part);
        let list = list(at);
        self.touch = Some(Touch {
            at,
            list,
            dragged_from: None,
        });
        Some(if list { Act::Down } else { Act::Press(at) })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const DT: f32 = 1.0 / 72.0;

    fn at(y: f32, depth: f32) -> Option<(u64, Sample)> {
        let sample = Sample {
            at: [100.0, y],
            depth,
            per_metre: 2000.0,
        };
        Some((7, sample))
    }

    fn run(finger: &mut Finger, list: bool, path: &[(f32, f32)]) -> Vec<Act> {
        let steps = path.iter().map(|(y, d)| at(*y, *d));
        steps.filter_map(|s| finger.step(DT, s, |_| list)).collect()
    }

    #[test]
    fn um_toque_tremendo_e_um_aperto_so() {
        let mut f = Finger::default();
        let mut path = vec![(50.0, 0.05), (50.0, 0.01)];
        path.extend((0..100).map(|i| (50.0, if i % 2 == 0 { 0.003 } else { 0.012 })));
        assert_eq!(run(&mut f, false, &path), [Act::Press([100.0, 50.0])]);
        // Saiu e voltou: outro.
        let again = [(50.0, 0.03), (50.0, 0.0)];
        assert_eq!(run(&mut f, false, &again).len(), 1);
    }

    #[test]
    fn um_soco_rapido_aperta_onde_cruzou() {
        let mut f = Finger::default();
        let acts = run(&mut f, false, &[(0.0, 0.054), (100.0, -0.046)]);
        assert_eq!(acts, [Act::Press([100.0, 50.0])]);
    }

    #[test]
    fn de_tras_ou_ja_encostado_nao_aperta() {
        let mut f = Finger::default();
        assert_eq!(run(&mut f, false, &[(0.0, -0.05), (0.0, 0.01)]), []);
        assert_eq!(run(&mut f, false, &[(0.0, 0.003)]), []);
        // Sumir no meio recomeça.
        run(&mut f, false, &[(0.0, 0.05)]);
        assert_eq!(f.step(DT, None, |_| false), None);
        assert_eq!(run(&mut f, false, &[(0.0, 0.0)]), []);
        // Um quadro muito longo também.
        run(&mut f, false, &[(0.0, 0.05)]);
        assert_eq!(f.step(1.0, at(0.0, 0.0), |_| false), None);
    }

    #[test]
    fn outra_tela_recomeca() {
        let mut f = Finger::default();
        run(&mut f, false, &[(0.0, 0.05)]);
        let (_, s) = at(0.0, 0.0).unwrap();
        assert_eq!(f.step(DT, Some((8, s)), |_| false), None);
    }

    #[test]
    fn na_lista_soltar_aperta_e_andar_arrasta() {
        let mut f = Finger::default();
        let tap = [(50.0, 0.05), (50.0, 0.0), (55.0, 0.0), (55.0, 0.03)];
        let acts = run(&mut f, true, &tap);
        assert_eq!(acts, [Act::Down, Act::Press([100.0, 50.0])]);

        let drag = [
            (50.0, 0.03),
            (50.0, 0.0),
            (70.0, 0.0),
            (90.0, -0.01),
            (90.0, 0.03),
        ];
        let on = [100.0, 50.0];
        let moved = |moved| Act::Drag { on, moved };
        assert_eq!(
            run(&mut f, true, &drag),
            [Act::Down, moved(0.0), moved(20.0)],
            "arrastar não aperta ao soltar"
        );
    }
}
