//! O que o co-op faz no jogo: o corpo do amigo é um personagem que o próprio jogo cria aqui, a pedido, e que anda para onde mandamos. Os
//! endereços são da versão 1.15.2 (`games/darksouls3/docs/MARCAS.md`).

use std::collections::{BTreeMap, HashMap, HashSet};
use std::time::{Duration, Instant};

use mb_darksouls3_coop::{Act, Engine, Gaze, Make, Mark, Someone, Told, View, Way};
use mb_loader::memory::{Memory, ProcessMemory};

use crate::asks;
use crate::doors::Doors;
use crate::flags::{self, BOSSES, Flags};
use crate::params::{self, Bonfire};
use crate::person::{self, Person};
use crate::walk::{self, Course};
use crate::world::{self, Being};
use crate::{beaten, fallen, frame, gentle, levers, objects, open, souls, tale, texts, wake};

// Quem cria personagens a pedido: o endereço dele no mundo, o passo em que está e o pedido.
const CREATOR: u64 = 0x3018;
const STEP: u64 = 0x48;
const STEP_NEXT: u64 = 0x4C;
const MADE: u64 = 0x1C8;
const ORDER: u64 = 0x110;
const ORDER_TURN: u64 = 0x10;
const ORDER_THINK: u64 = 0x14;
const ORDER_KIND: u64 = 0x18;
const ORDER_MODEL: u64 = 0x20;
const ORDER_MODEL_SIZE: u64 = 0x30;
const ORDER_EXTRA: u64 = 0x90;
/// O texto do modelo cabe no próprio pedido: sete letras e o zero.
const LETTERS: usize = 7;

/// O corpo de um amigo: um Cavaleiro de Lothric, que o jogo sabe criar em qualquer mapa.
const FRIEND: (&str, u32) = ("c1280", 128_000);
/// O corpo de quem joga, e o tipo de personagem que ele ganha aqui: só vale com um rosto (`person`).
const PERSON: (&str, u32) = ("c0000", 0);
/// Um corpo com rosto que está no mundo há isto não derruba o jogo.
const SETTLED: Duration = Duration::from_secs(5);
/// O time de quem ajuda.
const ALLY: i32 = 2;
/// O primeiro golpe de quase todo personagem do jogo.
const STRIKE: i32 = 3000;
/// Um golpe dado ou levado há menos que isto é combate.
const FIGHT: Duration = Duration::from_secs(8);
const FIGHT_M: f32 = 25.0;
/// Um chefe mais longe que isto não está lutando com a pessoa.
const ARENA_M: f32 = 60.0;

/// `c1430:143040`: o modelo e o tipo, o bastante para criar outro igual.
fn record(text: &str) -> Option<(&str, u32)> {
    if text.is_empty() {
        return Some(FRIEND);
    }
    let (model, kind) = text.split_once(':')?;
    let digits = model.strip_prefix('c')?;
    let fine = digits.len() == 4 && digits.bytes().all(|b| b.is_ascii_digit());
    // O modelo zero é o de quem joga: sem um rosto escolhido, ele não aparece.
    fine.then_some(())?;
    (digits != "0000").then_some(())?;
    Some((model, kind.parse().ok()?))
}

/// O pedido, na memória do jogo.
fn order(model: &str, kind: u32, think: u32, at: [f32; 3], turn: f32) -> Vec<(u64, Vec<u8>)> {
    let place = [at[0], at[1], at[2], 1.0];
    let mut letters: Vec<u8> = model.encode_utf16().flat_map(u16::to_le_bytes).collect();
    letters.resize((LETTERS + 1) * 2, 0);
    let size = [model.len() as u64, LETTERS as u64];
    vec![
        (ORDER, place.iter().flat_map(|v| v.to_le_bytes()).collect()),
        (ORDER + ORDER_TURN, turn.to_le_bytes().to_vec()),
        (ORDER + ORDER_THINK, think.to_le_bytes().to_vec()),
        (ORDER + ORDER_KIND, kind.to_le_bytes().to_vec()),
        (ORDER + ORDER_MODEL, letters),
        (
            ORDER + ORDER_MODEL_SIZE,
            size.iter().flat_map(|v| v.to_le_bytes()).collect(),
        ),
        (ORDER + ORDER_EXTRA, vec![0; 8]),
        (MADE, vec![0; 8]),
        (STEP_NEXT, 1i32.to_le_bytes().to_vec()),
        (STEP, 1i32.to_le_bytes().to_vec()),
    ]
}

