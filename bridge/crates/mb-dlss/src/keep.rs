//! O que o jogo deixou ligado na lista de comandos, para devolver depois do DLSS.
//!
//! O DLSS troca os descritores e o programa de cálculo da lista, e o Direct3D 12 não deixa perguntar quais eram. Um jogo que continua
//! a desenhar na mesma lista usaria os do DLSS: some ou aparece o que não devia. Por isso cada troca do jogo é anotada aqui, em
//! todas as listas, desde que o DLSS é pedido. É a mesma lista de coisas que o Streamline devolve (`restorePipeline`).

use std::cell::Cell;
use std::ffi::c_void;
use std::mem::offset_of;
use std::sync::atomic::{AtomicUsize, Ordering::*};
use std::sync::{Mutex, MutexGuard, PoisonError};

use mb_loader::hooks::VtableHook;
use windows::Win32::Graphics::Direct3D12::{
    ID3D12GraphicsCommandList, ID3D12GraphicsCommandList_Vtbl as List, ID3D12GraphicsCommandList4,
    ID3D12GraphicsCommandList4_Vtbl as List4,
};
use windows::core::Interface;

const HEAPS: usize = 2;
/// Uma assinatura tem no máximo 64 palavras.
const WORDS: usize = 64;
const SHARDS: usize = 64;
const COUNT: usize = 12;

// As constantes ficam no lugar: isto roda a cada chamada do jogo, e não pode pedir memória.
#[allow(clippy::large_enum_variant)]
#[derive(Clone, Copy, PartialEq, Debug)]
enum Argument {
    /// Tabela, constantes, leitura ou escrita: a posição da função em [`SLOTS`] e o endereço.
    Address(usize, u64),
    Words([u32; WORDS], u64),
}

#[derive(Clone, Default, PartialEq, Debug)]
struct State {
    heaps: [usize; HEAPS],
    heap_count: u32,
    signature: usize,
    arguments: Vec<(u32, Argument)>,
    pipeline: usize,
    /// O programa de traçado de raios, que ocupa o lugar do outro.
    rays: usize,
}

impl State {
    fn sign(&mut self, signature: usize) {
        // A mesma assinatura de novo não apaga os argumentos.
        if self.signature != signature {
            self.signature = signature;
            self.arguments.clear();
        }
    }

    fn at(&mut self, index: u32) -> &mut Argument {
        let i = (self.arguments.iter())
            .position(|(i, _)| *i == index)
            .unwrap_or_else(|| {
                self.arguments.push((index, Argument::Address(TABLE, 0)));
                self.arguments.len() - 1
            });
        &mut self.arguments[i].1
    }

    fn write(&mut self, index: u32, offset: u32, values: &[u32]) {
        let argument = self.at(index);
        if !matches!(argument, Argument::Words(..)) {
            *argument = Argument::Words([0; WORDS], 0);
        }
        if let Argument::Words(words, set) = argument {
            for (i, v) in values.iter().enumerate() {
                let i = offset as usize + i;
                if i < WORDS {
                    words[i] = *v;
                    *set |= 1 << i;
                }
            }
        }
    }
}

type Shard = Mutex<Vec<(usize, State)>>;
static LISTS: [Shard; SHARDS] = [const { Mutex::new(Vec::new()) }; SHARDS];
static ORIGINALS: [AtomicUsize; COUNT] = [const { AtomicUsize::new(0) }; COUNT];
/// A tabela de funções enganchada.
static TABLE_OF: AtomicUsize = AtomicUsize::new(0);
static HOOKS: Mutex<Vec<VtableHook>> = Mutex::new(Vec::new());

thread_local! {
    /// As trocas de agora são do DLSS ou da devolução.
    static OURS: Cell<bool> = const { Cell::new(false) };
}

fn shard(list: usize) -> MutexGuard<'static, Vec<(usize, State)>> {
    // Os objetos ficam alinhados: os bits de baixo são iguais em todos.
    LISTS[(list >> 6 ^ list >> 12) % SHARDS]
        .lock()
        .unwrap_or_else(PoisonError::into_inner)
}

