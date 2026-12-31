//! Do pedido do DirectX 9 até cada quadro mostrado.

use std::ffi::c_void;
use std::sync::atomic::{AtomicBool, AtomicU32, AtomicU64, AtomicUsize, Ordering::*};
use std::sync::{Mutex, OnceLock, PoisonError};
use std::time::{Duration, Instant};

use mb_loader::hooks::{InlineHook, VtableHook};
use windows::Win32::Foundation::{E_NOINTERFACE, HWND, RECT};
use windows::Win32::Graphics::Direct3D9::*;
use windows::Win32::Graphics::Gdi::{
    GetMonitorInfoW, MONITOR_DEFAULTTOPRIMARY, MONITORINFO, MonitorFromWindow,
};
use windows::Win32::System::LibraryLoader::{GetModuleHandleW, GetProcAddress};
use windows::Win32::UI::WindowsAndMessaging::{
    GWL_STYLE, GetWindowLongW, GetWindowRect, IsIconic, SET_WINDOW_POS_FLAGS, SWP_ASYNCWINDOWPOS,
    SWP_FRAMECHANGED, SWP_NOACTIVATE, SWP_NOZORDER, SetWindowLongW, SetWindowPos, WS_CAPTION,
    WS_MAXIMIZEBOX, WS_MINIMIZEBOX, WS_POPUP, WS_SYSMENU, WS_THICKFRAME,
};
use windows::core::{GUID, Interface, s, w};

use crate::scene;

type Hr = i32;
type Raw = *mut c_void;

/// `D3DPOOL_MANAGED`, que o 9Ex recusa, e a que ele aceita no lugar (não está na documentação; medida em 28/12/2026).
const MANAGED: u32 = 1;
const MANAGED_EX: u32 = 6;
/// `D3DERR_INVALIDCALL`.
const D3DERR_INVALIDCALL: Hr = 0x8876_086C_u32 as Hr;

pub type Log = Box<dyn Fn(&str) + Send + Sync>;
/// Chamado antes de cada quadro ir para a tela, na thread que o mostra.
pub type Frame = Box<dyn Fn(&IDirect3DDevice9) + Send + Sync>;

pub struct Options {
    /// A tela cheia vira uma janela sem borda: o monitor não muda de resolução.
    pub borderless: bool,
    /// O jogo tem o próprio ritmo. Em janela, ele não espera o monitor: quem evita a imagem cortada é o Windows, e a espera é pelo ritmo
    /// dele, que pode ser menor que o do jogo. Num jogo de passo fixo, isso é câmera lenta.
    pub own_pace: bool,
    pub log: Log,
    pub frame: Frame,
}

/// Os lugares das funções nas tabelas do DirectX 9.
mod at {
    pub const ASK: usize = 0;
    pub const COUNT_MODES: usize = 6;
    pub const MODE: usize = 7;
    pub const CREATE_DEVICE: usize = 16;
    pub const RESET: usize = 16;
    pub const PRESENT: usize = 17;
    pub const TEXTURE: usize = 23;
    pub const VOLUME: usize = 24;
    pub const CUBE: usize = 25;
    pub const VERTICES: usize = 26;
    pub const INDICES: usize = 27;
    /// A descrição, em cada tipo de recurso.
    pub const LEVEL: usize = 17;
    pub const SURFACE: usize = 12;
    pub const PART: usize = 8;
    pub const BUFFER: usize = 13;
}

static OPTIONS: OnceLock<Options> = OnceLock::new();
static ENTRY: Mutex<Option<InlineHook>> = Mutex::new(None);
static INSIDE: Mutex<Vec<InlineHook>> = Mutex::new(Vec::new());
static HOOKS: Mutex<Vec<VtableHook>> = Mutex::new(Vec::new());
static FRAMES: AtomicU64 = AtomicU64::new(0);
/// Quanto o Windows segurou o jogo ao mostrar os quadros, em microssegundos.
static HELD: AtomicU64 = AtomicU64::new(0);

/// Recursos que o jogo pediu e não teve; só os primeiros vão para o registro.
static REFUSED: AtomicUsize = AtomicUsize::new(0);

