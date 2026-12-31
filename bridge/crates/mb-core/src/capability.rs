//! Capacidades (CONTRACTS §4): nomes fixos e a tabela operação → capacidade exigida.
//!
//! O core rejeita com [`CoreError::Unsupported`] (gRPC `UNIMPLEMENTED`) um comando cuja
//! capacidade a sessão não declarou no `Hello` (ou no último `CapabilitiesUpdate` do link,
//! protocolo 1.1) e as ações aposentadas no protocolo 1.8 ([`Requirement::Retired`]).

use std::collections::HashSet;

use mb_proto::v1::Capability;
use mb_proto::v1::command::Op;
use mb_proto::v1::control_companion_request::Action as CompanionAction;
use mb_proto::v1::coop_request::Action as CoopAction;
use mb_proto::v1::player_task_request::Action as PlayerTaskAction;

use crate::error::CoreError;

/// Versão atual de todas as capacidades.
pub const CAPABILITY_VERSION: u32 = 1;

/// Nomes fixos das capacidades.
pub mod names {
    /// Player.GetPlayers
    pub const PLAYER_QUERY: &str = "player.query";
    /// Player.SetMovement
    pub const PLAYER_MOVEMENT: &str = "player.movement";
    /// Player.Look (params: `convention`)
    pub const PLAYER_LOOK: &str = "player.look";
    /// Player.Jump
    pub const PLAYER_JUMP: &str = "player.jump";
    /// Player.Teleport
    pub const PLAYER_TELEPORT: &str = "player.teleport";
    /// Player.UseItem
    pub const PLAYER_USE_ITEM: &str = "player.use_item";
    /// Player.Attack
    pub const PLAYER_ATTACK: &str = "player.attack";
    /// Player.Chat
    pub const PLAYER_CHAT: &str = "player.chat";
    /// Player.GetInventory (protocolo 1.3)
    pub const PLAYER_INVENTORY: &str = "player.inventory";
    /// Player.SelectSlot, Player.SwapHands (protocolo 1.3)
    pub const PLAYER_EQUIP: &str = "player.equip";
    /// Player.Task, ações do piloto automático que dirigem o personagem: `walk`, `mine_block`,
    /// `place`, `eat`, `collect` (protocolo 1.7; no Minecraft, lado cliente) e o `stop`
    pub const PLAYER_AUTOPILOT: &str = "player.autopilot";
    /// Player.Task, ações calculadas no mundo: `path`, `craft`, `smelt` (protocolo 1.7; no
    /// Minecraft, lado servidor) e o `stop` (o `scan` foi aposentado no protocolo 1.8)
    pub const PLAYER_TASKS: &str = "player.tasks";
    /// World.GetWorld
    pub const WORLD_QUERY: &str = "world.query";
    /// World.SetTime
    pub const WORLD_TIME: &str = "world.time";
    /// World.SetWeather
    pub const WORLD_WEATHER: &str = "world.weather";
    /// World.SetBlock
    pub const WORLD_BLOCK: &str = "world.block";
    /// World.GetBlocks: leitura dos blocos de uma região (protocolo 1.8; jogos de voxel)
    pub const WORLD_BLOCKS: &str = "world.blocks";
    /// World.GetObjects: objetos por perto — portas, baús, veios, estações, corpos (protocolo 1.9,
    /// complemento)
    pub const WORLD_OBJECTS: &str = "world.objects";
    /// World.SpawnEntity
    pub const WORLD_SPAWN: &str = "world.spawn";
    /// World.Despawn
    pub const WORLD_DESPAWN: &str = "world.despawn";
    /// Npc.ListNpcs, Npc.GetNpc
    pub const NPC_QUERY: &str = "npc.query";
    /// Goals de IA em EntityState.goals e evento entity.goal_changed
    pub const NPC_GOALS: &str = "npc.goals";
    /// Npc.MoveTo
    pub const NPC_MOVE_TO: &str = "npc.move_to";
    /// Npc.Follow
    pub const NPC_FOLLOW: &str = "npc.follow";
    /// Npc.AttackTarget
    pub const NPC_ATTACK: &str = "npc.attack";
    /// Npc.LookAt
    pub const NPC_LOOK_AT: &str = "npc.look_at";
    /// Npc.PlayAnimation
    pub const NPC_ANIMATION: &str = "npc.animation";
    /// Npc.Say
    pub const NPC_SAY: &str = "npc.say";
    /// Companion.SpawnCompanion, ListCompanions, DespawnCompanion
    pub const COMPANION_SPAWN: &str = "companion.spawn";
    /// Companion.ControlCompanion (todas as ações menos `equip`, `craft`, `place`,
    /// `break_block`, `interact`, `use_ability` e `appearance`; inclusive a `rename`, protocolo
    /// 1.5, a `expression`, protocolo 1.6, a `walk`, protocolo 1.8, e a `wait`, protocolo 1.9)
    pub const COMPANION_CONTROL: &str = "companion.control";
    /// Companion.GetCompanionInventory e a ação `equip` do ControlCompanion (protocolo 1.4)
    pub const COMPANION_INVENTORY: &str = "companion.inventory";
    /// A ação `break_block` do ControlCompanion: quebra UM bloco (protocolo 1.8)
    pub const COMPANION_DIG: &str = "companion.dig";
    /// APOSENTADA no protocolo 1.8 (não está mais em [`GAME_CAPABILITIES`]): era a ação `mine`
    /// do ControlCompanion (protocolo 1.4). Hoje a ação é [`Requirement::Retired`].
    pub const COMPANION_MINE: &str = "companion.mine";
    /// As ações `craft` e `place` do ControlCompanion (protocolo 1.6)
    pub const COMPANION_CRAFT: &str = "companion.craft";
    /// APOSENTADA no protocolo 1.8 (não está mais em [`GAME_CAPABILITIES`]): eram as ações
    /// `explore`, `obtain` e `staircase` do ControlCompanion (protocolo 1.6). Hoje elas são
    /// [`Requirement::Retired`].
    pub const COMPANION_EXPLORE: &str = "companion.explore";
    /// A ação `interact` do ControlCompanion: ativa porta, alavanca, baú, corpo (protocolo 1.9)
    pub const COMPANION_INTERACT: &str = "companion.interact";
    /// A ação `use_ability` do ControlCompanion (protocolo 1.9; params: `list` = os nomes)
    pub const COMPANION_ABILITIES: &str = "companion.abilities";
    /// A ação `appearance` do ControlCompanion (protocolo 1.9; params: `avatars` = os nomes)
    pub const COMPANION_APPEARANCE: &str = "companion.appearance";
    /// A ação `voice` do ControlCompanion: o jogo toca a fala na posição dela (protocolo 1.10)
    pub const COMPANION_VOICE: &str = "companion.voice";
    /// Command.coop: envio de poses (`stream`, `share`, `unshare`) e o `reset` (protocolo 1.11)
    pub const COOP_POSE: &str = "coop.pose";
    /// Command.coop: bonecos que seguem poses de outro computador (`puppet_*`; protocolo 1.11)
    pub const COOP_PUPPET: &str = "coop.puppet";
    /// Command.coop: vida imposta, dano local suspenso e loot (`life`, `guard`, `loot_*`; protocolo 1.11)
    pub const COOP_COMBAT: &str = "coop.combat";
    /// Command.coop: portas, atalhos e chefes no save de cada um (`progress_*`) e o evento coop.progress (protocolo 1.15)
    pub const COOP_PROGRESS: &str = "coop.progress";
    /// Command.coop: convites da sala pela loja do jogo (`invite`, CONTRACTS §26.10)
    pub const COOP_INVITE: &str = "coop.invite";
    /// Command.coop: a sala no menu do ModBridge dentro do jogo (`menu`) e o evento coop.menu (CONTRACTS §26.14)
    pub const COOP_MENU: &str = "coop.menu";
    /// Vr.GetStatus (protocolo 1.13)
    pub const VR_STATUS: &str = "vr.status";
    /// Vr.GetFrame, Vr.Watch: cabeça e mãos (protocolo 1.13)
    pub const VR_POSE: &str = "vr.pose";
    /// Vr.GetFrame, Vr.Watch: botões, gatilhos e analógicos (protocolo 1.13)
    pub const VR_INPUT: &str = "vr.input";
    /// Vr.Haptics (protocolo 1.13)
    pub const VR_HAPTICS: &str = "vr.haptics";
    /// Evento vr.gesture (protocolo 1.13)
    pub const VR_GESTURE: &str = "vr.gesture";
    /// Vr.SetRules, ClearRules, GetRules e o evento vr.rule (protocolo 1.14; params: `actions` = lista, `gestures` = mapa
    /// do gesto padrão para a ação dele)
    pub const VR_RULES: &str = "vr.rules";
    /// Perception.GetPerception (seen), SetPerceptionParams
    pub const PERCEPTION_VISION: &str = "perception.vision";
    /// Perception.GetPerception (heard)
    pub const PERCEPTION_HEARING: &str = "perception.hearing";
    /// Eventos entity.*
    pub const EVENTS_ENTITY: &str = "events.entity";
    /// Evento perception.changed
    pub const EVENTS_PERCEPTION: &str = "events.perception";
    /// Eventos companion.* (companion.interact; protocolo 1.9: control_released/restored,
    /// downed, recovered, lost)
    pub const EVENTS_COMPANION: &str = "events.companion";
    /// Evento dialogue.line (protocolo 1.9)
    pub const EVENTS_DIALOGUE: &str = "events.dialogue";
    /// Evento quest.updated (protocolo 1.9)
    pub const EVENTS_QUEST: &str = "events.quest";
    /// Evento location.changed (protocolo 1.9)
    pub const EVENTS_LOCATION: &str = "events.location";
    /// World.SetEntityParameters, `EntityState.parameters` e o evento
    /// `entity.parameters_changed` (protocolo 1.2; params opcionais: `writable` = lista de nomes)
    pub const ENTITY_PARAMETERS: &str = "entity.parameters";
    /// Input.SendKeys (bridge)
    pub const INPUT_KEYBOARD: &str = "input.keyboard";
    /// Input.SendMouse (bridge)
    pub const INPUT_MOUSE: &str = "input.mouse";
    /// Input.SendGamepad (bridge)
    pub const INPUT_GAMEPAD: &str = "input.gamepad";
    /// Media.*Screen* (bridge)
    pub const MEDIA_SCREEN: &str = "media.screen";
    /// Media.*Audio* (bridge)
    pub const MEDIA_AUDIO: &str = "media.audio";
    /// Prints e clipes de áudio/vídeo com replay (bridge; CONTRACTS §15)
    pub const MEDIA_CLIPS: &str = "media.clips";
}

