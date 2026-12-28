//! O Reflex do driver da NVIDIA, pela `nvapi64.dll` do Windows.
//!
//! Estruturas e números descritos a partir de `nvapi.h` e `nvapi_interface.h`, (c) NVIDIA CORPORATION, MIT.

use std::ffi::c_void;
use std::sync::OnceLock;

use windows::Win32::System::LibraryLoader::{
    GetProcAddress, LOAD_LIBRARY_SEARCH_SYSTEM32, LoadLibraryExW,
};
use windows::core::{IUnknown, Interface, s, w};

use crate::Mode;

type Code = i32;
type OnDevice<T> = unsafe extern "C" fn(*mut c_void, *mut T) -> Code;

struct Functions {
    set_mode: OnDevice<SetMode>,
    sleep: unsafe extern "C" fn(*mut c_void) -> Code,
    status: OnDevice<Status>,
    mark: OnDevice<Mark>,
    latency: OnDevice<Latency>,
}

/// `NV_SET_SLEEP_MODE_PARAMS_V1`.
#[repr(C)]
struct SetMode {
    version: u32,
    on: u8,
    boost: u8,
    interval_us: u32,
    use_marks: u8,
    use_min_queue: u8,
    reserved: [u8; 30],
}

/// `NV_GET_SLEEP_STATUS_PARAMS_V1`.
#[repr(C)]
struct Status {
    version: u32,
    on: u8,
    vrr: u8,
    vsync: u8,
    interval_us: u32,
    game_sleeps: u8,
    fullscreen: u8,
    generated: u8,
    dynamic: u8,
    target_us: u32,
    reserved: [u8; 114],
}

/// `NV_LATENCY_MARKER_PARAMS_V1`.
#[repr(C)]
struct Mark {
    version: u32,
    frame: u64,
    kind: u32,
    reserved0: u64,
    reserved: [u8; 56],
}

/// `NV_LATENCY_RESULT_PARAMS_V1`.
#[repr(C)]
struct Latency {
    version: u32,
    frames: [Report; 64],
    reserved: [u8; 32],
}

/// Instantes em microssegundos.
#[repr(C)]
struct Report {
    frame: u64,
    input: u64,
    sim: [u64; 2],
    submit: [u64; 2],
    present: [u64; 2],
    driver: [u64; 2],
    queue: [u64; 2],
    gpu: [u64; 2],
    gpu_active_us: u32,
    gpu_frame_us: u32,
    camera: u64,
    copy_us: u32,
    generated_us: u32,
    reserved: [u8; 104],
}

const _: () = assert!(
    size_of::<SetMode>() == 44
        && size_of::<Status>() == 136
        && size_of::<Mark>() == 88
        && size_of::<Report>() == 240
        && size_of::<Latency>() == 15400
);

/// `MAKE_NVAPI_VERSION(T, 1)`.
const fn version<T>() -> u32 {
    size_of::<T>() as u32 | 1 << 16
}

/// Os pontos de um quadro, para os relatórios de latência. `NV_LATENCY_MARKER_TYPE`.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u32)]
pub enum Marker {
    /// O primeiro de cada quadro, logo depois da espera.
    GameStart = 0,
    GameEnd = 1,
    DrawStart = 2,
    DrawEnd = 3,
    PresentStart = 4,
    PresentEnd = 5,
    InputRead = 6,
}

/// O meio dos últimos quadros, em ms.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Times {
    pub frames: usize,
    /// O processador, do começo do quadro até entregar tudo.
    pub cpu: f64,
    /// A placa trabalhando.
    pub gpu: f64,
    /// Do começo do quadro até a placa terminar.
    pub response: f64,
}

fn functions() -> Result<&'static Functions, String> {
    static ALL: OnceLock<Result<Functions, String>> = OnceLock::new();
    ALL.get_or_init(load).as_ref().map_err(Clone::clone)
}

fn load() -> Result<Functions, String> {
    type Query = unsafe extern "C" fn(u32) -> *const c_void;
    // SAFETY: DLL do driver, só da pasta do Windows; nunca é descarregada.
    let module = unsafe { LoadLibraryExW(w!("nvapi64.dll"), None, LOAD_LIBRARY_SEARCH_SYSTEM32) }
        .map_err(|_| "sem driver da NVIDIA")?;
    // SAFETY: módulo carregado e nome terminado em zero.
    let query = unsafe { GetProcAddress(module, s!("nvapi_QueryInterface")) }
        .ok_or("o driver da NVIDIA não tem nvapi_QueryInterface")?;
    // SAFETY: assinatura fixa, a única função que a DLL exporta.
    let query: Query = unsafe { std::mem::transmute(query) };
    let find = |id: u32, name: &str| {
        // SAFETY: pergunta sem efeito; nulo = não existe.
        let f = unsafe { query(id) };
        (!f.is_null())
            .then_some(f)
            .ok_or(format!("o driver da NVIDIA não tem {name}; atualize-o"))
    };
    // SAFETY: cada número é o da função com a assinatura do campo, em `nvapi_interface.h`.
    unsafe {
        let start: unsafe extern "C" fn() -> Code =
            std::mem::transmute(find(0x0150_E828, "NvAPI_Initialize")?);
        let code = start();
        if code != 0 {
            return Err(format!("NvAPI_Initialize: {code}"));
        }
        Ok(Functions {
            set_mode: std::mem::transmute::<*const c_void, OnDevice<SetMode>>(find(
                0xAC1C_A9E0,
                "NvAPI_D3D_SetSleepMode",
            )?),
            sleep: std::mem::transmute::<*const c_void, unsafe extern "C" fn(*mut c_void) -> Code>(
                find(0x852C_D1D2, "NvAPI_D3D_Sleep")?,
            ),
            status: std::mem::transmute::<*const c_void, OnDevice<Status>>(find(
                0xAEF9_6CA1,
                "NvAPI_D3D_GetSleepStatus",
            )?),
            mark: std::mem::transmute::<*const c_void, OnDevice<Mark>>(find(
                0xD998_4C05,
                "NvAPI_D3D_SetLatencyMarker",
            )?),
            latency: std::mem::transmute::<*const c_void, OnDevice<Latency>>(find(
                0x1A58_7F9C,
                "NvAPI_D3D_GetLatency",
            )?),
        })
    }
}