static CREATE: AtomicUsize = AtomicUsize::new(0);
static CREATE_DEVICE: AtomicUsize = AtomicUsize::new(0);
static ASK: AtomicUsize = AtomicUsize::new(0);
static RESET: AtomicUsize = AtomicUsize::new(0);
static PRESENT: AtomicUsize = AtomicUsize::new(0);
static TEXTURE: AtomicUsize = AtomicUsize::new(0);
static VOLUME: AtomicUsize = AtomicUsize::new(0);
static CUBE: AtomicUsize = AtomicUsize::new(0);
static VERTICES: AtomicUsize = AtomicUsize::new(0);
static INDICES: AtomicUsize = AtomicUsize::new(0);

/// Quantos quadros o jogo já mostrou.
pub fn frames() -> u64 {
    FRAMES.load(Relaxed)
}

/// Outra imagem está por cima da do jogo inteira: mostrar a dele só o seguraria, à espera do monitor.
static COVERED: AtomicBool = AtomicBool::new(false);

/// A janela que cobre o monitor no lugar da tela cheia, ou 0; e quantas vezes ela ainda pode ser posta de volta, para não brigar sem fim.
static FILLED: AtomicUsize = AtomicUsize::new(0);
static FILLS: AtomicU32 = AtomicU32::new(0);
const MOST_FILLS: u32 = 10;
/// De quantos em quantos quadros ela é conferida.
const CHECK: u64 = 15;
/// De quanto em quanto tempo um quadro coberto vai mesmo assim para a janela, se a Steam estiver nela.
const STORE: Duration = Duration::from_millis(100);

/// Enquanto valer, os quadros do jogo não vão para a janela dele.
pub fn cover(yes: bool) {
    COVERED.store(yes, Relaxed);
}

/// Quanto tempo o jogo já passou esperando o Windows mostrar os quadros.
pub fn held() -> Duration {
    Duration::from_micros(HELD.load(Relaxed))
}

/// Passa a atender o DirectX 9 do jogo. Só vale para o que ele criar depois: tem de vir antes do vídeo dele.
pub fn start(options: Options) -> Result<(), String> {
    let mut entry = ENTRY.lock().unwrap_or_else(PoisonError::into_inner);
    if entry.is_some() {
        return Err("o DirectX 9 já está acompanhado".into());
    }
    // SAFETY: textos fixos terminados em zero.
    let target = unsafe {
        let module = GetModuleHandleW(w!("d3d9.dll")).map_err(|_| "o jogo não carregou o d3d9")?;
        GetProcAddress(module, s!("Direct3DCreate9")).ok_or("o d3d9 não tem Direct3DCreate9")?
    };
    OPTIONS
        .set(options)
        .map_err(|_| "o DirectX 9 já está acompanhado")?;
    // SAFETY: função do sistema, que fica carregada; o desvio tem a mesma assinatura.
    let mut hook = unsafe { InlineHook::new(target as usize, create as *const () as usize) }
        .map_err(|e| format!("Direct3DCreate9: {e}"))?;
    CREATE.store(hook.trampoline(), Release);
    // SAFETY: o original já está guardado, e o desvio fica até o processo acabar.
    unsafe { hook.install() }.map_err(|e| format!("Direct3DCreate9: {e}"))?;
    *entry = Some(hook);
    Ok(())
}

fn log(text: &str) {
    if let Some(options) = OPTIONS.get() {
        (options.log)(text);
    }
}

/// Troca uma função na tabela de um objeto, uma vez por tabela.
///
/// # Safety
/// `object` é um objeto vivo com a função `index`, e `detour` tem a assinatura dela.
unsafe fn swap(object: Raw, index: usize, detour: usize, original: &AtomicUsize) {
    // SAFETY: contrato.
    if unsafe { *(*object.cast::<*const usize>()).add(index) } == detour {
        return;
    }
    // SAFETY: contrato; o original é guardado antes da troca.
    let made = unsafe { VtableHook::new(object, index, detour) }.and_then(|mut hook| {
        original.store(hook.original(), Release);
        unsafe { hook.install() }.map(|()| hook)
    });
    match made {
        Ok(hook) => HOOKS
            .lock()
            .unwrap_or_else(PoisonError::into_inner)
            .push(hook),
        Err(e) => log(&format!("DirectX 9, função {index}: {e}")),
    }
}

