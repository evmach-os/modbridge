//! Protocolo 1.13: o quadro de VR que o jogo publica (CONTRACTS §27).
//!
//! Todo quadro vai para a memória compartilhada. Pelo bridge vão até 30 por segundo, mais os que mudam um botão ou o
//! estado do VR, para nenhum aperto se perder.

use std::collections::HashMap;
use std::time::{Duration, Instant};

use mb_gesture::{HandSample, Pose, Recognized, Recognizer, Sample};

use crate::link::string_value;
use crate::state_shm::VrPublisher;
use crate::v1::{EntityRef, Event, Value, VrFrame, VrHandState, VrPose, value};

/// 90 Hz viram 30 por segundo; 72 Hz viram 24.
const SEND_EVERY: Duration = Duration::from_millis(30);
pub const GESTURE_EVENT: &str = "vr.gesture";

pub(crate) struct VrOut {
    pub publisher: VrPublisher,
    pub last: Option<VrFrame>,
    sent_at: Option<Instant>,
    sent_key: Option<Key>,
    /// Reconhecedor e o jogador que vai no evento.
    gestures: Option<(Recognizer, String)>,
}

/// O que não pode esperar o próximo envio.
#[derive(PartialEq, Clone)]
struct Key {
    active: bool,
    failure: String,
    tracked: [bool; 3],
    buttons: [[bool; 7]; 2],
}

impl VrOut {
    pub fn new(publisher: VrPublisher) -> Self {
        VrOut {
            publisher,
            last: None,
            sent_at: None,
            sent_key: None,
            gestures: None,
        }
    }

    pub fn set_gestures(&mut self, player_id: Option<&str>) {
        self.gestures = player_id.map(|id| (Recognizer::new(), id.to_string()));
    }

    /// Este quadro vai pelo bridge agora?
    pub fn due(&mut self, frame: &VrFrame) -> bool {
        let key = key(frame);
        let now = Instant::now();
        if self.sent_key.as_ref() == Some(&key)
            && self.sent_at.is_some_and(|at| now - at < SEND_EVERY)
        {
            return false;
        }
        self.sent_at = Some(now);
        self.sent_key = Some(key);
        true
    }

    /// Os eventos `vr.gesture` deste quadro.
    pub fn gestures(&mut self, frame: &VrFrame) -> Vec<Event> {
        let Some((recognizer, player)) = &mut self.gestures else {
            return Vec::new();
        };
        if !frame.status.as_ref().is_some_and(|s| s.active) {
            *recognizer = Recognizer::new();
            return Vec::new();
        }
        recognizer
            .update(&sample(frame))
            .into_iter()
            .map(|r| gesture_event(r, frame, player))
            .collect()
    }
}

fn key(f: &VrFrame) -> Key {
    let tracked = |p: Option<&VrPose>| p.is_some_and(|p| p.tracked);
    let buttons = |h: &Option<VrHandState>| {
        let i = h.as_ref().and_then(|h| h.input).unwrap_or_default();
        [
            i.trigger > 0.5,
            i.grip > 0.5,
            i.stick_click,
            i.primary,
            i.secondary,
            i.menu,
            h.as_ref().is_some_and(|h| h.holding),
        ]
    };
    Key {
        active: f.status.as_ref().is_some_and(|s| s.active),
        failure: f
            .status
            .as_ref()
            .map(|s| s.failure.clone())
            .unwrap_or_default(),
        tracked: [
            tracked(f.head.as_ref()),
            tracked(f.left.as_ref().and_then(|h| h.pose.as_ref())),
            tracked(f.right.as_ref().and_then(|h| h.pose.as_ref())),
        ],
        buttons: [buttons(&f.left), buttons(&f.right)],
    }
}

/// O quadro do protocolo na forma do reconhecedor de gestos.
pub fn sample(f: &VrFrame) -> Sample {
    Sample {
        time_s: f.captured_us as f64 / 1e6,
        head: f.head.as_ref().and_then(pose),
        left: f.left.as_ref().map(hand).unwrap_or_default(),
        right: f.right.as_ref().map(hand).unwrap_or_default(),
    }
}

fn pose(p: &VrPose) -> Option<Pose> {
    let (at, q) = (p.position.as_ref()?, p.rotation.as_ref()?);
    p.tracked.then_some(Pose {
        position: [at.x as f32, at.y as f32, at.z as f32],
        rotation: [q.x, q.y, q.z, q.w],
    })
}

fn hand(h: &VrHandState) -> HandSample {
    let input = h.input.unwrap_or_default();
    HandSample {
        pose: h.pose.as_ref().and_then(pose),
        aim: h.aim.as_ref().and_then(pose),
        trigger: input.trigger,
        grip: input.grip,
        holding: h.holding,
    }
}

/// O evento de um gesto. Quem sabe para o que a mão aponta (o jogo) pode preencher `target` antes de mandar.
pub fn gesture_event(r: Recognized, frame: &VrFrame, player_id: &str) -> Event {
    let data = HashMap::from([("gesture".to_string(), string_value(r.gesture.name()))]);
    hand_event(GESTURE_EVENT, data, r.hand, frame, player_id)
}

/// Um evento da mão: `data`, mais `hand`, `position` e `direction`.
pub(crate) fn hand_event(
    kind: &str,
    mut data: HashMap<String, Value>,
    hand: mb_gesture::Hand,
    frame: &VrFrame,
    player_id: &str,
) -> Event {
    data.insert("hand".into(), string_value(hand.name()));
    let hand = if hand == mb_gesture::Hand::Left {
        &frame.left
    } else {
        &frame.right
    };
    if let Some(hand) = hand {
        // O raio quando há; senão, o punho.
        let world = |p: &Option<VrPose>| p.filter(|p| p.tracked && p.world_position.is_some());
        if let Some(p) = world(&hand.aim).or_else(|| world(&hand.pose)) {
            for (name, v) in [
                ("position", p.world_position),
                ("direction", p.world_forward),
            ] {
                if let Some(v) = v {
                    data.insert(
                        name.into(),
                        Value {
                            kind: Some(value::Kind::Vec3Value(v)),
                        },
                    );
                }
            }
        }
    }
    Event {
        r#type: kind.into(),
        timestamp_ms: frame.captured_us / 1000,
        source: (!player_id.is_empty()).then(|| EntityRef {
            id: player_id.to_string(),
            ..Default::default()
        }),
        data,
        ..Default::default()
    }
}
