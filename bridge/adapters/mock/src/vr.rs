//! Protocolo 1.13: um jogador de VR simulado, para testar scripts sem headset (CONTRACTS §27).
//!
//! Fica de pé com os braços soltos. Os gestos são movimentos sintéticos que passam pelo reconhecedor de verdade
//! (`mb-gesture`). Comandos no chat: `/mb vr <gesto> [left|right]`, `/mb vr press <botão> [left|right]`,
//! `/mb vr off [motivo]` e `/mb vr on`. Protocolo 1.14: `/mb vr at <lugar> [left|right] [press|hold|move]` leva a mão a um
//! lugar do corpo e aperta o lateral.

use std::collections::HashMap;

use mb_gesture::{Gesture, Hand, HandSample, Pose, Recognized, Recognizer, Sample, motion};
use mb_proto::data;
use mb_proto::v1::{
    Capability, CommandResult, JumpRequest, ResultCode, Value, ValueMap, Vec3, VrFrame, VrHand,
    VrHandState, VrHapticsRequest, VrInput, VrPose, VrPosture, VrRotation, VrRulesTable, VrStatus,
    value,
};
use mb_vr_rules::{
    Action, Button, Fit, Follow, Frame, HandFrame, PLACES, Reader, RuleSpec, Rules, Slot,
};

use crate::commands::{fail, ok_reply};
use crate::world::{MockWorld, PLAYER_ID, look_vector};

pub(crate) const HZ: f32 = 90.0;
/// O movimento é recalculado neste passo, menor que o tick, como num headset.
const STEP_MS: i64 = 10;
const PRESS_MS: i64 = 300;
/// Até onde o dedo alcança alguém.
const POINT_RANGE_M: f64 = 20.0;
/// Protocolo 1.14: o que as regras podem pedir, e o gesto padrão.
const ACTIONS: [&str; 2] = [DRAW, "jump"];
const DRAW: &str = "weapon.draw";
const DEFAULT_GESTURE: &str = "draw";
/// `/mb vr at`: a mão chega, aperta, e solta neste tempo (ou bem depois, com `hold`).
const REACH_MS: i64 = 150;
const HOLD_MS: i64 = 1200;

mb_vr_rules::protocol!(mb_proto::v1);

/// Os `params` da capacidade `vr.rules`.
pub(crate) fn rules_params() -> HashMap<String, Value> {
    let gestures = ValueMap {
        fields: data([(DEFAULT_GESTURE, DRAW)]),
    };
    let mut params = data([("actions", ACTIONS.map(String::from).to_vec())]);
    params.insert(
        "gestures".into(),
        Value {
            kind: Some(value::Kind::MapValue(gestures)),
        },
    );
    params
}

const BUTTONS: [&str; 6] = [
    "trigger",
    "grip",
    "primary",
    "secondary",
    "stick_click",
    "menu",
];

#[derive(Debug, Clone)]
enum Playing {
    Gesture(Gesture, Hand),
    Press(&'static str, Hand),
    /// Protocolo 1.14: a mão vai a um lugar do corpo e aperta o lateral.
    At {
        at: [f32; 3],
        hand: Hand,
        hold: bool,
        pull: bool,
    },
}

/// Protocolo 1.14: as regras dos projetos e o gesto padrão, que também é uma regra.
#[derive(Debug)]
pub(crate) struct VrRulesPlayer {
    slot: Slot,
    follow: Follow,
    reader: Reader,
    default: Rules,
    default_reader: Reader,
    armed: bool,
}

impl VrRulesPlayer {
    pub fn new() -> Self {
        let draw = RuleSpec {
            name: DEFAULT_GESTURE.into(),
            place: "hip".into(),
            ..Default::default()
        };
        VrRulesPlayer {
            slot: Slot::default(),
            follow: Follow::default(),
            reader: Reader::new(),
            default: Rules::build(&Default::default(), &[(0, draw)])
                .expect("o gesto padrão é uma regra boa"),
            default_reader: Reader::new(),
            armed: false,
        }
    }

