//! # mb-cyberpunk-coop
//!
//! O co-op (CONTRACTS §26) no Cyberpunk 2077, com cada um no próprio save.
//!
//! ```text
//!  leitura ─► room (o que mandar, golpes) ─► bridge ─► amigo
//!  amigo ─► bridge ─► room (poses, travas) ─► motion (próximo passo) ─► game (na thread do jogo)
//! ```
//!
//! - [`config`]: `coop.toml`. Vem desligado; assim, nada daqui é declarado nem chamado no jogo;
//! - [`room`], [`motion`] e [`loot`]: as contas, sem tocar no jogo;
//! - `game`: as chamadas no jogo, atrás de [`Engine`].
//!
//! Os personagens são criados pelo `mb-cyberpunk-act`, que também cuida do limite deles e de tirá-los de cena. Os dos projetos,
//! os corpos dos amigos e as cópias de inimigos têm limites separados ([`Crews`]).

pub mod config;
#[cfg(windows)]
mod game;
pub mod loot;
pub mod motion;
pub mod room;

use std::collections::{HashMap, VecDeque};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::time::{Duration, Instant};

use mb_cyberpunk_rtti::session::{ActionSource, VrSource};
use mb_cyberpunk_rtti::space::distance;
use mb_cyberpunk_rtti::state::{GAME_ID, entity_id};
use mb_shim::link::{Link, STATE_CONNECTED, plain_result, string_value};
use mb_shim::v1::command::Op;
use mb_shim::v1::command_result::Payload;
use mb_shim::v1::coop_request::Action;
use mb_shim::v1::{
    Capability, Command, CommandReply, CommandResult, CoopLife, CoopLootEffect, CoopLootTake,
    CoopPuppetSpawn, CoopRequest, EntityRef, EntityState, Event, GetObjectsRequest,
    ObjectsResponse, ResultCode, SpawnEntityRequest, Value, Vec3, WorldObject, WorldState,
    value::Kind as V,
};

use config::{Body, Config};
use loot::Item;
use motion::{At, Kind};
use room::{Leftovers, Move, Puppet, Room, Seen, WORLD};

#[cfg(windows)]
pub use game::Cyberpunk;

/// Por que o jogo não fez.
pub type Refusal = (ResultCode, String);

/// O jogo não mostra o nome de um corpo que acabou de nascer.
const NAME_MS: i64 = 2000;
const TICK: Duration = Duration::from_millis(10);
const DRIVE_MS: i64 = 100;
const LOOK_MS: i64 = 1_000;
/// Até onde procurar inimigos: a região do host tem 60 m, e sai a 72.
const LOOK_M: f64 = 75.0;
/// Um corpo leva uns quadros para ter o saque sorteado.
const LOOT_WAIT: Duration = Duration::from_millis(1_500);
/// m/s: o carro mais rápido do jogo, com folga.
const MAX_SPEED: f64 = 120.0;
/// Raio de `world.objects`: o padrão e o máximo do contrato, em metros.
const OBJECTS_M: f64 = 16.0;
const OBJECTS_MAX_M: f64 = 64.0;
/// Avisos esperando a vez; além disto, os mais velhos saem.
const NOTICES: usize = 4;
/// Quanto cada aviso fica na tela, em ms: um tanto fixo e mais um pouco por letra.
const NOTICE_MS: i64 = 2_500;
const NOTICE_CHAR_MS: i64 = 45;
/// Letras de um aviso.
const NOTICE_CHARS: usize = 200;

/// Quantos corpos de amigos: a sala tem até 8 pessoas.
pub const FRIENDS: usize = 7;
/// Quantas cópias de inimigos do host.
pub const COPIES: usize = 8;

/// Quem cria personagens, cada conjunto com o próprio limite: nenhum tira o lugar do outro.
pub struct Crews {
    /// Os dos projetos, e todas as outras ações.
    pub projects: Arc<dyn ActionSource>,
    pub friends: Arc<dyn ActionSource>,
    pub copies: Arc<dyn ActionSource>,
}

impl Crews {
    fn of(&self, kind: Kind) -> &Arc<dyn ActionSource> {
        match kind {
            Kind::Friend => &self.friends,
            Kind::Enemy => &self.copies,
        }
    }
}

/// Um baú, ou um item solto no chão.
#[derive(Debug, Clone, PartialEq, Default)]
pub struct Thing {
    pub id: u64,
    pub item: bool,
    pub name: String,
    pub at: At,
    pub quest: bool,
    /// Pegar é roubo.
    pub owned: bool,
    pub empty: bool,
    pub locked: bool,
    pub dynamic: bool,
}

