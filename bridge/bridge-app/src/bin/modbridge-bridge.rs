//! `modbridge-bridge`: o bridge (sidecar) do ModBridge.
//!
//! Escreve `MODBRIDGE_READY control_pipe=<nome ou -> control_tcp=<host:porta>
//! gamelink=<host:porta>` no stdout quando todos os listeners estão abertos e roda até
//! Ctrl+C.

use std::process::ExitCode;

use clap::Parser;
use modbridge_bridge_app::{ServeArgs, run_serve};

/// Bridge do ModBridge: Control API (gRPC) para o host e Game Link para os jogos.
#[derive(Debug, Parser)]
#[command(name = "modbridge-bridge", version = mb_proto::BRIDGE_VERSION, about)]
struct Cli {
    #[command(flatten)]
    serve: ServeArgs,

    /// Só diz se há um headset pronto e sai: a situação (`connected`, `missing`, `none` ou `error`), o programa de VR e o
    /// headset, um por linha.
    #[arg(long, exclusive = true)]
    vr_headset: bool,
}

/// Num processo à parte: um programa de VR com defeito não derruba ninguém.
#[cfg(windows)]
fn vr_headset() -> [String; 3] {
    use mb_vr::VrError;
    let say = |state: &str, runtime: String, headset: String| [state.into(), runtime, headset];
    match mb_vr::openxr::OpenXrRuntime::connect("ModBridge") {
        Ok(runtime) => {
            let info = runtime.info();
            say("connected", info.runtime.clone(), info.headset.clone())
        }
        Err(VrError::HeadsetMissing(runtime)) => say("missing", runtime, String::new()),
        Err(VrError::RuntimeMissing(_)) => say("none", String::new(), String::new()),
        Err(e) => say(
            "error",
            e.to_string().replace(['\r', '\n'], " "),
            String::new(),
        ),
    }
}

#[cfg(not(windows))]
fn vr_headset() -> [String; 3] {
    ["none".into(), String::new(), String::new()]
}

#[tokio::main]
async fn main() -> ExitCode {
    modbridge_bridge_app::crash::install();
    let cli = Cli::parse();
    if cli.vr_headset {
        println!("{}", vr_headset().join("\n"));
        return ExitCode::SUCCESS;
    }
    match run_serve(cli.serve).await {
        Ok(()) => ExitCode::SUCCESS,
        Err(e) => {
            eprintln!("modbridge-bridge: erro: {e:#}");
            ExitCode::FAILURE
        }
    }
}
