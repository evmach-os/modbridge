//! Protocolo 1.7: piloto automático do protagonista no jogo simulado (CONTRACTS §20).
//!
//! Versão simples e determinística do contrato (o Minecraft faz o mesmo no mundo de verdade: o
//! servidor calcula e mexe no inventário, o cliente dirige o personagem com teclas e mira). Tudo
//! acontece na grade do mock (`MockWorld::blocks`; chão plano e implícito em y = 64):
//!
//! - **`path`** (na hora): A* na grade do chão (4 vizinhos) desviando dos blocos que barram o corpo
//!   (y = 64 e 65), depois "puxa o barbante" (segmentos retos livres, com folga de meio corpo). O
//!   alvo vale a até `arrive_m` (0 = a célula do alvo; se ela estiver ocupada, ao lado dele, a até
//!   [`PATH_DEFAULT_ARRIVE_M`]). Protocolo 1.8: `allow_dig`/`allow_build` são ignorados (cavar ou
//!   construir caminho é decisão do host): sem caminho a pé, `reachable = false`. Alvo alto
//!   (y ≥ 65,5) → `needs_build`, alvo abaixo do chão → `needs_dig` (os dois sem caminho).
//!   Resposta: `points` (lista de vec3, sem a posição atual), `reachable`, `length`,
//!   `needs_build`, `needs_dig` e, sem caminho, `reason` (`too_far` além de
//!   [`PATH_MAX_DISTANCE_M`], `no_path`, `needs_build`, `needs_dig`).
//! - **`walk`** (longa): a cada tick mira o próximo ponto (yaw) e "aperta para frente" (o mesmo
//!   movimento do `SetMovement`, com colisão); `player.task_progress` a cada ponto (`step =
//!   "ponto"`, `detail = "2/5"`); fim com `position`, `reached`, `points`, `distance`; falha
//!   `stuck` (sem avançar por [`WALK_STUCK_MS`]) ou `timeout`.
//! - **`mine_block`** (longa): o bloco precisa estar a até [`PLAYER_REACH_M`] dos olhos
//!   (`too_far`); pedra e minério pedem a picareta do nível certo (`tier_needed` do parceiro),
//!   escolhida na barra (ou trazida da mochila para a mão; falta → `missing_tool` + `needed`); leva
//!   `MINE_BREAK_MS`; o drop vai para o inventário com `collect` (ou cai no chão como item). Fim com
//!   `block`, `position`, `drop` (`"id x1"`), `collected`, `tool`.
//! - **`place`** (na hora): o item do inventário vai para a mão e vira bloco na grade (o
//!   `":item/"` do ID cai). Erros: sem o item → `NOT_FOUND`; ocupado, fora do alcance ou sem apoio
//!   → `INVALID_ARGUMENT`.
//! - **`eat`** (longa): a comida pedida (ou a que mais sacia) vai para a mão; em [`EAT_TIME_MS`]
//!   come 1. Fim com `item`, `food`, `nutrition`; falha `not_hungry` (fome cheia) ou `no_food`.
//! - **`collect`** (longa): anda até cada item do chão no raio (0 = [`COLLECT_DEFAULT_RADIUS_M`],
//!   máximo [`COLLECT_MAX_RADIUS_M`]), do mais perto ao mais longe, e pega (a até 1 m). Fim com
//!   `items` (lista `"id xN"`), `collected`; falha `nothing_found`, `unreachable` ou
//!   `inventory_full`.
//! - **`craft`** (na hora): as receitas do parceiro (tábuas, gravetos, mesa, picaretas de madeira e
//!   de pedra, tocha) no inventário do jogador; 3x3 exige mesa na grade a até 4,5 m. Resposta com
//!   `success`, `crafted` (`"id xN"`), `count`, `missing` (lista `"id xN"`, inclui a mesa) e
//!   `reason` (`missing_materials`, `unknown_recipe`, `inventory_full`).
//! - **`smelt`** (na hora): [`SMELT_RECIPES`] numa fornalha (`*:furnace` na grade a até 4,5 m) com
//!   combustível do inventário (carvão: 8 itens cada; tábua ou tronco: 1). Resposta como o `craft`
//!   mais `furnace` e `fuel_used`; `reason` também `no_furnace` e `no_fuel`.
//! - **`scan`**: aposentada no protocolo 1.8 (`UNSUPPORTED`; o host usa `World.GetBlocks`).
//! - **`activate`** (longa, protocolo 1.9): porta/baú/NPC a até [`PLAYER_REACH_M`] (sem andar;
//!   `too_far`), em ~300 ms; fim com `target`, `kind`, `state`. Detalhes no módulo `rpg`.
//! - **`stop`**: termina a ação longa em andamento (`reason = "stopped"`) e solta as teclas;
//!   resposta `stopped` = a ação parada (`""` se nenhuma).
//!
//! Uma ação longa nova substitui a atual, que termina com `reason = "interrupted"`.

use std::cmp::Reverse;
use std::collections::{BinaryHeap, HashMap};

use mb_core::events::{PLAYER_TASK_FINISHED, PLAYER_TASK_PROGRESS};
use mb_proto::data;
use mb_proto::v1::player_task_request::Action;
use mb_proto::v1::{
    CommandResult, CompanionCraft, PlayerCollect, PlayerEat, PlayerMineBlock, PlayerPath,
    PlayerPlace, PlayerSmelt, PlayerTaskRequest, PlayerWalk, ResultCode, Value, Vec3,
};

use crate::autonomy::{CRAFT_TABLE_RANGE_M, Ingredient, recipe_for, tier_needed};
use crate::commands::{fail, ok_reply};
use crate::gear::{
    MINE_BREAK_MS, block_center, block_drop, ground_item, is_pickaxe, item_matches, short_id,
};
use crate::world::{
    Entity, GROUND_Y, HOTBAR_SLOTS, InvItem, Kind, MAX_FOOD, MockWorld, Movement, PLAYER_ID,
    PlayerInventory, block_key, yaw_pitch_towards,
};

/// Alcance das mãos (olhos → centro do bloco), em metros.
pub const PLAYER_REACH_M: f64 = 4.5;
/// `arrive_m` do `path` quando o pedido não diz e a célula do alvo está ocupada (o alvo é um
/// bloco: chega ao lado dele). Com a célula livre, o caminho termina nela.
pub const PATH_DEFAULT_ARRIVE_M: f64 = 1.0;
/// Alvo mais longe que isso (no plano) não é calculado (`reason = "too_far"`).
pub const PATH_MAX_DISTANCE_M: f64 = 128.0;
/// `arrive_m` padrão do `walk` (último ponto).
pub const WALK_DEFAULT_ARRIVE_M: f64 = 0.5;
/// Sem chegar mais perto do próximo ponto por este tempo, o `walk` termina com `stuck`.
pub const WALK_STUCK_MS: i64 = 1500;
/// Prazo das ações longas do piloto automático (`timeout`).
pub const PLAYER_TASK_TIMEOUT_MS: i64 = 120_000;
/// Tempo para comer um item.
pub const EAT_TIME_MS: i64 = 1600;
/// Raio padrão do `collect`.
pub const COLLECT_DEFAULT_RADIUS_M: f64 = 8.0;
/// Maior raio do `collect`.
pub const COLLECT_MAX_RADIUS_M: f64 = 16.0;
/// Receitas da fornalha do mock (entrada → saída, nomes curtos).
pub const SMELT_RECIPES: &[(&str, &str)] = &[
    ("raw_iron", "iron_ingot"),
    ("raw_copper", "copper_ingot"),
    ("raw_gold", "gold_ingot"),
    ("cobblestone", "stone"),
    ("sand", "glass"),
    ("beef", "cooked_beef"),
    ("oak_log", "charcoal"),
];
/// Faces aceitas pelo `place` (vazio = a melhor).
pub const PLACE_FACES: &[&str] = &["up", "down", "north", "south", "east", "west"];

/// Folga para o ponto intermediário do `walk` contar como alcançado (menor que a folga de meio
/// corpo do `path`, para a curva não raspar nos cantos).
const WALK_WAYPOINT_M: f64 = 0.25;
/// Avanço mínimo (por tick) que zera a contagem de `stuck`.
const STALL_EPS_M: f64 = 0.05;
/// Distância para pegar um item do chão.
const PICKUP_RANGE_M: f64 = 1.0;
/// Itens que um carvão funde.
const COAL_SMELTS: i32 = 8;
/// Altura e meia largura do corpo do jogador.
const PLAYER_HEIGHT: f64 = 1.8;
const PLAYER_HALF_WIDTH: f64 = 0.3;
/// Folga da área de busca do A* em volta da origem e do alvo (blocos).
const PATH_MARGIN: i64 = 16;
/// Nós expandidos pelo A*, no máximo.
const PATH_MAX_NODES: usize = 60_000;
/// Custo do A* (×10) de um passo.
const STEP_COST: i64 = 10;
/// Vizinhos de um bloco (6 faces).
const NEIGHBORS: [(i64, i64, i64); 6] = [
    (1, 0, 0),
    (-1, 0, 0),
    (0, 1, 0),
    (0, -1, 0),
    (0, 0, 1),
    (0, 0, -1),
];

type Outcome = Result<CommandResult, CommandResult>;

// ----------------------------------------------------------------------
// Ações longas
// ----------------------------------------------------------------------

/// `walk` em andamento.
#[derive(Debug, Clone)]
pub(crate) struct WalkJob {
    points: Vec<Vec3>,
    next: usize,
    arrive_m: f64,
    sprint: bool,
    elapsed_ms: i64,
    stall_ms: i64,
    best: f64,
    walked: f64,
    last_pos: Option<Vec3>,
}

/// `mine_block` em andamento.
#[derive(Debug, Clone)]
pub(crate) struct MineBlockJob {
    key: (i64, i64, i64),
    block: String,
    collect: bool,
    started: bool,
    break_ms: i64,
    tool: String,
    needs_tool: bool,
}

/// `collect` em andamento.
#[derive(Debug, Clone)]
pub(crate) struct CollectJob {
    origin: Vec3,
    radius: f64,
    total: usize,
    picked: usize,
    current: Option<String>,
    skipped: Vec<String>,
    collected: Vec<(String, i32)>,
    elapsed_ms: i64,
    stall_ms: i64,
    best: f64,
}

