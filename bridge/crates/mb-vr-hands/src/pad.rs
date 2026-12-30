//! Dos controles do headset para um controle comum. O que é de um jogo só (que botão é "usar", o que fazem os dois
//! analógicos apertados) vem dele, em [`Keys`].
//!
//! | No headset | No controle |
//! | --- | --- |
//! | analógicos, gatilhos, A, B, X, Y | os mesmos |
//! | lateral esquerdo, direito | num menu, LB e RB; jogando, nada: fechar a mão no ar é natural |
//! | apertar os dois analógicos juntos | [`Keys::both_sticks`] |
//! | menu, toque | Start |
//! | menu segurado por meio segundo | Back, ao soltar |
//! | menu segurado por 1 s | nada: abre o menu do ModBridge (`mb-vr-d3d12`), que o marca com `menu_taken` |
//! | menu segurado + analógico esquerdo | direcional |
//! | menu segurado + apertar o analógico direito | [`Keys::menu_and_stick`] |
//! | menu segurado + apertar o analógico esquerdo | nada: é do painel do `mb-vr-d3d12` |

use std::sync::atomic::{AtomicU8, AtomicU64, Ordering::*};
use std::time::{Duration, Instant};

use mb_gesture::wheel::{Kind, Wheel};
use mb_vr::InputState;
use mb_vr::math::{Pose, Quat, Vec3};

/// `XINPUT_GAMEPAD`.
#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct Gamepad {
    pub buttons: u16,
    pub left_trigger: u8,
    pub right_trigger: u8,
    pub left: [i16; 2],
    pub right: [i16; 2],
}

/// `XINPUT_STATE`.
#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct State {
    pub packet: u32,
    pub pad: Gamepad,
}

const _: () = assert!(size_of::<State>() == 16);

pub mod button {
    pub const UP: u16 = 0x0001;
    pub const DOWN: u16 = 0x0002;
    pub const LEFT: u16 = 0x0004;
    pub const RIGHT: u16 = 0x0008;
    pub const START: u16 = 0x0010;
    pub const BACK: u16 = 0x0020;
    pub const L3: u16 = 0x0040;
    pub const R3: u16 = 0x0080;
    pub const LB: u16 = 0x0100;
    pub const RB: u16 = 0x0200;
    pub const A: u16 = 0x1000;
    pub const B: u16 = 0x2000;
    pub const X: u16 = 0x4000;
    pub const Y: u16 = 0x8000;
}

/// Os botões com um papel em cada jogo.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct Keys {
    /// Os dois analógicos apertados juntos.
    pub both_sticks: u16,
    /// Menu segurado e o analógico direito apertado.
    pub menu_and_stick: u16,
    /// Usar a coisa à frente, e a segunda ação dela.
    pub uses: [u16; 2],
    /// Segurado, dá outro uso ao analógico direito: ele não gira em passos.
    pub stick_picks: u16,
}

/// Menu solto antes disto é um toque. Mais tarde é o Back, a não ser que o ModBridge já o tenha usado.
const HOLD: Duration = Duration::from_millis(500);
/// Quanto dura um aperto que nós damos: dá para o jogo ver em qualquer taxa de quadros.
const PRESS: Duration = Duration::from_millis(100);
/// Quanto um analógico apertado espera pelo outro.
const TOGETHER: Duration = Duration::from_millis(80);
/// Quanto dura o "usar" pedido por outra parte, e o descanso até o próximo: sem ele, dois seguidos pareceriam um só.
const USE: Duration = Duration::from_millis(120);
const REST: Duration = Duration::from_millis(80);
/// Pedidos de "usar" que esperam a vez. Mais que isto é engano de quem pede.
const MAX_USES: usize = 4;
/// Um pedido de "usar" ocupa 16 bits: a duração em passos de 10 ms, se é o segundo botão, e se existe.
const USE_BITS: usize = 16;
const USE_STEP: u64 = 10;
const USE_SECOND: u64 = 1 << 14;
const USE_SET: u64 = 1 << 15;
/// Ninguém precisa segurar mais que isto.
const USE_LONGEST: Duration = Duration::from_secs(5);
/// O mesmo para escolher uma resposta: curto, para passar por várias.
const CHOICE: Duration = Duration::from_millis(70);
const CHOICE_REST: Duration = Duration::from_millis(60);
/// Analógico mais longe que isto escolhe uma direção.
const DIRECTION: f32 = 0.5;
/// Analógico no fim do curso = um passo de giro; tem de voltar para perto do centro antes do próximo.
const SNAP_ON: f32 = 0.7;
const SNAP_OFF: f32 = 0.3;
/// Lateral apertado, e solto (diferentes, para não tremer no limite).
pub const SQUEEZE_ON: f32 = 0.6;
pub const SQUEEZE_OFF: f32 = 0.4;

/// O que outras partes do VR pedem ao controle. Sem trava: pode ser chamado de qualquer thread, inclusive a do jogo.
#[derive(Debug, Default)]
pub struct Requests {
    /// Um bit por mão.
    claimed: AtomicU8,
    /// O mesmo, para os gatilhos.
    triggers: AtomicU8,
    /// Até 4 pedidos de "usar", o mais antigo nos bits de baixo.
    uses: AtomicU64,
    /// Até 4 escolhas, 2 bits cada, a mais antiga nos bits de baixo: 1 = cima, 2 = baixo.
    choices: AtomicU8,
    /// 0 = não dirige, 1 = volante, 2 = guidão.
    driving: AtomicU8,
}

impl Requests {
    pub const fn new() -> Self {
        Self {
            claimed: AtomicU8::new(0),
            triggers: AtomicU8::new(0),
            uses: AtomicU64::new(0),
            choices: AtomicU8::new(0),
            driving: AtomicU8::new(0),
        }
    }

    /// As mãos que outra parte quer: o aperto que começar assim não vira botão nem movimento até a mão abrir.
    pub fn claim(&self, [left, right]: [bool; 2]) {
        self.claimed
            .store(u8::from(left) | u8::from(right) << 1, Relaxed);
    }

    /// O mesmo, para os gatilhos: o aperto que começar pedido não chega a ninguém até ser solto.
    pub fn claim_triggers(&self, [left, right]: [bool; 2]) {
        self.triggers
            .store(u8::from(left) | u8::from(right) << 1, Relaxed);
    }

    /// Um toque no botão de usar.
    pub fn use_now(&self) {
        self.press_use(false, USE);
    }

    /// Segura o botão de usar, ou o da segunda ação, por `hold` (de 120 ms a 5 s). Dois pedidos são dois apertos.
    pub fn press_use(&self, second: bool, hold: Duration) {
        let steps = hold.clamp(USE, USE_LONGEST).as_millis() as u64 / USE_STEP;
        let one = USE_SET | if second { USE_SECOND } else { 0 } | steps;
        let push = |q: u64| {
            let mut slots = (0..MAX_USES).map(|i| i * USE_BITS);
            let free = slots.find(|at| q >> at & USE_SET == 0)?;
            Some(q | one << free)
        };
        let _ = self.uses.try_update(Relaxed, Relaxed, push);
    }

