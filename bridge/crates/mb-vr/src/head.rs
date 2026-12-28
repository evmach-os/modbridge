//! A cabeça do usuário para a câmera de um jogo.
//!
//! ```text
//! thread de VR: VrSession ─► HeadTracker ─┬► HeadSlot ◄─ thread do jogo: follow(câmera, cabeça)
//!                                         └► EyesSlot ◄─ thread do jogo: uma câmera por olho
//! ```
//!
//! O jogo só lê a última pose: não espera, não aloca e não pega trava.

use std::sync::atomic::{AtomicU32, AtomicU64, Ordering::*, fence};
use std::sync::{Mutex, OnceLock, PoisonError};
use std::time::{Duration, Instant};

use crate::body::{Body, BodyFilter, BodyInput, BodySlot, BodySource};
use crate::coords::EngineAxes;
use crate::hands::{self, HandsSlot};
use crate::math::{Fov, Pose, Quat, Vec3};
use crate::origin::{Origin, Posture};
use crate::runtime::{Eye, View};
use crate::session::{Frame, VrSession};

/// Mãos e câmera mais velhas que isto não valem: um botão não pode ficar apertado numa travada.
pub const MAX_AGE: Duration = Duration::from_millis(250);

/// Numa travada, a última cabeça e o último aviso do jogo valem este tempo. Quem para de propósito avisa na hora.
pub const HOLD: Duration = Duration::from_secs(2);

/// O jogo precisa dizer por este tempo que a câmera não segue a cabeça. Um quadro solto não troca a tela.
pub const LEAVES: Duration = Duration::from_millis(60);

/// O lugar por onde a sessão deste processo passa a cabeça para a câmera.
pub static SLOT: HeadSlot = HeadSlot::new();

/// O mesmo para os dois olhos.
pub static EYES: EyesSlot = EyesSlot::new();

/// `N` números sempre lidos juntos: ou todos de uma escrita, ou nada. Um escritor e quantos leitores quiser.
#[derive(Debug)]
pub(crate) struct Latest<const N: usize> {
    /// Ímpar durante a escrita.
    sequence: AtomicU32,
    values: [AtomicU32; N],
    /// Quando foi escrito, em ns desde a primeira escrita, mais 1. Zero = nada.
    at: AtomicU64,
}

pub(crate) fn now() -> u64 {
    static START: OnceLock<Instant> = OnceLock::new();
    START.get_or_init(Instant::now).elapsed().as_nanos() as u64 + 1
}

impl<const N: usize> Latest<N> {
    pub(crate) const fn new() -> Self {
        Self {
            sequence: AtomicU32::new(0),
            values: [const { AtomicU32::new(0) }; N],
            at: AtomicU64::new(0),
        }
    }

    /// Duas threads escrevendo juntas só estragam o valor daquele instante.
    pub(crate) fn publish(&self, values: Option<[f32; N]>) {
        // Ímpar mesmo que outra escrita tenha parado no meio: a conta se acerta sozinha.
        let sequence = self.sequence.load(Relaxed) | 1;
        self.sequence.store(sequence, Relaxed);
        fence(Release);
        for (to, from) in self.values.iter().zip(values.iter().flatten()) {
            to.store(from.to_bits(), Relaxed);
        }
        self.at.store(values.map_or(0, |_| now()), Relaxed);
        self.sequence.store(sequence.wrapping_add(1), Release);
    }

    /// Os números, se forem recentes e finitos.
    pub(crate) fn read(&self) -> Option<[f32; N]> {
        self.read_within(MAX_AGE)
    }

    pub(crate) fn read_within(&self, age: Duration) -> Option<[f32; N]> {
        // Uma escrita leva nanossegundos. Se a thread dela parou no meio, este quadro fica sem pose.
        for _ in 0..64 {
            let sequence = self.sequence.load(Acquire);
            if sequence % 2 == 1 {
                std::hint::spin_loop();
                continue;
            }
            let v =
                std::array::from_fn::<_, N, _>(|i| f32::from_bits(self.values[i].load(Relaxed)));
            let at = self.at.load(Relaxed);
            fence(Acquire);
            if self.sequence.load(Relaxed) != sequence {
                continue;
            }
            let fresh = at != 0 && now().saturating_sub(at) <= age.as_nanos() as u64;
            let finite = v.iter().all(|f| f.is_finite());
            return (fresh && finite).then_some(v);
        }
        None
    }
}