fn write(all: impl IntoIterator<Item = world::Write>) -> bool {
    all.into_iter()
        .fold(true, |fine, (at, b)| ProcessMemory.write(at, &b) && fine)
}

fn creator() -> Option<u64> {
    ProcessMemory.ptr(objects::get(objects::WORLD)? + CREATOR)
}

/// Roda dentro de um quadro do jogo.
fn in_frame<T: Send + 'static>(work: impl FnOnce() -> T + Send + 'static) -> Result<T, String> {
    let table = objects::creator().ok_or("não achei quem cria personagens nesta versão do jogo")?;
    frame::run(table, work)
}

/// Tira do mundo um personagem que criamos, pelo caminho do jogo.
fn remove(id: u32) {
    type Remove = unsafe extern "system" fn(usize, usize);
    let work = move || {
        let world = objects::get(objects::WORLD)?;
        let chr = world::made(&ProcessMemory, world, id)?;
        let at = objects::remover()?;
        gentle::undo(chr);
        // SAFETY: a função foi achada pelo próprio código dela; o personagem está agora na lista dos criados, e isto é um quadro do jogo.
        unsafe {
            let f = std::mem::transmute::<usize, Remove>(at as usize);
            f(world as usize, chr as usize);
        }
        Some(())
    };
    if let Err(e) = in_frame(work) {
        // Carregando, o jogo já apagou o corpo.
        tracing::debug!("corpo {id:x} não removido: {e}");
    }
}

/// O que ficou para depois: o chefe que um amigo acordou, quando a pessoa (em `me`) entra na arena, e a fogueira de um mapa que não está aqui.
fn settle(who: String, me: [f32; 3]) {
    if !wake::any() && !open::any() {
        return;
    }
    let work = move || {
        let m = &ProcessMemory;
        let flags = Flags::open(
            m,
            objects::get(objects::FLAGS)?,
            objects::get(objects::FIELD)?,
        )?;
        // SAFETY: isto é um quadro do jogo, com a partida aberta.
        unsafe { open::finish() };
        for woken in wake::ready(&who, me, |id| flags.get(id) == Some(true)) {
            // SAFETY: achado agora, neste processo e neste quadro, com a partida aberta.
            unsafe { flags::set(flags.find(woken.flag)?, true) };
            tracing::info!("marca {}: vale agora", woken.flag);
        }
        // Quem o levantaria é o gesto da pessoa. Sem a animação, o roteiro o espera de joelhos para sempre.
        if let Some(rise) = wake::to_raise() {
            let all = world::read(m, objects::get(objects::WORLD)?);
            let boss = all.iter().find(|b| b.kind == rise.kind && b.health[0] > 0);
            let boss = boss.filter(|b| b.doing != rise.animation);
            write(boss.and_then(|b| world::animate(b, rise.animation)));
        }
        Some(())
    };
    if let Err(e) = in_frame(work) {
        tracing::debug!("fica para a próxima: {e}");
    }
}

/// O que o progresso divide, com o nome de cada coisa.
#[derive(Default)]
struct Deeds {
    fires: Vec<Bonfire>,
    doors: Doors,
    names: HashMap<u32, String>,
    acts: HashMap<u32, (Act, String)>,
    /// O que os mapas e a história têm de feito: centenas de marcas, e só as que ligam com a sala aberta interessam.
    told: Told,
}

/// O nome do mapa a que esta marca pertence.
fn map_of(m: &impl Memory, text: u64, id: u32) -> String {
    let place = world::place_name(m, text, id / 100_000 % 100, id / 10_000 % 10);
    place.unwrap_or_default().trim().into()
}

/// `Porta (Muralha Alta de Lothric)`.
fn at_place(what: &str, place: &str) -> String {
    match place {
        "" => what.into(),
        place => format!("{what} ({place})"),
    }
}

