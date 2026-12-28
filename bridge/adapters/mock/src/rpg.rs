//! Protocolo 1.9: companheira humana e RPGs no jogo simulado (CONTRACTS §22.7).
//!
//! Versão simples e determinística do contrato (o Minecraft e o Skyrim fazem o mesmo no mundo de
//! verdade); o jogo só executa, o host decide:
//!
//! - **objetos**: uma porta [`DOOR_ID`] e um baú [`CHEST_ID`] fixos no mundo (não são entidades:
//!   não aparecem no `GetPlayers`/`ListNpcs`), com estado `open`/`closed`.
//! - **`wait`** (na hora, `data.mode` = `"stay"` ou `"sandbox"`): para onde está (ou anda até
//!   `position` e para lá); com `sandbox`, passeia à toa num raio (0 = [`SANDBOX_DEFAULT_RADIUS_M`])
//!   em volta do ponto. Vale até outra ordem.
//! - **`interact`** (longa): `entity_id` **ou** `position` (os dois vazios = o objeto mais perto à
//!   frente, a até [`FRONT_RANGE_M`]); anda até [`INTERACT_REACH_M`] do alvo e, em
//!   [`INTERACT_MS`], abre/fecha a porta ou o baú (com NPC só "conversa"). Fim em
//!   `companion.action_finished` (`action = "interact"`) com `target`, `kind` (`door`,
//!   `container`, `npc`, `other`), `state` (`open`/`closed`, quando faz sentido) e `position`;
//!   falhas: `not_found`, `too_far` (além de [`INTERACT_MAX_M`]), `timeout`, `interrupted`.
//! - **`use_ability`** (longa): [`ABILITIES`] — `heal` cura o alvo em [`HEAL_AMOUNT`] (vazio = ela
//!   mesma) e `flames` fere em [`FLAMES_DAMAGE`] (vazio = o alvo de combate atual). Custa "magia"
//!   (`EntityState.parameters["magicka"]`, no máximo [`MAGICKA_MAX`], +[`MAGICKA_REGEN_PER_S`]/s);
//!   conjura em [`CAST_MS`] (chega a até [`ABILITY_RANGE_M`] do alvo antes). Fim com `ability`,
//!   `target`, `magicka`; falhas: `unknown_ability`, `no_magicka`, `no_target`, `interrupted`.
//! - **`appearance`** (na hora): [`AVATARS`] (vazio = `default`); fora da lista →
//!   `INVALID_ARGUMENT` com a mensagem começando por `unknown_avatar`. Mostrado em
//!   `EntityState.extra["avatar"]`.
//! - **`activate`** do jogador (`Player.Task`, longa): a mesma porta/baú (ou um NPC) a até
//!   `PLAYER_REACH_M` (senão `too_far`; o jogador não anda sozinho); vazio = o que está na mira.
//!   Fim em `player.task_finished` (`action = "activate"`) com os mesmos dados do `interact`.
//! - **regra de controle** (§22.5): `dialogue`, `scene` e `downed` tiram a companheira do host
//!   (`companion.control_released`, a ação atual termina com `interrupted`); enquanto isso, toda
//!   ordem a ela responde `UNAVAILABLE` ("o jogo está controlando a companheira (<cause>)");
//!   depois, `companion.control_restored` (a ordem anterior não volta sozinha). O estado aparece
//!   em `extra.control` (`"host"`/`"game"`) e `extra.control_cause`.
//! - **comandos de teste** no chat do mock (`Player.Chat`): `/mb dialogue <texto>`,
//!   `/mb quest <id> <stage>`, `/mb location <id> <kind>`, `/mb downed`, `/mb scene <ms>`.
//!   `location.changed` também sai sozinho quando o jogador cruza `x = 100` (`mock:town` ↔
//!   `mock:wilds`).
//!
//! **Complemento do 1.9** (CONTRACTS §22.9):
//!
//! - mais objetos: o veio [`ORE_ID`] (`ore_vein`), a forja [`FORGE_ID`] (`station`, `extra.station
//!   = "forge"`), o cofre trancado [`STRONGBOX_ID`] (`container`, fechadura `adept`, com
//!   `mock:gold x3` dentro), o portão [`GATE_ID`] (`door`, fechadura `master`) e o braseiro
//!   [`BRAZIER_ID`] (`light`, apagado).
//! - **`World.GetObjects`** ([`MockWorld::cmd_get_objects`]): os objetos acima e os itens no chão
//!   (`item`, `extra.item = "id xN"`) num raio em volta de `center` (vazio = o jogador).
//! - **`interact`/`activate` com resultado**: o fim traz `items` (lista `"id xN"` do que foi pego);
//!   baú com conteúdo esvazia na mochila de quem abriu; trancado → `locked` (+ `lock_level`); o veio
//!   dá [`ORE_ITEM`] `x1` em [`MINE_MS`] com uma picareta (sem ela → `missing_tool`, `needed =
//!   "pickaxe"`).
//! - habilidades **`unlock`** (alvo = objeto trancado; precisa de [`LOCKPICK_ID`]; `master`/`key` →
//!   `too_hard`; sem gazua → `no_lockpick`; destrancado → `not_locked`) e **`light_torch`** (sem
//!   alvo = acende a tocha na mão, `extra.torch`; alvo `light` = acende o braseiro).
//! - **estação no `craft`** ([`MockWorld::craft_station`]): a forja faz `mock:item/iron_dagger` com
//!   1 `mock:ore`; `station` vazio = a mais perto (a até [`STATION_RANGE_M`]); estação que não serve
//!   ou longe → `no_station`.

use std::collections::{BTreeMap, HashMap, HashSet};
use std::f64::consts::TAU;

use mb_core::events::{
    COMPANION_CONTROL_RELEASED, COMPANION_CONTROL_RESTORED, COMPANION_DOWNED, COMPANION_RECOVERED,
    DIALOGUE_LINE, LOCATION_CHANGED, QUEST_UPDATED,
};
use mb_proto::data;
use mb_proto::v1::command_result::Payload;
use mb_proto::v1::{
    CommandResult, CompanionAppearance, CompanionInteract, CompanionUseAbility, CompanionWait,
    GetObjectsRequest, ObjectsResponse, PlayerActivate, ResultCode, Value, Vec3, WorldObject,
};

use crate::commands::{fail, ok_payload, ok_reply};
use crate::gear::{CompanionGear, ground_item, is_pickaxe, short_id};
use crate::player_tasks::{add_item, count_where};
use crate::world::{
    Behavior, Entity, GROUND_Y, InvItem, Kind, MockWorld, PLAYER_ID, WORLD_NAME, WORLDS, block_key,
    look_vector,
};

/// `Ok` = resposta de sucesso; `Err` = resposta de erro.
type Outcome = Result<CommandResult, CommandResult>;

