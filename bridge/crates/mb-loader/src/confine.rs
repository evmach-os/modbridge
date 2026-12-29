//! Só para teste: o processo inteiro passa a gravar apenas onde deixarmos. O resto do disco vira só leitura para ele.
//!
//! Usa os mesmos pontos do `ntdll` de [`crate::saves`]: abrir para gravar, criar, renomear, ligar e apagar. Conexões, dispositivos e
//! memória não são arquivos e seguem intactos.
//!
//! Limites: não alcança outro programa que o jogo abra, nem um arquivo que já estava aberto para gravar.

use std::ffi::c_void;
use std::path::PathBuf;
use std::sync::atomic::{AtomicU32, Ordering::*};
use std::sync::{Mutex, OnceLock, PoisonError};

use windows_sys::Win32::Storage::FileSystem::{
    FILE_TYPE_DISK, GetFileType, GetFinalPathNameByHandleW,
};

use crate::saves::{self, Folders};

/// `STATUS_ACCESS_DENIED`.
pub(crate) const DENIED: i32 = 0xC000_0022_u32 as i32;
/// Os pedidos que mudam um arquivo: gravar, acrescentar, atributos, apagar, dono, permissões e os genéricos.
const CHANGING: u32 = 0x0002
    | 0x0004
    | 0x0010
    | 0x0040
    | 0x0100
    | 0x0001_0000
    | 0x0004_0000
    | 0x0008_0000
    | 0x0200_0000
    | 0x1000_0000
    | 0x4000_0000;
/// Quantos nomes recusados ficam guardados.
const KEEP: usize = 200;

/// Onde pode gravar, em maiúsculas.
static ALLOWED: OnceLock<Vec<Vec<u16>>> = OnceLock::new();
static REFUSED: AtomicU32 = AtomicU32::new(0);
static NAMES: Mutex<Vec<String>> = Mutex::new(Vec::new());

/// O que o pedido faz com o arquivo.
#[derive(Clone, Copy, PartialEq, Eq)]
pub(crate) enum Change {
    Nothing,
    /// Só cria: se já existe, nada muda.
    Create,
    Write,
}

/// Desvia `folders` e, daí em diante, recusa toda gravação fora das pastas `ours` e de `also` (pastas ou arquivos).
///
/// Em erro o processo não está protegido: quem chama deve fechá-lo.
pub fn start(folders: &[Folders], also: &[PathBuf]) -> Result<(), String> {
    let mut allowed = Vec::new();
    for path in folders.iter().map(|f| &f.ours).chain(also) {
        let path = std::path::absolute(path).map_err(|e| e.to_string())?;
        allowed.extend(saves::spellings(&path));
    }
    ALLOWED
        .set(allowed)
        .map_err(|_| "o processo já estava preso")?;
    saves::redirect_all(folders)
}

/// Fora dos testes ninguém chama [`start`], e nada disto muda um pedido do jogo.
pub(crate) fn active() -> bool {
    ALLOWED.get().is_some()
}

/// Quantas gravações foram recusadas.
pub fn refused() -> u32 {
    REFUSED.load(Relaxed)
}

/// Os nomes recusados desde a última pergunta.
pub fn take_refused() -> Vec<String> {
    std::mem::take(&mut *NAMES.lock().unwrap_or_else(PoisonError::into_inner))
}

/// O que um `NtCreateFile` com este acesso e este modo faria.
pub(crate) fn change(access: u32, how: u32) -> Change {
    const OPEN: u32 = 1;
    const CREATE: u32 = 2;
    const OPEN_OR_CREATE: u32 = 3;
    match how {
        // Criar por cima do que existe sempre falha, seja qual for o acesso.
        CREATE => Change::Create,
        OPEN | OPEN_OR_CREATE if access & CHANGING != 0 => Change::Write,
        OPEN => Change::Nothing,
        OPEN_OR_CREATE => Change::Create,
        _ => Change::Write,
    }
}

