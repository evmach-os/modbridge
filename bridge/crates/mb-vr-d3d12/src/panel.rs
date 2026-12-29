//! O painel do ModBridge dentro do headset: tudo o que se pede no teclado, pelos controles.
//!
//! - Menu segurado + apertar o analógico da mão que não atira: abre ou fecha.
//! - A mesma combinação por [`LEAVE`]: sai do VR. Soltar antes cancela.
//! - No painel: o analógico escolhe, A confirma, B volta. Apontar e puxar o gatilho também vale.
//!
//! Aqui só se decide. Quem desenha é o `sheet.rs`, e quem põe no headset é a sessão.

use std::sync::Arc;
use std::time::{Duration, Instant};

use mb_vr::InputState;
use mb_vr::math::{Pose, Quat, Vec3};

use crate::config::{
    ComfortConfig, Dlss, HoldWeapon, Hud, Latency, Palm, Reload, StereoMode, Walk,
};
use crate::hotkeys::Command;
use crate::pace::Choice;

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

/// Pontos da folha. O `sheet.rs` desenha com as mesmas medidas.
pub const WIDTH: u32 = 1000;
pub const HEAD: u32 = 116;
pub const ROW: u32 = 92;
pub const FOOT: u32 = 72;
/// Altura do miolo de uma pergunta.
pub const ASK: u32 = 190;
/// Em metros.
const WIDE: f32 = 0.85;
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

/// O que vale agora, para as linhas dizerem.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Facts {
    /// Na tela grande, sem 3D.
    pub flat: bool,
    pub stereo: StereoMode,
    /// O jogo tem o "Desempenho".
    pub depth_mode: bool,
    pub comfort: ComfortConfig,
    pub frames: Choice,
    /// Se é o do ModBridge, e o modo. `None` = o jogo não tem DLSS.
    pub dlss: Option<(bool, Option<Dlss>)>,
    /// De 0 a 1. Só com o DLSS do ModBridge.
    pub sharpness: f32,
    /// `None` = o jogo ainda não o usa.
    pub latency: Option<Latency>,
    /// O jogo sabe mostrar um ponto onde a arma aponta.
    pub laser: bool,
    /// O jogo sabe mostrar no corpo as armas guardadas.
    pub body_items: bool,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Row {
    pub label: &'static str,
    pub value: String,
}

