//! O mundo simulado: entidades, cinemática simples, IA, sons, tempo, clima e blocos.
//!
//! Convenções do mock (declaradas nos `params` das capacidades):
//! - chão plano em y = 64 (abaixo, terra e pedra implícitas, que podem ser cavadas: protocolo
//!   1.8, módulo `blocks`); blocos colocados num mapa esparso;
//! - yaw em graus, 0 = +Z, 90 = -X (sentido horário visto de cima); pitch positivo =
//!   olhando para baixo;
//! - `SetMovement`: `forward > 0` = para frente, `strafe > 0` = para a direita.

use std::collections::{BTreeMap, BTreeSet, HashMap, HashSet, VecDeque};
use std::f64::consts::TAU;

use mb_proto::data;
use mb_proto::math::wrap_degrees;
use mb_proto::time::now_unix_ms;
use mb_proto::v1::{
    AiGoal, EntityRef, EntityState, Event, InventoryItem, InventoryState, PerceptionParams,
    Rotation, Side, TickSnapshot, Value, Vec3, WorldState, event,
};

use crate::GAME_ID;
use crate::autonomy::{add_terrain, current_face, tick_face};
use crate::blocks::{BreakBlockJob, CompanionWalkJob};
use crate::gear::{CompanionGear, ground_item};
use crate::rng::XorShift64;
use crate::rpg::{AbilityJob, GameControl, InteractJob, RpgState, WaitJob};

/// Duração de um tick do mock.
pub const TICK_MS: i64 = 50;
/// Duração do dia simulado.
pub const DAY_LENGTH_MS: i64 = 1_200_000;
/// ID do jogador simulado.
pub const PLAYER_ID: &str = "mock-player";
/// Mundo principal.
pub const WORLD_NAME: &str = "mock:overworld";
/// Mundos existentes.
pub const WORLDS: &[&str] = &["mock:overworld", "mock:caves"];
/// Protocolo 1.3: identidade estável do save simulado (`WorldState.save_id`).
pub const SAVE_ID: &str = "mock-world";
/// Protocolo 1.3: nome exibido do save simulado (`WorldState.save_name`).
pub const SAVE_NAME: &str = "Mundo do mock";
/// Tipo genérico do companheiro.
pub const COMPANION_TYPE: &str = "modbridge:companion";
/// Altura do chão.
pub const GROUND_Y: f64 = 64.0;
/// Protocolo 1.2: parâmetros ajustáveis do jogador simulado (`EntityState.parameters`),
/// com o valor inicial (que também define o tipo: `int`, `bool`, `double`).
pub const PLAYER_PARAMETERS: &[(&str, ParamDefault)] = &[
    ("Emote", ParamDefault::Int(0)),
    ("Wave", ParamDefault::Bool(false)),
    ("Color", ParamDefault::Double(0.0)),
];

/// Protocolo 1.3: slots da barra de atalhos do jogador simulado (como no Minecraft, teclas 1 a 9).
pub const HOTBAR_SLOTS: usize = 9;
/// Protocolo 1.3: slots do inventário principal do jogador simulado (0-8 barra, 9-35 mochila).
pub const INVENTORY_SLOTS: usize = 36;
/// Protocolo 1.3: fome máxima do jogador simulado (como o `FoodData` do Minecraft).
pub const MAX_FOOD: f64 = 20.0;
/// Protocolo 1.3: fome inicial do jogador simulado (abaixo do máximo, para os exemplos terem fome).
pub const START_FOOD: f64 = 14.0;
/// Protocolo 1.3: segurar "usar" com comida na mão por pelo menos este tempo come o item.
pub const EAT_HOLD_MS: i64 = 1000;

/// Valor inicial (e tipo) de um parâmetro do jogador simulado.
#[derive(Debug, Clone, Copy, PartialEq)]
pub enum ParamDefault {
    /// Inteiro.
    Int(i64),
    /// Booleano.
    Bool(bool),
    /// Real.
    Double(f64),
}

impl ParamDefault {
    /// Valor protobuf correspondente.
    pub fn value(self) -> Value {
        match self {
            ParamDefault::Int(v) => Value::int(v),
            ParamDefault::Bool(v) => Value::bool(v),
            ParamDefault::Double(v) => Value::double(v),
        }
    }
}

const GRAVITY: f64 = 25.0;
pub(crate) const JUMP_SPEED: f64 = 8.0;
const WALK_SPEED: f64 = 4.317;
const SPRINT_SPEED: f64 = 5.612;
const SNEAK_SPEED: f64 = 1.295;
const SOUND_MEMORY_MS: i64 = 3000;
const MAX_SOUNDS: usize = 256;
const PERCEPTION_INTERVAL_MS: i64 = 500;
const WORLD_SYNC_MS: i64 = 1000;
const AGGRO_RANGE_M: f64 = 6.0;
const LOOK_AT_PLAYER_RANGE_M: f64 = 6.0;

/// Tipo de entidade simulada.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Kind {
    /// Jogador.
    Player,
    /// NPC com IA.
    Npc,
    /// Companheiro controlado pela API.
    Companion,
    /// Item no chão.
    Item,
}

/// Som ambiente emitido periodicamente por um NPC.
#[derive(Debug, Clone, Copy)]
pub(crate) struct AmbientSound {
    pub name: &'static str,
    pub category: &'static str,
    pub volume: f32,
    pub min_ms: i64,
    pub max_ms: i64,
}

/// Comportamento atual de um NPC/companheiro.
#[derive(Debug, Clone)]
pub(crate) enum Behavior {
    Idle,
    Wander {
        target: Option<Vec3>,
        wait_ms: i64,
    },
    MoveTo {
        target: Vec3,
        speed: f64,
        stop: f64,
    },
    Follow {
        target_id: String,
        min: f64,
        max: f64,
        speed: f64,
    },
    Attack {
        target_id: String,
        cooldown_ms: i64,
    },
    PickUp {
        item_id: String,
    },
    Give {
        target_id: String,
        item: String,
        count: i32,
    },
    /// Protocolo 1.8: quebrar UM bloco (ver `blocks.rs`).
    BreakBlock(Box<BreakBlockJob>),
    /// Protocolo 1.8: andar pelos pontos (ver `blocks.rs`).
    Walk(Box<CompanionWalkJob>),
    /// Protocolo 1.9: esperar parada ou passeando (ver `rpg.rs`).
    Wait(Box<WaitJob>),
    /// Protocolo 1.9: ativar porta/baú/NPC (ver `rpg.rs`).
    Interact(Box<InteractJob>),
    /// Protocolo 1.9: usar uma habilidade (ver `rpg.rs`).
    UseAbility(Box<AbilityJob>),
}

impl Behavior {
    /// Nome do goal de IA correspondente.
    pub fn goal_name(&self) -> Option<&'static str> {
        match self {
            Behavior::Idle => None,
            Behavior::Wander { .. } => Some("wander"),
            Behavior::MoveTo { .. } => Some("move_to"),
            Behavior::Follow { .. } => Some("follow"),
            Behavior::Attack { .. } => Some("attack"),
            Behavior::PickUp { .. } => Some("pick_up"),
            Behavior::Give { .. } => Some("give"),
            Behavior::BreakBlock(_) => Some("break_block"),
            Behavior::Walk(_) => Some("walk"),
            Behavior::Wait(_) => Some("wait"),
            Behavior::Interact(_) => Some("interact"),
            Behavior::UseAbility(_) => Some("use_ability"),
        }
    }

    pub fn wander() -> Self {
        Behavior::Wander {
            target: None,
            wait_ms: 1000,
        }
    }
}

/// Movimento do jogador pedido por `SetMovement`.
#[derive(Debug, Clone)]
pub(crate) struct Movement {
    pub forward: f32,
    pub strafe: f32,
    pub sprint: bool,
    pub sneak: bool,
    pub remaining_ms: Option<i64>,
}

/// Animação em andamento.
#[derive(Debug, Clone)]
pub(crate) struct Animation {
    pub name: String,
    pub remaining_ms: Option<i64>,
}

/// Goal de IA.
#[derive(Debug, Clone)]
pub(crate) struct Goal {
    pub name: String,
    pub priority: i32,
    pub running: bool,
}

/// Pilha de itens.
#[derive(Debug, Clone)]
pub(crate) struct ItemStack {
    pub item: String,
    pub count: i32,
}

/// Protocolo 1.3: item do inventário do jogador simulado (IDs e categorias do Minecraft).
#[derive(Debug, Clone, PartialEq)]
pub(crate) struct InvItem {
    pub id: String,
    pub name: String,
    pub count: i32,
    pub max_count: i32,
    pub kinds: Vec<String>,
    pub durability: i32,
    pub max_durability: i32,
    /// Comida: `(nutrição, saturação)`.
    pub food: Option<(i32, f64)>,
}

