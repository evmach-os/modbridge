//! Utilidades internas: tempo, strings UTF-16, threads dedicadas e inicialização de COM.

#![allow(dead_code)]

use std::future::Future;
use std::time::{SystemTime, UNIX_EPOCH};

use crate::MediaError;

/// Instante atual em microssegundos desde a época Unix (UTC).
pub(crate) fn now_unix_us() -> i64 {
    match SystemTime::now().duration_since(UNIX_EPOCH) {
        Ok(d) => i64::try_from(d.as_micros()).unwrap_or(i64::MAX),
        Err(_) => 0,
    }
}

/// Formata um instante como RFC 3339 em UTC com precisão de segundos (`2026-12-19T13:45:00Z`).
pub(crate) fn rfc3339_utc(t: SystemTime) -> String {
    let secs: i64 = match t.duration_since(UNIX_EPOCH) {
        Ok(d) => i64::try_from(d.as_secs()).unwrap_or(0),
        Err(_) => 0,
    };
    let days = secs.div_euclid(86_400);
    let rem = secs.rem_euclid(86_400);
    let (y, m, d) = civil_from_days(days);
    format!(
        "{y:04}-{m:02}-{d:02}T{:02}:{:02}:{:02}Z",
        rem / 3600,
        (rem % 3600) / 60,
        rem % 60
    )
}

/// Converte dias desde 1970-01-01 em (ano, mês, dia) do calendário gregoriano proléptico.
/// Algoritmo de Howard Hinnant (`civil_from_days`).
pub(crate) fn civil_from_days(days: i64) -> (i64, u32, u32) {
    let z = days + 719_468;
    let era = (if z >= 0 { z } else { z - 146_096 }) / 146_097;
    let doe = z - era * 146_097; // [0, 146096]
    let yoe = (doe - doe / 1460 + doe / 36_524 - doe / 146_096) / 365; // [0, 399]
    let y = yoe + era * 400;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100); // [0, 365]
    let mp = (5 * doy + 2) / 153; // [0, 11]
    let d = (doy - (153 * mp + 2) / 5 + 1) as u32; // [1, 31]
    let m = (if mp < 10 { mp + 3 } else { mp - 9 }) as u32; // [1, 12]
    (if m <= 2 { y + 1 } else { y }, m, d)
}

/// String Rust → UTF-16 terminada em zero.
pub(crate) fn to_wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(std::iter::once(0)).collect()
}

/// Caminho → UTF-16 terminado em zero (preserva nomes não-Unicode no Windows).
#[cfg(windows)]
pub(crate) fn to_wide_os(s: &std::ffi::OsStr) -> Vec<u16> {
    use std::os::windows::ffi::OsStrExt;
    s.encode_wide().chain(std::iter::once(0)).collect()
}

/// UTF-16 (possivelmente terminado em zero) → String (com substituição de inválidos).
pub(crate) fn from_wide(buf: &[u16]) -> String {
    let end = buf.iter().position(|&c| c == 0).unwrap_or(buf.len());
    String::from_utf16_lossy(&buf[..end])
}

/// Roda um futuro numa tarefa tokio independente e espera o resultado.
///
/// Se quem chamou desistir (futuro descartado, cliente gRPC cancelou), a sequência continua até o
/// fim: assim uma tecla pressionada por um TAP sempre é solta.
pub(crate) async fn run_detached<F>(fut: F) -> Result<(), MediaError>
where
    F: Future<Output = Result<(), MediaError>> + Send + 'static,
{
    tokio::spawn(fut).await?
}

/// Roda `f` numa thread nova (não do pool do tokio) e espera o resultado de forma assíncrona.
///
/// Usado para trabalho com COM em apartamento próprio (instalador, download) sem "sujar" as
/// threads de bloqueio do tokio.
pub(crate) async fn run_on_thread<T, F>(name: &str, f: F) -> Result<T, MediaError>
where
    T: Send + 'static,
    F: FnOnce() -> T + Send + 'static,
{
    let (tx, rx) = tokio::sync::oneshot::channel();
    std::thread::Builder::new()
        .name(name.to_string())
        .spawn(move || {
            let _ = tx.send(f());
        })
        .map_err(|e| MediaError::failed(format!("não foi possível criar a thread {name}: {e}")))?;
    rx.await
        .map_err(|_| MediaError::failed(format!("a thread {name} terminou sem resultado")))
}

