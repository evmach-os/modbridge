//! Protocolo 1.8: leitura de blocos (`World.GetBlocks`) e as primitivas do companheiro
//! (`break_block`, `walk`) no jogo simulado.
//!
//! O host decide (procurar, planejar caminho, o que quebrar); o mock só executa, de forma simples e
//! determinística, com as mesmas regras de colisão que a leitura mostra.
//!
//! **Grade de blocos.** Os blocos colocados ficam num mapa esparso (`MockWorld::blocks`). Abaixo de
//! y = 64 ([`GROUND_Y`]) o chão é implícito e infinito ([`ground_block`]): `mock:dirt` nos 4 níveis
//! de cima (y 60..=63) e `mock:stone` abaixo (y <= 59). O chão quebrado fica lembrado
//! (`MockWorld::dug`) e passa a ser ar. [`MockWorld::block_at`] junta as duas coisas e é o que o
//! `GetBlocks`, a colisão ([`MockWorld::is_solid`]), o `break_block` e o `mine_block` do jogador
//! usam. Sólido = [`BlockProps::solid`] (ar, água, lava, tocha, grama alta, flores e fogo não são).
//!
//! **`GetBlocks`**: região inclusiva `[min, max]` (cada eixo arredondado para baixo; cantos em
//! qualquer ordem), no máximo [`MAX_BLOCKS_CELLS`] células (`INVALID_ARGUMENT`). `palette[0]` é
//! sempre `mock:air`; células na ordem `i = x + size_x * (z + size_z * y)`. `world` vazio ou
//! `mock:overworld` = a grade; `mock:caves` existe, mas não tem grade no mock (tudo `""`,
//! "não carregado"); outro nome → `NOT_FOUND`. Com `include_info`, um [`BlockInfo`] por entrada da
//! paleta ([`block_props`]).
//!
//! **`break_block`** (longa, `companion.dig`): o bloco precisa estar ao alcance do companheiro, sem
//! andar ([`in_reach`]: até [`MINE_REACH_M`] (+ 5 cm) do centro do bloco no plano e de 2 blocos
//! abaixo dos pés até 2 acima; senão `too_far`). Ar na posição → `NOT_FOUND` na resposta. Bloco com
//! `tier > 0` (pedra, minério, fornalha) pede uma picareta do nível certo, que ele segura (falta →
//! `missing_tool` + `needed`); nos outros, se carregar a ferramenta certa (`axe`, `shovel`), segura
//! e gasta. Leva [`MINE_BREAK_MS`]; com `collect` o drop vai para a mochila (não cabe →
//! `inventory_full`, antes de quebrar), senão cai no chão como item. Inquebrável (`hardness < 0`) →
//! `unbreakable`; o bloco sumiu antes → `no_block`. Se era o apoio dele, ele cai até o chão. Fim em
//! `companion.action_finished`: `action = "break_block"`, `success`, `block`, `position` (canto do
//! bloco), `drop` (`"id x1"`, `""` sem drop), `collected`, `tool` (`""` = a mão) e, na falha,
//! `reason` (+ `needed`). Interrompido → `interrupted` (+ `detail`).
//!
//! **`walk`** (longa, `companion.control`): anda pelos pontos em ordem, em linha reta até cada um
//! (sem procurar caminho), a `e.speed × speed` m/s (speed 0 = 1). Modelo vertical de voxel com o
//! corpo como um ponto: ao entrar numa coluna, sobe 1 bloco se o bloco dos pés estiver ocupado e os
//! dois de cima livres; cai até 3 blocos se não houver apoio; parede (mais de 1 de altura, ou sem
//! espaço para a cabeça) não deixa passar. Ponto intermediário alcançado a 0,25 m (no plano, com
//! até 1,5 m de diferença de altura); o último a `arrive_m` (0 = 0,5 m).
//! `companion.task_progress` a cada ponto (`action = "walk"`, `step = "ponto"`, `detail = "i/n"`,
//! `progress`). Fim: `action = "walk"`, `success`, `position`, `reached`, `points`; falha `stuck`
//! (sem chegar mais perto por [`WALK_STUCK_MS`]), `unsafe` (queda > 3 ou lava/fogo/magma/cacto no
//! caminho), `timeout` ([`WALK_TIMEOUT_MS`]) ou `interrupted`.

