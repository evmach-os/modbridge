//! Os controles do headset como o controle do jogo. O jogo lê um controle de Xbox pelo Windows (XInput): a resposta é a do controle
//! de verdade, se houver, junto com a do headset. A vibração do jogo vai para as mãos.

use std::sync::atomic::{AtomicBool, AtomicI32, AtomicU32, AtomicUsize, Ordering::*};
use std::sync::{Mutex, PoisonError};
use std::time::{Duration, Instant};

use mb_loader::filelog::FileLog;
use mb_loader::hooks::InlineHook;
use mb_loader::mouse;
use mb_vr::hands::{HANDS, RUMBLE, WORLD};
use mb_vr::head::SLOT;

use mb_vr::math::Vec3;
use mb_vr_d3d12::beam::BEAM;
use mb_vr_hands::pad::{Gamepad, Keys, Mapper, Mash, Raise, Requests, Snap, State, button, merge};
use mb_vr_hands::pointer::Pointer;
use mb_vr_hands::ready::Lift;
use mb_vr_hands::walk::Walk;
use windows_sys::Win32::Foundation::{ERROR_DEVICE_NOT_CONNECTED, HWND};
use windows_sys::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryA};
use windows_sys::Win32::System::Threading::GetCurrentProcessId;
use windows_sys::Win32::UI::Input::KeyboardAndMouse::{GetAsyncKeyState, VK_TAB};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    EnumWindows, GetForegroundWindow, GetWindowTextW, GetWindowThreadProcessId, IsWindowVisible,
};

use crate::acts;
use crate::camera;
use crate::carry::{self, Holding};
use crate::offers::ESCAPE;
use crate::scope;
use crate::torch;

/// Os dois analógicos juntos não fazem nada neste jogo: com amigos, segurar é o pedido de voltar para o lado de quem hospeda.
const KEYS: Keys = Keys {
    both_sticks: button::L3 | button::R3,
    menu_and_stick: 0,
    uses: [0; 2],
    stick_picks: 0,
};

/// O gatilho esquerdo apertado de verdade.
const KNIFE: u8 = 100;

/// O analógico direito fora do meio.
const TURN: u16 = 5000;
const COAST: Duration = Duration::from_millis(250);
static TURNED: Mutex<Option<Instant>> = Mutex::new(None);

static REQUESTS: Requests = Requests::new();
static MINE: Mutex<Mine> = Mutex::new(Mine {
    mapper: Mapper::new(KEYS),
    walk: Walk::new(),
    snap: Snap::new(KEYS),
    raise: Raise::new(),
    lift: Lift::new(),
    pointer: Pointer::new(),
    last: Gamepad {
        buttons: 0,
        left_trigger: 0,
        right_trigger: 0,
        left: [0; 2],
        right: [0; 2],
    },
});
static HOOKS: Mutex<Vec<InlineHook>> = Mutex::new(Vec::new());
static PACKET: AtomicU32 = AtomicU32::new(1);
/// As funções do Windows que o jogo chamaria.
static REAL_STATE: AtomicUsize = AtomicUsize::new(0);
static REAL_WHAT: AtomicUsize = AtomicUsize::new(0);
static REAL_RUMBLE: AtomicUsize = AtomicUsize::new(0);
static REAL_FRONT: AtomicUsize = AtomicUsize::new(0);
/// A janela do jogo, quando ela existir.
static WINDOW: AtomicUsize = AtomicUsize::new(0);

struct Mine {
    mapper: Mapper,
    walk: Walk,
    snap: Snap,
    raise: Raise,
    lift: Lift,
    pointer: Pointer,
    last: Gamepad,
}

type ReadState = unsafe extern "system" fn(u32, *mut State) -> u32;
/// `XINPUT_CAPABILITIES`.
type What = unsafe extern "system" fn(u32, u32, *mut [u8; 20]) -> u32;
/// `XINPUT_VIBRATION`: os motores de baixo e de cima.
type Shake = unsafe extern "system" fn(u32, *mut [u16; 2]) -> u32;
type Front = unsafe extern "system" fn() -> HWND;

pub fn start(log: &FileLog) {
    log.line(match hook() {
        Ok(()) => "controles do headset: prontos".to_string(),
        Err(e) => format!("controles do headset: {e}"),
    });
    match mouse::install() {
        Ok(()) => BEAM.want(true),
        Err(e) => log.line(format!("sem o laser nos menus: {e}")),
    }
}

/// Graus por toque do analógico; 0 = giro suave. E os toques que ainda não viraram giro.
static TURN_STEP: AtomicU32 = AtomicU32::new(0);
static STEPS: AtomicI32 = AtomicI32::new(0);

pub fn set_turn_step(degrees: f32) {
    TURN_STEP.store(degrees.to_bits(), Relaxed);
}

