//! O que os dois jogos dividem do mundo: trancas, alavancas e quebra-cabeças resolvidos, e os itens-chave. Cada coisa tem
//! no jogo um número que é o mesmo em qualquer computador, e vale em qualquer lugar do mapa. O saque e o dinheiro ficam de fora: cada
//! jogo entrega os seus. As caixas quebram para todos, e cada um acha dentro o que é seu.
//!
//! As portas comuns se fecham sozinhas atrás de quem passa, e por isso não são marcas: cada jogo conta quais a pessoa dele abriu, e elas
//! ficam abertas nos outros enquanto estiverem lá. Também se abrem quando o corpo de um amigo chega.

use std::collections::{HashMap, HashSet};
use std::time::{Duration, Instant};

use mb_coop::{Act, Mark};
use mb_re_types::db::Db;
use mb_re_types::engine::Object;
use mb_re_types::list::{array, by_number};
use mb_re_types::object::{Family, Four, Slot, function, some};

type GetStatic = extern "system-unwind" fn(Object) -> Object;
type Get = extern "system-unwind" fn(Object, Object) -> Object;
type Number = extern "system-unwind" fn(Object, Object) -> i32;
type Is = extern "system-unwind" fn(Object, Object) -> bool;
type IsItem = extern "system-unwind" fn(Object, i32) -> bool;
type Do = extern "system-unwind" fn(Object, Object);
type Take = extern "system-unwind" fn(Object, Object, Object) -> bool;
type Switch = extern "system-unwind" fn(Object, Object, bool);
type SwitchBy = extern "system-unwind" fn(Object, Object, bool, Object, Object);
type Real = extern "system-unwind" fn(Object, Object) -> f32;
type GetFour = extern "system-unwind" fn(*mut Four, Object, Object) -> *mut Four;
type Open = extern "system-unwind" fn(Object, Object, i32, bool);
type FindBy = extern "system-unwind" fn(Object, u32) -> Object;

/// O que, feito uma vez, está feito para todos.
const ONCE: &[&str] = &[
    "GmAppearanceDoor",
    "GmAtticAccessDoor",
    "GmAttachWindowBoard",
    "GmAutoDoor",
    "GmBarvatorGate",
    "GmBigDoor",
    "GmBlastFurnaceCoverOpenLever",
    "GmBlastFurnaceLever",
    "GmBreakDoor",
    "GmBreakWall",
    "GmChain",
    "GmCorrelatedShutterBase",
    "GmCrank",
    "GmCrestPuzzleDoor",
    "GmDoorLockBase",
    "GmDoorPryopen",
    "GmDrawbridge",
    "GmFlagLever",
    "GmFoldableLadder",
    "GmHeptaPuzzle",
    "GmHoneyCombPuzzle",
    "GmLever",
    "GmLockWall",
    "GmMotionDoor",
    "GmMotionHatch",
    "GmOneShotDialLock",
    "GmPedestalLinkedDoor",
    "GmPowerSupplyLever",
    "GmPutItemsPedestal",
    "GmPuzzleAmida",
    "GmPuzzleCrystalBall",
    "GmPuzzleLantern",
    "GmPuzzleStainedGlass",
    "GmShutterItemInsertionPoint",
    "GmSimpleGate",
    "GmSlideGate",
    "GmStonePiecePuzzle",
    "GmSwitchLever",
    "GmSwordShutter",
    "GmThumbTurn",
    "GmUnlockPuzzle",
    "GmUseItem",
    "GmUseItemGate",
    "GmVillageShrine",
    "GmWindowBoard",
];

/// Dessas, as que são uma passagem que se abre: só delas a pessoa é avisada.
fn is_door(kind: &str) -> bool {
    const WORDS: [&str; 5] = ["Door", "Gate", "Shutter", "Hatch", "ThumbTurn"];
    WORDS.iter().any(|w| kind.contains(w))
}

