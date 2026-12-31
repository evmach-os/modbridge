//! Quem escuta: a tecla do menu, as letras com ela, e o teclado, o mouse e o controle enquanto o menu está aberto. Uma thread só, que
//! olha o estado das teclas; o jogo segue recebendo tudo, menos o que é do menu.
//!
//! O jogo também usa essas teclas. Por isso, **só enquanto a tecla do menu está apertada ou o menu está aberto**, um gancho na fila de
//! mensagens do jogo apaga o que não é dele, e o [`quiet`] responde às perguntas diretas. Os dois somem sozinhos se esta thread parar.
//!
//! O gancho de teclado do Windows (`WH_KEYBOARD_LL`) não serve: ele não é chamado para um processo que lê o teclado por entrada direta
//! (`RegisterRawInputDevices`), como fazem os jogos.

use std::sync::atomic::{AtomicBool, Ordering::*};
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::thread::JoinHandle;
use std::time::{Duration, Instant};

use mb_loader::quiet;
use windows::Win32::Foundation::{HWND, LPARAM, LRESULT, POINT, RECT, WPARAM};
use windows::Win32::Graphics::Gdi::ScreenToClient;
use windows::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryW};
use windows::Win32::System::Threading::GetCurrentProcessId;
use windows::Win32::UI::Input::KeyboardAndMouse::GetAsyncKeyState;
use windows::Win32::UI::Input::{
    GetRawInputData, HRAWINPUT, RAWINPUT, RAWINPUTHEADER, RID_INPUT, RIM_TYPEKEYBOARD,
};
use windows::Win32::UI::WindowsAndMessaging::*;
use windows::core::{s, w};

use crate::code::Key as Code;
use crate::menu::Key;
use crate::store;
use crate::tap::{Press, Said};
use crate::{Event, LOOK, Shared, carry, lock, point, press, reread, with};

/// Bem menos que o tempo entre uma tecla e a outra.
const POLL: Duration = Duration::from_millis(10);
/// O que ainda está apertado quando o menu fecha continua escondido até subir. Passado isto, desiste.
const RELEASE: Duration = Duration::from_secs(3);
/// Depois de tudo solto, tempo para o jogo passar pelas mensagens que faltam.
const DRAIN: Duration = Duration::from_millis(100);
/// Uma seta segurada: quando começa a repetir, e de quanto em quanto.
const FIRST: Duration = Duration::from_millis(400);
const AGAIN: Duration = Duration::from_millis(110);
/// Sem controle ligado, de quanto em quanto tempo procurar um: perguntar por um que não existe é lento.
const NO_PAD: Duration = Duration::from_secs(2);
/// O analógico fora do meio, de 0 a 32767.
const STICK: i16 = 18000;

/// O que esconder do jogo desde que a tecla do menu foi apertada, até tudo ser solto.
#[derive(Debug, Default)]
struct Hide {
    keys: Vec<u16>,
    /// Letras cuja descida o jogo não viu.
    held: Vec<u16>,
    /// A tecla do menu já foi solta: nada novo é escondido.
    released: bool,
}

impl Hide {
    /// Uma tecla desceu ou subiu na fila do jogo. Devolve se ele não deve vê-la.
    fn key(&mut self, code: u16, up: bool) -> bool {
        let ours = self.held.contains(&code);
        if up {
            self.held.retain(|k| *k != code);
            return ours;
        }
        if ours {
            return true; // repetição automática
        }
        let hide = !self.released && self.keys.contains(&code);
        if hide {
            self.held.push(code);
        }
        hide
    }
}

/// Teclas que desceram desde a última olhada. Uma que já estava apertada no começo não conta.
struct Edges(Vec<(Option<u16>, bool)>);

impl Edges {
    fn new(keys: impl IntoIterator<Item = Option<u16>>, down: impl Fn(u16) -> bool) -> Self {
        let now = |k: Option<u16>| (k, k.is_some_and(&down));
        Self(keys.into_iter().map(now).collect())
    }

    fn update(&mut self, down: impl Fn(u16) -> bool) -> Option<usize> {
        let mut pressed = None;
        for (i, (key, was)) in self.0.iter_mut().enumerate() {
            let now = key.is_some_and(&down);
            if now && !*was {
                pressed = Some(i);
            }
            *was = now;
        }
        pressed
    }

