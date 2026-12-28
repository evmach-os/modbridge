//! O tamanho em que o jogo desenha em cada modo do DLSS.
//!
//! O jogo escolhe o modo e pergunta ao Streamline em que tamanho desenhar. Um ajuste por jogo no driver da NVIDIA pode
//! responder sempre o mesmo, seja qual for o modo. Enquanto [`honor`] vale, a resposta é a do modo pedido. O ajuste do driver não
//! muda, e volta a valer quando ninguém mais pede.
//!
//! Estruturas descritas a partir de `sl_dlss.h` e `sl_dlss_d.h` do Streamline, (c) 2022-2023 NVIDIA CORPORATION, MIT.

use std::ffi::{CStr, c_char, c_void};
use std::sync::atomic::{AtomicBool, AtomicU32, Ordering::*};
use std::sync::{Mutex, PoisonError};

use mb_loader::hooks::InlineHook;

use crate::library::{self, Missing, Original};
use crate::sl::Base;

const DLSS: u32 = 0;
const RAY_RECONSTRUCTION: u32 = 1001;

/// O começo de `sl::DLSSOptions` e de `sl::DLSSDOptions`.
#[repr(C)]
struct Asked {
    base: Base,
    mode: u32,
    output: [u32; 2],
}

/// `sl::DLSSOptimalSettings` e `sl::DLSSDOptimalSettings`, iguais.
#[repr(C)]
struct Answer {
    base: Base,
    best: [u32; 2],
    sharpness: f32,
    least: [u32; 2],
    most: [u32; 2],
}

const _: () = assert!(size_of::<Answer>() == 64);

type Ask = unsafe extern "C" fn(*const Asked, *mut Answer) -> i32;
type GetFeatureFunction = unsafe extern "C" fn(u32, *const c_char, *mut *mut c_void) -> i32;

static ON: AtomicBool = AtomicBool::new(false);
static CHANGED: AtomicU32 = AtomicU32::new(0);
static ASK_DLSS: Original = Original::new();
static ASK_RAY: Original = Original::new();
static HOOKS: Mutex<[Option<InlineHook>; 2]> = Mutex::new([None, None]);

/// Passa a responder o tamanho do modo pedido, ou volta a deixar a resposta como vier. Repetir não faz mal.
///
/// Vale na próxima vez em que o jogo perguntar. O erro diz que o DLSS ainda não está pronto, ou não existe.
pub fn honor(on: bool) -> Result<(), String> {
    if on {
        install()?;
    }
    ON.store(on, SeqCst);
    Ok(())
}

/// Quantas respostas foram trocadas, para o log.
pub fn changed() -> u32 {
    CHANGED.load(Relaxed)
}

fn install() -> Result<(), String> {
    let mut hooks = HOOKS.lock().unwrap_or_else(PoisonError::into_inner);
    let reason = |m| match m {
        Missing::Absent => "o jogo não usa o Streamline".to_string(),
        Missing::Idle => "o Streamline ainda não começou".to_string(),
        Missing::Reason(r) | Missing::Refused(r) => r,
    };
    let get = library::loaded("sl.interposer.dll")
        .and_then(|m| m.function(c"slGetFeatureFunction"))
        .map_err(reason)?;
    // SAFETY: função exportada pelo Streamline 2 com esta assinatura; é segura entre threads (sl_core_api.h).
    let get = unsafe { std::mem::transmute::<usize, GetFeatureFunction>(get) };
    let all: [(u32, &CStr, usize, &Original); 2] = [
        (
            DLSS,
            c"slDLSSGetOptimalSettings",
            on_dlss as *const () as usize,
            &ASK_DLSS,
        ),
        (
            RAY_RECONSTRUCTION,
            c"slDLSSDGetOptimalSettings",
            on_ray as *const () as usize,
            &ASK_RAY,
        ),
    ];
    for (hook, (feature, name, detour, original)) in hooks.iter_mut().zip(all) {
        if hook.is_some() {
            continue;
        }
        let mut function = std::ptr::null_mut();
        // SAFETY: nome terminado em zero e saída válida. Sem o recurso carregado ela responde com erro.
        let code = unsafe { get(feature, name.as_ptr(), &mut function) };
        if code == 0 && !function.is_null() {
            // SAFETY: função do Streamline, com a assinatura do desvio. O plugin fica até o jogo fechar.
            *hook = Some(
                unsafe { library::install(function as usize, detour, original) }.map_err(reason)?,
            );
        }
    }
    // O Ray Reconstruction é opcional; o DLSS, não.
    match hooks[0] {
        Some(_) => Ok(()),
        None => Err("o jogo não carregou o DLSS".into()),
    }
}

