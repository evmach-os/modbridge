//! Recarga por partes, com as mãos. Só contas: onde a outra mão está em relação à arma, e em que passo cada arma ficou.
//!
//! | Passo da pistola | Movimento da outra mão |
//! | --- | --- |
//! | soltar o carregador | lateral embaixo do punho da arma, e puxar para baixo. Pegar um novo no corpo também o solta |
//! | pôr o novo | lateral onde a munição fica no corpo, e levar à base do punho |
//! | armar, se a arma estava vazia | lateral em cima da arma, e puxar para trás |
//!
//! As outras armas ([`Kind`], ou qualquer [`Mechanism`]), sempre com as balas pegas onde a munição fica no corpo:
//!
//! | Arma | Passos |
//! | --- | --- |
//! | longa com carregador | os da pistola, com as peças noutro lugar |
//! | espingarda semiautomática | cartucho a cartucho; o ferrolho só se estava vazia |
//! | espingarda de telha | cartucho a cartucho; a telha para trás e para a frente a cada tiro, e se estava vazia |
//! | espingarda que quebra | puxar o cano para baixo, ou vazia, um tranco para baixo; pôr os cartuchos; empurrar, ou um tranco para cima |
//! | rifle de ferrolho | puxar e empurrar a cada tiro; para recarregar, puxar, pôr as balas e empurrar |
//! | revólver | puxar o tambor para o lado, pôr as balas, empurrar ou girar o pulso da arma num tranco |
//! | um tiro | pôr o próximo |
//!
//! Sem carregador, vazia, aberta ou por armar, o gatilho não vale ([`Reload::blocked`]). A munição é sempre a do jogo: aqui nada é
//! somado nem perdido, só se diz quantas balas a mão pôs ([`Load`]). O passo fica com a arma: quem a guarda sem carregador a saca
//! sem carregador. Onde ficam as peças, o jogo pode dizer pelos ossos do modelo ([`Points`]).

use std::time::{Duration, Instant};

use mb_vr::HandInput;
use mb_vr::math::{Quat, Vec3};

/// Como a arma se recarrega: atalhos para os [`Mechanism`] comuns, com os lugares das peças.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Kind {
    /// Um gesto só: da munição no corpo à arma.
    #[default]
    Simple,
    /// Carregador no punho e ferrolho em cima.
    Pistol,
    /// Carregador à frente do punho, e alavanca.
    LongGun,
    /// Espingarda semiautomática.
    Shells,
    /// Espingarda de telha.
    Pump,
    /// Espingarda que quebra, para abrir o cano.
    Break,
    /// Rifle de ferrolho.
    Bolt,
    Revolver,
    /// Um tiro só: a bala entra e a arma está pronta.
    Single,
}

/// Por onde as balas entram.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Feed {
    /// Carregador que se troca, onde quer que ele fique.
    Magazine,
    /// Uma janela sempre aberta: tubo de cartuchos, ou a única munição.
    Loose,
    /// Por cima, com a ação aberta: balas soltas ou uma tira delas ([`Layout::each`]).
    Top,
    /// Tambor que sai para o lado.
    Cylinder,
    /// O cano dobra e mostra o fundo.
    Barrel,
}

/// A peça que põe a bala na câmara.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Action {
    /// Volta sozinha: ferrolho em cima, alavanca de lado.
    Slide,
    /// A mão a leva para trás e para a frente: ferrolho de rifle, alavanca embaixo.
    Bolt,
    /// Como o ferrolho, mas onde a outra mão firma a arma.
    Pump,
    None,
}

/// Quando ela é precisa.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum When {
    Shot,
    /// Só se a arma ficou vazia.
    Empty,
    Never,
}

/// Uma arma, em três escolhas que se combinam. Onde fica cada peça é com os [`Points`].
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Mechanism {
    pub feed: Feed,
    pub action: Action,
    pub when: When,
}

impl Kind {
    pub const fn mechanism(self) -> Mechanism {
        let (feed, action, when) = match self {
            Self::Simple | Self::Pistol | Self::LongGun => {
                (Feed::Magazine, Action::Slide, When::Empty)
            }
            Self::Shells => (Feed::Loose, Action::Slide, When::Empty),
            Self::Pump => (Feed::Loose, Action::Pump, When::Shot),
            Self::Bolt => (Feed::Top, Action::Bolt, When::Shot),
            Self::Revolver => (Feed::Cylinder, Action::None, When::Never),
            Self::Break => (Feed::Barrel, Action::None, When::Never),
            Self::Single => (Feed::Loose, Action::None, When::Never),
        };
        Mechanism { feed, action, when }
    }
}

impl Mechanism {
    /// Só recebe balas aberta.
    fn opens(self) -> bool {
        matches!(self.feed, Feed::Top | Feed::Cylinder | Feed::Barrel)
    }
}

/// Onde estão as peças, em metros a partir da mão da arma: direita, cima e trás da arma. É o lado de verdade da arma, também na mão
/// esquerda; quem desenha a arma espelhada usa [`Points::mirrored`].
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Points {
    /// Onde o carregador ou a bala entra. No revólver, com o tambor já aberto.
    pub load: Vec3,
    /// Por onde o carregador sai, e quanto.
    pub eject: Vec3,
    /// Ferrolho, telha ou tambor, fechado.
    pub action: Vec3,
    /// Para onde essa peça vai, e quanto.
    pub way: Vec3,
    /// A que distância a mão alcança cada uma.
    pub reach: f32,
}