use std::collections::HashMap;

use mb_core::events::COMPANION_TASK_PROGRESS;
use mb_proto::data;
use mb_proto::v1::command_result::Payload;
use mb_proto::v1::{
    BlockInfo, BlocksResponse, CommandResult, CompanionBreakBlock, CompanionWalk, GetBlocksRequest,
    ResultCode, Value, Vec3,
};

use crate::autonomy::{hold_pickaxe_for, pickaxe_for_tier, tier_needed};
use crate::commands::{fail, ok_payload, ok_reply};
use crate::gear::{
    CompanionGear, MINE_BREAK_MS, MINE_REACH_M, block_category, block_center, block_drop, short_id,
};
use crate::world::{
    Animation, Behavior, Entity, GROUND_Y, InvItem, Kind, MockWorld, WORLD_NAME, WORLDS,
    yaw_pitch_towards,
};

/// Máximo de células por `GetBlocks` (ex.: 32x32x32).
pub const MAX_BLOCKS_CELLS: i64 = 32_768;
/// Ar do jogo simulado (`palette[0]`).
pub const AIR_ID: &str = "mock:air";
/// `arrive_m` padrão do `walk` (último ponto).
pub const WALK_DEFAULT_ARRIVE_M: f64 = 0.5;
/// Folga para um ponto intermediário do `walk` contar como alcançado.
pub const WALK_WAYPOINT_M: f64 = 0.25;
/// Diferença de altura aceita para um ponto do `walk` contar como alcançado.
pub const WALK_POINT_DY_M: f64 = 1.5;
/// Sem chegar mais perto do próximo ponto por este tempo, o `walk` termina com `stuck`.
pub const WALK_STUCK_MS: i64 = 1500;
/// Prazo do `walk` (`timeout`).
pub const WALK_TIMEOUT_MS: i64 = 120_000;
/// Maior queda aceita pelo `walk` (blocos); mais → `unsafe`.
pub const WALK_MAX_DROP: i64 = 3;
/// Avanço mínimo que zera a contagem de `stuck`.
const STALL_EPS_M: f64 = 0.05;

type Outcome = Result<CommandResult, CommandResult>;

fn invalid(message: impl Into<String>) -> CommandResult {
    fail(ResultCode::InvalidArgument, message)
}

/// Canto (mínimo) do bloco, como as posições de bloco do protocolo.
fn corner((x, y, z): (i64, i64, i64)) -> Vec3 {
    Vec3::new(x as f64, y as f64, z as f64)
}

// ----------------------------------------------------------------------
// Tabela de blocos
// ----------------------------------------------------------------------

/// Bloco do chão implícito na altura `y` (`y < 64`): terra nos 4 níveis de cima, pedra abaixo.
pub(crate) fn ground_block(y: i64) -> &'static str {
    if y >= GROUND_Y as i64 - 4 {
        "mock:dirt"
    } else {
        "mock:stone"
    }
}

/// Propriedades de um tipo de bloco (o `BlockInfo` do protocolo 1.8).
#[derive(Debug, Clone, PartialEq)]
pub(crate) struct BlockProps {
    pub solid: bool,
    pub passable: bool,
    pub liquid: bool,
    pub dangerous: bool,
    pub falls: bool,
    pub replaceable: bool,
    pub hardness: f64,
    pub tool: &'static str,
    pub tier: i32,
    pub drop: String,
    pub tags: Vec<String>,
}

impl BlockProps {
    fn solid(hardness: f64, tool: &'static str, tier: i32, drop: String, tags: &[&str]) -> Self {
        BlockProps {
            solid: true,
            passable: false,
            liquid: false,
            dangerous: false,
            falls: false,
            replaceable: false,
            hardness,
            tool,
            tier,
            drop,
            tags: tags.iter().map(|t| (*t).to_string()).collect(),
        }
    }

    fn open(hardness: f64, replaceable: bool, drop: String) -> Self {
        BlockProps {
            solid: false,
            passable: true,
            liquid: false,
            dangerous: false,
            falls: false,
            replaceable,
            hardness,
            tool: "",
            tier: 0,
            drop,
            tags: Vec::new(),
        }
    }

