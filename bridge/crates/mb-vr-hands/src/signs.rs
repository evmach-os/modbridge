//! Gestos de corpo inteiro que não pegam nada: empurrar, sacudir, se abaixar, pedir que alguém fique longe ou venha, e fechar a mão em
//! algo do mundo. Só reconhecem; o adaptador sabe quando cada um vale no jogo dele.

use std::time::{Duration, Instant};

use mb_vr::InputState;
use mb_vr::math::{Pose, Quat, Vec3};

/// Um intervalo maior que este sem leituras: recomeça.
const GAP: Duration = Duration::from_millis(250);
/// Um empurrão: a mão vai para a frente a isto (m/s), por este caminho (m), e só vale outro depois de parar.
const PUSH: f32 = 1.8;
const PUSH_PATH: f32 = 0.15;
const PUSH_REST: f32 = 0.5;
/// Sacudir: a mão vai e volta a isto (m/s).
const SHAKE: f32 = 1.0;
/// Quanto a cabeça desce de quem estava em pé, e onde deixa de estar abaixada.
const DUCK: f32 = 0.35;
const RISE: f32 = 0.22;
/// A palma erguida para a frente, parada por este tempo.
const PALM: Duration = Duration::from_millis(450);
/// Depois de mostrar a palma, o tempo para fechar a mão e puxar, e o quanto.
const COME: Duration = Duration::from_millis(1500);
const PULL: f32 = 0.18;
const CLOSED: f32 = 0.6;
const OPEN: f32 = 0.25;

/// O que se pede a quem acompanha.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Call {
    /// A palma para a frente.
    Away,
    /// A mão se fecha e puxa.
    Near,
}

/// O que se viu nesta leitura.
#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct Seen {
    /// Cada mão empurrou: só na leitura em que o empurrão se completa.
    pub push: [bool; 2],
    /// Uma das mãos mudou de sentido, sacudindo.
    pub shake: bool,
    /// A pessoa está abaixada.
    pub ducked: bool,
    pub call: Option<Call>,
    /// Cada mão se fechou à frente do corpo.
    pub grasp: [bool; 2],
}

#[derive(Debug, Clone, Copy, Default)]
struct Track {
    last: Option<Vec3>,
    speed: Vec3,
    /// O quanto o empurrão já andou, e se ele já contou.
    path: f32,
    pushed: bool,
    way: Option<Vec3>,
    closed: bool,
}

#[derive(Debug, Default)]
pub struct Signs {
    at: Option<Instant>,
    hands: [Track; 2],
    /// A altura da cabeça de quem está em pé.
    tall: Option<f32>,
    ducked: bool,
    /// Desde quando a palma está erguida, e se já valeu.
    palm: Option<(Instant, bool)>,
    /// Quando ela foi vista pela última vez, e onde.
    shown: Option<(Instant, f32)>,
}

impl Signs {
    /// `body` = para onde o corpo está virado, em radianos. `free` = a mão que faz sinais.
    pub fn step(
        &mut self,
        now: Instant,
        head: Pose,
        body: f32,
        input: &InputState,
        free: usize,
    ) -> Seen {
        let before = self.at.replace(now);
        let dt = before.map(|t| now.saturating_duration_since(t));
        let dt = dt.filter(|dt| *dt <= GAP).map(|dt| dt.as_secs_f32());
        if dt.is_none() {
            *self = Self {
                at: self.at,
                ..Self::default()
            };
        }
        let turn = Quat::from_yaw(-body);
        // Direita, cima e frente, a partir dos olhos: quem anda pela sala não empurra.
        let local = |p: Vec3| {
            let p = turn.rotate(p - head.position);
            Vec3::new(p.x, p.y, -p.z)
        };
        let mut seen = Seen {
            ducked: self.duck(head.position.y),
            ..Seen::default()
        };
        for (h, hand) in input.hands.iter().enumerate() {
            let track = &mut self.hands[h];
            let Some(at) = hand.grip.map(|g| local(g.pose.position)) else {
                *track = Track::default();
                continue;
            };
            let last = track.last.replace(at);
            if let Some((last, dt)) = last.zip(dt).filter(|(_, dt)| *dt > 0.0) {
                // Média curta: um quadro torto do rastreamento não vira gesto.
                let raw = (at - last) * (1.0 / dt);
                track.speed = track.speed.lerp(raw, (dt / 0.03).min(1.0));
                seen.push[h] = track.push(dt);
                seen.shake |= track.shake();
            }
            let was = track.closed;
            track.closed = hand.squeeze > if was { OPEN } else { CLOSED };
            seen.grasp[h] = track.closed && !was && at.z > 0.2 && at.y > -0.9;
        }
        seen.call = self.call(now, turn, input, free);
        seen
    }

    fn duck(&mut self, height: f32) -> bool {
        // Quem se sentou ou voltou abaixado fica alto de novo ao se erguer.
        let tall = self.tall.map_or(height, |tall| tall.max(height));
        self.tall = Some(tall);
        let limit = if self.ducked { RISE } else { DUCK };
        self.ducked = tall - height > limit;
        self.ducked
    }

    fn call(&mut self, now: Instant, turn: Quat, input: &InputState, free: usize) -> Option<Call> {
        let hand = &input.hands[free];
        let track = &self.hands[free];
        let (at, aim) = track.last.zip(hand.aim)?;
        let points = turn.rotate(aim.rotation.rotate(Vec3::FORWARD));
        let open = hand.squeeze < OPEN && hand.trigger < OPEN;
        // Dedos para cima, braço à frente, na altura do peito ou acima.
        let raised = points.y > 0.6 && at.z > 0.35 && at.y > -0.4;
        if raised && open && track.speed.length() < 0.35 {
            let (since, done) = *self.palm.get_or_insert((now, false));
            self.shown = Some((now, at.z));
            if !done && now.saturating_duration_since(since) >= PALM {
                self.palm = Some((since, true));
                return Some(Call::Away);
            }
            return None;
        }
        if open {
            self.palm = None;
        }
        let (when, front) = self.shown?;
        if now.saturating_duration_since(when) > COME {
            self.shown = None;
            return None;
        }
        let near = track.closed && front - at.z > PULL;
        near.then(|| {
            self.shown = None;
            Call::Near
        })
    }
}

