//! O corpo do amigo depois da animação e antes do desenho: se ele joga em VR, a cabeça e as mãos vão para onde as dele estão, e com elas a arma
//! e os golpes da faca; se joga no monitor, o tronco se vira até o cano apontar para onde o dele aponta, e a mão esquerda segura a arma quando
//! a dele segura: o jogo faz as duas coisas por cima da animação, e só no corpo de quem joga. A sala roda antes da animação: aqui ela só deixa
//! o que fazer ([`ask`]).

use std::collections::HashMap;
use std::sync::atomic::{AtomicBool, Ordering::*};
use std::sync::{Mutex, MutexGuard, OnceLock, PoisonError};
use std::time::{Duration, Instant};

use mb_coop::{Body, Ease, Limb as Sent, Pose as Told};
use mb_re_types::db::Db;
use mb_re_types::engine::Object;
use mb_re_types::joints::{Joints, Place, numbers};
use mb_re_types::name::number;
use mb_vr::math::{Pose, Quat, Vec3};
use mb_vr_hands::friend::Tilt;
use mb_vr_hands::hand::Hand;
use mb_vr_hands::limb::{Bone, mix, model};
use mb_vr_hands::puppet::{self, Arms, Part, Seen, Skeleton, space};

use crate::hands::{
    ARM, EACH, HEAD, HELD, NECK, ROOT, SPINE, arms, at_place, bone, palm, pose, shapes,
};

/// O que não foi deste quadro não vale mais.
const FRESH: Duration = Duration::from_millis(150);
/// Onde a mão esquerda segura: uma junta que toda arma do jogo tem. É a que o próprio jogo procura (`PlayerBodyWeaponArmFitDriver`,
/// `TargetJointHash`). Só a animação da arma de quem joga a põe no lugar: a do amigo é só a aparência, e por isso o lugar vem pela rede.
const GRIP: u32 = number("_100");
/// Em quanto tempo a mão segue a força e o lugar que vieram pela rede, que chegam aos degraus.
const GRIP_S: f32 = 0.08;
/// As pernas, da coxa ao pé.
const LEGS: [[&str; 3]; 2] = [
    ["L_Thigh", "L_Shin", "L_Foot"],
    ["R_Thigh", "R_Shin", "R_Foot"],
];

fn lock<T>(m: &Mutex<T>) -> MutexGuard<'_, T> {
    m.lock().unwrap_or_else(PoisonError::into_inner)
}

/// O que o jogo de um amigo faz com a arma dele por cima da animação. Vai com a pose dele, em [`mb_coop::Someone::blend`], que um conector
/// antigo não lê. A ordem é fixa, e não é a dos inimigos, que vão no mesmo campo; só se acrescenta no fim:
///
/// 0. quanto o cano aponta mais para cima que a câmera dele, em radianos;
/// 1. quanto aponta para o lado da frente do corpo dele, em radianos;
/// 2. a força da mão esquerda na arma, de 0 a 1;
/// 3. a 5. o lugar dessa mão a partir da arma, em metros;
/// 6. a 8. o giro dela a partir da arma: o eixo vezes o ângulo, em radianos.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Points {
    /// O lado a partir do corpo e a altura a partir da câmera. `None` = corre, tem a arma solta, joga em VR ou é um conector antigo: vale
    /// a animação e, mirando, a altura da câmera dele.
    pub barrel: Option<[f32; 2]>,
    /// Com que força a mão esquerda segura a arma, e onde. `None` = está solta.
    pub grip: Option<(f32, Pose)>,
}

impl Points {
    /// `yaw` = o giro do corpo, e `pitch`, a altura da câmera, em graus.
    pub fn of(ahead: Option<Vec3>, [yaw, pitch]: [f32; 2], grip: Option<(f32, Pose)>) -> Self {
        let barrel = ahead.and_then(puppet::aim);
        let from = |[side, up]: [f32; 2]| {
            [
                puppet::around(side - yaw.to_radians()),
                up - pitch.to_radians(),
            ]
        };
        Self {
            barrel: barrel.map(from),
            grip,
        }
    }

