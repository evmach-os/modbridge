//! O que há em cada lugar das tabelas de descritores do jogo. O Direct3D 12 não deixa perguntar: anotamos quando ele cria e quando ele
//! copia. Isto roda milhares de vezes por quadro, em várias threads.

use std::cell::RefCell;
use std::sync::atomic::{AtomicU64, AtomicUsize, Ordering::*};
use std::sync::{PoisonError, RwLock};

/// O que um descritor mostra.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum View {
    /// Uma textura para ler, ou para escrever.
    Texture { write: bool, texture: Texture },
    /// Constantes: onde, na memória da placa, e quantos bytes.
    Constants { at: u64, size: u32 },
}

/// Uma textura 2D. O endereço só vale enquanto o jogo a usa.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Texture {
    pub resource: usize,
    pub width: u16,
    pub height: u16,
    /// `DXGI_FORMAT` com que ela é vista.
    pub format: u16,
}

const READ: u64 = 1;
const WRITE: u64 = 2;
const CONSTANTS: u64 = 3;

impl View {
    /// Os objetos são alinhados em 8, e as constantes em 256: sobram bits para o tipo.
    fn pack(self) -> [u64; 2] {
        match self {
            Self::Texture { write, texture: t } => [
                t.resource as u64 | if write { WRITE } else { READ },
                u64::from(t.width) | u64::from(t.height) << 16 | u64::from(t.format) << 32,
            ],
            Self::Constants { at, size } => [at | CONSTANTS, size.into()],
        }
    }

    fn unpack([a, b]: [u64; 2]) -> Option<Self> {
        let at = a & !7;
        Some(match a & 7 {
            kind @ (READ | WRITE) => Self::Texture {
                write: kind == WRITE,
                texture: Texture {
                    resource: at as usize,
                    width: b as u16,
                    height: (b >> 16) as u16,
                    format: (b >> 32) as u16,
                },
            },
            CONSTANTS => Self::Constants { at, size: b as u32 },
            _ => return None,
        })
    }
}

/// Uma tabela de descritores.
struct Heap {
    cpu: usize,
    /// Zero = a placa não a lê.
    gpu: u64,
    step: usize,
    slots: Box<[[AtomicU64; 2]]>,
}

impl Heap {
    fn bytes(&self) -> usize {
        self.step * self.slots.len()
    }

    fn end(&self) -> usize {
        self.cpu + self.bytes()
    }

    fn place(&self, cpu: usize) -> Option<usize> {
        let i = cpu.checked_sub(self.cpu)? / self.step;
        (i < self.slots.len()).then_some(i)
    }
}

/// Em ordem de endereço, sem se cruzarem. Um motor pode ter milhares, uma por textura.
static ALL: RwLock<Vec<&'static Heap>> = RwLock::new(Vec::new());
/// As poucas que a placa lê.
static SHOWN: RwLock<Vec<&'static Heap>> = RwLock::new(Vec::new());

/// As últimas usadas em cada thread, pelo endereço: quase sempre basta olhar aqui.
const NEAR: usize = 64;
thread_local! {
    static LAST: RefCell<([Option<&'static Heap>; NEAR], usize)> = const { RefCell::new(([None; NEAR], 0)) };
}
/// Muda quando uma tabela toma o lugar de outra: o que as threads lembram deixa de valer.
static CHANGES: AtomicUsize = AtomicUsize::new(0);

/// O jogo criou uma tabela.
pub fn heap(cpu: usize, gpu: u64, step: usize, count: usize) {
    if step == 0 || count == 0 {
        return;
    }
    let mut all = ALL.write().unwrap_or_else(PoisonError::into_inner);
    // No lugar de outras, que já foram soltas.
    let first = all.partition_point(|h| h.end() <= cpu);
    let past = first + all[first..].partition_point(|h| h.cpu < cpu + step * count);
    if let [old] = all[first..past]
        && (old.cpu, old.gpu, old.step, old.slots.len()) == (cpu, gpu, step, count)
    {
        for [a, _] in &old.slots {
            a.store(0, Release);
        }
        return;
    }
    let slots = (0..count).map(|_| [const { AtomicU64::new(0) }; 2]);
    // Nunca é solta: outra thread pode estar com ela.
    let heap: &'static Heap = Box::leak(Box::new(Heap {
        cpu,
        gpu,
        step,
        slots: slots.collect(),
    }));
    let mut shown = SHOWN.write().unwrap_or_else(PoisonError::into_inner);
    let gone: Vec<_> = all.splice(first..past, [heap]).collect();
    shown.retain(|h| !gone.iter().any(|g| std::ptr::eq(*g, *h)));
    if gpu != 0 {
        shown.retain(|h| h.gpu >= gpu + (step * count) as u64 || gpu >= h.gpu + h.bytes() as u64);
        shown.push(heap);
    }
    if !gone.is_empty() {
        CHANGES.fetch_add(1, Release);
    }
}