pub(crate) fn pose_to(
    Pose {
        position: p,
        rotation: q,
    }: Pose,
) -> [f32; 7] {
    [p.x, p.y, p.z, q.x, q.y, q.z, q.w]
}

pub(crate) fn pose_from(v: [f32; 7]) -> Pose {
    Pose::new(
        Vec3::new(v[0], v[1], v[2]),
        Quat::new(v[3], v[4], v[5], v[6]).normalized(),
    )
}

/// O último olhar, contado a partir da posição neutra. Um escritor e quantos leitores quiser.
#[derive(Debug)]
pub struct HeadSlot(Latest<7>);

impl Default for HeadSlot {
    fn default() -> Self {
        Self::new()
    }
}

impl HeadSlot {
    pub const fn new() -> Self {
        Self(Latest::new())
    }

    /// Guarda a pose. `None` = sem rastreamento.
    pub fn publish(&self, pose: Option<Pose>) {
        self.0.publish(pose.map(pose_to));
    }

    /// A pose, se houver uma recente.
    pub fn read(&self) -> Option<Pose> {
        self.0.read_within(HOLD).map(pose_from)
    }
}

/// Os dois olhos no mesmo instante, contados a partir da posição neutra.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Eyes {
    /// Pose e campo de visão, na ordem de [`Eye`].
    pub views: [View; 2],
    /// O olho principal: se o jogo só faz a imagem de um, é a deste.
    pub main: Eye,
}

/// Os últimos [`Eyes`]. Um escritor e quantos leitores quiser.
///
/// São os olhos **de verdade**, como o headset os informa. A correção do olhar de [`HeadTracker`] não entra: a imagem
/// de cada olho tem de ser feita e mostrada exatamente com estes números.
#[derive(Debug)]
pub struct EyesSlot(Latest<23>);

impl Default for EyesSlot {
    fn default() -> Self {
        Self::new()
    }
}

impl EyesSlot {
    pub const fn new() -> Self {
        Self(Latest::new())
    }

    /// Guarda os olhos. `None` = sem rastreamento.
    pub fn publish(&self, eyes: Option<Eyes>) {
        self.0.publish(eyes.map(|eyes| {
            let mut v = [0.0; 23];
            v[22] = eyes.main.index() as f32;
            for (to, View { pose, fov }) in v.as_chunks_mut::<11>().0.iter_mut().zip(eyes.views) {
                to[..7].copy_from_slice(&pose_to(pose));
                to[7..].copy_from_slice(&[fov.left, fov.right, fov.up, fov.down]);
            }
            v
        }));
    }

    /// Espera o headset dizer onde estão os olhos.
    pub fn wait(&self, limit: Duration) -> Result<Eyes, String> {
        let start = Instant::now();
        loop {
            if let Some(eyes) = self.read() {
                return Ok(eyes);
            }
            if start.elapsed() > limit {
                return Err("o headset não disse onde estão os olhos".into());
            }
            std::thread::sleep(Duration::from_millis(10));
        }
    }

    /// Os olhos, se forem recentes. Não espera nem aloca.
    pub fn read(&self) -> Option<Eyes> {
        let v = self.0.read_within(HOLD)?;
        let views = [0, 11].map(|i| View {
            pose: pose_from(std::array::from_fn(|n| v[i + n])),
            fov: Fov {
                left: v[i + 7],
                right: v[i + 8],
                up: v[i + 9],
                down: v[i + 10],
            },
        });
        let main = Eye::BOTH[(v[22] != 0.0) as usize];
        Some(Eyes { views, main })
    }
}

/// O jogo está girando a câmera com a cabeça, e com que campo de visão. Quem move a câmera escreve; quem mostra a imagem
/// lê, para a tela ir junto e ocupar o mesmo ângulo.
#[derive(Debug)]
pub struct Following {
    /// Campo de visão vertical, em radianos.
    fov: AtomicU32,
    /// Quando foi escrito, como em [`HeadSlot`].
    at: AtomicU64,
    /// Desde quando o jogo diz que não. Zero = não diz.
    left: AtomicU64,
    /// Ver [`Following::why`].
    why: Mutex<&'static str>,
}

/// O aviso deste processo.
pub static FOLLOWING: Following = Following::new();

impl Default for Following {
    fn default() -> Self {
        Self::new()
    }
}