    /// A força vai sempre, mesmo zero: um valor que não vai deixa valer o último.
    pub fn write(&self) -> Vec<f32> {
        let [side, up] = self.barrel.unwrap_or([f32::NAN; 2]);
        let mut all = vec![up, side, self.grip.map_or(0.0, |g| g.0)];
        if let Some((_, at)) = self.grip {
            let (p, [x, y, z]) = (at.position, puppet::axis(at.rotation));
            all.extend([p.x, p.y, p.z, x, y, z]);
        }
        all
    }

    /// Vem de outro computador: o que não faz sentido fica de fora.
    pub fn read(values: &[f32]) -> Self {
        let get = |i: usize| values.get(i).copied().filter(|v| v.abs() < 4.0);
        let grip = || {
            let force = get(2).filter(|f| *f > 0.0)?.min(1.0);
            let (at, turn) = ([get(3)?, get(4)?, get(5)?], [get(6)?, get(7)?, get(8)?]);
            let [x, y, z] = at;
            Some((force, Pose::new(Vec3::new(x, y, z), puppet::turned(turn))))
        };
        Self {
            barrel: get(1).zip(get(0)).map(|(side, up)| [side, up]),
            grip: grip(),
        }
    }
}

/// Para onde uma arma aponta, no mundo.
pub fn ahead(c: Object, gun: Object) -> Option<Vec3> {
    let turn = pose(CALLS.get()?.joints.whole(c, gun)).rotation;
    Some(turn.rotate(Vec3::new(0.0, 0.0, 1.0)))
}

/// Onde a mão esquerda de quem joga aqui segura a arma dele, a partir dela.
pub fn grip_at(c: Object, gun: Object) -> Option<Pose> {
    let joints = &CALLS.get()?.joints;
    let joint = joints.of(c, gun, &[GRIP])?;
    Some(pose(joints.whole(c, gun)).inverse() * pose(joints.world(c, joint[0])))
}

/// O corpo de quem joga aqui em VR, no mundo, como acabou de ser desenhado.
pub struct Mine {
    pub feet: Vec3,
    /// Para onde a frente (+Z) da raiz do corpo está virada: em VR ele acompanha a pessoa, e não o jogo.
    pub heading: f32,
    /// Os olhos.
    pub head: Pose,
    /// A palma ([`mb_vr_hands::friend::shown`]), e quanto fecham o polegar, o indicador e os outros. `None` = o headset não a vê.
    pub hands: [Option<(Pose, [f32; 3])>; 2],
    pub left_handed: bool,
}

/// O mesmo, como vai para os amigos.
#[derive(Clone, Copy)]
pub struct Shown {
    pub yaw: f32,
    pub body: Body,
    pub left_handed: bool,
}

fn limb(space: Pose, p: Pose) -> Sent {
    let (at, turn) = puppet::pack(space, p);
    Sent { at, turn }
}

fn world(space: Pose, l: &Sent) -> Pose {
    puppet::unpack(space, l.at, l.turn)
}

impl Mine {
    fn tell(&self) -> Shown {
        let space = space(self.feet, self.heading);
        let hand = |side: usize| {
            self.hands[side].map(|(at, [thumb, index, rest])| mb_coop::Hand {
                limb: limb(space, at),
                fingers: [thumb, index, rest, rest, rest],
            })
        };
        Shown {
            yaw: -self.heading.to_degrees(),
            body: Body {
                head: limb(space, self.head),
                left: hand(0),
                right: hand(1),
            },
            left_handed: self.left_handed,
        }
    }
}

/// A sala está aberta: vale a pena olhar o corpo de quem joga.
static WANTED: AtomicBool = AtomicBool::new(false);
static SHOWN: Mutex<Option<(Shown, Instant)>> = Mutex::new(None);

pub fn want(on: bool) {
    WANTED.store(on, Relaxed);
}

