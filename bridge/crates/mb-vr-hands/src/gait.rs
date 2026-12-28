//! As pernas do personagem: o quadril embaixo da cabeça de quem joga, e os pés fincados no chão até darem um passo.
//!
//! ```text
//!  onde a cabeça está ─► [Under] ─► o quadril vai atrás ─┐
//!  onde o corpo está no mundo ───────────────────────────┴► [Gait] ─► dois pés ─► [step_to] ─► joelhos
//! ```
//!
//! As pernas da animação só sabem do analógico: quem anda na sala, se vira ou para de repente as vê patinar ou chegar
//! atrasadas. Aqui cada pé fica parado no mundo e sai do lugar quando o quadril se afasta dele; o tamanho e a pressa do passo
//! vêm da velocidade. No ar, numa escada ou nadando, as pernas voltam a ser as do jogo.

use mb_vr::math::{Pose, Quat, Vec3};

use crate::limb::{Arm, Bone, between, model, put, reach_within};
use crate::person::Steps;

const UP: Vec3 = Vec3::new(0.0, 0.0, 1.0);
const AHEAD: Vec3 = Vec3::new(0.0, 1.0, 0.0);
const RIGHT: Vec3 = Vec3::new(1.0, 0.0, 0.0);

/// Do corpo para o mundo. O chão é o plano z = 0 do corpo.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Ground {
    pub origin: Vec3,
    /// Em pé: só o giro para os lados.
    pub turn: Quat,
}

impl Ground {
    fn outside(&self, p: Vec3) -> Vec3 {
        self.origin + self.turn.rotate(p)
    }

    fn inside(&self, p: Vec3) -> Vec3 {
        self.turn.conjugate().rotate(p - self.origin)
    }

    fn heading(&self) -> f32 {
        let ahead = self.turn.rotate(AHEAD);
        (-ahead.x).atan2(ahead.y)
    }
}

/// Mais que isto a coluna não se inclina para alcançar a cabeça: o quadril vai junto na hora. Em metros.
const LEAN: f32 = 0.12;
/// Em quanto tempo o quadril alcança o resto, em segundos, e o que ninguém vê.
const CATCH_UP: f32 = 0.22;
const STILL: f32 = 0.01;
/// Mais longe que isto do personagem, a pessoa saiu do lugar dela: o corpo não a segue.
pub(crate) const LEASH: f32 = 1.5;
/// Quem se curva desce a cabeça enquanto a leva à frente: duas vezes o tamanho do tronco, e o quanto isso vale, em metros.
const BOW: f32 = 1.3;
const BOW_MOST: f32 = 0.35;

/// Quanto o quadril saiu do lugar da animação, no mundo.
#[derive(Debug, Clone, Copy)]
pub struct Under {
    away: Vec3,
}

impl Default for Under {
    fn default() -> Self {
        Self::new()
    }
}

impl Under {
    pub const fn new() -> Self {
        Self { away: Vec3::ZERO }
    }

    /// `need`: do pescoço da animação até onde ele caberia embaixo da cabeça, e `down`: quanto a cabeça desceu de quando está
    /// em pé. Devolve quanto o quadril anda, a partir do corpo.
    pub fn step(&mut self, need: Vec3, down: f32, ground: &Ground, dt: f32) -> Vec3 {
        let flat = Vec3::new(need.x, need.y, 0.0);
        let far = flat.length();
        let flat = if far > LEASH {
            flat * (LEASH / far)
        } else {
            flat
        };
        // Curvado, o quadril fica: só o que passa da curva o leva.
        let down = down.clamp(0.0, BOW / 2.0);
        let bow = (down * (BOW - down)).sqrt().min(BOW_MOST);
        let to = ground.turn.rotate(flat);
        let left = to - self.away;
        let long = left.length();
        if long > bow + STILL {
            let soft = (long - bow) * (-dt / CATCH_UP).exp();
            self.away = to - left * ((bow + soft.min(LEAN)) / long);
        }
        ground.turn.conjugate().rotate(self.away)
    }

    /// As pernas são do jogo: o quadril volta para o lugar dele.
    pub fn rest(&mut self, dt: f32, ground: &Ground) -> Vec3 {
        self.away = self.away * (-dt / CATCH_UP).exp();
        ground.turn.conjugate().rotate(self.away)
    }
}