    /// Um toque no direcional, para baixo ou para cima. Guarda até 4.
    pub fn choose(&self, down: bool) {
        let choice = if down { 2 } else { 1 };
        let push = |q: u8| {
            let free = (0..8).step_by(2).find(|at| q >> at & 3 == 0)?;
            Some(q | choice << free)
        };
        let _ = self.choices.try_update(Relaxed, Relaxed, push);
    }

    /// O botão da escolha mais antiga.
    fn take_choice(&self) -> Option<u16> {
        let pop = |q: u8| (q != 0).then_some(q >> 2);
        let q = self.choices.try_update(Relaxed, Relaxed, pop).ok()?;
        Some(if q & 3 == 2 { button::DOWN } else { button::UP })
    }

    /// O que o jogador dirige: fechar a mão no volante passa a virar o veículo. `None` = não dirige.
    pub fn drive(&self, kind: Option<Kind>) {
        let n = match kind {
            None => 0,
            Some(Kind::Wheel) => 1,
            Some(Kind::Handlebar) => 2,
        };
        self.driving.store(n, Relaxed);
    }

    fn driving(&self) -> Option<Kind> {
        match self.driving.load(Relaxed) {
            1 => Some(Kind::Wheel),
            2 => Some(Kind::Handlebar),
            _ => None,
        }
    }

    /// Esquece tudo.
    pub fn clear(&self) {
        self.claimed.store(0, Relaxed);
        self.triggers.store(0, Relaxed);
        self.driving.store(0, Relaxed);
        self.forget_presses();
    }

    /// Um aperto velho não pode sair quando o headset voltar.
    pub fn forget_presses(&self) {
        self.uses.store(0, Relaxed);
        self.choices.store(0, Relaxed);
    }

    /// Outra parte quer essa mão agora.
    pub fn claimed(&self, hand: usize) -> bool {
        self.claimed.load(Relaxed) & 1 << hand != 0
    }

    /// O botão do pedido mais antigo, e por quanto tempo.
    fn take_use(&self, uses: [u16; 2]) -> Option<(u16, Duration)> {
        let pop = |q: u64| (q != 0).then_some(q >> USE_BITS);
        let q = self.uses.try_update(Relaxed, Relaxed, pop).ok()?;
        let bit = uses[usize::from(q & USE_SECOND != 0)];
        let steps = q & (USE_SECOND - 1);
        Some((bit, Duration::from_millis(steps * USE_STEP)))
    }
}

/// De quem é um lateral apertado. Decide-se quando o aperto começa, e vale até a mão abrir.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
enum Owner {
    /// LB ou RB: apertado num menu.
    #[default]
    Game,
    /// Apertado jogando: só os movimentos o usam.
    Nobody,
    /// Quem pediu com [`Requests::claim`].
    Claimed,
    /// Uma regra de um projeto.
    Rule,
    Wheel,
}

/// Só depois disto fora do jogo os laterais viram LB e RB: um engasgo da câmera não é um menu.
const MENU_SURE: Duration = Duration::from_millis(300);
/// Em quanto tempo o banco alcança a cabeça, em segundos: inclinar-se numa curva não leva o volante junto.
const SEAT_FOLLOW: f32 = 2.0;
/// Quanto uma mão que sumiu da vista ainda segura o volante.
const UNSEEN: Duration = Duration::from_millis(300);

/// Quem dirige: o volante, e de onde ele é contado.
#[derive(Debug)]
struct Driver {
    kind: Kind,
    wheel: Wheel,
    /// A cabeça ao entrar: a posição segue a cabeça devagar, e a direção fica a de quando entrou.
    seat: Vec3,
    facing: Quat,
    last: Instant,
    /// Onde cada mão foi vista por último.
    seen: [Option<(mb_gesture::Pose, Instant)>; 2],
}

impl Driver {
    fn new(now: Instant, kind: Kind, head: Pose) -> Self {
        Self {
            kind,
            wheel: Wheel::default(),
            seat: head.position,
            facing: Quat::from_yaw(-head.rotation.heading()),
            last: now,
            seen: [None; 2],
        }
    }

    /// Quanto virar, ou `None` se o volante está solto.
    fn step(
        &mut self,
        now: Instant,
        head: Option<Pose>,
        input: &InputState,
        closed: [bool; 2],
    ) -> Option<f32> {
        let dt = (now - self.last).as_secs_f32();
        self.last = now;
        if let Some(head) = head {
            let part = (dt / SEAT_FOLLOW).min(1.0);
            self.seat = self.seat.lerp(head.position, part);
        }
        for (seen, hand) in self.seen.iter_mut().zip(&input.hands) {
            if let Some(grip) = hand.grip {
                let p = self.facing.rotate(grip.pose.position - self.seat);
                let r = self.facing * grip.pose.rotation;
                let pose = mb_gesture::Pose {
                    position: [p.x, p.y, p.z],
                    rotation: [r.x, r.y, r.z, r.w],
                };
                *seen = Some((pose, now));
            }
            *seen = seen.filter(|(_, at)| now - *at < UNSEEN);
        }
        let hands = self.seen.map(|s| s.map(|(pose, _)| pose));
        self.wheel.step(dt, self.kind, hands, closed)
    }
}

/// Gatilho mais solto que isto está solto.
const PULL: f32 = 0.05;

/// Os gatilhos que outra parte pediu com [`Requests::claim_triggers`].
#[derive(Debug, Default)]
pub struct Pulls {
    /// Os que uma regra de um projeto espera ou segura ([`mb_vr_rules::Out`]).
    pub rules: [bool; 2],
    pulls: [Pull; 2],
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
enum Pull {
    #[default]
    Loose,
    Game,
    /// Começou pedido: até soltar, ninguém mais o vê.
    Claimed,
    /// O mesmo, por uma regra de um projeto. Mesmo que ela não saia, o resto do aperto não vira um tiro.
    Rule,
}

impl Pulls {
    pub const fn new() -> Self {
        Self {
            rules: [false; 2],
            pulls: [Pull::Loose; 2],
        }
    }

    /// As regras podem ver este gatilho? Um aperto que já é do jogo ou de outra parte não é delas, até soltar.
    pub fn for_rules(&self, hand: usize, requests: &Requests) -> bool {
        match self.pulls[hand] {
            Pull::Loose => requests.triggers.load(Relaxed) & 1 << hand == 0,
            Pull::Rule => true,
            Pull::Game | Pull::Claimed => false,
        }
    }

