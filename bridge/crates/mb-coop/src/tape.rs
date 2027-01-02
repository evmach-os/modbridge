//! A fita de uma partida: tudo o que o jogo disse à sala, na ordem, num arquivo de texto. Depois, sem o jogo, [`play`] passa a fita pelo código
//! de agora e diz o que ele faria diferente. Um defeito visto no jogo vira assim um teste, e a mudança se confere antes de abrir o jogo de novo.
//!
//! - Uma linha por passo (JSON). Só vai o que mudou desde a linha anterior: quem está no mundo, e cada resposta do jogo.
//! - **A fita não reage.** Se o código novo mata quem o antigo deixou vivo, a leitura seguinte ainda o mostra vivo. Vale para ver o que se
//!   decide em cada passo, e não o que aconteceria dali em diante.
//! - O chão e as paredes ([`Engine::ground`]) não vão: na volta, é como num jogo que não os tem. Imagem, animação e física, também não.
//! - Só para provas. Leva os nomes das pessoas da sala: não é para publicar.

use std::cell::RefCell;
use std::collections::{BTreeMap, HashMap, VecDeque};

use mb_shim::v1::{Command, CommandResult, CoopPoseFrame, CoopRequest, Event};
use serde::Serialize;
use serde::de::DeserializeOwned;
use serde_json::{Value as Json, json};

use crate::*;

/// Todas as chamadas do [`Engine`], uma vez só, para quem grava e para quem repete.
/// `see` e `peek` (`&self`) = o jogo responde; depois do `=`, o que vale para uma pergunta que a fita não tem. `act` = a sala mexeu no jogo, e
/// isso se compara. `flow` = o que vai a cada quadro, e não se compara.
macro_rules! every {
    ($with:ident) => {
        $with! {
            see make(make: &Make) -> Result<(), String> = Ok(());
            see made() -> Option<u32> = None;
            see unmade() -> Option<String> = None;
            act befriend(id: u32);
            act remove(id: u32);
            flow steer(id: u32, way: Way);
            flow guide(id: u32, pose: &Pose);
            act equip(id: u32, hand: &str);
            see body() -> Option<String> = None;
            see dress(id: u32, body: &str) -> bool = false;
            act provoke(id: u32, by: u32);
            act blow(id: u32, which: &str);
            see places() -> Vec<String> = Vec::new();
            see worlds() -> Vec<String> = Vec::new();
            peek place_of(id: u32) -> Option<String> = None;
            peek spares(id: u32) -> bool = true;
            peek sees(id: u32) -> bool = true;
            act veil(id: u32, on: bool);
            see retire(id: u32) -> bool = false;
            peek birth(id: u32) -> Option<Nest> = None;
            peek stands(id: u32) -> Option<[f32; 3]> = None;
            see summon(id: u32, birth: Option<&Nest>) -> Result<Summoned, String> = Ok(Summoned::Later);
            act rouse(id: u32);
            flow ask(id: u32, what: &str);
            act perform(id: u32, what: &str);
            act wear(look: &str);
            flow tempo(id: u32, tempo: Tempo);
            flow blend(id: u32, values: &[f32]);
            flow lead(id: u32, led: Led);
            peek fights(id: u32) -> Option<bool> = None;
            see allies() -> Vec<Ally> = Vec::new();
            act order(id: u32, order: AllyOrder);
            act lay(id: u32, down: bool);
            flow attend(id: u32, state: AllyState);
            flow board(id: u32, vehicle: u32);
            act place(id: u32, at: [f32; 3], yaw: f32);
            flow nudge(id: u32, by: [f32; 3], at: [f32; 3], yaw: f32);
            act strike(id: u32);
            see throws() -> Vec<Throw> = Vec::new();
            see held() -> Vec<Held> = Vec::new();
            act toss(by: u32, throw: &Throw);
            flow arm(held: &Held);
            peek may_bind(id: u32) -> Result<(), String> = Ok(());
            see guard(id: u32, on: bool) -> Result<bool, String> = Ok(false);
            peek striker(id: u32) -> Option<u32> = None;
            peek shares_loot() -> bool = false;
            see loot(id: u32) -> Result<Option<Vec<Item>>, String> = Ok(Some(Vec::new()));
            see trade(body: Option<u32>, give: &[Item], remove: &[Item]) -> Result<(), String> = Ok(());
            see offer(id: u32, on: bool) -> Result<(), String> = Ok(());
            see reaches() -> Vec<Option<[f32; 3]>> = Vec::new();
            act set_health(id: u32, health: i32);
            act add_health(id: u32, by: i32);
            act uncounted(id: u32);
            see marks() -> Option<Vec<Mark>> = None;
            see act(id: u32) -> Option<(Act, String)> = None;
            see raise(ids: &[u32]) -> Result<Vec<(u32, bool)>, String> = Ok(Vec::new());
            see lines() -> Vec<Line> = Vec::new();
            see write(all: &[Write]) -> Result<Vec<bool>, String> = Ok(vec![false; all.len()]);
            peek waits(id: u32) -> bool = false;
            see apart() -> Option<String> = None;
            see switches() -> Vec<(u32, bool)> = Vec::new();
            see switch(id: u32, on: bool) -> Result<bool, String> = Ok(false);
            see comers() -> Vec<(u32, bool)> = Vec::new();
            see toughen(id: u32, life: [i32; 2], own: i32) -> bool = false;
            see balance(players: u32) -> bool = false;
            peek grows() -> bool = false;
            peek difficulty() -> Option<String> = None;
            flow play_at(difficulty: Option<&str>);
            act say(text: &str);
            flow note(text: &str);
            act hold(on: bool);
            act release(place: &str);
            act fell(id: u32);
            peek home() -> Option<String> = None;
            peek resting() -> Option<String> = None;
            flow watch(view: Option<View>);
            flow fetch(place: Option<[f32; 3]>);
            see calling() -> bool = false;
            see gaze() -> Gaze = Gaze::default();
        }
    };
}

