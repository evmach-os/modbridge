//! DLL sem `modbridge_start`, para o teste da proxy.

/// Só para a DLL ter um export.
#[unsafe(no_mangle)]
pub extern "system" fn outra_coisa() {}