/// Todas as capacidades que um shim de jogo pode declarar (sem `input.*`/`media.*`,
/// que são do próprio bridge).
pub const GAME_CAPABILITIES: &[&str] = &[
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
    names::PLAYER_AUTOPILOT,
    names::PLAYER_TASKS,
    names::WORLD_QUERY,
    names::WORLD_TIME,
    names::WORLD_WEATHER,
    names::WORLD_BLOCK,
    names::WORLD_BLOCKS,
    names::WORLD_OBJECTS,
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
    names::COMPANION_SPAWN,
    names::COMPANION_CONTROL,
    names::COMPANION_INVENTORY,
    names::COMPANION_DIG,
    names::COMPANION_CRAFT,
    names::COMPANION_INTERACT,
    names::COMPANION_ABILITIES,
    names::COMPANION_APPEARANCE,
    names::COMPANION_VOICE,
    names::COOP_POSE,
    names::COOP_PUPPET,
    names::COOP_COMBAT,
    names::COOP_PROGRESS,
    names::COOP_INVITE,
    names::COOP_MENU,
    names::VR_STATUS,
    names::VR_POSE,
    names::VR_INPUT,
    names::VR_HAPTICS,
    names::VR_GESTURE,
    names::VR_RULES,
    names::PERCEPTION_VISION,
    names::PERCEPTION_HEARING,
    names::EVENTS_ENTITY,
    names::EVENTS_PERCEPTION,
    names::EVENTS_COMPANION,
    names::EVENTS_DIALOGUE,
    names::EVENTS_QUEST,
    names::EVENTS_LOCATION,
    names::ENTITY_PARAMETERS,
];

/// Capacidades do próprio bridge (independem do jogo).
pub const BRIDGE_CAPABILITIES: &[&str] = &[
    names::INPUT_KEYBOARD,
    names::INPUT_MOUSE,
    names::INPUT_GAMEPAD,
    names::MEDIA_SCREEN,
    names::MEDIA_AUDIO,
    names::MEDIA_CLIPS,
];

/// O que uma operação exige da sessão.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Requirement {
    /// Exige esta capacidade.
    One(&'static str),
    /// Exige pelo menos uma destas.
    AnyOf(&'static [&'static str]),
    /// Protocolo 1.8: ação aposentada (o campo segue no proto, mas nenhum adaptador implementa).
    /// Nunca é satisfeita; o texto é a dica do que usar no lugar.
    Retired(&'static str),
}

/// Prefixo da mensagem de erro de uma ação aposentada (protocolo 1.8).
pub const RETIRED_PREFIX: &str = "ação aposentada no protocolo 1.8";

/// Dica das ações do companheiro `explore`/`obtain`/`staircase`, aposentadas no protocolo 1.8.
pub const RETIRED_HOST_DECISION: &str = "decisão do host: get_blocks + break_block + place + walk";

