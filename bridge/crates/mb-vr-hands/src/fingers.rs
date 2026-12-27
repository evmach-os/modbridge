//! Dos botões e toques do controle para quanto cada dedo fecha. Só contas.
//!
//! | No controle | A mão |
//! | --- | --- |
//! | nada | aberta e relaxada |
//! | dedo encostado no gatilho | indicador meio dobrado |
//! | gatilho | o indicador fecha |
//! | polegar em cima de um botão + gatilho | pinça |
//! | lateral | médio, anelar e mínimo fecham; o indicador estica |
//! | polegar em cima de um botão + lateral | o mesmo, com o polegar fechado: apontar |
//! | tudo | punho |
//!
//! O lugar da mão decide a ação, e a ação decide a pose: esta tabela é só o que sobra quando nada mais manda ([`Layer`]).
//! A pose só mostra: nenhuma ação espera por ela.

use std::time::{Duration, Instant};

use mb_vr::HandInput;

/// Quem manda numa mão neste quadro, do mais forte para o mais fraco.
#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord, Default)]
pub enum Layer {
    /// Uma animação que o jogo comanda: cena, recarga, item em uso.
    Game,
    /// A mão segura algo do jogo: a arma, o volante. A pose é a dele.
    Held,
    /// Segura algo que o jogo não desenha nela: a granada, o injetor ou o carregador que ela pegou do corpo.
    Carry,
    /// Está num lugar do corpo que tem algo para ela.
    Body,
    /// Há uma coisa ou uma tela ao alcance.
    World,
    /// Livre: os dedos seguem o controle.
    #[default]
    Table,
}

/// O que se sabe de uma mão, para decidir quem manda nela.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Context {
    /// O jogo comanda as mãos agora.
    pub animated: bool,
    /// É a mão da arma sacada, ou a outra firme nela, ou está no volante.
    pub holding: bool,
    /// Pegou algo do corpo e ainda não soltou.
    pub carrying: bool,
    pub body: Option<Body>,
    /// O que está ao alcance, e quão perto: de 0 (longe) a 1 (na mão).
    pub thing: Option<(Thing, f32)>,
}

/// O que um lugar do corpo tem para a mão que está nele.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Body {
    /// Algo que se agarra: arma, carregador, granada, injetor.
    Grip,
    /// A têmpora: o scanner.
    Temple,
}

/// O que há perto da mão.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Thing {
    /// Item, caixa, porta: a mão se abre para pegar.
    Grab,
    /// Tela: o indicador se estica.
    Screen,
}

pub fn layer(c: Context) -> Layer {
    if c.animated {
        Layer::Game
    } else if c.holding {
        Layer::Held
    } else if c.carrying {
        Layer::Carry
    } else if c.body.is_some() {
        Layer::Body
    } else if c.thing.is_some() {
        Layer::World
    } else {
        Layer::Table
    }
}

/// Quanto cada parte da mão fecha, de 0 a 1.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Shape {
    /// 0 = aberto ao lado, 1 = abaixado.
    pub thumb: f32,
    /// Para onde o polegar abaixado vai: 0 = A/X, 1 = analógico, -1 = apoio.
    pub thumb_side: f32,
    pub index: f32,
    /// Médio, anelar e mínimo.
    pub rest: f32,
    /// Quanto o médio estica, mesmo com os outros fechados.
    pub middle_out: f32,
    /// Quanto o indicador e o polegar se encontram.
    pub pinch: f32,
}

/// A mão que não faz nada.
const RELAXED: f32 = 0.18;
/// O indicador encostado no gatilho.
const RESTING: f32 = 0.4;
/// Gatilho mais solto que isto não conta: molas não voltam sempre a zero.
const LOOSE: f32 = 0.05;
/// De uma pose a outra inteira.
const CHANGE: f32 = 0.08;

