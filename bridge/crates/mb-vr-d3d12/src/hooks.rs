//! Os ganchos do DXGI e do D3D12.
//!
//! Ficam **dentro das funções** da `dxgi.dll` do Windows, e a tabela virtual nunca muda. Motivos:
//!
//! - Ficam embaixo do Streamline (`sl.interposer.dll`) e da geração de quadros do FSR e do XeSS, que entregam ao jogo
//!   um objeto deles e no fim chamam o DXGI de verdade. Aqui chega sempre o que vai para o monitor.
//! - A sobreposição da Steam (Shift+Tab) lê a tabela quando nasce uma swapchain e se prende à função que achar lá, e só à última.
//!   Com o nosso desvio na tabela, ela se prendia a ele: sumia quando ele saía, ou os dois ficavam se chamando sem fim. Provado com a
//!   DLL dela em `tests/tela/steam.rs`.
//! - Convivem com quem também troca o começo da função, antes ou depois de nós: o salto de um leva ao do outro.
//!
//! Cada gancho entra uma vez, na primeira vez em que o jogo é acompanhado, com as outras threads paradas por um instante. Depois fica:
//! ligar e desligar só diz quem ouve, sem parar ninguém, e sem ouvinte o desvio apenas repassa. Quem nunca ligou nada não tem gancho.

use std::cell::Cell;
use std::ffi::c_void;
use std::mem::{offset_of, transmute};
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, AtomicU32, AtomicUsize, Ordering::*};
use std::sync::{Arc, Mutex, MutexGuard, PoisonError, RwLock};
use std::time::Duration;

use mb_loader::cost::Cost;
use mb_loader::hooks::{HookError, InlineHook, VtableHook};
use windows::Win32::Foundation::{HMODULE, HWND};
use windows::Win32::Graphics::Direct3D::{D3D_DRIVER_TYPE_WARP, D3D_FEATURE_LEVEL};
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Dxgi::*;
use windows::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryW};
use windows::Win32::System::SystemInformation::GetSystemDirectoryW;
use windows::core::{GUID, HRESULT, HSTRING, IUnknown, Interface, PCSTR, s};

use crate::capture::Capture;
use crate::over;

/// Função original de cada desvio.
struct Original(AtomicUsize);

impl Original {
    const fn new() -> Self {
        Self(AtomicUsize::new(0))
    }

    /// # Safety
    /// `F` é o tipo da função da posição correspondente. O desvio só roda depois de [`install_one`] preencher o valor.
    unsafe fn get<F: Copy>(&self) -> F {
        const { assert!(size_of::<F>() == size_of::<usize>()) };
        let address = self.0.load(Acquire);
        // SAFETY: garantido por quem chama.
        unsafe { std::mem::transmute_copy::<usize, F>(&address) }
    }
}

type CreateSwapChainFn = unsafe extern "system" fn(
    *mut c_void,
    *mut c_void,
    *mut DXGI_SWAP_CHAIN_DESC,
    *mut *mut c_void,
) -> HRESULT;
type CreateForHwndFn = unsafe extern "system" fn(
    *mut c_void,
    *mut c_void,
    HWND,
    *const DXGI_SWAP_CHAIN_DESC1,
    *const DXGI_SWAP_CHAIN_FULLSCREEN_DESC,
    *mut c_void,
    *mut *mut c_void,
) -> HRESULT;
type CreateForCoreWindowFn = unsafe extern "system" fn(
    *mut c_void,
    *mut c_void,
    *mut c_void,
    *const DXGI_SWAP_CHAIN_DESC1,
    *mut c_void,
    *mut *mut c_void,
) -> HRESULT;
type CreateForCompositionFn = unsafe extern "system" fn(
    *mut c_void,
    *mut c_void,
    *const DXGI_SWAP_CHAIN_DESC1,
    *mut c_void,
    *mut *mut c_void,
) -> HRESULT;
type PresentFn = unsafe extern "system" fn(*mut c_void, u32, DXGI_PRESENT) -> HRESULT;
type Present1Fn = unsafe extern "system" fn(
    *mut c_void,
    u32,
    DXGI_PRESENT,
    *const DXGI_PRESENT_PARAMETERS,
) -> HRESULT;
type ResizeBuffersFn =
    unsafe extern "system" fn(*mut c_void, u32, u32, u32, DXGI_FORMAT, u32) -> HRESULT;