impl InvItem {
    fn new(id: &str, name: &str, count: i32, max_count: i32, kinds: &[&str]) -> Self {
        InvItem {
            id: id.to_string(),
            name: name.to_string(),
            count,
            max_count,
            kinds: kinds.iter().map(|k| (*k).to_string()).collect(),
            durability: 0,
            max_durability: 0,
            food: None,
        }
    }

    fn with_durability(mut self, max: i32) -> Self {
        self.durability = max;
        self.max_durability = max;
        self
    }

    pub fn diamond_sword() -> Self {
        Self::new(
            "minecraft:diamond_sword",
            "Diamond Sword",
            1,
            1,
            &["sword", "melee", "weapon"],
        )
        .with_durability(1561)
    }

    pub fn bow() -> Self {
        Self::new("minecraft:bow", "Bow", 1, 1, &["bow", "ranged", "weapon"]).with_durability(384)
    }

    pub fn cooked_beef(count: i32) -> Self {
        let mut item = Self::new("minecraft:cooked_beef", "Steak", count, 64, &["food"]);
        item.food = Some((8, 12.8));
        item
    }

    pub fn shield() -> Self {
        Self::new("minecraft:shield", "Shield", 1, 1, &["shield"]).with_durability(336)
    }

    pub fn arrows(count: i32) -> Self {
        Self::new("minecraft:arrow", "Arrow", count, 64, &["ammo", "arrow"])
    }

    /// O item tem a categoria `kind`?
    pub fn is(&self, kind: &str) -> bool {
        self.kinds.iter().any(|k| k == kind)
    }

    /// Mensagem protobuf no `slot` dado.
    pub(crate) fn to_proto(&self, slot: i32) -> InventoryItem {
        let extra = match self.food {
            Some((nutrition, saturation)) => data([
                ("nutrition", Value::from(nutrition)),
                ("saturation", Value::from(saturation)),
            ]),
            None => HashMap::new(),
        };
        InventoryItem {
            slot,
            id: self.id.clone(),
            name: self.name.clone(),
            count: self.count,
            max_count: self.max_count,
            kinds: self.kinds.clone(),
            durability: self.durability,
            max_durability: self.max_durability,
            extra,
        }
    }
}

/// `InventoryItem` de um slot (vazio = `id ""`, `count 0`, com o `slot` preenchido).
pub(crate) fn slot_proto(item: Option<&InvItem>, slot: i32) -> InventoryItem {
    match item {
        Some(i) => i.to_proto(slot),
        None => InventoryItem {
            slot,
            ..Default::default()
        },
    }
}

/// ID do item (vazio = slot vazio).
pub(crate) fn item_id(item: Option<&InvItem>) -> String {
    item.map(|i| i.id.clone()).unwrap_or_default()
}

/// Tira 1 do item do slot se ele tiver a categoria `kind` (o slot esvazia ao zerar).
fn take_one_if(slot: &mut Option<InvItem>, kind: &str) -> bool {
    let Some(item) = slot.as_mut().filter(|i| i.count > 0 && i.is(kind)) else {
        return false;
    };
    item.count -= 1;
    if item.count <= 0 {
        *slot = None;
    }
    true
}

/// Protocolo 1.3: inventário do jogador simulado (barra, mochila, mão secundária e fome).
#[derive(Debug, Clone)]
pub(crate) struct PlayerInventory {
    /// [`INVENTORY_SLOTS`] slots: 0-8 barra, 9-35 mochila (`None` = vazio).
    pub slots: Vec<Option<InvItem>>,
    /// Slot selecionado na barra (0-based).
    pub selected: usize,
    pub off_hand: Option<InvItem>,
    pub food: f64,
    pub saturation: f64,
}

impl PlayerInventory {
    /// Inventário inicial (contrato do protocolo 1.3): espada, arco, 8 bifes e escudo na barra,
    /// 32 flechas no slot 9, slot 0 selecionado, mão secundária vazia, fome 14 de 20.
    pub fn starting() -> Self {
        let mut slots = vec![None; INVENTORY_SLOTS];
        slots[0] = Some(InvItem::diamond_sword());
        slots[1] = Some(InvItem::bow());
        slots[2] = Some(InvItem::cooked_beef(8));
        slots[3] = Some(InvItem::shield());
        slots[9] = Some(InvItem::arrows(32));
        PlayerInventory {
            slots,
            selected: 0,
            off_hand: None,
            food: START_FOOD,
            saturation: 0.0,
        }
    }

    /// Item na mão (`off` = mão secundária; senão o slot selecionado).
    pub fn hand(&self, off: bool) -> Option<&InvItem> {
        if off {
            self.off_hand.as_ref()
        } else {
            self.slots.get(self.selected).and_then(Option::as_ref)
        }
    }

    /// Seleciona um slot da barra; `false` se estiver fora de `0..HOTBAR_SLOTS`.
    pub fn select(&mut self, slot: i32) -> bool {
        match usize::try_from(slot) {
            Ok(s) if s < HOTBAR_SLOTS => {
                self.selected = s;
                true
            }
            _ => false,
        }
    }

    /// Troca os itens da mão principal (slot selecionado) e da secundária (tecla F).
    pub fn swap_hands(&mut self) {
        let selected = self.selected;
        std::mem::swap(&mut self.slots[selected], &mut self.off_hand);
    }

    /// Come 1 do item da mão (`off` = secundária), se for comida: a fome sobe a nutrição
    /// (até [`MAX_FOOD`]) e a saturação, a saturação do item (até a fome). Devolve
    /// `(id do item, nutrição)`.
    pub fn eat(&mut self, off: bool) -> Option<(String, i32)> {
        let selected = self.selected;
        let slot = if off {
            &mut self.off_hand
        } else {
            &mut self.slots[selected]
        };
        let item = slot.as_mut().filter(|i| i.count > 0)?;
        let (nutrition, saturation) = item.food?;
        item.count -= 1;
        let id = item.id.clone();
        if item.count <= 0 {
            *slot = None;
        }
        self.food = (self.food + f64::from(nutrition)).min(MAX_FOOD);
        self.saturation = (self.saturation + saturation).min(self.food);
        Some((id, nutrition))
    }

    /// Gasta 1 flecha, na ordem do Minecraft (mão secundária, mão principal, depois os slots
    /// 0-35). `false` se não houver flecha.
    pub fn consume_arrow(&mut self) -> bool {
        if take_one_if(&mut self.off_hand, "arrow") {
            return true;
        }
        let selected = self.selected;
        if take_one_if(&mut self.slots[selected], "arrow") {
            return true;
        }
        self.slots.iter_mut().any(|s| take_one_if(s, "arrow"))
    }

    /// Total de itens com a categoria `kind` (barra, mochila e mão secundária).
    pub fn count_of(&self, kind: &str) -> i32 {
        self.slots
            .iter()
            .chain(std::iter::once(&self.off_hand))
            .flatten()
            .filter(|i| i.is(kind))
            .map(|i| i.count)
            .sum()
    }

    /// Estado para `Player.GetInventory`.
    pub fn state(&self, player: EntityRef) -> InventoryState {
        let slot_of = |i: usize| i32::try_from(i).unwrap_or(i32::MAX);
        InventoryState {
            player: Some(player),
            hotbar: (0..HOTBAR_SLOTS)
                .map(|i| slot_proto(self.slots[i].as_ref(), slot_of(i)))
                .collect(),
            selected_slot: slot_of(self.selected),
            main_hand: Some(slot_proto(self.hand(false), slot_of(self.selected))),
            off_hand: Some(slot_proto(self.off_hand.as_ref(), -1)),
            armor: Vec::new(),
            backpack: self
                .slots
                .iter()
                .enumerate()
                .skip(HOTBAR_SLOTS)
                .filter_map(|(i, s)| s.as_ref().map(|item| item.to_proto(slot_of(i))))
                .collect(),
            food: self.food,
            max_food: MAX_FOOD,
            saturation: self.saturation,
            extra: HashMap::new(),
        }
    }
}