/// Quanto o passo demora, em segundos, por velocidade em m/s: o caminho inteiro do pé, até o outro sair.
fn beat(speed: f32) -> f32 {
    (0.56 - 0.045 * speed).clamp(0.29, 0.52)
}

/// Até onde o quadril se afasta de um pé no chão, em metros.
fn stride(speed: f32) -> f32 {
    (0.1 + 0.19 * speed).min(0.40)
}

/// Parado, um pé a isto do lugar dele, em metros ou radianos, dá um passo.
const LOOSE: f32 = 0.09;
const TWIST: f32 = 0.45;
/// O pé que ficou mais longe que a perna sai do chão na hora.
const TOO_FAR: f32 = 0.55;
/// E no ar ele não fica mais longe que isto do lugar dele: a perna não alcança.
const TRAIL: f32 = 0.6;
const WALKING: f32 = 0.25;
/// Mais que isto num quadro é outro lugar, e não um passo.
const JUMP: f32 = 1.0;
const SMOOTH: f32 = 0.07;
/// Das pernas do jogo às nossas, e de volta, em segundos.
const BLEND: f32 = 0.2;
const LEARN: f32 = 0.4;
/// Do tornozelo à ponta do pé.
const TOE: f32 = 0.16;
/// Dos nossos pés aos da pessoa, em segundos.
const ENTER: f32 = 0.25;
/// Mais alto que isto, em metros, o pé da pessoa saiu do chão; no chão, ele só anda o que passar disto.
const RAISED: f32 = 0.04;
const STICK: f32 = 0.02;
/// Radianos por segundo.
const ROLL: f32 = 8.0;

#[derive(Debug, Clone, Copy, Default)]
struct Foot {
    /// Onde ele está no chão, e para onde aponta.
    at: Vec3,
    heading: f32,
    /// O tornozelo acima do chão e a ponta para baixo, em radianos.
    lift: f32,
    tip: f32,
    swing: Option<Swing>,
}

#[derive(Debug, Clone, Copy)]
struct Swing {
    from: Vec3,
    heading: f32,
    lift: f32,
    tip: f32,
    /// Quanto do passo já foi, de 0 a 1.
    done: f32,
}

/// Os dois pés de um quadro para o outro.
#[derive(Debug, Clone, Copy)]
pub struct Gait {
    feet: [Foot; 2],
    /// Os tornozelos parados, a partir do chão embaixo do quadril: esquerdo e direito.
    rest: Option<[Pose; 2]>,
    hip: Option<Vec3>,
    /// A origem do corpo: diz se o jogo o está movendo.
    root: Vec3,
    velocity: Vec3,
    pushed: f32,
    /// Há quanto tempo o último pé saiu do chão, e qual foi.
    since: f32,
    last: usize,
    weight: f32,
    /// Quanto dos pés da pessoa já vale, e onde eles foram postos.
    seen: f32,
    shown: Option<[Foot; 2]>,
}

fn flat(v: Vec3) -> Vec3 {
    Vec3::new(v.x, v.y, 0.0)
}

fn wrap(angle: f32) -> f32 {
    use std::f32::consts::{PI, TAU};
    (angle + PI).rem_euclid(TAU) - PI
}

fn smooth(t: f32) -> f32 {
    t * t * (3.0 - 2.0 * t)
}

impl Default for Gait {
    fn default() -> Self {
        Self::new()
    }
}

impl Gait {
    pub const fn new() -> Self {
        const FOOT: Foot = Foot {
            at: Vec3::ZERO,
            heading: 0.0,
            lift: 0.0,
            tip: 0.0,
            swing: None,
        };
        Self {
            feet: [FOOT; 2],
            rest: None,
            hip: None,
            root: Vec3::ZERO,
            velocity: Vec3::ZERO,
            pushed: 0.0,
            since: 1.0,
            last: 0,
            weight: 0.0,
            seen: 0.0,
            shown: None,
        }
    }

    /// Quanto dos pés da pessoa vale agora, de 0 a 1.
    pub fn seen(&self) -> f32 {
        self.seen
    }

    /// [`Self::step_as`] sem ninguém vendo os pés.
    pub fn step(
        &mut self,
        ground: &Ground,
        hip: Vec3,
        animated: ([Pose; 2], Vec3),
        grounded: bool,
        dt: f32,
    ) -> Option<([Pose; 2], f32)> {
        self.step_as(ground, hip, animated, None, grounded, dt)
    }

