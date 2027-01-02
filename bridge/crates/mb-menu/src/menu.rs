//! As páginas do menu e o que cada linha faz. Só decide: quem desenha é o [`crate::draw`] ou o painel do headset, e quem cumpre é
//! [`crate::carry`].

use std::time::{Duration, Instant};

use toml::Table;

use crate::pace::{Meter, Pace};
use crate::room::{Room, Wish};
use crate::settings::{self, Setting};

/// Quantas linhas aparecem de uma vez; as outras rolam.
pub const MOST: usize = 12;
/// Quanto um recado fica.
const NOTE: Duration = Duration::from_secs(5);

/// O que este jogo tem. O que falta aqui não aparece.
#[derive(Debug, Clone, Default)]
pub struct Catalog {
    /// Ele sabe ir para o VR.
    pub vr: bool,
    /// Ele tem co-op.
    pub room: bool,
    pub mods: Vec<Setting>,
    pub monitor: Vec<Setting>,
    pub headset: Vec<Setting>,
    pub comfort: Vec<Setting>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Page {
    Main,
    Mods,
    Room,
    /// A resposta a quem pediu para entrar, pelo lugar na lista.
    Asked,
    Leave,
    Video,
    Comfort,
}

/// O que fazer com o que a pessoa escolheu.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Order {
    /// Gravar no `vr.toml`: a parte, e cada chave com o valor.
    Set(String, Vec<(String, String)>),
    Room(Wish),
    Recenter,
    /// Entre o monitor e o VR.
    Swap,
    /// Em VR, entre o mundo em volta e a tela parada.
    Flat,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Key {
    Up,
    Down,
    Left,
    Right,
    Enter,
    Back,
}

#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct Row {
    pub label: String,
    pub value: String,
}

/// O que desenhar. Só muda quando a folha precisa ser refeita.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum View {
    Rows {
        title: String,
        rows: Vec<Row>,
        /// Entre as que aparecem.
        selected: usize,
        /// Da linha escolhida.
        hint: String,
        /// Há mais em cima, e embaixo.
        more: [bool; 2],
    },
    /// Uma frase só: a contagem de quem segura a tecla, ou um recado.
    Note(String),
}

#[derive(Debug, Clone, PartialEq)]
enum Act {
    Nothing,
    Open(Page),
    /// Muda a escolha deste número e fica aberto.
    Change(usize),
    /// Pede e fecha.
    Do(Order),
    /// Pede e fica na página da sala.
    Ask(Wish),
    Close,
}

struct Line {
    act: Act,
    row: Row,
    hint: String,
}

fn line(act: Act, label: &str, value: &str, hint: &str) -> Line {
    Line {
        act,
        row: Row {
            label: label.into(),
            value: value.into(),
        },
        hint: hint.into(),
    }
}

fn wants(name: &str) -> String {
    format!("{name} quer entrar")
}

#[derive(Default)]
pub struct Menu {
    pub(crate) catalog: Catalog,
    /// O `vr.toml` de agora.
    pub(crate) file: Table,
    /// `None` = o ModBridge não está ligado a este jogo.
    pub(crate) room: Option<Room>,
    /// O jogo está no headset, e na tela parada.
    pub(crate) vr: bool,
    pub(crate) flat: bool,
    page: Option<Page>,
    row: usize,
    first: usize,
    /// Quem pediu para entrar, na página da resposta: o código e o nome.
    asked: [String; 2],
    count: Option<u32>,
    note: Option<(String, Instant)>,
    meter: Meter,
    /// O que chega à tela agora. `None` = ninguém conta aqui.
    pace: Option<Pace>,
}

impl Menu {
    pub fn new(catalog: Catalog) -> Self {
        Self {
            catalog,
            ..Self::default()
        }
    }

    pub fn is_open(&self) -> bool {
        self.page.is_some()
    }

    /// Algo aparece agora: o menu, a contagem ou um recado.
    pub fn any(&mut self, now: Instant) -> bool {
        self.note.take_if(|(_, until)| *until <= now);
        self.page.is_some() || self.count.is_some() || self.note.is_some()
    }

