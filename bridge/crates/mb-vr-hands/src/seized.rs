//! Quem é agarrado continua nos próprios olhos.
//!
//! O jogo mostra o agarrão por fora, ou pela cabeça da animação, que balança: em VR os dois enjoam. Aqui os olhos ficam onde estavam
//! no **tronco** do personagem, acompanham devagar o corpo empurrado, e só a pessoa vira a própria cabeça. Seguir os pés não basta: há
//! agarrões em que só o tronco vai para a frente, e a pessoa ficaria atrás das próprias costas.

use std::f32::consts::{PI, TAU};
use std::time::{Duration, Instant};

use mb_vr::HandInput;
use mb_vr::math::{Pose, Vec3};

use crate::deflect::{Blade, Stabs};

use crate::pad::{SQUEEZE_OFF, SQUEEZE_ON};

/// O corpo leva um instante para se virar para quem agarrou.
const FACES: Duration = Duration::from_millis(250);
/// Mais que isto, em radianos, quem agarrou está fora da vista: a frente da pessoa gira para ele, de uma vez só.
const UNSEEN: f32 = 0.9;
/// Em quanto tempo a vista chega perto de onde o corpo foi empurrado.
const DRAGGED: f32 = 0.12;
/// O tronco balança isto na animação sem levar a vista junto, em metros.
const SWAY: f32 = 0.06;

/// Onde a faca de quem está agarrado se pega: o tronco da pessoa, a partir da cabeça. A distância para os lados, e a altura.
const TRUNK: f32 = 0.4;
const FROM_HEAD: [f32; 2] = [0.12, 0.8];
/// Do punho à ponta, em metros.
const LENGTH: f32 = 0.3;

/// Quem é agarrado pega a faca no corpo e a crava em quem agarrou.
#[derive(Debug, Default)]
pub struct Free {
    stabs: Stabs,
    /// O lateral estava apertado no quadro anterior.
    closed: Option<bool>,
    took: bool,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Freed {
    /// A mão pegou a faca.
    Took,
    /// Cravou.
    Stabbed,
}

impl Free {
    /// Uma vez por quadro, enquanto dura. `holds` = a faca já estava na mão; `reversed` = com a pegada virada, veja [`crate::flip`].
    pub fn step(
        &mut self,
        now: Instant,
        head: Pose,
        hand: &HandInput,
        holds: bool,
        reversed: bool,
    ) -> Option<Freed> {
        let was = self.closed.unwrap_or(true);
        let closed = hand.squeeze > if was { SQUEEZE_OFF } else { SQUEEZE_ON };
        self.closed = Some(closed);
        let Some(at) = hand.grip.map(|g| g.pose.position - head.position) else {
            self.stabs = Stabs::default();
            return None;
        };
        let body = at.x.hypot(at.z) < TRUNK && (FROM_HEAD[0]..FROM_HEAD[1]).contains(&-at.y);
        let takes = closed && !was && body && !holds && !self.took;
        self.took = closed && (self.took || takes);
        let blade = Blade::held(hand, head.position, LENGTH, reversed);
        let blade = blade.filter(|_| holds || self.took);
        let front = head.rotation.rotate(Vec3::FORWARD);
        let stab = self.stabs.step(now, blade, front);
        if takes {
            return Some(Freed::Took);
        }
        stab.map(|_| Freed::Stabbed)
    }

    /// A mão pegou a faca neste agarrão, e ainda a segura?
    pub fn has_it(&self) -> bool {
        self.took
    }
}

/// Uma vez por agarrão; largue ao soltar-se. Vale em qualquer eixo: os rumos vêm prontos, em radianos.
#[derive(Debug, Clone, Copy)]
pub struct Seized {
    since: Instant,
    last: Instant,
    at: Vec3,
    faced: bool,
}

impl Seized {
    /// `eyes` = onde a vista estava no quadro anterior.
    pub fn new(eyes: Vec3, now: Instant) -> Self {
        Self {
            since: now,
            last: now,
            at: eyes,
            faced: false,
        }
    }

    /// De onde a cabeça da pessoa parte.
    pub fn eyes(&self) -> Vec3 {
        self.at
    }