    /// As ações do jogo e os eventos de projeto deste quadro.
    fn step(&mut self, sample: &Sample) -> (Vec<Action>, Vec<(String, u32, Hand)>) {
        let hand = |h: &HandSample| {
            let mut buttons = [0.0; 3];
            buttons[Button::Grip as usize] = h.grip;
            buttons[Button::Trigger as usize] = h.trigger;
            HandFrame {
                pose: h.pose,
                buttons,
            }
        };
        let frame = Frame {
            time_s: sample.time_s,
            // O jogo simulado não tem menu nem veículo.
            playing: true,
            head: sample.head,
            hands: [hand(&sample.left), hand(&sample.right)],
        };
        let rules = self.follow.get(&self.slot);
        let (mut actions, mut events) = (Vec::new(), Vec::new());
        let mut run = |rule: usize, hand: Hand| {
            let rule = rules.rule(rule);
            match rule.action {
                Action::Project => events.push((rule.name.clone(), rule.owner, hand)),
                action => actions.push(action),
            }
        };
        let out = self
            .reader
            .step(rules, &frame, &Fit::default(), |f| run(f.rule, f.hand));
        let mut drew = false;
        self.default_reader
            .step(&self.default, &frame, &Fit::default(), |f| {
                // O botão que uma regra pegou não é do gesto padrão.
                if out.taken[usize::from(f.hand == Hand::Right)] == 0 {
                    match rules.gesture(0) {
                        Some(rule) => run(rule, f.hand),
                        None => drew = true,
                    }
                }
            });
        if drew {
            actions.push(Action::Game(0));
        }
        (actions, events)
    }
}

#[derive(Debug, Clone)]
pub(crate) struct VrPlayer {
    active: bool,
    failure: String,
    now_ms: i64,
    playing: Option<(Playing, i64)>,
    recognizer: Recognizer,
    /// O último quadro ainda não mandado.
    frame: Option<VrFrame>,
}

impl VrPlayer {
    pub fn new() -> Self {
        VrPlayer {
            active: true,
            failure: String::new(),
            now_ms: 0,
            playing: None,
            recognizer: Recognizer::new(),
            frame: None,
        }
    }

    fn sample(&mut self) -> (Sample, Option<(&'static str, Hand)>) {
        let time_s = self.now_ms as f64 / 1000.0;
        match self.playing.clone() {
            Some((Playing::Gesture(g, hand), start)) => {
                let at_s = (self.now_ms - start) as f64 / 1000.0;
                if at_s < motion::GESTURE_S {
                    return (motion::gesture(g, hand, at_s, time_s), None);
                }
                self.playing = None;
            }
            Some((Playing::Press(button, hand), start)) => {
                if self.now_ms - start < PRESS_MS {
                    return (motion::rest(time_s), Some((button, hand)));
                }
                self.playing = None;
            }
            Some((
                Playing::At {
                    at,
                    hand,
                    hold,
                    pull,
                },
                start,
            )) => {
                let t = self.now_ms - start - REACH_MS;
                let long = if hold { HOLD_MS } else { PRESS_MS };
                if t < long + REACH_MS {
                    let grip = if (0..long).contains(&t) { 1.0 } else { 0.0 };
                    let [x, y, mut z] = at;
                    if pull && t > 0 {
                        z += 0.5 * (t as f32 / long as f32).min(1.0);
                    }
                    let mut sample = motion::rest(time_s);
                    let moved = motion::hand(
                        hand,
                        [x, y, z],
                        [0.0, -1.0, 0.1],
                        [0.0, 0.0, 1.0],
                        grip,
                        0.0,
                    );
                    match hand {
                        Hand::Left => sample.left = moved,
                        Hand::Right => sample.right = moved,
                    }
                    return (sample, None);
                }
                self.playing = None;
            }
            None => {}
        }
        (motion::rest(time_s), None)
    }
}

fn hand_of(frame: &VrFrame, hand: Hand) -> Option<&VrHandState> {
    match hand {
        Hand::Left => frame.left.as_ref(),
        Hand::Right => frame.right.as_ref(),
    }
}

impl MockWorld {
    pub(crate) fn tick_vr(&mut self, dt_ms: i64) {
        if !self.vr.active {
            return;
        }
        let end = self.vr.now_ms + dt_ms;
        while self.vr.now_ms < end {
            self.vr.now_ms = (self.vr.now_ms + STEP_MS).min(end);
            let (sample, pressed) = self.vr.sample();
            let found = self.vr.recognizer.update(&sample);
            let (actions, events) = self.vr_rules.step(&sample);
            for action in actions {
                self.vr_action(action);
            }
            let quiet = found.is_empty() && events.is_empty();
            if quiet && self.vr.now_ms < end {
                continue;
            }
            let frame = self.vr_frame(&sample, pressed);
            for r in found {
                self.push_gesture(r, &frame);
            }
            for (rule, owner, hand) in events {
                let d = data([
                    ("rule", Value::from(rule)),
                    ("owner", Value::from(i64::from(owner))),
                ]);
                self.push_hand_event(mb_vr_rules::EVENT, None, d, hand, &frame);
            }
            self.vr.frame = Some(frame);
        }
    }

    /// O quadro a publicar: um por tick com o VR ligado, um só ao desligar.
    pub(crate) fn take_vr_frame(&mut self) -> Option<VrFrame> {
        self.vr.frame.take()
    }