    /// Um quadro. `hip`: o quadril agora, e `animated`: os tornozelos e o quadril da animação, tudo a partir do corpo.
    /// `grounded`: com os pés no chão. `person`: os pés da pessoa, que só valem com o jogo parado: andando pelo analógico, as
    /// pernas dela não dizem nada. Devolve onde pôr cada tornozelo e quanto disso vale.
    pub fn step_as(
        &mut self,
        ground: &Ground,
        hip: Vec3,
        (animated, under): ([Pose; 2], Vec3),
        person: Option<Steps>,
        grounded: bool,
        dt: f32,
    ) -> Option<([Pose; 2], f32)> {
        let way = if grounded { dt } else { -dt };
        self.weight = (self.weight + way / BLEND).clamp(0.0, 1.0);
        let at = flat(ground.outside(hip));
        let root = flat(ground.origin);
        let moved = self.hip.map(|was| at - was);
        let pushed = (root - self.root).length();
        (self.hip, self.root) = (Some(at), root);
        let jumped = moved.is_none_or(|m| m.length() > JUMP);
        if dt > 0.0 && !jumped {
            let part = 1.0 - (-dt / SMOOTH).exp();
            let now = moved.unwrap_or(Vec3::ZERO) * (1.0 / dt);
            self.velocity = self.velocity.lerp(now, part);
            self.pushed += (pushed / dt - self.pushed) * part;
        }
        self.learn(animated, under, grounded, dt);
        let rest = self.rest?;
        let heading = ground.heading();
        let homes = rest.map(|r| at + flat(ground.turn.rotate(r.position)));
        if jumped || self.weight <= 0.0 {
            // Um lugar novo: os pés já estão nele.
            (self.velocity, self.since) = (Vec3::ZERO, 1.0);
            for (foot, home) in self.feet.iter_mut().zip(homes) {
                *foot = Foot {
                    at: home,
                    heading,
                    ..Foot::default()
                };
            }
            self.shown = None;
        }
        if self.weight <= 0.0 {
            self.seen = 0.0;
            return None;
        }
        let person = person.filter(|_| grounded && self.pushed < WALKING);
        if person.is_none() {
            self.take_over(heading);
        }
        self.lift_off(homes, heading, dt);
        self.travel(homes, heading, ground, dt);
        let feet = match person {
            Some(steps) => self.copy(steps, at, ground, dt),
            None => self.feet,
        };
        let place = [0, 1].map(|i| {
            let foot = &feet[i];
            let mut p = ground.inside(foot.at);
            p.z = rest[i].position.z + foot.lift;
            let turn = Quat::from_axis_angle(UP, wrap(foot.heading - heading));
            let tip = Quat::from_axis_angle(RIGHT, -foot.tip);
            Pose::new(p, (turn * tip * rest[i].rotation).normalized())
        });
        Some((place, smooth(self.weight)))
    }

    /// Os pés da pessoa, entrando aos poucos no lugar dos nossos.
    fn copy(&mut self, steps: Steps, hip: Vec3, ground: &Ground, dt: f32) -> [Foot; 2] {
        self.seen = (self.seen + dt / ENTER).min(1.0);
        let part = smooth(self.seen);
        let heading = ground.heading();
        let mut feet = self.feet;
        for (i, foot) in feet.iter_mut().enumerate() {
            let to = steps.feet[i];
            let mut at = foot.at.lerp(hip + flat(ground.turn.rotate(to)), part);
            // No chão, o tremor do rastreio não arrasta o pé.
            if let Some(last) = self.shown.map(|s| s[i]).filter(|_| to.z < RAISED) {
                let far = last.at.distance(at);
                at = at.lerp(last.at, (STICK / far.max(STICK)).min(1.0));
            }
            let turn = steps.toes[i].map_or(0.0, |t| (-t.x).atan2(t.y).clamp(-1.2, 1.2));
            *foot = Foot {
                at,
                heading: foot.heading + wrap(heading + turn - foot.heading) * part,
                lift: foot.lift + (to.z - foot.lift) * part,
                tip: foot.tip * (1.0 - part),
                swing: None,
            };
        }
        self.shown = Some(feet);
        feet
    }

