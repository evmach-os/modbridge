//! DLL do ModBridge de mentira, para o teste da proxy: grava um arquivo ao ser ligada.

/// Ponto de entrada chamado pela proxy.
#[unsafe(no_mangle)]
pub extern "system" fn modbridge_start() -> u32 {
    let _ = std::fs::write("ligada.txt", std::process::id().to_string());
    std::env::var("MODBRIDGE_TESTE_CODIGO")
        .ok()
        .and_then(|c| c.parse().ok())
        .unwrap_or(0)
}
