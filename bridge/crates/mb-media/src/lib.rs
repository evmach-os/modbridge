//! # mb-media
//!
//! Parte "universal" do ModBridge, que funciona com qualquer jogo sem shim:
//!
//! * **Input virtual**: teclado e mouse via `SendInput` (scan codes, para jogos que leem raw
//!   input) e controle Xbox 360 virtual via driver ViGEmBus (`vigem-client`).
//! * **Captura de tela** com Windows Graphics Capture, reduzida na CPU e publicada em
//!   `Local\ModBridge.Frames` (CONTRACTS §8.1).
//! * **Captura de áudio** com WASAPI loopback (dispositivo padrão ou só um processo), publicada
//!   em `Local\ModBridge.Audio` (CONTRACTS §8.2).
//! * **Instalação do ViGEmBus com consentimento** ([`gamepad_setup`], CONTRACTS §9).
//! * **Ferramentas de mídia** (CONTRACTS §15, tudo desligado até ser pedido): prints PNG/JPEG
//!   (WIC), clipes de áudio WAV (só o áudio do jogo por padrão), clipes de vídeo H.264+AAC em MP4
//!   (Media Foundation, ≤ 1280x720, ≤ 15 fps) e replay buffer. Arquivos na pasta de mídia com
//!   retenção; avisos por [`MediaEvent`] ([`Media::subscribe_media_events`]).
//!
//! A API pública é a de CONTRACTS §10.1 ([`Media`], [`MediaConfig`], [`MediaError`],
//! [`gamepad_setup::run_setup`], [`gamepad_setup::detect`]). Fora do Windows o crate compila e
//! tudo devolve [`MediaError::Unsupported`].

mod capture;
mod error;
mod events;
pub mod gamepad_setup;
mod input;
mod listen;
mod media_store;
mod shm;
#[cfg(windows)]
mod tools;
mod util;
#[cfg(windows)]
mod win;

use std::path::PathBuf;
#[cfg(windows)]
use std::time::Duration;

use mb_proto::v1::{
    AudioDevice, Capability, CaptureFrameRequest, CaptureFrameResponse, CaptureScreenshotRequest,
    InputStatus, ListenConfig, MediaFile, MediaStatus, MediaToolsStatus, SaveReplayRequest,
    Screenshot, SendGamepadRequest, SendKeysRequest, SendMouseRequest, StartAudioCaptureRequest,
    StartAudioClipsRequest, StartScreenCaptureRequest, StartVideoClipsRequest,
};
use tokio::sync::broadcast;

pub use error::MediaError;
pub use events::MediaEvent;
/// Tipos de evento das ferramentas (`media.screenshot`, `media.audio_clip`...).
pub use events::kind as media_event_kind;
pub use listen::{Listener, ListeningConfig};
pub use shm::{AUDIO_MAPPING, FRAMES_MAPPING};

/// Versão das capacidades declaradas por este crate (CONTRACTS §4: "Nomes fixos (versão 1)").
pub const CAPABILITY_VERSION: u32 = 1;

/// Nomes das capacidades que este crate pode declarar.
pub mod capability {
    /// Teclado virtual (SendInput).
    pub const INPUT_KEYBOARD: &str = "input.keyboard";
    /// Mouse virtual (SendInput).
    pub const INPUT_MOUSE: &str = "input.mouse";
    /// Controle Xbox 360 virtual (ViGEmBus).
    pub const INPUT_GAMEPAD: &str = "input.gamepad";
    /// Captura de tela (Windows Graphics Capture).
    pub const MEDIA_SCREEN: &str = "media.screen";
    /// Captura de áudio (WASAPI loopback).
    pub const MEDIA_AUDIO: &str = "media.audio";
    /// Clipes de vídeo/replay (Media Foundation com encoder H.264). Prints usam `media.screen`.
    pub const MEDIA_CLIPS: &str = "media.clips";
}

/// Configuração do [`Media`].
#[derive(Debug, Clone)]
pub struct MediaConfig {
    /// Pode perguntar no console (primeira execução sem ViGEmBus). `false` com `--no-prompt`.
    pub interactive: bool,
    /// Diretório de dados (`MODBRIDGE_HOME` ou `%LOCALAPPDATA%\ModBridge`): `bridge.json`,
    /// `downloads\`.
    pub home_dir: PathBuf,
    /// Quem pode ouvir o microfone e o som do jogo.
    pub listening: ListeningConfig,
}