/// Os que respondem e também mudam o jogo.
const CHANGES: [&str; 8] = [
    "make", "dress", "summon", "raise", "write", "switch", "trade", "offer",
];

// ------------------------------------------------------------ gravar

#[derive(Default)]
struct Heard {
    last: HashMap<(&'static str, String), String>,
    new: Vec<Json>,
    done: Vec<String>,
}

impl Heard {
    fn hear(&mut self, name: &'static str, args: String, said: &impl Serialize) {
        if CHANGES.contains(&name) {
            self.done.push(format!("{name}{args}"));
        }
        let Ok(said) = serde_json::to_string(said) else {
            return;
        };
        let key = (name, args);
        if self.last.get(&key) != Some(&said) {
            self.new.push(json!([name, key.1, said]));
            self.last.insert(key, said);
        }
    }
}

/// O jogo de verdade, com alguém anotando.
pub(crate) struct Taped<'a, E> {
    game: &'a mut E,
    heard: RefCell<Heard>,
}

macro_rules! taped {
    () => {};
    (see $n:ident($($a:ident: $t:ty),*) -> $r:ty = $d:expr; $($rest:tt)*) => {
        fn $n(&mut self, $($a: $t),*) -> $r {
            let args = format!("{:?}", ($(&$a,)*));
            let said = self.game.$n($($a),*);
            self.heard.get_mut().hear(stringify!($n), args, &said);
            said
        }
        taped! { $($rest)* }
    };
    (peek $n:ident($($a:ident: $t:ty),*) -> $r:ty = $d:expr; $($rest:tt)*) => {
        fn $n(&self, $($a: $t),*) -> $r {
            let args = format!("{:?}", ($(&$a,)*));
            let said = self.game.$n($($a),*);
            self.heard.borrow_mut().hear(stringify!($n), args, &said);
            said
        }
        taped! { $($rest)* }
    };
    (act $n:ident($($a:ident: $t:ty),*); $($rest:tt)*) => {
        fn $n(&mut self, $($a: $t),*) {
            let did = format!(concat!(stringify!($n), "{:?}"), ($(&$a,)*));
            self.heard.get_mut().done.push(did);
            self.game.$n($($a),*);
        }
        taped! { $($rest)* }
    };
    (flow $n:ident($($a:ident: $t:ty),*); $($rest:tt)*) => {
        fn $n(&mut self, $($a: $t),*) {
            self.game.$n($($a),*);
        }
        taped! { $($rest)* }
    };
}