    /// `BlockInfo` do protocolo para o `id`.
    pub(crate) fn to_info(&self, id: &str) -> BlockInfo {
        BlockInfo {
            id: id.to_string(),
            solid: self.solid,
            passable: self.passable,
            liquid: self.liquid,
            dangerous: self.dangerous,
            falls: self.falls,
            replaceable: self.replaceable,
            hardness: self.hardness,
            tool: self.tool.to_string(),
            tier: self.tier,
            drop: self.drop.clone(),
            tags: self.tags.clone(),
            extra: HashMap::new(),
        }
    }
}

/// Propriedades do bloco `id` pela tabela simplificada do mock (nome curto; o namespace vem do
/// ID). `tier` = nível do protocolo (1 madeira, 2 pedra, 3 ferro, 4 diamante) = o
/// [`tier_needed`] do mock + 1. ID desconhecido: sólido, `pickaxe`, `tier` 0, cai como ele mesmo.
/// `""` (não carregado): nem sólido nem atravessável, inquebrável.
pub(crate) fn block_props(id: &str) -> BlockProps {
    if id.is_empty() {
        let mut p = BlockProps::solid(-1.0, "", 0, String::new(), &[]);
        p.solid = false;
        return p;
    }
    let s = short_id(id);
    let ns = &id[..id.len() - s.len()];
    let tag = |t: &str| format!("{ns}{t}");
    let tier = tier_needed(id).map_or(0, |t| t + 1);
    match s {
        "air" | "cave_air" | "void_air" => return BlockProps::open(0.0, true, String::new()),
        "water" => {
            let mut p = BlockProps::open(100.0, true, String::new());
            p.liquid = true;
            p.tags = vec![tag("water")];
            return p;
        }
        "lava" => {
            let mut p = BlockProps::open(100.0, true, String::new());
            p.liquid = true;
            p.dangerous = true;
            p.tags = vec![tag("lava")];
            return p;
        }
        "fire" => {
            let mut p = BlockProps::open(0.0, true, String::new());
            p.dangerous = true;
            return p;
        }
        "short_grass" | "tall_grass" | "grass" | "fern" => {
            return BlockProps::open(0.0, true, String::new());
        }
        "torch" | "dandelion" | "poppy" => return BlockProps::open(0.0, false, id.to_string()),
        "bedrock" => return BlockProps::solid(-1.0, "", 0, String::new(), &[]),
        "magma_block" => {
            let mut p = BlockProps::solid(0.5, "pickaxe", 1, id.to_string(), &[]);
            p.dangerous = true;
            p.tags = vec![tag("mineable/pickaxe")];
            return p;
        }
        "cactus" => {
            let mut p = BlockProps::solid(0.4, "", 0, id.to_string(), &[]);
            p.dangerous = true;
            return p;
        }
        "crafting_table" => {
            return BlockProps::solid(2.5, "axe", 0, id.to_string(), &[&tag("mineable/axe")]);
        }
        "furnace" => {
            return BlockProps::solid(
                3.5,
                "pickaxe",
                1,
                id.to_string(),
                &[&tag("mineable/pickaxe")],
            );
        }
        _ => {}
    }
    let drop = block_drop(id);
    match block_category(s) {
        Some("ore") => {
            let metal = s
                .strip_suffix("_ore")
                .map(|o| o.strip_prefix("deepslate_").unwrap_or(o))
                .unwrap_or(s);
            let hardness = if s.starts_with("deepslate_") {
                4.5
            } else {
                3.0
            };
            BlockProps::solid(
                hardness,
                "pickaxe",
                tier,
                drop,
                &[
                    &tag("ores"),
                    &tag(&format!("{metal}_ores")),
                    &tag("mineable/pickaxe"),
                ],
            )
        }
        Some("stone") => {
            let hardness = match s {
                "cobblestone" | "mossy_cobblestone" => 2.0,
                "deepslate" | "cobbled_deepslate" => 3.0,
                _ => 1.5,
            };
            let base = matches!(
                s,
                "stone" | "deepslate" | "andesite" | "diorite" | "granite" | "tuff"
            );
            let mut tags = Vec::new();
            if base {
                tags.push(tag("base_stone_overworld"));
            }
            tags.push(tag("mineable/pickaxe"));
            let tags: Vec<&str> = tags.iter().map(String::as_str).collect();
            BlockProps::solid(hardness, "pickaxe", tier, drop, &tags)
        }
        Some("wood") => {
            let group = if s.ends_with("planks") {
                "planks"
            } else {
                "logs"
            };
            BlockProps::solid(2.0, "axe", 0, drop, &[&tag(group), &tag("mineable/axe")])
        }
        Some("dirt") => {
            let hardness = if s == "grass_block" { 0.6 } else { 0.5 };
            BlockProps::solid(
                hardness,
                "shovel",
                0,
                drop,
                &[&tag("dirt"), &tag("mineable/shovel")],
            )
        }
        Some("sand") => {
            let mut p = BlockProps::solid(
                0.5,
                "shovel",
                0,
                drop,
                &[&tag("sand"), &tag("mineable/shovel")],
            );
            p.falls = true;
            p
        }
        Some("gravel") => {
            let mut p = BlockProps::solid(0.6, "shovel", 0, drop, &[&tag("mineable/shovel")]);
            p.falls = true;
            p
        }
        _ => BlockProps::solid(1.5, "pickaxe", 0, id.to_string(), &[]),
    }
}

