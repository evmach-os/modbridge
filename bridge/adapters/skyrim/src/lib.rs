//! # mb-adapter-skyrim
//!
//! Adaptador do Skyrim Special Edition (id de jogo `skyrim`, fase 8 / v0.4; CONTRACTS §22.8 e
//! [PLANO-SKYRIM](../../../docs/propostas/PLANO-SKYRIM.md)).
//!
//! O jogo conecta por **um só link** (`SIDE_BOTH`): o `ModBridge.dll` (plugin SKSE) embute o
//! `mb-shim` (cliente Game Link em Rust, `staticlib`) e aplica os comandos na thread principal do
//! jogo. Por isso o roteamento é `RouteTarget::Any` e o adaptador não executa nada localmente.
//!
//! O shim declara no `Hello` só as capacidades que já implementa (elas entram por marco: M2
//! protagonista e mundo, M3 NPCs/percepção/eventos de diálogo, missão e lugar, M4 companheira,
//! M5 fabricar, M6 piloto automático). [`CAPABILITIES`] é o conjunto que o Skyrim pode declarar:
//! se uma delas faltar na sessão, o core responde `UNAVAILABLE` (o lado do jogo ainda não a
//! trouxe), e não `UNIMPLEMENTED`. O que o Skyrim não tem (blocos) fica de fora.
//!
//! Convenções do contrato no Skyrim (o próprio shim converte; aqui só as constantes e a validação
//! dos formatos, usadas em testes, logs e ferramentas):
//!
//! - posição em metros ([`UNITS_PER_M`] unidades do jogo = 1 m), eixo **z** para cima
//!   (`params["up_axis"] = "z"`, `params["units_per_m"] = 70` na `world.query`);
//! - entidade = RefID em hex com 8 dígitos (`"0x00012345"`, [`format_ref_id`]/[`parse_ref_id`]);
//! - forma base = `"Plugin.esm|0xLLLLLL"` (id local de 24 bits; ESL: 12 bits; [`parse_form_key`]);
//! - ângulos em graus (yaw 0 = norte, +y, sentido horário);
//! - `world` = o espaço de mundo ou a célula interior (`"Tamriel"`, `"WhiterunDragonsreach"`).
//!
//! TODO(fase-8, skyrim): conferir no M2 se o `Hello` do plugin traz `up_axis`/`units_per_m` e,
//! se o shim passar a mandar valores no formato do jogo em `extra`, traduzir aqui.

use std::sync::Arc;

use async_trait::async_trait;
use mb_core::capability::names;
use mb_core::{GameAdapter, RouteTarget};
use mb_proto::v1::command::Op;
use mb_proto::v1::{SessionInfo, Side};
use tracing::{debug, info};

/// ID do jogo (igual ao `Hello.game` do plugin).
pub const GAME_ID: &str = "skyrim";

/// Unidades do jogo por metro (`params["units_per_m"]`).
pub const UNITS_PER_M: f64 = 70.0;

/// Eixo para cima (`params["up_axis"]`).
pub const UP_AXIS: &str = "z";

