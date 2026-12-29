//! A Steam do jogo.
//!
//! Tudo acontece dentro do `SteamAPI_RunCallbacks`, que o jogo chama a cada quadro: ali a Steam já está pronta, e é a linha de execução
//! em que ela entrega os avisos.
//!
//! As interfaces são pedidas pela versão, e não pelas funções da DLL: a de um jogo antigo não tem a janela de convite, mas o programa
//! da Steam, que é quem a abre, tem. As posições nas tabelas foram conferidas nas funções planas da `steam_api64.dll` do RE4 (2023).

use std::ffi::{CStr, CString, c_char};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering::*};
use std::sync::{Mutex, MutexGuard, OnceLock, PoisonError};
use std::time::{Duration, Instant};

use mb_loader::hooks::InlineHook;
use windows_sys::Win32::System::LibraryLoader::{GetModuleHandleW, GetProcAddress};

use crate::mail::{Mail, connect_line, invite_in};
use crate::program;

const FRIENDS: &CStr = c"SteamFriends017";
const UTILS: &CStr = c"SteamUtils010";
const APPS: &CStr = c"STEAMAPPS_INTERFACE_VERSION008";

/// Lugares nas tabelas de funções.
const CLIENT_FRIENDS: usize = 0x40 / 8;
const CLIENT_UTILS: usize = 0x48 / 8;
const CLIENT_APPS: usize = 0x78 / 8;
const OPEN_INVITE: usize = 0x258 / 8;
const OVERLAY_ON: usize = 0x88 / 8;
const LAUNCH_LINE: usize = 0xD0 / 8;

/// `GameRichPresenceJoinRequested_t`: quem convidou (8 bytes, que não lemos) e o texto (256).
const JOIN_REQUESTED: i32 = 337;
const JOIN_SIZE: i32 = 8 + 256;
const JOIN_TEXT: usize = 8;

/// Sem o jogo chamar a Steam por este tempo, um convite não sairia.
const QUIET: Duration = Duration::from_secs(3);
/// De quanto em quanto tempo se olha o que não precisa ser a cada quadro.
const LOOKS: Duration = Duration::from_secs(1);

type Interface = *mut *const usize;
type Get = unsafe extern "system" fn() -> Interface;
type Handle = unsafe extern "system" fn() -> i32;
type Register = unsafe extern "system" fn(*mut Callback, i32);
type RunCallbacks = unsafe extern "system" fn();
/// `ISteamClient::GetISteamFriends` e `GetISteamApps`.
type ForUser = unsafe extern "system" fn(Interface, i32, i32, *const c_char) -> Interface;
/// `ISteamClient::GetISteamUtils`.
type ForPipe = unsafe extern "system" fn(Interface, i32, *const c_char) -> Interface;

/// O `CCallbackBase` da Steam.
#[repr(C)]
struct Callback {
    table: *const Table,
    flags: u8,
    id: i32,
}

/// As duas `Run` têm o aviso como primeiro argumento; a que recebe mais dois os traz em registradores, que podem ser ignorados.
#[repr(C)]
struct Table {
    run_result: unsafe extern "system" fn(*mut Callback, *const u8),
    run: unsafe extern "system" fn(*mut Callback, *const u8),
    size: unsafe extern "system" fn(*mut Callback) -> i32,
}

static TABLE: Table = Table {
    run_result: joined,
    run: joined,
    size: join_size,
};

unsafe extern "system" fn join_size(_: *mut Callback) -> i32 {
    JOIN_SIZE
}

unsafe extern "system" fn joined(_: *mut Callback, told: *const u8) {
    if told.is_null() {
        return;
    }
    // SAFETY: a Steam entrega uma `GameRichPresenceJoinRequested_t` inteira.
    let text = unsafe { std::slice::from_raw_parts(told.add(JOIN_TEXT), 256) };
    if let (Some(state), Some(invite)) = (STATE.get(), invite_in(&until_zero(text))) {
        state.arrived(invite);
    }
}