    fn vr_status(&self) -> VrStatus {
        VrStatus {
            active: self.vr.active,
            runtime: "mock".into(),
            headset: "headset simulado".into(),
            refresh_hz: HZ,
            posture: VrPosture::Standing as i32,
            failure: self.vr.failure.clone(),
        }
    }

    fn vr_frame(&self, s: &Sample, pressed: Option<(&str, Hand)>) -> VrFrame {
        let hand = |hand: Hand, h: &HandSample| {
            let is = |b: &str| pressed == Some((b, hand));
            VrHandState {
                pose: h.pose.map(|p| self.vr_pose(&p)),
                aim: h.aim.map(|p| self.vr_pose(&p)),
                input: Some(VrInput {
                    trigger: if is("trigger") { 1.0 } else { h.trigger },
                    grip: if is("grip") { 1.0 } else { h.grip },
                    primary: is("primary"),
                    secondary: is("secondary"),
                    stick_click: is("stick_click"),
                    menu: is("menu"),
                    ..Default::default()
                }),
                holding: h.holding,
            }
        };
        VrFrame {
            captured_us: 0, // quem publica carimba
            status: Some(self.vr_status()),
            head: s.head.map(|p| self.vr_pose(&p)),
            left: Some(hand(Hand::Left, &s.left)),
            right: Some(VrHandState {
                holding: self.vr_rules.armed,
                ..hand(Hand::Right, &s.right)
            }),
        }
    }

    /// Do espaço do VR para o do mundo: a pessoa está onde o jogador está, virada para onde ele olha.
    fn vr_pose(&self, p: &Pose) -> VrPose {
        let [x, y, z] = p.position.map(f64::from);
        let [qx, qy, qz, qw] = p.rotation;
        let mut out = VrPose {
            tracked: true,
            position: Some(Vec3::new(x, y, z)),
            rotation: Some(VrRotation {
                x: qx,
                y: qy,
                z: qz,
                w: qw,
            }),
            ..Default::default()
        };
        if let Some(player) = self.entities.get(PLAYER_ID) {
            let f = look_vector(player.yaw, 0.0);
            // Direita de quem olha para `f` neste mundo (yaw 0 = +Z, direita = -X).
            let turn = |x: f64, y: f64, z: f64| Vec3::new(-f.z * x - f.x * z, y, f.x * x - f.z * z);
            let at = turn(x, y, z);
            out.world_position = Some(Vec3::new(
                player.pos.x + at.x,
                player.pos.y + at.y,
                player.pos.z + at.z,
            ));
            // -Z girado pelo quaternion.
            let (qx, qy, qz, qw) = (f64::from(qx), f64::from(qy), f64::from(qz), f64::from(qw));
            out.world_forward = Some(turn(
                -2.0 * (qx * qz + qw * qy),
                -2.0 * (qy * qz - qw * qx),
                2.0 * (qx * qx + qy * qy) - 1.0,
            ));
        }
        out
    }

    fn push_gesture(&mut self, r: Recognized, frame: &VrFrame) {
        let d = data([("gesture", Value::from(r.gesture.name()))]);
        let aim = hand_of(frame, r.hand).and_then(|h| h.aim.as_ref());
        let target = aim
            .filter(|_| r.gesture == Gesture::Point)
            .and_then(|a| self.pointed_at(a.world_position.as_ref()?, a.world_forward.as_ref()?));
        self.push_hand_event("vr.gesture", target, d, r.hand, frame);
    }

    /// Um evento da mão: `d`, mais `hand`, `position` e `direction`.
    fn push_hand_event(
        &mut self,
        kind: &str,
        target: Option<String>,
        mut d: HashMap<String, Value>,
        hand: Hand,
        frame: &VrFrame,
    ) {
        d.insert("hand".into(), Value::from(hand.name()));
        let aim = hand_of(frame, hand).and_then(|h| h.aim.as_ref());
        if let Some((at, dir)) = aim.and_then(|a| Some((a.world_position?, a.world_forward?))) {
            d.insert("position".into(), Value::from(at));
            d.insert("direction".into(), Value::from(dir));
        }
        self.push_event(kind, Some(PLAYER_ID), target.as_deref(), d, None);
    }

    fn vr_action(&mut self, action: Action) {
        let Action::Game(index) = action else { return };
        if ACTIONS[index] == DRAW {
            self.vr_rules.armed = !self.vr_rules.armed;
        } else {
            // No ar, o pulo não sai; não há a quem avisar.
            let _ = self.cmd_jump(JumpRequest::default());
        }
    }