/// O que está apertado agora.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Pressed {
    /// O botão de interagir: no teclado, no controle ou no do headset.
    pub button: bool,
    /// As mãos do VR (esquerda, direita) fechadas e sem nada nelas: onde estão no mapa.
    pub hands: [Option<At>; 2],
}

/// O que só o jogo sabe de um NPC.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Traits {
    pub hostile: bool,
    /// Criado na partida: o id não vale em outro computador.
    pub dynamic: bool,
    /// Vida e máximo de um inimigo: o jogo só deixa ler a de quem já foi ferido.
    pub health: Option<(f64, f64)>,
}

/// As mudanças no jogo. Entidade 0 = o jogador.
pub trait Engine: Send + Sync {
    /// Sem isto as outras falham. Repetir não faz mal.
    fn turn_on(&self) -> Result<(), Refusal>;
    /// O jogador está em combate? E como é cada um destes NPCs.
    fn look(&self, npcs: Vec<u64>) -> Result<(bool, HashMap<u64, Traits>), Refusal>;
    /// Prepara o corpo de um amigo: em paz com o jogador, e nunca morre.
    fn befriend(&self, npc: u64) -> Result<(), Refusal>;
    /// Troca a aparência do corpo, pelo nome que o jogo dá a ela.
    fn dress(&self, npc: u64, look: &str) -> Result<(), Refusal>;
    /// Recusa personagem de missão: a morte dele aqui avançaria a missão deste save.
    fn may_bind(&self, npc: u64) -> Result<(), Refusal>;
    /// Os golpes daqui não matam.
    fn guard(&self, entity: u64, on: bool) -> Result<(), Refusal>;
    /// Vida de 0 a 1.
    fn set_health(&self, entity: u64, fraction: f64) -> Result<(), Refusal>;
    /// Tira `amount` pontos. Em personagem de missão sobra sempre um pouco: quem mata é o dono do save.
    fn hurt(&self, entity: u64, amount: f64) -> Result<(), Refusal>;
    /// Morre sem recompensa.
    fn kill(&self, npc: u64) -> Result<(), Refusal>;
    /// Quem deu o último golpe.
    fn striker(&self, npc: u64) -> Result<u64, Refusal>;
    /// `None` = o jogo ainda não sorteou.
    fn loot(&self, entity: u64) -> Result<Option<Vec<Item>>, Refusal>;
    /// Dá ao jogador e tira do corpo, no mesmo quadro.
    fn trade(&self, body: u64, give: Vec<Item>, remove: Vec<Item>) -> Result<(), Refusal>;
    /// O jogo oferece o saque deste corpo?
    fn offer_loot(&self, entity: u64, on: bool) -> Result<(), Refusal>;
    fn drive(&self, moves: Vec<Move>) -> Result<(), Refusal>;
    /// Hora do jogo, em segundos desde o começo.
    fn seconds(&self) -> Result<i64, Refusal>;
    /// Com o jogo na frente. É consultado o tempo todo: não pode esperar pelo jogo.
    fn pressed(&self) -> Pressed;
    /// O mundo está andando, sem menu aberto?
    fn playing(&self) -> Result<bool, Refusal>;
    /// Os baús (e itens soltos) a até `radius` do ponto; `None` = do jogador.
    fn things(&self, center: Option<At>, radius: f64) -> Result<Vec<Thing>, Refusal>;
    /// Troca o aviso na tela; `None` = tira.
    fn notice(&self, text: Option<&str>) -> Result<(), Refusal>;
    /// Põe uma marca com o nome sobre o corpo, ou tira.
    fn mark(&self, entity: u64, name: Option<&str>) -> Result<(), Refusal>;
}

/// O co-op por cima das outras ações: responde o que é dele e repassa o resto.
pub struct Coop<E> {
    config: Config,
    engine: E,
    crews: Crews,
    vr: Option<Arc<dyn VrSource>>,
    room: Mutex<Room>,
    notices: Mutex<VecDeque<String>>,
    /// Os nomes que ainda vão aparecer: quando, em que corpo e qual.
    names: Mutex<Vec<(i64, u64, String)>>,
    traits: Mutex<(bool, HashMap<u64, Traits>)>,
    begun: Instant,
}

fn lock<T>(what: &Mutex<T>) -> MutexGuard<'_, T> {
    what.lock().unwrap_or_else(PoisonError::into_inner)
}

fn invalid(why: &str) -> Refusal {
    (ResultCode::InvalidArgument, why.into())
}

fn unsupported(why: &str) -> Refusal {
    (ResultCode::Unsupported, why.into())
}