impl Points {
    /// O padrão, para quando o modelo não diz.
    pub const fn of(kind: Kind) -> Self {
        let pistol = Self {
            load: Vec3::new(0.0, -0.11, 0.02),
            eject: Vec3::new(0.0, -0.07, 0.0),
            action: Vec3::new(0.0, 0.07, 0.02),
            way: Vec3::new(0.0, 0.0, 0.045),
            reach: 0.09,
        };
        match kind {
            Kind::Simple | Kind::Pistol => pistol,
            Kind::LongGun => Self {
                load: Vec3::new(0.0, -0.10, -0.14),
                action: Vec3::new(0.02, 0.05, -0.08),
                way: Vec3::new(0.0, 0.0, 0.06),
                ..pistol
            },
            Kind::Shells => Self {
                load: Vec3::new(0.0, -0.03, -0.12),
                action: Vec3::new(0.03, 0.03, -0.10),
                way: Vec3::new(0.0, 0.0, 0.06),
                ..pistol
            },
            Kind::Break => Self {
                load: Vec3::new(0.0, 0.03, -0.10),
                action: Vec3::new(0.0, 0.0, -0.35),
                way: Vec3::new(0.0, -0.08, 0.0),
                reach: 0.11,
                ..pistol
            },
            Kind::Pump => Self {
                load: Vec3::new(0.0, -0.03, -0.12),
                action: Vec3::new(0.0, 0.0, -0.38),
                way: Vec3::new(0.0, 0.0, 0.08),
                reach: 0.11,
                ..pistol
            },
            Kind::Bolt => Self {
                load: Vec3::new(0.0, 0.06, -0.08),
                action: Vec3::new(0.04, 0.04, -0.02),
                way: Vec3::new(0.0, 0.0, 0.07),
                ..pistol
            },
            Kind::Revolver => Self {
                load: Vec3::new(-0.04, 0.03, -0.06),
                action: Vec3::new(0.0, 0.03, -0.08),
                way: Vec3::new(-0.045, 0.0, 0.0),
                reach: 0.08,
                ..pistol
            },
            Kind::Single => Self {
                load: Vec3::new(0.0, 0.03, -0.15),
                ..pistol
            },
        }
    }

    pub fn mirrored(self) -> Self {
        let flip = |v: Vec3| Vec3::new(-v.x, v.y, v.z);
        Self {
            load: flip(self.load),
            eject: flip(self.eject),
            action: flip(self.action),
            way: flip(self.way),
            ..self
        }
    }
}

/// O que mais o jogo sabe da arma na mão. O padrão serve à pistola.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Layout {
    /// `None` = o do tipo.
    pub mechanism: Option<Mechanism>,
    /// `None` = o padrão do tipo.
    pub points: Option<Points>,
    /// Quantas balas cabem.
    pub room: Option<u32>,
    /// Quantas há fora da arma. `None` = só se sabe se há ([`Gun::spare`]).
    pub spares: Option<u32>,
    /// Quantas entram de cada vez, fora do carregador: 0 e 1 são uma a uma; num pente ou carregador rápido, todas as dele.
    pub each: u32,
}

/// Quantas balas o jogo passa agora da reserva para a arma.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Load {
    /// O carregador novo: até encher, como na recarga do jogo.
    Fill,
    Rounds(u32),
}

/// Como desenhar as peças, de 0 (no lugar) a 1 (fora, aberta ou toda puxada).
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Shown {
    pub magazine: f32,
    /// Ferrolho, telha ou tambor.
    pub action: f32,
}

/// A arma de fogo na mão.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct Gun {
    /// Diferente em cada arma, e sempre o mesmo na mesma.
    pub id: u64,
    pub kind: Kind,
    /// Balas no carregador. `None` = não se sabe.
    pub rounds: Option<u32>,
    /// Há balas fora da arma.
    pub spare: bool,
}

impl Gun {
    fn empty(&self) -> bool {
        self.rounds == Some(0)
    }

    /// Há um carregador para pegar no corpo. O que ainda tem balas não se perde ao ser solto.
    pub fn has_magazine(&self) -> bool {
        self.spare || !self.empty()
    }
}

/// O que falta nesta arma.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Step {
    /// Sem carregador. `dry` = foi solto com a arma vazia.
    Out { dry: bool },
    /// Com balas, falta o ferrolho ou a telha.
    Rack,
    /// Ferrolho ou telha atrás, ou tambor fora.
    Open,
}

/// Uma parte da arma que a outra mão alcança.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Part {
    /// O carregador.
    Base,
    /// Ferrolho, telha ou tambor.
    Slide,
}

/// O que a mão conseguiu ao puxar ou empurrar uma parte.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Pulled {
    /// O carregador saiu.
    Out,
    Open,
    /// Fechada ou armada.
    Ready,
}

/// Num carregador, a mão ao lado do punho, firmando a arma, não está em nenhuma das duas partes.
const BELOW: f32 = 0.06;
const ABOVE: f32 = 0.05;
/// Até onde a peça tem de voltar para estar fechada, de 0 a 1.
const CLOSED: f32 = 0.25;
/// Quanto do movimento tem de ser para o lado certo.
const STRAIGHT: f32 = 0.6;
/// Quanto o jogo leva para mostrar as balas postas.
const FILLS: Duration = Duration::from_millis(1500);
/// O carregador traz não se sabe quantas balas.
const UNKNOWN: u32 = u32::MAX;
/// O tranco que fecha o tambor (o pulso em volta do cano) ou que dobra e fecha a espingarda (para baixo e para cima): em rad/s, e
/// quanto (rad).
const FLICK: f32 = 7.0;
const FLICK_PATH: f32 = 0.45;
const FLICK_REST: f32 = 2.0;
/// Fechado, o cano segue a mão que firma a arma, neste tempo (s): só um puxão o abre.
const DRIFT: f32 = 0.5;
/// Armas lembradas com um passo por fazer.
const KEPT: usize = 16;

/// A outra mão vista da arma.
pub fn from_gun(armed: &HandInput, free: &HandInput) -> Option<Vec3> {
    let away = free.grip?.pose.position - armed.grip?.pose.position;
    Some(armed.aim?.rotation.conjugate().rotate(away))
}

/// Quanto do caminho `way` a mão andou.
fn along(way: Vec3, from: Vec3, to: Vec3) -> f32 {
    (to - from).dot(way) / way.dot(way).max(1e-6)
}

/// Andou tudo, e para o lado certo?
fn pulled(way: Vec3, from: Vec3, to: Vec3) -> bool {
    let part = along(way, from, to);
    part > 1.0 && part * way.length() > to.distance(from) * STRAIGHT
}

#[derive(Debug, Default)]
pub struct Reload {
    /// Só as armas a que falta algo.
    guns: Vec<(u64, Step)>,
    now: Gun,
    /// Outra arma nesta leitura.
    swapped: bool,
    /// Balas que a mão pôs e o jogo ainda não mostrou.
    owed: Option<(Instant, u32)>,
    /// Tiros desde que a arma foi aberta.
    fired: u32,
    pub layout: Layout,
    /// O giro da arma na última leitura, a velocidade do tranco e quanto já girou.
    turn: Option<Quat>,
    roll: f32,
    rolled: f32,
}