/// O Reflex de um device.
pub struct Driver {
    functions: &'static Functions,
    device: IUnknown,
}

// SAFETY: devices do D3D11 e do D3D12 são livres entre threads, e estas funções do driver também.
unsafe impl Send for Driver {}
// SAFETY: idem.
unsafe impl Sync for Driver {}

fn worked(name: &str, code: Code) -> Result<(), String> {
    (code == 0)
        .then_some(())
        .ok_or_else(|| format!("{name}: {code}"))
}

impl Driver {
    /// Erro = esta placa ou este driver não tem Reflex.
    pub fn new(device: IUnknown) -> Result<Self, String> {
        let new = Self {
            functions: functions()?,
            device,
        };
        new.read()?;
        Ok(new)
    }

    fn read(&self) -> Result<Status, String> {
        // SAFETY: só números, com zeros válidos.
        let mut status: Status = unsafe { std::mem::zeroed() };
        status.version = version::<Status>();
        // SAFETY: device vivo e estrutura com o tamanho e a versão do cabeçalho.
        let code = unsafe { (self.functions.status)(self.device.as_raw(), &mut status) };
        worked("NvAPI_D3D_GetSleepStatus", code).map(|()| status)
    }

    /// Vale até outra chamada. `marks`: o jogo diz os pontos de cada quadro ([`Self::mark`]).
    pub fn set(&self, mode: Mode, marks: bool) -> Result<(), String> {
        let mut p = SetMode {
            version: version::<SetMode>(),
            on: (mode != Mode::Off).into(),
            boost: (mode == Mode::Boost).into(),
            interval_us: 0,
            use_marks: marks.into(),
            use_min_queue: 0,
            reserved: [0; 30],
        };
        // SAFETY: como em `read`.
        let code = unsafe { (self.functions.set_mode)(self.device.as_raw(), &mut p) };
        worked("NvAPI_D3D_SetSleepMode", code)
    }

    /// O driver diz que está ligado? Ele pode recusar, ou o painel da NVIDIA mandar outra coisa.
    pub fn is_on(&self) -> Result<bool, String> {
        self.read().map(|s| s.on != 0)
    }

    /// Exatamente uma vez por quadro, antes de ler os comandos.
    pub fn sleep(&self) -> Result<(), String> {
        // SAFETY: device vivo.
        let code = unsafe { (self.functions.sleep)(self.device.as_raw()) };
        worked("NvAPI_D3D_Sleep", code)
    }

    /// `frame` só cresce.
    pub fn mark(&self, frame: u64, marker: Marker) -> Result<(), String> {
        let mut p = Mark {
            version: version::<Mark>(),
            frame,
            kind: marker as u32,
            reserved0: 0,
            reserved: [0; 56],
        };
        // SAFETY: como em `read`.
        let code = unsafe { (self.functions.mark)(self.device.as_raw(), &mut p) };
        worked("NvAPI_D3D_SetLatencyMarker", code)
    }

    /// Precisa de uns 90 quadros com as marcas. `None` = ainda não há.
    pub fn times(&self) -> Result<Option<Times>, String> {
        // SAFETY: só números, com zeros válidos.
        let mut all: Box<Latency> = Box::new(unsafe { std::mem::zeroed() });
        all.version = version::<Latency>();
        // SAFETY: como em `read`.
        let code = unsafe { (self.functions.latency)(self.device.as_raw(), &mut *all) };
        worked("NvAPI_D3D_GetLatency", code)?;
        Ok(middle(&all.frames))
    }
}

fn middle(all: &[Report]) -> Option<Times> {
    let whole: Vec<_> = (all.iter())
        .filter(|r| r.sim[0] > 0 && r.submit[1] >= r.sim[0] && r.gpu[1] > r.sim[0])
        .collect();
    let of = |f: &dyn Fn(&Report) -> u64| {
        let mut v: Vec<u64> = whole.iter().map(|r| f(r)).collect();
        v.sort_unstable();
        v.get(v.len() / 2).map(|v| *v as f64 / 1e3)
    };
    Some(Times {
        frames: whole.len(),
        cpu: of(&|r| r.submit[1] - r.sim[0])?,
        gpu: of(&|r| r.gpu_active_us.into())?,
        response: of(&|r| r.gpu[1] - r.sim[0])?,
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn o_relatorio_usa_o_quadro_do_meio_e_pula_os_vazios() {
        // SAFETY: só números, com zeros válidos.
        let mut all: [Report; 5] = unsafe { std::mem::zeroed() };
        assert_eq!(middle(&all), None);
        for (i, r) in all.iter_mut().take(3).enumerate() {
            let more = i as u64 * 1000;
            r.sim = [1000, 3000];
            r.submit = [3000, 5000 + more];
            r.gpu = [4000, 20_000 + more];
            r.gpu_active_us = 15_000;
        }
        let t = middle(&all).unwrap();
        assert_eq!((t.frames, t.cpu, t.gpu, t.response), (3, 5.0, 15.0, 20.0));
    }
}