    pub fn toggle(&mut self) {
        let to = if self.is_open() {
            None
        } else {
            Some(Page::Main)
        };
        self.show(to);
    }

    pub fn close(&mut self) {
        self.show(None);
    }

    /// Segurando a tecla: quanto falta para trocar. `None` = parou.
    pub fn count(&mut self, left: Option<Duration>) {
        self.count = left.map(|l| l.as_secs_f32().ceil() as u32);
    }

    pub fn note(&mut self, text: &str, now: Instant) {
        self.note = Some((text.into(), now + NOTE));
    }

    pub(crate) fn unnote(&mut self) {
        self.note = None;
    }

    pub fn page(&self) -> Option<Page> {
        self.page
    }

    pub(crate) fn show(&mut self, page: Option<Page>) {
        let from = std::mem::replace(&mut self.page, page);
        (self.row, self.first) = (0, 0);
        // De volta à página de cima, na linha de onde a pessoa saiu.
        let up = page == Some(Page::Main) || matches!(from, Some(Page::Asked | Page::Leave));
        if let Some(from) = from.filter(|_| up) {
            let lines = self.lines();
            let was = lines.iter().position(|l| l.act == Act::Open(from));
            self.row = was.unwrap_or(0);
        }
        if page.is_some() {
            self.note = None;
        }
        if page == Some(Page::Leave) {
            self.row = 1;
        }
    }

    /// O nome da página, também na linha que a abre.
    fn title(&self, page: Page) -> String {
        match page {
            Page::Main => "ModBridge",
            Page::Mods => "Configuração do mod",
            Page::Room => "Sala co-op",
            Page::Asked => return wants(&self.asked[1]),
            Page::Leave => "Sair da sala",
            Page::Video => "Configuração de vídeo",
            Page::Comfort => "Conforto em VR",
        }
        .into()
    }

    fn settings(&self, page: Page) -> &[Setting] {
        match page {
            Page::Mods => &self.catalog.mods,
            Page::Video if self.vr => &self.catalog.headset,
            Page::Video => &self.catalog.monitor,
            Page::Comfort => &self.catalog.comfort,
            _ => &[],
        }
    }

    fn lines(&self) -> Vec<Line> {
        let Some(page) = self.page else {
            return Vec::new();
        };
        let back = |to| line(Act::Open(to), "Voltar", "", "");
        match page {
            Page::Main => self.main(),
            Page::Room => self.room_lines(),
            Page::Asked => {
                let who = self.asked[0].clone();
                vec![
                    line(Act::Ask(Wish::Accept(who.clone())), "Aceitar", "", ""),
                    line(Act::Ask(Wish::Refuse(who)), "Recusar", "", ""),
                    back(Page::Room),
                ]
            }
            Page::Leave => vec![
                line(
                    Act::Ask(Wish::Leave),
                    "Sair da sala",
                    "",
                    "Você continua jogando, sem quem joga junto",
                ),
                line(Act::Open(Page::Room), "Continuar na sala", "", ""),
            ],
            Page::Mods | Page::Video | Page::Comfort => {
                let shown = self.settings(page).iter().enumerate();
                let shown = shown.filter(|(_, s)| s.shown(&self.file));
                let mut all: Vec<_> = shown
                    .flat_map(|(i, s)| {
                        let now = s.choices.get(s.now(&self.file));
                        let value = now.map_or("", |c| c.name.as_str());
                        let later = "Precisa reabrir o jogo";
                        let hint = match (s.reopen, s.hint.is_empty()) {
                            (false, _) => s.hint.clone(),
                            (true, true) => later.into(),
                            (true, false) => format!("{}. {later}", s.hint),
                        };
                        let more = (page == Page::Video).then(|| self.pace_line(s)).flatten();
                        std::iter::once(line(Act::Change(i), &s.name, value, &hint)).chain(more)
                    })
                    .collect();
                all.push(back(Page::Main));
                all
            }
        }
    }

