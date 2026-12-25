//! Hooks próprios: localizar funções do jogo por assinatura e desviar a execução.
//!
//! Fluxo planejado (x86-64):
//! 1. [`HookSpec`] descreve a função alvo por assinatura (pattern) + deslocamento, nunca
//!    por endereço fixo;
//! 2. [`resolve`] encontra o endereço na seção `.text` do módulo do jogo (aqui já é
//!    real: usa o [`Pattern`](crate::pattern_scan::Pattern));
//! 3. um [`Hook`] instala um desvio inline (salva os bytes originais, escreve um `jmp`
//!    para o nosso código e monta um trampolim com as instruções copiadas).
//!
//! TODO(fase-8, comum): implementar o hook inline x86-64 (decodificador de tamanho de
//! instrução, trampolim, `VirtualProtect`/`FlushInstructionCache`, suspensão das
//! outras threads durante a escrita) e o desinstalar seguro.

use std::fmt;

use crate::pattern_scan::{Pattern, PatternError, ScanError, resolve_rip_relative};

/// Descrição de uma função a enganchar.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct HookSpec {
    /// Nome para logs (ex.: `"osiris::event"`).
    pub name: &'static str,
    /// Módulo que contém a função (ex.: `"bg3.exe"`).
    pub module: &'static str,
    /// Assinatura de bytes (ex.: `"48 89 5C 24 ?? 57 48 83 EC 20"`).
    pub pattern: &'static str,
    /// Deslocamento somado à ocorrência (para cair no início da função).
    pub offset: isize,
    /// Se a assinatura aponta para uma instrução com endereço relativo a RIP, como
    /// resolvê-lo: `(deslocamento do disp32 na instrução, tamanho da instrução)`.
    pub rip_relative: Option<(usize, usize)>,
}

/// Erro de hook.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum HookError {
    /// Assinatura inválida.
    BadPattern(String),
    /// Assinatura não encontrada no módulo.
    NotFound(String),
    /// Assinatura com várias ocorrências.
    Ambiguous(String, usize),
    /// Endereço resolvido fora do módulo.
    OutOfRange(String),
    /// Ainda não implementado nesta plataforma/fase.
    Unsupported(String),
}

impl fmt::Display for HookError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            HookError::BadPattern(m) => write!(f, "assinatura inválida: {m}"),
            HookError::NotFound(n) => write!(f, "assinatura de {n} não encontrada"),
            HookError::Ambiguous(n, c) => write!(f, "assinatura de {n} ambígua ({c} ocorrências)"),
            HookError::OutOfRange(n) => write!(f, "endereço de {n} fora do módulo"),
            HookError::Unsupported(m) => write!(f, "não suportado: {m}"),
        }
    }
}

impl std::error::Error for HookError {}

impl From<PatternError> for HookError {
    fn from(e: PatternError) -> Self {
        HookError::BadPattern(e.to_string())
    }
}

/// Resolve o endereço absoluto da função descrita por `spec`.
///
/// `text` são os bytes da seção de código do módulo e `text_base` o endereço onde essa
/// seção começa na memória do processo.
pub fn resolve(spec: &HookSpec, text_base: usize, text: &[u8]) -> Result<usize, HookError> {
    let pattern = Pattern::parse(spec.pattern)?;
    let found = pattern.find_unique(text).map_err(|e| match e {
        ScanError::NotFound => HookError::NotFound(spec.name.to_string()),
        ScanError::Ambiguous(n) => HookError::Ambiguous(spec.name.to_string(), n),
    })?;
    let at = found
        .checked_add_signed(spec.offset)
        .ok_or_else(|| HookError::OutOfRange(spec.name.to_string()))?;
    let local = match spec.rip_relative {
        Some((disp_offset, instr_len)) => resolve_rip_relative(text, at, disp_offset, instr_len)
            .ok_or_else(|| HookError::OutOfRange(spec.name.to_string()))?,
        None => at,
    };
    text_base
        .checked_add(local)
        .ok_or_else(|| HookError::OutOfRange(spec.name.to_string()))
}