/// Entra na própria função, e a tabela segue como era: a sobreposição do Steam toma por original o que achar nela, e as duas
/// ficariam se chamando em círculo.
///
/// # Safety
/// Como em [`swap`].
unsafe fn enter(object: Raw, index: usize, detour: usize, original: &AtomicUsize) {
    let mut inside = INSIDE.lock().unwrap_or_else(PoisonError::into_inner);
    // SAFETY: contrato.
    let target = unsafe { *(*object.cast::<*const usize>()).add(index) };
    if original.load(Acquire) != 0 {
        if !inside.iter().any(|h| h.target() == target) {
            log(&format!(
                "DirectX 9, função {index}: há outra, e ela não é acompanhada"
            ));
        }
        return;
    }
    // SAFETY: contrato; o original é guardado antes da troca.
    let made = unsafe { InlineHook::new(target, detour) }.and_then(|mut hook| {
        original.store(hook.trampoline(), Release);
        unsafe { hook.install() }.map(|()| hook)
    });
    match made {
        Ok(hook) => inside.push(hook),
        Err(e) => log(&format!("DirectX 9, função {index}: {e}")),
    }
}

/// Chama a função guardada, com a assinatura do desvio.
macro_rules! original {
    ($at:ident as fn($($ty:ty),*) -> $out:ty) => {
        std::mem::transmute::<usize, unsafe extern "system" fn($($ty),*) -> $out>($at.load(Acquire))
    };
}

unsafe extern "system" fn create(version: u32) -> Raw {
    // SAFETY: os argumentos são os do jogo.
    unsafe {
        let made = match Direct3DCreate9Ex(version) {
            Ok(ex) => {
                log("DirectX 9Ex no lugar do 9");
                let ex = ex.into_raw();
                modes(ex, original!(CREATE as fn(u32) -> Raw)(version));
                ex
            }
            Err(e) => {
                log(&format!("sem DirectX 9Ex ({e}): o jogo segue no 9"));
                original!(CREATE as fn(u32) -> Raw)(version)
            }
        };
        if !made.is_null() {
            let detour = create_device as *const () as usize;
            enter(made, at::CREATE_DEVICE, detour, &CREATE_DEVICE);
        }
        made
    }
}

/// Um DirectX 9 comum, só para dizer os modos de vídeo, e as funções dele: `(objeto, quantos, qual)`.
///
/// O 9 mostra um modo de 60 Hz ao lado do de 59,94; o 9Ex, não, e há jogo que só aceita 60 exatos: sem ele, fica sem resolução.
static PLAIN: OnceLock<(usize, usize, usize)> = OnceLock::new();

/// # Safety
/// `ex` e `plain` são objetos do DirectX 9 vivos, ou `plain` é nulo. `plain` passa a ser nosso.
unsafe fn modes(ex: Raw, plain: Raw) {
    if plain.is_null() {
        return;
    }
    // SAFETY: contrato. As funções são lidas antes da troca: as duas tabelas podem ser a mesma.
    unsafe {
        let table = *plain.cast::<*const usize>();
        let all = (
            plain as usize,
            *table.add(at::COUNT_MODES),
            *table.add(at::MODE),
        );
        if PLAIN.set(all).is_err() {
            drop(IDirect3D9::from_raw(plain));
        }
        // O que estava ali não é chamado de novo.
        let unused = AtomicUsize::new(0);
        swap(
            ex,
            at::COUNT_MODES,
            count_modes as *const () as usize,
            &unused,
        );
        swap(ex, at::MODE, mode as *const () as usize, &unused);
    }
}

unsafe extern "system" fn count_modes(_this: Raw, adapter: u32, format: u32) -> u32 {
    let Some((plain, count, _)) = PLAIN.get() else {
        return 0;
    };
    // SAFETY: função do objeto guardado, com esta assinatura.
    unsafe {
        let call: unsafe extern "system" fn(Raw, u32, u32) -> u32 = std::mem::transmute(*count);
        call(*plain as Raw, adapter, format)
    }
}

unsafe extern "system" fn mode(
    _this: Raw,
    adapter: u32,
    format: u32,
    index: u32,
    out: *mut D3DDISPLAYMODE,
) -> Hr {
    let Some((plain, _, mode)) = PLAIN.get() else {
        return D3DERR_INVALIDCALL;
    };
    // SAFETY: função do objeto guardado, com esta assinatura.
    unsafe {
        let call: unsafe extern "system" fn(Raw, u32, u32, u32, *mut D3DDISPLAYMODE) -> Hr =
            std::mem::transmute(*mode);
        call(*plain as Raw, adapter, format, index, out)
    }
}

