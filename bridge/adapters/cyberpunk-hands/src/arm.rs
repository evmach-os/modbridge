//! O braço em primeira pessoa levado até a mão do usuário.
//!
//! A animação do jogo continua valendo (dedos, recuo, recarga): muda só para onde o ombro, o cotovelo e o pulso giram. A
//! arma está presa à mão e vai junto. Nada estica: longe demais, o braço para no alcance dele.

use mb_vr::hands::WorldView;
use mb_vr::math::{Pose, Quat, Vec3};

use crate::aim::{between, name};
use crate::hand::{Hand, mix};

/// Um osso na pose do jogo, contado a partir do osso pai.
#[repr(C, align(16))]
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Bone {
    pub position: [f32; 4],
    pub rotation: [f32; 4],
    pub scale: [f32; 4],
}
const _: () = assert!(size_of::<Bone>() == 48);

/// Mais fundo que isto na árvore de ossos não é um corpo.
const DEPTH: usize = 32;
/// Do pulso (o osso da mão) até a palma, onde fica o controle.
const PALM: f32 = 0.08;
/// Dos ossos da mão até a palma, onde o controle encosta.
const DEEP: f32 = 0.02;
/// Mãos animadas mais perto que isto seguram a mesma arma.
const SAME_WEAPON: f32 = 0.5;
/// Numa arma longa, a outra mão fica mais longe, mas à frente (cosseno).
const LONG_WEAPON: f32 = 0.85;
const LONG_LINE: f32 = 0.8;
/// O braço nunca fica totalmente reto: o cotovelo perderia o lado.
const STRETCH: f32 = 0.995;
/// Quanto um braço pode crescer para a mão chegar ao lugar: o do V é mais curto que muitos. Mais que isto se nota, e então é
/// melhor a mão ficar a alguns centímetros.
const LONGER: f32 = 1.10;
/// Quanto a clavícula gira para levar o ombro à frente, em radianos: 30 graus, o que uma pessoa consegue.
const SHRUG: f32 = 0.52;

/// Ombro, cotovelo e pulso.
pub type Arm = [usize; 3];

pub(crate) const FINGERS: usize = 20;
/// Todos os ossos que [`follow`] pode mudar cabem aqui.
pub const TOUCHED: usize = 6 + 2 + 2 * FINGERS;

/// Onde estão, num esqueleto, os ossos que usamos.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Skeleton {
    pub count: usize,
    pub camera: usize,
    /// Esquerdo e direito.
    pub arms: [Arm; 2],
    /// Os mesmos dedos em cada mão. Vazio se algum faltar.
    fingers: Option<[[usize; FINGERS]; 2]>,
    /// Onde a arma e o que a outra mão segura ficam presos: esquerda e direita.
    held: Option<[usize; 2]>,
}

const CAMERA: u64 = name("Torso_fppCamera_Aim_JNT");
const ARMS: [[u64; 3]; 2] = [
    [name("LeftArm"), name("LeftForeArm"), name("LeftHand")],
    [name("RightArm"), name("RightForeArm"), name("RightHand")],
];

macro_rules! hand {
    ($side:literal) => {
        [
            name(concat!($side, "InHandThumb")),
            name(concat!($side, "HandThumb1")),
            name(concat!($side, "HandThumb2")),
            name(concat!($side, "InHandIndex")),
            name(concat!($side, "HandIndex1")),
            name(concat!($side, "HandIndex2")),
            name(concat!($side, "HandIndex3")),
            name(concat!($side, "InHandMiddle")),
            name(concat!($side, "HandMiddle1")),
            name(concat!($side, "HandMiddle2")),
            name(concat!($side, "HandMiddle3")),
            name(concat!($side, "InHandRing")),
            name(concat!($side, "HandRing1")),
            name(concat!($side, "HandRing2")),
            name(concat!($side, "HandRing3")),
            name(concat!($side, "InHandPinky")),
            name(concat!($side, "HandPinky1")),
            name(concat!($side, "HandPinky2")),
            name(concat!($side, "HandPinky3")),
            name(concat!($side, "Hand")),
        ]
    };
}
/// O último é a própria mão: preenche o lugar e nunca é espelhado como dedo.
const HANDS: [[u64; FINGERS]; 2] = [hand!("Left"), hand!("Right")];
const HELD: [u64; 2] = [name("WeaponLeft"), name("WeaponRight")];

impl Skeleton {
    /// O esqueleto do jogador em primeira pessoa: só ele tem o osso da câmera e os dois braços inteiros.
    pub fn find(names: &[u64], parents: &[i16]) -> Option<Self> {
        let at = |name: u64| names.iter().position(|n| *n == name);
        let parent = |i: usize| usize::try_from(*parents.get(i)?).ok();
        let mut arms = [[0; 3]; 2];
        for (arm, names) in arms.iter_mut().zip(ARMS) {
            let [upper, fore, hand] = [at(names[0])?, at(names[1])?, at(names[2])?];
            if parent(fore)? != upper || parent(hand)? != fore {
                return None;
            }
            *arm = [upper, fore, hand];
        }
        let mut fingers = [[0; FINGERS]; 2];
        let mut all = true;
        for (to, name) in fingers.iter_mut().flatten().zip(HANDS.iter().flatten()) {
            match at(*name) {
                Some(i) => *to = i,
                None => all = false,
            }
        }
        let held = at(HELD[0]).zip(at(HELD[1])).map(|(l, r)| [l, r]);
        Some(Self {
            count: names.len(),
            camera: at(CAMERA)?,
            arms,
            fingers: all.then_some(fingers),
            held,
        })
    }