impl Deeds {
    fn read(&mut self) -> Option<Vec<Mark>> {
        let m = &ProcessMemory;
        let text = objects::get(objects::TEXTS)?;
        if self.fires.is_empty() {
            self.fires = params::bonfires(m, objects::get(objects::PARAMS)?)?;
        }
        if let Some(maps) = objects::get(objects::MAPS) {
            self.doors.look(m, maps);
        }
        let flags = Flags::open(
            m,
            objects::get(objects::FLAGS)?,
            objects::get(objects::FIELD)?,
        )?;
        let named = |tables, id| texts::find(m, text, tables, id).unwrap_or_default();
        let mut all = BTreeMap::new();
        for (id, name) in BOSSES {
            all.insert(id, (true, texts::PEOPLE, name));
        }
        for w in &wake::WAKES {
            all.insert(w.flag, (true, texts::PEOPLE, w.name));
        }
        for f in &self.fires {
            all.insert(f.flag, (true, texts::BONFIRES, f.name));
        }
        for id in &self.doors.all {
            all.insert(*id, (false, texts::PLACES, *id));
        }
        // Sem o mapa (uma expansão que a pessoa não tem), a marca não existe.
        let known = all
            .into_iter()
            .filter_map(|(id, about)| Some((id, about, flags.get(id)?)));
        let marks = known.map(|(id, (milestone, tables, name), on)| {
            let name = self.names.entry(id).or_insert_with(|| {
                if milestone {
                    let name = named(tables, name).trim().to_string();
                    let (act, what) = match tables {
                        texts::BONFIRES => (Act::Rest, ""),
                        _ if wake::WAKES.iter().any(|w| w.flag == id) => (Act::Woke, " despertou"),
                        _ => (Act::Boss, ""),
                    };
                    let shown = format!("{name}{what}");
                    self.acts.insert(id, (act, name));
                    return shown;
                }
                let place = map_of(m, text, id);
                let shown = at_place("Porta", &place);
                self.acts.insert(id, (Act::Door, place));
                shown
            });
            Mark {
                id,
                milestone,
                name: name.clone(),
                on: on || wake::is_waiting(id),
            }
        });
        let mut marks: Vec<Mark> = marks.collect();
        let quiet = levers::once().map(|(id, _)| id).chain(tale::all());
        let on = quiet.filter(|id| flags.get(*id) == Some(true));
        for (id, on) in self.told.read(on) {
            // Sem palavras: acontece tanto que não se avisa.
            let told = match levers::kind_of(id) {
                // Só tira o aviso de botão da porta. Quem a abre é a marca dela mesma, em `doors`, e o aviso é desta.
                Some(levers::Kind::Door) => None,
                Some(kind) => {
                    let place = map_of(m, text, id);
                    Some((at_place(kind.name(), &place), kind.act(), place))
                }
                None if tale::is_death(id) => {
                    let who = tale::name_of(id).and_then(|n| params::person(m, text, n));
                    let who = who.unwrap_or_default();
                    let shown = match who.as_str() {
                        "" => "Um personagem da história morreu".into(),
                        who => format!("{who} morreu"),
                    };
                    Some((shown, Act::Death, who))
                }
                None => None,
            };
            let name = told.map(|(name, act, detail)| {
                self.acts.insert(id, (act, detail));
                name
            });
            marks.push(Mark {
                id,
                milestone: false,
                name: name.unwrap_or_default(),
                on,
            });
        }
        Some(marks)
    }
}

/// Quem está lutando: quem perdeu vida há pouco, e a pessoa, se for ela ou alguém perto dela.
#[derive(Default)]
pub struct Fights(HashMap<u32, (i32, Option<Instant>)>);