/// O bloco está ao alcance das mãos de quem está em `pos` (pés)? No plano, até [`MINE_REACH_M`]
/// (+ 5 cm) do centro do bloco; na vertical, de 2 blocos abaixo dos pés até 2 acima.
pub(crate) fn in_reach(pos: &Vec3, key: (i64, i64, i64)) -> bool {
    let center = block_center(key);
    pos.distance_xz(&center) <= MINE_REACH_M + 0.05
        && center.y >= pos.y - 1.5 - 1e-9
        && center.y <= pos.y + 2.5 + 1e-9
}

// ----------------------------------------------------------------------
// Ações longas do companheiro
// ----------------------------------------------------------------------

/// `break_block` em andamento.
#[derive(Debug, Clone, PartialEq)]
pub(crate) struct BreakBlockJob {
    pub key: (i64, i64, i64),
    pub block: String,
    pub collect: bool,
    /// Só abrir passagem: sem a ferramenta certa, quebra assim mesmo (sem drop).
    pub any_tool: bool,
    pub started: bool,
    pub break_ms: i64,
    pub tool: String,
    pub wear: bool,
}

impl BreakBlockJob {
    /// `data` do `companion.action_finished` (`reason` `None` = sucesso).
    pub(crate) fn finish_data(&self, reason: Option<&str>) -> HashMap<String, Value> {
        let mut d = data([
            ("action", Value::from("break_block")),
            ("success", Value::from(reason.is_none())),
            ("block", Value::from(self.block.as_str())),
            ("position", Value::from(corner(self.key))),
            ("tool", Value::from(self.tool.as_str())),
        ]);
        if let Some(r) = reason {
            d.insert("reason".into(), Value::from(r));
            d.insert("drop".into(), Value::from(""));
            d.insert("collected".into(), Value::from(false));
        }
        d
    }
}

/// `walk` do companheiro em andamento.
#[derive(Debug, Clone, PartialEq)]
pub(crate) struct CompanionWalkJob {
    pub points: Vec<Vec3>,
    pub next: usize,
    pub arrive_m: f64,
    pub speed: f64,
    pub elapsed_ms: i64,
    pub stall_ms: i64,
    pub best: f64,
}

impl CompanionWalkJob {
    /// `data` do `companion.action_finished` (`reason` `None` = sucesso).
    pub(crate) fn finish_data(&self, pos: &Vec3, reason: Option<&str>) -> HashMap<String, Value> {
        let mut d = data([
            ("action", Value::from("walk")),
            ("success", Value::from(reason.is_none())),
            ("position", Value::from(*pos)),
            ("reached", Value::from(self.next)),
            ("points", Value::from(self.points.len())),
        ]);
        if let Some(r) = reason {
            d.insert("reason".into(), Value::from(r));
        }
        d
    }
}

/// Por que o corpo não entra numa coluna.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum StandError {
    /// Parede (mais de 1 bloco de altura ou sem espaço para a cabeça).
    Wall,
    /// Queda maior que [`WALK_MAX_DROP`] ou perigo (lava, fogo...).
    Unsafe,
}

impl MockWorld {
    // ---- grade ----------------------------------------------------------------------------------

