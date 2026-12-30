//! # modbridge-bridge-app
//!
//! Código compartilhado pelos binários `modbridge-bridge` (sidecar) e `modbridge`
//! (CLI), e pelos testes de integração: montagem do core com os adaptadores, mídia,
//! Game Link, Control API, sessão mock, adaptador do VRChat (OSC, em processo) e a linha
//! `MODBRIDGE_READY`.

pub mod cli;
pub mod client;
pub mod crash;
pub mod home;
pub mod measure;
pub mod status;

use std::io::Write;
use std::net::{Ipv4Addr, SocketAddr};
use std::path::PathBuf;
use std::sync::Arc;

use anyhow::Context;
use mb_adapter_mock::{MockConfig, MockGame};
use mb_adapter_vrchat::{VrchatConfig, VrchatGame};
use mb_core::{AdapterRegistry, Core, CoreConfig};
use mb_gamelink::{GameLinkConfig, GameLinkServer};
use mb_media::{Media, MediaConfig};
use mb_server::{ControlContext, ControlServer, ControlServerConfig};
use tracing::{error, info, warn};

pub use cli::ServeArgs;

/// Mídia (input virtual + captura) ligada ou não.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum MediaMode {
    /// `--no-media`: Input/Media respondem `UNAVAILABLE`.
    Disabled,
    /// Inicializa o `mb-media`.
    Enabled {
        /// Pode perguntar no console (primeira execução sem ViGEmBus).
        interactive: bool,
        /// `MODBRIDGE_HOME` ou `%LOCALAPPDATA%\ModBridge`.
        home_dir: PathBuf,
    },
}

/// Opções do bridge já resolvidas.
#[derive(Debug, Clone)]
pub struct BridgeOptions {
    /// Nome do named pipe (ou caminho do socket Unix); `None` = sem pipe.
    pub control_pipe: Option<String>,
    /// Endereço TCP do Control API (porta 0 = escolhida pelo sistema).
    pub control_tcp: SocketAddr,
    /// Endereço do Game Link (porta 0 = escolhida pelo sistema).
    pub gamelink: SocketAddr,
    /// Cria a sessão simulada `mock-1` ao iniciar.
    pub mock: bool,
    /// Mídia.
    pub media: MediaMode,
    /// Adaptador do VRChat (OSC/OSCQuery, em processo); `None` = `--no-vrchat`.
    pub vrchat: Option<VrchatConfig>,
    /// A pasta do registro dos quadros lentos; `None` = sem registro.
    pub slow_log: Option<PathBuf>,
}

impl BridgeOptions {
    /// Opções para testes: TCP em portas livres, sem pipe, sem mídia, com o mock e sem o
    /// VRChat (que abriria portas UDP e o mDNS).
    pub fn for_tests() -> Self {
        Self {
            control_pipe: None,
            control_tcp: SocketAddr::from((Ipv4Addr::LOCALHOST, 0)),
            gamelink: SocketAddr::from((Ipv4Addr::LOCALHOST, 0)),
            mock: true,
            media: MediaMode::Disabled,
            vrchat: None,
            slow_log: None,
        }
    }
}

/// Registro dos jogos que precisam de um adaptador próprio. O core nunca cita jogos; é aqui que
/// eles entram. Um jogo que chega por conector não entra: ele usa o
/// [`GenericAdapter`](mb_core::adapter::GenericAdapter), e valem as capacidades que a DLL dele anuncia.
pub fn default_registry() -> AdapterRegistry {
    AdapterRegistry::new()
        .with(mb_adapter_mock::GAME_ID, mb_adapter_mock::factory)
        .with(mb_adapter_minecraft::GAME_ID, mb_adapter_minecraft::factory)
        .with(mb_adapter_skyrim::GAME_ID, mb_adapter_skyrim::factory)
        .with(mb_adapter_bg3::GAME_ID, mb_adapter_bg3::factory)
        .with(mb_adapter_witcher3::GAME_ID, mb_adapter_witcher3::factory)
        .with(mb_adapter_cyberpunk::GAME_ID, mb_adapter_cyberpunk::factory)
        .with(mb_adapter_re4_2005::GAME_ID, mb_adapter_re4_2005::factory)
        .with(mb_adapter_vrchat::GAME_ID, mb_adapter_vrchat::factory)
}

