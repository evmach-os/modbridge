//! As cenas da história começam para a sala inteira. Toda cena do jogo, venha de um lugar pisado, de uma porta, de um chefe ou de outra
//! cena, é um pedido à mesma claquete (`ClapperboardMediator`), que cria um trabalho e o manda começar. O que o jogo só mostra uma vez é
//! história: esse começo fica para depois, com a pessoa ainda livre para andar, até os amigos por perto chegarem também.
//!
//! As de conversa e as que correm sem parar ninguém não esperam, nem os movimentos de um botão ou de um baú, que se repetem à vontade.

use std::collections::{BTreeMap, HashSet};
use std::sync::atomic::{AtomicUsize, Ordering::*};
use std::sync::{Mutex, MutexGuard, OnceLock, PoisonError};
use std::time::{Duration, Instant};

use mb_coop::{Line, Now, To, Topic, Write};
use mb_loader::memory::{Memory, ProcessMemory};
use mb_re_types::db::Db;
use mb_re_types::engine::Object;
use mb_re_types::object::{Slot, function, some};
use mb_re_types::virtuals;
use mb_re_types::words::Words;

use super::tell;

/// Até onde um amigo ainda chega a tempo. Por quem está mais longe não se espera: ele vê a cena quando passar por lá.
const NEAR_M: f32 = 60.0;
/// A sala espera um minuto. Passou disto, ninguém vai responder.
const LONGEST: Duration = Duration::from_secs(65);
/// A sala lê a história duas vezes por segundo. Calada há mais do que isto, não há quem solte.
const SILENCE: Duration = Duration::from_secs(3);
/// Uma cena logo depois de outra é a continuação dela.
const NEXT: Duration = Duration::from_millis(1500);
/// A espera mais curta do que isto não precisa de aviso.
const WORTH_SAYING: Duration = Duration::from_millis(2500);

const BOARD: &str = "chainsaw.ClapperboardMediator";
const EVENTS: &str = "chainsaw.TimelineEventMediator";
/// O trabalho de cada tipo de cena, onde está o pedido dela e o número do tipo (`CameraType`).
const KINDS: [(&str, &str, i32); 2] = [
    ("PlayWorkTimeline", "CamTL", 1),
    ("PlayWorkMovie", "CamMv", 2),
];
/// `PostType.Once`: o jogo só a mostra uma vez.
const ONCE: i32 = 2;

type Begin = extern "system-unwind" fn(Object, Object) -> bool;
type Update = extern "system-unwind" fn(Object, Object);
type End = extern "system-unwind" fn(Object, Object, Object);
type GetStatic = extern "system-unwind" fn(Object) -> Object;
type IsEvent = extern "system-unwind" fn(Object, Object, i32) -> bool;
type Cancel = extern "system-unwind" fn(Object, Object, u32);
type Occupy = extern "system-unwind" fn(Object, Object, Object);
type Create = extern "system-unwind" fn(Object, Object) -> Object;

/// O tipo e o número da cena, os mesmos em todos os computadores.
type Which = (i32, i32);

fn key((kind, id): Which) -> String {
    format!("scene:{kind}:{id}")
}

/// Uma cena pedida e ainda não começada.
struct Held {
    /// O endereço do trabalho do jogo, só para comparar.
    work: usize,
    which: Which,
    since: Instant,
    /// A última vez que o jogo passou por ela.
    alive: Instant,
    /// Pode começar.
    go: bool,
    said: bool,
}

#[derive(Default)]
struct State {
    /// Há um amigo perto, e a pessoa daqui está de pé.
    company: bool,
    /// A última leitura da sala.
    heard: Option<Instant>,
    /// A sala não respondeu uma vez: não se espera mais por ela.
    mute: bool,
    held: Option<Held>,
    /// As pedidas aqui, e se a sala já soube que elas ainda não tinham começado.
    asked: BTreeMap<Which, bool>,
    begun: HashSet<Which>,
    /// As que um amigo já viu: aqui elas começam na hora.
    theirs: HashSet<Which>,
    ended: Option<Instant>,
}

impl State {
    /// A cena foi pedida aqui.
    fn note(&mut self, which: Which) {
        self.asked.entry(which).or_default();
    }

