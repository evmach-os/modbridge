//! Gera as mensagens de `proto/modbridge/v1` (só prost, sem tonic) e o serde no mapeamento JSON canônico do
//! proto3 (pbjson: lowerCamelCase, int64 como string, oneof pelo nome do campo, enums pelo nome).
//!
//! Por que não reusar o `mb-proto`: ele traz o tonic (clientes/servidores gRPC), que inflaria a staticlib que o
//! plugin C++ linka. Os tipos daqui são os mesmos do `.proto`, então o fio é idêntico.

use std::error::Error;
use std::path::PathBuf;

const PROTO_FILES: [&str; 5] = [
    "common.proto",
    "control.proto",
    "coop.proto",
    "vr.proto",
    "gamelink.proto",
];

fn main() -> Result<(), Box<dyn Error>> {
    // A versão vem da tag (docs/VERSOES.md).
    println!("cargo:rerun-if-env-changed=MODBRIDGE_VERSAO");
    let versao = std::env::var("MODBRIDGE_VERSAO").unwrap_or_else(|_| "0.0.0-dev".into());
    println!("cargo:rustc-env=MB_SHIM_VERSAO={versao}");

    let manifest_dir = PathBuf::from(std::env::var("CARGO_MANIFEST_DIR")?);
    let out_dir = PathBuf::from(std::env::var("OUT_DIR")?);
    // bridge/crates/mb-shim -> raiz do repositório -> proto/
    let proto_root = manifest_dir.join("..").join("..").join("..").join("proto");
    let proto_dir = proto_root.join("modbridge").join("v1");

    let protos: Vec<PathBuf> = PROTO_FILES.iter().map(|f| proto_dir.join(f)).collect();
    for proto in &protos {
        if !proto.exists() {
            return Err(format!("arquivo .proto não encontrado: {}", proto.display()).into());
        }
        println!("cargo:rerun-if-changed={}", proto.display());
    }
    println!("cargo:rerun-if-changed=build.rs");

    let protoc = protoc_bin_vendored::protoc_bin_path()
        .map_err(|e| format!("protoc vendorizado indisponível nesta plataforma: {e:?}"))?;

    let descriptor_path = out_dir.join("modbridge_v1_descriptor.bin");
    let mut config = prost_build::Config::new();
    config.protoc_executable(protoc);
    config.file_descriptor_set_path(&descriptor_path);
    config.compile_protos(&protos, &[proto_root])?;

    let descriptors = std::fs::read(&descriptor_path)?;
    pbjson_build::Builder::new()
        .register_descriptors(&descriptors)?
        .build(&[".modbridge.v1"])?;

    Ok(())
}
