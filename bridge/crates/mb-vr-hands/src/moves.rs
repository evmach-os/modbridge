//! Movimentos das mãos → [`Gesture`]. Só contas: recebe as poses e o que há na mão a cada leitura do controle. O que cada
//! gesto faz no jogo é com o adapter.
//!
//! | Movimento | Resultado |
//! | --- | --- |
//! | lateral num ombro ou quadril, com a mão da arma | `Draw`; com arma na mão, `Holster` |
//! | levar a arma a um ombro ou quadril, e parar ali | `Holster` |
//! | soltar o lateral que sacou a arma | `Holster` |
//! | lateral no peito, lado oposto ao da arma, e abrir a mão num arremesso para a frente | `Throw`; abrir a mão parada guarda |
//! | lateral no peito, lado da arma, e levar ao pescoço | `Heal` |
//! | outra mão no quadril dela, e levar à arma | `Reload` |
//! | outra mão segura a frente da arma | [`Out::support`] |
//! | mão ao lado da cabeça | [`Out::scan`]; o gatilho e o analógico da mão da arma valem lá |
//! | golpe com arma branca ou com o próprio braço | `Swing` |
//! | golpe para a frente com arma de fogo | `Bash` |
//! | arma branca atravessada à frente, parada | [`Out::guard`] |
//! | mãos vazias: fechar as **duas** (lateral e gatilho) e juntar os punhos à frente do peito | `FistMain` |
//! | mãos vazias: fechar as duas, e o botão de baixo da outra mão por 0,5 s | `FistOther` |
//! | mão da arma abaixo do quadril e à frente, lateral apertado e botão de cima por 1 s ([`Fit::can_drop`]) | `Drop` |
//!
//! Fechar a mão no ar é natural e não faz nada: nem o lateral, nem, sem arma na mão, o gatilho. Só fere alguém o que é
//! claramente de propósito: um golpe rápido, um arremesso, o gatilho de uma arma sacada.
//!
//! Num veículo os gatilhos são o acelerador e o freio, e uma mão no volante só dirige. Com a mão da arma fora dele:
//!
//! | Movimento | Resultado |
//! | --- | --- |
//! | lateral por 0,4 s | `Draw` sem lugar; com arma na mão, `Holster` |
//! | gatilho, com a arma sacada | [`Out::shoot`] |
//! | golpe para o lado, com arma branca | `Swing` |
// TODO(fase-11, comum): conferir distâncias, tempos e velocidades com pessoas no headset; hoje vêm de medidas de corpo
// e de movimentos sintéticos.

use std::time::{Duration, Instant};

use crate::fingers::Body::{self as Has, Grip as TakeIt, Temple as AtTemple};
use mb_vr::math::{Pose, Vec3};
use mb_vr::{HandInput, InputState};

use crate::body::{Body, Fit, Place, at_floor, at_front, at_neck, place};
use crate::pad::{SQUEEZE_OFF, SQUEEZE_ON};
use crate::{Gesture, Item, Spot};

/// O que há em volta das mãos nesta leitura.
#[derive(Debug, Clone, Copy, Default)]
pub struct Around {
    pub item: Item,
    pub spot: Spot,
    pub fit: Fit,
    /// Outra parte quer essa mão: nenhum movimento novo começa nela.
    pub claimed: [bool; 2],
}

/// Um gesto que acabou de sair.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Fired {
    pub gesture: Gesture,
    /// 0 = esquerda, 1 = direita.
    pub hand: usize,
    /// De onde a mão saca. `None` = num veículo, onde não há coldre.
    pub place: Option<Place>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Way {
    Up,
    Down,
    Left,
    Right,
}

/// Enquanto a mão está ao lado da cabeça.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct Scan {
    /// O gatilho da mão da arma executa.
    pub run: bool,
    /// O analógico dela escolhe.
    pub pick: Option<Way>,
}