    /// Zera os que são de outra parte. Tem de vir antes de tudo o que lê o gatilho.
    pub fn step(&mut self, input: &mut InputState, requests: &Requests) {
        let claimed = requests.triggers.load(Relaxed);
        for (h, (pull, hand)) in self.pulls.iter_mut().zip(&mut input.hands).enumerate() {
            let wanted = claimed & 1 << h != 0;
            let rule = self.rules[h];
            *pull = match *pull {
                _ if hand.trigger <= PULL => Pull::Loose,
                Pull::Loose if rule => Pull::Rule,
                Pull::Loose if wanted => Pull::Claimed,
                Pull::Loose => Pull::Game,
                going => going,
            };
            let hidden = match *pull {
                Pull::Loose => wanted || rule,
                Pull::Claimed | Pull::Rule => true,
                Pull::Game => false,
            };
            if hidden {
                hand.trigger = 0.0;
            }
        }
    }
}

/// Quem puxa o gatilho quer atirar, mesmo sem ter erguido a arma com a lateral: ela sobe primeiro, e o tiro sai em seguida. Sem isto,
/// há jogos em que o gatilho sozinho golpeia com a faca.
#[derive(Debug, Default)]
pub struct Raise {
    /// Até quando ela fica erguida.
    until: Option<Instant>,
    down: bool,
    /// O aperto que ainda não virou tiro, desde quando.
    pulled: Option<Instant>,
    /// Este aperto já passou da hora: não atira mais, nem com o dedo ainda no gatilho.
    late: bool,
    /// Um toque curto, solto antes de ela subir: o tiro ainda sai, a partir de quando.
    owed: Option<Option<Instant>>,
}

/// O gatilho apertado de verdade, num controle de Xbox.
const PULLED: u8 = 100;
/// Erguida por este tempo depois do último tiro.
const RAISED: Duration = Duration::from_millis(900);
/// Um tiro que não saiu até aqui não sai mais: a mão já aponta para outro lugar.
const LATE: Duration = Duration::from_millis(450);

impl Raise {
    pub const fn new() -> Self {
        Self {
            until: None,
            down: false,
            pulled: None,
            late: false,
            owed: None,
        }
    }

    /// Há um tiro esperando a arma subir?
    pub fn waits(&self) -> bool {
        self.pulled.is_some()
    }

    /// Com uma arma de fogo na mão. `up` = ela já está erguida no jogo. Devolve quanto esperou o tiro que foi descartado agora.
    pub fn step(&mut self, now: Instant, pad: &mut Gamepad, up: bool) -> Option<Duration> {
        let down = pad.right_trigger > PULLED;
        if down && !self.down {
            (self.pulled, self.late) = (Some(now), false);
            self.owed = (!up).then_some(None);
        }
        self.down = down;
        if down {
            self.until = Some(now + RAISED);
        }
        self.until = self.until.filter(|until| now < *until);
        if self.until.is_some() {
            pad.left_trigger = u8::MAX;
        }
        let waited = self.pulled.map(|at| now.saturating_duration_since(at));
        let lost = waited.filter(|t| *t > LATE);
        if lost.is_some() {
            (self.pulled, self.owed, self.late) = (None, None, true);
        }
        if !up || self.late {
            pad.right_trigger = 0;
            return lost;
        }
        self.pulled = None;
        if let Some(since) = &mut self.owed {
            let since = *since.get_or_insert(now);
            pad.right_trigger = u8::MAX;
            if now.saturating_duration_since(since) >= PRESS {
                self.owed = None;
            }
        }
        None
    }
}

/// Apertar um botão várias vezes, para se soltar de alguém: quem sacode as mãos não pode ter os toques emendados num só, ou o jogo
/// contaria um. Quanto mais a pessoa sacode, mais tempo ele é apertado, e sempre no mesmo passo.
#[derive(Debug, Default)]
pub struct Mash {
    from: Option<Instant>,
    until: Option<Instant>,
}

/// Quanto dura uma sacudida: a seguinte chega antes, com a mão indo e voltando.
const SHAKEN: Duration = Duration::from_millis(300);
/// Quanto cada toque fica apertado, e quanto fica solto.
const TOUCH: Duration = Duration::from_millis(50);

impl Mash {
    pub const fn new() -> Self {
        Self {
            from: None,
            until: None,
        }
    }

    /// Mais uma sacudida.
    pub fn shake(&mut self, now: Instant) {
        if !self.on(now) {
            self.from = Some(now);
        }
        self.until = Some(now + SHAKEN);
    }

    fn on(&self, now: Instant) -> bool {
        self.until.is_some_and(|until| now < until)
    }

    /// O botão está apertado agora?
    pub fn pressed(&self, now: Instant) -> bool {
        let from = self.from.filter(|_| self.on(now));
        from.is_some_and(|from| {
            let times = now.saturating_duration_since(from).as_millis() / TOUCH.as_millis();
            times.is_multiple_of(2)
        })
    }
}

/// O giro em passos: um por toque do analógico direito.
#[derive(Debug, Default)]
pub struct Snap {
    ready: bool,
    /// [`Keys::stick_picks`].
    picks: u16,
}

impl Snap {
    pub const fn new(keys: Keys) -> Self {
        Self {
            ready: false,
            picks: keys.stick_picks,
        }
    }

    /// Tira o giro do controle. Devolve 1 para um passo à direita, -1 à esquerda.
    pub fn step(&mut self, pad: &mut Gamepad) -> i32 {
        if pad.buttons & self.picks != 0 {
            self.ready = false;
            return 0;
        }
        let x = f32::from(std::mem::take(&mut pad.right[0])) / f32::from(i16::MAX);
        if x.abs() < SNAP_OFF {
            self.ready = true;
        }
        let turn = self.ready && x.abs() > SNAP_ON;
        self.ready &= !turn;
        if turn { x.signum() as i32 } else { 0 }
    }