fn note(list: *mut c_void, change: impl FnOnce(&mut State)) {
    if OURS.get() {
        return;
    }
    let mut all = shard(list as usize);
    if let Some((_, state)) = all.iter_mut().find(|(l, _)| *l == list as usize) {
        return change(state);
    }
    let mut state = State::default();
    change(&mut state);
    all.push((list as usize, state));
}

/// # Safety
/// `F` é o tipo da função em `slot`, que já foi enganchada.
unsafe fn original<F: Copy>(slot: usize) -> F {
    const { assert!(size_of::<F>() == size_of::<usize>()) };
    let f = ORIGINALS[slot].load(Acquire);
    // SAFETY: contrato desta função.
    unsafe { std::mem::transmute_copy(&f) }
}

const RESET: usize = 0;
const CLEAR: usize = 1;
const PIPELINE: usize = 2;
const SET_HEAPS: usize = 3;
const SIGNATURE: usize = 4;
const TABLE: usize = 5;
const WORD: usize = 6;
const MANY: usize = 7;
const CONSTANTS: usize = 8;
const READ: usize = 9;
const WRITE: usize = 10;
const RAYS: usize = 11;

type Pointer = unsafe extern "system" fn(*mut c_void, *mut c_void);
type Address = unsafe extern "system" fn(*mut c_void, u32, u64);
type Heaps = unsafe extern "system" fn(*mut c_void, u32, *const *mut c_void);
type Word = unsafe extern "system" fn(*mut c_void, u32, u32, u32);
type Many = unsafe extern "system" fn(*mut c_void, u32, u32, *const c_void, u32);
type Reset = unsafe extern "system" fn(*mut c_void, *mut c_void, *mut c_void) -> i32;

// SAFETY dos desvios: os argumentos são os da chamada do jogo, repassados sem mudar.

unsafe extern "system" fn on_reset(l: *mut c_void, allocator: *mut c_void, p: *mut c_void) -> i32 {
    note(l, |s| {
        *s = State {
            pipeline: p as usize,
            ..State::default()
        };
    });
    unsafe { original::<Reset>(RESET)(l, allocator, p) }
}

unsafe extern "system" fn on_clear(l: *mut c_void, p: *mut c_void) {
    note(l, |s| {
        *s = State {
            pipeline: p as usize,
            ..State::default()
        };
    });
    unsafe { original::<Pointer>(CLEAR)(l, p) }
}

unsafe extern "system" fn on_pipeline(l: *mut c_void, p: *mut c_void) {
    note(l, |s| (s.pipeline, s.rays) = (p as usize, 0));
    unsafe { original::<Pointer>(PIPELINE)(l, p) }
}

unsafe extern "system" fn on_rays(l: *mut c_void, p: *mut c_void) {
    note(l, |s| (s.pipeline, s.rays) = (0, p as usize));
    unsafe { original::<Pointer>(RAYS)(l, p) }
}

unsafe extern "system" fn on_heaps(l: *mut c_void, count: u32, heaps: *const *mut c_void) {
    note(l, |s| {
        s.heap_count = count.min(HEAPS as u32);
        for i in 0..s.heap_count as usize {
            s.heaps[i] = unsafe { heaps.add(i).read() } as usize;
        }
    });
    unsafe { original::<Heaps>(SET_HEAPS)(l, count, heaps) }
}

unsafe extern "system" fn on_signature(l: *mut c_void, p: *mut c_void) {
    note(l, |s| s.sign(p as usize));
    unsafe { original::<Pointer>(SIGNATURE)(l, p) }
}

unsafe extern "system" fn on_address<const SLOT: usize>(l: *mut c_void, index: u32, address: u64) {
    note(l, |s| *s.at(index) = Argument::Address(SLOT, address));
    unsafe { original::<Address>(SLOT)(l, index, address) }
}

unsafe extern "system" fn on_word(l: *mut c_void, index: u32, value: u32, offset: u32) {
    note(l, |s| s.write(index, offset, &[value]));
    unsafe { original::<Word>(WORD)(l, index, value, offset) }
}