/// O que desenhar. Só muda quando a folha precisa ser refeita.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum View {
    Rows {
        title: &'static str,
        rows: Vec<Row>,
        selected: usize,
    },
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
        let middle = match self {
            Self::Rows { rows, .. } => rows.len() as u32 * ROW,
            Self::Ask { .. } => ASK,
        };
        (WIDTH, HEAD + middle + FOOT)
    }

    /// Em metros.
    pub fn meters(&self) -> (f32, f32) {
        let (w, h) = self.size();
        (WIDE, WIDE * h as f32 / w as f32)
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Page {
    Main,
    Picture,
    Comfort,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Act {
    /// Pede e fica aberto, para a linha mostrar o que mudou.
    Change(Command),
    /// Pede e fecha.
    Do(Command),
    Open(Page),
}

/// Quanto cada toque gira, na ordem em que o painel passa por eles.
pub const TURNS: [f32; 3] = [0.0, 30.0, 45.0];
/// Idem, quanto escurecer as bordas.
pub const VIGNETTES: [f32; 3] = [0.0, 0.5, 1.0];

/// Idem, a nitidez depois do DLSS.
pub const SHARPNESS: [f32; 6] = [0.0, 0.15, 0.3, 0.45, 0.6, 0.8];

/// O valor depois de `now` na lista; um que não está nela vai para o começo.
pub fn next(list: &[f32], now: f32) -> f32 {
    let at = list.iter().position(|v| (v - now).abs() < 0.01);
    at.map_or(list[0], |i| list[(i + 1) % list.len()])
}

fn rows(page: Page, facts: &Facts) -> Vec<(Act, Row)> {
    let row = |act, label, value: &str| {
        let value = value.to_string();
        (act, Row { label, value })
    };
    let c = &facts.comfort;
    match page {
        Page::Main => {
            let mut all = vec![row(
                Act::Do(Command::Recenter),
                "Centralizar",
                "usa para onde você olha",
            )];
            if facts.flat {
                all.push(row(
                    Act::Do(Command::Vr),
                    "Voltar ao 3D",
                    "o mundo em volta de você",
                ));
            } else {
                all.push(row(
                    Act::Open(Page::Picture),
                    "Imagem",
                    "qualidade, quadros por segundo",
                ));
                all.push(row(
                    Act::Do(Command::Screen),
                    "Tela grande",
                    "fica no headset, sem 3D",
                ));
            }
            all.push(row(
                Act::Open(Page::Comfort),
                "Conforto",
                "giro, bordas, posição",
            ));
            all.push(row(
                Act::Do(Command::Leave),
                "Sair do VR",
                "o jogo segue no monitor",
            ));
            all
        }
        Page::Picture => {
            let mut all = Vec::new();
            // Com um modo só não há o que escolher.
            if facts.depth_mode || facts.stereo == StereoMode::Mono {
                all.push(row(
                    Act::Change(Command::Stereo),
                    "Modo",
                    match facts.stereo {
                        StereoMode::Mono => "sem 3D",
                        StereoMode::Full => "Qualidade",
                        StereoMode::Depth => "Desempenho",
                    },
                ));
            }
            all.push(row(
                Act::Change(Command::Frames),
                "Quadros gerados",
                &match facts.frames {
                    Choice::Off => "desligados".to_string(),
                    Choice::Auto => "Reprojeção automática".to_string(),
                    Choice::Nvidia => "NVIDIA, 1 para cada 1".to_string(),
                    Choice::Game => "os do jogo".to_string(),
                    Choice::Fixed(r) => {
                        let (made, real) = r.counts();
                        format!("Reprojeção, {made} para cada {real}")
                    }
                },
            ));
            if let Some((own, mode)) = facts.dlss {
                let whose = if own { "do ModBridge" } else { "do jogo" };
                all.push(row(Act::Change(Command::DlssFrom), "DLSS", whose));
                let now = match mode {
                    None => "o do menu do jogo",
                    Some(Dlss::Dlaa) => "DLAA, sem ampliar",
                    Some(Dlss::Quality) => "Qualidade",
                    Some(Dlss::Balanced) => "Equilibrado",
                    Some(Dlss::Performance) => "Desempenho",
                    Some(Dlss::Ultra) => "Ultradesempenho",
                };
                all.push(row(Act::Change(Command::Dlss), "Modo do DLSS", now));
                if own {
                    let now = match (facts.sharpness * 100.0).round() {
                        0.0 => "só a do jogo".to_owned(),
                        n => format!("{n}%"),
                    };
                    all.push(row(Act::Change(Command::Sharpness), "Nitidez", &now));
                }
            }
            if let Some(latency) = facts.latency {
                let now = match latency {
                    Latency::On => "do ModBridge",
                    Latency::Boost => "do ModBridge, com Boost",
                    Latency::Off => "desligada",
                    Latency::Game => "a do jogo",
                };
                all.push(row(Act::Change(Command::Latency), "Baixa latência", now));
            }
            all.push(row(Act::Open(Page::Main), "Voltar", ""));
            all
        }
        Page::Comfort => [
            facts.laser.then(|| {
                row(
                    Act::Change(Command::Laser),
                    "Laser na arma",
                    if c.laser { "ligado" } else { "desligado" },
                )
            }),
            facts.body_items.then(|| {
                row(
                    Act::Change(Command::BodyItems),
                    "Mostrar equipamentos no corpo",
                    if c.body_items == Some(true) {
                        "sim"
                    } else {
                        "não"
                    },
                )
            }),
        ]
        .into_iter()
        .flatten()
        .chain([
            row(
                Act::Change(Command::Hold),
                "Segurar a arma",
                match c.hold_weapon {
                    HoldWeapon::Grip => "enquanto aperto",
                    HoldWeapon::Keep => "até eu guardar",
                },
            ),
            row(
                Act::Change(Command::TurnStep),
                "Giro",
                &if c.turn_step == 0.0 {
                    "suave".to_string()
                } else {
                    format!("{:.0}° por toque", c.turn_step)
                },
            ),
            row(
                Act::Change(Command::Walk),
                "Andar para onde",
                match c.walk {
                    Walk::Head => "você olha",
                    Walk::Hand => "a mão aponta",
                },
            ),
            row(
                Act::Change(Command::Reload),
                "Recarga das armas",
                match c.reload {
                    Reload::Manual => "manual",
                    Reload::Simple => "gesto simples",
                },
            ),
            row(
                Act::Change(Command::Body),
                "Acompanhar seu corpo",
                if c.body_tracking { "sim" } else { "não" },
            ),
            row(
                Act::Change(Command::Hud),
                "Vida, mapa e munição",
                match c.hud {
                    Hud::Wrist => "na mão",
                    Hud::Hologram => "na mão, holograma",
                    Hud::Watch => "na mão, relógio",
                    Hud::Screen => "na tela",
                },
            ),
            row(
                Act::Change(Command::Palm),
                "Abrir o painel da palma",
                match c.palm {
                    Palm::Button => "com o botão",
                    Palm::Look => "só olhar",
                },
            ),
            row(
                Act::Change(Command::Vignette),
                "Bordas ao andar",
                match c.vignette {
                    v if v <= 0.0 => "normais",
                    v if v < 0.75 => "um pouco escuras",
                    _ => "escuras",
                },
            ),
            row(
                Act::Change(Command::Posture),
                "Posição",
                if c.seated { "sentado" } else { "em pé" },
            ),
            row(Act::Open(Page::Main), "Voltar", ""),
        ])
        .collect(),
    }
}

#[derive(Debug, Clone, Copy)]
struct Hold {
    since: Instant,
    /// Já saiu do VR.
    left: bool,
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
    page: Option<Page>,
    row: usize,
    /// Onde a folha está, no espaço da sessão.
    place: Option<Pose>,
    combo: Option<Hold>,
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
    #[allow(clippy::too_many_arguments)] // cada um vem de um lugar
    pub fn step(
        &mut self,
        now: Instant,
        input: &mut InputState,
        head: Option<Pose>,
        other: usize,
        facts: &Facts,
        offer: Option<&Offer>,
        seen: bool,
    ) -> Out {
        let mut out = Out::default();
        let read = *input;
        match self.combo(now, &read, other) {
            Combo::Nothing => {}
            Combo::Holding(part) => out.rumble = 0.15 + 0.65 * part,
            Combo::Toggle => {
                self.show(match self.page {
                    None => Some(Page::Main),
                    Some(_) => None,
                });
            }
            Combo::Leave => {
                self.show(None);
                out.command = Some(Command::Leave);
                out.rumble = 1.0;
            }
        }
        // O painel que a pessoa abriu vem antes da pergunta, que espera por ele.
        let ask = offer.filter(|_| self.page.is_none());
        if self.page.is_none() && ask.is_none() {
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
        if let Some(page) = self.page
            && !busy
        {
            let all = rows(page, facts);
            self.row = self.row.min(all.len() - 1);
            let pointed = self.aimed(&read, page, facts);
            let moved = pointed != self.pointed;
            self.pointed = pointed;
            match pointed {
                Some(row) if moved => self.row = row,
                _ => self.walk(now, &read, all.len()),
            }
            if back {
                self.show((page != Page::Main).then_some(Page::Main));
            } else if confirm || (shot && pointed.is_some()) {
                match all[self.row].0 {
                    Act::Open(page) => self.show(Some(page)),
                    Act::Change(command) => out.command = Some(command),
                    Act::Do(command) => {
                        self.show(None);
                        out.command = Some(command);
                    }
                }
            }
        }
        self.hide(input, other, ask.is_some());
        out
    }

    /// O que está à vista.
    pub fn view(&self, now: Instant, facts: &Facts, offer: Option<&Offer>) -> Option<(View, Pose)> {
        let place = self.place?;
        let view = match (self.page, offer) {
            (Some(page), _) => View::Rows {
                title: match page {
                    Page::Main => "ModBridge",
                    Page::Picture => "Imagem",
                    Page::Comfort => "Conforto",
                },
                rows: rows(page, facts).into_iter().map(|(_, r)| r).collect(),
                selected: self.row,
            },
            (None, Some(offer)) => {
                let gone = self.asking.map_or(Duration::ZERO, |t| now - t);
                View::Ask {
                    title: offer.title.clone(),
                    text: offer.text.clone(),
                    seconds: offer.wait.saturating_sub(gone).as_secs_f32().ceil() as u32,
                    stick: match facts.comfort.weapon_hand {
                        mb_vr::Eye::Right => "esquerdo",
                        mb_vr::Eye::Left => "direito",
                    },
                }
            }
            (None, None) => return None,
        };
        Some((view, place))
    }

    fn show(&mut self, page: Option<Page>) {
        if self.page.is_none() {
            self.place = None;
        }
        (self.page, self.row, self.pointed) = (page, 0, None);
        self.releasing = true;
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
    fn aimed(&self, input: &InputState, page: Page, facts: &Facts) -> Option<usize> {
        let place = self.place?.inverse();
        let count = rows(page, facts).len();
        let height = HEAD + count as u32 * ROW + FOOT;
        let scale = WIDTH as f32 / WIDE;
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
            let x = at.x * scale + WIDTH as f32 / 2.0;
            let y = height as f32 / 2.0 - at.y * scale - HEAD as f32;
            let inside = (0.0..WIDTH as f32).contains(&x) && y >= 0.0;
            Some((y / ROW as f32) as usize).filter(|row| inside && *row < count)
        })
    }

    /// O analógico de qualquer mão anda pelas linhas, e dá a volta no fim.
    fn walk(&mut self, now: Instant, input: &InputState, count: usize) {
        let [a, b] = input.hands.map(|h| h.stick[1]);
        let y = if a.abs() > b.abs() { a } else { b };
        let limit = if self.moved.is_some() {
            STICK_OFF
        } else {
            STICK_ON
        };
        if y.is_nan() || y.abs() < limit {
            self.moved = None;
        } else if self.moved.is_none_or(|t| now - t >= REPEAT) {
            self.moved = Some(now);
            let by = if y > 0.0 { count - 1 } else { 1 };
            self.row = (self.row + by) % count;
        }
    }

    /// O jogo só deixa de ver os botões. As mãos e o que elas seguram continuam: nada cai no chão.
    fn hide(&mut self, input: &mut InputState, other: usize, asking: bool) {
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
        if !combo && !self.releasing && self.page.is_none() && !asking {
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

    const FACTS: Facts = Facts {
        flat: false,
        stereo: StereoMode::Full,
        depth_mode: true,
        comfort: ComfortConfig {
            turn_step: 0.0,
            weapon_hand: mb_vr::Eye::Right,
            walk: Walk::Head,
            reload: Reload::Manual,
            hud: Hud::Wrist,
            palm: Palm::Button,
            hold_weapon: HoldWeapon::Grip,
            seated: false,
            body_height: 1.0,
            body_width: 1.0,
            finger_ahead: 0.0,
            vignette: 0.0,
            drop_weapon: false,
            body_tracking: true,
            laser: false,
            body_items: None,
        },
        frames: Choice::Off,
        dlss: Some((true, None)),
        sharpness: 0.0,
        latency: Some(Latency::On),
        laser: false,
        body_items: false,
    };

    struct Test {
        panel: Panel,
        now: Instant,
        facts: Facts,
        offer: Option<Offer>,
        /// O que o jogo viu por último.
        game: InputState,
    }

    impl Test {
        fn new() -> Self {
            Self {
                panel: Panel::default(),
                now: Instant::now(),
                facts: FACTS,
                offer: None,
                game: InputState::default(),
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
                let out = self.panel.step(
                    self.now,
                    &mut self.game,
                    head,
                    0,
                    &self.facts,
                    offer.as_ref(),
                    true,
                );
                if out != Out::default() {
                    all.push(out);
                }
            }
            all
        }

        fn tap(&mut self, input: InputState) -> Option<Command> {
            let out = self.hold(50, input);
            self.hold(50, InputState::default());
            out.iter().find_map(|o| o.command)
        }

        fn selected(&self) -> Option<&'static str> {
            match self.panel.view(self.now, &self.facts, None)?.0 {
                View::Rows { rows, selected, .. } => Some(rows[selected].label),
                View::Ask { .. } => None,
            }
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
        assert!(t.game.hands[0].menu && t.selected().is_none());
        t.hold(50, InputState::default());
        t.hold(100, combo());
        assert!(t.game.hands[0].menu && t.game.hands[0].stick_click);
        assert_eq!(t.selected(), None, "só ao soltar");
        t.hold(20, press(|h| h[0].menu = true));
        assert!(!t.game.hands[0].menu, "o menu do jogo não abre junto");
        assert_eq!(t.selected(), Some("Centralizar"));
        t.hold(50, InputState::default());
        t.tap(combo());
        assert_eq!(t.selected(), None);
    }

    #[test]
    fn dois_segundos_saem_e_soltar_antes_cancela() {
        let mut t = Test::new();
        let shakes = t.hold(1500, combo());
        assert!(shakes.iter().all(|o| o.command.is_none()));
        assert!(shakes.last().unwrap().rumble > shakes[0].rumble);
        t.hold(100, InputState::default());
        assert_eq!(t.selected(), None, "desistir não abre o painel");
        let out = t.hold(4000, combo());
        let left = out
            .iter()
            .filter(|o| o.command == Some(Command::Leave))
            .count();
        assert_eq!(left, 1);
        t.hold(100, InputState::default());
        assert_eq!(t.selected(), None);
    }

    #[test]
    fn escolher_confirmar_e_o_jogo_nao_ver() {
        let mut t = Test::new();
        t.tap(combo());
        assert_eq!(t.selected(), Some("Centralizar"));
        for _ in 0..4 {
            t.tap(down());
        }
        assert_eq!(t.selected(), Some("Sair do VR"));
        t.tap(down());
        assert_eq!(t.selected(), Some("Centralizar"));
        // O A que fecha continua escondido até soltar.
        let out = t.hold(200, a());
        assert_eq!(out[0].command, Some(Command::Recenter));
        assert!(!t.game.hands[1].primary && t.selected().is_none());
        t.hold(20, InputState::default());
        t.hold(20, a());
        assert!(t.game.hands[1].primary);
    }

    #[test]
    fn imagem_troca_o_modo_os_quadros_e_o_dlss() {
        let mut t = Test::new();
        t.tap(combo());
        t.tap(down());
        assert_eq!(t.selected(), Some("Imagem"));
        assert_eq!(t.tap(a()), None);
        let all = [
            Command::Stereo,
            Command::Frames,
            Command::DlssFrom,
            Command::Dlss,
            Command::Sharpness,
            Command::Latency,
        ];
        for command in all {
            assert_eq!(t.tap(a()), Some(command), "mudar não fecha");
            assert!(!t.game.hands[1].primary);
            t.tap(down());
        }
        assert_eq!(t.selected(), Some("Voltar"));
        t.facts.frames = Choice::Fixed(crate::pace::Ratio::TwoThree);
        t.facts.dlss = Some((false, Some(Dlss::Quality)));
        let values = |facts: &Facts| {
            let all = rows(Page::Picture, facts);
            all.into_iter().map(|(_, r)| r.value).collect::<Vec<_>>()
        };
        assert_eq!(
            values(&t.facts)[1..5],
            [
                "Reprojeção, 2 para cada 3",
                "do jogo",
                "Qualidade",
                "do ModBridge"
            ]
        );
        // O que o jogo não usa não aparece.
        (t.facts.dlss, t.facts.latency) = (None, None);
        assert_eq!(values(&t.facts).len(), 3);
        t.facts.depth_mode = false;
        assert_eq!(values(&t.facts).len(), 2);
        assert_eq!(values(&t.facts)[0], "Reprojeção, 2 para cada 3");
        t.facts.stereo = StereoMode::Mono;
        assert_eq!(values(&t.facts)[0], "sem 3D");
    }

    #[test]
    fn conforto_abre_volta_e_mostra_o_valor() {
        let mut t = Test::new();
        t.tap(combo());
        for _ in 0..3 {
            t.tap(down());
        }
        assert_eq!(t.tap(a()), None);
        assert_eq!(t.selected(), Some("Segurar a arma"));
        assert_eq!(t.tap(a()), Some(Command::Hold));
        t.tap(down());
        assert_eq!(t.selected(), Some("Giro"));
        assert_eq!(t.tap(a()), Some(Command::TurnStep));
        t.facts.comfort.turn_step = next(&TURNS, 0.0);
        let View::Rows { rows, .. } = t.panel.view(t.now, &t.facts, None).unwrap().0 else {
            panic!()
        };
        assert_eq!(rows[0].value, "enquanto aperto");
        assert_eq!(rows[1].value, "30° por toque");
        t.tap(b());
        assert_eq!(t.selected(), Some("Centralizar"));
        t.tap(b());
        assert_eq!(t.selected(), None);
        assert_eq!(next(&TURNS, 45.0), 0.0);
        assert_eq!(next(&TURNS, 22.0), 0.0, "um valor do arquivo");
    }

    #[test]
    fn apontar_e_puxar_o_gatilho() {
        let mut t = Test::new();
        t.tap(combo());
        // A mão na altura da segunda linha: o meio dela em metros, a partir do centro da folha.
        let second = |t: &Test| {
            let (_, h) = t.panel.view(t.now, &t.facts, None).unwrap().0.size();
            (h as f32 / 2.0 - (HEAD + ROW * 3 / 2) as f32) * WIDE / WIDTH as f32
        };
        let aim = |x: f32, y: f32, trigger| {
            press(|h| {
                let at = Vec3::new(x, y - BELOW, -0.3);
                h[1].aim = Some(Pose::new(at, Quat::IDENTITY));
                h[1].trigger = trigger;
            })
        };
        let y = second(&t);
        t.hold(30, aim(0.1, y, 0.0));
        assert_eq!(t.selected(), Some("Imagem"));
        let out = t.hold(30, aim(0.1, y, 1.0));
        assert!(out.iter().all(|o| o.command.is_none()));
        assert_eq!(t.selected(), Some("Modo"), "abriu a página");
        // As páginas não têm a mesma altura.
        let y = second(&t);
        t.hold(30, aim(0.1, y, 0.0));
        let out = t.hold(30, aim(0.1, y, 1.0));
        assert_eq!(out[0].command, Some(Command::Frames), "a segunda linha");
        assert_eq!(out.len(), 1);
        // Fora da folha o gatilho não faz nada.
        t.hold(30, aim(0.9, y, 0.0));
        assert!(t.hold(30, aim(0.9, y, 1.0)).is_empty());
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
        let view = t.panel.view(t.now, &t.facts, Some(&offer)).unwrap().0;
        assert!(matches!(view, View::Ask { seconds: 4, .. }), "{view:?}");
        assert!(t.hold(3800, InputState::default()).is_empty());
        assert_eq!(t.hold(200, InputState::default())[0].answer, Some(true));
        assert_eq!(start().hold(20, a())[0].answer, Some(true));
        let mut t = start();
        assert_eq!(t.hold(20, b())[0].answer, Some(false));
        assert!(!t.game.hands[1].secondary, "o B não volta uma tela no menu");
    }

    #[test]
    fn canhoto_usa_o_outro_analogico() {
        let mut t = Test::new();
        let mut input = press(|h| (h[0].menu, h[1].stick_click) = (true, true));
        t.panel.step(t.now, &mut input, None, 1, &FACTS, None, true);
        assert!(t.panel.combo.is_some());
    }
}