    /// O analógico serviu para outra coisa: um passo só depois de voltar ao centro.
    pub fn pause(&mut self) {
        self.ready = false;
    }
}

/// O que os botões do headset estavam fazendo.
#[derive(Debug, Default)]
pub struct Mapper {
    keys: Keys,
    /// Os dois controles trocam de papel. O menu continua onde está.
    pub left_handed: bool,
    /// O jogador está no controle do personagem: nenhum menu aberto.
    pub playing: bool,
    /// Os laterais que uma regra de um projeto pegou nesta leitura.
    pub rules: [bool; 2],
    played: Option<Instant>,
    menu: Option<Menu>,
    /// Start ou Back, e até quando.
    press: Option<(u16, Instant)>,
    squeezed: [bool; 2],
    owner: [Owner; 2],
    driver: Option<Driver>,
    /// O botão de "usar" que apertamos, desde quando e por quanto tempo.
    using: Option<(u16, Instant, Duration)>,
    /// O que outras partes apertam agora.
    asked: u16,
    /// A última escolha, e quando começou.
    choosing: Option<(u16, Instant)>,
    clicks: [Click; 2],
    /// Os dois analógicos foram apertados juntos; vale até soltar os dois.
    both: bool,
}

#[derive(Debug, Clone, Copy)]
struct Menu {
    since: Instant,
    /// Já serviu para alguma coisa: soltar não abre o menu.
    used: bool,
}

/// Um analógico apertado.
#[derive(Debug, Clone, Copy, Default)]
struct Click {
    since: Option<Instant>,
    /// Até quando o botão fica apertado depois de solto, para um aperto curto durar o que o jogo consegue ver.
    late: Option<Instant>,
}

impl Click {
    fn step(&mut self, now: Instant, down: bool) -> bool {
        match (self.since, down) {
            (None, true) => self.since = Some(now),
            (Some(since), false) => {
                self.since = None;
                self.late = Some(now.min(since + TOGETHER) + PRESS);
            }
            _ => {}
        }
        self.late = self.late.filter(|&until| now < until);
        self.late.is_some() || self.since.is_some_and(|s| now - s >= TOGETHER)
    }
}

impl Mapper {
    pub const fn new(keys: Keys) -> Self {
        Self {
            keys,
            left_handed: false,
            playing: false,
            rules: [false; 2],
            played: None,
            menu: None,
            press: None,
            squeezed: [false; 2],
            owner: [Owner::Game; 2],
            driver: None,
            using: None,
            asked: 0,
            choosing: None,
            clicks: [Click {
                since: None,
                late: None,
            }; 2],
            both: false,
        }
    }

    /// Os botões que outras partes apertam agora: nenhum movimento os esconde.
    pub fn asked(&self) -> u16 {
        self.asked
    }

    /// O controle neste instante.
    ///
    /// `head` é a cabeça no mesmo espaço das mãos.
    pub fn step(
        &mut self,
        now: Instant,
        head: Option<Pose>,
        input: &InputState,
        requests: &Requests,
    ) -> Gamepad {
        let (mut left, mut right) = (&input.hands[0], &input.hands[1]);
        let mut shoulder = [button::LB, button::RB];
        if self.left_handed {
            std::mem::swap(&mut left, &mut right);
            shoulder.reverse();
        }
        let mut sticks = [left.stick, right.stick].map(|s| s.map(finite));
        let mut buttons = 0;
        let mut set = |on: bool, bits: u16| buttons |= if on { bits } else { 0 };

        set(left.primary, button::X);
        set(left.secondary, button::Y);
        set(right.primary, button::A);
        set(right.secondary, button::B);
        let steer = self.squeezes(now, head, input, requests);
        for (h, bit) in shoulder.into_iter().enumerate() {
            let ours = self.squeezed[h] && self.owner[h] == Owner::Game;
            set(ours && !self.playing, bit);
        }
        if self.using.is_none_or(|(_, t, hold)| now - t >= hold + REST) {
            self.using = requests
                .take_use(self.keys.uses)
                .map(|(bit, hold)| (bit, now, hold));
        }
        self.asked = match self.using {
            Some((bit, t, hold)) if now - t < hold => bit,
            _ => 0,
        };
        set(true, self.asked);
        if self
            .choosing
            .is_none_or(|(_, t)| now - t >= CHOICE + CHOICE_REST)
        {
            self.choosing = requests.take_choice().map(|bit| (bit, now));
        }
        if let Some((bit, t)) = self.choosing {
            set(now - t < CHOICE, bit);
        }
        let menu_down = left.menu || right.menu;
        let taken = left.menu_taken || right.menu_taken;
        let clicks = self.sticks_pressed(now, [left.stick_click && !menu_down, right.stick_click]);
        set(clicks & 1 != 0, button::L3);
        set(clicks & 2 != 0, button::R3);
        set(self.both, self.keys.both_sticks);
        set(
            true,
            self.menu(
                now,
                (menu_down, taken),
                [left.stick_click, right.stick_click],
                &mut sticks[0],
            ),
        );

        // Girar e subir a mira ao mesmo tempo é quase sempre sem querer: vale o lado mais forte.
        let [x, y] = &mut sticks[1];
        if x.abs() > y.abs() {
            *y = 0.0;
        }
        if let Some(steer) = steer {
            sticks[0][0] = finite(steer);
        }
        Gamepad {
            buttons,
            left_trigger: trigger(left.trigger),
            right_trigger: trigger(right.trigger),
            left: sticks[0].map(axis),
            right: sticks[1].map(axis),
        }
    }

    /// Atualiza os laterais e de quem é cada um. Devolve quanto o volante vira.
    fn squeezes(
        &mut self,
        now: Instant,
        head: Option<Pose>,
        input: &InputState,
        requests: &Requests,
    ) -> Option<f32> {
        if self.playing {
            self.played = Some(now);
        }
        let in_menu = self.played.is_none_or(|t| now - t >= MENU_SURE);
        let mut began = [false; 2];
        for h in [0, 1] {
            let before = self.squeezed[h];
            let held = input.hands[h].squeeze > if before { SQUEEZE_OFF } else { SQUEEZE_ON };
            began[h] = held && !before;
            self.squeezed[h] = held;
            if began[h] || !held {
                self.owner[h] = match held {
                    true if self.rules[h] => Owner::Rule,
                    true if requests.claimed(h) => Owner::Claimed,
                    true if !in_menu => Owner::Nobody,
                    _ => Owner::Game,
                };
            }
        }
        let Some(kind) = requests.driving() else {
            self.driver = None;
            return None;
        };
        if self.driver.as_ref().is_none_or(|d| d.kind != kind) {
            self.driver = Some(Driver::new(now, kind, head?));
        }
        let driver = self.driver.as_mut()?;
        // Só um aperto que começa pega o volante; o que já era outra coisa continua sendo.
        let closed = [0, 1].map(|h| {
            self.squeezed[h]
                && match self.owner[h] {
                    Owner::Wheel => true,
                    Owner::Game | Owner::Nobody => began[h],
                    Owner::Claimed | Owner::Rule => false,
                }
        });
        let steer = driver.step(now, head, input, closed);
        for (owner, holding) in self.owner.iter_mut().zip(driver.wheel.holding()) {
            if holding {
                *owner = Owner::Wheel;
            }
        }
        steer
    }

    /// Os laterais cujo aperto de agora é de outra parte ou do volante.
    pub fn taken(&self) -> [bool; 2] {
        self.owner
            .map(|o| matches!(o, Owner::Claimed | Owner::Rule | Owner::Wheel))
    }

    /// As regras podem ver este lateral? Um aperto que já é de outra parte não é delas, até a mão abrir.
    pub fn for_rules(&self, hand: usize, requests: &Requests) -> bool {
        if self.squeezed[hand] {
            self.owner[hand] == Owner::Rule
        } else {
            !requests.claimed(hand)
        }
    }

    /// As mãos que seguram o volante.
    pub fn steering(&self) -> [bool; 2] {
        self.owner.map(|o| o == Owner::Wheel)
    }