/// Bridge em execução.
pub struct RunningBridge {
    core: Arc<Core>,
    gamelink: GameLinkServer,
    control: ControlServer,
    mock: Option<MockGame>,
    vrchat: Option<VrchatGame>,
    media: Option<Arc<Media>>,
    slow_log: Option<measure::log::SlowLog>,
}

impl std::fmt::Debug for RunningBridge {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("RunningBridge")
            .field("gamelink", &self.gamelink.local_addr())
            .field("control_tcp", &self.control.tcp_addr())
            .field("control_pipe", &self.control.pipe_name())
            .field("mock", &self.mock.as_ref().map(MockGame::session_id))
            .field("vrchat", &self.vrchat)
            .field("media", &self.media.is_some())
            .finish()
    }
}

impl RunningBridge {
    /// Núcleo.
    pub fn core(&self) -> &Arc<Core> {
        &self.core
    }

    /// Endereço real do Game Link.
    pub fn gamelink_addr(&self) -> SocketAddr {
        self.gamelink.local_addr()
    }

    /// Endereço real do Control API (TCP).
    pub fn control_tcp_addr(&self) -> Option<SocketAddr> {
        self.control.tcp_addr()
    }

    /// Nome do pipe do Control API (como configurado).
    pub fn control_pipe(&self) -> Option<&str> {
        self.control.pipe_name()
    }

    /// Sessão simulada (`--mock`).
    pub fn mock_session(&self) -> Option<&str> {
        self.mock.as_ref().map(MockGame::session_id)
    }

    /// Mídia ativa.
    pub fn media(&self) -> Option<&Arc<Media>> {
        self.media.as_ref()
    }

    /// Adaptador do VRChat em execução (portas OSC reais, sessão atual).
    pub fn vrchat(&self) -> Option<&VrchatGame> {
        self.vrchat.as_ref()
    }

    /// A linha que o bridge escreve no stdout quando está pronto (CONTRACTS §3).
    pub fn ready_line(&self) -> String {
        format!(
            "MODBRIDGE_READY control_pipe={} control_tcp={} gamelink={}",
            self.control_pipe().unwrap_or("-"),
            self.control_tcp_addr()
                .map(|a| a.to_string())
                .unwrap_or_else(|| "-".to_string()),
            self.gamelink_addr()
        )
    }

    /// Encerra tudo: `Goodbye` para os shims, para o mock, fecha os listeners.
    pub async fn shutdown(self, reason: &str) {
        info!(reason, "encerrando o bridge");
        self.core.shutdown(reason);
        if let Some(mock) = self.mock {
            mock.stop().await;
        }
        if let Some(vrchat) = self.vrchat {
            vrchat.stop().await;
        }
        self.gamelink.shutdown().await;
        self.control.shutdown().await;
        if let Some(log) = self.slow_log {
            log.stop().await;
        }
        info!("bridge encerrado");
    }
}

