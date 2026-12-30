//! A pegada da faca: o gatilho da mão que a segura vira a lâmina para baixo, e outro aperto a desvira. Só contas: o jogo não vê esse
//! gatilho enquanto a faca está na mão, nem depois, até ele soltar.

use std::f32::consts::{FRAC_PI_2, PI};
use std::time::Instant;

use mb_vr::math::{Pose, Quat, Vec3};

use crate::limb::mix;

/// O gatilho aperta e solta aqui.
const PRESSED: f32 = 0.6;
const LOOSE: f32 = 0.3;
/// Mais tempo que isto sem leituras, em segundos: a pessoa estava num menu, e o gatilho que ela traz de lá não vale.
const GAP: f32 = 0.25;
/// Quanto a lâmina leva para virar, em segundos.
const TURNS: f32 = 0.12;

#[derive(Debug, Default)]
pub struct Flip {
    reversed: bool,
    /// O gatilho estava apertado. `None` = ainda não se viu.
    closed: Option<bool>,
    /// Ele foi apertado com a faca na mão: até soltar, não é do jogo.
    ours: bool,
    part: f32,
    last: Option<Instant>,
}

#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Flipped {
    /// A lâmina sai por baixo do punho: veja [`crate::deflect::Blade::held`].
    pub reversed: bool,
    /// Quanto ela já virou, de 0 a 1, para o desenho: veja [`turned`].
    pub part: f32,
    /// Virou ou desvirou agora: a mão vibra.
    pub now: bool,
    /// O jogo não pode ver o gatilho desta mão.
    pub mutes: bool,
}

impl Flip {
    /// Uma vez por quadro. `holds` = a faca está nesta mão; `trigger` = o gatilho dela. Guardar a faca a desvira.
    pub fn step(&mut self, now: Instant, holds: bool, trigger: f32) -> Flipped {
        let dt = (self.last.replace(now)).map_or(0.0, |t| (now - t).as_secs_f32());
        // Quem já vinha apertando não pediu nada.
        let was = self.closed.filter(|_| dt < GAP).unwrap_or(true);
        let closed = trigger > if was { LOOSE } else { PRESSED };
        self.closed = Some(closed);
        let presses = closed && !was && holds;
        self.ours = closed && (self.ours || holds);
        self.reversed = holds && self.reversed != presses;
        let to = f32::from(u8::from(self.reversed));
        self.part = if holds {
            let step = dt / TURNS;
            self.part + (to - self.part).clamp(-step, step)
        } else {
            0.0
        };
        Flipped {
            reversed: self.reversed,
            part: self.part,
            now: presses,
            mutes: holds || self.ours,
        }
    }
}