    /// Bloco na célula (`None` = ar): o do mapa ou o chão implícito abaixo de y = 64 que ainda não
    /// foi quebrado.
    pub(crate) fn block_at(&self, key: (i64, i64, i64)) -> Option<String> {
        if let Some(b) = self.blocks.get(&key) {
            return Some(b.clone());
        }
        ((key.1 as f64) < GROUND_Y && !self.dug.contains(&key))
            .then(|| ground_block(key.1).to_string())
    }

    /// A célula colide (bloco sólido)?
    pub(crate) fn solid_at(&self, key: (i64, i64, i64)) -> bool {
        self.block_at(key).is_some_and(|id| block_props(&id).solid)
    }

    /// A célula fere?
    fn dangerous_at(&self, key: (i64, i64, i64)) -> bool {
        self.block_at(key)
            .is_some_and(|id| block_props(&id).dangerous)
    }

    /// Tira o bloco da célula (o chão implícito fica lembrado como cavado). Devolve o que havia.
    pub(crate) fn remove_block(&mut self, key: (i64, i64, i64)) -> Option<String> {
        let previous = self.block_at(key);
        self.blocks.remove(&key);
        if (key.1 as f64) < GROUND_Y {
            self.dug.insert(key);
        }
        self.world_dirty = true;
        previous
    }

    /// Põe um bloco na célula. Devolve o que havia.
    pub(crate) fn put_block(&mut self, key: (i64, i64, i64), id: &str) -> Option<String> {
        let previous = self.block_at(key);
        self.blocks.insert(key, id.to_string());
        self.world_dirty = true;
        previous
    }

    /// Altura (bloco dos pés) em que o corpo fica ao entrar na coluna de `(x, z)` vindo com os pés
    /// no bloco `feet`: sobe 1 se precisar, cai até [`WALK_MAX_DROP`].
    pub(crate) fn stand_level(&self, x: f64, z: f64, feet: i64) -> Result<i64, StandError> {
        let (bx, bz) = (x.floor() as i64, z.floor() as i64);
        let free = |y: i64| !self.solid_at((bx, y, bz));
        let mut y = feet;
        if !free(y) {
            if free(y + 1) && free(y + 2) {
                y += 1;
            } else {
                return Err(StandError::Wall);
            }
        } else if !free(y + 1) {
            return Err(StandError::Wall);
        }
        let mut fall = 0;
        while free(y - 1) {
            fall += 1;
            if fall > WALK_MAX_DROP {
                return Err(StandError::Unsafe);
            }
            y -= 1;
        }
        if [y - 1, y, y + 1]
            .iter()
            .any(|&cy| self.dangerous_at((bx, cy, bz)))
        {
            return Err(StandError::Unsafe);
        }
        Ok(y)
    }

    /// Bloco dos pés de quem está em `pos`.
    fn feet_of(pos: &Vec3) -> i64 {
        (pos.y + 1e-6).floor() as i64
    }

    /// Sem apoio debaixo dos pés (bloco quebrado), a entidade cai até o próximo bloco sólido (no
    /// máximo 64 blocos).
    fn settle(&self, e: &mut Entity) {
        let (bx, bz) = (e.pos.x.floor() as i64, e.pos.z.floor() as i64);
        let feet = Self::feet_of(&e.pos);
        let mut y = feet;
        while y > feet - 64 && !self.solid_at((bx, y - 1, bz)) {
            y -= 1;
        }
        if y != feet && y > feet - 64 {
            e.pos.y = y as f64;
        }
    }

    // ---- GetBlocks ------------------------------------------------------------------------------