/// `%ProgramData%\Evmach\ModBridge`, se a pessoa a escolheu no Studio (que a cria e dá acesso só a ela).
pub fn shared_home_dir() -> Option<PathBuf> {
    let base = std::env::var_os("ProgramData").filter(|v| !v.is_empty())?;
    let dir = PathBuf::from(base).join("Evmach").join("ModBridge");
    std::fs::read_dir(&dir).is_ok().then_some(dir)
}

impl MediaConfig {
    /// Diretório de dados padrão: `MODBRIDGE_HOME`, senão [`shared_home_dir`], senão `%LOCALAPPDATA%\ModBridge`
    /// (CONTRACTS §3).
    pub fn default_home_dir() -> PathBuf {
        if let Some(h) = std::env::var_os("MODBRIDGE_HOME").filter(|v| !v.is_empty()) {
            return PathBuf::from(h);
        }
        if let Some(shared) = shared_home_dir() {
            return shared;
        }
        if let Some(l) = std::env::var_os("LOCALAPPDATA").filter(|v| !v.is_empty()) {
            return PathBuf::from(l).join("ModBridge");
        }
        if let Some(h) = std::env::var_os("HOME").filter(|v| !v.is_empty()) {
            return PathBuf::from(h).join(".modbridge");
        }
        std::env::temp_dir().join("ModBridge")
    }
}

impl Default for MediaConfig {
    fn default() -> Self {
        MediaConfig {
            interactive: false,
            home_dir: Self::default_home_dir(),
            listening: ListeningConfig::default(),
        }
    }
}

/// Fachada do crate: input virtual, captura e ferramentas de mídia. `Send + Sync`; compartilhe
/// via `Arc`.
pub struct Media {
    config: MediaConfig,
    events: events::EventSink,
    store: media_store::MediaStore,
    listening: listen::Listening,
    #[cfg(windows)]
    tools: tools::ToolsManager,
    #[cfg(windows)]
    gamepad: input::gamepad::GamepadManager,
    #[cfg(windows)]
    screen: capture::screen::ScreenManager,
    #[cfg(windows)]
    audio: capture::audio::AudioManager,
    #[cfg(windows)]
    screen_supported: bool,
}

/// Garante em tempo de compilação que `Media` é `Send + Sync`.
#[allow(dead_code)]
fn _assert_media_is_send_sync() {
    fn check<T: Send + Sync>() {}
    check::<Media>();
}

/// Timeout padrão de `CaptureFrame` quando `timeout_ms = 0`.
#[cfg(windows)]
const DEFAULT_CAPTURE_TIMEOUT_MS: i64 = 1_000;
/// Timeout máximo aceito em `CaptureFrame`.
#[cfg(windows)]
const MAX_CAPTURE_TIMEOUT_MS: i64 = 60_000;

impl Media {
    /// Cria o `Media`. Não fala com drivers nem pergunta nada; veja [`Media::init`].
    pub fn new(config: MediaConfig) -> Self {
        let events = events::EventSink::new();
        let store = media_store::MediaStore::new(&config.home_dir);
        #[cfg(windows)]
        {
            let screen_supported = capture::screen::is_supported();
            if !screen_supported {
                tracing::warn!(
                    "Windows Graphics Capture indisponível; capacidade media.screen desativada"
                );
            }
            let clips_supported = capture::mf::probe_clips_support();
            let tools = tools::ToolsManager::new(store.clone(), events.clone(), clips_supported);
            Media {
                config,
                events,
                store,
                listening: listen::Listening::default(),
                tools,
                gamepad: input::gamepad::GamepadManager::new(),
                screen: capture::screen::ScreenManager::new(),
                audio: capture::audio::AudioManager::new(),
                screen_supported,
            }
        }
        #[cfg(not(windows))]
        {
            Media {
                config,
                events,
                store,
                listening: listen::Listening::default(),
            }
        }
    }

    /// Configuração em uso.
    pub fn config(&self) -> &MediaConfig {
        &self.config
    }