impl Reload {
    /// A arma desta leitura. `None` = nada de recarga por partes agora: outra coisa na mão, ou um veículo.
    pub fn see(&mut self, now: Instant, gun: Option<Gun>, seated: bool) {
        if seated {
            // Ali quem recarrega é o jogo: nenhuma arma sai do veículo pela metade.
            self.guns.clear();
        }
        let gun = gun.unwrap_or_default();
        self.swapped = gun.id != self.now.id;
        self.owed = self.owed.filter(|(t, _)| now - *t < FILLS);
        if self.swapped {
            self.fired = 0;
        }
        if !self.swapped && gun.kind != Kind::Simple {
            let less = gun.rounds.zip(self.now.rounds);
            if less.is_some_and(|(n, o)| n + 1 == o) {
                self.fired += 1;
                if self.how().when == When::Shot {
                    self.set(Some(Step::Rack));
                }
            }
            let more = gun.rounds.zip(self.now.rounds);
            let more = more.map_or(0, |(n, o)| n.saturating_sub(o));
            if more > 0 {
                self.owed = match self.owed.take() {
                    Some((_, UNKNOWN)) => None,
                    Some((t, owed)) if owed >= more => {
                        Some((t, owed - more)).filter(|(_, n)| *n > 0)
                    }
                    // Balas que não vieram das mãos: o jogo recarregou, e deixou a arma pronta.
                    _ => {
                        self.set(None);
                        None
                    }
                };
            }
        } else {
            self.owed = None;
        }
        self.now = gun;
        if gun.kind == Kind::Simple && gun.id != 0 {
            self.set(None);
        }
    }

    /// A mão trocou de arma nesta leitura.
    pub fn swapped(&self) -> bool {
        self.swapped
    }

    pub fn by_parts(&self) -> bool {
        self.now.kind != Kind::Simple
    }

    fn step(&self) -> Option<Step> {
        let mine = self.guns.iter().find(|(id, _)| *id == self.now.id);
        mine.map(|(_, step)| *step).filter(|_| self.by_parts())
    }

    fn set(&mut self, step: Option<Step>) {
        let id = self.now.id;
        self.guns.retain(|(other, _)| *other != id);
        if let Some(step) = step {
            if self.guns.len() == KEPT {
                self.guns.remove(0);
            }
            self.guns.push((id, step));
        }
    }

    /// O carregador está fora da arma.
    pub fn is_out(&self) -> bool {
        matches!(self.step(), Some(Step::Out { .. }))
    }

    /// O gatilho não dispara agora.
    pub fn blocked(&self) -> bool {
        self.by_parts() && (self.step().is_some() || self.now.empty())
    }

    fn how(&self) -> Mechanism {
        let usual = || self.now.kind.mechanism();
        self.layout.mechanism.unwrap_or_else(usual)
    }

    fn points(&self) -> Points {
        let usual = || Points::of(self.now.kind);
        self.layout.points.unwrap_or_else(usual)
    }

    fn at(&self, part: Part, at: Vec3) -> bool {
        let (p, held) = (self.points(), self.how().feed == Feed::Magazine);
        match part {
            Part::Base => at.distance(p.load) < p.reach && (!held || at.y < p.load.y + BELOW),
            Part::Slide => {
                let open = self.step() == Some(Step::Open);
                let action = if open { p.action + p.way } else { p.action };
                at.distance(action) < p.reach && (!held || at.y > action.y - ABOVE)
            }
        }
    }

    /// Esta parte se mexe agora?
    pub fn can(&self, part: Part) -> bool {
        let (how, step) = (self.how(), self.step());
        match part {
            _ if !self.by_parts() => false,
            Part::Base => how.feed == Feed::Magazine && !self.is_out(),
            // Cheia, a mão ali só firma.
            Part::Slide if how.feed == Feed::Barrel && step.is_none() => self.space() > 0,
            Part::Slide => how.opens() || matches!(step, Some(Step::Rack | Step::Open)),
        }
    }

    /// A parte que a outra mão pode agarrar ali.
    pub fn part(&self, at: Option<Vec3>) -> Option<Part> {
        let at = at?;
        let p = self.points();
        let mut parts = [(Part::Base, p.load), (Part::Slide, p.action)];
        parts.sort_by(|a, b| at.distance(a.1).total_cmp(&at.distance(b.1)));
        let mut near = parts.into_iter().map(|(part, _)| part);
        near.find(|part| self.can(*part) && self.at(*part, at))
    }

    /// A mão que firma a arma já está na peça que falta mover?
    pub fn under_hand(&self) -> bool {
        let how = self.how();
        (how.action == Action::Pump || how.feed == Feed::Barrel) && self.can(Part::Slide)
    }

    /// Com a mão nessa peça, ela ainda firma a arma?
    pub fn firm(&self) -> bool {
        let open = self.step() == Some(Step::Open);
        let how = self.how();
        how.action == Action::Pump || how.feed == Feed::Barrel && !open
    }

    /// Os cartuchos gastos que caem agora, ao abrir.
    pub fn spent(&mut self) -> u32 {
        std::mem::take(&mut self.fired)
    }

    /// Quem firma a arma muda a mão de lugar sem querer abri-la.
    pub fn drift(&self, from: Vec3, to: Vec3, dt: f32) -> Vec3 {
        let closed = self.how().feed == Feed::Barrel && self.step().is_none();
        if closed {
            from.lerp(to, (dt / DRIFT).min(1.0))
        } else {
            from
        }
    }

    /// De onde medir o movimento da mão que agarrou ali: a peça já aberta começa no fim do caminho.
    pub fn grabbed(&self, part: Part, at: Vec3) -> Vec3 {
        if part == Part::Slide && self.step() == Some(Step::Open) {
            at - self.points().way
        } else {
            at
        }
    }

    /// A mão que agarrou em `from` está em `to`.
    pub fn pull(&mut self, part: Part, from: Vec3, to: Vec3) -> Option<Pulled> {
        let p = self.points();
        if !self.can(part) {
            return None;
        }
        if part == Part::Base {
            return (pulled(p.eject, from, to) && self.eject()).then_some(Pulled::Out);
        }
        if self.step() == Some(Step::Open) {
            return (along(p.way, from, to) < CLOSED).then(|| self.ready());
        }
        pulled(p.way, from, to).then(|| {
            if self.how().action == Action::Slide && !self.how().opens() {
                return self.ready();
            }
            self.set(Some(Step::Open));
            Pulled::Open
        })
    }