/// O que guarda itens: quebra ou abre para todos na hora, e cada um pega do seu jogo o que havia dentro. O baú de guardar as coisas da
/// pessoa (`GmItemBox`) não entra. É tanto que ninguém é avisado.
const HOLDERS: &[&str] = &[
    "GmWoodBoxBase",
    "GmBreakObj",
    "GmChimeraHeadCase",
    "GmCubeCase",
    "GmGlassBox",
    "GmGrateBox",
    "GmKeyItemCase",
    "GmLocker",
    "GmLowChest",
    "GmMedalLocker",
    "GmOpenBox",
    "GmSafeBox",
    "GmShelves",
    "GmSimpleBreak",
];

/// O tipo de coisa, nos três bits de cima do número (`ContextID.EntityCategory`).
const GIMMICK: u32 = 1;
const ITEM: u32 = 2;
const DYNAMIC: u32 = 5;

/// Uma marca que a sala aceita mesmo sem o lugar dela estar carregado.
pub fn is_from_elsewhere(id: u32) -> bool {
    matches!(id >> 29, GIMMICK | DYNAMIC)
}

pub struct Calls {
    id: Get,
    code: Number,
    find: FindBy,

    gimmicks: GetStatic,
    moving: Slot,
    core_id: Get,
    core_context: Get,
    parts: Slot,
    flag: Is,
    set_flag: SwitchBy,
    far_flag: Is,
    set_far_flag: Switch,
    doors: Family,
    /// E se é uma porta.
    once: Vec<(Family, bool)>,
    holders: Vec<Family>,
    everything: Slot,
    value: Real,
    side: Number,
    open: Open,
    keep: Switch,
    body: Get,
    transform: Get,
    place: GetFour,
    contexts: Family,
    door_contexts: Family,

    items: GetStatic,
    all_items: Get,
    item: Number,
    count: Number,
    deleted: Is,
    delete: Do,
    item_contexts: Family,
    is_key: IsItem,
    make: Get,
    head: Get,
    keys: Get,
    pick_up: Take,
}

impl Calls {
    pub fn find(types: &Db) -> Result<Self, String> {
        const DOOR: &str = "chainsaw.GmDoor";
        const BASE: &str = "chainsaw.GmBase";
        const FAR: &str = "chainsaw.GimmickContext";
        const DROP: &str = "chainsaw.DropItemContext";
        const CORE: &str = "chainsaw.GimmickCore";
        let families = |all: &[&str]| -> Result<Vec<Family>, String> {
            let one = |n: &&str| Family::of(types, &format!("chainsaw.{n}"));
            all.iter().map(one).collect()
        };
        // SAFETY: as assinaturas são as que o banco diz, no formato do motor.
        unsafe {
            Ok(Self {
                id: function(types, "chainsaw.Context", "get_ID", &[])?,
                code: function(types, "chainsaw.ContextID", "get_Code", &[])?,
                find: function(
                    types,
                    "chainsaw.ContextID",
                    "findContext",
                    &["System.UInt32"],
                )?,
                gimmicks: function(types, "chainsaw.GimmickManager", "get_Instance", &[])?,
                moving: Slot::of(types, "chainsaw.GimmickManager", "_MoveArray")?,
                core_id: function(types, CORE, "get_ID", &[])?,
                core_context: function(types, CORE, "get_GmkContext", &[])?,
                parts: Slot::of(types, CORE, "_GimmickMove")?,
                flag: function(types, BASE, "getGmFlag", &[])?,
                set_flag: function(types, BASE, "setGmFlag", &[])?,
                far_flag: function(types, FAR, "getGmFlag", &[])?,
                set_far_flag: function(types, FAR, "setGmFlag", &[])?,
                doors: Family::of(types, DOOR)?,
                once: (families(ONCE)?.into_iter())
                    .zip(ONCE.iter().map(|n| is_door(n)))
                    .collect(),
                holders: families(HOLDERS)?,
                everything: Slot::of(types, "chainsaw.GimmickManager", "_Context")?,
                value: function(types, DOOR, "get_OpenValue", &[])?,
                side: function(types, DOOR, "get_OpenSide", &[])?,
                open: function(types, DOOR, "setOpen", &[])?,
                keep: function(types, DOOR, "setNeedOpenSelf", &[])?,
                body: function(types, CORE, "get_GameObject", &[])?,
                transform: function(types, "via.GameObject", "get_Transform", &[])?,
                place: function(types, "via.Transform", "get_Position", &[])?,
                contexts: Family::of(types, FAR)?,
                door_contexts: Family::of(types, "chainsaw.GmContextDoor")?,
                items: function(types, "chainsaw.DropItemManager", "get_Instance", &[])?,
                all_items: function(types, "chainsaw.DropItemManager", "collectDropItem", &[])?,
                item: function(types, DROP, "getItemID", &[])?,
                count: function(types, DROP, "getCount", &[])?,
                deleted: function(types, DROP, "isDeleted", &[])?,
                delete: function(types, DROP, "delete", &[])?,
                item_contexts: Family::of(types, DROP)?,
                is_key: function(types, "chainsaw.ItemIDDefine", "isKeyItem", &[])?,
                make: function(types, DROP, "generateItemData", &[])?,
                head: function(types, "chainsaw.CharacterContext", "get_HeadUpdater", &[])?,
                keys: function(
                    types,
                    "chainsaw.PlayerHeadUpdater",
                    "get_KeyItemInventoryController",
                    &[],
                )?,
                pick_up: function(
                    types,
                    "chainsaw.KeyItemInventoryController",
                    "pickupItem",
                    &["chainsaw.Item"],
                )?,
            })
        }
    }

