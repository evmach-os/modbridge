//! O Reflex do jogo: onde ele dorme, com que opções, e um lugar para mais alguém esperar junto.
//!
//! O jogo chama `slReflexSleep(quadro)` no começo de cada quadro, antes de ler os comandos, **mesmo com o Reflex desligado**
//! (`ProgrammingGuideReflex.md` do Streamline). É o lugar certo para segurar o jogo: nada já feito fica esperando.
//!
//! A escolha da pessoa (`mode`) nunca muda. Só `frameLimitUs`, que o cabeçalho dá como independente dela, pode ser trocado, e só a
//! pedido.
//!
//! Com outro Reflex no lugar ([`replace`]), os pedidos do jogo ficam guardados e nada dele chega ao driver, que é um só para os
//! dois; ao sair, o último pedido dele volta a valer.
//!
//! Estruturas descritas a partir de `sl_reflex.h` e `sl_pcl.h` do Streamline, (c) 2022-2023 NVIDIA CORPORATION, MIT.

use std::ffi::{c_char, c_void};
use std::sync::atomic::{AtomicBool, AtomicU32, AtomicU64, AtomicUsize, Ordering::*};
use std::sync::{Mutex, PoisonError};
use std::time::Instant;

use mb_loader::hooks::InlineHook;

use crate::library::{self, Missing, Original};
use crate::sl::Base;

const REFLEX: u32 = 3;
/// {f03af81a-6d0b-4902-a651-c4965e215434}
const OPTIONS: [u32; 4] = [0xF03A_F81A, 0x4902_6D0B, 0x96C4_51A6, 0x3454_215E];

/// `sl::ReflexOptions`.
#[repr(C)]
#[derive(Clone, Copy)]
struct Options {
    base: Base,
    mode: u32,
    frame_limit_us: u32,
    use_markers: bool,
    virtual_key: u16,
    thread: u32,
}

const _: () = assert!(size_of::<Options>() == 48);

type Sleep = unsafe extern "C" fn(*const c_void) -> i32;
type SetOptions = unsafe extern "C" fn(*const Options) -> i32;
type GetFeatureFunction = unsafe extern "C" fn(u32, *const c_char, *mut *mut c_void) -> i32;

static SLEEP: Original = Original::new();
static SET_OPTIONS: Original = Original::new();
static HOOKS: Mutex<[Option<InlineHook>; 2]> = Mutex::new([None, None]);
/// Quem mais espera, depois do Reflex. 0 = ninguém.
static ALSO: AtomicUsize = AtomicUsize::new(0);
/// Quem espera no lugar do Reflex do jogo. 0 = ninguém.
static INSTEAD: AtomicUsize = AtomicUsize::new(0);
/// O outro já esperou: o driver não está mais como o jogo pediu.
static TAKEN: AtomicBool = AtomicBool::new(false);
/// O limite pedido por nós, em microssegundos, e o que está valendo. 0 = o do jogo.
static LIMIT: AtomicU32 = AtomicU32::new(0);
static APPLIED: AtomicU32 = AtomicU32::new(0);
/// Só para testes: o modo no lugar do escolhido, mais 1. 0 = o do jogo.
static MODE: AtomicU32 = AtomicU32::new(0);
static APPLIED_MODE: AtomicU32 = AtomicU32::new(0);
static KNOWN: AtomicBool = AtomicBool::new(false);
static LAST: Mutex<Option<Options>> = Mutex::new(None);
static SLEEPS: AtomicU64 = AtomicU64::new(0);
static SLEPT: AtomicU64 = AtomicU64::new(0);

// SAFETY: o ponteiro guardado (`next`) é sempre nulo.
unsafe impl Send for Options {}

/// Os tempos de cada um dos últimos quadros, só para medir em testes.
#[cfg(debug_assertions)]
pub mod times {
    use super::*;

    /// {f0bb5985-daf9-4728-b2fd-ae80a2bd7989}
    const STATE: [u32; 4] = [0xF0BB_5985, 0x4728_DAF9, 0x80AE_FDB2, 0x8979_BDA2];
    const REPORTS: usize = 64;

    /// `sl::ReflexReport`. Instantes em microssegundos.
    #[repr(C)]
    struct Report {
        base: Base,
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
    }

    /// `sl::ReflexState`, versão 2.
    #[repr(C)]
    struct State {
        base: Base,
        available: bool,
        reports_available: bool,
        message: u32,
        reports: [Report; REPORTS],
        flash: bool,
        more: [[u64; 6]; REPORTS],
    }