    fn any_down(&self) -> bool {
        self.0.iter().any(|k| k.1)
    }
}

/// Lido pelo gancho, na thread do jogo.
static HIDE: Mutex<Option<Hide>> = Mutex::new(None);

fn hide() -> MutexGuard<'static, Option<Hide>> {
    HIDE.lock().unwrap_or_else(PoisonError::into_inner)
}

/// A tecla de uma mensagem do teclado: código e se subiu.
///
/// # Safety
/// `msg` é uma mensagem que acabou de sair da fila desta thread.
unsafe fn key_of(msg: &MSG) -> Option<(u16, bool)> {
    match msg.message {
        WM_KEYDOWN | WM_SYSKEYDOWN => Some((msg.wParam.0 as u16, false)),
        WM_KEYUP | WM_SYSKEYUP => Some((msg.wParam.0 as u16, true)),
        WM_INPUT => {
            let mut input = RAWINPUT::default();
            let mut size = size_of::<RAWINPUT>() as u32;
            // SAFETY: destino com o tamanho informado. Ler não consome: o jogo ainda pode ler a mesma entrada.
            unsafe {
                let read = quiet::really(|| {
                    GetRawInputData(
                        HRAWINPUT(msg.lParam.0 as *mut _),
                        RID_INPUT,
                        Some((&raw mut input).cast()),
                        &mut size,
                        size_of::<RAWINPUTHEADER>() as u32,
                    )
                });
                if read == u32::MAX || input.header.dwType != RIM_TYPEKEYBOARD.0 {
                    return None;
                }
                let key = input.data.keyboard;
                Some((key.VKey, u32::from(key.Flags) & RI_KEY_BREAK != 0))
            }
        }
        _ => None,
    }
}

/// Com o menu aberto, esta mensagem é dele? As de soltar passam, e as teclas do sistema também. A entrada direta quem cala é o [`quiet`].
fn of_menu(message: u32, code: usize, shift: bool) -> bool {
    match message {
        WM_KEYDOWN => !quiet::passes(code as i32, shift),
        WM_MOUSEMOVE | WM_MOUSEWHEEL | WM_MOUSEHWHEEL | WM_LBUTTONDOWN | WM_LBUTTONDBLCLK
        | WM_RBUTTONDOWN | WM_RBUTTONDBLCLK | WM_MBUTTONDOWN | WM_MBUTTONDBLCLK
        | WM_XBUTTONDOWN | WM_XBUTTONDBLCLK => true,
        _ => false,
    }
}

/// Roda na thread do jogo, quando ele tira uma mensagem da fila.
unsafe extern "system" fn message(code: i32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    if code >= 0 {
        // SAFETY: com `code` >= 0, o Windows entrega uma MSG válida e que pode ser mudada.
        unsafe {
            let msg = &mut *(lparam.0 as *mut MSG);
            let letter = key_of(msg)
                .is_some_and(|(key, up)| hide().as_mut().is_some_and(|h| h.key(key, up)));
            if letter || quiet::on() && of_menu(msg.message, msg.wParam.0, down(0x10)) {
                if msg.message == WM_INPUT {
                    // O Windows libera a entrada direta aqui, já que o jogo não vai fazer isso.
                    DefWindowProcW(msg.hwnd, msg.message, msg.wParam, msg.lParam);
                }
                msg.message = WM_NULL;
            }
        }
    }
    // SAFETY: repassa os mesmos argumentos.
    unsafe { CallNextHookEx(None, code, wparam, lparam) }
}

struct Hook(HHOOK);

impl Hook {
    /// Na janela da frente, que é do jogo. `None` = o atalho funciona assim mesmo; só que o jogo também vê a tecla.
    fn new() -> Option<Self> {
        // SAFETY: a thread é a de uma janela deste processo, e a função do gancho nunca é descarregada.
        unsafe {
            let thread = GetWindowThreadProcessId(front()?, None);
            SetWindowsHookExW(WH_GETMESSAGE, Some(message), None, thread).ok()
        }
        .map(Self)
    }
}

impl Drop for Hook {
    fn drop(&mut self) {
        // SAFETY: gancho instalado por esta thread e ainda não removido.
        let _ = unsafe { UnhookWindowsHookEx(self.0) };
    }
}