unsafe extern "system" fn on_many(
    l: *mut c_void,
    index: u32,
    count: u32,
    values: *const c_void,
    offset: u32,
) {
    note(l, |s| {
        let count = count.min(WORDS as u32) as usize;
        let mut copy = [0u32; WORDS];
        // SAFETY: `count` palavras do jogo, sem alinhamento prometido.
        unsafe {
            let to = copy.as_mut_ptr().cast::<u8>();
            std::ptr::copy_nonoverlapping(values.cast::<u8>(), to, 4 * count);
        }
        s.write(index, offset, &copy[..count]);
    });
    unsafe { original::<Many>(MANY)(l, index, count, values, offset) }
}

/// A posição de cada função na tabela da lista, e o desvio.
fn slots() -> [(usize, usize); COUNT] {
    let p = size_of::<usize>();
    [
        (offset_of!(List, Reset) / p, on_reset as *const () as usize),
        (
            offset_of!(List, ClearState) / p,
            on_clear as *const () as usize,
        ),
        (
            offset_of!(List, SetPipelineState) / p,
            on_pipeline as *const () as usize,
        ),
        (
            offset_of!(List, SetDescriptorHeaps) / p,
            on_heaps as *const () as usize,
        ),
        (
            offset_of!(List, SetComputeRootSignature) / p,
            on_signature as *const () as usize,
        ),
        (
            offset_of!(List, SetComputeRootDescriptorTable) / p,
            on_address::<TABLE> as *const () as usize,
        ),
        (
            offset_of!(List, SetComputeRoot32BitConstant) / p,
            on_word as *const () as usize,
        ),
        (
            offset_of!(List, SetComputeRoot32BitConstants) / p,
            on_many as *const () as usize,
        ),
        (
            offset_of!(List, SetComputeRootConstantBufferView) / p,
            on_address::<CONSTANTS> as *const () as usize,
        ),
        (
            offset_of!(List, SetComputeRootShaderResourceView) / p,
            on_address::<READ> as *const () as usize,
        ),
        (
            offset_of!(List, SetComputeRootUnorderedAccessView) / p,
            on_address::<WRITE> as *const () as usize,
        ),
        (
            offset_of!(List4, SetPipelineState1) / p,
            on_rays as *const () as usize,
        ),
    ]
}

fn table(list: &ID3D12GraphicsCommandList) -> usize {
    // SAFETY: um objeto COM começa pelo ponteiro da tabela dele.
    unsafe { *list.as_raw().cast::<usize>() }
}

/// Passa a anotar todas as listas do mesmo tipo desta. As que já estão abertas só ficam certas no próximo começo. Repetir não faz mal.
pub fn watch(list: &ID3D12GraphicsCommandList) -> Result<(), String> {
    let mut hooks = HOOKS.lock().unwrap_or_else(PoisonError::into_inner);
    if !hooks.is_empty() {
        return Ok(());
    }
    if list.cast::<ID3D12GraphicsCommandList4>().is_err() {
        return Err("a lista de comandos deste jogo é antiga demais".into());
    }
    let mut made = Vec::with_capacity(COUNT);
    for (slot, (index, detour)) in slots().into_iter().enumerate() {
        // SAFETY: a lista tem a tabela de `ID3D12GraphicsCommandList4`, da biblioteca do Direct3D, que fica até o processo fechar.
        let hook = unsafe { VtableHook::new(list.as_raw(), index, detour) };
        let hook = hook.map_err(|e| e.to_string())?;
        ORIGINALS[slot].store(hook.original(), Release);
        made.push(hook);
    }
    for hook in &mut made {
        // SAFETY: como acima; a original já está guardada. Se um falhar, soltar `made` desfaz os outros.
        unsafe { hook.install() }.map_err(|e| e.to_string())?;
    }
    TABLE_OF.store(table(list), Release);
    *hooks = made;
    Ok(())
}

/// O que o jogo ligou numa lista para o próximo cálculo.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct Bound {
    pub pipeline: usize,
    pub signature: usize,
    /// Por posição na assinatura, o endereço da tabela de descritores.
    pub tables: Vec<(u32, u64)>,
    /// Por posição na assinatura, o endereço das constantes.
    pub constants: Vec<(u32, u64)>,
}