/// Onde a faca fica com a pegada virada `part`. `held` = onde ela está com a comum; `hand` = o punho da mão e para onde ela aponta (a
/// frente em −Z), tudo no mesmo espaço. A lâmina gira em volta do punho, da frente para baixo, com o fio para fora.
pub fn turned(held: Pose, hand: Pose, part: f32) -> Pose {
    let down = Quat::from_axis_angle(Vec3::new(1.0, 0.0, 0.0), -FRAC_PI_2);
    let whole = Quat::from_yaw(PI) * down;
    let turn = mix(Quat::IDENTITY, whole, part.clamp(0.0, 1.0));
    let from_hand = hand.inverse() * held;
    hand * Pose::new(turn.rotate(from_hand.position), turn * from_hand.rotation)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::deflect::Blade;
    use mb_vr::HandInput;
    use mb_vr::runtime::Grip;
    use std::time::Duration;

    /// Uma leitura a cada 11 ms.
    fn run(flip: &mut Flip, now: &mut Instant, holds: bool, trigger: f32, times: u32) -> Flipped {
        let mut last = Flipped::default();
        for _ in 0..times {
            *now += Duration::from_millis(11);
            let did = flip.step(*now, holds, trigger);
            last = Flipped {
                now: last.now || did.now,
                ..did
            };
        }
        last
    }

    #[test]
    fn each_press_turns_the_blade_once_and_the_game_never_sees_it() {
        let (mut flip, mut now) = (Flip::default(), Instant::now());
        assert!(!run(&mut flip, &mut now, false, 0.0, 5).mutes);
        let held = run(&mut flip, &mut now, true, 0.0, 5);
        assert!(!held.reversed && held.mutes, "nem o começo do aperto passa");
        // Segurar não vira de novo, e tremer no meio do curso também não.
        let first = flip.step(now, true, 1.0);
        assert!(first.now && first.reversed);
        let held = run(&mut flip, &mut now, true, 0.5, 30);
        assert!(!held.now && held.reversed && held.part == 1.0);
        run(&mut flip, &mut now, true, 0.0, 5);
        let back = run(&mut flip, &mut now, true, 1.0, 30);
        assert!(back.now && !back.reversed && back.part == 0.0);
    }

    #[test]
    fn a_trigger_already_pressed_does_not_turn_and_stays_ours_until_it_opens() {
        let (mut flip, mut now) = (Flip::default(), Instant::now());
        run(&mut flip, &mut now, false, 1.0, 5);
        let took = run(&mut flip, &mut now, true, 1.0, 5);
        assert!(!took.now && !took.reversed && took.mutes);
        // Guardou a faca e pegou a pistola com o dedo ainda no gatilho: não é um tiro.
        assert!(run(&mut flip, &mut now, false, 1.0, 20).mutes);
        assert!(!run(&mut flip, &mut now, false, 0.0, 1).mutes);
        assert!(!run(&mut flip, &mut now, false, 1.0, 5).mutes);
    }

    #[test]
    fn a_trigger_brought_from_a_menu_does_not_turn() {
        let (mut flip, mut now) = (Flip::default(), Instant::now());
        run(&mut flip, &mut now, true, 0.0, 5);
        now += Duration::from_secs(3);
        assert!(!run(&mut flip, &mut now, true, 1.0, 5).reversed);
        run(&mut flip, &mut now, true, 0.0, 5);
        assert!(run(&mut flip, &mut now, true, 1.0, 5).reversed);
    }

    #[test]
    fn a_knife_put_away_comes_back_the_common_way() {
        let (mut flip, mut now) = (Flip::default(), Instant::now());
        run(&mut flip, &mut now, true, 0.0, 2);
        assert!(run(&mut flip, &mut now, true, 1.0, 20).reversed);
        run(&mut flip, &mut now, true, 0.0, 2);
        assert_eq!(run(&mut flip, &mut now, false, 0.0, 1).part, 0.0);
        assert!(!run(&mut flip, &mut now, true, 0.0, 20).reversed);
    }

    /// A que se vê e a que vale nos gestos são a mesma, em qualquer rumo da mão.
    #[test]
    fn the_drawn_blade_is_where_the_gestures_think_it_is() {
        for degrees in [0.0f32, 70.0, 200.0] {
            let turn = Quat::from_yaw(degrees.to_radians())
                * Quat::from_axis_angle(Vec3::new(1.0, 0.0, 0.0), 0.4);
            let hand = Pose::new(Vec3::new(0.3, 1.2, -0.4), turn);
            let input = HandInput {
                grip: Some(Grip {
                    pose: hand,
                    ..Grip::default()
                }),
                aim: Some(hand),
                ..HandInput::default()
            };
            for (part, reversed) in [(0.0, false), (1.0, true)] {
                let blade = Blade::held(&input, Vec3::ZERO, 0.3, reversed).unwrap();
                let drawn = turned(hand, hand, part);
                let tip = drawn.transform_point(Vec3::FORWARD * 0.3);
                assert!(tip.distance(blade.tip) < 1e-3, "{tip:?} {:?}", blade.tip);
            }
            // O fio, embaixo na comum, fica para a frente.
            let edge = turned(hand, hand, 1.0)
                .rotation
                .rotate(Vec3::new(0.0, -1.0, 0.0));
            assert!(edge.distance(turn.rotate(Vec3::FORWARD)) < 1e-3);
        }
    }
}