/// Monta e inicia o bridge (sem escrever a linha READY).
pub async fn start_bridge(opts: BridgeOptions) -> anyhow::Result<RunningBridge> {
    let core = Core::new(CoreConfig::default(), default_registry());
    info!(games = ?core.adapters().games(), "adaptadores registrados");

    let media = match &opts.media {
        MediaMode::Disabled => {
            info!("mb-media desativado (--no-media): Input/Media respondem UNAVAILABLE");
            None
        }
        MediaMode::Enabled {
            interactive,
            home_dir,
        } => {
            let media = Media::new(MediaConfig {
                interactive: *interactive,
                home_dir: home_dir.clone(),
                listening: mb_media::ListeningConfig::from_env(),
            });
            media.init().await;
            Some(Arc::new(media))
        }
    };

    let gamelink = mb_gamelink::start(
        core.clone(),
        GameLinkConfig {
            bind: opts.gamelink,
            ..GameLinkConfig::default()
        },
    )
    .await
    .with_context(|| format!("não foi possível abrir o Game Link em {}", opts.gamelink))?;

    let control = match mb_server::start(
        ControlContext::new(core.clone(), media.clone()),
        ControlServerConfig {
            tcp: Some(opts.control_tcp),
            pipe: opts.control_pipe.clone(),
        },
    )
    .await
    {
        Ok(c) => c,
        Err(e) => {
            gamelink.shutdown().await;
            return Err(anyhow::Error::new(e).context(format!(
                "não foi possível abrir o Control API (tcp {}, pipe {})",
                opts.control_tcp,
                opts.control_pipe.as_deref().unwrap_or("-")
            )));
        }
    };

    let mock = if opts.mock {
        match mb_adapter_mock::start(core.clone(), MockConfig::default()).await {
            Ok(game) => Some(game),
            Err(e) => {
                error!(error = %e, "não foi possível iniciar a sessão mock");
                gamelink.shutdown().await;
                control.shutdown().await;
                return Err(anyhow::Error::new(e).context("não foi possível iniciar a sessão mock"));
            }
        }
    } else {
        None
    };

    // VRChat: falhar aqui nunca impede o bridge de subir (vira aviso no log).
    let vrchat = match opts.vrchat.clone() {
        None => {
            info!("adaptador do VRChat desativado (--no-vrchat)");
            None
        }
        Some(config) => match mb_adapter_vrchat::start(core.clone(), config).await {
            Ok(game) => Some(game),
            Err(e) => {
                warn!(error = %e, "adaptador do VRChat não iniciou; seguindo sem ele");
                None
            }
        },
    };

    let slow_log = opts.slow_log.clone();
    let slow_log = slow_log.map(|folder| measure::log::SlowLog::start(&core, folder));

    Ok(RunningBridge {
        core,
        gamelink,
        control,
        mock,
        vrchat,
        media,
        slow_log,
    })
}

/// Inicializa o `tracing` no stderr (o stdout fica livre para a linha READY).
/// `MODBRIDGE_LOG` (sintaxe do `EnvFilter`) tem precedência sobre `level`.
pub fn init_tracing(level: &str) {
    use tracing_subscriber::EnvFilter;
    let filter = EnvFilter::try_from_env("MODBRIDGE_LOG")
        .unwrap_or_else(|_| EnvFilter::new(format!("{level},h2=warn,hyper=warn,tower=warn")));
    let _ = tracing_subscriber::fmt()
        .with_env_filter(filter)
        .with_writer(std::io::stderr)
        .with_target(false)
        .try_init();
}

/// Escreve a linha READY no stdout e dá flush.
pub fn print_ready(line: &str) -> std::io::Result<()> {
    let stdout = std::io::stdout();
    let mut out = stdout.lock();
    writeln!(out, "{line}")?;
    out.flush()
}

/// `modbridge-bridge` / `modbridge bridge`: inicia, escreve READY, espera Ctrl+C e
/// encerra limpo. Fechar o stdin não encerra o bridge.
pub async fn run_serve(args: ServeArgs) -> anyhow::Result<()> {
    init_tracing(&args.log_level);
    let opts = args.to_options().await?;
    let bridge = start_bridge(opts).await?;
    print_ready(&bridge.ready_line()).context("falha ao escrever a linha READY no stdout")?;
    info!(
        gamelink = %bridge.gamelink_addr(),
        control_tcp = ?bridge.control_tcp_addr(),
        control_pipe = ?bridge.control_pipe(),
        mock = ?bridge.mock_session(),
        vrchat_osc_listen = ?bridge.vrchat().and_then(VrchatGame::osc_listen_addr),
        vrchat_oscquery = ?bridge.vrchat().and_then(VrchatGame::oscquery_addr),
        "bridge pronto; Ctrl+C encerra"
    );
    wait_for_ctrl_c().await;
    bridge.shutdown("bridge encerrado (Ctrl+C)").await;
    Ok(())
}

async fn wait_for_ctrl_c() {
    if let Err(e) = tokio::signal::ctrl_c().await {
        error!(error = %e, "não foi possível ouvir Ctrl+C; o bridge roda até ser morto");
        std::future::pending::<()>().await;
    }
}
