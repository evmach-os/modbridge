//! O que aparece por cima da imagem do jogo no monitor, em qualquer versão do DirectX: os avisos de texto no alto e a vida de quem joga
//! junto, à esquerda, sem caixa: só o nome e uma barra fina, com uma sombra leve, mais apagados quando não há novidade.
//!
//! Aqui se decide o que mostrar e se desenha cada folha ([`Sheet`]), com o quanto cada ponto cobre. Quem a mistura na imagem é a placa
//! (`shaders/aviso.hlsl`), pelo `board` no DirectX 12 e pelo `mb-d3d11` no 11: a folha só é refeita quando um texto muda, fora da thread do jogo ([`Order`]), e a força
//! e a vida de cada um ([`Now`]) são números que vão junto a cada quadro.

use std::sync::atomic::{AtomicBool, AtomicU8, Ordering::*};
use std::sync::mpsc::{self, Receiver, Sender, TryRecvError};
use std::sync::{Mutex, MutexGuard, OnceLock, PoisonError};
use std::time::{Duration, Instant};

use mb_vr::math::{Fov, Pose, Vec3};
use windows::Win32::Foundation::COLORREF;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Gdi::{DRAW_TEXT_FORMAT, DT_CENTER, DT_LEFT};
use windows::core::Result;

use crate::canvas::{Canvas, DYING, level, measure};

const BACK: [u8; 3] = [0x14, 0x16, 0x1A];
const INK: [u8; 3] = [0xF2, 0xF3, 0xF5];
const SHADOW: [u8; 3] = [0; 3];
/// Quanto o fundo dos avisos cobre a imagem. A mistura é em luz: aos olhos, num fundo claro, isto parece uns 45%.
const BACK_COVERS: f32 = 0.6;
/// Quantos avisos cabem de uma vez; um a mais tira o mais velho.
const MOST: usize = 4;
/// E quantos podem esperar o jogo voltar.
const MOST_WAITING: usize = 12;
const LETTERS: usize = 400;
const SHORTEST: Duration = Duration::from_secs(4);
const PER_LETTER: Duration = Duration::from_millis(60);
/// Quem ficou na tela por menos do que isto, e mais o tempo das letras, ainda não foi lido.
const NOTICED: Duration = Duration::from_millis(1500);
// Em partes da altura da imagem.
const LETTER: f32 = 1.0 / 36.0;
const MARGIN: f32 = 1.0 / 60.0;
const TOP: f32 = 1.0 / 12.0;
/// O começo da lista de quem joga junto, a largura e a altura de cada um, a letra e a barra.
const MATES_TOP: f32 = 0.3;
const MATE: [f32; 2] = [0.17, 0.036];
const MATE_LETTER: f32 = 1.0 / 66.0;
const MATE_BAR: f32 = 1.0 / 240.0;
/// A largura de um amigo quando a vida vai em cima da cabeça dele, e a folga até ela.
const HEAD_WIDE: f32 = 0.11;
const HEAD_GAP: f32 = 1.0 / 120.0;
/// A letra do painel de desempenho, e quanto o fundo dele cobre, até 255.
const PERF_LETTER: f32 = 1.0 / 54.0;
const PERF_COVERS: u8 = 190;
/// Em partes da largura.
const WIDEST: f32 = 0.5;

/// O máximo de amigos na lista. Mais do que isso não cabe na altura da imagem.
const FRIENDS: usize = 20;
/// Vida cheia e nada de novo por este tempo: a força baixa para `FAINT`.
const CALM: Duration = Duration::from_secs(5);
const FAINT: f32 = 0.45;
const FULL: f32 = 0.995;
/// Quanto leva para apagar e para voltar.
const FADE: Duration = Duration::from_millis(1500);
const WAKE: Duration = Duration::from_millis(250);

/// Quem joga junto: o nome, e a vida de 0 a 1.
#[derive(Clone, Debug, PartialEq)]
pub struct Mate {
    pub name: String,
    pub life: f32,
}

/// O que está escrito na tela: o que faz uma folha ser refeita.
#[derive(Clone, Debug, Default, PartialEq)]
pub struct Shown {
    pub text: String,
    /// O nome de quem joga junto, e se caiu: a lista do canto.
    pub mates: Vec<(String, bool)>,
    /// Os mesmos, em cima da cabeça de cada um.
    pub heads: Vec<(String, bool)>,
    /// O menu do ModBridge, ou um recado dele.
    pub menu: Option<mb_menu::View>,
    /// O painel de desempenho.
    pub perf: Option<mb_menu::perf::Panel>,
}

/// Onde a pessoa quer ver a vida de quem joga junto.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u8)]
pub enum Place {
    #[default]
    Corner = 0,
    Both = 1,
    /// Só em cima da cabeça: quem está fora da vista não aparece.
    Head = 2,
}

impl Place {
    /// O nome dela no `vr.toml`; o que não se conhece é o de costume.
    pub fn named(name: &str) -> Self {
        match name {
            "both" => Self::Both,
            "head" => Self::Head,
            _ => Self::Corner,
        }
    }

    fn now() -> Self {
        match PLACE.load(Relaxed) {
            1 => Self::Both,
            2 => Self::Head,
            _ => Self::Corner,
        }
    }
}

static PLACE: AtomicU8 = AtomicU8::new(0);
/// O corpo de cada um da lista, na ordem dela.
static BODIES: Mutex<Vec<Option<u64>>> = Mutex::new(Vec::new());

/// Muda onde a vida aparece. Só vale em cima da cabeça onde quem desenha sabe onde ela está na imagem (hoje, o `mb-d3d11`).
pub fn place(at: Place) {
    PLACE.store(at as u8, Relaxed);
}

/// O corpo de cada um da última lista de [`mates`], na ordem dela; `None` = ainda não tem um aqui.
pub fn bodies(now: Vec<Option<u64>>) {
    *lock(&BODIES) = now;
}

/// Os corpos a procurar na imagem; vazio = nada vai em cima de cabeça nenhuma.
pub fn wanted_heads() -> Vec<Option<u64>> {
    if Place::now() == Place::Corner || !any() {
        return Vec::new();
    }
    lock(&BODIES).clone()
}

/// Onde este ponto do mundo cai na imagem, de 0 a 1, da esquerda e do alto. `None` = atrás de quem olha, ou fora da imagem.
pub fn seen_at(camera: Pose, fov: Fov, point: Vec3) -> Option<[f32; 2]> {
    let p = camera.inverse().transform_point(point);
    let ahead = -p.z;
    if ahead < 0.1 {
        return None;
    }
    let [left, right, up, down] = [fov.left, fov.right, fov.up, fov.down].map(f32::tan);
    let at = [
        (p.x / ahead - left) / (right - left),
        (up - p.y / ahead) / (up - down),
    ];
    at.iter().all(|v| (0.0..=1.0).contains(v)).then_some(at)
}

/// O que muda sem refazer folha nenhuma, na ordem da lista.
#[repr(C)]
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Now {
    /// A força de cada amigo, de 0 a 1.
    force: [f32; FRIENDS],
    /// A cor da barra dele, e quanto dela está cheio.
    life: [u32; FRIENDS],
}