/// O que as mãos fizeram nesta leitura. "Por papel" = primeiro a outra mão, depois a da arma.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Out {
    /// Na ordem em que saíram: no máximo um por mão.
    pub fired: [Option<Fired>; 2],
    /// Enquanto existir, o analógico direito e o gatilho da arma são dela.
    pub scan: Option<Scan>,
    /// A lâmina está atravessada à frente.
    pub guard: bool,
    /// Tiro ao volante: não é o acelerador.
    pub shoot: bool,
    /// Por papel: o gatilho não vale agora.
    pub mute: [bool; 2],
    /// Por papel: punho fechado sem arma. O botão de baixo dessa mão não vale.
    pub fists: [bool; 2],
    /// O botão de cima da mão da arma é do gesto de largar.
    pub dropping: bool,
    /// Vibração por mão, de 0 a 1.
    pub pulse: [f32; 2],
    /// A outra mão firma a arma: a mira passa pelas duas.
    pub support: bool,
    /// O que o lugar onde cada mão está tem para ela, e se ela carrega algo dali. Só para desenhar os dedos.
    pub body: [Option<Has>; 2],
    pub carrying: [bool; 2],
    /// Houve um intervalo sem leituras e tudo recomeçou: solte o que ainda estiver apertado.
    pub restarted: bool,
}

impl Out {
    pub fn fired(&self) -> impl Iterator<Item = Fired> {
        self.fired.into_iter().flatten()
    }

    fn fire(&mut self, gesture: Gesture, hand: usize, place: Option<Place>) {
        let free = self.fired.iter_mut().find(|f| f.is_none());
        debug_assert!(free.is_some(), "mais de um gesto por mão");
        if let Some(free) = free {
            *free = Some(Fired {
                gesture,
                hand,
                place,
            });
        }
    }
}

/// O que a mão que fechou está fazendo, até abrir.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
enum Grab {
    /// Nada.
    #[default]
    None,
    /// Já fez o que tinha de fazer.
    Done,
    /// Quando ela foi rápida para a frente pela última vez.
    Grenade(Option<Instant>),
    Injector,
    Magazine,
    Support,
    /// Ao volante, com a mão fora dele: saca ou guarda.
    Ride(Instant),
    /// Pronta para largar a arma; o botão de cima está apertado desde quando.
    Drop(Option<Instant>),
}

#[derive(Debug, Clone, Copy, Default)]
struct HandState {
    /// Outra parte a quer, e ela não estava no meio de nada nosso.
    claimed: bool,
    place: Option<Place>,
    /// Desde quando está em `place`.
    since: Option<Instant>,
    closed: bool,
    grab: Grab,
    /// Ponta da arma (ou o punho) na última leitura, no espaço da cabeça.
    tip: Option<Vec3>,
    speed: Vec3,
    /// Onde o golpe em andamento começou.
    swing: Option<Vec3>,
    /// O golpe já saiu; falta a mão desacelerar.
    struck: bool,
}

const GAP: f32 = 0.25;
const HOLD_FIST: Duration = Duration::from_millis(500);
/// Os punhos juntos: por quanto tempo, a distância entre os controles, e o quanto podem se mexer (m/s). Quem luta com os braços
/// passa por ali depressa.
const HOLD_JOINED: Duration = Duration::from_millis(300);
const JOINED: f32 = 0.18;
const JOINED_STILL: f32 = 0.5;
/// Arremesso: velocidade (m/s), quanto dela é para a frente, e quanto antes de a mão abrir ainda vale.
const THROW: f32 = 2.0;
const THROW_FRONT: f32 = 0.3;
const THROW_LATE: Duration = Duration::from_millis(150);
const HOLD_TEMPLE: Duration = Duration::from_millis(250);
/// Largar a arma perde-a de vista: tem de ser de propósito.
const HOLD_DROP: Duration = Duration::from_secs(1);
/// Quanto o lateral que sacou a arma precisa ficar solto para guardá-la: um dedo que escorrega não a perde.
const LET_GO: Duration = Duration::from_millis(150);
/// Quanto a mão fica parada (m/s) no coldre para guardar sem apertar nada: passar por ele não conta.
const PUT_BACK: Duration = Duration::from_millis(300);
const PUT_STILL: f32 = 0.5;
/// O saque que não virou uma arma até aqui falhou.
const DRAWN: Duration = Duration::from_secs(2);
const HOLD_RIDE: Duration = Duration::from_millis(400);
const HOLD_GUARD: Duration = Duration::from_millis(120);
/// Depois de sacar ou guardar, o próprio movimento não é um golpe.
const CALM: Duration = Duration::from_millis(500);
const BETWEEN_SWINGS: Duration = Duration::from_millis(300);