impl Requirement {
    /// Verifica a exigência contra um predicado "tem a capacidade X".
    pub fn is_satisfied_by(&self, has: impl Fn(&str) -> bool) -> bool {
        match *self {
            Requirement::One(name) => has(name),
            Requirement::AnyOf(names) => names.iter().any(|n| has(*n)),
            Requirement::Retired(_) => false,
        }
    }

    /// É uma ação aposentada (protocolo 1.8)?
    pub fn is_retired(&self) -> bool {
        matches!(self, Requirement::Retired(_))
    }

    /// Texto para mensagens de erro.
    pub fn describe(&self) -> String {
        match *self {
            Requirement::One(name) => format!("`{name}`"),
            Requirement::AnyOf(names) => names
                .iter()
                .map(|n| format!("`{n}`"))
                .collect::<Vec<_>>()
                .join(" ou "),
            Requirement::Retired(hint) => format!("{RETIRED_PREFIX}: {hint}"),
        }
    }
}

/// Nome curto da operação (igual ao nome do campo no `oneof op` do `Command`).
pub fn op_name(op: &Op) -> &'static str {
    match op {
        Op::GetPlayers(_) => "get_players",
        Op::SetMovement(_) => "set_movement",
        Op::Look(_) => "look",
        Op::Jump(_) => "jump",
        Op::Teleport(_) => "teleport",
        Op::UseItem(_) => "use_item",
        Op::Attack(_) => "attack",
        Op::Chat(_) => "chat",
        Op::GetInventory(_) => "get_inventory",
        Op::SelectSlot(_) => "select_slot",
        Op::SwapHands(_) => "swap_hands",
        Op::PlayerTask(_) => "player_task",
        Op::GetWorld(_) => "get_world",
        Op::SetTime(_) => "set_time",
        Op::SetWeather(_) => "set_weather",
        Op::SetBlock(_) => "set_block",
        Op::GetBlocks(_) => "get_blocks",
        Op::GetObjects(_) => "get_objects",
        Op::SpawnEntity(_) => "spawn_entity",
        Op::Despawn(_) => "despawn",
        Op::SetEntityParameters(_) => "set_entity_parameters",
        Op::ListNpcs(_) => "list_npcs",
        Op::GetNpc(_) => "get_npc",
        Op::MoveTo(_) => "move_to",
        Op::Follow(_) => "follow",
        Op::AttackTarget(_) => "attack_target",
        Op::LookAt(_) => "look_at",
        Op::PlayAnimation(_) => "play_animation",
        Op::Say(_) => "say",
        Op::SpawnCompanion(_) => "spawn_companion",
        Op::ListCompanions(_) => "list_companions",
        Op::ControlCompanion(_) => "control_companion",
        Op::DespawnCompanion(_) => "despawn_companion",
        Op::GetCompanionInventory(_) => "get_companion_inventory",
        Op::GetPerception(_) => "get_perception",
        Op::SetPerceptionParams(_) => "set_perception_params",
        Op::Coop(_) => "coop",
        Op::VrHaptics(_) => "vr_haptics",
        Op::VrRules(_) => "vr_rules",
    }
}

/// Tabela operação → capacidade exigida (CONTRACTS §4).
///
/// O `ControlCompanion` depende da ação (protocolo 1.4): `equip` exige `companion.inventory`,
/// `mine` exige `companion.mine` e as demais (inclusive sem ação e a `rename` do protocolo 1.5)
/// `companion.control`. Protocolo 1.6: `craft`/`place` exigem `companion.craft`,
/// `explore`/`obtain`/`staircase` exigem `companion.explore` e a `expression` fica com
/// `companion.control`. Protocolo 1.7: o `Player.Task` depende da ação ([`player_task_requirement`]).
/// Protocolo 1.8: `get_blocks` exige `world.blocks`, `break_block` exige `companion.dig`, `walk`
/// fica com `companion.control`; `mine`, `explore`, `obtain` e `staircase` (e o `scan` do
/// `Player.Task`) foram aposentadas ([`Requirement::Retired`]). Protocolo 1.9: `interact` exige
/// `companion.interact`, `use_ability` exige `companion.abilities`, `appearance` exige
/// `companion.appearance` e `wait` fica com `companion.control`; complemento do 1.9:
/// `get_objects` exige `world.objects`. Protocolo 1.10: `voice` exige `companion.voice`.
pub fn requirement(op: &Op) -> Requirement {
    use names::*;
    match op {
        Op::GetPlayers(_) => Requirement::One(PLAYER_QUERY),
        Op::SetMovement(_) => Requirement::One(PLAYER_MOVEMENT),
        Op::Look(_) => Requirement::One(PLAYER_LOOK),
        Op::Jump(_) => Requirement::One(PLAYER_JUMP),
        Op::Teleport(_) => Requirement::One(PLAYER_TELEPORT),
        Op::UseItem(_) => Requirement::One(PLAYER_USE_ITEM),
        Op::Attack(_) => Requirement::One(PLAYER_ATTACK),
        Op::Chat(_) => Requirement::One(PLAYER_CHAT),
        Op::GetInventory(_) => Requirement::One(PLAYER_INVENTORY),
        Op::SelectSlot(_) | Op::SwapHands(_) => Requirement::One(PLAYER_EQUIP),
        Op::PlayerTask(req) => player_task_requirement(req.action.as_ref()),
        Op::GetWorld(_) => Requirement::One(WORLD_QUERY),
        Op::SetTime(_) => Requirement::One(WORLD_TIME),
        Op::SetWeather(_) => Requirement::One(WORLD_WEATHER),
        Op::SetBlock(_) => Requirement::One(WORLD_BLOCK),
        Op::GetBlocks(_) => Requirement::One(WORLD_BLOCKS),
        Op::GetObjects(_) => Requirement::One(WORLD_OBJECTS),
        Op::SpawnEntity(_) => Requirement::One(WORLD_SPAWN),
        Op::Despawn(_) => Requirement::One(WORLD_DESPAWN),
        Op::SetEntityParameters(_) => Requirement::One(ENTITY_PARAMETERS),
        Op::ListNpcs(_) | Op::GetNpc(_) => Requirement::One(NPC_QUERY),
        Op::MoveTo(_) => Requirement::One(NPC_MOVE_TO),
        Op::Follow(_) => Requirement::One(NPC_FOLLOW),
        Op::AttackTarget(_) => Requirement::One(NPC_ATTACK),
        Op::LookAt(_) => Requirement::One(NPC_LOOK_AT),
        Op::PlayAnimation(_) => Requirement::One(NPC_ANIMATION),
        Op::Say(_) => Requirement::One(NPC_SAY),
        Op::SpawnCompanion(_) | Op::ListCompanions(_) | Op::DespawnCompanion(_) => {
            Requirement::One(COMPANION_SPAWN)
        }
        Op::ControlCompanion(req) => match req.action {
            Some(CompanionAction::Equip(_)) => Requirement::One(COMPANION_INVENTORY),
            Some(CompanionAction::Mine(_)) => Requirement::Retired("use break_block"),
            Some(CompanionAction::Craft(_) | CompanionAction::Place(_)) => {
                Requirement::One(COMPANION_CRAFT)
            }
            Some(
                CompanionAction::Explore(_)
                | CompanionAction::Obtain(_)
                | CompanionAction::Staircase(_),
            ) => Requirement::Retired(RETIRED_HOST_DECISION),
            Some(CompanionAction::BreakBlock(_)) => Requirement::One(COMPANION_DIG),
            Some(CompanionAction::Interact(_)) => Requirement::One(COMPANION_INTERACT),
            Some(CompanionAction::UseAbility(_)) => Requirement::One(COMPANION_ABILITIES),
            Some(CompanionAction::Appearance(_)) => Requirement::One(COMPANION_APPEARANCE),
            Some(CompanionAction::Voice(_)) => Requirement::One(COMPANION_VOICE),
            _ => Requirement::One(COMPANION_CONTROL),
        },
        Op::GetCompanionInventory(_) => Requirement::One(COMPANION_INVENTORY),
        Op::GetPerception(_) => Requirement::AnyOf(&[PERCEPTION_VISION, PERCEPTION_HEARING]),
        Op::SetPerceptionParams(_) => Requirement::One(PERCEPTION_VISION),
        Op::Coop(req) => match req.action {
            Some(
                CoopAction::PuppetSpawn(_)
                | CoopAction::PuppetBind(_)
                | CoopAction::PuppetRemove(_)
                | CoopAction::PuppetEquip(_)
                | CoopAction::PuppetAction(_)
                | CoopAction::Door(_),
            ) => Requirement::One(COOP_PUPPET),
            Some(
                CoopAction::Life(_)
                | CoopAction::Guard(_)
                | CoopAction::LootRead(_)
                | CoopAction::LootTake(_)
                | CoopAction::LootLock(_)
                | CoopAction::LootRemove(_)
                | CoopAction::Experience(_)
                | CoopAction::Respawn(_)
                | CoopAction::Terms(_)
                | CoopAction::Confirmed(_)
                | CoopAction::Summon(_),
            ) => Requirement::One(COOP_COMBAT),
            Some(CoopAction::ProgressWatch(_) | CoopAction::ProgressApply(_)) => {
                Requirement::One(COOP_PROGRESS)
            }
            Some(CoopAction::Invite(_)) => Requirement::One(COOP_INVITE),
            Some(CoopAction::Menu(_)) => Requirement::One(COOP_MENU),
            // O jogo pode dividir só o progresso, sem poses.
            Some(CoopAction::Reset(_)) => Requirement::AnyOf(&[COOP_POSE, COOP_PROGRESS]),
            _ => Requirement::One(COOP_POSE),
        },
        Op::VrHaptics(_) => Requirement::One(VR_HAPTICS),
        Op::VrRules(_) => Requirement::One(VR_RULES),
    }
}