/// Entidade simulada.
#[derive(Debug, Clone)]
pub(crate) struct Entity {
    pub id: String,
    pub kind: Kind,
    pub type_name: String,
    pub name: String,
    pub pos: Vec3,
    pub vel: Vec3,
    pub vy: f64,
    pub on_ground: bool,
    pub yaw: f32,
    pub pitch: f32,
    pub health: f64,
    pub max_health: f64,
    pub alive: bool,
    pub tags: Vec<String>,
    pub pose: String,
    pub animation: Option<Animation>,
    pub target: Option<String>,
    pub goals: Vec<Goal>,
    pub goals_changed: bool,
    pub behavior: Behavior,
    pub idle_behavior: Behavior,
    pub home: Vec3,
    pub speed: f64,
    pub movement: Option<Movement>,
    pub owner: Option<String>,
    /// Itens soltos (pilhas `id` + quantidade): o que o jogador recebe de um `give`. O
    /// companheiro usa `gear` (protocolo 1.4).
    pub inventory: Vec<ItemStack>,
    pub ambient: Option<AmbientSound>,
    pub next_sound_ms: i64,
    /// Ação de companheiro em andamento (move_to, follow, attack, pick_up, give e, no protocolo
    /// 1.8, break_block e walk).
    pub action: Option<String>,
    /// Animação pedida por `ControlCompanion.play_animation` em andamento.
    pub anim_action: bool,
    pub step_accum: f64,
    pub world: String,
    pub variant: String,
    pub hostile_to_player: bool,
    pub extra: HashMap<String, Value>,
    /// Protocolo 1.2: parâmetros ajustáveis (só o jogador tem).
    pub parameters: HashMap<String, Value>,
    /// Protocolo 1.3: inventário do protagonista (só o jogador tem).
    pub player_inventory: Option<PlayerInventory>,
    /// Protocolo 1.4: equipamento e mochila (só o companheiro tem).
    pub gear: Option<CompanionGear>,
    /// Protocolo 1.6: face forçada pela ação `expression` e o tempo que falta (`None` = até
    /// mudar); `None` = face automática.
    pub forced_face: Option<(String, Option<i64>)>,
    /// Protocolo 1.6: antena do companheiro (`on`, `off` ou `blink`).
    pub antenna: String,
    /// Cores do corpo do companheiro (nome da paleta; vazio = padrão, azul).
    pub skin: String,
    /// Protocolo 1.9: avatar da ação `appearance` (`default`, `red`, `blue`).
    pub avatar: String,
    /// Protocolo 1.9 (complemento): tocha acesa na mão (habilidade `light_torch`).
    pub torch: bool,
    /// Protocolo 1.9: o jogo segura a companheira (regra de controle); `None` = o host manda.
    pub control: Option<GameControl>,
    /// Protocolo 1.9: caída (`/mb downed`); o tempo que falta para levantar.
    pub downed_ms: Option<i64>,
}

impl Entity {
    pub fn new(id: &str, kind: Kind, type_name: &str, name: &str, pos: Vec3) -> Self {
        Entity {
            id: id.to_string(),
            kind,
            type_name: type_name.to_string(),
            name: name.to_string(),
            home: pos.clone(),
            pos,
            vel: Vec3::ZERO,
            vy: 0.0,
            on_ground: true,
            yaw: 0.0,
            pitch: 0.0,
            health: 20.0,
            max_health: 20.0,
            alive: true,
            tags: Vec::new(),
            pose: "standing".to_string(),
            animation: None,
            target: None,
            goals: Vec::new(),
            goals_changed: false,
            behavior: Behavior::Idle,
            idle_behavior: Behavior::Idle,
            speed: 2.0,
            movement: None,
            owner: None,
            inventory: Vec::new(),
            ambient: None,
            next_sound_ms: 0,
            action: None,
            anim_action: false,
            step_accum: 0.0,
            world: WORLD_NAME.to_string(),
            variant: String::new(),
            hostile_to_player: false,
            extra: HashMap::new(),
            parameters: HashMap::new(),
            player_inventory: None,
            gear: None,
            forced_face: None,
            antenna: "off".to_string(),
            skin: String::new(),
            avatar: "default".to_string(),
            torch: false,
            control: None,
            downed_ms: None,
        }
    }

    /// Altura do corpo.
    pub fn height(&self) -> f64 {
        match self.kind {
            Kind::Player | Kind::Companion => 1.8,
            Kind::Npc => 1.7,
            Kind::Item => 0.3,
        }
    }

    /// Posição dos olhos.
    pub fn eye(&self) -> Vec3 {
        let h = match self.kind {
            Kind::Player => 1.62,
            Kind::Item => 0.15,
            _ => self.height() * 0.9,
        };
        Vec3::new(self.pos.x, self.pos.y + h, self.pos.z)
    }

    /// Centro do corpo (alvo de visão).
    pub fn center(&self) -> Vec3 {
        Vec3::new(self.pos.x, self.pos.y + self.height() / 2.0, self.pos.z)
    }

    /// Vira olhos e corpo para um ponto.
    pub fn face_towards(&mut self, target: &Vec3) {
        let (yaw, pitch) = yaw_pitch_towards(&self.eye(), target);
        if yaw.is_finite() && pitch.is_finite() {
            self.yaw = yaw;
            self.pitch = pitch;
        }
    }
}

/// Yaw/pitch (graus) para olhar de `from` até `to`.
pub(crate) fn yaw_pitch_towards(from: &Vec3, to: &Vec3) -> (f32, f32) {
    let d = to.minus(from);
    let horizontal = d.length_xz();
    if horizontal < 1e-9 && d.y.abs() < 1e-9 {
        return (0.0, 0.0);
    }
    let yaw = (-d.x).atan2(d.z).to_degrees() as f32;
    let pitch = (-(d.y.atan2(horizontal))).to_degrees() as f32;
    (wrap_degrees(yaw), pitch.clamp(-90.0, 90.0))
}

/// Vetor unitário da direção do olhar.
pub(crate) fn look_vector(yaw: f32, pitch: f32) -> Vec3 {
    let y = f64::from(yaw).to_radians();
    let p = f64::from(pitch).to_radians();
    Vec3::new(-y.sin() * p.cos(), -p.sin(), y.cos() * p.cos())
}

/// Coordenada de bloco de um ponto.
pub(crate) fn block_key(p: &Vec3) -> (i64, i64, i64) {
    (p.x.floor() as i64, p.y.floor() as i64, p.z.floor() as i64)
}

/// Som tocado no mundo (guardado por alguns segundos para a audição).
#[derive(Debug, Clone)]
pub(crate) struct Sound {
    pub name: String,
    pub pos: Vec3,
    pub volume: f32,
    pub source: Option<String>,
    pub category: String,
    pub game_ms: i64,
    pub unix_ms: i64,
}

/// Memória de percepção de um observador (para `perception.changed`).
#[derive(Debug, Clone, Default)]
pub(crate) struct PerceptionMemory {
    pub seen: BTreeSet<String>,
    pub last_sound_ms: i64,
}

#[derive(PartialEq)]
struct Signature {
    pos: Vec3,
    yaw: f32,
    pitch: f32,
    pose: String,
    animation: Option<String>,
    target: Option<String>,
    health: f64,
    inventory: usize,
    /// Protocolo 1.4: total de itens do companheiro e o item da mão principal.
    gear: Option<(i32, String)>,
    /// Protocolo 1.6: face, antena e cores do corpo do companheiro.
    appearance: Option<(String, String, String)>,
}

impl Signature {
    fn of(e: &Entity) -> Self {
        Signature {
            pos: e.pos.clone(),
            yaw: e.yaw,
            pitch: e.pitch,
            pose: e.pose.clone(),
            animation: e.animation.as_ref().map(|a| a.name.clone()),
            target: e.target.clone(),
            health: e.health,
            inventory: e.inventory.len(),
            gear: e
                .gear
                .as_ref()
                .map(|g| (g.total_count(), item_id(g.main_hand.as_ref()))),
            appearance: (e.kind == Kind::Companion)
                .then(|| (current_face(e), e.antenna.clone(), e.skin.clone())),
        }
    }
}

/// O mundo simulado. Determinístico para uma mesma semente e sequência de comandos.
pub struct MockWorld {
    pub(crate) game: String,
    pub(crate) session: String,
    pub(crate) rng: XorShift64,
    pub(crate) game_time_ms: i64,
    pub(crate) time_of_day_ms: i64,
    pub(crate) weather: String,
    pub(crate) weather_remaining_ms: Option<i64>,
    pub(crate) spawn: Vec3,
    pub(crate) blocks: HashMap<(i64, i64, i64), String>,
    /// Protocolo 1.8: células do chão implícito (y < 64) já cavadas (viraram ar).
    pub(crate) dug: HashSet<(i64, i64, i64)>,
    pub(crate) entities: BTreeMap<String, Entity>,
    pub(crate) next_entity: u64,
    pub(crate) dirty: BTreeSet<String>,
    pub(crate) removed: Vec<String>,
    pub(crate) world_dirty: bool,
    pub(crate) force_full: bool,
    pub(crate) world_sync_ms: i64,
    pub(crate) events: Vec<Event>,
    pub(crate) seq: u64,
    pub(crate) default_params: PerceptionParams,
    pub(crate) observer_params: HashMap<String, PerceptionParams>,
    pub(crate) sounds: VecDeque<Sound>,
    pub(crate) memory: HashMap<String, PerceptionMemory>,
    pub(crate) perception_timer_ms: i64,
    /// Protocolo 1.7: ação longa do piloto automático do jogador em andamento (módulo
    /// `player_tasks`).
    pub(crate) player_task: Option<crate::player_tasks::PlayerJob>,
    /// Protocolo 1.9: porta, baú e o lugar atual do jogador (módulo `rpg`).
    pub(crate) rpg: RpgState,
    /// Protocolo 1.13: o jogador de VR simulado (módulo `vr`).
    pub(crate) vr: crate::vr::VrPlayer,
    /// Protocolo 1.14: as regras de gestos dos projetos.
    pub(crate) vr_rules: crate::vr::VrRulesPlayer,
    /// Protocolo 1.15: o progresso que o co-op divide (módulo `progress`).
    pub(crate) progress: crate::progress::Progress,
    /// Protocolo 1.10: por companheira, a fala atual e o próximo pedaço esperado.
    pub(crate) voices: HashMap<String, (u64, u32)>,
}

