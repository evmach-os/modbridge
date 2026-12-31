//! A faca contra o golpe de um inimigo, e a cravada. Só contas: o golpe e a hora certa vêm do jogo, a lâmina vem da mão.
//!
//! | O que a mão faz | Resultado |
//! | --- | --- |
//! | leva a lâmina ao caminho do golpe, na hora que o jogo dá (com a folga de [`Slack`]) | [`Meets::Perfect`], uma vez por golpe |
//! | segura a lâmina erguida e atravessada no caminho | [`Meets::Guard`], enquanto estiver ali; depois de um movimento, só passada a folga |
//! | balança a faca sem parar | nada: um movimento logo depois do outro não vale, como em [`mb_third_person::parry`] |
//! | vai ao encontro do braço de quem começou a atacar, e não do corpo dele | [`Deflect::defends`]: não é um golpe da faca |
//! | moveu a lâmina antes da hora | [`Deflect::waits`]: num jogo em que a defesa também é um botão, ele espera pelo perfeito |
//! | golpe com a ponta, para a frente, ou para baixo com a pegada invertida | [`Stab`], uma vez por golpe |
//!
//! Tudo em metros, com Y para cima, a partir da **cabeça da pessoa** (sem girar com ela): no espaço do mundo, andar pareceria mexer a
//! faca. Se o inimigo está de costas, ou pode ser finalizado, quem sabe é o jogo.

use std::time::{Duration, Instant};

use mb_third_person::parry::{Guard, Parry};
use mb_vr::HandInput;
use mb_vr::math::Vec3;

/// Um intervalo maior que este sem leituras: recomeça.
const GAP: Duration = Duration::from_millis(250);
/// Mais rápido que isto (m/s) nenhuma mão vai: o rastreamento pulou, ou a pessoa girou em passos.
const JUMP: f32 = 18.0;
/// O meio da lâmina: a partir de que velocidade é um movimento de propósito, e quando ele acabou.
const STROKE: f32 = 1.2;
const STROKE_REST: f32 = 0.6;
/// Movendo-se junto com o golpe, a lâmina foge dele.
const ALONG: f32 = 0.6;
/// Uma lâmina na linha do golpe não o segura (cosseno).
const EDGE_ON: f32 = 0.85;
/// A defesa comum: por quanto tempo a mão está sem golpear.
const STEADY: f32 = 0.1;
/// Golpes que já foram aparados.
const KEPT: usize = 8;
/// Até onde se prevê o movimento da lâmina, em segundos, e a que distância do eixo do corpo ela o acerta. Quem apara deixa a lâmina
/// perto do próprio peito, e quem ataca chega a menos de um metro: com mais folga, a defesa viraria golpe.
const SOON: f32 = 0.12;
const BODY: f32 = 0.3;
/// O botão de defesa espera a hora certa até aqui depois de o golpe ser anunciado, em segundos. Se quem golpeia já está a esta distância
/// de onde vai acertar, não espera mais.
const PATIENCE: f32 = 0.22;
const ARRIVES: f32 = 0.45;
/// A cravada: velocidade da ponta (m/s), caminho (m), e o quanto ela vai na direção da lâmina e do alvo (cosseno).
const STAB: f32 = 2.0;
const STAB_PATH: f32 = 0.15;
const STAB_REST: f32 = 0.8;
const POINT_FIRST: f32 = 0.75;
const STAB_WAY: f32 = 0.7;

/// A lâmina nesta leitura.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Blade {
    pub hilt: Vec3,
    pub tip: Vec3,
}

impl Blade {
    /// Quando o jogo não diz onde ela está: da mão, a partir de `head`. `reversed` = a lâmina sai por baixo do punho.
    pub fn held(hand: &HandInput, head: Vec3, length: f32, reversed: bool) -> Option<Self> {
        let hilt = hand.grip?.pose.position - head;
        let turn = hand.aim?.rotation;
        let way = if reversed {
            // Fechada em volta do cabo, a mão aponta para a frente e a lâmina desce.
            turn.rotate(Vec3::new(0.0, -1.0, 0.0))
        } else {
            turn.rotate(Vec3::FORWARD)
        };
        Some(Self {
            hilt,
            tip: hilt + way * length,
        })
    }

    fn way(&self) -> Vec3 {
        (self.tip - self.hilt).normalized().unwrap_or(Vec3::ZERO)
    }
}