pub fn wanted() -> bool {
    WANTED.load(Relaxed)
}

/// `None` = o corpo é só da animação: uma cena, um golpe do corpo inteiro, ou sem as mãos.
pub fn show(mine: Option<Mine>) {
    *lock(&SHOWN) = mine.map(|m| (m.tell(), Instant::now()));
}

/// O corpo de quem joga aqui, se for em VR.
pub fn shown() -> Option<Shown> {
    let shown = *lock(&SHOWN);
    shown.filter(|(_, at)| at.elapsed() < FRESH).map(|s| s.0)
}

/// O que fazer com o corpo de um amigo neste quadro.
pub struct Job {
    /// O número dele, e o corpo (`via.Transform`).
    pub code: u32,
    pub body: Object,
    pub pose: Told,
    /// Mira com uma arma de fogo.
    pub aims: bool,
    /// A arma na mão dele (`via.Transform`).
    pub weapon: Option<Object>,
    pub left_handed: bool,
    pub points: Points,
}

struct Jobs(Vec<Job>, Instant);
// SAFETY: os objetos são do quadro em que foram deixados, e só a thread do motor que o roda os usa, no mesmo quadro ([`FRESH`]).
unsafe impl Send for Jobs {}

static JOBS: Mutex<Option<Jobs>> = Mutex::new(None);

pub fn ask(jobs: Vec<Job>) {
    *lock(&JOBS) = (!jobs.is_empty()).then(|| Jobs(jobs, Instant::now()));
}

pub fn waiting() -> bool {
    #[cfg(debug_assertions)]
    if super::mirror::waiting() {
        return true;
    }
    lock(&JOBS).is_some()
}

struct Calls {
    joints: Joints,
    names: Vec<u32>,
    parents: Vec<i16>,
    /// A raiz, a cabeça, o pescoço, o peito e as pernas.
    trunk: Vec<u32>,
}

static CALLS: OnceLock<Calls> = OnceLock::new();
static WORN: Mutex<Option<HashMap<u32, Worn>>> = Mutex::new(None);

pub fn find(types: &Db) -> Result<(), String> {
    let (names, parents) = arms();
    let joints = Joints::find(types)?;
    let mut trunk = vec![ROOT, HEAD, NECK, SPINE];
    trunk.extend(numbers(LEGS.as_flattened()));
    _ = CALLS.set(Calls {
        trunk,
        joints,
        names,
        parents,
    });
    Ok(())
}

/// O que se sabe do corpo de um amigo de um quadro para o outro.
#[derive(Default)]
struct Worn {
    /// Em que corpo isto vale.
    body: usize,
    seen: Option<Instant>,
    ease: Ease,
    /// Para o lado e para cima.
    tilts: [Tilt; 2],
    /// Para onde a arma apontava, a partir do corpo: sem arma, o tronco ainda volta aos poucos.
    aimed: [f32; 2],
    /// A força da mão esquerda na arma agora, e onde ela a segura, a partir da arma.
    grip: f32,
    held: Pose,
    hands: Option<[Hand; 2]>,
    /// O giro da cabeça de quem olha para a frente, no repouso.
    skull: Option<Quat>,
    /// O corpo saiu da animação: falta devolver a ela o que ela não escreve.
    moved: bool,
    /// Canhoto: a arma que passamos para a outra mão, e como ela fica na de sempre.
    lent: Option<(usize, Place)>,
    /// Já se disse que o esqueleto não é o esperado.
    said: bool,
}

/// Uma vez por quadro, depois da animação.
pub fn paint(c: Object) {
    let Some(Jobs(jobs, at)) = lock(&JOBS).take() else {
        return;
    };
    let Some(calls) = CALLS.get().filter(|_| at.elapsed() < FRESH) else {
        return;
    };
    let mut worn = lock(&WORN);
    let worn = worn.get_or_insert_default();
    worn.retain(|code, _| jobs.iter().any(|j| j.code == *code));
    for job in &jobs {
        let one = worn.entry(job.code).or_default();
        if one.body != job.body.addr() {
            *one = Worn {
                body: job.body.addr(),
                ..Worn::default()
            };
        }
        if calls.paint(c, job, one).is_none() && !std::mem::replace(&mut one.said, true) {
            super::tell("o corpo do amigo não tem as juntas do Leon: fica só a animação");
        }
    }
}