/// `eat` em andamento.
#[derive(Debug, Clone)]
pub(crate) struct EatJob {
    item: String,
    started: bool,
    elapsed_ms: i64,
}

/// Ação longa do piloto automático (uma por vez, como as teclas de um jogador).
#[derive(Debug, Clone)]
pub(crate) enum PlayerJob {
    Walk(WalkJob),
    MineBlock(MineBlockJob),
    Collect(CollectJob),
    Eat(EatJob),
    /// Protocolo 1.9.
    Activate(crate::rpg::ActivateJob),
}

impl PlayerJob {
    /// Nome da ação (`action` dos eventos).
    pub(crate) fn action(&self) -> &'static str {
        match self {
            PlayerJob::Walk(_) => "walk",
            PlayerJob::MineBlock(_) => "mine_block",
            PlayerJob::Collect(_) => "collect",
            PlayerJob::Eat(_) => "eat",
            PlayerJob::Activate(_) => "activate",
        }
    }
}

/// Fim de uma ação longa.
struct Finish {
    success: bool,
    reason: Option<&'static str>,
    data: HashMap<String, Value>,
}

impl Finish {
    fn ok(data: HashMap<String, Value>) -> Self {
        Finish {
            success: true,
            reason: None,
            data,
        }
    }

    fn fail(reason: &'static str, data: HashMap<String, Value>) -> Self {
        Finish {
            success: false,
            reason: Some(reason),
            data,
        }
    }
}

// ----------------------------------------------------------------------
// Ajudantes (itens e inventário do jogador)
// ----------------------------------------------------------------------

fn invalid(message: impl Into<String>) -> CommandResult {
    fail(ResultCode::InvalidArgument, message)
}

fn not_found(message: impl Into<String>) -> CommandResult {
    fail(ResultCode::NotFound, message)
}

fn finite(v: &Vec3, what: &str) -> Result<(), CommandResult> {
    if v.is_finite() {
        Ok(())
    } else {
        Err(invalid(format!("{what} com valores não finitos")))
    }
}

fn non_negative(v: f64, what: &str) -> Result<(), CommandResult> {
    if v.is_finite() && v >= 0.0 {
        Ok(())
    } else {
        Err(invalid(format!("{what} deve ser um número finito >= 0")))
    }
}

/// Canto (mínimo) do bloco, como as posições de bloco do protocolo.
fn corner((x, y, z): (i64, i64, i64)) -> Vec3 {
    Vec3::new(x as f64, y as f64, z as f64)
}

fn stack_text(id: &str, n: i32) -> String {
    format!("{id} x{n}")
}

fn vec_list(points: &[Vec3]) -> Value {
    Value::from(
        points
            .iter()
            .cloned()
            .map(Value::from)
            .collect::<Vec<Value>>(),
    )
}

/// Nutrição e saturação do item, se for comida (itens do chão sem tabela: 4 e 2,4).
fn food_of(item: &InvItem) -> Option<(i32, f64)> {
    item.food.or_else(|| item.is("food").then_some((4, 2.4)))
}

/// Nível da picareta: madeira e ouro 0, pedra 1, ferro 2, diamante 3, netherite 4.
fn pickaxe_tier(id: &str) -> Option<i32> {
    if !is_pickaxe(id) {
        return None;
    }
    Some(match short_id(id).split('_').next().unwrap_or("") {
        "stone" => 1,
        "iron" => 2,
        "diamond" => 3,
        "netherite" => 4,
        _ => 0,
    })
}

/// Picareta que falta para o nível (`needed`).
fn needed_pickaxe(tier: i32) -> &'static str {
    match tier {
        t if t >= 2 => "iron_pickaxe",
        1 => "stone_pickaxe",
        _ => "wooden_pickaxe",
    }
}

/// Itens das mãos, da barra e da mochila que satisfazem `f` (total).
pub(crate) fn count_where(inv: &PlayerInventory, f: impl Fn(&InvItem) -> bool) -> i32 {
    inv.slots
        .iter()
        .chain(std::iter::once(&inv.off_hand))
        .flatten()
        .filter(|&i| f(i))
        .map(|i| i.count)
        .sum()
}

/// Tira até `n` unidades que satisfazem `f` (mochila primeiro, depois a barra e a mão secundária).
/// Devolve quantas saíram.
pub(crate) fn take_where(inv: &mut PlayerInventory, f: impl Fn(&InvItem) -> bool, n: i32) -> i32 {
    let mut taken = 0;
    let order: Vec<usize> = (HOTBAR_SLOTS..inv.slots.len())
        .chain(0..HOTBAR_SLOTS)
        .collect();
    for i in order {
        if taken >= n {
            break;
        }
        let slot = &mut inv.slots[i];
        if let Some(item) = slot.as_mut().filter(|it| f(&**it)) {
            let k = item.count.min(n - taken);
            item.count -= k;
            taken += k;
            if item.count <= 0 {
                *slot = None;
            }
        }
    }
    if taken < n {
        if let Some(item) = inv.off_hand.as_mut().filter(|it| f(&**it)) {
            let k = item.count.min(n - taken);
            item.count -= k;
            taken += k;
            if item.count <= 0 {
                inv.off_hand = None;
            }
        }
    }
    taken
}

/// Quantas unidades do item ainda cabem (pilhas iguais com espaço + slots vazios).
fn room_for(inv: &PlayerInventory, item: &InvItem) -> i32 {
    let max = item.max_count.max(1);
    inv.slots
        .iter()
        .map(|s| match s {
            None => max,
            Some(i) if i.id == item.id => (i.max_count.max(1) - i.count).max(0),
            Some(_) => 0,
        })
        .sum()
}

/// Guarda o item inteiro (completa pilhas iguais, depois slots vazios, barra primeiro). `false` =
/// não coube (nada muda).
pub(crate) fn add_item(inv: &mut PlayerInventory, mut item: InvItem) -> bool {
    if item.count <= 0 || room_for(inv, &item) < item.count {
        return false;
    }
    for slot in inv.slots.iter_mut().flatten() {
        if slot.id == item.id && slot.count < slot.max_count {
            let k = (slot.max_count - slot.count).min(item.count);
            slot.count += k;
            item.count -= k;
            if item.count == 0 {
                return true;
            }
        }
    }
    let max = item.max_count.max(1);
    for slot in inv.slots.iter_mut() {
        if slot.is_none() {
            let k = max.min(item.count);
            let mut stack = item.clone();
            stack.count = k;
            *slot = Some(stack);
            item.count -= k;
            if item.count == 0 {
                return true;
            }
        }
    }
    true
}

/// Slot (0-35) do primeiro item que satisfaz `f`: barra primeiro, depois a mochila.
fn find_slot(inv: &PlayerInventory, f: impl Fn(&InvItem) -> bool) -> Option<usize> {
    inv.slots
        .iter()
        .position(|s| s.as_ref().is_some_and(|i| f(i)))
}

/// Põe o item do slot na mão: na barra, seleciona; na mochila, troca com o slot selecionado.
fn bring_to_hand(inv: &mut PlayerInventory, slot: usize) {
    if slot < HOTBAR_SLOTS {
        inv.selected = slot;
    } else if slot < inv.slots.len() {
        let selected = inv.selected;
        inv.slots.swap(selected, slot);
    }
}

/// Melhor picareta de nível >= `tier` (slot).
fn best_pickaxe_slot(inv: &PlayerInventory, tier: i32) -> Option<usize> {
    inv.slots
        .iter()
        .enumerate()
        .filter_map(|(i, s)| {
            let t = s.as_ref().and_then(|it| pickaxe_tier(&it.id))?;
            (t >= tier).then_some((t, i))
        })
        .min_by_key(|(t, i)| (Reverse(*t), *i))
        .map(|(_, i)| i)
}

/// Gasta 1 de durabilidade do item da mão principal (quebra ao zerar).
fn wear_main_hand(inv: &mut PlayerInventory) {
    let selected = inv.selected;
    let slot = &mut inv.slots[selected];
    if let Some(item) = slot.as_mut().filter(|i| i.max_durability > 0) {
        item.durability -= 1;
        if item.durability <= 0 {
            *slot = None;
        }
    }
}

fn add_count(list: &mut Vec<(String, i32)>, id: &str, n: i32) {
    match list.iter_mut().find(|(i, _)| i == id) {
        Some(entry) => entry.1 += n,
        None => list.push((id.to_string(), n)),
    }
}

/// Receita da fornalha pelo nome da entrada ou da saída: `(entrada, saída)`.
fn smelt_recipe(item: &str) -> Option<(&'static str, &'static str)> {
    let s = short_id(item.trim()).to_ascii_lowercase();
    SMELT_RECIPES
        .iter()
        .copied()
        .find(|(input, output)| *input == s || *output == s)
}

fn walk_data(job: &WalkJob, pos: &Vec3) -> HashMap<String, Value> {
    data([
        ("position", Value::from(pos.clone())),
        ("reached", Value::from(job.next)),
        ("points", Value::from(job.points.len())),
        ("distance", Value::from(job.walked)),
    ])
}

fn mine_data(job: &MineBlockJob) -> HashMap<String, Value> {
    data([
        ("block", Value::from(job.block.as_str())),
        ("position", Value::from(corner(job.key))),
    ])
}

fn collect_data(job: &CollectJob) -> HashMap<String, Value> {
    let items: Vec<String> = job
        .collected
        .iter()
        .map(|(id, n)| stack_text(id, *n))
        .collect();
    data([
        ("items", Value::from(items)),
        ("collected", Value::from(job.picked)),
        ("found", Value::from(job.total)),
    ])
}

fn eat_data(job: &EatJob, food: Option<f64>) -> HashMap<String, Value> {
    let mut d = data([("item", Value::from(job.item.as_str()))]);
    if let Some(f) = food {
        d.insert("food".into(), Value::from(f));
    }
    d
}

// ----------------------------------------------------------------------
// Comandos e tick
// ----------------------------------------------------------------------