impl Fights {
    pub fn see(&mut self, all: &mut [Being], now: Instant) {
        let me = all.first().map(|b| b.position).unwrap_or_default();
        let mut close = false;
        for b in &mut *all {
            let (health, hurt) = self.0.entry(b.handle).or_insert((b.health[0], None));
            if b.health[0] < *health {
                *hurt = Some(now);
            }
            *health = b.health[0];
            b.fighting = hurt.is_some_and(|at| now - at < FIGHT);
            let near = world::distance(b.position, me) < FIGHT_M;
            close |= b.fighting && near && (b.player || b.hostile());
        }
        if let Some(me) = all.first_mut() {
            me.fighting = close;
        }
        let here: HashSet<u32> = all.iter().map(|b| b.handle).collect();
        self.0.retain(|id, _| here.contains(id));
    }
}

#[derive(Default)]
pub struct Friends {
    beings: Vec<Being>,
    deeds: Deeds,
    /// Quem nasceu com o rosto que a pessoa criou.
    people: HashMap<u32, Person>,
    next: Option<Person>,
    /// Quando nasceu o último deles.
    born: Option<Instant>,
}

pub fn someone(b: &Being) -> Someone {
    let asks = (b.asks.filter(|_| b.player)).map_or_else(String::new, asks::mine);
    Someone {
        id: b.handle,
        player: b.player,
        at: b.position,
        yaw: world::turned(b.yaw.to_degrees()),
        health: b.health,
        striking: if b.player {
            world::is_strike(b.doing)
        } else {
            b.hostile() && world::is_enemy_strike(b.doing)
        },
        attacking: asks::attacks(&asks),
        asks,
        blow: if b.player || b.hostile() {
            b.doing.to_string()
        } else {
            String::new()
        },
        alert: b.alert.filter(|_| b.hostile()),
        ..Someone::default()
    }
}

impl Friends {
    /// A sala fechou: o que ligar daqui em diante é só da pessoa.
    pub fn alone(&mut self) {
        self.deeds.told.forget();
    }

    /// Quem está no mundo agora. Uma vez por passo, antes do resto.
    pub fn see(&mut self, beings: &[Being]) {
        self.beings.clear();
        self.beings.extend_from_slice(beings);
        if beings.is_empty() {
            beaten::forget();
        }
        if self.born.is_some_and(|at| at.elapsed() > SETTLED) {
            self.born = None;
            person::fine();
        }
    }

    fn find(&self, id: u32) -> Option<&Being> {
        self.beings.iter().find(|b| b.handle == id)
    }

    /// Um chefe que está se levantando ainda não obedece ao mundo do amigo.
    fn is_rising(&self, id: u32) -> bool {
        self.find(id).is_some_and(|b| wake::is_rising(b.kind))
    }
}

impl Engine for Friends {
    fn make(&mut self, make: &Make) -> Result<(), String> {
        let (mut model, mut kind) = record(&make.record).ok_or("não sei criar esse personagem")?;
        crate::awake::start();
        crate::ambush::start();
        self.next = (make.record.is_empty() && person::ready())
            .then(|| person::received(&make.body))
            .flatten();
        if self.next.is_some() {
            (model, kind) = PERSON;
        }
        let next = self.next.clone().map(|p| (p, kind));
        if next.is_some() {
            // Se ele nunca nascer, o jogo que continua aberto também prova que tentar não o derrubou.
            self.born = Some(Instant::now());
        }
        let params = objects::get(objects::PARAMS).ok_or("o jogo ainda está abrindo")?;
        let think = params::mind(&ProcessMemory, params, kind).ok_or("o jogo não tem esse tipo")?;
        let turn = world::turned(make.yaw).to_radians();
        let order = order(model, kind, think, make.at, turn);
        in_frame(move || {
            let at = creator().ok_or("sem partida aberta")?;
            let step = ProcessMemory.u32(at + STEP).unwrap_or(1);
            if step != 0 {
                return Err("o jogo ainda está criando outro personagem");
            }
            let person = next.is_some();
            person::expect(next);
            if person {
                person::trying();
            }
            let fine = write(order.into_iter().map(|(off, b)| (at + off, b)));
            fine.then_some(()).ok_or("o jogo não aceitou o pedido")
        })?
        .map_err(String::from)
    }

