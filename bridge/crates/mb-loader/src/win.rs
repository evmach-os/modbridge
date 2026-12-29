//! Memória e threads do processo, para os ganchos (Windows x86-64 e x86).
//!
//! Regra desta parte: enquanto houver threads suspensas ([`Frozen`]), nada pode alocar, travar mutex, gravar log ou
//! carregar DLL. Uma thread suspensa pode estar segurando a trava do alocador.

use std::ffi::c_void;
use std::ptr;

use windows_sys::Win32::Foundation::{
    CloseHandle, ERROR_ACCESS_DENIED, GetLastError, HANDLE, NTSTATUS, STATUS_NO_MORE_ENTRIES,
    WAIT_OBJECT_0,
};
use windows_sys::Win32::System::Diagnostics::Debug::{
    CONTEXT, FlushInstructionCache, GetThreadContext, SetThreadContext,
};
use windows_sys::Win32::System::Memory::{
    MEM_COMMIT, MEM_RELEASE, MEM_RESERVE, MEMORY_BASIC_INFORMATION, PAGE_EXECUTE,
    PAGE_EXECUTE_READ, PAGE_EXECUTE_READWRITE, PAGE_EXECUTE_WRITECOPY, PAGE_GUARD, PAGE_READWRITE,
    VirtualAlloc, VirtualFree, VirtualProtect, VirtualQuery,
};
use windows_sys::Win32::System::Threading::{
    GetCurrentProcess, GetCurrentThreadId, GetThreadId, ResumeThread, SuspendThread,
    THREAD_GET_CONTEXT, THREAD_QUERY_LIMITED_INFORMATION, THREAD_SET_CONTEXT,
    THREAD_SUSPEND_RESUME, WaitForSingleObject,
};
#[cfg(target_arch = "x86_64")]
use windows_sys::Win32::{Foundation::LocalFree, System::Threading::GetThreadDescription};

pub const PAGE: usize = 0x1000;
/// Um ponteiro, e cada lugar da pilha.
const WORD: usize = size_of::<usize>();
/// O que muda entre 32 e 64 bits.
#[cfg(target_arch = "x86_64")]
mod bits {
    use windows_sys::Win32::System::Diagnostics::Debug::{CONTEXT, CONTEXT_CONTROL_AMD64};

    pub const CONTROL: u32 = CONTEXT_CONTROL_AMD64;

    pub fn place(c: &CONTEXT) -> usize {
        c.Rip as usize
    }

    pub fn set_place(c: &mut CONTEXT, to: usize) {
        c.Rip = to as u64;
    }

    pub fn stack(c: &CONTEXT) -> usize {
        c.Rsp as usize
    }
}
#[cfg(target_arch = "x86")]
mod bits {
    use windows_sys::Win32::System::Diagnostics::Debug::{CONTEXT, CONTEXT_CONTROL_X86};

    pub const CONTROL: u32 = CONTEXT_CONTROL_X86;

    pub fn place(c: &CONTEXT) -> usize {
        c.Eip as usize
    }

    pub fn set_place(c: &mut CONTEXT, to: usize) {
        c.Eip = to as u32;
    }

    pub fn stack(c: &CONTEXT) -> usize {
        c.Esp as usize
    }
}

#[cfg(target_arch = "x86_64")]
pub use near::{alloc_near, function_len};

/// Em 32 bits todo endereço está ao alcance de um salto curto.
#[cfg(target_arch = "x86")]
pub fn alloc_near(_target: usize) -> Option<usize> {
    alloc(0)
}

/// Em 32 bits o Windows não guarda o tamanho das funções.
#[cfg(target_arch = "x86")]
pub fn function_len(_address: usize) -> Option<usize> {
    None
}

/// Direito `SYNCHRONIZE`, para esperar pelo fim da thread.
const SYNCHRONIZE: u32 = 0x0010_0000;
/// Limite de threads; a lista é reservada antes de suspender a primeira.
const MAX_THREADS: usize = 8192;