    /// Os ossos dos dedos de cada mão: 3 do polegar e 4 de cada um dos outros.
    pub fn digits(&self) -> Option<[[usize; FINGERS]; 2]> {
        self.fingers
    }

    /// Dá para pôr a arma na mão esquerda?
    pub fn can_mirror(&self) -> bool {
        self.fingers.is_some() && self.held.is_some()
    }

    /// Os ossos que [`follow`] pode mudar.
    pub fn touched(&self) -> impl Iterator<Item = usize> {
        let arms = self.arms.into_iter().flatten();
        let fingers = self.fingers.into_iter().flatten().flatten();
        arms.chain(fingers).chain(self.held.into_iter().flatten())
    }
}

/// Um osso contado a partir do corpo. `None` = a árvore ou a pose não faz sentido.
pub(crate) fn model(bones: &[Bone], parents: &[i16], bone: usize) -> Option<Pose> {
    let mut out = Pose::IDENTITY;
    let mut at = bone;
    for _ in 0..DEPTH {
        let b = bones.get(at)?;
        let [x, y, z, _] = b.position;
        let [i, j, k, r] = b.rotation;
        let length = i * i + j * j + k * k + r * r;
        if !(0.9..1.1).contains(&length) || !(x + y + z).is_finite() {
            return None;
        }
        out = Pose::new(Vec3::new(x, y, z), Quat::new(i, j, k, r)) * out;
        match usize::try_from(*parents.get(at)?) {
            Ok(parent) => at = parent,
            Err(_) => return Some(out),
        }
    }
    None
}

/// Na animação, as duas mãos seguram a arma?
pub fn both_hold(bones: &[Bone], parents: &[i16], s: &Skeleton) -> bool {
    let [left, right] = s.arms.map(|a| model(bones, parents, a[2]));
    // O jogo só tem animações de destro.
    right.zip(left).is_some_and(|(r, l)| same_weapon(r, l))
}

/// As duas mãos animadas seguram a mesma arma? A arma aponta para a frente do corpo.
fn same_weapon(held: Pose, helper: Pose) -> bool {
    let way = helper.position - held.position;
    let far = way.length();
    far < SAME_WEAPON || far < LONG_WEAPON && way.y > far * LONG_LINE
}

/// Como levar a arma até a mão.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct How {
    pub left_handed: bool,
    /// Troca as mãos: a esquerda segura a arma como a direita a segurava.
    pub mirror: bool,
    /// Para onde o corpo está virado, no mundo.
    pub body: Quat,
    /// 1 = o cano aponta para onde a mão aponta, como quer que a animação segure a arma (relaxada, ela fica uns 30° torta);
    /// 0 = a mão só gira a animação, como numa recarga.
    pub level: f32,
}

/// O corpo a pé: só gira na horizontal, e olha para onde a câmera do jogo olha.
pub fn on_foot(view: &WorldView) -> Quat {
    let front = view.aim.rotate(Vec3::new(0.0, 1.0, 0.0));
    Quat::from_axis_angle(Vec3::new(0.0, 0.0, 1.0), (-front.x).atan2(front.y))
}

/// O coice levanta o cano até isto, em radianos; o resto do que a animação gira não é da mão do usuário.
const KICK: f32 = 0.26;

/// A direção da arma animada que deve cair sobre a da mão, a partir do corpo. `weapon` é o osso em que a arma fica presa: o
/// cano é o +Y dele, e o topo, o +Z.
fn stance(aim: Quat, weapon: Quat, level: f32) -> Quat {
    let front = (aim.conjugate() * weapon).rotate(Vec3::new(0.0, 1.0, 0.0));
    let up = front.z.clamp(-1.0, 1.0).asin().clamp(0.0, KICK);
    let kick = Quat::from_axis_angle(Vec3::new(1.0, 0.0, 0.0), up);
    mix(aim, weapon * kick.conjugate(), level.clamp(0.0, 1.0))
}

/// Leva a mão da arma até `hand`, no mundo. Quem segura a arma junto vai com ela.
pub fn follow(
    bones: &mut [Bone],
    parents: &[i16],
    s: &Skeleton,
    limbs: &[Limb; 2],
    view: &WorldView,
    hand: Pose,
    how: &How,
) -> Option<()> {
    if how.left_handed && how.mirror {
        return follow_mirrored(bones, parents, s, limbs, view, hand, how);
    }
    let armed = usize::from(!how.left_handed);
    let camera = model(bones, parents, s.camera)?;
    let [main, other] = [armed, 1 - armed].map(|a| s.arms[a]);
    let (held, helper) = (
        model(bones, parents, main[2])?,
        model(bones, parents, other[2])?,
    );
    let gun = s.held.and_then(|h| model(bones, parents, h[1]));
    let gun = gun.map(|g| g.rotation);
    let target = target(view, hand, camera.position, held, gun, how);
    // Quem segurava a arma junto continua segurando no mesmo lugar dela.
    let together = same_weapon(held, helper).then(|| target * held.inverse() * helper);
    limbs[armed].extend(bones, parents, target.position)?;
    let reached = reach(bones, parents, main, target)?;
    if let Some(mut t) = together {
        t.position = t.position + (reached - target.position);
        limbs[1 - armed].extend(bones, parents, t.position)?;
        reach(bones, parents, other, t)?;
    }
    Some(())
}

