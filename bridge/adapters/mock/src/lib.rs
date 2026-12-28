//! # mb-adapter-mock
//!
//! Jogo simulado em processo (id `"mock"`), usado em testes e demonstrações. Prova que
//! o core funciona sem nenhum jogo real: conversa com o core por um
//! [`InProcessLink`](mb_core::InProcessLink) (os mesmos `Command`/`CommandResult`/
//! `TickSnapshot` do Game Link) e roda um loop de tick de 50 ms.
//!
//! O mundo tem um jogador (`mock-player`), quatro NPCs andando (`mock:villager`,
//! `mock:guard`, `mock:wolf`, `mock:zombie`) com goals de IA, itens no chão, uma
//! parede de pedra (para oclusão), dia de 1 200 000 ms, clima, blocos, companheiros
//! controláveis, percepção (visão por FOV/alcance/linha de visada e audição com
//! atenuação) e todos os eventos do protocolo. Declara todas as capacidades de jogo.
//!
//! Protocolo 1.2: o jogador tem parâmetros ajustáveis (`Emote` int, `Wave` bool, `Color`
//! double) em `EntityState.parameters`, alterados por `World.SetEntityParameters`; cada mudança
//! gera o evento `entity.parameters_changed` (data `changed` = mapa nome → valor).
//!
//! Protocolo 1.3: o jogador tem inventário no formato do Minecraft (`Player.GetInventory`,
//! `SelectSlot`, `SwapHands`): barra com espada de diamante, arco, 8 bifes e escudo, 32 flechas
//! na mochila (slot 9), fome 14 de 20. `UseItem` come (comida segurada por pelo menos
//! [`EAT_HOLD_MS`]), atira (arco, gasta 1 flecha) ou bloqueia (escudo). O `look` gira na hora
//! (aceita `duration_ms`, mas não anima). O `WorldState` traz a identidade do save
//! (`save_id` = [`SAVE_ID`], `save_name` = [`SAVE_NAME`]).
//!
//! Protocolo 1.4: o companheiro tem equipamento (mão principal, secundária, armadura e mochila de
//! 27 pilhas), lido por `Companion.GetCompanionInventory` e trocado pela ação `equip`; guarda o
//! que pega com as regras do contrato (arma melhor na mão, armadura melhor no corpo, escudo na
//! mão secundária, resto na mochila; `give` sem item = o último coletado). A parede de pedra tem
//! minérios (`mock:coal_ore`, `mock:iron_ore`). (O `mine` foi aposentado no protocolo 1.8.) `companion.item_received`: o jogador agachado usa
//! o item da mão mirando o companheiro (`source = "click"`) ou o companheiro pega um item do chão
//! com `extra["thrown_by"]` (`source = "thrown"`). Detalhes no módulo `gear`.
//!
//! Protocolo 1.5: a ação `rename` troca o nome do companheiro (até 32 caracteres, senão
//! `INVALID_ARGUMENT`; vazio tira o nome) e o `ListCompanions`/estado passam a mostrar o novo.
//!
//! Protocolo 1.6 (parceiro autônomo, versão simplificada e determinística): `craft` com poucas
//! receitas fixas (tábuas, gravetos, mesa, picaretas de madeira e de pedra, tocha) e `place` na
//! grade, os dois na hora (o mundo tem também paredes de "caverna" em x = -31 e de "ravina" em
//! x = -27 e um bosque perto de (-19, 16)). `explore`, `obtain` e `staircase` foram aposentadas no
//! protocolo 1.8. A ação `expression` guarda a face, a antena e as cores do corpo e as mostra em
//! `EntityState.extra` (`face`, `antenna`, `skin` — `""` no padrão, azul); o companheiro do mock
//! tem sempre `extra.powered = true`. Detalhes no módulo `autonomy`.
//!
//! Protocolo 1.7 (piloto automático do protagonista, versão simples e determinística): `path`
//! (A* na grade do chão, contornando os blocos), `walk` (mira e "aperta" para frente ponto a ponto, com `player.task_progress`
//! por ponto e `player.task_finished` no fim), `mine_block` (escolhe a picareta da barra, quebra e
//! guarda ou deixa cair o drop), `place`, `eat`, `collect` (vai até os itens do chão no raio),
//! `craft` (as receitas do parceiro, no inventário do jogador), `smelt` (fornalha perto, poucas
//! receitas) e `stop` (o `scan` foi aposentado no protocolo 1.8; `allow_dig`/`allow_build` do
//! `path` são ignorados). Detalhes no módulo `player_tasks`.
//!
//! Protocolo 1.8 (primitivas; o host decide): `World.GetBlocks` lê a grade (o chão abaixo de y = 64
//! é terra e pedra implícitas, que podem ser cavadas), `break_block` quebra UM bloco ao alcance do
//! companheiro e `walk` anda pelos pontos com um modelo vertical simples (sobe 1, cai até 3).
//! Detalhes no módulo `blocks`.
//!
//! Protocolo 1.9 (companheira humana e RPGs, CONTRACTS §22.7): `wait` (para ou passeia),
//! `interact` com a porta `mock:door` e o baú `mock:chest`, `use_ability` (`heal`, `flames`, com
//! magia em `parameters.magicka`), `appearance` (`default`, `red`, `blue`), `activate` do jogador,
//! a regra de controle e os eventos `dialogue.line`, `quest.updated`, `location.changed` e
//! `companion.downed`/`recovered`/`control_released`/`control_restored`, disparados por comandos de
//! teste no chat (`/mb dialogue`, `/mb quest`, `/mb location`, `/mb downed`, `/mb scene`).
//! Detalhes no módulo `rpg`.
//!
//! Complemento do 1.9 (CONTRACTS §22.9): `World.GetObjects` (porta, baú, veio `mock:ore_vein`, forja
//! `mock:forge`, cofre trancado `mock:strongbox`, portão `mock:gate`, braseiro `mock:brazier` e os
//! itens no chão), `items` no fim do `interact`/`activate`, minerar o veio com picareta, as
//! habilidades `unlock` e `light_torch` e a `station` do `craft` (a forja). Também no módulo `rpg`.
//!
//! Protocolo 1.13 (VR, CONTRACTS §27): um jogador de VR simulado, com gestos e botões por `/mb vr ...`. Módulo `vr`.
//! Protocolo 1.14: aceita as regras de gestos dos projetos; o gesto padrão é `draw` (lateral no quadril saca e guarda a arma).
//! Protocolo 1.15: portas, alavanca e chefe que o co-op divide, com `/mb progress ...`. Módulo `progress`.