type ResizeBuffers1Fn = unsafe extern "system" fn(
    *mut c_void,
    u32,
    u32,
    u32,
    DXGI_FORMAT,
    u32,
    *const u32,
    *const *mut c_void,
) -> HRESULT;
type SetColorSpaceFn = unsafe extern "system" fn(*mut c_void, DXGI_COLOR_SPACE_TYPE) -> HRESULT;
type ExecuteFn = unsafe extern "system" fn(*mut c_void, u32, *const *mut c_void);

static CREATE: Original = Original::new();
static CREATE_HWND: Original = Original::new();
static CREATE_CORE: Original = Original::new();
static CREATE_COMPOSITION: Original = Original::new();
static PRESENT: Original = Original::new();
static PRESENT1: Original = Original::new();
static RESIZE: Original = Original::new();
static RESIZE1: Original = Original::new();
static SET_COLOR: Original = Original::new();
static EXECUTE: Original = Original::new();

/// Quantas sessões estão mostrando o jogo no headset.
static OWN_PACE: AtomicUsize = AtomicUsize::new(0);

/// Enquanto existir, o jogo não espera o monitor: num de 60 Hz, a sincronização vertical daria ao headset só 30 imagens de cada olho
/// por segundo. A opção do jogo não muda, e volta a valer quando isto sai.
pub(crate) struct OwnPace(());

impl OwnPace {
    pub(crate) fn start() -> Self {
        OWN_PACE.fetch_add(1, Relaxed);
        Self(())
    }
}

impl Drop for OwnPace {
    fn drop(&mut self) {
        OWN_PACE.fetch_sub(1, Relaxed);
    }
}

/// Quantos quadros do monitor o `Present` do jogo espera.
fn pace(asked: u32) -> u32 {
    match OWN_PACE.load(Relaxed) {
        0 => asked,
        _ => 0,
    }
}

/// Só para medir, com o VR ligado: 0 = a janela do monitor recebe tudo, como o jogo faz; 1 = sem esperar a composição do Windows;
/// 2 = uma imagem sim, outra não.
pub static WINDOW: AtomicU32 = AtomicU32::new(0);
/// Como a janela foi criada: opções, imagens de reserva e modo de troca. Preenchido quando [`WINDOW`] não é zero.
pub static WINDOW_IS: [AtomicU32; 3] = [const { AtomicU32::new(0) }; 3];

/// Com que opções mostrar esta imagem na janela. `None` = não mostrar.
///
/// # Safety
/// `this` é a cadeia viva que o jogo mandou mostrar.
unsafe fn window(this: &*mut c_void, flags: DXGI_PRESENT) -> Option<DXGI_PRESENT> {
    static TURN: AtomicU32 = AtomicU32::new(0);
    let how = WINDOW.load(Relaxed);
    if how == 0 || OWN_PACE.load(Relaxed) == 0 || !is_real(flags) {
        return Some(flags);
    }
    // SAFETY: garantido por quem chama; o desvio vale para qualquer versão da interface, e o `cast` confere esta.
    let desc = unsafe {
        borrow::<IDXGISwapChain>(this)?
            .cast::<IDXGISwapChain1>()
            .ok()?
            .GetDesc1()
    };
    let desc = desc.unwrap_or_default();
    let made = [desc.Flags, desc.BufferCount, desc.SwapEffect.0 as u32];
    WINDOW_IS
        .iter()
        .zip(made)
        .for_each(|(to, v)| to.store(v, Relaxed));
    if how == 2 {
        return TURN
            .fetch_add(1, Relaxed)
            .is_multiple_of(2)
            .then_some(flags);
    }
    let free = desc.Flags & DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING.0 as u32 != 0;
    Some(if free {
        flags | DXGI_PRESENT_ALLOW_TEARING
    } else {
        flags
    })
}

/// Quantos são os do DXGI.
const DXGI: usize = 9;

/// Procurando a fila do jogo.
static QUEUES: AtomicBool = AtomicBool::new(false);

/// Quem recebe os avisos dos desvios.
static TARGET: RwLock<Option<Arc<Capture>>> = RwLock::new(None);

