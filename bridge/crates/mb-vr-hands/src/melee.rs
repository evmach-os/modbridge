//! Golpes de arma branca com o movimento do braço, e o escudo. Só contas: as mãos vêm do headset, e o que cada golpe faz é com o jogo.
//!
//! | O que a mão faz | Resultado |
//! | --- | --- |
//! | um movimento curto e rápido com a lâmina | [`Stroke`] leve, com o lado para onde ela foi |
//! | arma o golpe (a mão sobe ou vai para trás do rosto, e para ali um instante) e solta | [`Stroke`] pesado |
//! | o mesmo, com a ponta na frente | estocada ([`Way::Thrust`]) |
//! | mexe a arma devagar, ou só a acomoda na mão | nada |
//! | balança sem parar | um golpe a cada ida e a cada volta; o ritmo e a energia são os do jogo |
//! | ergue o escudo atravessado à frente | [`Shield::guards`] |
//! | dá com o escudo para o lado, a partir dali | [`Shield::parries`], uma vez |
//! | empurra com o escudo para a frente, a partir dali | [`Shield::bashes`], uma vez |
//!
//! Tudo em metros, a partir da **cabeça da pessoa** (sem girar com ela): no espaço do mundo, andar pareceria mexer a arma.

use std::time::{Duration, Instant};

use mb_vr::HandInput;
use mb_vr::math::{Pose, Vec3};

use crate::deflect::Blade;

/// Um intervalo maior que este sem leituras: recomeça.
const GAP: Duration = Duration::from_millis(250);
/// Mais rápido que isto (m/s) nenhuma mão vai, nem a lâmina nela: o rastreamento pulou.
const JUMP: f32 = 15.0;
const BLADE_JUMP: f32 = 40.0;
/// Em quanto tempo a média da velocidade alcança a leitura, em segundos.
const SMOOTH: f32 = 0.025;

/// Para onde a lâmina foi, para quem a segura.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum Way {
    /// Um corte para a direita, para a esquerda, de cima para baixo ou de baixo para cima.
    Right,
    Left,
    Down,
    Up,
    /// Com a ponta na frente.
    Thrust,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Stroke {
    pub way: Way,
    /// A pessoa armou o golpe antes de soltar.
    pub heavy: bool,
}

/// O jeito de mover um tipo de arma.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Set {
    /// Do punho à ponta, quando o jogo não diz, em metros.
    pub length: f32,
    /// A velocidade da mão e a da lâmina, a partir das quais é um golpe (m/s), e quanto a mão já andou: a ponta de uma arma
    /// comprida vai longe só com o pulso.
    pub hand: f32,
    pub blade: f32,
    pub path: f32,
    /// Por quanto tempo a mão fica armada para o golpe sair pesado. `None` = nesta arma não há.
    pub wound: Option<Duration>,
    /// Ela estoca: o quanto o movimento vai na direção da lâmina (cosseno) e a velocidade da mão.
    pub thrust: Option<(f32, f32)>,
}

impl Set {
    /// Espada reta, de uma mão: corta e estoca.
    pub const STRAIGHT: Self = Self {
        length: 0.9,
        hand: 1.5,
        blade: 4.0,
        path: 0.1,
        wound: Some(Duration::from_millis(220)),
        thrust: Some((0.8, 1.5)),
    };
    /// Adaga: golpes curtos.
    pub const DAGGER: Self = Self {
        length: 0.35,
        hand: 1.4,
        blade: 2.4,
        path: 0.06,
        wound: Some(Duration::from_millis(180)),
        thrust: Some((0.7, 1.4)),
    };
    /// Curva ou katana: cortes largos; a estocada só sai bem feita.
    pub const CURVED: Self = Self {
        length: 0.95,
        path: 0.16,
        thrust: Some((0.88, 1.8)),
        ..Self::STRAIGHT
    };
    /// Rapieira e lança: a estocada sai fácil, e o corte só com um movimento largo.
    pub const POINT: Self = Self {
        length: 1.1,
        hand: 1.8,
        blade: 5.0,
        path: 0.28,
        thrust: Some((0.65, 1.2)),
        ..Self::STRAIGHT
    };
    /// Machado, maça, martelo: não estoca.
    pub const BLUNT: Self = Self {
        length: 0.7,
        blade: 3.4,
        thrust: None,
        ..Self::STRAIGHT
    };
    /// Arma enorme ou de cabo comprido: um arco grande, e mais tempo para armar.
    pub const HUGE: Self = Self {
        length: 1.4,
        blade: 4.5,
        path: 0.28,
        wound: Some(Duration::from_millis(320)),
        thrust: Some((0.85, 1.6)),
        ..Self::STRAIGHT
    };
    /// Punho e garra: a "lâmina" são os nós dos dedos, e o soco é a estocada.
    pub const FIST: Self = Self {
        length: 0.15,
        hand: 1.6,
        blade: 1.7,
        path: 0.1,
        wound: Some(Duration::from_millis(220)),
        thrust: Some((0.6, 1.5)),
    };
}

