//! O HUD na mão: aparece quando a pessoa vira a mão para si e olha para ela.
//!
//! ```text
//!  jogo ─► Layout (pedaços do HUD, aparência, o que cada item faz) ─┬► Glance ─► Dial ─► pintor
//!  mão, cabeça ────────────────────────────────────────────────────┘
//!  ponta do dedo da outra mão ─► Poke ─► Layout::tapped ─► jogo
//! ```
//!
//! Duas aparências ([`Look`]): um relógio colado nas costas do pulso, ou um holograma que nasce do pulso com a palma virada para a
//! pessoa e flutua ao lado do antebraço, sem nunca passar por dentro do braço. Os pedaços saem da tela, e o resto continua nela.

use std::time::{Duration, Instant};

use mb_vr::math::{Pose, Vec3};
use mb_vr::runtime::{HandInput, InputState};
use mb_vr::{Eye, Hand};

use crate::news::Found;

/// Um pedaço do HUD: canto, largura e altura, de 0 a 1, na camada e no mostrador.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Patch {
    /// Como o `vr.toml` o chama, em `[hud.places]`.
    pub name: &'static str,
    pub from: [f32; 4],
    pub to: [f32; 4],
    /// O que há nele começa na esquerda do lugar, mesmo que o jogo o alinhe à direita. Só o primeiro assim vale.
    pub flush: bool,
    /// Um aviso: só sai da tela enquanto o jogo mostra algo ali, e cobre os pedaços com estes nomes. Vazio = um pedaço comum.
    pub over: &'static [&'static str],
    pub taps: &'static [Tap],
}

/// Uma parte de um [`Patch`] que se toca com o dedo.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Tap {
    /// Canto, largura e altura, de 0 a 1, no pedaço.
    pub area: [f32; 4],
    /// O que o jogo recebe em [`Layout::tapped`].
    pub does: &'static str,
}

