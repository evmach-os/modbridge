//! O painel do ModBridge dentro do headset: o mesmo menu do monitor ([`mb_menu`]), com as mesmas linhas, pelos controles.
//!
//! - Menu segurado por [`OPEN`] e solto antes de [`LATE`]: abre ou fecha. Mais que isso é de quem liga o headset ao PC. Antes disso o botão é do jogo, e também se já serviu para outra coisa.
//! - Menu segurado + apertar o analógico da mão que não atira: abre ou fecha.
//! - A mesma combinação por [`LEAVE`]: sai do VR. Soltar antes cancela.
//! - No painel: o analógico escolhe, A confirma, B volta. Apontar e puxar o gatilho também vale.
//!
//! Aqui só se lê os controles e se diz onde a folha fica. Quem desenha é o `sheet.rs`, e quem põe no headset é a sessão.

use std::sync::Arc;
use std::time::{Duration, Instant};

use mb_menu::{Key, draw};
use mb_vr::InputState;
use mb_vr::math::{Pose, Quat, Vec3};

use crate::hotkeys::Command;

/// O botão de menu segurado sozinho por este tempo vibra; solto depois disso, abre ou fecha o painel.
pub const OPEN: Duration = Duration::from_secs(1);
/// Segurado por mais que isto, o aperto não é nosso: o Virtual Desktop abre o menu dele com o mesmo botão.
const LATE: Duration = Duration::from_secs(2);
/// Com o menu segurado, o analógico mais longe que isto é o direcional do jogo (`mb-vr-hands`, `pad`).
const DIRECTION: f32 = 0.5;
/// Dito uma vez, ao entrar no VR, depois de [`CALM`] sem outro recado.
const HINT: &str = "Segure o botão de menu até vibrar e solte para abrir o ModBridge";
const CALM: Duration = Duration::from_secs(1);
/// A combinação segurada por este tempo sai do VR.
pub const LEAVE: Duration = Duration::from_secs(2);
/// Solta antes disto, abre o painel. Entre um e outro a pessoa desistiu de sair.
const TAP: Duration = Duration::from_millis(600);
/// Com o analógico parado num lado, de quanto em quanto tempo a escolha anda.
const REPEAT: Duration = Duration::from_millis(280);
const STICK_ON: f32 = 0.6;
const STICK_OFF: f32 = 0.3;
const PULL_ON: f32 = 0.6;
const PULL_OFF: f32 = 0.3;

/// Altura do rodapé de uma pergunta.
pub const FOOT: u32 = 72;
/// Altura do miolo de uma pergunta.
pub const ASK: u32 = 190;
/// Em metros.
const WIDE: f32 = 0.95;
const AWAY: f32 = 1.25;
const BELOW: f32 = 0.06;

/// Uma pergunta com resposta na hora: A aceita, B recusa, e o silêncio aceita depois de `wait`.
#[derive(Clone)]
pub struct Offer {
    pub title: String,
    pub text: String,
    pub wait: Duration,
    /// Roda na thread de VR: rápido e sem espera.
    pub answer: Arc<dyn Fn(bool) + Send + Sync>,
}

/// O que desenhar. Só muda quando a folha precisa ser refeita.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum View {
    Menu(mb_menu::View),
    Ask {
        title: String,
        text: String,
        seconds: u32,
        /// O analógico da combinação que abre o painel.
        stick: &'static str,
    },
}

impl View {
    pub fn size(&self) -> (u32, u32) {
        match self {
            Self::Menu(view) => draw::size(view),
            Self::Ask { .. } => (draw::WIDTH, draw::HEAD + ASK + FOOT),
        }
    }

    /// Em metros.
    pub fn meters(&self) -> (f32, f32) {
        let (w, h) = self.size();
        (WIDE, WIDE * h as f32 / w as f32)
    }
}

#[derive(Debug, Clone, Copy)]
struct Hold {
    since: Instant,
    /// Já saiu do VR.
    left: bool,
}

/// O botão de menu apertado.
#[derive(Debug, Clone, Copy)]
struct Press {
    since: Instant,
    /// Já serviu para alguma coisa.
    used: bool,
    /// Já passou de [`OPEN`]: falta soltar.
    ready: bool,
}