fn down(key: u16) -> bool {
    #[cfg(debug_assertions)]
    if let Some(all) = pretend::now() {
        return all.contains(&key);
    }
    // SAFETY: consulta sem ponteiros.
    quiet::really(|| unsafe { GetAsyncKeyState(i32::from(key)) < 0 })
}

/// A janela da frente, se é deste processo.
fn front() -> Option<HWND> {
    let mut process = 0;
    // SAFETY: destino válido.
    unsafe {
        let window = GetForegroundWindow();
        GetWindowThreadProcessId(window, Some(&mut process));
        (process == GetCurrentProcessId()).then_some(window)
    }
}

fn focused() -> bool {
    #[cfg(debug_assertions)]
    if pretend::now().is_some() {
        return true;
    }
    front().is_some()
}

/// Onde o ponteiro está na janela, de 0 a 1.
fn pointer() -> Option<[f32; 2]> {
    let (window, mut at, mut size) = (front()?, POINT::default(), RECT::default());
    // SAFETY: destinos nossos e janela viva.
    unsafe {
        quiet::really(|| GetCursorPos(&mut at)).ok()?;
        if !ScreenToClient(window, &mut at).as_bool() {
            return None;
        }
        GetClientRect(window, &mut size).ok()?;
    }
    let part = |v: i32, all: i32| v as f32 / all.max(1) as f32;
    Some([part(at.x, size.right), part(at.y, size.bottom)])
}

/// O controle comum, lido como o jogo o leria.
struct Pad {
    read: Option<unsafe extern "system" fn(u32, *mut [u16; 8]) -> u32>,
    missing: Option<Instant>,
}

impl Pad {
    fn new() -> Self {
        // SAFETY: função pública do Windows, com a assinatura do XInput; o estado tem 16 bytes.
        let read = unsafe {
            let library = LoadLibraryW(w!("xinput1_4.dll")).ok();
            library
                .and_then(|l| GetProcAddress(l, s!("XInputGetState")))
                .map(|f| std::mem::transmute::<unsafe extern "system" fn() -> isize, _>(f))
        };
        Self {
            read,
            missing: None,
        }
    }

    /// O que está apertado, na ordem de [`WAYS`].
    fn now(&mut self) -> [bool; 6] {
        let Some(read) = self.read else {
            return [false; 6];
        };
        if self.missing.is_some_and(|t| t.elapsed() < NO_PAD) {
            return [false; 6];
        }
        let mut state = [0u16; 8];
        // SAFETY: destino com o tamanho do estado do XInput.
        if quiet::really(|| unsafe { read(0, &mut state) }) != 0 {
            self.missing = Some(Instant::now());
            return [false; 6];
        }
        self.missing = None;
        ways_of(&state)
    }
}

/// O pacote ocupa os dois primeiros números; depois vêm os botões, os gatilhos e o analógico esquerdo.
fn ways_of(state: &[u16; 8]) -> [bool; 6] {
    let on = |bit: u16| state[2] & bit != 0;
    let [x, y] = [state[4], state[5]].map(u16::cast_signed);
    [
        on(0x0001) || y > STICK,
        on(0x0002) || y < -STICK,
        on(0x0004) || x < -STICK,
        on(0x0008) || x > STICK,
        on(0x1000),
        on(0x2000),
    ]
}

const WAYS: [Key; 6] = [
    Key::Up,
    Key::Down,
    Key::Left,
    Key::Right,
    Key::Enter,
    Key::Back,
];
/// As setas, Enter e Esc, na mesma ordem; e os dois botões do mouse.
const BOARD: [u16; 6] = [0x26, 0x28, 0x25, 0x27, 0x0D, 0x1B];
const CLICKS: [u16; 2] = [0x01, 0x02];

/// O que anda pelo menu: qualquer dos aparelhos, com a seta segurada repetindo.
struct Walk {
    pad: Pad,
    was: [bool; 6],
    clicks: [bool; 2],
    since: [Option<Instant>; 6],
    at: Option<[f32; 2]>,
}

impl Walk {
    /// Tudo como apertado: o que abriu o menu, ou já estava assim, não conta.
    fn new() -> Self {
        Self {
            pad: Pad::new(),
            was: [true; 6],
            clicks: [true; 2],
            since: [None; 6],
            at: None,
        }
    }

    fn read(&mut self, pads: bool) -> [bool; 6] {
        let pad = if pads { self.pad.now() } else { [false; 6] };
        std::array::from_fn(|i| down(BOARD[i]) || pad[i])
    }

