//! As etapas de cada quadro: `UpdateHID`, `LockScene`, `BeginRendering`… O motor guarda a lista delas em dados, cada uma com a
//! função a chamar. Trocar essa função é entrar no quadro sem mudar o código do jogo.

use std::sync::OnceLock;
use std::sync::atomic::{AtomicUsize, Ordering::*};

use mb_loader::memory::{Memory, ProcessMemory};

use crate::engine::Engine;

const STRIDE: u64 = 0xD0;
pub(crate) const FUNCTION: u64 = 8;
const NAME: u64 = 0x18;
const ORDER: u64 = 0x20;
/// Mais que isto não é a lista.
const MANY: usize = 1024;
/// Quantas etapas podem ser acompanhadas.
const SLOTS: usize = 8;

pub(crate) type Run = extern "system-unwind" fn(usize, usize, usize, usize) -> usize;

/// O que fazer em volta de uma etapa. Roda na thread do motor que a executa: sem espera.
#[derive(Clone, Copy)]
pub struct Around {
    pub before: fn(),
    pub after: fn(),
}

struct Slot {
    /// A função do motor. Zero = lugar livre.
    original: AtomicUsize,
    around: OnceLock<Around>,
}

static SLOT: [Slot; SLOTS] = [const {
    Slot {
        original: AtomicUsize::new(0),
        around: OnceLock::new(),
    }
}; SLOTS];

extern "system-unwind" fn run<const N: usize>(a: usize, b: usize, c: usize, d: usize) -> usize {
    let slot = &SLOT[N];
    // SAFETY: gravado antes de esta função entrar na lista, com o que estava nela.
    let original = unsafe { std::mem::transmute::<usize, Run>(slot.original.load(Acquire)) };
    let around = slot.around.get();
    // Um erro nosso não pode atravessar o motor.
    let safely = |f: fn()| _ = std::panic::catch_unwind(f);
    if let Some(around) = around {
        safely(around.before);
    }
    let result = original(a, b, c, d);
    if let Some(around) = around {
        safely(around.after);
    }
    result
}

const RUN: [Run; SLOTS] = [
    run::<0>, run::<1>, run::<2>, run::<3>, run::<4>, run::<5>, run::<6>, run::<7>,
];

/// Os nomes das etapas, na ordem da lista. Vazio = o motor ainda não a montou.
pub fn names(engine: &Engine) -> Vec<String> {
    let all = list(engine).into_iter();
    all.map(|(_, name)| name).collect()
}

/// Onde está cada etapa, e o nome.
pub(crate) fn list(engine: &Engine) -> Vec<(u64, String)> {
    let Some((first, count)) = engine.stages().filter(|(_, count)| *count <= MANY) else {
        return Vec::new();
    };
    let all = (0..count as u64).map(|i| first + i * STRIDE);
    all.filter_map(|at| Some((at, text(ProcessMemory.u64(at + NAME)?)?)))
        .collect()
}

fn text(at: u64) -> Option<String> {
    let bytes = (0..64).map_while(|i| ProcessMemory.u8(at + i).filter(|b| *b != 0));
    let bytes: Vec<u8> = bytes.collect();
    let good = !bytes.is_empty() && bytes.iter().all(u8::is_ascii_graphic);
    good.then(|| String::from_utf8(bytes).ok()).flatten()
}

/// Põe `around` em volta da etapa `name`, até o jogo fechar. Repetir a mesma etapa é erro.
///
/// # Safety
/// `around` roda numa thread do motor, no meio do quadro: só pode chamar o que o motor aceita ali. Esta biblioteca não pode ser
/// descarregada depois.
pub unsafe fn surround(engine: &Engine, name: &str, around: Around) -> Result<(), String> {
    let all = list(engine);
    let mut same = all.iter().filter(|(_, n)| n == name);
    let (Some((at, _)), None) = (same.next(), same.next()) else {
        return Err(format!("não achei a etapa {name} entre {}", all.len()));
    };
    let original = ProcessMemory.u64(at + FUNCTION).filter(|f| *f != 0);
    let original = original.ok_or_else(|| format!("a etapa {name} não tem função"))? as usize;
    if RUN.iter().any(|run| *run as usize == original) {
        return Err(format!("a etapa {name} já está acompanhada"));
    }
    let free = SLOT.iter().position(|slot| {
        let taken = slot.original.compare_exchange(0, original, AcqRel, Relaxed);
        taken.is_ok()
    });
    let free = free.ok_or("não há mais lugar para acompanhar etapas")?;
    _ = SLOT[free].around.set(around);
    replace(*at, RUN[free]);
    Ok(())
}

/// Troca a função da etapa que está em `at`, um lugar de [`list`].
pub(crate) fn replace(at: u64, run: Run) {
    let field = (at + FUNCTION) as usize;
    // Alinhado e de 8 bytes: o motor lê o endereço velho ou o novo, nunca um misturado.
    // SAFETY: o lugar é da lista do motor, que vive até o jogo fechar.
    let field: &AtomicUsize =
        unsafe { AtomicUsize::from_ptr(std::ptr::with_exposed_provenance_mut(field)) };
    field.store(run as usize, Release);
}

/// Várias etapas para rodar de novo, na ordem, dentro do mesmo quadro.
pub struct Chain(Vec<u64>);

impl Chain {
    /// Primeiro as de `first`; depois, na ordem do motor, todas de `from` até `to`, menos as de `skip`.
    pub fn new(
        engine: &Engine,
        first: &[&str],
        [from, to]: [&str; 2],
        skip: &[&str],
    ) -> Result<Self, String> {
        let all = list(engine);
        let place = |name: &str| {
            let found = all.iter().find(|(_, n)| n == name);
            found
                .map(|(at, _)| *at)
                .ok_or_else(|| format!("não achei a etapa {name}"))
        };
        let order = |at: u64| ProcessMemory.u32(at + ORDER).map(|v| v & 0xFFFF);
        let (start, end) = (order(place(from)?), order(place(to)?));
        let mut range: Vec<(Option<u32>, u64)> = (all.iter())
            .filter(|(_, name)| !skip.contains(&name.as_str()))
            .map(|(at, _)| (order(*at), *at))
            .filter(|(n, _)| *n >= start && *n <= end)
            .collect();
        range.sort();
        let mut chain = Vec::with_capacity(first.len() + range.len());
        for name in first {
            chain.push(place(name)?);
        }
        chain.extend(range.into_iter().map(|(_, at)| at));
        Ok(Self(chain))
    }

    /// Roda todas. O que estiver em volta delas ([`surround`]) roda também.
    ///
    /// # Safety
    /// Só na thread do motor que roda as etapas, logo depois da última desta lista.
    pub unsafe fn run(&self) {
        crate::cost::again(|| {
            for at in &self.0 {
                let (entry, function) = (ProcessMemory.u64(*at), ProcessMemory.u64(at + FUNCTION));
                if let (Some(entry), Some(function @ 1..)) = (entry, function) {
                    // SAFETY: a lista é do motor, e é assim que ele chama cada etapa.
                    let run = unsafe { std::mem::transmute::<usize, Run>(function as usize) };
                    run(entry as usize, 0, 0, 0);
                }
            }
        });
    }
}
