//! O que é igual em todo objeto do jogo: chamar uma função pelo nome dela, ler um texto, um campo e a classe, e guardar mais um dono.

use std::collections::HashSet;
use std::sync::atomic::{AtomicI32, Ordering::*};

use mb_loader::memory::{Memory, ProcessMemory, is_user_address};

use crate::db::{Db, Type};
use crate::engine::Object;
pub use crate::joints::Four;
pub use crate::list::objects as list;

/// O maior texto que lemos, em letras.
const LONG: u32 = 1024;

/// No registro de uma classe: a tabela dela.
const TABLE: u64 = 0x40;

/// Um `System.Guid`, como o motor o passa: pelo endereço.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
#[repr(C, align(8))]
pub struct Guid(pub [u8; 16]);

/// Um vetor ou um giro que pode faltar (`System.Nullable`), passado pelo endereço.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
#[repr(C, align(16))]
pub struct Maybe {
    has: u8,
    value: Four,
}

impl From<Option<Four>> for Maybe {
    fn from(v: Option<Four>) -> Self {
        Self {
            has: v.is_some().into(),
            value: v.unwrap_or_default(),
        }
    }
}

/// A função `name` de `of`, com a assinatura `F` ([`Db::address`]). O primeiro argumento é sempre o ambiente da thread; o segundo, se ela
/// não for estática, o objeto. Quem devolve mais de 8 bytes recebe, antes de tudo, onde escrever.
///
/// # Safety
/// `F` tem de ser um `extern "system-unwind" fn` com a assinatura que o motor usa para esta função.
pub unsafe fn function<F: Copy>(
    types: &Db,
    of: &str,
    name: &str,
    params: &[&str],
) -> Result<F, String> {
    const { assert!(size_of::<F>() == size_of::<usize>()) };
    let at = types.address(of, name, params)? as usize;
    // SAFETY: contrato desta função; o tamanho foi conferido acima.
    Ok(unsafe { std::mem::transmute_copy::<usize, F>(&at) })
}

pub fn some(object: Object) -> Option<Object> {
    is_user_address(object.addr() as u64).then_some(object)
}

fn at(object: Object) -> u64 {
    object.expose_provenance() as u64
}

fn object(at: u64) -> Option<Object> {
    some(std::ptr::with_exposed_provenance_mut(at as usize))
}

/// O texto de um `System.String`.
pub fn text(of: Object) -> Option<String> {
    let of = at(some(of)?);
    let len = ProcessMemory.u32(of + 0x10).filter(|n| *n <= LONG)?;
    let bytes = ProcessMemory.block(of + 0x14, len as usize * 2)?;
    let units = bytes.as_chunks::<2>().0.iter();
    let units: Vec<u16> = units.map(|b| u16::from_le_bytes(*b)).collect();
    Some(String::from_utf16_lossy(&units))
}

/// O começo da classe, para onde todo objeto dela aponta. Só existe depois do primeiro uso.
pub(crate) fn table(record: u64) -> Option<u64> {
    let table = ProcessMemory.ptr(record + TABLE)?;
    is_user_address(table).then_some(table)
}

/// Um campo de uma classe, para ler e trocar direto na memória o que não tem função.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Slot {
    record: u64,
    offset: u32,
}

impl Slot {
    pub fn of(types: &Db, class: &str, field: &str) -> Result<Self, String> {
        let first = types
            .find(class)
            .ok_or_else(|| format!("não achei {class}"))?;
        // O campo pode ser de uma classe de cima, e as genéricas têm todas o mesmo nome: só se chega à certa por aqui.
        let mut all = std::iter::successors(Some(first), |of| types.parent(*of)).take(32);
        all.find_map(|of| {
            let found = types.fields(of).into_iter().find(|f| f.name == field)?;
            Some(Self {
                record: types.record(of),
                offset: found.offset,
            })
        })
        .ok_or_else(|| format!("não achei o campo {class}.{field}"))
    }

    /// Onde ele fica num objeto dessa classe. A tabela da classe só existe depois do primeiro uso: por isso é lida na hora.
    pub fn at(&self, of: Object) -> Option<u64> {
        let table = table(self.record)?;
        let start = ProcessMemory.u32(table - 8).filter(|n| *n < 0x1_0000)?;
        Some(at(some(of)?) + u64::from(start) + u64::from(self.offset))
    }

    /// O objeto que está nele.
    pub fn get(&self, of: Object) -> Option<Object> {
        object(ProcessMemory.ptr(self.at(of)?)?)
    }
}

/// Mais um dono para um objeto que o jogo já guarda em algum lugar: sem isso, ele some quando o primeiro o solta. Falso para um objeto que
/// ainda é só da função que o criou.
///
/// # Safety
/// `of` tem de ser um objeto vivo do jogo, dentro de uma etapa do motor.
pub unsafe fn keep(of: Object) -> bool {
    // SAFETY: contrato desta função; a contagem fica logo depois do endereço da classe.
    let count = unsafe { AtomicI32::from_ptr(of.cast::<i32>().add(2)) };
    let more = |n: i32| (n > 0).then_some(n + 1);
    count.try_update(AcqRel, Acquire, more).is_ok()
}

/// Uma classe e todas as que vêm dela, para perguntar de qual é um objeto sem guardar o banco.
pub struct Family(HashSet<u64>);

impl Family {
    pub fn of(types: &Db, name: &str) -> Result<Self, String> {
        let top = types
            .find(name)
            .ok_or_else(|| format!("não achei {name}"))?;
        let is = |t: &Type| {
            let up = std::iter::successors(Some(*t), |t| types.parent(*t));
            up.take(32).any(|t| t == top)
        };
        let all = (1..types.len() as u32).map(Type).filter(is);
        Ok(Self(all.map(|t| types.record(t)).collect()))
    }

    pub fn has(&self, object: Object) -> bool {
        let read = || ProcessMemory.ptr(ProcessMemory.ptr(at(some(object)?))?);
        read().is_some_and(|record| self.0.contains(&record))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn fake(bytes: &mut [u64]) -> Object {
        bytes.as_mut_ptr().cast()
    }

    #[test]
    fn reads_texts() {
        // Quatro letras: o tamanho em +0x10 e o texto em +0x14.
        let word: Vec<u64> = "Leon".encode_utf16().map(u64::from).collect();
        let first = 4 | word[0] << 32 | word[1] << 48;
        let mut string = [0, 0, first, word[2] | word[3] << 16];
        assert_eq!(text(fake(&mut string)).as_deref(), Some("Leon"));

        let nothing = std::ptr::null_mut();
        assert!(text(nothing).is_none());
    }

    #[test]
    fn what_may_be_missing_has_the_size_of_the_engine() {
        assert_eq!((size_of::<Maybe>(), align_of::<Maybe>()), (0x20, 16));
        assert_eq!(std::mem::offset_of!(Maybe, value), 0x10);
        assert_eq!(Maybe::from(Some(Four([1.0; 4]))).has, 1);
    }

    #[test]
    fn only_what_the_game_already_keeps_gets_another_owner() {
        let mut one = [0u64, 1, 0];
        let mut new = [0u64, 0, 0];
        // SAFETY: cabem o cabeçalho e a contagem.
        let kept = unsafe { [keep(one.as_mut_ptr().cast()), keep(new.as_mut_ptr().cast())] };
        assert_eq!(kept, [true, false]);
        assert_eq!((one[1], new[1]), (2, 0));
    }
}