/// Quanto girar agora, em radianos: positivo = para a esquerda, como os rumos.
pub fn snapped() -> f32 {
    let steps = STEPS.swap(0, Relaxed) as f32;
    -steps * f32::from_bits(TURN_STEP.load(Relaxed)).to_radians()
}

/// Menos que isto no analógico não é andar. E o quanto empurrar para o personagem ir atrás de quem deu um passo na sala.
const WALKS: u16 = 6000;
const STROLLS: i16 = 20000;
static WALKED: AtomicBool = AtomicBool::new(false);

/// A pessoa anda pelo analógico?
pub fn walking() -> bool {
    WALKED.load(Relaxed)
}

/// Um toque que o jogo não perde.
const TAP: Duration = Duration::from_millis(120);
static TAPS: Mutex<Vec<(u16, Instant)>> = Mutex::new(Vec::new());

/// Aperta estes botões por um instante, a partir da próxima leitura do jogo.
pub fn press(buttons: u16) {
    let mut taps = TAPS.lock().unwrap_or_else(PoisonError::into_inner);
    taps.push((buttons, Instant::now() + TAP));
}

static STAB: Mutex<Option<(Instant, Instant)>> = Mutex::new(None);

/// Agarrada, a pessoa crava a faca: toques no botão do golpe, enquanto isto for chamado.
pub fn stab() {
    let mut stab = STAB.lock().unwrap_or_else(PoisonError::into_inner);
    let now = Instant::now();
    let since = stab.map_or(now, |(since, _)| since);
    *stab = Some((since, now + TAP));
}

/// O botão da cravada: `None` = ninguém crava.
fn stabs() -> Option<bool> {
    let mut stab = STAB.lock().unwrap_or_else(PoisonError::into_inner);
    let now = Instant::now();
    *stab = stab.filter(|(_, until)| now < *until);
    stab.map(|(since, _)| ((now - since).as_millis() / TAP.as_millis()).is_multiple_of(2))
}

static ESCAPES: Mutex<Mash> = Mutex::new(Mash::new());

/// Uma sacudida de quem está agarrado.
pub fn mash() {
    let mut mash = ESCAPES.lock().unwrap_or_else(PoisonError::into_inner);
    mash.shake(Instant::now());
}

/// Os que ainda estão apertados.
fn pressed() -> u16 {
    let mut taps = TAPS.lock().unwrap_or_else(PoisonError::into_inner);
    let now = Instant::now();
    taps.retain(|(_, until)| now < *until);
    let mash = ESCAPES.lock().unwrap_or_else(PoisonError::into_inner);
    let escape = if mash.pressed(now) { ESCAPE } else { 0 };
    taps.iter().fold(escape, |all, (b, _)| all | b)
}

/// O que o jogo leu do controle por último, o de verdade junto com o do headset.
pub fn now() -> Gamepad {
    MINE.lock().unwrap_or_else(PoisonError::into_inner).last
}

/// A tecla Tab, com o jogo na frente.
pub fn tab() -> bool {
    key(VK_TAB)
}

/// Uma tecla qualquer, com o jogo na frente.
pub fn key(code: u16) -> bool {
    // SAFETY: só leituras; o número do processo é nosso.
    unsafe {
        let mut owner = 0;
        GetWindowThreadProcessId(GetForegroundWindow(), &mut owner);
        owner == GetCurrentProcessId() && GetAsyncKeyState(i32::from(code)) < 0
    }
}

/// A pessoa está girando pelo analógico? A câmera do jogo ainda anda um pouco depois que ele volta ao meio.
pub fn turning() -> bool {
    let last = TURNED.lock().unwrap_or_else(PoisonError::into_inner);
    last.is_some_and(|at| at.elapsed() < COAST)
}

fn hook() -> Result<(), String> {
    let mut hooks = HOOKS.lock().unwrap_or_else(PoisonError::into_inner);
    let pad = c"xinput1_4.dll";
    let all = [
        (
            pad,
            c"XInputGetState",
            state as ReadState as usize,
            &REAL_STATE,
        ),
        (
            pad,
            c"XInputGetCapabilities",
            what as What as usize,
            &REAL_WHAT,
        ),
        (
            pad,
            c"XInputSetState",
            shake as Shake as usize,
            &REAL_RUMBLE,
        ),
        (
            c"user32.dll",
            c"GetForegroundWindow",
            front as Front as usize,
            &REAL_FRONT,
        ),
    ];
    for (library, name, detour, real) in all {
        // SAFETY: nomes terminados em zero; o jogo também usa estas DLLs, e elas ficam carregadas. Cada desvio tem a assinatura da
        // função.
        unsafe {
            let library = LoadLibraryA(library.as_ptr().cast());
            let target = GetProcAddress(library, name.as_ptr().cast());
            let target = target.ok_or_else(|| format!("não achei {name:?}"))? as usize;
            let mut hook = InlineHook::new(target, detour).map_err(|e| e.to_string())?;
            real.store(hook.trampoline(), Release);
            hook.install().map_err(|e| e.to_string())?;
            hooks.push(hook);
        }
    }
    Ok(())
}