impl std::fmt::Debug for MockWorld {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("MockWorld")
            .field("session", &self.session)
            .field("game_time_ms", &self.game_time_ms)
            .field("entities", &self.entities.len())
            .field("blocks", &self.blocks.len())
            .finish()
    }
}

/// Parâmetros de percepção padrão.
pub fn default_perception_params() -> PerceptionParams {
    PerceptionParams {
        fov_deg: 120.0,
        vision_range_m: 16.0,
        hearing_range_m: 16.0,
        occlusion: true,
        hearing_threshold: 0.05,
    }
}

impl MockWorld {
    /// Cria o mundo inicial: jogador, 4 NPCs, 2 itens no chão e uma parede de pedra.
    pub fn new(seed: u64, session_id: &str) -> Self {
        let mut w = MockWorld {
            game: GAME_ID.to_string(),
            session: session_id.to_string(),
            rng: XorShift64::new(seed),
            game_time_ms: 0,
            time_of_day_ms: 6000 * 50,
            weather: "clear".to_string(),
            weather_remaining_ms: None,
            spawn: Vec3::new(0.0, GROUND_Y, 0.0),
            blocks: HashMap::new(),
            dug: HashSet::new(),
            entities: BTreeMap::new(),
            voices: HashMap::new(),
            next_entity: 0,
            dirty: BTreeSet::new(),
            removed: Vec::new(),
            world_dirty: true,
            force_full: true,
            world_sync_ms: 0,
            events: Vec::new(),
            seq: 0,
            default_params: default_perception_params(),
            observer_params: HashMap::new(),
            sounds: VecDeque::new(),
            memory: HashMap::new(),
            perception_timer_ms: 0,
            player_task: None,
            rpg: RpgState::new(),
            vr: crate::vr::VrPlayer::new(),
            vr_rules: crate::vr::VrRulesPlayer::new(),
            progress: Default::default(),
        };

        let mut player = Entity::new(
            PLAYER_ID,
            Kind::Player,
            "mock:player",
            "MockPlayer",
            w.spawn.clone(),
        );
        player.tags = vec!["player".into(), "local".into()];
        player.parameters = PLAYER_PARAMETERS
            .iter()
            .map(|(name, default)| ((*name).to_string(), default.value()))
            .collect();
        player.player_inventory = Some(PlayerInventory::starting());
        w.entities.insert(player.id.clone(), player);

        w.add_npc(
            "mock-npc-1",
            "mock:villager",
            "Aldeão",
            Vec3::new(6.0, GROUND_Y, 4.0),
            false,
            &[("wander", 6), ("look_at_player", 8)],
            AmbientSound {
                name: "mock:entity.villager.ambient",
                category: "neutral",
                volume: 0.8,
                min_ms: 4000,
                max_ms: 9000,
            },
            2.0,
        );
        w.add_npc(
            "mock-npc-2",
            "mock:guard",
            "Guarda",
            Vec3::new(-5.0, GROUND_Y, 8.0),
            false,
            &[("attack", 2), ("wander", 5), ("look_at_player", 8)],
            AmbientSound {
                name: "mock:entity.guard.ambient",
                category: "neutral",
                volume: 0.6,
                min_ms: 6000,
                max_ms: 12000,
            },
            2.5,
        );
        w.add_npc(
            "mock-npc-3",
            "mock:wolf",
            "Lobo",
            Vec3::new(3.0, GROUND_Y, -7.0),
            false,
            &[("follow", 4), ("wander", 6)],
            AmbientSound {
                name: "mock:entity.wolf.ambient",
                category: "neutral",
                volume: 1.0,
                min_ms: 3000,
                max_ms: 8000,
            },
            3.0,
        );
        w.add_npc(
            "mock-npc-4",
            "mock:zombie",
            "Zumbi",
            Vec3::new(18.0, GROUND_Y, 14.0),
            true,
            &[("attack", 2), ("wander", 7)],
            AmbientSound {
                name: "mock:entity.zombie.ambient",
                category: "hostile",
                volume: 1.0,
                min_ms: 3000,
                max_ms: 7000,
            },
            2.3,
        );

        for (id, ty, name, pos) in [
            (
                "mock-item-1",
                "mock:item/apple",
                "Maçã",
                Vec3::new(2.0, GROUND_Y, 2.0),
            ),
            (
                "mock-item-2",
                "mock:item/stick",
                "Graveto",
                Vec3::new(-3.0, GROUND_Y, -2.0),
            ),
        ] {
            let mut item = Entity::new(id, Kind::Item, ty, name, pos);
            item.tags = vec!["item".into()];
            item.health = 1.0;
            item.max_health = 1.0;
            w.entities.insert(item.id.clone(), item);
        }

        // Parede de pedra em x = 10 (bloqueia visão e abafa sons).
        for z in -3..=3 {
            for y in 64..=65 {
                w.blocks.insert((10, y, z), "mock:stone".to_string());
            }
        }
        // Protocolo 1.4: minérios na parede (para o `mine` do companheiro); a parede continua
        // inteira (mesmos blocos sólidos), só muda o tipo.
        w.blocks.insert((10, 64, -3), "mock:coal_ore".to_string());
        w.blocks.insert((10, 65, -3), "mock:iron_ore".to_string());
        w.blocks.insert((10, 64, 3), "mock:iron_ore".to_string());
        // Protocolo 1.6: bosque, entrada de caverna e ravina para o parceiro autônomo (longe do
        // spawn; ver `autonomy.rs`).
        add_terrain(&mut w.blocks);
        w
    }

    #[allow(clippy::too_many_arguments)]
    fn add_npc(
        &mut self,
        id: &str,
        type_name: &str,
        name: &str,
        pos: Vec3,
        hostile: bool,
        goals: &[(&str, i32)],
        ambient: AmbientSound,
        speed: f64,
    ) {
        let mut e = Entity::new(id, Kind::Npc, type_name, name, pos);
        e.tags = vec![
            "npc".into(),
            if hostile { "hostile" } else { "passive" }.into(),
        ];
        e.goals = goals
            .iter()
            .map(|(n, p)| Goal {
                name: (*n).to_string(),
                priority: *p,
                running: false,
            })
            .collect();
        e.behavior = Behavior::wander();
        e.idle_behavior = Behavior::wander();
        e.speed = speed;
        e.hostile_to_player = hostile;
        e.ambient = Some(ambient);
        e.next_sound_ms = self.rng.range_i64(ambient.min_ms, ambient.max_ms);
        e.yaw = self.rng.range_f64(-180.0, 180.0) as f32;
        self.entities.insert(e.id.clone(), e);
    }

    /// Ajusta o ID da sessão (conhecido só depois do HelloAck).
    pub fn set_session(&mut self, session_id: &str) {
        self.session = session_id.to_string();
    }

    /// O próximo snapshot será completo (resposta a `ResyncRequest`).
    pub fn request_full_snapshot(&mut self) {
        self.force_full = true;
    }

    /// Tempo de jogo atual.
    pub fn game_time_ms(&self) -> i64 {
        self.game_time_ms
    }

    /// Estado de uma entidade (com goals).
    pub fn entity_state(&self, id: &str) -> Option<EntityState> {
        self.entities.get(id).map(|e| self.state_of(e, true))
    }

    /// IDs de todas as entidades.
    pub fn entity_ids(&self) -> Vec<String> {
        self.entities.keys().cloned().collect()
    }

    /// Eventos ainda não enviados (consumidos pelo próximo snapshot).
    pub fn pending_events(&self) -> &[Event] {
        &self.events
    }

    // ------------------------------------------------------------------
    // Construção de mensagens
    // ------------------------------------------------------------------

    pub(crate) fn entity_ref(&self, id: &str) -> EntityRef {
        EntityRef::new(self.game.as_str(), self.session.as_str(), id)
    }

    pub(crate) fn state_of(&self, e: &Entity, include_goals: bool) -> EntityState {
        EntityState {
            r#ref: Some(self.entity_ref(&e.id)),
            r#type: e.type_name.clone(),
            name: e.name.clone(),
            position: Some(e.pos.clone()),
            rotation: Some(Rotation::new(e.yaw, e.pitch)),
            velocity: Some(e.vel.clone()),
            health: e.health,
            max_health: e.max_health,
            alive: e.alive,
            tags: e.tags.clone(),
            pose: e.pose.clone(),
            animation: e
                .animation
                .as_ref()
                .map(|a| a.name.clone())
                .unwrap_or_default(),
            target: e.target.as_ref().map(|t| self.entity_ref(t)),
            goals: if include_goals {
                e.goals
                    .iter()
                    .map(|g| AiGoal {
                        name: g.name.clone(),
                        priority: g.priority,
                        running: g.running,
                        extra: HashMap::new(),
                    })
                    .collect()
            } else {
                Vec::new()
            },
            world: e.world.clone(),
            extra: Self::entity_extra(e),
            parameters: e.parameters.clone(),
        }
    }