unsafe extern "system" fn create_device(
    this: Raw,
    adapter: u32,
    kind: u32,
    focus: HWND,
    flags: u32,
    wanted: *mut D3DPRESENT_PARAMETERS,
    out: *mut Raw,
) -> Hr {
    // SAFETY: os argumentos são os do jogo; `wanted` e `out` só são usados se existirem.
    unsafe {
        if let Some(wanted) = wanted.as_mut() {
            window(wanted, focus);
            pace(wanted);
            scene::opening(wanted);
        }
        let call = original!(
            CREATE_DEVICE
                as fn(Raw, u32, u32, HWND, u32, *mut D3DPRESENT_PARAMETERS, *mut Raw) -> Hr
        );
        let result = call(this, adapter, kind, focus, flags, wanted, out);
        let size = wanted
            .as_ref()
            .map(|p| (p.BackBufferWidth, p.BackBufferHeight));
        if result < 0 || out.is_null() || (*out).is_null() {
            log(&format!(
                "o vídeo do jogo não abriu ({size:?}): {result:08X}"
            ));
            return result;
        }
        let device = *out;
        let ex = IDirect3DDevice9::from_raw_borrowed(&device).is_some_and(|d| newer(d).is_some());
        log(&format!("vídeo do jogo aberto: {size:?}, 9Ex: {ex}"));
        enter(device, at::RESET, reset as *const () as usize, &RESET);
        enter(device, at::PRESENT, present as *const () as usize, &PRESENT);
        if ex {
            swap(device, at::ASK, ask as *const () as usize, &ASK);
            swap(device, at::TEXTURE, texture as *const () as usize, &TEXTURE);
            swap(device, at::VOLUME, volume as *const () as usize, &VOLUME);
            swap(device, at::CUBE, cube as *const () as usize, &CUBE);
            swap(
                device,
                at::VERTICES,
                vertices as *const () as usize,
                &VERTICES,
            );
            swap(device, at::INDICES, indices as *const () as usize, &INDICES);
        }
        opened(this_device(&device), wanted);
        result
    }
}

/// # Safety
/// `raw` é o vídeo do jogo, vivo.
unsafe fn this_device(raw: &Raw) -> Option<&IDirect3DDevice9> {
    // SAFETY: contrato.
    unsafe { IDirect3DDevice9::from_raw_borrowed(raw) }
}

/// # Safety
/// `wanted` é nulo ou o que o jogo pediu.
unsafe fn opened(device: Option<&IDirect3DDevice9>, wanted: *const D3DPRESENT_PARAMETERS) {
    // SAFETY: contrato.
    if let (Some(device), Some(wanted)) = (device, unsafe { wanted.as_ref() })
        && !scene::opened(device, wanted)
    {
        log("a placa não deixa ler a profundidade: sem DLSS nem quadros gerados");
    }
}

/// O 9Ex por trás do vídeo do jogo. O jogo não o vê: ver [`ask`].
pub fn newer(device: &IDirect3DDevice9) -> Option<IDirect3DDevice9Ex> {
    if ASK.load(Acquire) == 0 {
        return device.cast().ok();
    }
    let mut out = std::ptr::null_mut();
    // SAFETY: o original foi guardado com esta assinatura, e entrega uma referência nossa.
    unsafe {
        let call = original!(ASK as fn(Raw, *const GUID, *mut Raw) -> Hr);
        let result = call(device.as_raw(), &IDirect3DDevice9Ex::IID, &mut out);
        (result >= 0 && !out.is_null()).then(|| IDirect3DDevice9Ex::from_raw(out))
    }
}

/// A D3DX pergunta se o vídeo é 9Ex, e nesse caso recusa a memória gerenciada antes de tentar: para o jogo, ele é o 9.
unsafe extern "system" fn ask(this: Raw, what: *const GUID, out: *mut Raw) -> Hr {
    // SAFETY: os argumentos são os do jogo.
    unsafe {
        if what.as_ref() == Some(&IDirect3DDevice9Ex::IID) && !out.is_null() {
            out.write(std::ptr::null_mut());
            return E_NOINTERFACE.0;
        }
        original!(ASK as fn(Raw, *const GUID, *mut Raw) -> Hr)(this, what, out)
    }
}

