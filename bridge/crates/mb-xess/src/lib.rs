//! Os quadros gerados da Intel (XeSS-FG 1.3) e a baixa latência dela (XeLL 1.3), do XeSS SDK 3.0.2.
//!
//! ```text
//!  Library::load(pasta) ─► Latency::new ─► Frames::new(janela) ─► swapchain()
//!  a cada quadro: sleep ─► marcas ─► tag + constants ─► present_id ─► Present na swapchain dela
//! ```
//!
//! A geração só existe com o XeLL ligado, e fora das placas da Intel o XeLL só age com a geração ligada. Nenhuma outra baixa latência
//! pode estar ligada ao mesmo tempo. A swapchain dela precisa de uma janela em que não haja outra.

#![cfg(windows)]

mod raw;

use std::ffi::{CStr, c_char, c_void};
use std::path::Path;
use std::sync::{Mutex, PoisonError};

use windows::Win32::Foundation::HWND;
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::*;
use windows::core::Interface;

pub use raw::{Constants, Status};

pub const FILES: [&str; 2] = ["libxell.dll", "libxess_fg.dll"];

/// As duas bibliotecas, de pé até o processo fechar.
pub struct Library(raw::Functions);

/// Um ponto do quadro. Todos são obrigatórios, em todo quadro, depois de [`Latency::sleep`].
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(i32)]
pub enum Marker {
    SimulationStart = 0,
    SimulationEnd = 1,
    SubmitStart = 2,
    SubmitEnd = 3,
    PresentStart = 4,
    PresentEnd = 5,
}

/// O que se entrega a cada quadro.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(i32)]
pub enum Input {
    /// A imagem sem o HUD.
    Hudless = 0,
    Depth = 1,
    /// Da imagem nova para a anterior.
    Motion = 2,
    /// Só o HUD, com a transparência já multiplicada.
    Hud = 3,
}

/// O que a biblioteca avisou, até alguém ler. Ela chama de qualquer thread.
static SAID: Mutex<Vec<String>> = Mutex::new(Vec::new());
const MOST_SAID: usize = 50;

fn say(text: *const c_char) {
    if text.is_null() {
        return;
    }
    // SAFETY: a biblioteca passa um texto terminado em zero, vivo durante a chamada.
    let text = unsafe { CStr::from_ptr(text) }.to_string_lossy();
    let mut said = SAID.lock().unwrap_or_else(PoisonError::into_inner);
    if said.len() < MOST_SAID {
        said.push(text.trim_end().to_string());
    }
}

unsafe extern "C" fn frames_say(text: *const c_char, _level: i32, _user: *mut c_void) {
    say(text);
}

unsafe extern "C" fn latency_say(text: *const c_char, _level: i32) {
    say(text);
}

/// Os avisos da biblioteca desde a última pergunta.
pub fn said() -> Vec<String> {
    std::mem::take(&mut SAID.lock().unwrap_or_else(PoisonError::into_inner))
}

/// Abaixo de zero é erro; acima, aviso: o quadro do jogo aparece, sem o gerado.
fn check(what: &str, code: i32) -> Result<(), String> {
    if code >= 0 {
        return Ok(());
    }
    let why = match code {
        -1 => "a placa não serve",
        -2 => "o driver não serve",
        -5 => "falta memória na placa",
        -15 | -16 => "falta a baixa latência da Intel",
        -19 => "a saída ainda está em uso",
        _ => "recusado",
    };
    Err(format!("{what}: {why} ({code})"))
}

impl Library {
    /// `folder`: onde estão os dois arquivos da Intel.
    pub fn load(folder: &Path) -> Result<Self, String> {
        if let Some(missing) = FILES.iter().find(|f| !folder.join(f).is_file()) {
            return Err(format!("falta o arquivo {missing}"));
        }
        raw::Functions::load(folder).map(Self)
    }
}

/// A baixa latência da Intel.
pub struct Latency {
    library: &'static Library,
    handle: raw::Handle,
}