    /// Logo abaixo dos quadros gerados, quando ligados: se funcionam, em números.
    fn pace_line(&self, setting: &Setting) -> Option<Line> {
        let off = match setting.usual.first()?.0.as_str() {
            "frames" => "\"game\"",
            "ratio" => "\"off\"",
            _ => return None,
        };
        let chosen = &setting
            .choices
            .get(setting.now(&self.file))?
            .writes
            .first()?
            .1;
        let (value, hint) =
            (self.pace.filter(|_| chosen != off)?).words(chosen == "\"nvidia\"", self.vr);
        Some(line(Act::Nothing, "Na tela agora", &value, &hint))
    }

    /// À direita, só um estado ou um atalho. Nunca uma explicação.
    fn main(&self) -> Vec<Line> {
        let opens = |page, now: &str| line(Act::Open(page), &self.title(page), now, "");
        let does = |order, label, now: &str| line(Act::Do(order), label, now, "");
        let mut all = Vec::new();
        // A que se usa com pressa, e com o headset na cabeça: já vem escolhida.
        if self.vr {
            all.push(does(Order::Recenter, "Centralizar a vista", ""));
        }
        if !self.catalog.mods.is_empty() {
            all.push(opens(Page::Mods, ""));
        }
        if self.catalog.room {
            let count = |n: usize, one: &str, many: &str| match n {
                1 => format!("1 {one}"),
                n => format!("{n} {many}"),
            };
            let now = match &self.room {
                Some(r) if !r.asks.is_empty() => {
                    count(r.asks.len(), "pedido para entrar", "pedidos para entrar")
                }
                Some(r) if r.open && r.people.len() > 1 => {
                    count(r.people.len(), "pessoa", "pessoas")
                }
                Some(r) if r.open => "Aberta, só você".into(),
                Some(_) => "Fechada".into(),
                None => "Abra o ModBridge".to_string(),
            };
            all.push(opens(Page::Room, &now));
        }
        if !self.settings(Page::Video).is_empty() {
            all.push(opens(Page::Video, ""));
        }
        if self.vr {
            if !self.catalog.comfort.is_empty() {
                all.push(opens(Page::Comfort, ""));
            }
            let label = if self.flat {
                "Voltar ao 3D"
            } else {
                "Jogar em tela grande"
            };
            all.push(does(Order::Flat, label, ""));
        }
        if self.catalog.vr {
            let label = if self.vr {
                "Voltar ao monitor"
            } else {
                "Ir para o VR"
            };
            let key = settings::menu_key(&self.file);
            let key = match key {
                _ if self.vr => "Menu + analógico por 2 s".into(),
                key => key.map_or(String::new(), |k| format!("Segure {}", k.name())),
            };
            all.push(does(Order::Swap, label, &key));
        }
        // Com o headset na cabeça não há teclado: os atalhos são os do controle.
        let key = if self.vr {
            "Segure o botão de menu"
        } else {
            ""
        };
        all.push(line(Act::Close, "Fechar", key, ""));
        all
    }

    fn room_lines(&self) -> Vec<Line> {
        let mut all = Vec::new();
        let Some(room) = &self.room else {
            let hint = "É nele que a sala fica";
            all.push(line(Act::Nothing, "Abra o ModBridge", "", hint));
            all.push(line(Act::Open(Page::Main), "Voltar", "", ""));
            return all;
        };
        for a in &room.asks {
            let hint = "Escolha se esta pessoa pode entrar";
            all.push(line(Act::Open(Page::Asked), &wants(&a.name), "", hint));
        }
        for p in &room.people {
            let value = match (p.me, p.ping) {
                (true, _) => "Você".into(),
                (false, Some(ms)) => format!("{ms} ms"),
                (false, None) => "Conectando".to_string(),
            };
            all.push(line(Act::Nothing, &p.name, &value, ""));
        }
        if !room.open {
            let act = if room.can_open {
                Act::Ask(Wish::Open)
            } else {
                Act::Nothing
            };
            let hint = if room.can_open {
                "Para jogar com seus amigos"
            } else {
                "Abra a sala pelo ModBridge"
            };
            all.push(line(act, "Abrir uma sala", "", hint));
        } else {
            if room.can_invite {
                let hint = "Escolha quem convidar na janela da Steam";
                all.push(line(
                    Act::Ask(Wish::Invite),
                    "Convidar pela Steam",
                    "",
                    hint,
                ));
            }
            if room.can_copy {
                let hint = "Cole numa conversa. Quem receber pode pedir para entrar";
                all.push(line(Act::Ask(Wish::Copy), "Copiar o convite", "", hint));
            }
            all.push(line(Act::Open(Page::Leave), "Sair da sala", "", ""));
        }
        all.push(line(Act::Open(Page::Main), "Voltar", "", ""));
        all
    }

