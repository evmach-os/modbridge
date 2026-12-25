//! Protocolo 1.6: fabricar, colocar e aparência do companheiro simulado (e o terreno do mapa).
//!
//! Versão simplificada e determinística do contrato 1.6 (o Minecraft faz o mesmo no mundo de
//! verdade). Tudo acontece na grade de blocos do mock (`MockWorld::blocks`; o chão abaixo de
//! y = 64 é implícito):
//!
//! - **Terreno** ([`add_terrain`]): além do paredão de pedra com minérios em x = 10, o mundo tem
//!   uma parede de "caverna" em x = -31 (z 20..25, y 64..66, cobre e carvão), uma parede de
//!   "ravina" em x = -27 (z -29..-24, y 64..66, ferro e carvão) e um bosque com três árvores
//!   (`mock:oak_log`, y 64..66) em (-18, 14), (-21, 17) e (-17, 19) — todos longe do spawn.
//! - **`craft`** (na hora): receitas fixas ([`RECIPES`]) — tábuas (1 tronco → 4), gravetos
//!   (2 tábuas → 4), mesa de trabalho (4 tábuas), picareta de madeira (3 tábuas + 2 gravetos) e de
//!   pedra (3 pedregulhos + 2 gravetos), as duas na mesa, e tocha (1 carvão + 1 graveto → 4). Usa
//!   só o que carrega (não fabrica os intermediários). Receita 3x3: mesa da grade a até 4 blocos
//!   (`table = "nearby"`) ou a que ele carrega (coloca e recolhe: `table = "placed"`). O fim sai
//!   logo em `companion.action_finished` (`action = "craft"`, `item`, `crafted` = `"id xN"`,
//!   `table`; na falha `reason` = `missing_materials` + `missing` (lista `"id xN"`),
//!   `unknown_recipe` ou `inventory_full`).
//! - **`place`** (na hora): põe na grade um bloco que ele carrega (sem `position` = 1 m à frente
//!   dele, no chão); com `pick_up_after` recolhe de volta (nada muda). Fim em
//!   `companion.action_finished` (`action = "place"`, `block`, `position` = canto do bloco,
//!   `picked_up`; falha `missing_item` ou `occupied`). Protocolo 1.8: `face` (`up`, `down`,
//!   `north`, `south`, `east`, `west` ou vazio; outra → `INVALID_ARGUMENT`) só é validada e volta
//!   em `face`; ocupado = bloco não substituível (o chão cavado aceita bloco).
//! - **Aposentadas no protocolo 1.8**: `explore`, `obtain` e `staircase` (o core responde
//!   `UNIMPLEMENTED`; procurar, obter e cavar escada são decisões do host, montadas com
//!   `get_blocks` + `break_block` + `place` + `walk`, módulo `blocks`).
//! - **`expression`** (na hora): guarda a face forçada (`duration_ms` 0 = até mudar; `auto` volta
//!   ao automático), a antena (`on`, `off`, `blink`; padrão `off`) e as cores do corpo (`skin`:
//!   um nome de [`SKINS`]; `default` volta ao padrão, azul; persistem) e as reflete em
//!   `EntityState.extra` (`face`, `antenna`, `skin` — `""` no padrão — e `powered` = true: o
//!   companheiro do mock nunca desliga). Face automática: atacando → `angry`; vida < 35% → `sad`; seguindo → `happy`;
//!   quebrando um bloco (`break_block`) → `focused`; senão `neutral`.

use std::collections::HashMap;

use mb_proto::data;
use mb_proto::v1::{
    CommandResult, CompanionCraft, CompanionExpression, CompanionPlace, ResultCode, Value, Vec3,
};

use crate::commands::{fail, ok_reply};
use crate::gear::{
    CompanionGear, NEEDED_PICKAXE, block_category, block_center, is_pickaxe, short_id,
};
use crate::player_tasks::PLACE_FACES;
use crate::world::{Entity, GROUND_Y, InvItem, MockWorld, block_key, look_vector};

