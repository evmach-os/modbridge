//! As listas do motor (`System.Collections.Generic.List`), lidas da memória.

use mb_loader::memory::{Memory, ProcessMemory, is_object_address, is_user_address};

use crate::engine::Object;

/// Depois do cabeçalho de um objeto: as gavetas, e quantas estão em uso.
const ITEMS: u64 = 0x10;
const SIZE: u64 = 0x18;
/// Nas gavetas: quantas são, e onde começa a primeira.
const COUNT: u64 = 0x1C;
const FIRST: u64 = 0x20;
/// Uma lista maior que isto não é uma das que lemos: o endereço está errado.
const MOST: u32 = 4096;
/// Um conjunto é lido de uma vez só, e uma cena tem mais do que isso.
const MOST_AT_ONCE: u32 = 65_536;

fn drawers(memory: &impl Memory, list: u64) -> Option<(u64, usize)> {
    let size = memory.u32(list + SIZE)?;
    let items = memory.ptr(list + ITEMS)?;
    let fits = size <= MOST && size <= memory.u32(items + COUNT)?;
    fits.then_some((items + FIRST, size as usize))
}

/// Os objetos de uma lista de classes. Vazia se não der para ler.
pub fn objects(list: Object) -> Vec<Object> {
    let Some((first, size)) = drawers(&ProcessMemory, list.addr() as u64) else {
        return Vec::new();
    };
    // De uma vez: cada leitura é uma chamada ao Windows.
    let all = ProcessMemory.block(first, size * 8).unwrap_or_default();
    (all.as_chunks::<8>().0.iter())
        .map(|b| u64::from_le_bytes(*b))
        .filter(|at| is_user_address(*at))
        .map(|at| std::ptr::with_exposed_provenance_mut(at as usize))
        .collect()
}

/// Os objetos de um conjunto de tamanho fixo (`T[]`). Vazio se não der para ler.
pub fn array(all: Object) -> Vec<Object> {
    let at = all.addr() as u64;
    let count = ProcessMemory.u32(at + COUNT);
    let count = count.filter(|n| *n <= MOST_AT_ONCE);
    // De uma vez: há conjuntos com milhares, e cada leitura custa.
    let all = count.and_then(|n| ProcessMemory.block(at + FIRST, n as usize * 8));
    let all = all.unwrap_or_default();
    (all.as_chunks::<8>().0.iter())
        .map(|b| u64::from_le_bytes(*b))
        .filter(|at| *at == 0 || is_user_address(*at))
        .map(|at| std::ptr::with_exposed_provenance_mut(at as usize))
        .collect()
}

/// Quem um aviso do motor chama (`System.Delegate`), do primeiro ao último que entrou: o objeto de cada função. Vazio se não der para ler.
pub fn targets(of: Object) -> Vec<Object> {
    // Quantas são; depois, para cada uma, o objeto, o endereço e a linha dela no banco.
    const EACH: usize = 3;
    let at = of.addr() as u64;
    let count = ProcessMemory.u32(at + ITEMS).filter(|n| *n <= 64);
    let all = count.and_then(|n| ProcessMemory.block(at + SIZE, n as usize * EACH * 8));
    let all = all.unwrap_or_default();
    (all.as_chunks::<8>().0.iter().step_by(EACH))
        .map(|b| u64::from_le_bytes(*b))
        .filter(|at| is_user_address(*at))
        .map(|at| std::ptr::with_exposed_provenance_mut(at as usize))
        .collect()
}

/// Os números de 32 bits de um conjunto de tamanho fixo. Vazio se não der para ler.
pub fn words(all: Object) -> Vec<u32> {
    let at = all.addr() as u64;
    let count = ProcessMemory.u32(at + COUNT).filter(|n| *n <= MOST);
    (0..count.unwrap_or(0).into())
        .filter_map(|i: u64| ProcessMemory.u32(at + FIRST + i * 4))
        .collect()
}

/// Os objetos de um dicionário (`Dictionary<uint, classe>`), com o número de cada um. Vazio se não der para ler.
pub fn by_number(all: Object) -> Vec<(u32, Object)> {
    by_number_part(all, 0, 1)
}