/// Inicializa COM na thread atual e desfaz no `Drop` (se a inicialização tiver contado).
///
/// Declare o guard **antes** de qualquer objeto COM na função, para que ele seja destruído por
/// último.
#[cfg(windows)]
pub(crate) struct ComGuard {
    uninit: bool,
}

/// Mantém o MTA do processo vivo até o fim do processo (uma vez só).
///
/// O `windows-rs` guarda as fábricas de ativação WinRT num cache estático (por tipo). Se todas
/// as threads MTA chamarem `CoUninitialize`, o COM desmonta o apartamento e descarrega as DLLs
/// das fábricas, e o ponteiro em cache fica pendurado: a próxima captura de tela lia memória
/// descarregada (access violation em `Direct3D11CaptureFramePool::CreateFreeThreaded`).
/// `CoIncrementMTAUsage` é a API feita para isso; o cookie nunca é liberado de propósito.
#[cfg(windows)]
fn keep_mta_alive() {
    use std::sync::Once;
    static KEEP: Once = Once::new();
    KEEP.call_once(|| {
        // SAFETY: só incrementa o contador de uso do MTA do processo.
        match unsafe { windows::Win32::System::Com::CoIncrementMTAUsage() } {
            // Nunca chamamos CoDecrementMTAUsage: o MTA fica vivo até o processo sair.
            Ok(_cookie) => {}
            Err(e) => tracing::warn!(error = %e, "CoIncrementMTAUsage falhou; o MTA pode ser desmontado entre capturas"),
        }
    });
}

#[cfg(windows)]
impl ComGuard {
    /// Apartamento multithread (MTA): captura de tela/áudio.
    pub(crate) fn mta() -> Self {
        use windows::Win32::System::Com::{COINIT_MULTITHREADED, CoInitializeEx};
        keep_mta_alive();
        // SAFETY: CoInitializeEx só altera o estado COM da thread atual; o par CoUninitialize é
        // chamado no Drop apenas se a chamada contou (S_OK ou S_FALSE).
        let hr = unsafe { CoInitializeEx(None, COINIT_MULTITHREADED) };
        ComGuard { uninit: hr.is_ok() }
    }

    /// Apartamento single-thread (STA) sem OLE1 DDE: ShellExecuteEx e URLMon.
    pub(crate) fn sta() -> Self {
        use windows::Win32::System::Com::{
            COINIT, COINIT_APARTMENTTHREADED, COINIT_DISABLE_OLE1DDE, CoInitializeEx,
        };
        let flags = COINIT(COINIT_APARTMENTTHREADED.0 | COINIT_DISABLE_OLE1DDE.0);
        // SAFETY: idem a `mta`.
        let hr = unsafe { CoInitializeEx(None, flags) };
        ComGuard { uninit: hr.is_ok() }
    }
}

#[cfg(windows)]
impl Drop for ComGuard {
    fn drop(&mut self) {
        if self.uninit {
            // SAFETY: balanceia o CoInitializeEx bem-sucedido desta mesma thread.
            unsafe { windows::Win32::System::Com::CoUninitialize() };
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Duration;

    #[test]
    fn rfc3339_epoch_and_leap_day() {
        assert_eq!(rfc3339_utc(UNIX_EPOCH), "1970-01-01T00:00:00Z");
        // 2000-02-29T12:34:56Z = 951827696
        let t = UNIX_EPOCH + Duration::from_secs(951_827_696);
        assert_eq!(rfc3339_utc(t), "2000-02-29T12:34:56Z");
        // 2026-12-19T00:00:00Z = 1797638400
        let t = UNIX_EPOCH + Duration::from_secs(1_797_638_400);
        assert_eq!(rfc3339_utc(t), "2026-12-19T00:00:00Z");
    }

    #[test]
    fn wide_roundtrip() {
        let w = to_wide("Olá");
        assert_eq!(*w.last().unwrap(), 0);
        assert_eq!(from_wide(&w), "Olá");
        assert_eq!(from_wide(&[0x41, 0x42]), "AB");
    }

    #[test]
    fn now_is_positive() {
        assert!(now_unix_us() > 1_600_000_000_000_000);
    }
}
