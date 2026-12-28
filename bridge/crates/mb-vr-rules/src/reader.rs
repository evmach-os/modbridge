//! A cada quadro: a mão está num lugar? O botão apertou, soltou, segurou ou levou a mão? Não aloca.

use mb_gesture::math::{V3, dot, sub};
use mb_gesture::{Hand, Pose};

use crate::body::{Body, Fit, seen_from};
use crate::{Action, Anchor, Button, RuleHand, Rules, Trigger, When};

#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct HandFrame {
    /// Punho. `None` = o headset não está vendo.
    pub pose: Option<Pose>,
    /// Quanto cada botão está apertado, de 0 a 1, na ordem de [`Button::ALL`].
    pub buttons: [f32; 3],
}

#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Frame {
    /// Relógio que só cresce, em segundos.
    pub time_s: f64,
    /// O jogador comanda o personagem a pé: nada de menu, pausa, cena, conversa ou veículo. Falso: nenhuma regra sai, nenhum
    /// botão é tomado, e um aperto que já vinha só volta a valer depois de solto.
    pub playing: bool,
    pub head: Option<Pose>,
    /// Esquerda, direita.
    pub hands: [HandFrame; 2],
}

/// Uma regra que saiu neste quadro.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Fired {
    /// Posição em [`Rules::rule`].
    pub rule: usize,
    pub hand: Hand,
}

/// Por mão (esquerda, direita).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct Out {
    /// Botões ([`Button::bit`]) que uma regra pegou, do aperto até soltar: os gestos padrão não os usam.
    pub taken: [u8; 2],
    /// Botões ainda soltos que uma regra deste lugar espera. Ela só sai com o botão bem apertado: até lá, o jogo não deve ver nem
    /// o começo do aperto, ou um gatilho atiraria antes. Fora do lugar, zero.
    pub wants: [u8; 2],
    /// Está num lugar de alguma regra: dá para preparar os dedos.
    pub inside: [bool; 2],
    /// Acabou de entrar: uma vibração leve avisa.
    pub entered: [bool; 2],
}

/// Mais que isso sem quadro: o que veio antes não conta.
const MAX_GAP_S: f64 = 0.25;
/// Nas costas o headset perde a mão: vale o último lugar por este tempo.
const UNSEEN_S: f64 = 1.0;
const ON: f32 = 0.6;
const OFF: f32 = 0.4;
/// Quem já está num lugar só sai dele um pouco depois: não treme no limite.
const STAY: f32 = 1.2;

/// A mão vista de cada âncora, na ordem de [`Anchor`].
type Seen = [Option<V3>; 3];

#[derive(Debug, Clone, Copy, Default)]
struct Press {
    /// O lugar onde começou.
    group: usize,
    since_s: f64,
    from: V3,
    /// Regras que já saíram neste aperto, um bit por regra.
    fired: u64,
    /// A mão saiu do lugar: segurar e soltar não valem mais.
    left: bool,
}

#[derive(Debug, Clone, Copy, Default)]
struct HandState {
    down: u8,
    presses: [Option<Press>; 3],
    inside: Option<usize>,
    last: Option<(Pose, f64)>,
}

/// Reconhece as regras nas duas mãos. Um por jogador.
#[derive(Debug, Clone, Default)]
pub struct Reader {
    /// Para onde o tronco está virado, em radianos (positivo = esquerda), e quanto isso vale, de 0 a 1. `None` = ninguém o vê,
    /// e vale a estimativa pela cabeça.
    pub torso: Option<(f32, f32)>,
    /// A tabela a que os apertos em andamento pertencem.
    table: u64,
    last_s: Option<f64>,
    body: Body,
    hands: [HandState; 2],
}

impl Reader {
    pub fn new() -> Self {
        Self::default()
    }

