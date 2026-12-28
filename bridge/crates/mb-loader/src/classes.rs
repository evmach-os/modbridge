//! Acha as classes de um jogo em C++ pelo nome, sem endereço fixo: o compilador da Microsoft deixa no executável o nome de cada
//! classe com funções virtuais, ligado à tabela delas.
//!
//! ```text
//!  nome (".?AVPlayer@Jogo@@") ◄─ descrição ◄─ localizador ◄─ tabela[-1]     objeto: [tabela][campos…]
//! ```
//!
//! Um objeto único (`Singleton`) costuma ter o ponteiro numa variável do executável: [`Image::holders`] a encontra.

/// O executável como está na memória, copiado: `bytes[i]` está em `base + i`.
pub struct Image {
    pub base: u64,
    pub bytes: Vec<u8>,
}

/// Do começo da descrição de um tipo até o nome dele.
const NAME: usize = 16;
/// Do começo do localizador até a descrição do tipo e até ele mesmo; todos em distância da base.
const LOCATOR_TYPE: usize = 12;
const LOCATOR_SELF: usize = 20;

impl Image {
    /// A imagem como o Windows a carregaria, a partir do arquivo. `None` = não é um executável de 64 bits inteiro.
    pub fn from_file(file: &[u8]) -> Option<Self> {
        let u32 = |at: usize| Some(u32::from_le_bytes(file.get(at..at + 4)?.try_into().ok()?));
        let u16 = |at: usize| Some(u16::from_le_bytes(file.get(at..at + 2)?.try_into().ok()?));
        let pe = u32(0x3C)? as usize;
        let optional = pe + 24;
        if file.get(pe..pe + 4)? != b"PE\0\0" || u16(optional)? != 0x20B {
            return None;
        }
        let base = u64::from_le_bytes(file.get(optional + 24..optional + 32)?.try_into().ok()?);
        let size = u32(optional + 56)? as usize;
        if size > 1 << 30 {
            return None;
        }
        let mut bytes = vec![0; size];
        let sections = optional + usize::from(u16(pe + 20)?);
        for i in 0..usize::from(u16(pe + 6)?) {
            let [virtual_size, to, raw, from] =
                [8, 12, 16, 20].map(|field| u32(sections + i * 40 + field).map(|v| v as usize));
            let len = virtual_size?.min(raw?);
            let data = file.get(from?..from?.checked_add(len)?)?;
            bytes
                .get_mut(to?..to?.checked_add(len)?)?
                .copy_from_slice(data);
        }
        Some(Self { base, bytes })
    }

    fn u32(&self, at: usize) -> Option<u32> {
        let bytes = self.bytes.get(at..at.checked_add(4)?)?;
        bytes.try_into().ok().map(u32::from_le_bytes)
    }

    fn words(&self) -> impl Iterator<Item = (usize, u64)> {
        self.bytes
            .as_chunks::<8>()
            .0
            .iter()
            .enumerate()
            .map(|(i, w)| (i * 8, u64::from_le_bytes(*w)))
    }

    /// As tabelas (distância da base) da classe de nome completo, como `WorldChrManImp@NS_SPRJ@@`. Só a do próprio objeto, não as
    /// das classes de que ele herda depois da primeira.
    pub fn tables(&self, class: &str) -> Vec<u32> {
        let name = [b".?AV", class.as_bytes(), b"\0"].concat();
        let Some(at) = find(&self.bytes, &name) else {
            return Vec::new();
        };
        let Some(described) = at.checked_sub(NAME).and_then(|d| u32::try_from(d).ok()) else {
            return Vec::new();
        };
        let locators: Vec<u64> = (0..self.bytes.len().saturating_sub(LOCATOR_SELF + 4))
            .step_by(4)
            .filter(|at| {
                self.u32(at + LOCATOR_TYPE) == Some(described)
                    && self.u32(at + LOCATOR_SELF) == Some(*at as u32)
                    // De 64 bits, e da parte do objeto que começa nele.
                    && self.u32(*at) == Some(1)
                    && self.u32(at + 4) == Some(0)
            })
            .map(|at| self.base + at as u64)
            .collect();
        self.words()
            .filter(|(_, w)| locators.contains(w))
            .filter_map(|(at, _)| u32::try_from(at + 8).ok())
            .collect()
    }

    /// As variáveis do executável (distância da base) com o endereço de um objeto que comece por uma dessas tabelas. `read` lê uma
    /// palavra da memória do jogo, ou `None` se o endereço não vale.
    pub fn holders(&self, tables: &[u32], read: impl Fn(u64) -> Option<u64>) -> Vec<u32> {
        let tables: Vec<u64> = tables.iter().map(|t| self.base + u64::from(*t)).collect();
        let own = self.base..self.base + self.bytes.len() as u64;
        self.words()
            .filter(|(_, w)| {
                w % 8 == 0 && (0x1_0000..0x7FFF_FFFF_0000).contains(w) && !own.contains(w)
            })
            .filter(|(_, w)| read(*w).is_some_and(|first| tables.contains(&first)))
            .filter_map(|(at, _)| u32::try_from(at).ok())
            .collect()
    }
}

fn find(bytes: &[u8], what: &[u8]) -> Option<usize> {
    let first = *what.first()?;
    let mut from = 0;
    while let Some(next) = bytes.get(from..)?.iter().position(|b| *b == first) {
        let at = from + next;
        if bytes.get(at..at + what.len())? == what {
            return Some(at);
        }
        from = at + 1;
    }
    None
}

#[cfg(test)]
mod tests {
    use super::*;

    const BASE: u64 = 0x1_4000_0000;

    /// Uma classe `Heroi@Jogo@@` com a descrição em 0x100, o localizador em 0x200, a tabela em 0x308 e o objeto fora, em 0x5000_0000.
    fn image() -> Image {
        let mut bytes = vec![0u8; 0x1000];
        let mut put = |at: usize, what: &[u8]| bytes[at..at + what.len()].copy_from_slice(what);
        put(0x110, b".?AVHeroi@Jogo@@\0");
        for (at, v) in [(0x200, 1u32), (0x20C, 0x100), (0x214, 0x200)] {
            put(at, &v.to_le_bytes());
        }
        // Parecido, mas de outra parte do objeto.
        for (at, v) in [(0x240, 1u32), (0x244, 8), (0x24C, 0x100), (0x254, 0x240)] {
            put(at, &v.to_le_bytes());
        }
        put(0x300, &(BASE + 0x200).to_le_bytes());
        put(0x380, &(BASE + 0x240).to_le_bytes());
        put(0x800, &0x5000_0000u64.to_le_bytes());
        put(0x808, &0x6000_0000u64.to_le_bytes());
        Image { base: BASE, bytes }
    }

    #[test]
    fn a_class_is_found_by_its_name() {
        assert_eq!(image().tables("Heroi@Jogo@@"), [0x308]);
        assert!(image().tables("Vilao@Jogo@@").is_empty());
    }

    #[test]
    fn the_variable_that_holds_the_object_is_found() {
        let image = image();
        let read = |at| match at {
            0x5000_0000 => Some(BASE + 0x308),
            _ => None,
        };
        assert_eq!(image.holders(&image.tables("Heroi@Jogo@@"), read), [0x800]);
    }
}