    fn entity_extra(e: &Entity) -> HashMap<String, Value> {
        let mut extra = e.extra.clone();
        extra.insert("on_ground".into(), Value::from(e.on_ground));
        if matches!(e.kind, Kind::Player | Kind::Companion) {
            // Protocolo 1.4: o companheiro lista mãos, armadura e mochila.
            let inventory: Vec<String> = match &e.gear {
                Some(gear) => gear.summary(),
                None => e
                    .inventory
                    .iter()
                    .map(|s| format!("{} x{}", s.item, s.count))
                    .collect(),
            };
            extra.insert("inventory".into(), Value::from(inventory));
        }
        if let Some(m) = &e.movement {
            extra.insert("sprinting".into(), Value::from(m.sprint));
            extra.insert("sneaking".into(), Value::from(m.sneak));
        }
        if e.kind == Kind::Companion {
            if let Some(owner) = &e.owner {
                extra.insert("owner".into(), Value::from(owner.as_str()));
            }
            if !e.variant.is_empty() {
                extra.insert("variant".into(), Value::from(e.variant.as_str()));
            }
            if let Some(action) = &e.action {
                extra.insert("action".into(), Value::from(action.as_str()));
            }
            if let Some(gear) = &e.gear {
                extra.insert(
                    "main_hand".into(),
                    Value::from(item_id(gear.main_hand.as_ref())),
                );
            }
            // Protocolo 1.6: viseira, antena, cores do corpo ("" = padrão) e ligado (o
            // companheiro do mock nunca desliga).
            extra.insert("face".into(), Value::from(current_face(e)));
            extra.insert("antenna".into(), Value::from(e.antenna.as_str()));
            extra.insert("skin".into(), Value::from(e.skin.as_str()));
            extra.insert("powered".into(), Value::from(true));
            // Protocolo 1.9: avatar e quem manda nela (regra de controle, §22.5).
            extra.insert("avatar".into(), Value::from(e.avatar.as_str()));
            // Complemento do 1.9: tocha acesa (`light_torch`).
            extra.insert("torch".into(), Value::from(e.torch));
            let (control, cause) = match &e.control {
                Some(c) => ("game", c.cause.as_str()),
                None => ("host", ""),
            };
            extra.insert("control".into(), Value::from(control));
            extra.insert("control_cause".into(), Value::from(cause));
        }
        extra
    }

    pub(crate) fn world_state(&self) -> WorldState {
        WorldState {
            world: WORLD_NAME.to_string(),
            time_of_day_ms: self.time_of_day_ms,
            day_length_ms: DAY_LENGTH_MS,
            game_time_ms: self.game_time_ms,
            weather: self.weather.clone(),
            spawn: Some(self.spawn.clone()),
            worlds: WORLDS.iter().map(|w| (*w).to_string()).collect(),
            save_id: SAVE_ID.to_string(),
            save_name: SAVE_NAME.to_string(),
            extra: data([("blocks", Value::from(self.blocks.len()))]),
        }
    }

    pub(crate) fn push_event(
        &mut self,
        ty: &str,
        source: Option<&str>,
        target: Option<&str>,
        data: HashMap<String, Value>,
        payload: Option<event::Payload>,
    ) {
        let ev = Event {
            r#type: ty.to_string(),
            session: self.session.clone(),
            timestamp_ms: now_unix_ms(),
            source: source.map(|id| self.entity_ref(id)),
            target: target.map(|id| self.entity_ref(id)),
            data,
            payload,
        };
        self.events.push(ev);
    }

    pub(crate) fn new_entity_id(&mut self, prefix: &str) -> String {
        loop {
            self.next_entity += 1;
            let id = format!("{prefix}-{}", self.next_entity);
            if !self.entities.contains_key(&id) {
                return id;
            }
        }
    }

    /// Insere uma entidade nova, publica `entity.spawned` e devolve o estado.
    pub(crate) fn insert_entity(&mut self, e: Entity) -> EntityState {
        let state = self.state_of(&e, true);
        self.push_event(
            "entity.spawned",
            Some(&e.id),
            None,
            HashMap::new(),
            Some(event::Payload::Entity(state.clone())),
        );
        self.dirty.insert(e.id.clone());
        self.entities.insert(e.id.clone(), e);
        state
    }

    /// Remove uma entidade e publica `entity.removed`.
    pub(crate) fn remove_entity(&mut self, id: &str, reason: &str) -> Option<Entity> {
        let e = self.entities.remove(id)?;
        self.dirty.remove(id);
        self.removed.push(id.to_string());
        self.memory.remove(id);
        self.observer_params.remove(id);
        self.push_event(
            "entity.removed",
            Some(id),
            None,
            data([("reason", reason)]),
            None,
        );
        Some(e)
    }

    /// Tira a entidade do mapa, aplica `f` (que pode mexer no mundo) e devolve.
    pub(crate) fn with_entity<R>(
        &mut self,
        id: &str,
        f: impl FnOnce(&mut Self, &mut Entity) -> R,
    ) -> Option<R> {
        let mut e = self.entities.remove(id)?;
        let r = f(self, &mut e);
        self.dirty.insert(e.id.clone());
        self.entities.insert(e.id.clone(), e);
        Some(r)
    }

    pub(crate) fn emit_sound(
        &mut self,
        name: &str,
        pos: Vec3,
        volume: f32,
        source: Option<&str>,
        category: &str,
        text: Option<&str>,
    ) {
        let unix_ms = now_unix_ms();
        self.sounds.push_back(Sound {
            name: name.to_string(),
            pos: pos.clone(),
            volume,
            source: source.map(str::to_string),
            category: category.to_string(),
            game_ms: self.game_time_ms,
            unix_ms,
        });
        while self.sounds.len() > MAX_SOUNDS {
            self.sounds.pop_front();
        }
        let mut d = data([
            ("sound", Value::from(name)),
            ("position", Value::from(pos)),
            ("volume", Value::from(volume)),
            ("category", Value::from(category)),
        ]);
        if let Some(t) = text {
            d.insert("text".into(), Value::from(t));
        }
        self.push_event("sound.played", source, None, d, None);
    }

    /// Publica `companion.action_finished`.
    pub(crate) fn emit_action_finished(
        &mut self,
        companion_id: &str,
        action: &str,
        success: bool,
        reason: Option<&str>,
    ) {
        let mut d = data([
            ("action", Value::from(action)),
            ("success", Value::from(success)),
        ]);
        if let Some(r) = reason {
            d.insert("reason".into(), Value::from(r));
        }
        self.push_event(
            "companion.action_finished",
            Some(companion_id),
            None,
            d,
            None,
        );
    }

    /// Termina a ação `action` do companheiro, se for a atual.
    pub(crate) fn finish_action(
        &mut self,
        e: &mut Entity,
        action: &str,
        success: bool,
        reason: Option<&str>,
    ) {
        if e.kind == Kind::Companion && e.action.as_deref() == Some(action) {
            e.action = None;
            self.emit_action_finished(&e.id, action, success, reason);
        }
    }

    /// Interrompe a ação atual do companheiro (`success = false`). Protocolo 1.8: o
    /// `break_block` e o `walk` terminam com `reason = "interrupted"` (o motivo vai em `detail`) e
    /// os dados de sempre (bloco/posição; posição/pontos alcançados).
    pub(crate) fn interrupt_action(&mut self, e: &mut Entity, reason: &str) {
        if e.kind != Kind::Companion {
            return;
        }
        if let Some(prev) = e.action.take() {
            let d = match (&e.behavior, prev.as_str()) {
                (Behavior::BreakBlock(job), "break_block") => {
                    Some(job.finish_data(Some("interrupted")))
                }
                (Behavior::Walk(job), "walk") => Some(job.finish_data(&e.pos, Some("interrupted"))),
                // Protocolo 1.9: as ações longas terminam com `interrupted` e o alvo.
                (Behavior::Interact(job), "interact") => Some(job.finish_data("interrupted")),
                (Behavior::UseAbility(job), "use_ability") => Some(job.finish_data("interrupted")),
                _ => None,
            };
            if let Some(mut d) = d {
                d.insert("detail".into(), Value::from(reason));
                self.push_event("companion.action_finished", Some(&e.id), None, d, None);
                return;
            }
            self.emit_action_finished(&e.id, &prev, false, Some(reason));
        }
    }