    /// Roda a detecção do ViGEmBus (e o prompt de primeira execução, se `interactive`).
    ///
    /// Sem o driver: com console interativo e sem decisão anterior em `bridge.json`, pergunta
    /// "Instalar o driver ViGEmBus para o controle virtual? [s/N]"; grava a resposta; se aceitar,
    /// instala ([`gamepad_setup`]). Recusa ou falha desativam só `input.gamepad`, com o motivo em
    /// `InputStatus.gamepad_reason` e no log.
    ///
    /// Também prepara a pasta de mídia das ferramentas: lê/cria `media` em `bridge.json`, aplica
    /// a retenção e inicia a limpeza periódica (a cada 5 min).
    pub async fn init(&self) {
        self.init_gamepad().await;
        let store = self.store.clone();
        if let Err(e) = tokio::task::spawn_blocking(move || store.ensure_ready()).await {
            tracing::warn!(error = %e, "falha ao preparar a pasta de mídia");
        }
    }

    async fn init_gamepad(&self) {
        #[cfg(windows)]
        {
            use gamepad_setup::{DriverStatus, GamepadDecision, SETUP_HINT};

            let status = match tokio::task::spawn_blocking(gamepad_setup::detect).await {
                Ok(s) => s,
                Err(e) => DriverStatus {
                    reason: format!("falha na detecção do ViGEmBus: {e}"),
                    ..Default::default()
                },
            };
            if status.is_ready() {
                tracing::info!(
                    version = status.version.as_deref().unwrap_or("desconhecida"),
                    "controle virtual disponível (ViGEmBus)"
                );
                self.gamepad.set_available(status.version.clone());
                return;
            }

            let home = &self.config.home_dir;
            let decision = gamepad_setup::read_decision(home);
            let interactive = self.config.interactive && gamepad_setup::stdin_is_terminal();
            let reason: String = match decision {
                None if interactive => match gamepad_setup::ask_install().await {
                    Some(true) => {
                        if let Err(e) =
                            gamepad_setup::save_decision(home, GamepadDecision::Accepted)
                        {
                            tracing::warn!(error = %e, "não foi possível gravar bridge.json");
                        }
                        match gamepad_setup::install(home).await {
                            Ok(version) => {
                                tracing::info!(%version, "controle virtual disponível (ViGEmBus)");
                                self.gamepad.set_available(Some(version));
                                return;
                            }
                            Err(e) => format!("a instalação do ViGEmBus falhou: {e}"),
                        }
                    }
                    Some(false) => {
                        if let Err(e) =
                            gamepad_setup::save_decision(home, GamepadDecision::Declined)
                        {
                            tracing::warn!(error = %e, "não foi possível gravar bridge.json");
                        }
                        "instalação do driver ViGEmBus recusada pelo usuário".to_string()
                    }
                    None => format!("{} (sem resposta à pergunta de instalação)", status.reason),
                },
                Some(GamepadDecision::Declined) => format!(
                    "{} (o usuário recusou instalar o driver; decisão em bridge.json)",
                    status.reason
                ),
                _ => status.reason.clone(),
            };
            let reason = format!("{reason}; {SETUP_HINT}");
            tracing::warn!(%reason, "controle virtual (input.gamepad) desativado");
            self.gamepad.set_unavailable(reason, status.version.clone());
        }
        #[cfg(not(windows))]
        {
            tracing::info!("mb-media: plataforma sem suporte; Input/Media respondem Unsupported");
        }
    }

    /// Capacidades disponíveis agora: "input.keyboard", "input.mouse", "input.gamepad" (se o
    /// driver estiver ok), "media.screen", "media.audio" e "media.clips" (se o Media Foundation
    /// tiver encoder H.264; sondado uma vez em [`Media::new`]).
    pub fn capabilities(&self) -> Vec<Capability> {
        #[allow(unused_mut)]
        let mut names: Vec<&'static str> = Vec::new();
        #[cfg(windows)]
        {
            names.push(capability::INPUT_KEYBOARD);
            names.push(capability::INPUT_MOUSE);
            if self.gamepad.status().available {
                names.push(capability::INPUT_GAMEPAD);
            }
            if self.screen_supported {
                names.push(capability::MEDIA_SCREEN);
            }
            names.push(capability::MEDIA_AUDIO);
            if self.screen_supported && self.tools.clips_supported() {
                names.push(capability::MEDIA_CLIPS);
            }
        }
        names
            .into_iter()
            .map(|name| Capability {
                name: name.to_string(),
                version: CAPABILITY_VERSION,
                ..Default::default()
            })
            .collect()
    }

