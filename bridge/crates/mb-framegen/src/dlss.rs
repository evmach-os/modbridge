//! DLSS Frame Generation, pelo Streamline 2 (`sl.interposer.dll`).
//!
//! O jogo chama `slDLSSGSetOptions(viewport, options)`, e o valor vale a partir do próximo `Present`. A função não é
//! segura entre threads, então nunca a chamamos por conta própria: trocamos `mode` na chamada do jogo. Os outros
//! campos vão como ele mandou, inclusive o que guarda os recursos com a geração desligada (sem engasgo ao voltar).
//!
//! Se um jogo só chamar quando a opção muda, a troca espera a próxima chamada e o estado fica em `Waiting`.
//! TODO(fase-N, jogo): se aparecer um jogo assim, repetir o último pedido dele logo antes do `Present`.
//!
//! O Reflex fica como está: ele é obrigatório com a geração ligada e permitido com ela desligada.
//!
//! Estrutura descrita a partir de `sl_struct.h` e `sl_dlss_g.h` do Streamline, (c) 2022-2023 NVIDIA CORPORATION, MIT.

use std::ffi::{c_char, c_void};
use std::sync::atomic::Ordering::*;

use mb_loader::hooks::InlineHook;

use crate::library::{self, Missing, Original};
use crate::seen::{Problem, Seen, short};
use crate::{EPOCH, is_forced};

const FEATURE_DLSS_G: u32 = 1000;
const OK: i32 = 0;
const OFF: u32 = 0;
/// `eDynamic`, o maior modo conhecido.
const LAST_MODE: u32 = 3;

/// `sl::DLSSGOptions`. Versões novas só acrescentam campos no fim.
#[repr(C)]
#[derive(Clone, Copy)]
struct Options {
    next: *const c_void,
    kind: [u32; 4],
    version: usize,
    mode: u32,
    /// `numFramesToGenerate` até `uiBufferFormat`.
    middle: [u32; 14],
    on_error: *const c_void,
    /// Versões 2 a 5.
    added: [u32; 4],
}

const _: () = {
    assert!(std::mem::offset_of!(Options, version) == 0x18);
    assert!(std::mem::offset_of!(Options, mode) == 0x20);
    assert!(std::mem::offset_of!(Options, on_error) == 0x60);
    assert!(size_of::<Options>() == 0x78);
};

/// `{FAC5F1CB-2DFD-4F36-A1E6-3A9E865256C5}`, como fica na memória.
const KIND: [u32; 4] = [0xFAC5_F1CB, 0x4F36_2DFD, 0x9E3A_E6A1, 0xC556_5286];

/// Tamanho da estrutura em cada versão.
fn size(version: usize) -> Option<usize> {
    match version {
        1 => Some(0x68),
        2 | 3 => Some(0x70),
        4 | 5 => Some(0x78),
        _ => None,
    }
}

type GetFeatureFunction = unsafe extern "C" fn(u32, *const c_char, *mut *mut c_void) -> i32;
type SetOptions = unsafe extern "C" fn(*const c_void, *const Options) -> i32;

static SET_OPTIONS: Original = Original::new();
pub static SEEN: Seen = Seen::new();

pub fn install() -> Result<Vec<InlineHook>, Missing> {
    let get = library::loaded("sl.interposer.dll")?.function(c"slGetFeatureFunction")?;
    // SAFETY: função exportada pelo Streamline 2 com esta assinatura; é segura entre threads (sl_core_api.h).
    // Ela devolve a do plugin em uso, que pode ser uma versão baixada pelo driver e não a da pasta do jogo.
    let target = unsafe {
        let get = std::mem::transmute::<usize, GetFeatureFunction>(get);
        let mut function = std::ptr::null_mut();
        match get(FEATURE_DLSS_G, c"slDLSSGSetOptions".as_ptr(), &mut function) {
            OK if !function.is_null() => function as usize,
            // `eErrorNotInitialized` e `eErrorFeatureMissing`: com a opção desligada no menu, o jogo nem a carrega.
            21 | 31 => return Err(Missing::Idle),
            code => {
                return Err(Missing::Reason(format!(
                    "o Streamline não tem a geração de quadros pronta (código {code})"
                )));
            }
        }
    };
    // SAFETY: função do plugin, com a assinatura do desvio.
    // O Streamline solta os plugins só no `slShutdown`, quando o jogo fecha e ninguém mais chama a função.
    Ok(vec![unsafe {
        library::install(target, set_options as *const () as usize, &SET_OPTIONS)
    }?])
}

/// O que o jogo pediu, sem confiar no conteúdo.
///
/// # Safety
/// `options` aponta para uma estrutura do Streamline (o cabeçalho e o modo existem em todas as versões).
unsafe fn read(options: *const Options) -> Result<(bool, usize), Problem> {
    // SAFETY: garantido por quem chama; lê campo a campo porque versões antigas são menores.
    let (kind, version, mode) = unsafe { ((*options).kind, (*options).version, (*options).mode) };
    if kind != KIND {
        return Err(Problem::Layout);
    }
    let size = size(version).ok_or(Problem::Version(short(version as i64)))?;
    if mode > LAST_MODE {
        return Err(Problem::Layout);
    }
    Ok((mode != OFF, size))
}