    pub(crate) fn set_attack_target(&mut self, e: &mut Entity, target_id: &str) {
        let changed = e.target.as_deref() != Some(target_id);
        e.target = Some(target_id.to_string());
        e.behavior = Behavior::Attack {
            target_id: target_id.to_string(),
            cooldown_ms: 0,
        };
        if changed {
            self.push_event(
                "entity.target_changed",
                Some(&e.id),
                Some(target_id),
                HashMap::new(),
                None,
            );
        }
    }

    pub(crate) fn clear_target(&mut self, e: &mut Entity) {
        if e.target.take().is_some() {
            self.push_event(
                "entity.target_changed",
                Some(&e.id),
                None,
                HashMap::new(),
                None,
            );
        }
    }

    /// Aplica dano; devolve `true` se o alvo morreu.
    pub(crate) fn damage(
        &mut self,
        target_id: &str,
        amount: f64,
        attacker: Option<&str>,
        cause: &str,
    ) -> bool {
        let (died, is_player, pos) = {
            let Some(t) = self.entities.get_mut(target_id) else {
                return false;
            };
            if !t.alive {
                return false;
            }
            t.health = (t.health - amount).max(0.0);
            t.animation = Some(Animation {
                name: "hurt".to_string(),
                remaining_ms: Some(250),
            });
            (t.health <= 0.0, t.kind == Kind::Player, t.eye())
        };
        self.dirty.insert(target_id.to_string());
        self.push_event(
            "entity.damaged",
            Some(target_id),
            attacker,
            data([
                ("amount", Value::from(amount)),
                ("cause", Value::from(cause)),
            ]),
            None,
        );
        self.emit_sound(
            "mock:entity.hurt",
            pos,
            0.8,
            Some(target_id),
            if is_player { "player" } else { "neutral" },
            None,
        );
        if !died {
            return false;
        }
        self.push_event(
            "entity.died",
            Some(target_id),
            attacker,
            data([("cause", cause)]),
            None,
        );
        if is_player {
            // O jogador renasce no spawn.
            let spawn = self.spawn.clone();
            if let Some(p) = self.entities.get_mut(target_id) {
                p.health = p.max_health;
                p.pos = spawn;
                p.vy = 0.0;
                p.on_ground = true;
                p.movement = None;
            }
        } else {
            self.remove_entity(target_id, "died");
        }
        self.release_attackers(target_id);
        true
    }

    /// Quem atacava `target_id` (que morreu) volta ao comportamento ocioso.
    fn release_attackers(&mut self, target_id: &str) {
        let attackers: Vec<String> = self
            .entities
            .values()
            .filter(
                |e| matches!(&e.behavior, Behavior::Attack { target_id: t, .. } if t == target_id),
            )
            .map(|e| e.id.clone())
            .collect();
        for id in attackers {
            self.with_entity(&id, |w, e| {
                w.clear_target(e);
                e.behavior = e.idle_behavior.clone();
                w.finish_action(e, "attack", true, None);
            });
        }
    }

    /// O ponto está dentro de um bloco sólido (protocolo 1.8: inclui o chão implícito não
    /// cavado; ar, líquidos e plantas não colidem)?
    pub(crate) fn is_solid(&self, p: &Vec3) -> bool {
        self.solid_at(block_key(p))
    }

    /// O corpo (pés e cabeça) colide com algum bloco nesta posição?
    pub(crate) fn body_blocked(&self, pos: &Vec3, height: f64) -> bool {
        let feet = Vec3::new(pos.x, pos.y + 0.1, pos.z);
        let head = Vec3::new(pos.x, pos.y + (height - 0.1).max(0.1), pos.z);
        self.is_solid(&feet) || self.is_solid(&head)
    }

    /// Há bloco sólido entre `a` e `b` (amostragem a cada 0,25 m)?
    pub(crate) fn segment_blocked(&self, a: &Vec3, b: &Vec3) -> bool {
        let d = b.minus(a);
        let len = d.length();
        if len < 1e-6 {
            return false;
        }
        let steps = (len / 0.25).ceil().max(1.0) as usize;
        for i in 1..steps {
            let t = i as f64 / steps as f64;
            if self.is_solid(&a.plus(&d.scaled(t))) {
                return true;
            }
        }
        false
    }

    /// Ponto à frente do jogador.
    pub(crate) fn in_front_of_player(&self, distance: f64) -> Vec3 {
        match self.entities.get(PLAYER_ID) {
            Some(p) => {
                let dir = look_vector(p.yaw, 0.0);
                Vec3::new(
                    p.pos.x + dir.x * distance,
                    p.pos.y,
                    p.pos.z + dir.z * distance,
                )
            }
            None => self.spawn.clone(),
        }
    }

    // ------------------------------------------------------------------
    // Simulação
    // ------------------------------------------------------------------

    /// Avança a simulação `dt_ms` milissegundos.
    pub fn tick(&mut self, dt_ms: i64) {
        let dt = dt_ms.max(1);
        self.game_time_ms += dt;
        self.time_of_day_ms = (self.time_of_day_ms + dt).rem_euclid(DAY_LENGTH_MS);
        if let Some(rem) = self.weather_remaining_ms {
            let rem = rem - dt;
            if rem <= 0 {
                self.weather_remaining_ms = None;
                self.weather = "clear".to_string();
                self.world_dirty = true;
            } else {
                self.weather_remaining_ms = Some(rem);
            }
        }
        self.world_sync_ms += dt;
        if self.world_sync_ms >= WORLD_SYNC_MS {
            self.world_sync_ms = 0;
            self.world_dirty = true;
        }

        // Protocolo 1.7: o piloto automático mira e "aperta as teclas" antes de o jogador andar.
        self.tick_player_task(dt);

        let ids: Vec<String> = self.entities.keys().cloned().collect();
        for id in ids {
            self.tick_entity(&id, dt);
        }
        // Protocolo 1.9: o jogador cruzou x = 100 (location.changed).
        self.tick_location();
        self.tick_vr(dt);

        let cutoff = self.game_time_ms - SOUND_MEMORY_MS;
        while self.sounds.front().is_some_and(|s| s.game_ms < cutoff) {
            self.sounds.pop_front();
        }

        self.perception_timer_ms += dt;
        if self.perception_timer_ms >= PERCEPTION_INTERVAL_MS {
            self.perception_timer_ms = 0;
            self.update_perception_events();
        }
    }

    fn tick_entity(&mut self, id: &str, dt: i64) {
        let Some(mut e) = self.entities.remove(id) else {
            return;
        };
        let before = Signature::of(&e);

        let mut anim_finished = false;
        if let Some(anim) = e.animation.as_mut() {
            if let Some(rem) = anim.remaining_ms.as_mut() {
                *rem -= dt;
                anim_finished = *rem <= 0;
            }
        }
        if anim_finished {
            e.animation = None;
            if e.anim_action {
                e.anim_action = false;
                self.emit_action_finished(&e.id, "play_animation", true, None);
            }
        }
        // Protocolo 1.6: a face forçada pela ação `expression` expira.
        if e.kind == Kind::Companion {
            tick_face(&mut e, dt);
            // Protocolo 1.9: queda, regra de controle e magia.
            self.tick_rpg_companion(&mut e, dt);
        }

        match e.kind {
            Kind::Player => self.tick_player(&mut e, dt),
            Kind::Npc | Kind::Companion => self.tick_ai(&mut e, dt),
            Kind::Item => {}
        }
        self.tick_vertical(&mut e, dt);
        self.tick_ambient(&mut e, dt);

        if Signature::of(&e) != before || e.goals_changed {
            self.dirty.insert(e.id.clone());
        }
        self.entities.insert(e.id.clone(), e);
    }

    fn tick_player(&mut self, e: &mut Entity, dt: i64) {
        let Some(mut m) = e.movement.clone() else {
            e.vel = Vec3::new(0.0, e.vy, 0.0);
            return;
        };
        let speed = if m.sneak {
            SNEAK_SPEED
        } else if m.sprint {
            SPRINT_SPEED
        } else {
            WALK_SPEED
        };
        let yaw = f64::from(e.yaw).to_radians();
        let forward = Vec3::new(-yaw.sin(), 0.0, yaw.cos());
        let right = Vec3::new(-yaw.cos(), 0.0, -yaw.sin());
        let mut dir = forward
            .scaled(f64::from(m.forward))
            .plus(&right.scaled(f64::from(m.strafe)));
        let len = dir.length();
        if len > 1.0 {
            dir = dir.scaled(1.0 / len);
        }
        let dts = dt as f64 / 1000.0;
        let step = dir.scaled(speed * dts);
        let next = e.pos.plus(&step);
        let height = e.height();
        if !self.body_blocked(&next, height) {
            e.pos = next;
        }
        e.vel = Vec3::new(step.x / dts, e.vy, step.z / dts);
        e.pose = if m.sneak { "crouching" } else { "standing" }.to_string();

        e.step_accum += step.length();
        if e.step_accum >= 1.6 && e.on_ground {
            e.step_accum = 0.0;
            let volume = if m.sneak { 0.1 } else { 0.35 };
            let pos = e.pos.clone();
            self.emit_sound("mock:step", pos, volume, Some(&e.id), "player", None);
        }

        if let Some(rem) = m.remaining_ms.as_mut() {
            *rem -= dt;
            if *rem <= 0 {
                e.movement = None;
                e.vel = Vec3::new(0.0, e.vy, 0.0);
                e.pose = "standing".to_string();
                return;
            }
        }
        e.movement = Some(m);
    }