    /// Estado do input virtual (`Input.GetInputStatus`).
    pub fn input_status(&self) -> InputStatus {
        #[cfg(windows)]
        {
            let g = self.gamepad.status();
            InputStatus {
                keyboard: true,
                mouse: true,
                gamepad: g.available,
                gamepad_reason: if g.available { String::new() } else { g.reason },
                gamepad_driver_version: g.version.unwrap_or_default(),
                ..Default::default()
            }
        }
        #[cfg(not(windows))]
        {
            InputStatus {
                keyboard: false,
                mouse: false,
                gamepad: false,
                gamepad_reason: "mb-media só funciona no Windows".to_string(),
                ..Default::default()
            }
        }
    }

    /// `Input.SendKeys`: ações TAP/PRESS/RELEASE (scan codes) e texto Unicode.
    pub async fn send_keys(&self, req: SendKeysRequest) -> Result<(), MediaError> {
        #[cfg(windows)]
        {
            input::keyboard::send_keys(req).await
        }
        #[cfg(not(windows))]
        {
            let _ = req;
            Err(MediaError::unsupported_platform())
        }
    }

    /// `Input.SendMouse`: movimento relativo/absoluto, botões e roda.
    pub async fn send_mouse(&self, req: SendMouseRequest) -> Result<(), MediaError> {
        #[cfg(windows)]
        {
            input::mouse::send_mouse(req).await
        }
        #[cfg(not(windows))]
        {
            let _ = req;
            Err(MediaError::unsupported_platform())
        }
    }

    /// `Input.SendGamepad`: estado completo de um controle Xbox 360 virtual (0..=3).
    pub async fn send_gamepad(&self, req: SendGamepadRequest) -> Result<(), MediaError> {
        #[cfg(windows)]
        {
            self.gamepad.send(req).await
        }
        #[cfg(not(windows))]
        {
            let _ = req;
            Err(MediaError::unsupported_platform())
        }
    }

    /// `Media.StartScreenCapture`. `target_pid`: preenchido pelo mb-server a partir da sessão
    /// (`SessionInfo.process_id`) quando `req.session` não é vazio.
    pub async fn start_screen_capture(
        &self,
        req: StartScreenCaptureRequest,
        target_pid: Option<u32>,
    ) -> Result<MediaStatus, MediaError> {
        #[cfg(windows)]
        {
            if !self.screen_supported {
                return Err(MediaError::Unsupported(
                    "Windows Graphics Capture indisponível neste sistema (requer Windows 10 1903+)"
                        .to_string(),
                ));
            }
            self.screen.start(req, target_pid).await?;
            Ok(self.media_status())
        }
        #[cfg(not(windows))]
        {
            let _ = (req, target_pid);
            Err(MediaError::unsupported_platform())
        }
    }

    /// `Media.StopScreenCapture` (idempotente).
    pub async fn stop_screen_capture(&self) -> Result<MediaStatus, MediaError> {
        #[cfg(windows)]
        {
            self.screen.stop().await;
            Ok(self.media_status())
        }
        #[cfg(not(windows))]
        {
            Err(MediaError::unsupported_platform())
        }
    }

    /// `Media.CaptureFrame`: espera o próximo quadro publicado (até `timeout_ms`, padrão 1000).
    /// Com `on_demand`, é o que dispara a publicação.
    pub async fn capture_frame(
        &self,
        req: CaptureFrameRequest,
    ) -> Result<CaptureFrameResponse, MediaError> {
        #[cfg(windows)]
        {
            if req.timeout_ms < 0 {
                return Err(MediaError::invalid(format!(
                    "timeout_ms não pode ser negativo (recebido {})",
                    req.timeout_ms
                )));
            }
            let ms = if req.timeout_ms == 0 {
                DEFAULT_CAPTURE_TIMEOUT_MS
            } else {
                req.timeout_ms.min(MAX_CAPTURE_TIMEOUT_MS)
            };
            let p = self
                .screen
                .capture_frame(Duration::from_millis(ms as u64))
                .await?;
            Ok(CaptureFrameResponse {
                seq: p.seq,
                width: p.width,
                height: p.height,
                timestamp_us: p.timestamp_us,
                ..Default::default()
            })
        }
        #[cfg(not(windows))]
        {
            let _ = req;
            Err(MediaError::unsupported_platform())
        }
    }