/// Sem nada que possa entrar em pânico, alocar ou esperar.
unsafe extern "C" fn set_options(viewport: *const c_void, options: *const Options) -> i32 {
    // SAFETY: o desvio só roda depois de `install`.
    let original = unsafe { SET_OPTIONS.get::<SetOptions>() };
    if options.is_null() {
        // SAFETY: argumentos do jogo, sem mudança.
        return unsafe { original(viewport, options) };
    }
    let epoch = EPOCH.load(Acquire);
    // SAFETY: argumento do jogo para esta função.
    let asked = unsafe { read(options) };
    let result = match asked {
        Ok((true, size)) if is_forced(epoch) => {
            // SAFETY: tudo zero é válido; copia só os bytes que existem nesta versão, para uma cópia do tamanho da maior.
            // `next` continua do jogo e vale durante a chamada.
            unsafe {
                let mut copy: Options = std::mem::zeroed();
                std::ptr::copy_nonoverlapping(
                    options.cast::<u8>(),
                    (&raw mut copy).cast::<u8>(),
                    size,
                );
                copy.mode = OFF;
                original(viewport, &copy)
            }
        }
        #[cfg(debug_assertions)]
        // SAFETY: como acima.
        Ok((true, size)) if probe::ONE.load(Relaxed) => unsafe {
            let mut copy: Options = std::mem::zeroed();
            let to = (&raw mut copy).cast::<u8>();
            std::ptr::copy_nonoverlapping(options.cast::<u8>(), to, size);
            // `eOn`, com um quadro gerado por real.
            (copy.mode, copy.middle[0]) = (1, 1);
            original(viewport, &copy)
        },
        // SAFETY: argumentos do jogo, sem mudança.
        _ => unsafe { original(viewport, options) },
    };
    #[cfg(debug_assertions)]
    // SAFETY: a vista é a desta chamada, na thread que o jogo usa para isto; as opções existem até o modo.
    unsafe {
        probe::look(viewport, [(*options).mode, (*options).middle[0]]);
    }
    let problem = asked
        .err()
        .or((is_forced(epoch) && result != OK).then(|| Problem::Refused(short(result.into()))));
    SEEN.record(epoch, asked.is_ok_and(|(on, _)| on), problem);
    result
}

/// Só para testes: o que o DLSS-G diz de si, e um quadro gerado por real seja qual for a escolha do menu.
#[cfg(debug_assertions)]
pub mod probe {
    use super::*;
    use std::sync::atomic::{AtomicBool, AtomicUsize};
    use std::sync::{Mutex, PoisonError};
    use std::time::Instant;

    pub static ONE: AtomicBool = AtomicBool::new(false);
    static LOOK: AtomicBool = AtomicBool::new(false);
    static GET: AtomicUsize = AtomicUsize::new(0);
    static SEEN: Mutex<Option<(Instant, u32, u32, String)>> = Mutex::new(None);

    /// `sl::DLSSGState`, versão 4.
    #[repr(C)]
    struct State {
        next: *const c_void,
        kind: [u32; 4],
        version: usize,
        memory: u64,
        status: u32,
        smallest: u32,
        presented: u32,
        most: u32,
        flags: [u8; 8],
        fence: *const c_void,
        value: u64,
        dynamic: u64,
    }

    const STATE: [u32; 4] = [0xCC8A_C8E1, 0x44F5_A179, 0x41E7_FA97, 0x61BC_F912];
    const _: () = assert!(std::mem::offset_of!(State, fence) == 0x40);

    /// Conta por `time` e diz o estado.
    pub fn watch(time: std::time::Duration) -> String {
        let get = library::loaded("sl.interposer.dll")
            .and_then(|l| l.function(c"slGetFeatureFunction"));
        let Ok(get) = get else {
            return "sem Streamline".into();
        };
        let mut function = std::ptr::null_mut();
        // SAFETY: como em `install`.
        let code = unsafe {
            let get = std::mem::transmute::<usize, GetFeatureFunction>(get);
            get(FEATURE_DLSS_G, c"slDLSSGGetState".as_ptr(), &mut function)
        };
        if code != OK || function.is_null() {
            return format!("sem slDLSSGGetState (código {code})");
        }
        GET.store(function as usize, Release);
        *SEEN.lock().unwrap_or_else(PoisonError::into_inner) = None;
        LOOK.store(true, Release);
        std::thread::sleep(time);
        LOOK.store(false, Release);
        match SEEN.lock().unwrap_or_else(PoisonError::into_inner).take() {
            Some((since, frames, calls, text)) => format!(
                "{frames} apresentados em {calls} quadros do jogo, {:.2} s; {text}",
                since.elapsed().as_secs_f32()
            ),
            None => "o jogo não chamou slDLSSGSetOptions".into(),
        }
    }

    /// # Safety
    /// Na thread em que o jogo usa o DLSS-G, com a vista desta chamada.
    pub unsafe fn look(viewport: *const c_void, asked: [u32; 2]) {
        if !LOOK.load(Acquire) {
            return;
        }
        // SAFETY: tudo zero é válido; a função é a que `watch` pegou.
        unsafe {
            let mut state: State = std::mem::zeroed();
            (state.kind, state.version) = (STATE, 4);
            let get: unsafe extern "C" fn(*const c_void, *mut State, *const Options) -> i32 =
                std::mem::transmute(GET.load(Acquire));
            let code = get(viewport, &mut state, std::ptr::null());
            let text = format!(
                "código {code}, estado {:#x} (0 = tudo certo), pedido do jogo: modo {} com {} gerados, até {}, {} MB",
                state.status,
                asked[0],
                asked[1],
                state.most,
                state.memory >> 20
            );
            let mut seen = SEEN.lock().unwrap_or_else(PoisonError::into_inner);
            // A primeira resposta conta desde antes de olharmos.
            let (since, frames, calls, _) =
                seen.take().unwrap_or((Instant::now(), 0, 0, String::new()));
            let more = if calls == 0 { 0 } else { state.presented };
            *seen = Some((since, frames + more, calls + 1, text));
        }
    }
}