/// O jogo só tem animações de destro. Aqui as mãos trocam de lado por um espelho em pé, ao longo da arma: cada uma faz o que
/// a outra fazia. A arma não é espelhada (a escrita dela ficaria ao contrário): só muda de mão.
fn follow_mirrored(
    bones: &mut [Bone],
    parents: &[i16],
    s: &Skeleton,
    limbs: &[Limb; 2],
    view: &WorldView,
    hand: Pose,
    how: &How,
) -> Option<()> {
    let ([left, right], fingers, held) = (s.arms, s.fingers?, s.held?);
    let camera = model(bones, parents, s.camera)?;
    let hands = (
        model(bones, parents, left[2])?,
        model(bones, parents, right[2])?,
    );
    let things = (
        model(bones, parents, held[0])?,
        model(bones, parents, held[1])?,
    );
    let flip = Flip::between(bones, &fingers)?;
    let together = same_weapon(hands.1, hands.0);

    let gun = things.1.position.x;
    let gripping = flip.pose(hands.1, gun);
    let turned = Some(things.1.rotation);
    let mut target = target(view, hand, camera.position, gripping, turned, how);
    limbs[0].extend(bones, parents, target.position)?;
    target.position = reach(bones, parents, left, target)?;
    // O que a arma andou e girou.
    let moved = target * gripping.inverse();
    let other = if together {
        moved * flip.pose(hands.0, gun)
    } else {
        flip.pose(hands.0, camera.position.x)
    };
    limbs[1].extend(bones, parents, other.position)?;
    reach(bones, parents, right, other)?;
    for i in 0..FINGERS - 1 {
        let [l, r] = [fingers[0][i], fingers[1][i]];
        let (a, b) = (bones[l].rotation, bones[r].rotation);
        (bones[l].rotation, bones[r].rotation) = (flip.local(b), flip.local(a));
    }
    put(bones, parents, held[1], moved * things.1)?;
    if together {
        put(bones, parents, held[0], moved * things.0)?;
    }
    Some(())
}

/// Põe um osso em `at`, contado a partir do corpo.
pub(crate) fn put(bones: &mut [Bone], parents: &[i16], bone: usize, at: Pose) -> Option<()> {
    let local = match usize::try_from(*parents.get(bone)?) {
        Ok(parent) => model(bones, parents, parent)?.inverse() * at,
        Err(_) => at,
    };
    let (p, q) = (local.position, local.rotation.normalized());
    if !p.is_finite() || !(q.x + q.y + q.z + q.w).is_finite() {
        return None;
    }
    let b = bones.get_mut(bone)?;
    b.position = [p.x, p.y, p.z, b.position[3]];
    b.rotation = [q.x, q.y, q.z, q.w];
    Some(())
}

/// Como os eixos dos ossos de uma mão viram os da outra: o sinal de cada eixo.
#[derive(Debug, Clone, Copy, PartialEq)]
struct Flip([f32; 3]);

impl Flip {
    /// Descobre comparando onde os mesmos dedos ficam nas duas mãos.
    fn between(bones: &[Bone], [left, right]: &[[usize; FINGERS]; 2]) -> Option<Self> {
        let error = |[x, y, z]: [f32; 3]| {
            let pairs = left.iter().zip(right).take(FINGERS - 1);
            pairs.fold(0.0, |sum, (&l, &r)| {
                let ([a, b, c, _], [d, e, f, _]) = (bones[l].position, bones[r].position);
                sum + (a - x * d).abs() + (b - y * e).abs() + (c - z * f).abs()
            })
        };
        let options = [
            [-1.0, 1.0, 1.0],
            [1.0, -1.0, 1.0],
            [1.0, 1.0, -1.0],
            [-1.0; 3],
        ];
        let best = options
            .into_iter()
            .min_by(|a, b| error(*a).total_cmp(&error(*b)))?;
        // Mãos diferentes demais: melhor não espelhar.
        (error(best) < FINGERS as f32 * 0.01).then_some(Self(best))
    }

    /// Meia-volta equivalente ao espelho dos eixos, sem o espelho.
    fn half_turn(self) -> Quat {
        match self.0 {
            [x, y, _] if x < 0.0 && y > 0.0 => Quat::new(1.0, 0.0, 0.0, 0.0),
            [x, _, _] if x < 0.0 => Quat::IDENTITY,
            [_, y, _] if y < 0.0 => Quat::new(0.0, 1.0, 0.0, 0.0),
            _ => Quat::new(0.0, 0.0, 1.0, 0.0),
        }
    }