    /// Protocolo 1.14: a tabela inteira dos projetos. Vazia = o gesto padrão.
    pub(crate) fn cmd_vr_rules(&mut self, r: VrRulesTable) -> Result<CommandResult, CommandResult> {
        let declared = Capability {
            params: rules_params(),
            ..Default::default()
        };
        let rules = table(&r)
            .and_then(|t| Rules::build(&catalog(&declared), &t))
            .map_err(|why| fail(ResultCode::InvalidArgument, &why))?;
        self.vr_rules.slot.set(rules);
        Ok(ok_reply("regras de gestos aceitas", HashMap::new(), None))
    }

    /// Quem está mais perto da linha do dedo (até uns 15 graus).
    fn pointed_at(&self, at: &Vec3, dir: &Vec3) -> Option<String> {
        self.entities
            .values()
            .filter(|e| e.id != PLAYER_ID && e.alive)
            .filter_map(|e| {
                let to = e.eye();
                let d = [to.x - at.x, to.y - at.y, to.z - at.z];
                let len = d.iter().map(|v| v * v).sum::<f64>().sqrt();
                let cos = (d[0] * dir.x + d[1] * dir.y + d[2] * dir.z) / len.max(1e-6);
                (len <= POINT_RANGE_M && cos > 0.966).then_some((cos, &e.id))
            })
            .max_by(|a, b| a.0.total_cmp(&b.0))
            .map(|(_, id)| id.clone())
    }

    pub(crate) fn cmd_vr_haptics(
        &mut self,
        r: VrHapticsRequest,
    ) -> Result<CommandResult, CommandResult> {
        let hand = match r.hand() {
            VrHand::Left => "left",
            VrHand::Right => "right",
            VrHand::Both => "both",
            VrHand::Unspecified => {
                return Err(fail(ResultCode::InvalidArgument, "vr_haptics sem `hand`"));
            }
        };
        let d = data([
            ("hand", Value::from(hand)),
            ("strength", Value::from(f64::from(r.strength))),
            ("duration_ms", Value::from(i64::from(r.duration_ms))),
        ]);
        Ok(ok_reply("vibração simulada", d, None))
    }

    /// `/mb vr ...` (sem o `vr`). Devolve o que fez e os dados da resposta.
    pub(crate) fn vr_command(
        &mut self,
        rest: &str,
    ) -> Result<(String, HashMap<String, Value>), CommandResult> {
        let usage = || {
            fail(
                ResultCode::InvalidArgument,
                "/mb vr <point|wave|beckon|stop|offer|grab> [left|right], /mb vr press <botão> [left|right], /mb vr at <lugar> [left|right] [press|hold|move], /mb vr on, /mb vr off [motivo]",
            )
        };
        let mut words = rest.split_whitespace();
        let what = words.next().ok_or_else(usage)?;
        match what {
            "on" => {
                self.vr = VrPlayer {
                    now_ms: self.vr.now_ms,
                    ..VrPlayer::new()
                };
                return Ok(("VR ligado".into(), HashMap::new()));
            }
            "off" => {
                self.vr.active = false;
                self.vr.failure = rest
                    .strip_prefix("off")
                    .unwrap_or_default()
                    .trim()
                    .to_string();
                self.vr.playing = None;
                self.vr.frame = Some(VrFrame {
                    status: Some(self.vr_status()),
                    ..Default::default()
                });
                return Ok(("VR desligado".into(), HashMap::new()));
            }
            _ => {}
        }
        if !self.vr.active {
            return Err(fail(
                ResultCode::Unavailable,
                "o VR simulado está desligado (/mb vr on)",
            ));
        }
        let button = if what == "press" {
            let name = words.next().ok_or_else(usage)?;
            Some(BUTTONS.into_iter().find(|b| *b == name).ok_or_else(usage)?)
        } else {
            None
        };
        let place = if what == "at" {
            let name = words.next().ok_or_else(usage)?;
            let place = PLACES.iter().find(|(n, _)| *n == name);
            Some(
                place
                    .ok_or_else(|| fail(ResultCode::InvalidArgument, "lugar desconhecido"))?
                    .1
                    .at,
            )
        } else {
            None
        };
        let hand = match words.next() {
            None | Some("right") => Hand::Right,
            Some("left") => Hand::Left,
            Some(_) => return Err(usage()),
        };
        let playing = match (button, place) {
            (Some(button), _) => Playing::Press(button, hand),
            (_, Some(at)) => {
                let how = words.next().unwrap_or("press");
                if !["press", "hold", "move"].contains(&how) {
                    return Err(usage());
                }
                Playing::At {
                    at,
                    hand,
                    hold: how == "hold",
                    pull: how == "move",
                }
            }
            _ => Playing::Gesture(Gesture::from_name(what).ok_or_else(usage)?, hand),
        };
        self.vr.playing = Some((playing, self.vr.now_ms));
        Ok((format!("VR {rest}"), data([("hand", hand.name())])))
    }
}