// Em 32 bits o nome iria com enfeite (`_NtGetNextThread@24`), que o `ntdll` não tem.
#[cfg_attr(
    target_arch = "x86",
    link(name = "ntdll", kind = "raw-dylib", import_name_type = "undecorated")
)]
#[cfg_attr(not(target_arch = "x86"), link(name = "ntdll", kind = "raw-dylib"))]
unsafe extern "system" {
    /// Percorre as threads do processo sem alocar. Não documentada, mas estável desde o Windows Vista. A alternativa
    /// documentada (Toolhelp) lista o sistema inteiro e perde threads criadas durante a listagem.
    fn NtGetNextThread(
        process: HANDLE,
        previous: HANDLE,
        access: u32,
        attributes: u32,
        flags: u32,
        next: *mut HANDLE,
    ) -> NTSTATUS;
}

fn last_error() -> u32 {
    // SAFETY: só lê o último erro da thread atual.
    unsafe { GetLastError() }
}

fn query(address: usize) -> Option<MEMORY_BASIC_INFORMATION> {
    let mut info = MEMORY_BASIC_INFORMATION::default();
    // SAFETY: `info` tem o tamanho informado; o endereço só é consultado, nunca lido.
    let n = unsafe {
        VirtualQuery(
            address as *const c_void,
            &mut info,
            size_of::<MEMORY_BASIC_INFORMATION>(),
        )
    };
    (n != 0).then_some(info)
}

/// Bytes executáveis e legíveis a partir de `address`, até `max`. `None` se não for código.
pub fn executable_len(address: usize, max: usize) -> Option<usize> {
    let mut end = address;
    while end - address < max {
        let Some(info) = query(end) else { break };
        let readable = PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY;
        if info.State != MEM_COMMIT
            || info.Protect & readable == 0
            || info.Protect & PAGE_GUARD != 0
        {
            break;
        }
        end = info.BaseAddress as usize + info.RegionSize;
    }
    (end > address).then(|| (end - address).min(max))
}

#[cfg(target_arch = "x86_64")]
mod near {
    use std::ffi::c_void;
    use std::ptr;

    use windows_sys::Win32::Foundation::HANDLE;
    use windows_sys::Win32::System::Diagnostics::Debug::RtlLookupFunctionEntry;
    use windows_sys::Win32::System::LibraryLoader::{GetModuleHandleA, GetProcAddress};
    use windows_sys::Win32::System::Memory::{
        MEM_ADDRESS_REQUIREMENTS, MEM_COMMIT, MEM_EXTENDED_PARAMETER, MEM_FREE, MEM_RESERVE,
        MemExtendedParameterAddressRequirements, PAGE_READWRITE,
    };
    use windows_sys::Win32::System::SystemInformation::{GetSystemInfo, SYSTEM_INFO};
    use windows_sys::Win32::System::Threading::GetCurrentProcess;

    use super::{PAGE, alloc, query};

    /// O Windows só reserva memória em endereços múltiplos de 64 KB.
    pub(super) const GRANULARITY: usize = 0x1_0000;
    /// ±2 GB, com folga para o tamanho do trampolim e para dados do outro lado da função.
    pub(super) const NEAR: usize = 0x7000_0000;

    /// Tamanho da função a partir de `address`, pela tabela `.pdata` do módulo. Funções folha não têm registro.
    pub fn function_len(address: usize) -> Option<usize> {
        let mut base = 0usize;
        // SAFETY: consulta só de leitura das tabelas de exceção; `base` é um destino válido.
        let entry = unsafe {
            RtlLookupFunctionEntry(address as _, (&raw mut base).cast(), ptr::null_mut())
        };
        if entry.is_null() {
            return None;
        }
        // SAFETY: entrada devolvida pelo sistema, válida enquanto o módulo estiver carregado.
        let end = base + unsafe { (*entry).EndAddress } as usize;
        end.checked_sub(address)
    }