    /// Uma mão vista no espelho em pé que corta o corpo em `x`, com os eixos da outra mão.
    fn pose(self, p: Pose, x: f32) -> Pose {
        let at = Vec3::new(2.0 * x - p.position.x, p.position.y, p.position.z);
        let turn = Quat::new(1.0, 0.0, 0.0, 0.0) * p.rotation * self.half_turn();
        Pose::new(at, turn.normalized())
    }

    /// O giro de um dedo, para o mesmo dedo da outra mão.
    fn local(self, [i, j, k, w]: [f32; 4]) -> [f32; 4] {
        let [x, y, z] = self.0;
        [-x * i, -y * j, -z * k, w]
    }
}

/// O corpo do jogador no mundo.
#[derive(Debug, Clone, Copy)]
pub struct Body {
    turn: Quat,
    /// Os olhos, no mundo e a partir do corpo.
    eyes: Vec3,
    camera: Vec3,
}

impl Body {
    /// `turn` = para onde ele está virado, como em [`How::body`].
    pub fn new(
        bones: &[Bone],
        parents: &[i16],
        s: &Skeleton,
        view: &WorldView,
        turn: Quat,
    ) -> Option<Self> {
        Some(Self {
            turn,
            eyes: view.place(Pose::IDENTITY, &crate::axes()).position,
            camera: model(bones, parents, s.camera)?.position,
        })
    }

    /// Os olhos do usuário agora, com a cabeça onde ela está, a partir do corpo.
    pub fn eye(&self, view: &WorldView) -> Vec3 {
        self.inside(view.camera).position
    }

    /// Do mundo para o corpo.
    fn inside(&self, p: Pose) -> Pose {
        let back = self.turn.conjugate();
        Pose::new(
            self.camera + back.rotate(p.position - self.eyes),
            back * p.rotation,
        )
    }

    /// Do corpo para o mundo.
    pub fn outside(&self, p: Vec3) -> Vec3 {
        self.eyes + self.turn.rotate(p - self.camera)
    }
}

/// Leva uma mão sem arma até o controle. `place` = onde a empunhadura está e para onde ela aponta, no mundo; `weight`: 0 = fica
/// na animação, 1 = vai até o controle. Devolve quanto faltou do pulso desenhado até onde ele devia estar, a partir do corpo.
pub fn follow_free(
    bones: &mut [Bone],
    parents: &[i16],
    limb: &Limb,
    hand: &Hand,
    body: &Body,
    place: Pose,
    weight: f32,
) -> Option<Vec3> {
    let arm = limb.arm;
    let animated = model(bones, parents, arm[2])?;
    let place = body.inside(place);
    let palm = Vec3::new(DEEP * hand.palm(), PALM, 0.0);
    let to = Pose::new(
        place.position - place.rotation.rotate(palm),
        hand.wrist(place.rotation),
    );
    let blended = Pose::new(
        animated.position.lerp(to.position, weight),
        mix(animated.rotation, to.rotation, weight),
    );
    limb.extend(bones, parents, blended.position)?;
    let reached = reach(bones, parents, arm, blended)?;
    Some(to.position - reached)
}

/// Um braço como a animação o deixou. Tudo o que o alonga parte daqui: dois ajustes no mesmo quadro não se somam.
#[derive(Clone, Copy)]
pub struct Limb {
    pub arm: Arm,
    /// A clavícula. `None` = o ombro não se mexe.
    shoulder: Option<usize>,
    saved: [Option<Bone>; 4],
}

impl Limb {
    pub fn new(bones: &[Bone], arm: Arm, shoulder: Option<usize>) -> Self {
        let [a, b, c] = arm;
        Self {
            arm,
            shoulder,
            saved: [shoulder, Some(a), Some(b), Some(c)].map(|i| bones.get(i?).copied()),
        }
    }

    /// Prepara o braço para chegar a `to`, contado a partir do corpo: o ombro vai à frente, e só o que ainda faltar o estica.
    pub(crate) fn extend(&self, bones: &mut [Bone], parents: &[i16], to: Vec3) -> Option<()> {
        let [a, b, c] = self.arm;
        for (i, bone) in [self.shoulder, Some(a), Some(b), Some(c)]
            .into_iter()
            .zip(self.saved)
        {
            if let Some((i, bone)) = i.zip(bone) {
                *bones.get_mut(i)? = bone;
            }
        }
        if let Some(shoulder) = self.shoulder {
            shrug(bones, parents, shoulder, self.arm, to)?;
        }
        lengthen(bones, parents, self.arm, to)
    }
}