/// Golpe: velocidade da ponta (m/s) para valer, para contar o começo, e o caminho mínimo.
const SWING: f32 = 3.0;
const SWING_START: f32 = 1.5;
const SWING_PATH: f32 = 0.3;
/// Numa moto só vale o golpe para o lado: quanto da velocidade é para lá.
const SWING_SIDE: f32 = 0.6;
/// Do punho até o meio da lâmina.
const BLADE: f32 = 0.4;
/// Distância da outra mão até a da arma para recarregar.
const RELOAD: f32 = 0.18;
/// Onde a outra mão firma a arma: distância à frente da mão, e o quanto pode sair da linha (cosseno).
const SUPPORT: std::ops::Range<f32> = 0.12..0.65;
const SUPPORT_LINE: f32 = 0.8;

/// O que não deve ser reconhecido: nem vibra, nem segura botão. Vale na leitura em que foi posto.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct Off {
    /// Na ordem de [`Gesture::ALL`].
    pub gestures: [bool; Gesture::ALL.len()],
    pub scan: bool,
    pub guard: bool,
    pub support: bool,
}

impl Off {
    fn has(&self, gesture: Gesture) -> bool {
        self.gestures[gesture as usize]
    }

    /// O que esta mão faria neste lugar está desligado?
    fn at(&self, place: Place, free: bool, item: Item) -> bool {
        match place {
            Place::Temple => self.scan,
            Place::Chest => self.has(Gesture::Heal),
            Place::OtherChest => self.has(Gesture::Throw),
            Place::OtherHip if free => self.has(Gesture::Reload),
            Place::Neck => false,
            _ => self.has(weapon(item)),
        }
    }
}

/// Sacar ou guardar. Sem saber o que há na mão, é sacar: o adapter resolve.
fn weapon(item: Item) -> Gesture {
    match item {
        Item::Unknown | Item::Empty => Gesture::Draw,
        _ => Gesture::Holster,
    }
}

/// A arma na mão, desde o saque.
#[derive(Debug, Clone, Copy, Default)]
struct Held {
    /// Quando este aperto do lateral a sacou. `None` = ela veio de outro jeito (roda, botão), e soltar não a guarda.
    drawn: Option<Instant>,
    opened: Option<Instant>,
    /// Já esteve fora dos coldres.
    away: bool,
}

#[derive(Debug, Default)]
pub struct Moves {
    pub off: Off,
    /// Para onde o tronco está virado, se alguém o vê: [`mb_vr::body::Body::yaw`].
    pub torso: Option<(f32, f32)>,
    last: Option<Instant>,
    body: Body,
    hands: [HandState; 2],
    calm: Option<Instant>,
    held: Held,
    /// Combinação de punho sendo segurada.
    fist: Option<(Gesture, Instant)>,
    fist_done: bool,
    guard: Option<Instant>,
    /// O botão de cima está apertado por causa do gesto de largar.
    dropping: bool,
    /// O gatilho da mão da arma está apertado: `true` = é um tiro ao volante. Decide-se quando ele aperta.
    pull: Option<bool>,
}

impl Moves {
    pub fn new() -> Self {
        Self::default()
    }

    /// O rumo do corpo que os gestos usam; o corpo desenhado usa o mesmo.
    pub fn yaw(&self) -> f32 {
        self.body.yaw()
    }