impl Default for Now {
    fn default() -> Self {
        Self {
            force: [1.0; FRIENDS],
            life: [0; FRIENDS],
        }
    }
}

impl Now {
    /// Só o amigo `i`, na primeira linha: o que a folha de uma cabeça mostra.
    pub fn only(&self, i: usize) -> Self {
        let mut one = Self::default();
        if i < FRIENDS {
            (one.force[0], one.life[0]) = (self.force[i], self.life[i]);
        }
        one
    }

    fn set(&mut self, i: usize, force: f32, life: f32) {
        let [r, g, b] = parts(level(life));
        // Enquanto há algo, aparece algo.
        let least = u8::from(life > 0.0);
        let full = ((life.clamp(0.0, 1.0) * 255.0).round() as u8).max(least);
        if i < FRIENDS {
            self.force[i] = force;
            self.life[i] = u32::from_le_bytes([r, g, b, full]);
        }
    }
}

/// O que mostrar para estes amigos, cada um com a força dele.
pub fn picture(text: &str, all: &[(Mate, f32)]) -> (Shown, Now) {
    picture_in(Place::Corner, text, all)
}

/// O mesmo, com a vida nestes lugares.
pub fn picture_in(place: Place, text: &str, all: &[(Mate, f32)]) -> (Shown, Now) {
    let mut now = Now::default();
    for (i, (mate, force)) in all.iter().enumerate() {
        now.set(i, *force, mate.life);
    }
    let named = |(m, _): &(Mate, f32)| (m.name.clone(), m.life <= 0.0);
    let names: Vec<_> = all.iter().map(named).collect();
    let on = |on: bool| if on { names.clone() } else { Vec::new() };
    let shown = Shown {
        text: text.into(),
        mates: on(place != Place::Head),
        heads: on(place != Place::Corner),
        ..Shown::default()
    };
    (shown, now)
}

/// Quem joga junto, com a última novidade dele.
struct Seen {
    mate: Mate,
    news: Instant,
    /// A força quando foi vista pela última vez.
    force: f32,
    at: Instant,
}

impl Seen {
    fn turn(&mut self, now: Instant) -> f32 {
        let calm = self.mate.life >= FULL && now.duration_since(self.news) >= CALM;
        let past = now.duration_since(self.at).as_secs_f32();
        self.force = fade(self.force, calm, past);
        self.at = now;
        self.force
    }
}

/// A força depois de `past` segundos.
fn fade(force: f32, calm: bool, past: f32) -> f32 {
    let step = |whole: Duration| (1.0 - FAINT) * past / whole.as_secs_f32();
    if calm {
        (force - step(FADE)).max(FAINT)
    } else {
        (force + step(WAKE)).min(1.0)
    }
}

/// A lista nova, com o que já se sabia de cada um. Quem chega acende todos.
fn meet(old: &[Seen], new: Vec<Mate>, now: Instant) -> Vec<Seen> {
    let known = |m: &Mate| old.iter().find(|s| s.mate.name == m.name);
    let joined = new.len() > old.len() || new.iter().any(|m| known(m).is_none());
    let seen = |mate: Mate| {
        let was = known(&mate);
        let same = was.filter(|s| !joined && s.mate.life == mate.life);
        Seen {
            news: same.map_or(now, |s| s.news),
            force: was.map_or(1.0, |s| s.force),
            at: was.map_or(now, |s| s.at),
            mate,
        }
    };
    new.into_iter().map(seen).collect()
}

/// Quanto demora para ler as letras de um aviso.
fn letters_time(text: &str) -> Duration {
    PER_LETTER * text.chars().count() as u32
}

/// Os avisos: até quando cada um fica. Com o jogo ocupado, os novos esperam; dos que estavam na tela, volta só o que não deu tempo de ler.
struct Said {
    all: Vec<(Instant, String)>,
    waiting: Vec<String>,
    held: Option<Instant>,
}

impl Said {
    /// O mesmo aviso de novo não vira outra linha: o que está na tela ganha o tempo inteiro, no lugar dele, e o que espera segue
    /// esperando uma vez só.
    fn add(&mut self, text: String, now: Instant) {
        if let Some((until, _)) = self.all.iter_mut().find(|(_, said)| *said == text) {
            *until = now + SHORTEST + letters_time(&text);
            return;
        }
        if self.waiting.contains(&text) {
            return;
        }
        if self.held.is_some() {
            if self.waiting.len() == MOST_WAITING {
                self.waiting.remove(0);
            }
            return self.waiting.push(text);
        }
        if self.all.len() == MOST {
            self.all.remove(0);
        }
        self.all.push((now + SHORTEST + letters_time(&text), text));
    }

    fn remove(&mut self, text: &str) {
        self.all.retain(|(_, said)| said != text);
        self.waiting.retain(|said| said != text);
    }

    fn hold(&mut self, on: bool, now: Instant) {
        match self.held {
            None if on => {
                self.held = Some(now);
                // Lido: já ficou o tempo de notar e o das letras.
                let unread = |(until, _): &(Instant, String)| now + SHORTEST < *until + NOTICED;
                self.all.retain(unread);
            }
            Some(_) if !on => {
                self.held = None;
                for (until, text) in &mut self.all {
                    *until = now + SHORTEST + letters_time(text);
                }
            }
            _ => {}
        }
    }

    /// Os de agora. Os que esperaram entram conforme há lugar: nenhum tira o outro.
    fn turn(&mut self, now: Instant) -> &[(Instant, String)] {
        if self.held.is_some() {
            return &[];
        }
        self.all.retain(|(until, _)| now < *until);
        while self.all.len() < MOST && !self.waiting.is_empty() {
            let next = self.waiting.remove(0);
            self.add(next, now);
        }
        &self.all
    }

    fn is_empty(&self, now: Instant) -> bool {
        let old = |(until, _): &(Instant, String)| *until <= now && self.held.is_none();
        self.waiting.is_empty() && self.all.iter().all(old)
    }
}

static SAID: Mutex<Said> = Mutex::new(Said {
    all: Vec::new(),
    waiting: Vec::new(),
    held: None,
});
static MATES: Mutex<Vec<Seen>> = Mutex::new(Vec::new());
/// Há algo para mostrar agora, e já houve alguma vez.
static ANY: AtomicBool = AtomicBool::new(false);
static WANTED: AtomicBool = AtomicBool::new(false);
/// O jogo está ocupado: nada nosso por cima.
static HELD: AtomicBool = AtomicBool::new(false);