    /// Uma vez por quadro. `over` = onde os olhos ficam no corpo agora, na altura de antes; `body` = o rumo do corpo no jogo; `look` = o de quem olha. Devolve quanto girar a frente da pessoa.
    pub fn step(&mut self, over: Vec3, body: f32, look: f32, now: Instant) -> f32 {
        let part = 1.0 - (-(now - self.last).as_secs_f32() / DRAGGED).exp();
        self.last = now;
        let way = over - self.at;
        let far = way.length();
        if far > SWAY {
            self.at = self.at + way * ((far - SWAY) / far * part);
        }
        if self.faced || now - self.since < FACES {
            return 0.0;
        }
        self.faced = true;
        let away = (body - look + PI).rem_euclid(TAU) - PI;
        if away.abs() > UNSEEN { away } else { 0.0 }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_vr::math::Quat;
    use mb_vr::runtime::Grip;

    #[test]
    fn the_view_follows_the_trunk_and_turns_once() {
        let mut now = Instant::now();
        let eyes = Vec3::new(1.1, 1.7, 2.0);
        let mut seized = Seized::new(eyes, now);
        assert_eq!(seized.eyes(), eyes);
        let pushed = eyes + Vec3::new(0.8, 0.0, 0.0);
        let (mut turned, mut turns, mut fastest) = (0.0, 0, 0.0f32);
        for _ in 0..90 {
            now += Duration::from_millis(11);
            let before = seized.eyes();
            let turn = seized.step(pushed, 3.0, -3.0 - turned, now);
            turned += turn;
            turns += u32::from(turn != 0.0);
            fastest = fastest.max((seized.eyes() - before).length());
        }
        // Chega onde o corpo foi parar, na mesma altura, sem pular de uma vez.
        assert!((seized.eyes() - pushed).length() < SWAY + 0.01);
        assert_eq!(seized.eyes().y, eyes.y);
        assert!(fastest < 0.1, "{fastest}");
        // De 3 a -3 radianos faltam só 0,28: quem agarrou já estava à vista.
        assert_eq!(turns, 0);

        let mut seized = Seized::new(eyes, now);
        assert_eq!(seized.step(eyes, 2.0, 0.0, now), 0.0);
        now += FACES;
        assert!((seized.step(eyes, 2.0, 0.0, now) - 2.0).abs() < 1e-5);
        assert_eq!(seized.step(eyes, 2.0, 0.0, now), 0.0);
    }

    #[test]
    fn the_swaying_of_the_animation_does_not_shake_the_view() {
        let (mut now, eyes) = (Instant::now(), Vec3::new(0.0, 1.7, 0.0));
        let mut seized = Seized::new(eyes, now);
        for i in 0..200 {
            now += Duration::from_millis(11);
            let sway = Vec3::new(0.05 * (i as f32 * 0.4).sin(), 0.0, 0.0);
            seized.step(eyes + sway, 0.0, 0.0, now);
            assert_eq!(seized.eyes(), eyes);
        }
    }

    /// Agarrada, a pessoa leva a mão de `from` a `to` em `ms`, a partir da cabeça. O que valeu.
    fn moves(
        free: &mut Free,
        now: &mut Instant,
        way: [Vec3; 2],
        ms: u64,
        squeeze: f32,
        holds: bool,
    ) -> Vec<Freed> {
        let head = Pose::new(Vec3::new(0.0, 1.7, 0.0), Quat::IDENTITY);
        let steps = (ms / 11).max(1);
        let mut seen = Vec::new();
        for i in 1..=steps {
            *now += Duration::from_millis(11);
            let at = way[0].lerp(way[1], i as f32 / steps as f32) + head.position;
            let hand = HandInput {
                grip: Some(Grip {
                    pose: Pose::new(at, Quat::IDENTITY),
                    ..Grip::default()
                }),
                aim: Some(Pose::new(at, Quat::IDENTITY)),
                squeeze,
                ..HandInput::default()
            };
            seen.extend(free.step(*now, head, &hand, holds, false));
        }
        seen
    }

    const CHEST: Vec3 = Vec3::new(-0.1, -0.35, -0.15);
    const FOE: Vec3 = Vec3::new(0.0, -0.3, -0.65);

    #[test]
    fn a_knife_taken_from_the_chest_frees() {
        let (mut free, mut now) = (Free::default(), Instant::now());
        assert!(moves(&mut free, &mut now, [FOE, CHEST], 300, 0.0, false).is_empty());
        let took = moves(&mut free, &mut now, [CHEST, CHEST], 200, 1.0, false);
        assert_eq!(took, [Freed::Took]);
        assert!(free.has_it());
        let did = moves(&mut free, &mut now, [CHEST, FOE], 160, 1.0, false);
        assert_eq!(did, [Freed::Stabbed]);
    }

    #[test]
    fn a_knife_in_the_hand_only_has_to_stab() {
        let (mut free, mut now) = (Free::default(), Instant::now());
        moves(&mut free, &mut now, [CHEST, CHEST], 100, 0.0, true);
        let did = moves(&mut free, &mut now, [CHEST, FOE], 160, 0.0, true);
        assert_eq!(did, [Freed::Stabbed]);
    }

    #[test]
    fn a_reversed_blade_frees_with_a_stab_down() {
        let head = Pose::new(Vec3::new(0.0, 1.7, 0.0), Quat::IDENTITY);
        for (reversed, times) in [(true, 1), (false, 0)] {
            let (mut free, mut now, mut stabs) = (Free::default(), Instant::now(), 0);
            for i in 0..30 {
                now += Duration::from_millis(11);
                // Parada, e depois meio metro para baixo.
                let down = (i as f32 - 14.0).clamp(0.0, 12.0) / 12.0 * 0.5;
                let at = head.position + Vec3::new(0.0, -0.2 - down, -0.35);
                let hand = HandInput {
                    grip: Some(Grip {
                        pose: Pose::new(at, Quat::IDENTITY),
                        ..Grip::default()
                    }),
                    aim: Some(Pose::new(at, Quat::IDENTITY)),
                    ..HandInput::default()
                };
                let did = free.step(now, head, &hand, true, reversed);
                stabs += u32::from(did == Some(Freed::Stabbed));
            }
            assert_eq!(stabs, times, "{reversed}");
        }
    }

    #[test]
    fn a_hand_without_the_knife_does_not_spend_it() {
        // Agarrada com a pistola na mão: o lateral já vinha apertado, e sacudir não é cravar.
        let (mut free, mut now) = (Free::default(), Instant::now());
        for _ in 0..4 {
            assert!(moves(&mut free, &mut now, [CHEST, FOE], 160, 1.0, false).is_empty());
            assert!(moves(&mut free, &mut now, [FOE, CHEST], 160, 1.0, false).is_empty());
        }
        // E fechar a mão longe do corpo não pega nada.
        moves(&mut free, &mut now, [FOE, FOE], 100, 0.0, false);
        assert!(moves(&mut free, &mut now, [FOE, FOE], 100, 1.0, false).is_empty());
    }
}