    /// Ninguém mais vê os pés, ou o jogo anda: os nossos seguem de onde os da pessoa ficaram.
    fn take_over(&mut self, heading: f32) {
        self.seen = 0.0;
        let Some(shown) = self.shown.take() else {
            return;
        };
        self.feet = shown.map(|foot| Foot {
            heading: heading + wrap(foot.heading - heading),
            swing: (foot.lift > RAISED).then_some(Swing {
                from: foot.at,
                heading: foot.heading,
                lift: foot.lift,
                tip: foot.tip,
                done: 0.0,
            }),
            ..foot
        });
    }

    /// Parado no jogo, a animação mostra onde os pés gostam de ficar.
    fn learn(&mut self, animated: [Pose; 2], under: Vec3, grounded: bool, dt: f32) {
        if !grounded {
            return;
        }
        let now = animated.map(|a| Pose::new(a.position - flat(under), a.rotation));
        let Some(rest) = &mut self.rest else {
            self.rest = Some(now);
            return;
        };
        if self.pushed > WALKING {
            return;
        }
        let part = (dt / LEARN).min(1.0);
        for (rest, now) in rest.iter_mut().zip(now) {
            rest.position = rest.position.lerp(now.position, part);
            rest.rotation = crate::limb::mix(rest.rotation, now.rotation, part);
        }
    }

    /// Que pé sai do chão agora?
    fn lift_off(&mut self, homes: [Vec3; 2], heading: f32, dt: f32) {
        self.since += dt;
        let speed = self.velocity.length();
        let walking = speed > WALKING;
        let running = speed > 2.5;
        let away = [0, 1].map(|i| homes[i] - self.feet[i].at);
        let twist = self.feet.map(|f| wrap(heading - f.heading).abs());
        let wants = |i: usize| {
            let foot = &self.feet[i];
            if foot.swing.is_some() {
                return None;
            }
            let far = away[i].length();
            let other = self.feet[1 - i].swing;
            if far > TOO_FAR {
                return Some(10.0 + far);
            }
            // Um de cada vez; correndo, o segundo sai antes de o primeiro pousar.
            if other.is_some_and(|s| !running || s.done < 0.45) {
                return None;
            }
            if !walking {
                let loose = far > LOOSE || twist[i] > TWIST;
                return loose.then_some(far + twist[i] * 0.2);
            }
            // Atrás do quadril, no sentido de quem anda.
            let behind = away[i].dot(self.velocity) / speed;
            let turn_of = self.last != i && self.since >= beat(speed) * 0.9;
            // Quem começa a andar não espera o quadril ir longe.
            let first = self.since > beat(speed) * 1.3 && other.is_none();
            let late = behind > stride(speed) || (turn_of && behind > 0.0);
            (late || first || twist[i] > TWIST * 1.5).then_some(behind + 1.0)
        };
        let picks = [wants(0), wants(1)];
        for i in [0, 1] {
            let Some(mine) = picks[i] else { continue };
            // Os dois ao mesmo tempo só quando nenhum alcança mais o chão.
            if picks[1 - i].is_some_and(|o| (o > mine || (o == mine && i == 1)) && mine < 10.0) {
                continue;
            }
            let foot = &mut self.feet[i];
            foot.swing = Some(Swing {
                from: foot.at,
                heading: foot.heading,
                lift: foot.lift,
                tip: foot.tip,
                done: 0.0,
            });
            (self.since, self.last) = (0.0, i);
        }
    }