    /// `World.GetBlocks` (protocolo 1.8).
    pub(crate) fn cmd_get_blocks(&mut self, r: GetBlocksRequest) -> Outcome {
        let (Some(min), Some(max)) = (r.min.as_ref(), r.max.as_ref()) else {
            return Err(invalid("GetBlocks exige `min` e `max`"));
        };
        if !min.is_finite() || !max.is_finite() {
            return Err(invalid("GetBlocks: `min`/`max` com valores não finitos"));
        }
        let world = r.world.trim();
        let loaded = world.is_empty() || world == WORLD_NAME;
        if !loaded && !WORLDS.contains(&world) {
            return Err(fail(
                ResultCode::NotFound,
                format!("mundo não encontrado: {world}"),
            ));
        }
        let axis = |a: f64, b: f64| {
            let (a, b) = (a.floor(), b.floor());
            (a.min(b), a.max(b))
        };
        let (x0, x1) = axis(min.x, max.x);
        let (y0, y1) = axis(min.y, max.y);
        let (z0, z1) = axis(min.z, max.z);
        let span = |lo: f64, hi: f64| hi - lo + 1.0;
        let volume = span(x0, x1) * span(y0, y1) * span(z0, z1);
        if volume > MAX_BLOCKS_CELLS as f64 {
            return Err(invalid(format!(
                "GetBlocks: região de {volume} células; o máximo é {MAX_BLOCKS_CELLS} por pedido"
            )));
        }
        let (x0, x1, y0, y1, z0, z1) = (
            x0 as i64, x1 as i64, y0 as i64, y1 as i64, z0 as i64, z1 as i64,
        );
        let mut palette: Vec<String> = vec![AIR_ID.to_string()];
        let mut index: HashMap<String, u32> = HashMap::from([(AIR_ID.to_string(), 0)]);
        let mut cells = Vec::with_capacity(volume as usize);
        for y in y0..=y1 {
            for z in z0..=z1 {
                for x in x0..=x1 {
                    let id = if loaded {
                        self.block_at((x, y, z))
                            .unwrap_or_else(|| AIR_ID.to_string())
                    } else {
                        String::new()
                    };
                    let i = match index.get(&id) {
                        Some(i) => *i,
                        None => {
                            let i = u32::try_from(palette.len()).unwrap_or(u32::MAX);
                            index.insert(id.clone(), i);
                            palette.push(id);
                            i
                        }
                    };
                    cells.push(i);
                }
            }
        }
        let info = if r.include_info {
            palette
                .iter()
                .map(|id| block_props(id).to_info(id))
                .collect()
        } else {
            Vec::new()
        };
        let size = |lo: i64, hi: i64| i32::try_from(hi - lo + 1).unwrap_or(i32::MAX);
        Ok(ok_payload(Payload::Blocks(BlocksResponse {
            world: if world.is_empty() {
                WORLD_NAME.to_string()
            } else {
                world.to_string()
            },
            origin: Some(corner((x0, y0, z0))),
            size_x: size(x0, x1),
            size_y: size(y0, y1),
            size_z: size(z0, z1),
            palette,
            cells,
            info,
        })))
    }

    // ---- break_block ----------------------------------------------------------------------------

    /// Monta o `break_block` (`Err` = pedido recusado: posição inválida ou ar → `NOT_FOUND`).
    pub(crate) fn break_block_job(
        &self,
        r: &CompanionBreakBlock,
    ) -> Result<BreakBlockJob, CommandResult> {
        let p = r
            .position
            .as_ref()
            .ok_or_else(|| invalid("break_block exige `position`"))?;
        if !p.is_finite() {
            return Err(invalid("break_block: `position` com valores não finitos"));
        }
        let key = crate::world::block_key(p);
        let block = self.block_at(key).ok_or_else(|| {
            fail(
                ResultCode::NotFound,
                format!("não há bloco em ({}, {}, {})", key.0, key.1, key.2),
            )
        })?;
        Ok(BreakBlockJob {
            key,
            block,
            collect: r.collect,
            any_tool: r.any_tool,
            started: false,
            break_ms: MINE_BREAK_MS,
            tool: String::new(),
            wear: false,
        })
    }

    /// Resposta do `break_block` aceito.
    pub(crate) fn break_block_reply(job: &BreakBlockJob) -> CommandResult {
        ok_reply(
            format!("quebrando {}", job.block),
            data([
                ("action", Value::from("break_block")),
                ("accepted", Value::from(true)),
                ("block", Value::from(job.block.as_str())),
                ("position", Value::from(corner(job.key))),
            ]),
            None,
        )
    }

    /// Termina a ação longa `action` do companheiro com `d` em `companion.action_finished`.
    fn end_primitive(&mut self, e: &mut Entity, action: &str, d: HashMap<String, Value>) {
        e.behavior = e.idle_behavior.clone();
        e.vel = Vec3::new(0.0, e.vy, 0.0);
        if e.kind == Kind::Companion && e.action.as_deref() == Some(action) {
            e.action = None;
            self.push_event("companion.action_finished", Some(&e.id), None, d, None);
        }
    }