fn lock<T>(of: &'static Mutex<T>) -> MutexGuard<'static, T> {
    of.lock().unwrap_or_else(PoisonError::into_inner)
}

/// Mostra `text` por alguns segundos, mais para os textos longos.
pub fn say(text: &str) {
    let text: String = text.chars().take(LETTERS).collect();
    lock(&SAID).add(text, Instant::now());
    ANY.store(true, Release);
    WANTED.store(true, Release);
}

/// O aviso com este texto já não vale: sai da tela e do que espera para voltar.
pub fn unsay(text: &str) {
    let text: String = text.chars().take(LETTERS).collect();
    lock(&SAID).remove(&text);
}

/// O jogo mostra uma cena, carrega, ou está sem o HUD dele: nada nosso aparece. Os avisos que chegarem esperam, e o que não deu
/// tempo de ler volta. Pode ser chamado a cada quadro.
pub fn hold(on: bool) {
    if HELD.swap(on, AcqRel) != on {
        lock(&SAID).hold(on, Instant::now());
    }
}

/// Quem joga junto agora. Pode ser chamado a cada quadro; vazio = ninguém.
pub fn mates(now: Vec<Mate>) {
    let mut all = lock(&MATES);
    if !all.iter().map(|s| &s.mate).eq(now.iter()) {
        *all = meet(&all, now, Instant::now());
        ANY.store(true, Release);
        WANTED.store(true, Release);
    }
}

/// Os amigos de agora, para o HUD na mão.
pub(crate) fn friends() -> Vec<Mate> {
    lock(&MATES).iter().map(|s| s.mate.clone()).collect()
}

/// A sala fechou: a lista sai, e a imagem do jogo só continua acompanhada se ainda houver um aviso nela. Um novo a chama de volta.
pub fn close() {
    let said = lock(&SAID);
    lock(&MATES).clear();
    lock(&BODIES).clear();
    if said.is_empty(Instant::now()) {
        ANY.store(false, Release);
        WANTED.store(false, Release);
    }
}

/// Talvez haja algo para mostrar. Custa quase nada.
pub fn any() -> bool {
    ANY.load(Acquire) && !HELD.load(Acquire) || mb_menu::any() || mb_menu::perf::on_screen()
}

/// Já houve o que mostrar neste jogo: vale acompanhar a imagem dele.
pub fn wanted() -> bool {
    WANTED.load(Acquire) || mb_menu::wanted() || mb_menu::perf::on()
}

/// O que está na tela agora, uma linha por aviso, e o que muda sem refazer nada. `None` = nada. `screen`: o tamanho da imagem. O menu
/// aparece mesmo com o jogo ocupado: foi a pessoa que o abriu.
pub fn showing(screen: [u32; 2]) -> Option<(Shown, Now)> {
    let menu = mb_menu::on_monitor(screen);
    if mb_menu::perf::on() {
        tell_dlss();
    }
    let perf = mb_menu::perf::on_monitor(screen);
    let ours = menu.is_some() || perf.is_some();
    let (shown, now) = said_now().or_else(|| ours.then(Default::default))?;
    let shown = Shown {
        menu,
        perf,
        ..shown
    };
    Some((shown, now))
}

fn said_now() -> Option<(Shown, Now)> {
    let mut said = lock(&SAID);
    let mut mates = lock(&MATES);
    let now = Instant::now();
    if said.held.is_some() {
        return None;
    }
    let said = said.turn(now);
    if said.is_empty() && mates.is_empty() {
        ANY.store(false, Release);
        return None;
    }
    let lines: Vec<_> = said.iter().map(|(_, t)| t.as_str()).collect();
    let mates: Vec<_> = (mates.iter_mut())
        .map(|s| (s.mate.clone(), s.turn(now)))
        .collect();
    Some(picture_in(Place::now(), &lines.join("\n"), &mates))
}

/// Por que os avisos não aparecem, para o log.
static TROUBLE: Mutex<Trouble> = Mutex::new(Trouble::New(String::new()));

enum Trouble {
    /// Ainda não contado; vazio = nenhum.
    New(String),
    /// Uma vez basta: senão seria uma linha por quadro.
    Told,
}

impl Trouble {
    fn keep(&mut self, why: String) {
        if matches!(self, Self::New(old) if old.is_empty()) {
            *self = Self::New(why);
        }
    }

    fn tell(&mut self) -> Option<String> {
        match self {
            Self::New(why) if !why.is_empty() => {
                let why = std::mem::take(why);
                *self = Self::Told;
                Some(why)
            }
            _ => None,
        }
    }
}

/// Os avisos não aparecem por isto. O jogo e a imagem seguem sem eles.
pub fn cannot(why: String) {
    lock(&TROUBLE).keep(why);
}

/// O motivo de os avisos não aparecerem, uma vez só.
pub fn trouble() -> Option<String> {
    lock(&TROUBLE).tell()
}

type Job = Box<dyn FnOnce() + Send>;

/// O que está sendo feito na nossa thread.
struct Aside<T>(Receiver<std::result::Result<T, String>>);

impl<T: Send + 'static> Aside<T> {
    fn start(job: impl FnOnce() -> Result<T> + Send + 'static) -> Self {
        static JOBS: OnceLock<Option<Sender<Job>>> = OnceLock::new();
        let jobs = JOBS.get_or_init(|| {
            let (send, jobs) = mpsc::channel::<Job>();
            let work = move || {
                for job in jobs {
                    // Quem espera percebe que a resposta não vem.
                    let _ = std::panic::catch_unwind(std::panic::AssertUnwindSafe(job));
                }
            };
            let name = "modbridge-avisos".to_string();
            let made = std::thread::Builder::new().name(name).spawn(work);
            made.ok().map(|_| send)
        });
        let (send, answer) = mpsc::channel();
        if let Some(jobs) = jobs {
            let _ = jobs.send(Box::new(move || {
                let _ = send.send(job().map_err(|e| e.message()));
            }));
        }
        Self(answer)
    }

    fn done(&self) -> Option<std::result::Result<T, String>> {
        match self.0.try_recv() {
            Ok(done) => Some(done),
            Err(TryRecvError::Empty) => None,
            Err(TryRecvError::Disconnected) => Some(Err("a preparação parou".into())),
        }
    }
}

/// Algo que demora a ser feito, encomendado à nossa thread: quem pede, na do jogo, nunca espera.
pub struct Order<K, T> {
    have: Option<K>,
    going: Option<(K, Aside<T>)>,
}

impl<K, T> Default for Order<K, T> {
    fn default() -> Self {
        Self {
            have: None,
            going: None,
        }
    }
}

impl<K: Clone + PartialEq, T: Send + 'static> Order<K, T> {
    /// Encomenda o de `key`, se ainda não há, e entrega quando fica pronto, uma vez. O que falhou não é tentado de novo com a mesma `key`.
    pub fn turn<J>(
        &mut self,
        key: &K,
        make: impl FnOnce() -> J,
    ) -> Option<std::result::Result<T, String>>
    where
        J: FnOnce() -> Result<T> + Send + 'static,
    {
        let mut news = None;
        if let Some(done) = self.going.as_ref().and_then(|(_, a)| a.done()) {
            let made = self.going.take().map(|(k, _)| k);
            // Feito para o que já mudou: não serve.
            if made.as_ref() == Some(key) {
                (self.have, news) = (made, Some(done));
            }
        }
        if !self.has(key) && self.going.is_none() {
            self.going = Some((key.clone(), Aside::start(make())));
        }
        news
    }

    /// O último entregue é o de `key`.
    pub fn has(&self, key: &K) -> bool {
        self.have.as_ref() == Some(key)
    }
}