    /// Leva os pés que estão no ar, e levanta o calcanhar dos que ficaram para trás.
    fn travel(&mut self, homes: [Vec3; 2], heading: f32, ground: &Ground, dt: f32) {
        let speed = self.velocity.length();
        let lasts = match speed > WALKING {
            true => (2.0 * beat(speed) - 2.0 * stride(speed) / speed).clamp(0.2, 0.5),
            false => 0.26,
        };
        let ahead = ground.turn.rotate(AHEAD);
        let pace = (speed / 1.5).min(1.0);
        let forward = match self.velocity.normalized() {
            Some(way) => way.dot(ahead) * pace,
            None => 0.0,
        };
        for (foot, home) in self.feet.iter_mut().zip(homes) {
            let Some(swing) = &mut foot.swing else {
                let behind = (home - foot.at).dot(ahead);
                // Quem anda para a frente rola o pé até a ponta; de costas ou de lado, não.
                let tip = ((behind - 0.12) * 1.8).clamp(0.0, 0.7) * forward.max(0.0);
                foot.tip += (tip - foot.tip).clamp(-ROLL * dt, ROLL * dt);
                foot.lift = TOE * foot.tip.sin();
                continue;
            };
            swing.done += dt / lasts;
            if swing.done >= 1.0 {
                *foot = Foot {
                    at: landing(home, self.velocity, 0.0),
                    heading,
                    ..Foot::default()
                };
                continue;
            }
            let t = swing.done;
            // O lugar de pousar é refeito a cada quadro: quem muda de rumo no meio do passo pousa no rumo novo.
            let to = landing(home, self.velocity, (1.0 - t) * lasts);
            let part = smooth(t);
            foot.at = swing.from.lerp(to, part);
            let away = foot.at - home;
            if away.length() > TRAIL {
                foot.at = home + away * (TRAIL / away.length());
            }
            foot.heading = swing.heading + wrap(heading - swing.heading) * part;
            let arc = (std::f32::consts::PI * t.powf(0.8)).sin();
            foot.lift = swing.lift * (1.0 - part) + (0.05 + 0.03 * speed.min(5.0)) * arc;
            // A ponta sobe no ar e o calcanhar pousa antes.
            let land = -0.3 * forward.max(0.0) * (std::f32::consts::PI * t.powi(3)).sin();
            foot.tip = swing.tip * (1.0 - t).powi(2) + land;
        }
    }
}

/// Onde o pé pousa, daqui a `left` segundos: à frente do quadril, para ele passar por cima.
fn landing(home: Vec3, velocity: Vec3, left: f32) -> Vec3 {
    let speed = velocity.length();
    if speed < WALKING {
        return home + velocity * left;
    }
    home + velocity * (left + stride(speed) * 0.8 / speed)
}

/// Uma perna reta, sem travar o joelho.
const STRAIGHT: f32 = 0.995;

/// Leva um tornozelo até `foot`, com o joelho para a frente dele. `weight`: quanto do caminho, a partir da animação.
pub fn step_to(
    bones: &mut [Bone],
    parents: &[i16],
    leg: Arm,
    foot: Pose,
    weight: f32,
) -> Option<()> {
    let [hip, knee, ankle] = [0, 1, 2].map(|i| model(bones, parents, leg[i]));
    let (hip, knee, ankle) = (hip?, knee?, ankle?);
    let to = Pose::new(
        ankle.position.lerp(foot.position, weight),
        crate::limb::mix(ankle.rotation, foot.rotation, weight),
    );
    let line = (to.position - hip.position).normalized()?;
    let turned = to.rotation * ankle.rotation.conjugate();
    let ahead = flat(turned.rotate(AHEAD)).normalized().unwrap_or(AHEAD);
    let upper = (knee.position - hip.position).normalized()?;
    let bent = (line + ahead * 0.5).normalized()?;
    let aim = crate::limb::mix(Quat::IDENTITY, between(upper, bent), weight);
    let thigh = Pose::new(hip.position, (aim * hip.rotation).normalized());
    put(bones, parents, leg[0], thigh)?;
    reach_within(bones, parents, leg, to, STRAIGHT)?;
    Some(())
}

#[cfg(test)]
mod tests {
    use super::*;

    const DT: f32 = 1.0 / 90.0;
    const HIP: Vec3 = Vec3::new(0.0, -0.1, 0.98);

    struct Walker {
        gait: Gait,
        ground: Ground,
        speed: Vec3,
        turning: f32,
        last: Option<[Vec3; 2]>,
    }

    impl Walker {
        fn new() -> Self {
            let mut w = Self {
                gait: Gait::new(),
                ground: Ground {
                    origin: Vec3::new(-1300.0, 900.0, 12.0),
                    turn: Quat::IDENTITY,
                },
                speed: Vec3::ZERO,
                turning: 0.0,
                last: None,
            };
            w.walk(0.5);
            w
        }

        /// Os pés no mundo.
        fn frame(&mut self) -> [Vec3; 2] {
            self.ground.origin = self.ground.origin + self.speed * DT;
            let turn = Quat::from_axis_angle(UP, self.turning * DT);
            self.ground.turn = (turn * self.ground.turn).normalized();
            let rest = [-0.1f32, 0.1].map(|x| Pose::new(Vec3::new(x, -0.1, 0.1), Quat::IDENTITY));
            let out = self.gait.step(&self.ground, HIP, (rest, HIP), true, DT);
            let feet = out.unwrap().0.map(|p| self.ground.outside(p.position));
            self.last = Some(feet);
            feet
        }