/// A placa em que o jogo desenha, depois da primeira imagem capturada.
pub fn device() -> Option<ID3D12Device> {
    let target = TARGET.read().ok()?.clone()?;
    target.source().map(|s| s.0)
}

enum Way {
    Function(InlineHook),
    /// Só se o começo da função não puder ser copiado.
    Table(VtableHook),
}

/// Um por desvio, para sempre: um segundo apontaria para o primeiro (laço infinito).
struct Entry {
    detour: usize,
    way: Way,
}

impl Entry {
    /// Põe o gancho. Se já está lá, não faz nada; se outro programa o apagou, põe de novo.
    fn put(&mut self) -> Result<(), HookError> {
        // SAFETY: funções e tabelas de DLLs do sistema, que nunca são descarregadas; o original já está guardado.
        let mut put = || unsafe {
            match &mut self.way {
                Way::Function(hook) => hook.install(),
                Way::Table(hook) => hook.install(),
            }
        };
        for _ in 0..50 {
            match put() {
                // Uma thread do jogo estava bem no começo da função.
                Err(HookError::Busy(_)) => std::thread::sleep(Duration::from_millis(2)),
                done => return done,
            }
        }
        put()
    }
}

static ENTRIES: Mutex<Vec<Entry>> = Mutex::new(Vec::new());

fn entries() -> MutexGuard<'static, Vec<Entry>> {
    ENTRIES.lock().unwrap_or_else(PoisonError::into_inner)
}

/// Posição de uma função na tabela virtual do tipo gerado pelo `windows`.
macro_rules! index {
    ($table:ty, $function:ident) => {
        offset_of!($table, $function) / size_of::<usize>()
    };
}

// ---- desvios ----

thread_local! {
    /// Uma função enganchada pode chamar outra (ou outro programa pode chamá-la de novo): só a de fora conta.
    static DEPTH: Cell<u32> = const { Cell::new(0) };
}

struct Outer(bool);

impl Outer {
    fn enter() -> Self {
        Self(DEPTH.with(|d| d.replace(d.get() + 1)) == 0)
    }
}

impl Drop for Outer {
    fn drop(&mut self) {
        DEPTH.with(|d| d.set(d.get() - 1));
    }
}

/// Avisa a captura. Um erro nosso nunca chega ao jogo.
/// O que `f` pede ao DXGI é nosso, e não do jogo: os desvios só repassam.
pub(crate) fn quietly<T>(f: impl FnOnce() -> T) -> T {
    let _inside = Outer::enter();
    f()
}

fn tell(outer: &Outer, wait: bool, f: impl FnOnce(&Capture)) {
    if !outer.0 {
        return;
    }
    let guard = if wait {
        TARGET.read().ok()
    } else {
        TARGET.try_read().ok()
    };
    let Some(target) = guard.and_then(|g| g.clone()) else {
        return;
    };
    if catch_unwind(AssertUnwindSafe(|| f(&target))).is_err() {
        target.fail("erro interno na captura da imagem".into());
    }
}

/// O objeto do jogo, sem mexer na contagem de referências.
///
/// # Safety
/// `raw` é nulo ou um objeto vivo que implementa `T`.
unsafe fn borrow<T: Interface>(raw: &*mut c_void) -> Option<&T> {
    // SAFETY: garantido por quem chama.
    unsafe { T::from_raw_borrowed(raw) }
}

fn is_real(flags: DXGI_PRESENT) -> bool {
    flags.0 & DXGI_PRESENT_TEST.0 == 0
}

fn after_present(outer: &Outer, this: *mut c_void, result: HRESULT) {
    let _time = AFTER.start();
    tell(outer, false, |c| c.after_present(this as usize));
    if result == DXGI_ERROR_DEVICE_REMOVED || result == DXGI_ERROR_DEVICE_RESET {
        tell(outer, true, |c| c.device_lost(&result.message()));
    }
}

// SAFETY: (de todos os desvios) mesma assinatura da função trocada; os argumentos são os do jogo, repassados sem
// mudança, e os objetos dele estão vivos durante a chamada.

