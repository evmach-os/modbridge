//! Argumentos de linha de comando do bridge (CONTRACTS §3).

use std::io::IsTerminal;
use std::net::SocketAddr;

use anyhow::{Context, anyhow};
use clap::Args;
use mb_adapter_vrchat::VrchatConfig;
use tracing::warn;

use crate::{BridgeOptions, MediaMode, home, measure};

/// Nome padrão do named pipe do Control API.
pub const DEFAULT_CONTROL_PIPE: &str = "modbridge-control";
/// Endereço TCP padrão do Control API.
pub const DEFAULT_CONTROL_TCP: &str = "127.0.0.1:47900";
/// Endereço padrão do Game Link.
pub const DEFAULT_GAMELINK: &str = "127.0.0.1:47800";
/// Para onde vai o OSC do VRChat (porta de entrada do jogo).
pub const DEFAULT_VRCHAT_OSC_SEND: &str = mb_adapter_vrchat::DEFAULT_OSC_SEND;
/// Onde o OSC do VRChat é recebido quando o OSCQuery não é usado.
pub const DEFAULT_VRCHAT_OSC_LISTEN: &str = mb_adapter_vrchat::DEFAULT_OSC_LISTEN;
/// Variável de ambiente com a calibração do olhar no VRChat (graus/s com o eixo em 1.0).
pub const ENV_VRCHAT_LOOK_DPS: &str = "MODBRIDGE_VRCHAT_LOOK_DPS";

/// Opções de `modbridge-bridge` (e de `modbridge bridge`).
#[derive(Debug, Clone, Args)]
pub struct ServeArgs {
    /// Nome do named pipe do Control API (\\.\pipe\<nome>; socket Unix fora do Windows).
    #[arg(long, value_name = "NOME", default_value = DEFAULT_CONTROL_PIPE)]
    pub control_pipe: String,

    /// Endereço TCP do Control API (porta 0 = escolhida pelo sistema).
    #[arg(long, value_name = "HOST:PORTA", default_value = DEFAULT_CONTROL_TCP)]
    pub control_tcp: String,

    /// Não abre o named pipe (só TCP).
    #[arg(long)]
    pub no_control_pipe: bool,

    /// Endereço do Game Link (porta 0 = escolhida pelo sistema).
    #[arg(long, value_name = "HOST:PORTA", default_value = DEFAULT_GAMELINK)]
    pub gamelink: String,

    /// Cria a sessão simulada `mock-1` ao iniciar.
    #[arg(long)]
    pub mock: bool,

    /// Nunca pergunta nada no console (testes/CI).
    #[arg(long)]
    pub no_prompt: bool,

    /// Não inicializa o mb-media (Input/Media respondem UNAVAILABLE).
    #[arg(long)]
    pub no_media: bool,

    /// Não grava o registro dos quadros lentos dos jogos.
    #[arg(long)]
    pub no_slow_log: bool,

    /// Não inicia o adaptador do VRChat (OSC/OSCQuery).
    #[arg(long)]
    pub no_vrchat: bool,

    /// Para onde o OSC do VRChat é mandado (porta de entrada do jogo).
    #[arg(long, value_name = "HOST:PORTA", default_value = DEFAULT_VRCHAT_OSC_SEND)]
    pub vrchat_osc_send: String,

    /// Onde o OSC do VRChat é recebido sem OSCQuery (porta 0 = escolhida pelo sistema).
    #[arg(long, value_name = "HOST:PORTA", default_value = DEFAULT_VRCHAT_OSC_LISTEN)]
    pub vrchat_osc_listen: String,

    /// Não usa OSCQuery (sem anúncio mDNS): recebe o OSC do VRChat em --vrchat-osc-listen.
    #[arg(long)]
    pub vrchat_no_oscquery: bool,

    /// Nível de log (stderr). `MODBRIDGE_LOG` tem precedência.
    #[arg(
        long,
        value_name = "NÍVEL",
        default_value = "info",
        value_parser = ["error", "warn", "info", "debug", "trace"]
    )]
    pub log_level: String,
}

impl ServeArgs {
    /// Resolve endereços e monta as opções do bridge.
    pub async fn to_options(&self) -> anyhow::Result<BridgeOptions> {
        let control_tcp = resolve_addr(&self.control_tcp)
            .await
            .context("--control-tcp")?;
        let gamelink = resolve_addr(&self.gamelink).await.context("--gamelink")?;
        let media = if self.no_media {
            MediaMode::Disabled
        } else {
            MediaMode::Enabled {
                interactive: !self.no_prompt && std::io::stdin().is_terminal(),
                home_dir: home::home_dir(),
            }
        };
        let control_pipe = if self.no_control_pipe || self.control_pipe.trim().is_empty() {
            None
        } else {
            Some(self.control_pipe.trim().to_string())
        };
        let vrchat = if self.no_vrchat {
            None
        } else {
            Some(self.vrchat_config().await?)
        };
        Ok(BridgeOptions {
            control_pipe,
            control_tcp,
            gamelink,
            mock: self.mock,
            media,
            vrchat,
            slow_log: (!self.no_slow_log).then(|| measure::folder(&home::home_dir())),
        })
    }

