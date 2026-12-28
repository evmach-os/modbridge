//! Mantém o jogo fora da internet enquanto o mod está nele. Alguns jogos punem no online quem tem qualquer arquivo a mais, mesmo sem
//! trapaça: com isto o processo só fala com o próprio computador, onde está o bridge.
//!
//! Vale para tudo o que usa o `ws2_32` no processo. O que o Steam faz no programa dele fica de fora.

use std::ffi::{CStr, c_void};
use std::sync::atomic::{AtomicU32, AtomicUsize, Ordering::*};
use std::sync::{Mutex, PoisonError};

use windows_sys::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryW};

use crate::hooks::InlineHook;

/// `WSAENETUNREACH`: para o jogo, é um computador sem internet.
const UNREACHABLE: i32 = 10051;
const FAILED: i32 = -1;
const IPV4: u16 = 2;
const IPV6: u16 = 23;

type Connect = unsafe extern "system" fn(usize, *const u8, i32) -> i32;
type WsaConnect = unsafe extern "system" fn(
    usize,
    *const u8,
    i32,
    *const c_void,
    *mut c_void,
    *const c_void,
    *const c_void,
) -> i32;
type SendTo = unsafe extern "system" fn(usize, *const u8, i32, i32, *const u8, i32) -> i32;
type WsaSendTo = unsafe extern "system" fn(
    usize,
    *const c_void,
    u32,
    *mut u32,
    u32,
    *const u8,
    i32,
    *mut c_void,
    *const c_void,
) -> i32;
type SetError = unsafe extern "system" fn(i32);

static ORIGINALS: [AtomicUsize; 4] = [const { AtomicUsize::new(0) }; 4];
static SET_ERROR: AtomicUsize = AtomicUsize::new(0);
static REFUSED: AtomicU32 = AtomicU32::new(0);
static HOOKS: Mutex<Vec<InlineHook>> = Mutex::new(Vec::new());

/// Tentativas recusadas até agora.
pub fn refused() -> u32 {
    REFUSED.load(Relaxed)
}

/// Fecha a internet para este processo, até ele acabar. Repetir não faz mal. Em erro, nada garante que ela esteja fechada.
pub fn stay_offline() -> Result<(), String> {
    let mut hooks = HOOKS.lock().unwrap_or_else(PoisonError::into_inner);
    if !hooks.is_empty() {
        return Ok(());
    }
    let name: Vec<u16> = "ws2_32.dll\0".encode_utf16().collect();
    // SAFETY: nome terminado em zero; a DLL do sistema fica carregada.
    let library = unsafe { LoadLibraryW(name.as_ptr()) };
    if library.is_null() {
        return Err("não achei o ws2_32".into());
    }
    let find = |function: &CStr| {
        // SAFETY: módulo carregado, nome terminado em zero.
        unsafe { GetProcAddress(library, function.as_ptr().cast()) }
            .map(|f| f as usize)
            .ok_or_else(|| format!("o ws2_32 não tem {function:?}"))
    };
    SET_ERROR.store(find(c"WSASetLastError")?, Release);
    let all: [(&CStr, usize); 4] = [
        (c"connect", connect as *const () as usize),
        (c"WSAConnect", wsa_connect as *const () as usize),
        (c"sendto", send_to as *const () as usize),
        (c"WSASendTo", wsa_send_to as *const () as usize),
    ];
    let mut made = Vec::new();
    for ((function, detour), original) in all.into_iter().zip(&ORIGINALS) {
        // SAFETY: começo de uma função do sistema; o desvio tem a mesma assinatura.
        let hook = unsafe { InlineHook::new(find(function)?, detour) }
            .map_err(|e| format!("{function:?}: {e}"))?;
        original.store(hook.trampoline(), Release);
        made.push(hook);
    }
    for hook in &mut made {
        // SAFETY: o original já está guardado, e o desvio fica até o processo acabar.
        unsafe { hook.install() }.map_err(|e| format!("não fechei a internet: {e}"))?;
    }
    *hooks = made;
    Ok(())
}

/// O endereço é deste computador? Outros tipos de endereço (Bluetooth, máquina virtual) não são internet.
fn stays_home(address: &[u8]) -> bool {
    let Some((family, rest)) = address.split_first_chunk::<2>() else {
        return true;
    };
    match u16::from_le_bytes(*family) {
        // Porta, e o endereço.
        IPV4 => rest.get(2) == Some(&127),
        // Porta, fluxo, e o endereço.
        IPV6 => rest.get(6..22).is_some_and(|ip| {
            let mapped = ip[..10] == [0; 10] && ip[10..12] == [0xFF; 2] && ip[12] == 127;
            ip == [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1] || mapped
        }),
        _ => true,
    }
}

