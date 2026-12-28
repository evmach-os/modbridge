//! As funções da biblioteca de DLSS que vem com o driver, `_nvngx.dll`.

use std::ffi::{CStr, CString, c_void};
use std::os::windows::ffi::OsStrExt;
use std::path::{Path, PathBuf};
use std::ptr::{null, null_mut};
use std::sync::{Mutex, MutexGuard, PoisonError};

use windows_sys::Win32::System::LibraryLoader::{
    GetProcAddress, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR, LOAD_LIBRARY_SEARCH_SYSTEM32, LoadLibraryExW,
};
use windows_sys::Win32::System::Registry::{HKEY_LOCAL_MACHINE, RRF_RT_REG_SZ, RegGetValueW};

/// Onde o driver diz que a biblioteca está, em ordem (`nvsdk_ngx_loader.h`).
const KEYS: [(&str, &str); 3] = [
    (
        "System\\CurrentControlSet\\Services\\nvlddmkm\\Parameters\\NGXCore",
        "NGXPath",
    ),
    (
        "System\\CurrentControlSet\\Services\\nvlddmkm\\NGXCore",
        "NGXPath",
    ),
    ("SOFTWARE\\NVIDIA Corporation\\Global\\NGXCore", "FullPath"),
];
/// O nome do ModBridge para a biblioteca: um GUID qualquer, sempre o mesmo.
const PROJECT: &CStr = c"6b1f0c52-5a0e-4c4e-9a57-0d1c2c5a7e31";
const ENGINE_VERSION: &CStr = c"1.0";
const CUSTOM_ENGINE: u32 = 0;
/// `NVSDK_NGX_VERSION_API_MACRO`.
const VERSION: u32 = 0x15;

/// `NVSDK_NGX_Feature`.
#[derive(Clone, Copy, PartialEq, Eq)]
pub enum Feature {
    Upscale = 1,
    /// Frame Generation: o quadro entre dois.
    Generate = 11,
    /// Ray Reconstruction: tira o ruído e amplia.
    Denoise = 13,
}

/// Posições de `NVSDK_NGX_Parameter`. O compilador da Microsoft põe as funções de mesmo nome na ordem inversa da declaração.
const SET_POINTER: usize = 0;
pub const SET_D3D12: usize = 1;
pub const SET_D3D11: usize = 2;
const SET_INT: usize = 3;
const SET_UINT: usize = 4;
const SET_FLOAT: usize = 6;
const GET_INT: usize = 11;

type Code = u32;

/// `NVSDK_NGX_FeatureCommonInfo`.
#[repr(C)]
struct Common {
    paths: *const *const u16,
    count: u32,
    internal: *mut c_void,
    log: *const c_void,
    level: u32,
    only_ours: bool,
}

type Init = unsafe extern "C" fn(
    *const i8,
    u32,
    *const i8,
    *const u16,
    *mut c_void,
    u32,
    *const Common,
) -> Code;
type Make = unsafe extern "C" fn(*mut *mut c_void) -> Code;
type Create = unsafe extern "C" fn(*mut c_void, u32, *mut c_void, *mut *mut c_void) -> Code;
type Evaluate =
    unsafe extern "C" fn(*mut c_void, *const c_void, *mut c_void, *const c_void) -> Code;
type Free = unsafe extern "C" fn(*mut c_void) -> Code;

pub struct Handle(*mut c_void);

/// `NVSDK_NGX_Parameter`: nomes e valores, dentro da biblioteca.
pub struct Parameters(*mut c_void);

// SAFETY: só ponteiros para objetos da biblioteca, usados por uma thread de cada vez (`&mut` em quem os guarda).
unsafe impl Send for Handle {}
// SAFETY: idem.
unsafe impl Send for Parameters {}

impl Parameters {
    /// # Safety
    /// `F` é o tipo da função em `slot`.
    unsafe fn method<F: Copy>(&self, slot: usize) -> F {
        const { assert!(size_of::<F>() == size_of::<usize>()) };
        // SAFETY: um objeto C++ começa pelo ponteiro da tabela dele.
        unsafe { (*self.0.cast::<*const F>()).add(slot).read() }
    }

    /// # Safety
    /// Como em todas daqui: os parâmetros ainda não foram soltos.
    pub unsafe fn set_uint(&self, name: &CStr, v: u32) {
        type F = unsafe extern "C" fn(*mut c_void, *const i8, u32);
        // SAFETY: contrato desta função.
        unsafe { self.method::<F>(SET_UINT)(self.0, name.as_ptr(), v) }
    }