/// O que o menu, sozinho, fez nesta leitura.
#[derive(Debug, Clone, Copy, PartialEq)]
enum Alone {
    Nothing,
    /// Pode soltar.
    Ready,
    Toggle,
}

/// O que a combinação fez nesta leitura.
#[derive(Debug, Clone, Copy, PartialEq)]
enum Combo {
    Nothing,
    /// Quanto falta para sair, de 0 a 1.
    Holding(f32),
    Toggle,
    Leave,
}

/// O que fazer depois de uma leitura.
#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct Out {
    pub command: Option<Command>,
    pub answer: Option<bool>,
    /// Força da vibração, nas duas mãos.
    pub rumble: f32,
}

#[derive(Default)]
pub struct Panel {
    /// Onde a folha está, no espaço da sessão.
    place: Option<Pose>,
    combo: Option<Hold>,
    menu: Option<Press>,
    /// O aperto do menu, ou o último, não é do jogo.
    taken: bool,
    /// Falta dizer [`HINT`].
    pub hint: bool,
    /// Desde quando nada nosso aparece para quem já vê a imagem: um recado por vez.
    free: Option<Instant>,
    /// Até tudo ser solto, o jogo não vê os botões: o A que confirmou aqui não pula lá.
    releasing: bool,
    /// Desde quando a pergunta aparece.
    asking: Option<Instant>,
    /// Quando a escolha andou pela última vez, com o analógico ainda no lado.
    moved: Option<Instant>,
    confirm: bool,
    back: bool,
    pulled: [bool; 2],
    pointed: Option<usize>,
}

impl Panel {
    /// Uma leitura dos controles, no espaço da sessão. Tira de `input` o que não é do jogo.
    ///
    /// `other`: a mão que não atira (0 = esquerda), a do analógico da combinação. `seen`: a pessoa está vendo.
    pub fn step(
        &mut self,
        now: Instant,
        input: &mut InputState,
        head: Option<Pose>,
        other: usize,
        offer: Option<&Offer>,
        seen: bool,
    ) -> Out {
        let mut out = Out::default();
        let read = *input;
        match self.combo(now, &read, other) {
            Combo::Nothing => {}
            Combo::Holding(part) => out.rumble = 0.15 + 0.65 * part,
            Combo::Toggle => {
                self.place = None;
                mb_menu::toggle_by_hand();
            }
            Combo::Leave => {
                mb_menu::close();
                out.command = Some(Command::Leave);
                out.rumble = 1.0;
            }
        }
        match self.held(now, &read, other) {
            Alone::Nothing => {}
            Alone::Ready => (self.releasing, out.rumble) = (true, 0.6),
            Alone::Toggle => {
                (self.place, self.pointed, self.releasing) = (None, None, true);
                mb_menu::toggle_by_hand();
            }
        }
        // O painel que a pessoa abriu vem antes da pergunta, que espera por ele.
        let open = mb_menu::is_open();
        let ask = offer.filter(|_| !open);
        if self.hint {
            let free = seen && ask.is_none() && mb_menu::in_headset().is_none();
            self.free = free.then(|| self.free.unwrap_or(now));
            if self.free.is_some_and(|t| now - t >= CALM) {
                self.hint = false;
                mb_menu::note(HINT);
            }
        }
        if ask.is_none() && mb_menu::in_headset().is_none() {
            self.place = None;
        } else if self.place.is_none() {
            self.place = head.map(in_front);
        }
        let keys = &read.hands[1 - other];
        let confirm = !std::mem::replace(&mut self.confirm, keys.primary) && keys.primary;
        let back = !std::mem::replace(&mut self.back, keys.secondary) && keys.secondary;
        let shot = self.shots(&read);
        let busy = self.combo.is_some() || self.releasing;
        if let Some(offer) = ask {
            if seen {
                let since = *self.asking.get_or_insert(now);
                let late = now - since >= offer.wait;
                if !busy && back {
                    out.answer = Some(false);
                } else if !busy && confirm || late {
                    out.answer = Some(true);
                }
            }
        } else {
            self.asking = None;
        }
        if out.answer.is_some() {
            (self.asking, self.place, self.releasing) = (None, None, true);
        }
        if open && !busy {
            let pointed = self.aimed(&read);
            let moved = pointed != self.pointed;
            self.pointed = pointed;
            match pointed {
                Some(row) if moved => mb_menu::point(row),
                _ => self.walk(now, &read),
            }
            if back || confirm || (shot && pointed.is_some()) {
                (self.releasing, self.pointed) = (true, None);
                mb_menu::press(if back { Key::Back } else { Key::Enter });
            }
        }
        self.hide(input, other, open || ask.is_some());
        out
    }