    const _: () = assert!(size_of::<Report>() == 152 && size_of::<Base>() == 32);

    type GetState = unsafe extern "C" fn(*mut State) -> i32;

    static WANTED: AtomicBool = AtomicBool::new(false);
    static TEXT: Mutex<String> = Mutex::new(String::new());

    /// Pede e espera a resposta, que sai na thread em que o jogo cuida do Reflex.
    pub fn ask() -> String {
        TEXT.lock().unwrap_or_else(PoisonError::into_inner).clear();
        WANTED.store(true, Release);
        for _ in 0..100 {
            std::thread::sleep(std::time::Duration::from_millis(10));
            let text = TEXT.lock().unwrap_or_else(PoisonError::into_inner);
            if !text.is_empty() {
                return text.clone();
            }
        }
        "ERRO o jogo não chamou o Reflex".into()
    }

    pub(super) fn answer() {
        if WANTED.swap(false, AcqRel) {
            let text = read().unwrap_or_else(|e| format!("ERRO {e}"));
            *TEXT.lock().unwrap_or_else(PoisonError::into_inner) = text;
        }
    }

    fn read() -> Result<String, String> {
        let get = library::loaded("sl.interposer.dll")
            .and_then(|m| m.function(c"slGetFeatureFunction"))
            .map_err(|_| "sem Streamline")?;
        let mut function = std::ptr::null_mut();
        // SAFETY: assinatura de sl_core_api.h, nome terminado em zero e saída válida.
        let code = unsafe {
            let get = std::mem::transmute::<usize, GetFeatureFunction>(get);
            get(REFLEX, c"slReflexGetState".as_ptr(), &mut function)
        };
        if code != 0 || function.is_null() {
            return Err(format!("sem slReflexGetState ({code})"));
        }
        // SAFETY: só números, com zeros válidos; a estrutura tem o tamanho e a versão do cabeçalho, e esta é a thread do Reflex.
        let state = unsafe {
            let mut state: Box<State> = Box::new(std::mem::zeroed());
            state.base.kind = STATE;
            state.base.version = 2;
            let code = std::mem::transmute::<*mut c_void, GetState>(function)(&mut *state);
            if code != 0 {
                return Err(format!("slReflexGetState: {code}"));
            }
            state
        };
        let whole: Vec<&Report> = (state.reports.iter())
            .filter(|r| r.sim[0] > 0 && r.gpu[1] > r.sim[0] && r.submit[1] > r.sim[0])
            .collect();
        if !state.reports_available || whole.is_empty() {
            return Err("sem relatório de quadros".into());
        }
        let middle = |of: &dyn Fn(&Report) -> u64| {
            let mut all: Vec<u64> = whole.iter().map(|r| of(r)).collect();
            all.sort_unstable();
            all[all.len() / 2] as f64 / 1e3
        };
        let span = |[a, b]: [u64; 2]| b.saturating_sub(a);
        Ok(format!(
            "{} quadros; ms no meio: jogo {:.2}, envio {:.2}, processador do começo ao fim {:.2}, placa trabalhando {:.2}, entre \
             quadros da placa {:.2}, do começo ao fim da placa {:.2}",
            whole.len(),
            middle(&|r| span(r.sim)),
            middle(&|r| span(r.submit)),
            middle(&|r| span([r.sim[0], r.submit[1]])),
            middle(&|r| r.gpu_active_us.into()),
            middle(&|r| r.gpu_frame_us.into()),
            middle(&|r| span([r.sim[0], r.gpu[1]])),
        ))
    }
}

/// Engancha as duas funções. Ficam até o jogo fechar, só repassando. Repetir não faz mal.
pub fn watch() -> Result<(), String> {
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
    let all = [
        (c"slReflexSleep", on_sleep as *const () as usize, &SLEEP),
        (
            c"slReflexSetOptions",
            on_options as *const () as usize,
            &SET_OPTIONS,
        ),
    ];
    for (hook, (name, detour, original)) in hooks.iter_mut().zip(all) {
        if hook.is_some() {
            continue;
        }
        let mut function = std::ptr::null_mut();
        // SAFETY: nome terminado em zero e saída válida.
        let code = unsafe { get(REFLEX, name.as_ptr(), &mut function) };
        if code != 0 || function.is_null() {
            return Err(format!(
                "o Streamline não tem {} (código {code})",
                name.to_string_lossy()
            ));
        }
        // SAFETY: função do Streamline, com a assinatura do desvio. O plugin fica até o jogo fechar.
        *hook =
            Some(unsafe { library::install(function as usize, detour, original) }.map_err(reason)?);
    }
    Ok(())
}