/// O corpo de quem joga aqui desce com os olhos, dobrando os joelhos. `whole` = o `via.Transform` dele; `ahead` = para onde ele está virado.
pub fn kneel(c: Object, whole: Object, down: f32, ahead: Vec3) -> Option<()> {
    let calls = CALLS.get()?;
    let all = calls.joints.of(c, whole, &calls.trunk)?;
    let at = pose(calls.joints.whole(c, whole));
    puppet::kneel(&mut calls.doll(c, at, &all), down, ahead);
    Some(())
}

impl Calls {
    /// `None` = falta uma junta.
    fn paint(&self, c: Object, job: &Job, worn: &mut Worn) -> Option<()> {
        let now = Instant::now();
        let passed = worn.seen.replace(now);
        let passed = passed.map_or(0.0, |t| (now - t).as_secs_f32());
        let eased = worn.ease.step(job.pose.body.as_ref(), passed);
        let joints = &self.joints;
        let whole = pose(joints.whole(c, job.body));
        let space = space(whole.position, whole.rotation.heading());

        let armed = usize::from(!job.left_handed);
        let held = eased.hands[armed].map_or(0.0, |h| h.1);
        let points = &job.points;
        let gun = job.weapon.filter(|_| job.aims || points.barrel.is_some());
        let heading = whole.rotation.heading();
        let now_aims = job.weapon.and_then(|gun| puppet::aim(ahead(c, gun)?));
        if let Some([side, up]) = now_aims {
            worn.aimed = [puppet::around(side - heading), up];
        }
        let lacks = now_aims.filter(|_| gun.is_some()).map(|[side, up]| {
            let to = match points.barrel {
                Some([s, u]) => [
                    puppet::around(job.pose.yaw.to_radians() + s - side),
                    job.pose.pitch.to_radians() + u - up,
                ],
                // Sem saber do cano, só a altura da câmera dele.
                None => [0.0, job.pose.pitch.to_radians() - up],
            };
            to.map(|v| v * (1.0 - held))
        });
        let tilt = [0, 1].map(|i| worn.tilts[i].step(lacks.map(|l| l[i]), passed));
        let leans = (tilt != [0.0; 2]).then(|| [worn.aimed[0] + heading, worn.aimed[1]]);
        // Uma mão que o headset vê vai para onde ela está, e não para a arma.
        let free = 1.0 - eased.hands[0].map_or(0.0, |h| h.1);
        let told = points.grip.filter(|_| !job.left_handed);
        let grip = told.map_or(0.0, |(force, _)| force * free);
        // Solta aos poucos, a mão sai de onde estava.
        if let Some((_, to)) = told {
            let share = if worn.grip > 0.0 {
                passed / GRIP_S
            } else {
                1.0
            };
            let share = share.clamp(0.0, 1.0);
            worn.held = Pose::new(
                worn.held.position + (to.position - worn.held.position) * share,
                mix(worn.held.rotation, to.rotation, share),
            );
        }
        worn.grip += (grip - worn.grip) * (passed / GRIP_S).clamp(0.0, 1.0);
        if (worn.grip - grip).abs() < 0.01 {
            worn.grip = grip;
        }
        let grips = job.weapon.filter(|_| worn.grip > 0.0);
        let headset = eased.head.is_some() || eased.hands.iter().any(Option::is_some);
        if !headset && leans.is_none() && grips.is_none() && !worn.moved {
            return Some(());
        }
        // Antes de mexer no corpo: onde ela fica a partir da mão que segura a arma.
        let grips = grips.and_then(|gun| self.grip_of(c, job, gun, worn.held));

        let all = joints.of(c, job.body, &self.trunk)?;
        let [root, skull, ..] = all[..] else {
            return None;
        };
        if headset || worn.moved {
            joints.set_local(c, root, &joints.rest(c, root));
        }
        if let Some((head, weight)) = eased.head {
            let to = world(space, &head);
            let ahead = match worn.skull {
                Some(q) => q,
                None => *worn.skull.insert(self.rest_of(c, skull)),
            };
            puppet::head(&mut self.doll(c, whole, &all), to, ahead, weight);
        }
        if let Some(now) = leans {
            puppet::lean(&mut self.doll(c, whole, &all), now, tilt);
        }
        if headset || worn.moved {
            self.reach(c, job, worn, space, &eased.hands)?;
        }
        if let Some(at) = grips {
            self.hold(c, job, at, worn.grip)?;
        }
        worn.moved = headset;
        Some(())
    }