impl MockWorld {
    /// `Player.Task` (protocolo 1.7). `Err` = pedido recusado (código de erro).
    pub(crate) fn cmd_player_task(&mut self, r: PlayerTaskRequest) -> Outcome {
        let Some(action) = r.action else {
            return Err(invalid(
                "Task exige uma ação (path, walk, mine_block, place, eat, collect, craft, smelt, activate, stop)",
            ));
        };
        if !self.entities.contains_key(PLAYER_ID) {
            return Err(not_found(format!("jogador não encontrado: {PLAYER_ID}")));
        }
        match action {
            Action::Path(p) => self.pt_path(&p),
            Action::Walk(w) => self.pt_walk(w),
            Action::MineBlock(m) => self.pt_mine_block(&m),
            Action::Place(p) => self.pt_place(&p),
            Action::Eat(e) => self.pt_eat(&e),
            Action::Collect(c) => self.pt_collect(&c),
            Action::Craft(c) => self.pt_craft(&c),
            Action::Smelt(s) => self.pt_smelt(&s),
            // Protocolo 1.8: aposentada (o core já responde UNIMPLEMENTED; aqui, por garantia).
            Action::Scan(_) => Err(fail(
                ResultCode::Unsupported,
                "ação aposentada no protocolo 1.8: use World.GetBlocks",
            )),
            Action::Stop(_) => Ok(self.pt_stop()),
            // Protocolo 1.9 (módulo `rpg`).
            Action::Activate(a) => {
                let job = self.activate_job(&a)?;
                let d = crate::rpg::activate_data(&job);
                self.pt_start(PlayerJob::Activate(job));
                let mut d = d;
                d.insert("action".into(), Value::from("activate"));
                d.insert("accepted".into(), Value::from(true));
                Ok(ok_reply("ativando", d, None))
            }
        }
    }

    /// Um tick da ação longa em andamento (chamado antes de as entidades andarem).
    pub(crate) fn tick_player_task(&mut self, dt: i64) {
        let Some(mut job) = self.player_task.take() else {
            return;
        };
        let action = job.action();
        let outcome = match &mut job {
            PlayerJob::Walk(j) => self.pt_tick_walk(j, dt),
            PlayerJob::MineBlock(j) => self.pt_tick_mine(j, dt),
            PlayerJob::Collect(j) => self.pt_tick_collect(j, dt),
            PlayerJob::Eat(j) => self.pt_tick_eat(j, dt),
            PlayerJob::Activate(j) => self.tick_activate(j, dt).map(|r| match r {
                Ok(d) => Finish::ok(d),
                Err((reason, d)) => Finish::fail(reason, d),
            }),
        };
        match outcome {
            Some(finish) => self.pt_finish(action, finish),
            None => self.player_task = Some(job),
        }
    }

    // ---- jogador, teclas e eventos ----------------------------------------------------------

    fn pt_player_pos(&self) -> Option<Vec3> {
        self.entities.get(PLAYER_ID).map(|p| p.pos.clone())
    }

    fn pt_inventory(&self) -> Option<&PlayerInventory> {
        self.entities
            .get(PLAYER_ID)
            .and_then(|p| p.player_inventory.as_ref())
    }

    fn pt_inventory_mut(&mut self) -> Option<&mut PlayerInventory> {
        self.dirty.insert(PLAYER_ID.to_string());
        self.entities
            .get_mut(PLAYER_ID)
            .and_then(|p| p.player_inventory.as_mut())
    }

    /// Mira o ponto (só o yaw) e "aperta para frente" (o tick do jogador anda com colisão).
    fn pt_drive(&mut self, target: &Vec3, sprint: bool) {
        if let Some(p) = self.entities.get_mut(PLAYER_ID) {
            let (yaw, _) = yaw_pitch_towards(&p.pos, &Vec3::new(target.x, p.pos.y, target.z));
            p.yaw = yaw;
            p.pitch = 0.0;
            p.movement = Some(Movement {
                forward: 1.0,
                strafe: 0.0,
                sprint,
                sneak: false,
                remaining_ms: None,
            });
        }
    }

    /// Solta as teclas.
    fn pt_release(&mut self) {
        if let Some(p) = self.entities.get_mut(PLAYER_ID) {
            p.movement = None;
            p.vel = Vec3::new(0.0, p.vy, 0.0);
            p.pose = "standing".to_string();
        }
        self.dirty.insert(PLAYER_ID.to_string());
    }

    fn pt_progress(
        &mut self,
        action: &str,
        step: &str,
        detail: impl Into<String>,
        progress: Option<f64>,
    ) {
        let mut d = data([
            ("action", Value::from(action)),
            ("step", Value::from(step)),
            ("detail", Value::from(detail.into())),
        ]);
        if let Some(p) = progress {
            d.insert("progress".into(), Value::from(p.clamp(0.0, 1.0)));
        }
        self.push_event(PLAYER_TASK_PROGRESS, Some(PLAYER_ID), None, d, None);
    }

    /// Solta as teclas e publica `player.task_finished`.
    fn pt_finish(&mut self, action: &str, finish: Finish) {
        self.pt_release();
        let mut d = finish.data;
        d.insert("action".into(), Value::from(action));
        d.insert("success".into(), Value::from(finish.success));
        if let Some(reason) = finish.reason {
            d.insert("reason".into(), Value::from(reason));
        }
        self.push_event(PLAYER_TASK_FINISHED, Some(PLAYER_ID), None, d, None);
    }

    /// Dados de uma ação interrompida (o que ela já tinha feito).
    fn pt_job_data(&self, job: &PlayerJob) -> HashMap<String, Value> {
        match job {
            PlayerJob::Walk(j) => walk_data(j, &self.pt_player_pos().unwrap_or(Vec3::ZERO)),
            PlayerJob::MineBlock(j) => mine_data(j),
            PlayerJob::Collect(j) => collect_data(j),
            PlayerJob::Eat(j) => eat_data(j, self.pt_inventory().map(|i| i.food)),
            PlayerJob::Activate(j) => crate::rpg::activate_data(j),
        }
    }

    /// Começa uma ação longa; a anterior termina com `interrupted`.
    fn pt_start(&mut self, job: PlayerJob) {
        if let Some(old) = self.player_task.take() {
            let d = self.pt_job_data(&old);
            self.pt_finish(old.action(), Finish::fail("interrupted", d));
        }
        self.player_task = Some(job);
    }

    pub(crate) fn pt_drop_item(&mut self, id: &str, count: i32, at: &Vec3) -> String {
        let entity_id = self.new_entity_id("mock-item");
        let item = InvItem::from_id(id, "", count);
        let mut e = Entity::new(
            &entity_id,
            Kind::Item,
            id,
            &item.name,
            Vec3::new(at.x, GROUND_Y, at.z),
        );
        e.tags = vec!["item".into()];
        e.health = 1.0;
        e.max_health = 1.0;
        if count > 1 {
            e.extra.insert("count".into(), Value::from(count));
        }
        self.insert_entity(e);
        entity_id
    }

    /// O bloco de nome curto `short` mais perto de `pos`, a até [`CRAFT_TABLE_RANGE_M`].
    fn pt_block_near(&self, pos: &Vec3, short: &str) -> Option<(i64, i64, i64)> {
        self.blocks
            .iter()
            .filter(|(_, id)| short_id(id) == short)
            .map(|(k, _)| (block_center(*k).distance(pos), *k))
            .filter(|(d, _)| *d <= CRAFT_TABLE_RANGE_M)
            .min_by(|a, b| a.0.total_cmp(&b.0).then(a.1.cmp(&b.1)))
            .map(|(_, k)| k)
    }

    // ---- path ---------------------------------------------------------------------------------

    /// A célula do chão (x, z) deixa o corpo passar?
    fn pt_walkable(&self, (x, z): (i64, i64)) -> bool {
        !self.body_blocked(
            &Vec3::new(x as f64 + 0.5, GROUND_Y, z as f64 + 0.5),
            PLAYER_HEIGHT,
        )
    }

    /// Dá para andar em linha reta de `a` até `b` (com meia largura de folga dos dois lados)?
    fn pt_clear_line(&self, a: &Vec3, b: &Vec3) -> bool {
        let d = Vec3::new(b.x - a.x, 0.0, b.z - a.z);
        let len = d.length_xz();
        if len < 1e-6 {
            return true;
        }
        let perp = Vec3::new(-d.z / len, 0.0, d.x / len);
        let steps = (len / 0.2).ceil().max(1.0) as usize;
        for i in 0..=steps {
            let t = i as f64 / steps as f64;
            let p = Vec3::new(a.x + d.x * t, GROUND_Y, a.z + d.z * t);
            for off in [0.0, PLAYER_HALF_WIDTH, -PLAYER_HALF_WIDTH] {
                if self.body_blocked(&p.plus(&perp.scaled(off)), PLAYER_HEIGHT) {
                    return false;
                }
            }
        }
        true
    }

    /// A* na grade do chão de `start` até uma célula a até `arrive` do alvo (no plano).
    fn pt_find_path(
        &self,
        start: (i64, i64),
        target: &Vec3,
        arrive: f64,
    ) -> Option<Vec<(i64, i64)>> {
        let center = |(x, z): (i64, i64)| Vec3::new(x as f64 + 0.5, GROUND_Y, z as f64 + 0.5);
        let goal = |c: (i64, i64)| center(c).distance_xz(target) <= arrive + 1e-9;
        let heuristic = |c: (i64, i64)| {
            let p = center(c);
            (((p.x - target.x).abs() + (p.z - target.z).abs()) * STEP_COST as f64) as i64
        };
        let (tx, tz) = (target.x.floor() as i64, target.z.floor() as i64);
        let (min_x, max_x) = (start.0.min(tx) - PATH_MARGIN, start.0.max(tx) + PATH_MARGIN);
        let (min_z, max_z) = (start.1.min(tz) - PATH_MARGIN, start.1.max(tz) + PATH_MARGIN);

        let mut open: BinaryHeap<Reverse<(i64, i64, i64, i64)>> = BinaryHeap::new();
        let mut g_score: HashMap<(i64, i64), i64> = HashMap::new();
        let mut came_from: HashMap<(i64, i64), (i64, i64)> = HashMap::new();
        g_score.insert(start, 0);
        open.push(Reverse((heuristic(start), 0, start.0, start.1)));
        let mut expanded = 0usize;
        while let Some(Reverse((_, g, x, z))) = open.pop() {
            let cell = (x, z);
            if g > g_score.get(&cell).copied().unwrap_or(i64::MAX) {
                continue;
            }
            if goal(cell) {
                let mut path = vec![cell];
                let mut cur = cell;
                while let Some(prev) = came_from.get(&cur) {
                    path.push(*prev);
                    cur = *prev;
                }
                path.reverse();
                return Some(path);
            }
            expanded += 1;
            if expanded > PATH_MAX_NODES {
                return None;
            }
            for (dx, dz) in [(1, 0), (-1, 0), (0, 1), (0, -1)] {
                let n = (x + dx, z + dz);
                if n.0 < min_x || n.0 > max_x || n.1 < min_z || n.1 > max_z {
                    continue;
                }
                if !self.pt_walkable(n) {
                    continue;
                }
                let ng = g + STEP_COST;
                if ng < g_score.get(&n).copied().unwrap_or(i64::MAX) {
                    g_score.insert(n, ng);
                    came_from.insert(n, cell);
                    open.push(Reverse((ng + heuristic(n), ng, n.0, n.1)));
                }
            }
        }
        None
    }