fn retired() -> Refusal {
    let why = "o boneco foi retirado, ou pedido de novo, antes de nascer";
    (ResultCode::Unavailable, why.into())
}

fn flag(on: bool) -> Value {
    Value {
        kind: Some(V::BoolValue(on)),
    }
}

fn number(v: f64) -> Value {
    Value {
        kind: Some(V::DoubleValue(v)),
    }
}

fn parse(id: &str) -> Option<u64> {
    u64::from_str_radix(id.strip_prefix("0x")?, 16).ok()
}

/// Registra o que não deu certo e não precisa parar nada.
fn note(what: &str, done: Result<(), Refusal>) {
    if let Err((_, why)) = done {
        tracing::info!("co-op: {what}: {why}");
    }
}

impl<E: Engine> Coop<E> {
    pub fn new(config: Config, engine: E, crews: Crews, vr: Option<Arc<dyn VrSource>>) -> Self {
        Coop {
            config,
            engine,
            crews,
            vr,
            room: Mutex::default(),
            notices: Mutex::default(),
            names: Mutex::default(),
            traits: Mutex::default(),
            begun: Instant::now(),
        }
    }

    fn now(&self) -> i64 {
        self.begun.elapsed().as_millis() as i64
    }

    fn room(&self) -> MutexGuard<'_, Room> {
        lock(&self.room)
    }

    // ---- os pedidos

    /// Vazio = o jogador (0). O corpo de um amigo responde pelo primeiro id que teve.
    fn entity(&self, id: &str) -> Result<u64, Refusal> {
        if id.is_empty() {
            return Ok(0);
        }
        let known = parse(id).filter(|id| *id != 0);
        let id = known.ok_or_else(|| (ResultCode::NotFound, format!("{id} não existe aqui")))?;
        let room = self.room();
        Ok(if id == room.player {
            0
        } else {
            room.current(id)
        })
    }

    fn body(&self, id: &str) -> Result<u64, Refusal> {
        match self.entity(id)? {
            0 => Err(invalid("falta `entity_id`")),
            id => Ok(id),
        }
    }

    fn coop(&self, request: &CoopRequest, turn: u64) -> Result<HashMap<String, Value>, Refusal> {
        let action = request.action.as_ref();
        let action = action.ok_or_else(|| invalid("pedido de co-op vazio"))?;
        let combat = matches!(
            action,
            Action::Life(_)
                | Action::Guard(_)
                | Action::LootRead(_)
                | Action::LootTake(_)
                | Action::LootLock(_)
                | Action::LootRemove(_)
                | Action::Experience(_)
        );
        if combat && !self.config.combat {
            return Err(unsupported(
                "dano e saque divididos estão desligados (coop.toml)",
            ));
        }
        match action {
            Action::Reset(_) => self.reset(turn),
            Action::Stream(s) if !s.enabled => self.room().stream(None, 0),
            // `unpaused_menus`: o menu daqui para o jogo inteiro, e não há como mudar.
            Action::Stream(s) => {
                self.engine.turn_on()?;
                self.room().stream(Some(s.period_ms), s.interpolation_ms);
            }
            Action::Share(s) => {
                let entity = self.entity(&s.entity_id)?;
                self.room().share(s.key, entity, s.every);
            }
            Action::Unshare(u) => self.room().unshare(u.key),
            Action::PuppetSpawn(p) => return self.spawn(p, turn),
            Action::PuppetBind(b) => {
                let entity = self.body(&b.entity_id)?;
                self.engine.may_bind(entity)?;
                let puppet = Puppet {
                    entity,
                    kind: Kind::Enemy,
                    ours: false,
                };
                let old = self.room().follow(b.key, turn, puppet);
                self.dismiss(old.map_err(|_| retired())?, entity);
            }
            Action::PuppetRemove(r) => {
                let gone = self.room().unfollow(r.key, turn);
                self.undo(Leftovers {
                    puppets: gone.into_iter().collect(),
                    ..Leftovers::default()
                });
            }
            Action::Life(l) => self.life(l)?,
            Action::Guard(g) => {
                let entity = self.body(&g.entity_id)?;
                // A sala primeiro: ela anota a vida de antes do primeiro golpe já protegido.
                let was = self.room().is_guarded(entity);
                self.room().guard(entity, was || g.enabled);
                let done = self.engine.guard(entity, g.enabled);
                let on = if done.is_ok() { g.enabled } else { was };
                self.room().guard(entity, on);
                done?;
            }
            Action::LootRead(r) => {
                let items = self.loot(self.body(&r.entity_id)?)?;
                return Ok([("items".into(), loot::list(&items))].into());
            }
            Action::LootTake(t) => self.take(t)?,
            Action::LootRemove(r) => {
                let body = self.body(&r.entity_id)?;
                let asked = loot::read(&r.items).map_err(|e| invalid(&e))?;
                let remove = mb_shim::v1::CoopLootEffect::Remove;
                let gone = loot::removed(&self.loot(body)?, &asked, remove);
                self.engine.trade(body, Vec::new(), gone)?;
            }
            Action::LootLock(l) => {
                let entity = self.body(&l.entity_id)?;
                self.engine.offer_loot(entity, !l.enabled)?;
                self.room().lock(entity, l.enabled);
            }
            Action::Experience(_) => {
                return Err(unsupported("aqui cada jogo cuida da própria experiência"));
            }
            Action::PuppetEquip(_)
            | Action::PuppetAction(_)
            | Action::Door(_)
            | Action::Respawn(_)
            | Action::Terms(_)
            | Action::Invite(_)
            | Action::Menu(_)
            | Action::Confirmed(_)
            | Action::Summon(_)
            | Action::ProgressWatch(_)
            | Action::ProgressApply(_) => {
                return Err(unsupported("o Cyberpunk ainda não faz isto no co-op"));
            }
        }
        Ok(HashMap::new())
    }

    /// O boneco que a chave já tinha sai.
    fn dismiss(&self, old: Option<Puppet>, entity: u64) {
        let old = old.filter(|o| o.entity != entity);
        self.undo(Leftovers {
            puppets: old.into_iter().collect(),
            ..Leftovers::default()
        });
    }

    /// O corpo leva um segundo ou mais para nascer; se nisso o pedido foi retirado, ou veio outro da mesma chave, ele não fica.
    fn spawn(&self, p: &CoopPuppetSpawn, turn: u64) -> Result<HashMap<String, Value>, Refusal> {
        // Só o corpo de um amigo vem sem forma base.
        let kind = if p.base.is_empty() {
            Kind::Friend
        } else {
            Kind::Enemy
        };
        if !self.room().wants(p.key, turn) {
            return Err(retired());
        }
        let entity = self.create(p)?;
        let puppet = Puppet {
            entity,
            kind,
            ours: true,
        };
        let old = {
            let mut room = self.room();
            let old = room.follow(p.key, turn, puppet);
            if old.is_ok() {
                room.remember(p.key, p.clone(), self.now());
            }
            old
        };
        let Ok(old) = old else {
            self.despawn(vec![(kind, entity)]);
            return Err(retired());
        };
        self.dismiss(old, entity);
        Ok([("entity_id".into(), string_value(&entity_id(entity)))].into())
    }

    fn create(&self, p: &CoopPuppetSpawn) -> Result<u64, Refusal> {
        let friend = p.base.is_empty();
        let kind = if friend { Kind::Friend } else { Kind::Enemy };
        let body = if friend {
            self.config.body_of(&p.name, p.key >> 24)
        } else {
            Body {
                record: p.base.clone(),
                look: None,
            }
        };
        let request = SpawnEntityRequest {
            r#type: body.record,
            position: p.position,
            rotation: p.rotation,
            name: p.name.clone(),
            ..SpawnEntityRequest::default()
        };
        let command = Command {
            op: Some(Op::SpawnEntity(request)),
            ..Command::default()
        };
        let made = self.crews.of(kind).execute(&command);
        let made = made.ok_or_else(|| unsupported("este jogo não cria personagens"))?;
        let Some(Payload::Entity(e)) = made.payload else {
            return Err((made.code(), made.message));
        };
        let id = e.r#ref.and_then(|r| parse(&r.id));
        let id = id.ok_or_else(|| (ResultCode::Error, "personagem sem id".into()))?;
        if friend {
            if let Err(e) = self.engine.befriend(id) {
                // Um corpo que pode brigar com o jogador não serve.
                self.despawn(vec![(kind, id)]);
                return Err(e);
            }
            if let Some(look) = body.look {
                note("a roupa do amigo", self.engine.dress(id, &look));
            }
            lock(&self.names).push((self.now() + NAME_MS, id, p.name.clone()));
        }
        Ok(id)
    }

    /// O jogo leva um segundo ou mais para tirar cada um, e o bridge espera só dois pela resposta.
    fn despawn(&self, entities: Vec<(Kind, u64)>) {
        if entities.is_empty() {
            return;
        }
        let one = |(kind, id)| {
            if kind == Kind::Friend {
                note("tirar o nome", self.engine.mark(id, None));
            }
            (self.crews.of(kind).clone(), id)
        };
        let all: Vec<_> = entities.into_iter().map(one).collect();
        std::thread::spawn(move || {
            for (actions, entity) in all {
                let command = Command {
                    op: Some(Op::Despawn(mb_shim::v1::DespawnRequest {
                        entity_id: entity_id(entity),
                        ..Default::default()
                    })),
                    ..Command::default()
                };
                if let Some(r) = actions.execute(&command)
                    && r.code() != ResultCode::Ok
                {
                    tracing::info!("co-op: tirar o boneco: {}", r.message);
                }
            }
        });
    }

    fn life(&self, l: &CoopLife) -> Result<(), Refusal> {
        let entity = match l.key {
            0 => self.entity(&l.entity_id)?,
            key => {
                let puppet = self.room().puppet(key);
                let gone = || (ResultCode::NotFound, "não há boneco com essa chave".into());
                puppet.ok_or_else(gone)?.entity
            }
        };
        if !(l.damage.is_finite() && l.health.is_finite() && l.max_health.is_finite()) {
            return Err(invalid("vida com valores não finitos"));
        }
        if l.damage > 0.0 {
            return self.engine.hurt(entity, l.damage);
        }
        if l.dead {
            if entity == 0 {
                return Err(unsupported("o jogador só morre pelo próprio jogo"));
            }
            self.room().guard(entity, false);
            self.engine.guard(entity, false)?;
            return self.engine.kill(entity);
        }
        let id = if entity == 0 {
            self.room().player
        } else {
            entity
        };
        let right = self.room().impose(id, l.health, l.max_health);
        let right = right.ok_or_else(|| invalid("vida sem o máximo"))?;
        self.engine.set_health(entity, right)
    }

    /// O saque de um corpo recém-caído demora uns quadros.
    fn loot(&self, body: u64) -> Result<Vec<Item>, Refusal> {
        let started = Instant::now();
        loop {
            if let Some(items) = self.engine.loot(body)? {
                return Ok(items);
            }
            if started.elapsed() > LOOT_WAIT {
                return Err((
                    ResultCode::Unavailable,
                    "o jogo ainda não sorteou o saque".into(),
                ));
            }
            std::thread::sleep(Duration::from_millis(100));
        }
    }

    fn take(&self, t: &CoopLootTake) -> Result<(), Refusal> {
        let body = self.entity(&t.entity_id)?;
        let asked = loot::read(&t.items).map_err(|e| invalid(&e))?;
        let there = if body == 0 {
            Vec::new()
        } else {
            self.loot(body)?
        };
        let give = loot::given(&there, &asked);
        let remove = loot::removed(&there, &asked, t.effect());
        // O item de missão deste save que a sala não dá.
        let kept = t.effect() == CoopLootEffect::Empty
            && there
                .iter()
                .any(|i| i.quest && !remove.iter().any(|r| r.record == i.record));
        self.engine.trade(body, give, remove)?;
        if kept {
            self.tell("O item de missão fica aqui: na sala, a história é a do host.");
        }
        Ok(())
    }

    fn reset(&self, turn: u64) {
        let left = self.room().reset(turn);
        self.undo(left);
    }

    fn undo(&self, left: Leftovers) {
        for entity in left.locks {
            note("soltar a trava", self.engine.offer_loot(entity, true));
        }
        let ours = left.puppets.iter().filter(|p| p.ours);
        let ours: Vec<_> = ours.map(|p| (p.kind, p.entity)).collect();
        for entity in left.guards {
            if !ours.iter().any(|(_, id)| *id == entity) {
                note("soltar a vida", self.engine.guard(entity, false));
            }
        }
        for (_, entity) in &ours {
            self.room().guard(*entity, false);
        }
        self.despawn(ours);
    }

    fn world(&self) -> Result<Payload, Refusal> {
        const DAY: i64 = 24 * 3600;
        self.engine.turn_on()?;
        let seconds = self.engine.seconds()?;
        // Sem `day_length_ms` a sala não acerta a hora: mudá-la pode avançar uma missão deste save.
        Ok(Payload::World(WorldState {
            world: WORLD.into(),
            time_of_day_ms: seconds.rem_euclid(DAY) * 1000,
            game_time_ms: seconds * 1000,
            ..WorldState::default()
        }))
    }

    fn objects(&self, r: &GetObjectsRequest) -> Result<Payload, Refusal> {
        self.engine.turn_on()?;
        let radius = if r.radius_m > 0.0 {
            r.radius_m.min(OBJECTS_MAX_M)
        } else {
            OBJECTS_M
        };
        let center = r.center.as_ref().map(|c| [c.x, c.y, c.z]);
        let from = {
            let room = self.room();
            center.or_else(|| Some(room.get(room.player)?.at))
        };
        let away = |at| from.map_or(0.0, |from| distance(from, at));
        let kind = |t: &Thing| if t.item { "item" } else { "container" };
        let asked = |t: &Thing| r.kinds.is_empty() || r.kinds.iter().any(|k| k == kind(t));
        let mut all = self.engine.things(center, radius)?;
        all.retain(|t| asked(t) && away(t.at) <= radius);
        all.sort_by(|a, b| away(a.at).total_cmp(&away(b.at)));
        let limit = if r.limit > 0 { r.limit as usize } else { 64 };
        let truncated = all.len() > limit;
        all.truncate(limit);
        let mut room = self.room();
        let one = |t: Thing| {
            room.place(t.id, t.at);
            let [x, y, z] = t.at;
            let extra = [
                ("owned", t.owned),
                ("storage", false),
                ("dynamic", t.dynamic),
                ("quest", t.quest),
            ];
            WorldObject {
                id: entity_id(t.id),
                kind: kind(&t).into(),
                position: Some(Vec3 { x, y, z }),
                state: if t.empty { "empty" } else { "" }.into(),
                locked: t.locked,
                distance_m: away(t.at),
                extra: extra.map(|(k, v)| (k.into(), flag(v))).into(),
                name: t.name,
                ..WorldObject::default()
            }
        };
        Ok(Payload::Objects(ObjectsResponse {
            world: WORLD.into(),
            objects: all.into_iter().map(one).collect(),
            truncated,
        }))
    }

    /// Um aviso na tela do jogo, na fila.
    fn tell(&self, text: &str) {
        let text = text.trim();
        let mut all = lock(&self.notices);
        if text.is_empty() || all.back().is_some_and(|last| last == text) {
            return;
        }
        all.push_back(text.chars().take(NOTICE_CHARS).collect());
        while all.len() > NOTICES {
            all.pop_front();
        }
    }

    fn name(&self) {
        let now = self.now();
        let due: Vec<_> = lock(&self.names)
            .extract_if(.., |(at, ..)| now >= *at)
            .collect();
        for (_, id, name) in due {
            // Pode ter saído nesse meio-tempo.
            if self.room().is_puppet(id) {
                note("o nome do amigo", self.engine.mark(id, Some(&name)));
            }
        }
    }

    /// Mostra um aviso de cada vez.
    fn show(&self, every: &mut Timers) {
        let now = self.now();
        if now < every.notice {
            return;
        }
        let next = lock(&self.notices).pop_front();
        if next.is_none() && every.notice == 0 {
            return;
        }
        let shown = self.engine.notice(next.as_deref());
        every.notice = match &next {
            Some(text) if shown.is_ok() => {
                now + NOTICE_MS + NOTICE_CHAR_MS * text.chars().count() as i64
            }
            _ => 0,
        };
        every.complain("mostrar um aviso", shown);
    }

    // ---- por conta própria

    fn event(&self, ty: &str, source: u64, target: u64, data: Vec<(&str, Value)>) -> Event {
        let room = self.room();
        let who = |id: u64| {
            (id != 0).then(|| EntityRef {
                game: GAME_ID.into(),
                session: String::new(),
                id: entity_id(room.first(id)),
            })
        };
        Event {
            r#type: ty.into(),
            source: who(source),
            target: who(target),
            data: data.into_iter().map(|(k, v)| (k.into(), v)).collect(),
            ..Event::default()
        }
    }

    fn tick(&self, link: &Link, every: &mut Timers) {
        let now = self.now();
        while let Some(frame) = link.poll_coop_poses() {
            self.room().incoming(&frame, now);
        }
        self.name();
        self.show(every);
        if link.state() != STATE_CONNECTED || !self.room().is_open() {
            return;
        }
        let body = |eyes| motion::body(&self.vr.as_ref()?.frame(), eyes);
        let out = self.room().outgoing(now, body);
        if let Some(frame) = out {
            link.send_coop_poses(frame);
        }
        if now - every.drive >= DRIVE_MS {
            every.drive = now;
            let moves = self.room().moves(now);
            if !moves.is_empty() {
                every.complain("mover", self.engine.drive(moves));
            }
        }
        // Também sem o combate dividido: é o que mantém o corpo do amigo fora das brigas.
        if now - every.look >= LOOK_MS {
            every.look = now;
            let near = {
                let mut room = self.room();
                room.sweep(now);
                let mut near = room.near(LOOK_M, now);
                near.retain(|id| *id != room.player && !room.is_puppet(*id));
                near
            };
            match self.engine.look(near) {
                Ok(seen) => *lock(&self.traits) = seen,
                Err(e) => every.complain("olhar em volta", Err(e)),
            }
        }
        if self.config.combat {
            self.fight(link, every);
        }
    }

    fn fight(&self, link: &Link, every: &mut Timers) {
        let now = self.now();
        let (hits, back) = self.room().hits(now);
        for (entity, right) in back {
            every.complain("devolver a vida", self.engine.set_health(entity, right));
        }
        for hit in hits {
            let by = self.engine.striker(hit.entity).unwrap_or(0);
            // Quem fere um amigo é a cópia do inimigo, no jogo dele. O tiro perdido de um inimigo daqui seria dano em dobro.
            let mine = by == self.room().player;
            if !mine && self.room().is_friend(hit.entity) {
                continue;
            }
            let data = vec![
                ("amount", number(hit.amount)),
                ("cause", string_value("projectile")),
            ];
            link.emit_event(self.event("coop.hit", hit.entity, by, data));
        }
        let (close, open) = self.room().closing(now);
        for entity in close {
            every.complain("fechar o corpo", self.engine.offer_loot(entity, false));
        }
        for entity in open {
            note("abrir o corpo", self.engine.offer_loot(entity, true));
        }
        let pressed = self.engine.pressed();
        let before = std::mem::replace(&mut every.pressed, pressed);
        let mut tries = Vec::new();
        if pressed.button && !before.button {
            tries.push(None);
        }
        for (now, before) in pressed.hands.iter().zip(before.hands) {
            if now.is_some() && before.is_none() {
                tries.push(*now);
            }
        }
        let (target, me) = {
            let room = self.room();
            (tries.into_iter().find_map(|p| room.at_hand(p)), room.player)
        };
        // Com o menu aberto, o mesmo botão faz outra coisa.
        if let Some(target) = target
            && self.engine.playing().unwrap_or(false)
        {
            link.emit_event(self.event("coop.loot_requested", me, target, Vec::new()));
        }
    }

    /// Recria o corpo de um amigo que o jogo apagou por estar longe.
    fn revive(&self) {
        let lost = self.room().lost(self.now());
        for (key, turn, spawn) in lost {
            match self.create(&spawn) {
                Ok(id) => {
                    if !self.room().replace(key, turn, id) {
                        // A sala fechou, ou o amigo saiu, enquanto ele nascia.
                        self.despawn(vec![(Kind::Friend, id)]);
                    }
                }
                Err((_, why)) => tracing::info!("co-op: recriar {}: {why}", spawn.name),
            }
        }
    }
}