    /// O que está à vista. `other`: como em [`Panel::step`].
    pub fn view(&self, now: Instant, other: usize, offer: Option<&Offer>) -> Option<(View, Pose)> {
        let place = self.place?;
        let ask = |offer: &Offer| {
            let gone = self.asking.map_or(Duration::ZERO, |t| now - t);
            View::Ask {
                title: offer.title.clone(),
                text: offer.text.clone(),
                seconds: offer.wait.saturating_sub(gone).as_secs_f32().ceil() as u32,
                stick: ["esquerdo", "direito"][other],
            }
        };
        let menu = mb_menu::in_headset();
        let asks = offer.filter(|_| !mb_menu::is_open()).map(ask);
        Some((asks.or(menu.map(View::Menu))?, place))
    }

    fn combo(&mut self, now: Instant, input: &InputState, other: usize) -> Combo {
        let down = input.hands.iter().any(|h| h.menu) && input.hands[other].stick_click;
        match (&mut self.combo, down) {
            (None, true) if !self.releasing => {
                self.combo = Some(Hold {
                    since: now,
                    left: false,
                });
                Combo::Nothing
            }
            (Some(hold), true) => {
                let part = (now - hold.since).as_secs_f32() / LEAVE.as_secs_f32();
                if hold.left {
                    Combo::Nothing
                } else if part >= 1.0 {
                    hold.left = true;
                    Combo::Leave
                } else if now - hold.since >= TAP {
                    Combo::Holding(part)
                } else {
                    Combo::Nothing
                }
            }
            (Some(hold), false) => {
                let tap = !hold.left && now - hold.since < TAP;
                self.combo = None;
                self.releasing = true;
                if tap { Combo::Toggle } else { Combo::Nothing }
            }
            (None, _) => Combo::Nothing,
        }
    }

    /// O menu, sozinho: completou [`OPEN`], ou foi solto depois disso e a tempo.
    fn held(&mut self, now: Instant, input: &InputState, other: usize) -> Alone {
        if !input.hands.iter().any(|h| h.menu) {
            let ours = |p: &Press| p.ready && !p.used && now - p.since < LATE;
            return match self.menu.take().filter(ours) {
                Some(_) => Alone::Toggle,
                None => Alone::Nothing,
            };
        }
        let busy = self.combo.is_some()
            || input.hands.iter().any(|h| h.stick_click)
            || input.hands[other].stick.iter().any(|v| v.abs() > DIRECTION);
        let fresh = self.menu.is_none();
        let press = self.menu.get_or_insert(Press {
            since: now,
            used: false,
            ready: false,
        });
        if fresh {
            self.taken = false;
        }
        // Pronto, somos nós que escondemos os botões até soltar.
        press.used |= busy || self.releasing && !press.ready;
        if press.used || press.ready || now - press.since < OPEN {
            return Alone::Nothing;
        }
        press.ready = true;
        Alone::Ready
    }

    /// Algum gatilho acabou de ser puxado.
    fn shots(&mut self, input: &InputState) -> bool {
        let mut any = false;
        for (was, hand) in self.pulled.iter_mut().zip(&input.hands) {
            let on = hand.trigger > if *was { PULL_OFF } else { PULL_ON };
            any |= on && !*was;
            *was = on;
        }
        any
    }