        fn walk(&mut self, seconds: f32) -> Vec<[Vec3; 2]> {
            (0..(seconds / DT) as usize).map(|_| self.frame()).collect()
        }

        fn hip(&self) -> Vec3 {
            self.ground.outside(HIP)
        }
    }

    /// Quanto os dois pés andam enquanto encostam no chão, e o maior salto de um quadro.
    fn slid(frames: &[[Vec3; 2]]) -> (f32, f32) {
        let floor = 12.1 + 0.002;
        let (mut slide, mut jump) = (0f32, 0f32);
        for pair in frames.windows(2) {
            for i in [0, 1] {
                let far = pair[0][i].distance(pair[1][i]);
                jump = jump.max(far);
                if pair[0][i].z < floor && pair[1][i].z < floor {
                    slide = slide.max(far);
                }
            }
        }
        (slide, jump)
    }

    fn steps(frames: &[[Vec3; 2]]) -> usize {
        let down = |f: &[Vec3; 2], i: usize| f[i].z < 12.1 + 0.002;
        let lifts = |i: usize| {
            let pairs = frames.windows(2);
            pairs.filter(|w| down(&w[0], i) && !down(&w[1], i)).count()
        };
        lifts(0) + lifts(1)
    }

    #[test]
    fn still_feet_do_not_move() {
        let mut w = Walker::new();
        let frames = w.walk(3.0);
        assert_eq!(steps(&frames), 0);
        assert!(slid(&frames).1 < 1e-3);
    }

    #[test]
    fn walking_and_running_plant_each_foot_and_keep_the_hip_between_them() {
        for speed in [0.6f32, 1.4, 3.0, 5.0, 7.5] {
            for way in [AHEAD, RIGHT, AHEAD * -1.0] {
                let mut w = Walker::new();
                w.speed = way * speed;
                w.walk(1.0);
                let mut far = 0f32;
                let mut frames = Vec::new();
                for _ in 0..270 {
                    let feet = w.frame();
                    for f in feet {
                        far = far.max(flat(f - w.hip()).length());
                    }
                    frames.push(feet);
                }
                let (slide, jump) = slid(&frames);
                assert!(slide < 0.01, "{speed}: o pé no chão andou {slide}");
                assert!(far < 0.75, "{speed}: pé a {far} do quadril");
                // Nenhum pé vai mais rápido que umas quatro vezes o corpo.
                assert!(jump < (speed * 4.5 + 2.0) * DT, "{speed}: {jump}");
                let rate = steps(&frames) as f32 / 3.0;
                assert!((1.2..5.0).contains(&rate), "{speed}: {rate} passos/s");
            }
        }
    }

    #[test]
    fn the_first_step_comes_at_once_and_stopping_brings_the_feet_together() {
        let mut w = Walker::new();
        w.speed = AHEAD * 1.4;
        let first = w.walk(0.12);
        assert!(first.last().unwrap().iter().any(|f| f.z > 12.11), "atrasou");
        w.walk(1.0);
        w.speed = Vec3::ZERO;
        w.walk(0.9);
        let feet = w.frame();
        for (f, x) in feet.iter().zip([-0.1, 0.1]) {
            let home = w.ground.outside(Vec3::new(x, -0.1, 0.1));
            assert!(f.distance(home) < LOOSE + 0.01, "{f:?} {home:?}");
        }
    }

    #[test]
    fn turning_in_place_steps_instead_of_sliding() {
        let mut w = Walker::new();
        w.turning = 1.5;
        let frames = w.walk(2.0);
        assert!(steps(&frames) >= 4);
        assert!(slid(&frames).0 < 0.01);
    }

    #[test]
    fn a_teleport_brings_the_feet_and_the_air_gives_them_back() {
        let mut w = Walker::new();
        w.ground.origin = w.ground.origin + Vec3::new(40.0, 0.0, 0.0);
        let feet = w.frame();
        assert!(feet.iter().all(|f| flat(*f - w.hip()).length() < 0.2));
        let rest = [Pose::new(Vec3::new(0.0, 0.0, 0.5), Quat::IDENTITY); 2];
        let mut last = Some(1.0);
        for _ in 0..30 {
            let out = w.gait.step(&w.ground, HIP, (rest, HIP), false, DT);
            last = out.map(|o| o.1);
        }
        assert_eq!(last, None);
    }