    fn task_progress(
        &mut self,
        id: &str,
        action: &str,
        step: &str,
        detail: &str,
        progress: Option<f64>,
    ) {
        let mut d = data([
            ("action", Value::from(action)),
            ("step", Value::from(step)),
            ("detail", Value::from(detail)),
        ]);
        if let Some(p) = progress {
            d.insert("progress".into(), Value::from(p.clamp(0.0, 1.0)));
        }
        self.push_event(COMPANION_TASK_PROGRESS, Some(id), None, d, None);
    }

    /// Um tick do `break_block`.
    pub(crate) fn tick_break_block(&mut self, e: &mut Entity, mut job: BreakBlockJob, dt: i64) {
        let Some(block) = self.block_at(job.key) else {
            let d = job.finish_data(Some("no_block"));
            self.end_primitive(e, "break_block", d);
            return;
        };
        job.block = block.clone();
        let props = block_props(&block);
        if props.hardness < 0.0 {
            let d = job.finish_data(Some("unbreakable"));
            self.end_primitive(e, "break_block", d);
            return;
        }
        if !in_reach(&e.pos, job.key) {
            let d = job.finish_data(Some("too_far"));
            self.end_primitive(e, "break_block", d);
            return;
        }
        let center = block_center(job.key);
        if !job.started {
            let gear = e.gear.get_or_insert_with(CompanionGear::default);
            if props.tier > 0 {
                let need = props.tier - 1;
                let held = hold_pickaxe_for(gear, need);
                if !held && !job.any_tool {
                    let mut d = job.finish_data(Some("missing_tool"));
                    d.insert("needed".into(), Value::from(pickaxe_for_tier(need)));
                    self.end_primitive(e, "break_block", d);
                    return;
                }
                job.wear = held;
                if held {
                    job.tool = gear
                        .main_hand
                        .as_ref()
                        .map(|i| i.id.clone())
                        .unwrap_or_default();
                }
            } else if !props.tool.is_empty() {
                let held = gear
                    .main_hand
                    .as_ref()
                    .filter(|i| i.is(props.tool))
                    .map(|i| i.id.clone());
                let carried = held.or_else(|| {
                    gear.off_hand
                        .iter()
                        .chain(gear.backpack.iter())
                        .find(|i| i.is(props.tool))
                        .map(|i| i.id.clone())
                });
                if let Some(id) = carried {
                    if gear.main_hand.as_ref().is_some_and(|m| m.id == id)
                        || gear.equip(&id, "main").is_ok()
                    {
                        job.wear = true;
                        job.tool = id;
                    }
                }
            }
            if job.collect
                && !props.drop.is_empty()
                && !gear.fits(&InvItem::from_id(&props.drop, "", 1))
            {
                let d = job.finish_data(Some("inventory_full"));
                self.end_primitive(e, "break_block", d);
                return;
            }
            e.vel = Vec3::new(0.0, e.vy, 0.0);
            e.face_towards(&center);
            job.started = true;
            job.break_ms = MINE_BREAK_MS;
            let id = e.id.clone();
            self.task_progress(&id, "break_block", "quebrando", &block, Some(0.0));
            e.behavior = Behavior::BreakBlock(Box::new(job));
            return;
        }
        e.animation = Some(Animation {
            name: "mine".to_string(),
            remaining_ms: Some(250),
        });
        job.break_ms -= dt;
        if job.break_ms > 0 {
            e.behavior = Behavior::BreakBlock(Box::new(job));
            return;
        }
        // Quebrou: o bloco some, a ferramenta gasta 1 e o drop vai para a mochila ou o chão.
        self.remove_block(job.key);
        if job.wear {
            if let Some(gear) = e.gear.as_mut() {
                gear.wear_main_hand();
            }
        }
        self.emit_sound("mock:block.break", center, 0.6, Some(&e.id), "block", None);
        let mut collected = false;
        let drops = !props.drop.is_empty() && (props.tier <= 0 || !job.tool.is_empty());
        if drops {
            if job.collect {
                collected = e
                    .gear
                    .get_or_insert_with(CompanionGear::default)
                    .store(InvItem::from_id(&props.drop, "", 1))
                    .is_some();
            }
            if !collected {
                self.pt_drop_item(&props.drop, 1, &center);
            }
        }
        self.settle(e);
        let mut d = job.finish_data(None);
        let drop = if !drops {
            String::new()
        } else {
            format!("{} x1", props.drop)
        };
        d.insert("drop".into(), Value::from(drop));
        d.insert("collected".into(), Value::from(collected));
        self.end_primitive(e, "break_block", d);
    }