/// O golpe de um inimigo.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Blow {
    /// Diferente em cada golpe, também nos do mesmo inimigo.
    pub id: u64,
    /// De onde ele vem (a arma, a mão) e onde vai acertar.
    pub from: Vec3,
    pub to: Vec3,
    /// A que distância do caminho a lâmina ainda o encontra.
    pub width: f32,
    /// A hora certa do jogo, em segundos a partir de agora: quando abre (0 ou menos = já abriu) e quando fecha. `None` = não é
    /// agora. Um jogo que só diz "agora vale" passa `Some((0.0, 0.0))` enquanto vale.
    pub window: Option<(f32, f32)>,
}

impl Blow {
    /// Um golpe do qual só se sabe onde está, para onde vai e o quanto ainda anda.
    pub fn toward(id: u64, from: Vec3, way: Vec3, far: f32) -> Self {
        Self {
            id,
            from,
            to: from + way.normalized().unwrap_or(Vec3::ZERO) * far,
            width: 0.15,
            window: None,
        }
    }

    fn way(&self) -> Vec3 {
        (self.to - self.from).normalized().unwrap_or(Vec3::ZERO)
    }
}

/// A folga, em segundos: a mão leva mais tempo que um botão.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Slack {
    /// Quanto antes da hora o movimento já pode ter começado.
    pub early: f32,
    /// Quanto depois dela ele ainda vale.
    pub late: f32,
    /// Quanto a mão tem de sossegar, depois de `early`, para o próximo movimento valer.
    pub rest: f32,
}