    /// A linha para onde um dos controles aponta.
    fn aimed(&self, input: &InputState) -> Option<usize> {
        let place = self.place?.inverse();
        let view = mb_menu::in_headset()?;
        let mb_menu::View::Rows { rows, .. } = &view else {
            return None;
        };
        let (width, height) = draw::size(&view);
        let scale = width as f32 / WIDE;
        input.hands.iter().rev().find_map(|hand| {
            let aim = hand.aim?;
            let from = place.transform_point(aim.position);
            let to = place.transform_point(aim.transform_point(Vec3::FORWARD));
            let step = to - from;
            // Só de frente: a folha fica em z = 0, virada para +z.
            if from.z <= 0.0 || step.z >= -1e-3 {
                return None;
            }
            let at = from + step * (from.z / -step.z);
            let x = at.x * scale + width as f32 / 2.0;
            let y = height as f32 / 2.0 - at.y * scale - draw::HEAD as f32;
            let inside = (0.0..width as f32).contains(&x) && y >= 0.0;
            Some((y / draw::ROW as f32) as usize).filter(|row| inside && *row < rows.len())
        })
    }

    /// O analógico de qualquer mão anda pelas linhas e, de lado, muda a escolha.
    fn walk(&mut self, now: Instant, input: &InputState) {
        let far = |a: f32, b: f32| if a.abs() > b.abs() { a } else { b };
        let [a, b] = input.hands.map(|h| h.stick);
        let [x, y] = [far(a[0], b[0]), far(a[1], b[1])];
        let most = far(x, y);
        let limit = if self.moved.is_some() {
            STICK_OFF
        } else {
            STICK_ON
        };
        if most.is_nan() || most.abs() < limit {
            self.moved = None;
        } else if self.moved.is_none_or(|t| now - t >= REPEAT) {
            self.moved = Some(now);
            mb_menu::press(match (x.abs() > y.abs(), most > 0.0) {
                (false, true) => Key::Up,
                (false, false) => Key::Down,
                (true, true) => Key::Right,
                (true, false) => Key::Left,
            });
        }
    }

    /// O jogo só deixa de ver os botões. As mãos e o que elas seguram continuam: nada cai no chão.
    fn hide(&mut self, input: &mut InputState, other: usize, showing: bool) {
        let combo = self.combo.is_some();
        if self.releasing {
            self.releasing = input.hands.iter().any(|h| {
                h.menu
                    || h.stick_click
                    || h.primary
                    || h.secondary
                    || h.trigger > PULL_OFF
                    || h.stick.iter().any(|v| v.abs() > STICK_OFF)
            });
        }
        let hides = combo || self.releasing || showing;
        self.taken |= hides && input.hands.iter().any(|h| h.menu);
        for hand in &mut input.hands {
            hand.menu_taken = self.taken;
        }
        if !hides {
            return;
        }
        for (i, hand) in input.hands.iter_mut().enumerate() {
            hand.trigger = 0.0;
            hand.stick = [0.0; 2];
            (hand.primary, hand.secondary) = (false, false);
            // Durante a combinação o jogo ainda vê os dois, e sabe que o menu já serviu para alguma coisa.
            hand.menu &= combo;
            hand.stick_click &= combo && i == other;
        }
    }
}