unsafe extern "system" fn reset(this: Raw, wanted: *mut D3DPRESENT_PARAMETERS) -> Hr {
    // SAFETY: como em `create_device`.
    unsafe {
        if let Some(wanted) = wanted.as_mut() {
            window(wanted, HWND::default());
            pace(wanted);
            scene::plain(wanted);
        }
        crate::menu::forget();
        let result = original!(RESET as fn(Raw, *mut D3DPRESENT_PARAMETERS) -> Hr)(this, wanted);
        if result < 0 {
            log(&format!("o vídeo do jogo não se refez: {result:08X}"));
        } else {
            opened(this_device(&this), wanted);
        }
        result
    }
}

/// A sobreposição da Steam só responde ao atalho se vir algum quadro do jogo, mesmo coberto.
fn shows_the_store() -> bool {
    static LAST: Mutex<Option<Instant>> = Mutex::new(None);
    let mut last = LAST.lock().unwrap_or_else(PoisonError::into_inner);
    if last.is_some_and(|t| t.elapsed() < STORE) || !mb_menu::store::here() {
        return false;
    }
    *last = Some(Instant::now());
    true
}

unsafe extern "system" fn present(
    this: Raw,
    source: *const RECT,
    dest: *const RECT,
    window: HWND,
    dirty: *const c_void,
) -> Hr {
    // SAFETY: os argumentos são os do jogo, e `this` é o vídeo dele.
    unsafe {
        FRAMES.fetch_add(1, Relaxed);
        stay();
        if let (Some(options), Some(device)) =
            (OPTIONS.get(), IDirect3DDevice9::from_raw_borrowed(&this))
        {
            scene::finish(device);
            (options.frame)(device);
        }
        if COVERED.load(Relaxed) && !shows_the_store() {
            return 0;
        }
        let call =
            original!(PRESENT as fn(Raw, *const RECT, *const RECT, HWND, *const c_void) -> Hr);
        let from = Instant::now();
        let result = call(this, source, dest, window, dirty);
        HELD.fetch_add(from.elapsed().as_micros() as u64, Relaxed);
        result
    }
}

/// Ver [`Options::own_pace`].
fn pace(wanted: &mut D3DPRESENT_PARAMETERS) {
    if wanted.Windowed.as_bool() && OPTIONS.get().is_some_and(|o| o.own_pace) {
        wanted.PresentationInterval = D3DPRESENT_INTERVAL_IMMEDIATE as u32;
    }
}

fn pool(asked: u32) -> u32 {
    if asked == MANAGED { MANAGED_EX } else { asked }
}

/// As criações de recursos: iguais às do jogo, fora a memória pedida.
macro_rules! resources {
    ($($name:ident $at:ident $disguise:ident ($($arg:ident: $ty:ty),*);)*) => { $(
        unsafe extern "system" fn $name(this: Raw, $($arg: $ty,)* asked: u32, out: *mut Raw, shared: Raw) -> Hr {
            // SAFETY: os argumentos são os do jogo.
            let result = unsafe {
                original!($at as fn(Raw, $($ty,)* u32, *mut Raw, Raw) -> Hr)(this, $($arg,)* pool(asked), out, shared)
            };
            if result < 0 && REFUSED.fetch_add(1, Relaxed) < 20 {
                let asked = [$($arg),*, asked];
                log(&format!("{} recusado, {asked:?}: {result:08X}", stringify!($name)));
            }
            // SAFETY: a criação deu certo: `out` tem o recurso novo.
            if result >= 0 && asked == MANAGED && let Some(made) = unsafe { out.as_ref() } {
                unsafe { $disguise(*made) };
            }
            result
        }
    )* };
}

resources! {
    texture TEXTURE flat (width: u32, height: u32, levels: u32, usage: u32, format: u32);
    volume VOLUME deep (width: u32, height: u32, depth: u32, levels: u32, usage: u32, format: u32);
    cube CUBE six (edge: u32, levels: u32, usage: u32, format: u32);
    vertices VERTICES buffer (length: u32, usage: u32, fvf: u32);
    indices INDICES buffer (length: u32, usage: u32, format: u32);
}

