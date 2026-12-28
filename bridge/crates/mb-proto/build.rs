//! Gera o código Rust (mensagens prost + clientes/servidores tonic) a partir de
//! `proto/modbridge/v1/*.proto`, usando o `protoc` vendorizado (não exige protoc
//! instalado no sistema).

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
    let manifest_dir = PathBuf::from(std::env::var("CARGO_MANIFEST_DIR")?);
    // bridge/crates/mb-proto -> raiz do repositório -> proto/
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

    let mut config = prost_build::Config::new();
    config.protoc_executable(protoc);

    let includes: Vec<PathBuf> = vec![proto_root];

    tonic_prost_build::configure()
        .build_client(true)
        .build_server(true)
        .build_transport(true)
        .compile_with_config(config, protos.as_slice(), includes.as_slice())?;

    Ok(())
}
