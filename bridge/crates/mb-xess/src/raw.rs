//! As funções e estruturas de `xefg_swapchain*.h` e `xell*.h`, como a biblioteca as espera.

use std::ffi::{c_char, c_void};
use std::path::Path;

use windows::Win32::Foundation::{HMODULE, HWND};
use windows::Win32::Graphics::Dxgi::DXGI_SWAP_CHAIN_DESC1;
use windows::Win32::System::LibraryLoader::{
    GetProcAddress, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR, LOAD_LIBRARY_SEARCH_SYSTEM32, LoadLibraryExW,
};
use windows::core::{GUID, HSTRING, PCSTR};

use crate::FILES;

pub type Handle = *mut c_void;
type Object = *mut c_void;
type Code = i32;

pub const WARNING: i32 = 2;
pub const ONLY_NOW: i32 = 1;
pub const NEAR_IS_ONE: u32 = 1;

#[repr(C)]
pub struct SleepMode {
    pub interval_us: u32,
    /// O primeiro bit liga a baixa latência.
    pub flags: u32,
}

/// A câmera e os vetores de um quadro. Matrizes por linhas, sem o tremor do TAA.
#[repr(C)]
#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct Constants {
    pub view: [f32; 16],
    pub projection: [f32; 16],
    pub jitter: [f32; 2],
    /// Do vetor para pontos.
    pub motion_scale: [f32; 2],
    /// 1 = corte de cena: nada entre esta imagem e a anterior.
    pub reset: u32,
    pub frame_ms: f32,
}

#[repr(C)]
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct Status {
    /// Quantas imagens foram para a tela no último `Present`.
    pub presented: u32,
    /// 0 = gerou; acima disso, por que não.
    pub result: i32,
    pub enabled: u32,
}

#[repr(C)]
pub struct Start {
    pub swapchain: Object,
    pub flags: u32,
    /// Gerados para cada um do jogo.
    pub most: u32,
    pub creation_nodes: u32,
    pub visible_nodes: u32,
    pub buffers: Object,
    pub buffers_offset: u64,
    pub textures: Object,
    pub textures_offset: u64,
    pub library: Object,
    pub hud: i32,
}

impl Default for Start {
    fn default() -> Self {
        // SAFETY: só números e ponteiros: zero vale para todos.
        unsafe { std::mem::zeroed() }
    }
}

#[repr(C)]
pub struct Resource {
    pub kind: i32,
    pub validity: i32,
    pub base: [u32; 2],
    pub size: [u32; 2],
    pub resource: Object,
    pub state: i32,
}

// No x64, com `pack(8)`, a disposição em C é esta.
const _: () = {
    assert!(size_of::<Constants>() == 152);
    assert!(size_of::<Status>() == 12);
    assert!(size_of::<Start>() == 72);
    assert!(size_of::<Resource>() == 40);
};

macro_rules! functions {
    ($($name:ident: $file:literal $symbol:literal ($($arg:ty),*);)*) => {
        pub struct Functions {
            $(pub $name: unsafe extern "C" fn($($arg),*) -> Code,)*
        }

        impl Functions {
            pub fn load(folder: &Path) -> Result<Self, String> {
                let modules = [open(folder, FILES[0])?, open(folder, FILES[1])?];
                // SAFETY: os tipos são os dos cabeçalhos do SDK, e os módulos nunca são soltos.
                Ok(unsafe { Self { $($name: std::mem::transmute::<
                    unsafe extern "system" fn() -> isize,
                    unsafe extern "C" fn($($arg),*) -> Code,
                >(find(modules[$file], $symbol)?),)* } })
            }
        }
    };
}

functions! {
    latency_new: 0 c"xellD3D12CreateContext" (Object, *mut Handle);
    latency_end: 0 c"xellDestroyContext" (Handle);
    latency_set: 0 c"xellSetSleepMode" (Handle, *const SleepMode);
    latency_sleep: 0 c"xellSleep" (Handle, u32);
    latency_mark: 0 c"xellAddMarkerData" (Handle, u32, i32);
    latency_log: 0 c"xellSetLoggingCallback" (Handle, i32, unsafe extern "C" fn(*const c_char, i32));
    frames_new: 1 c"xefgSwapChainD3D12CreateContext" (Object, *mut Handle);
    frames_end: 1 c"xefgSwapChainDestroy" (Handle);
    frames_log: 1 c"xefgSwapChainSetLoggingCallback" (Handle, i32, unsafe extern "C" fn(*const c_char, i32, *mut c_void), *mut c_void);
    frames_latency: 1 c"xefgSwapChainSetLatencyReduction" (Handle, Handle);
    frames_start: 1 c"xefgSwapChainD3D12InitFromSwapChainDesc" (Handle, HWND, *const DXGI_SWAP_CHAIN_DESC1, *const c_void, Object, Object, *const Start);
    frames_swapchain: 1 c"xefgSwapChainD3D12GetSwapChainPtr" (Handle, *const GUID, *mut Object);
    frames_enable: 1 c"xefgSwapChainSetEnabled" (Handle, u32);
    frames_tag: 1 c"xefgSwapChainD3D12TagFrameResource" (Handle, Object, u32, *const Resource);
    frames_constants: 1 c"xefgSwapChainTagFrameConstants" (Handle, u32, *const Constants);
    frames_debug: 1 c"xefgSwapChainEnableDebugFeature" (Handle, i32, u32, *mut c_void);
    frames_id: 1 c"xefgSwapChainSetPresentId" (Handle, u32);
    frames_status: 1 c"xefgSwapChainGetLastPresentStatus" (Handle, *mut Status);
}

fn open(folder: &Path, file: &str) -> Result<HMODULE, String> {
    let path = HSTRING::from(folder.join(file).as_path());
    let from = LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32;
    // SAFETY: caminho inteiro, de uma pasta escolhida por nós.
    unsafe { LoadLibraryExW(&path, None, from) }.map_err(|e| format!("{file}: {}", e.message()))
}

fn find(
    module: HMODULE,
    name: &std::ffi::CStr,
) -> Result<unsafe extern "system" fn() -> isize, String> {
    // SAFETY: módulo vivo e nome terminado em zero.
    unsafe { GetProcAddress(module, PCSTR(name.as_ptr().cast())) }
        .ok_or_else(|| format!("falta {} na biblioteca da Intel", name.to_string_lossy()))
}