/// Alcance da mesa de trabalho para receitas 3x3 (4 blocos, até o centro do bloco).
pub const CRAFT_TABLE_RANGE_M: f64 = 4.5;
/// Fração da vida abaixo da qual a expressão automática é `sad`.
pub const SAD_HEALTH_FRACTION: f64 = 0.35;
/// Faces aceitas pela ação `expression` (além de `auto`).
pub const FACES: &[&str] = &[
    "neutral",
    "happy",
    "angry",
    "resting",
    "thinking",
    "focused",
    "surprised",
    "hurt",
    "sad",
    "love",
    "talking",
];
/// Estados da antena aceitos pela ação `expression`.
pub const ANTENNA_STATES: &[&str] = &["on", "off", "blink"];
/// Paletas de cores do corpo aceitas pela ação `expression` (além de `default`, que volta ao
/// padrão, azul).
pub const SKINS: &[&str] = &[
    "azul", "vermelho", "verde", "amarelo", "roxo", "laranja", "rosa", "grafite",
];

const TABLE_ID: &str = "mock:crafting_table";
const WOODEN_PICKAXE_ID: &str = "mock:item/wooden_pickaxe";
const STONE_PICKAXE_ID: &str = "mock:item/stone_pickaxe";
const TORCH_ID: &str = "mock:item/torch";
const DAGGER_ID: &str = "mock:item/iron_dagger";

// ----------------------------------------------------------------------
// Receitas
// ----------------------------------------------------------------------

/// Ingrediente de receita (casa pelo nome curto do ID).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Ingredient {
    Log,
    Planks,
    Stick,
    Cobblestone,
    Coal,
    /// Complemento do 1.9: o minério do veio (`mock:ore`).
    Ore,
}

impl Ingredient {
    /// O item `id` serve como este ingrediente?
    pub fn matches(self, id: &str) -> bool {
        let s = short_id(id);
        match self {
            Ingredient::Log => {
                s == "log" || s.ends_with("_log") || s.ends_with("_wood") || s.ends_with("_stem")
            }
            Ingredient::Planks => s == "planks" || s.ends_with("_planks"),
            Ingredient::Stick => s == "stick",
            Ingredient::Cobblestone => {
                matches!(s, "cobblestone" | "cobbled_deepslate" | "blackstone")
            }
            Ingredient::Coal => matches!(s, "coal" | "charcoal"),
            Ingredient::Ore => s == "ore",
        }
    }

    /// ID usado na lista `missing`.
    pub fn id(self) -> &'static str {
        match self {
            Ingredient::Log => "mock:oak_log",
            Ingredient::Planks => "mock:oak_planks",
            Ingredient::Stick => "mock:item/stick",
            Ingredient::Cobblestone => "mock:cobblestone",
            Ingredient::Coal => "mock:coal",
            Ingredient::Ore => crate::rpg::ORE_ITEM,
        }
    }
}

/// Receita fixa do mock.
#[derive(Debug)]
pub(crate) struct Recipe {
    /// ID do item fabricado.
    pub output: &'static str,
    /// Quantos itens saem de uma fabricação.
    pub yields: i32,
    /// Receita 3x3 (precisa de mesa de trabalho).
    pub table: bool,
    /// Ingredientes de uma fabricação.
    pub inputs: &'static [(Ingredient, i32)],
    /// Complemento do 1.9: estação exigida (`extra.station` de um objeto; `""` = nenhuma).
    pub station: &'static str,
}

/// Receitas conhecidas pelo mock.
pub(crate) const RECIPES: &[Recipe] = &[
    Recipe {
        output: "mock:oak_planks",
        yields: 4,
        table: false,
        inputs: &[(Ingredient::Log, 1)],
        station: "",
    },
    Recipe {
        output: "mock:item/stick",
        yields: 4,
        table: false,
        inputs: &[(Ingredient::Planks, 2)],
        station: "",
    },
    Recipe {
        output: TABLE_ID,
        yields: 1,
        table: false,
        inputs: &[(Ingredient::Planks, 4)],
        station: "",
    },
    Recipe {
        output: WOODEN_PICKAXE_ID,
        yields: 1,
        table: true,
        inputs: &[(Ingredient::Planks, 3), (Ingredient::Stick, 2)],
        station: "",
    },
    Recipe {
        output: STONE_PICKAXE_ID,
        yields: 1,
        table: true,
        inputs: &[(Ingredient::Cobblestone, 3), (Ingredient::Stick, 2)],
        station: "",
    },
    Recipe {
        output: TORCH_ID,
        yields: 4,
        table: false,
        inputs: &[(Ingredient::Coal, 1), (Ingredient::Stick, 1)],
        station: "",
    },
    // Complemento do 1.9: receita de forja (o minério do veio `mock:ore_vein`).
    Recipe {
        output: DAGGER_ID,
        yields: 1,
        table: false,
        inputs: &[(Ingredient::Ore, 1)],
        station: "forge",
    },
];