/// ID da porta do mundo simulado.
pub const DOOR_ID: &str = "mock:door";
/// ID do baú do mundo simulado.
pub const CHEST_ID: &str = "mock:chest";
/// Complemento do 1.9: veio de minério (`ore_vein`).
pub const ORE_ID: &str = "mock:ore_vein";
/// Complemento do 1.9: forja (`station`, `extra.station = "forge"`).
pub const FORGE_ID: &str = "mock:forge";
/// Complemento do 1.9: cofre trancado (`container`, fechadura `adept`, com ouro dentro).
pub const STRONGBOX_ID: &str = "mock:strongbox";
/// Complemento do 1.9: portão trancado com fechadura `master` (`too_hard`).
pub const GATE_ID: &str = "mock:gate";
/// Complemento do 1.9: braseiro apagado (`light`).
pub const BRAZIER_ID: &str = "mock:brazier";
/// Complemento do 1.9: o que o veio dá.
pub const ORE_ITEM: &str = "mock:ore";
/// Complemento do 1.9: o que o cofre guarda.
pub const GOLD_ITEM: &str = "mock:gold";
/// Complemento do 1.9: a gazua (o `unlock` exige uma na mochila).
pub const LOCKPICK_ID: &str = "mock:item/lockpick";
/// Complemento do 1.9: tempo de minerar o veio (depois de chegar).
pub const MINE_MS: i64 = 600;
/// Complemento do 1.9: tempo de destrancar (depois de chegar).
pub const UNLOCK_MS: i64 = 800;
/// Complemento do 1.9: alcance da estação de fabricação. Simplificação do mock: fabrica na hora,
/// sem andar, se houver uma estação que serve a até esta distância (no jogo, ela anda até lá).
pub const STATION_RANGE_M: f64 = 32.0;
/// Complemento do 1.9: raio padrão do `GetObjects`.
pub const OBJECTS_DEFAULT_RADIUS_M: f64 = 16.0;
/// Complemento do 1.9: raio máximo do `GetObjects`.
pub const OBJECTS_MAX_RADIUS_M: f64 = 64.0;
/// Complemento do 1.9: objetos por `GetObjects` (padrão e máximo).
pub const OBJECTS_DEFAULT_LIMIT: i32 = 64;
/// Complemento do 1.9: máximo de objetos por `GetObjects`.
pub const OBJECTS_MAX_LIMIT: i32 = 256;
/// Complemento do 1.9: os `kind` neutros do `WorldObject`.
pub const OBJECT_KINDS: &[&str] = &[
    "door",
    "container",
    "corpse",
    "ore_vein",
    "station",
    "light",
    "lever",
    "button",
    "bed",
    "item",
    "other",
];
/// Avatares aceitos pela ação `appearance` (`params.avatars` de `companion.appearance`).
pub const AVATARS: &[&str] = &["default", "red", "blue"];
/// Habilidades da companheira (`params.list` de `companion.abilities`). Complemento do 1.9:
/// `unlock` e `light_torch`.
pub const ABILITIES: &[&str] = &["heal", "flames", "unlock", "light_torch"];
/// Magia máxima (`parameters.magicka`).
pub const MAGICKA_MAX: f64 = 50.0;
/// Magia recuperada por segundo.
pub const MAGICKA_REGEN_PER_S: f64 = 5.0;
/// Custo do `heal`.
pub const HEAL_COST: f64 = 15.0;
/// Custo do `flames`.
pub const FLAMES_COST: f64 = 10.0;
/// Vida curada pelo `heal`.
pub const HEAL_AMOUNT: f64 = 5.0;
/// Dano do `flames`.
pub const FLAMES_DAMAGE: f64 = 4.0;
/// Tempo de conjuração.
pub const CAST_MS: i64 = 500;
/// Alcance das habilidades (ela anda até ficar a esta distância do alvo).
pub const ABILITY_RANGE_M: f64 = 10.0;
/// Tempo para abrir/fechar um objeto depois de chegar.
pub const INTERACT_MS: i64 = 300;
/// Distância de onde ela opera o objeto.
pub const INTERACT_REACH_M: f64 = 1.8;
/// Alvo mais longe que isto: `too_far`.
pub const INTERACT_MAX_M: f64 = 48.0;
/// Alcance de "o mais perto à frente" (alvo vazio).
pub const FRONT_RANGE_M: f64 = 4.5;
/// Raio padrão do `wait` com `sandbox`.
pub const SANDBOX_DEFAULT_RADIUS_M: f64 = 6.0;
/// Quanto o diálogo segura a companheira (`/mb dialogue`).
pub const DIALOGUE_CONTROL_MS: i64 = 1000;
/// Cena padrão (`/mb scene` sem tempo).
pub const SCENE_DEFAULT_MS: i64 = 2000;
/// Quanto tempo ela fica caída (`/mb downed`).
pub const DOWNED_MS: i64 = 2000;
/// Lugar do lado de cá de `x = 100`.
pub const TOWN_ID: &str = "mock:town";
/// Lugar do lado de lá de `x = 100`.
pub const WILDS_ID: &str = "mock:wilds";
/// Fronteira entre a cidade e os ermos (eixo x).
pub const TOWN_BORDER_X: f64 = 100.0;
/// Tipos de lugar aceitos (`location.changed.kind`).
pub const LOCATION_KINDS: &[&str] = &["city", "town", "dungeon", "interior", "wilderness", "other"];

const INTERACT_TIMEOUT_MS: i64 = 30_000;
const SCENE_MAX_MS: i64 = 60_000;

fn invalid(message: impl Into<String>) -> CommandResult {
    fail(ResultCode::InvalidArgument, message)
}

/// Objeto do mundo simulado (porta, baú, veio, estação, luz).
#[derive(Debug, Clone)]
pub(crate) struct MockObject {
    pub kind: &'static str,
    pub name: &'static str,
    /// Bloco (canto mínimo) onde o objeto está.
    pub pos: Vec3,
    /// Aberto (porta/baú) ou aceso (luz).
    pub open: bool,
    /// Complemento do 1.9: trancado e a dificuldade da fechadura.
    pub locked: bool,
    pub lock_level: &'static str,
    /// Complemento do 1.9: forma base (`WorldObject.base`).
    pub base: &'static str,
    /// Complemento do 1.9: tipo de estação (`extra.station`; `""` = não é estação).
    pub station: &'static str,
    /// Complemento do 1.9: o que o baú guarda (`(id, quantidade)`).
    pub contents: Vec<(String, i32)>,
}

impl MockObject {
    fn new(kind: &'static str, name: &'static str, pos: Vec3, base: &'static str) -> Self {
        MockObject {
            kind,
            name,
            pos,
            open: false,
            locked: false,
            lock_level: "",
            base,
            station: "",
            contents: Vec::new(),
        }
    }

    fn center(&self) -> Vec3 {
        Vec3::new(self.pos.x + 0.5, self.pos.y + 0.5, self.pos.z + 0.5)
    }

    /// Estado do contrato: `open`/`closed` (porta, baú), `lit`/`unlit` (luz) ou `""`.
    fn state(&self) -> &'static str {
        match self.kind {
            "door" | "container" if self.open => "open",
            "door" | "container" => "closed",
            "light" if self.open => "lit",
            "light" => "unlit",
            _ => "",
        }
    }

    /// Tempo de operar depois de chegar (minerar o veio demora mais).
    fn operate_ms(&self) -> i64 {
        if self.kind == "ore_vein" {
            MINE_MS
        } else {
            INTERACT_MS
        }
    }
}

/// Estado do protocolo 1.9 no mundo: objetos e lugar atual do jogador.
#[derive(Debug, Clone)]
pub(crate) struct RpgState {
    pub objects: BTreeMap<String, MockObject>,
    pub location: String,
    pub visited: HashSet<String>,
    /// O jogador estava do lado de lá de `x = 100` no último tick?
    pub beyond_border: bool,
}

impl RpgState {
    pub fn new() -> Self {
        let mut objects = BTreeMap::new();
        let at = |x: f64, z: f64| Vec3::new(x, GROUND_Y, z);
        objects.insert(
            DOOR_ID.to_string(),
            MockObject::new("door", "Porta", at(-4.0, 3.0), "mock:door"),
        );
        objects.insert(
            CHEST_ID.to_string(),
            MockObject::new("container", "Baú", at(2.0, -3.0), "mock:chest"),
        );
        // Complemento do 1.9: longe (> 4,5 m) do spawn, para não virar "o mais perto à frente".
        objects.insert(
            ORE_ID.to_string(),
            MockObject::new(
                "ore_vein",
                "Veio de minério",
                at(-8.0, -8.0),
                "mock:ore_vein",
            ),
        );
        let mut forge = MockObject::new("station", "Forja", at(8.0, 8.0), "mock:forge");
        forge.station = "forge";
        objects.insert(FORGE_ID.to_string(), forge);
        let mut strongbox = MockObject::new("container", "Cofre", at(8.0, -8.0), "mock:strongbox");
        strongbox.locked = true;
        strongbox.lock_level = "adept";
        strongbox.contents = vec![(GOLD_ITEM.to_string(), 3)];
        objects.insert(STRONGBOX_ID.to_string(), strongbox);
        let mut gate = MockObject::new("door", "Portão", at(-8.0, 8.0), "mock:gate");
        gate.locked = true;
        gate.lock_level = "master";
        objects.insert(GATE_ID.to_string(), gate);
        objects.insert(
            BRAZIER_ID.to_string(),
            MockObject::new("light", "Braseiro", at(0.0, 9.0), "mock:brazier"),
        );
        RpgState {
            objects,
            location: TOWN_ID.to_string(),
            visited: HashSet::from([TOWN_ID.to_string()]),
            beyond_border: false,
        }
    }
}