    fn person(feet: [Vec3; 2]) -> Option<Steps> {
        Some(Steps {
            feet,
            toes: [None; 2],
        })
    }

    impl Walker {
        /// Um quadro com os pés da pessoa.
        fn with(&mut self, steps: Option<Steps>) -> [Vec3; 2] {
            let rest = [-0.1, 0.1].map(|x| Pose::new(Vec3::new(x, -0.1, 0.1), Quat::IDENTITY));
            self.ground.origin = self.ground.origin + self.speed * DT;
            let animated = (rest, HIP);
            let out = self
                .gait
                .step_as(&self.ground, HIP, animated, steps, true, DT);
            out.unwrap().0.map(|p| self.ground.outside(p.position))
        }
    }

    const STANDING: [Vec3; 2] = [Vec3::new(-0.15, 0.0, 0.0), Vec3::new(0.15, 0.0, 0.0)];

    #[test]
    fn the_persons_feet_come_in_and_leave_without_a_jump() {
        let mut w = Walker::new();
        let mut frames = w.walk(0.5);
        let raised = [STANDING[0], Vec3::new(0.15, 0.3, 0.25)];
        for n in 0..90 {
            // O pé sobe em meio segundo.
            let up = ((n - 40) as f32 / 45.0).clamp(0.0, 1.0);
            let feet = [STANDING[0], STANDING[1].lerp(raised[1], up)];
            frames.push(w.with(person(feet)));
        }
        assert_eq!(w.gait.seen(), 1.0);
        let hip = w.hip();
        let up = frames.last().unwrap()[1];
        assert!((up.z - 12.1 - 0.25).abs() < 0.01, "{up:?}");
        assert!((up.y - hip.y - 0.3).abs() < 0.03, "{up:?}");
        // Perdeu o rastreio com o pé no ar: ele desce como num passo.
        for _ in 0..90 {
            frames.push(w.with(None));
        }
        let down = frames.last().unwrap();
        assert!(down.iter().all(|f| f.z < 12.102), "{down:?}");
        assert!(slid(&frames).1 < 0.06, "{}", slid(&frames).1);
    }

    #[test]
    fn walking_by_the_stick_uses_our_steps() {
        let mut w = Walker::new();
        for _ in 0..60 {
            w.with(person(STANDING));
        }
        w.speed = AHEAD * 1.4;
        let mut frames = Vec::new();
        for _ in 0..180 {
            frames.push(w.with(person(STANDING)));
        }
        assert_eq!(w.gait.seen(), 0.0);
        assert!(steps(&frames) >= 4);
        assert!(slid(&frames[60..]).0 < 0.01);
    }

    #[test]
    fn tracking_noise_does_not_drag_a_planted_foot() {
        let mut w = Walker::new();
        let mut frames = Vec::new();
        for n in 0..180 {
            let noise = Vec3::new((n as f32).sin(), (n as f32 * 1.7).cos(), 0.0) * 0.008;
            frames.push(w.with(person(STANDING.map(|f| f + noise))));
        }
        assert!(slid(&frames[60..]).0 < 1e-3, "{}", slid(&frames[60..]).0);
    }

    #[test]
    fn the_hips_go_under_the_head_but_stay_when_bowing() {
        let ground = Ground {
            origin: Vec3::ZERO,
            turn: Quat::from_axis_angle(UP, 0.7),
        };
        let mut under = Under::new();
        let need = Vec3::new(0.1, -0.4, 0.0);
        // Nunca sobra mais que a inclinação da coluna, nem no primeiro quadro.
        assert!((need - under.step(need, 0.0, &ground, DT)).length() <= LEAN + 1e-4);
        for _ in 0..180 {
            under.step(need, 0.0, &ground, DT);
        }
        let left = need - under.step(need, 0.0, &ground, DT);
        assert!(left.length() < 0.02, "{left:?}");
        // Curvado 30 cm à frente, com a cabeça 8 cm mais baixa, o quadril fica.
        let mut under = Under::new();
        let bow = Vec3::new(0.0, 0.3, 0.0);
        assert_eq!(under.step(bow, 0.08, &ground, DT), Vec3::ZERO);
        // Agachado sem ir à frente, também.
        assert_eq!(under.step(Vec3::ZERO, 0.5, &ground, DT), Vec3::ZERO);
    }
}