    /// Reserva uma página de leitura e escrita a menos de 2 GB de `target`.
    pub fn alloc_near(target: usize) -> Option<usize> {
        let mut system = SYSTEM_INFO::default();
        // SAFETY: preenche a estrutura passada.
        unsafe { GetSystemInfo(&mut system) };
        let lowest = (system.lpMinimumApplicationAddress as usize).max(target.saturating_sub(NEAR));
        let highest =
            (system.lpMaximumApplicationAddress as usize).min(target.saturating_add(NEAR));

        if let Some(page) = alloc_between(lowest, highest) {
            return Some(page);
        }
        // Para baixo: costuma haver espaço livre logo antes do módulo.
        let mut top = target;
        while top > lowest {
            let Some(info) = query(top - 1) else { break };
            let base = info.BaseAddress as usize;
            if info.State == MEM_FREE {
                let mut at = (top - 1) & !(GRANULARITY - 1);
                while at >= base.max(lowest) {
                    if let Some(page) = alloc(at) {
                        return Some(page);
                    }
                    at -= GRANULARITY;
                }
            }
            top = base;
        }
        // Para cima.
        let mut bottom = target;
        while bottom < highest {
            let Some(info) = query(bottom) else { break };
            let end = info.BaseAddress as usize + info.RegionSize;
            if info.State == MEM_FREE {
                let mut at = (info.BaseAddress as usize).next_multiple_of(GRANULARITY);
                while at + PAGE <= end.min(highest) {
                    if let Some(page) = alloc(at) {
                        return Some(page);
                    }
                    at += GRANULARITY;
                }
            }
            bottom = end;
        }
        None
    }

    /// O próprio Windows acha o lugar, de uma vez. Num jogo grande, tentar endereço por endereço leva segundos, e um gancho
    /// que precisa vir antes de algo chega tarde. `None` também no Windows que não tem a função (antes do 10, versão 1803).
    pub(super) fn alloc_between(lowest: usize, highest: usize) -> Option<usize> {
        type VirtualAlloc2 = unsafe extern "system" fn(
            HANDLE,
            *const c_void,
            usize,
            u32,
            u32,
            *mut MEM_EXTENDED_PARAMETER,
            u32,
        ) -> *mut c_void;
        // SAFETY: `kernelbase` está em todo processo; nomes terminados em zero.
        let function = unsafe {
            let module = GetModuleHandleA(c"kernelbase.dll".as_ptr().cast());
            GetProcAddress(module, c"VirtualAlloc2".as_ptr().cast())?
        };
        // SAFETY: a assinatura é a documentada.
        let function = unsafe {
            std::mem::transmute::<unsafe extern "system" fn() -> isize, VirtualAlloc2>(function)
        };
        let mut limits = MEM_ADDRESS_REQUIREMENTS {
            LowestStartingAddress: lowest.next_multiple_of(GRANULARITY) as *mut c_void,
            // O último byte permitido: fim de uma página.
            HighestEndingAddress: ((highest & !(GRANULARITY - 1)) - 1) as *mut c_void,
            Alignment: 0,
        };
        let mut parameter = MEM_EXTENDED_PARAMETER::default();
        parameter.Anonymous1._bitfield = MemExtendedParameterAddressRequirements as u64;
        parameter.Anonymous2.Pointer = (&raw mut limits).cast();
        // SAFETY: reserva memória nova; as estruturas vivem até o fim da chamada.
        let page = unsafe {
            function(
                GetCurrentProcess(),
                ptr::null(),
                PAGE,
                MEM_RESERVE | MEM_COMMIT,
                PAGE_READWRITE,
                &mut parameter,
                1,
            )
        };
        (!page.is_null()).then_some(page as usize)
    }
}

/// Reserva uma página de leitura e escrita em `address` (0 = onde houver espaço).
pub fn alloc(address: usize) -> Option<usize> {
    // SAFETY: reserva memória nova; falha com nulo se o endereço estiver ocupado.
    let page = unsafe {
        VirtualAlloc(
            address as *const c_void,
            PAGE,
            MEM_RESERVE | MEM_COMMIT,
            PAGE_READWRITE,
        )
    };
    (!page.is_null()).then_some(page as usize)
}

/// Devolve uma página de [`alloc`].
///
/// # Safety
/// Nenhuma thread pode estar usando a página, nem vir a usar.
pub unsafe fn free(page: usize) {
    // SAFETY: garantido por quem chama.
    unsafe { VirtualFree(page as *mut c_void, 0, MEM_RELEASE) };
}