#[derive(Default)]
struct Timers {
    drive: i64,
    look: i64,
    pressed: Pressed,
    /// Até quando fica o aviso de agora; 0 = nenhum.
    notice: i64,
    last: String,
}

impl Timers {
    /// O mesmo erro a cada quadro encheria o log.
    fn complain(&mut self, what: &str, done: Result<(), Refusal>) {
        if let Err((_, why)) = done
            && why != self.last
        {
            tracing::info!("co-op: {what}: {why}");
            self.last = why;
        }
    }
}

impl<E: Engine> ActionSource for Coop<E> {
    fn capabilities(&self) -> Vec<Capability> {
        let mut all = self.crews.projects.capabilities();
        if !self.config.enabled {
            return all;
        }
        let mut add = |name: &str, params: Vec<(&str, Value)>| {
            all.push(Capability {
                name: name.into(),
                version: 1,
                params: params.into_iter().map(|(k, v)| (k.into(), v)).collect(),
            });
        };
        add("world.query", vec![]);
        add("world.objects", vec![]);
        add("player.chat", vec![]);
        add("coop.pose", vec![("max_speed_mps", number(MAX_SPEED))]);
        add("coop.puppet", vec![]);
        if self.config.combat {
            let params = [
                ("loot_remove", true),
                ("experience", false),
                ("guest_quest_items", false),
            ];
            let params = params.map(|(k, v)| (k, flag(v)));
            add("coop.combat", params.into());
        }
        all
    }

