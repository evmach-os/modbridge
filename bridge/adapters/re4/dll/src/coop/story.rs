//! A história: o jogo a guarda em marcas, por grupos (um para cada lugar, capítulo, objetivo e cena), e tudo o que acontece liga e olha essas
//! marcas. Cada uma tem na sala um número, igual em qualquer computador. O capítulo também é uma marca: quem entra vai para o de quem
//! hospeda, e quando um avança os outros vão junto, pela troca de capítulo do próprio jogo.

use std::time::Instant;

use mb_coop::{Act, Chapter, Go, Mark, Told};
use mb_re_types::db::Db;
use mb_re_types::engine::Object;
use mb_re_types::list::{array, objects};
use mb_re_types::object::{Slot, function, some, text};
use mb_re_types::words::Words;

type GetStatic = extern "system-unwind" fn(Object) -> Object;
type Get = extern "system-unwind" fn(Object, Object) -> Object;
type Number = extern "system-unwind" fn(Object, Object) -> i32;
type Count = extern "system-unwind" fn(Object, Object) -> u32;
type Is = extern "system-unwind" fn(Object, Object, i32) -> bool;
type Do = extern "system-unwind" fn(Object, Object);
type Raise = extern "system-unwind" fn(Object, Object, Object, i32, i32);
type Create = extern "system-unwind" fn(Object, Object) -> Object;
type Fill = extern "system-unwind" fn(Object, Object, i32, Object);
type Clock = extern "system-unwind" fn(Object, Object) -> u64;
type Ask = extern "system-unwind" fn(Object, Object, Object, Object);

/// Os três bits de cima que nenhum número do jogo usa.
const STORY: u32 = 7 << 29;
/// O primeiro grupo é o dos capítulos: vem antes de tudo o que é da história.
const CHAPTERS: u32 = 0;
const GROUPS: u32 = 0x1FFF;
/// O último é o dos chefes, um lugar para cada tipo de inimigo: `chainsaw.CharacterKindID` a partir daqui.
const BOSSES: u32 = GROUPS - 1;
const FIRST_KIND: i32 = 200_000;

pub fn is_story(id: u32) -> bool {
    id & STORY == STORY
}

fn number(group: u32, place: u32) -> Option<u32> {
    (group < GROUPS && place <= 0xFFFF).then_some(STORY | group << 16 | place)
}

/// O chefe que uma marca conta. O jogo não guarda os nomes num lugar que se leia: aqui só os reconhecidos sem dúvida.
fn boss(place: u32) -> &'static str {
    match place {
        6 => "El Gigante",
        7 => "Del Lago",
        11 => "Krauser",
        _ => "um chefe",
    }
}

/// O que se fez numa marca da história, para o aviso. As outras não têm palavras: quem fala é o próprio jogo.
pub fn act(id: u32) -> Option<(Act, String)> {
    let (group, n) = place(id);
    (group == BOSSES).then(|| (Act::Boss, boss(n).to_string()))
}

fn place(id: u32) -> (u32, u32) {
    (id >> 16 & GROUPS, id & 0xFFFF)
}

/// As lições, os documentos lidos e o que é de teste são de cada um.
fn is_shared(group: &str) -> bool {
    const ALL: &[&str] = &[
        "Location",
        "Chapter",
        "PurposeStart",
        "EventTimelineStart",
        "EventTimelineEnd",
        "ShopItemUnlock",
        "RadioStart",
        "RadioInitialVoiceStart",
        "RadioEnd",
    ];
    ALL.contains(&group)
}

/// Um capítulo: o número no jogo, a chave de onde ele começa, e o que se diz à pessoa.
#[derive(Debug, PartialEq, Eq)]
struct Part {
    /// `cp10_chp1_2`: a campanha e o capítulo. Em ordem, é a ordem da história.
    name: String,
    id: i32,
    head: i32,
}

impl Part {
    fn campaign(&self) -> &str {
        self.name.split('_').next().unwrap_or_default()
    }
}