    /// # Safety
    /// Ver [`Self::set_uint`].
    pub unsafe fn set_int(&self, name: &CStr, v: i32) {
        type F = unsafe extern "C" fn(*mut c_void, *const i8, i32);
        // SAFETY: contrato desta função.
        unsafe { self.method::<F>(SET_INT)(self.0, name.as_ptr(), v) }
    }

    /// # Safety
    /// Ver [`Self::set_uint`].
    pub unsafe fn set_float(&self, name: &CStr, v: f32) {
        type F = unsafe extern "C" fn(*mut c_void, *const i8, f32);
        // SAFETY: contrato desta função.
        unsafe { self.method::<F>(SET_FLOAT)(self.0, name.as_ptr(), v) }
    }

    /// # Safety
    /// Ver [`Self::set_uint`]; `slot` é o da versão do Direct3D da textura.
    pub unsafe fn set_resource(&self, slot: usize, name: &CStr, v: *mut c_void) {
        type F = unsafe extern "C" fn(*mut c_void, *const i8, *mut c_void);
        // SAFETY: contrato desta função.
        unsafe { self.method::<F>(slot)(self.0, name.as_ptr(), v) }
    }

    /// # Safety
    /// Ver [`Self::set_uint`]; `v` vive até a chamada que o usa.
    pub unsafe fn set_pointer(&self, name: &CStr, v: *const c_void) {
        type F = unsafe extern "C" fn(*mut c_void, *const i8, *const c_void);
        // SAFETY: contrato desta função.
        unsafe { self.method::<F>(SET_POINTER)(self.0, name.as_ptr(), v) }
    }

    /// # Safety
    /// Ver [`Self::set_uint`].
    pub unsafe fn int(&self, name: &CStr) -> Option<i32> {
        type F = unsafe extern "C" fn(*mut c_void, *const i8, *mut i32) -> Code;
        let mut v = 0;
        // SAFETY: contrato desta função; saída válida.
        let code = unsafe { self.method::<F>(GET_INT)(self.0, name.as_ptr(), &mut v) };
        worked(code).then_some(v)
    }
}

/// A biblioteca não aceita duas chamadas ao mesmo tempo, e o DLSS e a geração rodam em threads diferentes.
static ONE: Mutex<()> = Mutex::new(());

fn alone() -> MutexGuard<'static, ()> {
    ONE.lock().unwrap_or_else(PoisonError::into_inner)
}

pub struct Functions {
    init: Init,
    capabilities: Make,
    parameters: Make,
    create: Create,
    evaluate: Evaluate,
    release: Free,
    free: Free,
}

fn worked(code: Code) -> bool {
    code & 0xFFF0_0000 != 0xBAD0_0000
}

fn check(what: &str, code: Code) -> Result<(), String> {
    if worked(code) {
        return Ok(());
    }
    let why = match code & 0xFFFFF {
        1 => "sem suporte nesta placa",
        2 => "erro do Direct3D ou do driver",
        4 => "falta o arquivo da NVIDIA (nvngx_dlss.dll, nvngx_dlssd.dll ou nvngx_dlssg.dll)",
        5 => "parâmetro recusado",
        8 | 14 => "formato de textura recusado",
        9 => "a saída não aceita escrita",
        10 => "falta uma das texturas",
        12 => "driver ou nvngx_dlss.dll antigo",
        13 => "sem memória de vídeo",
        15 => "não deu para escrever na pasta de dados",
        17 => "recusado pela NVIDIA",
        _ => "falhou",
    };
    Err(format!("DLSS: {what}: {why} ({code:#x})"))
}

fn wide(text: &std::ffi::OsStr) -> Vec<u16> {
    text.encode_wide().chain([0]).collect()
}

fn driver_folder() -> Option<PathBuf> {
    KEYS.iter().find_map(|(key, name)| {
        let (key, name) = (wide(key.as_ref()), wide(name.as_ref()));
        let mut path = [0u16; 512];
        let mut size = size_of_val(&path) as u32;
        // SAFETY: textos terminados em zero, e a saída tem o tamanho dito.
        let code = unsafe {
            RegGetValueW(
                HKEY_LOCAL_MACHINE,
                key.as_ptr(),
                name.as_ptr(),
                RRF_RT_REG_SZ,
                null_mut(),
                path.as_mut_ptr().cast(),
                &mut size,
            )
        };
        let end = path.iter().position(|c| *c == 0)?;
        let path = PathBuf::from(String::from_utf16(&path[..end]).ok()?);
        (code == 0 && path.is_absolute() && path.is_dir()).then_some(path)
    })
}