// SAFETY: a biblioteca aceita chamadas de qualquer thread; o identificador é só um número para nós.
unsafe impl Send for Latency {}
// SAFETY: idem.
unsafe impl Sync for Latency {}

impl Latency {
    pub fn new(library: &'static Library, device: &ID3D12Device) -> Result<Self, String> {
        let mut handle = std::ptr::null_mut();
        // SAFETY: device vivo; `handle` recebe o resultado.
        let code = unsafe { (library.0.latency_new)(device.as_raw(), &mut handle) };
        check("criar o XeLL", code)?;
        if handle.is_null() {
            return Err("XeLL: não respondeu".into());
        }
        // SAFETY: recém-criado; a função é estática.
        unsafe { (library.0.latency_log)(handle, raw::WARNING, latency_say) };
        Ok(Self { library, handle })
    }

    /// Só com a placa parada.
    pub fn set(&self, on: bool) -> Result<(), String> {
        let mode = raw::SleepMode {
            interval_us: 0,
            flags: u32::from(on),
        };
        // SAFETY: vivo; `mode` só é lido durante a chamada.
        check("ligar o XeLL", unsafe {
            (self.library.0.latency_set)(self.handle, &mode)
        })
    }

    /// Espera a hora de o jogo começar o quadro. A primeira chamada de cada número.
    pub fn sleep(&self, frame: u32) -> Result<(), String> {
        // SAFETY: vivo.
        check("espera do XeLL", unsafe {
            (self.library.0.latency_sleep)(self.handle, frame)
        })
    }

    pub fn mark(&self, frame: u32, marker: Marker) -> Result<(), String> {
        // SAFETY: vivo.
        check(
            &format!("marca {marker:?} do quadro {frame} no XeLL"),
            unsafe { (self.library.0.latency_mark)(self.handle, frame, marker as i32) },
        )
    }
}

impl Drop for Latency {
    fn drop(&mut self) {
        // SAFETY: os quadros gerados seguram uma referência a esta: aqui já acabaram.
        unsafe { (self.library.0.latency_end)(self.handle) };
    }
}

/// Os quadros gerados, com a swapchain deles.
pub struct Frames {
    handle: raw::Handle,
    swapchain: Option<IDXGISwapChain4>,
    latency: std::sync::Arc<Latency>,
}

// SAFETY: ver [`Latency`].
unsafe impl Send for Frames {}

impl Frames {
    /// `window`: nossa, sem outra swapchain. `queue`: de desenho, viva até isto acabar; é nela que a geração roda. `near_is_one`: a
    /// profundidade vale 1 perto e 0 longe.
    pub fn new(
        latency: std::sync::Arc<Latency>,
        device: &ID3D12Device,
        queue: &ID3D12CommandQueue,
        factory: &IDXGIFactory2,
        window: HWND,
        desc: &DXGI_SWAP_CHAIN_DESC1,
        near_is_one: bool,
    ) -> Result<Self, String> {
        let f = &latency.library.0;
        let mut handle = std::ptr::null_mut();
        // SAFETY: device vivo; `handle` recebe o resultado.
        check("XeSS-FG", unsafe {
            (f.frames_new)(device.as_raw(), &mut handle)
        })?;
        // Daqui em diante, um erro solta o que já foi feito.
        let mut all = Self {
            handle,
            swapchain: None,
            latency: latency.clone(),
        };
        let start = raw::Start {
            flags: if near_is_one { raw::NEAR_IS_ONE } else { 0 },
            most: 1,
            ..Default::default()
        };
        // SAFETY: objetos vivos e estruturas completas, lidas só durante as chamadas.
        unsafe {
            (f.frames_log)(handle, raw::WARNING, frames_say, std::ptr::null_mut());
            check(
                "XeSS-FG com o XeLL",
                (f.frames_latency)(handle, latency.handle),
            )?;
            check(
                "XeSS-FG na janela",
                (f.frames_start)(
                    handle,
                    window,
                    desc,
                    std::ptr::null(),
                    queue.as_raw(),
                    factory.as_raw(),
                    &start,
                ),
            )?;
            let mut made = std::ptr::null_mut();
            check(
                "a saída do XeSS-FG",
                (f.frames_swapchain)(handle, &IDXGISwapChain4::IID, &mut made),
            )?;
            if made.is_null() {
                return Err("a saída do XeSS-FG: não veio".into());
            }
            all.swapchain = Some(IDXGISwapChain4::from_raw(made));
        }
        Ok(all)
    }