/// O jogo segura a companheira (regra de controle, §22.5).
#[derive(Debug, Clone)]
pub(crate) struct GameControl {
    pub cause: String,
    pub remaining_ms: i64,
}

/// Alvo resolvido de `interact`/`activate`.
#[derive(Debug, Clone)]
pub(crate) struct Target {
    pub id: String,
    pub kind: &'static str,
    /// Objeto do mundo (porta/baú) em vez de entidade.
    pub object: bool,
}

/// `wait` em andamento.
#[derive(Debug, Clone)]
pub(crate) struct WaitJob {
    center: Vec3,
    sandbox: bool,
    radius: f64,
    /// Anda até o centro antes de parar/passear (`position` pedida).
    going: bool,
    wander_to: Option<Vec3>,
    pause_ms: i64,
}

/// `interact` em andamento.
#[derive(Debug, Clone)]
pub(crate) struct InteractJob {
    target: Result<Target, &'static str>,
    elapsed_ms: i64,
    operating_ms: i64,
}

impl InteractJob {
    /// Dados do fim interrompido (o alvo, se havia).
    pub(crate) fn finish_data(&self, reason: &str) -> HashMap<String, Value> {
        let mut d = data([
            ("action", Value::from("interact")),
            ("success", Value::from(false)),
            ("reason", Value::from(reason)),
        ]);
        if let Ok(t) = &self.target {
            d.insert("target".into(), Value::from(t.id.as_str()));
            d.insert("kind".into(), Value::from(t.kind));
        }
        d
    }
}

/// `use_ability` em andamento.
#[derive(Debug, Clone)]
pub(crate) struct AbilityJob {
    ability: String,
    /// Alvo (entidade; em `unlock`/`light_torch`, o id do objeto) ou o motivo da falha.
    target: Result<String, &'static str>,
    cast_ms: i64,
    /// Complemento do 1.9 (`unlock`/`light_torch`): tempo andando até o objeto.
    elapsed_ms: i64,
}

impl AbilityJob {
    /// Dados do fim interrompido.
    pub(crate) fn finish_data(&self, reason: &str) -> HashMap<String, Value> {
        let mut d = data([
            ("action", Value::from("use_ability")),
            ("success", Value::from(false)),
            ("reason", Value::from(reason)),
            ("ability", Value::from(self.ability.as_str())),
        ]);
        if let Ok(t) = &self.target {
            d.insert("target".into(), Value::from(t.as_str()));
        }
        d
    }
}

/// `activate` do jogador em andamento.
#[derive(Debug, Clone)]
pub(crate) struct ActivateJob {
    pub target: Result<Target, &'static str>,
    pub elapsed_ms: i64,
}

/// Magia atual (`parameters.magicka`; sem o parâmetro, cheia).
pub(crate) fn magicka(e: &Entity) -> f64 {
    e.parameters
        .get("magicka")
        .and_then(Value::as_f64)
        .unwrap_or(MAGICKA_MAX)
}

fn set_magicka(e: &mut Entity, v: f64) {
    e.parameters
        .insert("magicka".into(), Value::double(v.clamp(0.0, MAGICKA_MAX)));
}

fn ability_cost(ability: &str) -> f64 {
    match ability {
        "heal" => HEAL_COST,
        "flames" => FLAMES_COST,
        // Complemento do 1.9: gazua e tocha não gastam magia.
        _ => 0.0,
    }
}

/// Habilidade de "ferramenta" do complemento do 1.9 (alvo = objeto, sem magia).
fn is_tool_ability(ability: &str) -> bool {
    matches!(ability, "unlock" | "light_torch")
}

/// Texto `"id xN"` de uma pilha.
fn stack(id: &str, n: i32) -> String {
    format!("{id} x{n}")
}

/// Quem opera um objeto: a mochila de quem recebe o que sai dele.
#[derive(Debug)]
pub(crate) enum Actor<'a> {
    /// Uma companheira (fora do mapa durante o tick dela: o equipamento vem junto).
    Companion(&'a mut Entity),
    /// O jogador (o inventário dele).
    Player,
}

impl MockWorld {
    // ------------------------------------------------------------------
    // Alvos
    // ------------------------------------------------------------------

    /// Posição atual do alvo (centro do objeto ou da entidade).
    fn target_center(&self, t: &Target) -> Option<Vec3> {
        if t.object {
            self.rpg.objects.get(&t.id).map(MockObject::center)
        } else {
            self.entities
                .get(&t.id)
                .filter(|e| e.alive)
                .map(Entity::center)
        }
    }

    fn entity_target(&self, e: &Entity) -> Target {
        Target {
            id: e.id.clone(),
            kind: match e.kind {
                Kind::Item => "other",
                _ => "npc",
            },
            object: false,
        }
    }