/// Diante de quem olha, na altura dos olhos e sem inclinar.
fn in_front(head: Pose) -> Pose {
    let turn = Quat::from_yaw(head.rotation.heading());
    let to = turn.rotate(Vec3::new(0.0, -BELOW, -AWAY));
    Pose::new(head.position + to, turn)
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_menu::{Catalog, Event, settings};
    use std::sync::{Mutex, MutexGuard, PoisonError};

    /// O menu é um só no processo.
    static ONE: Mutex<()> = Mutex::new(());

    struct Test {
        panel: Panel,
        now: Instant,
        offer: Option<Offer>,
        /// A mão que não atira: 1 para canhotos.
        other: usize,
        /// O que o jogo viu por último.
        game: InputState,
        told: Arc<Mutex<Vec<Event>>>,
        file: std::path::PathBuf,
        _one: MutexGuard<'static, ()>,
    }

    impl Drop for Test {
        fn drop(&mut self) {
            mb_menu::close();
            let _ = std::fs::remove_file(&self.file);
        }
    }

    impl Test {
        fn new() -> Self {
            let one = ONE.lock().unwrap_or_else(PoisonError::into_inner);
            let file = std::env::temp_dir().join(format!("mb-panel-{}.toml", std::process::id()));
            let _ = std::fs::remove_file(&file);
            let told: Arc<Mutex<Vec<Event>>> = Arc::default();
            let to = told.clone();
            let catalog = Catalog {
                vr: true,
                headset: settings::headset(settings::Image {
                    dlss: true,
                    own: true,
                    ..Default::default()
                }),
                comfort: settings::comfort(false, None, "button"),
                ..Catalog::default()
            };
            mb_menu::setup_with_all(file.clone(), catalog, move |e| to.lock().unwrap().push(e));
            mb_menu::place(true, false, true);
            Self {
                panel: Panel::default(),
                now: Instant::now(),
                offer: None,
                other: 0,
                game: InputState::default(),
                told,
                file,
                _one: one,
            }
        }

        /// Segura `input` por `ms`, numa leitura a cada 10 ms. Junta tudo o que saiu.
        fn hold(&mut self, ms: u64, input: InputState) -> Vec<Out> {
            let mut all = Vec::new();
            for _ in 0..ms.div_ceil(10) {
                self.now += Duration::from_millis(10);
                self.game = input;
                let head = Some(Pose::default());
                let offer = self.offer.clone();
                let out = (self.panel).step(
                    self.now,
                    &mut self.game,
                    head,
                    self.other,
                    offer.as_ref(),
                    true,
                );
                if out != Out::default() {
                    all.push(out);
                }
            }
            all
        }

        fn tap(&mut self, input: InputState) {
            assert!(self.hold(50, input).is_empty());
            self.hold(50, InputState::default());
        }

        fn row(&self) -> Option<(String, String)> {
            match self.panel.view(self.now, 0, None)?.0 {
                View::Menu(mb_menu::View::Rows { rows, selected, .. }) => {
                    Some((rows[selected].label.clone(), rows[selected].value.clone()))
                }
                _ => None,
            }
        }

        fn selected(&self) -> String {
            self.row().map(|r| r.0).unwrap_or_default()
        }

        fn go(&mut self, label: &str) {
            for _ in 0..20 {
                if self.selected() == label {
                    return;
                }
                self.tap(down());
            }
            panic!("sem {label}");
        }
    }

    fn press(change: impl Fn(&mut [mb_vr::HandInput; 2])) -> InputState {
        let mut input = InputState::default();
        change(&mut input.hands);
        input
    }

    fn combo() -> InputState {
        press(|h| (h[0].menu, h[0].stick_click) = (true, true))
    }
    fn a() -> InputState {
        press(|h| h[1].primary = true)
    }
    fn b() -> InputState {
        press(|h| h[1].secondary = true)
    }
    fn down() -> InputState {
        press(|h| h[0].stick[1] = -1.0)
    }

    #[test]
    fn a_combinacao_abre_e_fecha_e_so_o_menu_nao() {
        let mut t = Test::new();
        t.hold(300, press(|h| h[0].menu = true));
        assert!(t.game.hands[0].menu && t.row().is_none());
        t.hold(50, InputState::default());
        t.hold(100, combo());
        assert!(t.game.hands[0].menu && t.game.hands[0].stick_click);
        assert_eq!(t.row(), None, "só ao soltar");
        t.hold(20, press(|h| h[0].menu = true));
        assert!(!t.game.hands[0].menu, "o menu do jogo não abre junto");
        assert_eq!(t.selected(), "Centralizar a vista");
        t.hold(50, InputState::default());
        t.tap(combo());
        assert_eq!(t.row(), None);
    }

    fn menu() -> InputState {
        press(|h| h[0].menu = true)
    }

    fn both_sides(test: impl Fn(&mut Test)) {
        for other in [0, 1] {
            let mut t = Test::new();
            t.other = other;
            test(&mut t);
        }
    }

    #[test]
    fn antes_de_um_segundo_o_menu_e_do_jogo() {
        both_sides(|t| {
            for ms in [100, 450, 700, 950] {
                assert!(t.hold(ms, menu()).is_empty());
                assert!(t.game.hands[0].menu, "{ms}");
                t.hold(50, InputState::default());
                assert!(!t.game.hands[0].menu_taken && t.row().is_none(), "{ms}");
            }
        });
    }

    #[test]
    fn segurar_um_segundo_abre_e_de_novo_fecha() {
        both_sides(|t| {
            t.hold(990, menu());
            let out = t.hold(900, menu());
            assert_eq!(out.len(), 1, "uma vibração só: {out:?}");
            assert!(out[0].rumble > 0.0 && out[0].command.is_none());
            assert_eq!(t.row(), None, "só ao soltar");
            let game = t.game.hands[0];
            assert!(!game.menu && game.menu_taken);
            t.hold(100, InputState::default());
            assert_eq!(t.selected(), "Centralizar a vista");
            assert!(t.game.hands[0].menu_taken, "vale até o próximo aperto");

            // Um toque com ele aberto não é do jogo, nem fecha.
            t.tap(menu());
            assert!(t.game.hands[0].menu_taken && t.row().is_some());
            let out = t.hold(1500, menu());
            assert_eq!(out.len(), 1);
            assert!(!t.game.hands[0].menu && t.game.hands[0].menu_taken);
            t.hold(100, InputState::default());
            assert_eq!(t.row(), None);
            assert!(t.game.hands[0].menu_taken);
            t.hold(20, menu());
            assert!(t.game.hands[0].menu && !t.game.hands[0].menu_taken);
        });
    }

    #[test]
    fn segurar_mais_e_do_virtual_desktop() {
        both_sides(|t| {
            t.hold(2500, menu());
            t.hold(100, InputState::default());
            assert_eq!(t.row(), None);
            assert!(t.game.hands[0].menu_taken, "nem do jogo");
        });
    }

    #[test]
    fn b_na_primeira_pagina_fecha_e_o_jogo_nao_ve() {
        both_sides(|t| {
            t.hold(1100, menu());
            t.hold(50, InputState::default());
            let b = press(|h| h[1 - t.other].secondary = true);
            t.hold(100, b);
            assert_eq!(t.row(), None);
            assert!(!t.game.hands[1 - t.other].secondary);
            // Ainda com o B apertado, segurar o menu não o abre de novo.
            let mut all = b;
            all.hands[0].menu = true;
            t.hold(1500, all);
            assert_eq!(t.row(), None);
        });
    }

    #[test]
    fn o_menu_que_ja_serviu_para_outra_coisa_nao_abre() {
        both_sides(|t| {
            let other = t.other;
            let direction = press(|h| (h[0].menu, h[other].stick) = (true, [0.0, 0.9]));
            let photo = press(|h| (h[0].menu, h[1 - other].stick_click) = (true, true));
            for used in [direction, photo] {
                t.hold(300, menu());
                t.hold(100, used);
                assert!(t.hold(2500, menu()).is_empty());
                assert!(t.game.hands[0].menu && t.row().is_none());
                t.hold(50, InputState::default());
            }
            // Começou a combinação de sair e desistiu, com o menu ainda apertado.
            let combo = press(|h| (h[0].menu, h[other].stick_click) = (true, true));
            t.hold(300, menu());
            t.hold(1000, combo);
            t.hold(2500, menu());
            assert_eq!(t.row(), None);
            t.hold(50, InputState::default());
            // E ela continua abrindo.
            t.hold(100, combo);
            t.hold(50, InputState::default());
            assert!(t.row().is_some() && t.game.hands[0].menu_taken);
        });
    }

    /// Uma pergunta que aparece no meio do aperto esconde o botão: para o jogo, isso não pode parecer que ele foi solto.
    #[test]
    fn uma_pergunta_no_meio_do_aperto_nao_vira_pausa() {
        let mut t = Test::new();
        t.hold(200, menu());
        t.offer = Some(Offer {
            title: String::new(),
            text: String::new(),
            wait: Duration::from_secs(60),
            answer: Arc::new(|_| {}),
        });
        t.hold(20, menu());
        assert!(!t.game.hands[0].menu && t.game.hands[0].menu_taken);
    }

    /// Do botão ao controle que o jogo lê, com ele lendo mais devagar e fora de passo: de cada aperto sai uma coisa só.
    #[test]
    fn um_aperto_e_uma_coisa_so() {
        use mb_vr_hands::pad::{Keys, Mapper, Requests, button};
        both_sides(|t| {
            for ms in (50..2000).step_by(10) {
                for lag in 0..3 {
                    let mut mapper = Mapper::new(Keys::default());
                    mapper.left_handed = t.other == 1;
                    let requests = Requests::new();
                    let mut seen = Vec::new();
                    for step in 0..(ms + 300) / 10 {
                        let on = step < ms / 10;
                        t.hold(10, if on { menu() } else { InputState::default() });
                        if step % 3 == lag {
                            let pad = mapper.step(t.now, None, &t.game, &requests);
                            seen.push(pad.buttons);
                        }
                    }
                    seen.dedup();
                    seen.retain(|b| *b != 0);
                    let opened = t.row().is_some();
                    let which = (seen.as_slice(), opened);
                    let right = match ms {
                        0..450 => which == (&[button::START], false),
                        // O jogo lê a cada 30 ms: perto do limite, vale um ou o outro.
                        450..=550 => seen.len() == 1 && !opened,
                        551..=1000 => which == (&[button::BACK], false),
                        _ => which == (&[], true),
                    };
                    assert!(right, "{ms} ms: {which:?}");
                    mb_menu::close();
                    t.hold(50, InputState::default());
                }
            }
        });
    }

    #[test]
    fn a_dica_do_botao_aparece_uma_vez_e_nao_prende_os_controles() {
        let mut t = Test::new();
        t.panel.hint = true;
        t.hold(900, a());
        assert!(mb_menu::in_headset().is_none(), "espera os outros recados");
        // Quem já abriu o menu não precisa dela por cima.
        t.tap(combo());
        t.hold(1500, InputState::default());
        assert!(t.panel.hint && t.row().is_some());
        t.tap(combo());
        t.hold(1100, a());
        let note = Some(mb_menu::View::Note(HINT.into()));
        assert_eq!(mb_menu::in_headset(), note);
        assert!(t.game.hands[1].primary && !t.panel.hint);
    }

    #[test]
    fn dois_segundos_saem_e_soltar_antes_cancela() {
        let mut t = Test::new();
        let shakes = t.hold(1500, combo());
        assert!(shakes.iter().all(|o| o.command.is_none()));
        assert!(shakes.last().unwrap().rumble > shakes[0].rumble);
        t.hold(100, InputState::default());
        assert_eq!(t.row(), None, "desistir não abre o painel");
        let out = t.hold(4000, combo());
        let left = out.iter().filter(|o| o.command == Some(Command::Leave));
        assert_eq!(left.count(), 1);
        t.hold(100, InputState::default());
        assert_eq!(t.row(), None);
    }

    #[test]
    fn escolher_confirmar_e_o_jogo_nao_ver() {
        let mut t = Test::new();
        t.tap(combo());
        t.go("Voltar ao monitor");
        t.go("Centralizar a vista");
        // O A que fecha continua escondido até soltar.
        t.hold(200, a());
        assert_eq!(t.told.lock().unwrap().last(), Some(&Event::Recenter));
        assert!(!t.game.hands[1].primary && t.row().is_none());
        t.hold(20, InputState::default());
        t.hold(20, a());
        assert!(t.game.hands[1].primary);
    }

    #[test]
    fn as_mesmas_linhas_do_monitor_vao_para_o_arquivo() {
        let mut t = Test::new();
        t.tap(combo());
        t.go("Configuração de vídeo");
        t.tap(a());
        let row = |label: &str, value: &str| Some((label.to_string(), value.to_string()));
        assert_eq!(t.row(), row("DLSS usado", "Do ModBridge"));
        t.go("Quadros gerados");
        assert_eq!(t.row(), row("Quadros gerados", "Desligados"));
        t.tap(a());
        assert_eq!(t.row(), row("Quadros gerados", "NVIDIA, 1 para cada 1"));
        // De lado, para trás.
        t.tap(press(|h| h[1].stick[0] = -1.0));
        assert_eq!(t.row(), row("Quadros gerados", "Desligados"));
        t.go("DLSS usado");
        t.tap(a());
        assert_eq!(t.row(), row("DLSS usado", "Do jogo"));
        let text = std::fs::read_to_string(&t.file).unwrap();
        let config = crate::config::VrConfig::parse(&text).unwrap();
        assert!(!config.0.own_dlss && config.1.is_empty(), "{text}");
        t.tap(b());
        assert_eq!(t.selected(), "Configuração de vídeo");
        t.tap(b());
        assert_eq!(t.row(), None);
    }

    #[test]
    fn apontar_e_puxar_o_gatilho() {
        let mut t = Test::new();
        t.tap(combo());
        // A mão na altura de uma linha: o meio dela em metros, a partir do centro da folha.
        let middle = |t: &Test, row: u32| {
            let (_, h) = t.panel.view(t.now, 0, None).unwrap().0.size();
            (h as f32 / 2.0 - (draw::HEAD + row * draw::ROW + draw::ROW / 2) as f32) * WIDE
                / draw::WIDTH as f32
        };
        let aim = |x: f32, y: f32, trigger| {
            press(|h| {
                let at = Vec3::new(x, y - BELOW, -0.3);
                h[1].aim = Some(Pose::new(at, Quat::IDENTITY));
                h[1].trigger = trigger;
            })
        };
        let y = middle(&t, 2);
        t.hold(30, aim(0.1, y, 0.0));
        assert_eq!(t.selected(), "Conforto em VR");
        let y = middle(&t, 1);
        t.hold(30, aim(0.1, y, 0.0));
        assert_eq!(t.selected(), "Configuração de vídeo");
        t.hold(30, aim(0.1, y, 1.0));
        assert_eq!(t.selected(), "DLSS usado", "abriu a página");
        // As páginas não têm a mesma altura.
        let y = middle(&t, 0);
        t.hold(30, aim(0.1, y, 0.0));
        t.hold(30, aim(0.1, y, 1.0));
        assert_eq!(t.row().unwrap().1, "Do jogo", "a primeira linha");
        // Fora da folha o gatilho não faz nada.
        t.hold(30, aim(0.9, y, 0.0));
        t.hold(30, aim(0.9, y, 1.0));
        assert_eq!(t.row().unwrap().1, "Do jogo");
    }

    #[test]
    fn a_pergunta_se_responde_sozinha_ou_na_hora() {
        let offer = Offer {
            title: "Continuando do último save".into(),
            text: String::new(),
            wait: Duration::from_secs(5),
            answer: Arc::new(|_| {}),
        };
        let start = || {
            let mut t = Test::new();
            t.offer = Some(offer.clone());
            t.hold(1100, InputState::default());
            t
        };
        let mut t = start();
        let view = t.panel.view(t.now, 0, Some(&offer)).unwrap().0;
        assert!(matches!(view, View::Ask { seconds: 4, .. }), "{view:?}");
        assert!(t.hold(3800, InputState::default()).is_empty());
        assert_eq!(t.hold(200, InputState::default())[0].answer, Some(true));
        drop(t);
        assert_eq!(start().hold(20, a())[0].answer, Some(true));
        let mut t = start();
        assert_eq!(t.hold(20, b())[0].answer, Some(false));
        assert!(!t.game.hands[1].secondary, "o B não volta uma tela no menu");
    }

    #[test]
    fn um_recado_aparece_sem_tirar_os_botoes_do_jogo() {
        let mut t = Test::new();
        mb_menu::note("Sem headset");
        t.hold(20, a());
        assert!(t.game.hands[1].primary);
        let seen = t.panel.view(t.now, 0, None).map(|v| v.0);
        assert_eq!(
            seen,
            Some(View::Menu(mb_menu::View::Note("Sem headset".into())))
        );
    }

    #[test]
    fn canhoto_usa_o_outro_analogico() {
        let mut t = Test::new();
        let mut input = press(|h| (h[0].menu, h[1].stick_click) = (true, true));
        t.panel.step(t.now, &mut input, None, 1, None, true);
        assert!(t.panel.combo.is_some());
    }
}