/// Quem volta a um capítulo não leva o que já fez nos seguintes. Um grupo diz de qual é pelo número: 201 é o `cp10_chp2_1`.
fn is_later(group: &str, number: i32, chapter: &str) -> bool {
    let place = chapter.split_once("_chp").and_then(|(_, c)| {
        let (part, of) = c.split_once('_')?;
        Some(part.parse::<i32>().ok()? * 100 + of.parse::<i32>().ok()?)
    });
    matches!(group, "Chapter" | "PurposeStart") && place.is_some_and(|p| number > p)
}

/// `cp10_chp1_2` começa em `Campaign1001_Chp1_2_Head`.
fn parts(chapters: &[(String, i64)], heads: &[(String, i64)]) -> Vec<Part> {
    let one = |(name, id): &(String, i64)| {
        let (campaign, chapter) = name.split_once("_chp")?;
        let head = match campaign {
            "cp10" => format!("Campaign1001_Chp{chapter}_Head"),
            "cp11" => format!("Campaign1011_Chp{chapter}_Head"),
            _ => return None,
        };
        let (_, head) = heads.iter().find(|(n, _)| *n == head)?;
        Some(Part {
            name: name.clone(),
            id: *id as i32,
            head: *head as i32,
        })
    };
    let mut all: Vec<_> = chapters.iter().filter_map(one).collect();
    all.sort_by(|a, b| a.name.cmp(&b.name));
    all
}

pub struct Calls {
    all: GetStatic,
    groups: Slot,
    variables: Get,
    count: Count,
    group_name: Get,
    data: Get,
    group_number: Number,
    is_on: Is,
    raise: Raise,
    clear: Do,
    campaign: GetStatic,
    chapter: Number,
    parts: Vec<Part>,
    words: Words,
    create: Create,
    fill: Fill,
    scene: Slot,
    flow: GetStatic,
    ask: Ask,
    stats: GetStatic,
    ongoing: Get,
    bosses: Get,
    boss_kind: Number,
    boss_end: Clock,
}

const CHANGE: &str = "chainsaw.GameStateInGameChapterChange";

/// Um grupo de marcas do jogo.
struct Group {
    at: Object,
    name: String,
    data: Object,
}

impl Calls {
    pub fn find(types: &Db) -> Result<Self, String> {
        const ALL: &str = "chainsaw.ScenarioFlagManager";
        const GROUP: &str = "chainsaw.ScenarioFlagManager.Group";
        const VARIABLES: &str = "via.userdata.UserVariables";
        const WHOLE: &str = "System.Int32";
        const CAMPAIGN: &str = "chainsaw.CampaignManager";
        const KEY: &str = "chainsaw.CampaignInitialSettingKey";
        const FLOW: &str = "share.MainModeManager";
        const STATS: &str = "chainsaw.GameStatsManager";
        const BOSS: &str = "chainsaw.BossLapTime";
        let argument = format!("{CHANGE}.Argument");
        let scene = format!("{argument}.CSSetting");
        let parts = parts(
            &types.constants("chainsaw.ChapterID"),
            &types.constants(KEY),
        );
        if parts.is_empty() {
            return Err("não achei os capítulos".into());
        }
        // SAFETY: as assinaturas são as que o banco diz, no formato do motor.
        unsafe {
            Ok(Self {
                all: function(types, ALL, "get_Instance", &[])?,
                groups: Slot::of(types, ALL, "_Group")?,
                variables: function(types, GROUP, "get_Variables", &[])?,
                count: function(types, VARIABLES, "getVariableCount", &[])?,
                group_name: function(types, GROUP, "get_Name", &[])?,
                data: function(types, GROUP, "get_DataName", &[])?,
                group_number: function(types, GROUP, "get_GroupNo", &[])?,
                is_on: function(types, GROUP, "isOn", &[WHOLE])?,
                raise: function(
                    types,
                    ALL,
                    "requestSetFlag",
                    &["System.String", WHOLE, WHOLE],
                )?,
                clear: function(types, GROUP, "clear", &[])?,
                campaign: function(types, CAMPAIGN, "get_Instance", &[])?,
                chapter: function(types, CAMPAIGN, "get_CurrentChapter", &[])?,
                parts,
                words: Words::find(types)?,
                create: function(
                    types,
                    "System.Activator",
                    "CreateInstance",
                    &["System.Type"],
                )?,
                fill: function(types, &argument, ".ctor", &[KEY, &scene])?,
                scene: Slot::of(types, &argument, "NextEventSetting")?,
                flow: function(types, FLOW, "get_Instance", &[])?,
                ask: function(
                    types,
                    FLOW,
                    "requestToChangeGameState",
                    &["System.Type", "share.GameStateArgument"],
                )?,
                stats: function(types, STATS, "get_Instance", &[])?,
                ongoing: function(types, STATS, "get_OngoingStats", &[])?,
                bosses: function(types, "chainsaw.OngoingStats", "get_BossLaps", &[])?,
                boss_kind: function(types, BOSS, "get_ID", &[])?,
                boss_end: function(types, BOSS, "get_EndTime", &[])?,
            })
        }
    }