/// Quem pergunta a um recurso que memória ele tem ouve a que pediu: a D3DX recusa a que não conhece.
///
/// Cada tipo de recurso tem a sua tabela, e a função de cada uma fica aqui: `(tabela, original)`.
static TABLES: [(AtomicUsize, AtomicUsize); 16] =
    [const { (AtomicUsize::new(0), AtomicUsize::new(0)) }; 16];

/// # Safety
/// `this` é um objeto vivo cuja tabela passou por [`disguise`].
unsafe fn describer(this: Raw) -> usize {
    // SAFETY: contrato.
    let table = unsafe { *this.cast::<usize>() };
    let found = TABLES.iter().find(|(t, _)| t.load(Acquire) == table);
    found.map_or(0, |(_, original)| original.load(Acquire))
}

/// # Safety
/// `this` é um objeto vivo do DirectX, e `index` é a função que o descreve, com a assinatura de `detour`.
unsafe fn disguise(this: Raw, index: usize, detour: usize) {
    // SAFETY: contrato.
    let table = unsafe { *this.cast::<usize>() };
    if TABLES.iter().any(|(t, _)| t.load(Acquire) == table) {
        return;
    }
    let mut hooks = HOOKS.lock().unwrap_or_else(PoisonError::into_inner);
    let free = TABLES.iter().find(|(t, _)| t.load(Acquire) == 0);
    let Some((slot, original)) = free else { return };
    if TABLES.iter().any(|(t, _)| t.load(Acquire) == table) {
        return;
    }
    // SAFETY: contrato; o original é guardado antes da troca.
    if let Ok(mut hook) = unsafe { VtableHook::new(this, index, detour) } {
        original.store(hook.original(), Release);
        slot.store(table, Release);
        // SAFETY: como acima.
        if unsafe { hook.install() }.is_ok() {
            hooks.push(hook);
        }
    }
}

/// Todas as descrições do DirectX 9 têm a memória no quarto lugar.
///
/// # Safety
/// `out` é nulo ou uma descrição do DirectX 9.
unsafe fn as_asked(result: Hr, out: *mut u32) -> Hr {
    // SAFETY: contrato.
    unsafe {
        if result >= 0 && !out.is_null() && *out.add(3) == MANAGED_EX {
            *out.add(3) = MANAGED;
        }
    }
    result
}

unsafe extern "system" fn describe(this: Raw, out: *mut u32) -> Hr {
    // SAFETY: os argumentos são os do jogo, e a tabela de `this` tem este desvio.
    unsafe {
        let call: unsafe extern "system" fn(Raw, *mut u32) -> Hr =
            std::mem::transmute(describer(this));
        as_asked(call(this, out), out)
    }
}

unsafe extern "system" fn describe_level(this: Raw, level: u32, out: *mut u32) -> Hr {
    // SAFETY: como em `describe`.
    unsafe {
        let call: unsafe extern "system" fn(Raw, u32, *mut u32) -> Hr =
            std::mem::transmute(describer(this));
        as_asked(call(this, level, out), out)
    }
}

/// Texturas, e as partes delas.
///
/// # Safety
/// `made` é um recurso vivo do tipo de cada função.
unsafe fn flat(made: Raw) {
    // SAFETY: contrato.
    unsafe {
        disguise(made, at::LEVEL, describe_level as *const () as usize);
        let part = IDirect3DTexture9::from_raw_borrowed(&made).map(|t| t.GetSurfaceLevel(0));
        if let Some(Ok(part)) = part {
            disguise(part.as_raw(), at::SURFACE, describe as *const () as usize);
        }
    }
}

unsafe fn six(made: Raw) {
    // SAFETY: contrato.
    unsafe {
        disguise(made, at::LEVEL, describe_level as *const () as usize);
        let part = IDirect3DCubeTexture9::from_raw_borrowed(&made)
            .map(|t| t.GetCubeMapSurface(D3DCUBEMAP_FACE_POSITIVE_X, 0));
        if let Some(Ok(part)) = part {
            disguise(part.as_raw(), at::SURFACE, describe as *const () as usize);
        }
    }
}

unsafe fn deep(made: Raw) {
    // SAFETY: contrato.
    unsafe {
        disguise(made, at::LEVEL, describe_level as *const () as usize);
        let part = IDirect3DVolumeTexture9::from_raw_borrowed(&made).map(|t| t.GetVolumeLevel(0));
        if let Some(Ok(part)) = part {
            disguise(part.as_raw(), at::PART, describe as *const () as usize);
        }
    }
}

