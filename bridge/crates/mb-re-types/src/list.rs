//! As listas do motor (`System.Collections.Generic.List`), lidas da memória.

use mb_loader::memory::{Memory, ProcessMemory, is_user_address};

use crate::engine::Object;

/// Depois do cabeçalho de um objeto: as gavetas, e quantas estão em uso.
const ITEMS: u64 = 0x10;
const SIZE: u64 = 0x18;
/// Nas gavetas: quantas são, e onde começa a primeira.
const COUNT: u64 = 0x1C;
const FIRST: u64 = 0x20;
/// Uma lista maior que isto não é uma das que lemos: o endereço está errado.
const MOST: u32 = 4096;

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
    (0..size as u64)
        .filter_map(|i| ProcessMemory.ptr(first + i * 8))
        .filter(|at| *at != 0)
        .map(|at| std::ptr::with_exposed_provenance_mut(at as usize))
        .collect()
}

/// Os objetos de um conjunto de tamanho fixo (`T[]`). Vazio se não der para ler.
pub fn array(all: Object) -> Vec<Object> {
    let at = all.addr() as u64;
    let count = ProcessMemory.u32(at + COUNT).filter(|n| *n <= MOST);
    // De uma vez: há conjuntos com milhares, e cada leitura custa.
    let all = count.and_then(|n| ProcessMemory.block(at + FIRST, n as usize * 8));
    let all = all.unwrap_or_default();
    (all.as_chunks::<8>().0.iter())
        .map(|b| u64::from_le_bytes(*b))
        .filter(|at| *at == 0 || is_user_address(*at))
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
    // O número de contas do lugar, o próximo, a chave e o objeto; um lugar vago tem o primeiro negativo.
    const EACH: u64 = 0x18;
    let at = all.addr() as u64;
    let entries = ProcessMemory.ptr(at + 0x18);
    let used = ProcessMemory.u32(at + 0x20).filter(|n| *n <= MOST);
    let Some((entries, used)) = entries.zip(used) else {
        return Vec::new();
    };
    let fits = ProcessMemory
        .u32(entries + COUNT)
        .is_some_and(|n| used <= n);
    (0..if fits { used.into() } else { 0 })
        .map(|i: u64| entries + FIRST + i * EACH)
        .filter(|e| ProcessMemory.u32(*e).is_some_and(|hash| hash >> 31 == 0))
        .filter_map(|e| Some((ProcessMemory.u32(e + 8)?, ProcessMemory.ptr(e + 16)?)))
        .filter(|(_, at)| is_user_address(*at))
        .map(|(key, at)| (key, std::ptr::with_exposed_provenance_mut(at as usize)))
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
        // Mais em uso do que lugares: não é um dicionário.
        all[4] = 4;
        assert_eq!(keys(&mut all), [0; 0]);
        assert!(by_number(std::ptr::null_mut()).is_empty());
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