    pub fn step(&mut self, now: Instant, head: Pose, input: &InputState, around: &Around) -> Out {
        let Around {
            item,
            spot,
            ref fit,
            claimed,
        } = *around;
        let dt = self.last.map(|t| (now - t).as_secs_f32());
        let restarted = dt.is_some_and(|dt| dt > GAP);
        if restarted {
            *self = Self {
                off: self.off,
                torso: self.torso,
                ..Self::new()
            };
        }
        if self.last.is_none() {
            // Já vinha apertado de um menu: não é um tiro.
            self.pull = Some(false);
        }
        let dt = dt.filter(|dt| *dt <= GAP).unwrap_or(0.0);
        self.last = Some(now);
        self.body.step(head, self.torso, dt);

        let armed = usize::from(!fit.left_handed);
        let free = 1 - armed;
        let off = self.off;
        let mut out = Out {
            restarted,
            ..Out::default()
        };
        // Punho fechado sem arma: o gatilho sacaria a última arma, ou bateria.
        if spot == Spot::OnFoot && matches!(item, Item::Empty | Item::Arms) {
            out.mute[1] = true;
        }
        // Nem o da outra mão, que daria zoom.
        if spot == Spot::OnFoot && item == Item::Empty {
            out.mute[0] = true;
        }
        // Só o gatilho sozinho arremessa quem é carregado; o punho fechado, não.
        if spot == Spot::Carrying && input.hands[armed].squeeze > SQUEEZE_OFF {
            out.mute[1] = true;
        }
        let local = [0, 1].map(|h| {
            let grip = input.hands[h].grip?;
            Some(self.body.local(head, grip.pose.position))
        });

        let mut closed_now = [false; 2];
        for h in [0, 1] {
            let s = &mut self.hands[h];
            let scanning =
                s.place == Some(Place::Temple) && s.since.is_some_and(|t| now - t >= HOLD_TEMPLE);
            s.claimed = claimed[h] && !scanning && s.grab == Grab::None;
            let at = local[h]
                .filter(|_| !s.claimed)
                .and_then(|p| place(p, fit, s.place));
            if at != s.place {
                (s.place, s.since) = (at, Some(now));
                if at.is_some_and(|p| p != Place::Temple && !off.at(p, h == free, item))
                    && s.grab == Grab::None
                {
                    out.pulse[h] = 0.15;
                }
            }
            let squeeze = input.hands[h].squeeze;
            let closed = squeeze > if s.closed { SQUEEZE_OFF } else { SQUEEZE_ON };
            closed_now[h] = closed && !s.closed;
            s.closed = closed;
        }

        // A mão fechou: num lugar do corpo, ela pega o que há ali.
        for h in [0, 1] {
            if !closed_now[h] || self.hands[h].claimed {
                continue;
            }
            let near = local[h].zip(local[1 - h]);
            let place = self.hands[h].place;
            let grab = match place {
                _ if h == armed && spot.at_the_wheel() && local[h].is_some() => Grab::Ride(now),
                _ if h == armed && spot.in_vehicle() => Grab::None,
                Some(p) if off.at(p, h == free, item) => Grab::None,
                Some(Place::OtherChest) if spot == Spot::OnFoot => Grab::Grenade(None),
                Some(Place::Chest) if !spot.in_vehicle() => Grab::Injector,
                Some(Place::OtherHip) if !spot.in_vehicle() && h == free && item == Item::Gun => {
                    Grab::Magazine
                }
                Some(Place::Shoulder | Place::OtherShoulder | Place::Hip | Place::OtherHip)
                    if h == armed =>
                {
                    self.calm = Some(now + CALM);
                    out.fire(weapon(item), h, place);
                    self.held = Held {
                        drawn: (weapon(item) == Gesture::Draw).then_some(now),
                        ..Held::default()
                    };
                    Grab::Done
                }
                _ if h == free
                    && item == Item::Gun
                    && !off.support
                    && near.is_some()
                    && supports(&input.hands[armed], &input.hands[free]) =>
                {
                    Grab::Support
                }
                None if h == armed
                    && fit.can_drop
                    && !off.has(Gesture::Drop)
                    && spot == Spot::OnFoot
                    && matches!(item, Item::Gun | Item::Blade)
                    && local[h].is_some_and(|p| at_floor(p, fit)) =>
                {
                    Grab::Drop(None)
                }
                _ => Grab::None,
            };
            if grab != Grab::None {
                out.pulse[h] = 0.5;
            }
            self.hands[h].grab = grab;
        }

        // Enquanto ela segura, e quando solta.
        for h in [0, 1] {
            let grab = self.hands[h].grab;
            if grab == Grab::None {
                continue;
            }
            if !self.hands[h].closed {
                self.hands[h].grab = Grab::None;
                let thrown = matches!(grab, Grab::Grenade(Some(t)) if now - t < THROW_LATE);
                if thrown && spot == Spot::OnFoot && self.hands[h].place.is_none() {
                    out.fire(Gesture::Throw, h, None);
                    self.calm = Some(now + CALM);
                    out.pulse[h] = 0.9;
                }
                continue;
            }
            match grab {
                Grab::Grenade(_) => {
                    let v = self.hands[h].speed;
                    let front = self.body.local(head, head.position + v).z;
                    if v.length() > THROW && front > THROW_FRONT * v.length() {
                        self.hands[h].grab = Grab::Grenade(Some(now));
                    }
                }
                Grab::Injector if local[h].is_some_and(at_neck) => {
                    self.done(h, Gesture::Heal, &mut out);
                }
                Grab::Magazine
                    if local[0]
                        .zip(local[1])
                        .is_some_and(|(a, b)| a.distance(b) < RELOAD) =>
                {
                    self.done(h, Gesture::Reload, &mut out);
                }
                Grab::Ride(_) if !spot.at_the_wheel() || local[h].is_none() => {
                    self.hands[h].grab = Grab::Done;
                }
                Grab::Ride(since) => {
                    let part = (now - since).as_secs_f32() / HOLD_RIDE.as_secs_f32();
                    out.pulse[h] = 0.1 + 0.3 * part.min(1.0);
                    if part >= 1.0 {
                        self.calm = Some(now + CALM);
                        self.hands[h].grab = Grab::Done;
                        if spot == Spot::Driving {
                            self.done(h, Gesture::Draw, &mut out);
                        } else if !matches!(item, Item::Empty | Item::Unknown) {
                            self.done(h, Gesture::Holster, &mut out);
                        }
                    }
                }
                Grab::Drop(_) if local[h].is_none_or(|p| !at_floor(p, fit)) => {
                    // Saiu dali: desistiu.
                    self.hands[h].grab = Grab::Done;
                }
                Grab::Drop(None) => {
                    if input.hands[h].secondary {
                        self.hands[h].grab = Grab::Drop(Some(now));
                        self.dropping = true;
                    }
                }
                Grab::Drop(Some(_)) if !input.hands[h].secondary => {
                    self.hands[h].grab = Grab::Done;
                }
                Grab::Drop(Some(since)) => {
                    let part = (now - since).as_secs_f32() / HOLD_DROP.as_secs_f32();
                    out.pulse[h] = 0.1 + 0.4 * part.min(1.0);
                    if part >= 1.0 {
                        self.hands[h].grab = Grab::Done;
                        self.calm = Some(now + CALM);
                        out.fire(Gesture::Drop, h, None);
                        out.pulse[h] = 0.9;
                    }
                }
                // A arma sacada já vem com o lateral apertado.
                Grab::Done
                    if h == armed
                        && self.held.drawn.is_some()
                        && self.held.away
                        && fit.can_drop
                        && !off.has(Gesture::Drop)
                        && input.hands[h].secondary
                        && local[h].is_some_and(|p| at_floor(p, fit)) =>
                {
                    self.hands[h].grab = Grab::Drop(Some(now));
                    self.dropping = true;
                }
                Grab::Support => {
                    out.support = supports(&input.hands[armed], &input.hands[free]);
                }
                _ => {}
            }
        }

        self.putting_away(now, input, around, armed, &mut out);

        for h in [0, 1] {
            let s = &self.hands[h];
            out.carrying[h] = matches!(s.grab, Grab::Grenade(_) | Grab::Injector | Grab::Magazine);
            out.body[h] = match s.place {
                Some(p) if off.at(p, h == free, item) => None,
                Some(Place::Temple) => Some(AtTemple),
                _ if spot.in_vehicle() => None,
                Some(Place::Chest) => Some(TakeIt),
                Some(Place::OtherChest) => (spot == Spot::OnFoot).then_some(TakeIt),
                Some(Place::OtherHip) if h == free => (item == Item::Gun).then_some(TakeIt),
                Some(Place::Neck) | None => None,
                Some(_) => (h == armed).then_some(TakeIt),
            };
        }

        // O botão que largou, ou quase, não agacha: só volta a valer depois de solto.
        self.dropping &= input.hands[armed].secondary;
        out.dropping = self.dropping;
        if spot == Spot::OnFoot {
            self.fists(now, input, around, local, armed, &mut out);
        }
        self.scanner(now, input, armed, &mut out);
        self.shooting(now, input, around, armed, &mut out);
        self.swings(now, dt, head, input, around, armed, &mut out);
        self.guarding(now, head, input, around, armed, &mut out);
        out
    }