/// Grava o código na página nova e a troca de escrita para execução (nunca as duas ao mesmo tempo).
///
/// # Safety
/// `page` veio de [`alloc`], ainda não é usada por ninguém e `code` cabe nela.
pub unsafe fn seal_code(page: usize, code: &[u8]) -> Result<(), u32> {
    debug_assert!(code.len() <= PAGE);
    let mut old = 0;
    // SAFETY: página exclusiva, com espaço para `code`.
    unsafe {
        ptr::copy_nonoverlapping(code.as_ptr(), page as *mut u8, code.len());
        if VirtualProtect(page as *const c_void, PAGE, PAGE_EXECUTE_READ, &mut old) == 0 {
            return Err(last_error());
        }
        FlushInstructionCache(GetCurrentProcess(), page as *const c_void, code.len());
    }
    Ok(())
}

/// Troca bytes em memória protegida e devolve a proteção original de cada página. Não aloca.
///
/// # Safety
/// `address..address + bytes.len()` pertence a um módulo carregado, cabe em duas páginas e, se for código, as outras
/// threads estão suspensas.
pub unsafe fn write_protected(address: usize, bytes: &[u8]) -> Result<(), u32> {
    let first = address & !(PAGE - 1);
    let last = (address + bytes.len() - 1) & !(PAGE - 1);
    let pages = [first, last];
    let count = if first == last { 1 } else { 2 };
    debug_assert!(last - first <= PAGE);

    let mut old = [0u32; 2];
    let mut opened = 0;
    let mut error = None;
    for (&page, old) in pages[..count].iter().zip(&mut old) {
        // Página de código continua executável durante a troca: esta própria função pode estar nela.
        let executable = query(page).is_some_and(|i| {
            i.Protect
                & (PAGE_EXECUTE
                    | PAGE_EXECUTE_READ
                    | PAGE_EXECUTE_READWRITE
                    | PAGE_EXECUTE_WRITECOPY)
                != 0
        });
        let wanted = if executable {
            PAGE_EXECUTE_READWRITE
        } else {
            PAGE_READWRITE
        };
        // SAFETY: página de um módulo carregado (contrato da função).
        if unsafe { VirtualProtect(page as *const c_void, PAGE, wanted, old) } == 0 {
            error = Some(last_error());
            break;
        }
        opened += 1;
    }
    if error.is_none() {
        if bytes.len() == WORD && address.is_multiple_of(WORD) {
            let mut value = [0; WORD];
            value.copy_from_slice(bytes);
            // SAFETY: endereço alinhado e com escrita liberada. Atômico: outras threads leem a tabela virtual.
            unsafe { std::sync::atomic::AtomicUsize::from_ptr(address as *mut usize) }.store(
                usize::from_ne_bytes(value),
                std::sync::atomic::Ordering::SeqCst,
            );
        } else {
            // SAFETY: escrita liberada acima; origem e destino não se cruzam.
            unsafe { ptr::copy_nonoverlapping(bytes.as_ptr(), address as *mut u8, bytes.len()) };
        }
    }
    for (&page, &old) in pages[..opened].iter().zip(&old) {
        let mut ignored = 0;
        // SAFETY: devolve a proteção que a página tinha. Se falhar não há o que fazer: os bytes já estão certos.
        unsafe { VirtualProtect(page as *const c_void, PAGE, old, &mut ignored) };
    }
    // SAFETY: só descarta instruções em cache do trecho.
    unsafe { FlushInstructionCache(GetCurrentProcess(), address as *const c_void, bytes.len()) };
    error.map_or(Ok(()), Err)
}

/// `CONTEXT` no alinhamento que o Windows exige (o tipo do `windows-sys` não o declara).
#[repr(C, align(16))]
struct AlignedContext(CONTEXT);

struct Suspended {
    handle: HANDLE,
    suspended: bool,
}