    /// Onde a mão esquerda segura a arma, a partir da mão direita. `held` = a partir da arma.
    fn grip_of(&self, c: Object, job: &Job, gun: Object, held: Pose) -> Option<Pose> {
        let right = self.names.get(ARM[1] + 3)?;
        let right = *self.joints.of(c, job.body, &[*right])?.first()?;
        let right = pose(self.joints.world(c, right));
        Some(right.inverse() * pose(self.joints.whole(c, gun)) * held)
    }

    /// A mão esquerda segura a arma. `at` = [`Self::grip_of`].
    fn hold(&self, c: Object, job: &Job, at: Pose, weight: f32) -> Option<()> {
        let (joints, parents) = (&self.joints, &self.parents);
        let all = joints.of(c, job.body, &self.names)?;
        let mut bones = vec![bone(joints.world(c, all[0]))];
        bones.extend(all[1..].iter().map(|j| bone(joints.local(c, *j))));
        let at = model(&bones, parents, ARM[1] + 3)? * at;
        let arm = [1, 2, 3].map(|i| ARM[0] + i);
        puppet::hold(&mut bones, parents, arm, at, weight)?;
        for i in arm {
            let to = Place {
                rotation: bones[i].rotation,
                ..joints.local(c, all[i])
            };
            joints.set_local(c, all[i], &to);
        }
        Some(())
    }

    fn doll<'a>(&'a self, c: Object, whole: Pose, all: &'a [Object]) -> Doll<'a> {
        Doll {
            joints: &self.joints,
            c,
            whole,
            all,
        }
    }

    /// O giro de uma junta a partir do corpo, no repouso.
    fn rest_of(&self, c: Object, joint: Object) -> Quat {
        let up = std::iter::successors(Some(joint), |j| self.joints.parent(c, *j)).take(32);
        let all = up.map(|j| pose(self.joints.rest(c, j)).rotation);
        all.fold(Quat::IDENTITY, |below, q| q * below).normalized()
    }

    /// Os braços até as mãos do amigo.
    fn reach(
        &self,
        c: Object,
        job: &Job,
        worn: &mut Worn,
        space: Pose,
        hands: &[Option<(mb_coop::Hand, f32)>; 2],
    ) -> Option<()> {
        let (joints, parents) = (&self.joints, &self.parents);
        let all = joints.of(c, job.body, &self.names)?;
        if worn.hands.is_none() {
            worn.hands = shapes(joints, parents, c, &all);
        }
        let found = worn.hands?;
        let mut bones = vec![bone(joints.world(c, all[0]))];
        bones.extend(all[1..].iter().map(|j| bone(joints.local(c, *j))));
        // O que esticou o braço no quadro anterior não se soma.
        for i in ARM.into_iter().flat_map(|a| [a + 2, a + 3]) {
            bones[i].position = bone(joints.rest(c, all[i])).position;
        }
        let armed = usize::from(!job.left_handed);
        let arms = Arms {
            parents,
            first: ARM,
            each: EACH,
            hands: &found,
            palms: [palm(0), palm(1)],
            held_m: HELD,
        };
        let kept = self.other_hand(c, job, worn, &arms, &mut bones, hands[armed].is_some());

        let seen = [0, 1].map(|side| {
            let (hand, weight) = hands[side]?;
            let [thumb, index, rest, ..] = hand.fingers;
            Some(Seen {
                palm: world(space, &hand.limb),
                fingers: [thumb, index, rest],
                weight,
            })
        });
        arms.reach(&mut bones, seen, job.weapon.map(|_| armed))?;
        for (joint, bone) in all.iter().zip(&bones).skip(1) {
            let [x, y, z, _] = bone.position;
            let to = Place {
                position: [x, y, z],
                rotation: bone.rotation,
            };
            joints.set_local(c, *joint, &to);
        }
        if let Some((weapon, kept)) = kept
            && let Some(hand) = arms.hand(&bones, 0)
        {
            joints.set_whole(c, weapon, &at_place(hand * kept));
        }
        Some(())
    }