    /// As teclas deste passo.
    fn keys(&mut self, now: Instant, read: [bool; 6]) -> Vec<Key> {
        let mut out = Vec::new();
        for (i, is) in read.into_iter().enumerate() {
            let was = std::mem::replace(&mut self.was[i], is);
            if is && !was {
                self.since[i] = Some(now + FIRST);
                out.push(WAYS[i]);
            } else if !is {
                self.since[i] = None;
            } else if i < 4
                && let Some(next) = self.since[i].filter(|t| *t <= now)
            {
                self.since[i] = Some(next + AGAIN);
                out.push(WAYS[i]);
            }
        }
        out
    }

    /// Mexer o ponteiro escolhe a linha; um clique nela confirma, e o botão direito volta.
    fn mouse(&mut self) -> Vec<Key> {
        let clicks = CLICKS.map(down);
        let was = std::mem::replace(&mut self.clicks, clicks);
        let now = pointer();
        let moved = now != std::mem::replace(&mut self.at, now);
        let left = clicks[0] && !was[0];
        let row = now.filter(|_| moved || left).and_then(row_at);
        if let Some(row) = row {
            point(row);
        }
        let mut out = Vec::new();
        out.extend((left && row.is_some()).then_some(Key::Enter));
        out.extend((clicks[1] && !was[1]).then_some(Key::Back));
        out
    }

    fn any_down(&mut self, pads: bool) -> bool {
        self.read(pads).contains(&true) || CLICKS.into_iter().any(down)
    }
}

fn row_at(at: [f32; 2]) -> Option<usize> {
    with(|s| {
        let view = s.menu.view(Instant::now())?;
        crate::draw::hit(&view, s.screen, at)
    })?
}