/// Só a parte `turn` de `turns`: para reler aos poucos um dicionário de milhares, sem copiar tudo a cada vez.
pub fn by_number_part(all: Object, turn: usize, turns: usize) -> Vec<(u32, Object)> {
    // O número de contas do lugar, o próximo, a chave e o objeto; um lugar vago tem o primeiro negativo.
    const EACH: usize = 0x18;
    let at = all.addr() as u64;
    let entries = ProcessMemory.ptr(at + 0x18);
    let used = ProcessMemory.u32(at + 0x20).filter(|n| *n <= MOST_AT_ONCE);
    let Some((entries, used)) = entries.zip(used) else {
        return Vec::new();
    };
    let fits = ProcessMemory
        .u32(entries + COUNT)
        .is_some_and(|n| used <= n);
    let used = if fits { used as usize } else { 0 };
    let turns = turns.max(1);
    let (from, to) = (used * turn / turns, used * (turn + 1).min(turns) / turns);
    // De uma vez: há dicionários com milhares, e cada leitura é uma chamada ao Windows.
    let size = to.saturating_sub(from) * EACH;
    let all = ProcessMemory.block(entries + FIRST + (from * EACH) as u64, size);
    let all = all.unwrap_or_default();
    let words = |e: &[u8; EACH]| -> [u64; 3] {
        std::array::from_fn(|i| u64::from_le_bytes(std::array::from_fn(|k| e[i * 8 + k])))
    };
    (all.as_chunks::<EACH>().0.iter())
        .map(words)
        .filter(|[hash, _, at]| hash >> 31 & 1 == 0 && is_object_address(*at))
        .map(|[_, key, at]| {
            let at = std::ptr::with_exposed_provenance_mut(at as usize);
            (key as u32, at)
        })
        .collect()
}

/// Os números de uma lista de enumerações ou de inteiros de 32 bits.
pub fn numbers(list: Object) -> Vec<i32> {
    let Some((first, size)) = drawers(&ProcessMemory, list.addr() as u64) else {
        return Vec::new();
    };
    (0..size as u64)
        .filter_map(|i| ProcessMemory.u32(first + i * 4))
        .map(|n| n as i32)
        .collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    // O dicionário é lido pelo endereço, e o compilador não vê isso.
    #[allow(unused_assignments)]
    #[test]
    fn a_dictionary_gives_each_object_with_its_number() {
        let value = 7u64;
        let value = (&raw const value).expose_provenance() as u64;
        // Três lugares: o do meio ficou vago.
        let mut entries = [0u64; 4 + 3 * 3];
        entries[3] = 3 << 32;
        entries[4..].copy_from_slice(&[5, 5, value, u64::from(u32::MAX), 6, value, 9, 9, value]);
        let mut all = [0u64; 5];
        all[3] = entries.as_ptr().expose_provenance() as u64;
        all[4] = 3;
        let keys = |all: &mut [u64; 5]| {
            let found = by_number(all.as_mut_ptr().cast()).into_iter();
            found.map(|(k, _)| k).collect::<Vec<_>>()
        };
        assert_eq!(keys(&mut all), [5, 9]);
        // Dois números no lugar de um objeto: outro tipo de dicionário. Dar isso ao jogo o derruba.
        entries[6] = 0x1_0000_0001;
        assert_eq!(keys(&mut all), [9]);
        // Mais em uso do que lugares: não é um dicionário.
        all[4] = 4;
        assert_eq!(keys(&mut all), [0; 0]);
        assert!(by_number(std::ptr::null_mut()).is_empty());
    }

    // O dicionário é lido pelo endereço, e o compilador não vê isso.
    #[allow(unused_assignments)]
    #[test]
    fn a_dictionary_of_a_whole_map_is_read_too() {
        // As coisas do mapa do Resident Evil 4 são 6617: com um limite menor, ele parecia vazio.
        const MANY: usize = 6_617;
        let value = 7u64;
        let value = (&raw const value).expose_provenance() as u64;
        let mut entries = vec![0u64; 4 + MANY * 3];
        entries[3] = (MANY as u64) << 32;
        for (key, place) in entries[4..].as_chunks_mut::<3>().0.iter_mut().enumerate() {
            place.copy_from_slice(&[0, key as u64, value]);
        }
        let mut all = [0u64; 5];
        all[3] = entries.as_ptr().expose_provenance() as u64;
        all[4] = MANY as u64;
        assert_eq!(by_number(all.as_mut_ptr().cast()).len(), MANY);
    }

    #[test]
    fn a_delegate_says_who_it_calls() {
        let who = [1u64, 2].map(|n| Box::leak(Box::new(n)) as *mut u64);
        let [a, b] = who.map(|w| w.expose_provenance() as u64);
        // Uma função sem objeto no meio: não conta.
        let of = [0, 0, 3, a, 11, 12, 0, 21, 22, b, 31, 32];
        let of = std::hint::black_box(&of);
        let found = targets(of.as_ptr().cast_mut().cast());
        assert_eq!(found, who.map(<*mut u64>::cast));
        assert!(targets(std::ptr::null_mut()).is_empty());
    }

    #[test]
    fn a_list_is_read_up_to_its_size() {
        // As gavetas: 4, com 3 em uso.
        let mut items = [0u64; 6];
        items[3] = 4 << 32;
        items[4] = 7 | 8 << 32;
        items[5] = 9 | 99 << 32;
        let mut list = [0u64; 4];
        list[2] = items.as_ptr().expose_provenance() as u64;
        list[3] = 3;
        let at = list.as_mut_ptr().cast();
        assert_eq!(numbers(at), [7, 8, 9]);
        // Mais em uso do que gavetas: não é uma lista.
        list[3] = 5;
        assert_eq!(numbers(list.as_mut_ptr().cast()), []);
        assert_eq!(objects(std::ptr::null_mut()), Vec::<Object>::new());
    }
}
