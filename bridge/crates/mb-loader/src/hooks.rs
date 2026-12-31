//! Ganchos próprios: localizar funções do jogo por assinatura e desviar a execução.
//!
//! - [`HookSpec`] + [`resolve`]: acham a função pela assinatura, nunca por endereço fixo.
//! - [`InlineHook`]: troca o começo da função por um salto (x86-64 e x86; em 32 bits o salto curto sempre alcança).
//! - [`VtableHook`]: troca um ponteiro numa tabela virtual (objetos COM do D3D12 e do DXGI).
//!
//! ## Gancho inline
//!
//! ```text
//!  função do jogo             página do gancho (a menos de 2 GB)
//!  ┌──────────────┐           ┌───────────────────────────────┐
//!  │ jmp rel32 ───┼─────────► │ jmp [detour] ─────────────────┼──► nossa função
//!  │ resto...  ◄──┼────────── │ trampolim: começo copiado, jmp │ ◄── ela chama a original por aqui
//!  └──────────────┘           └───────────────────────────────┘
//! ```
//!
//! Sem espaço livre por perto, o salto passa a ser absoluto (14 bytes) e a página fica em qualquer lugar.
//!
//! - [`InlineHook::new`] analisa e monta o trampolim **sem tocar na função**. O que não puder ser copiado com
//!   segurança é recusado ali.
//! - Na troca, as outras threads ficam suspensas, e quem estava no meio do trecho segue na cópia.
//! - A página do trampolim nunca é liberada: mesmo depois de remover, uma thread pode estar nela ou voltar para ela.
//!   São 4 KB por gancho, e reinstalar o mesmo gancho reaproveita a página.
//! - O trampolim não tem dados de exceção: uma exceção que atravesse uma chamada **copiada** do começo da função não
//!   é tratada. Chamadas no resto da função não são afetadas.
//!
//! A DLL que contém os desvios não pode ser descarregada enquanto o processo existir.

use std::fmt;

use crate::pattern_scan::{Pattern, PatternError, ScanError, resolve_rip_relative};
use crate::reloc::RelocError;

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
    /// O endereço não é código executável.
    NotCode,
    /// O começo da função não pode ser copiado com segurança. Nada foi escrito.
    Prologue(RelocError),
    /// Sem memória para o trampolim.
    NoMemory,
    /// Falha ao trocar a proteção da memória (código do Windows).
    Memory(u32),
    /// Falha ao suspender as threads (código do Windows).
    Threads(u32),
    /// A thread indicada está num ponto em que a troca não é segura. Passageiro.
    Busy(u32),
    /// Os bytes (ou o ponteiro) não são os esperados: outro programa mexeu na mesma função.
    Changed,
}

impl fmt::Display for HookError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            HookError::BadPattern(m) => write!(f, "assinatura inválida: {m}"),
            HookError::NotFound(n) => write!(f, "assinatura de {n} não encontrada"),
            HookError::Ambiguous(n, c) => write!(f, "assinatura de {n} ambígua ({c} ocorrências)"),
            HookError::OutOfRange(n) => write!(f, "endereço de {n} fora do módulo"),
            HookError::NotCode => write!(f, "o endereço não é código executável"),
            HookError::Prologue(e) => write!(f, "o começo da função não pode ser copiado: {e}"),
            HookError::NoMemory => write!(f, "sem memória para o trampolim"),
            HookError::Memory(c) => write!(f, "falha ao trocar a proteção da memória (erro {c})"),
            HookError::Threads(c) => write!(f, "falha ao suspender as threads (erro {c})"),
            HookError::Busy(t) => write!(f, "a thread {t} está no meio da função; tente de novo"),
            HookError::Changed => write!(f, "outro programa alterou a mesma função"),
        }
    }
}

impl std::error::Error for HookError {}

impl From<PatternError> for HookError {
    fn from(e: PatternError) -> Self {
        HookError::BadPattern(e.to_string())
    }
}

