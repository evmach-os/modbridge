//! Os ganchos do controle. Um jogo por processo: o primeiro [`Game`] vale até o fim.

use std::sync::atomic::{AtomicU32, AtomicUsize, Ordering::*};
use std::sync::{Mutex, OnceLock, PoisonError};

use windows_sys::Win32::Foundation::HWND;
use windows_sys::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryA};
use windows_sys::Win32::System::Threading::GetCurrentProcessId;
use windows_sys::Win32::UI::WindowsAndMessaging::{
    EnumWindows, GetWindowTextW, GetWindowThreadProcessId, IsWindowVisible,
};

use super::{Game, Gamepad, State};
use crate::hooks::InlineHook;
use crate::imports::{Wanted, replace};

type ReadState = unsafe extern "system" fn(u32, *mut State) -> u32;
/// `XINPUT_CAPABILITIES`.
type What = unsafe extern "system" fn(u32, u32, *mut [u8; 20]) -> u32;
/// `XINPUT_VIBRATION`: o motor grave e o agudo.
type Shake = unsafe extern "system" fn(u32, *mut [u16; 2]) -> u32;
type Front = unsafe extern "system" fn() -> HWND;

static GAME: OnceLock<&'static dyn Game> = OnceLock::new();
static REAL_STATE: AtomicUsize = AtomicUsize::new(0);
static REAL_WHAT: AtomicUsize = AtomicUsize::new(0);
static REAL_SHAKE: AtomicUsize = AtomicUsize::new(0);
static REAL_FRONT: AtomicUsize = AtomicUsize::new(0);
/// A janela do jogo, quando ela existir.
static WINDOW: AtomicUsize = AtomicUsize::new(0);
/// As mudanças do que nós respondemos: sem contá-las, o jogo não olharia de novo.
static CHANGES: AtomicU32 = AtomicU32::new(0);
static LAST: Mutex<Option<Gamepad>> = Mutex::new(None);

/// `XInputGetState`, para quem a pede por número.
pub const GET_STATE: Wanted = Wanted::Number(2);

/// Prende a leitura do controle na própria DLL do Windows.
pub fn read(library: &str, wanted: Wanted, game: &'static dyn Game) -> Result<(), String> {
    let _ = GAME.set(game);
    inline(library, wanted, state as ReadState as usize, &REAL_STATE)
}

/// O mesmo, só no que o jogo importa.
pub fn read_imported(library: &str, wanted: Wanted, game: &'static dyn Game) -> Result<(), String> {
    let _ = GAME.set(game);
    let keep = |original| REAL_STATE.store(original, Release);
    // SAFETY: `state` tem a assinatura de `XInputGetState`, e a DLL nunca sai da memória.
    unsafe { replace(library, wanted, state as ReadState as usize, keep) }
}

/// O controle inteiro, para o headset fazer as vezes de um: também o que ele é, a vibração e a janela da frente.
pub fn whole(library: &str, game: &'static dyn Game) -> Result<(), String> {
    read(library, Wanted::Name("XInputGetState"), game)?;
    let name = Wanted::Name;
    let capabilities = name("XInputGetCapabilities");
    inline(library, capabilities, what as What as usize, &REAL_WHAT)?;
    let vibrate = name("XInputSetState");
    inline(library, vibrate, shake as Shake as usize, &REAL_SHAKE)?;
    let ahead = name("GetForegroundWindow");
    inline("user32.dll", ahead, front as Front as usize, &REAL_FRONT)
}

/// O desvio tem de ter a assinatura da função: só quem chama é este arquivo.
fn inline(library: &str, wanted: Wanted, to: usize, real: &AtomicUsize) -> Result<(), String> {
    let missing = || format!("não achei {wanted:?} em {library}");
    let library_name = format!("{library}\0");
    // SAFETY: nomes terminados em zero, ou um número no lugar do nome, como o Windows aceita; a DLL fica carregada, e o gancho também.
    unsafe {
        let module = LoadLibraryA(library_name.as_ptr());
        if module.is_null() {
            return Err(format!("não abri {library}"));
        }
        let at = match wanted {
            Wanted::Name(name) => GetProcAddress(module, format!("{name}\0").as_ptr()),
            Wanted::Number(n) => {
                GetProcAddress(module, std::ptr::without_provenance(usize::from(n)))
            }
        };
        let at = at.ok_or_else(missing)? as usize;
        let mut hook = InlineHook::new(at, to).map_err(|e| e.to_string())?;
        real.store(hook.trampoline(), Release);
        hook.install().map_err(|e| e.to_string())?;
        std::mem::forget(hook);
    }
    Ok(())
}

fn worn() -> Option<&'static dyn Game> {
    GAME.get().copied().filter(|g| g.worn())
}