/// A tabela.
pub fn shape(hand: &HandInput) -> Shape {
    let sane = |v: f32| {
        if v.is_finite() {
            v.clamp(0.0, 1.0)
        } else {
            0.0
        }
    };
    let (trigger, squeeze) = (sane(hand.trigger), sane(hand.squeeze));
    let t = hand.touch;
    let stick = t.stick || hand.stick_click;
    let second = t.secondary || hand.secondary;
    let first = t.primary || hand.primary;
    let thumb = stick || second || first || t.thumbrest;
    let index = if trigger > LOOSE {
        RESTING + (1.0 - RESTING) * trigger
    } else if t.trigger {
        RESTING
    } else {
        // Fora do gatilho ele estica quando os outros fecham.
        RELAXED * (1.0 - squeeze)
    };
    Shape {
        thumb: f32::from(u8::from(thumb)),
        thumb_side: match (first, second, stick) {
            (true, ..) => 0.0,
            (_, true, _) => 0.5,
            (_, _, true) => 1.0,
            _ if t.thumbrest => -1.0,
            _ => 0.0,
        },
        index,
        rest: RELAXED + (1.0 - RELAXED) * squeeze,
        middle_out: 0.0,
        pinch: if thumb {
            trigger * (1.0 - squeeze)
        } else {
            0.0
        },
    }
}

/// Os dedos em volta de um cabo.
const GRIP: Shape = Shape {
    thumb: 1.0,
    thumb_side: 0.0,
    index: 0.62,
    rest: 0.68,
    middle_out: 0.0,
    pinch: 0.0,
};
/// Aberta, pronta para pegar.
const READY: Shape = Shape {
    thumb: 0.35,
    thumb_side: 0.0,
    index: 0.26,
    rest: 0.28,
    middle_out: 0.0,
    pinch: 0.0,
};
/// Dois dedos na têmpora.
const TEMPLE: Shape = Shape {
    thumb: 1.0,
    thumb_side: 0.0,
    index: 0.0,
    rest: 0.8,
    middle_out: 1.0,
    pinch: 0.0,
};
/// Mais dobrado que isto, o indicador não vai tocar uma tela.
const ALMOST_STRAIGHT: f32 = 0.25;

/// A pose de quem manda. O que o usuário faz com os dedos continua contando: o lateral fecha a mão em volta do que há ali.
fn pose(layer: Layer, c: &Context, table: Shape) -> Shape {
    let squeeze = ((table.rest - RELAXED) / (1.0 - RELAXED)).clamp(0.0, 1.0);
    let take = READY.mix(GRIP, squeeze);
    match (layer, c.body, c.thing) {
        (Layer::Carry, ..) => GRIP,
        (Layer::Body, Some(Body::Grip), _) => take,
        (Layer::Body, Some(Body::Temple), _) => TEMPLE,
        (Layer::World, _, Some((Thing::Grab, near))) => table.mix(take, near.clamp(0.0, 1.0)),
        (Layer::World, _, Some((Thing::Screen, near))) if table.index < ALMOST_STRAIGHT => Shape {
            index: table.index * (1.0 - near.clamp(0.0, 1.0)),
            ..table
        },
        _ => table,
    }
}

impl Shape {
    fn mix(self, to: Self, t: f32) -> Self {
        let (from, to) = (self.parts(), to.parts());
        Self::from_parts(std::array::from_fn(|i| from[i] + (to[i] - from[i]) * t))
    }

    /// No gatilho de uma arma: quanto o dedo está fora dele, e quanto o aperta. De 0 a 1.
    pub fn on_trigger(&self) -> (f32, f32) {
        let off = (RESTING - self.index) / (RESTING - RELAXED);
        let pull = (self.index - RESTING) / (1.0 - RESTING);
        (off.clamp(0.0, 1.0), pull.clamp(0.0, 1.0))
    }

    fn parts(self) -> [f32; 6] {
        [
            self.thumb,
            self.thumb_side,
            self.index,
            self.rest,
            self.middle_out,
            self.pinch,
        ]
    }

