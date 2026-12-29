//! Os atalhos de teclado, com o jogo em foco: segurar F8 e apertar T (tela), V (VR), D (modo de 3D), G (quadros gerados), O ou P (teste do olho principal);
//! F8 sozinho recentraliza.
//!
//! O jogo também usa essas letras. Por isso, **só enquanto F8 está apertado**, um gancho na fila de mensagens do jogo as
//! apaga antes de ele as ler. No resto do tempo só se consulta o estado do F8.
//!
//! O gancho de teclado do Windows (`WH_KEYBOARD_LL`) não serve: ele não é chamado para um processo que lê o teclado por
//! entrada direta (`RegisterRawInputDevices`), como fazem os jogos.

use std::sync::atomic::{AtomicBool, Ordering::*};
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::thread::JoinHandle;
use std::time::{Duration, Instant};

use windows::Win32::Foundation::{LPARAM, LRESULT, WPARAM};
use windows::Win32::System::Threading::GetCurrentProcessId;
use windows::Win32::UI::Input::KeyboardAndMouse::GetAsyncKeyState;
use windows::Win32::UI::Input::{
    GetRawInputData, HRAWINPUT, RAWINPUT, RAWINPUTHEADER, RID_INPUT, RIM_TYPEKEYBOARD,
};
use windows::Win32::UI::WindowsAndMessaging::{
    CallNextHookEx, DefWindowProcW, GetForegroundWindow, GetWindowThreadProcessId, HHOOK, MSG,
    RI_KEY_BREAK, SetWindowsHookExW, UnhookWindowsHookEx, WH_GETMESSAGE, WM_INPUT, WM_KEYDOWN,
    WM_KEYUP, WM_NULL, WM_SYSKEYDOWN, WM_SYSKEYUP,
};

use crate::config::KeysConfig;

/// De quanto em quanto tempo olhar o F8. Bem menos que o tempo entre uma tecla e a outra.
const POLL: Duration = Duration::from_millis(10);
/// Segurar o F8 mais que isto e soltar não faz nada.
const TAP: Duration = Duration::from_millis(600);
/// Uma letra pode continuar apertada depois do F8. Passado isto, desiste de esperar por ela.
const RELEASE: Duration = Duration::from_secs(3);
/// Depois de tudo solto, tempo para o jogo passar pelas mensagens que faltam.
const DRAIN: Duration = Duration::from_millis(100);

/// Pedido do usuário.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Command {
    /// Liga ou desliga a tela virtual.
    Screen,
    /// Liga ou desliga o VR.
    Vr,
    Recenter,
    /// Troca o 3D entre `full` e `depth`.
    Stereo,
    /// Teste do olho principal: começa, ou mostra a outra opção.
    Eye,
    /// Fica com a opção que está aparecendo.
    PickEye,
    /// Passa para a próxima proporção de quadros gerados. Vai para o `vr.toml`.
    Frames,
    /// O próximo modo do DLSS. Idem.
    Dlss,
    /// A nitidez depois do DLSS do ModBridge. Idem.
    Sharpness,
    /// O DLSS do ModBridge ou o do jogo. Idem.
    DlssFrom,
    /// A próxima escolha da baixa latência. Idem.
    Latency,
    /// Liga o VR, ou deixa como está.
    Enter,
    /// Sai do VR, ou deixa como está.
    Leave,
    /// Centraliza quando a cabeça parar por um instante.
    Settle,
    /// O próximo valor de cada escolha de conforto. Vai para o `vr.toml`.
    TurnStep,
    Walk,
    Reload,
    /// O corpo da pessoa no personagem, ou só as contas do ModBridge.
    Body,
    Hud,
    Palm,
    Hold,
    Vignette,
    Posture,
    Laser,
    BodyItems,
}

/// Cada letra e o que ela pede.
fn letters(keys: &KeysConfig) -> [(Option<u16>, Command); 6] {
    [
        (keys.screen, Command::Screen),
        (keys.vr, Command::Vr),
        (keys.stereo, Command::Stereo),
        (keys.eye, Command::Eye),
        (keys.pick, Command::PickEye),
        (keys.frames, Command::Frames),
    ]
    .map(|(k, c)| (k.map(|k| k.0), c))
}