impl Track {
    fn push(&mut self, dt: f32) -> bool {
        let front = self.speed.z;
        if front < PUSH_REST {
            (self.path, self.pushed) = (0.0, false);
            return false;
        }
        self.path += front * dt;
        // Para a frente, e não de lado ou para baixo: esses são golpes.
        let straight = front > 0.7 * self.speed.length();
        let done = straight && front > PUSH && self.path > PUSH_PATH && !self.pushed;
        self.pushed |= done;
        done
    }

    fn shake(&mut self) -> bool {
        let speed = self.speed.length();
        if speed < SHAKE {
            return false;
        }
        let way = self.speed * (1.0 / speed);
        match self.way {
            Some(before) if before.dot(way) > -0.5 => false,
            before => {
                self.way = Some(way);
                before.is_some()
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_vr::HandInput;
    use mb_vr::runtime::Grip;

    const EYES: Vec3 = Vec3::new(0.0, 1.7, 0.0);
    const REST: Vec3 = Vec3::new(-0.2, 1.3, -0.3);

    struct Person {
        signs: Signs,
        now: Instant,
        head: Vec3,
        hand: HandInput,
    }

    impl Person {
        fn new() -> Self {
            let mut p = Self {
                signs: Signs::default(),
                now: Instant::now(),
                head: EYES,
                hand: HandInput::default(),
            };
            p.goes(REST, 100, 0.0);
            p
        }

        /// A mão esquerda vai até `to` em `ms`, com os dedos `up` radianos para cima. Devolve o que se viu no caminho.
        fn goes(&mut self, to: Vec3, ms: u64, up: f32) -> Vec<Seen> {
            let from = self.hand.grip.map_or(to, |g| g.pose.position);
            let turn = Quat::from_axis_angle(Vec3::new(1.0, 0.0, 0.0), up);
            let steps = ms / 10;
            (1..=steps)
                .map(|i| {
                    self.now += Duration::from_millis(10);
                    let pose = Pose::new(from.lerp(to, i as f32 / steps as f32), turn);
                    self.hand.grip = Some(Grip {
                        pose,
                        ..Grip::default()
                    });
                    self.hand.aim = Some(pose);
                    let mut input = InputState::default();
                    input.hands[0] = self.hand;
                    let head = Pose::new(self.head, Quat::IDENTITY);
                    self.signs.step(self.now, head, 0.0, &input, 0)
                })
                .collect()
        }
    }

    #[test]
    fn a_fast_hand_forward_pushes_once() {
        let front = Vec3::new(-0.2, 1.35, -0.75);
        let pushes = |ms| {
            let seen = Person::new().goes(front, ms, 0.0);
            seen.iter().filter(|s| s.push[0]).count()
        };
        assert_eq!(pushes(150), 1);
        assert_eq!(pushes(900), 0, "devagar é só estender o braço");
        let aside = Person::new().goes(Vec3::new(0.3, 1.3, -0.3), 150, 0.0);
        assert!(aside.iter().all(|s| !s.push[0]), "de lado não é empurrão");
    }

    #[test]
    fn a_shake_counts_each_way() {
        let mut p = Person::new();
        let mut times = 0;
        for i in 0..6 {
            let x = if i % 2 == 0 { 0.0 } else { -0.2 };
            let seen = p.goes(Vec3::new(x, 1.3, -0.3), 100, 0.0);
            times += seen.iter().filter(|s| s.shake).count();
        }
        assert_eq!(times, 5);
        let slow = Person::new().goes(Vec3::new(0.0, 1.3, -0.3), 800, 0.0);
        assert!(slow.iter().all(|s| !s.shake));
    }

    #[test]
    fn lowering_the_head_ducks_until_it_rises() {
        let mut p = Person::new();
        let mut at = |y: f32| {
            p.head.y = y;
            let hand = p.head + (REST - EYES);
            p.goes(hand, 20, 0.0).pop().is_some_and(|s| s.ducked)
        };
        assert!(!at(1.70) && !at(1.45), "se inclinar não é se abaixar");
        assert!(at(1.25) && at(1.42), "não treme no limite");
        assert!(!at(1.60));
    }

    #[test]
    fn the_palm_sends_away_and_the_pull_brings_near() {
        let mut p = Person::new();
        let front = Vec3::new(-0.1, 1.55, -0.5);
        p.goes(front, 400, 1.3);
        let calls = |seen: Vec<Seen>| seen.iter().filter_map(|s| s.call).collect::<Vec<_>>();
        assert_eq!(calls(p.goes(front, 800, 1.3)), [Call::Away]);
        p.hand.squeeze = 1.0;
        let back = Vec3::new(-0.1, 1.45, -0.2);
        assert_eq!(calls(p.goes(back, 300, 0.6)), [Call::Near]);
        // Fechar e puxar sem ter mostrado a palma é pegar algo.
        let mut p = Person::new();
        p.goes(front, 400, 0.0);
        p.hand.squeeze = 1.0;
        let seen = p.goes(back, 300, 0.0);
        assert_eq!(seen.iter().filter(|s| s.grasp[0]).count(), 1);
        assert_eq!(calls(seen), []);
    }
}