/// Capacidades que o Skyrim pode declarar (tudo do contrato menos o que é de jogos de voxel:
/// `world.block`, `world.blocks` e `companion.dig`). O shim declara, de fato, só o que já
/// implementa.
pub const CAPABILITIES: &[&str] = &[
    // M2: protagonista e mundo.
    names::PLAYER_QUERY,
    names::PLAYER_MOVEMENT,
    names::PLAYER_LOOK,
    names::PLAYER_JUMP,
    names::PLAYER_TELEPORT,
    names::PLAYER_USE_ITEM,
    names::PLAYER_ATTACK,
    names::PLAYER_CHAT,
    names::PLAYER_INVENTORY,
    names::PLAYER_EQUIP,
    names::WORLD_QUERY,
    names::WORLD_TIME,
    names::WORLD_WEATHER,
    names::EVENTS_ENTITY,
    // M3: mundo vivo.
    names::WORLD_SPAWN,
    names::WORLD_DESPAWN,
    names::NPC_QUERY,
    names::NPC_GOALS,
    names::NPC_MOVE_TO,
    names::NPC_FOLLOW,
    names::NPC_ATTACK,
    names::NPC_LOOK_AT,
    names::NPC_ANIMATION,
    names::NPC_SAY,
    names::PERCEPTION_VISION,
    names::PERCEPTION_HEARING,
    names::EVENTS_PERCEPTION,
    names::ENTITY_PARAMETERS,
    names::EVENTS_DIALOGUE,
    names::EVENTS_QUEST,
    names::EVENTS_LOCATION,
    // Protocolo 1.9 (complemento): objetos por perto (portas, baús, veios, estações, corpos). O plugin
    // implementa o `get_objects` (games/skyrim/plugin/src/Objects.cpp) e declara quando verificado em jogo.
    names::WORLD_OBJECTS,
    // M4: companheira.
    names::COMPANION_SPAWN,
    names::COMPANION_CONTROL,
    names::COMPANION_INVENTORY,
    names::COMPANION_INTERACT,
    names::COMPANION_ABILITIES,
    names::COMPANION_APPEARANCE,
    names::EVENTS_COMPANION,
    // M5: fabricar (forja, fundição, alquimia, cozinha).
    names::COMPANION_CRAFT,
    // M6: piloto automático do protagonista.
    names::PLAYER_AUTOPILOT,
    names::PLAYER_TASKS,
    // Protocolo 1.11: co-op entre computadores.
    names::COOP_POSE,
    names::COOP_PUPPET,
    names::COOP_COMBAT,
];

/// Capacidades que o Skyrim **não** declara (o jogo não tem o conceito).
pub const NOT_APPLICABLE: &[&str] = &[
    // O menu do ModBridge ainda não abre dentro do Skyrim.
    names::COOP_MENU,
    names::WORLD_BLOCK,
    names::WORLD_BLOCKS,
    names::COMPANION_DIG,
    // Protocolo 1.10: no Skyrim a voz sai do Studio, já posicionada.
    names::COMPANION_VOICE,
    // Só os jogos que entram por DLL convidam pela Steam.
    names::COOP_INVITE,
    // Protocolo 1.13: o plugin não tem VR.
    names::VR_STATUS,
    names::VR_POSE,
    names::VR_INPUT,
    names::VR_HAPTICS,
    names::VR_GESTURE,
    names::VR_RULES,
    // Protocolo 1.15: o plugin ainda não divide o progresso.
    names::COOP_PROGRESS,
];

/// Formata um RefID como o contrato espera (`"0x00012345"`).
pub fn format_ref_id(ref_id: u32) -> String {
    format!("0x{ref_id:08X}")
}

/// Lê um RefID do contrato (`"0x00012345"`; aceita minúsculas e sem os zeros à esquerda).
pub fn parse_ref_id(text: &str) -> Option<u32> {
    let hex = text
        .trim()
        .strip_prefix("0x")
        .or_else(|| text.trim().strip_prefix("0X"))?;
    if hex.is_empty() || hex.len() > 8 {
        return None;
    }
    u32::from_str_radix(hex, 16).ok()
}

/// Forma base do contrato: `"Plugin.esm|0xLLLLLL"`.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct FormKey {
    /// Arquivo do plugin (`Skyrim.esm`, `ModBridge.esp`...).
    pub plugin: String,
    /// Id local (24 bits; num ESL, 12 bits).
    pub local_id: u32,
}

impl FormKey {
    /// Texto do contrato (`"Skyrim.esm|0x012E49"`).
    pub fn to_contract(&self) -> String {
        format!("{}|0x{:06X}", self.plugin, self.local_id)
    }

    /// O plugin é um ESL (`.esl`, ou um `.esp`/`.esm` com a flag, que só o jogo sabe)? Aqui só
    /// pela extensão.
    pub fn is_light_by_extension(&self) -> bool {
        self.plugin.to_ascii_lowercase().ends_with(".esl")
    }
}