impl<E: Engine> Engine for Taped<'_, E> {
    every!(taped);
    fn lap(&self, part: &'static str) {
        self.game.lap(part);
    }
    fn ground(&self) -> Option<&dyn Ground> {
        self.game.ground()
    }
    fn call_button(&self) -> &'static str {
        self.game.call_button()
    }
    /// O caminho leva o nome de quem usa o computador: só se diz que há um.
    fn saves(&self) -> Option<String> {
        let path = self.game.saves();
        let said = path.as_ref().map(|_| "saves");
        self.heard.borrow_mut().hear("saves", String::new(), &said);
        path
    }
}

/// Para onde vão as linhas. Cada uma já termina em `\n`. Dentro do quadro: quem recebe não pode esperar o disco.
type Sink = Box<dyn FnMut(String) + Send>;

/// O que grava. Ver [`Coop::record`].
pub struct Tape {
    sink: Sink,
    heard: Heard,
    all: HashMap<u32, Json>,
    order: Vec<u32>,
    count: u64,
}

impl Tape {
    pub fn new(sink: impl FnMut(String) + Send + 'static) -> Self {
        Self {
            sink: Box::new(sink),
            heard: Heard::default(),
            all: HashMap::new(),
            order: Vec::new(),
            count: 0,
        }
    }

    pub(crate) fn begin(&mut self, rules: &Rules) {
        let line = json!({
            "o": "start", "game": rules.game, "guided": rules.guided, "mirrored": rules.mirrored,
            // O JSON não tem infinito.
            "around": rules.around.is_finite().then_some(rules.around),
            "fastest": rules.fastest,
        });
        self.line(line);
    }

    fn line(&mut self, mut line: Json) {
        line["i"] = self.count.into();
        self.count += 1;
        (self.sink)(format!("{line}\n"));
    }

    fn people(&mut self, all: &[Someone]) -> Json {
        let mut new = Vec::new();
        for one in all {
            let Ok(now) = serde_json::to_value(one) else {
                continue;
            };
            if self.all.get(&one.id) != Some(&now) {
                new.push(now.clone());
                self.all.insert(one.id, now);
            }
        }
        let order: Vec<_> = all.iter().map(|s| s.id).collect();
        let same = order == self.order;
        let line = json!({ "new": new, "ids": (!same).then_some(&order) });
        if !same {
            self.all.retain(|id, _| order.contains(id));
            self.order = order;
        }
        line
    }