fn until_zero(text: &[u8]) -> String {
    let end = text.iter().position(|b| *b == 0).unwrap_or(text.len());
    String::from_utf8_lossy(&text[..end]).into_owned()
}

/// As funções da `steam_api64.dll` do jogo.
#[derive(Clone, Copy)]
struct Api {
    client: Get,
    user: Handle,
    pipe: Handle,
    register: Register,
}

/// O que a Steam já entregou a este jogo.
#[derive(Clone, Copy)]
struct Ready {
    friends: usize,
    utils: usize,
}

struct State {
    api: Api,
    home: PathBuf,
    log: Box<dyn Fn(&str) + Send + Sync>,
    /// Só a linha de execução da Steam mexe nele.
    ready: Mutex<Option<Ready>>,
    ticked: Mutex<Option<Instant>>,
    looked: Mutex<Option<Instant>>,
    overlay: AtomicBool,
    send: Mutex<Option<CString>>,
    waiting: AtomicBool,
    mail: Mutex<Mail>,
}

static STATE: OnceLock<State> = OnceLock::new();
static ORIGINAL: AtomicUsize = AtomicUsize::new(0);

fn lock<T>(what: &Mutex<T>) -> MutexGuard<'_, T> {
    what.lock().unwrap_or_else(PoisonError::into_inner)
}

/// # Safety
/// `of` é uma interface viva da Steam, e a função `slot` dela tem a assinatura `F`.
unsafe fn method<F: Copy>(of: Interface, slot: usize) -> F {
    // SAFETY: contrato.
    unsafe { std::mem::transmute_copy(&*(*of).add(slot)) }
}

impl State {
    fn new(api: Api, home: &Path, log: Box<dyn Fn(&str) + Send + Sync>) -> Self {
        Self {
            api,
            home: home.into(),
            log,
            ready: Mutex::default(),
            ticked: Mutex::default(),
            looked: Mutex::default(),
            overlay: AtomicBool::new(false),
            send: Mutex::default(),
            waiting: AtomicBool::new(false),
            mail: Mutex::default(),
        }
    }

    fn arrived(&self, invite: String) {
        (self.log)("um convite aceito na Steam espera pelo ModBridge");
        lock(&self.mail).arrived(invite, Instant::now());
    }

    /// Um quadro, na linha de execução da Steam.
    ///
    /// # Safety
    /// Dentro do `SteamAPI_RunCallbacks` do jogo.
    unsafe fn tick(&self, now: Instant) {
        *lock(&self.ticked) = Some(now);
        let waiting = self.waiting.swap(false, AcqRel);
        let due = lock(&self.looked).is_none_or(|at| now - at >= LOOKS);
        if !waiting && !due {
            return;
        }
        *lock(&self.looked) = Some(now);
        let mut ready = lock(&self.ready);
        if ready.is_none() {
            // SAFETY: contrato.
            *ready = unsafe { self.meet() };
        }
        let Some(Ready { friends, utils }) = *ready else {
            return;
        };
        drop(ready);
        let (friends, utils) = (friends as Interface, utils as Interface);
        // SAFETY: interfaces vivas até o jogo fechar; posições conferidas nestas versões.
        unsafe {
            let on = method::<unsafe extern "system" fn(Interface) -> bool>(utils, OVERLAY_ON);
            self.overlay.store(on(utils), Release);
            if let Some(line) = lock(&self.send).take() {
                type Open = unsafe extern "system" fn(Interface, *const c_char);
                method::<Open>(friends, OPEN_INVITE)(friends, line.as_ptr());
            }
        }
        if lock(&self.mail).nobody_home(now) {
            self.call_modbridge();
        }
    }