    fn from_parts([thumb, thumb_side, index, rest, middle_out, pinch]: [f32; 6]) -> Self {
        Self {
            thumb,
            thumb_side,
            index,
            rest,
            middle_out,
            pinch,
        }
    }

    /// Anda até `to`, sem saltos.
    fn toward(self, to: Self, dt: f32) -> Self {
        let step = dt / CHANGE;
        let (from, to) = (self.parts(), to.parts());
        Self::from_parts(std::array::from_fn(|i| {
            from[i] + (to[i] - from[i]).clamp(-step, step)
        }))
    }
}

/// Quanto tempo a mudança tem de durar para valer: um sensor de toque falha por um quadro ou outro.
const SURE: Duration = Duration::from_millis(60);
/// Apertado assim, já não há dúvida.
const PRESSED: f32 = 0.3;

/// O indicador está esticado? Com folga entre reto e dobrado: se oscilasse, cortaria no meio um arrasto numa tela.
#[derive(Debug, Clone, Copy, Default)]
struct Straight {
    on: bool,
    /// Desde quando os sensores dizem o contrário.
    other: Option<Instant>,
}

impl Straight {
    fn step(&mut self, now: Instant, hand: &HandInput) -> bool {
        // Entre um limite e outro fica como está.
        let limit = if self.on { 0.15 } else { LOOSE };
        let now_on = !hand.touch.trigger && hand.trigger <= limit;
        if now_on == self.on {
            self.other = None;
        } else {
            let since = *self.other.get_or_insert(now);
            if now - since >= SURE || hand.trigger > PRESSED {
                (self.on, self.other) = (now_on, None);
            }
        }
        self.on
    }
}

/// Uma mão ao longo do tempo.
#[derive(Debug, Clone, Copy, Default)]
pub struct Live {
    last: Option<Instant>,
    shape: Shape,
    straight: Straight,
    /// Quanto o braço segue o controle, e não a animação.
    follow: f32,
    /// O que mandava nela quando fechou: quem começou uma ação fica com a mão até ela abrir.
    kept: Option<Context>,
}

/// Lateral que fecha a mão, e que a abre.
const CLOSE: f32 = 0.6;
const OPEN: f32 = 0.4;

/// Da animação ao controle, e de volta.
const REACH: f32 = 0.15;

/// O que desenhar numa mão.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Drawn {
    /// 0 = a animação do jogo, 1 = o controle.
    pub follow: f32,
    pub shape: Shape,
    pub straight: bool,
}

impl Live {
    pub const fn new() -> Self {
        Self {
            last: None,
            shape: Shape {
                thumb: 0.0,
                thumb_side: 0.0,
                index: 0.0,
                rest: 0.0,
                middle_out: 0.0,
                pinch: 0.0,
            },
            straight: Straight {
                on: false,
                other: None,
            },
            follow: 0.0,
            kept: None,
        }
    }

    /// Quem manda agora, contando com o que ela começou a fazer.
    fn owner(&mut self, hand: &HandInput, c: &Context) -> (Layer, Context) {
        let squeeze = hand.squeeze;
        if self.kept.is_some() && squeeze < OPEN {
            self.kept = None;
        } else if self.kept.is_none() && squeeze > CLOSE {
            self.kept = Some(*c);
        }
        let now = layer(*c);
        match self.kept {
            // O jogo e o que ela segura ganham sempre.
            Some(kept) if now > Layer::Carry => (layer(kept).max(Layer::Carry), kept),
            _ => (now, *c),
        }
    }

