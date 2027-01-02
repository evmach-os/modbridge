//! O banco de tipos, versão 71. É copiado inteiro uma vez (uns 50 MB): achar tudo o que se quer e soltar.

use std::collections::HashMap;

use mb_loader::memory::{Memory, u32_at, u64_at};

/// `TDB\0` e a versão.
pub const MARK: [u8; 8] = *b"TDB\0\x47\0\0\0";

const TYPE: usize = 0x48;
const TYPE_IMPL: usize = 0x30;
const METHOD: usize = 12;
const METHOD_IMPL: usize = 12;
const FIELD: usize = 8;
const FIELD_IMPL: usize = 12;
const PARAM: usize = 12;

const STATIC: u16 = 0x10;
/// O maior número de parâmetros de uma função que faz sentido.
const MANY: usize = 64;

/// Um tipo, pelo número dele no banco.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub struct Type(pub u32);

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Method {
    pub name: String,
    /// O endereço da função. `None` = sem código próprio, ou o motor ainda não o preencheu.
    pub address: Option<u64>,
    pub is_static: bool,
    /// O lugar na tabela de funções da classe. Negativo = não é virtual.
    pub slot: i16,
    pub params: Vec<Type>,
    pub returns: Type,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Field {
    pub name: String,
    /// A partir dos campos da classe que o declara, sem contar os das classes de cima.
    pub offset: u32,
    pub is_static: bool,
    pub of: Type,
}

pub struct Db {
    types: Vec<u8>,
    type_impls: Vec<u8>,
    methods: Vec<u8>,
    method_impls: Vec<u8>,
    fields: Vec<u8>,
    field_impls: Vec<u8>,
    params: Vec<u8>,
    /// Onde está o valor de cada constante, em `bytes`.
    inits: Vec<u8>,
    text: Vec<u8>,
    bytes: Vec<u8>,
    /// Onde está a tabela dos tipos na memória do jogo.
    records: u64,
    /// De onde as funções são contadas.
    code: u64,
    assumed: bool,
    /// O último nome (sem o do espaço) → os tipos.
    names: HashMap<String, Vec<u32>>,
}

/// Bits `from..from + len` de um número.
fn bits(value: u64, from: u32, len: u32) -> usize {
    ((value >> from) & ((1 << len) - 1)) as usize
}

fn word(block: &[u8], size: usize, index: usize, at: usize) -> Option<u32> {
    u32_at(block, index.checked_mul(size)?.checked_add(at)?)
}

fn wide(block: &[u8], size: usize, index: usize, at: usize) -> Option<u64> {
    u64_at(block, index.checked_mul(size)?.checked_add(at)?)
}

impl Db {
    /// Copia o banco que começa em `at`. `code` é de onde o motor conta as funções ([`crate::find::Places::code`]).
    pub fn load(memory: &impl Memory, at: u64, code: u64) -> Result<Self, String> {
        if memory.array::<8>(at) != Some(MARK) {
            return Err("não é o banco de tipos da versão 71".into());
        }
        let bad = || "o banco de tipos está incompleto".to_string();
        let count = |i: u64| memory.u32(at + i * 4).map(|n| n as usize);
        // No arquivo, cada tabela é contada do começo do banco; com o jogo aberto, é um endereço.
        let place = |i: u64| {
            let from = memory.u64(at + 0x58 + i * 8)?;
            Some(if from < at { at + from } else { from })
        };
        let table = |i: u64, size: usize, count: Option<usize>| {
            memory.block(place(i)?, size.checked_mul(count?)?)
        };
        let load = || {
            Some(Self {
                types: table(1, TYPE, count(3))?,
                type_impls: table(2, TYPE_IMPL, count(6))?,
                methods: table(3, METHOD, count(4))?,
                method_impls: table(4, METHOD_IMPL, count(8))?,
                fields: table(5, FIELD, count(5))?,
                field_impls: table(6, FIELD_IMPL, count(7))?,
                params: table(10, PARAM, count(12))?,
                inits: table(12, 4, count(14))?,
                text: table(15, 1, count(20))?,
                bytes: table(16, 1, count(21))?,
                records: place(1)?,
                code,
                assumed: false,
                names: HashMap::new(),
            })
        };
        let mut db = load().ok_or_else(bad)?;
        for i in 1..(db.types.len() / TYPE) as u32 {
            let name = db.type_name(i as usize).ok_or_else(bad)?.to_string();
            db.names.entry(name).or_default().push(i);
        }
        Ok(db)
    }

    /// Só para os testes que leem o arquivo do jogo: lá as funções do motor ainda não têm endereço, e uma busca pararia na primeira delas sem
    /// conferir o resto. Aqui todas têm um, que não serve para chamar.
    pub fn assuming_code(self) -> Self {
        Self {
            assumed: true,
            ..self
        }
    }

    fn text(&self, at: usize) -> Option<&str> {
        let rest = self.text.get(at..)?;
        let end = rest.iter().position(|b| *b == 0)?;
        std::str::from_utf8(&rest[..end]).ok()
    }

    fn implementation(&self, i: usize) -> Option<usize> {
        Some(bits(wide(&self.types, TYPE, i, 8)?, 38, 18))
    }

    fn type_name(&self, i: usize) -> Option<&str> {
        self.text(word(&self.type_impls, TYPE_IMPL, self.implementation(i)?, 0)? as usize)
    }

    /// O tipo dentro do qual este foi declarado.
    fn outer(&self, i: usize) -> Option<usize> {
        let outer = bits(wide(&self.types, TYPE, i, 0)?, 38, 19);
        (outer != 0 && outer != i).then_some(outer)
    }

    /// A classe de cima.
    pub fn parent(&self, of: Type) -> Option<Type> {
        let parent = bits(wide(&self.types, TYPE, of.0 as usize, 0)?, 19, 19);
        (parent != 0 && parent != of.0 as usize).then_some(Type(parent as u32))
    }

    /// O nome inteiro: `espaço.Tipo`, ou `espaço.Tipo.TipoDeDentro`. Sem os tipos entre `<` e `>` de um genérico.
    pub fn name(&self, of: Type) -> Option<String> {
        let mut i = of.0 as usize;
        let mut name = self.type_name(i)?.to_string();
        for _ in 0..8 {
            let Some(outer) = self.outer(i) else { break };
            name = format!("{}.{name}", self.type_name(outer)?);
            i = outer;
        }
        let space = word(&self.type_impls, TYPE_IMPL, self.implementation(i)?, 4)?;
        let space = self.text(space as usize)?;
        Some(if space.is_empty() {
            name
        } else {
            format!("{space}.{name}")
        })
    }

    /// Um tipo pelo nome inteiro. De um genérico, qualquer um deles.
    pub fn find(&self, name: &str) -> Option<Type> {
        self.named(name).next()
    }

    /// Todos os tipos com este nome: uma classe genérica tem um para cada coisa que guarda, e o nome não diz qual.
    pub fn named<'a>(&'a self, name: &'a str) -> impl Iterator<Item = Type> + 'a {
        let last = name.rsplit('.').next().unwrap_or_default();
        let same = self.names.get(last).into_iter().flatten();
        same.map(|i| Type(*i))
            .filter(move |t| self.name(*t).as_deref() == Some(name))
    }

    /// O endereço da linha do tipo na tabela. É por ela que um objeto do jogo diz o que ele é.
    pub fn record(&self, of: Type) -> u64 {
        self.records + u64::from(of.0) * TYPE as u64
    }

    /// O contrário de [`Self::record`].
    pub fn at_record(&self, at: u64) -> Option<Type> {
        let from = at.checked_sub(self.records)?;
        let index = from / TYPE as u64;
        (from % TYPE as u64 == 0 && index < self.len() as u64).then_some(Type(index as u32))
    }

    /// Onde ficam os registros de todos os tipos.
    pub fn records(&self) -> std::ops::Range<u64> {
        self.records..self.records + self.types.len() as u64
    }

    /// Onde começam, num objeto, os campos que esta classe declara. Só com o jogo aberto.
    #[cfg(windows)]
    pub fn fields_at(&self, of: Type) -> Option<u64> {
        let memory = &mb_loader::memory::ProcessMemory;
        // A tabela da classe só é criada no primeiro uso: por isso é lida na hora.
        let table = memory.ptr(self.record(of) + 0x40)?;
        memory
            .u32(table - 8)
            .map(u64::from)
            .filter(|at| *at < 0x10000)
    }

    /// O número de uma função na tabela da classe, para [`crate::virtuals::entry`]. `None` = não existe, ou não é virtual.
    pub fn slot(&self, class: &str, name: &str) -> Option<i16> {
        let all = self.methods(self.find(class)?);
        let found = all.into_iter().find(|m| m.name == name)?.slot;
        (found >= 0).then_some(found)
    }

    /// As funções declaradas no tipo, sem as das classes de cima.
    pub fn methods(&self, of: Type) -> Vec<Method> {
        let i = of.0 as usize;
        let range = || {
            let first = bits(wide(&self.types, TYPE, i, 0x20)?, 22, 22);
            let count = word(&self.type_impls, TYPE_IMPL, self.implementation(i)?, 0x18)? & 0xFFFF;
            Some(first..first + if first == 0 { 0 } else { count as usize })
        };
        let all = range().into_iter().flatten();
        all.filter_map(|i| self.method_at(i)).collect()
    }

    fn method_at(&self, i: usize) -> Option<Method> {
        let ids = wide(&self.methods, METHOD, i, 0)?;
        let offset = word(&self.methods, METHOD, i, 8)? as i32;
        let implementation = bits(ids, 32, 19);
        let list = bits(ids, 19, 13) | bits(ids, 51, 13) << 13;
        let count = (u32_at(&self.bytes, list)? & 0xFFFF) as usize;
        // Cada parâmetro, e também o que a função devolve, é uma linha da tabela deles.
        let param = |at: usize| {
            let i = u32_at(&self.bytes, at)? as usize;
            Some(Type(word(&self.params, PARAM, i, 8)? & 0x7_FFFF))
        };
        let params = (0..count.min(MANY)).map(|n| param(list + 8 + n * 4));
        let flags = word(&self.method_impls, METHOD_IMPL, implementation, 4)? as u16;
        let name = word(&self.method_impls, METHOD_IMPL, implementation, 8)?;
        Some(Method {
            name: self.text(name as usize)?.into(),
            address: (offset != 0 || self.assumed)
                .then(|| self.code.wrapping_add_signed(offset.into())),
            is_static: flags & STATIC != 0,
            slot: (word(&self.method_impls, METHOD_IMPL, implementation, 0)? >> 16) as i16,
            params: params.collect::<Option<_>>()?,
            returns: param(list + 4)?,
        })
    }

    /// O endereço da função `name` do tipo `of`, nele ou numa classe de cima. Com duas de mesmo nome, `params` escolhe pelos nomes
    /// dos tipos; vazio = a única sem parâmetros, ou a única que houver.
    pub fn address(&self, of: &str, name: &str, params: &[&str]) -> Result<u64, String> {
        let shown = format!("{of}.{name}");
        let mut at = self.find(of).ok_or_else(|| format!("não achei {of}"))?;
        for _ in 0..32 {
            let mut same: Vec<Method> = self.methods(at);
            same.retain(|m| m.name == name);
            let wanted = |m: &Method| {
                m.params.len() == params.len()
                    && (m.params.iter().zip(params))
                        .all(|(t, n)| self.name(*t).as_deref() == Some(n))
            };
            let found = match &same[..] {
                [] => match self.parent(at) {
                    Some(parent) => {
                        at = parent;
                        continue;
                    }
                    None => break,
                },
                [one] if params.is_empty() => Some(one),
                all => all.iter().find(|m| wanted(m)),
            };
            let found = found.ok_or_else(|| format!("{shown}: outros parâmetros"))?;
            return (found.address).ok_or_else(|| format!("{shown}: sem código"));
        }
        Err(format!("não achei {shown}"))
    }

    /// Os campos declarados no tipo, sem os das classes de cima.
    pub fn fields(&self, of: Type) -> Vec<Field> {
        let i = of.0 as usize;
        let range = || {
            let first = bits(wide(&self.types, TYPE, i, 0x20)?, 44, 19);
            let count = bits(
                wide(&self.type_impls, TYPE_IMPL, self.implementation(i)?, 0x10)?,
                33,
                24,
            );
            Some(first..first + if first == 0 { 0 } else { count })
        };
        let all = range().into_iter().flatten();
        all.filter_map(|i| self.field_at(i)).collect()
    }

    fn field_at(&self, i: usize) -> Option<Field> {
        let ids = wide(&self.fields, FIELD, i, 0)?;
        let implementation = bits(ids, 19, 19);
        let part = |at| word(&self.field_impls, FIELD_IMPL, implementation, at);
        Some(Field {
            name: self.text((part(8)? & 0xFFF_FFFF) as usize)?.into(),
            offset: part(4)? & 0x3FF_FFFF,
            is_static: (part(0)? >> 17) as u16 & STATIC != 0,
            of: Type(bits(ids, 38, 19) as u32),
        })
    }

    /// Os nomes e os valores de um `enum`.
    pub fn constants(&self, of: &str) -> Vec<(String, i64)> {
        let Some(of) = self.find(of) else {
            return Vec::new();
        };
        let i = of.0 as usize;
        let first = wide(&self.types, TYPE, i, 0x20).map_or(0, |v| bits(v, 44, 19));
        let all = self.fields(of).into_iter().enumerate();
        all.filter(|(_, f)| f.is_static && f.of == of)
            .filter_map(|(n, f)| Some((f.name, self.initial(first + n)?)))
            .collect()
    }

    /// O valor escrito no banco para um campo constante, de 4 bytes.
    fn initial(&self, field: usize) -> Option<i64> {
        let ids = wide(&self.fields, FIELD, field, 0)?;
        let implementation = bits(ids, 19, 19);
        let part = |at| word(&self.field_impls, FIELD_IMPL, implementation, at);
        // O número da constante vem em três pedaços.
        let index = (part(4)? >> 26) | (part(8)? >> 28) << 6 | (bits(ids, 57, 6) as u32) << 10;
        let at = word(&self.inits, 4, index as usize, 0)?;
        u32_at(&self.bytes, at as usize).map(|v| i64::from(v as i32))
    }

    pub fn field(&self, of: &str, name: &str) -> Result<Field, String> {
        let at = self.find(of).ok_or_else(|| format!("não achei {of}"))?;
        let mut all = self.fields(at).into_iter();
        all.find(|f| f.name == name)
            .ok_or_else(|| format!("não achei o campo {of}.{name}"))
    }

    /// Quantos tipos há.
    pub fn len(&self) -> usize {
        self.types.len() / TYPE
    }

    pub fn is_empty(&self) -> bool {
        self.types.is_empty()
    }
}