/// Gira a clavícula só o bastante para o braço alcançar `to`, até [`SHRUG`].
fn shrug(bones: &mut [Bone], parents: &[i16], shoulder: usize, arm: Arm, to: Vec3) -> Option<()> {
    let at = model(bones, parents, shoulder)?;
    let [a, b, c] = arm.map(|i| model(bones, parents, i));
    let (a, b, c) = (a?.position, b?.position, c?.position);
    let whole = (a.distance(b) + b.distance(c)) * STRETCH;
    if a.distance(to) <= whole {
        return Some(());
    }
    let bone = a - at.position;
    let Some((from, want)) = bone.normalized().zip((to - at.position).normalized()) else {
        return Some(());
    };
    let angle = from.dot(want).clamp(-1.0, 1.0).acos();
    if angle < 1e-3 {
        return Some(());
    }
    let full = between(from, want);
    let turn = |part: f32| mix(Quat::IDENTITY, full, part);
    // O menor giro que alcança: a distância só diminui no caminho.
    let (mut low, mut high) = (0.0, (SHRUG / angle).min(1.0));
    for _ in 0..8 {
        let middle = (low + high) / 2.0;
        let there = at.position + turn(middle).rotate(bone);
        if there.distance(to) > whole {
            low = middle;
        } else {
            high = middle;
        }
    }
    let rotation = (turn(high) * at.rotation).normalized();
    put(bones, parents, shoulder, Pose::new(at.position, rotation))
}

/// Estica o braço o quanto falta para chegar a `to`, até [`LONGER`] vezes. Perto, não muda nada.
fn lengthen(bones: &mut [Bone], parents: &[i16], [upper, fore, hand]: Arm, to: Vec3) -> Option<()> {
    let [a, b, c] = [upper, fore, hand].map(|i| model(bones, parents, i));
    let (a, b, c) = (a?.position, b?.position, c?.position);
    let whole = (a.distance(b) + b.distance(c)) * STRETCH;
    let more = (a.distance(to) / whole).clamp(1.0, LONGER);
    if more > 1.0 {
        for bone in [fore, hand] {
            for v in &mut bones[bone].position[..3] {
                *v *= more;
            }
        }
    }
    Some(())
}

/// Onde o pulso tem de ficar, contado a partir do corpo.
fn target(
    view: &WorldView,
    hand: Pose,
    camera: Vec3,
    animated: Pose,
    weapon: Option<Quat>,
    how: &How,
) -> Pose {
    let to_body = how.body.conjugate();
    let eyes = view.place(Pose::IDENTITY, &crate::axes()).position;
    let palm = hand.rotation.rotate(Vec3::new(0.0, PALM, 0.0));
    // A animação pronta aponta a arma para o meio da tela; a relaxada, não.
    let aim = to_body * view.aim;
    let held = weapon.map_or(aim, |w| stance(aim, w, how.level));
    let turn = to_body * hand.rotation * held.conjugate();
    Pose::new(
        camera + to_body.rotate(hand.position - palm - eyes),
        (turn * animated.rotation).normalized(),
    )
}

/// Leva o pulso até `target`. Devolve até onde ele chegou.
pub(crate) fn reach(bones: &mut [Bone], parents: &[i16], arm: Arm, target: Pose) -> Option<Vec3> {
    let [shoulder, elbow, wrist] = [0, 1, 2].map(|i| model(bones, parents, arm[i]));
    let (shoulder, elbow, wrist) = (shoulder?, elbow?, wrist?);
    let (upper, fore) = (
        elbow.position - shoulder.position,
        wrist.position - elbow.position,
    );
    let (a, b) = (upper.length(), fore.length());
    let way = target.position - shoulder.position;
    let line = way.normalized()?;
    if !target.position.is_finite() || a < 0.01 || b < 0.01 {
        return None;
    }
    let far = way.length().clamp((a - b).abs() + 0.01, (a + b) * STRETCH);
    // O cotovelo fica do lado em que a animação o deixou.
    let side = |v: Vec3| (v - line * v.dot(line)).normalized();
    let side = side(upper).or_else(|| side(Vec3::new(0.0, 0.0, -1.0)))?;
    let along = (a * a - b * b + far * far) / (2.0 * far);
    let out = (a * a - along * along).max(0.0).sqrt();
    let new_elbow = line * along + side * out;
    let end = line * far;

    let turn = between(upper.normalized()?, new_elbow.normalized()?);
    let new_upper = turn * shoulder.rotation;
    let bent = turn.rotate(fore).normalized()?;
    let new_fore = between(bent, (end - new_elbow).normalized()?) * turn * elbow.rotation;
    let parent = shoulder.rotation * quat(bones[arm[0]].rotation).conjugate();
    let new = [
        parent.conjugate() * new_upper,
        new_upper.conjugate() * new_fore,
        new_fore.conjugate() * target.rotation,
    ]
    .map(Quat::normalized);
    if !new.iter().all(|q| (q.x + q.y + q.z + q.w).is_finite()) {
        return None;
    }
    for (bone, q) in arm.into_iter().zip(new) {
        bones[bone].rotation = [q.x, q.y, q.z, q.w];
    }
    Some(shoulder.position + end)
}

pub(crate) fn quat([x, y, z, w]: [f32; 4]) -> Quat {
    Quat::new(x, y, z, w)
}

#[cfg(test)]
mod tests {
    use super::*;

    const Z: Vec3 = Vec3::new(0.0, 0.0, 1.0);

    fn limbs(bones: &[Bone], s: &Skeleton) -> [Limb; 2] {
        s.arms.map(|a| Limb::new(bones, a, None))
    }