    fn made(&mut self) -> Option<u32> {
        let m = &ProcessMemory;
        let chr = m.ptr(creator()? + MADE)?;
        let id = m.u32(chr + world::CHR_HANDLE)?;
        // Só vale depois de entrar na lista do mundo.
        world::made(m, objects::get(objects::WORLD)?, id).filter(|at| *at == chr)?;
        let mut being = world::being(m, chr)?;
        being.made = true;
        self.beings.push(being);
        if let Some(p) = self.next.take() {
            self.born = Some(Instant::now());
            self.people.insert(id, p);
        }
        Some(id)
    }

    fn befriend(&mut self, id: u32) {
        if let Some(b) = self.find(id) {
            write(world::ally(&ProcessMemory, b, ALLY));
            gentle::add(id);
        }
    }

    fn remove(&mut self, id: u32) {
        self.people.remove(&id);
        gentle::forget(id);
        remove(id);
    }

    fn steer(&mut self, id: u32, way: Way) {
        if self.is_rising(id) {
            return;
        }
        let Some(mover) = self.find(id).and_then(|b| b.mover) else {
            return;
        };
        let Some(Ok(())) = objects::mover().map(walk::start) else {
            return;
        };
        let yaw = world::turned(way.yaw).to_radians();
        walk::steer(
            mover,
            Course {
                ahead: way
                    .ahead
                    .map(|v| v * if way.sprint { walk::sprint() } else { 1.0 }),
                yaw,
                calm: true,
            },
        );
    }

    fn place(&mut self, id: u32, at: [f32; 3], yaw: f32) {
        if self.is_rising(id) {
            return;
        }
        let to = self
            .find(id)
            .map(|b| world::place(b, at.map(f64::from), Some(yaw)));
        if let Some(Ok(all)) = to {
            write(all);
        }
    }

    fn nudge(&mut self, id: u32, by: [f32; 3], _at: [f32; 3], _yaw: f32) {
        if self.is_rising(id) {
            return;
        }
        let all = self
            .find(id)
            .and_then(|b| world::shifted(&ProcessMemory, b, by));
        if let Some(all) = all {
            write([all]);
        }
    }

    fn body(&mut self) -> Option<String> {
        let sheet = world::sheet(self.beings.first().filter(|b| b.player)?)?;
        Some(Person::read(&ProcessMemory, sheet)?.text())
    }

    fn dress(&mut self, id: u32, body: &str) -> bool {
        // Sem poder criar gente, ele continua como está.
        let Some(new) = person::received(body).filter(|_| person::ready()) else {
            return true;
        };
        let live = (self.people.get(&id)).is_some_and(|old| old.same_body(&new));
        let put = new.clone();
        if live && in_frame(move || person::change(id, &put)) == Ok(true) {
            self.people.insert(id, new);
            return true;
        }
        false
    }

    fn provoke(&mut self, id: u32, by: u32) {
        let Some(enemy) = self.find(id).filter(|b| b.hostile()).map(|b| b.handle) else {
            return;
        };
        let done = in_frame(move || {
            let (m, world) = (&ProcessMemory, objects::get(objects::WORLD)?);
            let friend = world::made(m, world, by)?;
            // Lido de novo neste quadro: o inimigo pode ter saído do mapa.
            let all = world::read(m, world);
            let targets = all.iter().find(|b| b.handle == enemy)?.targets?;
            person::notice(targets, friend).then_some(())
        });
        if done != Ok(Some(())) {
            tracing::debug!("{id:x} não viu o amigo: {done:?}");
        }
    }

    fn blow(&mut self, id: u32, which: &str) {
        if self.is_rising(id) {
            return;
        }
        if let Some(enemy) = self.find(id).filter(|b| b.hostile()) {
            let blow = which.parse().ok().filter(|n| world::is_enemy_strike(*n));
            write(blow.and_then(|n| world::animate(enemy, n)));
            return;
        }
        if !self.people.contains_key(&id) {
            return self.strike(id);
        }
        // Este corpo golpeia pelos pedidos de quem o comanda ([`Engine::ask`]).
        let _ = which;
    }

    /// Só o mesmo corpo entende os mesmos pedidos: o cavaleiro do costume só golpeia.
    fn ask(&mut self, id: u32, what: &str) {
        if self.people.contains_key(&id)
            && let Some(at) = self.find(id).and_then(|b| b.asks)
        {
            asks::give(at, what);
        }
    }