    fn tick_vertical(&self, e: &mut Entity, dt: i64) {
        if e.kind == Kind::Item {
            return;
        }
        let dts = dt as f64 / 1000.0;
        if !e.on_ground || e.vy > 0.0 {
            e.vy -= GRAVITY * dts;
            e.pos.y += e.vy * dts;
            if e.pos.y <= GROUND_Y {
                e.pos.y = GROUND_Y;
                e.vy = 0.0;
                e.on_ground = true;
            } else {
                e.on_ground = false;
            }
        }
        e.vel.y = e.vy;
    }

    fn tick_ambient(&mut self, e: &mut Entity, dt: i64) {
        let Some(ambient) = e.ambient else {
            return;
        };
        if !e.alive {
            return;
        }
        e.next_sound_ms -= dt;
        if e.next_sound_ms <= 0 {
            e.next_sound_ms = self.rng.range_i64(ambient.min_ms, ambient.max_ms);
            let pos = e.eye();
            self.emit_sound(
                ambient.name,
                pos,
                ambient.volume,
                Some(&e.id),
                ambient.category,
                None,
            );
        }
    }

    /// Anda em direção ao alvo (plano XZ). Devolve `true` ao chegar.
    pub(crate) fn step_towards(
        &self,
        e: &mut Entity,
        target: &Vec3,
        speed_mps: f64,
        stop: f64,
        dt: i64,
    ) -> bool {
        let delta = target.minus(&e.pos);
        let dist = delta.length_xz();
        let stop = stop.max(0.05);
        if dist <= stop + 1e-3 {
            e.vel = Vec3::new(0.0, e.vy, 0.0);
            return true;
        }
        let dts = dt as f64 / 1000.0;
        let step_len = (speed_mps * dts).min(dist - stop).max(0.0);
        let dir = Vec3::new(delta.x / dist, 0.0, delta.z / dist);
        let next = e.pos.plus(&dir.scaled(step_len));
        let height = e.height();
        let (yaw, _) = yaw_pitch_towards(&Vec3::ZERO, &dir);
        e.yaw = yaw;
        e.pitch = 0.0;
        if !self.body_blocked(&next, height) {
            e.pos = next;
        } else {
            // Desvio simples: tenta andar de lado.
            let side = Vec3::new(-dir.z, 0.0, dir.x);
            let alt = e.pos.plus(&side.scaled(step_len));
            if !self.body_blocked(&alt, height) {
                e.pos = alt;
            }
        }
        e.vel = Vec3::new(dir.x * speed_mps, e.vy, dir.z * speed_mps);
        false
    }

    fn player_snapshot(&self) -> Option<(Vec3, Vec3, bool)> {
        self.entities.get(PLAYER_ID).map(|p| {
            (
                p.pos.clone(),
                p.eye(),
                p.movement.as_ref().is_some_and(|m| m.sneak),
            )
        })
    }

    fn tick_ai(&mut self, e: &mut Entity, dt: i64) {
        let player = self.player_snapshot();

        // Hostis atacam o jogador por perto (se ele não estiver agachado).
        if e.hostile_to_player && matches!(e.behavior, Behavior::Idle | Behavior::Wander { .. }) {
            if let Some((ppos, _, sneaking)) = &player {
                if !sneaking && ppos.distance(&e.pos) <= AGGRO_RANGE_M {
                    self.set_attack_target(e, PLAYER_ID);
                }
            }
        }

        let behavior = e.behavior.clone();
        match behavior {
            Behavior::Idle => self.idle_look(e, player.as_ref()),
            Behavior::Wander { target, wait_ms } => match target {
                Some(t) => {
                    let speed = e.speed * 0.5;
                    let from = (e.pos.x, e.pos.z);
                    let arrived = self.step_towards(e, &t, speed, 0.3, dt);
                    // Parou numa parede: desiste, em vez de ficar encostado nela para sempre.
                    if arrived || (e.pos.x, e.pos.z) == from {
                        let wait_ms = self.rng.range_i64(2000, 6000);
                        e.behavior = Behavior::Wander {
                            target: None,
                            wait_ms,
                        };
                    }
                }
                None => {
                    let wait = wait_ms - dt;
                    if wait <= 0 {
                        let angle = self.rng.range_f64(0.0, TAU);
                        let radius = self.rng.range_f64(1.5, 6.0);
                        let t = Vec3::new(
                            e.home.x + radius * angle.cos(),
                            GROUND_Y,
                            e.home.z + radius * angle.sin(),
                        );
                        e.behavior = Behavior::Wander {
                            target: Some(t),
                            wait_ms: 0,
                        };
                    } else {
                        e.behavior = Behavior::Wander {
                            target: None,
                            wait_ms: wait,
                        };
                        self.idle_look(e, player.as_ref());
                    }
                }
            },
            Behavior::MoveTo {
                target,
                speed,
                stop,
            } => {
                let speed = e.speed * speed;
                if self.step_towards(e, &target, speed, stop, dt) {
                    e.behavior = e.idle_behavior.clone();
                    self.finish_action(e, "move_to", true, None);
                }
            }
            Behavior::Follow {
                target_id,
                min,
                max,
                speed,
            } => {
                let target = self
                    .entities
                    .get(&target_id)
                    .filter(|t| t.alive)
                    .map(|t| (t.pos.clone(), t.eye()));
                match target {
                    None => {
                        e.behavior = e.idle_behavior.clone();
                        self.finish_action(e, "follow", false, Some("o alvo sumiu"));
                    }
                    Some((tpos, teye)) => {
                        let d = e.pos.distance_xz(&tpos);
                        if d > min {
                            let mult = if d > max { speed * 1.6 } else { speed };
                            let speed = e.speed * mult;
                            self.step_towards(e, &tpos, speed, min, dt);
                        } else {
                            e.vel = Vec3::new(0.0, e.vy, 0.0);
                            e.face_towards(&teye);
                        }
                    }
                }
            }
            Behavior::Attack {
                target_id,
                cooldown_ms,
            } => {
                let target = self
                    .entities
                    .get(&target_id)
                    .filter(|t| t.alive)
                    .map(|t| (t.pos.clone(), t.center()));
                match target {
                    None => {
                        self.clear_target(e);
                        e.behavior = e.idle_behavior.clone();
                        self.finish_action(e, "attack", false, Some("o alvo sumiu"));
                    }
                    Some((tpos, tcenter)) => {
                        let d = e.pos.distance_xz(&tpos);
                        if e.hostile_to_player && target_id == PLAYER_ID && d > AGGRO_RANGE_M * 3.0
                        {
                            // Perdeu o jogador de vista.
                            self.clear_target(e);
                            e.behavior = e.idle_behavior.clone();
                        } else {
                            let mut cooldown = cooldown_ms - dt;
                            let mut died = false;
                            if d > 1.8 {
                                let speed = e.speed * 1.2;
                                self.step_towards(e, &tpos, speed, 1.5, dt);
                            } else {
                                e.vel = Vec3::new(0.0, e.vy, 0.0);
                                e.face_towards(&tcenter);
                                if cooldown <= 0 {
                                    cooldown = 1000;
                                    e.animation = Some(Animation {
                                        name: "attack".to_string(),
                                        remaining_ms: Some(300),
                                    });
                                    // Protocolo 1.4: o companheiro bate com a arma da mão
                                    // (nunca menos que os 3 de antes).
                                    let amount = e
                                        .gear
                                        .as_ref()
                                        .and_then(|g| g.main_hand.as_ref())
                                        .filter(|m| crate::gear::is_weapon(&m.id))
                                        .map_or(3.0, |m| {
                                            crate::gear::attack_damage(&m.id).max(3.0)
                                        });
                                    died =
                                        self.damage(&target_id, amount, Some(&e.id), "mob_attack");
                                }
                            }
                            if died {
                                self.clear_target(e);
                                e.behavior = e.idle_behavior.clone();
                                self.finish_action(e, "attack", true, None);
                            } else if let Behavior::Attack { cooldown_ms, .. } = &mut e.behavior {
                                *cooldown_ms = cooldown;
                            }
                        }
                    }
                }
            }
            Behavior::PickUp { item_id } => {
                let item_pos = self
                    .entities
                    .get(&item_id)
                    .filter(|t| t.kind == Kind::Item)
                    .map(|t| t.pos.clone());
                match item_pos {
                    None => {
                        e.behavior = e.idle_behavior.clone();
                        self.finish_action(e, "pick_up", false, Some("o item sumiu"));
                    }
                    Some(ipos) => {
                        let speed = e.speed;
                        if self.step_towards(e, &ipos, speed, 0.8, dt) {
                            self.pick_up_item(e, &item_id);
                        }
                    }
                }
            }
            Behavior::BreakBlock(job) => self.tick_break_block(e, *job, dt),
            Behavior::Walk(job) => self.tick_companion_walk(e, *job, dt),
            Behavior::Wait(job) => self.tick_wait(e, *job, dt),
            Behavior::Interact(job) => self.tick_interact(e, *job, dt),
            Behavior::UseAbility(job) => self.tick_use_ability(e, *job, dt),
            Behavior::Give {
                target_id,
                item,
                count,
            } => {
                let target_pos = self
                    .entities
                    .get(&target_id)
                    .filter(|t| t.alive)
                    .map(|t| t.pos.clone());
                match target_pos {
                    None => {
                        e.behavior = e.idle_behavior.clone();
                        self.finish_action(e, "give", false, Some("o alvo sumiu"));
                    }
                    Some(tpos) => {
                        let speed = e.speed;
                        if self.step_towards(e, &tpos, speed, 1.8, dt) {
                            // Protocolo 1.4: sai do equipamento/mochila do companheiro.
                            let given = match e.gear.as_mut() {
                                Some(gear) => gear.take(&item, count),
                                None => {
                                    let n = take_items(&mut e.inventory, &item, count);
                                    (n > 0).then(|| InvItem::from_id(&item, "", n))
                                }
                            };
                            let moved = given.as_ref().map_or(0, |g| g.count);
                            if let Some(given) = given {
                                if let Some(t) = self.entities.get_mut(&target_id) {
                                    // Outro companheiro guarda no equipamento; os demais recebem
                                    // a pilha solta. O jogador também no inventário de jogador
                                    // (protocolo 1.3, `Player.GetInventory`; com `drop` o jogo
                                    // solta no pé e ele pega andando — o mock entrega direto).
                                    let stored = t
                                        .gear
                                        .as_mut()
                                        .and_then(|g| g.store(given.clone()))
                                        .is_some();
                                    if !stored {
                                        add_items(&mut t.inventory, &given.id, given.count);
                                        if let Some(inv) = t.player_inventory.as_mut() {
                                            crate::player_tasks::add_item(inv, given.clone());
                                        }
                                    }
                                }
                                self.dirty.insert(target_id.clone());
                            }
                            e.animation = Some(Animation {
                                name: "give".to_string(),
                                remaining_ms: Some(300),
                            });
                            e.behavior = e.idle_behavior.clone();
                            if moved > 0 {
                                self.finish_action(e, "give", true, None);
                            } else {
                                self.finish_action(
                                    e,
                                    "give",
                                    false,
                                    Some("o item não está mais no inventário"),
                                );
                            }
                        }
                    }
                }
            }
        }

        self.update_goals(e, player.as_ref());
    }