/// Armada: a mão parou (m/s) acima disto em relação aos olhos, ou atrás disto em relação ao rosto, e o golpe sai até tanto depois.
const WOUND_STILL: f32 = 0.9;
const WOUND_UP: f32 = -0.08;
const WOUND_BACK: f32 = 0.08;
const WOUND_KEEPS: Duration = Duration::from_millis(450);
/// O golpe acabou quando a lâmina cai a esta parte da velocidade dele, ou quando ela volta.
const ENDS: f32 = 0.35;
/// Dois golpes nunca saem mais perto que isto um do outro.
const APART: Duration = Duration::from_millis(180);

#[derive(Debug, Clone, Copy, Default)]
struct Track {
    at: Vec3,
    speed: Vec3,
}

impl Track {
    fn step(&mut self, to: Vec3, dt: f32, jump: f32) -> bool {
        let raw = (to - self.at) * (1.0 / dt);
        self.at = to;
        if raw.length() > jump {
            self.speed = Vec3::ZERO;
            return false;
        }
        self.speed = self.speed.lerp(raw, (dt / SMOOTH).min(1.0));
        true
    }
}

/// Os golpes de uma mão.
#[derive(Debug, Default)]
pub struct Strokes {
    last: Option<Instant>,
    hand: Track,
    blade: Track,
    /// Quanto a mão já andou neste movimento.
    path: f32,
    /// Desde quando a mão está armada, e até quando o golpe que sair dali é pesado.
    wound: Option<Instant>,
    until: Option<Instant>,
    /// O golpe que ainda não acabou: para onde foi, a maior velocidade e quando.
    going: Option<(Vec3, f32)>,
    gave: Option<Instant>,
}

impl Strokes {
    /// A mão armada já está pronta para um golpe pesado: bom para uma vibração curta.
    pub fn is_wound(&self, now: Instant) -> bool {
        self.until.is_some_and(|u| now < u)
    }