impl Following {
    pub const fn new() -> Self {
        Self {
            fov: AtomicU32::new(0),
            at: AtomicU64::new(0),
            left: AtomicU64::new(0),
            why: Mutex::new("ainda não começou"),
        }
    }

    /// A cada quadro do jogo. `None` = neste quadro a câmera não gira com a cabeça; vale depois de [`LEAVES`].
    pub fn publish(&self, fov: Option<f32>) {
        if let Some(fov) = fov {
            self.fov.store(fov.to_bits(), Relaxed);
            self.left.store(0, Relaxed);
            self.at.store(now(), Release);
        } else if self.left.load(Relaxed) == 0 {
            self.left.store(now(), Release);
        }
    }

    /// Não segue mais, e vale já: um menu abriu, ou a câmera foi devolvida.
    pub fn stop(&self, why: &'static str) {
        self.because(why);
        self.at.store(0, Release);
    }

    /// O motivo do próximo `None` de [`publish`](Self::publish), para o log.
    pub fn because(&self, why: &'static str) {
        // Quem lê só copia: perder um motivo é melhor que parar o jogo.
        if let Ok(mut to) = self.why.try_lock() {
            *to = why;
        }
    }

    /// O jogo **disse** que a câmera não segue a cabeça. Ficar calado, numa travada, não é dizer.
    pub fn stopped(&self) -> bool {
        let (at, left) = (self.at.load(Acquire), self.left.load(Acquire));
        at == 0 || (left != 0 && now().saturating_sub(left) > LEAVES.as_nanos() as u64)
    }

    /// Por que [`read`](Self::read) não dá nada, para o log.
    pub fn why(&self) -> String {
        if self.stopped() {
            return (*self.why.lock().unwrap_or_else(PoisonError::into_inner)).into();
        }
        let ms = now().saturating_sub(self.at.load(Acquire)) / 1_000_000;
        format!("o jogo não faz câmera há {ms} ms")
    }

    /// O campo de visão, se o aviso ainda vale e faz sentido.
    pub fn read(&self) -> Option<f32> {
        let at = self.at.load(Acquire);
        let fov = f32::from_bits(self.fov.load(Relaxed));
        let (left, now) = (self.left.load(Acquire), now());
        let fresh = at != 0
            && now.saturating_sub(at) <= HOLD.as_nanos() as u64
            && (left == 0 || now.saturating_sub(left) <= LEAVES.as_nanos() as u64);
        (fresh && (0.05..2.8).contains(&fov)).then_some(fov)
    }
}

/// Passa a cabeça da sessão para um [`HeadSlot`], sempre a partir da posição neutra:
///
/// - sentado, é a própria origem da sessão;
/// - em pé, a origem é o chão, então a altura neutra é a da cabeça na hora de recentralizar.
///
/// A rotação é a do **olhar**, não a do eixo do headset: conforme ele encaixa no rosto, o eixo aponta de 10 a 15° para
/// cima de quem olha reto. Essa diferença é a inclinação na hora de recentralizar.
///
/// Soltar avisa que não há mais pose.
#[derive(Debug)]
pub struct HeadTracker<'a> {
    slot: &'a HeadSlot,
    eyes: Option<&'a EyesSlot>,
    hands: Option<&'a HandsSlot>,
    body: Option<&'a BodySlot>,
    filter: BodyFilter,
    /// Do último quadro, para o tempo entre eles.
    last_ns: Option<i64>,
    /// Usa o corpo que o headset ou os rastreadores veem. Desligar tira aos poucos.
    pub follow_body: bool,
    /// Vai junto com os olhos, em [`Eyes::main`].
    pub main_eye: Eye,
    /// Usa o eixo do headset, sem a correção do olhar. Para imagens que cobrem a visão toda.
    pub real_axis: bool,
    neutral: Option<Neutral>,
}

/// A cabeça na hora de recentralizar.
#[derive(Debug, Clone, Copy)]
struct Neutral {
    origin: Origin,
    height: f32,
    /// Do eixo do headset para o olhar.
    gaze: Quat,
}

/// Mais que isto não é encaixe: a pessoa olhava para outro lugar.
const MAX_TILT: f32 = 0.45;