/// O que mostrar cada imagem custa à thread do jogo: a nossa parte e a do Windows.
static OURS: Cost = Cost::new("a nossa parte antes de mostrar");
static SHOW: Cost = Cost::new("mostrar (Windows e placa)");
static AFTER: Cost = Cost::new("a nossa parte depois de mostrar");
static SUBMIT: Cost = Cost::new("entregar trabalho à placa");
pub const COSTS: &[&Cost] = &[&OURS, &SHOW, &AFTER, &SUBMIT];
/// Só o que é nosso, para somar à parte do conector.
pub const OWN_COSTS: [&Cost; 2] = [&OURS, &AFTER];

unsafe extern "system" fn present(this: *mut c_void, sync: u32, flags: DXGI_PRESENT) -> HRESULT {
    let outer = Outer::enter();
    unsafe {
        if is_real(flags) {
            let _time = OURS.start();
            tell(&outer, false, |c| {
                borrow(&this).into_iter().for_each(|s| c.before_present(s))
            });
        }
        let result = {
            let _time = SHOW.start();
            match window(&this, flags) {
                Some(flags) => PRESENT.get::<PresentFn>()(this, pace(sync), flags),
                None => HRESULT(0),
            }
        };
        after_present(&outer, this, result);
        over::answer(result)
    }
}

unsafe extern "system" fn present1(
    this: *mut c_void,
    sync: u32,
    flags: DXGI_PRESENT,
    parameters: *const DXGI_PRESENT_PARAMETERS,
) -> HRESULT {
    let outer = Outer::enter();
    unsafe {
        if is_real(flags) {
            let _time = OURS.start();
            tell(&outer, false, |c| {
                borrow(&this).into_iter().for_each(|s| c.before_present(s))
            });
        }
        let result = {
            let _time = SHOW.start();
            match window(&this, flags) {
                Some(flags) => PRESENT1.get::<Present1Fn>()(this, pace(sync), flags, parameters),
                None => HRESULT(0),
            }
        };
        after_present(&outer, this, result);
        over::answer(result)
    }
}

unsafe extern "system" fn resize_buffers(
    this: *mut c_void,
    count: u32,
    width: u32,
    height: u32,
    format: DXGI_FORMAT,
    flags: u32,
) -> HRESULT {
    let outer = Outer::enter();
    tell(&outer, true, |c| c.before_resize(this as usize));
    unsafe { RESIZE.get::<ResizeBuffersFn>()(this, count, width, height, format, flags) }
}

#[allow(clippy::too_many_arguments)] // assinatura do DXGI
unsafe extern "system" fn resize_buffers1(
    this: *mut c_void,
    count: u32,
    width: u32,
    height: u32,
    format: DXGI_FORMAT,
    flags: u32,
    masks: *const u32,
    queues: *const *mut c_void,
) -> HRESULT {
    let outer = Outer::enter();
    tell(&outer, true, |c| c.before_resize(this as usize));
    unsafe {
        let result = RESIZE1.get::<ResizeBuffers1Fn>()(
            this, count, width, height, format, flags, masks, queues,
        );
        if result.is_ok() && !queues.is_null() {
            tell(&outer, true, |c| {
                borrow(&*queues)
                    .into_iter()
                    .for_each(|q| c.queue_changed(this as usize, q))
            });
        }
        result
    }
}

unsafe extern "system" fn set_color_space(
    this: *mut c_void,
    color: DXGI_COLOR_SPACE_TYPE,
) -> HRESULT {
    let outer = Outer::enter();
    let result = unsafe { SET_COLOR.get::<SetColorSpaceFn>()(this, color) };
    if result.is_ok() {
        tell(&outer, true, |c| c.color_space(this as usize, color));
    }
    result
}

/// Anota a swapchain criada.
///
/// # Safety
/// `device` e `created` são os argumentos da chamada que devolveu `result`.
unsafe fn after_create(
    outer: &Outer,
    result: HRESULT,
    device: *mut c_void,
    created: *mut *mut c_void,
) {
    if result.is_ok() && !created.is_null() {
        tell(outer, true, |c| {
            // SAFETY: a criação deu certo: `created` foi preenchido e `device` é um objeto COM.
            unsafe {
                borrow::<IUnknown>(&device)
                    .into_iter()
                    .for_each(|d| c.created(*created as usize, d));
            }
        });
    }
}