    /// Quadril, câmera e os dois braços, com giros quaisquer em cada osso.
    fn body() -> (Vec<Bone>, Vec<i16>, Skeleton) {
        let mut names = vec![name("Root"), name("Torso_fppCamera_Aim_JNT")];
        let mut parents = vec![-1i16, 0];
        let bone = |p: [f32; 3], axis: Vec3, angle: f32| {
            let q = Quat::from_axis_angle(axis, angle);
            Bone {
                position: [p[0], p[1], p[2], 1.0],
                rotation: [q.x, q.y, q.z, q.w],
                scale: [1.0; 4],
            }
        };
        let x = Vec3::new(1.0, 0.0, 0.0);
        let mut bones = vec![bone([0.0; 3], Z, 0.3), bone([0.0, 0.05, 1.7], x, 0.0)];
        for (side, arm) in [-1.0f32, 1.0].into_iter().zip(ARMS) {
            let first = bones.len() as i16;
            names.extend(arm);
            parents.extend([0, first, first + 1]);
            bones.push(bone([0.2 * side, 0.0, 1.45], x, -0.4));
            bones.push(bone([0.0, 0.29, 0.0], Z, 0.5 * side));
            bones.push(bone([0.0, 0.27, 0.0], x, 0.8));
        }
        let s = Skeleton::find(&names, &parents).unwrap();
        (bones, parents, s)
    }

    fn view(yaw: f32) -> WorldView {
        let q = Quat::from_axis_angle(Z, yaw);
        WorldView {
            camera: Pose::new(Vec3::new(50.0, -20.0, 5.0), q),
            aim: q,
            head: Pose::IDENTITY,
        }
    }

    fn how(v: &WorldView, left: bool) -> How {
        How {
            left_handed: left,
            mirror: left,
            body: on_foot(v),
            level: 0.0,
        }
    }

    #[test]
    fn a_relaxed_gun_points_where_the_hand_does() {
        // Como medido no jogo: 30 graus para o lado e 7 para baixo. E pronta, e no coice.
        let x = Vec3::new(1.0, 0.0, 0.0);
        let turned = |yaw: f32, pitch: f32| {
            Quat::from_axis_angle(Z, yaw.to_radians())
                * Quat::from_axis_angle(x, pitch.to_radians())
        };
        for left in [false, true] {
            for (yaw, pitch, kick) in [(30.0, -7.0, 0.0), (0.0, 0.0, 0.0), (0.0, 10.0, 10.0)] {
                let (mut bones, parents, s) = armed_body();
                let v = view(0.9);
                let gun = s.held.unwrap()[1];
                let at = model(&bones, &parents, gun).unwrap().position;
                put(&mut bones, &parents, gun, Pose::new(at, turned(yaw, pitch))).unwrap();
                let hand = Pose::new(
                    v.place(
                        Pose::new(Vec3::new(0.1, -0.2, -0.3), Quat::IDENTITY),
                        &crate::axes(),
                    )
                    .position,
                    on_foot(&v) * turned(-20.0, 15.0),
                );
                let how = How {
                    level: 1.0,
                    ..how(&v, left)
                };
                let limbs = limbs(&bones, &s);
                follow(&mut bones, &parents, &s, &limbs, &v, hand, &how).unwrap();
                let got = model(&bones, &parents, gun).unwrap().rotation;
                let want = turned(-20.0, 15.0) * turned(0.0, kick);
                let same = (got.conjugate() * want).w.abs();
                assert!(same > 0.9999, "{left} {yaw} {pitch}: {same}");
            }
        }
    }

    #[test]
    fn in_a_seat_the_body_does_not_follow_the_camera() {
        // O corpo a 0,5 e a câmera virada mais 0,3: a mão continua onde o usuário a vê.
        let (start, parents, s) = body();
        let (rest, tree, digits) = crate::hand::tests::rest(true);
        let hand = Hand::find(&rest, &tree, 1, &digits, true).unwrap();
        let v = view(0.8);
        let turn = Quat::from_axis_angle(Z, 0.5);
        let mut bones = start.clone();
        let b = Body::new(&bones, &parents, &s, &v, turn).unwrap();
        let seen = Pose::new(Vec3::new(0.2, -0.25, -0.3), Quat::IDENTITY);
        let place = v.place(seen, &crate::axes());
        let limbs = limbs(&bones, &s);
        follow_free(&mut bones, &parents, &limbs[1], &hand, &b, place, 1.0).unwrap();
        let wrist = model(&bones, &parents, s.arms[1][2]).unwrap().position;
        let gap = b.outside(wrist).distance(place.position);
        assert!((gap - PALM.hypot(DEEP)).abs() < 1e-3, "{gap}");
    }

    #[test]
    fn only_the_first_person_player_is_found() {
        let (_, parents, s) = body();
        assert_eq!((s.camera, s.arms), (1, [[2, 3, 4], [5, 6, 7]]));
        let npc = [
            name("Root"),
            name("RightArm"),
            name("RightForeArm"),
            name("RightHand"),
        ];
        assert!(Skeleton::find(&npc, &parents).is_none());
    }