    fn execute(&self, command: &Command) -> Option<CommandResult> {
        self.run(command, self.arrive(command))
    }

    fn arrive(&self, command: &Command) -> u64 {
        let Some(Op::Coop(r)) = &command.op else {
            return 0;
        };
        match &r.action {
            Some(Action::PuppetSpawn(p)) => self.room().ask(p.key),
            Some(Action::PuppetBind(b)) => self.room().ask(b.key),
            Some(Action::PuppetRemove(r)) => self.room().retire(Some(r.key)),
            Some(Action::Reset(_)) => self.room().retire(None),
            _ => 0,
        }
    }

    fn run(&self, command: &Command, turn: u64) -> Option<CommandResult> {
        let done = match command.op.as_ref()? {
            Op::Coop(r) if self.config.enabled => self.coop(r, turn).map(|data| {
                Payload::Reply(CommandReply {
                    code: ResultCode::Ok as i32,
                    data,
                    ..CommandReply::default()
                })
            }),
            Op::GetWorld(_) if self.config.enabled => self.world(),
            Op::GetObjects(r) if self.config.enabled => self.objects(r),
            // O jogo não tem conversa: o texto vira um aviso na tela.
            Op::Chat(c) if self.config.enabled => {
                self.tell(&c.message);
                Ok(Payload::Reply(CommandReply {
                    code: ResultCode::Ok as i32,
                    ..CommandReply::default()
                }))
            }
            _ => return self.crews.projects.execute(command),
        };
        Some(match done {
            Ok(payload) => CommandResult {
                payload: Some(payload),
                ..plain_result(command.request_id, ResultCode::Ok, "")
            },
            Err((code, why)) => plain_result(command.request_id, code, &why),
        })
    }