unsafe extern "system" fn create_swap_chain(
    this: *mut c_void,
    device: *mut c_void,
    desc: *mut DXGI_SWAP_CHAIN_DESC,
    created: *mut *mut c_void,
) -> HRESULT {
    let outer = Outer::enter();
    unsafe {
        let result = CREATE.get::<CreateSwapChainFn>()(this, device, desc, created);
        after_create(&outer, result, device, created);
        result
    }
}

unsafe extern "system" fn create_for_hwnd(
    this: *mut c_void,
    device: *mut c_void,
    window: HWND,
    desc: *const DXGI_SWAP_CHAIN_DESC1,
    fullscreen: *const DXGI_SWAP_CHAIN_FULLSCREEN_DESC,
    output: *mut c_void,
    created: *mut *mut c_void,
) -> HRESULT {
    let outer = Outer::enter();
    unsafe {
        let result = CREATE_HWND.get::<CreateForHwndFn>()(
            this, device, window, desc, fullscreen, output, created,
        );
        after_create(&outer, result, device, created);
        result
    }
}

unsafe extern "system" fn create_for_core_window(
    this: *mut c_void,
    device: *mut c_void,
    window: *mut c_void,
    desc: *const DXGI_SWAP_CHAIN_DESC1,
    output: *mut c_void,
    created: *mut *mut c_void,
) -> HRESULT {
    let outer = Outer::enter();
    unsafe {
        let result =
            CREATE_CORE.get::<CreateForCoreWindowFn>()(this, device, window, desc, output, created);
        after_create(&outer, result, device, created);
        result
    }
}

unsafe extern "system" fn create_for_composition(
    this: *mut c_void,
    device: *mut c_void,
    desc: *const DXGI_SWAP_CHAIN_DESC1,
    output: *mut c_void,
    created: *mut *mut c_void,
) -> HRESULT {
    let outer = Outer::enter();
    unsafe {
        let result =
            CREATE_COMPOSITION.get::<CreateForCompositionFn>()(this, device, desc, output, created);
        after_create(&outer, result, device, created);
        result
    }
}

unsafe extern "system" fn execute_command_lists(
    this: *mut c_void,
    count: u32,
    lists: *const *mut c_void,
) {
    let outer = Outer::enter();
    unsafe {
        if QUEUES.load(Acquire) {
            tell(&outer, false, |c| {
                borrow(&this).into_iter().for_each(|q| c.queue_used(q))
            });
        }
        let _time = SUBMIT.start();
        EXECUTE.get::<ExecuteFn>()(this, count, lists);
    }
}

// ---- instalar e remover ----

/// Endereço da tabela virtual de um objeto.
fn table<T: Interface>(object: &T) -> usize {
    // SAFETY: a primeira palavra de um objeto COM vivo é o endereço da tabela.
    unsafe { *object.as_raw().cast::<usize>() }
}

/// Uma função de uma DLL do System32. Pelo caminho completo: com um `dxgi.dll` de outro mod na pasta do jogo, o nome
/// sozinho acharia o dele.
fn system_function(dll: &str, name: PCSTR) -> Result<unsafe extern "system" fn() -> isize, String> {
    let mut buffer = [0u16; 260];
    // SAFETY: buffer com o tamanho informado pela fatia.
    let n = unsafe { GetSystemDirectoryW(Some(&mut buffer)) } as usize;
    let path = PathBuf::from(String::from_utf16_lossy(&buffer[..n.min(buffer.len())])).join(dll);
    // SAFETY: DLL do Windows, pelo caminho completo; nunca é descarregada.
    let module = unsafe { LoadLibraryW(&HSTRING::from(path.as_path())) }
        .map_err(|e| format!("{dll} não carregou: {e}"))?;
    // SAFETY: módulo carregado e nome terminado em zero.
    unsafe { GetProcAddress(module, name) }.ok_or_else(|| format!("{dll} sem uma função esperada"))
}

/// A do Windows, mesmo com outra `dxgi.dll` na pasta do jogo.
pub(crate) fn factory() -> Result<IDXGIFactory2, String> {
    type CreateFactory = unsafe extern "system" fn(u32, *const GUID, *mut *mut c_void) -> HRESULT;
    let create = system_function("dxgi.dll", s!("CreateDXGIFactory2"))?;
    // SAFETY: função exportada pelo DXGI com esta assinatura; `raw` só é usado se ela deu certo.
    unsafe {
        let create: CreateFactory = transmute(create);
        let mut raw = std::ptr::null_mut();
        create(0, &IDXGIFactory2::IID, &mut raw)
            .ok()
            .map_err(|e| format!("CreateDXGIFactory2: {e}"))?;
        Ok(IDXGIFactory2::from_raw(raw))
    }
}

