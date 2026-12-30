//! As mãos do usuário para o jogo, e a vibração do jogo para as mãos.
//!
//! ```text
//! thread de VR: VrSession ─► HeadTracker ─► HANDS  ─► threads do jogo
//!               vibração  ◄─ RumbleOut   ◄─ RUMBLE ◄─ threads do jogo
//! ```
//!
//! Como em [`crate::head`]: o jogo só lê o último valor, sem esperar, alocar ou pegar trava.

use std::sync::OnceLock;
use std::sync::atomic::{AtomicBool, AtomicU32, AtomicU64, Ordering::*};
use std::time::{Duration, Instant};

use crate::coords::EngineAxes;
use crate::head::{Latest, now, pose_from, pose_to};
use crate::math::{Pose, Quat, Vec3};
use crate::runtime::{Grip, Hand, HandInput, InputState, Touches, Vibration};
use crate::session::VrSession;

/// As mãos deste processo.
pub static HANDS: HandsSlot = HandsSlot::new();

/// A vibração pedida neste processo.
pub static RUMBLE: Rumble = Rumble::new();

/// Onde a câmera deste jogo está.
pub static WORLD: WorldSlot = WorldSlot::new();

/// A câmera do jogo num quadro e a cabeça que ela mostra: com as duas, uma mão ganha lugar no mundo do jogo.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct WorldView {
    /// A câmera já com a cabeça, nos eixos e unidades do jogo.
    pub camera: Pose,
    /// Para onde o jogo apontaria sem a cabeça, nos eixos dele.
    pub aim: Quat,
    /// A cabeça que entrou nesta câmera, como no [`crate::head::HeadSlot`].
    pub head: Pose,
}

impl WorldView {
    /// Um ponto do mundo no espaço do headset: o contrário de [`Self::place`].
    pub fn seen(&self, point: Vec3, axes: &EngineAxes) -> Vec3 {
        let back = self.camera.rotation.conjugate();
        let local = back.rotate(point - self.camera.position);
        self.head.transform_point(axes.point_from_engine(local))
    }

    /// Uma pose do [`HandsSlot`] no mundo do jogo: fica diante da câmera exatamente como está diante dos olhos.
    pub fn place(&self, pose: Pose, axes: &EngineAxes) -> Pose {
        let seen = self.head.inverse() * pose;
        Pose::new(
            self.camera.position
                + self
                    .camera
                    .rotation
                    .rotate(axes.point_to_engine(seen.position)),
            (self.camera.rotation * axes.rotation_to_engine(seen.rotation)).normalized(),
        )
    }
}

/// A última [`WorldView`]. Um escritor e quantos leitores quiser.
#[derive(Debug)]
pub struct WorldSlot(Latest<18>);

impl Default for WorldSlot {
    fn default() -> Self {
        Self::new()
    }
}

impl WorldSlot {
    pub const fn new() -> Self {
        Self(Latest::new())
    }

    /// `None` = neste quadro a câmera não segue a cabeça.
    pub fn publish(&self, view: Option<WorldView>) {
        self.0.publish(view.map(|view| {
            let mut v = [0.0; 18];
            v[..7].copy_from_slice(&pose_to(view.camera));
            v[7..14].copy_from_slice(&pose_to(view.head));
            let q = view.aim;
            v[14..].copy_from_slice(&[q.x, q.y, q.z, q.w]);
            v
        }));
    }

    /// A câmera, se for recente. Não espera nem aloca.
    pub fn read(&self) -> Option<WorldView> {
        let v = self.0.read()?;
        Some(WorldView {
            camera: pose_from(std::array::from_fn(|i| v[i])),
            head: pose_from(std::array::from_fn(|i| v[7 + i])),
            aim: Quat::new(v[14], v[15], v[16], v[17]).normalized(),
        })
    }
}

/// Números de cada mão.
const EACH: usize = 27;
const ALL: usize = EACH * 2;

/// O último [`InputState`], com as poses contadas a partir da posição neutra, como em [`crate::head::HeadSlot`]. Um
/// escritor e quantos leitores quiser.
#[derive(Debug)]
pub struct HandsSlot(Latest<ALL>);