/// Protocolo 1.7: capacidade exigida por uma ação do `Player.Task`. `walk`, `mine_block`, `place`,
/// `eat` e `collect` dirigem o personagem (`player.autopilot`); `path`, `craft` e `smelt` são
/// calculadas no mundo (`player.tasks`); o `stop` (e o pedido sem ação, que o serviço recusa
/// antes) aceita qualquer uma das duas — ele vai a todos os lados que declaram uma delas.
/// Protocolo 1.8: o `scan` foi aposentado ([`Requirement::Retired`]: use `World.GetBlocks`).
/// Protocolo 1.9: o `activate` dirige o personagem (`player.autopilot`).
pub fn player_task_requirement(action: Option<&PlayerTaskAction>) -> Requirement {
    use names::{PLAYER_AUTOPILOT, PLAYER_TASKS};
    match action {
        Some(
            PlayerTaskAction::Walk(_)
            | PlayerTaskAction::MineBlock(_)
            | PlayerTaskAction::Place(_)
            | PlayerTaskAction::Eat(_)
            | PlayerTaskAction::Collect(_)
            | PlayerTaskAction::Activate(_),
        ) => Requirement::One(PLAYER_AUTOPILOT),
        Some(
            PlayerTaskAction::Path(_) | PlayerTaskAction::Craft(_) | PlayerTaskAction::Smelt(_),
        ) => Requirement::One(PLAYER_TASKS),
        Some(PlayerTaskAction::Scan(_)) => Requirement::Retired("use World.GetBlocks"),
        Some(PlayerTaskAction::Stop(_)) | None => {
            Requirement::AnyOf(&[PLAYER_AUTOPILOT, PLAYER_TASKS])
        }
    }
}

/// Protocolo 1.7: nome curto da ação do `Player.Task` (igual ao nome do campo no `oneof action`;
/// `""` sem ação).
pub fn player_task_action_name(action: Option<&PlayerTaskAction>) -> &'static str {
    match action {
        Some(PlayerTaskAction::Path(_)) => "path",
        Some(PlayerTaskAction::Walk(_)) => "walk",
        Some(PlayerTaskAction::MineBlock(_)) => "mine_block",
        Some(PlayerTaskAction::Place(_)) => "place",
        Some(PlayerTaskAction::Eat(_)) => "eat",
        Some(PlayerTaskAction::Collect(_)) => "collect",
        Some(PlayerTaskAction::Craft(_)) => "craft",
        Some(PlayerTaskAction::Smelt(_)) => "smelt",
        Some(PlayerTaskAction::Scan(_)) => "scan",
        Some(PlayerTaskAction::Stop(_)) => "stop",
        Some(PlayerTaskAction::Activate(_)) => "activate",
        None => "",
    }
}

/// A lista contém a capacidade `name`?
pub fn has(caps: &[Capability], name: &str) -> bool {
    caps.iter().any(|c| c.name == name)
}

/// `caps` satisfaz a exigência de `op`? (versão booleana de [`check`])
pub fn satisfies(caps: &[Capability], op: &Op) -> bool {
    requirement(op).is_satisfied_by(|name| has(caps, name))
}

/// Verifica se `caps` permite executar `op`. Ação aposentada (protocolo 1.8) sempre falha com
/// [`CoreError::Unsupported`] e a mensagem `"ação aposentada no protocolo 1.8: <dica>"`.
pub fn check(caps: &[Capability], op: &Op) -> Result<(), CoreError> {
    let req = requirement(op);
    if req.is_satisfied_by(|name| has(caps, name)) {
        Ok(())
    } else if req.is_retired() {
        Err(CoreError::Unsupported(req.describe()))
    } else {
        Err(CoreError::Unsupported(format!(
            "a sessão não declarou a capacidade {} (exigida por `{}`)",
            req.describe(),
            op_name(op)
        )))
    }
}

