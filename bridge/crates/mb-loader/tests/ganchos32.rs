//! O mesmo que `ganchos.rs`, em código de 32 bits. Rode com `--target i686-pc-windows-msvc`.
#![cfg(all(windows, target_arch = "x86"))]

use std::ffi::c_void;
use std::sync::atomic::{AtomicBool, AtomicU32, AtomicUsize, Ordering::SeqCst};
use std::time::{Duration, Instant};

use mb_loader::hooks::{HookError, InlineHook, VtableHook};
use windows_sys::Win32::System::Memory::{
    MEM_COMMIT, MEM_RESERVE, PAGE_EXECUTE_READ, PAGE_READWRITE, VirtualAlloc, VirtualProtect,
};

type F = extern "system" fn(u32) -> u32;

/// Põe código de máquina em memória executável, com o resto da página em `int3`.
fn code(bytes: &[u8]) -> usize {
    // SAFETY: memória nova, com espaço para `bytes`; vira só leitura e execução, como a de um módulo.
    unsafe {
        let kind = MEM_RESERVE | MEM_COMMIT;
        let page = VirtualAlloc(std::ptr::null(), 0x1000, kind, PAGE_READWRITE).cast::<u8>();
        assert!(!page.is_null());
        page.write_bytes(0xCC, 0x1000);
        page.copy_from_nonoverlapping(bytes.as_ptr(), bytes.len());
        let mut old = 0;
        let sealed = VirtualProtect(page.cast(), 0x1000, PAGE_EXECUTE_READ, &mut old);
        assert_ne!(sealed, 0);
        page as usize
    }
}

fn function(address: usize) -> F {
    // SAFETY: todas as funções dos testes têm esta assinatura.
    unsafe { std::mem::transmute::<usize, F>(address) }
}

fn bytes_at(address: usize, len: usize) -> Vec<u8> {
    // SAFETY: páginas criadas por `code`, nunca liberadas.
    unsafe { std::slice::from_raw_parts(address as *const u8, len) }.to_vec()
}

/// Instala tentando de novo enquanto alguma thread estiver no meio do trecho.
fn install(hook: &mut InlineHook) {
    let start = Instant::now();
    loop {
        // SAFETY: funções dos testes, nunca descarregadas.
        match unsafe { hook.install() } {
            Ok(()) => return,
            Err(HookError::Busy(_)) if start.elapsed() < Duration::from_secs(5) => {
                std::thread::yield_now()
            }
            Err(e) => panic!("não instalou: {e}"),
        }
    }
}

// f(x) = x + 1: push ebp ; mov ebp, esp ; mov eax, [ebp+8] ; inc eax ; pop ebp ; ret 4
const ADD_ONE: [u8; 11] = [
    0x55, 0x8B, 0xEC, 0x8B, 0x45, 0x08, 0x40, 0x5D, 0xC2, 0x04, 0x00,
];

macro_rules! detour {
    ($name:ident, $original:ident, $extra:expr) => {
        static $original: AtomicUsize = AtomicUsize::new(0);
        extern "system" fn $name(x: u32) -> u32 {
            function($original.load(SeqCst))(x) + $extra
        }
    };
}