/// As tabelas do DXGI, por uma swapchain descartável: Direct3D 11 por software e sem janela. É a mesma classe da
/// swapchain do jogo, e assim nada toca no Direct3D 12 nem na placa antes dele.
fn dxgi_tables() -> Result<(IDXGIFactory2, IDXGISwapChain3), String> {
    type CreateDevice = unsafe extern "system" fn(
        *mut c_void,
        i32,
        HMODULE,
        u32,
        *const D3D_FEATURE_LEVEL,
        u32,
        u32,
        *mut *mut c_void,
        *mut D3D_FEATURE_LEVEL,
        *mut *mut c_void,
    ) -> HRESULT;
    let failed = |what: &'static str| move |e: windows::core::Error| format!("{what}: {e}");
    let factory = factory()?;
    let create_device = system_function("d3d11.dll", s!("D3D11CreateDevice"))?;
    // SAFETY: assinaturas documentadas; todos os destinos são válidos e cada objeto é conferido antes do uso.
    unsafe {
        let create_device: CreateDevice = transmute(create_device);
        let mut raw = std::ptr::null_mut();
        create_device(
            std::ptr::null_mut(),
            D3D_DRIVER_TYPE_WARP.0,
            HMODULE::default(),
            D3D11_CREATE_DEVICE_BGRA_SUPPORT.0,
            std::ptr::null(),
            0,
            D3D11_SDK_VERSION,
            &mut raw,
            std::ptr::null_mut(),
            std::ptr::null_mut(),
        )
        .ok()
        .map_err(failed("D3D11CreateDevice"))?;
        let device = ID3D11Device::from_raw(raw);
        let desc = DXGI_SWAP_CHAIN_DESC1 {
            Width: 16,
            Height: 16,
            Format: DXGI_FORMAT_B8G8R8A8_UNORM,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            BufferUsage: DXGI_USAGE_RENDER_TARGET_OUTPUT,
            BufferCount: 2,
            Scaling: DXGI_SCALING_STRETCH,
            SwapEffect: DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL,
            AlphaMode: DXGI_ALPHA_MODE_IGNORE,
            ..Default::default()
        };
        let swapchain = factory
            .CreateSwapChainForComposition(&device, &desc, None::<&IDXGIOutput>)
            .map_err(failed("CreateSwapChainForComposition"))?;
        let swapchain = swapchain.cast().map_err(failed("IDXGISwapChain3"))?;
        Ok((factory, swapchain))
    }
}

/// Põe um gancho, ou confere o que já existe.
fn install_one(
    entries: &mut Vec<Entry>,
    table: usize,
    index: usize,
    original: &'static Original,
    detour: usize,
) -> Result<(), HookError> {
    if let Some(entry) = entries.iter_mut().find(|e| e.detour == detour) {
        return entry.put();
    }
    let object = &raw const table;
    // SAFETY: a tabela tem mais de `index` funções (posição tirada do tipo dela), de uma DLL do sistema que nunca é descarregada. O
    // desvio tem a assinatura da função trocada. `object` faz o papel de um objeto COM: a primeira palavra é a tabela.
    let way = unsafe {
        match InlineHook::new(*(table as *const usize).add(index), detour) {
            Ok(hook) => {
                original.0.store(hook.trampoline(), Release);
                Way::Function(hook)
            }
            Err(HookError::Prologue(_) | HookError::NoMemory) => {
                let hook = VtableHook::new(object.cast_mut().cast(), index, detour)?;
                original.0.store(hook.original(), Release);
                Way::Table(hook)
            }
            Err(e) => return Err(e),
        }
    };
    let mut entry = Entry { detour, way };
    entry.put()?;
    entries.push(entry);
    Ok(())
}

