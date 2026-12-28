//! Responder diálogos apontando: subir ou descer a mão troca a resposta marcada; apertar o gatilho confirma.
//! O lateral não confirma nada: fechá-lo faz parte da pose de apontar.
//!
//! A lista fica onde o jogo a desenha. Só conta o quanto a mão subiu ou desceu desde que ela apareceu, então a pessoa pode
//! começar apontando para qualquer lado.

/// Quanto a mão sobe para passar de uma resposta para a outra, em graus.
const STEP: f32 = 4.0;
/// A mão precisa passar isto do limite para trocar: não treme entre duas.
const MARGIN: f32 = 0.8;
/// Tempo com a lista aberta antes de aceitar uma confirmação (s): um aperto que já vinha não responde sem querer.
const SETTLE: f32 = 0.35;
/// Descanso entre dois passos (s): o jogo precisa ver cada toque no direcional.
const REST: f32 = 0.16;

/// O diálogo na tela agora.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Choices {
    /// Muda quando a lista é outra.
    pub id: i32,
    pub count: usize,
    pub selected: usize,
}

/// O que apertar.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Press {
    Up,
    Down,
    Confirm,
}

#[derive(Debug, Clone, Copy)]
struct Open {
    id: i32,
    hand: usize,
    /// Inclinação da mão que equivale à primeira resposta, em graus.
    top: f32,
    since: f32,
    rest: f32,
    wanted: usize,
    /// A resposta marcada na última vez.
    seen: usize,
}

/// Uma conversa. Chame [`Talk::step`] a cada quadro.
#[derive(Debug, Clone, Default)]
pub struct Talk {
    open: Option<Open>,
    /// Que mãos apontavam na última vez.
    pointing: [bool; 2],
    pulled: [bool; 2],
}

impl Talk {
    /// `pitch` = inclinação de cada mão que aponta para a frente, em graus, positiva para cima (`None` = não aponta).
    pub fn step(
        &mut self,
        dt: f32,
        choices: Option<Choices>,
        pitch: [Option<f32>; 2],
        pulled: [bool; 2],
    ) -> Option<Press> {
        let pulling = [0, 1].map(|i| pulled[i] && !self.pulled[i]);
        self.pulled = pulled;
        let pointing = pitch.map(|p| p.is_some());
        // A mão que acabou de se erguer é a que quer responder.
        let rose = [1, 0]
            .into_iter()
            .find(|&h| pointing[h] && !self.pointing[h]);
        self.pointing = pointing;
        let Some(c) = choices.filter(|c| c.count > 0) else {
            self.open = None;
            return None;
        };
        let selected = c.selected.min(c.count - 1);
        // Outra lista, ou outra mão: recomeça a contar, com a direita primeiro.
        let keep = self
            .open
            .filter(|o| o.id == c.id && pointing[o.hand] && rose.is_none_or(|h| h == o.hand));
        self.open = None;
        let mut open = match keep {
            Some(o) => o,
            None => {
                let hand = rose.or([1, 0].into_iter().find(|&h| pointing[h]))?;
                Open {
                    id: c.id,
                    hand,
                    top: pitch[hand]? + selected as f32 * STEP,
                    since: 0.0,
                    rest: 0.0,
                    wanted: selected,
                    seen: selected,
                }
            }
        };
        // A marca andou para longe do que a mão pede: foi o jogo ou o analógico. Vale ela, e a mão conta dali.
        if selected.abs_diff(open.wanted) > open.seen.abs_diff(open.wanted) {
            open.top = pitch[open.hand]? + selected as f32 * STEP;
            open.wanted = selected;
        }
        open.seen = selected;
        open.since += dt;
        open.rest = (open.rest - dt).max(0.0);

        let last = (c.count - 1) as f32;
        let mut place = (open.top - pitch[open.hand]?) / STEP;
        // Passou do fim da lista: o fim acompanha a mão, e a volta responde na hora.
        if place < 0.0 || place > last {
            let end = place.clamp(0.0, last);
            open.top -= (place - end) * STEP;
            place = end;
        }
        if (place - open.wanted as f32).abs() > 0.5 + MARGIN / STEP {
            open.wanted = place.round() as usize;
        }
        let out = if pulling[open.hand] && open.since >= SETTLE && open.wanted == selected {
            Some(Press::Confirm)
        } else if open.rest > 0.0 || open.wanted == selected {
            None
        } else {
            open.rest = REST;
            Some(if open.wanted > selected {
                Press::Down
            } else {
                Press::Up
            })
        };
        self.open = Some(open);
        out
    }