    /// Pega as interfaces, passa a ouvir os convites e lê o que veio ao abrir o jogo. `None` = a Steam ainda não está pronta.
    ///
    /// # Safety
    /// Como [`Self::tick`].
    unsafe fn meet(&self) -> Option<Ready> {
        let api = self.api;
        // SAFETY: funções da DLL do jogo; interfaces pedidas pela versão, com as posições dela.
        unsafe {
            let client = (api.client)();
            let (user, pipe) = ((api.user)(), (api.pipe)());
            if client.is_null() || pipe == 0 || user == 0 {
                return None;
            }
            let for_user = |slot, version: &CStr| {
                method::<ForUser>(client, slot)(client, user, pipe, version.as_ptr())
            };
            let friends = for_user(CLIENT_FRIENDS, FRIENDS);
            let apps = for_user(CLIENT_APPS, APPS);
            let utils = method::<ForPipe>(client, CLIENT_UTILS)(client, pipe, UTILS.as_ptr());
            if friends.is_null() || utils.is_null() {
                return None;
            }
            // Fica para sempre: a Steam guarda o endereço.
            let callback = Box::leak(Box::new(Callback {
                table: &TABLE,
                flags: 0,
                id: 0,
            }));
            (api.register)(callback, JOIN_REQUESTED);
            (self.log)("convites pela Steam prontos");
            if let Some(invite) = self.opened_with(apps) {
                self.arrived(invite);
            }
            Some(Ready {
                friends: friends as usize,
                utils: utils as usize,
            })
        }
    }

    /// O convite com que a Steam abriu o jogo. Cada jogo escolhe por onde ela o manda.
    ///
    /// # Safety
    /// `apps` é nula ou a interface desta versão.
    unsafe fn opened_with(&self, apps: Interface) -> Option<String> {
        if let Some(invite) = invite_in(&own_line()) {
            return Some(invite);
        }
        if apps.is_null() {
            return None;
        }
        let mut text = [0u8; 1024];
        type Line = unsafe extern "system" fn(Interface, *mut u8, i32) -> i32;
        // SAFETY: contrato; o tamanho é o do texto.
        unsafe {
            method::<Line>(apps, LAUNCH_LINE)(apps, text.as_mut_ptr(), text.len() as i32);
        }
        invite_in(&until_zero(&text))
    }

    fn call_modbridge(&self) {
        let done = program::find(&self.home)
            .ok_or_else(|| "não sei onde ele está".to_string())
            .and_then(|exe| program::open(&exe));
        match done {
            Ok(()) => (self.log)("abrindo o ModBridge para entrar na sala do convite"),
            Err(why) => (self.log)(&format!("não abri o ModBridge para o convite: {why}")),
        }
    }

    /// O pedido do ModBridge: abrir a janela de convites (`send`), ou buscar o que chegou.
    fn answer(&self, send: &str, now: Instant) -> Result<Option<String>, String> {
        if send.is_empty() {
            return Ok(lock(&self.mail).take(now));
        }
        let line = connect_line(send).ok_or("este convite não cabe na Steam")?;
        let alive = lock(&self.ticked).is_some_and(|at| now - at < QUIET);
        if !alive || lock(&self.ready).is_none() {
            return Err(
                "O jogo não está falando com a Steam. Abra-o pela Steam, com ela conectada.".into(),
            );
        }
        if !self.overlay.load(Acquire) {
            return Err(
                "A sobreposição da Steam está desligada neste jogo. Ligue em Steam > Configurações > Em jogo, ou copie o convite.".into(),
            );
        }
        *lock(&self.send) = CString::new(line).ok();
        self.waiting.store(true, Release);
        Ok(None)
    }
}

fn own_line() -> String {
    let words = std::env::args_os().skip(1);
    words
        .map(|w| w.to_string_lossy().into_owned())
        .collect::<Vec<_>>()
        .join(" ")
}

unsafe extern "system" fn run_callbacks() {
    if let Some(state) = STATE.get() {
        // Um erro nosso não pode atravessar para o jogo.
        let tick = std::panic::AssertUnwindSafe(|| {
            // SAFETY: é aqui dentro.
            unsafe { state.tick(Instant::now()) }
        });
        let _ = std::panic::catch_unwind(tick);
    }
    // SAFETY: gravado antes de o gancho existir; mesma assinatura.
    unsafe { std::mem::transmute::<usize, RunCallbacks>(ORIGINAL.load(Acquire))() }
}