    fn done(&mut self, h: usize, gesture: Gesture, out: &mut Out) {
        self.hands[h].grab = Grab::Done;
        out.fire(gesture, h, None);
        out.pulse[h] = 0.8;
    }

    /// Guarda a arma ao soltar o lateral que a sacou, ou ao parar com ela num coldre.
    fn putting_away(
        &mut self,
        now: Instant,
        input: &InputState,
        around: &Around,
        armed: usize,
        out: &mut Out,
    ) {
        if around.spot != Spot::OnFoot || self.off.has(Gesture::Holster) {
            self.held = Held::default();
            return;
        }
        let s = &self.hands[armed];
        let seen = input.hands[armed].grip.is_some();
        let has = matches!(around.item, Item::Gun | Item::Blade);
        if s.closed || !seen {
            self.held.opened = None;
        } else if self.held.drawn.is_some() {
            self.held.opened.get_or_insert(now);
        }
        if !has {
            self.held.away = false;
            // Ela ainda pode estar a caminho da mão.
            if self.held.drawn.is_some_and(|t| now - t > DRAWN) {
                self.held.drawn = None;
            }
            return;
        }
        let holster = matches!(
            s.place,
            Some(Place::Shoulder | Place::OtherShoulder | Place::Hip | Place::OtherHip)
        );
        self.held.away |= seen && !holster;
        let still = s.speed.length() < PUT_STILL;
        let back = self.held.away
            && holster
            && !s.claimed
            && still
            && s.since.is_some_and(|t| now - t >= PUT_BACK);
        let let_go = self.held.opened.is_some_and(|t| now - t >= LET_GO);
        if back || let_go {
            let place = s.place;
            self.held = Held::default();
            self.calm = Some(now + CALM);
            if s.closed {
                self.hands[armed].grab = Grab::Done;
            }
            out.fire(Gesture::Holster, armed, place);
            out.pulse[armed] = 0.5;
        }
    }