/// Como misturar numa imagem deste formato: a ordem das cores para `aviso.hlsl`, e o formato da cópia do pedaço, que a placa também lê
/// como um número só. `None` = não sabemos.
pub fn blend(format: DXGI_FORMAT) -> Option<(u32, DXGI_FORMAT)> {
    Some(match format {
        DXGI_FORMAT_R8G8B8A8_UNORM
        | DXGI_FORMAT_R8G8B8A8_UNORM_SRGB
        | DXGI_FORMAT_R8G8B8A8_TYPELESS => (0, DXGI_FORMAT_R8G8B8A8_TYPELESS),
        DXGI_FORMAT_B8G8R8A8_UNORM
        | DXGI_FORMAT_B8G8R8A8_UNORM_SRGB
        | DXGI_FORMAT_B8G8R8A8_TYPELESS => (1, DXGI_FORMAT_B8G8R8A8_TYPELESS),
        DXGI_FORMAT_R10G10B10A2_UNORM | DXGI_FORMAT_R10G10B10A2_TYPELESS => {
            (2, DXGI_FORMAT_R10G10B10A2_TYPELESS)
        }
        _ => return None,
    })
}

/// O programa que mistura, para o DirectX 11.
pub const PROGRAM_11: &[u8] = include_bytes!("../shaders/aviso_cs11.cso");

/// As constantes de `aviso.hlsl`.
#[repr(C)]
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Mix {
    pub size: [u32; 2],
    order: u32,
    white: f32,
    first: u32,
    row: u32,
    bar: [u32; 2],
    side: [u32; 2],
    rest: [u32; 2],
    now: Now,
}

impl Mix {
    /// Quantos grupos de 8 x 8 pontos.
    pub fn groups(&self) -> [u32; 2] {
        self.size.map(|v| v.div_ceil(8))
    }

    /// Com a força e as vidas de agora. Os avisos não têm nada disso.
    pub fn with(self, now: &Now) -> Self {
        let now = if self.row > 0 { *now } else { self.now };
        Self { now, ..self }
    }
}

/// Uma folha pronta: o canto dela na imagem, o tamanho e os pontos. Cada um tem o vermelho, o verde, o azul e quanto cobre;
/// e quanto é do contorno do nome, para os fundos quase brancos.
pub struct Sheet {
    pub at: [u32; 2],
    pub size: [u32; 2],
    pub points: Vec<([u8; 4], u32)>,
    /// Vai em cima da cabeça deste amigo: `at` não vale, e o lugar é o de [`Sheet::over`] a cada quadro.
    pub head: Option<usize>,
    /// Só na lista de amigos.
    rows: Rows,
}

/// Onde estão as barras de vida, em pontos: quem as enche é o `aviso.hlsl`.
#[derive(Clone, Copy, Default)]
struct Rows {
    /// Onde começa o primeiro amigo, e a altura de cada um.
    first: u32,
    row: u32,
    /// Onde a barra começa dentro dela, e a altura.
    bar: [u32; 2],
    /// Onde ela começa, da esquerda, e a largura.
    side: [u32; 2],
}

impl Sheet {
    /// O canto de uma folha deste tamanho com a cabeça em `head` ([`seen_at`]), numa imagem de `screen`. `None` = não cabe inteira.
    pub fn over(size: [u32; 2], head: [f32; 2], screen: [u32; 2]) -> Option<[u32; 2]> {
        let [x, y] = std::array::from_fn(|i| head[i] * screen[i] as f32);
        let left = x - size[0] as f32 / 2.0;
        let top = y - size[1] as f32 - screen[1] as f32 * HEAD_GAP;
        if left < 0.0 || top < 0.0 {
            return None;
        }
        let at = [left.round() as u32, top.round() as u32];
        (0..2).all(|i| at[i] + size[i] <= screen[i]).then_some(at)
    }

    /// `order`: a de [`blend`]. `white`: onde fica o branco numa imagem HDR; 0 = imagem comum.
    pub fn mix(&self, order: u32, white: f32) -> Mix {
        Mix {
            size: self.size,
            order,
            white,
            first: self.rows.first,
            row: self.rows.row,
            bar: self.rows.bar,
            side: self.rows.side,
            rest: [0; 2],
            now: Now::default(),
        }
    }
}

/// A conta de `aviso.hlsl` no processador, para os testes conferirem a placa: a cor que o ponto `i` da folha deixa onde havia `before`.
/// `None` = o ponto fica como está.
#[doc(hidden)]
pub fn expected(
    sheet: &Sheet,
    i: usize,
    now: &Now,
    white: f32,
    before: [f32; 3],
) -> Option<[f32; 3]> {
    let light = |v: f32| match v {
        v if white > 0.0 => {
            let p = v.powf(1.0 / 78.84375);
            ((p - 0.8359375).max(0.0) / (18.851_563 - 18.6875 * p)).powf(1.0 / 0.159_301_76)
        }
        v if v <= 0.04045 => v / 12.92,
        v => ((v + 0.055) / 1.055).powf(2.4),
    };
    let stored = |v: f32| match v {
        v if white > 0.0 => {
            let p = v.powf(0.159_301_76);
            ((0.8359375 + 18.851_563 * p) / (1.0 + 18.6875 * p)).powf(78.84375)
        }
        v if v <= 0.003_130_8 => v * 12.92,
        v => 1.055 * v.powf(1.0 / 2.4) - 0.055,
    };
    let ink = |v: u8| light(f32::from(v) / 255.0 * if white > 0.0 { white } else { 1.0 });
    let rows = sheet.rows;
    let [x, y] = [i as u32 % sheet.size[0], i as u32 / sheet.size[0]];
    let mate = y.saturating_sub(rows.first).checked_div(rows.row);
    let (force, life) = mate.map_or((1.0, [0; 4]), |m| {
        let m = (m as usize).min(FRIENDS - 1);
        (now.force[m], now.life[m].to_le_bytes())
    });
    let mut bar = 0.0;
    if life[3] > 0 {
        let [top, tall] = rows.bar;
        let top = (rows.first + mate.unwrap_or(0) * rows.row + top) as i32;
        let full = (rows.side[1] as f32 * f32::from(life[3]) / 255.0).round() as u32;
        let [left, full] = [rows.side[0], full.max(tall)].map(|v| v as i32);
        let area = [left, top, left + full, top + tall as i32];
        bar = 0.85 * inside(area, tall as f32 / 2.0, [x as i32, y as i32]);
    }
    let (point, rim) = sheet.points[i];
    let all = bar + f32::from(point[3]) / 255.0 * (1.0 - bar);
    if all * force <= 0.0 {
        return None;
    }
    let bright = before.iter().sum::<f32>() / 3.0 / if white > 0.0 { white } else { 1.0 };
    let bright = ((bright - 0.5) / 0.2).clamp(0.0, 1.0);
    let rim = rim as f32 / 255.0 * (1.0 - force) * bright * bright * (3.0 - 2.0 * bright);
    Some(std::array::from_fn(|c| {
        let over = ink(point[c]) + (ink(life[c]) - ink(point[c])) * bar / all;
        let was = light(before[c]) * (1.0 - rim);
        stored(was + (over - was) * all * force)
    }))
}