/// Por que não deu para suspender ou ajustar as threads.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum FreezeError {
    /// Erro do Windows.
    Os(u32),
    /// Mais threads do que a lista comporta.
    TooMany,
    /// Uma thread está num ponto em que a troca não é segura. Vale tentar de novo.
    Busy(u32),
}

/// Todas as outras threads do processo suspensas; voltam a rodar no `drop`.
pub struct Frozen {
    threads: Vec<Suspended>,
}

impl Frozen {
    /// Suspende as outras threads. Threads novas entram no fim da lista do Windows, então uma passada basta: quem
    /// poderia criá-las já está suspenso quando a passada termina.
    pub fn new() -> Result<Self, FreezeError> {
        let mut this = Self {
            threads: Vec::with_capacity(MAX_THREADS),
        };
        // SAFETY: consulta da thread atual.
        let current = unsafe { GetCurrentThreadId() };
        let access = THREAD_SUSPEND_RESUME
            | THREAD_GET_CONTEXT
            | THREAD_SET_CONTEXT
            | THREAD_QUERY_LIMITED_INFORMATION
            | SYNCHRONIZE;
        let mut previous: HANDLE = ptr::null_mut();
        loop {
            let mut handle: HANDLE = ptr::null_mut();
            // SAFETY: `previous` é nulo ou um handle ainda aberto; `handle` é um destino válido.
            let status = unsafe {
                NtGetNextThread(GetCurrentProcess(), previous, access, 0, 0, &mut handle)
            };
            if status == STATUS_NO_MORE_ENTRIES {
                return Ok(this);
            }
            if status < 0 {
                return Err(FreezeError::Os(status as u32));
            }
            previous = handle;
            if this.threads.len() == this.threads.capacity() {
                // SAFETY: handle recém-aberto, fora da lista.
                unsafe { CloseHandle(handle) };
                return Err(FreezeError::TooMany);
            }
            // Não realoca: a capacidade foi conferida acima.
            this.threads.push(Suspended {
                handle,
                suspended: false,
            });
            // SAFETY: handle válido.
            if unsafe { GetThreadId(handle) } == current {
                continue;
            }
            // SAFETY: handle válido com direito de suspender.
            if unsafe { SuspendThread(handle) } == u32::MAX {
                let error = last_error();
                // Acesso negado com o handle já aberto = a thread está terminando.
                if error == ERROR_ACCESS_DENIED || has_exited(handle) {
                    continue;
                }
                return Err(FreezeError::Os(error));
            }
            if let Some(last) = this.threads.last_mut() {
                last.suspended = true;
            }
            // `SuspendThread` só pede; ler o contexto espera a thread parar de verdade.
            if let Err(error) = context(handle)
                && !has_exited(handle)
            {
                return Err(FreezeError::Os(error));
            }
        }
    }

    /// Prepara as threads para a troca de `target..target + patched`: quem estiver no meio do trecho segue na posição
    /// equivalente da cópia, e quem fosse voltar para o meio dele impede a troca.
    ///
    /// Confere todas antes de mover a primeira. Mover já é seguro por si: a cópia faz o mesmo que o original.
    pub fn move_out(
        &self,
        target: usize,
        patched: usize,
        copy: usize,
        map: &[(usize, usize)],
        inner_returns: &[usize],
    ) -> Result<(), FreezeError> {
        let destination = |rip: usize| -> Option<Option<usize>> {
            // Exatamente no início não precisa: a thread executa o salto novo.
            if rip <= target || rip >= target + patched {
                return None;
            }
            Some(
                map.iter()
                    .find(|(old, _)| *old == rip - target)
                    .map(|(_, new)| copy + new),
            )
        };
        for thread in self.threads.iter().filter(|t| t.suspended) {
            let Ok(ctx) = context(thread.handle) else {
                continue;
            };
            let busy = matches!(destination(bits::place(&ctx.0)), Some(None))
                || (!inner_returns.is_empty()
                    && stack_returns_to(bits::stack(&ctx.0), target, inner_returns));
            if busy {
                // SAFETY: handle válido.
                return Err(FreezeError::Busy(unsafe { GetThreadId(thread.handle) }));
            }
        }
        // A própria thread também pode ter vindo de dentro da função.
        let here = 0usize;
        if !inner_returns.is_empty()
            && stack_returns_to(
                (&raw const here) as usize & !(WORD - 1),
                target,
                inner_returns,
            )
        {
            // SAFETY: consulta da thread atual.
            return Err(FreezeError::Busy(unsafe { GetCurrentThreadId() }));
        }
        for thread in self.threads.iter().filter(|t| t.suspended) {
            let Ok(mut ctx) = context(thread.handle) else {
                continue;
            };
            if let Some(Some(new)) = destination(bits::place(&ctx.0)) {
                bits::set_place(&mut ctx.0, new);
                // SAFETY: contexto completo lido desta mesma thread suspensa, só com o RIP trocado por código igual.
                if unsafe { SetThreadContext(thread.handle, &ctx.0) } == 0 {
                    return Err(FreezeError::Os(last_error()));
                }
            }
        }
        Ok(())
    }
}

