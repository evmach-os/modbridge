//! Leitura de executáveis e DLLs de 64 bits do Windows (formato PE), a partir dos bytes do arquivo.
//!
//! Só o que o carregador usa: exports, imports e versão. Arquivo estragado devolve erro ou lista vazia, nunca pânico.

use std::fmt;

/// O arquivo não é um PE de 64 bits que saibamos ler.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct NotPe;

impl fmt::Display for NotPe {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(f, "não é um executável de 64 bits")
    }
}

impl std::error::Error for NotPe {}

/// Uma função exportada. Sem nome, só pode ser usada pelo número.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Export {
    pub ordinal: u16,
    pub name: Option<String>,
}

/// Versão gravada num executável ou DLL.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct Version {
    /// Versão do arquivo (os quatro números, sem o texto).
    pub file: [u16; 4],
    /// Versão do produto.
    pub product: [u16; 4],
    pub description: String,
    pub company: String,
}

struct Section {
    rva: usize,
    size: usize,
    file: usize,
}

/// Arquivo aberto.
pub struct Pe<'a> {
    stamp: (u32, u32),
    bytes: &'a [u8],
    sections: Vec<Section>,
    directories: usize,
    directory_count: usize,
}

const EXPORTS: usize = 0;
const IMPORTS: usize = 1;
const RESOURCES: usize = 2;
const RT_VERSION: u32 = 16;
/// Limites contra arquivos estragados.
const MAX_EXPORTS: usize = 0x1_0000;
const MAX_IMPORTS: usize = 4096;

fn u16_at(b: &[u8], at: usize) -> Option<u16> {
    Some(u16::from_le_bytes(
        b.get(at..at.checked_add(2)?)?.try_into().ok()?,
    ))
}

fn u32_at(b: &[u8], at: usize) -> Option<usize> {
    Some(u32::from_le_bytes(b.get(at..at.checked_add(4)?)?.try_into().ok()?) as usize)
}

impl<'a> Pe<'a> {
    pub fn parse(bytes: &'a [u8]) -> Result<Self, NotPe> {
        Self::try_parse(bytes).ok_or(NotPe)
    }

    fn try_parse(bytes: &'a [u8]) -> Option<Self> {
        if bytes.get(..2)? != b"MZ" {
            return None;
        }
        let pe = u32_at(bytes, 0x3C)?;
        if bytes.get(pe..pe.checked_add(4)?)? != b"PE\0\0" {
            return None;
        }
        let count = u16_at(bytes, pe + 6)? as usize;
        let optional = pe + 24;
        // O cabeçalho de 32 bits é 16 bytes menor.
        let directories = match u16_at(bytes, optional)? {
            0x20B => optional + 112,
            0x10B => optional + 96,
            _ => return None,
        };
        let table = optional + u16_at(bytes, pe + 20)? as usize;
        let sections = (0..count)
            .map(|i| {
                let at = table + i * 40;
                Some(Section {
                    rva: u32_at(bytes, at + 12)?,
                    size: u32_at(bytes, at + 16)?,
                    file: u32_at(bytes, at + 20)?,
                })
            })
            .collect::<Option<Vec<_>>>()?;
        Some(Self {
            bytes,
            sections,
            stamp: (
                u32_at(bytes, pe + 8)? as u32,
                u32_at(bytes, optional + 56)? as u32,
            ),
            directories,
            directory_count: u32_at(bytes, directories - 4)?,
        })
    }

    fn offset(&self, rva: usize) -> Option<usize> {
        let s = self
            .sections
            .iter()
            .find(|s| rva >= s.rva && rva - s.rva < s.size)?;
        s.file.checked_add(rva - s.rva)
    }

    fn directory(&self, index: usize) -> Option<(usize, usize)> {
        if index >= self.directory_count {
            return None;
        }
        let at = self.directories + index * 8;
        let rva = u32_at(self.bytes, at)?;
        (rva != 0).then_some((rva, u32_at(self.bytes, at + 4)?))
    }

    fn text(&self, rva: usize) -> Option<String> {
        let rest = self.bytes.get(self.offset(rva)?..)?;
        let end = rest.iter().take(4096).position(|&b| b == 0)?;
        Some(String::from_utf8_lossy(&rest[..end]).into_owned())
    }

    /// Data da compilação e tamanho na memória: juntos, dizem qual é a versão de um executável que não a informa direito.
    pub fn stamp(&self) -> (u32, u32) {
        self.stamp
    }

    /// Funções exportadas, por número.
    pub fn exports(&self) -> Vec<Export> {
        self.try_exports().unwrap_or_default()
    }

    fn try_exports(&self) -> Option<Vec<Export>> {
        let at = self.offset(self.directory(EXPORTS)?.0)?;
        let field = |i: usize| u32_at(self.bytes, at + i);
        let base = field(16)?;
        let functions = field(20)?.min(MAX_EXPORTS);
        let names = field(24)?.min(MAX_EXPORTS);
        let addresses = self.offset(field(28)?)?;
        let mut found: Vec<Option<Export>> = (0..functions)
            .map(|i| {
                let used = u32_at(self.bytes, addresses + i * 4)? != 0;
                used.then(|| Export {
                    ordinal: (base + i) as u16,
                    name: None,
                })
            })
            .collect();
        if names > 0 {
            let name_table = self.offset(field(32)?)?;
            let index_table = self.offset(field(36)?)?;
            for i in 0..names {
                let index = u16_at(self.bytes, index_table + i * 2)? as usize;
                let name = self.text(u32_at(self.bytes, name_table + i * 4)?)?;
                if let Some(Some(export)) = found.get_mut(index) {
                    // Dois nomes para a mesma função: cada um vira uma entrada.
                    if export.name.is_none() {
                        export.name = Some(name);
                    } else {
                        let ordinal = export.ordinal;
                        found.push(Some(Export {
                            ordinal,
                            name: Some(name),
                        }));
                    }
                }
            }
        }
        Some(found.into_iter().flatten().collect())
    }