impl Functions {
    /// `api`: `D3D11` ou `D3D12`.
    pub fn load(api: &str) -> Result<Self, String> {
        let folder = driver_folder().ok_or("o driver da NVIDIA não está instalado")?;
        let file = wide(folder.join("_nvngx.dll").as_os_str());
        // SAFETY: caminho completo, na pasta que o driver registrou. Fica carregada até o processo fechar.
        let module = unsafe {
            LoadLibraryExW(
                file.as_ptr(),
                null_mut(),
                LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32,
            )
        };
        if module.is_null() {
            return Err("o driver da NVIDIA não tem a biblioteca do DLSS".into());
        }
        let find = |name: &str| {
            let full = format!("NVSDK_NGX_{api}_{name}");
            let c = CString::new(full.as_str()).expect("sem zeros");
            // SAFETY: módulo carregado e nome terminado em zero.
            unsafe { GetProcAddress(module, c.as_ptr().cast()) }
                .map(|f| f as usize)
                .ok_or_else(|| format!("o driver da NVIDIA não tem {full}"))
        };
        // SAFETY: as assinaturas são as de `nvsdk_ngx.h`.
        unsafe {
            use std::mem::transmute;
            Ok(Self {
                init: transmute::<usize, Init>(find("Init_ProjectID")?),
                capabilities: transmute::<usize, Make>(find("GetCapabilityParameters")?),
                parameters: transmute::<usize, Make>(find("AllocateParameters")?),
                create: transmute::<usize, Create>(find("CreateFeature")?),
                evaluate: transmute::<usize, Evaluate>(find("EvaluateFeature")?),
                release: transmute::<usize, Free>(find("ReleaseFeature")?),
                free: transmute::<usize, Free>(find("DestroyParameters")?),
            })
        }
    }

    /// # Safety
    /// `device` é um device vivo da versão destas funções.
    pub unsafe fn init(
        &self,
        device: *mut c_void,
        folders: &[&Path],
        data: &Path,
    ) -> Result<(), String> {
        let folders: Vec<_> = folders.iter().map(|f| wide(f.as_os_str())).collect();
        let paths: Vec<_> = folders.iter().map(|f| f.as_ptr()).collect();
        let data = wide(data.as_os_str());
        let common = Common {
            paths: paths.as_ptr(),
            count: paths.len() as u32,
            internal: null_mut(),
            log: null(),
            level: 0,
            only_ours: false,
        };
        let _alone = alone();
        // SAFETY: contrato desta função; textos e estrutura vivos durante a chamada.
        let code = unsafe {
            (self.init)(
                PROJECT.as_ptr(),
                CUSTOM_ENGINE,
                ENGINE_VERSION.as_ptr(),
                data.as_ptr(),
                device,
                VERSION,
                &common,
            )
        };
        check("iniciar", code)
    }

    /// # Safety
    /// Depois de [`Self::init`], como todas as outras.
    pub unsafe fn capabilities(&self) -> Result<Parameters, String> {
        // SAFETY: contrato desta função.
        unsafe { make(self.capabilities) }
    }

    /// # Safety
    /// Ver [`Self::capabilities`].
    pub unsafe fn parameters(&self) -> Result<Parameters, String> {
        // SAFETY: contrato desta função.
        unsafe { make(self.parameters) }
    }

    /// # Safety
    /// `commands` é uma lista aberta (12) ou um contexto (11) do device iniciado.
    pub unsafe fn create(
        &self,
        commands: *mut c_void,
        feature: Feature,
        p: &Parameters,
    ) -> Result<Handle, String> {
        let mut handle = null_mut();
        let _alone = alone();
        // SAFETY: contrato desta função; saída válida.
        let code = unsafe { (self.create)(commands, feature as u32, p.0, &mut handle) };
        check("criar", code)?;
        Ok(Handle(handle))
    }

    /// # Safety
    /// Como em [`Self::create`], com as texturas de `p` vivas até a placa terminar.
    pub unsafe fn evaluate(
        &self,
        commands: *mut c_void,
        handle: &Handle,
        p: &Parameters,
    ) -> Result<(), String> {
        let _alone = alone();
        // SAFETY: contrato desta função.
        check("desenhar", unsafe {
            (self.evaluate)(commands, handle.0, p.0, null())
        })
    }

    /// # Safety
    /// Os dois vieram daqui e não são usados depois.
    pub unsafe fn release(&self, handle: &Handle, p: &Parameters) {
        let _alone = alone();
        // SAFETY: contrato desta função.
        unsafe {
            (self.release)(handle.0);
            (self.free)(p.0);
        }
    }
}

/// # Safety
/// A biblioteca já foi iniciada.
unsafe fn make(f: Make) -> Result<Parameters, String> {
    let mut p = null_mut();
    // SAFETY: contrato desta função; saída válida.
    check("preparar", unsafe { f(&mut p) })?;
    if p.is_null() {
        return Err("DLSS: preparar: sem resposta".into());
    }
    Ok(Parameters(p))
}