/// Chama `wait` depois de cada espera do Reflex, na thread do jogo. `None` = mais ninguém.
pub fn also_wait(wait: Option<fn()>) {
    ALSO.store(wait.map_or(0, |f| f as usize), Release);
}

/// `begin` no lugar da espera do Reflex do jogo, na thread dele. `None` = o do jogo volta, com as opções que ele pediu por último.
/// Vale do próximo quadro em diante, e só depois de o jogo dizer as opções dele: sem elas não haveria o que devolver.
pub fn replace(begin: Option<fn()>) {
    INSTEAD.store(begin.map_or(0, |f| f as usize), Release);
}

/// Pede ao próprio Reflex um limite entre quadros. 0 = o do jogo. Vale do próximo quadro em diante.
pub fn set_limit(microseconds: u32) {
    LIMIT.store(microseconds, Release);
}

/// Só para comparar em testes, sem tocar nas opções do jogo: 0 desligado, 1 ligado, 2 com Boost. `None` = o do jogo.
#[cfg(debug_assertions)]
pub fn force_mode(mode: Option<u32>) {
    MODE.store(mode.map_or(0, |m| m.min(2) + 1), Release);
}

/// As opções do jogo com o que pedimos por cima, que passa a ser o que vale.
fn with_ours(mut o: Options) -> Options {
    let (limit, mode) = (LIMIT.load(Acquire), MODE.load(Acquire));
    APPLIED.store(limit, Release);
    APPLIED_MODE.store(mode, Release);
    o.frame_limit_us = o.frame_limit_us.max(limit);
    if mode != 0 {
        o.mode = mode - 1;
    }
    o
}

unsafe extern "C" fn on_options(options: *const Options) -> i32 {
    // SAFETY: argumento do jogo para `slReflexSetOptions`.
    if let Some(o) = unsafe { options.as_ref() }
        && o.base.kind == OPTIONS
    {
        let mut kept = *o;
        kept.base.next = std::ptr::null();
        *LAST.lock().unwrap_or_else(PoisonError::into_inner) = Some(kept);
        KNOWN.store(true, Release);
        if INSTEAD.load(Acquire) != 0 {
            return 0;
        }
        let ours = with_ours(*o);
        if (ours.mode, ours.frame_limit_us) != (o.mode, o.frame_limit_us) {
            // SAFETY: uma cópia completa do que o jogo passou.
            return unsafe { SET_OPTIONS.get::<SetOptions>()(&ours) };
        }
    }
    // SAFETY: como acima, sem mudança.
    unsafe { SET_OPTIONS.get::<SetOptions>()(options) }
}

unsafe extern "C" fn on_sleep(frame: *const c_void) -> i32 {
    #[cfg(debug_assertions)]
    times::answer();
    let instead = INSTEAD.load(Acquire);
    if instead != 0 && KNOWN.load(Acquire) {
        if !TAKEN.swap(true, AcqRel) {
            // Só reter os pedidos deixava o driver como o jogo pediu por último, por baixo do outro.
            let last = *LAST.lock().unwrap_or_else(PoisonError::into_inner);
            if let Some(mut o) = last {
                (o.mode, o.frame_limit_us) = (0, 0);
                // SAFETY: a função do Streamline, com uma cópia das opções do próprio jogo.
                unsafe { SET_OPTIONS.get::<SetOptions>()(&o) };
            }
        }
        // SAFETY: só `replace` grava ali, sempre uma `fn()`.
        unsafe { std::mem::transmute::<usize, fn()>(instead)() };
        wait_more();
        return 0;
    }
    let changed = TAKEN.swap(false, AcqRel)
        || LIMIT.load(Acquire) != APPLIED.load(Acquire)
        || MODE.load(Acquire) != APPLIED_MODE.load(Acquire);
    if changed && KNOWN.load(Acquire) {
        let last = *LAST.lock().unwrap_or_else(PoisonError::into_inner);
        if let Some(o) = last.map(with_ours) {
            // SAFETY: as últimas opções do jogo, completas, na thread em que ele cuida do Reflex.
            unsafe { SET_OPTIONS.get::<SetOptions>()(&o) };
        }
    }
    let start = Instant::now();
    // SAFETY: argumento do jogo, sem mudança.
    let result = unsafe { SLEEP.get::<Sleep>()(frame) };
    SLEPT.fetch_add(start.elapsed().as_micros() as u64, Relaxed);
    SLEEPS.fetch_add(1, Relaxed);
    wait_more();
    result
}