    /// `Media.StartAudioCapture`. `target_pid` como em [`Media::start_screen_capture`]; usado
    /// para o process loopback quando `process_only` e `process_id = 0`.
    pub async fn start_audio_capture(
        &self,
        req: StartAudioCaptureRequest,
        target_pid: Option<u32>,
    ) -> Result<MediaStatus, MediaError> {
        #[cfg(windows)]
        {
            self.audio.start(req, target_pid).await?;
            Ok(self.media_status())
        }
        #[cfg(not(windows))]
        {
            let _ = (req, target_pid);
            Err(MediaError::unsupported_platform())
        }
    }

    /// `Media.StopAudioCapture` (idempotente).
    pub async fn stop_audio_capture(&self) -> Result<MediaStatus, MediaError> {
        #[cfg(windows)]
        {
            self.audio.stop().await;
            Ok(self.media_status())
        }
        #[cfg(not(windows))]
        {
            Err(MediaError::unsupported_platform())
        }
    }

    /// `Media.GetMediaStatus`.
    pub fn media_status(&self) -> MediaStatus {
        #[cfg(windows)]
        {
            let s = self.screen.stats();
            let a = self.audio.stats();
            MediaStatus {
                screen_active: s.active,
                screen_target: s.target,
                width: s.width,
                height: s.height,
                fps: s.fps,
                frames_written: s.frames_written,
                frames_mapping: FRAMES_MAPPING.to_string(),
                audio_active: a.active,
                sample_rate: a.sample_rate,
                channels: a.channels as u32,
                audio_bytes_written: a.bytes_written,
                audio_mapping: AUDIO_MAPPING.to_string(),
                audio_format: a.format,
                ..Default::default()
            }
        }
        #[cfg(not(windows))]
        {
            MediaStatus {
                frames_mapping: FRAMES_MAPPING.to_string(),
                audio_mapping: AUDIO_MAPPING.to_string(),
                ..Default::default()
            }
        }
    }

    /// `Media.CaptureScreenshot`: um quadro do alvo (ou o último da captura de tela ativa no
    /// mesmo alvo), PNG/JPEG com WIC; opcionalmente salvo na pasta de mídia (evento
    /// `media.screenshot`). `target_pid` como em [`Media::start_screen_capture`].
    pub async fn capture_screenshot(
        &self,
        req: CaptureScreenshotRequest,
        target_pid: Option<u32>,
    ) -> Result<Screenshot, MediaError> {
        #[cfg(windows)]
        {
            if !self.screen_supported {
                return Err(MediaError::Unsupported(
                    "Windows Graphics Capture indisponível neste sistema (requer Windows 10 1903+)"
                        .to_string(),
                ));
            }
            self.tools
                .capture_screenshot(req, target_pid, &self.screen)
                .await
        }
        #[cfg(not(windows))]
        {
            let _ = (req, target_pid);
            Err(MediaError::unsupported_platform())
        }
    }

    /// `Media.StartAudioClips`: clipes WAV do áudio do jogo (process loopback de `process_id`
    /// ou `target_pid`); o sistema todo só com `system_audio = true`. Eventos `media.audio_clip`.
    pub async fn start_audio_clips(
        &self,
        req: StartAudioClipsRequest,
        target_pid: Option<u32>,
    ) -> Result<MediaToolsStatus, MediaError> {
        #[cfg(windows)]
        {
            self.tools.start_audio_clips(req, target_pid).await?;
            Ok(self.media_tools_status())
        }
        #[cfg(not(windows))]
        {
            let _ = (req, target_pid);
            Err(MediaError::unsupported_platform())
        }
    }