impl From<RelocError> for HookError {
    fn from(e: RelocError) -> Self {
        HookError::Prologue(e)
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

#[cfg(all(windows, any(target_arch = "x86_64", target_arch = "x86")))]
pub use install::{InlineHook, Reach, VtableHook};

#[cfg(all(windows, any(target_arch = "x86_64", target_arch = "x86")))]
mod install {
    use std::ffi::c_void;
    use std::sync::{Mutex, MutexGuard, PoisonError};

    use super::HookError;
    use crate::reloc::Prologue;
    use crate::win::{self, FreezeError, Frozen};

    /// `jmp rel32`.
    const NEAR_JUMP: usize = 5;
    /// `jmp [rip+0]` seguido do endereço de 64 bits.
    #[cfg(target_arch = "x86_64")]
    const FAR_JUMP: usize = 14;
    /// `push endereço ; ret`.
    #[cfg(target_arch = "x86")]
    const FAR_JUMP: usize = 6;
    /// Onde o trampolim começa na página; antes dele fica o salto para o desvio.
    const TRAMPOLINE_OFFSET: usize = 16;
    /// Bytes da função olhados na análise, quando o tamanho não é conhecido.
    const MAX_FUNCTION: usize = 0x10_0000;

    /// Uma troca por vez: duas ao mesmo tempo suspenderiam uma à outra ou restaurariam a proteção errada.
    static PATCHING: Mutex<()> = Mutex::new(());

    fn patching() -> MutexGuard<'static, ()> {
        PATCHING.lock().unwrap_or_else(PoisonError::into_inner)
    }

    #[cfg(target_arch = "x86_64")]
    fn far_jump(to: usize) -> [u8; FAR_JUMP] {
        let mut code = [0xFF, 0x25, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        code[6..].copy_from_slice(&(to as u64).to_le_bytes());
        code
    }

    #[cfg(target_arch = "x86")]
    fn far_jump(to: usize) -> [u8; FAR_JUMP] {
        let [a, b, c, d] = to.to_le_bytes();
        [0x68, a, b, c, d, 0xC3]
    }

    /// A distância de um salto curto, se ele alcançar. Em 32 bits a conta dá a volta e sempre alcança.
    fn near_distance(from: usize, to: usize) -> Option<i32> {
        i32::try_from(to.wrapping_sub(from).cast_signed()).ok()
    }

    impl From<FreezeError> for HookError {
        fn from(e: FreezeError) -> Self {
            match e {
                FreezeError::Os(code) => HookError::Threads(code),
                FreezeError::TooMany => HookError::Threads(0),
                FreezeError::Busy(thread) => HookError::Busy(thread),
            }
        }
    }

    /// Onde a página do gancho pode ficar.
    #[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
    pub enum Reach {
        /// Perto da função; se não houver espaço, em qualquer lugar.
        #[default]
        Auto,
        /// Sempre com salto absoluto (testes e diagnóstico).
        Far,
    }

    /// Gancho inline. Ver a documentação do módulo.
    ///
    /// O `drop` remove o gancho; guarde-o enquanto ele deve valer.
    #[derive(Debug)]
    pub struct InlineHook {
        target: usize,
        detour: usize,
        trampoline: usize,
        /// Início de cada instrução copiada: `(na função, no trampolim)`.
        map: Vec<(usize, usize)>,
        inner_returns: Vec<usize>,
        original: Vec<u8>,
        patch: Vec<u8>,
        installed: bool,
    }

    impl InlineHook {
        /// Analisa a função em `target` e monta o trampolim. Não altera a função.
        ///
        /// Guarde [`InlineHook::trampoline`] onde o desvio possa ler **antes** de instalar.
        ///
        /// # Safety
        /// `target` é o início de uma função de um módulo que não será descarregado, e `detour` é uma função com a
        /// mesma assinatura e convenção de chamada.
        pub unsafe fn new(target: usize, detour: usize) -> Result<Self, HookError> {
            // SAFETY: mesmo contrato.
            unsafe { Self::with_reach(target, detour, Reach::Auto) }
        }

        /// Como [`InlineHook::new`], escolhendo o alcance.
        ///
        /// # Safety
        /// O mesmo de [`InlineHook::new`].
        pub unsafe fn with_reach(
            target: usize,
            detour: usize,
            reach: Reach,
        ) -> Result<Self, HookError> {
            let function_len = win::function_len(target);
            let readable = win::executable_len(target, function_len.unwrap_or(0).max(MAX_FUNCTION))
                .ok_or(HookError::NotCode)?;
            // SAFETY: `readable` bytes de código confirmados a partir de `target`; o módulo continua carregado.
            let code = unsafe { std::slice::from_raw_parts(target as *const u8, readable) };

            let near = match reach {
                Reach::Auto => win::alloc_near(target),
                Reach::Far => None,
            };
            let (page, jump) = match near {
                Some(page) => (page, NEAR_JUMP),
                None => (win::alloc(0).ok_or(HookError::NoMemory)?, FAR_JUMP),
            };
            let built = Self::build(target, detour, code, function_len, page, jump);
            if built.is_err() {
                // SAFETY: a página ainda não foi mostrada a ninguém.
                unsafe { win::free(page) };
            }
            built
        }

        fn build(
            target: usize,
            detour: usize,
            code: &[u8],
            function_len: Option<usize>,
            page: usize,
            jump: usize,
        ) -> Result<Self, HookError> {
            let prologue = Prologue::analyze(code, target as u64, jump, function_len)?;
            let trampoline = page + TRAMPOLINE_OFFSET;
            let copy = prologue.relocate(trampoline as u64)?;

            let mut content = vec![0xCC; TRAMPOLINE_OFFSET];
            content[..FAR_JUMP].copy_from_slice(&far_jump(detour));
            content.extend_from_slice(&copy.bytes);
            // SAFETY: página nova de `alloc`; o conteúdo tem poucas dezenas de bytes.
            unsafe { win::seal_code(page, &content) }.map_err(HookError::Memory)?;

            let mut patch = if jump == NEAR_JUMP {
                let distance =
                    near_distance(target + NEAR_JUMP, page).ok_or(HookError::NoMemory)?;
                let mut p = vec![0xE9];
                p.extend_from_slice(&distance.to_le_bytes());
                p
            } else {
                far_jump(detour).to_vec()
            };
            // O que sobra da última instrução vira `int3`: se algo cair ali, para na hora em vez de seguir errado.
            patch.resize(prologue.len().max(jump), 0xCC);
            Ok(Self {
                target,
                detour,
                trampoline,
                map: copy.map,
                inner_returns: prologue.inner_return_offsets(patch.len()),
                original: code[..patch.len()].to_vec(),
                patch,
                installed: false,
            })
        }

        /// Endereço para chamar a função original. Vale antes, durante e depois da instalação.
        pub fn trampoline(&self) -> usize {
            self.trampoline
        }

        /// Endereço da função enganchada.
        pub fn target(&self) -> usize {
            self.target
        }

        /// Endereço do desvio.
        pub fn detour(&self) -> usize {
            self.detour
        }

        /// Bytes da função antes do gancho.
        pub fn original_bytes(&self) -> &[u8] {
            &self.original
        }

        /// O gancho está instalado?
        pub fn is_installed(&self) -> bool {
            self.installed
        }

        fn current_is(&self, expected: &[u8]) -> bool {
            // SAFETY: mesmos bytes conferidos em `new`; o módulo continua carregado.
            let now =
                unsafe { std::slice::from_raw_parts(self.target as *const u8, expected.len()) };
            now == expected
        }

        /// Instala o gancho. Em erro, a função continua como estava. Já instalado, só age se outro programa devolveu os bytes
        /// originais por cima dele: aí o põe de novo.
        ///
        /// [`HookError::Busy`] é passageiro: tente de novo depois de alguns milissegundos.
        ///
        /// # Safety
        /// O contrato de [`InlineHook::new`] continua valendo, e o desvio já consegue ler o trampolim.
        pub unsafe fn install(&mut self) -> Result<(), HookError> {
            if self.installed && !self.current_is(&self.original) {
                return Ok(());
            }
            let _one = patching();
            let frozen = Frozen::new()?;
            // Daqui até `frozen` sair de cena, nada pode alocar.
            if !self.current_is(&self.original) {
                return Err(HookError::Changed);
            }
            frozen.move_out(
                self.target,
                self.patch.len(),
                self.trampoline,
                &self.map,
                &self.inner_returns,
            )?;
            // SAFETY: bytes de um módulo carregado, com as outras threads suspensas e fora do trecho.
            unsafe { win::write_protected(self.target, &self.patch) }.map_err(HookError::Memory)?;
            self.installed = true;
            Ok(())
        }

        /// Remove o gancho e devolve os bytes originais.
        ///
        /// Se outro programa enganchou a mesma função por cima, recusa com [`HookError::Changed`]: devolver os bytes
        /// apagaria o gancho dele. O nosso continua instalado.
        ///
        /// # Safety
        /// O módulo da função continua carregado.
        pub unsafe fn uninstall(&mut self) -> Result<(), HookError> {
            if !self.installed {
                return Ok(());
            }
            let _one = patching();
            // Ninguém pode estar no meio do trecho (o salto é uma instrução só): basta parar todos durante a escrita.
            let _frozen = Frozen::new()?;
            if !self.current_is(&self.patch) {
                return Err(HookError::Changed);
            }
            // SAFETY: como em `install`.
            unsafe { win::write_protected(self.target, &self.original) }
                .map_err(HookError::Memory)?;
            self.installed = false;
            Ok(())
        }
    }

    impl Drop for InlineHook {
        fn drop(&mut self) {
            // SAFETY: contrato de `new`. Se falhar, o gancho fica: a página do trampolim nunca é liberada.
            let _ = unsafe { self.uninstall() };
        }
    }

    /// Gancho numa posição de tabela virtual.
    ///
    /// Vale para todos os objetos que usam a mesma tabela. O `drop` remove o gancho.
    #[derive(Debug)]
    pub struct VtableHook {
        entry: usize,
        original: usize,
        detour: usize,
        installed: bool,
    }

    impl VtableHook {
        /// Prepara o gancho da posição `index` da tabela de `object`. Não altera a tabela.
        ///
        /// # Safety
        /// `object` é um objeto vivo cuja primeira palavra aponta para uma tabela com mais de `index` funções, num
        /// módulo que não será descarregado. `detour` tem a mesma assinatura e convenção da função trocada.
        pub unsafe fn new(
            object: *mut c_void,
            index: usize,
            detour: usize,
        ) -> Result<Self, HookError> {
            if object.is_null() {
                return Err(HookError::NotCode);
            }
            // SAFETY: garantido por quem chama.
            let (entry, original) = unsafe {
                let entry = (*object.cast::<*mut usize>()).add(index);
                (entry as usize, entry.read_volatile())
            };
            if win::executable_len(original, 1).is_none() {
                return Err(HookError::NotCode);
            }
            Ok(Self {
                entry,
                original,
                detour,
                installed: false,
            })
        }

        /// Função que estava na tabela. Guarde onde o desvio possa ler **antes** de instalar.
        pub fn original(&self) -> usize {
            self.original
        }

        /// O gancho está instalado?
        pub fn is_installed(&self) -> bool {
            self.installed
        }

        fn swap(&self, from: usize, to: usize) -> Result<(), HookError> {
            let _one = patching();
            // SAFETY: posição válida da tabela (contrato de `new`).
            if unsafe { (self.entry as *const usize).read_volatile() } != from {
                return Err(HookError::Changed);
            }
            // SAFETY: a troca de um ponteiro alinhado é atômica; não precisa suspender ninguém.
            unsafe { win::write_protected(self.entry, &to.to_ne_bytes()) }
                .map_err(HookError::Memory)
        }

        /// Instala o gancho.
        ///
        /// # Safety
        /// O contrato de [`VtableHook::new`] continua valendo, e o desvio já consegue ler a função original.
        pub unsafe fn install(&mut self) -> Result<(), HookError> {
            if !self.installed {
                self.swap(self.original, self.detour)?;
                self.installed = true;
            }
            Ok(())
        }

        /// Remove o gancho. Recusa com [`HookError::Changed`] se outro programa trocou a posição depois de nós.
        ///
        /// # Safety
        /// A tabela continua carregada.
        pub unsafe fn uninstall(&mut self) -> Result<(), HookError> {
            if self.installed {
                self.swap(self.detour, self.original)?;
                self.installed = false;
            }
            Ok(())
        }
    }

    impl Drop for VtableHook {
        fn drop(&mut self) {
            // SAFETY: contrato de `new`.
            let _ = unsafe { self.uninstall() };
        }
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
        assert!(matches!(
            resolve(&before_start, 0x1000, &text),
            Err(HookError::OutOfRange(_))
        ));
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
        assert!(matches!(
            resolve(&SPEC, 0, &text),
            Err(HookError::NotFound(_))
        ));
        let bad = HookSpec {
            pattern: "zz",
            ..SPEC
        };
        assert!(matches!(
            resolve(&bad, 0, &text),
            Err(HookError::BadPattern(_))
        ));
    }
}