    fn describe(&self, entity: &mut EntityState) {
        self.crews.projects.describe(entity);
        if !self.config.enabled {
            return;
        }
        self.crews.friends.describe(entity);
        self.crews.copies.describe(entity);
        entity.world = WORLD.into();
        let id = entity.r#ref.as_ref().and_then(|r| parse(&r.id));
        let (Some(id), Some(at)) = (id, &entity.position) else {
            return;
        };
        let asked = lock(&self.traits).1.get(&id).and_then(|t| t.health);
        if let Some((now, max)) = asked.filter(|_| entity.max_health <= 0.0) {
            (entity.health, entity.max_health) = (now, max);
            entity.extra.remove("health_known");
        }
        let turn = entity.rotation.unwrap_or_default();
        let player = entity.tags.iter().any(|t| t == "player");
        let eyes = match entity.extra.get("camera").and_then(|c| c.kind.as_ref()) {
            Some(V::MapValue(c)) => match c.fields.get("position").and_then(|p| p.kind.as_ref()) {
                Some(V::Vec3Value(p)) => (p.z - at.z).clamp(0.3, 2.5) as f32,
                _ => 1.7,
            },
            _ => 1.7,
        };
        let seen = Seen {
            at: [at.x, at.y, at.z],
            yaw: turn.yaw,
            pitch: turn.pitch,
            health: entity.health,
            max_health: entity.max_health,
            alive: entity.alive,
            armed: entity.extra.contains_key("weapon"),
            eyes,
            ms: self.now(),
            ..Seen::default()
        };
        let puppet = {
            let mut room = self.room();
            if player {
                room.player = id;
            }
            room.see(id, seen);
            room.is_puppet(id)
        };
        if !self.config.combat {
            return;
        }
        let traits = lock(&self.traits);
        if player {
            entity.extra.insert("in_combat".into(), flag(traits.0));
        } else if let Some(t) = traits.1.get(&id).filter(|_| !puppet) {
            // Nos valores também, porque só eles contam como mudança.
            entity.extra.insert("hostile".into(), flag(t.hostile));
            entity.extra.insert("dynamic".into(), flag(t.dynamic));
            if t.hostile {
                entity.tags.push("hostile".into());
            }
        }
    }

    fn release(&self) {
        self.clean(self.leave());
    }

    fn leave(&self) -> u64 {
        self.room().retire(None)
    }

    fn clean(&self, turn: u64) {
        self.reset(turn);
        lock(&self.notices).clear();
        self.crews.projects.release();
        self.crews.friends.release();
        self.crews.copies.release();
    }

    fn live(&self, link: &Link, stop: &AtomicBool) {
        if !self.config.enabled {
            return self.crews.projects.live(link, stop);
        }
        std::thread::scope(|threads| {
            // Criar um corpo demora: numa thread só dele, para as poses não pararem.
            threads.spawn(|| {
                while !stop.load(Ordering::SeqCst) {
                    std::thread::sleep(Duration::from_millis(500));
                    self.revive();
                }
            });
            let mut every = Timers::default();
            while !stop.load(Ordering::SeqCst) {
                self.tick(link, &mut every);
                std::thread::sleep(TICK);
            }
        });
    }
}