impl Drop for Frozen {
    fn drop(&mut self) {
        for thread in &self.threads {
            if thread.suspended {
                // SAFETY: suspensa por nós uma única vez.
                unsafe { ResumeThread(thread.handle) };
            }
        }
        // Só depois de todas voltarem.
        for thread in &self.threads {
            // SAFETY: handle nosso, fechado uma única vez.
            unsafe { CloseHandle(thread.handle) };
        }
    }
}

fn has_exited(thread: HANDLE) -> bool {
    // SAFETY: handle válido com SYNCHRONIZE; espera de 0 ms.
    unsafe { WaitForSingleObject(thread, 0) == WAIT_OBJECT_0 }
}

fn context(thread: HANDLE) -> Result<AlignedContext, u32> {
    let mut ctx = AlignedContext(CONTEXT::default());
    ctx.0.ContextFlags = bits::CONTROL;
    // SAFETY: handle válido com direito de leitura; estrutura alinhada em 16.
    if unsafe { GetThreadContext(thread, &mut ctx.0) } == 0 {
        return Err(last_error());
    }
    Ok(ctx)
}

/// Uma thread, vista parada.
#[cfg(target_arch = "x86_64")]
pub struct Stopped {
    pub id: u32,
    pub name: String,
    pub place: usize,
    /// Do topo para a base.
    pub stack: Vec<usize>,
}

/// Onde estão as outras threads e o começo da pilha de cada uma, até `max` bytes. Suspende uma por vez, só pelo tempo de copiar.
#[cfg(target_arch = "x86_64")]
pub fn stopped(max: usize) -> Vec<Stopped> {
    // SAFETY: consulta da thread atual.
    let current = unsafe { GetCurrentThreadId() };
    let access = THREAD_SUSPEND_RESUME | THREAD_GET_CONTEXT | THREAD_QUERY_LIMITED_INFORMATION;
    let mut out = Vec::new();
    let mut previous: HANDLE = ptr::null_mut();
    let mut buffer = vec![0usize; max / WORD];
    for _ in 0..MAX_THREADS {
        let mut handle: HANDLE = ptr::null_mut();
        // SAFETY: `previous` é nulo ou um handle ainda aberto; `handle` é um destino válido.
        let status =
            unsafe { NtGetNextThread(GetCurrentProcess(), previous, access, 0, 0, &mut handle) };
        if !previous.is_null() {
            // SAFETY: aberto por nós, e já usado.
            unsafe { CloseHandle(previous) };
        }
        previous = handle;
        if status < 0 || status == STATUS_NO_MORE_ENTRIES {
            break;
        }
        // SAFETY: handle válido.
        let id = unsafe { GetThreadId(handle) };
        if id == current {
            continue;
        }
        // SAFETY: handle válido com direito de suspender.
        if unsafe { SuspendThread(handle) } == u32::MAX {
            continue;
        }
        // Daqui até soltar, nada aloca nem trava.
        let seen = context(handle).map(|c| (bits::place(&c.0), bits::stack(&c.0)));
        let words = seen.map_or(0, |(_, at)| copy_stack(at, &mut buffer));
        // SAFETY: suspensa por nós, uma vez.
        unsafe { ResumeThread(handle) };
        if let Ok((place, _)) = seen {
            out.push(Stopped {
                id,
                name: name_of(handle),
                place,
                stack: buffer[..words].to_vec(),
            });
        }
    }
    out
}