    /// Células → pontos: centros das células, só onde a linha reta deixa de ser livre (sem a
    /// posição atual; ao menos o último ponto).
    fn pt_simplify(&self, from: &Vec3, cells: &[(i64, i64)]) -> Vec<Vec3> {
        let centers: Vec<Vec3> = cells
            .iter()
            .map(|&(x, z)| Vec3::new(x as f64 + 0.5, GROUND_Y, z as f64 + 0.5))
            .collect();
        let n = centers.len();
        if n <= 1 {
            return centers;
        }
        let mut out = Vec::new();
        let mut cur = Vec3::new(from.x, GROUND_Y, from.z);
        let mut i = 0usize;
        while i + 1 < n {
            let mut j = n - 1;
            while j > i + 1 && !self.pt_clear_line(&cur, &centers[j]) {
                j -= 1;
            }
            out.push(centers[j].clone());
            cur = centers[j].clone();
            i = j;
        }
        out
    }

    fn pt_path(&mut self, r: &PlayerPath) -> Outcome {
        let target = r
            .target
            .clone()
            .ok_or_else(|| invalid("path exige `target`"))?;
        finite(&target, "path: `target`")?;
        non_negative(r.arrive_m, "path: `arrive_m`")?;
        let from = self
            .pt_player_pos()
            .ok_or_else(|| not_found("jogador não encontrado"))?;
        let mut d = data([("target", Value::from(target.clone()))]);
        let unreachable = |mut d: HashMap<String, Value>, reason: &str| {
            d.insert("points".into(), vec_list(&[]));
            d.insert("reachable".into(), Value::from(false));
            d.insert("length".into(), Value::from(0.0));
            d.insert("needs_build".into(), Value::from(false));
            d.insert("needs_dig".into(), Value::from(false));
            d.insert("reason".into(), Value::from(reason));
            ok_reply("sem caminho", d, None)
        };
        if from.distance_xz(&target) > PATH_MAX_DISTANCE_M {
            return Ok(unreachable(d, "too_far"));
        }
        let target_cell = (target.x.floor() as i64, target.z.floor() as i64);
        let arrive = if r.arrive_m > 0.0 {
            r.arrive_m.max(0.5)
        } else if self.pt_walkable(target_cell) {
            0.5
        } else {
            PATH_DEFAULT_ARRIVE_M
        };
        let start = (from.x.floor() as i64, from.z.floor() as i64);
        // Protocolo 1.8: allow_dig/allow_build são ignorados (sem caminho a pé → reachable = false).
        let Some(cells) = self.pt_find_path(start, &target, arrive) else {
            return Ok(unreachable(d, "no_path"));
        };
        let points = self.pt_simplify(&from, &cells);
        let mut length = 0.0;
        let mut prev = from.clone();
        for p in &points {
            length += prev.distance_xz(p);
            prev = p.clone();
        }
        // Alvo alto (torre) ou abaixo do chão (poço): o jogo não constrói nem cava caminho.
        let needs_build = target.y >= GROUND_Y + 1.5;
        let needs_dig = target.y < GROUND_Y - 0.5;
        let reachable = !needs_build && !needs_dig;
        d.insert("points".into(), vec_list(&points));
        d.insert("reachable".into(), Value::from(reachable));
        d.insert("length".into(), Value::from(length));
        d.insert("needs_build".into(), Value::from(needs_build));
        d.insert("needs_dig".into(), Value::from(needs_dig));
        if !reachable {
            let reason = if needs_build {
                "needs_build"
            } else {
                "needs_dig"
            };
            d.insert("reason".into(), Value::from(reason));
        }
        let message = format!("caminho com {} ponto(s), {length:.1} m", points.len());
        Ok(ok_reply(message, d, None))
    }

    // ---- walk ---------------------------------------------------------------------------------

    fn pt_walk(&mut self, r: PlayerWalk) -> Outcome {
        if r.points.is_empty() {
            return Err(invalid("walk exige ao menos um ponto em `points`"));
        }
        for p in &r.points {
            finite(p, "walk: `points`")?;
        }
        non_negative(r.arrive_m, "walk: `arrive_m`")?;
        let n = r.points.len();
        let job = WalkJob {
            points: r.points,
            next: 0,
            arrive_m: if r.arrive_m > 0.0 {
                r.arrive_m
            } else {
                WALK_DEFAULT_ARRIVE_M
            },
            sprint: r.sprint,
            elapsed_ms: 0,
            stall_ms: 0,
            best: f64::MAX,
            walked: 0.0,
            last_pos: None,
        };
        self.pt_start(PlayerJob::Walk(job));
        Ok(ok_reply(
            "andando",
            data([
                ("action", Value::from("walk")),
                ("accepted", Value::from(true)),
                ("points", Value::from(n)),
            ]),
            None,
        ))
    }

    fn pt_tick_walk(&mut self, job: &mut WalkJob, dt: i64) -> Option<Finish> {
        let Some(pos) = self.pt_player_pos() else {
            return Some(Finish::fail("no_player", HashMap::new()));
        };
        if let Some(last) = &job.last_pos {
            job.walked += pos.distance_xz(last);
        }
        job.last_pos = Some(pos.clone());
        job.elapsed_ms += dt;
        let total = job.points.len();
        while job.next < total {
            let last = job.next + 1 == total;
            let radius = if last { job.arrive_m } else { WALK_WAYPOINT_M };
            if pos.distance_xz(&job.points[job.next]) > radius {
                break;
            }
            job.next += 1;
            job.best = f64::MAX;
            job.stall_ms = 0;
            let reached = job.next;
            self.pt_progress(
                "walk",
                "ponto",
                format!("{reached}/{total}"),
                Some(reached as f64 / total as f64),
            );
        }
        if job.next >= total {
            return Some(Finish::ok(walk_data(job, &pos)));
        }
        if job.elapsed_ms > PLAYER_TASK_TIMEOUT_MS {
            return Some(Finish::fail("timeout", walk_data(job, &pos)));
        }
        let target = job.points[job.next].clone();
        let d = pos.distance_xz(&target);
        if d < job.best - STALL_EPS_M {
            job.best = d;
            job.stall_ms = 0;
        } else {
            job.stall_ms += dt;
            if job.stall_ms >= WALK_STUCK_MS {
                return Some(Finish::fail("stuck", walk_data(job, &pos)));
            }
        }
        self.pt_drive(&target, job.sprint);
        None
    }

    // ---- mine_block ---------------------------------------------------------------------------

    fn pt_mine_block(&mut self, r: &PlayerMineBlock) -> Outcome {
        let p = r
            .position
            .as_ref()
            .ok_or_else(|| invalid("mine_block exige `position`"))?;
        finite(p, "mine_block: `position`")?;
        let key = block_key(p);
        let block = self.block_at(key).ok_or_else(|| {
            not_found(format!("não há bloco em ({}, {}, {})", key.0, key.1, key.2))
        })?;
        let job = MineBlockJob {
            key,
            block: block.clone(),
            collect: r.collect,
            started: false,
            break_ms: 0,
            tool: String::new(),
            needs_tool: false,
        };
        self.pt_start(PlayerJob::MineBlock(job));
        Ok(ok_reply(
            "minerando",
            data([
                ("action", Value::from("mine_block")),
                ("accepted", Value::from(true)),
                ("block", Value::from(block)),
                ("position", Value::from(corner(key))),
            ]),
            None,
        ))
    }

    fn pt_tick_mine(&mut self, job: &mut MineBlockJob, dt: i64) -> Option<Finish> {
        let Some(block) = self.block_at(job.key) else {
            return Some(Finish::fail("no_block", mine_data(job)));
        };
        job.block = block.clone();
        let center = block_center(job.key);
        let Some(eye) = self.entities.get(PLAYER_ID).map(Entity::eye) else {
            return Some(Finish::fail("no_player", mine_data(job)));
        };
        if eye.distance(&center) > PLAYER_REACH_M {
            return Some(Finish::fail("too_far", mine_data(job)));
        }
        if !job.started {
            if let Some(tier) = tier_needed(&block) {
                let tool = self.pt_inventory_mut().and_then(|inv| {
                    let slot = best_pickaxe_slot(inv, tier)?;
                    bring_to_hand(inv, slot);
                    inv.hand(false).map(|i| i.id.clone())
                });
                match tool {
                    Some(tool) => {
                        job.tool = tool;
                        job.needs_tool = true;
                    }
                    None => {
                        let mut d = mine_data(job);
                        d.insert("needed".into(), Value::from(needed_pickaxe(tier)));
                        return Some(Finish::fail("missing_tool", d));
                    }
                }
            }
            if let Some(p) = self.entities.get_mut(PLAYER_ID) {
                p.face_towards(&center);
            }
            job.started = true;
            job.break_ms = MINE_BREAK_MS;
            self.pt_progress("mine_block", "quebrando", block, Some(0.0));
            return None;
        }
        job.break_ms -= dt;
        if job.break_ms > 0 {
            return None;
        }
        // Quebrou: o bloco some, a picareta gasta 1 e o drop vai para o inventório ou para o chão.
        self.remove_block(job.key);
        if job.needs_tool {
            if let Some(inv) = self.pt_inventory_mut() {
                wear_main_hand(inv);
            }
        }
        self.emit_sound(
            "mock:block.break",
            center.clone(),
            0.6,
            Some(PLAYER_ID),
            "block",
            None,
        );
        let drop = block_drop(&block);
        let collected = job.collect
            && self
                .pt_inventory_mut()
                .is_some_and(|inv| add_item(inv, InvItem::from_id(&drop, "", 1)));
        if !collected {
            self.pt_drop_item(&drop, 1, &center);
        }
        let mut d = mine_data(job);
        d.insert("drop".into(), Value::from(stack_text(&drop, 1)));
        d.insert("collected".into(), Value::from(collected));
        d.insert("tool".into(), Value::from(job.tool.as_str()));
        Some(Finish::ok(d))
    }