    /// Os grupos que se dividem, em ordem de nome: a ordem do jogo não é promessa.
    fn groups(&self, c: Object) -> Vec<Group> {
        let all = some((self.all)(c)).and_then(|a| self.groups.get(a));
        let one = |at: Object| {
            let at = some(at)?;
            let data = some((self.data)(c, at))?;
            let name = is_shared(&text(data)?).then(|| text((self.group_name)(c, at)))??;
            Some(Group { at, name, data })
        };
        let all = all.map(array).unwrap_or_default().into_iter();
        let mut all: Vec<_> = all.filter_map(one).collect();
        all.sort_by(|a, b| a.name.cmp(&b.name));
        all
    }

    /// Os chefes que a pessoa já venceu, pelo tempo que o próprio jogo anota de cada um.
    fn beaten(&self, c: Object) -> Vec<u32> {
        let now = some((self.stats)(c)).and_then(|s| some((self.ongoing)(c, s)));
        let all = now.and_then(|n| some((self.bosses)(c, n)));
        let one = |lap: Object| {
            let lap = some(lap).filter(|l| (self.boss_end)(c, *l) > 0)?;
            let kind = (self.boss_kind)(c, lap).checked_sub(FIRST_KIND)?;
            number(BOSSES, u32::try_from(kind).ok()?)
        };
        all.map(objects)
            .unwrap_or_default()
            .into_iter()
            .filter_map(one)
            .collect()
    }

    fn on(&self, c: Object) -> Vec<u32> {
        let mut found: Vec<u32> = self
            .here(c)
            .and_then(|i| number(CHAPTERS, i))
            .into_iter()
            .collect();
        for (i, group) in self.groups(c).iter().enumerate() {
            let count = some((self.variables)(c, group.at)).map_or(0, |v| (self.count)(c, v));
            let on = (0..count).filter(|n| (self.is_on)(c, group.at, *n as i32));
            found.extend(on.filter_map(|n| number(i as u32 + 1, n)));
        }
        found.extend(self.beaten(c));
        found
    }

    /// Pelo caminho do próprio jogo: quem espera a marca é avisado.
    fn raise(&self, c: Object, id: u32) -> Option<()> {
        let (group, place) = place(id);
        let group = self
            .groups(c)
            .into_iter()
            .nth(group.checked_sub(1)? as usize)?;
        let count = some((self.variables)(c, group.at)).map_or(0, |v| (self.count)(c, v));
        (place < count).then_some(())?;
        let place = place as i32;
        if !(self.is_on)(c, group.at, place) {
            let of = (self.group_number)(c, group.at);
            (self.raise)(c, some((self.all)(c))?, group.data, of, place);
        }
        Some(())
    }

    /// O lugar do capítulo de agora na ordem da história.
    fn here(&self, c: Object) -> Option<u32> {
        let now = (self.chapter)(c, some((self.campaign)(c))?);
        let at = self.parts.iter().position(|p| p.id == now)?;
        u32::try_from(at).ok()
    }

    /// Dá para ir deste capítulo àquele? Só dentro da mesma campanha.
    fn leads(&self, from: u32, to: u32) -> bool {
        let part = |i: u32| self.parts.get(i as usize).map(Part::campaign);
        part(from).is_some() && part(from) == part(to)
    }