/// O que o jogo diz do HUD dele.
#[derive(Debug, Clone, Copy)]
pub struct Layout {
    pub patches: &'static [Patch],
    /// A aparência que combina com o jogo. A pessoa pode trocar.
    pub look: Look,
    /// Na thread de VR: só anota, e o jogo faz na dele.
    pub tapped: fn(&'static str),
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Look {
    /// Aparece com as costas da mão viradas para a pessoa.
    #[default]
    Watch,
    /// Aparece com a palma virada para a pessoa.
    Hologram,
}

/// Os pedaços que o pintor aceita.
pub const PATCHES: usize = 8;

/// O mostrador, em metros.
pub const SIZE: [f32; 2] = [0.2, 0.2];
/// Do punho do controle ao pulso, e do pulso ao mostrador.
const BACK: f32 = 0.10;
const ABOVE: f32 = 0.06;
/// Entre o antebraço e a beira do holograma.
const CLEAR: f32 = 0.055;
/// Mais longe que um braço dobrado ninguém lê o pulso.
const REACH: f32 = 0.75;
/// Entre o lado da mão que mostra o HUD e o olho, e entre o olhar e o pulso, em graus: para aparecer, e para sumir.
const FACING: [f32; 2] = [50.0, 62.0];
const LOOKING: [f32; 2] = [25.0, 35.0];
/// Aparecer ou sumir, e o holograma trocar de lado do braço, em segundos.
const FADE: f32 = 0.15;
const SWAY: f32 = 0.12;
/// O quanto o holograma prefere o lado em que já está.
const STAY: f32 = 0.3;

/// O mostrador à vista, no espaço da sessão.
#[derive(Debug, Clone, Copy, PartialEq)]
pub(crate) struct Dial {
    center: Vec3,
    right: Vec3,
    up: Vec3,
    size: [f32; 2],
    /// Onde fica o pulso, nas medidas do mostrador.
    root: [f32; 2],
    /// De 0 a 1.
    shown: f32,
}

#[derive(Debug, Default)]
pub(crate) struct Glance {
    on: bool,
    shown: f32,
    /// Para que lado do antebraço o holograma vai.
    aside: Option<[f32; 2]>,
    last: Option<(Instant, Dial)>,
}

impl Glance {
    /// `hand`: a que não segura a arma. `scale` multiplica [`SIZE`]. `None` = nada à vista.
    pub(crate) fn step(
        &mut self,
        now: Instant,
        head: Option<Pose>,
        input: &InputState,
        hand: Eye,
        (look, scale): (Look, f32),
    ) -> Option<Dial> {
        let dt = self
            .last
            .map_or(0.0, |(at, _)| (now - at).as_secs_f32().min(0.1));
        let seat = head.and_then(|head| Seat::of(head, input, hand, look));
        let size = SIZE.map(|v| v * scale);
        let slack = usize::from(self.on);
        let seen = seat.and_then(|seat| {
            let to = match look {
                Look::Watch => [0.0; 2],
                Look::Hologram => seat.aside(self.aside),
            };
            // Devagar para o outro lado: com o braço em pé, um tremor não faz o holograma pular.
            let part = (dt / SWAY).min(1.0);
            let from = self.aside.unwrap_or(to);
            let way = [0, 1].map(|i| from[i] + (to[i] - from[i]) * part);
            let dial = seat.dial(way, size);
            seat.watched(&dial, slack).then_some((way, dial))
        });
        self.on = seen.is_some();
        self.aside = seen.map(|(way, _)| way).or(self.aside);
        let way = if self.on { dt } else { -dt };
        self.shown = (self.shown + way / FADE).clamp(0.0, 1.0);
        // Ao sumir, fica onde estava.
        let dial = (seen.map(|(_, dial)| dial)).or(self.last.map(|(_, dial)| dial))?;
        self.last = Some((now, dial));
        if !self.on && self.shown <= 0.0 {
            (self.last, self.aside) = (None, None);
        }
        (self.shown > 0.0).then_some(Dial {
            shown: self.shown,
            ..dial
        })
    }
}

/// O pulso, visto por quem joga.
struct Seat {
    head: Pose,
    wrist: Vec3,
    /// Para fora do lado que mostra o HUD, e para onde o antebraço aponta.
    face: Vec3,
    along: Vec3,
    to_eye: Vec3,
    right: Vec3,
    up: Vec3,
    /// Para que lado fica a outra mão: 1 = direita.
    inner: f32,
}

impl Seat {
    fn of(head: Pose, input: &InputState, hand: Eye, look: Look) -> Option<Self> {
        let left = hand == Eye::Left;
        let held = &input.hands[usize::from(!left)];
        let (grip, aim) = (held.grip?.pose, held.aim?);
        let wrist = grip.position + aim.rotation.rotate(Vec3::new(0.0, 0.0, BACK));
        let inner = if left { 1.0 } else { -1.0 };
        let side = match look {
            Look::Watch => -inner,
            Look::Hologram => inner,
        };
        let to_eye = head.position - wrist;
        let near = to_eye.length() < REACH;
        let to_eye = to_eye.normalized().filter(|_| near)?;
        // Virado para o olho e em pé para quem lê, seja qual for o ângulo do braço.
        let right = head.rotation.rotate(Vec3::UP).cross(to_eye).normalized()?;
        Some(Self {
            head,
            wrist,
            face: aim.rotation.rotate(Vec3::new(side, 0.0, 0.0)),
            along: aim.rotation.rotate(Vec3::FORWARD),
            to_eye,
            right,
            up: to_eye.cross(right),
            inner,
        })
    }

    /// O lado livre do antebraço, como quem lê o vê: em cima dele se está deitado, e o da outra mão, que toca os itens, se está
    /// em pé. `now`: onde o holograma está.
    fn aside(&self, now: Option<[f32; 2]>) -> [f32; 2] {
        let [x, y] = [self.along.dot(self.right), self.along.dot(self.up)];
        let far = x.hypot(y);
        if far < 0.2 {
            return [0.0, 1.0];
        }
        let side = [-y / far, x / far];
        let stay = now.map_or(0.0, |n| (n[0] * side[0] + n[1] * side[1]) * STAY);
        let s = if side[1] + side[0] * self.inner + stay < 0.0 {
            -1.0
        } else {
            1.0
        };
        side.map(|v| v * s)
    }

    /// Com o meio do lado `way` do pulso, longe o bastante para a beira não encostar no braço. Zeros = em cima do pulso.
    fn dial(&self, way: [f32; 2], [width, height]: [f32; 2]) -> Dial {
        let long = way[0].hypot(way[1]);
        let away = if long < 0.05 {
            [0.0; 2]
        } else {
            let [x, y] = way.map(|v| v / long);
            let far = (x.abs() * width + y.abs() * height) / 2.0 + CLEAR;
            [x * far, y * far]
        };
        Dial {
            center: self.wrist + self.to_eye * ABOVE + self.right * away[0] + self.up * away[1],
            right: self.right,
            up: self.up,
            size: [width, height],
            root: [0.5 - away[0] / width, 0.5 + away[1] / height],
            shown: 0.0,
        }
    }

    /// A pessoa olha para o pulso ou para o mostrador? `slack`: 1 = já estava olhando.
    fn watched(&self, dial: &Dial, slack: usize) -> bool {
        let within =
            |a: Vec3, b: Vec3, degrees: [f32; 2]| a.dot(b) > degrees[slack].to_radians().cos();
        let forward = self.head.rotation.rotate(Vec3::FORWARD);
        let at_dial = (dial.center - self.head.position).normalized();
        within(self.face, self.to_eye, FACING)
            && (within(forward, -self.to_eye, LOOKING)
                || at_dial.is_some_and(|d| within(forward, d, LOOKING)))
    }
}

impl Dial {
    /// Da direção vista (x, y, 1, em tangentes) para o mostrador, em três linhas: `(a, b, w)`, com o ponto em `(a, b) / w` e
    /// `w` positivo à frente. O quarto valor da primeira é quanto ele aparece.
    pub(crate) fn seen_by(&self, eye: Pose) -> [[f32; 4]; 3] {
        let back = eye.rotation.conjugate();
        let c = eye.inverse().transform_point(self.center);
        let [r, u] = [self.right, self.up].map(|v| back.rotate(v));
        // Do olho para o mostrador.
        let n = u.cross(r);
        let k = c.dot(n);
        let a = (r * k - n * c.dot(r)) * (1.0 / self.size[0]) + n * 0.5;
        let b = n * 0.5 - (u * k - n * c.dot(u)) * (1.0 / self.size[1]);
        let row = |v: Vec3, last: f32| [v.x, v.y, -v.z, last];
        [row(a, self.shown), row(b, 0.0), row(n, 0.0)]
    }

    pub(crate) fn root(&self) -> [f32; 2] {
        self.root
    }

    /// Onde um ponto cai no mostrador, e quanto à frente dele está, em metros.
    fn under(&self, point: Vec3) -> ([f32; 2], f32) {
        let d = point - self.center;
        let at = [
            0.5 + d.dot(self.right) / self.size[0],
            0.5 - d.dot(self.up) / self.size[1],
        ];
        (at, d.dot(self.right.cross(self.up)))
    }
}

/// O dedo encosta a esta distância à frente do mostrador, e precisa voltar até esta para tocar de novo.
const TOUCH: f32 = 0.004;
const RELEASE: f32 = 0.015;
/// Até onde o dedo é dele, na frente e atrás.
const NEAR: f32 = 0.07;
/// Da empunhadura até a ponta do indicador esticado, para a frente.
const TIP_AHEAD: f32 = 0.1;
/// O gatilho mais solto que isto é o indicador esticado.
const STRAIGHT: f32 = 0.3;

/// O dedo da outra mão no mostrador.
#[derive(Debug, Default)]
pub(crate) struct Poke {
    armed: bool,
}

/// O que o dedo fez neste quadro.
#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub(crate) struct Poked {
    /// Onde ele está no mostrador, para desenhar.
    pub(crate) at: Option<[f32; 2]>,
    /// Tocou aqui agora.
    pub(crate) press: Option<[f32; 2]>,
}

impl Poke {
    /// `ahead`: quanto a ponta do dedo fica além da calculada, em metros.
    pub(crate) fn step(&mut self, dial: Option<&Dial>, hand: &HandInput, ahead: f32) -> Poked {
        let tip = hand.grip.zip(hand.aim).filter(|_| hand.trigger < STRAIGHT);
        let found = dial
            .filter(|d| d.shown >= 1.0)
            .zip(tip)
            .map(|(d, (g, aim))| {
                let ahead = aim.rotation.rotate(Vec3::FORWARD) * (TIP_AHEAD + ahead);
                d.under(g.pose.position + ahead)
            });
        let inside = |[x, y]: [f32; 2]| (0.0..=1.0).contains(&x) && (0.0..=1.0).contains(&y);
        let Some((at, out)) = found.filter(|(at, out)| inside(*at) && out.abs() < NEAR) else {
            // Chegar por trás ou pela beira não toca.
            self.armed = false;
            return Poked::default();
        };
        self.armed |= out > RELEASE;
        let press = (self.armed && out <= TOUCH).then_some(at);
        self.armed &= press.is_none();
        Poked {
            at: Some(at),
            press,
        }
    }
}

/// Um aviso some só depois deste tempo sem nada: ele pisca ao entrar e ao sair.
const GONE: Duration = Duration::from_millis(600);

/// Entre as duas vibrações de um aviso que chega.
const AGAIN: Duration = Duration::from_millis(220);

/// Os avisos do jogo que estão à vista agora.
#[derive(Debug, Default)]
pub(crate) struct Notices {
    /// Nome, e a última vez em que foi visto.
    here: Vec<(&'static str, Instant)>,
    again: Option<Instant>,
}

impl Notices {
    /// `seen`: quais avisos a camada mostra, por nome; `None` = nada de novo. Devolve se a mão deve vibrar: duas vezes por
    /// aviso que chega.
    pub(crate) fn step(&mut self, now: Instant, seen: Option<&[&'static str]>) -> bool {
        let second = self.again.take_if(|at| now >= *at).is_some();
        let Some(seen) = seen else {
            return second;
        };
        let before = self.here.len();
        for name in seen {
            match self.here.iter_mut().find(|h| h.0 == *name) {
                Some(h) => h.1 = now,
                None => self.here.push((name, now)),
            }
        }
        let came = self.here.len() > before;
        self.here.retain(|h| now - h.1 < GONE);
        if came {
            self.again = Some(now + AGAIN);
        }
        came || second
    }

    /// Sem os avisos que não há agora. O pedaço coberto por um aviso não aparece, nem volta para a tela.
    pub(crate) fn applied(&self, patches: Vec<Patch>) -> Vec<Patch> {
        let here = |p: &Patch| p.over.is_empty() || self.here.iter().any(|h| h.0 == p.name);
        let mut kept: Vec<_> = patches.into_iter().filter(here).collect();
        let covered: Vec<_> = kept.iter().flat_map(|p| p.over).copied().collect();
        for p in kept.iter_mut().filter(|p| covered.contains(&p.name)) {
            p.to = [0.0; 4];
        }
        kept
    }
}

/// O que há em `at`, um ponto do mostrador.
pub(crate) fn tapped(patches: &[Patch], [x, y]: [f32; 2]) -> Option<&'static str> {
    let within = |[l, t, w, h]: [f32; 4], x: f32, y: f32| {
        let at = [(x - l) / w, (y - t) / h];
        at.iter().all(|v| (0.0..1.0).contains(v)).then_some(at)
    };
    patches.iter().find_map(|p| {
        let [x, y] = within(p.to, x, y)?;
        let tap = p.taps.iter().find(|t| within(t.area, x, y).is_some())?;
        Some(tap.does)
    })
}

/// Onde está o meio de cada item tocável, no espaço da sessão, para o console de desenvolvimento.
#[cfg(debug_assertions)]
pub static ITEMS: std::sync::Mutex<Vec<(&'static str, Vec3)>> = std::sync::Mutex::new(Vec::new());

#[cfg(debug_assertions)]
pub(crate) fn note(dial: Option<&Dial>, patches: &[Patch]) {
    let place = |d: &Dial, p: &Patch, t: &Tap| {
        let [x, y] = [0, 1].map(|i| p.to[i] + p.to[i + 2] * (t.area[i] + t.area[i + 2] / 2.0));
        d.center + d.right * ((x - 0.5) * d.size[0]) + d.up * ((0.5 - y) * d.size[1])
    };
    let all = dial.into_iter().flat_map(|d| {
        let taps = patches
            .iter()
            .flat_map(|p| p.taps.iter().map(move |t| (p, t)));
        taps.map(move |(p, t)| (t.does, place(d, p, t)))
    });
    if let Ok(mut items) = ITEMS.lock() {
        *items = all.collect();
    }
}

/// A mão que toca o mostrador da mão `hand`.
pub(crate) fn other(hand: Eye) -> (Hand, usize) {
    match hand {
        Eye::Left => (Hand::Right, 1),
        Eye::Right => (Hand::Left, 0),
    }
}

/// Onde a pessoa quer um pedaço: canto e largura no mostrador. A altura acompanha. `None` = ele fica na tela.
pub type Place = Option<[f32; 3]>;

/// Os pedaços nos lugares que a pessoa escolheu.
pub(crate) fn arranged(patches: &[Patch], places: &[(String, Place)]) -> Vec<Patch> {
    let place = |p: &Patch| {
        let Some((_, wanted)) = places.iter().find(|(name, _)| name == p.name) else {
            return Some(*p);
        };
        let [x, y, width] = (*wanted)?;
        let height = p.to[3] * width / p.to[2];
        Some(Patch {
            to: [x, y, width, height],
            ..*p
        })
    };
    patches.iter().filter_map(place).collect()
}

/// Qual deles começa na esquerda, contando de 1. 0 = nenhum.
pub(crate) fn flush(patches: &[Patch]) -> f32 {
    let at = patches.iter().take(PATCHES).position(|p| p.flush);
    at.map_or(0.0, |i| (i + 1) as f32)
}

/// Até onde o mostrador tem algo, e quanto o pedaço alinhado à esquerda anda na camada. Missões têm uma ou várias linhas, e a
/// janela acompanha. `found`: o que há em cada pedaço, por nome.
pub(crate) fn used(patches: &[Patch], found: &[(&'static str, Found)]) -> [f32; 2] {
    let of = |p: &Patch| found.iter().find(|f| f.0 == p.name).map(|f| f.1);
    let shown = patches.iter().filter(|p| p.to[2] > 0.0);
    let ends = shown.filter_map(|p| {
        of(p)
            .filter(|f| f.end > 0.0)
            .map(|f| p.to[1] + p.to[3] * f.end)
    });
    let flush = patches.iter().find(|p| p.flush);
    // Uma folga: uma letra fina pode ter escapado.
    let empty = flush.and_then(|p| {
        of(p)
            .filter(|f| f.end > 0.0)
            .map(|f| p.from[2] * (f.start - 0.02))
    });
    [ends.fold(0.0, f32::max), empty.unwrap_or(0.0).max(0.0)]
}

/// Um ponto do mostrador em 16 bits por eixo, para o pintor. 0 = nenhum.
pub(crate) fn spot(at: Option<[f32; 2]>) -> u32 {
    at.map_or(0, |at| {
        let [x, y] = at.map(|v| (v.clamp(0.0, 1.0) * 65534.0) as u32 + 1);
        x | y << 16
    })
}

/// Como o pintor os recebe: canto, largura e altura em 8 bits cada, da camada e do mostrador.
pub(crate) fn packed(patches: &[Patch]) -> [[u32; 2]; PATCHES] {
    let pack =
        |r: [f32; 4]| u32::from_le_bytes(r.map(|v| (v.clamp(0.0, 1.0) * 255.0).round() as u8));
    let mut all = [[0; 2]; PATCHES];
    for (to, p) in all.iter_mut().zip(patches) {
        *to = [pack(p.from), pack(p.to)];
    }
    all
}

#[cfg(test)]
mod tests {
    use std::time::Duration;

    use mb_vr::math::Quat;
    use mb_vr::runtime::{Grip, HandInput};

    use super::*;

    /// A mão esquerda à frente do peito. `roll`: quanto ela gira em torno do antebraço, em graus; 0 = palma para dentro.
    fn hands(roll: f32) -> InputState {
        // O antebraço cruza o peito: a mão aponta para a direita.
        let across = Quat::from_axis_angle(Vec3::UP, -90f32.to_radians());
        let turn = Quat::from_axis_angle(Vec3::new(0.0, 0.0, 1.0), roll.to_radians());
        let pose = Pose::new(Vec3::new(0.05, 1.35, -0.32), across * turn);
        let mut input = InputState::default();
        input.hands[0] = HandInput {
            grip: Some(Grip {
                pose,
                velocity: None,
                angular_velocity: None,
            }),
            aim: Some(pose),
            ..Default::default()
        };
        input
    }

    fn head(down: f32) -> Pose {
        let turn = Quat::from_axis_angle(Vec3::new(1.0, 0.0, 0.0), -down.to_radians());
        Pose::new(Vec3::new(0.0, 1.6, 0.0), turn)
    }

    fn seen(down: f32, input: &InputState, hand: Eye, slack: usize) -> bool {
        let seat = Seat::of(head(down), input, hand, Look::Watch);
        seat.is_some_and(|s| s.watched(&s.dial([0.0; 2], SIZE), slack))
    }

    /// Seja qual for a volta do braço, o holograma inteiro fica de um lado dele, e o pulso fora do holograma.
    #[test]
    fn the_hologram_never_crosses_the_forearm() {
        for point in (0..360).step_by(10) {
            for roll in (0..360).step_by(15) {
                let mut input = hands(roll as f32);
                let turn = Quat::from_axis_angle(Vec3::FORWARD, (point as f32).to_radians());
                let held = &mut input.hands[0];
                let aim = held.aim.unwrap();
                held.aim = Some(Pose::new(aim.position, turn * aim.rotation));
                let seat = Seat::of(head(38.0), &input, Eye::Left, Look::Hologram).unwrap();
                let way = seat.aside(None);
                let dial = seat.dial(way, SIZE);
                // Nunca para baixo e para fora ao mesmo tempo.
                assert!(way[0] + way[1] >= 0.0);
                let along = [seat.along.dot(seat.right), seat.along.dot(seat.up)];
                if along[0].hypot(along[1]) < 0.2 {
                    continue;
                }
                // De que lado da linha do antebraço está cada canto.
                let sides = [(0.0, 0.0), (1.0, 0.0), (0.0, 1.0), (1.0, 1.0)].map(|(x, y)| {
                    let at = [(x - dial.root[0]) * SIZE[0], (dial.root[1] - y) * SIZE[1]];
                    (along[0] * at[1] - along[1] * at[0]) / along[0].hypot(along[1])
                });
                let one = sides[0].signum();
                assert!(sides.iter().all(|s| s * one > CLEAR - 1e-3), "{sides:?}");
            }
        }
    }

    #[test]
    fn a_finger_from_the_front_taps_once() {
        let dial = Dial {
            center: Vec3::new(0.0, 1.3, -0.4),
            right: Vec3::RIGHT,
            up: Vec3::UP,
            size: SIZE,
            root: [0.5; 2],
            shown: 1.0,
        };
        let mut poke = Poke::default();
        let mut at = |out: f32, x: f32, trigger: f32| {
            let grip = Pose::new(Vec3::new(x, 1.35, -0.4 + out + TIP_AHEAD), Quat::IDENTITY);
            let hand = HandInput {
                grip: Some(Grip {
                    pose: grip,
                    velocity: None,
                    angular_velocity: None,
                }),
                aim: Some(grip),
                trigger,
                ..Default::default()
            };
            poke.step(Some(&dial), &hand, 0.0)
        };
        assert_eq!(at(0.2, 0.05, 0.0), Poked::default());
        assert!(at(0.03, 0.05, 0.0).at.is_some());
        let [x, y] = at(-0.002, 0.05, 0.0).press.unwrap();
        assert!((x - 0.75).abs() < 1e-3 && (y - 0.25).abs() < 1e-3);
        // Ficar encostado, ou tremer, não repete.
        assert!(at(-0.01, 0.05, 0.0).press.is_none() && at(0.008, 0.05, 0.0).press.is_none());
        assert!(at(0.0, 0.05, 0.0).press.is_none());
        at(0.02, 0.05, 0.0);
        assert!(at(0.0, 0.05, 0.0).press.is_some());
        // Com o gatilho apertado, por trás ou pela beira, nada.
        at(0.02, 0.05, 1.0);
        assert!(at(0.0, 0.05, 1.0).press.is_none());
        at(-0.03, 0.05, 0.0);
        assert!(at(0.0, 0.05, 0.0).press.is_none());
        at(0.02, 0.3, 0.0);
        assert!(at(0.0, 0.05, 0.0).press.is_none());
    }

    #[test]
    fn pieces_go_where_the_person_wants_and_keep_their_taps() {
        const MAP: Patch = Patch {
            name: "map",
            from: [0.8, 0.0, 0.1, 0.2],
            to: [0.0, 0.0, 0.5, 0.4],
            flush: false,
            over: &[],
            taps: &[Tap {
                area: [0.0, 0.0, 1.0, 0.5],
                does: "map.open",
            }],
        };
        let life = Patch {
            name: "life",
            to: [0.5, 0.0, 0.5, 0.1],
            taps: &[],
            ..MAP
        };
        let places = [
            ("map".to_string(), Some([0.5, 0.5, 0.25])),
            ("life".to_string(), None),
        ];
        let now = arranged(&[MAP, life], &places);
        assert_eq!(now.len(), 1);
        assert_eq!(now[0].to, [0.5, 0.5, 0.25, 0.2]);
        assert_eq!(tapped(&now, [0.6, 0.55]), Some("map.open"));
        assert_eq!(tapped(&now, [0.6, 0.65]), None);
        assert_eq!(tapped(&now, [0.1, 0.1]), None);
        assert_eq!(arranged(&[MAP, life], &[]), [MAP, life]);
    }

    #[test]
    fn the_window_ends_where_the_pieces_do() {
        let piece = |name, y, flush| Patch {
            name,
            from: [0.0, 0.0, 0.5, 0.2],
            to: [0.0, y, 1.0, 0.4],
            flush,
            over: &[],
            taps: &[],
        };
        let mut all = [piece("map", 0.0, false), piece("mission", 0.5, true)];
        let there = |start, end| Found {
            start,
            end,
            ..Found::default()
        };
        assert_eq!(used(&all, &[]), [0.0; 2]);
        let found = [("map", there(0.0, 1.0)), ("mission", there(0.42, 0.5))];
        let [end, empty] = used(&all, &found);
        assert!((end - 0.7).abs() < 1e-5 && (empty - 0.2).abs() < 1e-5);
        assert_eq!(
            used(&all, &[found[0], ("mission", there(1.0, 0.0))]),
            [0.4, 0.0]
        );
        // Coberto por um aviso, ele não conta.
        all[1].to = [0.0; 4];
        assert_eq!(used(&all, &found)[0], 0.4);
    }

    #[test]
    fn a_notice_takes_its_place_while_it_lasts() {
        let piece = |name, over| Patch {
            name,
            from: [0.1; 4],
            to: [0.2; 4],
            flush: false,
            over,
            taps: &[],
        };
        let all = || vec![piece("mission", &[]), piece("job", &["mission"])];
        let names = |n: &Notices| {
            let now = n.applied(all());
            now.iter()
                .map(|p| (p.name, p.to[2] > 0.0))
                .collect::<Vec<_>>()
        };
        let start = Instant::now();
        let at = |ms| start + Duration::from_millis(ms);
        let mut n = Notices::default();
        assert!(!n.step(at(0), Some(&[])));
        assert_eq!(names(&n), [("mission", true)]);
        // Duas vibrações, e só.
        assert!(n.step(at(100), Some(&["job"])));
        assert!(!n.step(at(200), Some(&["job"])) && !n.step(at(300), None));
        assert!(n.step(at(330), None) && !n.step(at(340), None));
        // A missão não volta para a tela: só fica coberta.
        assert_eq!(names(&n), [("mission", false), ("job", true)]);
        // Uma piscada não o tira dali, nem o anuncia outra vez.
        assert!(!n.step(at(600), Some(&[])) && !n.step(at(700), Some(&["job"])));
        assert!(!n.step(at(1400), Some(&[])));
        assert_eq!(names(&n), [("mission", true)]);
    }

    #[test]
    fn it_shows_only_with_the_back_of_the_hand_and_the_eyes_on_it() {
        // Com o braço cruzado, as costas da mão ficam para a frente; girar 180 graus as vira para o peito.
        let shows = |down, roll, slack| seen(down, &hands(roll), Eye::Left, slack);
        let facing = (0..360)
            .step_by(5)
            .filter(|r| shows(38.0, *r as f32, 0))
            .count();
        assert!((10..=21).contains(&facing), "{facing}");
        let best = (0..360)
            .step_by(5)
            .map(|r| r as f32)
            .filter(|r| shows(38.0, *r, 0));
        let best = best.clone().sum::<f32>() / best.count() as f32;
        assert!(shows(38.0, best, 0));
        assert!(!shows(38.0, best + 180.0, 0), "a palma");
        assert!(!shows(0.0, best, 0), "olhando para a frente");
        // Já à vista, aguenta um pouco mais.
        assert!(!shows(9.0, best, 0) && shows(9.0, best, 1));
        assert!(!seen(38.0, &hands(best), Eye::Right, 0));
    }

    #[test]
    fn the_hologram_comes_with_the_palm_and_the_watch_with_the_back() {
        for hand in [Eye::Left, Eye::Right] {
            for roll in 0..360 {
                let mut input = hands(roll as f32);
                input.hands[1] = input.hands[0];
                let shows = |look| {
                    let seat = Seat::of(head(38.0), &input, hand, look).unwrap();
                    seat.watched(&seat.dial([0.0; 2], SIZE), 0)
                };
                let both = [Look::Watch, Look::Hologram].map(shows);
                assert!(!(both[0] && both[1]));
                input = hands(roll as f32 + 180.0);
                input.hands[1] = input.hands[0];
                let seat = Seat::of(head(38.0), &input, hand, Look::Hologram).unwrap();
                assert_eq!(both[0], seat.watched(&seat.dial([0.0; 2], SIZE), 0));
            }
        }
    }

    /// Com o braço em pé, o holograma fica do lado da mão que o toca, e não pula com um tremor.
    #[test]
    fn an_upright_arm_keeps_the_hologram_on_the_inner_side() {
        let way = |lean: f32, now| {
            let mut input = hands(0.0);
            let up = Quat::from_axis_angle(Vec3::new(1.0, 0.0, 0.0), 90f32.to_radians());
            let turn = Quat::from_axis_angle(Vec3::FORWARD, lean.to_radians());
            let aim = input.hands[0].aim.unwrap();
            input.hands[0].aim = Some(Pose::new(aim.position, turn * up));
            input.hands[1] = input.hands[0];
            [Eye::Left, Eye::Right].map(|hand| {
                let seat = Seat::of(head(20.0), &input, hand, Look::Hologram).unwrap();
                seat.aside(now)
            })
        };
        for lean in [-20.0, 0.0, 20.0] {
            let [left, right] = way(lean, None);
            assert!(left[0] > 0.8 && right[0] < -0.8, "{left:?} {right:?}");
        }
        let [first, _] = way(40.0, None);
        for lean in 40..52 {
            let [left, _] = way(lean as f32, Some(first));
            assert!(left[0] * first[0] + left[1] * first[1] > 0.9, "{lean}");
        }
    }

    #[test]
    fn it_fades_where_it_was() {
        let roll = (0..360)
            .map(|r| r as f32)
            .find(|r| seen(38.0, &hands(*r + 20.0), Eye::Left, 0))
            .unwrap()
            + 20.0;
        let (mut g, start) = (Glance::default(), Instant::now());
        let mut at = |ms: u64, down: f32| {
            let now = start + Duration::from_millis(ms);
            g.step(
                now,
                Some(head(down)),
                &hands(roll),
                Eye::Left,
                (Look::Watch, 1.0),
            )
        };
        assert!(at(0, 0.0).is_none());
        at(10, 38.0);
        let half = at(85, 38.0).unwrap();
        assert!((half.shown - 0.5).abs() < 0.01);
        assert_eq!(at(180, 38.0).unwrap().shown, 1.0);
        let going = at(255, 0.0).unwrap();
        assert!((going.shown - 0.5).abs() < 0.01 && going.center == half.center);
        assert!(at(350, 0.0).is_none() && at(360, 0.0).is_none());
    }

    #[test]
    fn each_direction_lands_on_its_place_of_the_dial() {
        let n = Vec3::new(0.2, 0.5, 0.8).normalized().unwrap();
        let right = Vec3::UP.cross(n).normalized().unwrap();
        let dial = Dial {
            center: Vec3::new(0.1, 1.3, -0.4),
            right,
            up: n.cross(right),
            size: SIZE,
            root: [0.5; 2],
            shown: 0.7,
        };
        let eye = head(30.0);
        let rows = dial.seen_by(eye);
        assert_eq!(rows[0][3], 0.7);
        for (a, b) in [(0.5, 0.5), (0.0, 0.0), (1.0, 0.25)] {
            let point =
                dial.center + dial.right * ((a - 0.5) * SIZE[0]) + dial.up * ((0.5 - b) * SIZE[1]);
            let p = eye.inverse().transform_point(point);
            let (x, y) = (-p.x / p.z, -p.y / p.z);
            let [i, j, w] = rows.map(|r| r[0] * x + r[1] * y + r[2]);
            assert!(w > 0.0 && (i / w - a).abs() < 1e-4 && (j / w - b).abs() < 1e-4);
        }
    }
}