fn find(cpu: usize) -> Option<(&'static Heap, usize)> {
    LAST.with_borrow_mut(|(last, seen)| {
        let changes = CHANGES.load(Acquire);
        if *seen != changes {
            (*last, *seen) = ([None; NEAR], changes);
        }
        let near = &mut last[(cpu >> 12) % NEAR];
        if let Some(found) = near.and_then(|h| Some((h, h.place(cpu)?))) {
            return Some(found);
        }
        let all = ALL.read().unwrap_or_else(PoisonError::into_inner);
        let heap = *all.get(all.partition_point(|h| h.end() <= cpu))?;
        let place = heap.place(cpu)?;
        *near = Some(heap);
        Some((heap, place))
    })
}

/// O jogo criou um descritor em `cpu`. `None` = um que não interessa.
pub fn write(cpu: usize, view: Option<View>) {
    let Some((heap, i)) = find(cpu) else {
        return;
    };
    let [a, b] = view.map_or([0; 2], View::pack);
    heap.slots[i][1].store(b, Relaxed);
    heap.slots[i][0].store(a, Release);
}

/// O jogo copiou `count` descritores.
pub fn copy(to: usize, from: usize, count: usize) {
    let Some((target, i)) = find(to) else {
        return;
    };
    let source = find(from);
    for k in 0..count.min(target.slots.len() - i) {
        let slot = source.and_then(|(h, j)| h.slots.get(j + k));
        let [a, b] = slot.map_or([0; 2], |[a, b]| [a.load(Acquire), b.load(Relaxed)]);
        target.slots[i + k][1].store(b, Relaxed);
        target.slots[i + k][0].store(a, Release);
    }
}

/// O que a placa vê a partir de `gpu`, `offset` lugares adiante.
pub fn seen(gpu: u64, offset: usize) -> Option<View> {
    let shown = SHOWN.read().unwrap_or_else(PoisonError::into_inner);
    shown.iter().find_map(|h| {
        let i = (gpu.checked_sub(h.gpu)? / h.step as u64) as usize;
        let slot = (i < h.slots.len()).then(|| h.slots.get(i + offset))??;
        View::unpack([slot[0].load(Acquire), slot[1].load(Relaxed)])
    })
}

pub fn heaps() -> usize {
    ALL.read().unwrap_or_else(PoisonError::into_inner).len()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn texture(resource: usize, write: bool) -> View {
        View::Texture {
            write,
            texture: Texture {
                resource,
                width: 2064,
                height: 2208,
                format: 34,
            },
        }
    }

    #[test]
    fn a_view_is_followed_through_the_copy() {
        // Endereços que só este teste usa.
        heap(0x10_0000, 0, 32, 16);
        heap(0x20_0000, 0x9000_0000, 32, 64);
        write(0x10_0000 + 32 * 3, Some(texture(0x7000, false)));
        let constants = View::Constants {
            at: 0x1_2300,
            size: 256,
        };
        write(0x10_0000 + 32 * 4, Some(constants));
        copy(0x20_0000 + 32 * 10, 0x10_0000 + 32 * 3, 2);
        assert_eq!(seen(0x9000_0000 + 32 * 10, 0), Some(texture(0x7000, false)));
        assert_eq!(seen(0x9000_0000 + 32 * 8, 3), Some(constants));
        assert_eq!(seen(0x9000_0000, 0), None);
        // O fim da tabela: nada além dele.
        copy(0x20_0000 + 32 * 63, 0x10_0000 + 32 * 3, 5);
        assert_eq!(seen(0x9000_0000 + 32 * 63, 0), Some(texture(0x7000, false)));
        assert_eq!(seen(0x9000_0000 + 32 * 63, 1), None);
        // De um lugar desconhecido vem nada, e não o que estava antes.
        copy(0x20_0000 + 32 * 10, 0x5, 1);
        assert_eq!(seen(0x9000_0000 + 32 * 10, 0), None);
    }

    #[test]
    fn a_new_heap_in_the_same_place_starts_empty() {
        heap(0x30_0000, 0xA000_0000, 32, 8);
        write(0x30_0000, Some(texture(0x8000, true)));
        assert_eq!(seen(0xA000_0000, 0), Some(texture(0x8000, true)));
        heap(0x30_0000, 0xA000_0000, 32, 8);
        assert_eq!(seen(0xA000_0000, 0), None);
        heap(0x30_0000, 0xA100_0000, 32, 4);
        assert_eq!(seen(0xA000_0000, 0), None);
        write(0x30_0000, Some(texture(0x8000, true)));
        assert!(seen(0xA100_0000, 0).is_some());
    }
}