impl Default for HandsSlot {
    fn default() -> Self {
        Self::new()
    }
}

impl HandsSlot {
    pub const fn new() -> Self {
        Self(Latest::new())
    }

    /// `None` = sem sessão.
    pub fn publish(&self, input: Option<InputState>) {
        self.0.publish(input.map(|input| {
            let mut v = [0.0; ALL];
            for (to, hand) in v.as_chunks_mut::<EACH>().0.iter_mut().zip(&input.hands) {
                *to = hand_to(hand);
            }
            v
        }));
    }

    /// As mãos, se forem recentes. Não espera nem aloca.
    pub fn read(&self) -> Option<InputState> {
        let v = self.0.read()?;
        let hands = [0, EACH].map(|i| hand_from(&std::array::from_fn(|n| v[i + n])));
        Some(InputState { hands })
    }
}

const GRIP: u32 = 1 << 0;
const AIM: u32 = 1 << 1;

fn hand_to(h: &HandInput) -> [f32; EACH] {
    let mut v = [0.0; EACH];
    let t = h.touch;
    let flags = [
        h.grip.is_some(),
        h.aim.is_some(),
        h.stick_click,
        h.primary,
        h.secondary,
        h.menu,
        t.trigger,
        t.stick,
        t.thumbrest,
        t.primary,
        t.secondary,
        h.grip.is_some_and(|g| g.velocity.is_some()),
        h.grip.is_some_and(|g| g.angular_velocity.is_some()),
        h.menu_taken,
    ];
    // Cabe exato num f32: são 14 bits.
    v[0] = (0..)
        .zip(flags)
        .map(|(i, on)| u32::from(on) << i)
        .sum::<u32>() as f32;
    v[1..5].copy_from_slice(&[h.trigger, h.squeeze, h.stick[0], h.stick[1]]);
    if let Some(g) = h.grip {
        v[5..12].copy_from_slice(&pose_to(g.pose));
        let (s, w) = (
            g.velocity.unwrap_or(Vec3::ZERO),
            g.angular_velocity.unwrap_or(Vec3::ZERO),
        );
        v[12..18].copy_from_slice(&[s.x, s.y, s.z, w.x, w.y, w.z]);
    }
    if let Some(aim) = h.aim {
        v[18..25].copy_from_slice(&pose_to(aim));
    }
    v
}

fn hand_from(v: &[f32; EACH]) -> HandInput {
    let flags = v[0] as u32;
    let on = |i: u32| flags & (1 << i) != 0;
    let pose = |at: usize| pose_from(std::array::from_fn(|i| v[at + i]));
    let vector = |at: usize| Vec3::new(v[at], v[at + 1], v[at + 2]);
    HandInput {
        grip: (flags & GRIP != 0).then(|| Grip {
            pose: pose(5),
            velocity: on(11).then(|| vector(12)),
            angular_velocity: on(12).then(|| vector(15)),
        }),
        aim: (flags & AIM != 0).then(|| pose(18)),
        trigger: v[1],
        squeeze: v[2],
        stick: [v[3], v[4]],
        stick_click: on(2),
        primary: on(3),
        secondary: on(4),
        menu: on(5),
        menu_taken: on(13),
        touch: Touches {
            trigger: on(6),
            stick: on(7),
            thumbrest: on(8),
            primary: on(9),
            secondary: on(10),
        },
    }
}

/// As poses descem `height`: do espaço da sessão para a partir da posição neutra.
pub(crate) fn from_neutral(mut input: InputState, height: f32) -> InputState {
    let down = |p: &mut Pose| p.position.y -= height;
    for hand in &mut input.hands {
        hand.grip.iter_mut().for_each(|g| down(&mut g.pose));
        hand.aim.iter_mut().for_each(down);
    }
    input
}