/// Lê uma forma base do contrato. Recusa plugin sem extensão conhecida, id maior que 24 bits e,
/// num `.esl`, maior que 12 bits.
pub fn parse_form_key(text: &str) -> Option<FormKey> {
    let (plugin, id) = text.trim().split_once('|')?;
    let plugin = plugin.trim();
    let lower = plugin.to_ascii_lowercase();
    if plugin.len() <= 4 || ![".esm", ".esp", ".esl"].iter().any(|e| lower.ends_with(e)) {
        return None;
    }
    let hex = id
        .trim()
        .strip_prefix("0x")
        .or_else(|| id.trim().strip_prefix("0X"))?;
    if hex.is_empty() || hex.len() > 6 {
        return None;
    }
    let local_id = u32::from_str_radix(hex, 16).ok()?;
    let key = FormKey {
        plugin: plugin.to_string(),
        local_id,
    };
    if key.is_light_by_extension() && local_id > 0xFFF {
        return None;
    }
    Some(key)
}

/// Unidades do jogo → metros.
pub fn units_to_m(units: f64) -> f64 {
    units / UNITS_PER_M
}

/// Metros → unidades do jogo.
pub fn m_to_units(m: f64) -> f64 {
    m * UNITS_PER_M
}

/// Adaptador do Skyrim.
#[derive(Debug, Default, Clone, Copy)]
pub struct SkyrimAdapter;

#[async_trait]
impl GameAdapter for SkyrimAdapter {
    fn game(&self) -> &str {
        GAME_ID
    }

    fn capabilities(&self) -> &'static [&'static str] {
        CAPABILITIES
    }

    /// Um link só (o plugin é shim e adaptador do lado do jogo).
    fn route(&self, _op: &Op) -> RouteTarget {
        RouteTarget::Any
    }

    fn on_link_opened(&self, session: &SessionInfo, side: Side) {
        info!(
            session = %session.id,
            side = side.as_str_name(),
            game_version = %session.game_version,
            capabilities = session.capabilities.len(),
            "Skyrim: plugin conectado"
        );
    }

    fn on_link_closed(&self, session_id: &str, side: Side, reason: &str) {
        debug!(session = %session_id, side = side.as_str_name(), reason, "Skyrim: plugin desconectado");
    }
}