    fn code_of(&self, c: Object, id: Object) -> Option<u32> {
        Some((self.code)(c, some(id)?) as u32).filter(|n| *n != 0)
    }

    /// Tudo o que se mexe no cenário carregado.
    fn cores(&self, c: Object) -> Vec<Object> {
        let all = some((self.gimmicks)(c)).and_then(|g| self.moving.get(g));
        all.map(array).unwrap_or_default()
    }

    /// As portas comuns carregadas, com o número e onde estão.
    fn doors(&self, c: Object) -> Vec<(u32, Object, [f32; 3])> {
        let one = |core: Object| {
            some((self.core_context)(c, some(core)?))?;
            let parts = array(self.parts.get(core)?);
            let door = parts.into_iter().find(|p| self.doors.has(*p))?;
            let spot = some((self.transform)(c, some((self.body)(c, core))?))?;
            let mut at = Four([0.0; 4]);
            (self.place)(&mut at, c, spot);
            let [x, y, z, _] = at.0;
            let code = self.code_of(c, (self.core_id)(c, core))?;
            Some((code, door, [x, y, z]))
        };
        self.cores(c).into_iter().filter_map(one).collect()
    }

    /// O que está feito em qualquer lugar do mapa, carregado ou não. As portas comuns não contam.
    fn done_anywhere(&self, c: Object) -> Vec<u32> {
        let all = some((self.gimmicks)(c)).and_then(|g| self.everything.get(g));
        let done = |(code, at): (u32, Object)| {
            let known = self.contexts.has(at) && !self.door_contexts.has(at);
            (known && is_from_elsewhere(code) && (self.far_flag)(c, at)).then_some(code)
        };
        let all = all.map(by_number).unwrap_or_default();
        all.into_iter().filter_map(done).collect()
    }

    /// O que está carregado e se divide.
    fn near(&self, c: Object) -> Vec<Near> {
        let one = |core: Object| {
            let code = self.code_of(c, (self.core_id)(c, some(core)?))?;
            // Sem o contexto, ele ainda está nascendo.
            some((self.core_context)(c, core))?;
            let parts = array(self.parts.get(core)?);
            parts.into_iter().find_map(|part| {
                let holds = self.holders.iter().any(|f| f.has(part));
                let once = self.once.iter().find(|(f, _)| f.has(part));
                let door = once.map(|(_, door)| *door).or(holds.then_some(false))?;
                Some(Near {
                    code,
                    part,
                    done: (self.flag)(c, part),
                    door,
                })
            })
        };
        self.cores(c).into_iter().filter_map(one).collect()
    }
}

/// Uma peça do cenário carregado.
struct Near {
    code: u32,
    part: Object,
    done: bool,
    /// Uma passagem. O resto (caixas, alavancas, quebra-cabeças) acontece sem aviso.
    door: bool,
}