/// A vibração que o jogo quer, por mão. Dura até mudar, como num controle comum.
#[derive(Debug, Default)]
pub struct Rumble {
    /// Força contínua.
    steady: [AtomicU32; 2],
    /// Toque curto por cima: força, e até quando (ns de [`now`]).
    pulse: [AtomicU32; 2],
    until: [AtomicU64; 2],
}

impl Rumble {
    pub const fn new() -> Self {
        Self {
            steady: [const { AtomicU32::new(0) }; 2],
            pulse: [const { AtomicU32::new(0) }; 2],
            until: [const { AtomicU64::new(0) }; 2],
        }
    }

    /// Força contínua de cada mão, de 0 a 1. Zero para.
    pub fn set(&self, strength: [f32; 2]) {
        for (to, s) in self.steady.iter().zip(strength) {
            to.store(sane(s).to_bits(), Relaxed);
        }
    }

    /// Um toque curto numa mão só, sem mexer na força contínua.
    pub fn pulse(&self, hand: Hand, strength: f32, duration: Duration) {
        let i = hand.index();
        self.pulse[i].store(sane(strength).to_bits(), Relaxed);
        self.until[i].store(now() + duration.as_nanos() as u64, Release);
    }

    /// Para tudo.
    pub fn clear(&self) {
        self.set([0.0; 2]);
        self.until.iter().for_each(|u| u.store(0, Release));
    }

    /// A força de agora em cada mão.
    pub fn read(&self) -> [f32; 2] {
        let now = now();
        std::array::from_fn(|i| {
            let steady = f32::from_bits(self.steady[i].load(Relaxed));
            if self.until[i].load(Acquire) > now {
                steady.max(f32::from_bits(self.pulse[i].load(Relaxed)))
            } else {
                steady
            }
        })
    }
}

fn sane(strength: f32) -> f32 {
    if strength.is_finite() {
        strength.clamp(0.0, 1.0)
    } else {
        0.0
    }
}

/// Cada pedido ao headset dura isto; o seguinte chega antes de ele acabar. Se a sessão travar, a vibração para sozinha.
const LASTS: Duration = Duration::from_millis(100);
const RENEW: Duration = Duration::from_millis(50);

/// Leva um [`Rumble`] para os controles. Um por sessão.
#[derive(Debug)]
pub struct RumbleOut<'a> {
    from: &'a Rumble,
    sent: [(f32, Option<Instant>); 2],
}

impl<'a> RumbleOut<'a> {
    pub fn new(from: &'a Rumble) -> Self {
        Self {
            from,
            sent: [(0.0, None); 2],
        }
    }

    /// Chame a cada quadro. Só fala com o headset quando algo muda ou o último pedido está para acabar. Uma falha aqui
    /// não importa: se a sessão acabou, o próximo quadro avisa.
    pub fn update(&mut self, session: &mut VrSession) {
        for hand in Hand::BOTH {
            let strength = self.from.read()[hand.index()];
            let (last, at) = &mut self.sent[hand.index()];
            if strength == *last && (strength == 0.0 || at.is_some_and(|a| a.elapsed() < RENEW)) {
                continue;
            }
            let _ = if strength > 0.0 {
                session.vibrate(
                    hand,
                    Vibration {
                        strength,
                        duration_ns: Some(LASTS.as_nanos() as i64),
                        frequency: None,
                    },
                )
            } else {
                session.stop_vibration(hand)
            };
            (*last, *at) = (strength, Some(Instant::now()));
        }
    }
}

/// Que mãos estão ocupadas: firmam a arma, seguram um pente, uma granada ou uma peça, ou o jogo as comanda. Quem sabe marca a cada
/// passo; vale ainda por um instante, porque entre um passo da recarga e outro a mão fica vazia.
#[derive(Debug, Default)]
pub struct Full([AtomicU64; 2]);

pub static FULL: Full = Full::new();

/// O painel da palma está aberto, ou pedido: essa mão mostra a palma, e não segura uma arma que passe perto. O botão que o abre não chega
/// ao jogo; por isso é aqui que se sabe.
pub static PALM: AtomicBool = AtomicBool::new(false);
/// Quanto a mão continua ocupada depois da última marca, em ms.
const EMPTIED: u64 = 500;