    /// `Media.StopAudioClips` (idempotente; o clipe em andamento é salvo com motivo `stop`).
    pub async fn stop_audio_clips(&self) -> Result<MediaToolsStatus, MediaError> {
        #[cfg(windows)]
        {
            self.tools.stop_audio_clips().await;
            Ok(self.media_tools_status())
        }
        #[cfg(not(windows))]
        {
            Err(MediaError::unsupported_platform())
        }
    }

    /// `Media.StartVideoClips`: clipes contínuos (`clip_seconds`) e/ou replay buffer
    /// (`replay_seconds`) em H.264+AAC/MP4. Requer a capacidade `media.clips`.
    pub async fn start_video_clips(
        &self,
        req: StartVideoClipsRequest,
        target_pid: Option<u32>,
    ) -> Result<MediaToolsStatus, MediaError> {
        #[cfg(windows)]
        {
            if !self.screen_supported {
                return Err(MediaError::Unsupported(
                    "Windows Graphics Capture indisponível neste sistema (requer Windows 10 1903+)"
                        .to_string(),
                ));
            }
            self.tools
                .start_video_clips(req, target_pid, &self.screen)
                .await?;
            Ok(self.media_tools_status())
        }
        #[cfg(not(windows))]
        {
            let _ = (req, target_pid);
            Err(MediaError::unsupported_platform())
        }
    }

    /// `Media.StopVideoClips` (idempotente; fecha o clipe atual e descarta o replay buffer).
    pub async fn stop_video_clips(&self) -> Result<MediaToolsStatus, MediaError> {
        #[cfg(windows)]
        {
            self.tools.stop_video_clips().await;
            Ok(self.media_tools_status())
        }
        #[cfg(not(windows))]
        {
            Err(MediaError::unsupported_platform())
        }
    }

    /// `Media.SaveReplay`: os últimos `seconds` (0 = tudo) do replay buffer num MP4, a partir do
    /// keyframe mais próximo, sem recodificar. Evento `media.replay_saved`.
    pub async fn save_replay(&self, req: SaveReplayRequest) -> Result<MediaFile, MediaError> {
        #[cfg(windows)]
        {
            self.tools.save_replay(req).await
        }
        #[cfg(not(windows))]
        {
            let _ = req;
            Err(MediaError::unsupported_platform())
        }
    }

    /// `Media.GetMediaToolsStatus`.
    pub fn media_tools_status(&self) -> MediaToolsStatus {
        #[cfg(windows)]
        {
            self.tools.status()
        }
        #[cfg(not(windows))]
        {
            MediaToolsStatus {
                output_dir: self.store.root().to_string_lossy().into_owned(),
                ..Default::default()
            }
        }
    }

    /// `Listening.Listen`: abre uma fonte. Quem chama já conferiu a chave
    /// ([`ListeningConfig::allows`]); `process_id` é o do jogo, usado só para o som do jogo.
    pub fn listen(
        &self,
        config: &ListenConfig,
        process_id: Option<u32>,
    ) -> Result<Listener, MediaError> {
        self.listening
            .listen(&self.config.listening, config, process_id)
    }

    /// `Listening.ListAudioDevices`: os microfones conectados (não abre nenhum).
    pub async fn microphones(&self) -> Result<Vec<AudioDevice>, MediaError> {
        tokio::task::spawn_blocking(listen::microphones)
            .await
            .map_err(|e| MediaError::failed(format!("lista de microfones: {e}")))?
    }

    /// Eventos das ferramentas (`media.*`). O mb-server repassa cada um ao barramento do core
    /// com [`MediaEvent::into_event`]. Assinantes lentos recebem `Lagged`.
    pub fn subscribe_media_events(&self) -> broadcast::Receiver<MediaEvent> {
        self.events.subscribe()
    }

    /// Para capturas e ferramentas e desconecta os controles virtuais (encerramento limpo do
    /// bridge). Opcional: o `Drop` também encerra as threads.
    pub async fn shutdown(&self) {
        #[cfg(windows)]
        {
            self.tools.shutdown().await;
            self.screen.stop().await;
            self.audio.stop().await;
            self.gamepad.shutdown();
        }
    }
}