    /// Uma vez por leitura. `blade` a partir da cabeça; `None` = sem a arma na mão. `front` = para onde a pessoa está virada.
    pub fn step(
        &mut self,
        now: Instant,
        blade: Option<Blade>,
        front: Vec3,
        set: &Set,
    ) -> Option<Stroke> {
        let Some(blade) = blade else {
            *self = Self::default();
            return None;
        };
        let front = Vec3::new(front.x, 0.0, front.z).normalized()?;
        // Dois terços da lâmina: a ponta exagera um giro do pulso, e o punho quase não o mostra.
        let middle = blade.hilt.lerp(blade.tip, 0.66);
        let passed = self.last.map(|t| now.saturating_duration_since(t));
        if passed.is_some_and(|d| d.is_zero()) {
            return None;
        }
        self.last = Some(now);
        let Some(dt) = passed.filter(|d| *d <= GAP).map(|d| d.as_secs_f32()) else {
            self.again(blade.hilt, middle);
            return None;
        };
        let sound = self.hand.step(blade.hilt, dt, JUMP) & self.blade.step(middle, dt, BLADE_JUMP);
        if !sound {
            self.again(blade.hilt, middle);
            return None;
        }
        let (hand, fast) = (self.hand.speed.length(), self.blade.speed.length());

        let drawn = blade.hilt.y > WOUND_UP || blade.hilt.dot(front) < -WOUND_BACK;
        if let Some(need) = set.wound.filter(|_| drawn && hand < WOUND_STILL) {
            let since = *self.wound.get_or_insert(now);
            if now - since >= need {
                self.until = Some(now + WOUND_KEEPS);
            }
        } else {
            self.wound = None;
        }

        if let Some((way, most)) = &mut self.going {
            let back = self.blade.speed.dot(*way) < 0.0;
            *most = most.max(fast);
            if !back && fast > *most * ENDS {
                return None;
            }
            self.going = None;
            self.path = 0.0;
        }
        if fast < set.blade * ENDS {
            self.path = 0.0;
            return None;
        }
        self.path += hand * dt;
        if self.gave.is_some_and(|t| now - t < APART) {
            return None;
        }

        let along = (blade.tip - blade.hilt).normalized()?;
        let moves = self.hand.speed.normalized()?;
        let ahead = moves.dot(front) > 0.5;
        let stabs = (set.thrust)
            .is_some_and(|(point, speed)| ahead && moves.dot(along) > point && hand > speed);
        let cuts = hand > set.hand && fast > set.blade && self.path > set.path;
        // A caminho de uma estocada a lâmina também anda depressa: só corta o que atravessa.
        let across = self.blade.speed.normalized()?.dot(along).abs() < 0.8;
        let way = if stabs {
            Way::Thrust
        } else if cuts && across {
            self.side(front)?
        } else {
            return None;
        };
        // Levar a mão para trás, ou para cima sem ir à frente, arma o golpe e não golpeia.
        let (rises, goes) = (moves.y, moves.dot(front));
        if way != Way::Thrust && (goes < -0.6 || rises > 0.5 && goes < 0.25) {
            return None;
        }
        let heavy = self.is_wound(now);
        self.going = Some((self.blade.speed * (1.0 / fast), fast));
        (self.gave, self.until, self.wound) = (Some(now), None, None);
        Some(Stroke { way, heavy })
    }

    fn again(&mut self, hand: Vec3, blade: Vec3) {
        *self = Self {
            last: self.last,
            gave: self.gave,
            ..Self::default()
        };
        self.hand.at = hand;
        self.blade.at = blade;
    }

    /// `None` = ainda vai quase só para a frente, como um golpe de cima no começo: o lado aparece logo depois.
    fn side(&self, front: Vec3) -> Option<Way> {
        let right = front.cross(Vec3::UP).normalized()?;
        let (x, y) = (self.blade.speed.dot(right), self.blade.speed.y);
        if x.abs().max(y.abs()) < 0.6 * self.blade.speed.length() {
            return None;
        }
        Some(match (x.abs() > y.abs(), x > 0.0, y > 0.0) {
            (true, true, _) => Way::Right,
            (true, false, _) => Way::Left,
            (false, _, true) => Way::Up,
            (false, _, false) => Way::Down,
        })
    }
}

/// O escudo erguido: a mão à frente do rosto e entre a cintura e os olhos, com o braço atravessado. Erguido, ele aguenta um pouco mais
/// de folga, para não piscar.
const GUARD_AHEAD: f32 = 0.18;
const GUARD_HEIGHT: (f32, f32) = (-0.5, 0.1);
const GUARD_ACROSS: f32 = 0.45;
const GUARD_SLACK: f32 = 0.08;
/// O tapa: velocidade da mão para o lado de fora (m/s), e até quanto tempo depois de estar erguido ele vale.
const PARRY: f32 = 1.7;
const PARRY_FROM: Duration = Duration::from_millis(250);
const PARRY_APART: Duration = Duration::from_millis(600);
/// O empurrão: velocidade da mão para a frente (m/s), que é mais do que se usa para erguer o escudo.
const BASH: f32 = 1.5;

/// O escudo no braço de uma das mãos.
#[derive(Debug, Default)]
pub struct Shield {
    last: Option<Instant>,
    hand: Track,
    up: bool,
    /// Até quando ele esteve erguido.
    seen: Option<Instant>,
    /// Até quando ele esteve erguido e parado.
    still: Option<Instant>,
    gave: Option<Instant>,
    parried: bool,
    bashed: bool,
}

impl Shield {
    pub fn guards(&self) -> bool {
        self.up
    }

    /// Nesta leitura, a pessoa aparou.
    pub fn parries(&self) -> bool {
        self.parried
    }

    /// Nesta leitura, a pessoa empurrou com o escudo.
    pub fn bashes(&self) -> bool {
        self.bashed
    }

