//! Registro de falhas fatais do processo (Windows): exceções não tratadas, como access violation
//! em código nativo (WGC, D3D, WASAPI), não passam pelo `panic` do Rust e derrubariam o sidecar
//! sem nenhuma pista. Este filtro escreve código, endereço e backtrace no stderr antes de sair.

/// Instala o filtro de exceções não tratadas (idempotente; não faz nada fora do Windows).
pub fn install() {
    #[cfg(windows)]
    imp::install();
}

#[cfg(windows)]
mod imp {
    use std::io::Write;
    use std::sync::Once;

    use windows::Win32::Foundation::EXCEPTION_ACCESS_VIOLATION;
    use windows::Win32::System::Diagnostics::Debug::{
        EXCEPTION_CONTINUE_SEARCH, EXCEPTION_POINTERS, SetUnhandledExceptionFilter,
    };

    static INSTALL: Once = Once::new();

    pub(super) fn install() {
        INSTALL.call_once(|| {
            // SAFETY: registra um callback `extern "system"` com a assinatura esperada.
            unsafe {
                SetUnhandledExceptionFilter(Some(filter));
            }
        });
    }

    unsafe extern "system" fn filter(info: *const EXCEPTION_POINTERS) -> i32 {
        let mut out = std::io::stderr().lock();
        // SAFETY: o sistema passa ponteiros válidos durante o filtro.
        let (code, addr, detail) = unsafe {
            match info.as_ref().and_then(|i| i.ExceptionRecord.as_ref()) {
                Some(rec) => {
                    let detail = if rec.ExceptionCode == EXCEPTION_ACCESS_VIOLATION
                        && rec.NumberParameters >= 2
                    {
                        let op = match rec.ExceptionInformation[0] {
                            0 => "leitura",
                            1 => "escrita",
                            8 => "execução",
                            _ => "acesso",
                        };
                        format!(" ({op} em 0x{:x})", rec.ExceptionInformation[1])
                    } else {
                        String::new()
                    };
                    (
                        rec.ExceptionCode.0 as u32,
                        rec.ExceptionAddress as usize,
                        detail,
                    )
                }
                None => (0, 0, String::new()),
            }
        };
        let _ = writeln!(
            out,
            "FALHA FATAL do modbridge-bridge: exceção 0x{code:08x} no endereço 0x{addr:x}{detail}"
        );
        let _ = writeln!(out, "{}", std::backtrace::Backtrace::force_capture());
        let _ = out.flush();
        EXCEPTION_CONTINUE_SEARCH
    }
}