    /// Quantas linhas estão à vista.
    pub fn rows(&self) -> usize {
        self.lines().len().min(MOST)
    }

    /// A linha `row` das que estão à vista fica escolhida.
    pub fn point(&mut self, row: usize) {
        if row < self.rows() {
            self.row = self.first + row;
        }
    }

    pub fn key(&mut self, key: Key) -> Option<Order> {
        let page = self.page?;
        let lines = self.lines();
        let count = lines.len();
        // A sala muda sozinha com o menu aberto.
        self.row = self.row.min(count - 1);
        let by = match key {
            Key::Up => count - 1,
            Key::Down => 1,
            Key::Back => {
                self.show(match page {
                    Page::Main => None,
                    Page::Asked | Page::Leave => Some(Page::Room),
                    _ => Some(Page::Main),
                });
                return None;
            }
            Key::Left | Key::Right | Key::Enter => {
                let act = lines[self.row].act.clone();
                return self.act(act, key);
            }
        };
        self.row = (self.row + by) % count;
        None
    }

    fn act(&mut self, act: Act, key: Key) -> Option<Order> {
        if let Act::Change(i) = act {
            let page = self.page?;
            let setting = self.settings(page).get(i)?;
            let count = setting.choices.len();
            let by = if key == Key::Left { count - 1 } else { 1 };
            let to = (setting.now(&self.file) + by) % count;
            let writes = setting.choices.get(to)?.writes.clone();
            return Some(Order::Set(setting.section.clone(), writes));
        }
        if key != Key::Enter {
            return None;
        }
        match act {
            Act::Open(page) => {
                if page == Page::Asked {
                    let who = self.room.as_ref()?.asks.get(self.row)?;
                    self.asked = [who.peer.clone(), who.name.clone()];
                }
                self.show(Some(page));
                None
            }
            Act::Do(order) => {
                self.show(None);
                Some(order)
            }
            Act::Ask(wish) => {
                self.show(Some(Page::Room));
                Some(Order::Room(wish))
            }
            Act::Close => {
                self.show(None);
                None
            }
            Act::Nothing | Act::Change(_) => None,
        }
    }

    pub fn view(&mut self, now: Instant) -> Option<View> {
        if !self.any(now) {
            return None;
        }
        if let Some(left) = self.count {
            let to = match (self.catalog.vr, self.vr) {
                (true, false) => "ir para o VR",
                (true, true) => "voltar ao monitor",
                (false, _) => return Some(View::Note("Este jogo não tem VR".into())),
            };
            return Some(View::Note(format!("Segure mais {left} s para {to}")));
        }
        if let Some((text, _)) = &self.note {
            return Some(View::Note(text.clone()));
        }
        let page = self.page?;
        self.pace = (page == Page::Video)
            .then(|| self.meter.look(now))
            .flatten();
        let lines = self.lines();
        self.row = self.row.min(lines.len() - 1);
        self.first = self
            .first
            .min(self.row)
            .max((self.row + 1).saturating_sub(MOST));
        self.first = self.first.min(lines.len().saturating_sub(MOST));
        let hint = lines[self.row].hint.clone();
        let more = [self.first > 0, self.first + MOST < lines.len()];
        let shown = lines.into_iter().skip(self.first).take(MOST);
        Some(View::Rows {
            title: self.title(page),
            rows: shown.map(|l| l.row).collect(),
            selected: self.row - self.first,
            hint,
            more,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::room::{Asks, Person};
    use crate::settings::Image;

    fn catalog() -> Catalog {
        let image = Image {
            dlss: true,
            latency: true,
            ..Image::default()
        };
        let manifest = r#"{"choices": [{"key": "scenes", "name": "Cenas",
            "hint": "Precisa reabrir o jogo", "values": ["3d", "screen"]}]}"#;
        Catalog {
            vr: true,
            room: true,
            mods: settings::of_manifest(manifest, &[]),
            monitor: settings::monitor(image),
            headset: settings::headset(image),
            comfort: settings::comfort(true, Some(true), "button"),
        }
    }