/// 1.000 vezes, com 8 threads chamando a função sem parar.
#[test]
fn thousand_times_with_threads() {
    detour!(detour, ORIGINAL, 1000);
    let target = code(&ADD_ONE);
    let before = bytes_at(target, 32);
    let detour = detour as *const () as usize;
    // SAFETY: função do teste e desvio de mesma assinatura.
    let mut hook = unsafe { InlineHook::new(target, detour) }.unwrap();
    assert_eq!(bytes_at(target, 32), before, "analisar não altera a função");
    ORIGINAL.store(hook.trampoline(), SeqCst);
    let stop = AtomicBool::new(false);
    let seen = [const { AtomicU32::new(0) }; 3];
    std::thread::scope(|s| {
        for seed in 0..8 {
            let (stop, seen) = (&stop, &seen);
            s.spawn(move || {
                let mut x = seed;
                while !stop.load(SeqCst) {
                    x = (x + 1) & 0xFFFF;
                    let i = match function(target)(x) - x {
                        1 => 0,
                        1001 => 1,
                        _ => 2,
                    };
                    seen[i].fetch_add(1, SeqCst);
                }
            });
        }
        for round in 0..1000 {
            if round % 2 == 1 {
                // SAFETY: como acima.
                hook = unsafe { InlineHook::new(target, detour) }.unwrap();
                ORIGINAL.store(hook.trampoline(), SeqCst);
            }
            install(&mut hook);
            assert_eq!(function(target)(5), 1006, "volta {round}");
            // SAFETY: função do teste.
            unsafe { hook.uninstall() }.unwrap_or_else(|e| panic!("volta {round}: {e}"));
            assert_eq!(function(target)(5), 6, "volta {round}");
        }
        stop.store(true, SeqCst);
    });
    let [plain, hooked, wrong] = seen.map(AtomicU32::into_inner);
    println!("{plain} chamadas diretas, {hooked} desviadas, {wrong} erradas");
    assert!(plain > 0 && hooked > 0 && wrong == 0);
    assert_eq!(bytes_at(target, 32), before);
}

/// Uma thread presa num laço dentro do trecho trocado é levada para a cópia.
#[test]
fn moves_a_thread_that_is_inside_the_replaced_bytes() {
    detour!(detour, ORIGINAL, 1000);
    static FLAG: AtomicU32 = AtomicU32::new(0);
    // mov ecx, [esp+4] ; (laço) mov eax, [ecx] ; test eax, eax ; jz laço ; ret 4
    // O trecho trocado tem de cobrir o começo do laço: nop ; (laço) mov eax, [imediato]... ; jz
    let mut bytes = vec![0x90, 0xA1];
    bytes.extend((FLAG.as_ptr() as u32).to_le_bytes());
    bytes.extend([0x85, 0xC0, 0x74, 0xF7, 0xC2, 0x04, 0x00]);
    // O salto volta para o +1, no meio dos 5 bytes: a análise tem de recusar, e nada é escrito.
    let target = code(&bytes);
    // SAFETY: função do teste.
    let refused = unsafe { InlineHook::new(target, detour as *const () as usize) };
    assert!(matches!(refused, Err(HookError::Prologue(_))));
    // nop ; (laço) test byte [ecx], 1 ; jz laço ; mov eax, 7 ; ret, com ecx = argumento (thiscall).
    // O laço começa depois do primeiro byte: quem está no primeiro não é levado, só executa o salto novo. Num laço
    // destes, a thread parada aparece quase sempre na leitura da memória, que é a primeira instrução dele.
    let target = code(&[
        0x90, 0xF6, 0x01, 0x01, 0x74, 0xFB, 0xB8, 0x07, 0, 0, 0, 0xC3,
    ]);
    type This = extern "thiscall" fn(*const u32) -> u32;
    static THIS: AtomicUsize = AtomicUsize::new(0);
    extern "thiscall" fn this_detour(at: *const u32) -> u32 {
        // SAFETY: trampolim de uma função com esta assinatura.
        let original = unsafe { std::mem::transmute::<usize, This>(THIS.load(SeqCst)) };
        original(at) + 1000
    }
    let mut moved = 0;
    for round in 0..200 {
        FLAG.store(0, SeqCst);
        let started = AtomicBool::new(false);
        // SAFETY: função do teste e desvio de mesma assinatura.
        let mut hook =
            unsafe { InlineHook::new(target, this_detour as *const () as usize) }.unwrap();
        THIS.store(hook.trampoline(), SeqCst);
        std::thread::scope(|s| {
            let started = &started;
            let looping = s.spawn(move || {
                started.store(true, SeqCst);
                // SAFETY: a função do teste.
                let f = unsafe { std::mem::transmute::<usize, This>(target) };
                f(FLAG.as_ptr())
            });
            while !started.load(SeqCst) {
                std::thread::yield_now();
            }
            std::thread::sleep(Duration::from_micros(200));
            // Sem tentar de novo: tem de funcionar com a thread no laço.
            // SAFETY: função do teste.
            unsafe { hook.install() }.unwrap_or_else(|e| panic!("volta {round}: {e}"));
            assert!(!looping.is_finished());
            FLAG.store(1, SeqCst);
            let result = looping.join().unwrap();
            assert!(result == 7 || result == 1007, "volta {round}: {result}");
            moved += u32::from(result == 7);
        });
        // SAFETY: função do teste.
        unsafe { hook.uninstall() }.unwrap();
    }
    println!("{moved} de 200 threads estavam no laço durante a troca");
    assert!(moved > 50);
}

