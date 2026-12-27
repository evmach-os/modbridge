//! Ameaçar com a arma: quem ela aponta, e por quanto tempo. Só contas; a reação é a que o jogo já tem para arma apontada.

use std::time::{Duration, Instant};

use mb_vr::math::Vec3;

/// Mais longe que isto não é uma ameaça a ninguém em especial.
pub const NEAR: f32 = 6.0;
/// Quanto o cano pode passar ao lado do peito, em metros.
const BODY: f32 = 0.35;
/// Quem já está na mira só sai dela um pouco depois.
const STAY: f32 = 1.4;
/// Do chão até o peito.
const CHEST: f32 = 1.2;
const DWELL: Duration = Duration::from_secs(1);
/// Uma tremida da mão não recomeça a conta.
const BLINK: Duration = Duration::from_millis(250);

/// Mais abaixo dos olhos que isto, a arma está abaixada, para onde quer que aponte.
const LOWERED: f32 = 0.5;

/// A arma está erguida? Alturas no mundo.
pub fn raised(gun: Vec3, eyes: Vec3) -> bool {
    gun.z > eyes.z - LOWERED
}

/// O que avisar ao jogo sobre a pessoa.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Notice {
    Aimed(u64),
    Stopped(u64),
}

/// A pessoa na mira: o número dela, desde quando e quando foi vista por último.
#[derive(Debug, Clone, Copy)]
struct Target {
    id: u64,
    since: Instant,
    seen: Instant,
    told: bool,
}

#[derive(Debug, Default)]
pub struct Threat {
    target: Option<Target>,
}

impl Threat {
    /// `people` = número e posição, no chão, de cada civil perto. `gun` = de onde e para onde a arma aponta (direção com
    /// tamanho 1); `None` = sem arma de fogo na mão.
    pub fn step(
        &mut self,
        now: Instant,
        gun: Option<(Vec3, Vec3)>,
        people: &[(u64, Vec3)],
    ) -> Option<Notice> {
        let held = self.target.map(|t| t.id);
        let aimed = gun.and_then(|(from, front)| {
            let hit = |&(id, feet): &(u64, Vec3)| {
                let way = feet + Vec3::new(0.0, 0.0, CHEST) - from;
                let along = way.dot(front);
                let body = BODY * if held == Some(id) { STAY } else { 1.0 };
                let aside = (way - front * along).length();
                (along > 0.0 && along < NEAR && aside < body).then_some((id, along))
            };
            let hits = people.iter().filter_map(hit);
            hits.min_by(|a, b| a.1.total_cmp(&b.1)).map(|(id, _)| id)
        });
        match (&mut self.target, aimed) {
            (Some(t), Some(id)) if t.id == id => {
                t.seen = now;
                if !t.told && now - t.since >= DWELL {
                    t.told = true;
                    return Some(Notice::Aimed(id));
                }
                None
            }
            (Some(t), _) if gun.is_some() && now - t.seen < BLINK => None,
            (old, _) => {
                let left = old.filter(|t| t.told).map(|t| Notice::Stopped(t.id));
                *old = aimed.map(|id| Target {
                    id,
                    since: now,
                    seen: now,
                    told: false,
                });
                left
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const GUN: Vec3 = Vec3::new(0.0, 0.0, 1.4);
    const FRONT: Vec3 = Vec3::new(0.0, 1.0, 0.0);

    /// Aponta por `ms`, a 20 por segundo, e devolve os avisos.
    fn hold(
        t: &mut Threat,
        now: &mut Instant,
        ms: u64,
        gun: Option<(Vec3, Vec3)>,
        people: &[(u64, Vec3)],
    ) -> Vec<Notice> {
        let mut out = Vec::new();
        for _ in 0..ms / 50 {
            *now += Duration::from_millis(50);
            out.extend(t.step(*now, gun, people));
        }
        out
    }

    #[test]
    fn one_second_on_someone_near_is_one_notice() {
        let (mut t, mut now) = (Threat::default(), Instant::now());
        let gun = Some((GUN, FRONT));
        let people = [(7, Vec3::new(0.1, 3.0, 0.0)), (8, Vec3::new(0.0, 5.0, 0.0))];
        assert_eq!(hold(&mut t, &mut now, 900, gun, &people), []);
        assert_eq!(
            hold(&mut t, &mut now, 3000, gun, &people),
            [Notice::Aimed(7)]
        );
        // Uma tremida curta não conta; guardar a arma, sim.
        let away = Some((GUN, Vec3::new(1.0, 0.0, 0.0)));
        assert_eq!(hold(&mut t, &mut now, 150, away, &people), []);
        assert_eq!(hold(&mut t, &mut now, 500, gun, &people), []);
        assert_eq!(
            hold(&mut t, &mut now, 500, None, &people),
            [Notice::Stopped(7)]
        );
    }

    #[test]
    fn far_beside_behind_or_unarmed_is_no_threat() {
        for (at, gun) in [
            ([0.0, 7.0, 0.0], true),
            ([0.8, 3.0, 0.0], true),
            ([0.0, -2.0, 0.0], true),
            ([0.0, 3.0, 0.0], false),
        ] {
            let (mut t, mut now) = (Threat::default(), Instant::now());
            let gun = gun.then_some((GUN, FRONT));
            let people = [(1, Vec3::new(at[0], at[1], at[2]))];
            assert_eq!(hold(&mut t, &mut now, 3000, gun, &people), [], "{at:?}");
        }
    }

    #[test]
    fn a_lowered_gun_is_no_threat() {
        let eyes = Vec3::new(0.0, 0.0, 1.7);
        assert!(raised(Vec3::new(0.2, 0.4, 1.4), eyes));
        assert!(!raised(Vec3::new(0.2, 0.2, 1.05), eyes), "no quadril");
        // Erguida, mas virada para os pés da pessoa.
        let (mut t, mut now) = (Threat::default(), Instant::now());
        let down = Vec3::new(0.0, 3.0, -1.4).normalized().unwrap();
        let people = [(1, Vec3::new(0.0, 3.0, 0.0))];
        assert_eq!(hold(&mut t, &mut now, 3000, Some((GUN, down)), &people), []);
    }

    #[test]
    fn passing_over_a_crowd_threatens_nobody() {
        let (mut t, mut now) = (Threat::default(), Instant::now());
        let people: Vec<_> = (0..5)
            .map(|i| (i, Vec3::new(i as f32 - 2.0, 3.0, 0.0)))
            .collect();
        for step in 0..40 {
            let front = Vec3::new(step as f32 / 20.0 - 1.0, 1.0, 0.0).normalized();
            let gun = Some((GUN, front.unwrap()));
            assert_eq!(hold(&mut t, &mut now, 100, gun, &people), []);
        }
    }
}