/// O programa de cálculo ligado na lista. Zero = nenhum, ou uma lista que não é anotada.
pub fn pipeline(list: *mut c_void) -> usize {
    let all = shard(list as usize);
    all.iter()
        .find(|(l, _)| *l == list as usize)
        .map_or(0, |(_, s)| s.pipeline)
}

pub fn bound(list: *mut c_void) -> Option<Bound> {
    let all = shard(list as usize);
    let (_, s) = all.iter().find(|(l, _)| *l == list as usize)?;
    let of = |slot: usize| {
        let all = s.arguments.iter().filter_map(move |(i, a)| match a {
            Argument::Address(of, at) if *of == slot => Some((*i, *at)),
            _ => None,
        });
        all.collect()
    };
    Some(Bound {
        pipeline: s.pipeline,
        signature: s.signature,
        tables: of(TABLE),
        constants: of(CONSTANTS),
    })
}

/// O que se grava agora é nosso, e não do jogo?
pub fn is_ours() -> bool {
    OURS.get()
}

/// Roda `work`, que grava na lista, e devolve o que o jogo tinha nela. `None` = esta lista não é anotada, e nada rodou.
///
/// # Safety
/// A lista está aberta nesta thread, e tudo o que o jogo ligou nela ainda vive.
pub unsafe fn around<T>(list: &ID3D12GraphicsCommandList, work: impl FnOnce() -> T) -> Option<T> {
    let raw = list.as_raw();
    if table(list) != TABLE_OF.load(Acquire) {
        return None;
    }
    let state = (shard(raw as usize).iter())
        .find(|(l, _)| *l == raw as usize)
        .map(|(_, s)| s.clone())?;
    struct Mine;
    impl Drop for Mine {
        fn drop(&mut self) {
            OURS.set(false);
        }
    }
    OURS.set(true);
    let _mine = Mine;
    let out = work();
    // SAFETY: contrato desta função; as funções são as da própria lista.
    unsafe { give_back(raw, &state) };
    Some(out)
}

/// # Safety
/// Ver [`around`].
unsafe fn give_back(list: *mut c_void, s: &State) {
    // SAFETY: contrato desta função; os tipos são os de [`slots`].
    unsafe {
        if s.heap_count > 0 {
            let heaps = s.heaps.as_ptr().cast();
            original::<Heaps>(SET_HEAPS)(list, s.heap_count, heaps);
        }
        if s.signature != 0 {
            original::<Pointer>(SIGNATURE)(list, s.signature as *mut c_void);
            for (index, argument) in &s.arguments {
                match argument {
                    Argument::Address(slot, address) => {
                        original::<Address>(*slot)(list, *index, *address);
                    }
                    Argument::Words(words, set) => {
                        for (i, v) in words.iter().enumerate().filter(|(i, _)| set >> i & 1 == 1) {
                            original::<Word>(WORD)(list, *index, *v, i as u32);
                        }
                    }
                }
            }
        }
        if s.pipeline != 0 {
            original::<Pointer>(PIPELINE)(list, s.pipeline as *mut c_void);
        }
        if s.rays != 0 {
            original::<Pointer>(RAYS)(list, s.rays as *mut c_void);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_arguments_follow_the_signature() {
        let mut s = State::default();
        s.sign(1);
        *s.at(3) = Argument::Address(TABLE, 70);
        *s.at(3) = Argument::Address(TABLE, 80);
        s.write(4, 2, &[5, 6]);
        s.write(4, 0, &[9]);
        s.sign(1);
        assert_eq!(s.arguments.len(), 2);
        assert_eq!(*s.at(3), Argument::Address(TABLE, 80));
        let Argument::Words(words, set) = *s.at(4) else {
            panic!()
        };
        assert_eq!((&words[..4], set), (&[9, 0, 5, 6][..], 0b1101));
        s.sign(2);
        assert!(s.arguments.is_empty());
    }

    #[test]
    fn words_out_of_range_are_ignored() {
        let mut s = State::default();
        s.write(0, 63, &[1, 2]);
        assert!(matches!(*s.at(0), Argument::Words(_, set) if set == 1 << 63));
    }
}