impl<'a> HeadTracker<'a> {
    pub fn new(slot: &'a HeadSlot) -> Self {
        slot.publish(None);
        Self {
            slot,
            eyes: None,
            hands: None,
            body: None,
            filter: BodyFilter::default(),
            last_ns: None,
            follow_body: true,
            main_eye: Eye::Right,
            real_axis: false,
            neutral: None,
        }
    }

    /// Do eixo do headset para o olhar, se a correção vale.
    fn to_gaze(&self, neutral: Neutral) -> Quat {
        if self.real_axis {
            Quat::IDENTITY
        } else {
            neutral.gaze
        }
    }

    /// Passa também os olhos.
    pub fn with_eyes(mut self, eyes: &'a EyesSlot) -> Self {
        eyes.publish(None);
        self.eyes = Some(eyes);
        self
    }

    /// Passa também as mãos.
    pub fn with_hands(mut self, hands: &'a HandsSlot) -> Self {
        hands.publish(None);
        self.hands = Some(hands);
        self
    }

    /// Passa também o corpo, quando alguém o vê.
    pub fn with_body(mut self, body: &'a BodySlot) -> Self {
        body.publish(None);
        self.body = Some(body);
        self
    }

    /// De onde vem o corpo, quando isso muda. Para o log.
    pub fn body_changed(&mut self) -> Option<BodySource> {
        self.filter.changed()
    }

    /// Chame a cada quadro, logo depois de [`VrSession::begin_frame`]. Devolve o olhar no espaço da sessão, para pôr
    /// imagens na frente dele.
    pub fn update(&mut self, session: &VrSession, frame: &Frame) -> Option<Pose> {
        let gaze = self.track(session.posture(), session.origin(), frame.head);
        // Os botões valem mesmo num quadro sem a cabeça.
        if let Some(slot) = self.hands {
            let height = self.neutral.map_or(0.0, |n| n.height);
            slot.publish(Some(hands::from_neutral(frame.input, height)));
        }
        if let Some(slot) = self.body {
            slot.publish(self.see_body(frame));
        }
        let gaze = gaze?;
        if let (Some(slot), Some(n)) = (self.eyes, self.neutral) {
            slot.publish(frame.views.map(|views| Eyes {
                views: views.map(|mut v| {
                    v.pose.position.y -= n.height;
                    v
                }),
                main: self.main_eye,
            }));
        }
        Some(gaze)
    }

    fn see_body(&mut self, frame: &Frame) -> Option<Body> {
        let ns = frame.display_time_ns;
        let dt = self.last_ns.replace(ns).map_or(0, |last| ns - last);
        let nobody = BodyInput::default();
        let input = if self.follow_body {
            &frame.body
        } else {
            &nobody
        };
        let hands = frame.input.hands.map(|h| Some(h.grip?.pose.position));
        let height = self.neutral.map_or(0.0, |n| n.height);
        let dt = dt as f32 / 1e9;
        self.filter.step(input, frame.head, height, hands, dt)
    }

    /// Onde ficam os olhos de quem está com este olhar (no espaço da sessão). Olham para onde ele olha: é a câmera de
    /// uma imagem só, vista pelos dois.
    pub fn eyes_at(&self, gaze: Pose, frame: &Frame) -> [Pose; 2] {
        let (Some(n), Some(head), Some(views)) = (self.neutral, frame.head, frame.views) else {
            return [gaze; 2];
        };
        let head_then = Pose::new(gaze.position, gaze.rotation * self.to_gaze(n).conjugate());
        views.map(|v| {
            let eye = head_then * head.inverse() * v.pose;
            Pose::new(eye.position, gaze.rotation)
        })
    }

    fn track(&mut self, posture: Posture, origin: Origin, head: Option<Pose>) -> Option<Pose> {
        let Some(head) = head else {
            self.blind();
            return None;
        };
        let neutral = match self.neutral {
            Some(n) if n.origin == origin => n,
            _ => {
                self.filter.recentered();
                let up = head
                    .rotation
                    .rotate(Vec3::FORWARD)
                    .y
                    .clamp(-1.0, 1.0)
                    .asin();
                let up = up.clamp(-MAX_TILT, MAX_TILT);
                Neutral {
                    origin,
                    height: match posture {
                        Posture::Seated => 0.0,
                        Posture::Standing => head.position.y,
                    },
                    gaze: Quat::from_axis_angle(Vec3::RIGHT, -up),
                }
            }
        };
        self.neutral = Some(neutral);
        let gaze = Pose::new(head.position, head.rotation * self.to_gaze(neutral));
        let mut from_neutral = gaze;
        from_neutral.position.y -= neutral.height;
        self.slot.publish(Some(from_neutral));
        Some(gaze)
    }