    /// A troca de capítulo que o jogo faz no fim de cada um: guarda o que a pessoa leva e carrega o começo do outro.
    fn go(&self, c: Object, to: u32) -> Option<()> {
        let part = self.parts.get(to as usize)?;
        let kind = self.words.class(c, &format!("{CHANGE}.Argument"))?;
        let argument = some((self.create)(c, kind))?;
        (self.fill)(c, argument, part.head, self.scene.get(argument)?);
        let state = self.words.class(c, CHANGE)?;
        for group in self.groups(c) {
            let of = (self.group_number)(c, group.at);
            if text(group.data).is_some_and(|d| is_later(&d, of, &part.name)) {
                (self.clear)(c, group.at);
            }
        }
        (self.ask)(c, some((self.flow)(c))?, state, argument);
        Some(())
    }
}

/// O que dizer à pessoa sobre um capítulo.
fn shown(name: &str) -> String {
    let (_, chapter) = name.split_once("_chp").unwrap_or(("", name));
    let mut all = chapter.split('_').map(str::parse::<u32>);
    // Na campanha principal a primeira parte tem três capítulos, e assim por diante.
    match (name.starts_with("cp10"), all.next(), all.next()) {
        (true, Some(Ok(part @ 1..)), Some(Ok(of @ 1..))) => {
            format!("Capítulo {}", (part - 1) * 3 + of)
        }
        _ => format!("Capítulo {}", chapter.replace('_', ".")),
    }
}

#[derive(Default)]
pub struct Story {
    told: Told,
    chapter: Chapter,
    began: Option<Instant>,
    /// Marcas de amigos que esperam a troca de capítulo: ela arruma as do capítulo novo.
    owed: Vec<u32>,
}

impl Story {
    fn now(&mut self) -> i64 {
        let began = *self.began.get_or_insert_with(Instant::now);
        i64::try_from(began.elapsed().as_millis()).unwrap_or(i64::MAX)
    }

    pub fn marks(&mut self, c: Object, calls: &Calls) -> Vec<Mark> {
        #[cfg(debug_assertions)]
        let (began, first) = (Instant::now(), self.told.is_new());
        let all = self.told.read(calls.on(c));
        #[cfg(debug_assertions)]
        {
            if first {
                let (count, took) = (all.len(), began.elapsed());
                crate::carry::note(format!("história: {count} ligadas, lidas em {took:?}"));
            }
            let groups: Vec<_> = calls.groups(c).into_iter().map(|g| g.name).collect();
            for (id, _) in all.iter().filter(|(_, on)| !on) {
                let (group, n) = place(*id);
                let name = groups.get((group as usize).wrapping_sub(1));
                crate::carry::note(format!("história {id} {name:?} {n}"));
            }
        }
        // Sem nome: do capítulo, quem fala com a pessoa é `step`, na hora de ir; do resto, o próprio jogo.
        let one = |(id, on)| Mark {
            id,
            milestone: matches!(place(id).0, CHAPTERS | BOSSES),
            name: act(id).map_or(String::new(), |(_, who)| who),
            on,
        };
        all.into_iter().map(one).collect()
    }

    /// Um amigo tem esta marca. Falso = aqui não há como.
    pub fn raise(&mut self, c: Object, calls: &Calls, id: u32) -> bool {
        self.told.given(id);
        let (group, n) = place(id);
        if group == BOSSES {
            // O corpo dele cai pela sala, e o que ele abre está nas outras marcas: esta só conta à pessoa.
            return true;
        }
        if group == CHAPTERS {
            let fine = calls.here(c).is_some_and(|here| calls.leads(here, n));
            if fine {
                let now = self.now();
                self.chapter.friend_at(n, now);
            }
            return fine;
        }
        if self.chapter.is_going() {
            self.owed.push(id);
            return true;
        }
        calls.raise(c, id).is_some()
    }

    /// Um amigo já fez isto, e aqui ainda não vale?
    pub fn waits(&self, id: u32) -> bool {
        place(id).0 == CHAPTERS && self.chapter.is_going() || self.owed.contains(&id)
    }

