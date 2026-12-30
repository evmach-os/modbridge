//! `modbridge`: CLI do ModBridge.
//!
//! - `modbridge bridge [...]` — igual a `modbridge-bridge`;
//! - `modbridge setup gamepad [--yes]` — instala o driver ViGEmBus (controle virtual);
//! - `modbridge status [--control <pipe://nome|tcp://host:porta>]` — sessões e capacidades;
//! - `modbridge medir [--segundos 60] [--json]` — quanto o ModBridge e o jogo gastam, e o tempo dos quadros.

use std::process::ExitCode;

use clap::{Parser, Subcommand};
use modbridge_bridge_app::measure::run::{MeasureArgs, run_measure};
use modbridge_bridge_app::{ServeArgs, home, init_tracing, run_serve, status};

/// CLI do ModBridge.
#[derive(Debug, Parser)]
#[command(name = "modbridge", version = mb_proto::BRIDGE_VERSION, about)]
struct Cli {
    #[command(subcommand)]
    command: CliCommand,
}

#[derive(Debug, Subcommand)]
enum CliCommand {
    /// Inicia o bridge (igual a `modbridge-bridge`).
    Bridge(ServeArgs),
    /// Configurações opcionais.
    Setup {
        #[command(subcommand)]
        what: SetupCommand,
    },
    /// Mostra as sessões e capacidades de um bridge em execução.
    Status {
        /// Alvo do Control API (padrão: MODBRIDGE_CONTROL, senão pipe e depois TCP).
        #[arg(long, value_name = "pipe://NOME|tcp://HOST:PORTA")]
        control: Option<String>,
    },
    /// Mede processador, memória, resposta e o tempo dos quadros do jogo.
    Medir(MeasureArgs),
}

#[derive(Debug, Subcommand)]
enum SetupCommand {
    /// Detecta e, com o seu aceite, instala o driver ViGEmBus (controle virtual).
    Gamepad {
        /// Não pergunta: aceita a instalação.
        #[arg(long)]
        yes: bool,
    },
}

async fn run(cli: Cli) -> anyhow::Result<()> {
    match cli.command {
        CliCommand::Bridge(args) => run_serve(args).await,
        CliCommand::Setup {
            what: SetupCommand::Gamepad { yes },
        } => {
            init_tracing("info");
            let home = home::home_dir();
            match mb_media::gamepad_setup::run_setup(&home, yes).await {
                Ok(version) => {
                    println!(
                        "Driver ViGEmBus pronto (versão {version}). O controle virtual \
                         (input.gamepad) fica disponível na próxima vez que o bridge iniciar."
                    );
                    Ok(())
                }
                Err(e) => Err(anyhow::anyhow!(
                    "não foi possível configurar o controle virtual: {e}"
                )),
            }
        }
        CliCommand::Status { control } => status::run_status(control).await,
        CliCommand::Medir(args) => run_measure(args).await,
    }
}

#[tokio::main]
async fn main() -> ExitCode {
    modbridge_bridge_app::crash::install();
    let cli = Cli::parse();
    match run(cli).await {
        Ok(()) => ExitCode::SUCCESS,
        Err(e) => {
            eprintln!("modbridge: erro: {e:#}");
            ExitCode::FAILURE
        }
    }
}
