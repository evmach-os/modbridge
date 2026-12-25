//! Busca de assinaturas de bytes (pattern scan) com curingas, no formato usual
//! `"48 8B 05 ?? ?? ?? ?? 48 85 C0"` (`??` ou `?` = qualquer byte).
//!
//! Assinaturas no lugar de offsets fixos fazem o carregador sobreviver a
//! atualizações pequenas dos jogos: o código muda de endereço, mas a sequência de
//! instruções ao redor costuma continuar igual.

use std::fmt;
use std::str::FromStr;

/// Erro ao interpretar um padrão.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum PatternError {
    /// Padrão vazio.
    Empty,
    /// Token que não é byte hexadecimal nem curinga.
    InvalidToken {
        /// Posição do token (0 = primeiro).
        index: usize,
        /// O token.
        token: String,
    },
    /// Só curingas (casaria em qualquer lugar).
    OnlyWildcards,
}

impl fmt::Display for PatternError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            PatternError::Empty => write!(f, "padrão vazio"),
            PatternError::InvalidToken { index, token } => {
                write!(f, "token inválido na posição {index}: {token:?}")
            }
            PatternError::OnlyWildcards => write!(f, "padrão só com curingas"),
        }
    }
}

impl std::error::Error for PatternError {}

/// Erro de busca.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum ScanError {
    /// Nenhuma ocorrência.
    NotFound,
    /// Mais de uma ocorrência (a assinatura precisa ser mais longa).
    Ambiguous(usize),
}

impl fmt::Display for ScanError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            ScanError::NotFound => write!(f, "assinatura não encontrada"),
            ScanError::Ambiguous(n) => write!(f, "assinatura ambígua: {n} ocorrências"),
        }
    }
}

impl std::error::Error for ScanError {}

/// Padrão de bytes com curingas.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Pattern {
    bytes: Vec<Option<u8>>,
    /// Índice do primeiro byte fixo (âncora para acelerar a busca).
    anchor: usize,
}

impl Pattern {
    /// Interpreta `"48 8B ?? ?? 89"`. Aceita maiúsculas/minúsculas e `?`/`??`.
    pub fn parse(s: &str) -> Result<Self, PatternError> {
        let mut bytes = Vec::new();
        for (index, token) in s.split_whitespace().enumerate() {
            if token == "?" || token == "??" {
                bytes.push(None);
                continue;
            }
            if token.len() != 2 {
                return Err(PatternError::InvalidToken {
                    index,
                    token: token.to_string(),
                });
            }
            match u8::from_str_radix(token, 16) {
                Ok(b) => bytes.push(Some(b)),
                Err(_) => {
                    return Err(PatternError::InvalidToken {
                        index,
                        token: token.to_string(),
                    });
                }
            }
        }
        Self::from_bytes(bytes)
    }

    /// Cria a partir de bytes já interpretados (`None` = curinga).
    pub fn from_bytes(bytes: Vec<Option<u8>>) -> Result<Self, PatternError> {
        if bytes.is_empty() {
            return Err(PatternError::Empty);
        }
        let anchor = bytes
            .iter()
            .position(Option::is_some)
            .ok_or(PatternError::OnlyWildcards)?;
        Ok(Self { bytes, anchor })
    }

    /// Tamanho em bytes.
    pub fn len(&self) -> usize {
        self.bytes.len()
    }

    /// Sempre `false` (padrões vazios são rejeitados), mas mantém a API usual.
    pub fn is_empty(&self) -> bool {
        self.bytes.is_empty()
    }

    /// O padrão casa em `haystack[offset..]`?
    pub fn matches_at(&self, haystack: &[u8], offset: usize) -> bool {
        let Some(window) = haystack.get(offset..offset.saturating_add(self.bytes.len())) else {
            return false;
        };
        if window.len() != self.bytes.len() {
            return false;
        }
        self.bytes
            .iter()
            .zip(window)
            .all(|(p, b)| p.is_none_or(|v| v == *b))
    }

    /// Iterador sobre todas as ocorrências (offsets crescentes).
    pub fn find_iter<'a>(&'a self, haystack: &'a [u8]) -> impl Iterator<Item = usize> + 'a {
        let n = self.bytes.len();
        // Quantidade de posições iniciais possíveis (0 se o padrão é maior que os dados).
        let starts = haystack.len().checked_sub(n).map_or(0, |last| last + 1);
        let anchor_byte = self.bytes[self.anchor].unwrap_or(0);
        let anchor = self.anchor;
        (0..starts).filter(move |&start| {
            haystack[start + anchor] == anchor_byte && self.matches_at(haystack, start)
        })
    }

    /// Primeira ocorrência.
    pub fn find(&self, haystack: &[u8]) -> Option<usize> {
        self.find_iter(haystack).next()
    }

    /// Todas as ocorrências.
    pub fn find_all(&self, haystack: &[u8]) -> Vec<usize> {
        self.find_iter(haystack).collect()
    }