/// Fábrica para o `AdapterRegistry`.
pub fn factory() -> Arc<dyn GameAdapter> {
    Arc::new(SkyrimAdapter)
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_core::capability::{GAME_CAPABILITIES, capabilities};
    use mb_core::{AdapterRegistry, ChannelTransport, Core, CoreConfig, CoreError};
    use mb_proto::protocol_version;
    use mb_proto::v1::bridge_message::Msg as BridgeMsg;
    use mb_proto::v1::control_companion_request::Action as CompanionAction;
    use mb_proto::v1::{
        CommandResult, CompanionAppearance, CompanionBreakBlock, CompanionUseAbility,
        ControlCompanionRequest, GetPlayersRequest, Hello, ResultCode,
    };

    #[test]
    fn declares_everything_but_voxel_capabilities() {
        let a = SkyrimAdapter;
        assert_eq!(a.game(), "skyrim");
        let mut all: Vec<&str> = CAPABILITIES.to_vec();
        all.extend(NOT_APPLICABLE);
        all.sort_unstable();
        let mut expected = GAME_CAPABILITIES.to_vec();
        expected.sort_unstable();
        assert_eq!(
            all, expected,
            "cada capacidade de jogo está numa das duas listas"
        );
        for c in NOT_APPLICABLE {
            assert!(!CAPABILITIES.contains(c), "{c}");
        }
        assert_eq!(
            a.route(&Op::GetPlayers(Default::default())),
            RouteTarget::Any
        );
    }

    #[test]
    fn ref_ids_and_form_keys() {
        assert_eq!(format_ref_id(0x12345), "0x00012345");
        assert_eq!(format_ref_id(0x14), "0x00000014");
        assert_eq!(parse_ref_id("0x00012345"), Some(0x12345));
        assert_eq!(parse_ref_id("0xff000abc"), Some(0xFF00_0ABC));
        assert_eq!(parse_ref_id("12345"), None);
        assert_eq!(parse_ref_id("0x"), None);
        assert_eq!(parse_ref_id("0x123456789"), None);

        let k = parse_form_key("Skyrim.esm|0x012E49").expect("forma");
        assert_eq!(k.plugin, "Skyrim.esm");
        assert_eq!(k.local_id, 0x12E49);
        assert_eq!(k.to_contract(), "Skyrim.esm|0x012E49");
        assert!(parse_form_key("ModBridge.esl|0x801").is_some());
        assert!(
            parse_form_key("ModBridge.esl|0x1801").is_none(),
            "ESL: 12 bits"
        );
        assert!(parse_form_key("Skyrim.esm|0x1000000").is_none(), "24 bits");
        assert!(parse_form_key("Skyrim|0x12").is_none());
        assert!(parse_form_key("Skyrim.esm").is_none());
    }

    #[test]
    fn units_and_meters() {
        assert_eq!(units_to_m(140.0), 2.0);
        assert_eq!(m_to_units(1.5), 105.0);
        assert_eq!(UP_AXIS, "z");
    }

    fn control(action: CompanionAction) -> Op {
        Op::ControlCompanion(ControlCompanionRequest {
            companion_id: "0xFF000800".into(),
            action: Some(action),
            ..Default::default()
        })
    }

    /// Um plugin do M2 (só protagonista e mundo) conectado: o que ele declara vai ao link; o que
    /// o Skyrim terá depois é `UNAVAILABLE`; o que o Skyrim não tem é `UNIMPLEMENTED`.
    #[tokio::test]
    async fn single_link_session_by_milestone() {
        let core = Core::new(
            CoreConfig::default(),
            AdapterRegistry::new().with(GAME_ID, factory),
        );
        let hello = Hello {
            protocol_version: Some(protocol_version()),
            game: GAME_ID.into(),
            game_version: "1.6.1170".into(),
            side: Side::Both as i32,
            instance_id: "skyrim-pid-1".into(),
            capabilities: capabilities(&[names::PLAYER_QUERY, names::WORLD_QUERY]),
            shim_version: "0.5.0".into(),
            process_id: 1,
            extra: Default::default(),
        };
        let (t, mut rx) = ChannelTransport::new("skyrim");
        let link = core.open_link(&hello, t).expect("plugin");
        assert_eq!(link.session_id, "skyrim-1");
        let c = core.clone();
        let link_id = link.link_id;
        tokio::spawn(async move {
            while let Some(m) = rx.recv().await {
                if let Some(BridgeMsg::Command(cmd)) = m.msg {
                    c.on_command_result(
                        link_id,
                        CommandResult {
                            request_id: cmd.request_id,
                            code: ResultCode::Ok as i32,
                            message: "plugin".into(),
                            payload: None,
                        },
                    );
                }
            }
        });
        let r = core
            .execute("", Op::GetPlayers(GetPlayersRequest::default()))
            .await
            .expect("players");
        assert_eq!(r.message, "plugin");
        // Companheira (M4) e habilidades: o Skyrim declara, o plugin ainda não trouxe.
        for op in [
            control(CompanionAction::UseAbility(CompanionUseAbility::default())),
            control(CompanionAction::Appearance(CompanionAppearance::default())),
        ] {
            let err = core.execute("", op).await.expect_err("ainda não");
            assert!(matches!(err, CoreError::Unavailable(_)), "{err:?}");
        }
        // Blocos: o Skyrim não tem.
        let err = core
            .execute(
                "",
                control(CompanionAction::BreakBlock(CompanionBreakBlock::default())),
            )
            .await
            .expect_err("sem blocos");
        assert!(matches!(err, CoreError::Unsupported(_)), "{err:?}");
        core.close_link(link.link_id, "fim");
        assert_eq!(core.session_count(), 0);
    }
}