/// Liga os ganchos do DXGI e passa a avisar `capture`. Não faz nada se ela já foi parada.
pub fn install(capture: &Arc<Capture>) -> Result<(), String> {
    let mut entries = entries();
    if capture.is_stopped() {
        return Ok(());
    }
    listen(Some(capture.clone()));
    // Já postos: só conferir, sem criar nada.
    if entries.len() >= DXGI {
        let done = entries.iter_mut().try_for_each(Entry::put);
        if done.is_err() {
            listen(None);
        }
        return done.map_err(|e| e.to_string());
    }
    let done = dxgi_tables().and_then(|(factory, swapchain)| {
        let (f, s) = (table(&factory), table(&swapchain));
        let all: [(usize, usize, &'static Original, usize); DXGI] = [
            // A criação primeiro: uma swapchain que nasça agora já chega com a fila certa.
            (
                f,
                index!(IDXGIFactory_Vtbl, CreateSwapChain),
                &CREATE,
                create_swap_chain as *const () as usize,
            ),
            (
                f,
                index!(IDXGIFactory2_Vtbl, CreateSwapChainForHwnd),
                &CREATE_HWND,
                create_for_hwnd as *const () as usize,
            ),
            (
                f,
                index!(IDXGIFactory2_Vtbl, CreateSwapChainForCoreWindow),
                &CREATE_CORE,
                create_for_core_window as *const () as usize,
            ),
            (
                f,
                index!(IDXGIFactory2_Vtbl, CreateSwapChainForComposition),
                &CREATE_COMPOSITION,
                create_for_composition as *const () as usize,
            ),
            (
                s,
                index!(IDXGISwapChain3_Vtbl, SetColorSpace1),
                &SET_COLOR,
                set_color_space as *const () as usize,
            ),
            (
                s,
                index!(IDXGISwapChain_Vtbl, ResizeBuffers),
                &RESIZE,
                resize_buffers as *const () as usize,
            ),
            (
                s,
                index!(IDXGISwapChain3_Vtbl, ResizeBuffers1),
                &RESIZE1,
                resize_buffers1 as *const () as usize,
            ),
            (
                s,
                index!(IDXGISwapChain_Vtbl, Present),
                &PRESENT,
                present as *const () as usize,
            ),
            (
                s,
                index!(IDXGISwapChain1_Vtbl, Present1),
                &PRESENT1,
                present1 as *const () as usize,
            ),
        ];
        all.into_iter()
            .try_for_each(|(t, i, o, d)| install_one(&mut entries, t, i, o, d))
            .map_err(|e| e.to_string())
    });
    if done.is_err() {
        listen(None);
    }
    done
}

/// Liga o gancho que mostra quais filas do D3D12 estão em uso, até [`unwatch_queues`].
pub fn watch_queues(capture: &Capture, device: &ID3D12Device) -> Result<(), String> {
    let mut entries = entries();
    if capture.is_stopped() {
        return Ok(());
    }
    // SAFETY: device vivo; a fila só serve para mostrar a tabela e é solta em seguida.
    let queue: ID3D12CommandQueue = unsafe {
        device.CreateCommandQueue(&D3D12_COMMAND_QUEUE_DESC {
            Type: D3D12_COMMAND_LIST_TYPE_DIRECT,
            ..Default::default()
        })
    }
    .map_err(|e| format!("CreateCommandQueue: {e}"))?;
    let index = index!(ID3D12CommandQueue_Vtbl, ExecuteCommandLists);
    let detour = execute_command_lists as *const () as usize;
    install_one(&mut entries, table(&queue), index, &EXECUTE, detour).map_err(|e| e.to_string())?;
    QUEUES.store(true, Release);
    Ok(())
}

pub fn unwatch_queues() {
    QUEUES.store(false, Release);
}

fn listen(who: Option<Arc<Capture>>) {
    *TARGET.write().unwrap_or_else(PoisonError::into_inner) = who;
}

/// Ninguém mais ouve: os desvios só repassam.
pub fn remove() {
    let _one = entries();
    unwatch_queues();
    listen(None);
}

/// Quantos ganchos estão em uso agora.
pub fn installed() -> usize {
    let entries = entries();
    match &*TARGET.read().unwrap_or_else(PoisonError::into_inner) {
        Some(_) => entries.len(),
        None => 0,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn with_the_headset_the_game_does_not_wait_for_the_monitor() {
        assert_eq!(pace(1), 1);
        let session = OwnPace::start();
        assert_eq!(pace(1), 0);
        drop(session);
        assert_eq!(pace(2), 2, "a escolha da pessoa volta");
    }
}