pub fn start(home: &Path, log: Box<dyn Fn(&str) + Send + Sync>) -> Result<(), String> {
    if STATE.get().is_some() {
        return Ok(());
    }
    let name: Vec<u16> = "steam_api64.dll\0".encode_utf16().collect();
    // SAFETY: nome terminado em zero.
    let library = unsafe { GetModuleHandleW(name.as_ptr()) };
    if library.is_null() {
        return Err("este jogo não usa a Steam".into());
    }
    let find = |function: &CStr| {
        // SAFETY: módulo carregado, que o jogo nunca solta; nome terminado em zero.
        unsafe { GetProcAddress(library, function.as_ptr().cast()) }
            .map(|f| f as usize)
            .ok_or_else(|| format!("a steam_api64 do jogo não tem {function:?}"))
    };
    // SAFETY: exportações da Steam, com estas assinaturas desde as versões mais antigas.
    let api = unsafe {
        Api {
            client: std::mem::transmute::<usize, Get>(find(c"SteamClient")?),
            user: std::mem::transmute::<usize, Handle>(find(c"SteamAPI_GetHSteamUser")?),
            pipe: std::mem::transmute::<usize, Handle>(find(c"SteamAPI_GetHSteamPipe")?),
            register: std::mem::transmute::<usize, Register>(find(c"SteamAPI_RegisterCallback")?),
        }
    };
    let run = find(c"SteamAPI_RunCallbacks")?;
    // SAFETY: começo de uma função exportada; o desvio tem a mesma assinatura.
    let mut hook = unsafe { InlineHook::new(run, run_callbacks as *const () as usize) }
        .map_err(|e| format!("SteamAPI_RunCallbacks: {e}"))?;
    ORIGINAL.store(hook.trampoline(), Release);
    if STATE.set(State::new(api, home, log)).is_err() {
        return Ok(());
    }
    // SAFETY: o original e o estado já estão guardados; o desvio fica até o jogo fechar.
    unsafe { hook.install() }.map_err(|e| format!("SteamAPI_RunCallbacks: {e}"))?;
    std::mem::forget(hook);
    mb_shim::invite::serve(|send| match STATE.get() {
        Some(state) => state.answer(send, Instant::now()),
        None => Err("os convites ainda não ligaram".into()),
    });
    Ok(())
}

#[cfg(test)]
mod tests {
    //! Uma Steam de mentira, com as mesmas tabelas de funções.

    use super::*;

    const INVITE: &str = "MB1-ABC123";

    static REGISTERED: AtomicUsize = AtomicUsize::new(0);
    static OVERLAY: AtomicBool = AtomicBool::new(false);
    static OPENED: Mutex<Vec<String>> = Mutex::new(Vec::new());
    static STARTED: AtomicBool = AtomicBool::new(false);

    struct Tables {
        client: usize,
        friends: usize,
        utils: usize,
        apps: usize,
    }