    // ---- walk -----------------------------------------------------------------------------------

    /// Monta o `walk` do companheiro (`Err` = pedido inválido).
    pub(crate) fn walk_job(r: CompanionWalk) -> Result<CompanionWalkJob, CommandResult> {
        if r.points.is_empty() {
            return Err(invalid("walk exige ao menos um ponto em `points`"));
        }
        if r.points.iter().any(|p| !p.is_finite()) {
            return Err(invalid("walk: `points` com valores não finitos"));
        }
        for (v, field) in [(r.arrive_m, "arrive_m"), (r.speed, "speed")] {
            if !(v.is_finite() && v >= 0.0) {
                return Err(invalid(format!(
                    "walk: `{field}` deve ser um número finito >= 0"
                )));
            }
        }
        Ok(CompanionWalkJob {
            points: r.points,
            next: 0,
            arrive_m: if r.arrive_m > 0.0 {
                r.arrive_m
            } else {
                WALK_DEFAULT_ARRIVE_M
            },
            speed: if r.speed > 0.0 { r.speed } else { 1.0 },
            elapsed_ms: 0,
            stall_ms: 0,
            best: f64::MAX,
        })
    }

    /// Um tick do `walk` do companheiro.
    pub(crate) fn tick_companion_walk(
        &mut self,
        e: &mut Entity,
        mut job: CompanionWalkJob,
        dt: i64,
    ) {
        job.elapsed_ms += dt;
        let total = job.points.len();
        while job.next < total {
            let last = job.next + 1 == total;
            let radius = if last { job.arrive_m } else { WALK_WAYPOINT_M };
            let p = &job.points[job.next];
            if e.pos.distance_xz(p) > radius + 1e-9 || (e.pos.y - p.y).abs() > WALK_POINT_DY_M {
                break;
            }
            job.next += 1;
            job.best = f64::MAX;
            job.stall_ms = 0;
            let reached = job.next;
            let id = e.id.clone();
            self.task_progress(
                &id,
                "walk",
                "ponto",
                &format!("{reached}/{total}"),
                Some(reached as f64 / total as f64),
            );
        }
        if job.next >= total {
            let d = job.finish_data(&e.pos, None);
            self.end_primitive(e, "walk", d);
            return;
        }
        if job.elapsed_ms > WALK_TIMEOUT_MS {
            let d = job.finish_data(&e.pos, Some("timeout"));
            self.end_primitive(e, "walk", d);
            return;
        }
        let target = job.points[job.next];
        let dist = e.pos.distance_xz(&target);
        if dist < job.best - STALL_EPS_M {
            job.best = dist;
            job.stall_ms = 0;
        } else {
            job.stall_ms += dt;
            if job.stall_ms >= WALK_STUCK_MS {
                let d = job.finish_data(&e.pos, Some("stuck"));
                self.end_primitive(e, "walk", d);
                return;
            }
        }
        if dist > 1e-9 {
            let dts = dt as f64 / 1000.0;
            let speed = e.speed * job.speed;
            let step = (speed * dts).min(dist);
            let dir = Vec3::new(
                (target.x - e.pos.x) / dist,
                0.0,
                (target.z - e.pos.z) / dist,
            );
            let (yaw, _) = yaw_pitch_towards(&Vec3::ZERO, &dir);
            e.yaw = yaw;
            e.pitch = 0.0;
            let (nx, nz) = (e.pos.x + dir.x * step, e.pos.z + dir.z * step);
            match self.stand_level(nx, nz, Self::feet_of(&e.pos)) {
                Ok(y) => {
                    e.pos = Vec3::new(nx, y as f64, nz);
                    e.vel = Vec3::new(dir.x * speed, e.vy, dir.z * speed);
                }
                Err(StandError::Unsafe) => {
                    let d = job.finish_data(&e.pos, Some("unsafe"));
                    self.end_primitive(e, "walk", d);
                    return;
                }
                Err(StandError::Wall) => {
                    e.vel = Vec3::new(0.0, e.vy, 0.0);
                }
            }
        }
        e.behavior = Behavior::Walk(Box::new(job));
    }
}