const fn color([r, g, b]: [u8; 3]) -> COLORREF {
    crate::canvas::rgb(r, g, b)
}

fn parts(c: COLORREF) -> [u8; 3] {
    let [r, g, b, _] = c.0.to_le_bytes();
    [r, g, b]
}

/// A folha sendo feita: cada camada cobre as de baixo. O quadrado de um ponto guardado é quase a luz dele, e basta aqui.
struct Page {
    size: [i32; 2],
    /// A luz, já multiplicada por quanto cobre, e quanto cobre.
    points: Vec<[f32; 4]>,
}

impl Page {
    fn new(size: [i32; 2]) -> Self {
        Self {
            size,
            points: vec![[0.0; 4]; (size[0] * size[1]) as usize],
        }
    }

    /// Põe `ink` por cima do ponto `i`.
    fn lay(&mut self, i: usize, ink: [u8; 3], covers: f32) {
        if covers <= 0.0 {
            return;
        }
        let p = &mut self.points[i];
        for (to, c) in p.iter_mut().zip(ink) {
            let c = f32::from(c) / 255.0;
            *to = c * c * covers + *to * (1.0 - covers);
        }
        p[3] = covers + p[3] * (1.0 - covers);
    }

    fn mask(&mut self, mask: &[u8], ink: [u8; 3], most: f32) {
        for (i, m) in mask.iter().enumerate() {
            self.lay(i, ink, f32::from(*m) / 255.0 * most);
        }
    }

    /// Um retângulo de cantos redondos.
    fn block(&mut self, area: [i32; 4], round: f32, ink: [u8; 3], most: f32) {
        let [wide, tall] = self.size;
        let [left, top, right, bottom] = area;
        for y in top.max(0)..bottom.min(tall) {
            for x in left.max(0)..right.min(wide) {
                let covers = inside(area, round, [x, y]) * most;
                self.lay((y * wide + x) as usize, ink, covers);
            }
        }
    }

    /// `rim`: o contorno do nome; vazio = nenhum.
    fn done(self, rim: &[u8], at: [u32; 2], rows: Rows) -> Sheet {
        let point = |p: &[f32; 4]| {
            if p[3] == 0.0 {
                return [0; 4];
            }
            let byte = |v: f32| (v * 255.0 + 0.5) as u8;
            let of = |i: usize| byte((p[i] / p[3]).sqrt());
            [of(0), of(1), of(2), byte(p[3])]
        };
        Sheet {
            at,
            head: None,
            size: self.size.map(|v| v as u32),
            points: (self.points.iter().enumerate())
                .map(|(i, p)| (point(p), rim.get(i).map_or(0, |v| u32::from(*v))))
                .collect(),
            rows,
        }
    }
}

/// Quanto do ponto fica dentro do retângulo de cantos redondos.
fn inside([left, top, right, bottom]: [i32; 4], round: f32, [x, y]: [i32; 2]) -> f32 {
    let away = |v: i32, from: i32, to: i32| {
        let (v, half) = (v as f32 + 0.5, (to - from) as f32 / 2.0);
        ((v - from as f32 - half).abs() - half + round).max(0.0)
    };
    let (x, y) = (away(x, left, right), away(y, top, bottom));
    // Fora dos cantos, que são quase todos.
    if x + y <= round {
        return 1.0;
    }
    (round + 0.5 - x.hypot(y)).clamp(0.0, 1.0)
}

/// Quanto cada ponto é coberto pelas letras, que são brancas no preto.
fn letters(canvas: &Canvas) -> Vec<u8> {
    let points = canvas.pixels().as_chunks::<4>().0.iter();
    points.map(|[_, g, _, _]| *g).collect()
}

/// `mask` espalhada `reach` pontos para cada lado, `gain` vezes mais forte: a sombra que separa as letras de um fundo claro.
fn soft(mask: &[u8], [wide, _]: [i32; 2], reach: i32, gain: f32) -> Vec<u8> {
    let (wide, reach) = (wide as usize, reach as usize);
    // Dividir por quantos entraram na soma, sem a divisão, que é lenta.
    let part = 65536 / (2 * reach as u32 + 1) + 1;
    let mean = |sum: u32| ((sum * part) >> 16) as u8;
    let mut now = mask.to_vec();
    // Duas passadas em cada direção: uma só deixaria a sombra quadrada.
    for _ in 0..2 {
        let from = now.clone();
        for (to, line) in now.chunks_exact_mut(wide).zip(from.chunks_exact(wide)) {
            let mut sum: u32 = line.iter().take(reach).map(|v| u32::from(*v)).sum();
            for (i, to) in to.iter_mut().enumerate() {
                sum += line.get(i + reach).map_or(0, |v| u32::from(*v));
                *to = mean(sum);
                sum -= i.checked_sub(reach).map_or(0, |b| u32::from(line[b]));
            }
        }
        let from = now.clone();
        let lines: Vec<_> = from.chunks_exact(wide).collect();
        let mut sums = vec![0u32; wide];
        let add = |sums: &mut [u32], line: &[u8]| {
            (sums.iter_mut().zip(line)).for_each(|(s, v)| *s += u32::from(*v));
        };
        lines.iter().take(reach).for_each(|l| add(&mut sums, l));
        for (y, to) in now.chunks_exact_mut(wide).enumerate() {
            if let Some(line) = lines.get(y + reach) {
                add(&mut sums, line);
            }
            (to.iter_mut().zip(&sums)).for_each(|(to, s)| *to = mean(*s));
            if let Some(line) = y.checked_sub(reach).map(|b| lines[b]) {
                (sums.iter_mut().zip(line)).for_each(|(s, v)| *s -= u32::from(*v));
            }
        }
    }
    let strong = |v: &u8| (f32::from(*v) * gain).min(255.0) as u8;
    now.iter().map(strong).collect()
}

/// As folhas de `shown` para uma imagem de `screen`. As que não cabem ficam de fora.
pub fn sheets(shown: &Shown, screen: [u32; 2]) -> Result<Vec<Sheet>> {
    let mut all = Vec::new();
    // Primeiro: onde os dois se encontram, o aviso fica por cima.
    if let Some(view) = &shown.menu {
        all.push(menu(view, screen)?);
    }
    if let Some(panel) = &shown.perf {
        all.push(perf(panel, screen)?);
    }
    if !shown.text.is_empty() {
        all.push(write(&shown.text, screen)?);
    }
    if !shown.mates.is_empty() {
        all.push(list(&shown.mates, screen)?);
    }
    for (i, mate) in shown.heads.iter().take(FRIENDS).enumerate() {
        all.push(over_head(mate, i, screen)?);
    }
    all.retain(|s| (0..2).all(|i| s.at[i] + s.size[i] <= screen[i]));
    Ok(all)
}

/// O menu, que cobre tudo o que está embaixo dele.
fn menu(view: &mb_menu::View, screen: [u32; 2]) -> Result<Sheet> {
    let canvas = mb_menu::draw::on_screen(view, screen)?;
    let [left, top, wide, tall] = mb_menu::draw::place(view, screen);
    let points = canvas.pixels().as_chunks::<4>().0.iter();
    Ok(Sheet {
        at: [left, top],
        size: [wide, tall],
        points: points.map(|[b, g, r, _]| ([*r, *g, *b, 255], 0)).collect(),
        head: None,
        rows: Rows::default(),
    })
}