    /// Configuração do adaptador do VRChat a partir das flags (e de `MODBRIDGE_VRCHAT_LOOK_DPS`).
    pub async fn vrchat_config(&self) -> anyhow::Result<VrchatConfig> {
        let osc_send = resolve_addr(&self.vrchat_osc_send)
            .await
            .context("--vrchat-osc-send")?;
        let osc_listen = resolve_addr(&self.vrchat_osc_listen)
            .await
            .context("--vrchat-osc-listen")?;
        let mut config = VrchatConfig {
            osc_send,
            osc_listen,
            oscquery: !self.vrchat_no_oscquery,
            ..VrchatConfig::default()
        };
        if let Ok(text) = std::env::var(ENV_VRCHAT_LOOK_DPS) {
            match text.trim().parse::<f32>() {
                Ok(v) if v.is_finite() && v > 0.0 => config.look_deg_per_sec = v,
                _ => warn!(
                    value = %text,
                    "{ENV_VRCHAT_LOOK_DPS} inválida (esperado número de graus/s > 0); usando o padrão"
                ),
            }
        }
        Ok(config)
    }
}

/// Converte `host:porta` (ou `tcp://host:porta`) em endereço de socket.
pub async fn resolve_addr(text: &str) -> anyhow::Result<SocketAddr> {
    let text = text.trim();
    let text = text.strip_prefix("tcp://").unwrap_or(text);
    if let Ok(addr) = text.parse::<SocketAddr>() {
        return Ok(addr);
    }
    let mut addrs = tokio::net::lookup_host(text)
        .await
        .with_context(|| format!("endereço inválido: {text}"))?;
    addrs
        .next()
        .ok_or_else(|| anyhow!("endereço sem resolução: {text}"))
}

#[cfg(test)]
mod tests {
    use super::*;
    use clap::Parser;

    #[derive(Debug, Parser)]
    struct Cli {
        #[command(flatten)]
        serve: ServeArgs,
    }

    #[test]
    fn defaults_follow_contract() {
        let cli = Cli::parse_from(["modbridge-bridge"]);
        assert_eq!(cli.serve.control_pipe, "modbridge-control");
        assert_eq!(cli.serve.control_tcp, "127.0.0.1:47900");
        assert_eq!(cli.serve.gamelink, "127.0.0.1:47800");
        assert_eq!(cli.serve.log_level, "info");
        assert!(!cli.serve.mock && !cli.serve.no_media && !cli.serve.no_prompt);
        // VRChat ligado por padrão, nas portas do jogo, com OSCQuery.
        assert!(!cli.serve.no_vrchat && !cli.serve.vrchat_no_oscquery);
        assert_eq!(cli.serve.vrchat_osc_send, "127.0.0.1:9000");
        assert_eq!(cli.serve.vrchat_osc_listen, "127.0.0.1:9001");
    }

    #[tokio::test]
    async fn vrchat_flags_build_config() {
        let cli = Cli::parse_from([
            "modbridge-bridge",
            "--vrchat-osc-send",
            "127.0.0.1:19000",
            "--vrchat-osc-listen",
            "127.0.0.1:0",
            "--vrchat-no-oscquery",
            "--no-media",
            "--no-control-pipe",
        ]);
        let opts = cli.serve.to_options().await.expect("opções");
        let vrchat = opts.vrchat.expect("VRChat ligado");
        assert_eq!(vrchat.osc_send.port(), 19000);
        assert_eq!(vrchat.osc_listen.port(), 0);
        assert!(!vrchat.oscquery);

        let cli = Cli::parse_from(["modbridge-bridge", "--no-vrchat", "--no-media"]);
        let opts = cli.serve.to_options().await.expect("opções");
        assert!(opts.vrchat.is_none());
    }

    #[test]
    fn flags_parse() {
        let cli = Cli::parse_from([
            "modbridge-bridge",
            "--control-pipe",
            "x",
            "--control-tcp",
            "127.0.0.1:0",
            "--gamelink",
            "127.0.0.1:0",
            "--mock",
            "--no-prompt",
            "--no-media",
            "--no-control-pipe",
            "--log-level",
            "debug",
        ]);
        assert!(cli.serve.mock && cli.serve.no_media && cli.serve.no_prompt);
        assert!(cli.serve.no_control_pipe);
        assert_eq!(cli.serve.log_level, "debug");
        assert!(Cli::try_parse_from(["x", "--log-level", "verbose"]).is_err());
    }

    #[tokio::test]
    async fn options_resolve_addresses() {
        let cli = Cli::parse_from([
            "modbridge-bridge",
            "--control-tcp",
            "tcp://127.0.0.1:0",
            "--gamelink",
            "127.0.0.1:5",
            "--no-media",
            "--no-control-pipe",
        ]);
        let opts = cli.serve.to_options().await.expect("opções");
        assert_eq!(opts.control_tcp.port(), 0);
        assert_eq!(opts.gamelink.port(), 5);
        assert_eq!(opts.control_pipe, None);
        assert_eq!(opts.media, MediaMode::Disabled);
    }
}