/// A letra e o nome dela em `[keys]`.
pub type Letter = (&'static str, Code);

/// A tecla do menu e as letras, como o arquivo as diz.
fn wished(s: &Shared, letters: &[Letter]) -> (Option<u16>, Vec<Option<u16>>) {
    let file = &s.menu.file;
    let read = |name: &str, usual| crate::settings::key(file, name, usual).map(|c| c.0);
    let hold = crate::settings::menu_key(file).map(|c| c.0);
    (
        hold,
        letters.iter().map(|(n, c)| read(n, Some(*c))).collect(),
    )
}

/// A thread. Soltar encerra, e o jogo recebe tudo de volta.
pub struct Listener {
    stop: Arc<AtomicBool>,
    thread: Option<JoinHandle<()>>,
}

impl Listener {
    /// Depois de [`crate::setup`]. `letters`: as teclas que valem com a do menu segurada.
    pub fn start(letters: Vec<Letter>) -> std::io::Result<Self> {
        let stop = Arc::new(AtomicBool::new(false));
        let flag = stop.clone();
        let thread = std::thread::Builder::new()
            .name("modbridge-teclas".into())
            .spawn(move || {
                let mut letters = letters;
                letters.push((crate::perf::SECTION, Code(crate::perf::LETTER)));
                let mut ears = Ears::new(letters);
                while !flag.load(Acquire) {
                    ears.step(Instant::now());
                    std::thread::sleep(POLL);
                }
            })?;
        Ok(Self {
            stop,
            thread: Some(thread),
        })
    }

    /// Até o jogo fechar.
    pub fn forever(self) {
        std::mem::forget(self);
    }
}

impl Drop for Listener {
    fn drop(&mut self) {
        self.stop.store(true, Release);
        if let Some(t) = self.thread.take() {
            let _ = t.join();
        }
    }
}

struct Ears {
    letters: Vec<Letter>,
    hold: Option<u16>,
    codes: Vec<Option<u16>>,
    looked: Option<Instant>,
    press: Press,
    was: bool,
    /// As letras, desde que a tecla do menu desceu.
    edges: Option<Edges>,
    /// Quando ela foi solta com uma letra usada.
    ending: Option<Instant>,
    used: bool,
    counting: bool,
    walk: Option<Walk>,
    /// O menu fechou, e algo ainda está apertado.
    closed: Option<Instant>,
    hook: Option<Hook>,
}

impl Drop for Ears {
    fn drop(&mut self) {
        quiet::give_back();
        *hide() = None;
    }
}

impl Ears {
    fn new(letters: Vec<Letter>) -> Self {
        Self {
            letters,
            hold: None,
            codes: Vec::new(),
            looked: None,
            press: Press::default(),
            was: true,
            edges: None,
            ending: None,
            used: false,
            counting: false,
            walk: None,
            closed: None,
            hook: None,
        }
    }

    fn step(&mut self, now: Instant) {
        if self.looked.is_none_or(|t| now - t >= LOOK) {
            self.looked = Some(now);
            reread();
            if let Some((hold, codes)) = with(|s| wished(s, &self.letters)) {
                (self.hold, self.codes) = (hold, codes);
            }
        }
        let is = self.hold.is_some_and(down);
        // Nada apertado e nada aberto: é quase sempre, e aqui acaba.
        if !is && !self.was && self.idle() {
            return self.press_step(now, false, false, false);
        }
        let front = focused();
        if is && !self.was && front {
            self.begin();
        }
        self.was = is;
        let letter = self.edges.as_mut().and_then(|e| e.update(down));
        let letter = letter.filter(|_| is && front && self.ending.is_none());
        self.press_step(now, is, front, letter.is_some());
        if let Some(i) = letter {
            self.used = true;
            // A última é a do painel de desempenho, que se resolve aqui.
            if i + 1 == self.letters.len() {
                crate::perf::next();
            } else {
                tell(Event::Letter(i));
            }
        }
        self.end_letters(now, is && front);
        self.follow_menu(now, front);
        if self.idle() {
            self.hook = None;
        }
    }

    fn idle(&self) -> bool {
        self.edges.is_none() && self.walk.is_none() && !crate::is_open()
    }

    fn begin(&mut self) {
        self.edges = Some(Edges::new(self.codes.iter().copied(), down));
        (self.ending, self.used) = (None, false);
        *hide() = Some(Hide {
            keys: self.codes.iter().flatten().copied().collect(),
            ..Hide::default()
        });
        if self.hook.is_none() {
            self.hook = Hook::new();
        }
    }

    /// Uma letra pode continuar apertada depois da tecla do menu.
    fn end_letters(&mut self, now: Instant, holding: bool) {
        let Some(edges) = &self.edges else { return };
        if holding && self.ending.is_none() {
            return;
        }
        let since = *self.ending.get_or_insert(now);
        if let Some(h) = hide().as_mut() {
            h.released = true;
        }
        let waits = edges.any_down() && now - since < RELEASE || now - since < DRAIN;
        if !(self.used && waits) {
            self.edges = None;
            *hide() = None;
        }
    }

    fn press_step(&mut self, now: Instant, is: bool, front: bool, letter: bool) {
        self.was = is;
        let said = self.press.step(now, is, front, letter);
        let left = match said {
            Said::Left(left) => Some(left),
            _ => None,
        };
        if left.is_some() || std::mem::take(&mut self.counting) {
            self.counting = left.is_some();
            with(|s| s.menu.count(left));
        }
        match said {
            Said::Tap if store::open() => {}
            Said::Tap => {
                with(|s| {
                    s.menu.toggle();
                    s.by_hand = false;
                });
            }
            Said::Swap => {
                crate::close();
                carry(crate::Order::Swap);
            }
            _ => {}
        }
    }

    /// O menu aberto fica com o teclado; fechado, devolve assim que nada dele estiver apertado.
    fn follow_menu(&mut self, now: Instant, front: bool) {
        let (open, by_hand, worn) =
            with(|s| (s.menu.is_open(), s.by_hand, s.worn && s.menu.vr)).unwrap_or_default();
        if open && !by_hand && (!front || store::open()) {
            // Outro programa, ou a Steam: o teclado é deles.
            crate::close();
            quiet::give_back();
            (self.walk, self.closed) = (None, None);
            return;
        }
        if open && by_hand && !front {
            // No headset, quem anda pelo menu são os controles.
            quiet::give_back();
            self.walk = None;
            return;
        }
        if open {
            self.closed = None;
            if self.walk.is_none() {
                self.walk = Some(Walk::new());
                if self.hook.is_none() {
                    self.hook = Hook::new();
                }
            }
            let kept = quiet::keep();
            if let Err(e) = kept {
                static ONCE: std::sync::Once = std::sync::Once::new();
                ONCE.call_once(|| crate::cannot(&format!("o jogo ainda vê parte do teclado: {e}")));
            }
            let Some(walk) = &mut self.walk else { return };
            let read = walk.read(!worn);
            let mut keys = walk.keys(now, read);
            if !worn {
                keys.extend(walk.mouse());
            }
            keys.into_iter().for_each(press);
            return;
        }
        let Some(walk) = &mut self.walk else { return };
        let since = *self.closed.get_or_insert(now);
        let busy = front && now - since < RELEASE && walk.any_down(!worn);
        if busy || front && now - since < DRAIN {
            let _ = quiet::keep();
        } else {
            quiet::give_back();
            (self.walk, self.closed) = (None, None);
        }
    }
}

fn tell(event: Event) {
    let to = lock().as_ref().and_then(|s| s.tell.clone());
    if let Some(to) = to {
        to(event);
    }
}

/// Nas provas do jogo aberto, sem tocar no teclado da pessoa: `MODBRIDGE_TECLAS` diz um arquivo, e cada linha dele é
/// `espera_ms tecla segura_ms`, com a tecla em hexadecimal, a partir do fim da anterior; com `junto` no fim, do começo dela. Mudar o arquivo começa de novo. Enquanto o
/// roteiro corre, o jogo vale como o da frente.
#[cfg(debug_assertions)]
mod pretend {
    use super::*;

    struct Script {
        seen: Option<std::time::SystemTime>,
        looked: Option<Instant>,
        began: Instant,
        /// De quando até quando, e a tecla.
        all: Vec<(Duration, Duration, u16)>,
    }

    static SCRIPT: Mutex<Option<Script>> = Mutex::new(None);

    pub fn read(text: &str) -> Vec<(Duration, Duration, u16)> {
        let (mut at, mut last) = (Duration::ZERO, Duration::ZERO);
        let line = |line: &str| {
            let mut parts = line.split_whitespace();
            let wait = Duration::from_millis(parts.next()?.parse().ok()?);
            let key = u16::from_str_radix(parts.next()?, 16).ok()?;
            let hold = Duration::from_millis(parts.next()?.parse().ok()?);
            // `junto`: enquanto a anterior está apertada, a partir do começo dela.
            if parts.next() == Some("junto") {
                return Some((last + wait, last + wait + hold, key));
            }
            last = at + wait;
            at = last + hold;
            Some((last, at, key))
        };
        text.lines().filter_map(line).collect()
    }

    /// As teclas apertadas agora. `None` = sem roteiro, ou ele acabou.
    pub fn now() -> Option<Vec<u16>> {
        static FILE: std::sync::OnceLock<Option<std::ffi::OsString>> = std::sync::OnceLock::new();
        let file = FILE
            .get_or_init(|| std::env::var_os("MODBRIDGE_TECLAS"))
            .as_ref()?;
        let mut script = SCRIPT.lock().unwrap_or_else(PoisonError::into_inner);
        let script = script.get_or_insert_with(|| Script {
            seen: None,
            looked: None,
            began: Instant::now(),
            all: Vec::new(),
        });
        if script.looked.is_none_or(|t| t.elapsed() > LOOK) {
            script.looked = Some(Instant::now());
            let seen = std::fs::metadata(file).and_then(|m| m.modified()).ok();
            if seen.is_some() && seen != script.seen {
                script.all = read(&std::fs::read_to_string(file).unwrap_or_default());
                (script.seen, script.began) = (seen, Instant::now());
            }
        }
        let at = script.began.elapsed();
        // Um segundo a mais: o fim da última tecla ainda é visto.
        let last = script.all.last()?.1 + Duration::from_secs(1);
        let down = script
            .all
            .iter()
            .filter(|(from, to, _)| (*from..*to).contains(&at));
        (at < last).then(|| down.map(|k| k.2).collect())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const T: u16 = b'T' as u16;
    const V: u16 = b'V' as u16;
    const W: u16 = b'W' as u16;

    fn hiding() -> Hide {
        Hide {
            keys: vec![T, V],
            ..Hide::default()
        }
    }

    #[test]
    fn only_the_letters_of_the_shortcut_are_hidden() {
        let mut h = hiding();
        assert!(h.key(T, false));
        assert!(h.key(T, false), "repetição automática");
        assert!(h.key(T, true));
        assert!(!h.key(W, false) && !h.key(W, true));
        // Já estava apertada antes: o jogo viu descer e tem de ver subir.
        assert!(!h.key(V, true));
        h.key(T, false);
        h.released = true;
        assert!(h.key(T, false), "ainda apertada, continua escondida");
        assert!(!h.key(V, false), "sem a tecla do menu, é do jogo");
        assert!(h.key(T, true) && !h.key(T, false));
    }

    #[test]
    fn each_letter_counts_when_it_goes_down() {
        let mut e = Edges::new([Some(T), Some(V), None], |k| k == V);
        assert_eq!(e.update(|k| k == V), None, "apertada antes");
        assert_eq!(e.update(|k| k == T), Some(0));
        assert_eq!(e.update(|k| k == T), None);
        assert!(e.any_down());
        assert_eq!(e.update(|_| false), None);
        assert_eq!(e.update(|k| k == V), Some(1));
    }

    #[test]
    fn an_arrow_held_repeats_and_enter_does_not() {
        let mut w = Walk::new();
        let start = Instant::now();
        let mut hold = |ms: std::ops::Range<u64>, read: [bool; 6]| {
            let steps = ms.step_by(10).map(|ms| start + Duration::from_millis(ms));
            steps.flat_map(|t| w.keys(t, read)).collect::<Vec<_>>()
        };
        let only = |i: usize| std::array::from_fn(|k| k == i);
        assert!(hold(0..100, only(4)).is_empty(), "o que já estava apertado");
        assert!(hold(100..200, [false; 6]).is_empty());
        assert_eq!(hold(200..500, only(1)), [Key::Down]);
        assert_eq!(hold(500..730, only(1)), [Key::Down; 2]);
        hold(730..800, [false; 6]);
        assert_eq!(hold(800..3000, only(4)), [Key::Enter]);
    }

    #[test]
    fn the_controller_walks_too() {
        let state = |buttons: u16, x: i16, y: i16| {
            let [x, y] = [x, y].map(i16::cast_unsigned);
            ways_of(&[9, 0, buttons, 0, x, y, 0, 0])
        };
        assert_eq!(
            state(0x1000, 0, 0),
            [false, false, false, false, true, false]
        );
        assert_eq!(
            state(0, 0, -30000),
            [false, true, false, false, false, false]
        );
        assert_eq!(
            state(0x2004, 9000, 0),
            [false, false, true, false, false, true]
        );
    }

    #[test]
    fn what_goes_up_and_the_store_keys_pass() {
        assert!(of_menu(WM_KEYDOWN, W.into(), false) && of_menu(WM_LBUTTONDOWN, 0, false));
        assert!(!of_menu(WM_KEYUP, W.into(), false) && !of_menu(WM_LBUTTONUP, 0, false));
        assert!(of_menu(WM_KEYDOWN, 9, false) && !of_menu(WM_KEYDOWN, 9, true));
        assert!(!of_menu(WM_SYSKEYDOWN, W.into(), false) && !of_menu(WM_PAINT, 0, false));
    }

    #[test]
    fn the_file_says_which_keys() {
        let mut shared = Shared {
            menu: crate::menu::Menu::default(),
            file: Default::default(),
            seen: None,
            tell: None,
            by_hand: false,
            worn: false,
            screen: [1920, 1080],
        };
        let letters = [("screen", Code(T)), ("vr", Code(V))];
        let usual = (Some(0x77), vec![Some(T), Some(V)]);
        assert_eq!(wished(&shared, &letters), usual);
        shared.menu.file =
            crate::settings::table("[keys]\nhold = \"f9\"\nvr = \"\"\nscreen = \"??\"\n");
        assert_eq!(wished(&shared, &letters), (Some(0x78), vec![Some(T), None]));
    }

    #[cfg(debug_assertions)]
    #[test]
    fn a_script_says_when_each_key_goes_down() {
        let ms = Duration::from_millis;
        let all = pretend::read("100 77 80\n# nada\n50 28 60\n");
        assert_eq!(all, [(ms(100), ms(180), 0x77), (ms(230), ms(290), 0x28)]);
        let all = pretend::read("100 77 700\n250 53 120 junto\n50 28 60\n");
        assert_eq!(
            all[1..],
            [(ms(350), ms(470), 0x53), (ms(850), ms(910), 0x28)]
        );
    }
}