    fn fists(
        &mut self,
        now: Instant,
        input: &InputState,
        around: &Around,
        local: [Option<Vec3>; 2],
        armed: usize,
        out: &mut Out,
    ) {
        let Around { item, ref fit, .. } = *around;
        let gestures = [Gesture::FistOther, Gesture::FistMain];
        let fist = |h: usize| {
            if self.off.has(gestures[usize::from(h == armed)]) {
                return false;
            }
            let s = &self.hands[h];
            let free = s.closed && !s.claimed && s.grab == Grab::None && s.place.is_none();
            free && input.hands[h].trigger > SQUEEZE_ON
        };
        if !matches!(item, Item::Empty | Item::Arms) {
            self.fist = None;
            return;
        }
        // Com o punho fechado, o polegar não pula nem interage.
        out.fists = [fist(1 - armed), fist(armed)];
        let joined = local[0].zip(local[1]).is_some_and(|(a, b)| {
            let still = self.hands.iter().all(|s| s.speed.length() < JOINED_STILL);
            still && a.distance(b) < JOINED && at_front(a.lerp(b, 0.5), fit)
        });
        // As duas mãos: uma só se fecha assim sem querer.
        let both = [0, 1].iter().all(|&h| {
            let s = &self.hands[h];
            s.closed && !s.claimed && s.grab == Grab::None && input.hands[h].trigger > SQUEEZE_ON
        });
        let other = 1 - armed;
        let wanted = match item {
            Item::Empty if both && fist(other) && input.hands[other].primary => {
                Some((Gesture::FistOther, other))
            }
            _ if both && joined && !self.off.has(Gesture::FistMain) => {
                Some((Gesture::FistMain, armed))
            }
            _ => None,
        };
        let Some((wanted, h)) = wanted else {
            self.fist = None;
            self.fist_done &= self.hands.iter().any(|s| s.closed);
            return;
        };
        if self.fist_done {
            return;
        }
        let since = match self.fist {
            Some((a, since)) if a == wanted => since,
            _ => now,
        };
        self.fist = Some((wanted, since));
        let hold = match wanted {
            Gesture::FistMain => HOLD_JOINED,
            _ => HOLD_FIST,
        };
        let part = (now - since).as_secs_f32() / hold.as_secs_f32();
        out.pulse[h] = if part < 1.0 { 0.1 + 0.3 * part } else { 0.9 };
        if part >= 1.0 {
            self.fist_done = true;
            self.calm = Some(now + CALM);
            out.fire(wanted, h, None);
        }
    }