unsafe extern "C" fn on_dlss(asked: *const Asked, answer: *mut Answer) -> i32 {
    // SAFETY: argumentos do jogo para a própria função.
    unsafe { fixed(ASK_DLSS.get::<Ask>(), asked, answer) }
}

unsafe extern "C" fn on_ray(asked: *const Asked, answer: *mut Answer) -> i32 {
    // SAFETY: argumentos do jogo para a própria função.
    unsafe { fixed(ASK_RAY.get::<Ask>(), asked, answer) }
}

/// # Safety
/// Os argumentos são os que o jogo passou para `original`.
unsafe fn fixed(original: Ask, asked: *const Asked, answer: *mut Answer) -> i32 {
    // SAFETY: contrato desta função; o jogo mantém as duas estruturas durante a chamada.
    unsafe {
        let code = original(asked, answer);
        if code == 0
            && ON.load(Acquire)
            && let (Some(asked), Some(answer)) = (asked.as_ref(), answer.as_mut())
            && let Some(size) = size(asked.mode, asked.output)
            && size != answer.best
        {
            answer.best = size;
            for (i, v) in size.into_iter().enumerate() {
                answer.least[i] = answer.least[i].min(v);
                answer.most[i] = answer.most[i].max(v);
            }
            CHANGED.fetch_add(1, Relaxed);
        }
        code
    }
}

/// O tamanho de cada `sl::DLSSMode`, pelo guia do DLSS. `None` = desligado ou desconhecido.
fn size(mode: u32, output: [u32; 2]) -> Option<[u32; 2]> {
    let scale = match mode {
        1 => 0.5,
        2 => 0.58,
        3 => 2.0 / 3.0,
        4 => 1.0 / 3.0,
        6 => 1.0,
        _ => return None,
    };
    Some(output.map(|v| (f64::from(v) * scale).round() as u32))
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Um driver que responde 67% para qualquer modo.
    unsafe extern "C" fn stuck(asked: *const Asked, answer: *mut Answer) -> i32 {
        // SAFETY: o teste passa as duas estruturas.
        unsafe {
            let size = (*asked).output.map(|v| v * 67 / 100);
            ((*answer).best, (*answer).least, (*answer).most) = (size, size, size);
        }
        0
    }

    #[test]
    fn each_mode_has_its_size_only_while_asked() {
        let base = || Base {
            next: std::ptr::null(),
            kind: [0; 4],
            version: 1,
        };
        let ask = |mode| {
            let asked = Asked {
                base: base(),
                mode,
                output: [4128, 2208],
            };
            let mut answer = Answer {
                base: base(),
                best: [0; 2],
                sharpness: 0.0,
                least: [0; 2],
                most: [0; 2],
            };
            // SAFETY: as duas estruturas estão vivas, e a função é a de cima.
            assert_eq!(unsafe { fixed(stuck, &asked, &mut answer) }, 0);
            (answer.best, answer.least, answer.most)
        };
        let theirs = [2765, 1479];
        assert_eq!(ask(1).0, theirs);
        ON.store(true, SeqCst);
        assert_eq!(ask(1), ([2064, 1104], [2064, 1104], theirs));
        assert_eq!(ask(2).0, [2394, 1281]);
        assert_eq!(ask(3).0, [2752, 1472]);
        assert_eq!(ask(4).0, [1376, 736]);
        assert_eq!(ask(6), ([4128, 2208], theirs, [4128, 2208]));
        assert_eq!(ask(0).0, theirs, "desligado: a resposta fica");
        ON.store(false, SeqCst);
        assert_eq!(ask(1).0, theirs);
    }
}