impl Full {
    pub const fn new() -> Self {
        Self([const { AtomicU64::new(0) }; 2])
    }

    /// Esquerda, direita. `false` não desmarca: outra parte pode saber mais.
    pub fn mark(&self, hands: [bool; 2]) {
        self.mark_at(clock(), hands);
    }

    pub fn has(&self, hand: Hand) -> bool {
        self.has_at(clock(), hand)
    }

    fn mark_at(&self, now: u64, hands: [bool; 2]) {
        for (at, full) in self.0.iter().zip(hands) {
            if full {
                at.store(now, Relaxed);
            }
        }
    }

    fn has_at(&self, now: u64, hand: Hand) -> bool {
        let at = self.0[hand.index()].load(Relaxed);
        at != 0 && now.saturating_sub(at) < EMPTIED
    }
}

/// Em ms, nunca 0.
fn clock() -> u64 {
    static START: OnceLock<Instant> = OnceLock::new();
    START.get_or_init(Instant::now).elapsed().as_millis() as u64 + 1
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::SessionConfig;
    use crate::fake::FakeRuntime;
    use crate::runtime::SessionState;

    fn hand(seed: f32) -> HandInput {
        let pose = |s: f32| Pose::new(Vec3::new(s, s + 1.0, -s), Quat::from_yaw(s).normalized());
        HandInput {
            grip: Some(Grip {
                pose: pose(seed),
                velocity: Some(Vec3::new(seed, 2.0, 3.0)),
                angular_velocity: None,
            }),
            aim: Some(pose(seed * 0.5)),
            trigger: 0.25,
            squeeze: 0.75,
            stick: [-0.5, 1.0],
            stick_click: true,
            primary: false,
            secondary: true,
            menu: false,
            menu_taken: false,
            touch: Touches {
                trigger: true,
                stick: false,
                thumbrest: true,
                primary: false,
                secondary: true,
            },
        }
    }

    fn near(a: Pose, b: Pose) -> bool {
        (a.position - b.position).length() < 1e-5
            && (a.rotation.conjugate() * b.rotation).w.abs() > 1.0 - 1e-5
    }

    #[test]
    fn everything_goes_through_the_slot() {
        let slot = HandsSlot::new();
        assert_eq!(slot.read(), None);
        let mut sent = InputState {
            hands: [hand(0.3), hand(-0.6)],
        };
        sent.hands[1].aim = None;
        sent.hands[0].menu_taken = true;
        slot.publish(Some(sent));
        let got = slot.read().unwrap();
        for (a, b) in got.hands.iter().zip(&sent.hands) {
            assert!(near(a.grip.unwrap().pose, b.grip.unwrap().pose));
            assert_eq!(a.grip.unwrap().velocity, b.grip.unwrap().velocity);
            let plain = |h: &HandInput| HandInput {
                grip: None,
                aim: None,
                ..*h
            };
            assert_eq!(plain(a), plain(b));
        }
        assert!(near(got.hands[0].aim.unwrap(), sent.hands[0].aim.unwrap()));
        assert_eq!(got.hands[1].aim, None);
        slot.publish(None);
        assert_eq!(slot.read(), None);
    }

    #[test]
    fn standing_hands_are_counted_from_the_neutral_head() {
        let input = InputState {
            hands: [hand(0.0), HandInput::default()],
        };
        let low = from_neutral(input, 1.7);
        assert!((low.hands[0].grip.unwrap().pose.position.y + 0.7).abs() < 1e-6);
        assert!((low.hands[0].aim.unwrap().position.y + 0.7).abs() < 1e-6);
        assert_eq!(low.hands[1], HandInput::default());
    }

    #[test]
    fn a_hand_is_in_the_world_where_the_eyes_see_it() {
        // Z para cima, +Y para a frente, em metros; a câmera do jogo olha para +X.
        let axes = EngineAxes::new(
            Vec3::new(1.0, 0.0, 0.0),
            Vec3::new(0.0, 0.0, 1.0),
            Vec3::new(0.0, 1.0, 0.0),
            1.0,
        )
        .unwrap();
        let game = Quat::from_axis_angle(Vec3::new(0.0, 0.0, 1.0), -std::f32::consts::FRAC_PI_2);
        let head = Pose::new(Vec3::new(0.1, 0.05, 0.0), Quat::from_yaw(0.6));
        let follow = crate::head::follow(game, head, &axes);
        let start = Vec3::new(500.0, -200.0, 30.0);
        let slot = WorldSlot::new();
        slot.publish(Some(WorldView {
            camera: Pose::new(start + follow.offset, follow.rotation),
            aim: game,
            head,
        }));
        let view = slot.read().unwrap();
        // Meio metro à frente e 20 cm à direita da posição neutra, apontando 90° para a esquerda.
        let hand = Pose::new(
            Vec3::new(0.2, 0.0, -0.5),
            Quat::from_yaw(std::f32::consts::FRAC_PI_2),
        );
        let at = view.place(hand, &axes);
        assert!((at.position - (start + Vec3::new(0.5, -0.2, 0.0))).length() < 1e-3);
        let front = at.rotation.rotate(Vec3::new(0.0, 1.0, 0.0));
        assert!(
            (front - Vec3::new(0.0, 1.0, 0.0)).length() < 1e-3,
            "{front:?}"
        );
    }

    #[test]
    fn a_pulse_sits_on_top_and_ends_alone() {
        let r = Rumble::new();
        r.set([0.2, f32::NAN]);
        assert_eq!(r.read(), [0.2, 0.0]);
        r.pulse(Hand::Left, 5.0, Duration::from_millis(20));
        assert_eq!(r.read(), [1.0, 0.0]);
        std::thread::sleep(Duration::from_millis(30));
        assert_eq!(r.read(), [0.2, 0.0]);
        r.clear();
        assert_eq!(r.read(), [0.0, 0.0]);
    }

    #[test]
    fn the_headset_is_asked_only_when_needed() {
        let mut fake = FakeRuntime::default();
        let mut session = VrSession::open(&mut fake, SessionConfig::default()).unwrap();
        for state in [
            SessionState::Ready,
            SessionState::Synchronized,
            SessionState::Visible,
            SessionState::Focused,
        ] {
            fake.push_state(state);
        }
        while session.phase() != crate::Phase::Focused {
            if session.begin_frame().unwrap().is_some() {
                session.end_frame(&[]).unwrap();
            }
        }
        let (rumble, count) = (Rumble::new(), || fake.state().vibrations.len());
        let mut out = RumbleOut::new(&rumble);
        out.update(&mut session);
        assert_eq!(count(), 0);
        rumble.set([0.0, 0.5]);
        (0..5).for_each(|_| out.update(&mut session));
        assert_eq!(count(), 1);
        std::thread::sleep(RENEW);
        out.update(&mut session);
        assert_eq!(count(), 2);
    }

    #[test]
    fn do_mundo_para_o_headset_e_de_volta() {
        let axes = EngineAxes::Z_UP;
        let view = WorldView {
            camera: Pose::new(
                Vec3::new(-1400.0, 1200.0, 30.0),
                Quat::from_axis_angle(Vec3::new(0.0, 0.0, 1.0), 0.7),
            ),
            aim: Quat::default(),
            head: Pose::new(Vec3::new(0.1, 1.6, -0.2), Quat::from_yaw(0.4)),
        };
        let p = Vec3::new(0.05, 1.5, -0.4);
        let world = view.place(Pose::new(p, Quat::default()), &axes).position;
        assert!((view.seen(world, &axes) - p).length() < 1e-3);
    }

    #[test]
    fn a_hand_stays_full_for_a_moment() {
        let full = Full::new();
        assert!(!full.has_at(1, Hand::Left));
        full.mark_at(1000, [true, false]);
        full.mark_at(1100, [false, false]);
        assert!(full.has_at(1450, Hand::Left) && !full.has_at(1450, Hand::Right));
        assert!(!full.has_at(1500, Hand::Left));
    }
}
