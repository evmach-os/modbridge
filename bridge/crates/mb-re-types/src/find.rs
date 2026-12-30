//! Onde está cada coisa do motor, pelas marcas que ele deixa no executável. Só leitura: serve também sobre o arquivo.

use std::collections::HashMap;
use std::hash::Hash;

use mb_loader::Pattern;
use mb_loader::memory::u32_at;

use crate::db::MARK;
use crate::morphs::Morphs;

/// Tudo como distância do começo do executável.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Places {
    /// O banco de tipos.
    pub types: u64,
    /// De onde as funções do banco são contadas.
    pub code: u64,
    /// A variável com o ambiente das funções do jogo.
    pub context: u64,
    /// `(ambiente, -1) -> o da thread`.
    pub thread: u64,
    /// A variável com o objeto do programa (`via.Application`).
    pub application: u64,
    /// Nesse objeto: a lista de etapas do quadro, e quantas são.
    pub stages: u64,
    pub stage_count: u64,
    /// O que o motor chama com o ambiente da thread ao entrar nas funções do jogo e ao sair delas.
    pub enter: u64,
    pub leave: Leave,
    /// As cópias das malhas que se deformam. Só o desenho de dois olhos precisa delas: sem elas, o resto continua valendo.
    pub morphs: Option<Morphs>,
}

/// Ao sair por último, nesta ordem.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Leave {
    /// Só quando ficou um erro sem tratar.
    pub error: u64,
    /// Solta os objetos criados lá dentro.
    pub objects: u64,
    pub end: u64,
}

/// O mesmo endereço em tantos lugares não é acaso.
const SURE: usize = 10;

pub(crate) fn all<'a>(text: &'a [u8], pattern: &str) -> impl Iterator<Item = &'a [u8]> + use<'a> {
    let pattern = Pattern::parse(pattern).expect("padrão fixo");
    let found: Vec<usize> = pattern.find_iter(text).collect();
    found.into_iter().map(|at| &text[at..])
}

fn number(bytes: &[u8], at: usize) -> i32 {
    i32::from_le_bytes(std::array::from_fn(|i| bytes[at + i]))
}

/// O maior trecho de código. O cabeçalho não serve para isto: a proteção do jogo põe nele o trecho dela.
fn code(image: &[u8]) -> Option<&[u8]> {
    const EXECUTABLE: u32 = 0x2000_0000;
    let pe = u32_at(image, 0x3C)? as usize;
    let half = |at| u32_at(image, at).map(|v| (v & 0xFFFF) as usize);
    let first = pe + 24 + half(pe + 20)?;
    let sections = (0..half(pe + 6)?).filter_map(|i| {
        let field = |at| u32_at(image, first + i * 40 + at);
        let (len, start) = (field(8)? as usize, field(12)? as usize);
        let bytes = image.get(start..start.checked_add(len)?)?;
        (field(36)? & EXECUTABLE != 0).then_some(bytes)
    });
    sections.max_by_key(|bytes| bytes.len())
}