/// O que esconder do jogo desde que o F8 foi apertado, até tudo ser solto.
struct Hide {
    keys: [Option<u16>; 6],
    /// Letras cuja descida o jogo não viu.
    held: Vec<u16>,
    /// O F8 já foi solto: nada novo é escondido.
    released: bool,
}

impl Hide {
    fn new(keys: &KeysConfig) -> Self {
        Self {
            keys: letters(keys).map(|(k, _)| k),
            held: Vec::with_capacity(6),
            released: false,
        }
    }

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
        let hide = !self.released && self.keys.contains(&Some(code));
        if hide {
            self.held.push(code);
        }
        hide
    }
}

/// Os pedidos, pelo estado das teclas.
struct Presses([(Option<u16>, Command, bool); 6]);

impl Presses {
    /// Uma letra que já estava apertada antes do F8 não conta.
    fn new(keys: &KeysConfig, down: impl Fn(u16) -> bool) -> Self {
        Self(letters(keys).map(|(k, c)| (k, c, k.is_some_and(&down))))
    }

    fn update(&mut self, down: impl Fn(u16) -> bool) -> Option<Command> {
        let mut pressed = None;
        for (key, command, was_down) in &mut self.0 {
            let now = key.is_some_and(&down);
            if now && !*was_down {
                pressed = Some(*command);
            }
            *was_down = now;
        }
        pressed
    }

    fn any_down(&self) -> bool {
        self.0.iter().any(|k| k.2)
    }
}

type Send = Arc<dyn Fn(Command) + std::marker::Send + Sync>;

/// Lido pelo gancho, na thread do jogo. `None` = não esconder nada.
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
                let read = GetRawInputData(
                    HRAWINPUT(msg.lParam.0 as *mut _),
                    RID_INPUT,
                    Some((&raw mut input).cast()),
                    &mut size,
                    size_of::<RAWINPUTHEADER>() as u32,
                );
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