/// Cria uma capacidade versão 1 sem parâmetros.
pub fn capability(name: &str) -> Capability {
    Capability {
        name: name.to_string(),
        version: CAPABILITY_VERSION,
        params: Default::default(),
    }
}

/// Cria capacidades versão 1 sem parâmetros.
pub fn capabilities(names: &[&str]) -> Vec<Capability> {
    names.iter().map(|n| capability(n)).collect()
}

/// União por nome, mantendo a primeira ocorrência de cada capacidade e a ordem.
pub fn merge<'a, I>(sets: I) -> Vec<Capability>
where
    I: IntoIterator<Item = &'a [Capability]>,
{
    let mut seen: HashSet<String> = HashSet::new();
    let mut out = Vec::new();
    for set in sets {
        for cap in set {
            if seen.insert(cap.name.clone()) {
                out.push(cap.clone());
            }
        }
    }
    out
}

/// Diferença por nome entre dois conjuntos: `(adicionadas, removidas)`, cada lista na ordem do
/// conjunto de onde vem.
pub fn diff(before: &[Capability], after: &[Capability]) -> (Vec<String>, Vec<String>) {
    let added: Vec<String> = after
        .iter()
        .filter(|c| !has(before, &c.name))
        .map(|c| c.name.clone())
        .collect();
    let removed: Vec<String> = before
        .iter()
        .filter(|c| !has(after, &c.name))
        .map(|c| c.name.clone())
        .collect();
    (added, removed)
}

