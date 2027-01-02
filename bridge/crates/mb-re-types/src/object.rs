//! O que é igual em todo objeto do jogo: chamar uma função pelo nome dela, ler um texto, um campo e a classe, e guardar mais um dono.

use std::cell::RefCell;
use std::collections::{HashMap, HashSet};
use std::sync::atomic::{AtomicI32, Ordering::*};
use std::sync::{PoisonError, RwLock};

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

    /// O objeto que está nele, num objeto de uma classe genérica: todas têm os mesmos campos, mas cada uma tem a sua tabela.
    pub fn get_generic(&self, of: Object) -> Option<Object> {
        let table = ProcessMemory
            .ptr(at(some(of)?))
            .filter(|t| is_user_address(*t))?;
        let start = ProcessMemory.u32(table - 8).filter(|n| *n < 0x1_0000)?;
        object(ProcessMemory.ptr(at(of) + u64::from(start) + u64::from(self.offset))?)
    }

    /// O objeto que está nele.
    pub fn get(&self, of: Object) -> Option<Object> {
        object(ProcessMemory.ptr(self.at(of)?)?)
    }
}

/// Copia só os valores de um objeto que fica dentro de outro (`inner`), a partir do campo `first`: cada dono continua com o seu, e o que o
/// jogo escrever num não muda o outro. `None` = um dos dois não o tem, e nada foi escrito.
pub fn copy_values(
    inner: &Slot,
    first: &Slot,
    size: usize,
    from: Object,
    to: Object,
) -> Option<()> {
    let (from, to) = (inner.get(from)?, inner.get(to)?);
    let bytes = ProcessMemory.block(first.at(from)?, size)?;
    ProcessMemory.write(first.at(to)?, &bytes).then_some(())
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

/// Desfaz um [`keep`]. Nunca tira o último dono: aí o objeto fica, porque só o jogo sabe destruí-lo.
///
/// # Safety
/// `of` ainda tem o dono que [`keep`] lhe deu.
pub unsafe fn let_go(of: Object) -> bool {
    // SAFETY: contrato desta função; a contagem fica logo depois do endereço da classe.
    let count = unsafe { AtomicI32::from_ptr(of.cast::<i32>().add(2)) };
    let less = |n: i32| (n > 1).then_some(n - 1);
    count.try_update(AcqRel, Acquire, less).is_ok()
}

/// Uma classe e todas as que vêm dela, para perguntar de qual é um objeto sem guardar o banco.
pub struct Family(HashSet<u64>);

impl Family {
    pub fn of(types: &Db, name: &str) -> Result<Self, String> {
        let tops: Vec<Type> = types.named(name).collect();
        if tops.is_empty() {
            return Err(format!("não achei {name}"));
        }
        let is = |t: &Type| {
            let up = std::iter::successors(Some(*t), |t| types.parent(*t));
            up.take(32).any(|t| tops.contains(&t))
        };
        let all = (1..types.len() as u32).map(Type).filter(is);
        Ok(Self(all.map(|t| types.record(t)).collect()))
    }

    pub fn has(&self, object: Object) -> bool {
        record_of(object).is_some_and(|record| self.0.contains(&record))
    }
}

/// O que está dentro de um objeto, com as duas classes conferidas: `get` só é chamada num da família `outer`, e o que ela devolve só serve se
/// for da `inner`. Pedir isto a outro tipo de objeto lê memória que não é dele, e o jogo cai.
pub fn inside(
    c: Object,
    object: Object,
    outer: &Family,
    get: extern "system-unwind" fn(Object, Object) -> Object,
    inner: &Family,
) -> Option<Object> {
    outer.has(object).then_some(())?;
    Some(get(c, object)).filter(|o| inner.has(*o))
}

/// O registro da classe de um objeto ([`Db::record`]). As classes não mudam de lugar: cada uma só é lida uma vez.
pub fn record_of(object: Object) -> Option<u64> {
    static KNOWN: RwLock<Option<HashMap<u64, u64>>> = RwLock::new(None);
    let class = ProcessMemory.ptr(at(some(object)?))?;
    let known = KNOWN.read().unwrap_or_else(PoisonError::into_inner);
    if let Some(record) = known.as_ref().and_then(|k| k.get(&class)) {
        return Some(*record);
    }
    drop(known);
    let record = ProcessMemory.ptr(class)?;
    // Só se guarda uma classe de verdade: o registro dela aponta de volta.
    if is_user_address(record) && table(record) == Some(class) {
        let mut known = KNOWN.write().unwrap_or_else(PoisonError::into_inner);
        known.get_or_insert_default().insert(class, record);
    }
    Some(record)
}

/// De qual destas famílias é um objeto. Vale a primeira que servir, e cada classe só é procurada uma vez: com dezenas de famílias e
/// centenas de objetos, perguntar a uma por uma levava milissegundos.
pub struct Kinds<T> {
    families: Vec<(Family, T)>,
    known: RefCell<HashMap<u64, Option<T>>>,
}

impl<T: Copy> Kinds<T> {
    pub fn of(types: &Db, names: impl IntoIterator<Item = (String, T)>) -> Result<Self, String> {
        let one = |(name, what): (String, T)| Ok((Family::of(types, &name)?, what));
        let families: Result<_, String> = names.into_iter().map(one).collect();
        Ok(Self::new(families?))
    }

    fn new(families: Vec<(Family, T)>) -> Self {
        Self {
            families,
            known: RefCell::default(),
        }
    }

    pub fn find(&self, object: Object) -> Option<T> {
        let record = record_of(object)?;
        let look = || {
            let mut all = self.families.iter();
            all.find(|(f, _)| f.0.contains(&record)).map(|(_, t)| *t)
        };
        *(self.known.borrow_mut()).entry(record).or_insert_with(look)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn fake(bytes: &mut [u64]) -> Object {
        bytes.as_mut_ptr().cast()
    }

    /// Um registro de classe, a tabela dela, e um objeto que aponta para ela. Nunca são soltos, como os do jogo: [`record_of`] lembra de
    /// cada classe, e o endereço de uma solta poderia voltar noutro teste.
    fn class() -> (&'static mut [u64; 16], &'static mut [u64; 2], [u64; 1]) {
        let record = Box::leak(Box::new([0u64; 16]));
        let class = Box::leak(Box::new([0u64; 2]));
        class[0] = record.as_mut_ptr().expose_provenance() as u64;
        record[TABLE as usize / 8] = class.as_mut_ptr().expose_provenance() as u64;
        let object = [record[TABLE as usize / 8]];
        (record, class, object)
    }

    #[test]
    fn a_class_is_looked_for_once() {
        let (one, kept, mut a) = class();
        let (two, _kept, mut b) = class();
        let (_other, _kept_too, mut c) = class();
        let record = |r: &[u64; 16]| r.as_ptr().expose_provenance() as u64;
        let (one, two) = (record(one), record(two));
        let family = |all: &[u64]| Family(all.iter().copied().collect());
        let kinds = Kinds::new(vec![(family(&[one]), 'a'), (family(&[one, two]), 'b')]);
        assert_eq!(kinds.find(fake(&mut a)), Some('a'), "a primeira que serve");
        assert_eq!(kinds.find(fake(&mut b)), Some('b'));
        assert_eq!(kinds.find(fake(&mut c)), None);
        assert_eq!(kinds.find(std::ptr::null_mut()), None);
        assert!(family(&[one]).has(fake(&mut a)) && !family(&[one]).has(fake(&mut b)));
        // Já conhecida: a classe não é lida de novo.
        kept[0] = 0;
        assert_eq!(record_of(fake(&mut a)), Some(one));
    }

    #[test]
    fn only_the_right_class_is_asked_what_it_holds() {
        use std::sync::atomic::{AtomicUsize, Ordering::Relaxed};
        static ASKED: AtomicUsize = AtomicUsize::new(0);
        /// O segundo número do objeto é o que ele guarda.
        extern "system-unwind" fn held(_: Object, from: Object) -> Object {
            ASKED.fetch_add(1, Relaxed);
            // SAFETY: os objetos deste teste têm dois números.
            unsafe { *from.cast::<Object>().add(1) }
        }
        let (counter, _a, one) = class();
        let (gun, _b, mut two) = class();
        let (_other, _c, three) = class();
        let of = |r: &[u64; 16]| Family([r.as_ptr().expose_provenance() as u64].into());
        let (counters, guns) = (of(counter), of(gun));
        let c = std::ptr::null_mut();
        let gun = fake(&mut two);
        let holds = |class: u64, what: Object| [class, what.expose_provenance() as u64];
        let ask = |mut entry: [u64; 2]| inside(c, fake(&mut entry), &counters, held, &guns);
        assert_eq!(ask(holds(one[0], gun)), Some(gun));
        assert_eq!(ASKED.load(Relaxed), 1);
        // O que há dentro é de outra classe.
        let mut odd = three;
        assert_eq!(ask(holds(one[0], fake(&mut odd))), None);
        assert_eq!(ASKED.load(Relaxed), 2);
        // A entrada é de outra classe, ou não há nenhuma: não se pergunta nada a ela.
        assert_eq!(ask(holds(three[0], gun)), None);
        assert_eq!(inside(c, c, &counters, held, &guns), None);
        assert_eq!(
            ASKED.load(Relaxed),
            2,
            "perguntou a um objeto de outra classe"
        );
    }

    #[test]
    fn what_does_not_point_back_is_not_a_class() {
        let mut other = [7u64; 16];
        let mut class = [other.as_mut_ptr().expose_provenance() as u64];
        let mut object = [class.as_mut_ptr().expose_provenance() as u64];
        let seen = class[0];
        assert_eq!(record_of(fake(&mut object)), Some(seen));
        // Não foi guardada: a mudança aparece.
        std::hint::black_box(&mut class)[0] = 0;
        assert_ne!(record_of(fake(&mut object)), Some(seen));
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
    fn the_values_inside_are_copied_and_each_keeps_its_own_object() {
        // Uma tabela de classe: antes dela, onde começam os campos dos objetos.
        let mut table = [0x10u64, 0];
        let mut record = [0u64; 16];
        record[TABLE as usize / 8] = table[1..].as_mut_ptr().expose_provenance() as u64;
        let record = record.as_mut_ptr().expose_provenance() as u64;
        let slot = |offset| Slot { record, offset };
        let (inner, first) = (slot(0), slot(0));
        // Dentro: o tamanho (8 bytes) e, depois dele, o sorteio e de quem ele é.
        let mut theirs = [0u64, 1, 0x3f99_999a_0000_0001, 0x1111];
        let mut ours = [0u64, 1, 0x3f80_0000_0000_0000, 0x2222];
        let there = theirs.as_mut_ptr().expose_provenance() as u64;
        let here = ours.as_mut_ptr().expose_provenance() as u64;
        let (mut from, mut to, mut none) = ([0u64, 1, there], [0u64, 1, here], [0u64, 1, 0]);
        let done = copy_values(&inner, &first, 8, fake(&mut from), fake(&mut to));
        assert_eq!(done, Some(()));
        let read = |at| {
            ProcessMemory
                .array::<16>(at + 0x10)
                .map(u128::from_le_bytes)
        };
        assert_eq!(read(here), Some(0x2222_u128 << 64 | 0x3f99_999a_0000_0001));
        assert_eq!(read(there), Some(0x1111_u128 << 64 | 0x3f99_999a_0000_0001));
        assert_eq!((from[2], to[2]), (there, here), "cada um com o seu");
        let missing = copy_values(&inner, &first, 8, fake(&mut none), fake(&mut to));
        assert_eq!(missing, None);
    }

    #[test]
    fn only_what_the_game_already_keeps_gets_another_owner() {
        let mut one = [0u64, 1, 0];
        let mut new = [0u64, 0, 0];
        // SAFETY: cabem o cabeçalho e a contagem.
        let kept = unsafe { [keep(one.as_mut_ptr().cast()), keep(new.as_mut_ptr().cast())] };
        assert_eq!(kept, [true, false]);
        assert_eq!((one[1], new[1]), (2, 0));
        // SAFETY: o mesmo; o segundo `let_go` tiraria o último dono.
        let gone = unsafe {
            [
                let_go(one.as_mut_ptr().cast()),
                let_go(one.as_mut_ptr().cast()),
            ]
        };
        assert_eq!((gone, one[1]), ([true, false], 1));
    }
}