/// O que a sala já sabe do mundo.
#[derive(Default)]
pub struct Things {
    done: HashSet<u32>,
    /// Feito no jogo de um amigo, e aqui o lugar ainda não carregou.
    owed: HashSet<u32>,
    /// O que dizer do que se faz: as portas e os itens-chave.
    acts: HashMap<u32, (Act, String)>,
    /// Que itens são chaves, já perguntado.
    keys: HashMap<i32, bool>,
    /// Portas que um amigo segura abertas, e com o quanto estavam abertas.
    held: HashMap<u32, f32>,
    /// Portas que a pessoa daqui abriu, e as fechadas na última olhada: só a que estava fechada pode ter sido ela.
    opened: HashSet<u32>,
    shut: HashSet<u32>,
    looked: Option<Instant>,
}

/// A que distância da porta o amigo a empurra, e de quanto em quanto tempo se olha.
const PUSH_M: f32 = 1.5;
const LOOK: Duration = Duration::from_millis(100);
/// Daqui para baixo ela está fechada (vai de 0 a 100).
const SHUT: f32 = 5.0;

/// Está fechada, ou voltando a se fechar em cima de quem passa?
fn closing(before: Option<f32>, value: f32) -> bool {
    value < SHUT || before.is_some_and(|b| value < b)
}

/// As portas que alguém abriu, junto do que o corpo dele toca: `d:537659132.537659133`.
const DOORS: &str = "d:";
/// Quantas cabem: ninguém abre mais do que isso de uma vez.
const MOST_DOORS: usize = 6;

/// O que não der para ler fica de fora: o texto vem de outro computador.
pub fn doors_in(text: &str) -> Vec<u32> {
    let all = text.split(' ').find_map(|p| p.strip_prefix(DOORS));
    let all = all.into_iter().flat_map(|t| t.split('.'));
    all.filter_map(|n| n.parse().ok())
        .take(MOST_DOORS)
        .collect()
}

/// Algum amigo está junto desta porta?
fn pushed(door: [f32; 3], friends: &[[f32; 3]]) -> bool {
    let near = |f: &[f32; 3]| {
        let flat = (f[0] - door[0]).hypot(f[2] - door[2]);
        flat <= PUSH_M && (f[1] - door[1]).abs() <= PUSH_M
    };
    friends.iter().any(near)
}

impl Things {
    /// Outra partida, ou o fim da sala.
    pub fn forget(&mut self) {
        (self.done, self.owed) = Default::default();
        (self.opened, self.shut) = Default::default();
    }

    /// O que há e se está feito. Aproveita e faz aqui o que falta e já carregou.
    pub fn marks(
        &mut self,
        c: Object,
        calls: &Calls,
        mut name: impl FnMut(i32) -> String,
    ) -> Vec<Mark> {
        let mut found: HashMap<u32, (String, bool)> = HashMap::new();
        // O que está longe entra calado: já estava feito antes da sala, ou foi um amigo que contou.
        self.done.extend(calls.done_anywhere(c));
        for near in calls.near(c) {
            let code = near.code;
            if near.done {
                self.owed.remove(&code);
                self.done.insert(code);
            } else if self.owed.contains(&code) {
                calls.finish(c, near.part);
            }
            let name = if near.door { "porta" } else { "" };
            if near.door {
                self.acts.insert(code, (Act::Door, String::new()));
            }
            found.insert(code, (name.into(), self.is_done(code)));
        }
        for code in self.done.iter().chain(&self.owed) {
            let far = || (String::new(), true);
            found.entry(*code).or_insert_with(far);
        }
        let all = some((calls.items)(c)).and_then(|i| some((calls.all_items)(c, i)));
        for item in all.map(array).unwrap_or_default() {
            let Some(item) = some(item) else { continue };
            let kind = (calls.item)(c, item);
            let key = self.keys.entry(kind);
            if !*key.or_insert_with(|| (calls.is_key)(c, kind)) {
                continue;
            }
            if let Some(code) = calls.code_of(c, (calls.id)(c, item)) {
                let gone = (calls.deleted)(c, item) || (calls.count)(c, item) <= 0;
                let name = name(kind);
                self.acts.insert(code, (Act::Key, name.clone()));
                found.insert(code, (name, gone));
            }
        }
        let mark = |(id, (name, on))| Mark {
            id,
            milestone: false,
            name,
            on,
        };
        found.into_iter().map(mark).collect()
    }