    fn strike(&mut self, id: u32) {
        write(self.find(id).and_then(|b| world::animate(b, STRIKE)));
    }

    fn set_health(&mut self, id: u32, health: i32) {
        write(self.find(id).map(|b| world::health(b, health)));
    }

    fn add_health(&mut self, id: u32, by: i32) {
        // A vida deste instante, e não a da última leitura.
        let now = self.find(id).and_then(|b| {
            let now = world::health_now(&ProcessMemory, b)?;
            (now > 0).then(|| world::health(b, (now + by).clamp(0, b.health[1])))
        });
        write(now);
    }

    fn act(&mut self, id: u32) -> Option<(Act, String)> {
        self.deeds.acts.get(&id).cloned()
    }

    fn marks(&mut self) -> Option<Vec<Mark>> {
        let me = self.beings.first()?;
        for flag in beaten::tick(me.fighting) {
            let near = |b: &&Being| world::distance(b.position, me.position) < ARENA_M;
            let boss = self.beings.iter().filter(near);
            let boss = boss.filter(|b| flags::is_boss(flag, b.kind));
            let boss = boss.filter(|b| beaten::falls(flag, me.fighting, b.position, b.health[0]));
            write(boss.map(|b| world::health(b, 0)).next());
        }
        settle(world::save_of(me).unwrap_or_default(), me.position);
        self.deeds.read()
    }

    fn raise(&mut self, ids: &[u32]) -> Result<Vec<(u32, bool)>, String> {
        let ids = ids.to_vec();
        let who = self.beings.first().and_then(world::save_of);
        let who = who.unwrap_or_default();
        let place = self.beings.first().map(|b| b.place.clone());
        let place = place.unwrap_or_default();
        ids.iter().for_each(|id| self.deeds.told.given(*id));
        // É na avaliação dos roteiros que um chefe derrotado some.
        crate::ambush::start();
        in_frame(move || {
            let m = &ProcessMemory;
            let open = objects::get(objects::FLAGS).zip(objects::get(objects::FIELD));
            let flags = open.and_then(|(man, field)| Flags::open(m, man, field));
            let flags = flags.ok_or("o jogo está carregando")?;
            let one = |id: u32| {
                let (spot, off) = (flags.find(id), flags.get(id) == Some(false));
                if off && wake::ask(id, &who) {
                    return (id, true);
                }
                // Só um ponto da história de cada personagem vale por vez.
                let others = tale::group(id).filter(|_| off).into_iter().flatten();
                for old in others.filter_map(|other| flags.find(other)) {
                    // SAFETY: como abaixo.
                    unsafe { flags::set(old, false) };
                }
                // As almas ficam devidas no mesmo instante da derrota: se o jogo salvar entre uma coisa e outra, elas não se perdem.
                let debt = souls::debt(id).filter(|_| off);
                let debt = debt.and_then(|id| flags.find(id));
                for spot in debt.into_iter().chain(spot) {
                    // SAFETY: achado agora, neste processo e neste quadro, com a partida aberta.
                    unsafe { flags::set(spot, true) };
                }
                if off && levers::kind_of(id).is_some() && levers::map_of(id) == place {
                    beaten::again(id);
                }
                if off {
                    // SAFETY: isto é um quadro do jogo, com a partida aberta.
                    unsafe { open::show(id) };
                    if BOSSES.iter().any(|(boss, _)| *boss == id) && souls::is_there(id, &place) {
                        beaten::ask(id);
                    }
                }
                (id, spot.is_some())
            };
            Ok::<_, &str>(ids.into_iter().map(one).collect())
        })?
        .map_err(String::from)
    }

    /// Quem morreu no mundo do amigo só some daqui quando o mapa carrega de novo.
    fn waits(&self, id: u32) -> bool {
        wake::is_waiting(id) || tale::is_death(id)
    }