impl Default for Slack {
    fn default() -> Self {
        Self {
            early: 0.35,
            late: 0.12,
            rest: 0.2,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Meets {
    Guard,
    Perfect,
}

/// Um ponto e a velocidade dele, com média curta: um quadro torto do rastreamento não vira golpe.
#[derive(Debug, Clone, Copy, Default)]
struct Track {
    last: Option<(Instant, Vec3)>,
    speed: Vec3,
}

impl Track {
    /// O tempo desde a última leitura. `None` = recomeçou.
    fn step(&mut self, now: Instant, at: Vec3) -> Option<f32> {
        let before = self.last.replace((now, at));
        let moved = before.and_then(|(then, from)| {
            let dt = now.saturating_duration_since(then);
            if dt > GAP {
                return None;
            }
            let dt = dt.as_secs_f32();
            let raw = if dt > 0.0 {
                (at - from) * (1.0 / dt)
            } else {
                self.speed
            };
            (raw.length() < JUMP).then_some((dt, raw))
        });
        let Some((dt, raw)) = moved else {
            self.speed = Vec3::ZERO;
            return None;
        };
        self.speed = self.speed.lerp(raw, (dt / 0.03).min(1.0));
        Some(dt)
    }
}

#[derive(Debug, Default)]
pub struct Deflect {
    pub slack: Slack,
    middle: Track,
    /// Segundos somados das leituras.
    clock: f64,
    stroke: bool,
    parry: Parry,
    /// Há quanto tempo a mão não golpeia.
    steady: f32,
    /// Quando começou o movimento que vale.
    began: Option<f64>,
    /// Os golpes que ele encontrou, e quando ele tinha começado.
    met: Vec<(u64, f64)>,
    /// Até quando vai a hora certa de cada golpe em que ela já abriu.
    open: Vec<(u64, f64)>,
    /// Quando cada golpe foi visto pela primeira vez.
    seen: Vec<(u64, f64)>,
    done: Vec<u64>,
}

impl Deflect {
    /// Uma vez por quadro, com os golpes que vêm na direção da pessoa. `blade` = `None` sem a faca na mão. O perfeito vem antes da defesa
    /// comum, se houver mais de um golpe.
    pub fn step(
        &mut self,
        now: Instant,
        blade: Option<Blade>,
        blows: &[Blow],
    ) -> Option<(u64, Meets)> {
        let middle = blade.map(|b| b.hilt.lerp(b.tip, 0.5));
        let dt = middle.and_then(|at| self.middle.step(now, at));
        let Some((blade, dt)) = blade.zip(dt) else {
            *self = Self {
                slack: self.slack,
                middle: middle.map_or(Track::default(), |_| self.middle),
                done: std::mem::take(&mut self.done),
                ..Self::default()
            };
            return None;
        };
        self.clock += f64::from(dt);
        let speed = self.middle.speed.length();
        self.stroke = speed > if self.stroke { STROKE_REST } else { STROKE };
        self.steady = if self.stroke { 0.0 } else { self.steady + dt };
        let how = Guard {
            open: self.slack.early,
            rest: self.slack.rest,
        };
        let meant = self.parry.step(&how, self.stroke, true, dt);
        self.began = meant.then(|| self.began.unwrap_or(self.clock));

        self.met.retain(|(id, _)| blows.iter().any(|b| b.id == *id));
        self.open
            .retain(|(id, _)| blows.iter().any(|b| b.id == *id));
        self.seen
            .retain(|(id, _)| blows.iter().any(|b| b.id == *id));
        let mut guard = None;
        for blow in blows {
            if !self.seen.iter().any(|(id, _)| *id == blow.id) {
                self.seen.push((blow.id, self.clock));
            }
            if self.done.contains(&blow.id) {
                continue;
            }
            if let Some((_, closes)) = blow.window.filter(|(opens, _)| *opens <= 0.0) {
                put(&mut self.open, blow.id, self.clock + f64::from(closes));
            }
            let there = crosses(&blade, blow);
            let flees = self.middle.speed.dot(blow.way()) > ALONG * speed && speed > STROKE_REST;
            if let Some(began) = self.began.filter(|_| there && !flees) {
                put(&mut self.met, blow.id, began);
            }
            if self.perfect(blow.id) {
                if self.done.len() == KEPT {
                    self.done.remove(0);
                }
                self.done.push(blow.id);
                return Some((blow.id, Meets::Perfect));
            }
            if there && self.steady >= STEADY && !self.early(blow.id) && guard.is_none() {
                guard = Some((blow.id, Meets::Guard));
            }
        }
        guard
    }

    /// Há quantos segundos começou o movimento que vale agora: serve para medir a folga num jogo.
    pub fn moving(&self) -> Option<f32> {
        self.began.map(|t| (self.clock - t) as f32)
    }

    /// Num jogo em que a defesa é também um botão, apertá-lo cedo pode gastar a hora certa: ele deve esperar por ela agora? `true` só com
    /// um movimento recente contra o golpe, e por pouco tempo. Na dúvida a resposta é não: a defesa comum nunca se perde. `blows` = os
    /// mesmos de [`Self::step`], que vem antes; vazio = alguém começou a atacar, e o golpe ainda não foi anunciado.
    pub fn waits(&self, blows: &[Blow]) -> bool {
        let find = |all: &[(u64, f64)], id| all.iter().find(|(i, _)| *i == id).map(|(_, t)| *t);
        let may = |b: &Blow| {
            let fresh = find(&self.seen, b.id)
                .is_some_and(|since| self.clock - since < f64::from(PATIENCE));
            fresh && self.early(b.id) && b.from.distance(b.to) > ARRIVES
        };
        let left = |b: &&Blow| !self.done.contains(&b.id);
        let mut left = blows.iter().filter(left).peekable();
        self.began.is_some() && (blows.is_empty() || left.peek().is_some() && left.all(may))
    }

    /// O movimento de agora defende, em vez de golpear? Quem se antecipa ao braço move a faca antes de o jogo dizer que vem um golpe: o
    /// golpe da faca interromperia o do inimigo antes da hora certa. `body` = do quadril à cabeça de quem ataca. Se a lâmina vai ao corpo
    /// dele, ela golpeia; se já encontrou o golpe, defende.
    pub fn defends(&self, blade: Blade, body: (Vec3, Vec3)) -> bool {
        if self.began.is_none() {
            return false;
        }
        let ahead = self.middle.speed * SOON;
        let reached = [Vec3::ZERO, ahead * 0.5, ahead]
            .into_iter()
            .any(|by| between((blade.hilt + by, blade.tip + by), body) < BODY);
        !reached || !self.met.is_empty()
    }

    /// Foi um movimento contra este golpe, e a hora certa ainda pode vir? A defesa comum agora a gastaria.
    fn early(&self, id: u64) -> bool {
        let met = self.met.iter().find(|(i, _)| *i == id);
        let opened = self.open.iter().any(|(i, _)| *i == id);
        !opened && met.is_some_and(|(_, t)| self.clock - t <= f64::from(self.slack.early))
    }

    /// Encontrou o golpe, e a hora certa está aberta ou acabou de fechar?
    fn perfect(&self, id: u64) -> bool {
        let find = |all: &[(u64, f64)]| all.iter().find(|(i, _)| *i == id).map(|(_, t)| *t);
        let Some((met, closes)) = find(&self.met).zip(find(&self.open)) else {
            return false;
        };
        let (early, late) = (f64::from(self.slack.early), f64::from(self.slack.late));
        self.clock - met <= early && self.clock <= closes + late
    }
}

fn put(all: &mut Vec<(u64, f64)>, id: u64, at: f64) {
    all.retain(|(i, _)| *i != id);
    all.push((id, at));
}

/// A lâmina está no caminho do golpe, e atravessada nele?
fn crosses(blade: &Blade, blow: &Blow) -> bool {
    let across = blade.way().dot(blow.way()).abs() < EDGE_ON;
    across && between((blade.hilt, blade.tip), (blow.from, blow.to)) < blow.width
}

/// A menor distância entre dois segmentos.
fn between(a: (Vec3, Vec3), b: (Vec3, Vec3)) -> f32 {
    let (u, v, w) = (a.1 - a.0, b.1 - b.0, a.0 - b.0);
    let (uu, uv, vv) = (u.dot(u).max(1e-9), u.dot(v), v.dot(v).max(1e-9));
    let (uw, vw) = (u.dot(w), v.dot(w));
    let det = uu * vv - uv * uv;
    let s = if det > 1e-9 {
        ((uv * vw - vv * uw) / det).clamp(0.0, 1.0)
    } else {
        0.0
    };
    let t = ((uv * s + vw) / vv).clamp(0.0, 1.0);
    // Com `t` preso a uma ponta, o melhor `s` muda.
    let s = ((uv * t - uw) / uu).clamp(0.0, 1.0);
    (a.0 + u * s).distance(b.0 + v * t)
}

/// Uma cravada: para que lado, e onde a ponta estava.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Stab {
    /// Para baixo, com a pegada invertida. Falso = para a frente.
    pub down: bool,
    pub tip: Vec3,
    /// Em m/s.
    pub speed: Vec3,
}

#[derive(Debug, Default)]
pub struct Stabs {
    tip: Track,
    from: Option<Vec3>,
    done: bool,
}

impl Stabs {
    /// `front` = para onde a pessoa está virada.
    pub fn step(&mut self, now: Instant, blade: Option<Blade>, front: Vec3) -> Option<Stab> {
        let Some(blade) = blade else {
            *self = Self::default();
            return None;
        };
        let fresh = self.tip.step(now, blade.tip).is_none();
        let speed = self.tip.speed.length();
        if fresh || speed < STAB_REST {
            (self.from, self.done) = (None, false);
            return None;
        }
        let way = self.tip.speed * (1.0 / speed);
        // Só conta o caminho com a ponta na frente: um corte não vira cravada no fim.
        if way.dot(blade.way()) < POINT_FIRST {
            self.from = None;
            return None;
        }
        let from = *self.from.get_or_insert(blade.tip);
        let down = way.y < -STAB_WAY;
        let ahead = front.normalized().is_some_and(|f| way.dot(f) > STAB_WAY);
        let far = blade.tip.distance(from) > STAB_PATH;
        if self.done || speed < STAB || !far || !(down || ahead) {
            return None;
        }
        self.done = true;
        Some(Stab {
            down,
            tip: blade.tip,
            speed: self.tip.speed,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const RATES: [f32; 2] = [72.0, 90.0];
    const HAND: Vec3 = Vec3::new(0.25, -0.35, -0.3);
    /// Atravessada à frente do peito.
    const RAISED: Vec3 = Vec3::new(0.1, -0.25, -0.4);
    const ACROSS: Vec3 = Vec3::new(-1.0, 0.3, 0.0);
    const AHEAD: Vec3 = Vec3::new(0.0, 0.1, -1.0);

    /// Uma pessoa com a faca, com a mão tremendo; `side` = -1 é canhota.
    struct Person {
        rate: f32,
        side: f32,
        frame: u32,
        begin: Instant,
        hand: Vec3,
        way: Vec3,
        deflect: Deflect,
        stabs: Stabs,
        stabbed: Vec<Stab>,
    }

    /// O golpe vem da frente, na altura do peito, e a hora certa é este intervalo, em segundos do teste.
    type When = (f32, f32);

    impl Person {
        fn new(rate: f32, side: f32) -> Self {
            Self {
                rate,
                side,
                frame: 0,
                begin: Instant::now(),
                hand: HAND,
                way: AHEAD,
                deflect: Deflect::default(),
                stabs: Stabs::default(),
                stabbed: Vec::new(),
            }
        }

        fn time(&self) -> f32 {
            self.frame as f32 / self.rate
        }

        fn flip(&self, v: Vec3) -> Vec3 {
            Vec3::new(v.x * self.side, v.y, v.z)
        }

        /// A mão vai até `to`, com a lâmina virando para `way`, em `secs`.
        fn goes(&mut self, to: Vec3, way: Vec3, secs: f32, blow: Option<When>) -> Vec<Meets> {
            let (from, turned) = (self.hand, self.way);
            let steps = (secs * self.rate).round().max(1.0) as u32;
            let mut seen = Vec::new();
            for i in 1..=steps {
                self.frame += 1;
                let part = i as f32 / steps as f32;
                let f = self.frame as f32;
                // 3 mm e 1 grau, em ritmos que não se repetem.
                let shake = Vec3::new((f * 2.1).sin(), (f * 1.3).sin(), (f * 2.9).cos());
                (self.hand, self.way) = (from.lerp(to, part), turned.lerp(way, part));
                let hilt = self.flip(self.hand + shake * 0.003);
                let way = self.way.normalized().unwrap() + shake * 0.017;
                let blade = Blade {
                    hilt,
                    tip: hilt + self.flip(way) * 0.25,
                };
                let now = self.begin + Duration::from_secs_f32(self.time());
                let blows = blow.map(|(opens, closes)| Blow {
                    id: 1,
                    from: Vec3::new(0.0, -0.1, -1.5),
                    to: Vec3::new(0.0, -0.3, -0.1),
                    width: 0.15,
                    window: Some((opens - self.time(), closes - self.time())),
                });
                let blows = Vec::from_iter(blows);
                let met = self.deflect.step(now, Some(blade), &blows);
                seen.extend(met.map(|(_, m)| m));
                let stab = self.stabs.step(now, Some(blade), Vec3::FORWARD);
                self.stabbed.extend(stab);
            }
            seen
        }
    }

    fn everyone(test: impl Fn(Person)) {
        for rate in RATES {
            for side in [1.0, -1.0] {
                test(Person::new(rate, side));
            }
        }
    }

    fn perfect(seen: &[Meets]) -> usize {
        seen.iter().filter(|m| **m == Meets::Perfect).count()
    }

    /// Parada, a faca sobe em 0,15 s a partir de `at` e fica; o golpe tem a hora certa de 1,0 a 1,2 s.
    fn raise_at(p: &mut Person, at: f32) -> Vec<Meets> {
        let when = Some((1.0, 1.2));
        let mut seen = p.goes(HAND, AHEAD, at, when);
        seen.extend(p.goes(RAISED, ACROSS, 0.15, when));
        seen.extend(p.goes(RAISED, ACROSS, 2.0 - at, when));
        seen
    }

    #[test]
    fn a_blade_brought_to_the_blow_in_time_deflects_once() {
        everyone(|mut p| {
            assert_eq!(perfect(&raise_at(&mut p, 1.02)), 1);
        });
    }

    #[test]
    fn a_hand_a_little_early_or_late_still_counts_and_far_off_does_not() {
        for (at, times) in [(0.45, 0), (0.75, 1), (1.12, 1), (1.4, 0)] {
            everyone(|mut p| {
                assert_eq!(perfect(&raise_at(&mut p, at)), times, "{at}");
            });
        }
        everyone(|mut p| {
            p.deflect.slack = Slack {
                early: 0.8,
                ..Slack::default()
            };
            assert_eq!(perfect(&raise_at(&mut p, 0.45)), 1, "folga maior");
        });
    }

    /// Num jogo em que a defesa comum já responde ao golpe, ela não pode sair antes do perfeito.
    #[test]
    fn a_movement_waits_for_the_right_time_before_it_is_only_a_guard() {
        everyone(|mut p| {
            let seen = raise_at(&mut p, 0.75);
            let first = seen.iter().position(|m| *m == Meets::Perfect);
            assert_eq!(first, Some(0), "nada antes do perfeito");
        });
        everyone(|mut p| {
            let when = Some((9.0, 9.1));
            p.goes(HAND, AHEAD, 0.5, when);
            assert!(p.goes(RAISED, ACROSS, 0.15, when).is_empty());
            assert!(
                !p.goes(RAISED, ACROSS, 0.5, when).is_empty(),
                "sem ela, defende"
            );
        });
    }

    #[test]
    fn a_blade_to_the_arm_defends_and_one_to_the_body_strikes() {
        let body = |far: f32| (Vec3::new(0.0, -0.7, -far), Vec3::new(0.0, 0.0, -far));
        let blade = |p: &Person| Blade {
            hilt: p.flip(p.hand),
            tip: p.flip(p.hand + p.way.normalized().unwrap() * 0.25),
        };
        everyone(|mut p| {
            p.goes(HAND, AHEAD, 0.5, None);
            assert!(!p.deflect.defends(blade(&p), body(1.3)), "parada");
            // Ergue a lâmina à frente do peito, com quem ataca a um braço de distância.
            p.goes(HAND.lerp(RAISED, 0.6), ACROSS, 0.09, None);
            assert!(p.deflect.defends(blade(&p), body(1.3)));
            // Quem ataca já está a menos de um metro: a lâmina fica perto do próprio peito, e não chega nele.
            assert!(p.deflect.defends(blade(&p), body(0.9)));
        });
        everyone(|mut p| {
            p.goes(HAND, AHEAD, 0.5, None);
            // Um corte para a frente, em quem está perto.
            p.goes(Vec3::new(0.1, -0.25, -0.55), AHEAD, 0.1, None);
            assert!(!p.deflect.defends(blade(&p), body(1.0)));
        });
    }

    /// Um jogo como os que têm um botão de defesa: com ele apertado quando a hora certa abre, só há a defesa comum; sem ele e sem o
    /// perfeito, o golpe entra. O botão vem do gesto: a lâmina parada à frente por 0,12 s.
    #[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord)]
    enum End {
        Hurt,
        Guarded,
        Perfect,
    }

    /// O golpe é anunciado em 1,0 s, a hora certa vai de `opens` a `opens` + 0,06, e ele acerta logo depois. A faca se move em `at`
    /// (`None` = parada, já erguida). `far` = a que distância está a mão de quem golpeia. `waits` = com a espera nova.
    fn fight(rate: f32, at: Option<f32>, opens: f32, far: f32, waits: bool) -> End {
        const SIGN: f32 = 1.0;
        let lands = opens + 0.06;
        let (mut d, begin) = (Deflect::default(), Instant::now());
        // Como no jogo: depois da hora certa ele não aceita mais o perfeito.
        d.slack.late = 0.0;
        let (mut still, mut before, mut spent, mut button) = (0.0, None, false, false);
        for i in 0..(2.5 * rate) as u32 {
            let t = i as f32 / rate;
            if t >= lands {
                break;
            }
            let up = at.map_or(1.0, |at| ((t - at) / 0.15).clamp(0.0, 1.0));
            let hilt = HAND.lerp(RAISED, up);
            let way = AHEAD.lerp(ACROSS, up).normalized().unwrap();
            let blade = Blade {
                hilt,
                tip: hilt + way * 0.3,
            };
            let moved = before.replace(hilt).is_none_or(|b| hilt.distance(b) > 1e-6);
            still = if moved || up < 1.0 {
                0.0
            } else {
                still + 1.0 / rate
            };
            let window = (opens..lands).contains(&t).then_some((0.0, 0.0));
            // A defesa apertada antes gasta a hora certa.
            spent |= button && window.is_some();
            let to = Vec3::new(0.0, -0.25, 0.0);
            let blow = Blow {
                id: 1,
                from: Vec3::new(0.0, -0.1, -far),
                to,
                width: 0.25,
                window: window.filter(|_| !spent),
            };
            let all: &[Blow] = if t >= SIGN { &[blow] } else { &[] };
            let met = d.step(begin + Duration::from_secs_f32(t), Some(blade), all);
            match met {
                Some((_, Meets::Perfect)) => return End::Perfect,
                Some((_, Meets::Guard)) => return End::Guarded,
                None => {}
            }
            button = still >= 0.12 && !(waits && d.waits(all));
        }
        if button { End::Guarded } else { End::Hurt }
    }

    /// As situações medidas no jogo, com o comportamento de antes e o novo: ninguém que defendia passa a perder vida.
    #[test]
    fn moving_early_earns_the_perfect_and_no_defense_is_lost() {
        let mut won = 0;
        for rate in RATES {
            // Do aviso à hora certa: o que se mediu, de 0,14 a 0,20 s.
            for sign in [0.14f32, 0.17, 0.2] {
                let opens = 1.0 + sign;
                for early in 0..=60 {
                    let early = early as f32 * 0.01;
                    for far in [0.4, 0.8, 1.5] {
                        let run = |waits| fight(rate, Some(opens - early), opens, far, waits);
                        let (old, new) = (run(false), run(true));
                        assert!(new >= old, "{rate} {sign} {early} {far}: {old:?} {new:?}");
                        won += u32::from(new > old);
                        // A meta: de 0,05 a 0,33 s antes; com quem golpeia já em cima, a defesa comum.
                        if far > ARRIVES && (0.05..0.33).contains(&early) {
                            assert_eq!(new, End::Perfect, "{rate} {sign} {early} {far}");
                        }
                    }
                }
                for far in [0.4, 0.8, 1.5] {
                    let still = [false, true].map(|w| fight(rate, None, opens, far, w));
                    assert_eq!(still, [End::Guarded; 2], "parada");
                }
            }
            // A hora certa que nunca abre a tempo: a espera acaba antes, e a defesa comum está lá.
            for early in 0..=60 {
                let run = |w| fight(rate, Some(1.3 - early as f32 * 0.01), 1.3, 0.8, w);
                assert!(run(true) >= run(false), "{early}");
            }
        }
        assert!(won > 0, "a espera muda alguma coisa");
    }

    #[test]
    fn a_blade_held_up_guards_but_is_never_perfect() {
        everyone(|mut p| {
            p.goes(RAISED, ACROSS, 0.3, None);
            p.goes(RAISED, ACROSS, 1.0, None);
            let seen = p.goes(RAISED, ACROSS, 1.0, Some((1.6, 1.9)));
            assert_eq!(perfect(&seen), 0);
            assert_eq!(seen.len() as f32, p.rate, "em todas as leituras");
        });
    }

    #[test]
    fn a_lowered_or_edge_on_blade_does_not_guard() {
        let low = RAISED + Vec3::new(0.0, -0.6, 0.0);
        let point = Vec3::new(0.0, -0.14, 1.0);
        for (at, way) in [(low, ACROSS + Vec3::new(0.0, 1.0, 0.0)), (RAISED, point)] {
            everyone(|mut p| {
                (p.hand, p.way) = (at, way);
                assert!(p.goes(at, way, 1.0, Some((9.0, 9.1))).is_empty(), "{at:?}");
            });
        }
    }

    #[test]
    fn waving_the_knife_does_not_deflect() {
        everyone(|mut p| {
            for i in 0..14 {
                let x = if i % 2 == 0 { -0.35 } else { 0.35 };
                let to = RAISED + Vec3::new(x, 0.0, 0.0);
                let seen = p.goes(to, ACROSS, 0.2, Some((1.0, 2.5)));
                assert!(seen.is_empty(), "nem defende: {i}");
            }
        });
    }

    #[test]
    fn a_blade_that_misses_the_path_or_runs_from_it_does_nothing() {
        everyone(|mut p| {
            p.goes(HAND, AHEAD, 1.0, Some((1.0, 1.5)));
            let wide = Vec3::new(0.8, 0.2, -0.4);
            assert!(p.goes(wide, AHEAD, 0.2, Some((1.0, 1.5))).is_empty());
        });
        everyone(|mut p| {
            let far = RAISED + Vec3::new(0.0, 0.0, -0.3);
            (p.hand, p.way) = (far, ACROSS);
            p.goes(far, ACROSS, 1.0, Some((1.0, 1.5)));
            let back = far + Vec3::new(0.0, -0.05, 0.5);
            assert_eq!(perfect(&p.goes(back, ACROSS, 0.2, Some((1.0, 1.5)))), 0);
        });
    }

    #[test]
    fn a_game_that_only_says_now_has_the_same_slack() {
        let blow = |on: bool| Blow {
            window: on.then_some((0.0, 0.0)),
            ..Blow::toward(
                1,
                Vec3::new(0.0, -0.1, -1.5),
                Vec3::new(0.0, -0.1, 1.0),
                1.4,
            )
        };
        // A hora certa acaba em 1,0 s; a faca chega um pouco depois.
        for (late, times) in [(0.05, 1), (0.4, 0)] {
            for rate in RATES {
                let (mut d, begin) = (Deflect::default(), Instant::now());
                let mut count = 0;
                for i in 0..(2.0 * rate) as u32 {
                    let t = i as f32 / rate;
                    let up = ((t - 0.95 - late) / 0.1).clamp(0.0, 1.0);
                    let hilt = HAND.lerp(RAISED, up) + Vec3::new(0.0, (up - 1.0) * 0.3, 0.0);
                    let blade = Blade {
                        hilt,
                        tip: hilt + ACROSS * 0.25,
                    };
                    let now = begin + Duration::from_secs_f32(t);
                    let met = d.step(now, Some(blade), &[blow((0.8..1.0).contains(&t))]);
                    count += u32::from(met == Some((1, Meets::Perfect)));
                }
                assert_eq!(count, times, "{late} {rate}");
            }
        }
    }

    #[test]
    fn a_jump_of_the_tracking_is_not_a_movement() {
        everyone(|mut p| {
            p.goes(HAND, AHEAD, 1.0, Some((0.9, 1.5)));
            (p.hand, p.way) = (RAISED, ACROSS);
            assert_eq!(perfect(&p.goes(RAISED, ACROSS, 0.4, Some((0.9, 1.5)))), 0);
        });
    }

    #[test]
    fn a_stab_goes_forward_or_down_with_the_point_first() {
        let down = Vec3::new(0.0, -1.0, -0.2);
        let front = HAND + Vec3::new(0.0, 0.05, -0.4);
        let below = HAND + Vec3::new(0.0, -0.4, -0.05);
        let cases = [
            (AHEAD, front, 0.15, Some(false)),
            (down, below, 0.15, Some(true)),
            // Devagar; um corte para baixo e um de lado; e recolher a faca.
            (AHEAD, front, 0.25, None),
            (AHEAD, below, 0.15, None),
            (AHEAD, HAND + Vec3::new(-0.5, 0.0, 0.0), 0.15, None),
            (AHEAD, HAND + Vec3::new(0.0, 0.0, 0.4), 0.15, None),
            // Com a ponta para trás, uma cotovelada.
            (
                Vec3::new(0.0, 0.0, 1.0),
                HAND + Vec3::new(0.0, 0.0, 0.4),
                0.15,
                None,
            ),
        ];
        for (way, to, secs, wanted) in cases {
            everyone(|mut p| {
                p.way = way;
                p.goes(HAND, way, 0.3, None);
                p.goes(to, way, secs, None);
                p.goes(to, way, 0.3, None);
                let seen: Vec<bool> = p.stabbed.iter().map(|s| s.down).collect();
                assert_eq!(seen, Vec::from_iter(wanted), "{way:?} {to:?} {secs}");
            });
        }
    }

    #[test]
    fn the_blade_comes_from_the_hand() {
        use mb_vr::math::{Pose, Quat};
        use mb_vr::runtime::Grip;
        let pose = Pose::new(Vec3::new(0.2, 1.4, -0.3), Quat::IDENTITY);
        let hand = HandInput {
            grip: Some(Grip {
                pose,
                ..Grip::default()
            }),
            aim: Some(pose),
            ..HandInput::default()
        };
        let head = Vec3::new(0.0, 1.7, 0.0);
        let way = |reversed| Blade::held(&hand, head, 0.2, reversed).unwrap();
        assert!(way(false).hilt.distance(Vec3::new(0.2, -0.3, -0.3)) < 1e-5);
        assert!(way(false).way().z < -0.99 && way(true).way().y < -0.99);
    }

    #[test]
    fn the_distance_between_two_segments() {
        let v = Vec3::new;
        let line = (v(0.0, 0.0, 0.0), v(1.0, 0.0, 0.0));
        for (other, far) in [
            ((v(0.5, 1.0, 0.3), v(0.5, -1.0, 0.3)), 0.3),
            ((v(2.0, 0.0, 0.0), v(3.0, 0.0, 0.0)), 1.0),
            ((v(0.2, 0.5, 0.0), v(0.8, 0.5, 0.0)), 0.5),
            ((v(1.0, 2.0, 0.0), v(1.0, 1.0, 0.0)), 1.0),
        ] {
            assert!((between(line, other) - far).abs() < 1e-4, "{other:?}");
            assert!((between(other, line) - far).abs() < 1e-4, "{other:?}");
        }
    }
}