    /// Uma pose do [`HeadSlot`] ou do [`EyesSlot`] de volta ao espaço da sessão.
    pub fn in_session(&self, mut pose: Pose) -> Pose {
        pose.position.y += self.neutral.map_or(0.0, |n| n.height);
        pose
    }

    /// Sem quadro: headset dormindo ou sessão parada.
    pub fn lost(&mut self) {
        self.blind();
        if let Some(body) = self.body {
            body.publish(None);
        }
        self.filter.lost();
        self.last_ns = None;
    }

    /// Um quadro sem a cabeça. O corpo sai aos poucos.
    fn blind(&mut self) {
        self.slot.publish(None);
        if let Some(eyes) = self.eyes {
            eyes.publish(None);
        }
        if let Some(hands) = self.hands {
            hands.publish(None);
        }
    }
}

impl Drop for HeadTracker<'_> {
    fn drop(&mut self) {
        self.lost();
    }
}

/// O que somar à câmera do jogo, já nos eixos dele.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Follow {
    /// Deslocamento no mundo, em unidades do motor.
    pub offset: Vec3,
    /// A nova rotação da câmera.
    pub rotation: Quat,
}

/// Põe a cabeça (de um [`HeadSlot`]) sobre a rotação da câmera do jogo.
///
/// - Inclinar-se segue o **giro** da câmera, sem a inclinação dela: ir para a frente não vira subir porque a mira
///   aponta para cima.
/// - A inclinação da câmera entra por dentro da cabeça. Assim, com a mira para baixo, olhar para o lado não entorta o
///   horizonte. Com a cabeça na posição neutra, a rotação é exatamente a do jogo.
pub fn follow(camera: Quat, head: Pose, axes: &EngineAxes) -> Follow {
    let camera = axes.rotation_from_engine(camera.normalized());
    let turn = Quat::from_yaw(camera.heading());
    let tilt = turn.conjugate() * camera;
    Follow {
        offset: axes.point_to_engine(turn.rotate(head.position)),
        rotation: axes
            .rotation_to_engine(turn * head.rotation * tilt)
            .normalized(),
    }
}