    fn scanner(&mut self, now: Instant, input: &InputState, armed: usize, out: &mut Out) {
        let on = self.hands.iter().any(|s| {
            s.place == Some(Place::Temple)
                && s.grab == Grab::None
                && s.since.is_some_and(|t| now - t >= HOLD_TEMPLE)
        });
        if !on || self.off.scan {
            return;
        }
        // A mão da arma escolhe e executa em vez de atirar e virar.
        out.mute[1] = true;
        let [x, y] = input.hands[armed].stick;
        let pick = match (x.abs() > y.abs(), x > 0.0, y > 0.0) {
            (true, true, _) => Way::Right,
            (true, false, _) => Way::Left,
            (false, _, true) => Way::Up,
            (false, _, false) => Way::Down,
        };
        out.scan = Some(Scan {
            run: input.hands[armed].trigger > SQUEEZE_ON,
            pick: (x.abs().max(y.abs()) > 0.5).then_some(pick),
        });
    }

    /// Ao volante o gatilho acelera, e o tiro é outro pedido. Só atira um aperto que começou com a mão fora do volante (nele, ela nem
    /// chega aqui com posição) e a arma já sacada.
    fn shooting(
        &mut self,
        now: Instant,
        input: &InputState,
        around: &Around,
        armed: usize,
        out: &mut Out,
    ) {
        let hand = &input.hands[armed];
        let ready = around.spot == Spot::DriverCombat
            && hand.grip.is_some()
            && !self.hands[armed].claimed
            && out.scan.is_none()
            && self.calm.is_none_or(|until| now >= until);
        let limit = if self.pull.is_some() {
            SQUEEZE_OFF
        } else {
            SQUEEZE_ON
        };
        if hand.trigger <= limit {
            self.pull = None;
        } else {
            self.pull.get_or_insert(ready);
        }
        match self.pull {
            Some(true) if around.spot == Spot::DriverCombat => {
                out.shoot = true;
                out.mute[1] = true;
            }
            // Um tiro que perdeu a arma no meio não vira acelerador.
            Some(true) => out.mute[1] = true,
            None if ready => out.mute[1] = true,
            _ => {}
        }
    }

    #[expect(clippy::too_many_arguments)]
    fn swings(
        &mut self,
        now: Instant,
        dt: f32,
        head: Pose,
        input: &InputState,
        around: &Around,
        armed: usize,
        out: &mut Out,
    ) {
        let item = around.item;
        let calm = self.calm.is_none_or(|until| now >= until);
        for h in [0, 1] {
            let reach = if item == Item::Blade { BLADE } else { 0.0 };
            let tip = input.hands[h].grip.map(|g| {
                let front = pointing(&input.hands[h]).unwrap_or(Vec3::ZERO);
                g.pose.position + front * reach - head.position
            });
            let s = &mut self.hands[h];
            let (Some(tip), Some(before)) = (tip, s.tip.replace(tip.unwrap_or(Vec3::ZERO))) else {
                (s.tip, s.swing, s.speed) = (tip, None, Vec3::ZERO);
                continue;
            };
            if dt <= 0.0 {
                continue;
            }
            // Média curta: um quadro torto do rastreamento não vira golpe.
            let raw = (tip - before) * (1.0 / dt);
            s.speed = s.speed.lerp(raw, (dt / 0.03).min(1.0));
            let speed = s.speed.length();
            if speed < SWING_START {
                (s.swing, s.struck) = (None, false);
                continue;
            }
            let start = *s.swing.get_or_insert(before);
            let who = match item {
                Item::Blade | Item::Arms if around.spot == Spot::DriverCombat => h == armed,
                _ if around.spot.in_vehicle() => false,
                Item::Blade | Item::Gun => h == armed,
                Item::Arms => true,
                Item::Empty | Item::Unknown => false,
            };
            let way = self.body.local(head, head.position + s.speed) * (1.0 / speed);
            let forward = match item {
                Item::Gun => way.z > 0.7,
                _ => !around.spot.in_vehicle() || way.x.abs() > SWING_SIDE,
            };
            let busy = s.claimed || s.grab != Grab::None || s.place.is_some();
            let far = tip.distance(start) > SWING_PATH;
            let gesture = if item == Item::Gun {
                Gesture::Bash
            } else {
                Gesture::Swing
            };
            let who = who && !self.off.has(gesture);
            if !who || !calm || busy || s.struck || speed < SWING || !far || !forward {
                continue;
            }
            s.struck = true;
            self.calm = Some(now + BETWEEN_SWINGS);
            out.fire(gesture, h, None);
            out.pulse[h] = 0.7;
        }
    }