mod autonomy;
mod blocks;
mod commands;
mod gear;
mod perception;
mod player_tasks;
mod progress;
pub mod rng;
pub mod rpg;
mod vr;
mod world;

use mb_shim::state_shm::{StatePublisher, VrPublisher};
use prost::Message as _;
use std::sync::Arc;
use std::time::Duration;

use async_trait::async_trait;
use mb_core::capability::{self, names};
use mb_core::{Core, CoreError, GameAdapter, InProcessLink, RouteTarget};
use mb_proto::v1::bridge_message::Msg as BridgeMsg;
use mb_proto::v1::command::Op;
use mb_proto::v1::{Hello, Side, Value};
use mb_proto::{data, protocol_version};
use tokio::task::JoinHandle;
use tokio::time::MissedTickBehavior;
use tokio_util::sync::CancellationToken;
use tracing::{debug, info};

pub use world::{
    COMPANION_TYPE, DAY_LENGTH_MS, EAT_HOLD_MS, GROUND_Y, HOTBAR_SLOTS, Kind, MAX_FOOD, MockWorld,
    PLAYER_ID, PLAYER_PARAMETERS, ParamDefault, SAVE_ID, SAVE_NAME, START_FOOD, TICK_MS,
    WORLD_NAME, WORLDS, default_perception_params,
};

/// ID do jogo.
pub const GAME_ID: &str = "mock";

/// Capacidades declaradas: todas as capacidades de jogo (CONTRACTS §4), sem
/// `input.*`/`media.*` (que são do bridge).
pub const CAPABILITIES: &[&str] = capability::GAME_CAPABILITIES;

/// Convenção de orientação do mock (vai em `params["convention"]` de `player.look`).
pub const LOOK_CONVENTION: &str =
    "graus; yaw 0 = +Z, 90 = -X (horário visto de cima); pitch positivo = para baixo";