/// Receita do item pedido: mesmo nome curto (`"minecraft:stick"` → graveto) ou fim do nome
/// (`"planks"` → tábuas de carvalho, `"pickaxe"` → picareta de madeira).
pub(crate) fn recipe_for(item: &str) -> Option<&'static Recipe> {
    let s = short_id(item.trim()).to_ascii_lowercase();
    if s.is_empty() {
        return None;
    }
    let suffix = format!("_{s}");
    RECIPES
        .iter()
        .find(|r| short_id(r.output) == s)
        .or_else(|| {
            RECIPES
                .iter()
                .find(|r| short_id(r.output).ends_with(&suffix))
        })
}

/// Falha de fabricação.
#[derive(Debug, Clone, PartialEq)]
pub(crate) enum CraftError {
    /// O mock não conhece a receita.
    Unknown,
    /// Falta material (lista `"id xN"`).
    Missing(Vec<String>),
    /// O resultado não cabe.
    Full,
}

impl CraftError {
    /// `reason` do evento.
    pub fn reason(&self) -> &'static str {
        match self {
            CraftError::Unknown => "unknown_recipe",
            CraftError::Missing(_) => "missing_materials",
            CraftError::Full => "inventory_full",
        }
    }
}

/// Itens nas mãos e na mochila (a armadura não entra em receitas).
fn carried(gear: &CompanionGear) -> impl Iterator<Item = &InvItem> {
    gear.main_hand
        .iter()
        .chain(gear.off_hand.iter())
        .chain(gear.backpack.iter())
}

/// Quantas unidades do ingrediente ele carrega.
pub(crate) fn count_of(gear: &CompanionGear, ing: Ingredient) -> i32 {
    carried(gear)
        .filter(|i| ing.matches(&i.id))
        .map(|i| i.count)
        .sum()
}

/// Tira `n` unidades do ingrediente (de qualquer ID que case).
fn take_of(gear: &mut CompanionGear, ing: Ingredient, mut n: i32) {
    let mut ids: Vec<String> = Vec::new();
    for item in carried(gear) {
        if ing.matches(&item.id) && !ids.contains(&item.id) {
            ids.push(item.id.clone());
        }
    }
    for id in ids {
        if n <= 0 {
            break;
        }
        if let Some(taken) = gear.take(&id, n) {
            n -= taken.count;
        }
    }
}

fn carries_table(gear: &CompanionGear) -> bool {
    carried(gear).any(|i| short_id(&i.id) == "crafting_table")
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

/// Segura na mão principal a melhor picareta que carrega, se ela for de nível >= `need`.
pub(crate) fn hold_pickaxe_for(gear: &mut CompanionGear, need: i32) -> bool {
    let best = carried(gear)
        .filter_map(|i| pickaxe_tier(&i.id).map(|t| (t, i.id.clone())))
        .max_by_key(|(t, _)| *t);
    match best {
        Some((tier, id)) if tier >= need => {
            gear.main_hand.as_ref().is_some_and(|m| m.id == id) || gear.equip(&id, "main").is_ok()
        }
        _ => false,
    }
}

/// Picareta que falta para o nível (`needed` do evento).
pub(crate) fn pickaxe_for_tier(tier: i32) -> &'static str {
    match tier {
        t if t >= 2 => "iron_pickaxe",
        1 => "stone_pickaxe",
        _ => NEEDED_PICKAXE,
    }
}