    fn guarding(
        &mut self,
        now: Instant,
        head: Pose,
        input: &InputState,
        around: &Around,
        armed: usize,
        out: &mut Out,
    ) {
        let hand = &input.hands[armed];
        let across = || {
            let at = self.body.local(head, hand.grip?.pose.position);
            let blade = self.body.local(head, head.position + pointing(hand)?);
            let limit = if self.guard.is_some() {
                (0.5, 1.4)
            } else {
                (0.65, 0.7)
            };
            let still = self.hands[armed].speed.length() < limit.1;
            Some(at.z > 0.15 && at.y > -0.45 && blade.x.abs() > limit.0 && still)
        };
        let blade = around.item == Item::Blade && !around.spot.in_vehicle() && !self.off.guard;
        if !blade || across() != Some(true) {
            self.guard = None;
            return;
        }
        let since = *self.guard.get_or_insert(now);
        out.guard = now - since >= HOLD_GUARD;
    }
}

/// Para onde a mão aponta.
fn pointing(hand: &HandInput) -> Option<Vec3> {
    Some(hand.aim?.rotation.rotate(Vec3::FORWARD))
}

/// A outra mão está na frente da arma, onde fica o guarda-mão?
pub fn supports(armed: &HandInput, free: &HandInput) -> bool {
    let line = || {
        let from = armed.grip?.pose.position;
        let to = free.grip?.pose.position - from;
        let (along, far) = (to.dot(pointing(armed)?), to.length());
        Some(SUPPORT.contains(&along) && along > far * SUPPORT_LINE)
    };
    line().unwrap_or(false)
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_vr::math::Quat;
    use mb_vr::runtime::Grip;

    const HIP: [f32; 3] = [0.22, -0.66, 0.0];
    const HEAD: Pose = Pose {
        position: Vec3::new(0.0, 1.7, 0.0),
        rotation: Quat::IDENTITY,
    };

    fn hand(at: [f32; 3], squeeze: f32) -> HandInput {
        let [x, y, z] = at;
        let pose = Pose::new(HEAD.position + Vec3::new(x, y, -z), Quat::IDENTITY);
        HandInput {
            grip: Some(Grip {
                pose,
                velocity: None,
                angular_velocity: None,
            }),
            aim: Some(pose),
            squeeze,
            ..HandInput::default()
        }
    }

    /// Abre a mão num lugar e a fecha: o que saiu.
    fn grab(item: Item, spot: Spot, at: [f32; 3], ms: u64) -> Vec<Fired> {
        let (mut moves, start) = (Moves::new(), Instant::now());
        let around = Around {
            item,
            spot,
            ..Around::default()
        };
        let mut fired = Vec::new();
        for t in (0..300 + ms).step_by(10) {
            let mut input = InputState::default();
            input.hands[1] = hand(at, f32::from(u8::from(t >= 300)));
            let now = start + Duration::from_millis(t);
            fired.extend(moves.step(now, HEAD, &input, &around).fired());
        }
        fired
    }

    /// Os movimentos um a um são provados em `cyberpunk-hands`, com os botões que saem. Aqui, só o que sai daqui.
    #[test]
    fn a_holster_says_the_gesture_the_hand_and_the_place() {
        let one = |gesture, place| {
            vec![Fired {
                gesture,
                hand: 1,
                place,
            }]
        };
        let hip = Some(Place::Hip);
        assert_eq!(
            grab(Item::Empty, Spot::OnFoot, HIP, 200),
            one(Gesture::Draw, hip)
        );
        assert_eq!(
            grab(Item::Unknown, Spot::OnFoot, HIP, 200),
            one(Gesture::Draw, hip)
        );
        assert_eq!(
            grab(Item::Gun, Spot::OnFoot, HIP, 200),
            one(Gesture::Holster, hip)
        );
        let front = [0.2, -0.3, 0.4];
        assert_eq!(grab(Item::Empty, Spot::OnFoot, front, 900), []);
        assert_eq!(grab(Item::Empty, Spot::Driving, front, 300), []);
        assert_eq!(
            grab(Item::Empty, Spot::Driving, front, 900),
            one(Gesture::Draw, None)
        );
    }

    #[test]
    fn a_pause_without_readings_is_told_once() {
        let (mut moves, start) = (Moves::new(), Instant::now());
        let input = InputState::default();
        let told = [0, 10, 400, 410].map(|t| {
            let now = start + Duration::from_millis(t);
            moves.step(now, HEAD, &input, &Around::default()).restarted
        });
        assert_eq!(told, [false, false, true, false]);
    }
}