    #[test]
    fn the_wrist_goes_where_it_is_told_and_nothing_stretches() {
        let (start, parents, s) = body();
        for to in [[0.3, 0.3, 1.3], [0.0, 0.4, 1.6], [0.5, 0.1, 1.1]] {
            let mut bones = start.clone();
            let t = Pose::new(
                Vec3::new(to[0], to[1], to[2]),
                Quat::from_axis_angle(Z, 1.1),
            );
            let end = reach(&mut bones, &parents, s.arms[1], t).unwrap();
            let hand = model(&bones, &parents, s.arms[1][2]).unwrap();
            assert!(hand.position.distance(t.position) < 1e-4 && end.distance(t.position) < 1e-4);
            let turned = (hand.rotation.conjugate() * t.rotation).w.abs();
            assert!(turned > 0.9999, "{hand:?}");
            for (new, old) in bones.iter().zip(&start) {
                assert_eq!((new.position, new.scale), (old.position, old.scale));
            }
        }
    }

    #[test]
    fn too_far_the_arm_points_there() {
        let (mut bones, parents, s) = body();
        let shoulder = model(&bones, &parents, s.arms[1][0]).unwrap().position;
        let t = Pose::new(shoulder + Vec3::new(0.0, 3.0, 0.0), Quat::IDENTITY);
        let end = reach(&mut bones, &parents, s.arms[1], t).unwrap();
        assert!(
            end.distance(shoulder + Vec3::new(0.0, 0.56 * STRETCH, 0.0)) < 1e-3,
            "{end:?}"
        );
    }

    #[test]
    fn what_the_arm_does_not_reach_is_told() {
        let (start, parents, s) = body();
        let (rest, tree, digits) = crate::hand::tests::rest(true);
        let hand = Hand::find(&rest, &tree, 1, &digits, true).unwrap();
        let v = view(0.7);
        let arm = s.arms[1];
        let whole = 0.56 * STRETCH;
        // Do ombro para a frente: o que falta mais o pulso desenhado dá sempre o mesmo lugar em relação ao controle.
        let mut gaps = Vec::new();
        for ahead in [0.4, 0.55, 0.6, 0.9] {
            let mut bones = start.clone();
            let b = Body::new(&bones, &parents, &s, &v, on_foot(&v)).unwrap();
            let eyes = model(&bones, &parents, s.camera).unwrap().position;
            let shoulder = model(&bones, &parents, arm[0]).unwrap().position;
            let at = shoulder + Vec3::new(0.0, ahead + PALM, 0.0) - eyes;
            let seen = Pose::new(Vec3::new(at.x, at.z, -at.y), Quat::IDENTITY);
            let place = v.place(seen, &crate::axes());
            let limb = Limb::new(&bones, arm, None);
            let missing = follow_free(&mut bones, &parents, &limb, &hand, &b, place, 1.0).unwrap();
            let wrist = model(&bones, &parents, arm[2]).unwrap().position;
            let gap = b.inside(place).position - (wrist + missing);
            gaps.push(gap);
            let far = wrist.distance(shoulder);
            let limit = whole * LONGER;
            assert!((far - (wrist + missing).distance(shoulder).min(limit)).abs() < 2e-3);
            assert_eq!(
                missing.length() < 1e-3,
                ahead < limit - 0.01,
                "{ahead}: {missing:?}"
            );
        }
        assert!(gaps.iter().all(|g| g.distance(gaps[0]) < 1e-4), "{gaps:?}");
    }

    #[test]
    fn the_hand_shows_where_the_user_has_it() {
        for yaw in [0.0, 1.3, -2.5] {
            let (mut bones, parents, s) = body();
            let v = view(yaw);
            let camera = model(&bones, &parents, s.camera).unwrap().position;
            let before = model(&bones, &parents, s.arms[1][2]).unwrap();
            // 20 cm à direita, 35 à frente e 25 abaixo dos olhos, virada 0,4 para a esquerda.
            let seen = Pose::new(Vec3::new(0.2, -0.25, -0.35), Quat::from_yaw(0.4));
            let hand = v.place(seen, &crate::axes());
            let limbs = limbs(&bones, &s);
            follow(&mut bones, &parents, &s, &limbs, &v, hand, &how(&v, false)).unwrap();
            let after = model(&bones, &parents, s.arms[1][2]).unwrap();
            let turn = Quat::from_axis_angle(Z, 0.4);
            let want =
                camera + Vec3::new(0.2, 0.35, -0.25) - turn.rotate(Vec3::new(0.0, PALM, 0.0));
            assert!(
                after.position.distance(want) < 1e-3,
                "{yaw}: {after:?} {want:?}"
            );
            assert!(
                (after.rotation.conjugate() * (turn * before.rotation))
                    .w
                    .abs()
                    > 0.9999
            );
        }
    }

