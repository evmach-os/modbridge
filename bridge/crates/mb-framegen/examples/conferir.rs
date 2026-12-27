//! Confere, fora do jogo, se as bibliotecas de uma pasta aceitam os ganchos. Não altera nenhum arquivo.
//!
//! `cargo run -p mb-framegen --example conferir -- "<pasta do jogo>"`

#[cfg(all(windows, target_arch = "x86_64"))]
fn main() {
    use mb_loader::hooks::InlineHook;
    use std::ffi::{CStr, c_char, c_void};
    use windows_sys::Win32::System::LibraryLoader::{
        GetProcAddress, LOAD_LIBRARY_SEARCH_SYSTEM32, LoadLibraryExW,
    };

    let dir = std::path::PathBuf::from(std::env::args_os().nth(1).expect("diga a pasta do jogo"));
    let checks: [(&str, &[&CStr]); 3] = [
        ("sl.dlss_g.dll", &[c"slDLSSGSetOptions"]),
        ("amd_fidelityfx_loader_dx12.dll", &[c"ffxConfigure"]),
        (
            "libxess_fg.dll",
            &[
                c"xefgSwapChainSetEnabled",
                c"xefgSwapChainSetPresentId",
                c"xefgSwapChainDestroy",
            ],
        ),
    ];
    for (dll, functions) in checks {
        let path = dir.join(dll);
        let wide: Vec<u16> = path.to_string_lossy().encode_utf16().chain([0]).collect();
        // Dependências só do Windows: a pasta do jogo pode ter DLLs de mods.
        // SAFETY: caminho terminado em zero.
        let module = unsafe {
            LoadLibraryExW(
                wide.as_ptr(),
                std::ptr::null_mut(),
                LOAD_LIBRARY_SEARCH_SYSTEM32,
            )
        };
        if module.is_null() {
            println!("{dll}: não carregou ({})", std::io::Error::last_os_error());
            continue;
        }
        for name in functions {
            // SAFETY: módulo carregado e nomes terminados em zero. As funções do Streamline só saem pela
            // `slGetPluginFunction` do plugin, que apenas compara nomes.
            let target = unsafe {
                match GetProcAddress(module, c"slGetPluginFunction".as_ptr().cast()) {
                    Some(get) => {
                        type Get = unsafe extern "C" fn(*const c_char) -> *const c_void;
                        std::mem::transmute::<unsafe extern "system" fn() -> isize, Get>(get)(
                            name.as_ptr(),
                        ) as usize
                    }
                    None => GetProcAddress(module, name.as_ptr().cast()).map_or(0, |f| f as usize),
                }
            };
            // SAFETY: função de um módulo que fica carregado. Só analisa; nada é instalado.
            let result = match target {
                0 => "não existe".to_string(),
                _ => match unsafe { InlineHook::new(target, target) } {
                    Ok(hook) => format!("aceita gancho ({} bytes)", hook.original_bytes().len()),
                    Err(e) => e.to_string(),
                },
            };
            println!("{dll}: {}: {result}", name.to_string_lossy());
        }
    }
}

#[cfg(not(all(windows, target_arch = "x86_64")))]
fn main() {}