    /// Faz isto com o jogo, e grava a linha.
    pub(crate) fn around<E: Engine, T>(
        &mut self,
        game: &mut E,
        all: &[Someone],
        mut line: Json,
        work: impl FnOnce(&mut Taped<'_, E>) -> T,
        said: impl FnOnce(&T) -> Vec<String>,
    ) -> T {
        line["all"] = self.people(all);
        let heard = RefCell::new(std::mem::take(&mut self.heard));
        let mut taped = Taped { game, heard };
        let out = work(&mut taped);
        self.heard = taped.heard.into_inner();
        line["heard"] = std::mem::take(&mut self.heard.new).into();
        line["done"] = std::mem::take(&mut self.heard.done).into();
        line["said"] = said(&out).into();
        self.line(line);
        out
    }

    pub(crate) fn poses(&mut self, frame: &CoopPoseFrame, now: i64) {
        self.line(json!({ "o": "poses", "t": now, "f": frame }));
    }
}

/// O que se compara de um aviso: sem a hora nem o número dele.
fn told(e: &Event) -> String {
    let who = |who: &Option<mb_shim::v1::EntityRef>| who.clone().unwrap_or_default().id;
    let data: BTreeMap<_, _> = e.data.iter().collect();
    let data = serde_json::to_string(&data).unwrap_or_default();
    format!("{} {}>{} {data}", e.r#type, who(&e.source), who(&e.target))
}

fn answered(r: &CommandResult) -> String {
    let what = serde_json::to_value(r).unwrap_or_default();
    format!("resposta {what}")
}

pub(crate) fn said(out: &Out) -> Vec<String> {
    let events = out.events.iter().map(told);
    let results = out.results.iter().map(answered);
    let more = [("raised", format!("{:?}", out.raised))];
    let more = more.into_iter().filter(|(_, v)| v != "[]");
    (events.chain(results))
        .chain(more.map(|(k, v)| format!("{k} {v}")))
        .chain(out.rewards.iter().map(|r| format!("reward {r}")))
        .collect()
}

pub(crate) fn said_back(r: &Option<CommandResult>) -> Vec<String> {
    r.iter().map(answered).collect()
}

// ------------------------------------------------------------ repetir

/// O jogo que só sabe o que a fita diz.
#[derive(Default)]
struct Replay {
    known: RefCell<HashMap<(String, String), VecDeque<String>>>,
    unknown: RefCell<BTreeMap<String, u32>>,
    done: Vec<String>,
}

impl Replay {
    fn learn(&mut self, line: &Json) {
        let mut fresh: HashMap<_, VecDeque<String>> = HashMap::new();
        for h in line["heard"].as_array().into_iter().flatten() {
            let word = |i: usize| h[i].as_str().unwrap_or_default().to_string();
            fresh
                .entry((word(0), word(1)))
                .or_default()
                .push_back(word(2));
        }
        self.known.get_mut().extend(fresh);
    }

    fn answer<T: DeserializeOwned>(&self, name: &str, args: String, or: impl FnOnce() -> T) -> T {
        let mut known = self.known.borrow_mut();
        let said = known.get_mut(&(name.to_string(), args)).and_then(|all| {
            // Perguntado várias vezes no mesmo passo: cada resposta na vez dela, e a última fica.
            if all.len() > 1 {
                all.pop_front()
            } else {
                all.front().cloned()
            }
        });
        if let Some(said) = said.and_then(|s| serde_json::from_str(&s).ok()) {
            return said;
        }
        *(self.unknown.borrow_mut())
            .entry(name.to_string())
            .or_default() += 1;
        or()
    }
}

macro_rules! replay {
    () => {};
    (see $n:ident($($a:ident: $t:ty),*) -> $r:ty = $d:expr; $($rest:tt)*) => {
        fn $n(&mut self, $($a: $t),*) -> $r {
            let (name, args) = (stringify!($n), format!("{:?}", ($(&$a,)*)));
            if CHANGES.contains(&name) {
                self.done.push(format!("{name}{args}"));
            }
            self.answer(name, args, || $d)
        }
        replay! { $($rest)* }
    };
    (peek $n:ident($($a:ident: $t:ty),*) -> $r:ty = $d:expr; $($rest:tt)*) => {
        fn $n(&self, $($a: $t),*) -> $r {
            self.answer(stringify!($n), format!("{:?}", ($(&$a,)*)), || $d)
        }
        replay! { $($rest)* }
    };
    (act $n:ident($($a:ident: $t:ty),*); $($rest:tt)*) => {
        fn $n(&mut self, $($a: $t),*) {
            self.done.push(format!(concat!(stringify!($n), "{:?}"), ($(&$a,)*)));
        }
        replay! { $($rest)* }
    };
    (flow $n:ident($($a:ident: $t:ty),*); $($rest:tt)*) => {
        fn $n(&mut self, $(_: $t),*) {}
        replay! { $($rest)* }
    };
}

impl Engine for Replay {
    every!(replay);
    fn saves(&self) -> Option<String> {
        self.answer("saves", String::new(), || None)
    }
}

/// O que o código de agora fez de diferente num passo.
#[derive(Debug, PartialEq)]
pub struct Change {
    pub line: usize,
    pub now: i64,
    /// Fez-se na partida, e agora não.
    pub gone: Vec<String>,
    /// Não se fez na partida, e agora sim.
    pub new: Vec<String>,
}

/// O que saiu de passar a fita.
#[derive(Debug, Default)]
pub struct Played {
    pub steps: usize,
    /// Tudo o que a sala fez e disse agora, com a hora: para um teste procurar o que espera.
    pub all: Vec<(i64, String)>,
    pub changes: Vec<Change>,
    /// Perguntas que a partida gravada não tinha, por nome: ali a fita não sabe responder, e a resposta foi a do costume.
    pub unknown: BTreeMap<String, u32>,
    /// Linhas que faltam ou não se leem: o jogo caiu no meio, ou o disco não deu conta.
    pub lost: usize,
}

/// Passa a fita pelo código de agora.
pub fn play(tape: &str) -> Result<Played, String> {
    let mut lines = tape.lines().enumerate();
    let read = |text: &str| serde_json::from_str::<Json>(text).ok();
    let start = lines.next().and_then(|(_, l)| read(l));
    let start = start.filter(|s| s["o"] == "start");
    let start = start.ok_or("a fita não começa pelo começo")?;
    let mut coop = Coop::new(Rules {
        game: "fita",
        saves: "",
        unlisted: |_| false,
        guided: start["guided"] == true,
        mirrored: start["mirrored"] == true,
        around: start["around"].as_f64().map_or(f32::INFINITY, |m| m as f32),
        fastest: start["fastest"].as_f64().unwrap_or(0.0) as f32,
    });
    let (mut game, mut out) = (Replay::default(), Played::default());
    let (mut all, mut last): (Vec<Someone>, i64) = (Vec::new(), 0);
    let mut next = 1;
    for (n, text) in lines {
        let Some(line) = read(text) else {
            out.lost += 1;
            continue;
        };
        let i = line["i"].as_u64().unwrap_or(next);
        out.lost += i.saturating_sub(next) as usize;
        next = i + 1;
        last = line["t"].as_i64().unwrap_or(last);
        out.steps += 1;
        if line["o"] == "poses" {
            match serde_json::from_value::<CoopPoseFrame>(line["f"].clone()) {
                Ok(frame) => coop.incoming(&frame, last),
                Err(_) => out.lost += 1,
            }
            continue;
        }
        people(&mut all, &line["all"]);
        game.learn(&line);
        let words = match line["o"].as_str() {
            Some("ask") => {
                let Ok(request) = serde_json::from_value::<CoopRequest>(line["r"].clone()) else {
                    out.lost += 1;
                    continue;
                };
                let command = Command {
                    request_id: line["id"].as_u64().unwrap_or_default(),
                    ..Command::default()
                };
                said_back(&coop.answer(&mut game, &command, &request, &all, last))
            }
            Some("tick") => {
                let place = line["p"].as_str().unwrap_or_default();
                said(&coop.tick(&mut game, &all, place, last))
            }
            Some("settle") => {
                coop.settle(&mut game, &all);
                Vec::new()
            }
            Some("reset") => {
                coop.reset(&mut game);
                Vec::new()
            }
            _ => continue,
        };
        let texts = |name: &str| {
            let all = line[name].as_array().into_iter().flatten();
            all.filter_map(|v| v.as_str().map(str::to_string))
        };
        let was: Vec<_> = texts("done").chain(texts("said")).collect();
        let is: Vec<_> = std::mem::take(&mut game.done)
            .into_iter()
            .chain(words)
            .collect();
        // Dentro do mesmo passo, a ordem não conta.
        let less = |a: &[String], b: &[String]| {
            let mut rest = b.to_vec();
            let mut left = a.to_vec();
            left.retain(|x| match rest.iter().position(|y| y == x) {
                Some(at) => {
                    rest.swap_remove(at);
                    false
                }
                None => true,
            });
            left
        };
        let (gone, new) = (less(&was, &is), less(&is, &was));
        if !gone.is_empty() || !new.is_empty() {
            out.changes.push(Change {
                line: n + 1,
                now: last,
                gone,
                new,
            });
        }
        out.all.extend(is.into_iter().map(|w| (last, w)));
    }
    out.unknown = game.unknown.into_inner();
    Ok(out)
}

fn people(all: &mut Vec<Someone>, line: &Json) {
    let new = line["new"].as_array().into_iter().flatten();
    for one in new.filter_map(|v| serde_json::from_value::<Someone>(v.clone()).ok()) {
        match all.iter_mut().find(|s| s.id == one.id) {
            Some(old) => *old = one,
            None => all.push(one),
        }
    }
    if let Some(ids) = line["ids"].as_array() {
        let ids: Vec<_> = ids.iter().filter_map(Json::as_u64).collect();
        let at = |s: &Someone| ids.iter().position(|id| *id == u64::from(s.id));
        all.retain(|s| at(s).is_some());
        all.sort_by_key(at);
    }
}

// ------------------------------------------------------------ como se escreve

/// O JSON não tem NaN, e na mistura de um corpo ele quer dizer "não se sabe": vai como nulo.
pub(crate) mod loose {
    use serde::{Deserialize, Deserializer, Serialize, Serializer};

    pub fn serialize<S: Serializer>(all: &[f32], s: S) -> Result<S::Ok, S::Error> {
        let all: Vec<_> = all.iter().map(|v| v.is_finite().then_some(*v)).collect();
        all.serialize(s)
    }
    pub fn deserialize<'de, D: Deserializer<'de>>(d: D) -> Result<Vec<f32>, D::Error> {
        let all = Vec::<Option<f32>>::deserialize(d)?;
        Ok(all.into_iter().map(|v| v.unwrap_or(f32::NAN)).collect())
    }
}

/// O corpo de quem joga em VR: `mb-coop-pose` não tem dependências, e por isso se escreve aqui.
pub(crate) mod limbs {
    use mb_coop_pose::{Body, Hand, Limb};
    use serde::{Deserialize, Deserializer, Serialize, Serializer};

    type Part = ([f32; 3], [f32; 4]);
    type Whole = (Part, Option<(Part, [f32; 5])>, Option<(Part, [f32; 5])>);

    pub fn serialize<S: Serializer>(body: &Option<Body>, s: S) -> Result<S::Ok, S::Error> {
        let limb = |l: &Limb| (l.at, l.turn);
        let hand = |h: &Hand| (limb(&h.limb), h.fingers);
        let whole = |b: &Body| -> Whole {
            (
                limb(&b.head),
                b.left.as_ref().map(hand),
                b.right.as_ref().map(hand),
            )
        };
        body.as_ref().map(whole).serialize(s)
    }
    pub fn deserialize<'de, D: Deserializer<'de>>(d: D) -> Result<Option<Body>, D::Error> {
        let limb = |(at, turn): Part| Limb { at, turn };
        let hand = |(l, fingers)| Hand {
            limb: limb(l),
            fingers,
        };
        let whole = Option::<Whole>::deserialize(d)?;
        Ok(whole.map(|(head, left, right)| Body {
            head: limb(head),
            left: left.map(hand),
            right: right.map(hand),
        }))
    }
}

#[cfg(test)]
mod tests {
    /// Com a fita ligada, a sala fala com o jogo por aqui: um pedido fora da lista cairia no vazio, sem erro nenhum.
    #[test]
    fn every_request_goes_through() {
        let lib = include_str!("lib.rs").replace('\r', "");
        let all = lib.split("pub trait Engine").nth(1).unwrap();
        let all = all.split("\n}").next().unwrap();
        let here = include_str!("tape.rs").split("mod tests").next().unwrap();
        let missing: Vec<&str> = (all.lines())
            .filter_map(|l| l.strip_prefix("    fn ")?.split(['(', '<']).next())
            .filter(|name| !here.contains(&format!(" {name}(")))
            .collect();
        assert!(missing.is_empty(), "sem passagem: {missing:?}");
    }
}
