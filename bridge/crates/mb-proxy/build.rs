//! Gera a tabela de exports da proxy.
//!
//! Padrão: imita `hid.dll` e carrega `modbridge_cyberpunk.dll`. Para outro jogo:
//! - `MODBRIDGE_PROXY_DLL`: DLL imitada; precisa de uma lista em `exports/<nome>.txt`;
//! - `MODBRIDGE_PROXY_PAYLOAD`: DLL carregada ao lado dela.

use std::path::Path;

use mb_loader::proxy::ProxySpec;

fn main() {
    println!("cargo:rerun-if-env-changed=MODBRIDGE_PROXY_DLL");
    println!("cargo:rerun-if-env-changed=MODBRIDGE_PROXY_PAYLOAD");
    let dll = std::env::var("MODBRIDGE_PROXY_DLL").unwrap_or_else(|_| "hid.dll".to_string());
    let payload = std::env::var("MODBRIDGE_PROXY_PAYLOAD")
        .unwrap_or_else(|_| "modbridge_cyberpunk.dll".to_string());
    println!("cargo:rustc-env=MODBRIDGE_PROXY_DLL={dll}");
    println!("cargo:rustc-env=MODBRIDGE_PROXY_PAYLOAD={payload}");

    let list = Path::new("exports")
        .join(dll.to_lowercase())
        .with_extension("txt");
    println!("cargo:rerun-if-changed={}", list.display());
    let text = std::fs::read_to_string(&list).unwrap_or_else(|e| {
        panic!(
            "{}: {e}. Gere com: cargo run -p mb-loader --example inspecionar -- --exports {dll}",
            list.display()
        )
    });
    let spec = ProxySpec::parse(&dll, &text).unwrap_or_else(|e| panic!("{e}"));

    // O `link.exe` só aceita export encaminhado vindo da seção `.drectve` de um objeto (ver `link_directives`).
    let arch = std::env::var("CARGO_CFG_TARGET_ARCH").unwrap_or_default();
    let directives = spec.link_directives(if arch == "x86" { 32 } else { 64 });
    let source = format!(
        "#[used]\n#[unsafe(link_section = \".drectve\")]\nstatic EXPORTS: [u8; {}] = *b{directives:?};\n",
        directives.len()
    );
    let out = std::env::var("OUT_DIR").expect("OUT_DIR vem do cargo");
    std::fs::write(Path::new(&out).join("exports.rs"), source).expect("gravar exports.rs");
}