/// O painel de desempenho, no alto à direita: o fundo deixa ver o jogo, e as letras não.
fn perf(panel: &mb_menu::perf::Panel, screen: [u32; 2]) -> Result<Sheet> {
    let letter = (screen[1] as f32 * PERF_LETTER).round().max(14.0) as i32;
    let canvas = mb_menu::draw::panel(panel, letter)?;
    let size = [canvas.size.0, canvas.size.1];
    let margin = (screen[1] as f32 * MARGIN).ceil() as u32;
    let back = parts(mb_menu::draw::BACK);
    let point = |[b, g, r, _]: &[u8; 4]| {
        let ink = [*r, *g, *b];
        let covers = if ink == back { PERF_COVERS } else { 255 };
        ([*r, *g, *b, covers], 0)
    };
    Ok(Sheet {
        at: [screen[0].saturating_sub(size[0] + margin), margin],
        size,
        points: canvas
            .pixels()
            .as_chunks::<4>()
            .0
            .iter()
            .map(point)
            .collect(),
        head: None,
        rows: Rows::default(),
    })
}

/// O que o DLSS do ModBridge faz agora, para o painel.
pub(crate) fn tell_dlss() {
    mb_menu::perf::dlss(mb_dlss::working().map(|s| (s.input, s.mode.name())));
}

/// Os avisos, no alto e no meio, num fundo leve.
fn write(text: &str, screen: [u32; 2]) -> Result<Sheet> {
    let [wide, tall] = screen.map(|v| v as f32);
    let margin = (tall * MARGIN).ceil() as i32;
    let most = (wide * WIDEST) as i32 - 2 * margin;
    let font = ((tall * LETTER).round().max(12.0) as i32, 500);
    let [width, height] = measure(text, most.max(1), font)?;
    let height = height.min((tall / 2.0) as i32);
    let size = [width + 2 * margin, height + 2 * margin];
    let whole = [0, 0, size[0], size[1]];
    let canvas = Canvas::new((size[0] as u32, size[1] as u32))?;
    canvas.fill(whole, color([0; 3]));
    let area = [margin, margin, size[0] - margin, size[1] - margin];
    canvas.lines(text, area, font, color([255; 3]));
    let ink = letters(&canvas);
    let mut page = Page::new(size);
    page.block(whole, margin as f32 * 0.4, BACK, BACK_COVERS);
    page.mask(&soft(&ink, size, reach(tall), 2.0), SHADOW, 0.6);
    page.mask(&ink, INK, 1.0);
    let left = screen[0].saturating_sub(size[0] as u32) / 2;
    Ok(page.done(&[], [left, (tall * TOP) as u32], Rows::default()))
}

/// Até onde vai a sombra das letras.
fn reach(tall: f32) -> i32 {
    (tall / 720.0).round().max(1.0) as i32
}

/// Quem joga junto: o nome em cima da barra de vida, um embaixo do outro, direto na imagem.
fn list(mates: &[(String, bool)], screen: [u32; 2]) -> Result<Sheet> {
    lines(mates, screen, (MATE, DT_LEFT))
}

/// O nome e a barra de um só, mais estreitos e com o nome no meio.
fn over_head(mate: &(String, bool), i: usize, screen: [u32; 2]) -> Result<Sheet> {
    let one = std::slice::from_ref(mate);
    let sheet = lines(one, screen, ([HEAD_WIDE, 0.0], DT_CENTER))?;
    Ok(Sheet {
        at: [0; 2],
        head: Some(i),
        ..sheet
    })
}

/// `mate`: a largura e a altura de cada um, em partes da altura da imagem.
fn lines(
    mates: &[(String, bool)],
    screen: [u32; 2],
    (mate, align): ([f32; 2], DRAW_TEXT_FORMAT),
) -> Result<Sheet> {
    let sides = mate;
    let tall = screen[1] as f32;
    let of = |part: f32| (tall * part).round() as i32;
    let font = (of(MATE_LETTER).max(12), 600);
    // A sobra em volta é da sombra.
    let (near, pad) = (reach(tall), 2 * reach(tall));
    let (name, bar) = (font.0 * 4 / 3, of(MATE_BAR).max(3));
    let (wide, row) = (of(sides[0]), of(sides[1]).max(name + bar + 2 * pad));
    let size = [wide + 2 * pad, row * mates.len() as i32 + pad];
    let canvas = Canvas::new((size[0] as u32, size[1] as u32))?;
    canvas.fill([0, 0, size[0], size[1]], color([0; 3]));
    let [left, right] = [pad, pad + wide];
    for (i, mate) in mates.iter().enumerate() {
        let top = pad + i as i32 * row;
        let text = called(mate, wide, font)?;
        let area = [left, top, right, top + name];
        canvas.text(&text, area, font, color([255; 3]), align);
    }
    let ink = letters(&canvas);
    let bars = |i: usize| {
        let top = pad + i as i32 * row + name;
        [left, top, right, top + bar]
    };
    let mut under = ink.clone();
    for area in (0..mates.len()).map(bars) {
        for y in area[1]..area[3] {
            let start = (y * size[0]) as usize;
            under[start + left as usize..start + right as usize].fill(160);
        }
    }
    let mut page = Page::new(size);
    page.mask(&soft(&under, size, near, 2.4), SHADOW, 0.8);
    for (i, (_, fell)) in mates.iter().enumerate() {
        page.block(bars(i), bar as f32 / 2.0, INK, 0.1);
        let first = ((pad + i as i32 * row) * size[0]) as usize;
        let tone = if *fell { parts(DYING) } else { INK };
        for (at, m) in ink[first..first + (name * size[0]) as usize]
            .iter()
            .enumerate()
        {
            page.lay(first + at, tone, f32::from(*m) / 255.0 * 0.95);
        }
    }
    // Só em volta: a letra continua como é.
    let mut rim = soft(&ink, size, near, 2.4);
    for (rim, ink) in rim.iter_mut().zip(&ink) {
        *rim = (u32::from(*rim) * u32::from(255 - ink) / 255) as u8;
    }
    let at = [MARGIN, MATES_TOP].map(|v| (of(v) - pad).max(0) as u32);
    let rows = Rows {
        first: pad as u32,
        row: row as u32,
        bar: [name as u32, bar as u32],
        side: [left as u32, wide as u32],
    };
    Ok(page.done(&rim, at, rows))
}