    /// O amigo é canhoto: cada braço faz o que o outro fazia, e a arma vai para a esquerda. Devolve ela, e o lugar dela a partir da mão. O jogo
    /// a prende na direita: antes da conta ela volta para lá.
    fn other_hand(
        &self,
        c: Object,
        job: &Job,
        worn: &mut Worn,
        arms: &Arms,
        bones: &mut [Bone],
        seen: bool,
    ) -> Option<(Object, Pose)> {
        let same = |w: &Object| worn.lent.as_ref().is_some_and(|l| l.0 == w.addr());
        if let (Some(weapon), Some((_, home))) = (job.weapon.filter(same), &worn.lent) {
            self.joints.set_within(c, weapon, home);
        }
        if !job.left_handed || !seen {
            worn.lent = None;
            return None;
        }
        let held = job.weapon.map(|weapon| {
            worn.lent = Some((weapon.addr(), self.joints.within(c, weapon)));
            pose(self.joints.whole(c, weapon))
        });
        job.weapon.zip(arms.swap(bones, held))
    }
}

/// O corpo do amigo no motor, neste quadro.
struct Doll<'a> {
    joints: &'a Joints,
    c: Object,
    whole: Pose,
    /// Na ordem de [`Calls::trunk`].
    all: &'a [Object],
}

impl Doll<'_> {
    fn joint(&self, part: Part) -> Option<Object> {
        let leg = |side: usize, i: usize| self.all[4 + side * 3 + i];
        Some(match part {
            Part::Head => self.all[1],
            Part::Neck => self.all[2],
            Part::Chest => self.all[3],
            Part::Waist => return self.joints.parent(self.c, self.all[3]),
            Part::Thigh(side) => leg(side, 0),
            Part::Shin(side) => leg(side, 1),
            Part::Foot(side) => leg(side, 2),
        })
    }
}