/// Parte de uma pose: 0 = nenhuma, 1 = inteira. Para entrar e sair sem salto.
pub fn partial(pose: Pose, position: f32, rotation: f32) -> Pose {
    let mut q = pose.rotation.normalized();
    if q.w < 0.0 {
        q = Quat::new(-q.x, -q.y, -q.z, -q.w);
    }
    let t = rotation.clamp(0.0, 1.0);
    Pose::new(
        pose.position * position.clamp(0.0, 1.0),
        Quat::new(q.x * t, q.y * t, q.z * t, 1.0 + (q.w - 1.0) * t).normalized(),
    )
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::SessionConfig;
    use crate::fake::FakeRuntime;
    use crate::runtime::SessionState;

    /// Z para cima, +Y para a frente, +X para a direita, em metros.
    fn zup() -> EngineAxes {
        let (x, y, z) = (
            Vec3::new(1.0, 0.0, 0.0),
            Vec3::new(0.0, 1.0, 0.0),
            Vec3::new(0.0, 0.0, 1.0),
        );
        EngineAxes::new(x, z, y, 1.0).unwrap()
    }
    const FRONT: Vec3 = Vec3::new(0.0, 1.0, 0.0);
    const RIGHT: Vec3 = Vec3::new(1.0, 0.0, 0.0);
    const UP: Vec3 = Vec3::new(0.0, 0.0, 1.0);

    fn perto(a: Vec3, b: Vec3) {
        assert!(a.distance(b) < 1e-4, "{a:?} != {b:?}");
    }
    fn graus(g: f32) -> f32 {
        g.to_radians()
    }

    #[test]
    fn cabeca_neutra_nao_muda_a_camera() {
        let camera = Quat::from_axis_angle(UP, 2.1) * Quat::from_axis_angle(RIGHT, -0.7);
        let f = follow(camera, Pose::IDENTITY, &zup());
        perto(f.offset, Vec3::ZERO);
        for v in [FRONT, RIGHT, UP] {
            perto(f.rotation.rotate(v), camera.rotate(v));
        }
    }

    #[test]
    fn cada_movimento_vai_para_o_lado_certo() {
        let olhar = |head: Quat| {
            follow(Quat::IDENTITY, Pose::new(Vec3::ZERO, head), &zup())
                .rotation
                .rotate(FRONT)
        };
        // Virar para a esquerda, olhar para cima.
        perto(olhar(Quat::from_yaw(graus(90.0))), -RIGHT);
        perto(olhar(Quat::from_axis_angle(Vec3::RIGHT, graus(90.0))), UP);
        // Deitar a cabeça para a direita: o topo dela vai para a direita.
        let roll = Pose::new(
            Vec3::ZERO,
            Quat::from_axis_angle(Vec3::FORWARD, graus(90.0)),
        );
        perto(
            follow(Quat::IDENTITY, roll, &zup()).rotation.rotate(UP),
            RIGHT,
        );
        // Direita, cima e frente, com a câmera virada para a esquerda (-X).
        let p = Pose::new(Vec3::new(0.1, 0.2, -0.3), Quat::IDENTITY);
        let camera = Quat::from_axis_angle(UP, graus(90.0));
        perto(follow(camera, p, &zup()).offset, Vec3::new(-0.3, 0.1, 0.2));
    }

    #[test]
    fn mira_inclinada_nao_entorta_o_horizonte_nem_o_passo() {
        let camera = Quat::from_axis_angle(RIGHT, graus(-40.0));
        let head = Pose::new(Vec3::new(0.0, 0.0, -0.5), Quat::from_yaw(graus(70.0)));
        let f = follow(camera, head, &zup());
        perto(f.offset, FRONT * 0.5);
        assert!(f.rotation.rotate(RIGHT).z.abs() < 1e-4);
        assert!((f.rotation.rotate(FRONT).z + graus(40.0).sin()).abs() < 1e-4);
    }

    #[test]
    fn parcial_vai_de_nada_a_tudo() {
        let p = Pose::new(Vec3::new(1.0, 0.0, 0.0), Quat::from_yaw(1.0));
        assert_eq!(partial(p, 0.0, 0.0), Pose::IDENTITY);
        perto(partial(p, 0.5, 1.0).position, Vec3::new(0.5, 0.0, 0.0));
        let h = |t| partial(p, 1.0, t).rotation.heading();
        assert!((h(1.0) - 1.0).abs() < 1e-4 && (h(0.5) - 0.5).abs() < 1e-3);
        // O mesmo giro com o sinal trocado não pode dar a volta longa.
        let q = p.rotation;
        let oposto = Pose::new(p.position, Quat::new(-q.x, -q.y, -q.z, -q.w));
        assert!((partial(oposto, 1.0, 0.5).rotation.heading() - 0.5).abs() < 1e-3);
    }

    #[test]
    fn pose_velha_ou_invalida_nao_vale() {
        let s = HeadSlot::new();
        assert_eq!(s.read(), None);
        s.publish(Some(Pose::IDENTITY));
        assert_eq!(s.read(), Some(Pose::IDENTITY));
        std::thread::sleep(MAX_AGE + Duration::from_millis(30));
        assert!(s.read().is_some() && s.0.read().is_none());
        std::thread::sleep(HOLD - MAX_AGE);
        assert_eq!(s.read(), None);
        s.publish(Some(Pose::new(
            Vec3::new(f32::NAN, 0.0, 0.0),
            Quat::IDENTITY,
        )));
        assert_eq!(s.read(), None);
        s.publish(None);
        assert_eq!(s.read(), None);
    }

    #[test]
    fn leitura_nunca_pega_metade() {
        let s = HeadSlot::new();
        let fim = Instant::now() + Duration::from_millis(200);
        std::thread::scope(|t| {
            t.spawn(|| {
                let mut n = 0.0f32;
                while Instant::now() < fim {
                    n = (n + 1.0) % 1000.0;
                    s.publish(Some(Pose::new(Vec3::new(n, n, n), Quat::IDENTITY)));
                }
            });
            let mut lidas = 0;
            while Instant::now() < fim {
                if let Some(p) = s.read() {
                    assert!(p.position.x == p.position.y && p.position.y == p.position.z);
                    lidas += 1;
                }
            }
            assert!(lidas > 0);
        });
    }

    /// Sessão de verdade sobre o runtime falso, nas duas posturas.
    #[test]
    fn recentralizar_zera_sentado_e_em_pe() {
        for posture in [Posture::Seated, Posture::Standing] {
            let mut fake = FakeRuntime::default();
            let config = SessionConfig {
                posture,
                ..Default::default()
            };
            let mut vr = VrSession::open(&mut fake, config).unwrap();
            for s in [
                SessionState::Ready,
                SessionState::Synchronized,
                SessionState::Visible,
                SessionState::Focused,
            ] {
                fake.push_state(s);
            }
            let slot = HeadSlot::new();
            let mut tracker = HeadTracker::new(&slot);
            let mut quadro = |vr: &mut VrSession, head: Option<Pose>| {
                fake.state().head = head;
                let f = vr.begin_frame().unwrap().unwrap();
                tracker.update(vr, &f);
                vr.end_frame(&[]).unwrap();
                slot.read()
            };
            let cabeca = Pose::new(Vec3::new(0.4, 1.5, 0.2), Quat::from_yaw(0.9));
            quadro(&mut vr, Some(cabeca));
            vr.recenter();
            let p = quadro(&mut vr, Some(cabeca)).unwrap();
            perto(p.position, Vec3::ZERO);
            assert!(p.rotation.heading().abs() < 1e-4, "{posture:?}");
            // Agachar 30 cm desce a câmera 30 cm, sem precisar recentralizar.
            let mut baixo = cabeca;
            baixo.position.y -= 0.3;
            let p = quadro(&mut vr, Some(baixo)).unwrap();
            perto(p.position, Vec3::new(0.0, -0.3, 0.0));
            assert_eq!(quadro(&mut vr, None), None);
            drop(tracker);
            assert_eq!(slot.read(), None);
        }
    }

    #[test]
    fn os_olhos_saem_como_o_headset_informa() {
        for posture in [Posture::Seated, Posture::Standing] {
            let mut fake = FakeRuntime::default();
            let config = SessionConfig {
                posture,
                ..Default::default()
            };
            let mut vr = VrSession::open(&mut fake, config).unwrap();
            fake.push_state(SessionState::Ready);
            let (slot, eyes) = (HeadSlot::new(), EyesSlot::new());
            let mut tracker = HeadTracker::new(&slot).with_eyes(&eyes);
            tracker.main_eye = Eye::Left;
            // O eixo do headset 0,2 rad acima do olhar, como num Quest 3.
            let tilt = Quat::from_axis_angle(Vec3::RIGHT, 0.2);
            let at = Vec3::new(0.4, 1.5, 0.2);
            let mut quadro = |head: Option<Pose>| {
                fake.state().head = head;
                let f = vr.begin_frame().unwrap().unwrap();
                let gaze = tracker.update(&vr, &f);
                vr.end_frame(&[]).unwrap();
                (f, gaze, gaze.map(|g| tracker.eyes_at(g, &f)))
            };
            quadro(Some(Pose::new(at, tilt)));
            let turned = Pose::new(at, Quat::from_yaw(0.5) * tilt);
            let (f, gaze, same) = quadro(Some(turned));
            let (views, gaze, same) = (f.views.unwrap(), gaze.unwrap(), same.unwrap());
            let Eyes { views: read, main } = eyes.read().unwrap();
            assert_eq!(main, Eye::Left);
            let height = match posture {
                Posture::Seated => 0.0,
                Posture::Standing => f.head.unwrap().position.y,
            };
            for i in 0..2 {
                assert_eq!(read[i].fov, views[i].fov);
                perto(
                    read[i].pose.position + Vec3::new(0.0, height, 0.0),
                    views[i].pose.position,
                );
                let real = read[i].pose.rotation.rotate(Vec3::FORWARD);
                perto(real, views[i].pose.rotation.rotate(Vec3::FORWARD));
                assert!(
                    (real.y - 0.2f32.sin()).abs() < 1e-4,
                    "a inclinação fica: {real:?}"
                );
                // Uma imagem só: olhos no lugar certo, virados para o olhar.
                perto(same[i].position, views[i].pose.position);
                assert_eq!(same[i].rotation, gaze.rotation);
            }
            assert!(
                (read[0].pose.position.distance(read[1].pose.position) - fake.state().ipd).abs()
                    < 1e-5
            );
            quadro(None);
            assert_eq!(eyes.read(), None);
            quadro(Some(turned));
            assert!(eyes.read().is_some());
            drop(tracker);
            assert_eq!(eyes.read(), None);
        }
    }

    #[test]
    fn os_dois_olhos_sao_sempre_do_mesmo_instante() {
        let s = EyesSlot::new();
        let fim = Instant::now() + Duration::from_millis(200);
        let view = |n: f32| View {
            pose: Pose::new(Vec3::new(n, n, n), Quat::IDENTITY),
            fov: Fov {
                left: n,
                right: n,
                up: n,
                down: n,
            },
        };
        std::thread::scope(|t| {
            t.spawn(|| {
                let mut n = 0.0f32;
                while Instant::now() < fim {
                    n = (n + 1.0) % 1000.0;
                    s.publish(Some(Eyes {
                        views: [view(n); 2],
                        main: Eye::BOTH[n as usize % 2],
                    }));
                }
            });
            let mut lidos = 0;
            while Instant::now() < fim {
                if let Some(v) = s.read() {
                    let n = v.views[0].fov.left;
                    assert!(v.views == [view(n); 2] && v.main.index() == n as usize % 2);
                    lidos += 1;
                }
            }
            assert!(lidos > 0);
        });
    }
}