    /// O mesmo corpo com dedos e o lugar da arma. Os eixos da mão esquerda são os da direita ao contrário, como no jogo.
    fn armed_body() -> (Vec<Bone>, Vec<i16>, Skeleton) {
        let (mut bones, mut parents, s) = body();
        let mut names = vec![name("Root"), CAMERA];
        names.extend(ARMS.into_iter().flatten());
        // As duas mãos são o espelho uma da outra.
        let right = model(&bones, &parents, s.arms[1][2]).unwrap();
        let there = Flip([-1.0; 3]).pose(right, 0.0);
        reach(&mut bones, &parents, s.arms[0], there).unwrap();
        for (h, side) in [-1.0f32, 1.0].into_iter().enumerate() {
            for (i, n) in HANDS[h].iter().take(FINGERS - 1).enumerate() {
                let q = Quat::from_axis_angle(Z, 0.1 * i as f32);
                names.push(*n);
                parents.push(s.arms[h][2] as i16);
                bones.push(Bone {
                    position: [0.09 * side, 0.01 * i as f32 * side, 0.004 * side, 1.0],
                    rotation: [q.x, q.y, q.z, q.w],
                    scale: [1.0; 4],
                });
            }
            names.push(HELD[h]);
            parents.push(s.arms[h][2] as i16);
            bones.push(Bone {
                position: [0.08 * side, 0.03 * side, 0.0, 1.0],
                rotation: [0.0, 0.6, 0.0, 0.8],
                scale: [1.0; 4],
            });
        }
        let s = Skeleton::find(&names, &parents).unwrap();
        (bones, parents, s)
    }

    #[test]
    fn left_handed_moves_the_gun_to_the_left_hand() {
        let (start, parents, s) = armed_body();
        assert!(s.can_mirror() && s.touched().count() <= TOUCHED);
        let at = |bones: &[Bone], i: usize| model(bones, &parents, i).unwrap();
        let (gun, held) = (s.held.unwrap()[1], s.arms[1][2]);
        let before = at(&start, held).inverse() * at(&start, gun);
        let mut bones = start.clone();
        let v = view(0.7);
        let hand = v.place(
            Pose::new(Vec3::new(-0.2, -0.25, -0.35), Quat::from_yaw(0.3)),
            &crate::axes(),
        );
        let limbs = limbs(&bones, &s);
        follow(&mut bones, &parents, &s, &limbs, &v, hand, &how(&v, true)).unwrap();
        let left = at(&bones, s.arms[0][2]);
        let camera = at(&bones, s.camera).position;
        let turn = Quat::from_axis_angle(Z, 0.3);
        let want = camera + Vec3::new(-0.2, 0.35, -0.25) - turn.rotate(Vec3::new(0.0, PALM, 0.0));
        assert!(left.position.distance(want) < 1e-3, "{left:?} {want:?}");
        // A arma gira com o controle, sem espelho, e fica à mesma distância da mão.
        let now = at(&bones, gun);
        let turned = turn * at(&start, gun).rotation;
        assert!((now.rotation.conjugate() * turned).w.abs() > 0.999);
        let far = now.position.distance(left.position);
        assert!((far - before.position.length()).abs() < 1e-3);
        // Só mudam os ossos anunciados.
        let touched: Vec<_> = s.touched().collect();
        for (i, (a, b)) in bones.iter().zip(&start).enumerate() {
            assert!(a == b || touched.contains(&i), "{i}");
        }
    }

    #[test]
    fn a_long_gun_is_held_far_ahead() {
        let at = |x, y, z| Pose::new(Vec3::new(x, y, z), Quat::IDENTITY);
        let held = at(0.15, 0.2, 1.4);
        assert!(same_weapon(held, at(0.05, 0.85, 1.4)));
        assert!(same_weapon(held, at(0.0, 0.3, 1.35)));
        assert!(!same_weapon(held, at(-0.35, 0.1, 0.9)), "mão solta ao lado");
    }

    #[test]
    fn a_mirror_twice_is_nothing() {
        let q = Quat::from_axis_angle(Vec3::new(0.6, 0.0, 0.8), 0.9);
        let p = Pose::new(Vec3::new(0.3, 0.2, 1.4), q);
        for f in [
            [-1.0, 1.0, 1.0],
            [1.0, -1.0, 1.0],
            [1.0, 1.0, -1.0],
            [-1.0; 3],
        ]
        .map(Flip)
        {
            let back = f.pose(f.pose(p, 0.1), 0.1);
            assert!(back.position.distance(p.position) < 1e-5);
            assert!((back.rotation.conjugate() * q).w.abs() > 0.9999, "{f:?}");
            // Um dedo preso à mão espelhada aparece no espelho do dedo.
            let finger = Pose::new(Vec3::new(0.09, 0.02, 0.01), Quat::from_axis_angle(Z, 0.5));
            let [i, j, k, w] = f.local([
                finger.rotation.x,
                finger.rotation.y,
                finger.rotation.z,
                finger.rotation.w,
            ]);
            let [x, y, z] = f.0;
            let c = finger.position;
            let other = Pose::new(Vec3::new(x * c.x, y * c.y, z * c.z), Quat::new(i, j, k, w));
            let (a, b) = (f.pose(p, 0.1) * other, f.pose(p * finger, 0.1));
            assert!(a.position.distance(b.position) < 1e-5, "{f:?}");
            assert!(
                (a.rotation.conjugate() * b.rotation).w.abs() > 0.9999,
                "{f:?}"
            );
        }
    }

    #[test]
    fn a_broken_pose_is_refused() {
        let (mut bones, mut parents, s) = body();
        bones[6].rotation = [f32::NAN; 4];
        assert!(model(&bones, &parents, s.arms[1][2]).is_none());
        parents[0] = 5;
        assert!(model(&bones, &parents, 5).is_none(), "volta sem fim");
    }
}