/// `image` é o executável como fica na memória.
pub fn places(image: &[u8]) -> Result<Places, String> {
    let code = code(image).ok_or("o executável está incompleto")?;
    let place = |bytes: &[u8]| (bytes.as_ptr().addr() - image.as_ptr().addr()) as i64;
    let to = |bytes: &[u8], at: usize| place(bytes) + at as i64 + 4 + i64::from(number(bytes, at));

    let morphs = Morphs::find(code, to);
    let types = (0..image.len().saturating_sub(MARK.len()))
        .step_by(16)
        .find(|at| image[*at..].starts_with(&MARK))
        .ok_or("não achei o banco de tipos da versão 71")? as u64;

    let from = all(
        code,
        "85 C9 75 03 33 C0 C3 48 63 C1 48 8D 0D ?? ?? ?? ?? 48 03 C1 C3",
    );
    let from = from.map(|b| to(b, 13)).next();
    let from = from.ok_or("não achei de onde as funções são contadas")?;

    let context = all(code, "48 8B 0D ?? ?? ?? ?? BA FF FF FF FF E8 ?? ?? ?? ??");
    let context = often(context.map(|b| (to(b, 3), to(b, 13))));
    let (context, thread) = context.ok_or("não achei o ambiente das funções")?;

    // A função que acrescenta uma etapa: lê quantas há, acha a lista e zera um lugar de 0xD0 bytes.
    let adds = all(
        code,
        "44 8B ?? ?? ?? 00 00 4C 8D ?? ?? ?? 00 00 41 8B ?? 48 8B ?? 33 ?? 41 B8 D0 00 00 00",
    );
    let adds = adds.map(|b| (place(b), number(b, 3) as u64, number(b, 10) as u64));
    let adds = adds.filter(|(_, count, list)| list % 8 == 0 && *count < *list && *list < 0x5000);
    let (add, stage_count, stages) = one(adds).ok_or("não achei a lista de etapas")?;

    // A variável com o programa: quem pede uma etapa a põe em `rcx` logo antes de chamar.
    let start = (add - 0x40..add).rev().find(|at| {
        let at = *at as usize;
        image[at..].starts_with(&[0x48, 0x89, 0x5C, 0x24, 0x08]) && image[at - 1] == 0xCC
    });
    let start = start.ok_or("não achei o começo da função das etapas")?;
    let calls = all(code, "E8 ?? ?? ?? ??").filter(|b| to(b, 1) == start);
    let calls = calls.filter_map(|b| {
        let end = place(b) as usize;
        let before = image.get(end.checked_sub(96)?..end)?;
        let at = before.windows(3).rposition(|w| w == [0x48, 0x8B, 0x0D])?;
        (at + 7 <= before.len()).then(|| to(&before[at..], 3))
    });
    let application = one(calls).ok_or("não achei o objeto do programa")?;

    // Quem entra nas funções do jogo conta mais um em `ambiente + 0x78`, e quem sai conta menos um.
    let enters = all(code, "83 78 78 00 75 08 48 8B C8 E8 ?? ?? ?? ?? FF 43 78");
    let enter = often(enters.map(|b| to(b, 10))).ok_or("não achei a entrada nas funções")?;
    let leaves = all(
        code,
        "83 6B 78 01 75 ?? 48 8B 43 50 48 83 78 18 00 74 08 48 8B CB E8 ?? ?? ?? ?? 48 8B CB E8 ?? ?? ?? ?? 48 8B CB E8",
    );
    let leaves = leaves.filter(|b| b.len() > 41);
    let leave = often(leaves.map(|b| [21, 29, 37].map(|at| to(b, at))));
    let [error, objects, end] = leave.ok_or("não achei a saída das funções")?;

    let all = [
        from,
        context,
        thread,
        application,
        enter,
        error,
        objects,
        end,
    ]
    .map(u64::try_from);
    let [
        Ok(code),
        Ok(context),
        Ok(thread),
        Ok(application),
        Ok(enter),
        Ok(error),
        Ok(objects),
        Ok(end),
    ] = all
    else {
        return Err("um endereço do motor caiu fora do executável".into());
    };
    Ok(Places {
        types,
        code,
        context,
        thread,
        application,
        stages,
        stage_count,
        enter,
        leave: Leave {
            error,
            objects,
            end,
        },
        morphs,
    })
}

/// O primeiro valor que se repete o bastante.
fn often<T: Eq + Hash + Copy>(mut all: impl Iterator<Item = T>) -> Option<T> {
    let mut seen: HashMap<T, usize> = HashMap::new();
    all.find(|value| {
        let count = seen.entry(*value).or_default();
        *count += 1;
        *count > SURE
    })
}

/// O valor, se todos forem o mesmo.
pub(crate) fn one<T: PartialEq>(mut all: impl Iterator<Item = T>) -> Option<T> {
    let first = all.next()?;
    all.all(|other| other == first).then_some(first)
}