fn wait_more() {
    let also = ALSO.load(Acquire);
    if also != 0 {
        // SAFETY: só `also_wait` grava ali, sempre uma `fn()`.
        unsafe { std::mem::transmute::<usize, fn()>(also)() };
    }
}

/// As opções do jogo e a espera média desde a última pergunta.
pub fn summary() -> String {
    let last = *LAST.lock().unwrap_or_else(PoisonError::into_inner);
    let (n, us) = (SLEEPS.swap(0, Relaxed), SLEPT.swap(0, Relaxed));
    let chosen = last.map_or("opções ainda não vistas".to_string(), |o| {
        let mode = ["desligado", "ligado", "ligado com Boost"];
        format!(
            "{}, limite do jogo {} us, marcas {}",
            mode.get(o.mode as usize).unwrap_or(&"modo desconhecido"),
            o.frame_limit_us,
            o.use_markers
        )
    });
    format!(
        "Reflex: {chosen}; {n} esperas de {:.2} ms em média; nosso limite {} us{}",
        us as f64 / 1e3 / n.max(1) as f64,
        APPLIED.load(Relaxed),
        match APPLIED_MODE.load(Relaxed) {
            0 => String::new(),
            m => format!(", modo de teste {}", m - 1),
        }
    )
}

#[cfg(test)]
mod tests {
    use super::*;

    static CALLS: Mutex<Vec<&str>> = Mutex::new(Vec::new());

    fn note(what: &'static str) {
        CALLS.lock().unwrap().push(what);
    }

    unsafe extern "C" fn game_sleep(_: *const c_void) -> i32 {
        note("espera do jogo");
        0
    }

    unsafe extern "C" fn game_options(o: *const Options) -> i32 {
        // SAFETY: opções vivas durante a chamada.
        note(["jogo desligado", "jogo ligado", "jogo com Boost"][unsafe { (*o).mode } as usize]);
        0
    }

    #[test]
    fn com_o_nosso_nada_do_jogo_chega_ao_driver_e_na_saida_volta_o_ultimo_pedido() {
        SLEEP.put(game_sleep as *const () as usize);
        SET_OPTIONS.put(game_options as *const () as usize);
        let ask = |mode| {
            // SAFETY: só números e ponteiros, com zeros válidos.
            let mut o: Options = unsafe { std::mem::zeroed() };
            (o.base.kind, o.mode) = (OPTIONS, mode);
            // SAFETY: opções completas.
            assert_eq!(unsafe { on_options(&o) }, 0);
        };
        // SAFETY: o quadro só é repassado.
        let frame = || assert_eq!(unsafe { on_sleep(std::ptr::null()) }, 0);
        let seen = || std::mem::take(&mut *CALLS.lock().unwrap());
        also_wait(Some(|| note("ritmo")));
        replace(Some(|| note("nosso")));
        frame();
        assert_eq!(
            seen(),
            ["espera do jogo", "ritmo"],
            "sem saber o que devolver"
        );
        ask(1);
        frame();
        ask(2);
        frame();
        assert_eq!(
            seen(),
            ["jogo desligado", "nosso", "ritmo", "nosso", "ritmo"],
            "o do jogo não fica ligado por baixo"
        );
        replace(None);
        frame();
        frame();
        assert_eq!(
            seen(),
            [
                "jogo com Boost",
                "espera do jogo",
                "ritmo",
                "espera do jogo",
                "ritmo"
            ]
        );
        also_wait(None);
    }

    #[test]
    fn tipo_escrito_como_no_cabecalho() {
        // {0xf03af81a, 0x6d0b, 0x4902, {0xa6, 0x51, 0xc4, 0x96, 0x5e, 0x21, 0x54, 0x34}}
        let bytes = OPTIONS.map(u32::to_le_bytes).concat();
        assert_eq!(bytes[..4], 0xF03A_F81Au32.to_le_bytes());
        assert_eq!(bytes[4..6], 0x6D0Bu16.to_le_bytes());
        assert_eq!(bytes[6..8], 0x4902u16.to_le_bytes());
        assert_eq!(bytes[8..], [0xA6, 0x51, 0xC4, 0x96, 0x5E, 0x21, 0x54, 0x34]);
    }
}