    /// O jogo pede uma cena. Verdadeiro = ela espera.
    fn ask(&mut self, work: usize, which: Which, now: Instant) -> bool {
        self.note(which);
        let since = |at: Option<Instant>| at.map(|at| now.saturating_duration_since(at));
        let answers = since(self.heard).is_some_and(|t| t < SILENCE);
        let follows = since(self.ended).is_some_and(|t| t < NEXT);
        // Uma cena que o jogo abandonou sem avisar não segura as outras.
        let busy = (self.held.as_ref())
            .is_some_and(|h| h.work != work && now.saturating_duration_since(h.alive) < SILENCE);
        let known = self.begun.contains(&which) || self.theirs.contains(&which);
        if !self.company || self.mute || !answers || follows || busy || known {
            return false;
        }
        self.held = Some(Held {
            work,
            which,
            since: now,
            alive: now,
            go: false,
            said: false,
        });
        true
    }

    fn waits(&self) -> bool {
        self.held.as_ref().is_some_and(|h| !h.go)
    }

    /// O jogo passa pela cena, uma vez por quadro. `None` = não é uma das que esperam; verdadeiro = é agora.
    fn pass(&mut self, work: usize, now: Instant) -> Option<bool> {
        let held = self.held.as_mut().filter(|h| h.work == work)?;
        held.alive = now;
        if held.go {
            self.held = None;
            return Some(true);
        }
        Some(false)
    }

    /// Verdadeiro = ela acabou antes de começar.
    fn end(&mut self, work: usize, now: Instant) -> bool {
        if self.held.as_ref().is_some_and(|h| h.work == work) {
            self.held = None;
            return true;
        }
        self.ended = Some(now);
        false
    }

    /// Uma vez por quadro. Devolve o que dizer à pessoa, e o que anotar.
    fn step(&mut self, company: bool, now: Instant) -> (bool, Option<&'static str>) {
        self.company = company;
        let silent = self
            .heard
            .is_none_or(|at| now.saturating_duration_since(at) >= SILENCE);
        let Some(held) = self.held.as_mut().filter(|h| !h.go) else {
            return (false, None);
        };
        let waited = now.saturating_duration_since(held.since);
        let why = if !company {
            Some("não há mais ninguém por perto")
        } else if silent {
            Some("a sala parou de ouvir")
        } else if waited >= LONGEST {
            self.mute = true;
            Some("a sala não respondeu")
        } else {
            None
        };
        held.go = why.is_some();
        let say = why.is_none() && waited >= WORTH_SAYING && !held.said;
        held.said |= say;
        (say, why)
    }

    /// As cenas para a sala. `done`: as que o save desta pessoa já tem.
    fn lines(&mut self, done: &HashSet<Which>, first: Which, now: Instant) -> Vec<Line> {
        self.heard = Some(now);
        let waits = self.held.as_ref().filter(|h| !h.go).map(|h| h.which);
        // Sempre há uma linha: é por ela que os amigos sabem que o jogo daqui espera.
        let mut all: BTreeMap<Which, bool> = [(first, done.contains(&first))].into();
        all.extend(
            done.iter()
                .chain(&self.begun)
                .chain(&self.theirs)
                .map(|w| (*w, true)),
        );
        for (which, told) in &mut self.asked {
            // A sala precisa vê-la por começar uma vez: só assim o começo é novidade.
            if !std::mem::replace(told, true) || waits == Some(*which) {
                all.insert(*which, false);
            }
        }
        let one = |(which, on)| Line {
            together: Some(waits == Some(which)),
            ..Line::new(key(which), Topic::World, "", Now::Mark(on))
        };
        all.into_iter().map(one).collect()
    }

    fn write(&mut self, write: &Write) {
        match &write.to {
            To::Begin => {
                if let Some(held) = self.held.as_mut().filter(|h| key(h.which) == write.key) {
                    held.go = true;
                }
            }
            // O que ela muda na história vem pelas marcas. A cena mesma, esta pessoa vê quando chegar lá.
            To::Done => {
                let mut parts = write.key.split(':').skip(1).map(str::parse);
                if let (Some(Ok(kind)), Some(Ok(id))) = (parts.next(), parts.next()) {
                    self.theirs.insert((kind, id));
                }
            }
            _ => {}
        }
    }

    /// Fim da sala, ou outra partida: o que estiver esperando começa.
    fn forget(&mut self) {
        let held = self.held.take().map(|h| Held { go: true, ..h });
        *self = Self {
            held,
            ended: self.ended,
            ..Self::default()
        };
    }
}

static STATE: Mutex<Option<State>> = Mutex::new(None);