/// Fabrica `crafts` vezes a receita só com o que carrega (sem fabricar intermediários).
/// Devolve `(quantidade fabricada, mesa)`, com mesa = `none` (receita 2x2), `nearby` ou
/// `placed` (a que ele carrega: coloca, usa e recolhe).
pub(crate) fn craft_exact(
    gear: &mut CompanionGear,
    recipe: &Recipe,
    crafts: i32,
    table_nearby: bool,
) -> Result<(i32, &'static str), CraftError> {
    let crafts = crafts.max(1);
    let mut missing = Vec::new();
    for &(ing, per) in recipe.inputs {
        let need = per * crafts;
        let have = count_of(gear, ing);
        if have < need {
            missing.push(format!("{} x{}", ing.id(), need - have));
        }
    }
    let table = if !recipe.table {
        "none"
    } else if table_nearby {
        "nearby"
    } else if carries_table(gear) {
        "placed"
    } else {
        missing.push(format!("{TABLE_ID} x1"));
        "none"
    };
    if !missing.is_empty() {
        return Err(CraftError::Missing(missing));
    }
    let mut g = gear.clone();
    for &(ing, per) in recipe.inputs {
        take_of(&mut g, ing, per * crafts);
    }
    let made = recipe.yields * crafts;
    if g.store(InvItem::from_id(recipe.output, "", made)).is_none() {
        return Err(CraftError::Full);
    }
    *gear = g;
    Ok((made, table))
}

// ----------------------------------------------------------------------
// Terreno e lugares
// ----------------------------------------------------------------------

/// Põe na grade o bosque, a caverna e a ravina (o paredão de x = 10 já existe). Fica tudo longe
/// do spawn e das casas dos NPCs.
pub(crate) fn add_terrain(blocks: &mut HashMap<(i64, i64, i64), String>) {
    // Bosque: três árvores (troncos de 3 blocos).
    for (x, z) in [(-18, 14), (-21, 17), (-17, 19)] {
        for y in 64..=66 {
            blocks.insert((x, y, z), "mock:oak_log".to_string());
        }
    }
    // Entrada de caverna: parede de pedra com cobre e carvão à vista.
    for z in 20..=25 {
        for y in 64..=66 {
            blocks.insert((-31, y, z), "mock:stone".to_string());
        }
    }
    blocks.insert((-31, 65, 22), "mock:copper_ore".to_string());
    blocks.insert((-31, 64, 24), "mock:coal_ore".to_string());
    // Ravina: parede de pedra com ferro e carvão à vista.
    for z in -29..=-24 {
        for y in 64..=66 {
            blocks.insert((-27, y, z), "mock:stone".to_string());
        }
    }
    blocks.insert((-27, 64, -27), "mock:iron_ore".to_string());
    blocks.insert((-27, 65, -25), "mock:iron_ore".to_string());
    blocks.insert((-27, 64, -28), "mock:coal_ore".to_string());
}

/// Nível de picareta que o bloco pede: pedra e carvão 0 (madeira); ferro, cobre e lápis 1
/// (pedra); ouro, diamante, esmeralda e redstone 2 (ferro). `None` = sai na mão.
pub(crate) fn tier_needed(block: &str) -> Option<i32> {
    let s = short_id(block);
    match block_category(s) {
        Some("stone") => Some(0),
        Some("ore") => {
            let metal = s
                .strip_suffix("_ore")
                .map(|o| o.strip_prefix("deepslate_").unwrap_or(o));
            Some(match metal {
                Some("iron" | "copper" | "lapis") => 1,
                Some("gold" | "diamond" | "emerald" | "redstone") => 2,
                _ => 0,
            })
        }
        _ => None,
    }
}

/// Mensagem de argumento inválido.
fn invalid(message: impl Into<String>) -> CommandResult {
    fail(ResultCode::InvalidArgument, message)
}

fn companion_not_found(id: &str) -> CommandResult {
    fail(
        ResultCode::NotFound,
        format!("companheiro não encontrado: {id}"),
    )
}

// ----------------------------------------------------------------------
// Aparência
// ----------------------------------------------------------------------

/// Face mostrada agora: a forçada pela ação `expression` ou a automática.
pub(crate) fn current_face(e: &Entity) -> String {
    match &e.forced_face {
        Some((face, _)) => face.clone(),
        None => auto_face(e).to_string(),
    }
}