/// O nome, ou que ele caiu. Um nome comprido é cortado antes, para o "caiu" aparecer.
fn called((name, fell): &(String, bool), wide: i32, font: (i32, u32)) -> Result<String> {
    if !fell {
        return Ok(name.clone());
    }
    let mut text = format!("{name} caiu");
    let mut name: Vec<char> = name.chars().take(LETTERS).collect();
    while name.len() > 1 && measure(&text, i32::MAX, font)?[0] > wide {
        name.pop();
        text = format!("{}… caiu", name.iter().collect::<String>().trim_end());
    }
    Ok(text)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn mate(name: &str, life: f32) -> Mate {
        Mate {
            name: name.into(),
            life,
        }
    }

    #[test]
    fn the_box_grows_with_the_text_and_lets_the_game_through() {
        let screen = [1920, 1080];
        let short = write("Oi", screen).unwrap();
        let long = write(&"Uma frase comprida. ".repeat(12), screen).unwrap();
        assert!(short.size[0] < long.size[0] && short.size[1] < long.size[1]);
        assert!(long.size[0] <= 960 && long.size[1] < 540);
        assert_eq!(short.points.len() as u32, short.size[0] * short.size[1]);
        // O canto é redondo; a borda é só o fundo, a 60%; dentro há letras claras e inteiras.
        assert_eq!(short.points[0].0[3], 0);
        let edge = short.points[short.size[0] as usize / 2].0;
        assert!(
            edge[3].abs_diff(153) <= 1 && edge[0].abs_diff(BACK[0]) <= 1,
            "{edge:?}"
        );
        assert!(short.points.iter().any(|(p, _)| p[0] > 0xE0 && p[3] > 0xF0));
    }

    #[test]
    fn every_way_of_storing_colors_has_one_copy_format() {
        let of = |f| blend(f).unwrap();
        assert_eq!(
            of(DXGI_FORMAT_R8G8B8A8_UNORM_SRGB),
            (0, DXGI_FORMAT_R8G8B8A8_TYPELESS)
        );
        assert_eq!(
            of(DXGI_FORMAT_B8G8R8A8_UNORM),
            (1, DXGI_FORMAT_B8G8R8A8_TYPELESS)
        );
        assert_eq!(
            of(DXGI_FORMAT_R10G10B10A2_UNORM),
            (2, DXGI_FORMAT_R10G10B10A2_TYPELESS)
        );
        assert!(blend(DXGI_FORMAT_R16G16B16A16_FLOAT).is_none());
        // O cbuffer de aviso.hlsl.
        assert_eq!(size_of::<Mix>(), 52 * 4);
    }

    #[test]
    fn each_friend_has_a_line_and_no_box() {
        let named = |name: &str, fell| (name.to_string(), fell);
        let screen = [2560, 1440];
        let one = list(&[named("Ana", false)], screen).unwrap();
        let two = list(&[named("Ana", false), named("Bia", true)], screen).unwrap();
        assert!(two.size[1] > one.size[1] && two.size[0] == one.size[0]);
        let red = |s: &Sheet| {
            let near = |(p, _): &&([u8; 4], u32)| p[3] > 200 && p[0] > 0xE0 && p[1] < 0x80;
            s.points.iter().filter(near).count()
        };
        assert!(red(&one) == 0 && red(&two) > 0);
        // Sem caixa: a maior parte não cobre quase nada, e o canto, nada.
        let bare = one.points.iter().filter(|(p, _)| p[3] < 40).count();
        assert!(
            bare * 2 > one.points.len(),
            "{bare} de {}",
            one.points.len()
        );
        assert_eq!(one.points[0].0[3], 0);
        // Uma janela pequena demais fica sem elas, em vez de com um pedaço; e nunca há mais amigos do que forças.
        for screen in [[640, 360], [1280, 720], [2560, 1440], [3840, 2160]] {
            let shown = Shown {
                perf: None,
                menu: None,
                text: String::new(),
                mates: vec![named("Ana", false); FRIENDS + 1],
                heads: Vec::new(),
            };
            assert!(sheets(&shown, screen).unwrap().is_empty());
        }
    }

    #[test]
    fn the_life_goes_where_the_person_chose() {
        let all = [(mate("Ana", 1.0), 1.0), (mate("Bia", 0.3), 0.5)];
        let of = |name| {
            let shown = picture_in(Place::named(name), "", &all).0;
            (shown.mates.len(), shown.heads.len())
        };
        assert_eq!(
            ["corner", "both", "head", "?"].map(of),
            [(2, 0), (2, 2), (0, 2), (2, 0)]
        );
        let screen = [2560, 1440];
        let (shown, now) = picture_in(Place::Head, "", &all);
        let sheets = sheets(&shown, screen).unwrap();
        assert_eq!(
            sheets.iter().map(|s| s.head).collect::<Vec<_>>(),
            [Some(0), Some(1)]
        );
        // Cada folha tem uma linha só: a força e a vida vão na primeira.
        let bia = now.only(1);
        assert_eq!((bia.force[0], bia.life[0]), (now.force[1], now.life[1]));
        // No meio, em cima da cabeça; perto da borda, não sai um pedaço.
        let size = sheets[0].size;
        let at = Sheet::over(size, [0.5, 0.5], screen).unwrap();
        assert!(at[0].abs_diff(1280 - size[0] / 2) <= 1 && at[1] + size[1] < 720);
        assert_eq!(Sheet::over(size, [0.01, 0.5], screen), None);
        assert_eq!(Sheet::over(size, [0.5, 0.01], screen), None);
    }

    #[test]
    fn a_head_is_found_in_the_image() {
        let fov = Fov {
            left: -0.7,
            right: 0.7,
            up: 0.4,
            down: -0.4,
        };
        let camera = Pose::new(Vec3::new(5.0, 1.0, 0.0), mb_vr::math::Quat::IDENTITY);
        let seen = |x, y, z| seen_at(camera, fov, Vec3::new(x, y, z));
        let middle = seen(5.0, 1.0, -10.0).unwrap();
        assert!(middle.iter().all(|v| (v - 0.5).abs() < 1e-5), "{middle:?}");
        // À direita e no alto.
        let [x, y] = seen(7.0, 2.0, -10.0).unwrap();
        assert!(x > 0.5 && y < 0.5);
        assert_eq!(seen(5.0, 1.0, 10.0), None, "atrás");
        assert_eq!(seen(50.0, 1.0, -10.0), None, "fora da imagem");
    }

    #[test]
    fn a_wound_changes_the_bar_and_no_sheet() {
        let of = |life| picture("", &[(mate("Ana", life), 1.0)]);
        let ((well, full), (hurt, less)) = (of(1.0), of(0.3));
        assert_eq!(well, hurt);
        let bar = |now: &Now| now.life[0].to_le_bytes();
        assert_eq!(bar(&full), [0x6f, 0xe0, 0x8a, 255]);
        assert_eq!(bar(&less), [0xff, 0xc8, 0x4a, 77]);
        // Quase nada ainda aparece; nada, não, e o nome muda.
        assert_eq!(bar(&of(0.001).1)[3], 1);
        assert_eq!(bar(&of(0.0).1)[3], 0);
        assert_ne!(of(0.0).0, well);
    }

    #[test]
    fn a_long_name_still_says_who_fell() {
        let font = (22, 600);
        let short = called(&("Ana".into(), true), 245, font).unwrap();
        assert_eq!(short, "Ana caiu");
        let long = called(
            &("Um nome comprido demais para caber".into(), true),
            245,
            font,
        )
        .unwrap();
        assert!(
            long.starts_with("Um nome") && long.ends_with("… caiu"),
            "{long}"
        );
    }

    #[test]
    fn who_is_well_fades_and_any_news_brings_it_back() {
        let start = Instant::now();
        let at = |ms| start + Duration::from_millis(ms);
        let mut all = meet(&[], vec![mate("Ana", 1.0), mate("Bia", 0.0)], start);
        // Cinco segundos inteira, e depois aos poucos. Quem caiu não apaga nunca.
        assert_eq!(all[0].turn(at(4900)), 1.0);
        let going = all[0].turn(at(5600));
        assert!(going < 1.0 && going > FAINT, "{going}");
        assert_eq!(all[0].turn(at(8000)), FAINT);
        assert_eq!(all[1].turn(at(60_000)), 1.0);
        // Um golpe: volta em um quarto de segundo, só ela, e ferida fica assim.
        all[0].at = at(60_000);
        let mut all = meet(&all, vec![mate("Ana", 0.6), mate("Bia", 0.0)], at(60_000));
        let back = all[0].turn(at(60_100));
        assert!(back > FAINT && back < 1.0, "{back}");
        assert_eq!(all[0].turn(at(60_300)), 1.0);
        assert_eq!(all[0].turn(at(90_000)), 1.0);
        // Curada, apaga de novo; alguém que entra acende todos.
        let mut all = meet(&all, vec![mate("Ana", 1.0), mate("Bia", 1.0)], at(90_000));
        assert_eq!(all[0].turn(at(99_000)), FAINT);
        let three = vec![mate("Ana", 1.0), mate("Bia", 1.0), mate("Caio", 1.0)];
        let mut all = meet(&all, three, at(99_000));
        assert_eq!([0, 2].map(|i| all[i].turn(at(99_300))), [1.0; 2]);
    }

    #[test]
    fn why_nothing_shows_is_told_once() {
        let mut t = Trouble::New(String::new());
        t.keep("um motivo".into());
        t.keep("outro".into());
        assert_eq!(t.tell().as_deref(), Some("um motivo"));
        t.keep("de novo".into());
        assert_eq!(t.tell(), None);
    }

    #[test]
    fn what_is_ordered_arrives_once_and_nobody_waits() {
        let mut order = Order::<u32, u32>::default();
        let (go, wait) = mpsc::channel::<()>();
        let slow = move || {
            let _ = wait.recv();
            Ok(10)
        };
        assert!(order.turn(&1, || slow).is_none());
        // Mudou enquanto era feito: o velho não serve, e o novo é pedido em seguida.
        go.send(()).unwrap();
        let mut until = |key, answer: Result<u32>| {
            let start = Instant::now();
            loop {
                let answer = answer.clone();
                if let Some(got) = order.turn(&key, || move || answer) {
                    break got;
                }
                assert!(start.elapsed() < Duration::from_secs(10));
                std::thread::sleep(Duration::from_millis(1));
            }
        };
        assert_eq!(until(2, Ok(20)), Ok(20));
        assert!(until(3, Err(windows::core::Error::empty())).is_err());
        // O que falhou não é tentado a cada quadro.
        assert!(order.has(&3) && order.turn(&3, || || Ok(30)).is_none());
        assert!(order.going.is_none());
        // Um pânico vira um motivo, e a thread continua.
        let mut order = Order::<u32, u32>::default();
        while order
            .turn(&1, || || panic!("de propósito"))
            .is_none_or(|r| r.is_ok())
        {}
        while order.turn(&2, || || Ok(7)) != Some(Ok(7)) {}
    }

    #[test]
    fn notices_wait_for_the_scene_and_what_was_read_does_not_return() {
        let start = Instant::now();
        let at = |s| start + Duration::from_secs(s);
        let mut said = Said {
            all: Vec::new(),
            waiting: Vec::new(),
            held: None,
        };
        let texts = |said: &mut Said, now| -> Vec<String> {
            said.turn(now).iter().map(|s| s.1.clone()).collect()
        };
        // Três segundos bastam para o curto; o longo precisa de mais, e o último mal apareceu.
        let long = "um aviso longo ".repeat(6);
        said.add("Bia está com você".into(), start);
        said.add(long.clone(), start);
        said.add("agora".into(), at(2));
        said.hold(true, at(3));
        said.hold(true, at(20));
        for i in 0..3 {
            said.add(format!("na cena {i}"), at(30));
        }
        assert!(texts(&mut said, at(40)).is_empty() && !said.is_empty(at(40)));
        said.hold(false, at(60));
        let now = texts(&mut said, at(60));
        assert_eq!(now, [long.as_str(), "agora", "na cena 0", "na cena 1"]);
        // Voltam com o tempo inteiro, e quem não coube entra quando um sai.
        assert_eq!(texts(&mut said, at(63)).len(), 4);
        let now = texts(&mut said, at(65));
        assert_eq!(now, [long.as_str(), "na cena 2"]);
        assert!(texts(&mut said, at(90)).is_empty() && said.is_empty(at(90)));
        // Logo depois outra cena: nada de velho.
        said.hold(true, at(91));
        said.hold(false, at(92));
        assert!(texts(&mut said, at(92)).is_empty());
    }

    #[test]
    fn the_same_notice_again_only_stays_longer() {
        let start = Instant::now();
        let at = |s| start + Duration::from_secs(s);
        let mut said = Said {
            all: Vec::new(),
            waiting: Vec::new(),
            held: None,
        };
        let texts = |said: &mut Said, now| -> Vec<String> {
            said.turn(now).iter().map(|s| s.1.clone()).collect()
        };
        for s in [0, 3] {
            said.add("não deu".into(), at(s));
        }
        said.add("outro".into(), at(3));
        assert_eq!(texts(&mut said, at(6)), ["não deu", "outro"]);
        assert!(
            texts(&mut said, at(9)).is_empty(),
            "o tempo conta do último"
        );
        // Numa cena: uma vez só, e ele volta depois dela.
        said.add("não deu".into(), at(20));
        said.hold(true, at(20));
        for s in [21, 22] {
            said.add("não deu".into(), at(s));
            said.add("novo".into(), at(s));
        }
        said.hold(false, at(30));
        assert_eq!(texts(&mut said, at(30)), ["não deu", "novo"]);
    }

    #[test]
    fn what_no_longer_holds_does_not_return_after_the_scene() {
        let now = Instant::now();
        let mut said = Said {
            all: Vec::new(),
            waiting: Vec::new(),
            held: None,
        };
        // Dito antes da cena e durante ela.
        said.add("a cena vai começar".into(), now);
        said.add("Bia está com você".into(), now);
        said.hold(true, now);
        said.add("a cena vai começar".into(), now);
        said.remove("a cena vai começar");
        said.hold(false, now);
        let left: Vec<_> = said.turn(now).iter().map(|s| s.1.as_str()).collect();
        assert_eq!(left, ["Bia está com você"]);
        said.remove("Bia está com você");
        assert!(said.is_empty(now));
    }

    #[test]
    fn old_notices_leave_when_there_are_too_many() {
        for i in 0..6 {
            say(&format!("aviso {i}"));
        }
        let (now, _) = showing([1920, 1080]).unwrap();
        assert_eq!(now.text, "aviso 2\naviso 3\naviso 4\naviso 5");
        assert!(any() && wanted());
    }
}
