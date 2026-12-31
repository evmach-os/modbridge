//! Ganchos em código de verdade, com outras threads chamando a função durante a troca.
#![cfg(all(windows, target_arch = "x86_64"))]

use std::ffi::c_void;
use std::sync::atomic::{AtomicBool, AtomicU64, AtomicUsize, Ordering::SeqCst};
use std::sync::{Mutex, MutexGuard, PoisonError};
use std::time::{Duration, Instant};

use mb_loader::hooks::{HookError, InlineHook, Reach, VtableHook};
use windows_sys::Win32::System::Memory::{
    MEM_COMMIT, MEM_RESERVE, MEMORY_BASIC_INFORMATION, PAGE_EXECUTE_READ, PAGE_READONLY,
    PAGE_READWRITE, VirtualAlloc, VirtualProtect, VirtualQuery,
};

type F = extern "system" fn(u64) -> u64;

/// Um teste por vez: instalar um gancho para todas as threads do processo, e dois testes juntos param um ao outro. Com 4 núcleos,
/// isso levava 16 minutos.
fn alone() -> MutexGuard<'static, ()> {
    static ONE: Mutex<()> = Mutex::new(());
    ONE.lock().unwrap_or_else(PoisonError::into_inner)
}

/// Põe código de máquina em memória executável, com o resto da página em `int3`.
fn code(bytes: &[u8]) -> usize {
    // SAFETY: memória nova, com espaço para `bytes`; vira só leitura e execução, como a de um módulo.
    unsafe {
        let page = VirtualAlloc(
            std::ptr::null(),
            0x1000,
            MEM_RESERVE | MEM_COMMIT,
            PAGE_READWRITE,
        )
        .cast::<u8>();
        assert!(!page.is_null());
        page.write_bytes(0xCC, 0x1000);
        page.copy_from_nonoverlapping(bytes.as_ptr(), bytes.len());
        let mut old = 0;
        assert_ne!(
            VirtualProtect(page.cast(), 0x1000, PAGE_EXECUTE_READ, &mut old),
            0
        );
        page as usize
    }
}

fn function(address: usize) -> F {
    // SAFETY: todas as funções dos testes têm esta assinatura.
    unsafe { std::mem::transmute::<usize, F>(address) }
}