    /// Um quadro. `fired` recebe cada regra que saiu, menos as que não fazem nada.
    ///
    /// Botão que já vinha apertado quando a tabela mudou, ou quando os quadros voltaram, só vale depois de solto.
    pub fn step(
        &mut self,
        rules: &Rules,
        frame: &Frame,
        fit: &Fit,
        mut fired: impl FnMut(Fired),
    ) -> Out {
        let now = frame.time_s;
        let dt = self.last_s.map(|t| now - t);
        self.last_s = Some(now);
        let head = frame.head.filter(finite);
        let gone = dt.is_none_or(|dt| !(0.0..=MAX_GAP_S).contains(&dt)) || head.is_none();
        if gone {
            self.body = Body::default();
        }
        if gone || !frame.playing || self.table != rules.id {
            self.table = rules.id;
            for (state, hand) in self.hands.iter_mut().zip(&frame.hands) {
                *state = HandState {
                    down: down(0, hand),
                    ..HandState::default()
                };
            }
        }
        let Some(head) = head else {
            return Out::default();
        };
        self.body.step(&head, self.torso, dt.unwrap_or(0.0) as f32);
        if rules.triggers.is_empty() || !frame.playing {
            for (state, hand) in self.hands.iter_mut().zip(&frame.hands) {
                state.down = down(state.down, hand);
            }
            return Out::default();
        }

        for (state, hand) in self.hands.iter_mut().zip(&frame.hands) {
            match hand.pose.filter(finite) {
                Some(pose) => state.last = Some((pose, now)),
                None => state.last = state.last.filter(|(_, at)| now - at <= UNSEEN_S),
            }
        }
        let poses = [0, 1].map(|h| self.hands[h].last.map(|(pose, _)| pose));
        let mut out = Out::default();
        for h in [0, 1] {
            let seen: Seen = [
                poses[h].map(|p| self.body.local(&head, p.position)),
                poses[h].map(|p| seen_from(&head, p.position)),
                poses[h]
                    .zip(poses[1 - h])
                    .map(|(p, other)| seen_from(&other, p.position)),
            ];
            let state = &mut self.hands[h];
            let before = state.inside;
            let at = |t: &Trigger| {
                let margin = if before == Some(t.group) { STAY } else { 1.0 };
                within(t, &seen, h, fit, margin)
            };
            state.inside = rules.triggers.iter().find(|t| at(t)).map(|t| t.group);
            out.inside[h] = state.inside.is_some();
            out.entered[h] = state.inside.is_some() && state.inside != before;

            for t in rules.triggers.iter().filter(|t| at(t)) {
                out.wants[h] |= t.button.bit() & !state.down;
            }

            let down = down(state.down, &frame.hands[h]);
            for button in Button::ALL {
                let bit = button.bit();
                let slot = &mut state.presses[button as usize];
                let (was, is) = (state.down & bit != 0, down & bit != 0);
                let mut emit = |t: &Trigger, press: &mut Press| {
                    press.fired |= 1 << t.rule;
                    if rules.rules[t.rule].action != Action::Nothing {
                        fired(Fired {
                            rule: t.rule,
                            hand: if h == 0 { Hand::Left } else { Hand::Right },
                        });
                    }
                };
                if is && !was {
                    let start = rules.triggers.iter().find(|t| t.button == button && at(t));
                    *slot = start.and_then(|t| {
                        let from = seen[t.spot.anchor as usize]?;
                        Some(Press {
                            group: t.group,
                            since_s: now,
                            from,
                            ..Press::default()
                        })
                    });
                }
                let Some(press) = slot else { continue };
                out.taken[h] |= bit;
                for t in &rules.triggers {
                    let mine =
                        t.group == press.group && t.button == button && hand_fits(t.hand, h, fit);
                    if !mine || press.fired & (1 << t.rule) != 0 {
                        continue;
                    }
                    let stays = !press.left && within(t, &seen, h, fit, STAY);
                    let go = match t.when {
                        When::Press => is && !was,
                        When::Hold => is && stays && now - press.since_s >= t.hold_s,
                        // Um segurar ou mover que já saiu gastou o aperto.
                        When::Release => !is && stays && !spent(rules, press.fired),
                        When::Move => {
                            is && seen[t.spot.anchor as usize].is_some_and(|p| {
                                let d = sub(p, press.from);
                                dot(d, d) >= t.distance * t.distance
                            })
                        }
                    };
                    if go {
                        emit(t, press);
                    }
                }
                let first = rules.triggers.iter().find(|t| t.group == press.group);
                press.left |= first.is_none_or(|t| !inside(t, &seen, fit, STAY));
                if !is {
                    *slot = None;
                }
            }
            state.down = down;
        }
        out
    }

    /// Para onde o corpo está virado: quem desenha o corpo usa o mesmo.
    pub fn yaw(&self) -> f32 {
        self.body.yaw()
    }
}

fn spent(rules: &Rules, fired: u64) -> bool {
    rules
        .triggers
        .iter()
        .any(|t| fired & (1 << t.rule) != 0 && matches!(t.when, When::Hold | When::Move))
}

fn within(t: &Trigger, seen: &Seen, h: usize, fit: &Fit, margin: f32) -> bool {
    hand_fits(t.hand, h, fit) && inside(t, seen, fit, margin)
}

fn inside(t: &Trigger, seen: &Seen, fit: &Fit, margin: f32) -> bool {
    seen[t.spot.anchor as usize].is_some_and(|p| t.spot.contains(p, fit, margin))
}

fn hand_fits(wanted: RuleHand, h: usize, fit: &Fit) -> bool {
    let main = usize::from(!fit.left_handed);
    match wanted {
        RuleHand::Any => true,
        RuleHand::Left => h == 0,
        RuleHand::Right => h == 1,
        RuleHand::Main => h == main,
        RuleHand::Other => h != main,
    }
}

fn down(before: u8, hand: &HandFrame) -> u8 {
    let mut now = 0;
    for button in Button::ALL {
        let limit = if before & button.bit() != 0 { OFF } else { ON };
        if hand.buttons[button as usize] > limit {
            now |= button.bit();
        }
    }
    now
}

fn finite(p: &Pose) -> bool {
    p.position.iter().chain(&p.rotation).all(|v| v.is_finite())
}

const _: () = assert!(Anchor::OtherHand as usize == 2 && crate::MAX_TOTAL <= 64);