    // ---- place --------------------------------------------------------------------------------

    fn pt_place(&mut self, r: &PlayerPlace) -> Outcome {
        let p = r
            .position
            .as_ref()
            .ok_or_else(|| invalid("place exige `position`"))?;
        finite(p, "place: `position`")?;
        let wanted = r.block.trim().to_string();
        if wanted.is_empty() {
            return Err(invalid("place exige `block`"));
        }
        let face = r.face.trim().to_ascii_lowercase();
        if !face.is_empty() && !PLACE_FACES.contains(&face.as_str()) {
            return Err(invalid(format!(
                "place: face desconhecida `{}` (use {} ou vazio)",
                r.face,
                PLACE_FACES.join(", ")
            )));
        }
        let key = block_key(p);
        let (eye, feet) = self
            .entities
            .get(PLAYER_ID)
            .map(|e| (e.eye(), block_key(&e.pos)))
            .ok_or_else(|| not_found("jogador não encontrado"))?;
        // Protocolo 1.8: ocupado = bloco não substituível (o chão cavado vira ar e aceita bloco).
        let occupied = self
            .block_at(key)
            .is_some_and(|b| !crate::blocks::block_props(&b).replaceable);
        if occupied {
            return Err(invalid(format!(
                "place: ({}, {}, {}) está ocupado",
                key.0, key.1, key.2
            )));
        }
        if key == feet || key == (feet.0, feet.1 + 1, feet.2) {
            return Err(invalid("place: o jogador está nesse lugar"));
        }
        if eye.distance(&block_center(key)) > PLAYER_REACH_M {
            return Err(invalid(format!(
                "place: ({}, {}, {}) está fora do alcance ({PLAYER_REACH_M} m)",
                key.0, key.1, key.2
            )));
        }
        let supported = NEIGHBORS
            .iter()
            .any(|(dx, dy, dz)| self.solid_at((key.0 + dx, key.1 + dy, key.2 + dz)));
        if !supported {
            return Err(invalid("place: sem bloco vizinho para apoiar"));
        }
        let item_id = self
            .pt_inventory_mut()
            .and_then(|inv| {
                let slot = find_slot(inv, |i| item_matches(&i.id, &wanted))?;
                bring_to_hand(inv, slot);
                let id = inv.hand(false).map(|i| i.id.clone())?;
                take_where(inv, |i| i.id == id, 1);
                Some(id)
            })
            .ok_or_else(|| not_found(format!("o jogador não tem {wanted}")))?;
        let block = item_id.replacen(":item/", ":", 1);
        self.put_block(key, &block);
        let center = block_center(key);
        if let Some(e) = self.entities.get_mut(PLAYER_ID) {
            e.face_towards(&center);
        }
        self.emit_sound(
            "mock:block.place",
            center,
            0.6,
            Some(PLAYER_ID),
            "block",
            None,
        );
        Ok(ok_reply(
            format!("colocado {block}"),
            data([
                ("action", Value::from("place")),
                ("block", Value::from(block)),
                ("position", Value::from(corner(key))),
                (
                    "face",
                    Value::from(if face.is_empty() {
                        "auto"
                    } else {
                        face.as_str()
                    }),
                ),
            ]),
            None,
        ))
    }

    // ---- eat ----------------------------------------------------------------------------------

    fn pt_eat(&mut self, r: &PlayerEat) -> Outcome {
        let wanted = r.item.trim().to_string();
        let inv = self
            .pt_inventory()
            .ok_or_else(|| not_found("o jogador não tem inventário"))?;
        let food: Vec<(&InvItem, i32)> = inv
            .slots
            .iter()
            .flatten()
            .filter_map(|i| food_of(i).map(|(n, _)| (i, n)))
            .collect();
        let item = if wanted.is_empty() {
            // A que mais sacia (empate: a primeira).
            let mut best: Option<(&InvItem, i32)> = None;
            for (i, n) in food {
                if best.is_none_or(|(_, bn)| n > bn) {
                    best = Some((i, n));
                }
            }
            best.map(|(i, _)| i.id.clone())
                .ok_or_else(|| not_found("o jogador não tem comida"))?
        } else {
            match food.iter().find(|(i, _)| item_matches(&i.id, &wanted)) {
                Some((i, _)) => i.id.clone(),
                None if inv
                    .slots
                    .iter()
                    .flatten()
                    .any(|i| item_matches(&i.id, &wanted)) =>
                {
                    return Err(invalid(format!("{wanted} não é comida")));
                }
                None => return Err(not_found(format!("o jogador não tem {wanted}"))),
            }
        };
        self.pt_start(PlayerJob::Eat(EatJob {
            item: item.clone(),
            started: false,
            elapsed_ms: 0,
        }));
        Ok(ok_reply(
            "comendo",
            data([
                ("action", Value::from("eat")),
                ("accepted", Value::from(true)),
                ("item", Value::from(item)),
            ]),
            None,
        ))
    }

    fn pt_tick_eat(&mut self, job: &mut EatJob, dt: i64) -> Option<Finish> {
        if !job.started {
            let (food, slot) = match self.pt_inventory() {
                None => return Some(Finish::fail("no_food", eat_data(job, None))),
                Some(inv) => (inv.food, find_slot(inv, |i| i.id == job.item)),
            };
            if food >= MAX_FOOD {
                return Some(Finish::fail("not_hungry", eat_data(job, Some(food))));
            }
            let Some(slot) = slot else {
                return Some(Finish::fail("no_food", eat_data(job, Some(food))));
            };
            if let Some(inv) = self.pt_inventory_mut() {
                bring_to_hand(inv, slot);
            }
            job.started = true;
            job.elapsed_ms = 0;
            self.pt_progress("eat", "comendo", job.item.clone(), Some(0.0));
            return None;
        }
        job.elapsed_ms += dt;
        if job.elapsed_ms < EAT_TIME_MS {
            return None;
        }
        let item_id = job.item.clone();
        let eaten = self.pt_inventory_mut().and_then(|inv| {
            let selected = inv.selected;
            let slot = &mut inv.slots[selected];
            let item = slot.as_mut().filter(|i| i.id == item_id && i.count > 0)?;
            let (nutrition, saturation) = food_of(item)?;
            item.count -= 1;
            if item.count <= 0 {
                *slot = None;
            }
            inv.food = (inv.food + f64::from(nutrition)).min(MAX_FOOD);
            inv.saturation = (inv.saturation + saturation).min(inv.food);
            Some((nutrition, inv.food))
        });
        match eaten {
            Some((nutrition, food)) => {
                let mut d = eat_data(job, Some(food));
                d.insert("nutrition".into(), Value::from(nutrition));
                Some(Finish::ok(d))
            }
            None => {
                let food = self.pt_inventory().map(|i| i.food);
                Some(Finish::fail("no_food", eat_data(job, food)))
            }
        }
    }

    // ---- collect ------------------------------------------------------------------------------

    /// Item do chão mais perto de `pos`, a até `radius` de `origin`, fora dos `skipped`.
    fn pt_nearest_item(
        &self,
        pos: &Vec3,
        origin: &Vec3,
        radius: f64,
        skipped: &[String],
    ) -> Option<String> {
        self.entities
            .values()
            .filter(|e| e.kind == Kind::Item && e.alive)
            .filter(|e| e.pos.distance_xz(origin) <= radius && !skipped.contains(&e.id))
            .map(|e| (e.pos.distance_xz(pos), e.id.clone()))
            .min_by(|a, b| a.0.total_cmp(&b.0).then(a.1.cmp(&b.1)))
            .map(|(_, id)| id)
    }

    fn pt_collect(&mut self, r: &PlayerCollect) -> Outcome {
        non_negative(r.radius_m, "collect: `radius_m`")?;
        let radius = if r.radius_m > 0.0 {
            r.radius_m.min(COLLECT_MAX_RADIUS_M)
        } else {
            COLLECT_DEFAULT_RADIUS_M
        };
        let origin = self
            .pt_player_pos()
            .ok_or_else(|| not_found("jogador não encontrado"))?;
        let total = self
            .entities
            .values()
            .filter(|e| e.kind == Kind::Item && e.alive && e.pos.distance_xz(&origin) <= radius)
            .count();
        self.pt_start(PlayerJob::Collect(CollectJob {
            origin,
            radius,
            total,
            picked: 0,
            current: None,
            skipped: Vec::new(),
            collected: Vec::new(),
            elapsed_ms: 0,
            stall_ms: 0,
            best: f64::MAX,
        }));
        Ok(ok_reply(
            "coletando",
            data([
                ("action", Value::from("collect")),
                ("accepted", Value::from(true)),
                ("found", Value::from(total)),
                ("radius_m", Value::from(radius)),
            ]),
            None,
        ))
    }