    /// Um quadro de jogo. `free`: dá para trocar de capítulo agora. Devolve o que dizer à pessoa.
    pub fn step(&mut self, c: Object, calls: &Calls, free: bool) -> Option<String> {
        if !self.chapter.is_going() {
            // O que esperava o capítulo certo.
            for id in self.owed.drain(..) {
                _ = calls.raise(c, id);
            }
            return None;
        }
        let here = free.then(|| calls.here(c)).flatten();
        let now = self.now();
        let named = |n: u32| calls.parts.get(n as usize).map(|p| shown(&p.name));
        match self.chapter.step(here, now) {
            Go::Stay => None,
            Go::To(n) => {
                let done = calls.go(c, n);
                #[cfg(debug_assertions)]
                crate::carry::note(format!("capítulo: de {here:?} para {n}, pedido {done:?}"));
                done.and(named(n))
                    .map(|n| format!("A sala está no {n}: você vai para lá com o que tem."))
            }
            Go::Stuck(n) => {
                named(n).map(|n| format!("Não foi possível levar você ao {n}, onde a sala está."))
            }
        }
    }

    pub fn forget(&mut self) {
        *self = Self::default();
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_story_mark_has_one_number_in_every_computer() {
        let id = number(12, 345).unwrap();
        assert!(is_story(id) && place(id) == (12, 345));
        assert!(number(8191, 3).is_none() && number(1, 65_536).is_none());
        assert!(!is_story(537_659_132) && !is_story(2_850_283_630));
    }

    #[test]
    fn a_beaten_boss_is_told_by_name() {
        let gigante = number(BOSSES, 6).unwrap();
        assert!(is_story(gigante));
        assert_eq!(act(gigante), Some((Act::Boss, "El Gigante".into())));
        assert_eq!(act(number(BOSSES, 40).unwrap()).unwrap().1, "um chefe");
        assert_eq!(act(number(12, 6).unwrap()), None);
    }

    #[test]
    fn each_one_keeps_their_lessons_and_papers() {
        for own in ["Tutorial", "RichTutorialEnd", "File", "FileRead", "Test"] {
            assert!(!is_shared(own), "{own}");
        }
        assert!(is_shared("Chapter") && is_shared("EventTimelineEnd"));
    }

    #[test]
    fn a_chapter_knows_where_it_begins() {
        let all = |t: &[&str]| -> Vec<(String, i64)> {
            (1..).zip(t).map(|(i, n)| ((*n).to_string(), i)).collect()
        };
        let parts = parts(
            &all(&[
                "Chp01",
                "cp10_chp2_1",
                "cp10_chp1_1",
                "cp10_chpx_1",
                "cp12_chp1_1",
            ]),
            &all(&["Campaign1001_Chp1_1_Head", "Campaign1001_Chp2_1_Head"]),
        );
        let seen: Vec<_> = parts
            .iter()
            .map(|p| (p.name.as_str(), p.id, p.head))
            .collect();
        assert_eq!(seen, [("cp10_chp1_1", 3, 1), ("cp10_chp2_1", 2, 2)]);
        assert_eq!(shown("cp10_chp2_1"), "Capítulo 4");
        assert_eq!(shown("cp10_chp5_4"), "Capítulo 16");
        assert_eq!(shown("cp10_chp0_1"), "Capítulo 0.1");
        assert_eq!(shown("cp11_chp2_1"), "Capítulo 2.1");
    }

    #[test]
    fn who_goes_back_leaves_what_is_ahead() {
        let back = "cp10_chp2_1";
        assert!(is_later("Chapter", 202, back) && is_later("PurposeStart", 301, back));
        assert!(!is_later("Chapter", 201, back) && !is_later("Chapter", 103, back));
        assert!(
            !is_later("Location", 501, back),
            "os lugares valem para tudo"
        );
    }

    #[test]
    fn what_comes_with_a_new_chapter_waits_for_it() {
        let mut s = Story::default();
        s.chapter.friend_at(3, 0);
        assert!(s.waits(number(CHAPTERS, 3).unwrap()));
        s.owed.push(number(4, 9).unwrap());
        assert!(s.waits(number(4, 9).unwrap()) && !s.waits(number(4, 8).unwrap()));
        s.forget();
        assert!(!s.waits(number(4, 9).unwrap()));
    }
}