/// Esta mudança tem de ser recusada? `root` é a pasta aberta de onde `name` parte, ou nulo.
pub(crate) fn refuses(root: *mut c_void, name: &[u16]) -> bool {
    let Some(allowed) = ALLOWED.get() else {
        return false;
    };
    let full = match root.is_null() {
        true => Some(name.to_vec()),
        false => under(root, name),
    };
    // Um dispositivo não tem nome de arquivo. Um disco que não diz o nome não é lugar de gravar.
    // SAFETY: só pergunta o tipo; o Windows confere a pasta.
    let disk = match &full {
        Some(full) => on_disk(full),
        None => unsafe { GetFileType(root) == FILE_TYPE_DISK },
    };
    if !disk {
        return false;
    }
    let full = full.unwrap_or_else(|| name.to_vec());
    // `..` não vale nestes nomes, mas não custa conferir.
    let dots = full.split(|c| *c == 0x5C).any(|part| part == [0x2E, 0x2E]);
    if !dots && allowed.iter().any(|dir| saves::tail(dir, &full).is_some()) {
        return false;
    }
    REFUSED.fetch_add(1, Relaxed);
    // Sem esperar: quem chama pode estar em qualquer lugar.
    if let Ok(mut names) = NAMES.try_lock()
        && names.len() < KEEP
    {
        names.push(String::from_utf16_lossy(&full));
    }
    true
}

/// O nome inteiro de algo dentro de uma pasta aberta. `None` se ela não for do disco.
fn under(root: *mut c_void, name: &[u16]) -> Option<Vec<u16>> {
    let mut out = vec![0u16; 0x8000];
    // SAFETY: espaço com o tamanho informado; o Windows confere a pasta.
    let n = unsafe { GetFinalPathNameByHandleW(root, out.as_mut_ptr(), out.len() as u32, 0) };
    let folder = out.get(..n as usize).filter(|f| !f.is_empty())?;
    // Vem como `\\?\C:\…`.
    let mut full: Vec<u16> = r"\??\".encode_utf16().collect();
    full.extend_from_slice(folder.get(4..)?);
    if !name.is_empty() {
        full.push(0x5C);
        full.extend_from_slice(name);
    }
    Some(full)
}

/// `true` para um arquivo de um disco ou da rede; `false` para o resto (conexões, dispositivos).
fn on_disk(path: &[u16]) -> bool {
    let start = String::from_utf16_lossy(&path[..path.len().min(64)]).to_uppercase();
    if ["\\DEVICE\\HARDDISK", "\\DEVICE\\MUP", "\\DEVICE\\LANMAN"]
        .iter()
        .any(|d| start.starts_with(d))
    {
        return true;
    }
    let Some(rest) = ["\\??\\", "\\DOSDEVICES\\", "\\GLOBAL??\\"]
        .iter()
        .find_map(|d| start.strip_prefix(d))
    else {
        return false;
    };
    let rest = rest.strip_prefix("GLOBAL\\").unwrap_or(rest);
    let letter = rest.as_bytes().first().is_some_and(u8::is_ascii_alphabetic);
    letter && rest.as_bytes().get(1) == Some(&b':')
        || [
            "UNC\\",
            "VOLUME{",
            "GLOBALROOT",
            "HARDDISK",
            "PHYSICALDRIVE",
        ]
        .iter()
        .any(|d| rest.starts_with(d))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn what_changes_a_file() {
        const READ: u32 = 0x8010_0080;
        assert!(change(READ, 1) == Change::Nothing);
        assert!(change(READ, 3) == Change::Create);
        for how in [0, 4, 5] {
            assert!(change(READ, how) == Change::Write);
        }
        // Gravar, acrescentar, apagar, mudar os atributos, tudo.
        for access in [0x4000_0000, 0x0004, 0x0001_0000, 0x0100, 0x1000_0000] {
            assert!(change(access, 1) == Change::Write);
        }
    }

    #[test]
    fn a_disk_is_not_a_device() {
        let on = |s: &str| on_disk(&s.encode_utf16().collect::<Vec<_>>());
        for path in [
            r"\??\C:\a",
            r"\??\d:",
            r"\??\UNC\casa\a",
            r"\Device\HarddiskVolume3\a",
            r"\??\GLOBALROOT\Device\HarddiskVolume3\a",
            r"\DosDevices\C:\a",
            r"\??\Volume{1}\a",
        ] {
            assert!(on(path), "{path}");
        }
        for path in [
            r"\??\pipe\steam",
            r"\Device\Afd\Endpoint",
            r"\??\HID#1",
            "a.txt",
        ] {
            assert!(!on(path), "{path}");
        }
    }
}
