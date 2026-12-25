//! # mb-adapter-vrchat
//!
//! Adaptador do VRChat (id `"vrchat"`, CONTRACTS §14.2). Não há mod no jogo: o adaptador roda
//! **dentro do bridge** (como o mock) e fala com o VRChat por **OSC** (UDP, crate `rosc`):
//!
//! - envio para o VRChat em `127.0.0.1:9000` (`/input/*`, `/chatbox/input`,
//!   `/avatar/parameters/*`);
//! - recebimento em `127.0.0.1:9001` (`/avatar/change`, `/avatar/parameters/*`), ou, com
//!   **OSCQuery** ligado (padrão), numa porta UDP própria anunciada por mDNS (`_osc._udp` e
//!   `_oscjson._tcp`, crate `mdns-sd`) junto com um servidor HTTP mínimo (árvore de endereços
//!   com `/avatar` + `HOST_INFO`). Assim o VRChat manda os dados do avatar para o bridge sem
//!   tomar a porta 9001 de outros apps OSC. O adaptador também procura o OSCQuery do próprio
//!   VRChat (`VRChat-Client-*`) para saber os parâmetros do avatar atual e seus tipos.
//!
//! A sessão `vrchat-<n>` (um link em processo, lado `SIDE_BOTH`) abre quando o processo
//! `VRChat.exe` é detectado (Windows, a cada 2 s) **ou** quando chegam pacotes OSC; fecha quando
//! o processo some e não há tráfego por 10 s.
//!
//! Mapeamento (CONTRACTS §14.2): `set_movement` → `/input/Vertical`, `/input/Horizontal`,
//! `/input/Run`; `look` (só `delta.yaw`) → `/input/LookHorizontal` por um tempo calibrado
//! ([`DEFAULT_LOOK_DEG_PER_SEC`]); `jump` → `/input/Jump`; `chat` → `/chatbox/input`;
//! `use_item` → `/input/UseRight`/`/input/UseLeft`; `set_entity_parameters` →
//! `/avatar/parameters/<nome>`; `play_animation` (`emote:<n>`) → `VRCEmote`; `get_players` → o
//! jogador local (`vrchat-local`). O resto responde `UNSUPPORTED`.
//!
//! O módulo [`sim`] traz um VRChat simulado (UDP) para testes e demonstrações.

mod commands;
mod osc;
pub mod oscquery;
mod process;
mod runtime;
pub mod sim;
mod state;

use std::net::{Ipv4Addr, SocketAddr};
use std::sync::Arc;
use std::time::Duration;

use async_trait::async_trait;
use mb_core::capability::{self, names};
use mb_core::{GameAdapter, RouteTarget};
use mb_proto::v1::command::Op;
use mb_proto::v1::{Capability, Hello, Side, Value};
use mb_proto::{data, protocol_version};

pub use runtime::{VrchatGame, start};

/// ID do jogo (`Hello.game`).
pub const GAME_ID: &str = "vrchat";

/// ID estável do jogador local (o único que o OSC do VRChat expõe).
pub const LOCAL_PLAYER_ID: &str = "vrchat-local";

/// Tipo do jogador local em `EntityState.type`.
pub const PLAYER_TYPE: &str = "vrchat:player";

/// Nome do processo do jogo.
pub const PROCESS_NAME: &str = "VRChat.exe";

/// Porta padrão em que o VRChat recebe OSC.
pub const DEFAULT_OSC_SEND_PORT: u16 = 9000;

/// Porta padrão em que o VRChat manda OSC (sem OSCQuery).
pub const DEFAULT_OSC_LISTEN_PORT: u16 = 9001;

/// Endereço padrão de envio (`--vrchat-osc-send`).
pub const DEFAULT_OSC_SEND: &str = "127.0.0.1:9000";

/// Endereço padrão de recebimento (`--vrchat-osc-listen`).
pub const DEFAULT_OSC_LISTEN: &str = "127.0.0.1:9001";

/// Calibração do olhar: graus por segundo com `/input/LookHorizontal = 1.0`.
///
/// O VRChat não documenta a velocidade de giro do eixo; 90 °/s é a estimativa inicial (giro
/// suave). `Look { delta.yaw = d }` mantém o eixo em ±1 por `|d| / 90` segundos. Ajuste em
/// [`VrchatConfig::look_deg_per_sec`] (no bridge: variável `MODBRIDGE_VRCHAT_LOOK_DPS`).
pub const DEFAULT_LOOK_DEG_PER_SEC: f32 = 90.0;