#[cfg(test)]
mod following_tests {
    use super::*;

    #[test]
    fn o_neutro_e_o_olhar_e_nao_o_eixo_do_headset() {
        let slot = HeadSlot::new();
        let mut t = HeadTracker::new(&slot);
        let origin = Origin::initial(Posture::Seated, true, 1.6);
        let tilt = Quat::from_axis_angle(Vec3::RIGHT, 0.2);
        let forward = |p: Pose| p.rotation.rotate(Vec3::FORWARD);
        let near = |a: Vec3, b: Vec3| assert!(a.distance(b) < 1e-4, "{a:?} {b:?}");
        let mut look = |q: Quat| {
            let gaze = t.track(Posture::Seated, origin, Some(Pose::new(Vec3::ZERO, q)));
            assert_eq!(gaze, slot.read());
            gaze.unwrap()
        };
        // Com o headset 0,2 rad para cima, olhar reto é olhar para o horizonte.
        near(forward(look(tilt)), Vec3::FORWARD);
        // Virar continua no horizonte, e levantar a cabeça levanta o olhar na mesma medida.
        let turn = Quat::from_yaw(1.0);
        near(forward(look(turn * tilt)), turn.rotate(Vec3::FORWARD));
        let up = Quat::from_axis_angle(Vec3::RIGHT, 0.3);
        near(forward(look(up * tilt)), up.rotate(Vec3::FORWARD));
        // Uma imagem por olho cobre a visão toda: vale para onde o headset aponta de verdade.
        t.real_axis = true;
        let gaze = t.track(Posture::Seated, origin, Some(Pose::new(Vec3::ZERO, tilt)));
        near(forward(gaze.unwrap()), tilt.rotate(Vec3::FORWARD));
    }