    fn open(catalog: Catalog) -> Menu {
        let mut m = Menu::new(catalog);
        m.toggle();
        m
    }

    fn seen(m: &mut Menu) -> (Vec<String>, usize, String) {
        match m.view(Instant::now()) {
            Some(View::Rows {
                rows,
                selected,
                hint,
                ..
            }) => (rows.into_iter().map(|r| r.label).collect(), selected, hint),
            other => panic!("{other:?}"),
        }
    }

    /// Anda até a linha e confirma.
    fn pick(m: &mut Menu, label: &str) -> Option<Order> {
        for _ in 0..30 {
            let (rows, at, _) = seen(m);
            if rows[at] == label {
                return m.key(Key::Enter);
            }
            assert_eq!(m.key(Key::Down), None);
        }
        panic!("sem {label}: {:?}", seen(m).0);
    }

    #[test]
    fn each_place_has_its_own_rows() {
        let mut m = open(catalog());
        assert_eq!(
            seen(&mut m).0,
            [
                "Configuração do mod",
                "Sala co-op",
                "Configuração de vídeo",
                "Ir para o VR",
                "Fechar"
            ]
        );
        m.vr = true;
        assert_eq!(
            seen(&mut m).0,
            [
                "Centralizar a vista",
                "Configuração do mod",
                "Sala co-op",
                "Configuração de vídeo",
                "Conforto em VR",
                "Jogar em tela grande",
                "Voltar ao monitor",
                "Fechar"
            ]
        );
        m.flat = true;
        assert_eq!(seen(&mut m).0[5], "Voltar ao 3D");
        // Em VR, abrir e confirmar já centraliza.
        let mut m = Menu::new(catalog());
        m.vr = true;
        m.toggle();
        assert_eq!(m.key(Key::Enter), Some(Order::Recenter));
        // Um jogo sem nada disso ainda abre, e diz por que não troca.
        let mut m = open(Catalog::default());
        assert_eq!(seen(&mut m).0, ["Fechar"]);
        assert_eq!(m.key(Key::Enter), None);
        assert!(!m.is_open());
        m.count(Some(Duration::from_millis(1200)));
        assert_eq!(
            m.view(Instant::now()),
            Some(View::Note("Este jogo não tem VR".into()))
        );
    }

    #[test]
    fn the_first_page_says_only_states_and_the_key() {
        let mut m = open(catalog());
        let right = |m: &mut Menu| match m.view(Instant::now()) {
            Some(View::Rows { rows, hint, .. }) => {
                assert_eq!(hint, "");
                rows.into_iter().map(|r| r.value).collect::<Vec<_>>()
            }
            other => panic!("{other:?}"),
        };
        assert_eq!(right(&mut m), ["", "Abra o ModBridge", "", "Segure F8", ""]);
        m.file = settings::table("[keys]\nhold = \"F9\"\n");
        assert_eq!(right(&mut m)[3], "Segure F9");
        let mut now = room();
        for (asks, people, open, said) in [
            (2, 2, true, "2 pedidos para entrar"),
            (1, 2, true, "1 pedido para entrar"),
            (0, 2, true, "2 pessoas"),
            (0, 1, true, "Aberta, só você"),
            (0, 0, false, "Fechada"),
        ] {
            now.asks = vec![room().asks[0].clone(); asks];
            now.people.truncate(people);
            now.open = open;
            m.room = Some(now.clone());
            assert_eq!(right(&mut m)[1], said);
        }
        m.vr = true;
        let vr = right(&mut m);
        assert_eq!((vr[0].as_str(), vr[2].as_str()), ("", "Fechada"));
        assert!(vr[3..6].iter().all(String::is_empty));
        assert_eq!(
            vr[6..],
            ["Menu + analógico por 2 s", "Segure o botão de menu"]
        );
    }