    /// Resolve o alvo de `interact`/`activate`: `entity_id` (objeto ou entidade) ou `position`
    /// (objeto naquele bloco, senão entidade a até 1 m); os dois vazios = o objeto mais perto à
    /// frente de `viewer` (a até [`FRONT_RANGE_M`]). Falha: `not_found`.
    pub(crate) fn resolve_target(
        &self,
        viewer: &str,
        entity_id: &str,
        position: Option<&Vec3>,
    ) -> Result<Target, &'static str> {
        let entity_id = entity_id.trim();
        if !entity_id.is_empty() {
            if self.rpg.objects.contains_key(entity_id) {
                let kind = self.rpg.objects[entity_id].kind;
                return Ok(Target {
                    id: entity_id.to_string(),
                    kind,
                    object: true,
                });
            }
            return match self.entities.get(entity_id) {
                Some(e) if e.alive && e.id != viewer => Ok(self.entity_target(e)),
                _ => Err("not_found"),
            };
        }
        if let Some(p) = position {
            let key = block_key(p);
            if let Some((id, o)) = self
                .rpg
                .objects
                .iter()
                .find(|(_, o)| block_key(&o.pos) == key || o.center().distance(p) <= 1.0)
            {
                return Ok(Target {
                    id: id.clone(),
                    kind: o.kind,
                    object: true,
                });
            }
            return self
                .entities
                .values()
                .filter(|e| e.alive && e.id != viewer && e.pos.distance(p) <= 1.0)
                .min_by(|a, b| a.pos.distance(p).total_cmp(&b.pos.distance(p)))
                .map(|e| self.entity_target(e))
                .ok_or("not_found");
        }
        let Some(v) = self.entities.get(viewer) else {
            return Err("not_found");
        };
        let look = look_vector(v.yaw, 0.0);
        self.rpg
            .objects
            .iter()
            .filter_map(|(id, o)| {
                let to = o.center().minus(&v.eye());
                let d = to.length_xz();
                let flat = Vec3::new(to.x, 0.0, to.z);
                (d <= FRONT_RANGE_M && (d < 0.5 || look.angle_deg(&flat) <= 60.0))
                    .then(|| (d, id.clone(), o.kind))
            })
            .min_by(|a, b| a.0.total_cmp(&b.0))
            .map(|(_, id, kind)| Target {
                id,
                kind,
                object: true,
            })
            .ok_or("not_found")
    }

    /// Tempo de operar o alvo depois de chegar.
    fn operate_ms(&self, t: &Target) -> i64 {
        if t.object {
            self.rpg
                .objects
                .get(&t.id)
                .map_or(INTERACT_MS, MockObject::operate_ms)
        } else {
            INTERACT_MS
        }
    }

    /// O ator carrega uma picareta? (A companheira passa a segurá-la.)
    fn actor_has_pickaxe(&mut self, actor: &mut Actor<'_>) -> bool {
        match actor {
            Actor::Companion(e) => {
                let gear = e.gear.get_or_insert_with(CompanionGear::default);
                crate::autonomy::hold_pickaxe_for(gear, 0)
            }
            Actor::Player => self
                .entities
                .get(PLAYER_ID)
                .and_then(|p| p.player_inventory.as_ref())
                .is_some_and(|inv| count_where(inv, |i| is_pickaxe(&i.id)) > 0),
        }
    }

    /// Guarda as pilhas na mochila do ator (tudo ou nada). `false` = não cabe.
    fn give_to_actor(&mut self, actor: &mut Actor<'_>, items: &[(String, i32)]) -> bool {
        if items.is_empty() {
            return true;
        }
        match actor {
            Actor::Companion(e) => {
                let gear = e.gear.get_or_insert_with(CompanionGear::default);
                let mut trial = gear.clone();
                for (item, n) in items {
                    if trial.store(InvItem::from_id(item, "", *n)).is_none() {
                        return false;
                    }
                }
                *gear = trial;
                true
            }
            Actor::Player => {
                self.dirty.insert(PLAYER_ID.to_string());
                let Some(inv) = self
                    .entities
                    .get_mut(PLAYER_ID)
                    .and_then(|p| p.player_inventory.as_mut())
                else {
                    return false;
                };
                let mut trial = inv.clone();
                for (item, n) in items {
                    if !add_item(&mut trial, InvItem::from_id(item, "", *n)) {
                        return false;
                    }
                }
                *inv = trial;
                true
            }
        }
    }

    /// Opera o alvo e devolve os dados do fim: abre/fecha porta e baú (o baú que abre esvazia na
    /// mochila de quem abriu), acende/apaga a luz, minera o veio (com picareta), "usa" a estação;
    /// com NPC só "conversa". Sempre há `items` (lista `"id xN"` do que foi pego). Falha
    /// (`Err((motivo, dados))`): `locked` (+ `lock_level`), `missing_tool` (+ `needed`),
    /// `inventory_full`.
    #[allow(clippy::type_complexity)]
    pub(crate) fn operate_target(
        &mut self,
        t: &Target,
        mut actor: Actor<'_>,
    ) -> Result<HashMap<String, Value>, (&'static str, HashMap<String, Value>)> {
        let mut d = data([
            ("target", Value::from(t.id.as_str())),
            ("kind", Value::from(t.kind)),
        ]);
        let mut items: Vec<(String, i32)> = Vec::new();
        if t.object {
            let Some(o) = self.rpg.objects.get(&t.id).cloned() else {
                return Err(("not_found", d));
            };
            d.insert("position".into(), Value::from(o.pos.clone()));
            d.insert("name".into(), Value::from(o.name));
            if o.locked {
                d.insert("lock_level".into(), Value::from(o.lock_level));
                d.insert("state".into(), Value::from(o.state()));
                return Err(("locked", d));
            }
            match o.kind {
                "ore_vein" => {
                    if !self.actor_has_pickaxe(&mut actor) {
                        d.insert("needed".into(), Value::from("pickaxe"));
                        return Err(("missing_tool", d));
                    }
                    items.push((ORE_ITEM.to_string(), 1));
                }
                "container" if !o.open => items.clone_from(&o.contents),
                _ => {}
            }
            if !self.give_to_actor(&mut actor, &items) {
                return Err(("inventory_full", d));
            }
            if let Some(obj) = self.rpg.objects.get_mut(&t.id) {
                match obj.kind {
                    "door" | "container" | "light" | "lever" => obj.open = !obj.open,
                    _ => {}
                }
                if obj.kind == "container" && obj.open {
                    obj.contents.clear();
                }
                d.insert("state".into(), Value::from(obj.state()));
            }
        } else if let Some(e) = self.entities.get(&t.id) {
            d.insert("position".into(), Value::from(e.pos.clone()));
            d.insert("name".into(), Value::from(e.name.as_str()));
        }
        let list: Vec<String> = items.iter().map(|(id, n)| stack(id, *n)).collect();
        d.insert("items".into(), Value::from(list));
        Ok(d)
    }

    // ------------------------------------------------------------------
    // Objetos por perto e estações (complemento do 1.9)
    // ------------------------------------------------------------------

    /// `World.GetObjects`: os objetos do mundo e os itens no chão a até `radius_m` de `center`
    /// (vazio = o jogador), filtrados por `kinds`, do mais perto para o mais longe, no máximo
    /// `limit`. O mundo `mock:caves` existe, mas não tem objetos.
    pub(crate) fn cmd_get_objects(&mut self, r: GetObjectsRequest) -> Outcome {
        if r.center.as_ref().is_some_and(|c| !c.is_finite()) {
            return Err(invalid("GetObjects: `center` com valores não finitos"));
        }
        if !r.radius_m.is_finite() || r.radius_m < 0.0 || r.radius_m > OBJECTS_MAX_RADIUS_M {
            return Err(invalid(format!(
                "GetObjects: `radius_m` vale de 0 (padrão {OBJECTS_DEFAULT_RADIUS_M}) a {OBJECTS_MAX_RADIUS_M}"
            )));
        }
        if r.limit < 0 || r.limit > OBJECTS_MAX_LIMIT {
            return Err(invalid(format!(
                "GetObjects: `limit` vale de 0 (padrão {OBJECTS_DEFAULT_LIMIT}) a {OBJECTS_MAX_LIMIT}"
            )));
        }
        let world = r.world.trim();
        let main = world.is_empty() || world == WORLD_NAME;
        if !main && !WORLDS.contains(&world) {
            return Err(fail(
                ResultCode::NotFound,
                format!("mundo não encontrado: {world}"),
            ));
        }
        let center = match r.center.clone() {
            Some(c) => c,
            None => self
                .entities
                .get(PLAYER_ID)
                .map(Entity::center)
                .unwrap_or_default(),
        };
        let radius = if r.radius_m > 0.0 {
            r.radius_m
        } else {
            OBJECTS_DEFAULT_RADIUS_M
        };
        let limit = usize::try_from(if r.limit == 0 {
            OBJECTS_DEFAULT_LIMIT
        } else {
            r.limit
        })
        .unwrap_or(0);
        let kinds: Vec<String> = r
            .kinds
            .iter()
            .map(|k| k.trim().to_ascii_lowercase())
            .filter(|k| !k.is_empty())
            .collect();
        let wanted = |kind: &str| kinds.is_empty() || kinds.iter().any(|k| k == kind);
        let mut objects = Vec::new();
        if main {
            for (id, o) in &self.rpg.objects {
                let d = o.center().distance(&center);
                if d > radius || !wanted(o.kind) {
                    continue;
                }
                let mut extra = HashMap::new();
                if !o.station.is_empty() {
                    extra.insert("station".to_string(), Value::from(o.station));
                }
                if o.kind == "ore_vein" {
                    extra.insert("ore".to_string(), Value::from(ORE_ITEM));
                }
                if o.kind == "container" {
                    extra.insert("empty".to_string(), Value::from(o.contents.is_empty()));
                }
                objects.push(WorldObject {
                    id: id.clone(),
                    kind: o.kind.to_string(),
                    name: o.name.to_string(),
                    position: Some(o.pos.clone()),
                    state: o.state().to_string(),
                    locked: o.locked,
                    lock_level: o.lock_level.to_string(),
                    base: o.base.to_string(),
                    distance_m: d,
                    extra,
                });
            }
            if wanted("item") {
                for e in self.entities.values() {
                    if e.kind != Kind::Item || !e.alive || e.world != WORLD_NAME {
                        continue;
                    }
                    let d = e.center().distance(&center);
                    if d > radius {
                        continue;
                    }
                    let (item, _) = ground_item(e);
                    objects.push(WorldObject {
                        id: e.id.clone(),
                        kind: "item".to_string(),
                        name: e.name.clone(),
                        position: Some(e.pos.clone()),
                        base: e.type_name.clone(),
                        distance_m: d,
                        extra: data([("item", Value::from(stack(&item.id, item.count)))]),
                        ..Default::default()
                    });
                }
            }
        }
        objects.sort_by(|a, b| {
            a.distance_m
                .total_cmp(&b.distance_m)
                .then_with(|| a.id.cmp(&b.id))
        });
        let truncated = objects.len() > limit;
        objects.truncate(limit);
        Ok(ok_payload(Payload::Objects(ObjectsResponse {
            world: if main {
                WORLD_NAME.to_string()
            } else {
                world.to_string()
            },
            objects,
            truncated,
        })))
    }

    /// Estação do `craft` (companheira e jogador): `requested` = nome do tipo (`forge`,
    /// `crafting_table`) ou id de um objeto `station`; vazio = a mais perto que serve a receita
    /// (`recipe_station`, `""` = a receita não pede estação). `Ok` = o tipo usado (`""` = nenhuma);
    /// `Err("no_station")` = não serve a receita ou não há uma a até [`STATION_RANGE_M`] de `pos`.
    /// A mesa de trabalho continua com a regra de sempre (`table`).
    pub(crate) fn craft_station(
        &self,
        pos: &Vec3,
        requested: &str,
        recipe_station: &str,
    ) -> Result<&'static str, &'static str> {
        let requested = requested.trim().to_ascii_lowercase();
        let near = |o: &MockObject| o.center().distance(pos) <= STATION_RANGE_M;
        if let Some(o) = self.rpg.objects.get(requested.as_str()) {
            return if o.kind == "station" && o.station == recipe_station && near(o) {
                Ok(o.station)
            } else {
                Err("no_station")
            };
        }
        let kind = short_id(&requested);
        match kind {
            "" if recipe_station.is_empty() => Ok(""),
            "crafting_table" | "workbench" if recipe_station.is_empty() => Ok("crafting_table"),
            "crafting_table" | "workbench" => Err("no_station"),
            _ => {
                let want = if kind.is_empty() {
                    recipe_station
                } else {
                    kind
                };
                if want != recipe_station {
                    return Err("no_station");
                }
                self.rpg
                    .objects
                    .values()
                    .filter(|o| o.kind == "station" && o.station == want && near(o))
                    .min_by(|a, b| {
                        a.center()
                            .distance(pos)
                            .total_cmp(&b.center().distance(pos))
                    })
                    .map(|o| o.station)
                    .ok_or("no_station")
            }
        }
    }

    // ------------------------------------------------------------------
    // Ações da companheira
    // ------------------------------------------------------------------

    /// Regra de controle: `UNAVAILABLE` enquanto o jogo segura a companheira.
    pub(crate) fn check_host_control(&self, id: &str) -> Result<(), CommandResult> {
        match self.entities.get(id).and_then(|e| e.control.as_ref()) {
            Some(c) => Err(fail(
                ResultCode::Unavailable,
                format!("o jogo está controlando a companheira ({})", c.cause),
            )),
            None => Ok(()),
        }
    }

    /// `wait`: `Behavior::Wait` + resposta com o modo.
    pub(crate) fn companion_wait(
        &mut self,
        id: &str,
        w: &CompanionWait,
    ) -> Result<Behavior, CommandResult> {
        if !(w.radius_m.is_finite() && w.radius_m >= 0.0) {
            return Err(invalid("wait: `radius_m` deve ser um número finito >= 0"));
        }
        let (center, going) = match w.position.as_ref() {
            Some(p) if !p.is_finite() => {
                return Err(invalid("wait: `position` com valores não finitos"));
            }
            Some(p) => (p.clone(), true),
            None => (
                self.entities
                    .get(id)
                    .map(|e| e.pos.clone())
                    .unwrap_or_default(),
                false,
            ),
        };
        let radius = if w.radius_m > 0.0 {
            w.radius_m
        } else {
            SANDBOX_DEFAULT_RADIUS_M
        };
        Ok(Behavior::Wait(Box::new(WaitJob {
            center,
            sandbox: w.sandbox,
            radius,
            going,
            wander_to: None,
            pause_ms: 0,
        })))
    }

    pub(crate) fn tick_wait(&mut self, e: &mut Entity, mut job: WaitJob, dt: i64) {
        if job.going {
            let speed = e.speed;
            if self.step_towards(e, &job.center.clone(), speed, 0.3, dt) {
                job.going = false;
            }
        } else if job.sandbox {
            match job.wander_to.clone() {
                Some(t) => {
                    let speed = e.speed * 0.5;
                    if self.step_towards(e, &t, speed, 0.3, dt) {
                        job.wander_to = None;
                        job.pause_ms = self.rng.range_i64(1000, 3000);
                    }
                }
                None => {
                    e.vel = Vec3::new(0.0, e.vy, 0.0);
                    job.pause_ms -= dt;
                    if job.pause_ms <= 0 {
                        let angle = self.rng.range_f64(0.0, TAU);
                        let r = self.rng.range_f64(0.0, job.radius);
                        job.wander_to = Some(Vec3::new(
                            job.center.x + r * angle.cos(),
                            job.center.y,
                            job.center.z + r * angle.sin(),
                        ));
                    }
                }
            }
        } else {
            e.vel = Vec3::new(0.0, e.vy, 0.0);
        }
        e.behavior = Behavior::Wait(Box::new(job));
    }

    /// `interact`: resolve o alvo agora; o fim (inclusive as falhas) sai no tick.
    pub(crate) fn companion_interact(
        &mut self,
        id: &str,
        r: &CompanionInteract,
    ) -> Result<(Behavior, HashMap<String, Value>), CommandResult> {
        if r.position.as_ref().is_some_and(|p| !p.is_finite()) {
            return Err(invalid("interact: `position` com valores não finitos"));
        }
        let mut target = self.resolve_target(id, &r.entity_id, r.position.as_ref());
        if let (Ok(t), Some(me)) = (&target, self.entities.get(id)) {
            let far = self
                .target_center(t)
                .is_none_or(|c| c.distance(&me.pos) > INTERACT_MAX_M);
            if far {
                target = Err("too_far");
            }
        }
        let mut d = data([
            ("action", Value::from("interact")),
            ("accepted", Value::from(true)),
        ]);
        if let Ok(t) = &target {
            d.insert("target".into(), Value::from(t.id.as_str()));
            d.insert("kind".into(), Value::from(t.kind));
        }
        Ok((
            Behavior::Interact(Box::new(InteractJob {
                target,
                elapsed_ms: 0,
                operating_ms: 0,
            })),
            d,
        ))
    }

    fn end_rpg_action(&mut self, e: &mut Entity, action: &str, d: HashMap<String, Value>) {
        e.behavior = e.idle_behavior.clone();
        e.vel = Vec3::new(0.0, e.vy, 0.0);
        if e.kind == Kind::Companion && e.action.as_deref() == Some(action) {
            e.action = None;
            self.push_event("companion.action_finished", Some(&e.id), None, d, None);
        }
    }

    pub(crate) fn tick_interact(&mut self, e: &mut Entity, mut job: InteractJob, dt: i64) {
        let target = match job.target.clone() {
            Err(reason) => {
                let d = job.finish_data(reason);
                self.end_rpg_action(e, "interact", d);
                return;
            }
            Ok(t) => t,
        };
        let Some(center) = self.target_center(&target) else {
            let d = job.finish_data("not_found");
            self.end_rpg_action(e, "interact", d);
            return;
        };
        job.elapsed_ms += dt;
        if e.pos.distance_xz(&center) > INTERACT_REACH_M {
            if job.elapsed_ms > INTERACT_TIMEOUT_MS {
                let d = job.finish_data("timeout");
                self.end_rpg_action(e, "interact", d);
                return;
            }
            let speed = e.speed;
            self.step_towards(e, &center, speed, INTERACT_REACH_M - 0.3, dt);
            e.behavior = Behavior::Interact(Box::new(job));
            return;
        }
        e.vel = Vec3::new(0.0, e.vy, 0.0);
        e.face_towards(&center);
        job.operating_ms += dt;
        if job.operating_ms < self.operate_ms(&target) {
            e.behavior = Behavior::Interact(Box::new(job));
            return;
        }
        // A companheira está fora do mapa durante o tick: a mochila dela é a de `e`.
        let outcome = self.operate_target(&target, Actor::Companion(e));
        let d = match outcome {
            Ok(mut d) => {
                d.insert("action".into(), Value::from("interact"));
                d.insert("success".into(), Value::from(true));
                d
            }
            Err((reason, extra)) => {
                let mut d = job.finish_data(reason);
                for (k, v) in extra {
                    d.entry(k).or_insert(v);
                }
                d
            }
        };
        self.end_rpg_action(e, "interact", d);
    }

    /// `use_ability`: resolve o alvo agora; o fim (inclusive as falhas) sai no tick.
    pub(crate) fn companion_use_ability(
        &mut self,
        id: &str,
        r: &CompanionUseAbility,
    ) -> Result<(Behavior, HashMap<String, Value>), CommandResult> {
        if r.ability.trim().is_empty() {
            return Err(invalid("use_ability exige `ability`"));
        }
        if r.position.as_ref().is_some_and(|p| !p.is_finite()) {
            return Err(invalid("use_ability: `position` com valores não finitos"));
        }
        let ability = r.ability.trim().to_ascii_lowercase();
        if is_tool_ability(&ability) {
            return Ok(self.companion_tool_ability(id, ability, r));
        }
        let me = self.entities.get(id);
        let target: Result<String, &'static str> = if !ABILITIES.contains(&ability.as_str()) {
            Err("unknown_ability")
        } else if !r.target_id.trim().is_empty() {
            let t = r.target_id.trim();
            match self.entities.get(t) {
                Some(e) if e.alive && e.kind != Kind::Item => Ok(t.to_string()),
                _ => Err("no_target"),
            }
        } else if let Some(p) = r.position.as_ref() {
            self.entities
                .values()
                .filter(|e| e.alive && e.kind != Kind::Item && e.pos.distance(p) <= 2.0)
                .min_by(|a, b| a.pos.distance(p).total_cmp(&b.pos.distance(p)))
                .map(|e| e.id.clone())
                .ok_or("no_target")
        } else if ability == "heal" {
            Ok(id.to_string())
        } else {
            me.and_then(|m| m.target.clone()).ok_or("no_target")
        };
        let target = match target {
            Ok(_) if me.is_some_and(|m| magicka(m) < ability_cost(&ability)) => Err("no_magicka"),
            other => other,
        };
        let mut d = data([
            ("action", Value::from("use_ability")),
            ("accepted", Value::from(true)),
            ("ability", Value::from(ability.as_str())),
        ]);
        if let Ok(t) = &target {
            d.insert("target".into(), Value::from(t.as_str()));
        }
        Ok((
            Behavior::UseAbility(Box::new(AbilityJob {
                ability,
                target,
                cast_ms: 0,
                elapsed_ms: 0,
            })),
            d,
        ))
    }

    /// Complemento do 1.9: `unlock` (alvo = objeto trancado; vazio = o mais perto à frente) e
    /// `light_torch` (sem alvo = a tocha na mão; alvo = uma luz do mundo). As falhas saem no fim.
    fn companion_tool_ability(
        &self,
        id: &str,
        ability: String,
        r: &CompanionUseAbility,
    ) -> (Behavior, HashMap<String, Value>) {
        let no_target = r.target_id.trim().is_empty() && r.position.is_none();
        let target: Result<String, &'static str> = if ability == "light_torch" && no_target {
            Ok(id.to_string())
        } else {
            match self.resolve_target(id, &r.target_id, r.position.as_ref()) {
                Ok(t) if t.object => {
                    let o = &self.rpg.objects[&t.id];
                    let far = self
                        .entities
                        .get(id)
                        .is_some_and(|me| o.center().distance(&me.pos) > INTERACT_MAX_M);
                    if far {
                        Err("too_far")
                    } else if ability == "light_torch" {
                        if o.kind == "light" {
                            Ok(t.id)
                        } else {
                            Err("no_target")
                        }
                    } else if !o.locked {
                        Err("not_locked")
                    } else if matches!(o.lock_level, "master" | "key") {
                        Err("too_hard")
                    } else if !self
                        .entities
                        .get(id)
                        .and_then(|me| me.gear.as_ref())
                        .is_some_and(|g| g.count_of(LOCKPICK_ID) > 0)
                    {
                        Err("no_lockpick")
                    } else {
                        Ok(t.id)
                    }
                }
                _ => Err("no_target"),
            }
        };
        let mut d = data([
            ("action", Value::from("use_ability")),
            ("accepted", Value::from(true)),
            ("ability", Value::from(ability.as_str())),
        ]);
        if let Ok(t) = &target {
            d.insert("target".into(), Value::from(t.as_str()));
        }
        (
            Behavior::UseAbility(Box::new(AbilityJob {
                ability,
                target,
                cast_ms: 0,
                elapsed_ms: 0,
            })),
            d,
        )
    }

    /// Um tick do `unlock`/`light_torch`: anda até o objeto, opera e termina.
    fn tick_tool_ability(&mut self, e: &mut Entity, mut job: AbilityJob, dt: i64) {
        let target = match job.target.clone() {
            Err(reason) => {
                let d = job.finish_data(reason);
                self.end_rpg_action(e, "use_ability", d);
                return;
            }
            Ok(t) => t,
        };
        let ability = job.ability.clone();
        if target == e.id {
            // A tocha na mão.
            e.vel = Vec3::new(0.0, e.vy, 0.0);
            job.cast_ms += dt;
            if job.cast_ms < CAST_MS {
                e.behavior = Behavior::UseAbility(Box::new(job));
                return;
            }
            e.torch = true;
            self.dirty.insert(e.id.clone());
            let d = data([
                ("action", Value::from("use_ability")),
                ("success", Value::from(true)),
                ("ability", Value::from(ability.as_str())),
                ("target", Value::from(target.as_str())),
                ("state", Value::from("lit")),
            ]);
            self.end_rpg_action(e, "use_ability", d);
            return;
        }
        let Some(center) = self.rpg.objects.get(&target).map(MockObject::center) else {
            let d = job.finish_data("no_target");
            self.end_rpg_action(e, "use_ability", d);
            return;
        };
        job.elapsed_ms += dt;
        if e.pos.distance_xz(&center) > INTERACT_REACH_M {
            if job.elapsed_ms > INTERACT_TIMEOUT_MS {
                let d = job.finish_data("timeout");
                self.end_rpg_action(e, "use_ability", d);
                return;
            }
            let speed = e.speed;
            self.step_towards(e, &center, speed, INTERACT_REACH_M - 0.3, dt);
            e.behavior = Behavior::UseAbility(Box::new(job));
            return;
        }
        e.vel = Vec3::new(0.0, e.vy, 0.0);
        e.face_towards(&center);
        job.cast_ms += dt;
        let need = if ability == "unlock" {
            UNLOCK_MS
        } else {
            CAST_MS
        };
        if job.cast_ms < need {
            e.behavior = Behavior::UseAbility(Box::new(job));
            return;
        }
        let mut d = data([
            ("action", Value::from("use_ability")),
            ("success", Value::from(true)),
            ("ability", Value::from(ability.as_str())),
            ("target", Value::from(target.as_str())),
        ]);
        if let Some(o) = self.rpg.objects.get_mut(&target) {
            if ability == "unlock" {
                o.locked = false;
                d.insert("lock_level".into(), Value::from(o.lock_level));
                d.insert("locked".into(), Value::from(false));
            } else {
                o.open = true;
            }
            d.insert("state".into(), Value::from(o.state()));
        }
        self.end_rpg_action(e, "use_ability", d);
    }

    pub(crate) fn tick_use_ability(&mut self, e: &mut Entity, job: AbilityJob, dt: i64) {
        if is_tool_ability(&job.ability) {
            self.tick_tool_ability(e, job, dt);
            return;
        }
        let mut job = job;
        let target = match job.target.clone() {
            Err(reason) => {
                let d = job.finish_data(reason);
                self.end_rpg_action(e, "use_ability", d);
                return;
            }
            Ok(t) => t,
        };
        let self_target = target == e.id;
        let center = if self_target {
            Some(e.center())
        } else {
            self.entities
                .get(&target)
                .filter(|t| t.alive)
                .map(Entity::center)
        };
        let Some(center) = center else {
            let d = job.finish_data("no_target");
            self.end_rpg_action(e, "use_ability", d);
            return;
        };
        if !self_target && e.pos.distance_xz(&center) > ABILITY_RANGE_M {
            let speed = e.speed;
            self.step_towards(e, &center, speed, ABILITY_RANGE_M - 1.0, dt);
            e.behavior = Behavior::UseAbility(Box::new(job));
            return;
        }
        e.vel = Vec3::new(0.0, e.vy, 0.0);
        if !self_target {
            e.face_towards(&center);
        }
        job.cast_ms += dt;
        if job.cast_ms < CAST_MS {
            e.behavior = Behavior::UseAbility(Box::new(job));
            return;
        }
        let cost = ability_cost(&job.ability);
        let mana = magicka(e);
        if mana < cost {
            let d = job.finish_data("no_magicka");
            self.end_rpg_action(e, "use_ability", d);
            return;
        }
        set_magicka(e, mana - cost);
        let mut d = data([
            ("action", Value::from("use_ability")),
            ("success", Value::from(true)),
            ("ability", Value::from(job.ability.as_str())),
            ("target", Value::from(target.as_str())),
            ("magicka", Value::from(magicka(e))),
        ]);
        if job.ability == "heal" {
            let healed = if self_target {
                let before = e.health;
                e.health = (e.health + HEAL_AMOUNT).min(e.max_health);
                Some((e.health - before, e.health))
            } else {
                self.entities.get_mut(&target).map(|t| {
                    let before = t.health;
                    t.health = (t.health + HEAL_AMOUNT).min(t.max_health);
                    (t.health - before, t.health)
                })
            };
            self.dirty.insert(target.clone());
            if let Some((amount, health)) = healed {
                d.insert("amount".into(), Value::from(amount));
                d.insert("health".into(), Value::from(health));
            }
        } else {
            let id = e.id.clone();
            let killed = self.damage(&target, FLAMES_DAMAGE, Some(&id), "fire");
            d.insert("amount".into(), Value::from(FLAMES_DAMAGE));
            d.insert("killed".into(), Value::from(killed));
        }
        e.animation = Some(crate::world::Animation {
            name: "cast".to_string(),
            remaining_ms: Some(300),
        });
        self.end_rpg_action(e, "use_ability", d);
    }

    /// `appearance` (na hora): troca o avatar sem mexer na ação em andamento.
    pub(crate) fn companion_appearance(&mut self, id: &str, r: &CompanionAppearance) -> Outcome {
        let wanted = r.avatar.trim().to_ascii_lowercase();
        let avatar = if wanted.is_empty() {
            AVATARS[0].to_string()
        } else if AVATARS.contains(&wanted.as_str()) {
            wanted
        } else {
            return Err(invalid(format!(
                "unknown_avatar: avatar desconhecido `{}` (aceitos: {})",
                r.avatar.trim(),
                AVATARS.join(", ")
            )));
        };
        self.with_entity(id, |_, e| e.avatar = avatar.clone());
        Ok(ok_reply(
            format!("aparência trocada para {avatar}"),
            data([
                ("action", Value::from("appearance")),
                ("avatar", Value::from(avatar)),
            ]),
            None,
        ))
    }

    // ------------------------------------------------------------------
    // Regra de controle, queda e magia
    // ------------------------------------------------------------------

    /// O jogo toma a companheira por `ms` (a ação atual termina com `interrupted`). Se ela já
    /// está com o jogo, só estica o tempo (sem novo evento).
    pub(crate) fn release_control(&mut self, id: &str, cause: &str, ms: i64) {
        self.with_entity(id, |w, e| {
            if let Some(c) = e.control.as_mut() {
                c.remaining_ms = c.remaining_ms.max(ms);
                return;
            }
            w.interrupt_action(e, "interrupted");
            w.clear_target(e);
            e.behavior = Behavior::Idle;
            e.vel = Vec3::new(0.0, e.vy, 0.0);
            e.control = Some(GameControl {
                cause: cause.to_string(),
                remaining_ms: ms,
            });
            w.push_event(
                COMPANION_CONTROL_RELEASED,
                Some(&e.id),
                None,
                data([("cause", cause)]),
                None,
            );
        });
    }

    fn companion_ids(&self) -> Vec<String> {
        self.entities
            .values()
            .filter(|e| e.kind == Kind::Companion)
            .map(|e| e.id.clone())
            .collect()
    }

    /// Tick do protocolo 1.9 na companheira: queda, controle e magia.
    pub(crate) fn tick_rpg_companion(&mut self, e: &mut Entity, dt: i64) {
        if let Some(rem) = e.downed_ms.as_mut() {
            *rem -= dt;
            if *rem <= 0 {
                e.downed_ms = None;
                e.pose = "standing".to_string();
                let health = e.health;
                self.push_event(
                    COMPANION_RECOVERED,
                    Some(&e.id),
                    None,
                    data([("health", health)]),
                    None,
                );
            }
        }
        if let Some(c) = e.control.as_mut() {
            c.remaining_ms -= dt;
            if c.remaining_ms <= 0 && e.downed_ms.is_none() {
                let cause = c.cause.clone();
                e.control = None;
                self.push_event(
                    COMPANION_CONTROL_RESTORED,
                    Some(&e.id),
                    None,
                    data([("cause", cause)]),
                    None,
                );
            }
        }
        let mana = magicka(e);
        if mana < MAGICKA_MAX {
            set_magicka(e, mana + MAGICKA_REGEN_PER_S * dt as f64 / 1000.0);
            self.dirty.insert(e.id.clone());
        }
    }

    /// `location.changed` automático: o jogador cruzou `x = 100`.
    pub(crate) fn tick_location(&mut self) {
        let Some(x) = self.entities.get(PLAYER_ID).map(|p| p.pos.x) else {
            return;
        };
        let beyond = x >= TOWN_BORDER_X;
        if beyond == self.rpg.beyond_border {
            return;
        }
        self.rpg.beyond_border = beyond;
        let (id, kind) = if beyond {
            (WILDS_ID, "wilderness")
        } else {
            (TOWN_ID, "town")
        };
        self.change_location(id, kind);
    }

    fn change_location(&mut self, id: &str, kind: &str) {
        let previous = std::mem::replace(&mut self.rpg.location, id.to_string());
        let discovered = self.rpg.visited.insert(id.to_string());
        let name = id.strip_prefix("mock:").unwrap_or(id).to_string();
        self.push_event(
            LOCATION_CHANGED,
            Some(PLAYER_ID),
            None,
            data([
                ("location", Value::from(id)),
                ("name", Value::from(name)),
                ("kind", Value::from(kind)),
                ("discovered", Value::from(discovered)),
                ("previous", Value::from(previous)),
            ]),
            None,
        );
    }

    // ------------------------------------------------------------------
    // Comandos de teste no chat (`/mb ...`)
    // ------------------------------------------------------------------

    /// `/mb <comando> [args]` (sem o `/mb`). Devolve a resposta do `Chat`.
    pub(crate) fn mb_command(&mut self, line: &str) -> Outcome {
        let line = line.trim();
        let (cmd, rest) = line.split_once(' ').unwrap_or((line, ""));
        let rest = rest.trim();
        let reply = |what: &str, extra: HashMap<String, Value>| {
            let mut d = extra;
            d.insert("command".into(), Value::from(format!("mb {line}")));
            Ok(ok_reply(format!("mock: {what}"), d, None))
        };
        match cmd {
            "dialogue" => {
                let text = if rest.is_empty() {
                    "Olá, viajante."
                } else {
                    rest
                };
                let speaker = "mock-npc-1";
                let speaker_name = self
                    .entities
                    .get(speaker)
                    .map(|e| e.name.clone())
                    .unwrap_or_else(|| "Aldeão".to_string());
                let source = self.entities.contains_key(speaker).then_some(speaker);
                self.push_event(
                    DIALOGUE_LINE,
                    source,
                    Some(PLAYER_ID),
                    data([
                        ("text", Value::from(text)),
                        ("topic", Value::from("mock")),
                        ("choice", Value::from(false)),
                        ("speaker_name", Value::from(speaker_name)),
                    ]),
                    None,
                );
                let ids = self.companion_ids();
                for id in &ids {
                    self.release_control(id, "dialogue", DIALOGUE_CONTROL_MS);
                }
                reply("diálogo", data([("companions", Value::from(ids.len()))]))
            }
            "scene" => {
                let ms = if rest.is_empty() {
                    SCENE_DEFAULT_MS
                } else {
                    rest.parse::<i64>()
                        .map_err(|_| invalid(format!("/mb scene: tempo inválido `{rest}` (ms)")))?
                };
                let ms = ms.clamp(TICK_MIN_MS, SCENE_MAX_MS);
                let ids = self.companion_ids();
                for id in &ids {
                    self.release_control(id, "scene", ms);
                }
                reply(
                    "cena",
                    data([
                        ("companions", Value::from(ids.len())),
                        ("ms", Value::from(ms)),
                    ]),
                )
            }
            "downed" => {
                let ids = self.companion_ids();
                for id in &ids {
                    self.with_entity(id, |w, e| {
                        e.downed_ms = Some(DOWNED_MS);
                        e.pose = "downed".to_string();
                        w.push_event(
                            COMPANION_DOWNED,
                            Some(&e.id),
                            None,
                            data([
                                ("cause", Value::from("damage")),
                                ("health", Value::from(e.health)),
                            ]),
                            None,
                        );
                    });
                    self.release_control(id, "downed", DOWNED_MS);
                }
                reply("caída", data([("companions", Value::from(ids.len()))]))
            }
            "quest" => {
                let mut parts = rest.split_whitespace();
                let (Some(quest), Some(stage)) = (parts.next(), parts.next()) else {
                    return Err(invalid("/mb quest <id> <stage>"));
                };
                let stage: i64 = stage
                    .parse()
                    .map_err(|_| invalid(format!("/mb quest: estágio inválido `{stage}`")))?;
                let state = match stage {
                    s if s < 0 => "failed",
                    0 => "started",
                    s if s >= 100 => "completed",
                    _ => "objective",
                };
                let name = quest.strip_prefix("mock:").unwrap_or(quest).to_string();
                self.push_event(
                    QUEST_UPDATED,
                    None,
                    None,
                    data([
                        ("quest", Value::from(quest)),
                        ("name", Value::from(name)),
                        ("stage", Value::from(stage)),
                        ("objective", Value::from(format!("Objetivo {stage}"))),
                        ("state", Value::from(state)),
                    ]),
                    None,
                );
                reply("missão", data([("state", state)]))
            }
            "location" => {
                let mut parts = rest.split_whitespace();
                let Some(id) = parts.next() else {
                    return Err(invalid("/mb location <id> <kind>"));
                };
                let kind = parts.next().unwrap_or("other");
                if !LOCATION_KINDS.contains(&kind) {
                    return Err(invalid(format!(
                        "/mb location: tipo desconhecido `{kind}` (use {})",
                        LOCATION_KINDS.join(", ")
                    )));
                }
                self.change_location(id, kind);
                reply("lugar", data([("location", id)]))
            }
            "vr" => {
                let (what, d) = self.vr_command(rest)?;
                reply(&what, d)
            }
            "progress" => {
                let (what, d) = self.progress_command(rest)?;
                reply(&what, d)
            }
            _ => Err(invalid(
                "comandos do mock: /mb dialogue <texto>, /mb quest <id> <stage>, /mb location <id> <kind>, /mb downed, /mb scene <ms>, /mb vr <gesto> [mão], /mb progress <chave> [estado]",
            )),
        }
    }

    // ------------------------------------------------------------------
    // `activate` do jogador (Player.Task)
    // ------------------------------------------------------------------

    /// Resolve o alvo do `activate` (o fim, inclusive as falhas, sai no tick).
    pub(crate) fn activate_job(&self, r: &PlayerActivate) -> Result<ActivateJob, CommandResult> {
        if r.position.as_ref().is_some_and(|p| !p.is_finite()) {
            return Err(invalid("activate: `position` com valores não finitos"));
        }
        let mut target = self.resolve_target(PLAYER_ID, &r.entity_id, r.position.as_ref());
        if let (Ok(t), Some(p)) = (&target, self.entities.get(PLAYER_ID)) {
            let eye = p.eye();
            let far = self
                .target_center(t)
                .is_none_or(|c| c.distance(&eye) > crate::player_tasks::PLAYER_REACH_M);
            if far {
                target = Err("too_far");
            }
        }
        Ok(ActivateJob {
            target,
            elapsed_ms: 0,
        })
    }

    /// Um tick do `activate`: `None` = continua; `Some(Ok(dados))` = sucesso;
    /// `Some(Err((motivo, dados)))` = falha.
    #[allow(clippy::type_complexity)]
    pub(crate) fn tick_activate(
        &mut self,
        job: &mut ActivateJob,
        dt: i64,
    ) -> Option<Result<HashMap<String, Value>, (&'static str, HashMap<String, Value>)>> {
        let target = match &job.target {
            Err(reason) => return Some(Err((reason, HashMap::new()))),
            Ok(t) => t.clone(),
        };
        let base = data([
            ("target", Value::from(target.id.as_str())),
            ("kind", Value::from(target.kind)),
        ]);
        let Some(center) = self.target_center(&target) else {
            return Some(Err(("not_found", base)));
        };
        if let Some(p) = self.entities.get_mut(PLAYER_ID) {
            p.face_towards(&center);
        }
        job.elapsed_ms += dt;
        if job.elapsed_ms < self.operate_ms(&target) {
            return None;
        }
        Some(self.operate_target(&target, Actor::Player))
    }
}

/// Menor tempo de uma cena (um tick do mock).
const TICK_MIN_MS: i64 = crate::world::TICK_MS;

/// Dados do `activate` interrompido (o alvo, se havia).
pub(crate) fn activate_data(job: &ActivateJob) -> HashMap<String, Value> {
    match &job.target {
        Ok(t) => data([
            ("target", Value::from(t.id.as_str())),
            ("kind", Value::from(t.kind)),
        ]),
        Err(_) => HashMap::new(),
    }
}