    fn switches(&mut self) -> Vec<(u32, bool)> {
        let flags = objects::get(objects::FLAGS).zip(objects::get(objects::FIELD));
        let flags = flags.and_then(|(man, field)| Flags::open(&ProcessMemory, man, field));
        flags.map_or(vec![], |flags| levers::sides(|id| flags.get(id)))
    }

    fn switch(&mut self, id: u32, on: bool) -> Result<bool, String> {
        if !levers::is_switch(id) {
            return Ok(false);
        }
        in_frame(move || {
            let open = objects::get(objects::FLAGS).zip(objects::get(objects::FIELD));
            let flags = open.and_then(|(man, field)| Flags::open(&ProcessMemory, man, field));
            let spot = flags.and_then(|f| f.find(id));
            let spot = spot.ok_or("o jogo está carregando")?;
            // SAFETY: achado agora, neste processo e neste quadro, com a partida aberta.
            unsafe { flags::set(spot, on) };
            tracing::info!("marca {id}: um amigo a levou para {on}");
            Ok::<_, &str>(true)
        })?
        .map_err(String::from)
    }

    fn saves(&self) -> Option<String> {
        crate::saves::folder().map(|dir| dir.display().to_string())
    }

    fn say(&mut self, text: &str) {
        mb_d3d11::notice::say(text);
    }

    /// O cavaleiro do costume deixaria cair um item: ele só some até o amigo voltar.
    fn fell(&mut self, id: u32) {
        if self.people.contains_key(&id) {
            self.set_health(id, 0);
        } else {
            self.remove(id);
        }
    }

    fn hold(&mut self, on: bool) {
        fallen::hold(on);
    }

    fn release(&mut self, place: &str) {
        fallen::release(place);
    }

    fn home(&self) -> Option<String> {
        fallen::home()
    }

    fn resting(&self) -> Option<String> {
        let me = self.beings.first().filter(|b| b.player)?;
        let sat = crate::session::RESTING.contains(&me.doing);
        sat.then(fallen::resting).flatten()
    }

    fn watch(&mut self, view: Option<View>) {
        fallen::watch(view);
    }

    fn gaze(&mut self) -> Gaze {
        fallen::gaze()
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::world::tests::someone_at;

    #[test]
    fn a_record_makes_another_like_it() {
        assert_eq!(record(""), Some(FRIEND));
        assert_eq!(record("c1430:143040"), Some(("c1430", 143_040)));
        for bad in ["c0000:100", "c14300:1", "143040", "c1430:x", "../x:1"] {
            assert_eq!(record(bad), None, "{bad}");
        }
        let all = order("c1280", 128_000, 7, [1.0, 2.0, 3.0], 0.5);
        let at = |off| &all.iter().find(|(o, _)| *o == off).unwrap().1;
        assert_eq!(at(ORDER)[4..8], 2.0f32.to_le_bytes());
        assert_eq!(at(ORDER + ORDER_MODEL).len(), 16);
        assert_eq!(at(ORDER + ORDER_MODEL_SIZE)[..8], 5u64.to_le_bytes());
        // Primeiro o pedido inteiro, depois a ordem de começar.
        assert_eq!(all.last().unwrap().0, STEP);
    }

    #[test]
    fn losing_health_is_a_fight_for_a_while() {
        let start = Instant::now();
        let mut me = someone_at([0.0; 3]);
        (me.player, me.handle) = (true, 1);
        let mut all = [me, someone_at([3.0, 0.0, 0.0])];
        (all[1].team, all[1].thinks) = (6, true);
        let mut fights = Fights::default();
        fights.see(&mut all, start);
        assert!(!all[0].fighting);
        all[1].health[0] -= 5;
        fights.see(&mut all, start);
        assert!(all[0].fighting && all[1].fighting);
        fights.see(&mut all, start + FIGHT);
        assert!(!all[0].fighting && !all[1].fighting);
    }

    #[test]
    fn who_goes_out_to_the_room() {
        let mut b = someone_at([1.0, 2.0, 3.0]);
        b.yaw = 0.0;
        let s = someone(&b);
        assert_eq!((s.id, s.at, s.player), (b.handle, [1.0, 2.0, 3.0], false));
        assert!((s.yaw.abs() - 180.0).abs() < 1e-3);
    }
}