    /// Onde desenhar e apresentar. Nenhuma cópia dela pode viver mais que isto.
    pub fn swapchain(&self) -> &IDXGISwapChain4 {
        self.swapchain.as_ref().expect("só falta durante o começo")
    }

    /// Com o XeLL já ligado.
    pub fn enable(&self, on: bool) -> Result<(), String> {
        // SAFETY: vivo.
        check("ligar o XeSS-FG", unsafe {
            (self.latency.library.0.frames_enable)(self.handle, u32::from(on))
        })
    }

    /// Copia já a parte `area` (canto e tamanho) de `texture`, que está em `state`: depois da lista, ela pode mudar.
    pub fn tag(
        &self,
        list: &ID3D12GraphicsCommandList,
        frame: u32,
        input: Input,
        texture: &ID3D12Resource,
        state: D3D12_RESOURCE_STATES,
        [x, y, w, h]: [u32; 4],
    ) -> Result<(), String> {
        let data = raw::Resource {
            kind: input as i32,
            validity: raw::ONLY_NOW,
            base: [x, y],
            size: [w, h],
            resource: texture.as_raw(),
            state: state.0,
        };
        // SAFETY: lista aberta e textura viva até a placa terminar com ela, por conta de quem chama.
        check("entrada do XeSS-FG", unsafe {
            (self.latency.library.0.frames_tag)(self.handle, list.as_raw(), frame, &data)
        })
    }

    pub fn constants(&self, frame: u32, constants: &Constants) -> Result<(), String> {
        // SAFETY: lidas só durante a chamada.
        check("câmera do XeSS-FG", unsafe {
            (self.latency.library.0.frames_constants)(self.handle, frame, constants)
        })
    }

    /// Logo antes do `Present`, com o mesmo número das entradas e das marcas.
    pub fn present_id(&self, frame: u32) -> Result<(), String> {
        // SAFETY: vivo.
        check("número do XeSS-FG", unsafe {
            (self.latency.library.0.frames_id)(self.handle, frame)
        })
    }

    /// Para provas: só as geradas aparecem.
    pub fn show_only_made(&self, on: bool) -> Result<(), String> {
        let f = &self.latency.library.0;
        // SAFETY: vivo; esta opção não tem argumento.
        check("diagnóstico do XeSS-FG", unsafe {
            (f.frames_debug)(self.handle, 0, u32::from(on), std::ptr::null_mut())
        })
    }

    /// O que o último `Present` mostrou.
    pub fn status(&self) -> Result<Status, String> {
        let mut status = Status::default();
        // SAFETY: `status` recebe o resultado.
        check("resposta do XeSS-FG", unsafe {
            (self.latency.library.0.frames_status)(self.handle, &mut status)
        })?;
        Ok(status)
    }
}

impl Drop for Frames {
    /// Só com a placa parada e a saída solta.
    fn drop(&mut self) {
        self.swapchain = None;
        // SAFETY: não é mais usado; o XeLL ainda vive.
        let code = unsafe { (self.latency.library.0.frames_end)(self.handle) };
        if code < 0 {
            // Ainda em uso: soltar o XeLL agora derrubaria o jogo.
            std::mem::forget(self.latency.clone());
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_warning_is_not_an_error() {
        assert!(check("x", 0).is_ok() && check("x", 3).is_ok());
        assert!(check("x", -1).unwrap_err().contains("a placa não serve"));
    }

    #[test]
    fn without_the_files_it_says_which_is_missing() {
        let error = Library::load(Path::new("C:/não existe")).err().unwrap();
        assert!(error.contains(FILES[0]));
    }
}