    fn ready(&mut self) -> Pulled {
        self.set(None);
        Pulled::Ready
    }

    /// Uma vez por leitura, com o giro da mão da arma: um tranco do pulso fecha o tambor, e dobra ou fecha a espingarda que quebra.
    pub fn flick(&mut self, dt: f32, turn: Option<Quat>) -> Option<Pulled> {
        let open = self.step() == Some(Step::Open);
        let barrel = self.how().feed == Feed::Barrel;
        // Com bala, só a mão a abre: baixar a arma depressa não pode.
        let folds = barrel && self.step().is_none() && self.now.empty();
        let can = folds || open && (barrel || self.how().feed == Feed::Cylinder);
        let before = std::mem::replace(&mut self.turn, turn.filter(|_| can));
        let Some((before, turn)) = before.zip(self.turn).filter(|_| dt > 0.0) else {
            (self.roll, self.rolled) = (0.0, 0.0);
            return None;
        };
        let seen = |v: Vec3| before.conjugate().rotate(turn.rotate(v));
        let raw = if barrel {
            let front = seen(Vec3::FORWARD);
            // Para o lado que muda alguma coisa.
            front.y.atan2(-front.z) * if folds { -1.0 } else { 1.0 }
        } else {
            let right = seen(Vec3::new(1.0, 0.0, 0.0));
            right.y.atan2(right.x)
        } / dt;
        // Média curta: um quadro torto do rastreamento não fecha nada.
        self.roll += (raw - self.roll) * (dt / 0.03).min(1.0);
        if self.roll.abs() < FLICK_REST || self.roll * self.rolled < 0.0 {
            self.rolled = 0.0;
        }
        self.rolled += self.roll * dt;
        let (speed, path) = if barrel {
            (self.roll, self.rolled)
        } else {
            (self.roll.abs(), self.rolled.abs())
        };
        if speed < FLICK || path < FLICK_PATH {
            return None;
        }
        (self.roll, self.rolled) = (0.0, 0.0);
        if folds {
            self.set(Some(Step::Open));
            return Some(Pulled::Open);
        }
        Some(self.ready())
    }

    /// Quantas balas ainda cabem.
    fn space(&self) -> u32 {
        let owed = self.owed.map_or(0, |(_, n)| n);
        let inside = self.now.rounds.unwrap_or(0).saturating_add(owed);
        (self.layout.room).map_or(UNKNOWN, |n| n.saturating_sub(inside))
    }

    /// Quantas balas soltas entram agora, de uma vez.
    fn takes(&self) -> u32 {
        let owed = self.owed.map_or(0, |(_, n)| n);
        let some = if self.now.spare { UNKNOWN } else { 0 };
        let spare = self.layout.spares.map_or(some, |n| n.saturating_sub(owed));
        self.layout.each.max(1).min(spare).min(self.space())
    }

    /// Há o que a mão pegar no corpo para esta arma?
    pub fn has_load(&self) -> bool {
        if self.how().feed == Feed::Magazine {
            self.now.has_magazine()
        } else {
            self.takes() > 0
        }
    }

    /// O que a mão traz entra ali?
    pub fn fits(&self, at: Option<Vec3>) -> bool {
        let how = self.how();
        let ready = match how.feed {
            _ if !self.by_parts() => false,
            Feed::Magazine => self.is_out(),
            _ => !how.opens() || self.step() == Some(Step::Open),
        };
        let some = how.feed == Feed::Magazine || self.takes() > 0;
        ready && some && at.is_some_and(|at| self.at(Part::Base, at))
    }

    /// Solta o carregador. `false` = já estava fora, ou a arma não tem um.
    pub fn eject(&mut self) -> bool {
        if self.how().feed != Feed::Magazine {
            return false;
        }
        let dry = match self.step() {
            Some(Step::Out { .. }) => return false,
            Some(_) => true,
            None => self.now.empty(),
        };
        self.set(Some(Step::Out { dry }));
        true
    }

    /// Põe o que a mão traz: é aqui que o jogo ganha as balas.
    pub fn insert(&mut self, now: Instant) -> Load {
        if self.how().feed == Feed::Magazine {
            let dry = self.step() == Some(Step::Out { dry: true });
            let arms = self.how().when != When::Never;
            self.set((dry && arms).then_some(Step::Rack));
            self.owed = Some((now, UNKNOWN));
            return Load::Fill;
        }
        let n = self.takes();
        let owed = self.owed.map_or(0, |(_, n)| n);
        let dry = self.now.empty() && owed == 0;
        let how = self.how();
        let arms = how.when != When::Never && !how.opens();
        if arms && dry && self.step().is_none() {
            self.set(Some(Step::Rack));
        }
        self.owed = Some((now, owed.saturating_add(n)));
        Load::Rounds(n)
    }

