//! Olha a pasta de um jogo, **sem alterar nada**, e diz qual DLL do sistema a proxy pode imitar.
//!
//! ```text
//! cargo run -p mb-loader --example inspecionar -- "<pasta>\Jogo.exe"
//! cargo run -p mb-loader --example inspecionar -- --exports hid.dll      # lista para o mb-proxy
//! ```

use std::path::{Path, PathBuf};
use std::process::{Command, ExitCode};

use mb_loader::pe::Pe;
use mb_loader::proxy::{ProxySpec, foreign_proxies};

fn main() -> ExitCode {
    let args: Vec<String> = std::env::args().skip(1).collect();
    let system32 =
        PathBuf::from(std::env::var_os("SystemRoot").unwrap_or_default()).join("System32");
    let result = match args.as_slice() {
        [flag, dll] if flag == "--exports" => std::fs::read(system32.join(dll))
            .map_err(|e| format!("{dll}: {e}"))
            .and_then(|bytes| ProxySpec::from_dll(dll, &bytes))
            .map(|spec| print!("{}", spec.to_list())),
        [exe] => inspect(Path::new(exe), &system32),
        _ => Err("uso: inspecionar <executável> | --exports <dll do sistema>".to_string()),
    };
    match result {
        Ok(()) => ExitCode::SUCCESS,
        Err(e) => {
            eprintln!("{e}");
            ExitCode::FAILURE
        }
    }
}

fn inspect(exe: &Path, system32: &Path) -> Result<(), String> {
    let dir = exe.parent().ok_or("caminho sem pasta")?;
    let bytes = std::fs::read(exe).map_err(|e| format!("{}: {e}", exe.display()))?;
    let pe = Pe::parse(&bytes).map_err(|e| e.to_string())?;
    match pe.version() {
        Some(v) => println!(
            "versão: arquivo {:?}, produto {:?} ({})",
            v.file, v.product, v.description
        ),
        None => println!("versão: nenhuma gravada no arquivo"),
    }

    println!("\nproxies de outros mods:");
    let foreign = foreign_proxies(dir, system32, "");
    for p in &foreign {
        println!("  {} — {}", p.file, p.description);
    }
    if foreign.is_empty() {
        println!("  nenhuma");
    }

    println!("\nDLLs do sistema importadas pelo executável:");
    let known = known_dlls();
    for dll in pe.imports() {
        let Ok(original) = std::fs::read(system32.join(&dll)) else {
            continue;
        };
        let exports = Pe::parse(&original).map(|p| p.exports().len()).unwrap_or(0);
        let state = if known.iter().any(|k| k.eq_ignore_ascii_case(&dll))
            || dll.eq_ignore_ascii_case("ntdll.dll")
        {
            "não serve: o Windows sempre usa a do System32".to_string()
        } else if dir.join(&dll).exists() {
            "ocupada na pasta do jogo".to_string()
        } else {
            format!("LIVRE ({exports} exports)")
        };
        println!("  {dll:<20} {state}");
    }
    Ok(())
}

/// DLLs que o Windows nunca procura na pasta do executável.
fn known_dlls() -> Vec<String> {
    let key = r"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\KnownDLLs";
    let Ok(out) = Command::new("reg").args(["query", key]).output() else {
        return Vec::new();
    };
    String::from_utf8_lossy(&out.stdout)
        .lines()
        .filter_map(|l| {
            l.split_once("REG_SZ")
                .map(|(_, dll)| dll.trim().to_string())
        })
        .collect()
}