    pub fn step(&mut self, now: Instant, hand: &HandInput, context: &Context) -> Drawn {
        let dt = self.last.map_or(0.0, |t| (now - t).as_secs_f32()).min(0.1);
        let first = self.last.is_none();
        self.last = Some(now);
        let (layer, context) = self.owner(hand, context);
        let free = layer > Layer::Held;
        // Com arma, o indicador dela segue o gatilho pela tabela.
        let wanted = pose(layer, &context, shape(hand));
        self.shape = if first {
            wanted
        } else {
            self.shape.toward(wanted, dt)
        };
        // Sem ver o controle, o braço volta devagar à animação.
        let to = f32::from(u8::from(free && hand.grip.is_some() && hand.aim.is_some()));
        self.follow += (to - self.follow).clamp(-dt / REACH, dt / REACH);
        Drawn {
            follow: self.follow,
            shape: self.shape,
            straight: self.straight.step(now, hand),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_vr::runtime::Touches;

    /// Polegar encostado em A/X, gatilho e lateral.
    fn hand(thumb: bool, trigger: f32, squeeze: f32) -> HandInput {
        HandInput {
            trigger,
            squeeze,
            touch: Touches {
                primary: thumb,
                trigger: trigger > 0.0,
                ..Default::default()
            },
            ..Default::default()
        }
    }

    #[test]
    fn nothing_is_an_open_relaxed_hand() {
        let s = shape(&hand(false, 0.0, 0.0));
        assert_eq!((s.thumb, s.pinch), (0.0, 0.0));
        assert!(s.index > 0.0 && s.index < 0.3 && s.rest > 0.0 && s.rest < 0.3);
    }

    #[test]
    fn the_trigger_closes_only_the_index() {
        let s = shape(&hand(false, 1.0, 0.0));
        assert_eq!(
            (s.index, s.rest, s.thumb, s.pinch),
            (1.0, RELAXED, 0.0, 0.0)
        );
        // Encostar já dobra um pouco, e daí em diante é contínuo.
        let mut h = hand(false, 0.0, 0.0);
        h.touch.trigger = true;
        assert_eq!(shape(&h).index, RESTING);
        let half = shape(&hand(false, 0.5, 0.0)).index;
        assert!(RESTING < half && half < 1.0);
    }

    #[test]
    fn thumb_and_trigger_pinch() {
        let s = shape(&hand(true, 1.0, 0.0));
        assert_eq!((s.pinch, s.thumb, s.rest), (1.0, 1.0, RELAXED));
    }

    #[test]
    fn the_side_button_closes_three_fingers_and_frees_the_others() {
        let s = shape(&hand(false, 0.0, 1.0));
        assert_eq!((s.rest, s.index, s.thumb), (1.0, 0.0, 0.0));
    }

    #[test]
    fn thumb_and_side_button_point() {
        let s = shape(&hand(true, 0.0, 1.0));
        assert_eq!((s.rest, s.thumb, s.index, s.pinch), (1.0, 1.0, 0.0, 0.0));
    }

    #[test]
    fn everything_is_a_fist() {
        let s = shape(&hand(true, 1.0, 1.0));
        assert_eq!((s.rest, s.thumb, s.index, s.pinch), (1.0, 1.0, 1.0, 0.0));
    }

    #[test]
    fn any_place_under_the_thumb_lowers_it_touched_or_pressed() {
        let places: [fn(&mut HandInput); 7] = [
            |h| h.touch.primary = true,
            |h| h.touch.secondary = true,
            |h| h.touch.stick = true,
            |h| h.touch.thumbrest = true,
            |h| h.primary = true,
            |h| h.secondary = true,
            |h| h.stick_click = true,
        ];
        let mut sides = Vec::new();
        for place in places {
            let mut h = HandInput::default();
            place(&mut h);
            let s = shape(&h);
            assert_eq!(s.thumb, 1.0);
            sides.push(s.thumb_side);
        }
        assert_eq!(sides, [0.0, 0.5, 1.0, -1.0, 0.0, 0.5, 1.0]);
    }

    #[test]
    fn without_touch_sensors_only_the_pressure_counts() {
        let mut h = hand(false, 0.6, 0.0);
        h.touch = Touches::default();
        assert!(shape(&h).index > RESTING);
        h.trigger = f32::NAN;
        assert_eq!(shape(&h).index, RELAXED);
    }

    #[test]
    fn a_touch_eases_in_and_out() {
        let (mut live, t) = (Live::default(), Instant::now());
        let ms = |n| t + Duration::from_millis(n);
        live.step(ms(0), &hand(false, 0.0, 0.0), &FREE);
        let mut before = 0.0;
        for n in (10..=80).step_by(10) {
            let now = live.step(ms(n), &hand(true, 0.0, 0.0), &FREE).shape.thumb;
            assert!(now > before && now - before < 0.13, "{n}: {before} {now}");
            before = now;
        }
        assert!(before > 0.99);
    }

    #[test]
    fn a_hand_out_of_sight_goes_back_slowly() {
        let (mut live, t) = (Live::default(), Instant::now());
        let seen = HandInput {
            grip: Some(Default::default()),
            aim: Some(Default::default()),
            ..Default::default()
        };
        let mut n = 0;
        let mut run = |hand: &HandInput, free: bool, ms: u64| {
            let mut last = Drawn::default();
            for _ in 0..ms / 10 {
                n += 10;
                last = live.step(
                    t + Duration::from_millis(n),
                    hand,
                    &Context {
                        animated: !free,
                        ..FREE
                    },
                );
            }
            last.follow
        };
        assert_eq!(run(&seen, true, 300), 1.0);
        let half = run(&HandInput::default(), true, 70);
        assert!((0.3..0.8).contains(&half), "{half}");
        assert_eq!(run(&HandInput::default(), true, 300), 0.0);
        run(&seen, true, 300);
        assert_eq!(run(&seen, false, 300), 0.0, "o jogo a quer");
    }

    #[test]
    fn a_straight_index_does_not_flicker() {
        let (mut s, t) = (Straight::default(), Instant::now());
        let ms = |n| t + Duration::from_millis(n);
        let off = hand(false, 0.0, 1.0);
        let mut touched = off;
        touched.touch.trigger = true;
        assert!(!s.step(ms(0), &off));
        assert!(s.step(ms(70), &off));
        // Um quadro de toque falso, e um gatilho que treme.
        assert!(s.step(ms(80), &touched) && s.step(ms(90), &off));
        for n in 0..20 {
            let mut h = off;
            h.trigger = if n % 2 == 0 { 0.04 } else { 0.12 };
            assert!(s.step(ms(100 + 10 * n), &h));
        }
        // Dobrou mesmo.
        s.step(ms(400), &touched);
        assert!(!s.step(ms(470), &touched));
        assert!(!s.step(ms(480), &off) && s.step(ms(545), &off));
        assert!(!s.step(ms(550), &hand(false, 0.8, 1.0)), "apertou: na hora");
    }

    #[test]
    fn the_strongest_layer_wins() {
        let c = |animated, holding| {
            layer(Context {
                animated,
                holding,
                ..FREE
            })
        };
        assert_eq!(c(false, false), Layer::Table);
        assert_eq!(c(false, true), Layer::Held);
        assert_eq!(c(true, true), Layer::Game);
        assert_eq!(c(true, false), Layer::Game);
        // Do mais forte ao mais fraco, tirando um de cada vez.
        let mut all = Context {
            animated: true,
            holding: true,
            carrying: true,
            body: Some(Body::Grip),
            thing: Some((Thing::Grab, 1.0)),
        };
        assert_eq!(layer(all), Layer::Game);
        all.animated = false;
        assert_eq!(layer(all), Layer::Held);
        all.holding = false;
        assert_eq!(layer(all), Layer::Carry);
        all.carrying = false;
        assert_eq!(layer(all), Layer::Body);
        all.body = None;
        assert_eq!(layer(all), Layer::World);
        all.thing = None;
        assert_eq!(layer(all), Layer::Table);
    }

    const FREE: Context = Context {
        animated: false,
        holding: false,
        carrying: false,
        body: None,
        thing: None,
    };

    /// A pose depois de meio segundo assim.
    fn settled(live: &mut Live, from: Instant, hand: &HandInput, c: Context) -> Drawn {
        let ms = |n| from + Duration::from_millis(n);
        (0..50).fold(Drawn::default(), |_, n| live.step(ms(n * 10), hand, &c))
    }

    #[test]
    fn at_a_holster_the_hand_opens_ready_and_closes_around_the_grip() {
        let (mut live, t) = (Live::new(), Instant::now());
        let c = Context {
            body: Some(Body::Grip),
            ..FREE
        };
        assert_eq!(
            settled(&mut live, t, &hand(false, 0.0, 0.0), c).shape,
            READY
        );
        // Fechar ali pega um cabo; não é o "apontar" da mesa.
        let later = t + Duration::from_secs(1);
        let fist = hand(true, 0.0, 1.0);
        assert_eq!(settled(&mut live, later, &fist, c).shape, GRIP);
        // Saiu do coldre sem abrir: continua em volta do que pegou.
        let later = t + Duration::from_secs(2);
        assert_eq!(settled(&mut live, later, &fist, FREE).shape, GRIP);
        let later = t + Duration::from_secs(3);
        let open = hand(false, 0.0, 0.0);
        assert_eq!(settled(&mut live, later, &open, FREE).shape, shape(&open));
    }

    #[test]
    fn on_the_wheel_the_buttons_do_not_open_the_hand() {
        let (mut live, t) = (Live::new(), Instant::now());
        let wheel = Context {
            holding: true,
            ..FREE
        };
        let mut h = hand(true, 0.0, 1.0);
        (h.grip, h.aim) = (Some(Default::default()), Some(Default::default()));
        assert_eq!(settled(&mut live, t, &h, wheel).follow, 0.0);
        // Fechou no volante e ele acabou: a mão é do usuário de novo.
        let later = t + Duration::from_secs(1);
        assert_eq!(settled(&mut live, later, &h, FREE).follow, 1.0);
    }

    #[test]
    fn a_fist_closed_in_the_air_does_not_open_for_what_it_passes_by() {
        let (mut live, t) = (Live::new(), Instant::now());
        let point = hand(true, 0.0, 1.0);
        let free = settled(&mut live, t, &point, FREE).shape;
        for (n, c) in [
            Context {
                body: Some(Body::Grip),
                ..FREE
            },
            Context {
                thing: Some((Thing::Grab, 1.0)),
                ..FREE
            },
        ]
        .into_iter()
        .enumerate()
        {
            let later = t + Duration::from_secs(n as u64 + 1);
            assert_eq!(settled(&mut live, later, &point, c).shape, free);
        }
    }

    #[test]
    fn a_screen_only_helps_an_index_almost_straight() {
        let at = |h: &HandInput, thing| {
            let c = Context {
                thing: Some((thing, 1.0)),
                ..FREE
            };
            settled(&mut Live::new(), Instant::now(), h, c).shape
        };
        let open = hand(false, 0.0, 0.0);
        assert_eq!(at(&open, Thing::Screen).index, 0.0);
        let mut resting = open;
        resting.touch.trigger = true;
        assert_eq!(at(&resting, Thing::Screen).index, RESTING);
        // A mesma mão perto de um item se prepara para pegar.
        assert_eq!(at(&open, Thing::Grab), READY);
        assert_eq!(at(&hand(false, 0.0, 1.0), Thing::Grab), GRIP);
    }

    #[test]
    fn two_fingers_at_the_temple_and_a_grip_around_what_was_taken() {
        let c = Context {
            body: Some(Body::Temple),
            thing: Some((Thing::Screen, 1.0)),
            ..FREE
        };
        let mut live = Live::new();
        let open = hand(false, 0.0, 0.0);
        assert_eq!(settled(&mut live, Instant::now(), &open, c).shape, TEMPLE);
        let carry = Context {
            carrying: true,
            ..c
        };
        let later = Instant::now() + Duration::from_secs(1);
        assert_eq!(settled(&mut live, later, &open, carry).shape, GRIP);
    }
}
