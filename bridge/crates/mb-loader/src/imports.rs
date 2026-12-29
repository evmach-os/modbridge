//! Troca de uma função que o jogo importa de uma DLL: só as chamadas do próprio jogo mudam. A DLL fica intacta, e o que outro
//! programa (a sobreposição do Steam) tiver posto nela segue valendo.

use crate::memory::{Memory, ProcessMemory, module_base};
use crate::win;

/// Como o jogo pede a função.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Wanted<'a> {
    Name(&'a str),
    Number(u16),
}

const WORD: u64 = size_of::<usize>() as u64;
/// Onde ficam os diretórios, no cabeçalho opcional: o de imports é o segundo.
const IMPORTS: u64 = if WORD == 8 { 112 + 8 } else { 96 + 8 };
/// O pedido é por número.
const BY_NUMBER: usize = 1 << (usize::BITS - 1);

fn word(at: u64) -> Option<usize> {
    if WORD == 8 {
        ProcessMemory.u64(at).map(|v| v as usize)
    } else {
        ProcessMemory.u32(at).map(|v| v as usize)
    }
}

fn text(at: u64) -> Option<String> {
    let mut out = String::new();
    for i in 0..256 {
        match ProcessMemory.array::<1>(at + i)?[0] {
            0 => return Some(out),
            c => out.push(c as char),
        }
    }
    None
}

/// O lugar onde o Windows escreveu o endereço da função.
fn slot(library: &str, wanted: Wanted) -> Option<u64> {
    let base = module_base();
    let optional = base + u64::from(ProcessMemory.u32(base + 0x3C)?) + 24;
    let mut entry = base + u64::from(ProcessMemory.u32(optional + IMPORTS)?);
    if entry == base {
        return None;
    }
    loop {
        let names = u64::from(ProcessMemory.u32(entry)?);
        let library_name = u64::from(ProcessMemory.u32(entry + 12)?);
        let slots = u64::from(ProcessMemory.u32(entry + 16)?);
        if library_name == 0 {
            return None;
        }
        if names != 0 && text(base + library_name)?.eq_ignore_ascii_case(library) {
            for i in 0.. {
                let asked = word(base + names + i * WORD)?;
                let found = match (asked, wanted) {
                    (0, _) => break,
                    (n, Wanted::Number(w)) => n & BY_NUMBER != 0 && n as u16 == w,
                    (n, Wanted::Name(w)) => {
                        n & BY_NUMBER == 0 && text(base + n as u64 + 2)?.as_str() == w
                    }
                };
                if found {
                    return Some(base + slots + i * WORD);
                }
            }
        }
        entry += 20;
    }
}

/// Põe `detour` no lugar da função. `keep` recebe a original **antes** da troca. Fica até o processo acabar.
///
/// # Safety
/// `detour` tem a mesma assinatura da função e nunca é descarregado.
pub unsafe fn replace(
    library: &str,
    wanted: Wanted,
    detour: usize,
    keep: impl FnOnce(usize),
) -> Result<(), String> {
    let slot = slot(library, wanted)
        .ok_or_else(|| format!("o jogo não importa {wanted:?} de {library}"))?;
    let original = word(slot).ok_or("não li a função importada")?;
    keep(original);
    // SAFETY: lugar da tabela de imports; a troca de um ponteiro alinhado é atômica.
    unsafe { win::write_protected(slot as usize, &detour.to_ne_bytes()) }
        .map_err(|e| format!("não troquei {wanted:?} de {library}: erro {e}"))
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::atomic::{AtomicUsize, Ordering::*};

    static ORIGINAL: AtomicUsize = AtomicUsize::new(0);

    unsafe extern "system" fn fake(_: *const u16) -> *mut std::ffi::c_void {
        std::ptr::without_provenance_mut(0x1234)
    }

    #[test]
    fn only_what_the_program_imports_is_found() {
        assert_eq!(slot("kernel32.dll", Wanted::Name("NaoExiste")), None);
        assert_eq!(slot("nao-existe.dll", Wanted::Number(2)), None);
    }

    #[test]
    fn a_replaced_import_reaches_the_detour() {
        // Uma função que o programa de teste importa e quase não usa.
        let name = Wanted::Name("GetCurrentProcessId");
        let Some(at) = slot("kernel32.dll", name) else {
            return;
        };
        let before = word(at).unwrap();
        // SAFETY: ninguém chama a função enquanto ela está trocada; ela volta ao lugar em seguida.
        unsafe {
            replace("kernel32.dll", name, fake as *const () as usize, |o| {
                ORIGINAL.store(o, SeqCst);
            })
            .unwrap();
            assert_eq!(word(at), Some(fake as *const () as usize));
            win::write_protected(at as usize, &before.to_ne_bytes()).unwrap();
        }
        assert_eq!(ORIGINAL.load(SeqCst), before);
    }
}