struct Guarded(MutexGuard<'static, Option<State>>);

impl std::ops::Deref for Guarded {
    type Target = State;
    fn deref(&self) -> &State {
        self.0.as_ref().expect("criado em `state`")
    }
}

impl std::ops::DerefMut for Guarded {
    fn deref_mut(&mut self) -> &mut State {
        self.0.as_mut().expect("criado em `state`")
    }
}

/// Nunca durante uma chamada ao jogo: ele pode voltar para cá.
fn state() -> Guarded {
    let mut all = STATE.lock().unwrap_or_else(PoisonError::into_inner);
    all.get_or_insert_default();
    Guarded(all)
}

/// O que as nossas funções, chamadas pelo jogo, precisam.
struct Game {
    option: Slot,
    post: Slot,
    play_id: Slot,
    /// De cada tipo: o pedido, e nele o número da cena.
    asks: [(Slot, Slot); KINDS.len()],
    board: GetStatic,
    cancel: Cancel,
    events: GetStatic,
    /// A cena ocupa o jogo, como faz ao começar: sem isso, abrir um baú enquanto ela espera a cancelaria.
    occupy: Occupy,
    leave: Update,
    /// Corre com a pessoa solta; não ocupa o jogo; é a de quem morreu.
    apart: [IsEvent; 3],
}

static GAME: OnceLock<Game> = OnceLock::new();
/// De cada tipo, as funções do jogo: começar, passar e acabar.
static REAL: [[AtomicUsize; 3]; KINDS.len()] =
    [const { [const { AtomicUsize::new(0) }; 3] }; KINDS.len()];
const OURS: [[fn() -> usize; 3]; KINDS.len()] = [
    [
        || begin::<0> as Begin as usize,
        || update::<0> as Update as usize,
        || end::<0> as End as usize,
    ],
    [
        || begin::<1> as Begin as usize,
        || update::<1> as Update as usize,
        || end::<1> as End as usize,
    ],
];

impl Game {
    fn number(slot: &Slot, of: Object) -> Option<i32> {
        ProcessMemory.u32(slot.at(of)?).map(u32::cast_signed)
    }

    /// Que cena da história este trabalho é. `None` = não é uma que espera.
    fn story(&self, c: Object, kind: usize, work: Object) -> Option<Which> {
        let post = Self::number(&self.post, self.option.get(work)?)?;
        let (ask, id) = &self.asks[kind];
        let id = Self::number(id, ask.get(work)?).filter(|id| *id > 0 && post == ONCE)?;
        let which = (KINDS[kind].2, id);
        if kind == 0 {
            let events = some((self.events)(c))?;
            if self.apart.iter().any(|is| is(c, events, id)) {
                return None;
            }
        }
        Some(which)
    }
}

/// O jogo manda uma cena começar. A que espera responde que sim, e começa depois ([`update`]).
extern "system-unwind" fn begin<const KIND: usize>(c: Object, work: Object) -> bool {
    let which = GAME.get().and_then(|game| game.story(c, KIND, work));
    if let Some((which, game)) = which.zip(GAME.get()) {
        // Um filme não tem como ocupar o jogo antes de começar: qualquer botão o cancelaria.
        let waits = KIND == 0 && state().ask(work.addr(), which, Instant::now());
        let how = if waits {
            "espera os amigos"
        } else {
            state().note(which);
            "começa"
        };
        tell(&format!("cena {}: {how}", key(which)));
        if waits {
            (game.occupy)(c, work, std::ptr::null_mut());
            return true;
        }
    }
    start::<KIND>(c, work, which)
}

fn start<const KIND: usize>(c: Object, work: Object, which: Option<Which>) -> bool {
    // SAFETY: gravado antes de `begin` entrar na tabela, com o que estava nela.
    let real = unsafe { std::mem::transmute::<usize, Begin>(REAL[KIND][0].load(Acquire)) };
    let fine = real(c, work);
    if let Some(which) = which.filter(|_| fine) {
        state().begun.insert(which);
    }
    fine
}

extern "system-unwind" fn update<const KIND: usize>(c: Object, work: Object) {
    let turn = state().pass(work.addr(), Instant::now());
    match turn {
        Some(false) => {}
        Some(true) => {
            let game = GAME.get();
            let which = game.and_then(|game| game.story(c, KIND, work));
            let fine = start::<KIND>(c, work, which);
            tell(&format!(
                "cena {}: {}",
                which.map_or_else(String::new, key),
                if fine { "começou" } else { "o jogo a recusou" }
            ));
            // Ela não começou: quem a pediu precisa saber, como saberia na hora.
            if !fine
                && let Some(game) = game
                && let Some(id) = Game::number(&game.play_id, work)
                && let Some(board) = some((game.board)(c))
            {
                (game.cancel)(c, board, id.cast_unsigned());
            }
        }
        None => {
            // SAFETY: gravado antes de esta função entrar na tabela, com o que estava nela.
            let real = unsafe { std::mem::transmute::<usize, Update>(REAL[KIND][1].load(Acquire)) };
            real(c, work);
        }
    }
}

extern "system-unwind" fn end<const KIND: usize>(c: Object, work: Object, how: Object) {
    if state().end(work.addr(), Instant::now()) {
        // Nada começou: só a ocupação se desfaz.
        if let Some(game) = GAME.get() {
            (game.leave)(c, work);
        }
        tell("a cena que esperava foi cancelada pelo jogo");
        return;
    }
    // SAFETY: gravado antes de esta função entrar na tabela, com o que estava nela.
    let real = unsafe { std::mem::transmute::<usize, End>(REAL[KIND][2].load(Acquire)) };
    real(c, work, how);
}

pub struct Calls {
    /// De cada tipo, o registro da classe e os lugares das três funções.
    places: [(u64, [i16; 3]); KINDS.len()],
    done: Slot,
    words: Words,
    create: Create,
    /// A primeira cena do jogo, pelo número.
    first: Which,
}

impl Calls {
    pub fn find(types: &Db) -> Result<Self, String> {
        let part = |name: &str| format!("{BOARD}.{name}");
        let place = |(class, ..): (&str, &str, i32)| {
            let class = part(class);
            let of = types
                .find(&class)
                .ok_or_else(|| format!("não achei {class}"))?;
            let methods = types.methods(of);
            let slot = |name: &str| {
                let found = methods.iter().find(|m| m.name == name && m.slot >= 0);
                found
                    .map(|m| m.slot)
                    .ok_or_else(|| format!("não achei {class}.{name}"))
            };
            let slots = [slot("onRequestedPlay")?, slot("onUpdate")?, slot("end")?];
            Ok::<_, String>((types.record(of), slots))
        };
        let ask = |(class, field, _): (&str, &str, i32)| {
            let (camera, id) = if field == "CamTL" {
                ("CameraTimeline", "ID")
            } else {
                ("CameraMovie", "MovieID")
            };
            Ok::<_, String>((
                Slot::of(types, &part(class), field)?,
                Slot::of(types, &part(camera), id)?,
            ))
        };
        const ID: &str = "chainsaw.TimelineEventDefine.ID";
        let first = types
            .constants(ID)
            .into_iter()
            .filter_map(|(_, id)| i32::try_from(id).ok())
            .filter(|id| *id > 0)
            .min();
        let work = part("PlayWork");
        // SAFETY: as assinaturas são as que o banco diz, no formato do motor.
        let game = unsafe {
            Game {
                option: Slot::of(types, &work, "Option")?,
                post: Slot::of(types, &part("Option"), "Post")?,
                play_id: Slot::of(types, &work, "<PlayID>k__BackingField")?,
                asks: [ask(KINDS[0])?, ask(KINDS[1])?],
                board: function(types, BOARD, "get_Instance", &[])?,
                cancel: function(types, BOARD, "requestEnd", &["System.UInt32"])?,
                events: function(types, EVENTS, "get_Instance", &[])?,
                occupy: function(
                    types,
                    &part(KINDS[0].0),
                    "requestOccupySystem",
                    &["System.Action"],
                )?,
                leave: function(types, &part(KINDS[0].0), "clearTryRequest", &[])?,
                apart: [
                    function(types, EVENTS, "isRealTimeTimeline", &[ID])?,
                    function(types, EVENTS, "isNoOccupyEvent", &[ID])?,
                    function(types, EVENTS, "isGameOverEvent", &[ID])?,
                ],
            }
        };
        _ = GAME.set(game);
        Ok(Self {
            places: [place(KINDS[0])?, place(KINDS[1])?],
            done: Slot::of(types, BOARD, "_HasDone")?,
            words: Words::find(types)?,
            // SAFETY: a assinatura é a que o banco diz.
            create: unsafe {
                function(
                    types,
                    "System.Activator",
                    "CreateInstance",
                    &["System.Type"],
                )?
            },
            first: (KINDS[0].2, first.ok_or("não achei as cenas")?),
        })
    }

    /// Põe as nossas funções no lugar. A tabela de cada tipo só existe depois do primeiro uso dele: um trabalho em branco conta como um.
    fn ready(&self, c: Object) {
        for (kind, (record, slots)) in self.places.iter().enumerate() {
            if REAL[kind][0].load(Relaxed) != 0 {
                continue;
            }
            if virtuals::entry_of(*record, slots[0]).is_none() {
                let class = self.words.class(c, &format!("{BOARD}.{}", KINDS[kind].0));
                _ = class.map(|class| (self.create)(c, class));
            }
            let all = slots.map(|slot| virtuals::entry_of(*record, slot));
            let [Some(begin), Some(update), Some(end)] = all else {
                continue;
            };
            // Quem segura entra por último: as outras duas já têm de estar lá.
            for (n, (at, real)) in [(2, end), (1, update), (0, begin)] {
                REAL[kind][n].store(real as usize, Release);
                // SAFETY: o banco diz que este é o número dela, e a nossa tem a mesma assinatura; a DLL nunca é descarregada.
                if let Err(why) = unsafe { virtuals::replace(at, OURS[kind][n]()) } {
                    tell(&format!("as cenas não esperam ({}): {why}", KINDS[kind].0));
                    break;
                }
            }
        }
    }

    /// As cenas que o save já tem como vistas.
    fn done(&self, c: Object) -> HashSet<Which> {
        let board = GAME.get().and_then(|game| some((game.board)(c)));
        let set = board.and_then(|board| self.done.get(board));
        set.map(|set| read(&ProcessMemory, set.addr() as u64))
            .unwrap_or_default()
    }
}

/// Um conjunto do motor (`HashSet`) de pares de números. Vazio se não der para ler.
fn read(memory: &impl Memory, set: u64) -> HashSet<Which> {
    // As contas do lugar, o próximo, e o par; um lugar vago tem as contas negativas.
    const EACH: usize = 0x10;
    const MOST: u32 = 8192;
    let used = memory.u32(set + 0x2C).filter(|n| *n <= MOST);
    let Some((places, used)) = memory.ptr(set + 0x18).zip(used) else {
        return HashSet::new();
    };
    let fits = memory.u32(places + 0x1C).is_some_and(|n| used <= n);
    let all = memory.block(places + 0x20, if fits { used as usize * EACH } else { 0 });
    let all = all.unwrap_or_default();
    let numbers = |at: &[u8; EACH]| -> [i32; 4] {
        std::array::from_fn(|i| i32::from_le_bytes(std::array::from_fn(|k| at[i * 4 + k])))
    };
    (all.as_chunks::<EACH>().0.iter().map(numbers))
        .filter(|[hash, ..]| *hash >= 0)
        .map(|[_, _, kind, id]| (kind, id))
        .collect()
}

/// Só vale enquanto se espera: some da tela quando a cena começa, ou quando não se espera mais.
pub const WAITING: &str =
    "Uma cena da história começa quando os amigos chegarem aqui, ou em um minuto.";

#[derive(Default)]
pub struct Scenes {
    /// Os tipos que ninguém segura, para o registro dizer cada cena uma vez.
    strange: HashSet<Which>,
}

impl Scenes {
    /// Uma vez por quadro, com a sala aberta. `me`: onde está a pessoa daqui, se está de pé. Devolve o que dizer a ela.
    pub fn step(
        &self,
        c: Object,
        calls: &Calls,
        me: Option<[f32; 3]>,
        friends: &[[f32; 3]],
    ) -> Option<&'static str> {
        calls.ready(c);
        let near = |me: [f32; 3]| {
            friends
                .iter()
                .any(|f| (0..3).map(|k| (f[k] - me[k]).powi(2)).sum::<f32>() < NEAR_M * NEAR_M)
        };
        let (say, why) = state().step(me.is_some_and(near), Instant::now());
        if let Some(why) = why {
            tell(&format!("a cena não espera mais: {why}"));
        }
        say.then_some(WAITING)
    }

    /// Uma cena espera os amigos? O que o pedido dela já mudou na história só vale quando ela começar.
    pub fn waits(&self) -> bool {
        state().waits()
    }

    pub fn lines(&mut self, c: Object, calls: &Calls) -> Vec<Line> {
        let done = calls.done(c);
        let known = |kind: i32| KINDS.iter().any(|k| k.2 == kind);
        for which in done.iter().filter(|w| !known(w.0)) {
            if self.strange.insert(*which) {
                tell(&format!(
                    "cena de um tipo que cada um vê sozinho: {}",
                    key(*which)
                ));
            }
        }
        let done = done.into_iter().filter(|w| known(w.0)).collect();
        state().lines(&done, calls.first, Instant::now())
    }

    pub fn write(&self, writes: &[Write]) -> Vec<bool> {
        let mut state = state();
        writes.iter().for_each(|w| state.write(w));
        vec![true; writes.len()]
    }

    pub fn forget(&mut self) {
        state().forget();
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const CART: Which = (1, 10_017);
    const FIRST: Which = (1, 10_000);

    fn after(from: Instant, ms: u64) -> Instant {
        from + Duration::from_millis(ms)
    }

    /// Com um amigo por perto, e a sala ouvindo.
    fn together(at: Instant) -> State {
        let mut s = State::default();
        s.step(true, at);
        assert_eq!(s.lines(&HashSet::new(), FIRST, at).len(), 1);
        s
    }

    fn line(s: &mut State, at: Instant) -> (Now, Option<bool>) {
        let all = s.lines(&HashSet::new(), FIRST, at);
        let one = all.into_iter().find(|l| l.key == "scene:1:10017");
        one.map(|l| (l.now, l.together)).expect("a cena pedida")
    }

    fn begin(what: Which) -> Write {
        Write {
            key: key(what),
            to: To::Begin,
            old: false,
        }
    }

    #[test]
    fn a_scene_waits_for_the_room_and_then_is_news() {
        let t = Instant::now();
        let mut s = together(t);
        assert!(s.ask(7, CART, t) && s.waits());
        assert_eq!(line(&mut s, t), (Now::Mark(false), Some(true)));
        assert_eq!(s.pass(7, t), Some(false));
        s.write(&begin(FIRST));
        assert!(s.waits(), "era para outra cena");
        s.write(&begin(CART));
        assert_eq!((s.waits(), s.pass(7, t)), (false, Some(true)));
        assert_eq!(s.pass(7, t), None, "agora ela é do jogo");
        s.begun.insert(CART);
        assert_eq!(line(&mut s, t), (Now::Mark(true), Some(false)));
    }

    #[test]
    fn nobody_is_kept_waiting() {
        let t = Instant::now();
        // Sozinho, ou com a sala calada, ela nem espera.
        let mut alone = State::default();
        assert!(!alone.ask(7, CART, t));
        assert!(!together(t).ask(7, CART, after(t, 4_000)));
        // O amigo foi embora ou caiu; a sala se calou; a sala não respondeu.
        let mut left = together(t);
        assert!(left.ask(7, CART, t));
        assert!(left.step(false, t).1.is_some() && !left.waits());
        let mut silent = together(t);
        assert!(silent.ask(7, CART, t));
        assert!(silent.step(true, after(t, 3_000)).1.is_some() && !silent.waits());
        let mut unanswered = together(t);
        assert!(unanswered.ask(7, CART, t));
        let late = after(t, 65_000);
        assert!(line(&mut unanswered, late).1 == Some(true));
        assert!(unanswered.step(true, late).1.is_some() && !unanswered.waits());
        assert_eq!(unanswered.pass(7, late), Some(true));
        assert!(!unanswered.ask(8, FIRST, after(late, 10)), "uma vez basta");
        // Fim da sala.
        let mut over = together(t);
        assert!(over.ask(7, CART, t));
        over.forget();
        assert_eq!(over.pass(7, t), Some(true));
    }

    #[test]
    fn what_follows_or_was_seen_by_a_friend_starts_at_once() {
        let t = Instant::now();
        let mut s = together(t);
        assert!(!s.end(3, t));
        assert!(!s.ask(7, CART, after(t, 200)), "é a continuação da outra");
        // Mesmo assim a sala a vê por começar uma vez, para o começo ser novidade.
        s.begun.insert(CART);
        assert_eq!(line(&mut s, t).0, Now::Mark(false));
        assert_eq!(line(&mut s, t).0, Now::Mark(true));
        let mut seen = together(t);
        seen.write(&Write {
            to: To::Done,
            ..begin(CART)
        });
        assert!(!seen.ask(7, CART, t));
        // Cancelada antes de começar, não deixa nada.
        let mut gone = together(t);
        assert!(gone.ask(7, CART, t) && gone.end(7, t) && !gone.waits());
    }

    #[test]
    fn the_person_is_told_once_and_only_if_it_takes_long() {
        let t = Instant::now();
        let mut s = together(t);
        s.ask(7, CART, t);
        assert!(!s.step(true, after(t, 1_000)).0);
        assert!(s.step(true, after(t, 2_600)).0);
        assert!(!s.step(true, after(t, 2_700)).0);
    }
}