    /// A mão que responde agora: o lateral e o gatilho dela são da conversa.
    pub fn hand(&self) -> Option<usize> {
        self.open.map(|o| o.hand)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const DT: f32 = 1.0 / 90.0;

    /// Um jogo de mentira: aplica os toques e guarda a resposta confirmada.
    struct Game {
        talk: Talk,
        choices: Choices,
        answer: Option<usize>,
    }

    impl Game {
        fn new(count: usize) -> Self {
            let choices = Choices {
                id: 1,
                count,
                selected: 0,
            };
            Self {
                talk: Talk::default(),
                choices,
                answer: None,
            }
        }

        fn run(&mut self, seconds: f32, pitch: f32, pulled: bool) {
            for _ in 0..(seconds / DT) as usize {
                let hands = [None, Some(pitch)];
                let c = &mut self.choices;
                match self.talk.step(DT, Some(*c), hands, [false, pulled]) {
                    Some(Press::Down) => c.selected = (c.selected + 1).min(c.count - 1),
                    Some(Press::Up) => c.selected = c.selected.saturating_sub(1),
                    Some(Press::Confirm) => self.answer = Some(c.selected),
                    None => {}
                }
            }
        }
    }

    #[test]
    fn descer_a_mao_escolhe_e_o_gatilho_confirma() {
        let mut g = Game::new(4);
        g.run(0.5, -10.0, false);
        assert_eq!(g.choices.selected, 0);
        g.run(0.6, -18.0, false);
        assert_eq!(g.choices.selected, 2);
        g.run(0.3, -14.0, false);
        assert_eq!(g.choices.selected, 1);
        g.run(0.1, -14.0, true);
        assert_eq!(g.answer, Some(1));
    }

    #[test]
    fn tremer_no_limite_nao_troca() {
        let mut g = Game::new(3);
        g.run(0.2, 0.0, false);
        for i in 0..40 {
            g.run(0.05, -2.0 + if i % 2 == 0 { 0.6 } else { -0.6 }, false);
            assert_eq!(g.choices.selected, 0);
        }
    }

    #[test]
    fn passar_do_fim_e_voltar() {
        let mut g = Game::new(3);
        g.run(0.2, 0.0, false);
        g.run(0.8, -40.0, false);
        assert_eq!(g.choices.selected, 2);
        g.run(0.3, -36.0, false);
        assert_eq!(g.choices.selected, 1);
    }

    #[test]
    fn o_analogico_tambem_escolhe() {
        let mut g = Game::new(4);
        g.run(0.4, 0.0, false);
        g.choices.selected = 3;
        g.run(0.5, 0.0, false);
        assert_eq!(g.choices.selected, 3);
        g.run(0.5, 4.0, false);
        assert_eq!(g.choices.selected, 2);
    }

    #[test]
    fn a_mao_que_se_ergue_assume() {
        let mut talk = Talk::default();
        let c = Some(Choices {
            id: 1,
            count: 3,
            selected: 0,
        });
        let mut hand = |pitch| {
            talk.step(DT, c, pitch, [false; 2]);
            talk.hand()
        };
        assert_eq!(hand([Some(0.0), Some(0.0)]), Some(1));
        assert_eq!(hand([Some(0.0), None]), Some(0));
        assert_eq!(hand([Some(0.0), Some(0.0)]), Some(1));
        assert_eq!(hand([None, None]), None);
    }

    #[test]
    fn apertar_antes_de_a_marca_chegar_nao_responde() {
        let mut g = Game::new(4);
        g.run(0.5, 0.0, false);
        g.run(0.8, -12.0, true);
        assert_eq!((g.choices.selected, g.answer), (3, None));
        g.run(0.1, -12.0, false);
        g.run(0.1, -12.0, true);
        assert_eq!(g.answer, Some(3));
    }

    #[test]
    fn aperto_que_ja_vinha_nao_responde() {
        let mut g = Game::new(2);
        g.run(0.8, 0.0, true);
        assert_eq!(g.answer, None);
        g.run(0.1, 0.0, false);
        g.run(0.1, 0.0, true);
        assert_eq!(g.answer, Some(0));
        // Fechou a lista: nada mais.
        assert_eq!(g.talk.step(DT, None, [None, Some(0.0)], [false; 2]), None);
        assert_eq!(g.talk.hand(), None);
    }
}