/// Os atalhos de um executável (`jmp` para a função de verdade) e uma função do Windows.
#[test]
fn hooks_a_thunk_and_a_windows_function() {
    detour!(detour, ORIGINAL, 1000);
    let real = code(&ADD_ONE);
    let thunk = code(&[0xE9, 0, 0, 0, 0]);
    let distance = (real as u32).wrapping_sub(thunk as u32 + 5);
    let mut bytes = vec![0xE9];
    bytes.extend(distance.to_le_bytes());
    let mut old = 0;
    // SAFETY: página criada por `code`.
    unsafe {
        VirtualProtect(thunk as *const c_void, 0x1000, PAGE_READWRITE, &mut old);
        std::ptr::copy_nonoverlapping(bytes.as_ptr(), thunk as *mut u8, 5);
        VirtualProtect(thunk as *const c_void, 0x1000, PAGE_EXECUTE_READ, &mut old);
    }
    // SAFETY: função do teste.
    let mut hook = unsafe { InlineHook::new(thunk, detour as *const () as usize) }.unwrap();
    ORIGINAL.store(hook.trampoline(), SeqCst);
    install(&mut hook);
    assert_eq!(function(thunk)(1), 1002);
    assert_eq!(function(real)(1), 2);

    use windows_sys::Win32::System::Threading::Sleep;
    static SLEEP: AtomicUsize = AtomicUsize::new(0);
    static CALLS: AtomicU32 = AtomicU32::new(0);
    extern "system" fn sleep(ms: u32) {
        CALLS.fetch_add(1, SeqCst);
        // SAFETY: trampolim de Sleep.
        let original =
            unsafe { std::mem::transmute::<usize, extern "system" fn(u32)>(SLEEP.load(SeqCst)) };
        original(ms);
    }
    // SAFETY: função do sistema, nunca descarregada.
    let mut hook =
        unsafe { InlineHook::new(Sleep as *const () as usize, sleep as *const () as usize) }
            .unwrap();
    SLEEP.store(hook.trampoline(), SeqCst);
    install(&mut hook);
    // SAFETY: sem requisitos.
    unsafe { Sleep(1) };
    assert!(CALLS.load(SeqCst) >= 1);
}

#[test]
fn vtable_hook_swaps_one_method() {
    detour!(detour, ORIGINAL, 1000);
    let mut table = vec![code(&ADD_ONE); 3].into_boxed_slice();
    let mut object = table.as_mut_ptr();
    // SAFETY: tabela viva com três funções da mesma assinatura.
    let mut hook =
        unsafe { VtableHook::new((&raw mut object).cast(), 1, detour as *const () as usize) }
            .unwrap();
    ORIGINAL.store(hook.original(), SeqCst);
    // SAFETY: idem.
    unsafe { hook.install() }.unwrap();
    // SAFETY: idem.
    let now = unsafe { std::slice::from_raw_parts(object, 3) }.to_vec();
    assert_eq!(now.map_calls(), [2, 1002, 2]);
    // SAFETY: idem.
    unsafe { hook.uninstall() }.unwrap();
    // SAFETY: idem.
    let now = unsafe { std::slice::from_raw_parts(object, 3) }.to_vec();
    assert_eq!(now.map_calls(), [2, 2, 2]);
}

trait MapCalls {
    fn map_calls(&self) -> Vec<u32>;
}

impl MapCalls for Vec<usize> {
    fn map_calls(&self) -> Vec<u32> {
        self.iter().map(|f| function(*f)(1)).collect()
    }
}