    fn tables() -> &'static Tables {
        static ALL: OnceLock<Tables> = OnceLock::new();
        ALL.get_or_init(|| {
            let make = |slots: &[(usize, usize)]| {
                let mut table = vec![nothing as *const () as usize; 90];
                for (slot, function) in slots {
                    table[*slot] = *function;
                }
                let table = Box::leak(table.into_boxed_slice()).as_ptr();
                Box::leak(Box::new(table)) as *mut *const usize as usize
            };
            Tables {
                client: make(&[
                    (CLIENT_FRIENDS, for_user as *const () as usize),
                    (CLIENT_APPS, for_user as *const () as usize),
                    (CLIENT_UTILS, for_pipe as *const () as usize),
                ]),
                friends: make(&[(OPEN_INVITE, open as *const () as usize)]),
                utils: make(&[(OVERLAY_ON, overlay as *const () as usize)]),
                apps: make(&[(LAUNCH_LINE, line as *const () as usize)]),
            }
        })
    }

    extern "system" fn nothing() {
        panic!("função errada");
    }
    extern "system" fn client() -> Interface {
        if STARTED.load(Acquire) {
            tables().client as Interface
        } else {
            std::ptr::null_mut()
        }
    }
    extern "system" fn one() -> i32 {
        1
    }
    extern "system" fn register(callback: *mut Callback, id: i32) {
        assert_eq!(id, JOIN_REQUESTED);
        REGISTERED.store(callback as usize, Release);
    }
    unsafe extern "system" fn for_user(
        _: Interface,
        _: i32,
        _: i32,
        version: *const c_char,
    ) -> Interface {
        match unsafe { CStr::from_ptr(version) } {
            v if v == FRIENDS => tables().friends as Interface,
            v if v == APPS => tables().apps as Interface,
            _ => std::ptr::null_mut(),
        }
    }
    extern "system" fn for_pipe(_: Interface, _: i32, _: *const c_char) -> Interface {
        tables().utils as Interface
    }
    extern "system" fn overlay(_: Interface) -> bool {
        OVERLAY.load(Acquire)
    }
    unsafe extern "system" fn open(_: Interface, text: *const c_char) {
        let text = unsafe { CStr::from_ptr(text) };
        lock(&OPENED).push(text.to_string_lossy().into_owned());
    }
    unsafe extern "system" fn line(_: Interface, text: *mut u8, room: i32) -> i32 {
        let from = b"-modbridge-convite MB1-DAABERTURA\0";
        assert!(room as usize >= from.len());
        unsafe { text.copy_from_nonoverlapping(from.as_ptr(), from.len()) };
        from.len() as i32
    }

    #[test]
    fn invites_go_out_and_come_in() {
        let api = Api {
            client,
            user: one,
            pipe: one,
            register,
        };
        assert!(
            STATE
                .set(State::new(api, Path::new("nada"), Box::new(|_| {})))
                .is_ok()
        );
        let state = STATE.get().unwrap();
        let mut now = Instant::now();
        let mut tick = || {
            now += LOOKS;
            unsafe { state.tick(now) };
            now
        };

        // O jogo ainda não ligou a Steam.
        let at = tick();
        assert!(state.answer(INVITE, at).unwrap_err().contains("Steam"));
        assert_eq!(state.answer("", at), Ok(None));

        // Ligou: o convite com que ela abriu o jogo já está aqui.
        STARTED.store(true, Release);
        let at = tick();
        let opened = state.answer("", at).unwrap();
        assert_eq!(opened.as_deref(), Some("MB1-DAABERTURA"));
        assert_eq!(state.answer("", at), Ok(None));

        // Convidar precisa da sobreposição, e a janela só abre na linha de execução da Steam.
        assert!(
            state
                .answer(INVITE, at)
                .unwrap_err()
                .contains("sobreposição")
        );
        OVERLAY.store(true, Release);
        let at = tick();
        assert!(state.answer("outra coisa", at).is_err());
        assert_eq!(state.answer(INVITE, at), Ok(None));
        assert!(lock(&OPENED).is_empty());
        unsafe { state.tick(at) };
        tick();
        assert_eq!(*lock(&OPENED), [format!("-modbridge-convite {INVITE}")]);
        assert!(
            state.answer(INVITE, at + QUIET * 2).is_err(),
            "o jogo parou"
        );

        // Um convite aceito com o jogo aberto, pelas duas entradas que a Steam pode usar.
        let callback = REGISTERED.load(Acquire) as *mut Callback;
        let mut told = [0u8; JOIN_SIZE as usize];
        let text = connect_line(INVITE).unwrap();
        told[JOIN_TEXT..JOIN_TEXT + text.len()].copy_from_slice(text.as_bytes());
        let table = unsafe { &*(*callback).table };
        assert_eq!(unsafe { (table.size)(callback) }, JOIN_SIZE);
        for run in [table.run, table.run_result] {
            unsafe { run(callback, told.as_ptr()) };
            let got = state.answer("", Instant::now()).unwrap();
            assert_eq!(got.as_deref(), Some(INVITE));
        }
        told[JOIN_TEXT] = b'?';
        unsafe { (table.run)(callback, told.as_ptr()) };
        assert_eq!(state.answer("", Instant::now()), Ok(None), "não é nosso");
    }
}
