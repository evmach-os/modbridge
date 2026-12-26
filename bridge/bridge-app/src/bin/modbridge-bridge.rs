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
}

#[tokio::main]
async fn main() -> ExitCode {
    modbridge_bridge_app::crash::install();
    let cli = Cli::parse();
    match run_serve(cli.serve).await {
        Ok(()) => ExitCode::SUCCESS,
        Err(e) => {
            eprintln!("modbridge-bridge: erro: {e:#}");
            ExitCode::FAILURE
        }
    }
}