/// Roda na thread do jogo, quando ele tira uma mensagem da fila.
unsafe extern "system" fn message(code: i32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    if code >= 0 {
        // SAFETY: com `code` >= 0, o Windows entrega uma MSG válida e que pode ser mudada.
        unsafe {
            let msg = &mut *(lparam.0 as *mut MSG);
            if let Some((key, up)) = key_of(msg)
                && hide().as_mut().is_some_and(|h| h.key(key, up))
            {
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

impl Drop for Hook {
    fn drop(&mut self) {
        // SAFETY: gancho instalado por esta thread e ainda não removido.
        let _ = unsafe { UnhookWindowsHookEx(self.0) };
    }
}

fn down(key: u16) -> bool {
    // SAFETY: consulta sem ponteiros.
    unsafe { GetAsyncKeyState(key as i32) < 0 }
}

/// A janela da frente é deste processo?
fn focused() -> bool {
    let mut process = 0;
    // SAFETY: destino válido.
    unsafe {
        GetWindowThreadProcessId(GetForegroundWindow(), Some(&mut process));
        process == GetCurrentProcessId()
    }
}

/// O F8 desceu: escuta e esconde as letras até tudo ser solto.
fn follow(hold: u16, keys: &KeysConfig, send: &Send, stop: &AtomicBool) {
    let mut presses = Presses::new(keys, down);
    *hide() = Some(Hide::new(keys));
    // SAFETY: a janela da frente é deste processo, então a thread dela também é; a função do gancho nunca é
    // descarregada.
    let hook = unsafe {
        let thread = GetWindowThreadProcessId(GetForegroundWindow(), None);
        SetWindowsHookExW(WH_GETMESSAGE, Some(message), None, thread)
    }
    .map(Hook);
    if let Err(e) = &hook {
        // O atalho funciona assim mesmo; só que o jogo também vê a letra.
        tracing::warn!("atalhos sem o gancho de mensagens: {e}");
    }
    let start = Instant::now();
    let mut used = false;
    while !stop.load(Acquire) && down(hold) && focused() {
        if let Some(command) = presses.update(down) {
            used = true;
            send(command);
        }
        std::thread::sleep(POLL);
    }
    let released_at = Instant::now();
    if let Some(h) = hide().as_mut() {
        h.released = true;
    }
    if !used && released_at - start <= TAP && focused() {
        send(Command::Recenter);
    }
    if used {
        while presses.any_down() && released_at.elapsed() < RELEASE && !stop.load(Acquire) {
            std::thread::sleep(POLL);
            presses.update(down);
        }
        std::thread::sleep(DRAIN);
    }
    drop(hook);
    *hide() = None;
}

/// A thread dos atalhos. Soltar encerra.
pub(crate) struct Hotkeys {
    stop: Arc<AtomicBool>,
    thread: Option<JoinHandle<()>>,
}

impl Hotkeys {
    pub fn start(
        keys: Arc<Mutex<KeysConfig>>,
        send: impl Fn(Command) + std::marker::Send + Sync + 'static,
    ) -> std::io::Result<Self> {
        let stop = Arc::new(AtomicBool::new(false));
        let flag = stop.clone();
        let send: Send = Arc::new(send);
        let thread = std::thread::Builder::new()
            .name("modbridge-teclas".into())
            .spawn(move || {
                // Apertado desde antes (ou em outra janela) não conta.
                let mut was_down = true;
                while !flag.load(Acquire) {
                    let config = keys.lock().unwrap_or_else(PoisonError::into_inner).clone();
                    let hold = config.hold.map(|k| k.0);
                    let is_down = hold.is_some_and(down);
                    if let Some(hold) = hold.filter(|_| is_down && !was_down && focused()) {
                        follow(hold, &config, &send, &flag);
                        was_down = true;
                        continue;
                    }
                    was_down = is_down;
                    std::thread::sleep(POLL);
                }
            })?;
        Ok(Self {
            stop,
            thread: Some(thread),
        })
    }
}

impl Drop for Hotkeys {
    fn drop(&mut self) {
        self.stop.store(true, Release);
        if let Some(t) = self.thread.take() {
            let _ = t.join();
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const T: u16 = b'T' as u16;
    const V: u16 = b'V' as u16;
    const W: u16 = b'W' as u16;

    #[test]
    fn esconde_so_as_letras_do_atalho() {
        let mut h = Hide::new(&KeysConfig::default());
        assert!(h.key(T, false));
        assert!(h.key(T, false), "repetição automática");
        assert!(h.key(T, true));
        assert!(!h.key(W, false) && !h.key(W, true));
        // Já estava apertada antes do F8: o jogo viu descer e tem de ver subir.
        assert!(!h.key(V, true));
    }

    #[test]
    fn letra_ainda_apertada_depois_do_f8_continua_escondida() {
        let mut h = Hide::new(&KeysConfig::default());
        h.key(T, false);
        h.released = true;
        assert!(h.key(T, false));
        assert!(!h.key(V, false), "sem o F8, é do jogo");
        assert!(h.key(T, true));
        assert!(!h.key(T, false), "solta e apertada de novo, também");
    }

    #[test]
    fn um_pedido_por_vez_que_desce() {
        let keys = KeysConfig::default();
        let mut p = Presses::new(&keys, |k| k == V);
        assert_eq!(p.update(|k| k == V), None, "apertada antes do F8");
        assert_eq!(p.update(|k| k == T), Some(Command::Screen));
        assert_eq!(p.update(|k| k == T), None);
        assert!(p.any_down());
        assert_eq!(p.update(|_| false), None);
        assert_eq!(p.update(|k| k == V), Some(Command::Vr));
        assert_eq!(p.update(|k| k == b'G' as u16), Some(Command::Frames));
        assert!(
            Hide::new(&keys).key(b'G' as u16, false),
            "o jogo também usa o G"
        );
    }
}