    /// Fim do `pick_up`: o companheiro pega o item do chão e guarda com as regras do protocolo
    /// 1.4 (arma melhor na mão, armadura melhor no corpo, escudo na mão secundária vazia, resto na
    /// mochila). Sem espaço, o item fica no chão (`reason = "inventory_full"`). Item com
    /// `extra["thrown_by"]` (jogado por alguém) gera `companion.item_received` (`source =
    /// "thrown"`).
    fn pick_up_item(&mut self, e: &mut Entity, item_id: &str) {
        let Some((stack, thrown_by)) = self.entities.get(item_id).map(ground_item) else {
            e.behavior = e.idle_behavior.clone();
            self.finish_action(e, "pick_up", false, Some("o item sumiu"));
            return;
        };
        if e.gear.as_ref().is_some_and(|g| !g.fits(&stack)) {
            e.behavior = e.idle_behavior.clone();
            self.finish_action(e, "pick_up", false, Some("inventory_full"));
            return;
        }
        self.remove_entity(item_id, "picked_up");
        let stored = match e.gear.as_mut() {
            Some(gear) => gear.store(stack.clone()),
            None => {
                add_items(&mut e.inventory, &stack.id, stack.count);
                None
            }
        };
        if let (Some(from), Some(stored)) = (thrown_by, stored) {
            self.emit_item_received(&e.id, &from, &stack, "thrown", stored);
        }
        e.animation = Some(Animation {
            name: "pick_up".to_string(),
            remaining_ms: Some(300),
        });
        e.behavior = e.idle_behavior.clone();
        self.finish_action(e, "pick_up", true, None);
    }

    /// NPC parado com o goal `look_at_player` olha para o jogador próximo.
    fn idle_look(&self, e: &mut Entity, player: Option<&(Vec3, Vec3, bool)>) {
        if !e.goals.iter().any(|g| g.name == "look_at_player") {
            return;
        }
        if let Some((ppos, peye, _)) = player {
            if ppos.distance(&e.pos) <= LOOK_AT_PLAYER_RANGE_M {
                e.face_towards(peye);
            }
        }
    }

    /// Atualiza `running` dos goals e publica `entity.goal_changed`.
    fn update_goals(&mut self, e: &mut Entity, player: Option<&(Vec3, Vec3, bool)>) {
        let active = e.behavior.goal_name();
        if let Some(name) = active {
            if !e.goals.iter().any(|g| g.name == name) {
                e.goals.push(Goal {
                    name: name.to_string(),
                    priority: 0,
                    running: false,
                });
                e.goals_changed = true;
            }
        }
        let resting = matches!(
            e.behavior,
            Behavior::Idle | Behavior::Wander { target: None, .. }
        );
        let player_near =
            player.is_some_and(|(ppos, _, _)| ppos.distance(&e.pos) <= LOOK_AT_PLAYER_RANGE_M);
        let mut changes: Vec<(String, i32, bool)> = Vec::new();
        for g in &mut e.goals {
            let should = Some(g.name.as_str()) == active
                || (g.name == "look_at_player" && player_near && resting);
            if g.running != should {
                g.running = should;
                changes.push((g.name.clone(), g.priority, should));
            }
        }
        if changes.is_empty() {
            return;
        }
        e.goals_changed = true;
        for (goal, priority, running) in changes {
            self.push_event(
                "entity.goal_changed",
                Some(&e.id),
                None,
                data([
                    ("goal", Value::from(goal)),
                    ("running", Value::from(running)),
                    ("priority", Value::from(priority)),
                ]),
                None,
            );
        }
    }

    // ------------------------------------------------------------------
    // Snapshots
    // ------------------------------------------------------------------

    /// Monta o `TickSnapshot` do tick: só o que mudou, ou completo depois do início /
    /// de um `ResyncRequest`. `None` se não há nada a mandar.
    pub fn take_snapshot(&mut self) -> Option<TickSnapshot> {
        let full = std::mem::take(&mut self.force_full);
        let world_dirty = std::mem::take(&mut self.world_dirty);
        let dirty = std::mem::take(&mut self.dirty);
        let removed = std::mem::take(&mut self.removed);
        let events = std::mem::take(&mut self.events);

        let entities: Vec<EntityState> = if full {
            self.entities
                .values()
                .map(|e| self.state_of(e, true))
                .collect()
        } else {
            dirty
                .iter()
                .filter_map(|id| self.entities.get(id))
                .map(|e| self.state_of(e, e.goals_changed))
                .collect()
        };
        for e in self.entities.values_mut() {
            e.goals_changed = false;
        }
        let world = if full || world_dirty {
            Some(self.world_state())
        } else {
            None
        };
        let removed = if full { Vec::new() } else { removed };

        if !full
            && entities.is_empty()
            && removed.is_empty()
            && world.is_none()
            && events.is_empty()
        {
            return None;
        }
        self.seq += 1;
        Some(TickSnapshot {
            seq: self.seq,
            game_time_ms: self.game_time_ms,
            full,
            entities,
            removed,
            world,
            events,
            side: Side::Both as i32,
            ..Default::default()
        })
    }
}

/// Junta itens numa pilha existente ou cria uma nova.
pub(crate) fn add_items(inventory: &mut Vec<ItemStack>, item: &str, count: i32) {
    if count <= 0 {
        return;
    }
    match inventory.iter_mut().find(|s| s.item == item) {
        Some(stack) => stack.count += count,
        None => inventory.push(ItemStack {
            item: item.to_string(),
            count,
        }),
    }
}

/// Tira até `count` itens (0 = pilha inteira); devolve quantos saíram.
pub(crate) fn take_items(inventory: &mut Vec<ItemStack>, item: &str, count: i32) -> i32 {
    let Some(pos) = inventory.iter().position(|s| s.item == item) else {
        return 0;
    };
    let available = inventory[pos].count;
    let moved = if count <= 0 {
        available
    } else {
        count.min(available)
    };
    inventory[pos].count -= moved;
    if inventory[pos].count <= 0 {
        inventory.remove(pos);
    }
    moved
}