    /// Bit 0 = L3, bit 1 = R3. Juntos não são nenhum dos dois.
    fn sticks_pressed(&mut self, now: Instant, down: [bool; 2]) -> u8 {
        if down == [true; 2]
            && self
                .clicks
                .iter()
                .all(|c| c.since.is_none_or(|s| now - s < TOGETHER))
        {
            self.both = true;
        }
        if self.both {
            self.both = down != [false; 2];
            self.clicks = Default::default();
            return 0;
        }
        let mut out = 0;
        for (i, click) in self.clicks.iter_mut().enumerate() {
            out |= u8::from(click.step(now, down[i])) << i;
        }
        out
    }

    fn menu(
        &mut self,
        now: Instant,
        (down, taken): (bool, bool),
        [panel, click]: [bool; 2],
        stick: &mut [f32; 2],
    ) -> u16 {
        let mut out = 0;
        if down {
            let menu = self.menu.get_or_insert(Menu {
                since: now,
                used: false,
            });
            let [x, y] = std::mem::take(stick);
            if panel {
                menu.used = true;
            } else if click {
                menu.used = true;
                out = self.keys.menu_and_stick;
            } else if x.abs().max(y.abs()) > DIRECTION {
                menu.used = true;
                out = match (x.abs() > y.abs(), x > 0.0, y > 0.0) {
                    (true, true, _) => button::RIGHT,
                    (true, false, _) => button::LEFT,
                    (false, _, true) => button::UP,
                    (false, _, false) => button::DOWN,
                };
            }
            menu.used |= taken;
        } else if let Some(menu) = self.menu.take()
            && !menu.used
            && !taken
        {
            // Só ao soltar se sabe: mais um pouco, e o aperto seria do ModBridge.
            let long = now - menu.since >= HOLD;
            let bit = if long { button::BACK } else { button::START };
            self.press = Some((bit, now + PRESS));
        }
        self.press = self.press.filter(|&(_, until)| now < until);
        out | self.press.map_or(0, |(bit, _)| bit)
    }
}

/// Junta o controle de verdade com o do headset: botões dos dois, e o eixo que estiver mais longe do centro.
pub fn merge(real: Gamepad, vr: Gamepad) -> Gamepad {
    let far = |s: [i16; 2]| s.map(|v| i64::from(v).pow(2)).iter().sum::<i64>();
    let stick = |a, b| if far(b) > far(a) { b } else { a };
    Gamepad {
        buttons: real.buttons | vr.buttons,
        left_trigger: real.left_trigger.max(vr.left_trigger),
        right_trigger: real.right_trigger.max(vr.right_trigger),
        left: stick(real.left, vr.left),
        right: stick(real.right, vr.right),
    }
}

fn finite(v: f32) -> f32 {
    if v.is_finite() {
        v.clamp(-1.0, 1.0)
    } else {
        0.0
    }
}

fn axis(v: f32) -> i16 {
    (v * 32767.0) as i16
}

fn trigger(v: f32) -> u8 {
    (v * 255.0) as u8 // conversão que já limita e zera NaN
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_shot_comes_out_at_once_or_not_at_all() {
        let (mut raise, begin) = (Raise::new(), Instant::now());
        let mut at = |ms, trigger, up| {
            let mut pad = Gamepad {
                right_trigger: trigger,
                ..Gamepad::default()
            };
            let lost = raise.step(begin + Duration::from_millis(ms), &mut pad, up);
            (pad.left_trigger, pad.right_trigger, lost.is_some())
        };
        // Já erguida: o tiro sai no mesmo quadro.
        assert_eq!(at(0, 255, true), (255, 255, false));
        assert_eq!(at(500, 255, true).1, 255, "segurar continua atirando");
        assert_eq!(at(600, 0, true).1, 0);
        assert_eq!(at(1600, 0, true), (0, 0, false));
        // Subindo: o tiro espera um pouco, também o de um toque já solto.
        assert_eq!(at(2000, 255, false), (255, 0, false));
        assert_eq!(at(2100, 0, false), (255, 0, false));
        assert_eq!(at(2130, 0, true).1, 255);
        assert_eq!([at(2230, 0, true).1, at(2250, 0, true).1], [255, 0]);
        // Demorou: não sai mais, nem com o dedo no gatilho, até ele apertar de novo.
        assert_eq!(at(5000, 255, false), (255, 0, false));
        assert_eq!(at(5460, 255, false), (255, 0, true));
        assert_eq!(at(5470, 255, true), (255, 0, false));
        assert_eq!(at(5480, 0, true).1, 0);
        assert_eq!(at(5500, 255, true).1, 255);
    }

    const KEYS: Keys = Keys {
        both_sticks: button::LB | button::RB,
        menu_and_stick: button::L3 | button::R3,
        uses: [button::X, button::Y],
        stick_picks: button::Y,
    };

    struct Hands {
        mapper: Mapper,
        requests: Requests,
        head: Pose,
        now: Instant,
        input: InputState,
    }

    impl Hands {
        fn new() -> Self {
            Self {
                mapper: Mapper::new(KEYS),
                requests: Requests::new(),
                head: Pose::IDENTITY,
                now: Instant::now(),
                input: InputState::default(),
            }
        }

        /// Avança `ms`, a 100 Hz, e devolve todos os botões vistos e o último controle.
        fn run(&mut self, ms: u64) -> (u16, Gamepad) {
            let (mut seen, mut last) = (0, Gamepad::default());
            for _ in 0..(ms / 10).max(1) {
                last = self
                    .mapper
                    .step(self.now, Some(self.head), &self.input, &self.requests);
                seen |= last.buttons;
                self.now += Duration::from_millis(10);
            }
            (seen, last)
        }
    }

    impl Hands {
        fn hand(&mut self, h: usize, at: [f32; 3]) {
            let pose = Pose::new(Vec3::new(at[0], at[1], at[2]), Quat::IDENTITY);
            self.input.hands[h].grip = Some(mb_vr::runtime::Grip {
                pose,
                velocity: None,
                angular_velocity: None,
            });
        }

        /// As duas mãos no volante, virado `turn` radianos para a direita.
        fn wheel(&mut self, turn: f32) {
            let facing = Quat::from_yaw(self.head.rotation.heading());
            for (h, side) in [(0, -1.0), (1, 1.0)] {
                let (sin, cos) = turn.sin_cos();
                let (x, y) = (0.18 * side * cos, -0.18 * side * sin);
                let local = Vec3::new(x, -0.38 + y * 0.906, -0.48 - y * 0.423);
                let p = self.head.position + facing.rotate(local);
                self.hand(h, [p.x, p.y, p.z]);
            }
        }

        fn squeeze(&mut self, on: bool) {
            for hand in &mut self.input.hands {
                hand.squeeze = f32::from(u8::from(on));
            }
        }
    }

    #[test]
    fn the_wheel_replaces_only_the_side_axis_of_the_left_stick() {
        // Quem dirige pode estar sentado virado para qualquer lado da sala.
        for yaw in [0.0, 2.0] {
            let mut h = Hands::new();
            h.head = Pose::new(Vec3::new(0.5, -0.4, 0.3), Quat::from_yaw(yaw));
            h.requests.drive(Some(Kind::Wheel));
            h.input.hands[0].stick = [-1.0, 0.5];
            h.input.hands[1].trigger = 1.0;
            h.wheel(0.0);
            assert_eq!(h.run(50).1.left, [-32767, 16383], "solto, vale o analógico");
            h.squeeze(true);
            let (seen, pad) = h.run(50);
            assert_eq!((seen, pad.left, pad.right_trigger), (0, [0, 16383], 255));
            assert_eq!(
                (h.mapper.taken(), h.mapper.steering()),
                ([true; 2], [true; 2])
            );
            for i in 1..=10 {
                h.wheel(i as f32 * 0.096);
                h.run(10);
            }
            let x = f32::from(h.run(10).1.left[0]) / 32767.0;
            assert!(
                (0.4..0.6).contains(&x),
                "{yaw}: meio caminho para a direita, {x}"
            );
            h.squeeze(false);
            assert_eq!(h.run(600).1.left, [-32767, 16383]);
        }
    }

    #[test]
    fn looking_aside_or_losing_sight_does_not_steer() {
        let mut h = Hands::new();
        h.requests.drive(Some(Kind::Wheel));
        h.wheel(0.0);
        h.squeeze(true);
        h.run(50);
        h.head.rotation = Quat::from_yaw(1.2);
        assert_eq!(h.run(2000).1.left, [0, 0]);
        let seen = h.input;
        for hand in &mut h.input.hands {
            hand.grip = None;
        }
        h.run(100);
        assert_eq!(h.mapper.steering(), [true; 2]);
        h.input = seen;
        h.run(20);
        assert_eq!(h.mapper.driver.as_ref().unwrap().wheel.holding(), [true; 2]);
        // Sumiu de vez: solta, e o resto do aperto não vira LB nem RB.
        for hand in &mut h.input.hands {
            hand.grip = None;
        }
        assert_eq!(h.run(1000).0, 0);
        assert_eq!(
            h.mapper.driver.as_ref().unwrap().wheel.holding(),
            [false; 2]
        );
    }

    #[test]
    fn only_a_new_squeeze_on_the_wheel_takes_it() {
        let mut h = Hands::new();
        h.wheel(0.0);
        h.squeeze(true);
        assert_eq!(h.run(20).0, button::LB | button::RB);
        h.requests.drive(Some(Kind::Wheel));
        assert_eq!(
            h.run(100).1.buttons,
            button::LB | button::RB,
            "já era do jogo"
        );
        h.squeeze(false);
        h.run(20);
        // Longe do volante, os laterais continuam do jogo.
        h.hand(1, [0.9, 0.3, 0.2]);
        h.squeeze(true);
        assert_eq!(h.run(50).1.buttons, button::RB);
        assert_eq!(h.mapper.steering(), [true, false]);
        h.requests.clear();
        h.run(10);
        assert!(h.mapper.driver.is_none(), "desligado, não dirige");
        assert_eq!(
            h.run(100).0,
            button::RB,
            "o aperto que era do volante só acaba ao abrir a mão"
        );
    }

    #[test]
    fn a_trigger_claimed_as_it_starts_is_hidden_until_released() {
        let requests = Requests::new();
        let mut pulls = Pulls::new();
        // Os dois gatilhos, como o resto do código os vê.
        let mut see = |left: f32, right: f32, claim: Option<[bool; 2]>| {
            if let Some(c) = claim {
                requests.claim_triggers(c);
            }
            let mut input = InputState::default();
            (input.hands[0].trigger, input.hands[1].trigger) = (left, right);
            pulls.step(&mut input, &requests);
            input.hands.map(|h| h.trigger)
        };
        assert_eq!(see(1.0, 0.0, None), [1.0, 0.0], "falso por padrão");
        // O da esquerda já vinha; o da direita começa pedido.
        assert_eq!(see(1.0, 0.04, Some([true; 2])), [1.0, 0.0]);
        assert_eq!(see(0.9, 0.3, None), [0.9, 0.0]);
        // O pedido acaba no meio do aperto.
        assert_eq!(see(0.9, 1.0, Some([false; 2])), [0.9, 0.0]);
        assert_eq!(see(0.9, 0.1, None), [0.9, 0.0]);
        assert_eq!(see(0.0, 0.0, None), [0.0, 0.0]);
        assert_eq!(see(0.5, 1.0, None), [0.5, 1.0], "aperto novo");
        // Desligar o VR no meio.
        see(0.0, 0.0, Some([true; 2]));
        assert_eq!(see(1.0, 1.0, None), [0.0; 2]);
        requests.clear();
        assert_eq!(requests.triggers.load(Relaxed), 0);
    }

    #[test]
    fn a_closed_hand_is_a_button_only_in_a_menu() {
        let both = button::LB | button::RB;
        let mut h = Hands::new();
        h.squeeze(true);
        assert_eq!(h.run(300).0, both, "num menu");
        // O menu fechou com as mãos fechadas.
        h.mapper.playing = true;
        assert_eq!(h.run(500).0, 0);
        h.squeeze(false);
        h.run(50);
        h.squeeze(true);
        assert_eq!(h.run(3000).0, 0, "jogando");
        // A câmera engasgou, ou o menu abriu: o mesmo aperto nunca vira botão.
        h.mapper.playing = false;
        assert_eq!(h.run(1000).0, 0);
        h.squeeze(false);
        h.run(50);
        h.squeeze(true);
        assert_eq!(h.run(100).0, both, "aperto novo, no menu");

        // Um engasgo curto, com a mão fechando bem nele.
        let mut h = Hands::new();
        h.mapper.playing = true;
        h.run(100);
        h.mapper.playing = false;
        h.squeeze(true);
        assert_eq!(h.run(200).0, 0);
        // Pedido de verdade: os dois analógicos.
        let mut h = Hands::new();
        h.mapper.playing = true;
        for hand in &mut h.input.hands {
            hand.stick_click = true;
        }
        assert_eq!(h.run(100).0, both);
    }

    #[test]
    fn a_handlebar_steers_by_pushing_one_side() {
        let mut h = Hands::new();
        h.requests.drive(Some(Kind::Handlebar));
        h.hand(0, [-0.35, -0.38, -0.48]);
        h.hand(1, [0.35, -0.38, -0.48]);
        h.squeeze(true);
        assert_eq!(h.run(50).1.left, [0, 0]);
        h.hand(0, [-0.35, -0.38, -0.60]);
        h.hand(1, [0.35, -0.38, -0.36]);
        assert!(h.run(50).1.left[0] > 10000, "esquerda à frente = direita");
    }

    #[test]
    fn a_claimed_hand_is_not_a_shoulder_button() {
        let mut h = Hands::new();
        h.requests.claim([false, true]);
        h.input.hands[0].squeeze = 1.0;
        h.input.hands[1].squeeze = 1.0;
        assert_eq!(h.run(50).0, button::LB, "a outra mão continua normal");
        assert_eq!(h.mapper.taken(), [false, true]);
        // O pedido acabou com a mão ainda fechada: o resto do aperto não vira granada.
        h.requests.claim([false; 2]);
        assert_eq!(h.run(50).0, button::LB);
        h.input.hands[1].squeeze = 0.0;
        h.run(20);
        h.input.hands[1].squeeze = 1.0;
        assert_eq!(h.run(20).1.buttons, button::LB | button::RB);
        assert_eq!(h.mapper.taken(), [false; 2]);
    }

    #[test]
    fn a_claim_does_not_cut_a_press_already_going() {
        let mut h = Hands::new();
        h.input.hands[1].squeeze = 1.0;
        assert_eq!(h.run(20).0, button::RB);
        h.requests.claim([true, true]);
        assert_eq!(h.run(300).1.buttons, button::RB);
        h.input.hands[1].squeeze = 0.0;
        assert_eq!(h.run(20).1.buttons, 0);
        h.input.hands[1].squeeze = 1.0;
        assert_eq!(h.run(50).0, 0);
    }

    #[test]
    fn use_is_a_short_press_and_two_are_two() {
        let mut h = Hands::new();
        h.requests.use_now();
        h.requests.use_now();
        let on: Vec<_> = (0..60).map(|_| h.run(10).0 == button::X).collect();
        let presses = usize::from(on[0]) + on.windows(2).filter(|w| !w[0] && w[1]).count();
        assert_eq!(
            (presses, on.iter().filter(|x| **x).count()),
            (2, 24),
            "{on:?}"
        );
        assert!(!on[12..20].contains(&true), "solto entre os dois");
        // Muitos pedidos não viram uma fila sem fim, e os velhos podem ser esquecidos.
        (0..100).for_each(|_| h.requests.use_now());
        assert_eq!(h.run(5000).1.buttons, 0);
        h.requests.use_now();
        h.requests.clear();
        assert_eq!(h.run(300).0, 0);
    }

    #[test]
    fn a_long_use_holds_the_button_asked_for() {
        let mut h = Hands::new();
        h.requests.press_use(true, Duration::from_millis(600));
        h.requests.use_now();
        let seen: Vec<_> = (0..120).map(|_| (h.run(10).0, h.mapper.asked())).collect();
        assert!(seen.iter().all(|(pad, asked)| pad == asked));
        let count = |bit| seen.iter().filter(|(pad, _)| *pad == bit).count();
        assert_eq!((count(button::Y), count(button::X)), (60, 12));
        let first = seen.iter().position(|(pad, _)| *pad == button::X);
        assert_eq!(first, Some(68), "o segundo espera o primeiro soltar");
        // Curto demais o jogo não veria; longo demais é engano.
        h.requests.press_use(false, Duration::ZERO);
        h.requests.press_use(false, Duration::MAX);
        let held = (0..700).filter(|_| h.run(10).0 == button::X).count();
        assert_eq!(held, 12 + 500);
    }

    #[test]
    fn a_choice_comes_out_with_the_hands_busy() {
        let mut h = Hands::new();
        h.requests.claim([true, true]);
        h.input.hands[0].squeeze = 1.0;
        h.input.hands[1].squeeze = 1.0;
        h.run(50);
        h.requests.choose(true);
        assert_eq!(h.run(100).0, button::DOWN);
    }

    #[test]
    fn left_handed_swaps_the_controllers_but_not_the_menu() {
        let mut h = Hands::new();
        h.mapper.left_handed = true;
        let [left, right] = &mut h.input.hands;
        (left.trigger, left.squeeze, left.stick) = (1.0, 1.0, [1.0, 0.0]);
        (right.primary, right.stick) = (true, [0.0, 1.0]);
        let (buttons, pad) = h.run(10);
        assert_eq!(buttons, button::RB | button::X);
        assert_eq!((pad.left_trigger, pad.right_trigger), (0, 255));
        assert_eq!((pad.left, pad.right), ([0, i16::MAX], [i16::MAX, 0]));
        h.input = InputState::default();
        h.input.hands[0].menu = true;
        h.run(100);
        h.input.hands[0].menu = false;
        assert_eq!(h.run(10).0, button::START);
    }

    #[test]
    fn one_push_is_one_step() {
        let mut snap = Snap::new(KEYS);
        let mut push = |x: f32, buttons: u16| {
            let mut pad = Gamepad {
                buttons,
                right: [axis(x), 0],
                ..Gamepad::default()
            };
            (snap.step(&mut pad), pad.right[0] != 0)
        };
        assert_eq!(push(1.0, 0), (0, false), "já estava empurrado ao ligar");
        for (x, turn) in [
            (0.0, 0),
            (0.5, 0),
            (0.9, 1),
            (1.0, 0),
            (0.5, 0),
            (0.9, 0),
            (0.1, 0),
            (-1.0, -1),
            (1.0, 0),
        ] {
            assert_eq!(push(x, 0), (turn, false), "{x}");
        }
        push(0.0, 0);
        assert_eq!(push(1.0, button::Y), (0, true), "roda de armas");
        assert_eq!(push(1.0, 0).0, 0);
    }

    #[test]
    fn choices_come_out_in_order_with_a_gap() {
        let mut h = Hands::new();
        for down in [true, true, false, true, false, false] {
            h.requests.choose(down);
        }
        let seen: Vec<_> = (0..100).map(|_| h.run(10).0).collect();
        let mut presses: Vec<(u16, usize)> = Vec::new();
        for (i, &b) in seen.iter().enumerate() {
            if b != 0 && (i == 0 || seen[i - 1] == 0) {
                presses.push((b, 0));
            }
            if b != 0 {
                presses.last_mut().unwrap().1 += 1;
            }
        }
        let (up, down) = ((button::UP, 7), (button::DOWN, 7));
        assert_eq!(presses, [down, down, up, down], "só as 4 primeiras");
        h.requests.choose(true);
        h.requests.forget_presses();
        assert_eq!(h.run(300).0, 0);
    }

    #[test]
    fn plain_buttons_sticks_and_triggers() {
        let mut h = Hands::new();
        assert_eq!(h.run(50), (0, Gamepad::default()));
        let [left, right] = &mut h.input.hands;
        (left.primary, left.secondary, left.trigger) = (true, true, 1.0);
        (right.primary, right.secondary, right.trigger) = (true, true, 0.5);
        (left.stick, right.stick) = ([0.0, 1.0], [-1.0, 0.3]);
        let (_, pad) = h.run(10);
        assert_eq!(pad.buttons, button::A | button::B | button::X | button::Y);
        assert_eq!((pad.left_trigger, pad.right_trigger), (255, 127));
        assert_eq!((pad.left, pad.right), ([0, 32767], [-32767, 0]));
        h.input.hands[1].stick = [f32::NAN, 7.0];
        h.input.hands[1].trigger = f32::NAN;
        let (_, pad) = h.run(10);
        assert_eq!((pad.right, pad.right_trigger), ([0, 32767], 0));
    }

    #[test]
    fn a_squeeze_does_not_flicker() {
        let mut h = Hands::new();
        for (squeeze, on) in [(0.5, false), (0.7, true), (0.5, true), (0.3, false)] {
            h.input.hands[0].squeeze = squeeze;
            assert_eq!(h.run(10).0 == button::LB, on, "{squeeze}");
        }
    }

    #[test]
    fn menu_tap_hold_and_directions() {
        let mut h = Hands::new();
        h.input.hands[0].menu = true;
        assert_eq!(h.run(100).0, 0);
        h.input.hands[0].menu = false;
        assert_eq!(h.run(50).0, button::START);
        h.run(100);
        assert_eq!(h.run(50).0, 0);

        h.input.hands[0].menu = true;
        assert_eq!(
            h.run(800).0,
            0,
            "segurado, ainda pode virar o menu do ModBridge"
        );
        h.input.hands[0].menu = false;
        assert_eq!(h.run(300).0, button::BACK);
        assert_eq!(h.run(300).0, 0);

        h.input.hands[0].menu = true;
        for (stick, bit) in [
            ([0.0, 0.9], button::UP),
            ([0.1, -0.9], button::DOWN),
            ([-0.9, 0.2], button::LEFT),
            ([0.9, 0.2], button::RIGHT),
        ] {
            h.input.hands[0].stick = stick;
            let (seen, pad) = h.run(200);
            assert_eq!((seen, pad.left), (bit, [0, 0]));
        }
        h.input.hands[0].stick = [0.0; 2];
        h.input.hands[0].menu = false;
        assert_eq!(h.run(800).0, 0, "usar o direcional não abre o menu");

        h.input.hands[0].menu = true;
        h.run(100);
        h.input.hands[1].stick_click = true;
        assert_eq!(h.run(200).0, button::L3 | button::R3, "modo foto");
        h.input.hands[1].stick_click = false;
        h.run(200);
        h.input.hands[0].menu = false;
        assert_eq!(h.run(800).0, 0);

        // A combinação do painel do ModBridge não chega ao jogo.
        h.input.hands[0].menu = true;
        h.input.hands[0].stick_click = true;
        assert_eq!(h.run(300).0, 0);
        (h.input.hands[0].menu, h.input.hands[0].stick_click) = (false, false);
        assert_eq!(h.run(800).0, 0);
    }

    /// O aperto que abriu o menu do ModBridge não é Start nem Back, dure quanto durar para quem lê aqui.
    #[test]
    fn a_press_taken_by_the_mod_menu_is_nothing_for_the_game() {
        for left_handed in [false, true] {
            for ms in [100, 700, 990, 1500] {
                let mut h = Hands::new();
                h.mapper.left_handed = left_handed;
                h.input.hands[0].menu = true;
                assert_eq!(h.run(ms).0, 0);
                // O jogo lê de vez em quando: pode só ver isto com o botão já solto.
                for hand in &mut h.input.hands {
                    (hand.menu, hand.menu_taken) = (false, true);
                }
                assert_eq!(h.run(500).0, 0, "{ms} ms");
                // O aperto seguinte vale de novo.
                for hand in &mut h.input.hands {
                    hand.menu_taken = false;
                }
                h.input.hands[0].menu = true;
                h.run(700);
                h.input.hands[0].menu = false;
                assert_eq!(h.run(500).0, button::BACK);
            }
        }
    }

    /// O aperto espera o outro analógico por 80 ms. Sem isto, um clique de 90 ms chegava ao jogo com 10 e se perdia.
    #[test]
    fn a_click_of_any_length_lasts_enough_for_the_game_to_see() {
        for held in [20, 70, 80, 90, 100, 130, 170, 400] {
            let mut h = Hands::new();
            let mut on = 0;
            for t in 0..80 {
                h.input.hands[1].stick_click = t * 10 < held;
                on += 10 * u32::from(h.run(10).0 == button::R3);
            }
            assert!(on >= 100, "{held} ms viraram {on}");
            assert!(on <= 100.max(held), "{held} ms viraram {on}");
        }
    }

    #[test]
    fn both_sticks_together_are_the_implant() {
        let mut h = Hands::new();
        h.input.hands[0].stick_click = true;
        h.run(40);
        h.input.hands[1].stick_click = true;
        assert_eq!(h.run(300).0, button::LB | button::RB);
        h.input.hands[0].stick_click = false;
        h.run(100);
        h.input.hands[1].stick_click = false;
        h.run(10);
        assert_eq!(h.run(300).0, 0);
        // Um de cada vez continua sendo o botão dele, mesmo num toque rápido.
        h.input.hands[1].stick_click = true;
        assert_eq!(h.run(20).0, 0);
        h.input.hands[1].stick_click = false;
        assert_eq!(h.run(50).0, button::R3);
        h.run(200);
        h.input.hands[0].stick_click = true;
        assert_eq!(h.run(300).0, button::L3);
        // Com um já valendo, o segundo não vira o implante.
        h.input.hands[1].stick_click = true;
        assert_eq!(h.run(300).0, button::L3 | button::R3);
    }

    #[test]
    fn a_real_pad_keeps_working() {
        let real = Gamepad {
            buttons: button::A,
            left_trigger: 200,
            left: [i16::MIN, 0],
            ..Default::default()
        };
        assert_eq!(merge(real, Gamepad::default()), real);
        let vr = Gamepad {
            buttons: button::B,
            left_trigger: 10,
            right_trigger: 90,
            left: [100, 100],
            right: [5, 5],
        };
        let both = merge(real, vr);
        assert_eq!(both.buttons, button::A | button::B);
        assert_eq!((both.left_trigger, both.right_trigger), (200, 90));
        assert_eq!((both.left, both.right), (real.left, vr.right));
    }

    #[test]
    fn shaking_fast_presses_many_times() {
        let start = Instant::now();
        let mut mash = Mash::new();
        let (mut presses, mut was) = (0, false);
        // Um segundo a 60 leituras, sacudindo a cada 70 ms: mais depressa do que um toque dura.
        for frame in 0..60u64 {
            let now = start + Duration::from_millis(frame * 1000 / 60);
            if frame.is_multiple_of(4) {
                mash.shake(now);
            }
            let is = mash.pressed(now);
            presses += u32::from(is && !was);
            was = is;
        }
        assert!((9..=11).contains(&presses), "{presses}");
        let later = start + Duration::from_secs(2);
        assert!(!mash.pressed(later), "parou de sacudir");
        mash.shake(later);
        assert!(mash.pressed(later), "o primeiro toque sai na hora");
    }
}