/// O headset está na cabeça, com os controles? Nas provas, o arquivo vale como um.
fn present() -> bool {
    #[cfg(debug_assertions)]
    if crate::proof::on() {
        return true;
    }
    HANDS.read().is_some()
}

unsafe extern "system" fn state(user: u32, out: *mut State) -> u32 {
    let mut real = State::default();
    // SAFETY: o original foi guardado antes do gancho, com esta assinatura.
    let said = unsafe {
        std::mem::transmute::<usize, ReadState>(REAL_STATE.load(Acquire))(user, &mut real)
    };
    let ours = user == 0 && present();
    if out.is_null() || said != 0 && !ours {
        return if said == 0 {
            ERROR_DEVICE_NOT_CONNECTED
        } else {
            said
        };
    }
    if ours {
        #[cfg(debug_assertions)]
        {
            real.pad = merge(real.pad, crate::proof::pad());
        }
        real = joined(real);
    }
    // SAFETY: o espaço que o jogo deu para a resposta.
    unsafe { out.write(real) };
    0
}

/// O controle de verdade, ou zerado, com o do headset.
fn joined(real: State) -> State {
    let mut mine = MINE.lock().unwrap_or_else(PoisonError::into_inner);
    let vr = match HANDS.read() {
        Some(input) => {
            let head = SLOT.read();
            mine.mapper.left_handed = acts::left_handed();
            // No mundo os laterais são das mãos: nos menus, os botões de cima.
            mine.mapper.playing = camera::in_world();
            let mut pad = mine.mapper.step(Instant::now(), head, &input, &REQUESTS);
            if let Some(view) = WORLD.read().filter(|_| camera::in_world()) {
                // Em frente é para onde a pessoa olha, e quem olha para cima e para baixo é a cabeça.
                let look = view.camera.rotation;
                pad.left = (mine.walk).step(&camera::AXES, camera::looking(), look, pad.left);
                let moves = pad.left.iter().any(|v| v.unsigned_abs() > WALKS);
                WALKED.store(moves, Relaxed);
                if let Some(way) = camera::strolling().filter(|_| !moves) {
                    let mut walk = Walk::new();
                    pad.left = walk.step(&camera::AXES, camera::looking(), way, [0, STROLLS]);
                }
                scope::stick(pad.right[1]);
                pad.right[1] = 0;
                if f32::from_bits(TURN_STEP.load(Relaxed)) > 0.0 {
                    STEPS.fetch_add(mine.snap.step(&mut pad), Relaxed);
                }
                // Fechar a mão da granada a prepara; o gatilho da outra é a faca.
                let gun = &input.hands[usize::from(!acts::left_handed())];
                let mut squeeze = gun.squeeze.clamp(0.0, 1.0);
                // Quem ergue a arma é o braço. Sempre em mira, o jogo anda devagar e esconde os avisos de pegar.
                if carry::holding() == Holding::Gun {
                    let run = pad.buttons & button::L3 != 0;
                    let up = gun.aim.zip(head).is_some_and(|(gun, head)| {
                        let below = head.position.y - gun.position.y;
                        let down = -gun.rotation.rotate(Vec3::FORWARD).y;
                        mine.lift.step(below, down, run, moves)
                    });
                    #[cfg(debug_assertions)]
                    let up = up || carry::written("mira.txt").contains("sempre");
                    squeeze = f32::from(u8::from(up));
                }
                // De mãos vazias, o jogo sacaria a arma sozinho.
                let armed =
                    matches!(carry::holding(), Holding::Gun | Holding::Grenade) && !carry::busy();
                let squeeze = if armed { squeeze } else { 0.0 };
                // O gatilho da mão que segura a lanterna só a liga e desliga.
                let gun_side = usize::from(!acts::left_handed());
                if torch::mutes(gun_side) {
                    pad.right_trigger = 0;
                }
                if torch::mutes(1 - gun_side) {
                    pad.left_trigger = 0;
                }
                if pad.left_trigger > KNIFE {
                    pad.buttons |= button::LB;
                }
                pad.left_trigger = (squeeze * 255.0) as u8;
                if carry::drawing() {
                    pad.left_trigger = u8::MAX;
                }
                #[cfg(debug_assertions)]
                pulled(pad.right_trigger > KNIFE, squeeze);
                if carry::holding() == Holding::Gun {
                    let up = acts::is_aimed();
                    if let Some(waited) = mine.raise.step(Instant::now(), &mut pad, up) {
                        acts::late(waited);
                    }
                }
                let waits = carry::holding() == Holding::Gun && mine.raise.waits();
                acts::wait(waits);
                // De mão vazia, o gatilho faria o jogo sacar a faca e golpear. E não atrapalha a arma que está voltando.
                if carry::holding() == Holding::Nothing || carry::returning() {
                    pad.right_trigger = 0;
                }
                acts::apply(&mut pad);
            }
            point(&mut mine.pointer, &mut pad);
            pad
        }
        None => {
            mine.mapper = Mapper::new(KEYS);
            Gamepad::default()
        }
    };
    let mut pad = merge(real.pad, vr);
    pad.buttons |= pressed();
    if let Some(down) = stabs() {
        (pad.left_trigger, pad.right_trigger) = (0, if down { u8::MAX } else { 0 });
    }
    if pad.right[0].unsigned_abs() > TURN {
        *TURNED.lock().unwrap_or_else(PoisonError::into_inner) = Some(Instant::now());
    }
    if pad != mine.last {
        mine.last = pad;
        PACKET.fetch_add(1, Relaxed);
    }
    State {
        packet: real.packet.wrapping_add(PACKET.load(Relaxed)),
        pad,
    }
}