    /// Exatamente uma ocorrência (o esperado de uma boa assinatura).
    pub fn find_unique(&self, haystack: &[u8]) -> Result<usize, ScanError> {
        let mut it = self.find_iter(haystack);
        match (it.next(), it.next()) {
            (None, _) => Err(ScanError::NotFound),
            (Some(at), None) => Ok(at),
            (Some(_), Some(_)) => Err(ScanError::Ambiguous(self.find_iter(haystack).count())),
        }
    }
}

impl FromStr for Pattern {
    type Err = PatternError;

    fn from_str(s: &str) -> Result<Self, Self::Err> {
        Pattern::parse(s)
    }
}

impl fmt::Display for Pattern {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        for (i, b) in self.bytes.iter().enumerate() {
            if i > 0 {
                f.write_str(" ")?;
            }
            match b {
                Some(v) => write!(f, "{v:02X}")?,
                None => f.write_str("??")?,
            }
        }
        Ok(())
    }
}

/// Resolve um endereço relativo a RIP (x86-64), comum em `mov rax, [rip+disp32]` e
/// `call rel32`: lê o `i32` em `instr_offset + disp_offset` e soma ao fim da
/// instrução (`instr_offset + instr_len`). Devolve o offset resultante dentro do mesmo
/// espaço de `haystack` (ex.: relativo à base do módulo).
pub fn resolve_rip_relative(
    haystack: &[u8],
    instr_offset: usize,
    disp_offset: usize,
    instr_len: usize,
) -> Option<usize> {
    let at = instr_offset.checked_add(disp_offset)?;
    let raw: [u8; 4] = haystack.get(at..at.checked_add(4)?)?.try_into().ok()?;
    let disp = i64::from(i32::from_le_bytes(raw));
    let next = i64::try_from(instr_offset.checked_add(instr_len)?).ok()?;
    usize::try_from(next.checked_add(disp)?).ok()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_hex_and_wildcards() {
        let p = Pattern::parse("48 8b ?? ? C0").expect("válido");
        assert_eq!(p.len(), 5);
        assert_eq!(p.to_string(), "48 8B ?? ?? C0");
        assert_eq!("90 90".parse::<Pattern>().map(|p| p.len()), Ok(2));
    }

    #[test]
    fn rejects_bad_patterns() {
        assert_eq!(Pattern::parse(""), Err(PatternError::Empty));
        assert_eq!(Pattern::parse("?? ??"), Err(PatternError::OnlyWildcards));
        assert!(matches!(
            Pattern::parse("48 GG"),
            Err(PatternError::InvalidToken { index: 1, .. })
        ));
        assert!(matches!(
            Pattern::parse("488B"),
            Err(PatternError::InvalidToken { index: 0, .. })
        ));
    }

    #[test]
    fn finds_with_wildcards() {
        let hay = [0x00, 0x48, 0x8B, 0x05, 0x11, 0x22, 0x48, 0x8B, 0x0D, 0x33];
        let p = Pattern::parse("48 8B ?? ??").expect("válido");
        assert_eq!(p.find(&hay), Some(1));
        assert_eq!(p.find_all(&hay), vec![1, 6]);
        assert_eq!(p.find_unique(&hay), Err(ScanError::Ambiguous(2)));
        let unique = Pattern::parse("48 8B 0D").expect("válido");
        assert_eq!(unique.find_unique(&hay), Ok(6));
        let missing = Pattern::parse("CC CC").expect("válido");
        assert_eq!(missing.find_unique(&hay), Err(ScanError::NotFound));
    }

    #[test]
    fn leading_wildcard_and_edges() {
        let hay = [0xAA, 0xBB, 0xCC];
        let p = Pattern::parse("?? CC").expect("válido");
        assert_eq!(p.find(&hay), Some(1));
        let longer = Pattern::parse("AA BB CC DD").expect("válido");
        assert_eq!(longer.find(&hay), None, "padrão maior que os dados");
        assert!(!p.matches_at(&hay, 2));
        assert!(!p.matches_at(&hay, usize::MAX));
        assert_eq!(p.find(&[]), None);
    }

    #[test]
    fn rip_relative() {
        // mov rax, [rip+0x10] em 0: 48 8B 05 10 00 00 00 (7 bytes) → 7 + 0x10 = 0x17.
        let hay = [0x48, 0x8B, 0x05, 0x10, 0x00, 0x00, 0x00];
        assert_eq!(resolve_rip_relative(&hay, 0, 3, 7), Some(0x17));
        // deslocamento negativo
        let back = [0xE8, 0xFB, 0xFF, 0xFF, 0xFF];
        assert_eq!(resolve_rip_relative(&back, 0, 1, 5), Some(0));
        assert_eq!(resolve_rip_relative(&back, 3, 1, 5), None, "fora dos dados");
    }
}