/// Limite de caracteres do chatbox do VRChat (mensagens maiores são cortadas, com aviso).
pub const CHATBOX_MAX_CHARS: usize = 144;

/// Valor de `params["convention"]` da capacidade `player.look`.
pub const LOOK_CONVENTION: &str = "relative-only";

/// Descrição do olhar (vai em `params["description"]` de `player.look`).
pub const LOOK_DESCRIPTION: &str = "só relativo: delta.yaw em graus (positivo = virar para a \
direita) vira /input/LookHorizontal por um tempo calibrado; delta.pitch, rotação absoluta, \
posição e entidade não são suportados (o OSC do VRChat não expõe a orientação)";

/// Convenção de movimento (vai em `params["convention"]` de `player.movement`).
pub const MOVEMENT_CONVENTION: &str =
    "forward > 0 = para frente (/input/Vertical); strafe > 0 = para a direita (/input/Horizontal); sprint = /input/Run; sneak não existe no OSC";

/// Capacidades do adaptador (CONTRACTS §14.2). Sem NPCs, mundo, percepção ou companheiro —
/// para "ver", usar `media.screen`.
pub const CAPABILITIES: &[&str] = &[
    names::PLAYER_QUERY,
    names::PLAYER_MOVEMENT,
    names::PLAYER_LOOK,
    names::PLAYER_JUMP,
    names::PLAYER_CHAT,
    names::PLAYER_USE_ITEM,
    names::ENTITY_PARAMETERS,
    names::NPC_ANIMATION,
];

/// Configuração do adaptador.
#[derive(Debug, Clone)]
pub struct VrchatConfig {
    /// Para onde o OSC vai (o VRChat recebe em `127.0.0.1:9000`).
    pub osc_send: SocketAddr,
    /// Onde o OSC do VRChat é recebido sem OSCQuery (`127.0.0.1:9001`). Com OSCQuery ativo, o
    /// adaptador usa uma porta própria (escolhida pelo sistema) e a anuncia por mDNS; esta
    /// porta só é usada se o OSCQuery não puder ser iniciado.
    pub osc_listen: SocketAddr,
    /// Anuncia o bridge por OSCQuery (mDNS + HTTP) e consulta o OSCQuery do VRChat.
    pub oscquery: bool,
    /// Procura o processo `VRChat.exe` (só no Windows).
    pub detect_process: bool,
    /// Intervalo da procura pelo processo.
    pub process_poll: Duration,
    /// Sem processo e sem tráfego OSC por este tempo, a sessão fecha.
    pub traffic_timeout: Duration,
    /// Tick do adaptador (agrupa `entity.parameters_changed` e os snapshots).
    pub tick: Duration,
    /// Calibração do olhar (graus por segundo com o eixo em 1.0).
    pub look_deg_per_sec: f32,
    /// Duração de um "toque" de botão (`/input/Jump`, `/input/Use*` sem `hold_ms`).
    pub button_press: Duration,
    /// `PlayAnimation` de emote sem `duration_ms` e sem `loop`: volta `VRCEmote` a 0 depois disto.
    pub emote_reset: Duration,
    /// Espera depois de `/avatar/change` antes de reler a árvore OSCQuery do VRChat.
    pub tree_refresh_delay: Duration,
    /// Nome anunciado no OSCQuery (o VRChat mostra no HUD). Vazio = `ModBridge-<pid>`.
    pub service_name: String,
}

impl Default for VrchatConfig {
    fn default() -> Self {
        Self {
            osc_send: SocketAddr::from((Ipv4Addr::LOCALHOST, DEFAULT_OSC_SEND_PORT)),
            osc_listen: SocketAddr::from((Ipv4Addr::LOCALHOST, DEFAULT_OSC_LISTEN_PORT)),
            oscquery: true,
            detect_process: true,
            process_poll: Duration::from_secs(2),
            traffic_timeout: Duration::from_secs(10),
            tick: Duration::from_millis(50),
            look_deg_per_sec: DEFAULT_LOOK_DEG_PER_SEC,
            button_press: Duration::from_millis(100),
            emote_reset: Duration::from_millis(1000),
            tree_refresh_delay: Duration::from_millis(1500),
            service_name: String::new(),
        }
    }
}