    /// O título de cada página é o nome da linha que a abre.
    #[test]
    fn a_page_is_called_as_the_row_that_opens_it() {
        let mut m = open(catalog());
        (m.vr, m.room) = (true, Some(room()));
        let title = |m: &mut Menu| match m.view(Instant::now()) {
            Some(View::Rows { title, .. }) => title,
            other => panic!("{other:?}"),
        };
        for path in [
            &["Configuração do mod"][..],
            &["Configuração de vídeo"],
            &["Conforto em VR"],
            &["Sala co-op", "Bia quer entrar"],
            &["Sala co-op", "Sair da sala"],
        ] {
            for row in path {
                pick(&mut m, row);
                assert_eq!(title(&mut m), *row);
            }
            m.toggle();
            m.toggle();
        }
    }

    #[test]
    fn walking_goes_around_and_back_goes_up_one_page() {
        let mut m = open(catalog());
        m.key(Key::Up);
        assert_eq!(seen(&mut m).1, 4);
        m.key(Key::Down);
        assert_eq!(seen(&mut m).1, 0);
        assert_eq!(m.key(Key::Right), None, "uma página só abre com Enter");
        assert_eq!(m.page(), Some(Page::Main));
        pick(&mut m, "Configuração de vídeo");
        m.key(Key::Back);
        assert_eq!(m.page(), Some(Page::Main));
        assert_eq!(seen(&mut m).1, 2, "na linha de onde saiu");
        m.key(Key::Back);
        assert!(!m.is_open() && m.key(Key::Enter).is_none());
    }

    #[test]
    fn made_frames_say_if_they_work_only_when_on() {
        let mut m = open(catalog());
        m.page = Some(Page::Video);
        let now = |m: &Menu| {
            let lines = m.lines();
            let at = lines.iter().position(|l| l.row.label == "Na tela agora")?;
            assert_eq!(lines[at - 1].row.label, "Quadros gerados");
            Some(lines[at].row.value.clone())
        };
        m.pace = Some(Pace {
            now: Some(crate::pace::Rate {
                game: 60,
                made: 59,
                answer: Some(14),
            }),
            instead: false,
            lack: None,
        });
        assert_eq!(now(&m), None, "desligados");
        m.file = settings::table("[monitor]\nframes = \"reprojection\"\n");
        assert_eq!(now(&m).unwrap(), "60 / 119 fps, 14 ms");
        m.vr = true;
        assert_eq!(now(&m), None, "em VR a escolha é outra");
        m.file = settings::table("[frames]\nratio = \"nvidia\"\n");
        assert_eq!(now(&m).unwrap(), "60 / 119 fps, 14 ms");
        m.pace = None;
        assert_eq!(now(&m), None, "ninguém conta neste processo");
    }

    #[test]
    fn a_setting_goes_both_ways_and_says_when_it_is_for_later() {
        let mut m = open(catalog());
        pick(&mut m, "Configuração do mod");
        assert_eq!(seen(&mut m).2, "Precisa reabrir o jogo");
        let set = |v: &str| Some(Order::Set("game".into(), vec![("scenes".into(), v.into())]));
        assert_eq!(m.key(Key::Enter), set("\"screen\""));
        m.key(Key::Back);
        pick(&mut m, "Configuração de vídeo");
        // Para trás a partir do primeiro: o último.
        let Some(Order::Set(section, writes)) = m.key(Key::Left) else {
            panic!()
        };
        assert_eq!(
            (section.as_str(), writes[0].1.as_str()),
            ("monitor", "\"ultra\"")
        );
        // Com o DLSS ligado aparece a nitidez.
        let before = seen(&mut m).0.len();
        m.file = settings::table("[monitor]\ndlss = \"ultra\"\ndlss_from = \"mod\"\n");
        assert_eq!(seen(&mut m).0.len(), before + 1);
        // Em VR, as do VR.
        (m.vr, m.file) = (true, Default::default());
        let Some(Order::Set(section, _)) = m.key(Key::Enter) else {
            panic!()
        };
        assert_eq!(section, "dlss");
    }