/// Nos menus, a mão aponta para a tela e o gatilho escolhe: para o jogo, é o mouse.
fn point(pointer: &mut Pointer, pad: &mut Gamepad) {
    let window = window();
    let seen = BEAM
        .read()
        .filter(|_| !camera::in_world() && !window.is_null());
    let sticks = [pad.left, pad.right].concat();
    let busy = pad.buttons != 0 || sticks.iter().any(|v| v.unsigned_abs() > WALKS);
    let shows = pointer.step(Instant::now(), seen.map(|p| (p.at, p.pulled)), busy);
    if shows.rules {
        (pad.left_trigger, pad.right_trigger) = (0, 0);
        mouse::show(window as usize, shows.at, shows.down);
    } else {
        mouse::hide(window as usize);
    }
    #[cfg(debug_assertions)]
    {
        static WAS: Mutex<(bool, bool)> = Mutex::new((false, false));
        let mut was = WAS.lock().unwrap_or_else(PoisonError::into_inner);
        let now = (shows.rules, shows.down);
        if std::mem::replace(&mut *was, now) != now {
            carry::note(format!("laser [vale, aperta]: {now:?} em {seen:?}"));
        }
    }
}

/// Só para as provas: quando a pessoa puxou o gatilho.
#[cfg(debug_assertions)]
pub static PULLED: Mutex<Option<Instant>> = Mutex::new(None);

#[cfg(debug_assertions)]
fn pulled(now: bool, squeeze: f32) {
    static WAS: AtomicBool = AtomicBool::new(false);
    if now && !WAS.swap(now, Relaxed) {
        *PULLED.lock().unwrap_or_else(PoisonError::into_inner) = Some(Instant::now());
        carry::note(format!(
            "gatilho: pedido para erguer {squeeze:.0}, erguida {}, na mão {:?}",
            acts::is_aimed(),
            carry::holding()
        ));
    }
    WAS.store(now, Relaxed);
}

/// O jogo só lê um controle que diga o que é: um controle comum, com tudo.
unsafe extern "system" fn what(user: u32, flags: u32, out: *mut [u8; 20]) -> u32 {
    // SAFETY: o original foi guardado antes do gancho, com esta assinatura.
    let said =
        unsafe { std::mem::transmute::<usize, What>(REAL_WHAT.load(Acquire))(user, flags, out) };
    if said == 0 || user != 0 || out.is_null() || !present() {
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
    let said = unsafe { std::mem::transmute::<usize, Shake>(REAL_RUMBLE.load(Acquire))(user, how) };
    if user != 0 || how.is_null() || !present() {
        return said;
    }
    // SAFETY: o pedido do jogo, que ele acabou de escrever.
    let [low, high] = unsafe { how.read() }.map(|v| f32::from(v) / 65535.0);
    // O motor grave é o tranco: nas duas mãos. O agudo é o da arma.
    RUMBLE.set([low, low.max(high)]);
    0
}

/// O jogo só ouve os botões com a janela dele na frente. Com o headset na cabeça, outra janela no monitor não pode tirá-los.
unsafe extern "system" fn front() -> HWND {
    if present() {
        let window = window();
        if !window.is_null() {
            return window;
        }
    }
    // SAFETY: o original foi guardado antes do gancho, com esta assinatura.
    unsafe { std::mem::transmute::<usize, Front>(REAL_FRONT.load(Acquire))() }
}

/// A janela do jogo. Nula = ainda não existe.
fn window() -> HWND {
    if WINDOW.load(Acquire) == 0 {
        // SAFETY: `look` tem a assinatura pedida.
        unsafe { EnumWindows(Some(look), 0) };
    }
    WINDOW.load(Acquire) as HWND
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