    #[test]
    fn so_vale_recente_e_com_angulo_possivel() {
        let f = Following::new();
        assert_eq!(f.read(), None);
        f.publish(Some(1.0));
        assert_eq!(f.read(), Some(1.0));
        // Um quadro solto dizendo que não, não muda nada; vários seguidos, sim.
        f.publish(None);
        assert_eq!(f.read(), Some(1.0));
        f.publish(Some(1.0));
        std::thread::sleep(LEAVES + Duration::from_millis(20));
        assert_eq!(f.read(), Some(1.0));
        f.publish(None);
        std::thread::sleep(LEAVES + Duration::from_millis(20));
        f.publish(None);
        assert_eq!(f.read(), None);
        f.publish(Some(1.0));
        assert_eq!(f.read(), Some(1.0));
        f.stop("menu");
        assert!(f.stopped() && f.why() == "menu");
        assert_eq!(f.read(), None);
        f.publish(None);
        assert_eq!(f.read(), None);
        f.publish(Some(f32::NAN));
        assert_eq!(f.read(), None);
        f.publish(Some(1.0));
        std::thread::sleep(HOLD + Duration::from_millis(20));
        // Calado não é o mesmo que dizer que não.
        assert!(f.read().is_none() && !f.stopped());
        assert!(f.why().starts_with("o jogo não faz câmera há 2"));
    }
}