/// Convenção de movimento (vai em `params["convention"]` de `player.movement`).
pub const MOVEMENT_CONVENTION: &str = "forward > 0 = para frente; strafe > 0 = para a direita";

/// Adaptador do jogo simulado: tudo vai para o único link (lado `SIDE_BOTH`).
#[derive(Debug, Default, Clone, Copy)]
pub struct MockAdapter;

#[async_trait]
impl GameAdapter for MockAdapter {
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
    Arc::new(MockAdapter)
}

/// `Hello` do jogo simulado.
pub fn hello(instance_id: &str) -> Hello {
    let mut caps = capability::capabilities(CAPABILITIES);
    for cap in &mut caps {
        if cap.name == names::PLAYER_LOOK {
            cap.params = data([("convention", LOOK_CONVENTION)]);
        } else if cap.name == names::PLAYER_MOVEMENT {
            cap.params = data([("convention", MOVEMENT_CONVENTION)]);
        } else if cap.name == names::WORLD_QUERY {
            // Coordenadas nativas do jogo simulado: Y para cima (docs/CONTRACTS.md §12).
            cap.params = data([("up_axis", "y")]);
        } else if cap.name == names::ENTITY_PARAMETERS {
            // Protocolo 1.2: nomes graváveis conhecidos (CONTRACTS §14.1).
            let writable: Vec<String> = PLAYER_PARAMETERS
                .iter()
                .map(|(name, _)| (*name).to_string())
                .collect();
            cap.params = data([("writable", writable)]);
        } else if cap.name == names::COMPANION_ABILITIES {
            // Protocolo 1.9: nomes aceitos pela ação `use_ability`.
            let list: Vec<String> = rpg::ABILITIES.iter().map(|s| (*s).to_string()).collect();
            cap.params = data([("list", list)]);
        } else if cap.name == names::COMPANION_APPEARANCE {
            // Protocolo 1.9: nomes aceitos pela ação `appearance`.
            let avatars: Vec<String> = rpg::AVATARS.iter().map(|s| (*s).to_string()).collect();
            cap.params = data([("avatars", avatars)]);
        } else if cap.name == names::VR_RULES {
            // Protocolo 1.14: as ações e os gestos padrão (CONTRACTS §27.6).
            cap.params = vr::rules_params();
        } else if cap.name == names::COMPANION_VOICE {
            cap.params = data([
                ("codec", Value::from("ima_adpcm")),
                ("sample_rate", Value::from(24_000_i64)),
                ("max_piece_bytes", Value::from(12_004_i64)),
                ("max_seconds", Value::from(60_i64)),
                ("default_range_m", Value::from(24.0)),
                ("max_range_m", Value::from(32.0)),
            ]);
        }
    }
    Hello {
        protocol_version: Some(protocol_version()),
        game: GAME_ID.to_string(),
        game_version: "mock-1.0".to_string(),
        side: Side::Both as i32,
        instance_id: instance_id.to_string(),
        capabilities: caps,
        shim_version: mb_proto::BRIDGE_VERSION.to_string(),
        process_id: std::process::id(),
        extra: data([("simulated", true)]),
    }
}

/// Configuração da sessão simulada.
#[derive(Debug, Clone)]
pub struct MockConfig {
    /// Semente do gerador (mundo determinístico).
    pub seed: u64,
    /// Intervalo do tick.
    pub tick: Duration,
    /// `Hello.instance_id`.
    pub instance_id: String,
}

impl Default for MockConfig {
    fn default() -> Self {
        Self {
            seed: 0x5EED_2026,
            tick: Duration::from_millis(TICK_MS as u64),
            instance_id: unique_instance(),
        }
    }
}

/// Como nos jogos de verdade, um id por jogo aberto: o nome da memória compartilhada sai dele.
fn unique_instance() -> String {
    static NEXT: std::sync::atomic::AtomicU32 = std::sync::atomic::AtomicU32::new(0);
    let n = NEXT.fetch_add(1, std::sync::atomic::Ordering::Relaxed);
    format!("mock-{}-{}-{n}", std::process::id(), now_us())
}

fn now_us() -> i64 {
    std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map_or(0, |d| i64::try_from(d.as_micros()).unwrap_or(0))
}