/// Face automática pelo estado e pela ação atual.
fn auto_face(e: &Entity) -> &'static str {
    match e.action.as_deref() {
        Some("attack") => "angry",
        _ if e.max_health > 0.0 && e.health < e.max_health * SAD_HEALTH_FRACTION => "sad",
        Some("follow") => "happy",
        Some("break_block") => "focused",
        _ => "neutral",
    }
}

/// Conta o tempo da face forçada; no fim volta ao automático.
pub(crate) fn tick_face(e: &mut Entity, dt: i64) {
    let expired = match e.forced_face.as_mut() {
        Some((_, Some(left))) => {
            *left -= dt;
            *left <= 0
        }
        _ => false,
    };
    if expired {
        e.forced_face = None;
    }
}

// ----------------------------------------------------------------------
// Execução no mundo
// ----------------------------------------------------------------------

impl MockWorld {
    /// Há mesa de trabalho na grade a até [`CRAFT_TABLE_RANGE_M`] de `pos`?
    fn table_near(&self, pos: &Vec3) -> bool {
        self.blocks.iter().any(|(k, b)| {
            short_id(b) == "crafting_table" && block_center(*k).distance(pos) <= CRAFT_TABLE_RANGE_M
        })
    }

    // ------------------------------------------------------------------
    // Ações imediatas: craft, place, expression
    // ------------------------------------------------------------------

    /// `ControlCompanion.craft` (protocolo 1.6): fabrica na hora e publica o fim em
    /// `companion.action_finished`. `Err` = pedido inválido.
    pub(crate) fn companion_craft(
        &mut self,
        id: &str,
        r: &CompanionCraft,
    ) -> Result<(), CommandResult> {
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
            .entities
            .get(id)
            .map(|e| e.pos.clone())
            .ok_or_else(|| companion_not_found(id))?;
        let table_nearby = self.table_near(&pos);
        let recipe = recipe_for(&item);
        // Complemento do 1.9: a estação pedida (ou a mais perto que serve).
        let station = match recipe {
            Some(rec) => self.craft_station(&pos, &r.station, rec.station),
            None => Ok(""),
        };
        let station = match station {
            Ok(st) => st,
            Err(reason) => {
                let d = data([
                    ("action", Value::from("craft")),
                    ("item", Value::from(item.as_str())),
                    ("success", Value::from(false)),
                    ("reason", Value::from(reason)),
                    ("station", Value::from(r.station.trim())),
                ]);
                self.push_event("companion.action_finished", Some(id), None, d, None);
                return Ok(());
            }
        };
        let result = self
            .with_entity(id, |_, e| {
                let gear = e.gear.get_or_insert_with(CompanionGear::default);
                match recipe {
                    None => Err(CraftError::Unknown),
                    Some(rec) => {
                        let crafts = (count + rec.yields - 1) / rec.yields;
                        craft_exact(gear, rec, crafts, table_nearby)
                            .map(|(made, table)| (rec.output, made, table))
                    }
                }
            })
            .ok_or_else(|| companion_not_found(id))?;
        let mut d = data([
            ("action", Value::from("craft")),
            ("item", Value::from(item.as_str())),
        ]);
        match result {
            Ok((output, made, table)) => {
                d.insert("success".into(), Value::from(true));
                d.insert("crafted".into(), Value::from(format!("{output} x{made}")));
                d.insert("table".into(), Value::from(table));
                if !station.is_empty() {
                    d.insert("station".into(), Value::from(station));
                }
            }
            Err(err) => {
                d.insert("success".into(), Value::from(false));
                d.insert("reason".into(), Value::from(err.reason()));
                if let CraftError::Missing(list) = err {
                    d.insert("missing".into(), Value::from(list));
                }
            }
        }
        self.push_event("companion.action_finished", Some(id), None, d, None);
        Ok(())
    }