impl Skeleton for Doll<'_> {
    fn at(&self, part: Part) -> Pose {
        let joint = self.joint(part);
        joint.map_or(Pose::IDENTITY, |j| pose(self.joints.world(self.c, j)))
    }

    fn turn(&mut self, part: Part, to: Quat) {
        let Some(joint) = self.joint(part) else {
            return;
        };
        let up = self.joints.parent(self.c, joint);
        let up = up.map_or(Quat::IDENTITY, |up| {
            pose(self.joints.world(self.c, up)).rotation
        });
        let q = (up.conjugate() * to).normalized();
        let to = Place {
            rotation: [q.x, q.y, q.z, q.w],
            ..self.joints.local(self.c, joint)
        };
        self.joints.set_local(self.c, joint, &to);
    }

    fn shift(&mut self, by: Vec3) {
        let root = self.all[0];
        let mut to = pose(self.joints.world(self.c, root));
        to.position = to.position + by;
        let to = at_place(self.whole.inverse() * to);
        self.joints.set_local(self.c, root, &to);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::link::turn;

    #[test]
    fn the_hands_are_in_the_same_place_from_the_friends_body() {
        // Virado para −X, que neste jogo são 90 graus.
        let heading = -std::f32::consts::FRAC_PI_2;
        let mine = Mine {
            feet: Vec3::new(5.0, 2.0, -3.0),
            heading,
            head: Pose::new(Vec3::new(4.9, 3.7, -3.0), Quat::from_yaw(1.4)),
            hands: [
                None,
                Some((
                    Pose::new(Vec3::new(4.4, 3.3, -3.2), Quat::IDENTITY),
                    [1.0, 0.0, 1.0],
                )),
            ],
            left_handed: false,
        };
        let shown = mine.tell();
        assert!((shown.yaw - 90.0).abs() < 1e-3, "{}", shown.yaw);
        let hand = shown.body.right.unwrap();
        // 60 cm à frente, do lado direito de quem olha para −X.
        assert!((hand.limb.at[2] + 0.6).abs() < 1e-4, "{:?}", hand.limb.at);
        assert!((hand.limb.at[0] - 0.2).abs() < 1e-4, "{:?}", hand.limb.at);

        // No outro jogo, o corpo é posto com este mesmo giro.
        let [x, y, z, w] = turn(shown.yaw).0;
        let there = space(mine.feet, Quat::new(x, y, z, w).heading());
        let back = world(there, &hand.limb);
        let was = mine.hands[1].unwrap().0;
        assert!(back.position.distance(was.position) < 1e-4);
        assert!(back.rotation.rotate(Vec3::FORWARD).distance(Vec3::FORWARD) < 1e-4);
        assert!(shown.body.pack().is_some_and(|b| b.left.is_none()));
    }

    /// O que se diz da arma chega igual com o corpo virado para outro lado, e um conector antigo, que nada diz, não prende nem vira nada.
    #[test]
    fn where_the_barrel_points_goes_with_the_body() {
        let barrel = Vec3::new(-1.0, -0.5, 0.2);
        let turn = Quat::new(0.2761, 0.1155, 0.9410, -0.1578).normalized();
        let at = Pose::new(Vec3::new(0.0712, -0.0213, 0.3864), turn);
        let sent = Points::of(Some(barrel), [-80.0, -20.0], Some((1.0, at)));
        let back = Points::read(&sent.write());
        let (force, held) = back.grip.unwrap();
        assert!(force == 1.0 && held.position.distance(at.position) < 1e-4);
        let ahead = |q: Quat| q.rotate(Vec3::new(0.3, 0.5, 0.8));
        assert!(ahead(held.rotation).distance(ahead(turn)) < 1e-3);
        // De quem manda a força sem o lugar não se prende nada.
        assert!(Points::read(&[0.1, 0.1, 1.0]).grip.is_none());
        let [side, up] = back.barrel.unwrap();
        let world = puppet::around(side + (-80f32).to_radians());
        assert!((world - barrel.x.atan2(barrel.z)).abs() < 1e-5);
        let up = up + (-20f32).to_radians();
        assert!((up - (-0.5f32).atan2(1f32.hypot(0.2))).abs() < 1e-5);
        // Virado para trás, o lado não dá a volta inteira.
        let back = Points::of(Some(Vec3::new(-0.05, 0.0, -1.0)), [179.0, 0.0], None);
        assert!(back.barrel.unwrap()[0].abs() < 0.1, "{back:?}");
        // Em VR, ou ao guardar a arma, o que vai desfaz o último que se ouviu.
        assert_eq!(Points::default().write()[2], 0.0);
        assert_eq!(Points::read(&[]), Points::default());
        // Sem mirar, só a mão.
        let still = Points::read(&Points::of(None, [10.0, 0.0], Some((0.4, at))).write());
        assert!(still.barrel.is_none() && still.grip.is_some_and(|g| g.0 == 0.4));
        assert_eq!(Points::read(&[9.0e5, 0.1, 7.0]), Points::default());
    }

    #[test]
    fn what_is_shown_grows_old() {
        *lock(&SHOWN) = None;
        assert!(shown().is_none(), "no monitor não há corpo");
    }
}