/// Sessão simulada em execução.
pub struct MockGame {
    session_id: String,
    cancel: CancellationToken,
    task: Option<JoinHandle<()>>,
}

impl std::fmt::Debug for MockGame {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("MockGame")
            .field("session_id", &self.session_id)
            .finish()
    }
}

impl MockGame {
    /// ID da sessão no core (ex.: `mock-1`).
    pub fn session_id(&self) -> &str {
        &self.session_id
    }

    /// Para o jogo simulado (o link sai da sessão).
    pub async fn stop(mut self) {
        self.cancel.cancel();
        if let Some(task) = self.task.take() {
            let _ = task.await;
        }
    }
}

impl Drop for MockGame {
    fn drop(&mut self) {
        self.cancel.cancel();
    }
}

/// Conecta o jogo simulado ao core (cria a sessão `mock-<n>`) e inicia o loop de tick.
pub async fn start(core: Arc<Core>, config: MockConfig) -> Result<MockGame, CoreError> {
    let (link, ack) = InProcessLink::connect(&core, &hello(&config.instance_id))?;
    let session_id = ack.session_id.clone();
    let world = MockWorld::new(config.seed, &session_id);
    let cancel = CancellationToken::new();
    let tick = if config.tick.is_zero() {
        Duration::from_millis(TICK_MS as u64)
    } else {
        config.tick
    };
    let state = StatePublisher::new(&config.instance_id);
    let vr = state.vr();
    let task = tokio::spawn(run_loop(link, world, state, vr, tick, cancel.clone()));
    info!(session = %session_id, "jogo simulado (mock) iniciado");
    Ok(MockGame {
        session_id,
        cancel,
        task: Some(task),
    })
}

async fn run_loop(
    mut link: InProcessLink,
    mut world: MockWorld,
    mut state: StatePublisher,
    mut vr: VrPublisher,
    tick: Duration,
    cancel: CancellationToken,
) {
    let dt_ms = i64::try_from(tick.as_millis()).unwrap_or(TICK_MS);
    let mut interval = tokio::time::interval(tick);
    interval.set_missed_tick_behavior(MissedTickBehavior::Skip);
    let mut reason = "jogo simulado encerrado".to_string();
    loop {
        tokio::select! {
            _ = cancel.cancelled() => break,
            _ = interval.tick() => {
                world.tick(dt_ms);
                let captured_us = now_us();
                if let Some(mut frame) = world.take_vr_frame() {
                    frame.captured_us = captured_us;
                    vr.publish_encoded(&frame.encode_to_vec());
                    link.send_vr_frame(frame);
                }
                let snapshot = world.take_snapshot();
                if snapshot.is_none() {
                    state.confirm(captured_us);
                }
                if let Some(mut snapshot) = snapshot {
                    snapshot.captured_us = captured_us;
                    snapshot.capture_cost_us = u32::try_from(now_us() - captured_us).unwrap_or(0);
                    state.apply_encoded(&snapshot.encode_to_vec());
                    if !link.send_snapshot(snapshot) {
                        reason = "link fechado".to_string();
                        break;
                    }
                }
            }
            msg = link.recv() => {
                let Some(msg) = msg else {
                    reason = "canal do link fechado".to_string();
                    break;
                };
                match msg.msg {
                    Some(BridgeMsg::Command(command)) => {
                        let result = world.apply(command);
                        if !link.send_result(result) {
                            break;
                        }
                    }
                    Some(BridgeMsg::Ping(ping)) => {
                        link.send_pong(ping.nonce, ping.sent_us);
                    }
                    Some(BridgeMsg::Resync(_)) => world.request_full_snapshot(),
                    Some(BridgeMsg::Goodbye(bye)) => {
                        debug!(reason = %bye.reason, "Goodbye do bridge para o mock");
                        reason = format!("Goodbye do bridge: {}", bye.reason);
                        break;
                    }
                    Some(BridgeMsg::HelloAck(_))
                    | Some(BridgeMsg::Pong(_))
                    | Some(BridgeMsg::CoopPoses(_))
                    | None => {}
                }
            }
        }
    }
    link.close(&reason);
    info!(session = %link.session_id(), %reason, "jogo simulado parado");
}

#[cfg(test)]
mod tests;