unsafe fn buffer(made: Raw) {
    // SAFETY: contrato.
    unsafe { disguise(made, at::BUFFER, describe as *const () as usize) };
}

/// Com a tela cheia pedida, põe a janela sem borda por cima do monitor dela, e pede uma janela.
///
/// # Safety
/// Na thread da janela, com janelas do jogo.
unsafe fn window(wanted: &mut D3DPRESENT_PARAMETERS, focus: HWND) {
    if wanted.Windowed.as_bool() || !OPTIONS.get().is_some_and(|o| o.borderless) {
        return;
    }
    windowed(wanted);
    let window = if wanted.hDeviceWindow.is_invalid() {
        focus
    } else {
        wanted.hDeviceWindow
    };
    if window.is_invalid() {
        return;
    }
    // SAFETY: contrato.
    unsafe {
        let border = WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX;
        let style = GetWindowLongW(window, GWL_STYLE) as u32 & !border.0 | WS_POPUP.0;
        SetWindowLongW(window, GWL_STYLE, style as i32);
        fill(window, SWP_FRAMECHANGED);
    }
    FILLS.store(MOST_FILLS, Relaxed);
    FILLED.store(window.0 as usize, Release);
}

/// Põe a janela por cima do monitor em que ela está, se ainda não estiver.
fn fill(window: HWND, how: SET_WINDOW_POS_FLAGS) -> bool {
    let mut info = MONITORINFO {
        cbSize: size_of::<MONITORINFO>() as u32,
        ..Default::default()
    };
    let mut now = RECT::default();
    // SAFETY: só estruturas nossas; com a janela já fechada, as chamadas falham.
    unsafe {
        let monitor = MonitorFromWindow(window, MONITOR_DEFAULTTOPRIMARY);
        if !GetMonitorInfoW(monitor, &mut info).as_bool()
            || GetWindowRect(window, &mut now).is_err()
        {
            return false;
        }
        let r = info.rcMonitor;
        if now == r && how.0 == 0 {
            return false;
        }
        let size = [r.right - r.left, r.bottom - r.top];
        let how = how | SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS;
        let done = SetWindowPos(window, None, r.left, r.top, size[0], size[1], how);
        log(&format!(
            "tela cheia sem borda em {}x{}, antes {}x{}: {}",
            size[0],
            size[1],
            now.right - now.left,
            now.bottom - now.top,
            done.is_ok()
        ));
    }
    true
}

/// Há jogos que, depois de abrir o vídeo, dão à janela o tamanho da imagem deles: ela volta a cobrir o monitor. Com a borda de volta, a
/// pessoa trocou para o modo em janela, e ela é do jogo.
fn stay() {
    let window = HWND(std::ptr::with_exposed_provenance_mut(FILLED.load(Acquire)));
    if window.is_invalid() || !FRAMES.load(Relaxed).is_multiple_of(CHECK) {
        return;
    }
    // SAFETY: só perguntas ao Windows.
    let (style, minimized) = unsafe {
        let style = GetWindowLongW(window, GWL_STYLE) as u32;
        (style, IsIconic(window).as_bool())
    };
    if style & WS_CAPTION.0 == WS_CAPTION.0 || FILLS.load(Relaxed) == 0 {
        FILLED.store(0, Release);
    } else if !minimized && fill(window, SET_WINDOW_POS_FLAGS(0)) {
        FILLS.fetch_sub(1, Relaxed);
    }
}

fn windowed(wanted: &mut D3DPRESENT_PARAMETERS) {
    wanted.Windowed = true.into();
    // Numa janela, quem dita a taxa é o monitor: outro valor é recusado.
    wanted.FullScreen_RefreshRateInHz = 0;
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_full_screen_becomes_a_window() {
        let mut wanted = D3DPRESENT_PARAMETERS {
            BackBufferWidth: 1920,
            FullScreen_RefreshRateInHz: 60,
            ..Default::default()
        };
        windowed(&mut wanted);
        assert!(wanted.Windowed.as_bool());
        assert_eq!(wanted.FullScreen_RefreshRateInHz, 0);
        assert_eq!(wanted.BackBufferWidth, 1920);
    }

    #[test]
    fn only_the_managed_memory_changes() {
        assert_eq!([0, 1, 2, 3].map(pool), [0, 6, 2, 3]);
    }
}
