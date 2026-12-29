//! Um menu que só anda de item em item, pelo mouse: o movimento vira passos.

/// Quanto o mouse anda, em contagens, para um passo.
const STEP: f32 = 70.0;
/// Parado por este tempo, o que sobrou não conta mais.
const REST: f32 = 0.25;
/// Entre um passo e outro: um movimento rápido não atravessa o menu inteiro de uma vez.
const GAP: f32 = 0.07;

/// O que o mouse já andou para o próximo passo.
#[derive(Debug, Clone, Copy, Default)]
pub struct Steps {
    moved: [f32; 2],
    still: f32,
    since: f32,
}

impl Steps {
    pub const fn new() -> Self {
        Self {
            moved: [0.0; 2],
            still: 0.0,
            since: GAP,
        }
    }

    /// Um quadro, com o que o mouse andou nele (direita e baixo positivos). Devolve o passo: -1, 0 ou 1 em cada eixo, nunca os dois.
    pub fn take(&mut self, moved: [i32; 2], speed: f32, dt: f32) -> [i32; 2] {
        self.since += dt;
        self.still = if moved == [0; 2] {
            self.still + dt
        } else {
            0.0
        };
        if self.still > REST {
            self.moved = [0.0; 2];
        }
        for (sum, now) in self.moved.iter_mut().zip(moved) {
            *sum = (*sum + now as f32 * speed).clamp(-STEP * 2.0, STEP * 2.0);
        }
        let axis = usize::from(self.moved[1].abs() > self.moved[0].abs());
        let far = self.moved[axis];
        if far.abs() < STEP || self.since < GAP {
            return [0; 2];
        }
        self.since = 0.0;
        self.moved[axis] -= STEP * far.signum();
        // Uma mão não anda reto: o desvio de lado não vira passo depois.
        self.moved[1 - axis] = 0.0;
        let mut step = [0; 2];
        step[axis] = far.signum() as i32;
        step
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const DT: f32 = 1.0 / 60.0;

    fn run(moves: &[[i32; 2]]) -> [i32; 2] {
        let mut steps = Steps::new();
        moves.iter().fold([0; 2], |all, m| {
            let s = steps.take(*m, 1.0, DT);
            assert!(s[0] == 0 || s[1] == 0);
            [all[0] + s[0], all[1] + s[1]]
        })
    }

    #[test]
    fn a_crooked_movement_walks_only_its_way() {
        assert_eq!(run(&[[10, 3]; 24]), [3, 0]);
        assert_eq!(run(&[[-2, -10]; 24]), [0, -3]);
    }

    #[test]
    fn a_tremble_does_nothing_and_a_jerk_does_not_cross_the_menu() {
        assert_eq!(run(&[[20, 0], [-20, 0]].repeat(50)), [0, 0]);
        // Aos poucos, com pausas, também não.
        let slow = [[30, 0]].into_iter().chain([[0, 0]; 20]);
        assert_eq!(run(&slow.cycle().take(210).collect::<Vec<_>>()), [0, 0]);
        let jerk = [[900, 0]].into_iter().chain([[0, 0]; 30]);
        assert_eq!(run(&jerk.collect::<Vec<_>>()), [2, 0]);
    }
}