    /// Nomes das DLLs importadas, na ordem em que o Windows as carrega.
    pub fn imports(&self) -> Vec<String> {
        let Some(at) = self
            .directory(IMPORTS)
            .and_then(|(rva, _)| self.offset(rva))
        else {
            return Vec::new();
        };
        (0..MAX_IMPORTS)
            .map_while(|i| u32_at(self.bytes, at + i * 20 + 12).filter(|&rva| rva != 0))
            .filter_map(|rva| self.text(rva))
            .collect()
    }

    /// Versão do arquivo.
    pub fn version(&self) -> Option<Version> {
        let root = self.offset(self.directory(RESOURCES)?.0)?;
        // Três níveis: tipo, nome e idioma. Basta o primeiro de cada um.
        let names = self.entry(root, Some(RT_VERSION))?;
        let languages = self.entry(root + (names & 0x7FFF_FFFF), None)?;
        let data = root + self.entry(root + (languages & 0x7FFF_FFFF), None)?;
        let start = self.offset(u32_at(self.bytes, data)?)?;
        let size = u32_at(self.bytes, data + 4)?;
        Version::from_resource(self.bytes.get(start..start.checked_add(size)?)?)
    }

    fn entry(&self, directory: usize, id: Option<u32>) -> Option<usize> {
        let named = u16_at(self.bytes, directory + 12)? as usize;
        let numbered = u16_at(self.bytes, directory + 14)? as usize;
        (0..named + numbered)
            .map(|i| directory + 16 + i * 8)
            .find(|&at| id.is_none_or(|id| u32_at(self.bytes, at) == Some(id as usize)))
            .and_then(|at| u32_at(self.bytes, at + 4))
    }
}

impl Version {
    /// Interpreta o conteúdo do recurso `VS_VERSIONINFO`.
    pub fn from_resource(data: &[u8]) -> Option<Self> {
        let fixed = data
            .windows(4)
            .position(|w| w == [0xBD, 0x04, 0xEF, 0xFE])?;
        let quad = |at: usize| -> Option<[u16; 4]> {
            let (high, low) = (u32_at(data, at)?, u32_at(data, at + 4)?);
            Some([
                (high >> 16) as u16,
                high as u16,
                (low >> 16) as u16,
                low as u16,
            ])
        };
        Some(Self {
            file: quad(fixed + 8)?,
            product: quad(fixed + 16)?,
            description: string_value(data, "FileDescription"),
            company: string_value(data, "CompanyName"),
        })
    }
}

/// Texto que segue o nome `key` no recurso de versão (UTF-16, alinhado em 4 bytes).
fn string_value(data: &[u8], key: &str) -> String {
    let words: Vec<u16> = data
        .as_chunks::<2>()
        .0
        .iter()
        .map(|c| u16::from_le_bytes(*c))
        .collect();
    let key: Vec<u16> = key.encode_utf16().chain([0]).collect();
    let Some(at) = words.windows(key.len()).position(|w| w == key) else {
        return String::new();
    };
    let start = (at + key.len()).next_multiple_of(2);
    let value: Vec<u16> = words
        .iter()
        .skip(start)
        .copied()
        .take_while(|&c| c != 0)
        .collect();
    String::from_utf16_lossy(&value).trim().to_string()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn garbage_is_refused_without_panic() {
        assert!(Pe::parse(b"").is_err());
        assert!(Pe::parse(b"MZ").is_err());
        assert!(Pe::parse(&[0xFF; 512]).is_err());
        assert_eq!(Version::from_resource(&[0; 64]), None);
    }

    #[cfg(windows)]
    #[test]
    fn reads_a_system_dll_and_survives_truncation() {
        let root = std::env::var("SystemRoot").unwrap();
        // Os de 32 bits ficam em `SysWOW64`.
        for folder in ["System32", "SysWOW64"] {
            reads(&std::fs::read(format!("{root}\\{folder}\\hid.dll")).unwrap());
        }
    }

    #[cfg(windows)]
    fn reads(bytes: &[u8]) {
        let pe = Pe::parse(bytes).unwrap();
        let exports = pe.exports();
        assert!(
            exports
                .iter()
                .any(|e| e.name.as_deref() == Some("HidD_GetHidGuid"))
        );
        assert!(!pe.imports().is_empty());
        let version = pe.version().unwrap();
        assert_eq!(version.company, "Microsoft Corporation");
        assert!(version.file[0] >= 10);

        for cut in (0..bytes.len()).step_by(97) {
            if let Ok(pe) = Pe::parse(&bytes[..cut]) {
                let _ = (pe.exports(), pe.imports(), pe.version());
            }
        }
    }
}