    /// Uma vez por leitura. `right` = o escudo está na mão direita; `None` = sem escudo.
    pub fn step(
        &mut self,
        now: Instant,
        input: Option<&HandInput>,
        head: Pose,
        front: Vec3,
        right: bool,
    ) {
        (self.parried, self.bashed) = (false, false);
        let found = input.and_then(|i| {
            let front = Vec3::new(front.x, 0.0, front.z).normalized()?;
            Some((i.grip?.pose.position - head.position, i.aim?, front))
        });
        let Some((at, aim, front)) = found else {
            *self = Self::default();
            return;
        };
        let before = self.last.replace(now);
        let dt = before.map(|t| now.saturating_duration_since(t));
        match dt.filter(|d| !d.is_zero() && *d <= GAP) {
            Some(dt) => {
                self.hand.step(at, dt.as_secs_f32(), JUMP);
            }
            None => {
                self.hand = Track {
                    at,
                    speed: Vec3::ZERO,
                }
            }
        }
        let side = front.cross(Vec3::UP) * if right { 1.0 } else { -1.0 };
        let slack = if self.up { GUARD_SLACK } else { 0.0 };
        let (low, high) = GUARD_HEIGHT;
        // A mão do escudo aponta para o outro lado do corpo.
        let across = -aim.rotation.rotate(Vec3::FORWARD).dot(side);
        self.up = at.dot(front) > GUARD_AHEAD - slack
            && (low - slack..high + slack).contains(&at.y)
            && across > GUARD_ACROSS - slack * 2.0;
        // Erguer o escudo depressa também leva a mão à frente: o empurrão só vale com ele já parado ali.
        let steady = self.up && self.hand.speed.length() < WOUND_STILL;
        if steady {
            self.still = Some(now);
        }
        if self.up {
            self.seen = Some(now);
        }
        let speed = self.hand.speed;
        let swats = speed.dot(side) > PARRY && speed.dot(side) > speed.length() * 0.6;
        let from = self.seen.is_some_and(|t| now - t < PARRY_FROM);
        let rested = self.gave.is_none_or(|t| now - t > PARRY_APART);
        if swats && from && rested {
            self.gave = Some(now);
            self.parried = true;
        }
        let shoves = speed.dot(front) > BASH && speed.dot(front) > speed.length() * 0.7;
        let from = self.still.is_some_and(|t| now - t < PARRY_FROM);
        if shoves && from && rested && !self.parried {
            self.gave = Some(now);
            self.bashed = true;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_vr::math::Quat;
    use mb_vr::runtime::Grip;

    const FRAME: Duration = Duration::from_millis(14);

    /// A mão (a partir da cabeça) e para onde a lâmina aponta.
    type Key = (u64, [f32; 3], [f32; 3]);

    fn v([x, y, z]: [f32; 3]) -> Vec3 {
        Vec3::new(x, y, z)
    }

    /// O movimento por pontos no tempo, com a partida e a chegada suaves.
    fn play(keys: &[Key]) -> Vec<Stroke> {
        play_as(&Set::STRAIGHT, keys)
    }

    fn play_as(set: &Set, keys: &[Key]) -> Vec<Stroke> {
        let (start, mut strokes) = (Instant::now(), Strokes::default());
        let end = keys.last().unwrap().0;
        let mut out = Vec::new();
        let mut at = 0;
        while at <= end {
            let next = keys.iter().position(|k| k.0 >= at).unwrap();
            let (a, b) = (keys[next.saturating_sub(1)], keys[next]);
            let part = (at - a.0.min(at)) as f32 / (b.0 - a.0).max(1) as f32;
            let part = part * part * (3.0 - 2.0 * part);
            let hilt = v(a.1).lerp(v(b.1), part);
            let way = v(a.2).lerp(v(b.2), part).normalized().unwrap();
            let blade = Blade {
                hilt,
                tip: hilt + way * set.length,
            };
            let now = start + Duration::from_millis(at);
            out.extend(strokes.step(now, Some(blade), Vec3::FORWARD, set));
            at += FRAME.as_millis() as u64;
        }
        out
    }

    const READY: [f32; 3] = [0.25, -0.35, -0.35];
    const UP: [f32; 3] = [0.0, 0.9, -0.4];

    #[test]
    fn a_quick_cut_is_light_and_says_its_side() {
        let cut = play(&[
            (0, [0.35, -0.3, -0.3], [0.8, 0.3, -0.5]),
            (300, [0.35, -0.3, -0.3], [0.8, 0.3, -0.5]),
            (480, [-0.25, -0.35, -0.4], [-0.8, 0.0, -0.5]),
            (900, [-0.25, -0.35, -0.4], [-0.8, 0.0, -0.5]),
        ]);
        let light = Stroke {
            way: Way::Left,
            heavy: false,
        };
        assert_eq!(cut, [light]);
    }

    #[test]
    fn a_wound_up_cut_is_heavy() {
        let raised: [f32; 3] = [0.25, 0.15, 0.0];
        let cut = play(&[
            (0, READY, UP),
            (400, raised, [0.0, 0.7, 0.7]),
            (800, raised, [0.0, 0.7, 0.7]),
            (1000, [0.1, -0.4, -0.5], [0.0, -0.3, -0.9]),
            (1400, [0.1, -0.4, -0.5], [0.0, -0.3, -0.9]),
        ]);
        let heavy = Stroke {
            way: Way::Down,
            heavy: true,
        };
        assert_eq!(cut, [heavy]);
    }

    #[test]
    fn raising_the_sword_fast_is_not_a_cut() {
        let raised = play(&[
            (0, [0.3, -0.5, -0.3], [0.0, 0.5, -0.85]),
            (300, [0.3, -0.5, -0.3], [0.0, 0.5, -0.85]),
            (600, [0.25, 0.2, 0.05], [0.0, 0.3, 0.95]),
            (700, [0.25, 0.2, 0.05], [0.0, 0.3, 0.95]),
        ]);
        assert_eq!(raised, []);
    }

    #[test]
    fn point_first_is_a_thrust() {
        let ahead = [0.0, 0.05, -1.0];
        let thrust = play(&[
            (0, [0.2, -0.3, -0.15], ahead),
            (300, [0.2, -0.3, -0.15], ahead),
            (470, [0.1, -0.25, -0.6], ahead),
            (900, [0.2, -0.3, -0.15], ahead),
        ]);
        let light = Stroke {
            way: Way::Thrust,
            heavy: false,
        };
        assert_eq!(thrust, [light]);
    }

    #[test]
    fn each_weapon_has_its_own_way() {
        let ahead = [0.0, 0.05, -1.0];
        let push = [
            (0, [0.2, -0.3, -0.15], ahead),
            (300, [0.2, -0.3, -0.15], ahead),
            (470, [0.1, -0.25, -0.6], ahead),
            (900, [0.1, -0.25, -0.6], ahead),
        ];
        for set in [Set::DAGGER, Set::POINT, Set::CURVED, Set::HUGE, Set::FIST] {
            let ways: Vec<Way> = play_as(&set, &push).iter().map(|s| s.way).collect();
            assert_eq!(ways, [Way::Thrust], "{set:?}");
        }
        assert_eq!(play_as(&Set::BLUNT, &push), []);
        // Um corte curto, do pulso: com a adaga vale, e com uma arma enorme não.
        let flick = [
            (0, [0.2, -0.3, -0.35], [0.6, 0.3, -0.7]),
            (300, [0.2, -0.3, -0.35], [0.6, 0.3, -0.7]),
            (430, [-0.05, -0.3, -0.38], [-0.3, 0.2, -0.9]),
            (800, [-0.05, -0.3, -0.38], [-0.3, 0.2, -0.9]),
        ];
        assert_eq!(play_as(&Set::DAGGER, &flick).len(), 1);
        // Uma arma comprida pede o braço, e não só o pulso.
        for set in [Set::POINT, Set::HUGE] {
            assert_eq!(play_as(&set, &flick), [], "{set:?}");
        }
        let wide = [
            (0, [0.4, -0.2, -0.2], [0.9, 0.3, -0.3]),
            (300, [0.4, -0.2, -0.2], [0.9, 0.3, -0.3]),
            (560, [-0.3, -0.35, -0.35], [-0.9, 0.0, -0.3]),
            (900, [-0.3, -0.35, -0.35], [-0.9, 0.0, -0.3]),
        ];
        for set in [Set::POINT, Set::HUGE, Set::CURVED, Set::BLUNT] {
            let ways: Vec<Way> = play_as(&set, &wide).iter().map(|s| s.way).collect();
            assert_eq!(ways, [Way::Left], "{set:?}");
        }
    }

    #[test]
    fn walking_about_with_the_sword_strikes_nobody() {
        // Erguer, baixar e girar o pulso sem pressa.
        let calm = play(&[
            (0, READY, UP),
            (700, [0.3, -0.1, -0.3], [0.0, 1.0, 0.2]),
            (1400, [0.3, -0.7, -0.1], [0.0, -0.5, -0.8]),
            (2100, READY, UP),
            (2500, READY, [-0.7, 0.6, -0.4]),
        ]);
        assert_eq!(calm, []);
    }

    #[test]
    fn back_and_forth_gives_one_for_each_way() {
        let (a, b) = ([0.35, -0.3, -0.35], [-0.25, -0.3, -0.4]);
        let (to, fro) = ([0.8, 0.2, -0.5], [-0.8, 0.2, -0.5]);
        let both = play(&[
            (0, a, to),
            (300, a, to),
            (500, b, fro),
            (560, b, fro),
            (760, a, to),
            (1200, a, to),
        ]);
        let ways: Vec<Way> = both.iter().map(|s| s.way).collect();
        assert_eq!(ways, [Way::Left, Way::Right]);
    }

    fn held(at: [f32; 3], yaw: f32) -> HandInput {
        let pose = Pose::new(v(at), Quat::from_yaw(yaw.to_radians()));
        HandInput {
            grip: Some(Grip {
                pose,
                ..Grip::default()
            }),
            aim: Some(pose),
            ..HandInput::default()
        }
    }

    #[test]
    fn a_shield_across_the_body_guards_and_a_swat_parries_once() {
        let (start, mut shield) = (Instant::now(), Shield::default());
        let mut at = 0;
        let mut go = |shield: &mut Shield, hand: HandInput| {
            at += 14;
            let now = start + Duration::from_millis(at);
            shield.step(now, Some(&hand), Pose::IDENTITY, Vec3::FORWARD, false);
            (shield.guards(), shield.parries())
        };
        for _ in 0..20 {
            assert!(!go(&mut shield, held([-0.2, -0.7, -0.1], 0.0)).0);
        }
        let mut guarded = (false, false);
        for i in 0..40 {
            let part = (i as f32 / 25.0).min(1.0);
            guarded = go(
                &mut shield,
                held(
                    [-0.05, -0.7 + 0.45 * part, -0.1 - 0.25 * part],
                    -60.0 * part,
                ),
            );
            assert!(!guarded.1, "erguer não apara");
        }
        assert!(guarded.0);
        let parried = (0..30)
            .filter(|i| {
                let part = (*i as f32 / 10.0).min(1.0);
                go(
                    &mut shield,
                    held([-0.05 - 0.5 * part, -0.25, -0.35], -60.0 + 50.0 * part),
                )
                .1
            })
            .count();
        assert_eq!(parried, 1);
    }

    #[test]
    fn a_shove_ahead_from_the_guard_bashes_once_and_raising_it_does_not() {
        let (start, mut shield) = (Instant::now(), Shield::default());
        let mut at = 0;
        let mut go = |shield: &mut Shield, ahead: f32, low: f32| {
            at += 14;
            let now = start + Duration::from_millis(at);
            let hand = held([-0.05, -0.25 - low, -ahead], -60.0);
            shield.step(now, Some(&hand), Pose::IDENTITY, Vec3::FORWARD, false);
            (shield.bashes(), shield.parries())
        };
        // Ergue depressa, e para.
        for i in 0..40 {
            let part = (i as f32 / 12.0).min(1.0);
            let did = go(&mut shield, 0.05 + 0.25 * part, 0.4 * (1.0 - part));
            assert_eq!(did, (false, false), "erguer não empurra");
        }
        assert!(shield.guards());
        // Andar com ele devagar também não.
        for i in 0..40 {
            assert!(!go(&mut shield, 0.3 - 0.05 * i as f32 / 40.0, 0.0).0);
        }
        let shoves = (0..40)
            .map(|i| go(&mut shield, 0.25 + 0.3 * (i as f32 / 9.0).min(1.0), 0.0))
            .filter(|(bashed, parried)| {
                assert!(!parried);
                *bashed
            })
            .count();
        assert_eq!(shoves, 1);
    }
}