    /// `hand` = a parte que a outra mão agarra, de onde, e onde ela está.
    pub fn shown(&self, hand: Option<(Part, Vec3, Vec3)>) -> Shown {
        let p = self.points();
        let moved = |what: Part, way: Vec3| {
            let (_, from, to) = hand.filter(|(part, ..)| *part == what && self.can(what))?;
            Some(along(way, from, to).clamp(0.0, 1.0))
        };
        let still = |on: bool| f32::from(u8::from(on));
        Shown {
            magazine: moved(Part::Base, p.eject).unwrap_or(still(self.is_out())),
            action: moved(Part::Slide, p.way).unwrap_or(still(self.step() == Some(Step::Open))),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const BASE: Vec3 = Points::of(Kind::Pistol).load;
    const SLIDE: Vec3 = Points::of(Kind::Pistol).action;

    const PISTOL: Gun = Gun {
        id: 7,
        kind: Kind::Pistol,
        rounds: Some(5),
        spare: true,
    };

    fn with(rounds: u32) -> Gun {
        Gun {
            rounds: Some(rounds),
            ..PISTOL
        }
    }

    #[test]
    fn a_loaded_gun_skips_the_slide_and_an_empty_one_does_not() {
        for (rounds, rack) in [(5, false), (0, true)] {
            let (mut r, now) = (Reload::default(), Instant::now());
            r.see(now, Some(with(rounds)), false);
            assert_eq!(r.blocked(), rounds == 0);
            assert!(r.eject() && !r.eject());
            assert!(r.blocked() && !r.fits(None) && r.fits(Some(BASE)));
            assert_eq!(r.part(Some(BASE)), None, "nada para soltar");
            r.insert(now);
            r.see(now + Duration::from_millis(200), Some(with(12)), false);
            assert_eq!(r.blocked(), rack);
            assert_eq!(r.part(Some(SLIDE)), rack.then_some(Part::Slide));
            let back = SLIDE + Vec3::new(0.0, 0.01, 0.06);
            assert_eq!(
                r.pull(Part::Slide, SLIDE, back),
                rack.then_some(Pulled::Ready)
            );
            assert!(!r.blocked());
        }
    }

    #[test]
    fn the_step_stays_with_the_gun() {
        let (mut r, now) = (Reload::default(), Instant::now());
        let other = Gun { id: 8, ..PISTOL };
        r.see(now, Some(PISTOL), false);
        r.eject();
        r.see(now, None, false);
        assert!(!r.blocked(), "de mãos vazias");
        r.see(now, Some(other), false);
        assert!(!r.blocked());
        // Guardada, ela ganhou balas do jogo: continua sem carregador.
        r.see(now, Some(with(12)), false);
        assert!(r.blocked());
    }

    #[test]
    fn when_the_game_reloads_the_gun_is_ready() {
        let (mut r, now) = (Reload::default(), Instant::now());
        r.see(now, Some(with(0)), false);
        r.eject();
        r.see(now, Some(with(12)), false);
        assert!(!r.blocked());
    }

    #[test]
    fn a_vehicle_and_the_simple_choice_leave_nothing_half_done() {
        let now = Instant::now();
        let simple = Gun {
            kind: Kind::Simple,
            ..PISTOL
        };
        for (gun, seated) in [(None, true), (Some(simple), false)] {
            let mut r = Reload::default();
            r.see(now, Some(PISTOL), false);
            r.eject();
            r.see(now, gun, seated);
            assert!(!r.blocked());
            r.see(now, Some(PISTOL), false);
            assert!(!r.blocked());
        }
    }

    #[test]
    fn a_magazine_exists_while_there_are_rounds_somewhere() {
        let gun = |rounds, spare| Gun {
            rounds,
            spare,
            ..PISTOL
        };
        assert!(gun(Some(3), false).has_magazine() && gun(Some(0), true).has_magazine());
        assert!(!gun(Some(0), false).has_magazine());
        assert!(gun(None, false).has_magazine());
    }

    #[test]
    fn only_the_right_way_counts() {
        let down = Vec3::new(0.01, -0.09, 0.0);
        let back = Vec3::new(0.0, 0.01, 0.06);
        let Points { eject, way, .. } = Points::of(Kind::Pistol);
        assert!(pulled(eject, BASE, BASE + down) && !pulled(eject, BASE, BASE + back));
        assert!(pulled(way, SLIDE, SLIDE + back) && !pulled(way, SLIDE, SLIDE + down));
        let mut r = Reload::default();
        r.see(Instant::now(), Some(PISTOL), false);
        // Ao lado do punho, firmando a arma, e na frente dela.
        assert_eq!(r.part(Some(Vec3::new(-0.05, -0.02, 0.0))), None);
        assert_eq!(r.part(Some(Vec3::new(0.0, 0.0, -0.2))), None);
    }

    /// As mãos inteiras, pelo [`crate::moves`], com um jogo de mentira que passa as balas da reserva.
    mod by_hand {
        use super::*;
        use crate::body::Fit;
        use crate::moves::{Around, Moves, Out};
        use crate::{Gesture, Item, Spot};
        use mb_vr::InputState;
        use mb_vr::math::Pose;
        use mb_vr::runtime::Grip;

        const HEAD: Vec3 = Vec3::new(0.0, 1.7, 0.0);
        const ROOM: u32 = 6;
        /// Longe da arma e do corpo.
        const AWAY: Vec3 = Vec3::new(-0.45, -0.1, -0.3);

        struct Person {
            moves: Moves,
            begin: Instant,
            rate: f32,
            left_handed: bool,
            frame: u32,
            gun: Gun,
            rounds: u32,
            spares: u32,
            /// Leituras até o jogo mostrar as balas postas.
            lag: u32,
            coming: Vec<(u32, u32)>,
            /// A outra mão, vista da mão da arma, e se está fechada.
            hand: Vec3,
            closed: bool,
            /// O giro da arma em volta do cano, e para cima.
            roll: f32,
            pitch: f32,
            out: Out,
            pulses: [f32; 2],
            spent: u32,
            room: u32,
        }

        impl Person {
            fn new(kind: Kind, rounds: u32, rate: f32, left_handed: bool) -> Self {
                let mut p = Self {
                    moves: Moves::new(),
                    begin: Instant::now(),
                    rate,
                    left_handed,
                    frame: 0,
                    gun: Gun {
                        id: 7,
                        kind,
                        ..PISTOL
                    },
                    rounds,
                    spares: 20,
                    lag: 5,
                    coming: Vec::new(),
                    hand: AWAY,
                    closed: false,
                    roll: 0.0,
                    pitch: 0.0,
                    out: Out::default(),
                    pulses: [0.0; 2],
                    spent: 0,
                    room: ROOM,
                };
                p.waits(0.1);
                p
            }

            fn points(&self) -> Points {
                Points::of(self.gun.kind)
            }

            fn armed(&self) -> usize {
                usize::from(!self.left_handed)
            }

            /// Onde a mão da arma está: do lado dela, à frente do peito.
            fn place(&self) -> Vec3 {
                HEAD + Vec3::new(if self.left_handed { -0.1 } else { 0.1 }, -0.2, -0.45)
            }

            fn turn(&self) -> Quat {
                let z = self.roll + (self.frame as f32 * 1.7).sin() * 0.01;
                Quat::from_axis_angle(Vec3::new(0.0, 0.0, 1.0), z)
                    * Quat::from_axis_angle(Vec3::new(1.0, 0.0, 0.0), self.pitch)
            }

            /// Onde a munição fica, visto da arma.
            fn ammo(&self) -> Vec3 {
                let at = HEAD + Vec3::new(0.0, -0.55, -0.17) - self.place();
                self.turn().conjugate().rotate(at)
            }

            fn frame(&mut self) {
                self.frame += 1;
                let frame = self.frame;
                for (_, n) in self.coming.extract_if(.., |(at, _)| *at <= frame) {
                    self.rounds += n;
                    self.spares -= n;
                }
                let f = frame as f32;
                // A mão treme 2 mm e 0,6 grau.
                let shake = |k: f32| {
                    Vec3::new(
                        (f * 2.1 + k).sin(),
                        (f * 1.3 + k).sin(),
                        (f * 2.9 + k).cos(),
                    ) * 0.002
                };
                let turn = self.turn();
                let hand = |at: Vec3, closed: bool| {
                    let pose = Pose::new(at, turn);
                    HandInput {
                        grip: Some(Grip {
                            pose,
                            ..Grip::default()
                        }),
                        aim: Some(pose),
                        squeeze: f32::from(u8::from(closed)),
                        ..HandInput::default()
                    }
                };
                let armed = self.armed();
                let mut input = InputState::default();
                // Num jogo em que soltar o lateral guarda a arma, a mão dela fica fechada o tempo todo: nada aqui pode depender disso.
                let held = self.rate > 80.0;
                input.hands[armed] = hand(self.place() + shake(0.0), held);
                let free = self.place() + turn.rotate(self.hand) + shake(1.0);
                input.hands[1 - armed] = hand(free, self.closed);
                self.moves.layout = Layout {
                    room: Some(self.room),
                    spares: Some(self.spares),
                    ..self.moves.layout
                };
                let around = Around {
                    item: Item::Gun,
                    spot: Spot::OnFoot,
                    fit: Fit {
                        left_handed: self.left_handed,
                        ..Fit::default()
                    },
                    gun: Gun {
                        rounds: Some(self.rounds),
                        spare: self.spares > 0,
                        ..self.gun
                    },
                    ..Around::default()
                };
                let now = self.begin + Duration::from_secs_f32(f / self.rate);
                let head = Pose::new(HEAD, Quat::IDENTITY);
                self.out = self.moves.step(now, head, &input, &around);
                self.spent += self.out.spent;
                for (most, now) in self.pulses.iter_mut().zip(self.out.pulse) {
                    *most = most.max(now);
                }
                let asked = self.out.fired().any(|f| f.gesture == Gesture::Reload);
                assert_eq!(asked, self.out.load.is_some());
                let owed: u32 = self.coming.iter().map(|(_, n)| n).sum();
                let n = match self.out.load {
                    None => return,
                    Some(Load::Fill) => (self.room - self.rounds).min(self.spares),
                    Some(Load::Rounds(n)) => n,
                };
                assert!(self.rounds + owed + n <= self.room, "bala a mais");
                assert!(owed + n <= self.spares, "bala criada");
                self.coming.push((frame + self.lag, n));
            }

            fn waits(&mut self, secs: f32) {
                for _ in 0..(secs * self.rate).ceil() as u32 {
                    self.frame();
                }
            }

            fn goes(&mut self, to: Vec3, secs: f32) {
                let (from, steps) = (self.hand, (secs * self.rate).ceil() as u32);
                for i in 1..=steps {
                    self.hand = from.lerp(to, i as f32 / steps as f32);
                    self.frame();
                }
            }

            fn tilts(&mut self, to: f32, secs: f32) {
                let (from, steps) = (self.pitch, (secs * self.rate).ceil() as u32);
                for i in 1..=steps {
                    self.pitch = from + (to - from) * i as f32 / steps as f32;
                    self.frame();
                }
            }

            fn closes(&mut self, closed: bool) {
                self.closed = closed;
                self.waits(0.05);
            }

            /// Pega a munição, leva à arma e solta.
            fn loads(&mut self) {
                self.goes(self.ammo(), 0.25);
                self.closes(true);
                self.goes(self.points().load, 0.25);
                self.closes(false);
            }

            /// Agarra o ferrolho, a telha ou o tambor e o leva por `part` do caminho.
            fn pulls(&mut self, part: f32) {
                let p = self.points();
                self.goes(p.action, 0.25);
                self.closes(true);
                self.goes(p.action + p.way * part, 0.15);
            }

            /// De volta ao lugar, e solta.
            fn pushes(&mut self) {
                self.goes(self.points().action, 0.15);
                self.closes(false);
            }

            fn leaves(&mut self) {
                self.closes(false);
                self.goes(AWAY, 0.2);
            }

            fn blocked(&self) -> bool {
                self.out.mute[1]
            }
        }

        fn everyone(kind: Kind, rounds: u32, test: impl Fn(Person)) {
            for rate in [72.0, 90.0] {
                for left_handed in [false, true] {
                    test(Person::new(kind, rounds, rate, left_handed));
                }
            }
        }

        #[test]
        fn a_long_gun_swaps_the_magazine_and_racks_only_when_empty() {
            for rounds in [0, 2] {
                everyone(Kind::LongGun, rounds, |mut p| {
                    p.loads();
                    assert_eq!((p.rounds, p.spares), (ROOM, 14 + rounds));
                    assert_eq!(p.blocked(), rounds == 0);
                    p.pulls(1.3);
                    p.leaves();
                    assert!(!p.blocked());
                });
            }
        }

        #[test]
        fn the_points_may_come_from_the_game() {
            everyone(Kind::LongGun, 0, |mut p| {
                // Um carregador atrás do punho, onde o padrão não alcança.
                let load = Vec3::new(0.0, -0.05, 0.2);
                p.moves.layout.points = Some(Points { load, ..p.points() });
                p.loads();
                assert_eq!(p.rounds, 0, "o lugar do padrão não vale mais");
                p.goes(p.ammo(), 0.25);
                p.closes(true);
                p.goes(load, 0.25);
                p.waits(0.1);
                assert_eq!(p.rounds, ROOM);
            });
        }

        #[test]
        fn shells_go_in_one_by_one_until_it_is_full() {
            everyone(Kind::Shells, 3, |mut p| {
                assert!(!p.blocked(), "com 3 cartuchos, atira");
                for want in [4, 5, 6, 6] {
                    p.loads();
                    p.waits(0.1);
                    assert_eq!((p.rounds, p.spares), (want, 23 - want));
                    assert!(!p.blocked(), "a carga parcial vale");
                }
            });
        }

        #[test]
        fn a_dry_shotgun_asks_for_the_pump_both_ways() {
            everyone(Kind::Pump, 0, |mut p| {
                assert!(p.blocked());
                p.loads();
                p.loads();
                assert_eq!(p.rounds, 2);
                assert!(p.blocked(), "falta a telha");
                p.pulls(0.6);
                assert!((0.4..0.8).contains(&p.out.shown.action));
                p.pulls(1.2);
                assert!(p.blocked() && p.out.shown.action > 0.95);
                p.pulses = [0.0; 2];
                p.goes(p.points().action, 0.15);
                assert!(!p.blocked() && p.out.shown.action == 0.0);
                assert_eq!(p.pulses[p.armed()], 1.0);
                p.waits(0.05);
                assert!(p.out.support, "a mesma mão continua firmando a arma");
            });
        }

        #[test]
        fn a_pump_arms_every_shot_with_the_hand_still_there() {
            everyone(Kind::Pump, 3, |mut p| {
                p.goes(p.points().action, 0.3);
                p.closes(true);
                assert!(p.out.support && !p.blocked());
                for left in [2, 1, 0] {
                    p.rounds -= 1;
                    p.waits(0.1);
                    assert!(p.blocked() && p.out.support, "sem puxar, não atira");
                    // Só para trás, ou pela metade, não arma.
                    p.goes(p.points().action + p.points().way * 0.6, 0.1);
                    p.goes(p.points().action, 0.1);
                    assert!(p.blocked());
                    p.goes(p.points().action + p.points().way * 1.2, 0.1);
                    assert!(p.blocked() && p.out.shown.action == 1.0);
                    p.goes(p.points().action, 0.1);
                    p.waits(0.05);
                    assert_eq!(p.blocked(), left == 0);
                    assert!(p.out.support, "a mão continua firmando");
                }
                assert_eq!((p.rounds, p.spares, p.spent), (0, 20, 3));
            });
        }

        #[test]
        fn a_pump_left_halfway_stays_so_and_loses_nothing() {
            everyone(Kind::Pump, 3, |mut p| {
                p.rounds -= 1;
                p.pulls(1.2);
                p.leaves();
                assert!(p.blocked() && p.out.shown.action == 1.0);
                p.gun.id = 8;
                p.waits(0.1);
                assert!(!p.blocked());
                p.gun.id = 7;
                p.loads();
                p.waits(0.1);
                assert!(p.blocked() && (p.rounds, p.spares) == (3, 19));
                p.goes(p.points().action + p.points().way, 0.2);
                p.closes(true);
                p.pushes();
                assert!(!p.blocked());
            });
        }

        #[test]
        fn a_semiautomatic_shotgun_asks_nothing_between_shots() {
            everyone(Kind::Shells, 2, |mut p| {
                p.rounds -= 1;
                p.waits(0.1);
                assert!(!p.blocked());
                p.rounds -= 1;
                p.waits(0.1);
                p.loads();
                p.waits(0.1);
                assert!(
                    p.rounds == 1 && p.blocked(),
                    "ficou vazia: falta o ferrolho"
                );
                p.pulls(1.3);
                assert!(!p.blocked(), "ele volta sozinho");
            });
        }

        #[test]
        fn a_bolt_rifle_arms_every_shot() {
            everyone(Kind::Bolt, 3, |mut p| {
                p.rounds -= 1;
                p.waits(0.1);
                assert!(p.blocked());
                p.pulls(1.2);
                assert!(p.blocked() && p.spent == 1);
                p.pushes();
                assert!(!p.blocked() && p.rounds == 2);
            });
        }

        #[test]
        fn the_three_choices_combine() {
            let how = |feed, action, when| Mechanism { feed, action, when };
            // Rifle de ferrolho com carregador: recarregar com bala na câmara não pede a ação.
            let shot = how(Feed::Magazine, Action::Bolt, When::Shot);
            everyone(Kind::LongGun, 3, |mut p| {
                p.moves.layout.mechanism = Some(shot);
                p.loads();
                assert!(p.rounds == ROOM && !p.blocked());
                p.rounds -= 1;
                p.waits(0.1);
                p.pulls(1.3);
                assert!(p.blocked(), "este ferrolho não volta sozinho");
                p.pushes();
                assert!(!p.blocked());
            });
            // Tira de balas por cima, com ferrolho que só importa vazia.
            let clip = how(Feed::Top, Action::Slide, When::Empty);
            everyone(Kind::Bolt, 1, |mut p| {
                p.moves.layout.mechanism = Some(clip);
                p.moves.layout.each = ROOM;
                p.waits(0.05);
                p.rounds -= 1;
                p.pulls(1.2);
                p.leaves();
                p.loads();
                p.waits(0.1);
                assert!(p.rounds == ROOM && p.blocked());
                p.goes(p.points().action + p.points().way, 0.2);
                p.closes(true);
                p.pushes();
                p.rounds -= 1;
                p.waits(0.1);
                assert!(!p.blocked(), "nada entre os tiros");
            });
            // Nunca: vazia, basta o carregador.
            everyone(Kind::Pistol, 0, |mut p| {
                p.moves.layout.mechanism = Some(how(Feed::Magazine, Action::None, When::Never));
                p.loads();
                p.waits(0.1);
                assert!(!p.blocked());
            });
        }

        /// O pente entra bem acima do ferrolho, numa arma de punho.
        #[test]
        fn a_clip_goes_in_above_the_bolt() {
            everyone(Kind::Bolt, 0, |mut p| {
                p.moves.layout.mechanism = Some(Mechanism {
                    feed: Feed::Top,
                    action: Action::Slide,
                    when: When::Empty,
                });
                p.moves.layout.each = ROOM;
                p.moves.layout.points = Some(Points {
                    load: Vec3::new(-0.009, 0.138, -0.088),
                    action: Vec3::new(-0.008, 0.08, -0.028),
                    way: Vec3::new(0.0, 0.0, 0.05),
                    ..Points::of(Kind::Bolt)
                });
                p.pulls(1.35);
                p.closes(false);
                p.loads();
                p.waits(0.1);
                assert_eq!(p.rounds, ROOM);
                assert!(p.blocked(), "aberta");
                p.goes(p.points().action + p.points().way, 0.2);
                p.closes(true);
                p.pushes();
                assert!(!p.blocked());
            });
        }

        #[test]
        fn an_empty_bolt_rifle_with_a_magazine_asks_for_the_bolt_once() {
            everyone(Kind::LongGun, 1, |mut p| {
                p.moves.layout.mechanism = Some(Mechanism {
                    feed: Feed::Magazine,
                    action: Action::Bolt,
                    when: When::Shot,
                });
                p.waits(0.05);
                p.rounds -= 1;
                p.waits(0.05);
                p.loads();
                p.waits(0.1);
                assert!(p.rounds == ROOM && p.blocked(), "falta o ferrolho");
                p.pulls(1.2);
                assert!(p.blocked(), "para trás, ainda aberto");
                p.pushes();
                assert!(!p.blocked());
                p.waits(0.5);
                assert!(!p.blocked(), "uma vez só");
            });
        }

        #[test]
        fn a_break_action_opens_loads_and_closes() {
            for (each, by_hand) in [(1, true), (2, false)] {
                everyone(Kind::Break, 2, |mut p| {
                    p.room = 2;
                    p.waits(0.05);
                    p.moves.layout.each = each;
                    p.rounds -= 1;
                    p.waits(0.05);
                    p.rounds -= 1;
                    p.waits(0.05);
                    if by_hand {
                        p.pulls(1.5);
                        p.leaves();
                    } else {
                        p.tilts(-0.9, 0.1);
                    }
                    assert!(p.out.shown.action == 1.0 && p.spent == 2);
                    p.loads();
                    p.waits(0.1);
                    assert!(p.rounds == each && p.blocked(), "aberta não atira");
                    if by_hand {
                        p.goes(p.points().action + p.points().way, 0.2);
                        p.closes(true);
                        p.pushes();
                    } else {
                        p.leaves();
                        p.tilts(-0.2, 1.0);
                        assert!(p.blocked(), "erguer devagar não fecha");
                        p.tilts(-0.9, 1.0);
                        p.tilts(0.0, 0.1);
                    }
                    assert!(!p.blocked(), "com um cartucho, atira um");
                    assert_eq!(p.rounds + p.spares, 20);
                });
            }
        }

        #[test]
        fn a_loaded_break_action_does_not_open_by_itself() {
            everyone(Kind::Break, 1, |mut p| {
                p.room = 2;
                p.tilts(-0.9, 0.1);
                assert!(!p.blocked(), "baixar depressa");
                p.goes(p.points().action, 0.3);
                p.closes(true);
                p.goes(p.points().action + p.points().way * 1.5, 2.0);
                assert!(!p.blocked() && p.out.support, "ajeitar a mão devagar");
            });
        }

        #[test]
        fn quick_shells_do_not_pass_the_room_or_the_spares() {
            for (rounds, spares, want) in [(5, 20, 6), (1, 2, 3)] {
                everyone(Kind::Shells, rounds, |mut p| {
                    // O jogo demora a mostrar o que já foi posto.
                    (p.spares, p.lag) = (spares, 80);
                    for _ in 0..3 {
                        p.loads();
                    }
                    p.goes(AWAY, 2.0);
                    assert_eq!(p.rounds, want);
                });
            }
        }

        #[test]
        fn a_bolt_opens_takes_rounds_and_closes() {
            everyone(Kind::Bolt, 1, |mut p| {
                p.loads();
                assert_eq!(p.rounds, 1, "fechado, nada entra");
                p.pulls(1.2);
                p.closes(false);
                assert!(p.blocked() && p.out.shown.action == 1.0);
                p.loads();
                p.loads();
                assert!(p.rounds == 3 && p.blocked());
                // Agarra onde o ferrolho está, e empurra: ali, fechado, ele não seria alcançado.
                p.goes(p.points().action + p.points().way * 1.9, 0.2);
                p.closes(true);
                assert!(p.blocked());
                p.pushes();
                assert!(!p.blocked() && p.out.shown.action == 0.0);
            });
        }

        #[test]
        fn a_revolver_takes_one_or_all_and_closes_with_the_hand_or_a_flick() {
            for (each, flick) in [(1, false), (ROOM, true)] {
                everyone(Kind::Revolver, 0, |mut p| {
                    p.moves.layout.each = each;
                    p.pulls(1.2);
                    p.leaves();
                    assert!(p.out.shown.action == 1.0);
                    p.loads();
                    p.waits(0.1);
                    assert!(p.rounds == each && p.blocked());
                    if flick {
                        p.leaves();
                        // Virar a arma devagar para olhar não fecha.
                        for i in 1..=20 {
                            p.roll = i as f32 / 20.0;
                            p.frame();
                        }
                        assert!(p.blocked());
                        let steps = (0.12 * p.rate) as u32;
                        for i in 1..=steps {
                            p.roll = 1.0 - 1.4 * i as f32 / steps as f32;
                            p.frame();
                        }
                    } else {
                        p.goes(p.points().action + p.points().way, 0.2);
                        p.closes(true);
                        p.pushes();
                    }
                    assert!(!p.blocked());
                });
            }
        }

        #[test]
        fn a_single_shot_is_ready_when_the_round_goes_in() {
            everyone(Kind::Single, 0, |mut p| {
                assert!(p.blocked());
                p.loads();
                p.waits(0.1);
                assert!(p.rounds == 1 && !p.blocked());
            });
        }

        #[test]
        fn letting_go_on_the_way_loses_nothing_and_the_gun_keeps_its_step() {
            everyone(Kind::Bolt, 2, |mut p| {
                p.pulls(1.2);
                p.leaves();
                p.goes(p.ammo(), 0.2);
                p.closes(true);
                p.goes(AWAY, 0.2);
                p.closes(false);
                assert_eq!((p.rounds, p.spares), (2, 20));
                // Outra arma na mão, e a primeira de volta.
                p.gun.id = 8;
                p.waits(0.2);
                assert!(!p.blocked() && p.out.shown.action == 0.0);
                p.gun.id = 7;
                p.waits(0.2);
                assert!(p.blocked() && p.out.shown.action == 1.0);
            });
        }

        #[test]
        fn when_the_game_loads_by_itself_every_gun_is_ready() {
            for kind in [Kind::Bolt, Kind::Revolver] {
                everyone(kind, 1, |mut p| {
                    p.pulls(1.2);
                    p.leaves();
                    assert!(p.blocked());
                    p.rounds += 3;
                    p.waits(0.05);
                    assert!(!p.blocked(), "{kind:?}");
                });
            }
        }

        #[test]
        fn a_mirrored_gun_opens_to_the_other_side() {
            let p = Points::of(Kind::Revolver);
            assert!(p.mirrored().way.x == -p.way.x && p.mirrored().mirrored() == p);
        }
    }
}