    fn room() -> Room {
        let person = |name: &str, ping, me| Person {
            name: name.into(),
            ping,
            loss: None,
            me,
        };
        Room {
            open: true,
            people: vec![person("Leo", None, true), person("Ana", Some(75), false)],
            asks: vec![Asks {
                peer: "p7".into(),
                name: "Bia".into(),
            }],
            can_open: false,
            can_invite: true,
            can_copy: true,
        }
    }

    #[test]
    fn the_room_is_answered_and_left_only_with_a_yes() {
        let mut m = open(catalog());
        pick(&mut m, "Sala co-op");
        assert_eq!(seen(&mut m).0[0], "Abra o ModBridge");
        m.room = Some(room());
        assert_eq!(pick(&mut m, "Bia quer entrar"), None);
        assert_eq!(
            pick(&mut m, "Aceitar"),
            Some(Order::Room(Wish::Accept("p7".into())))
        );
        assert_eq!(m.page(), Some(Page::Room));
        assert_eq!(
            pick(&mut m, "Convidar pela Steam"),
            Some(Order::Room(Wish::Invite))
        );
        assert_eq!(pick(&mut m, "Ana"), None);
        assert_eq!(pick(&mut m, "Sair da sala"), None);
        assert_eq!(seen(&mut m).1, 1, "a escolhida é a de ficar");
        assert_eq!(m.key(Key::Enter), None);
        pick(&mut m, "Sair da sala");
        m.key(Key::Up);
        assert_eq!(m.key(Key::Enter), Some(Order::Room(Wish::Leave)));
        // Sem sala, só o que dá.
        m.room = Some(Room {
            can_open: true,
            ..Room::default()
        });
        assert_eq!(seen(&mut m).0, ["Abrir uma sala", "Voltar"]);
        assert_eq!(
            pick(&mut m, "Abrir uma sala"),
            Some(Order::Room(Wish::Open))
        );
    }

    #[test]
    fn a_long_room_scrolls_and_shrinks_without_losing_the_row() {
        let mut m = open(catalog());
        pick(&mut m, "Sala co-op");
        let mut big = room();
        big.people = vec![
            Person {
                name: "X".into(),
                ..Default::default()
            };
            20
        ];
        m.room = Some(big);
        m.key(Key::Up);
        let Some(View::Rows {
            rows,
            selected,
            more,
            ..
        }) = m.view(Instant::now())
        else {
            panic!()
        };
        assert_eq!(
            (rows.len(), selected, more),
            (MOST, MOST - 1, [true, false])
        );
        m.point(0);
        let Some(View::Rows { selected, .. }) = m.view(Instant::now()) else {
            panic!()
        };
        assert_eq!(selected, 0);
        m.room = Some(Room::default());
        assert_eq!(seen(&mut m).0.len(), 2);
        assert!(m.key(Key::Enter).is_none());
    }

    #[test]
    fn the_count_and_a_note_show_with_the_menu_closed() {
        let mut m = Menu::new(catalog());
        let now = Instant::now();
        assert!(m.view(now).is_none());
        m.count(Some(Duration::from_millis(1900)));
        assert_eq!(
            m.view(now),
            Some(View::Note(
                "Segure mais 2 s para ir ao VR".replace("ir ao", "ir para o")
            ))
        );
        m.count(None);
        m.note("Sem headset", now);
        assert_eq!(m.view(now), Some(View::Note("Sem headset".into())));
        assert!(m.view(now + NOTE).is_none());
    }
}