impl VrchatConfig {
    /// Nome do serviço OSCQuery (`ModBridge-<pid>` quando não configurado).
    pub fn effective_service_name(&self) -> String {
        let name = self.service_name.trim();
        if name.is_empty() {
            format!("ModBridge-{}", std::process::id())
        } else {
            name.to_string()
        }
    }

    /// Velocidade de giro efetiva (valores inválidos voltam ao padrão).
    pub fn effective_look_deg_per_sec(&self) -> f32 {
        if self.look_deg_per_sec.is_finite() && self.look_deg_per_sec > 0.0 {
            self.look_deg_per_sec
        } else {
            DEFAULT_LOOK_DEG_PER_SEC
        }
    }
}

/// Erro ao iniciar o adaptador.
#[derive(Debug, thiserror::Error)]
pub enum VrchatError {
    /// Falha de rede (ex.: socket de envio).
    #[error("VRChat: erro de rede: {0}")]
    Io(#[from] std::io::Error),
}

/// Adaptador do VRChat para o `AdapterRegistry`: tudo vai para o único link (`SIDE_BOTH`).
#[derive(Debug, Default, Clone, Copy)]
pub struct VrchatAdapter;

#[async_trait]
impl GameAdapter for VrchatAdapter {
    fn game(&self) -> &str {
        GAME_ID
    }

    fn capabilities(&self) -> &'static [&'static str] {
        CAPABILITIES
    }

    fn route(&self, _op: &Op) -> RouteTarget {
        RouteTarget::Any
    }
}

/// Fábrica para o `AdapterRegistry`.
pub fn factory() -> Arc<dyn GameAdapter> {
    Arc::new(VrchatAdapter)
}

/// Capacidades declaradas no `Hello` (e nos `CapabilitiesUpdate`), com os `params`.
/// `writable` = nomes graváveis conhecidos do avatar atual (`None` = ainda não conhecidos).
pub fn capabilities(config: &VrchatConfig, writable: Option<&[String]>) -> Vec<Capability> {
    let mut caps = capability::capabilities(CAPABILITIES);
    for cap in &mut caps {
        match cap.name.as_str() {
            names::PLAYER_LOOK => {
                cap.params = data([
                    ("convention", Value::string(LOOK_CONVENTION)),
                    ("description", Value::string(LOOK_DESCRIPTION)),
                    (
                        "deg_per_sec",
                        Value::double(f64::from(config.effective_look_deg_per_sec())),
                    ),
                ]);
            }
            names::PLAYER_MOVEMENT => {
                cap.params = data([("convention", Value::string(MOVEMENT_CONVENTION))]);
            }
            names::PLAYER_CHAT => {
                cap.params = data([
                    ("max_length", Value::from(CHATBOX_MAX_CHARS)),
                    ("commands", Value::bool(false)),
                    ("target", Value::string("chatbox")),
                ]);
            }
            names::NPC_ANIMATION => {
                cap.params = data([
                    ("scope", Value::string("self")),
                    ("format", Value::string("emote:<n>")),
                ]);
            }
            names::ENTITY_PARAMETERS => {
                if let Some(list) = writable {
                    cap.params = data([("writable", Value::list(list.iter().cloned()))]);
                }
            }
            _ => {}
        }
    }
    caps
}

/// `Hello` do link em processo.
pub fn hello(instance_id: &str, process_id: u32, config: &VrchatConfig, oscquery: bool) -> Hello {
    Hello {
        protocol_version: Some(protocol_version()),
        game: GAME_ID.to_string(),
        game_version: String::new(),
        side: Side::Both as i32,
        instance_id: instance_id.to_string(),
        capabilities: capabilities(config, None),
        shim_version: env!("CARGO_PKG_VERSION").to_string(),
        process_id,
        extra: data([
            ("osc_active", Value::bool(false)),
            ("avatar_id", Value::string("")),
            ("oscquery", Value::bool(oscquery)),
            ("osc_send", Value::string(config.osc_send.to_string())),
        ]),
    }
}

#[cfg(test)]
mod tests;