/// Os dois conjuntos (sem nomes repetidos, como os de [`merge`]) têm as mesmas capacidades,
/// ignorando a ordem? Versão e parâmetros também contam.
pub fn same_set(a: &[Capability], b: &[Capability]) -> bool {
    a.len() == b.len() && a.iter().all(|ca| b.iter().any(|cb| cb == ca))
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_proto::v1::{
        ChatRequest, CompanionCraft, CompanionEquip, CompanionExplore, CompanionExpression,
        CompanionFollow, CompanionMine, CompanionObtain, CompanionPickUp, CompanionPlace,
        CompanionRename, CompanionStaircase, ControlCompanionRequest, GetCompanionInventoryRequest,
        GetInventoryRequest, GetPerceptionRequest, GetPlayersRequest, ListNpcsRequest,
        SelectSlotRequest, SetEntityParametersRequest, SetMovementRequest,
        SetPerceptionParamsRequest, SwapHandsRequest,
    };

    #[test]
    fn table_matches_contract() {
        assert_eq!(
            requirement(&Op::GetPlayers(GetPlayersRequest::default())),
            Requirement::One("player.query")
        );
        assert_eq!(
            requirement(&Op::SetMovement(SetMovementRequest::default())),
            Requirement::One("player.movement")
        );
        assert_eq!(
            requirement(&Op::ListNpcs(ListNpcsRequest::default())),
            Requirement::One("npc.query")
        );
        assert_eq!(
            requirement(&Op::SetPerceptionParams(
                SetPerceptionParamsRequest::default()
            )),
            Requirement::One("perception.vision")
        );
        assert_eq!(op_name(&Op::Chat(ChatRequest::default())), "chat");
    }

    #[test]
    fn entity_parameters_requirement_protocol_1_2() {
        let op = Op::SetEntityParameters(SetEntityParametersRequest::default());
        assert_eq!(requirement(&op), Requirement::One("entity.parameters"));
        assert_eq!(op_name(&op), "set_entity_parameters");
        assert!(GAME_CAPABILITIES.contains(&names::ENTITY_PARAMETERS));
        assert!(check(&capabilities(&["entity.parameters"]), &op).is_ok());
        let err = check(&capabilities(&["player.query"]), &op).unwrap_err();
        assert_eq!(err.kind(), crate::ErrorKind::Unimplemented);
    }

    #[test]
    fn inventory_requirements_protocol_1_3() {
        let get = Op::GetInventory(GetInventoryRequest::default());
        let select = Op::SelectSlot(SelectSlotRequest::default());
        let swap = Op::SwapHands(SwapHandsRequest::default());
        assert_eq!(requirement(&get), Requirement::One("player.inventory"));
        assert_eq!(requirement(&select), Requirement::One("player.equip"));
        assert_eq!(requirement(&swap), Requirement::One("player.equip"));
        assert_eq!(op_name(&get), "get_inventory");
        assert_eq!(op_name(&select), "select_slot");
        assert_eq!(op_name(&swap), "swap_hands");
        assert!(GAME_CAPABILITIES.contains(&names::PLAYER_INVENTORY));
        assert!(GAME_CAPABILITIES.contains(&names::PLAYER_EQUIP));
        assert!(check(&capabilities(&["player.inventory"]), &get).is_ok());
        assert!(check(&capabilities(&["player.inventory"]), &select).is_err());
        assert!(check(&capabilities(&["player.equip"]), &swap).is_ok());
        let err = check(&capabilities(&["player.equip"]), &get).unwrap_err();
        assert_eq!(err.kind(), crate::ErrorKind::Unimplemented);
    }

    #[test]
    fn companion_inventory_and_mine_requirements_protocol_1_4() {
        let control = |action: Option<CompanionAction>| {
            Op::ControlCompanion(ControlCompanionRequest {
                action,
                ..Default::default()
            })
        };
        let inventory = Op::GetCompanionInventory(GetCompanionInventoryRequest::default());
        let equip = control(Some(CompanionAction::Equip(CompanionEquip::default())));
        let mine = control(Some(CompanionAction::Mine(CompanionMine::default())));
        let follow = control(Some(CompanionAction::Follow(CompanionFollow::default())));
        let pick_up = control(Some(CompanionAction::PickUp(CompanionPickUp::default())));
        let empty = control(None);
        assert_eq!(
            requirement(&inventory),
            Requirement::One("companion.inventory")
        );
        assert_eq!(requirement(&equip), Requirement::One("companion.inventory"));
        // Protocolo 1.8: o mine foi aposentado.
        assert_eq!(requirement(&mine), Requirement::Retired("use break_block"));
        assert_eq!(requirement(&follow), Requirement::One("companion.control"));
        assert_eq!(requirement(&pick_up), Requirement::One("companion.control"));
        assert_eq!(requirement(&empty), Requirement::One("companion.control"));
        assert_eq!(op_name(&inventory), "get_companion_inventory");
        assert_eq!(op_name(&equip), "control_companion");
        assert_eq!(op_name(&mine), "control_companion");
        assert!(GAME_CAPABILITIES.contains(&names::COMPANION_INVENTORY));
        assert!(!GAME_CAPABILITIES.contains(&names::COMPANION_MINE));

        // Um shim só com companion.control (1.3) não equipa, não minera nem lista o inventário.
        let control_only = capabilities(&["companion.spawn", "companion.control"]);
        assert!(check(&control_only, &follow).is_ok());
        for op in [&inventory, &equip] {
            let err = check(&control_only, op).unwrap_err();
            assert_eq!(err.kind(), crate::ErrorKind::Unimplemented);
            assert!(err.to_string().contains(op_name(op)), "{err}");
        }
        // companion.inventory libera o inventário e o equip, mas não o mine nem as outras ações.
        let inv_only = capabilities(&["companion.inventory"]);
        assert!(check(&inv_only, &inventory).is_ok());
        assert!(check(&inv_only, &equip).is_ok());
        assert!(check(&inv_only, &mine).is_err());
        assert!(check(&inv_only, &follow).is_err());
        // companion.mine (shim antigo) não libera mais o mine: aposentado no protocolo 1.8.
        let mine_only = capabilities(&["companion.mine"]);
        let err = check(&mine_only, &mine).unwrap_err();
        assert_eq!(err.kind(), crate::ErrorKind::Unimplemented);
        assert_eq!(
            err.to_string(),
            "ação aposentada no protocolo 1.8: use break_block"
        );
        assert!(check(&mine_only, &equip).is_err());
        assert!(check(&mine_only, &inventory).is_err());
        let err = check(&mine_only, &equip).unwrap_err();
        assert!(err.to_string().contains("companion.inventory"), "{err}");
    }

    #[test]
    fn companion_rename_requirement_protocol_1_5() {
        let rename = Op::ControlCompanion(ControlCompanionRequest {
            action: Some(CompanionAction::Rename(CompanionRename {
                name: "Nova".into(),
            })),
            ..Default::default()
        });
        // Ação simples: a mesma capacidade das outras ações do companheiro.
        assert_eq!(requirement(&rename), Requirement::One("companion.control"));
        assert_eq!(op_name(&rename), "control_companion");
        let control_only = capabilities(&["companion.spawn", "companion.control"]);
        assert!(check(&control_only, &rename).is_ok());
        // companion.inventory / companion.mine não liberam o rename.
        let gear_only = capabilities(&["companion.inventory", "companion.mine"]);
        let err = check(&gear_only, &rename).unwrap_err();
        assert_eq!(err.kind(), crate::ErrorKind::Unimplemented);
        assert!(err.to_string().contains("companion.control"), "{err}");
    }

    #[test]
    fn companion_autonomy_requirements_protocol_1_6() {
        let control = |action: CompanionAction| {
            Op::ControlCompanion(ControlCompanionRequest {
                action: Some(action),
                ..Default::default()
            })
        };
        let craft = control(CompanionAction::Craft(CompanionCraft::default()));
        let place = control(CompanionAction::Place(CompanionPlace::default()));
        let explore = control(CompanionAction::Explore(CompanionExplore::default()));
        let obtain = control(CompanionAction::Obtain(CompanionObtain::default()));
        let staircase = control(CompanionAction::Staircase(CompanionStaircase::default()));
        let expression = control(CompanionAction::Expression(CompanionExpression::default()));
        assert_eq!(requirement(&craft), Requirement::One("companion.craft"));
        assert_eq!(requirement(&place), Requirement::One("companion.craft"));
        // Protocolo 1.8: explore/obtain/staircase foram aposentadas.
        for op in [&explore, &obtain, &staircase] {
            assert_eq!(requirement(op), Requirement::Retired(RETIRED_HOST_DECISION));
        }
        // A expressão (viseira/antena/cores do corpo) é uma ação simples: companion.control.
        assert_eq!(
            requirement(&expression),
            Requirement::One("companion.control")
        );
        for op in [&craft, &place, &explore, &obtain, &staircase, &expression] {
            assert_eq!(op_name(op), "control_companion");
        }
        assert!(GAME_CAPABILITIES.contains(&names::COMPANION_CRAFT));
        assert!(!GAME_CAPABILITIES.contains(&names::COMPANION_EXPLORE));

        // Um shim 1.5 (control + inventory + mine) não fabrica nem explora, mas muda a expressão.
        let shim_1_5 = capabilities(&[
            "companion.spawn",
            "companion.control",
            "companion.inventory",
            "companion.mine",
        ]);
        assert!(check(&shim_1_5, &expression).is_ok());
        for op in [&craft, &place] {
            let err = check(&shim_1_5, op).unwrap_err();
            assert_eq!(err.kind(), crate::ErrorKind::Unimplemented);
            assert!(err.to_string().contains(op_name(op)), "{err}");
        }
        // companion.craft libera craft/place e nada mais.
        let craft_only = capabilities(&["companion.craft"]);
        assert!(check(&craft_only, &craft).is_ok());
        assert!(check(&craft_only, &place).is_ok());
        assert!(check(&craft_only, &explore).is_err());
        assert!(check(&craft_only, &expression).is_err());
        // companion.explore (shim antigo) não libera mais nada: aposentadas no protocolo 1.8.
        let explore_only = capabilities(&["companion.explore"]);
        for op in [&explore, &obtain, &staircase] {
            let err = check(&explore_only, op).unwrap_err();
            assert_eq!(err.kind(), crate::ErrorKind::Unimplemented);
            assert_eq!(
                err.to_string(),
                "ação aposentada no protocolo 1.8: decisão do host: get_blocks + break_block + place + walk"
            );
        }
        let err = check(&explore_only, &craft).unwrap_err();
        assert!(err.to_string().contains("companion.craft"), "{err}");
    }

    #[test]
    fn primitives_and_retired_actions_protocol_1_8() {
        use mb_proto::v1::{
            CompanionBreakBlock, CompanionWalk, GetBlocksRequest, PlayerScan, PlayerTaskRequest,
        };
        let control = |action: CompanionAction| {
            Op::ControlCompanion(ControlCompanionRequest {
                action: Some(action),
                ..Default::default()
            })
        };
        let blocks = Op::GetBlocks(GetBlocksRequest::default());
        let dig = control(CompanionAction::BreakBlock(CompanionBreakBlock::default()));
        let walk = control(CompanionAction::Walk(CompanionWalk::default()));
        assert_eq!(requirement(&blocks), Requirement::One("world.blocks"));
        assert_eq!(op_name(&blocks), "get_blocks");
        assert_eq!(requirement(&dig), Requirement::One("companion.dig"));
        assert_eq!(requirement(&walk), Requirement::One("companion.control"));
        assert!(GAME_CAPABILITIES.contains(&names::WORLD_BLOCKS));
        assert!(GAME_CAPABILITIES.contains(&names::COMPANION_DIG));

        let caps = capabilities(&["world.blocks", "companion.dig", "companion.control"]);
        for op in [&blocks, &dig, &walk] {
            assert!(check(&caps, op).is_ok());
        }
        // Um shim 1.7 (sem world.blocks / companion.dig): UNIMPLEMENTED com o nome da operação.
        let shim_1_7 = capabilities(&["world.query", "world.block", "companion.control"]);
        for op in [&blocks, &dig] {
            let err = check(&shim_1_7, op).unwrap_err();
            assert_eq!(err.kind(), crate::ErrorKind::Unimplemented);
            assert!(err.to_string().contains(op_name(op)), "{err}");
        }

        // Aposentadas: nunca satisfeitas, nem com todas as capacidades (inclusive as antigas).
        let mut all: Vec<&str> = GAME_CAPABILITIES.to_vec();
        all.extend(["companion.mine", "companion.explore"]);
        let all = capabilities(&all);
        let scan = Op::PlayerTask(PlayerTaskRequest {
            action: Some(PlayerTaskAction::Scan(PlayerScan::default())),
            ..Default::default()
        });
        assert_eq!(
            requirement(&scan),
            Requirement::Retired("use World.GetBlocks")
        );
        let err = check(&all, &scan).unwrap_err();
        assert_eq!(err.kind(), crate::ErrorKind::Unimplemented);
        assert_eq!(
            err.to_string(),
            "ação aposentada no protocolo 1.8: use World.GetBlocks"
        );
        let mine = control(CompanionAction::Mine(CompanionMine::default()));
        assert!(!satisfies(&all, &mine));
        assert!(requirement(&mine).is_retired());
        assert!(!requirement(&dig).is_retired());
    }

    #[test]
    fn world_objects_protocol_1_9_complement() {
        use mb_proto::v1::GetObjectsRequest;
        let objects = Op::GetObjects(GetObjectsRequest::default());
        assert_eq!(requirement(&objects), Requirement::One("world.objects"));
        assert_eq!(op_name(&objects), "get_objects");
        assert!(GAME_CAPABILITIES.contains(&names::WORLD_OBJECTS));
        assert!(check(&capabilities(&["world.objects"]), &objects).is_ok());
        // Um shim 1.9 sem o complemento (ou 1.8): UNIMPLEMENTED com o nome da capacidade.
        let err = check(&capabilities(&["world.blocks", "npc.query"]), &objects).unwrap_err();
        assert_eq!(err.kind(), crate::ErrorKind::Unimplemented);
        assert!(err.to_string().contains("world.objects"), "{err}");
    }

    #[test]
    fn companion_and_player_actions_protocol_1_9() {
        use mb_proto::v1::{
            CompanionAppearance, CompanionInteract, CompanionUseAbility, CompanionWait,
            PlayerActivate, PlayerTaskRequest,
        };
        let control = |action: CompanionAction| {
            Op::ControlCompanion(ControlCompanionRequest {
                action: Some(action),
                ..Default::default()
            })
        };
        let wait = control(CompanionAction::Wait(CompanionWait::default()));
        let interact = control(CompanionAction::Interact(CompanionInteract::default()));
        let ability = control(CompanionAction::UseAbility(CompanionUseAbility::default()));
        let appearance = control(CompanionAction::Appearance(CompanionAppearance::default()));
        let activate = Op::PlayerTask(PlayerTaskRequest {
            action: Some(PlayerTaskAction::Activate(PlayerActivate::default())),
            ..Default::default()
        });
        assert_eq!(requirement(&wait), Requirement::One("companion.control"));
        assert_eq!(
            requirement(&interact),
            Requirement::One("companion.interact")
        );
        assert_eq!(
            requirement(&ability),
            Requirement::One("companion.abilities")
        );
        assert_eq!(
            requirement(&appearance),
            Requirement::One("companion.appearance")
        );
        assert_eq!(requirement(&activate), Requirement::One("player.autopilot"));
        assert_eq!(
            player_task_action_name(Some(&PlayerTaskAction::Activate(PlayerActivate::default()))),
            "activate"
        );
        for name in [
            names::COMPANION_INTERACT,
            names::COMPANION_ABILITIES,
            names::COMPANION_APPEARANCE,
            names::EVENTS_DIALOGUE,
            names::EVENTS_QUEST,
            names::EVENTS_LOCATION,
        ] {
            assert!(GAME_CAPABILITIES.contains(&name), "{name}");
        }

        // Um shim 1.8 (sem as capacidades novas): espera, mas não interage, não usa habilidade
        // nem troca de aparência; UNIMPLEMENTED com o nome da capacidade.
        let shim_1_8 = capabilities(&["companion.spawn", "companion.control", "player.autopilot"]);
        assert!(check(&shim_1_8, &wait).is_ok());
        assert!(check(&shim_1_8, &activate).is_ok());
        for (op, cap) in [
            (&interact, "companion.interact"),
            (&ability, "companion.abilities"),
            (&appearance, "companion.appearance"),
        ] {
            let err = check(&shim_1_8, op).unwrap_err();
            assert_eq!(err.kind(), crate::ErrorKind::Unimplemented);
            assert!(err.to_string().contains(cap), "{err}");
        }
        // As capacidades novas não liberam as ações comuns.
        let new_only = capabilities(&[
            "companion.interact",
            "companion.abilities",
            "companion.appearance",
        ]);
        assert!(check(&new_only, &wait).is_err());
        for op in [&interact, &ability, &appearance] {
            assert!(check(&new_only, op).is_ok());
        }
        // player.tasks (lado servidor) não ativa: é o personagem que aperta o botão.
        assert!(check(&capabilities(&["player.tasks"]), &activate).is_err());
    }

    #[test]
    fn player_task_requirements_protocol_1_7() {
        use mb_proto::v1::{
            CompanionCraft, PlayerCollect, PlayerEat, PlayerMineBlock, PlayerPath, PlayerPlace,
            PlayerScan, PlayerSmelt, PlayerStop, PlayerTaskRequest, PlayerWalk,
        };
        let task = |action: Option<PlayerTaskAction>| {
            Op::PlayerTask(PlayerTaskRequest {
                action,
                ..Default::default()
            })
        };
        let autopilot = [
            task(Some(PlayerTaskAction::Walk(PlayerWalk::default()))),
            task(Some(
                PlayerTaskAction::MineBlock(PlayerMineBlock::default()),
            )),
            task(Some(PlayerTaskAction::Place(PlayerPlace::default()))),
            task(Some(PlayerTaskAction::Eat(PlayerEat::default()))),
            task(Some(PlayerTaskAction::Collect(PlayerCollect::default()))),
        ];
        let tasks = [
            task(Some(PlayerTaskAction::Path(PlayerPath::default()))),
            task(Some(PlayerTaskAction::Craft(CompanionCraft::default()))),
            task(Some(PlayerTaskAction::Smelt(PlayerSmelt::default()))),
        ];
        let stop = task(Some(PlayerTaskAction::Stop(PlayerStop {})));
        for op in &autopilot {
            assert_eq!(requirement(op), Requirement::One("player.autopilot"));
            assert_eq!(op_name(op), "player_task");
        }
        for op in &tasks {
            assert_eq!(requirement(op), Requirement::One("player.tasks"));
        }
        assert_eq!(
            requirement(&stop),
            Requirement::AnyOf(&["player.autopilot", "player.tasks"])
        );
        assert_eq!(requirement(&task(None)), requirement(&stop));
        assert!(GAME_CAPABILITIES.contains(&names::PLAYER_AUTOPILOT));
        assert!(GAME_CAPABILITIES.contains(&names::PLAYER_TASKS));

        // Nomes das ações (iguais aos campos do oneof).
        let names: Vec<&str> = autopilot
            .iter()
            .chain(tasks.iter())
            .chain(std::iter::once(&stop))
            .map(|op| match op {
                Op::PlayerTask(r) => player_task_action_name(r.action.as_ref()),
                _ => unreachable!(),
            })
            .collect();
        assert_eq!(
            names,
            vec![
                "walk",
                "mine_block",
                "place",
                "eat",
                "collect",
                "path",
                "craft",
                "smelt",
                "stop"
            ]
        );
        assert_eq!(
            player_task_action_name(Some(&PlayerTaskAction::Scan(PlayerScan::default()))),
            "scan"
        );
        assert_eq!(player_task_action_name(None), "");

        // Um shim 1.6 não tem nenhuma das duas: UNIMPLEMENTED com o nome da operação.
        let shim_1_6 = capabilities(&["player.movement", "player.inventory", "player.equip"]);
        for op in autopilot
            .iter()
            .chain(tasks.iter())
            .chain(std::iter::once(&stop))
        {
            let err = check(&shim_1_6, op).unwrap_err();
            assert_eq!(err.kind(), crate::ErrorKind::Unimplemented);
            assert!(err.to_string().contains("player_task"), "{err}");
        }
        // Só o lado cliente (player.autopilot): dirige, para, mas não calcula caminho/fabrica.
        let client = capabilities(&["player.autopilot"]);
        assert!(autopilot.iter().all(|op| check(&client, op).is_ok()));
        assert!(check(&client, &stop).is_ok());
        for op in &tasks {
            let err = check(&client, op).unwrap_err();
            assert!(err.to_string().contains("player.tasks"), "{err}");
        }
        // Só o lado servidor (player.tasks): o contrário.
        let server = capabilities(&["player.tasks"]);
        assert!(tasks.iter().all(|op| check(&server, op).is_ok()));
        assert!(check(&server, &stop).is_ok());
        for op in &autopilot {
            let err = check(&server, op).unwrap_err();
            assert!(err.to_string().contains("player.autopilot"), "{err}");
        }
    }

    #[test]
    fn check_rejects_missing_capability() {
        let caps = capabilities(&["player.query"]);
        assert!(check(&caps, &Op::GetPlayers(GetPlayersRequest::default())).is_ok());
        let err = check(&caps, &Op::SetMovement(SetMovementRequest::default())).unwrap_err();
        assert!(matches!(err, CoreError::Unsupported(_)));
        assert_eq!(err.kind(), crate::ErrorKind::Unimplemented);
    }

    #[test]
    fn perception_accepts_vision_or_hearing() {
        let op = Op::GetPerception(GetPerceptionRequest::default());
        assert!(check(&capabilities(&["perception.hearing"]), &op).is_ok());
        assert!(check(&capabilities(&["perception.vision"]), &op).is_ok());
        assert!(check(&capabilities(&["npc.query"]), &op).is_err());
    }

    #[test]
    fn merge_is_union_by_name() {
        let a = capabilities(&["player.movement", "player.look"]);
        let b = capabilities(&["player.look", "world.query"]);
        let merged = merge([a.as_slice(), b.as_slice()]);
        let names: Vec<&str> = merged.iter().map(|c| c.name.as_str()).collect();
        assert_eq!(names, vec!["player.movement", "player.look", "world.query"]);
    }

    #[test]
    fn diff_and_same_set() {
        let a = capabilities(&["player.movement", "world.query"]);
        let b = capabilities(&["world.query", "world.time"]);
        let (added, removed) = diff(&a, &b);
        assert_eq!(added, vec!["world.time".to_string()]);
        assert_eq!(removed, vec!["player.movement".to_string()]);
        let (added, removed) = diff(&a, &a);
        assert!(added.is_empty() && removed.is_empty());

        assert!(
            same_set(&a, &capabilities(&["world.query", "player.movement"])),
            "ordem não importa"
        );
        assert!(!same_set(&a, &b));
        assert!(!same_set(&a, &capabilities(&["player.movement"])));
        let mut c = capabilities(&["player.movement", "world.query"]);
        c[1].version = 2;
        assert!(!same_set(&a, &c), "versão diferente conta como mudança");
    }

    #[test]
    fn satisfies_matches_check() {
        let caps = capabilities(&["perception.hearing"]);
        assert!(satisfies(
            &caps,
            &Op::GetPerception(GetPerceptionRequest::default())
        ));
        assert!(!satisfies(&caps, &Op::Chat(ChatRequest::default())));
    }

    #[test]
    fn game_capabilities_have_no_bridge_entries() {
        for c in GAME_CAPABILITIES {
            assert!(!c.starts_with("input.") && !c.starts_with("media."));
        }
        assert_eq!(GAME_CAPABILITIES.len(), 58);
    }

    #[test]
    fn progress_needs_only_its_capability() {
        let ask = |action| {
            Op::Coop(mb_proto::v1::CoopRequest {
                session: String::new(),
                action: Some(action),
            })
        };
        let caps = capabilities(&[names::COOP_PROGRESS]);
        assert!(satisfies(
            &caps,
            &ask(CoopAction::ProgressWatch(Default::default()))
        ));
        assert!(satisfies(
            &caps,
            &ask(CoopAction::ProgressApply(Default::default()))
        ));
        assert!(satisfies(
            &caps,
            &ask(CoopAction::Reset(Default::default()))
        ));
        assert!(!satisfies(
            &caps,
            &ask(CoopAction::Stream(Default::default()))
        ));
        let invite = ask(CoopAction::Invite(Default::default()));
        assert!(!satisfies(&caps, &invite));
        assert!(satisfies(&capabilities(&[names::COOP_INVITE]), &invite));
        // Um mod antigo, sem o menu, não recebe a sala.
        let menu = ask(CoopAction::Menu(Default::default()));
        assert!(!satisfies(&caps, &menu));
        assert!(satisfies(&capabilities(&[names::COOP_MENU]), &menu));
    }
}