    /// O que se fez nesta marca. `None` = nada que valha um aviso.
    pub fn act(&self, code: u32) -> Option<(Act, String)> {
        self.acts.get(&code).cloned()
    }

    fn is_done(&self, code: u32) -> bool {
        self.done.contains(&code) || self.owed.contains(&code)
    }

    /// Um amigo já fez isto, e aqui só acontece quando a área dele carregar.
    pub fn waits(&self, code: u32) -> bool {
        self.owed.contains(&code)
    }

    /// Um amigo fez isto no jogo dele. Falso = aqui não há como.
    pub fn raise(&mut self, c: Object, calls: &Calls, me: Object, id: u32) -> bool {
        match id >> 29 {
            GIMMICK | DYNAMIC => {
                if !self.done.contains(&id) {
                    self.owed.insert(id);
                    calls.finish_far(c, id);
                }
                true
            }
            ITEM => calls.hand_over(c, me, id).is_some(),
            _ => false,
        }
    }

    /// Faz agora o que já dá: quem está perto vê na hora.
    pub fn settle(&mut self, c: Object, calls: &Calls) {
        if self.owed.is_empty() {
            return;
        }
        for near in calls.near(c) {
            if !near.done && self.owed.contains(&near.code) {
                calls.finish(c, near.part);
                // Já valeu aqui: não é algo que espera a pessoa chegar.
                if (calls.flag)(c, near.part) {
                    self.owed.remove(&near.code);
                    self.done.insert(near.code);
                }
            }
        }
    }

    /// As portas que a pessoa daqui abriu, para os amigos.
    pub fn doors_text(&self) -> Option<String> {
        let mut all: Vec<_> = self.opened.iter().copied().collect();
        all.sort_unstable();
        let all: Vec<_> = (all.iter().take(MOST_DOORS)).map(u32::to_string).collect();
        (!all.is_empty()).then(|| format!("{DOORS}{}", all.join(".")))
    }

    /// O que se viu de uma porta que nenhum amigo segura. Se ela abriu daqui, foi a pessoa.
    fn watch(&mut self, code: u32, value: f32, was_held: bool) {
        if value < SHUT {
            self.shut.insert(code);
            self.opened.remove(&code);
        } else if self.shut.remove(&code) && !was_held {
            self.opened.insert(code);
        }
    }

    /// Um amigo na porta a empurra, e a que ele abriu no jogo dele abre aqui, mesmo sem ninguém perto. Ela fica aberta enquanto isso
    /// vale; depois se fecha sozinha, como a do jogo.
    pub fn push(&mut self, c: Object, calls: &Calls, friends: &[[f32; 3]], theirs: &[u32]) {
        let now = Instant::now();
        let waited = self.looked.is_none_or(|at| now - at >= LOOK);
        if !waited || friends.is_empty() && self.held.is_empty() {
            return;
        }
        self.looked = Some(now);
        let mut held = HashMap::new();
        for (id, door, at) in calls.doors(c) {
            let value = (calls.value)(c, door);
            if pushed(at, friends) || theirs.contains(&id) {
                self.shut.remove(&id);
                if closing(self.held.get(&id).copied(), value) {
                    (calls.open)(c, door, (calls.side)(c, door), true);
                }
                (calls.keep)(c, door, true);
                held.insert(id, value);
            } else {
                let was_held = self.held.contains_key(&id);
                if was_held {
                    (calls.keep)(c, door, false);
                }
                self.watch(id, value, was_held);
            }
        }
        self.held = held;
    }
}

impl Calls {
    fn finish(&self, c: Object, part: Object) {
        let nothing = std::ptr::null_mut();
        (self.set_flag)(c, part, true, nothing, nothing);
    }