unsafe extern "system" fn state(user: u32, out: *mut State) -> u32 {
    // SAFETY: o original foi guardado antes do desvio, com esta assinatura, e recebe o que o jogo passou.
    let said =
        unsafe { std::mem::transmute::<usize, ReadState>(REAL_STATE.load(Acquire))(user, out) };
    let Some(game) = GAME.get().filter(|_| user == 0 && !out.is_null()) else {
        return said;
    };
    // SAFETY: com zero, o Windows acabou de preencher o espaço do jogo.
    let real = (said == 0).then(|| unsafe { out.read() });
    let Some(pad) = game.pad(real.map(|r| r.pad)) else {
        return said;
    };
    if (LAST.lock().unwrap_or_else(PoisonError::into_inner)).replace(pad) != Some(pad) {
        CHANGES.fetch_add(1, Relaxed);
    }
    let packet = real
        .map_or(0, |r| r.packet)
        .wrapping_add(CHANGES.load(Relaxed));
    // SAFETY: o espaço que o jogo deu para a resposta.
    unsafe { out.write(State { packet, pad }) };
    0
}

/// O jogo só lê um controle que diga o que é: um controle comum, com tudo.
unsafe extern "system" fn what(user: u32, flags: u32, out: *mut [u8; 20]) -> u32 {
    // SAFETY: o original foi guardado antes do gancho, com esta assinatura.
    let said =
        unsafe { std::mem::transmute::<usize, What>(REAL_WHAT.load(Acquire))(user, flags, out) };
    if said == 0 || user != 0 || out.is_null() || worn().is_none() {
        return said;
    }
    let mut all = [0xFF; 20];
    all[..4].copy_from_slice(&[1, 1, 0, 0]);
    // SAFETY: o espaço que o jogo deu para a resposta.
    unsafe { out.write(all) };
    0
}

unsafe extern "system" fn shake(user: u32, how: *mut [u16; 2]) -> u32 {
    // SAFETY: o original foi guardado antes do gancho, com esta assinatura.
    let said = unsafe { std::mem::transmute::<usize, Shake>(REAL_SHAKE.load(Acquire))(user, how) };
    let Some(game) = worn().filter(|_| user == 0 && !how.is_null()) else {
        return said;
    };
    // SAFETY: o pedido do jogo, que ele acabou de escrever.
    game.shake(unsafe { how.read() }.map(|v| f32::from(v) / 65535.0));
    0
}

/// O jogo só ouve os botões com a janela dele na frente. Com o headset na cabeça, outra janela no monitor não pode tirá-los.
unsafe extern "system" fn front() -> HWND {
    let ours = worn().map(|_| window()).filter(|w| *w != 0);
    if let Some(window) = ours {
        return window as HWND;
    }
    // SAFETY: o original foi guardado antes do gancho, com esta assinatura.
    unsafe { std::mem::transmute::<usize, Front>(REAL_FRONT.load(Acquire))() }
}

/// A janela do jogo. Zero = ainda não existe.
pub fn window() -> usize {
    if WINDOW.load(Acquire) == 0 {
        // SAFETY: `look` tem a assinatura pedida.
        unsafe { EnumWindows(Some(look), 0) };
    }
    WINDOW.load(Acquire)
}

/// Guarda a janela deste processo que tem título.
unsafe extern "system" fn look(window: HWND, _: isize) -> i32 {
    let mut owner = 0;
    let mut title = [0u16; 4];
    // SAFETY: a janela existe enquanto a lista é percorrida; o espaço tem o tamanho informado.
    let ours = unsafe {
        GetWindowThreadProcessId(window, &mut owner);
        owner == GetCurrentProcessId()
            && IsWindowVisible(window) != 0
            && GetWindowTextW(window, title.as_mut_ptr(), 4) > 0
    };
    if ours {
        WINDOW.store(window as usize, Release);
    }
    i32::from(!ours)
}

#[cfg(test)]
mod tests {
    use super::*;

    /// No lugar do Windows: sem controle, a não ser no segundo lugar.
    unsafe extern "system" fn windows(user: u32, out: *mut State) -> u32 {
        if user != 1 {
            return 1167;
        }
        let pad = Gamepad {
            buttons: 1,
            ..Gamepad::default()
        };
        // SAFETY: o teste sempre passa um espaço.
        unsafe { out.write(State { packet: 7, pad }) };
        0
    }

    struct Fake(Mutex<Option<Gamepad>>);

    impl Game for Fake {
        fn pad(&self, real: Option<Gamepad>) -> Option<Gamepad> {
            assert_eq!(real, None, "só o primeiro controle passa por aqui");
            *self.0.lock().unwrap()
        }
    }

    #[test]
    fn the_game_gets_what_the_connector_answers() {
        static FAKE: Fake = Fake(Mutex::new(None));
        assert!(GAME.set(&FAKE).is_ok());
        REAL_STATE.store(windows as ReadState as usize, Release);
        let ask = |user| {
            let mut out = State::default();
            // SAFETY: um espaço nosso, e o original é o de mentira.
            (unsafe { state(user, &mut out) }, out)
        };
        assert_eq!(ask(0).0, 1167, "sem resposta, vale a do Windows");
        let hold = |buttons| {
            *FAKE.0.lock().unwrap() = Some(Gamepad {
                buttons,
                ..Gamepad::default()
            });
        };
        hold(0x1000);
        let (said, first) = ask(0);
        assert_eq!((said, first.pad.buttons), (0, 0x1000));
        assert_eq!(ask(0).1.packet, first.packet, "nada mudou");
        hold(0);
        assert_ne!(ask(0).1.packet, first.packet);
        let (said, other) = ask(1);
        assert_eq!((said, other.packet, other.pad.buttons), (0, 7, 1));
    }
}