/// Um desvio instalável.
pub trait Hook {
    /// Descrição do alvo.
    fn spec(&self) -> &HookSpec;
    /// Instala o desvio no endereço resolvido.
    fn install(&mut self, target: usize) -> Result<(), HookError>;
    /// Remove o desvio e restaura os bytes originais.
    fn uninstall(&mut self) -> Result<(), HookError>;
    /// Está instalado?
    fn is_installed(&self) -> bool;
}

/// Hook inline x86-64 (esqueleto).
#[derive(Debug, Clone)]
pub struct InlineHook {
    spec: HookSpec,
    /// Endereço da nossa função (destino do desvio).
    detour: usize,
    target: Option<usize>,
    original: Vec<u8>,
}

impl InlineHook {
    /// Cria o hook (ainda não instalado).
    pub fn new(spec: HookSpec, detour: usize) -> Self {
        Self {
            spec,
            detour,
            target: None,
            original: Vec::new(),
        }
    }

    /// Endereço do desvio.
    pub fn detour(&self) -> usize {
        self.detour
    }

    /// Bytes originais salvos (vazio enquanto não instalado).
    pub fn original_bytes(&self) -> &[u8] {
        &self.original
    }
}

impl Hook for InlineHook {
    fn spec(&self) -> &HookSpec {
        &self.spec
    }

    fn install(&mut self, target: usize) -> Result<(), HookError> {
        // TODO(fase-8, comum): copiar as instruções inteiras que cobrem 14 bytes (jmp
        // absoluto), montar o trampolim, trocar a proteção da página e escrever o jmp.
        let _ = target;
        Err(HookError::Unsupported(format!(
            "hook inline de {} ainda não implementado (fase 8)",
            self.spec.name
        )))
    }

    fn uninstall(&mut self) -> Result<(), HookError> {
        // TODO(fase-8, comum): restaurar `self.original` em `self.target`.
        if self.target.is_none() {
            return Ok(());
        }
        Err(HookError::Unsupported(
            "desinstalar hook inline ainda não implementado (fase 8)".to_string(),
        ))
    }

    fn is_installed(&self) -> bool {
        self.target.is_some()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const SPEC: HookSpec = HookSpec {
        name: "teste",
        module: "jogo.exe",
        pattern: "48 89 5C 24 ?? 57",
        offset: 0,
        rip_relative: None,
    };

    #[test]
    fn resolves_absolute_address() {
        let text = [0x90, 0x90, 0x48, 0x89, 0x5C, 0x24, 0x08, 0x57, 0xC3];
        assert_eq!(resolve(&SPEC, 0x1000, &text), Ok(0x1002));
        let shifted = HookSpec { offset: -2, ..SPEC };
        assert_eq!(resolve(&shifted, 0x1000, &text), Ok(0x1000));
        let before_start = HookSpec { offset: -3, ..SPEC };
        assert!(matches!(resolve(&before_start, 0x1000, &text), Err(HookError::OutOfRange(_))));
    }

    #[test]
    fn resolves_rip_relative_reference() {
        // 48 8B 05 <disp32=2> ; mov rax, [rip+2] → alvo = 7 + 2 = 9.
        let text = [0x48, 0x8B, 0x05, 0x02, 0x00, 0x00, 0x00, 0x90, 0x90, 0xCC];
        let spec = HookSpec {
            pattern: "48 8B 05 ?? ?? ?? ??",
            rip_relative: Some((3, 7)),
            ..SPEC
        };
        assert_eq!(resolve(&spec, 0x4000, &text), Ok(0x4009));
    }

    #[test]
    fn errors_are_reported() {
        let text = [0x00u8; 16];
        assert!(matches!(resolve(&SPEC, 0, &text), Err(HookError::NotFound(_))));
        let bad = HookSpec { pattern: "zz", ..SPEC };
        assert!(matches!(resolve(&bad, 0, &text), Err(HookError::BadPattern(_))));
        let mut hook = InlineHook::new(SPEC, 0xDEAD);
        assert!(matches!(hook.install(0x1000), Err(HookError::Unsupported(_))));
        assert!(!hook.is_installed());
        assert!(hook.uninstall().is_ok());
    }
}