    /// `ControlCompanion.place` (protocolo 1.6): coloca na hora e publica o fim em
    /// `companion.action_finished`. `Err` = pedido inválido.
    pub(crate) fn companion_place(
        &mut self,
        id: &str,
        r: &CompanionPlace,
    ) -> Result<(), CommandResult> {
        let wanted = r.block.trim().to_string();
        if wanted.is_empty() {
            return Err(invalid("place exige `block`"));
        }
        // Protocolo 1.8: face do bloco de apoio (vazio = a melhor). O mock só valida e informa.
        let face = r.face.trim().to_ascii_lowercase();
        if !face.is_empty() && !PLACE_FACES.contains(&face.as_str()) {
            return Err(invalid(format!(
                "place: face desconhecida `{}` (use {} ou vazio = a melhor)",
                r.face,
                PLACE_FACES.join(", ")
            )));
        }
        let (pos, yaw, item) = self
            .entities
            .get(id)
            .map(|e| {
                let item = e
                    .gear
                    .as_ref()
                    .and_then(|g| g.find(&wanted))
                    .map(|i| i.id.clone());
                (e.pos.clone(), e.yaw, item)
            })
            .ok_or_else(|| companion_not_found(id))?;
        let key = match &r.position {
            Some(p) => {
                if !p.is_finite() {
                    return Err(invalid("place: `position` com valores não finitos"));
                }
                block_key(p)
            }
            None => {
                // À frente dele, no chão.
                let dir = look_vector(yaw, 0.0);
                block_key(&Vec3::new(pos.x + dir.x, GROUND_Y, pos.z + dir.z))
            }
        };
        let corner = Vec3::new(key.0 as f64, key.1 as f64, key.2 as f64);
        let mut d = data([
            ("action", Value::from("place")),
            ("position", Value::from(corner)),
        ]);
        if !face.is_empty() {
            d.insert("face".into(), Value::from(face.as_str()));
        }
        // Protocolo 1.8: ocupado = há bloco que não é substituível (o chão cavado vira ar).
        let occupied = self
            .block_at(key)
            .is_some_and(|b| !crate::blocks::block_props(&b).replaceable);
        let outcome = match item {
            None => Err("missing_item"),
            Some(_) if occupied => Err("occupied"),
            Some(item_id) => Ok(item_id),
        };
        match outcome {
            Err(reason) => {
                d.insert("block".into(), Value::from(wanted.as_str()));
                d.insert("success".into(), Value::from(false));
                d.insert("reason".into(), Value::from(reason));
            }
            Ok(item_id) => {
                let block = item_id.replacen(":item/", ":", 1);
                if !r.pick_up_after {
                    self.with_entity(id, |_, e| {
                        if let Some(g) = e.gear.as_mut() {
                            g.take(&item_id, 1);
                        }
                    });
                    self.put_block(key, &block);
                    // Na célula onde ele está: pula e fica em cima (torre).
                    if block_key(&pos) == key && self.is_solid(&block_center(key)) {
                        self.with_entity(id, |_, e| e.pos.y = key.1 as f64 + 1.0);
                    }
                }
                self.emit_sound(
                    "mock:block.place",
                    block_center(key),
                    0.6,
                    Some(id),
                    "block",
                    None,
                );
                d.insert("block".into(), Value::from(block));
                d.insert("success".into(), Value::from(true));
                d.insert("picked_up".into(), Value::from(r.pick_up_after));
            }
        }
        self.push_event("companion.action_finished", Some(id), None, d, None);
        Ok(())
    }