    fn pt_tick_collect(&mut self, job: &mut CollectJob, dt: i64) -> Option<Finish> {
        let Some(pos) = self.pt_player_pos() else {
            return Some(Finish::fail("no_player", collect_data(job)));
        };
        job.elapsed_ms += dt;
        if job.elapsed_ms > PLAYER_TASK_TIMEOUT_MS {
            return Some(Finish::fail("timeout", collect_data(job)));
        }
        if job
            .current
            .as_ref()
            .is_some_and(|id| !self.entities.contains_key(id))
        {
            job.current = None;
        }
        if job.current.is_none() {
            job.current = self.pt_nearest_item(&pos, &job.origin, job.radius, &job.skipped);
            job.best = f64::MAX;
            job.stall_ms = 0;
        }
        let Some(target_id) = job.current.clone() else {
            return Some(if job.picked > 0 {
                Finish::ok(collect_data(job))
            } else if job.total == 0 {
                Finish::fail("nothing_found", collect_data(job))
            } else {
                Finish::fail("unreachable", collect_data(job))
            });
        };
        let item_pos = self.entities.get(&target_id).map(|e| e.pos.clone())?;
        let d = pos.distance_xz(&item_pos);
        if d <= PICKUP_RANGE_M {
            let (stack, _) = self.entities.get(&target_id).map(ground_item)?;
            let stored = self
                .pt_inventory_mut()
                .is_some_and(|inv| add_item(inv, stack.clone()));
            if !stored {
                return Some(Finish::fail("inventory_full", collect_data(job)));
            }
            self.remove_entity(&target_id, "picked_up");
            add_count(&mut job.collected, &stack.id, stack.count);
            job.picked += 1;
            job.current = None;
            let progress = job.picked as f64 / job.total.max(job.picked) as f64;
            self.pt_progress(
                "collect",
                "coletando",
                stack_text(&stack.id, stack.count),
                Some(progress),
            );
            return None;
        }
        if d < job.best - STALL_EPS_M {
            job.best = d;
            job.stall_ms = 0;
        } else {
            job.stall_ms += dt;
            if job.stall_ms >= WALK_STUCK_MS {
                // Não chega nesse item: tenta o próximo.
                job.skipped.push(target_id);
                job.current = None;
                return None;
            }
        }
        self.pt_drive(&item_pos, false);
        None
    }

    // ---- craft e smelt ------------------------------------------------------------------------

    fn pt_craft(&mut self, r: &CompanionCraft) -> Outcome {
        let item = r.item.trim().to_string();
        if item.is_empty() {
            return Err(invalid(
                "craft exige `item` (ex.: oak_planks, stick, crafting_table, wooden_pickaxe, stone_pickaxe, torch)",
            ));
        }
        if r.count < 0 {
            return Err(invalid("craft: `count` não pode ser negativo"));
        }
        let count = r.count.max(1);
        let pos = self
            .pt_player_pos()
            .ok_or_else(|| not_found("jogador não encontrado"))?;
        let table_nearby = self.pt_block_near(&pos, "crafting_table").is_some();
        let mut d = data([
            ("action", Value::from("craft")),
            ("item", Value::from(item.as_str())),
        ]);
        let Some(recipe) = recipe_for(&item) else {
            return Ok(craft_reply(d, Err(("unknown_recipe", Vec::new()))));
        };
        // Complemento do 1.9: a estação pedida (ou a mais perto que serve).
        match self.craft_station(&pos, &r.station, recipe.station) {
            Ok("") => {}
            Ok(station) => {
                d.insert("station".into(), Value::from(station));
            }
            Err(reason) => {
                d.insert("station".into(), Value::from(r.station.trim()));
                return Ok(craft_reply(d, Err((reason, Vec::new()))));
            }
        }
        let crafts = (count + recipe.yields - 1) / recipe.yields;
        let inv = self
            .pt_inventory_mut()
            .ok_or_else(|| not_found("o jogador não tem inventário"))?;
        let mut missing = Vec::new();
        for &(ing, per) in recipe.inputs {
            let need = per * crafts;
            let have = count_where(inv, |i| ing.matches(&i.id));
            if have < need {
                missing.push(stack_text(ing.id(), need - have));
            }
        }
        if recipe.table && !table_nearby {
            missing.push(stack_text("mock:crafting_table", 1));
        }
        let outcome = if !missing.is_empty() {
            Err(("missing_materials", missing))
        } else {
            let mut trial = inv.clone();
            for &(ing, per) in recipe.inputs {
                take_where(&mut trial, |i| ing.matches(&i.id), per * crafts);
            }
            let made = recipe.yields * crafts;
            if add_item(&mut trial, InvItem::from_id(recipe.output, "", made)) {
                *inv = trial;
                Ok((recipe.output.to_string(), made))
            } else {
                Err(("inventory_full", Vec::new()))
            }
        };
        d.insert(
            "table".into(),
            Value::from(if !recipe.table {
                "none"
            } else if table_nearby {
                "nearby"
            } else {
                "missing"
            }),
        );
        Ok(craft_reply(d, outcome))
    }

    fn pt_smelt(&mut self, r: &PlayerSmelt) -> Outcome {
        let item = r.item.trim().to_string();
        if item.is_empty() {
            return Err(invalid(
                "smelt exige `item` (ex.: raw_iron, raw_copper, cobblestone, sand, beef)",
            ));
        }
        if r.count < 0 {
            return Err(invalid("smelt: `count` não pode ser negativo"));
        }
        let count = r.count.max(1);
        let pos = self
            .pt_player_pos()
            .ok_or_else(|| not_found("jogador não encontrado"))?;
        let furnace = self.pt_block_near(&pos, "furnace");
        let mut d = data([
            ("action", Value::from("smelt")),
            ("item", Value::from(item.as_str())),
        ]);
        let Some((input, output)) = smelt_recipe(&item) else {
            return Ok(craft_reply(d, Err(("unknown_recipe", Vec::new()))));
        };
        let Some(furnace) = furnace else {
            return Ok(craft_reply(
                d,
                Err(("no_furnace", vec![stack_text("mock:furnace", 1)])),
            ));
        };
        d.insert("furnace".into(), Value::from(corner(furnace)));
        let inv = self
            .pt_inventory_mut()
            .ok_or_else(|| not_found("o jogador não tem inventário"))?;
        let is_input = |i: &InvItem| short_id(&i.id) == input;
        let have = count_where(inv, is_input);
        if have < count {
            let input_id = format!("mock:{input}");
            return Ok(craft_reply(
                d,
                Err((
                    "missing_materials",
                    vec![stack_text(&input_id, count - have)],
                )),
            ));
        }
        // Combustível: carvão (8 itens cada), senão tábuas ou troncos (1 cada), sem gastar a própria
        // entrada.
        let coal_needed = (count + COAL_SMELTS - 1) / COAL_SMELTS;
        let fuel_count = |inv: &PlayerInventory, ing: Ingredient| {
            count_where(inv, |i| ing.matches(&i.id) && !is_input(i))
        };
        let pick = if fuel_count(&*inv, Ingredient::Coal) >= coal_needed {
            Some((Ingredient::Coal, coal_needed))
        } else if fuel_count(&*inv, Ingredient::Planks) >= count {
            Some((Ingredient::Planks, count))
        } else if fuel_count(&*inv, Ingredient::Log) >= count {
            Some((Ingredient::Log, count))
        } else {
            None
        };
        let Some((fuel, fuel_n)) = pick else {
            return Ok(craft_reply(
                d,
                Err(("no_fuel", vec![stack_text("mock:coal", coal_needed)])),
            ));
        };
        let is_fuel = |i: &InvItem| fuel.matches(&i.id) && !is_input(i);
        let input_id = inv
            .slots
            .iter()
            .chain(std::iter::once(&inv.off_hand))
            .flatten()
            .find(|i| is_input(*i))
            .map(|i| i.id.clone())
            .unwrap_or_else(|| format!("mock:{input}"));
        let output_id = format!(
            "{}{output}",
            &input_id[..input_id.len() - short_id(&input_id).len()]
        );
        let fuel_id = inv
            .slots
            .iter()
            .chain(std::iter::once(&inv.off_hand))
            .flatten()
            .find(|i| is_fuel(*i))
            .map(|i| i.id.clone())
            .unwrap_or_default();
        let mut trial = inv.clone();
        take_where(&mut trial, is_input, count);
        take_where(&mut trial, is_fuel, fuel_n);
        let mut product = InvItem::from_id(&output_id, "", count);
        if output == "cooked_beef" {
            product.food = Some((8, 12.8));
        }
        let outcome = if add_item(&mut trial, product) {
            *inv = trial;
            d.insert(
                "fuel_used".into(),
                Value::from(stack_text(&fuel_id, fuel_n)),
            );
            Ok((output_id, count))
        } else {
            Err(("inventory_full", Vec::new()))
        };
        Ok(craft_reply(d, outcome))
    }

    // ---- stop ---------------------------------------------------------------------------------

    fn pt_stop(&mut self) -> CommandResult {
        let stopped = match self.player_task.take() {
            Some(job) => {
                let d = self.pt_job_data(&job);
                let action = job.action();
                self.pt_finish(action, Finish::fail("stopped", d));
                action
            }
            None => {
                self.pt_release();
                ""
            }
        };
        ok_reply(
            if stopped.is_empty() {
                "nada a parar".to_string()
            } else {
                format!("parou {stopped}")
            },
            data([
                ("action", Value::from("stop")),
                ("stopped", Value::from(stopped)),
            ]),
            None,
        )
    }
}