/// Quantas palavras copiou, a partir do topo.
#[cfg(target_arch = "x86_64")]
fn copy_stack(at: usize, to: &mut [usize]) -> usize {
    let Some(info) = query(at) else { return 0 };
    if info.State != MEM_COMMIT || info.Protect & PAGE_READWRITE == 0 || !at.is_multiple_of(WORD) {
        return 0;
    }
    let words = ((info.BaseAddress as usize + info.RegionSize - at) / WORD).min(to.len());
    // SAFETY: páginas de pilha com leitura, da thread suspensa, e não passa do fim da região.
    unsafe { ptr::copy_nonoverlapping(at as *const usize, to.as_mut_ptr(), words) };
    words
}

#[cfg(target_arch = "x86_64")]
fn name_of(thread: HANDLE) -> String {
    let mut text: *mut u16 = ptr::null_mut();
    // SAFETY: handle válido; o texto devolvido é nosso, terminado em zero, e solto com `LocalFree`.
    unsafe {
        if GetThreadDescription(thread, &mut text) < 0 || text.is_null() {
            return String::new();
        }
        let len = (0..256).take_while(|i| *text.add(*i) != 0).count();
        let name = String::from_utf16_lossy(std::slice::from_raw_parts(text, len));
        LocalFree(text.cast());
        name
    }
}

/// O módulo que tem este endereço, e a distância do começo dele.
#[cfg(target_arch = "x86_64")]
pub fn module_of(address: usize) -> Option<(String, usize)> {
    use windows_sys::Win32::System::LibraryLoader::{
        GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS, GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
        GetModuleFileNameW, GetModuleHandleExW,
    };
    const HOW: u32 =
        GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT;
    let mut module = ptr::null_mut();
    let mut path = [0u16; 512];
    // SAFETY: o endereço só é consultado; destinos válidos, com o tamanho informado.
    let len = unsafe {
        if GetModuleHandleExW(HOW, address as *const u16, &mut module) == 0 {
            return None;
        }
        GetModuleFileNameW(module, path.as_mut_ptr(), path.len() as u32) as usize
    };
    let path = String::from_utf16_lossy(&path[..len.min(path.len())]);
    let name = path.rsplit('\\').next().unwrap_or_default().to_string();
    Some((name, address - module as usize))
}

/// A pilha, de `rsp` até a base, guarda um retorno para `target + offset`?
///
/// Procura o valor em toda a pilha, sem desmontar os quadros: pode acusar à toa, nunca deixar passar.
fn stack_returns_to(rsp: usize, target: usize, offsets: &[usize]) -> bool {
    let Some(info) = query(rsp) else { return false };
    if info.State != MEM_COMMIT
        || info.Protect & PAGE_READWRITE == 0
        || info.Protect & PAGE_GUARD != 0
    {
        return false;
    }
    let end = info.BaseAddress as usize + info.RegionSize;
    let mut at = rsp.next_multiple_of(WORD);
    while at + WORD <= end {
        // SAFETY: dentro da região legível confirmada acima; a dona da pilha está suspensa (ou é esta thread).
        let value = unsafe { ptr::read_volatile(at as *const usize) };
        if offsets.iter().any(|&o| value == target + o) {
            return true;
        }
        at += WORD;
    }
    false
}

#[cfg(all(test, target_arch = "x86_64"))]
mod tests {
    use super::near::*;

    #[test]
    fn a_pagina_perto_sai_de_uma_vez_e_ao_alcance() {
        let target = alloc_near as *const () as usize;
        for _ in 0..50 {
            let page = alloc_between(target - NEAR, target + NEAR).expect("sem VirtualAlloc2");
            assert!(page.abs_diff(target) <= NEAR);
        }
        // Sem lugar na faixa, a busca antiga ainda decide.
        assert_eq!(alloc_between(0, GRANULARITY), None);
    }
}