    /// `ControlCompanion.expression` (protocolo 1.6): face, antena e cores do corpo, na hora
    /// (sem evento).
    pub(crate) fn companion_expression(
        &mut self,
        id: &str,
        r: &CompanionExpression,
    ) -> Result<CommandResult, CommandResult> {
        let face = r.face.trim().to_ascii_lowercase();
        let antenna = r.antenna.trim().to_ascii_lowercase();
        let skin = r.skin.trim().to_ascii_lowercase();
        if r.duration_ms < 0 {
            return Err(invalid("expression: `duration_ms` não pode ser negativo"));
        }
        if !face.is_empty() && face != "auto" && !FACES.contains(&face.as_str()) {
            return Err(invalid(format!(
                "expression: face desconhecida: {face} (use auto, {})",
                FACES.join(", ")
            )));
        }
        if !antenna.is_empty() && !ANTENNA_STATES.contains(&antenna.as_str()) {
            return Err(invalid(format!(
                "expression: antena desconhecida: {antenna} (use on, off ou blink)"
            )));
        }
        if !skin.is_empty() && skin != "default" && !SKINS.contains(&skin.as_str()) {
            return Err(invalid(format!(
                "expression: cor desconhecida: {skin} (use default, {})",
                SKINS.join(", ")
            )));
        }
        let duration = (r.duration_ms > 0).then_some(r.duration_ms);
        let (face_now, antenna_now, skin_now) = self
            .with_entity(id, |_, e| {
                if face == "auto" {
                    e.forced_face = None;
                } else if !face.is_empty() {
                    e.forced_face = Some((face.clone(), duration));
                }
                if !antenna.is_empty() {
                    e.antenna = antenna.clone();
                }
                if skin == "default" {
                    e.skin.clear();
                } else if !skin.is_empty() {
                    e.skin = skin.clone();
                }
                (current_face(e), e.antenna.clone(), e.skin.clone())
            })
            .ok_or_else(|| companion_not_found(id))?;
        let skin_label = if skin_now.is_empty() {
            "padrão"
        } else {
            skin_now.as_str()
        };
        Ok(ok_reply(
            format!("expressão {face_now}, antena {antenna_now}, cor {skin_label}"),
            data([
                ("action", Value::from("expression")),
                ("face", Value::from(face_now)),
                ("antenna", Value::from(antenna_now)),
                ("skin", Value::from(skin_now)),
                ("duration_ms", Value::from(r.duration_ms)),
            ]),
            None,
        ))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn recipes_and_tiers() {
        assert_eq!(
            recipe_for("planks").map(|r| r.output),
            Some("mock:oak_planks")
        );
        assert_eq!(
            recipe_for("minecraft:stick").map(|r| r.output),
            Some("mock:item/stick")
        );
        assert_eq!(
            recipe_for("crafting_table").map(|r| r.output),
            Some(TABLE_ID)
        );
        assert_eq!(
            recipe_for("pickaxe").map(|r| r.output),
            Some(WOODEN_PICKAXE_ID)
        );
        assert_eq!(
            recipe_for("minecraft:stone_pickaxe").map(|r| r.output),
            Some(STONE_PICKAXE_ID)
        );
        assert!(recipe_for("diamond_sword").is_none());
        assert_eq!(tier_needed("mock:iron_ore"), Some(1));
        assert_eq!(tier_needed("mock:coal_ore"), Some(0));
        assert_eq!(tier_needed("mock:diamond_ore"), Some(2));
        assert_eq!(tier_needed("mock:oak_log"), None);
        assert_eq!(tier_needed("mock:stone"), Some(0));
        assert_eq!(pickaxe_tier("mock:item/stone_pickaxe"), Some(1));
        assert_eq!(pickaxe_tier("mock:item/stick"), None);
    }

    #[test]
    fn craft_exact_uses_only_what_it_carries() {
        let mut g = CompanionGear::default();
        g.store(InvItem::from_id("mock:oak_log", "", 2));
        // Tábuas: 1 tronco → 4.
        assert_eq!(
            craft_exact(&mut g, recipe_for("planks").expect("tábuas"), 2, false),
            Ok((8, "none"))
        );
        assert_eq!(count_of(&g, Ingredient::Planks), 8);
        assert_eq!(count_of(&g, Ingredient::Log), 0);
        // Picareta sem gravetos nem mesa: falta material.
        let err = craft_exact(
            &mut g,
            recipe_for("wooden_pickaxe").expect("picareta"),
            1,
            false,
        )
        .expect_err("sem gravetos");
        assert_eq!(
            err,
            CraftError::Missing(vec![
                "mock:item/stick x2".to_string(),
                "mock:crafting_table x1".to_string()
            ])
        );
        // Com mesa por perto e gravetos, sai.
        craft_exact(&mut g, recipe_for("stick").expect("gravetos"), 1, false).expect("gravetos");
        assert_eq!(
            craft_exact(
                &mut g,
                recipe_for("wooden_pickaxe").expect("picareta"),
                1,
                true
            ),
            Ok((1, "nearby"))
        );
        assert_eq!(
            carried(&g).filter_map(|i| pickaxe_tier(&i.id)).max(),
            Some(0)
        );
    }
}
