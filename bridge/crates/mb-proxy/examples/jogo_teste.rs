//! "Jogo" de teste: importa estaticamente as mesmas DLLs do sistema que o `Cyberpunk2077.exe`, inclusive a `hid.dll`,
//! para o Windows carregar a proxy como carregaria no jogo.
//!
//! Escreve em `chave=valor` o que encontrou e espera a proxy terminar (o resultado dela em `modbridge.log`).

#[cfg(windows)]
fn main() {
    windows::main();
}

#[cfg(not(windows))]
fn main() {}

#[cfg(windows)]
mod windows {
    use std::ffi::c_void;
    use std::time::{Duration, Instant};

    use windows_sys::Win32::Foundation::HMODULE;
    use windows_sys::Win32::System::LibraryLoader::{
        GetModuleFileNameW, GetModuleHandleW, GetProcAddress, LoadLibraryW,
    };

    macro_rules! imports {
        ($($dll:literal $f:ident;)*) => {
            $(#[cfg_attr(target_arch = "x86", link(name = $dll, kind = "raw-dylib", import_name_type = "undecorated"))]
            #[cfg_attr(not(target_arch = "x86"), link(name = $dll, kind = "raw-dylib"))]
            unsafe extern "system" { fn $f(); })*
            /// Usa todas, para o linker não descartar nenhuma.
            fn touch() -> usize { [$($f as *const () as usize),*].iter().filter(|&&a| a != 0).count() }
        };
    }

    // Uma função de cada DLL do sistema importada pelo jogo (dumpbin /dependents, versão 2.51).
    imports! {
        "user32" GetDesktopWindow;
        "shell32" SHGetKnownFolderPath;
        "shlwapi" PathFileExistsW;
        "dbghelp" EnumerateLoadedModules64;
        "imm32" ImmGetContext;
        "xinput9_1_0" XInputGetState;
        "gdi32" GetStockObject;
        "advapi32" RegOpenKeyExW;
        "ole32" CoCreateGuid;
        "version" VerQueryValueA;
        "setupapi" SetupDiGetClassDevsW;
        "powrprof" CallNtPowerInformation;
        "ws2_32" inet_ntop;
        "winmm" timeGetTime;
        "oleaut32" SysFreeString;
        "winhttp" WinHttpOpen;
    }

    #[cfg_attr(
        target_arch = "x86",
        link(name = "hid", kind = "raw-dylib", import_name_type = "undecorated")
    )]
    #[cfg_attr(not(target_arch = "x86"), link(name = "hid", kind = "raw-dylib"))]
    unsafe extern "system" {
        fn HidD_GetHidGuid(guid: *mut [u8; 16]);
    }

    fn wide(s: &str) -> Vec<u16> {
        s.encode_utf16().chain([0]).collect()
    }

    fn path_of(module: HMODULE) -> String {
        let mut buffer = [0u16; 1024];
        // SAFETY: buffer com o tamanho informado.
        let n = unsafe { GetModuleFileNameW(module, buffer.as_mut_ptr(), buffer.len() as u32) };
        String::from_utf16_lossy(&buffer[..n as usize])
    }

    fn module(name: &str) -> HMODULE {
        // SAFETY: nome terminado em zero.
        unsafe { GetModuleHandleW(wide(name).as_ptr()) }
    }

    pub fn main() {
        println!("imports={}", touch());
        println!("hid={}", path_of(module("hid.dll")));
        println!("powrprof={}", path_of(module("powrprof.dll")));

        let mut guid = [0u8; 16];
        // SAFETY: a função escreve os 16 bytes do GUID.
        unsafe { HidD_GetHidGuid(&mut guid) };
        println!(
            "guid={}",
            guid.iter().map(|b| format!("{b:02x}")).collect::<String>()
        );

        // Todos os exports têm de levar ao mesmo endereço da DLL verdadeira.
        let root = std::env::var("SystemRoot").unwrap_or_default();
        let system = format!("{root}\\System32\\hid.dll");
        // SAFETY: caminho terminado em zero.
        let real = unsafe { LoadLibraryW(wide(&system).as_ptr()) };
        let bytes = std::fs::read(&system).unwrap_or_default();
        let exports = mb_loader::pe::Pe::parse(&bytes)
            .map(|p| p.exports())
            .unwrap_or_default();
        let address = |m: HMODULE, name: *const u8| -> usize {
            // SAFETY: módulo carregado; nome terminado em zero ou número (MAKEINTRESOURCE).
            unsafe { GetProcAddress(m, name) }.map_or(0, |f| f as *const c_void as usize)
        };
        let mut same = 0;
        for export in &exports {
            let name = format!("{}\0", export.name.as_deref().unwrap_or_default());
            let by_name = address(module("hid.dll"), name.as_ptr());
            let by_number = address(module("hid.dll"), export.ordinal as usize as *const u8);
            let expected = address(real, name.as_ptr());
            if expected != 0 && by_name == expected && by_number == expected {
                same += 1;
            }
        }
        println!("real={}", path_of(real));
        println!("exports={same}/{}", exports.len());

        // Espera a proxy dizer no que deu: numa máquina lenta, só carregar a DLL passa de meio segundo. O jogo de verdade não precisa disso.
        let proxied = !path_of(module("hid.dll"))
            .to_lowercase()
            .contains("\\system32\\");
        let start = Instant::now();
        let mut last = (0, Instant::now());
        while proxied && start.elapsed() < Duration::from_secs(60) {
            let log = std::fs::read("modbridge.log").unwrap_or_default();
            if log.len() != last.0 {
                last = (log.len(), Instant::now());
            }
            let log = String::from_utf8_lossy(&log);
            let told = [" ligada", "ficou desligada", "segue sem o ModBridge"];
            // Depois do resultado ainda podem vir os avisos sobre outros mods.
            if told.iter().any(|t| log.contains(t)) && last.1.elapsed() > Duration::from_millis(500)
            {
                break;
            }
            std::thread::sleep(Duration::from_millis(20));
        }
        println!("fim=ok");
    }
}