    /// Longe dali só se anota: o jogo monta o lugar já assim quando carregar.
    fn finish_far(&self, c: Object, id: u32) {
        let Some(at) = some((self.find)(c, id)) else {
            return;
        };
        let known = self.contexts.has(at) && !self.door_contexts.has(at);
        if known && !(self.far_flag)(c, at) {
            (self.set_far_flag)(c, at, true);
        }
    }

    /// O item-chave que um amigo pegou: um para a pessoa daqui, e o do chão some.
    fn hand_over(&self, c: Object, me: Object, id: u32) -> Option<()> {
        let at = some((self.find)(c, id)).filter(|at| self.item_contexts.has(*at))?;
        if (self.deleted)(c, at) || (self.count)(c, at) <= 0 {
            return Some(());
        }
        // Só os itens-chave: nunca o saque nem o dinheiro.
        (self.is_key)(c, (self.item)(c, at)).then_some(())?;
        let bag = some((self.keys)(c, some((self.head)(c, me))?))?;
        let item = some((self.make)(c, at))?;
        (self.pick_up)(c, bag, item).then(|| (self.delete)(c, at))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_what_is_done_once_waits_for_its_place() {
        // Números lidos no jogo: uma porta da vila, uma tranca do lago.
        assert!(is_from_elsewhere(537_659_132) && is_from_elsewhere(2_850_283_630));
        for other in [ITEM << 29 | 7, 3 << 29 | 7, 7] {
            assert!(!is_from_elsewhere(other));
        }
    }

    #[test]
    fn boxes_open_to_everyone_without_a_word_and_the_storage_stays_alone() {
        assert!(HOLDERS.iter().all(|n| !ONCE.contains(n)));
        for own in ["GmItemBox", "GmSaveLoadWoodBox", "GmOilDrum"] {
            assert!(!ONCE.contains(&own) && !HOLDERS.contains(&own), "{own}");
        }
    }

    #[test]
    fn only_what_opens_a_way_is_told() {
        for door in ["GmDoorPryopen", "GmSimpleGate", "GmSwordShutter"] {
            assert!(ONCE.contains(&door) && is_door(door), "{door}");
        }
        for other in ["GmLever", "GmChain", "GmPuzzleLantern", "GmWindowBoard"] {
            assert!(ONCE.contains(&other) && !is_door(other), "{other}");
        }
        assert!(!HOLDERS.iter().any(|n| is_door(n)));
    }

    #[test]
    fn a_door_opens_to_a_friend_beside_it() {
        let door = [10.0, 5.0, 0.0];
        assert!(pushed(door, &[[50.0, 5.0, 0.0], [10.8, 5.1, 0.6]]));
        assert!(!pushed(door, &[[12.0, 5.0, 0.0]]), "longe");
        assert!(!pushed(door, &[[10.0, 8.0, 0.0]]), "no andar de cima");
        assert!(!pushed(door, &[]));
        assert!(closing(None, 0.0) && !closing(None, 40.0));
        assert!(!closing(Some(40.0), 60.0) && closing(Some(60.0), 55.0));
    }

    #[test]
    fn only_the_door_the_person_opened_is_told() {
        let mut t = Things::default();
        t.watch(7, 40.0, false);
        assert_eq!(t.doors_text(), None, "já estava aberta");
        t.watch(7, 0.0, false);
        t.watch(9, 0.0, false);
        t.watch(7, 20.0, false);
        t.watch(9, 20.0, true);
        assert_eq!(t.doors_text().as_deref(), Some("d:7"), "a 9 foi um amigo");
        let said = format!("0:1000.160.0.0.0 {}", t.doors_text().unwrap());
        assert_eq!(doors_in(&said), [7]);
        assert_eq!(super::super::moves::read(&said).len(), 1);
        assert!(doors_in("0:1000.160.0.0.0").is_empty() && doors_in("d:x.-1").is_empty());
        t.watch(7, 1.0, false);
        assert_eq!(t.doors_text(), None, "fechou");
    }

    #[test]
    fn what_a_friend_did_far_away_is_done_here_too() {
        let mut t = Things::default();
        t.owed.insert(5);
        assert!(t.is_done(5) && !t.is_done(6));
        t.forget();
        assert!(!t.is_done(5));
    }
}