/// # Safety
/// `address` é nulo ou tem `len` bytes.
unsafe fn refuses(address: *const u8, len: i32) -> bool {
    let len = usize::try_from(len).unwrap_or(0);
    // Sem endereço (já ligado): quem ligou passou por aqui.
    // SAFETY: contrato.
    if address.is_null() || stays_home(unsafe { std::slice::from_raw_parts(address, len) }) {
        return false;
    }
    REFUSED.fetch_add(1, Relaxed);
    // SAFETY: gravada em `stay_offline` antes dos ganchos.
    unsafe { std::mem::transmute::<usize, SetError>(SET_ERROR.load(Acquire))(UNREACHABLE) };
    true
}

/// Gravado antes de o gancho existir, com esta assinatura. O original de número `$i`.
macro_rules! original {
    ($i:expr, $kind:ty) => {
        std::mem::transmute::<usize, $kind>(ORIGINALS[$i].load(Acquire))
    };
}

unsafe extern "system" fn connect(s: usize, to: *const u8, len: i32) -> i32 {
    // SAFETY: (e nos outros três) os argumentos são os de quem chamou.
    unsafe {
        if refuses(to, len) {
            return FAILED;
        }
        original!(0, Connect)(s, to, len)
    }
}

unsafe extern "system" fn wsa_connect(
    s: usize,
    to: *const u8,
    len: i32,
    a: *const c_void,
    b: *mut c_void,
    c: *const c_void,
    d: *const c_void,
) -> i32 {
    unsafe {
        if refuses(to, len) {
            return FAILED;
        }
        original!(1, WsaConnect)(s, to, len, a, b, c, d)
    }
}

unsafe extern "system" fn send_to(
    s: usize,
    data: *const u8,
    size: i32,
    flags: i32,
    to: *const u8,
    len: i32,
) -> i32 {
    unsafe {
        if refuses(to, len) {
            return FAILED;
        }
        original!(2, SendTo)(s, data, size, flags, to, len)
    }
}

#[allow(clippy::too_many_arguments)]
unsafe extern "system" fn wsa_send_to(
    s: usize,
    data: *const c_void,
    count: u32,
    sent: *mut u32,
    flags: u32,
    to: *const u8,
    len: i32,
    overlapped: *mut c_void,
    done: *const c_void,
) -> i32 {
    unsafe {
        if refuses(to, len) {
            return FAILED;
        }
        original!(3, WsaSendTo)(s, data, count, sent, flags, to, len, overlapped, done)
    }
}

#[cfg(test)]
mod tests {
    use std::net::{TcpListener, TcpStream, UdpSocket};

    use super::*;

    #[test]
    fn only_this_computer_answers() {
        stay_offline().unwrap();
        stay_offline().unwrap();
        // Endereços de documentação: não são de ninguém.
        for far in ["192.0.2.1:80", "[2001:db8::1]:80"] {
            let error = TcpStream::connect(far).unwrap_err();
            assert_eq!(error.raw_os_error(), Some(UNREACHABLE), "{far}");
        }
        let udp = UdpSocket::bind("0.0.0.0:0").unwrap();
        assert_eq!(
            udp.send_to(b"oi", "192.0.2.1:9")
                .unwrap_err()
                .raw_os_error(),
            Some(UNREACHABLE)
        );
        assert!(refused() >= 3);

        let near = TcpListener::bind("127.0.0.1:0").unwrap();
        TcpStream::connect(near.local_addr().unwrap()).unwrap();
        let other = UdpSocket::bind("127.0.0.1:0").unwrap();
        udp.send_to(b"oi", other.local_addr().unwrap()).unwrap();
    }

    #[test]
    fn mapped_and_short_addresses() {
        let mut v6 = [0u8; 28];
        v6[0] = 23;
        v6[18..20].copy_from_slice(&[0xFF; 2]);
        v6[20] = 127;
        assert!(stays_home(&v6));
        v6[20] = 8;
        assert!(!stays_home(&v6));
        assert!(!stays_home(&[2, 0]));
        assert!(stays_home(&[]));
    }
}