fn protection(address: usize) -> u32 {
    let mut info = MEMORY_BASIC_INFORMATION::default();
    // SAFETY: consulta com o tamanho certo da estrutura.
    unsafe {
        VirtualQuery(
            address as *const c_void,
            &mut info,
            size_of::<MEMORY_BASIC_INFORMATION>(),
        )
    };
    info.Protect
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

// f(x) = x + 1, com um começo de instruções curtas:
// push rbx ; mov rbx, rcx ; lea rax, [rbx+1] ; pop rbx ; ret
const ADD_ONE: [u8; 10] = [0x53, 0x48, 0x89, 0xCB, 0x48, 0x8D, 0x43, 0x01, 0x5B, 0xC3];

macro_rules! detour {
    ($name:ident, $original:ident, $extra:expr) => {
        static $original: AtomicUsize = AtomicUsize::new(0);
        extern "system" fn $name(x: u64) -> u64 {
            function($original.load(SeqCst))(x) + $extra
        }
    };
}

#[test]
fn installs_calls_the_original_and_restores_everything() {
    let _alone = alone();
    detour!(detour, ORIGINAL, 1000);
    for reach in [Reach::Auto, Reach::Far] {
        // O salto absoluto precisa de 14 bytes: aqui, `int3` depois do `ret`.
        let target = code(&ADD_ONE);
        let before = bytes_at(target, 32);
        // SAFETY: função do teste e desvio de mesma assinatura.
        let mut hook =
            unsafe { InlineHook::with_reach(target, detour as *const () as usize, reach) }.unwrap();
        assert_eq!(bytes_at(target, 32), before, "analisar não altera a função");
        ORIGINAL.store(hook.trampoline(), SeqCst);

        install(&mut hook);
        assert_eq!(function(target)(1), 1002);
        assert_eq!(
            bytes_at(target, 1)[0],
            if reach == Reach::Auto { 0xE9 } else { 0xFF }
        );
        assert_eq!(protection(target), PAGE_EXECUTE_READ);
        assert_eq!(protection(hook.trampoline()), PAGE_EXECUTE_READ);
        if reach == Reach::Auto {
            assert!(hook.trampoline().abs_diff(target) < 0x8000_0000);
        }

        // SAFETY: função do teste.
        unsafe { hook.uninstall() }.unwrap();
        assert_eq!(function(target)(1), 2);
        assert_eq!(bytes_at(target, 32), before);
        assert_eq!(protection(target), PAGE_EXECUTE_READ);
        // O trampolim continua servindo depois de remover.
        assert_eq!(function(hook.trampoline())(1), 2);
    }
}

#[test]
fn dropping_the_hook_removes_it() {
    let _alone = alone();
    detour!(detour, ORIGINAL, 1000);
    let target = code(&ADD_ONE);
    {
        // SAFETY: função do teste e desvio de mesma assinatura.
        let mut hook = unsafe { InlineHook::new(target, detour as *const () as usize) }.unwrap();
        ORIGINAL.store(hook.trampoline(), SeqCst);
        install(&mut hook);
        assert_eq!(function(target)(1), 1002);
    }
    assert_eq!(function(target)(1), 2);
}

#[test]
fn hooks_a_windows_function() {
    let _alone = alone();
    use windows_sys::Win32::System::SystemInformation::GetTickCount64;
    type Tick = extern "system" fn() -> u64;
    static ORIGINAL: AtomicUsize = AtomicUsize::new(0);
    static CALLS: AtomicU64 = AtomicU64::new(0);
    extern "system" fn detour() -> u64 {
        CALLS.fetch_add(1, SeqCst);
        // SAFETY: trampolim de GetTickCount64.
        let original = unsafe { std::mem::transmute::<usize, Tick>(ORIGINAL.load(SeqCst)) };
        original()
    }
    // SAFETY: função do sistema, nunca descarregada, sem parâmetros.
    let mut hook = unsafe {
        InlineHook::new(
            GetTickCount64 as *const () as usize,
            detour as *const () as usize,
        )
    }
    .unwrap();
    ORIGINAL.store(hook.trampoline(), SeqCst);
    install(&mut hook);
    // SAFETY: sem requisitos.
    let now = unsafe { GetTickCount64() };
    assert!(now > 0);
    assert!(CALLS.load(SeqCst) >= 1);
    // SAFETY: função do sistema.
    unsafe { hook.uninstall() }.unwrap();
}

/// O teste do marco L1: 1.000 vezes, com até 8 threads chamando a função sem parar. Um núcleo fica livre para quem instala.
fn thousand_times(reach: Reach, original: &'static AtomicUsize, detour: F) {
    let target = code(&ADD_ONE);
    let before = bytes_at(target, 32);
    // SAFETY: função do teste e desvio de mesma assinatura.
    let first =
        unsafe { InlineHook::with_reach(target, detour as *const () as usize, reach) }.unwrap();
    original.store(first.trampoline(), SeqCst);

    let threads = std::thread::available_parallelism().map_or(3, |n| n.get() as u64 - 1);
    let threads = threads.clamp(2, 8);
    let stop = AtomicBool::new(false);
    let (plain, hooked, wrong) = (AtomicU64::new(0), AtomicU64::new(0), AtomicU64::new(0));
    let start = Instant::now();
    std::thread::scope(|s| {
        for seed in 0..threads {
            let (stop, plain, hooked, wrong) = (&stop, &plain, &hooked, &wrong);
            s.spawn(move || {
                let mut x = seed;
                while !stop.load(SeqCst) {
                    x += 1;
                    let counter = match function(target)(x) - x {
                        1 => plain,
                        1001 => hooked,
                        _ => wrong,
                    };
                    counter.fetch_add(1, SeqCst);
                }
            });
        }
        let mut hook = first;
        for round in 0..1000 {
            // Metade reaproveita o gancho, metade cria outro do zero.
            if round % 2 == 1 {
                // SAFETY: como acima.
                hook =
                    unsafe { InlineHook::with_reach(target, detour as *const () as usize, reach) }
                        .unwrap();
                original.store(hook.trampoline(), SeqCst);
            }
            install(&mut hook);
            assert_eq!(function(target)(5), 1006, "volta {round}");
            // SAFETY: função do teste.
            unsafe { hook.uninstall() }.unwrap_or_else(|e| panic!("volta {round}: {e}"));
            assert_eq!(function(target)(5), 6, "volta {round}");
        }
        stop.store(true, SeqCst);
    });
    let (plain, hooked, wrong) = (plain.into_inner(), hooked.into_inner(), wrong.into_inner());
    println!(
        "{reach:?}: 1000 instalações e 1000 remoções em {:.2?}; {threads} threads: {plain} chamadas diretas, {hooked} \
         desviadas, {wrong} erradas",
        start.elapsed()
    );
    assert_eq!(wrong, 0);
    assert!(plain > 0 && hooked > 0);
    assert_eq!(bytes_at(target, 32), before);
    assert_eq!(protection(target), PAGE_EXECUTE_READ);
}

#[test]
fn thousand_times_with_threads_near() {
    let _alone = alone();
    detour!(detour, ORIGINAL, 1000);
    thousand_times(Reach::Auto, &ORIGINAL, detour);
}

#[test]
fn thousand_times_with_threads_far() {
    let _alone = alone();
    detour!(detour, ORIGINAL, 1000);
    thousand_times(Reach::Far, &ORIGINAL, detour);
}

/// Uma thread presa num laço dentro do trecho trocado tem de ser levada para a cópia, e não só esperada.
#[test]
fn moves_a_thread_that_is_inside_the_replaced_bytes() {
    let _alone = alone();
    detour!(detour, ORIGINAL, 1000);
    static FLAG: AtomicU64 = AtomicU64::new(0);
    // nop ; (laço) mov rax, [rcx] ; test eax, eax ; jz laço ; ret
    let target = code(&[0x90, 0x48, 0x8B, 0x01, 0x85, 0xC0, 0x74, 0xF9, 0xC3]);
    let mut moved = 0;
    for round in 0..200 {
        FLAG.store(0, SeqCst);
        let started = AtomicBool::new(false);
        // SAFETY: função do teste. O salto absoluto cobre o laço inteiro.
        let mut hook =
            unsafe { InlineHook::with_reach(target, detour as *const () as usize, Reach::Far) }
                .unwrap();
        ORIGINAL.store(hook.trampoline(), SeqCst);
        std::thread::scope(|s| {
            let started = &started;
            let looping = s.spawn(move || {
                started.store(true, SeqCst);
                function(target)(FLAG.as_ptr() as u64)
            });
            while !started.load(SeqCst) {
                std::thread::yield_now();
            }
            std::thread::sleep(Duration::from_micros(200));
            // Sem tentar de novo: tem de funcionar com a thread no laço.
            // SAFETY: função do teste.
            unsafe { hook.install() }.unwrap_or_else(|e| panic!("volta {round}: {e}"));
            assert!(!looping.is_finished());
            FLAG.store(7, SeqCst);
            // 7 se entrou antes do gancho; 1007 se ainda não tinha entrado.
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

/// Uma thread que voltaria para o meio do trecho trocado impede a troca, e nada é escrito.
#[test]
fn refuses_while_a_thread_would_return_into_the_replaced_bytes() {
    let _alone = alone();
    detour!(detour, ORIGINAL, 1000);
    static INSIDE: AtomicBool = AtomicBool::new(false);
    static RELEASE: AtomicBool = AtomicBool::new(false);
    extern "system" fn callee(_: u64) -> u64 {
        INSIDE.store(true, SeqCst);
        while !RELEASE.load(SeqCst) {
            std::thread::yield_now();
        }
        7
    }
    // call rcx no começo, para a volta cair no +6 de 14 bytes.
    // sub rsp, 28h ; call rcx ; add rsp, 28h ; nop x4 ; ret
    let target = code(&[
        0x48, 0x83, 0xEC, 0x28, 0xFF, 0xD1, 0x48, 0x83, 0xC4, 0x28, 0x90, 0x90, 0x90, 0x90, 0xC3,
    ]);
    let before = bytes_at(target, 32);
    // SAFETY: função do teste.
    let mut busy =
        unsafe { InlineHook::with_reach(target, detour as *const () as usize, Reach::Far) }
            .unwrap();
    let caller = std::thread::spawn(move || function(target)(callee as *const () as usize as u64));
    while !INSIDE.load(SeqCst) {
        std::thread::yield_now();
    }
    // SAFETY: função do teste.
    assert!(matches!(unsafe { busy.install() }, Err(HookError::Busy(_))));
    assert!(!busy.is_installed());
    assert_eq!(bytes_at(target, 32), before);
    RELEASE.store(true, SeqCst);
    assert_eq!(caller.join().unwrap(), 7);
    // Com a thread fora, instala. E a chamada copiada funciona no trampolim.
    ORIGINAL.store(busy.trampoline(), SeqCst);
    install(&mut busy);
    assert_eq!(function(target)(callee as *const () as usize as u64), 1007);
}

#[test]
fn refused_functions_are_left_untouched() {
    let _alone = alone();
    detour!(detour, ORIGINAL, 0);
    ORIGINAL.store(0, SeqCst);
    let cases: [&[u8]; 3] = [
        // xor eax, eax ; ret ; outra função colada
        &[0x33, 0xC0, 0xC3, 0x48, 0x89, 0x5C, 0x24, 0x08, 0xC3],
        // laço que volta para o +2
        &[0x53, 0x57, 0x89, 0xC1, 0x56, 0xFF, 0xC9, 0x75, 0xF9, 0xC3],
        // byte inválido
        &[0x06, 0x90, 0x90, 0x90, 0x90, 0xC3],
    ];
    for bytes in cases {
        let target = code(bytes);
        let before = bytes_at(target, 0x1000);
        // SAFETY: função do teste; é recusada na análise.
        let hook = unsafe { InlineHook::new(target, detour as *const () as usize) };
        assert!(matches!(hook, Err(HookError::Prologue(_))), "{bytes:02X?}");
        assert_eq!(bytes_at(target, 0x1000), before);
    }
    // Dado, não código.
    let data = Box::new([0u8; 64]);
    // SAFETY: recusado antes de qualquer leitura.
    let hook = unsafe { InlineHook::new(data.as_ptr() as usize, detour as *const () as usize) };
    assert_eq!(hook.unwrap_err(), HookError::NotCode);
}

/// Um programa que guardou o começo da função antes de nós o devolve ao sair, e com isso apaga o nosso.
#[test]
fn a_hook_erased_by_others_can_be_put_back() {
    let _alone = alone();
    detour!(detour, ORIGINAL, 1000);
    let target = code(&ADD_ONE);
    let before = bytes_at(target, 16);
    // SAFETY: função do teste e desvio de mesma assinatura.
    let mut hook = unsafe { InlineHook::new(target, detour as *const () as usize) }.unwrap();
    ORIGINAL.store(hook.trampoline(), SeqCst);
    install(&mut hook);
    let write = |bytes: &[u8]| {
        let (page, mut old) = (target as *mut c_void, 0);
        // SAFETY: página do teste, que ninguém executa agora.
        unsafe {
            VirtualProtect(page, 0x1000, PAGE_READWRITE, &mut old);
            page.cast::<u8>()
                .copy_from_nonoverlapping(bytes.as_ptr(), bytes.len());
            VirtualProtect(page, 0x1000, PAGE_EXECUTE_READ, &mut old);
        }
    };
    write(&before);
    assert_eq!(function(target)(1), 2);
    install(&mut hook);
    assert_eq!(function(target)(1), 1002);
    // Já no lugar, ou com o de outro por cima, nada muda.
    let ours = bytes_at(target, 16);
    install(&mut hook);
    assert_eq!(bytes_at(target, 16), ours);
    let theirs = [&[0xB8, 7, 0, 0, 0, 0xC3], &ours[6..]].concat();
    write(&theirs);
    install(&mut hook);
    assert_eq!(bytes_at(target, 16), theirs);
    write(&ours);
}

#[test]
fn hooks_of_others_are_respected() {
    let _alone = alone();
    detour!(first, FIRST, 100);
    detour!(second, SECOND, 1000);
    let target = code(&ADD_ONE);
    // SAFETY: função do teste, nos dois casos.
    let mut ours = unsafe { InlineHook::new(target, first as *const () as usize) }.unwrap();
    FIRST.store(ours.trampoline(), SeqCst);
    install(&mut ours);
    // Outro gancho por cima do nosso: os dois valem.
    // SAFETY: idem.
    let mut theirs = unsafe { InlineHook::new(target, second as *const () as usize) }.unwrap();
    SECOND.store(theirs.trampoline(), SeqCst);
    install(&mut theirs);
    assert_eq!(function(target)(1), 1102);
    // Remover o de baixo apagaria o de cima: recusa.
    // SAFETY: idem.
    assert_eq!(unsafe { ours.uninstall() }, Err(HookError::Changed));
    assert!(ours.is_installed());
    assert_eq!(function(target)(1), 1102);
    // Na ordem certa, sai.
    // SAFETY: idem.
    unsafe { theirs.uninstall() }.unwrap();
    // SAFETY: idem.
    unsafe { ours.uninstall() }.unwrap();
    assert_eq!(function(target)(1), 2);
}

#[test]
fn vtable_hook_thousand_times() {
    let _alone = alone();
    detour!(detour, ORIGINAL, 1000);
    // Tabela só de leitura, como a de uma classe C++.
    let method = code(&ADD_ONE);
    // SAFETY: memória nova, do tamanho de uma página.
    let table = unsafe {
        let table = VirtualAlloc(
            std::ptr::null(),
            0x1000,
            MEM_RESERVE | MEM_COMMIT,
            PAGE_READWRITE,
        )
        .cast::<usize>();
        for i in 0..8 {
            table.add(i).write(method);
        }
        let mut old = 0;
        VirtualProtect(table.cast(), 0x1000, PAGE_READONLY, &mut old);
        table
    };
    let mut object = table;
    let object = (&raw mut object).cast::<c_void>();
    let address = table as usize;
    // SAFETY: tabela do teste, nunca liberada.
    let slot = |i: usize| function(unsafe { (address as *const usize).add(i).read_volatile() });

    // SAFETY: idem.
    let mut hook = unsafe { VtableHook::new(object, 3, detour as *const () as usize) }.unwrap();
    ORIGINAL.store(hook.original(), SeqCst);
    let stop = AtomicBool::new(false);
    std::thread::scope(|s| {
        for _ in 0..4 {
            s.spawn(|| {
                while !stop.load(SeqCst) {
                    let r = slot(3)(1);
                    assert!(r == 2 || r == 1002);
                }
            });
        }
        for _ in 0..1000 {
            // SAFETY: idem.
            unsafe { hook.install() }.unwrap();
            assert_eq!(slot(3)(1), 1002);
            assert_eq!(slot(2)(1), 2);
            // SAFETY: idem.
            unsafe { hook.uninstall() }.unwrap();
            assert_eq!(slot(3)(1), 2);
        }
        stop.store(true, SeqCst);
    });
    assert_eq!(protection(table as usize), PAGE_READONLY);
}