/// Resposta do `craft`/`smelt`: sempre OK, com `success`, `crafted`, `count`, `missing` e, na
/// falha, `reason`.
fn craft_reply(
    mut d: HashMap<String, Value>,
    outcome: Result<(String, i32), (&'static str, Vec<String>)>,
) -> CommandResult {
    let message = match outcome {
        Ok((id, n)) => {
            let text = stack_text(&id, n);
            d.insert("success".into(), Value::from(true));
            d.insert("crafted".into(), Value::from(text.as_str()));
            d.insert("count".into(), Value::from(n));
            d.insert("missing".into(), Value::from(Vec::<String>::new()));
            format!("feito: {text}")
        }
        Err((reason, missing)) => {
            d.insert("success".into(), Value::from(false));
            d.insert("crafted".into(), Value::from(""));
            d.insert("count".into(), Value::from(0));
            d.insert("reason".into(), Value::from(reason));
            let message = if missing.is_empty() {
                reason.to_string()
            } else {
                format!("{reason}: {}", missing.join(", "))
            };
            d.insert("missing".into(), Value::from(missing));
            message
        }
    };
    ok_reply(message, d, None)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::world::TICK_MS;
    use mb_proto::v1::command::Op;
    use mb_proto::v1::command_result::Payload;
    use mb_proto::v1::{Command, Event, PlayerStop};

    /// Mundo sem NPCs (nada atrapalha o jogador) e sem os eventos iniciais.
    fn world() -> MockWorld {
        let mut w = MockWorld::new(0x5EED_2026, "mock-1");
        w.entities.retain(|_, e| e.kind != Kind::Npc);
        let _ = w.take_snapshot();
        w
    }

    fn task(w: &mut MockWorld, action: Action) -> CommandResult {
        w.apply(Command {
            request_id: 1,
            timeout_ms: 2000,
            op: Some(Op::PlayerTask(PlayerTaskRequest {
                action: Some(action),
                ..Default::default()
            })),
        })
    }

    fn code(r: &CommandResult) -> ResultCode {
        ResultCode::try_from(r.code).expect("código")
    }

    fn ok_data(r: &CommandResult) -> HashMap<String, Value> {
        assert_eq!(code(r), ResultCode::Ok, "{}", r.message);
        match &r.payload {
            Some(Payload::Reply(reply)) => reply.data.clone(),
            other => panic!("payload inesperado: {other:?}"),
        }
    }

    fn get_bool(d: &HashMap<String, Value>, k: &str) -> bool {
        d.get(k)
            .and_then(Value::as_bool)
            .unwrap_or_else(|| panic!("{k}: {d:?}"))
    }

    fn get_str(d: &HashMap<String, Value>, k: &str) -> String {
        d.get(k)
            .and_then(Value::as_str)
            .unwrap_or_default()
            .to_string()
    }

    fn get_f64(d: &HashMap<String, Value>, k: &str) -> f64 {
        d.get(k)
            .and_then(Value::as_f64)
            .unwrap_or_else(|| panic!("{k}: {d:?}"))
    }

    fn vecs(d: &HashMap<String, Value>, k: &str) -> Vec<Vec3> {
        d.get(k)
            .and_then(Value::as_list)
            .unwrap_or_default()
            .iter()
            .map(|v| v.as_vec3().cloned().expect("vec3"))
            .collect()
    }

    fn strings(d: &HashMap<String, Value>, k: &str) -> Vec<String> {
        d.get(k)
            .and_then(Value::as_list)
            .unwrap_or_default()
            .iter()
            .map(|v| v.as_str().unwrap_or_default().to_string())
            .collect()
    }

    fn task_events(w: &mut MockWorld) -> Vec<Event> {
        w.take_snapshot()
            .map(|s| s.events)
            .unwrap_or_default()
            .into_iter()
            .filter(|e| e.r#type.starts_with("player.task_"))
            .collect()
    }

    /// Roda ticks até o `player.task_finished` (devolve os andamentos e o fim).
    fn until_finished(w: &mut MockWorld, max_ticks: usize) -> (Vec<Event>, Event) {
        let mut progress = Vec::new();
        for _ in 0..max_ticks {
            w.tick(TICK_MS);
            for ev in task_events(w) {
                if ev.r#type == PLAYER_TASK_FINISHED {
                    return (progress, ev);
                }
                progress.push(ev);
            }
        }
        panic!("player.task_finished não chegou em {max_ticks} ticks");
    }

    fn player_pos(w: &MockWorld) -> Vec3 {
        w.entities[PLAYER_ID].pos.clone()
    }

    fn place_player(w: &mut MockWorld, pos: Vec3) {
        w.entities.get_mut(PLAYER_ID).expect("jogador").pos = pos;
    }

    fn inv(w: &mut MockWorld) -> &mut PlayerInventory {
        w.entities
            .get_mut(PLAYER_ID)
            .and_then(|p| p.player_inventory.as_mut())
            .expect("inventário")
    }

    fn give(w: &mut MockWorld, id: &str, count: i32) {
        assert!(
            add_item(inv(w), InvItem::from_id(id, "", count)),
            "cabe {id}"
        );
    }

    fn count_of(w: &mut MockWorld, short: &str) -> i32 {
        count_where(inv(w), |i| short_id(&i.id) == short)
    }

    fn path(
        w: &mut MockWorld,
        target: Vec3,
        allow_build: bool,
        allow_dig: bool,
    ) -> HashMap<String, Value> {
        ok_data(&task(
            w,
            Action::Path(PlayerPath {
                target: Some(target),
                arrive_m: 0.0,
                allow_build,
                allow_dig,
            }),
        ))
    }

    #[test]
    fn path_goes_around_the_wall() {
        let mut w = world();
        let target = Vec3::new(14.5, GROUND_Y, 0.5);
        let d = path(&mut w, target.clone(), false, false);
        assert!(get_bool(&d, "reachable"), "{d:?}");
        assert!(!get_bool(&d, "needs_build") && !get_bool(&d, "needs_dig"));
        let points = vecs(&d, "points");
        assert!(points.len() >= 2, "contorna a parede de x = 10: {points:?}");
        let mut prev = player_pos(&w);
        for p in &points {
            assert!(w.pt_clear_line(&prev, p), "segmento livre {prev:?} → {p:?}");
            prev = p.clone();
        }
        assert!(prev.distance_xz(&target) <= PATH_DEFAULT_ARRIVE_M + 1e-9);
        assert!(get_f64(&d, "length") > 14.5, "mais longo que a reta");
        assert!(!d.contains_key("dig") && !d.contains_key("build"));

        // Protocolo 1.8: allow_dig é ignorado — continua contornando, sem lista `dig`.
        let d2 = path(&mut w, target.clone(), true, true);
        assert!(
            get_bool(&d2, "reachable") && !get_bool(&d2, "needs_dig"),
            "{d2:?}"
        );
        assert_eq!(vecs(&d2, "points"), points);
        assert!(!d2.contains_key("dig"));

        // Alvo dentro da parede: chega ao lado (arrive padrão de 1 m).
        let d = path(&mut w, Vec3::new(10.5, 64.5, 0.5), false, false);
        assert!(get_bool(&d, "reachable"));
        let last = vecs(&d, "points").pop().expect("ponto");
        assert_eq!((last.x, last.z), (9.5, 0.5));
    }

    #[test]
    fn path_reports_build_dig_and_distance_but_never_builds_or_digs() {
        let mut w = world();
        // Alvo alto: pede torre (3 blocos, y 64 a 66).
        let high = Vec3::new(3.5, 67.0, 3.5);
        let d = path(&mut w, high.clone(), false, false);
        assert!(!get_bool(&d, "reachable") && get_bool(&d, "needs_build"));
        assert_eq!(get_str(&d, "reason"), "needs_build");
        // Protocolo 1.8: allow_build é ignorado (o jogo não constrói caminho).
        let d = path(&mut w, high, true, false);
        assert!(!get_bool(&d, "reachable"));
        assert!(!d.contains_key("build"));
        // Alvo abaixo do chão: poço (nem com allow_dig).
        let d = path(&mut w, Vec3::new(2.5, 60.0, 2.5), false, true);
        assert!(!get_bool(&d, "reachable") && get_bool(&d, "needs_dig"));
        assert_eq!(get_str(&d, "reason"), "needs_dig");
        // Longe demais.
        let d = path(&mut w, Vec3::new(500.0, GROUND_Y, 0.0), true, true);
        assert!(!get_bool(&d, "reachable"));
        assert_eq!(get_str(&d, "reason"), "too_far");
        assert!(vecs(&d, "points").is_empty());
        // Argumentos inválidos.
        let r = task(&mut w, Action::Path(PlayerPath::default()));
        assert_eq!(code(&r), ResultCode::InvalidArgument);
    }

    #[test]
    fn walk_follows_the_path_with_progress_and_finish() {
        let mut w = world();
        let target = Vec3::new(14.5, GROUND_Y, 0.5);
        let points = vecs(&path(&mut w, target.clone(), false, false), "points");
        let d = ok_data(&task(
            &mut w,
            Action::Walk(PlayerWalk {
                points: points.clone(),
                arrive_m: 0.5,
                sprint: true,
            }),
        ));
        assert!(get_bool(&d, "accepted"));
        let (progress, fin) = until_finished(&mut w, 600);
        assert_eq!(get_str(&fin.data, "action"), "walk");
        assert!(get_bool(&fin.data, "success"), "{:?}", fin.data);
        assert_eq!(progress.len(), points.len(), "um andamento por ponto");
        assert!(progress.iter().all(|e| get_str(&e.data, "step") == "ponto"));
        assert!(player_pos(&w).distance_xz(&target) <= 0.5 + 1e-6);
        assert!(get_f64(&fin.data, "distance") > 14.0);
        assert!(w.entities[PLAYER_ID].movement.is_none(), "soltou as teclas");
        assert!(w.player_task.is_none());
    }

    #[test]
    fn walk_into_a_wall_gets_stuck() {
        let mut w = world();
        task(
            &mut w,
            Action::Walk(PlayerWalk {
                points: vec![Vec3::new(14.5, GROUND_Y, 0.5)],
                arrive_m: 0.0,
                sprint: false,
            }),
        );
        let (_, fin) = until_finished(&mut w, 600);
        assert!(!get_bool(&fin.data, "success"));
        assert_eq!(get_str(&fin.data, "reason"), "stuck");
        assert!(player_pos(&w).x < 10.0, "parou antes da parede");
        let r = task(&mut w, Action::Walk(PlayerWalk::default()));
        assert_eq!(code(&r), ResultCode::InvalidArgument);
    }

    #[test]
    fn mine_block_needs_reach_and_the_right_pickaxe() {
        let mut w = world();
        let iron = Vec3::new(10.0, 64.0, 3.0);
        let mine = |w: &mut MockWorld, position: Vec3, collect: bool| {
            task(
                w,
                Action::MineBlock(PlayerMineBlock {
                    position: Some(position),
                    collect,
                }),
            )
        };
        // Sem bloco: NOT_FOUND na hora.
        let r = mine(&mut w, Vec3::new(3.0, 64.0, 3.0), true);
        assert_eq!(code(&r), ResultCode::NotFound);
        // Longe: aceita e termina com too_far.
        ok_data(&mine(&mut w, iron.clone(), true));
        let (_, fin) = until_finished(&mut w, 5);
        assert_eq!(get_str(&fin.data, "reason"), "too_far");
        // Perto, sem picareta: missing_tool (ferro pede pedra).
        place_player(&mut w, Vec3::new(8.5, GROUND_Y, 3.5));
        ok_data(&mine(&mut w, iron.clone(), true));
        let (_, fin) = until_finished(&mut w, 5);
        assert_eq!(get_str(&fin.data, "reason"), "missing_tool");
        assert_eq!(get_str(&fin.data, "needed"), "stone_pickaxe");
        // Com a picareta de pedra (na mochila: vem para a mão): quebra e guarda o ferro bruto.
        inv(&mut w).slots[20] = Some(InvItem::from_id("mock:item/stone_pickaxe", "", 1));
        ok_data(&mine(&mut w, iron.clone(), true));
        let (progress, fin) = until_finished(&mut w, 40);
        assert!(get_bool(&fin.data, "success"), "{:?}", fin.data);
        assert_eq!(get_str(&progress[0].data, "step"), "quebrando");
        assert_eq!(get_str(&fin.data, "drop"), "mock:raw_iron x1");
        assert!(get_bool(&fin.data, "collected"));
        assert_eq!(get_str(&fin.data, "tool"), "mock:item/stone_pickaxe");
        assert!(!w.blocks.contains_key(&(10, 64, 3)));
        assert_eq!(count_of(&mut w, "raw_iron"), 1);
        let pick = inv(&mut w).hand(false).cloned().expect("picareta na mão");
        assert_eq!(pick.durability, pick.max_durability - 1);

        // Sem collect: o pedregulho cai no chão; o collect vai buscar.
        ok_data(&mine(&mut w, Vec3::new(10.0, 64.0, 2.0), false));
        let (_, fin) = until_finished(&mut w, 40);
        assert!(get_bool(&fin.data, "success") && !get_bool(&fin.data, "collected"));
        assert_eq!(count_of(&mut w, "cobblestone"), 0);
        let d = ok_data(&task(
            &mut w,
            Action::Collect(PlayerCollect { radius_m: 4.0 }),
        ));
        assert_eq!(d.get("found").and_then(Value::as_i64), Some(1));
        let (progress, fin) = until_finished(&mut w, 200);
        assert!(get_bool(&fin.data, "success"), "{:?}", fin.data);
        assert_eq!(
            strings(&fin.data, "items"),
            vec!["mock:cobblestone x1".to_string()]
        );
        assert_eq!(get_str(&progress[0].data, "step"), "coletando");
        assert_eq!(count_of(&mut w, "cobblestone"), 1);
        // Nada mais por perto.
        ok_data(&task(
            &mut w,
            Action::Collect(PlayerCollect { radius_m: 2.0 }),
        ));
        let (_, fin) = until_finished(&mut w, 5);
        assert_eq!(get_str(&fin.data, "reason"), "nothing_found");
    }

    #[test]
    fn craft_place_and_smelt_use_the_player_inventory() {
        let mut w = world();
        let craft = |w: &mut MockWorld, item: &str, count: i32| {
            ok_data(&task(
                w,
                Action::Craft(CompanionCraft {
                    item: item.into(),
                    count,
                    station: String::new(),
                }),
            ))
        };
        give(&mut w, "mock:oak_log", 4);
        let d = craft(&mut w, "planks", 12);
        assert!(get_bool(&d, "success"), "{d:?}");
        assert_eq!(get_str(&d, "crafted"), "mock:oak_planks x12");
        let d = craft(&mut w, "stick", 4);
        assert_eq!(get_str(&d, "crafted"), "mock:item/stick x4");
        // 3x3 sem mesa por perto: falta a mesa.
        let d = craft(&mut w, "wooden_pickaxe", 1);
        assert!(!get_bool(&d, "success"));
        assert_eq!(get_str(&d, "reason"), "missing_materials");
        assert_eq!(
            strings(&d, "missing"),
            vec!["mock:crafting_table x1".to_string()]
        );
        let d = craft(&mut w, "crafting_table", 1);
        assert!(get_bool(&d, "success"));
        // Coloca a mesa perto e fabrica.
        let place = |w: &mut MockWorld, block: &str, at: Vec3| {
            task(
                w,
                Action::Place(PlayerPlace {
                    position: Some(at),
                    block: block.into(),
                    face: String::new(),
                }),
            )
        };
        let d = ok_data(&place(&mut w, "crafting_table", Vec3::new(2.0, 64.0, 0.0)));
        assert_eq!(get_str(&d, "block"), "mock:crafting_table");
        assert_eq!(
            w.blocks.get(&(2, 64, 0)).map(String::as_str),
            Some("mock:crafting_table")
        );
        assert_eq!(count_of(&mut w, "crafting_table"), 0);
        let d = craft(&mut w, "wooden_pickaxe", 1);
        assert!(get_bool(&d, "success"), "{d:?}");
        assert_eq!(get_str(&d, "table"), "nearby");
        assert_eq!(count_of(&mut w, "wooden_pickaxe"), 1);
        let d = craft(&mut w, "diamond_block", 1);
        assert_eq!(get_str(&d, "reason"), "unknown_recipe");
        // Erros do place.
        let r = place(&mut w, "crafting_table", Vec3::new(2.0, 64.0, 0.0));
        assert_eq!(code(&r), ResultCode::InvalidArgument, "ocupado");
        let r = place(&mut w, "cobblestone", Vec3::new(2.0, 64.0, 1.0));
        assert_eq!(code(&r), ResultCode::NotFound, "não tem");
        give(&mut w, "mock:cobblestone", 2);
        let r = place(&mut w, "cobblestone", Vec3::new(20.0, 64.0, 0.0));
        assert_eq!(code(&r), ResultCode::InvalidArgument, "longe");
        let r = place(&mut w, "cobblestone", Vec3::new(1.0, 66.0, 1.0));
        assert_eq!(code(&r), ResultCode::InvalidArgument, "sem apoio");

        // Fornalha: sem ela, no_furnace; com ela, funde gastando carvão.
        give(&mut w, "mock:raw_iron", 3);
        give(&mut w, "mock:coal", 1);
        let smelt = |w: &mut MockWorld, item: &str, count: i32| {
            ok_data(&task(
                w,
                Action::Smelt(PlayerSmelt {
                    item: item.into(),
                    count,
                }),
            ))
        };
        let d = smelt(&mut w, "raw_iron", 3);
        assert_eq!(get_str(&d, "reason"), "no_furnace");
        w.blocks.insert((0, 64, 2), "mock:furnace".to_string());
        let d = smelt(&mut w, "raw_iron", 3);
        assert!(get_bool(&d, "success"), "{d:?}");
        assert_eq!(get_str(&d, "crafted"), "mock:iron_ingot x3");
        assert_eq!(get_str(&d, "fuel_used"), "mock:coal x1");
        assert_eq!(count_of(&mut w, "iron_ingot"), 3);
        assert_eq!(count_of(&mut w, "raw_iron"), 0);
        let d = smelt(&mut w, "raw_iron", 1);
        assert_eq!(get_str(&d, "reason"), "missing_materials");
        assert_eq!(strings(&d, "missing"), vec!["mock:raw_iron x1".to_string()]);
        // Sem carvão: tábuas servem (1 por item).
        give(&mut w, "mock:cobblestone", 1);
        let d = smelt(&mut w, "cobblestone", 2);
        assert!(get_bool(&d, "success"), "{d:?}");
        assert_eq!(get_str(&d, "crafted"), "mock:stone x2");
        assert_eq!(get_str(&d, "fuel_used"), "mock:oak_planks x2");
    }

    #[test]
    fn eat_takes_time_and_refuses_when_full() {
        let mut w = world();
        let d = ok_data(&task(&mut w, Action::Eat(PlayerEat::default())));
        assert_eq!(get_str(&d, "item"), "minecraft:cooked_beef");
        let (progress, fin) = until_finished(&mut w, 60);
        assert_eq!(get_str(&progress[0].data, "step"), "comendo");
        assert!(get_bool(&fin.data, "success"), "{:?}", fin.data);
        assert_eq!(get_f64(&fin.data, "food"), MAX_FOOD);
        assert_eq!(count_of(&mut w, "cooked_beef"), 7);
        ok_data(&task(&mut w, Action::Eat(PlayerEat::default())));
        let (_, fin) = until_finished(&mut w, 5);
        assert_eq!(get_str(&fin.data, "reason"), "not_hungry");
        let r = task(
            &mut w,
            Action::Eat(PlayerEat {
                item: "apple".into(),
            }),
        );
        assert_eq!(code(&r), ResultCode::NotFound);
        let r = task(&mut w, Action::Eat(PlayerEat { item: "bow".into() }));
        assert_eq!(code(&r), ResultCode::InvalidArgument);
    }

    #[test]
    fn stop_and_a_new_action_end_the_current_one() {
        let mut w = world();
        let walk = Action::Walk(PlayerWalk {
            points: vec![Vec3::new(-8.0, GROUND_Y, -8.0)],
            arrive_m: 0.0,
            sprint: false,
        });
        ok_data(&task(&mut w, walk.clone()));
        for _ in 0..5 {
            w.tick(TICK_MS);
        }
        let d = ok_data(&task(&mut w, Action::Stop(PlayerStop {})));
        assert_eq!(get_str(&d, "stopped"), "walk");
        let fin = task_events(&mut w)
            .into_iter()
            .find(|e| e.r#type == PLAYER_TASK_FINISHED)
            .expect("fim");
        assert_eq!(get_str(&fin.data, "reason"), "stopped");
        assert!(w.entities[PLAYER_ID].movement.is_none());
        let d = ok_data(&task(&mut w, Action::Stop(PlayerStop {})));
        assert_eq!(get_str(&d, "stopped"), "");

        // Uma ação longa nova interrompe a atual.
        ok_data(&task(&mut w, walk));
        w.tick(TICK_MS);
        let _ = task_events(&mut w);
        ok_data(&task(&mut w, Action::Eat(PlayerEat::default())));
        let fin = task_events(&mut w)
            .into_iter()
            .find(|e| e.r#type == PLAYER_TASK_FINISHED)
            .expect("fim do walk");
        assert_eq!(get_str(&fin.data, "action"), "walk");
        assert_eq!(get_str(&fin.data, "reason"), "interrupted");
        assert!(matches!(w.player_task, Some(PlayerJob::Eat(_))));
    }
}
