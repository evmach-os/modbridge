//! # mb-darksouls3-coop
//!
//! O co-op no Dark Souls III (CONTRACTS §26): o corpo do amigo, os inimigos de quem hospeda, vida e progresso. Quem mexe no jogo é o
//! [`Engine`]: a DLL, ou um jogo de mentira nos testes. As regras da sala são do host C#.
//!
//! - O amigo é um personagem do próprio jogo, criado aqui, que segue as poses dele. Nunca pelos servidores do jogo.
//! - O inimigo dividido continua com a inteligência do jogo daqui: quem fere cada pessoa é a cópia no jogo dela. A vida é uma só, a do
//!   host; a posição só é corrigida quando os dois se separam.
//! - Saque: cada jogo entrega o seu.

mod progress;
mod room;

use std::collections::HashMap;

use mb_shim::link::{plain_result, string_value};
use mb_shim::v1::coop_request::Action;
use mb_shim::v1::{
    Command, CommandReply, CommandResult, CoopLife, CoopPoseFrame, CoopPuppetSpawn, CoopRequest,
    EntityRef, Event, ResultCode, Value, ValueList, command_result::Payload, value::Kind,
};

pub use progress::Mark;
use progress::Progress;
use room::{Kind as Role, Room, Step};

pub const GAME_ID: &str = "darksouls3";

/// Alguém no mundo, na leitura de agora.
#[derive(Clone, Debug, Default, PartialEq)]
pub struct Someone {
    pub id: u32,
    pub player: bool,
    pub at: [f32; 3],
    /// Graus do contrato.
    pub yaw: f32,
    pub health: [i32; 2],
    /// Está dando um golpe.
    pub striking: bool,
}

impl Someone {
    fn alive(&self) -> bool {
        self.health[0] > 0
    }
}

/// O que criar e onde.
#[derive(Clone, Debug, PartialEq)]
pub struct Make {
    /// Como em `EntityState.extra["record"]`; vazio = o corpo de um amigo.
    pub record: String,
    pub at: [f32; 3],
    pub yaw: f32,
}

/// Para onde alguém vai: a direção no chão, de comprimento 0 (parado) a 1, e para onde fica virado, em graus do contrato.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Way {
    pub ahead: [f32; 2],
    pub yaw: f32,
}

/// O jogo. Tudo se refere a alguém da última leitura.
pub trait Engine {
    /// Começa a criar; um por vez.
    fn make(&mut self, make: &Make) -> Result<(), String>;
    /// O personagem pedido, quando ficar pronto.
    fn made(&mut self) -> Option<u32>;
    /// Um amigo: ao lado da pessoa, e golpe nenhum o mata.
    fn befriend(&mut self, id: u32);
    fn remove(&mut self, id: u32);
    fn steer(&mut self, id: u32, way: Way);
    fn place(&mut self, id: u32, at: [f32; 3], yaw: f32);
    fn strike(&mut self, id: u32);
    /// Zero mata, pelo caminho do jogo.
    fn set_health(&mut self, id: u32, health: i32);
    /// Soma, sem desfazer o que o jogo tirou no mesmo instante.
    fn add_health(&mut self, id: u32, by: i32);
    /// Tudo que o jogo divide, como está no save. `None` = sem partida.
    fn marks(&mut self) -> Option<Vec<Mark>>;
    /// Liga estas marcas; falso = o jogo não tem a marca.
    fn raise(&mut self, ids: &[u32]) -> Result<Vec<(u32, bool)>, String>;
    /// A pasta dos saves.
    fn saves(&self) -> Option<String>;
    fn say(&mut self, text: &str);
}

type Fault = (ResultCode, String);
type Data = HashMap<String, Value>;

/// Um corpo ainda por nascer.
struct Birth {
    /// O pedido a responder; `None` = o corpo se perdeu e volta sozinho.
    request: Option<u64>,
    spawn: CoopPuppetSpawn,
    /// Quando desistir.
    until: i64,
}

/// O jogo leva uns quadros; o host C# espera até 8 s.
const BIRTH_MS: i64 = 6_000;
/// O progresso muda devagar.
const MARKS_MS: i64 = 500;

/// O que mandar ao ModBridge depois de um passo.
#[derive(Default)]
pub struct Out {
    pub results: Vec<CommandResult>,
    pub events: Vec<Event>,
    pub poses: Option<CoopPoseFrame>,
}

#[derive(Default)]
pub struct Coop {
    room: Room,
    progress: Progress,
    births: Vec<Birth>,
    /// O primeiro da fila já foi pedido ao jogo.
    making: bool,
    looked_ms: i64,
}

fn wrong(why: &str) -> Fault {
    (ResultCode::InvalidArgument, why.into())
}

fn missing() -> Fault {
    let why = "essa entidade não está por perto";
    (ResultCode::NotFound, why.into())
}

fn closed() -> Fault {
    let why = "o jogo está no menu ou carregando";
    (ResultCode::Unavailable, why.into())
}

pub fn entity_id(id: u32) -> String {
    format!("0x{id:08x}")
}

fn parse(id: &str) -> Option<u32> {
    u32::from_str_radix(id.strip_prefix("0x")?, 16).ok()
}

fn answer(id: u64, done: Result<Data, Fault>) -> CommandResult {
    match done {
        Ok(data) => CommandResult {
            payload: Some(Payload::Reply(CommandReply {
                code: ResultCode::Ok as i32,
                data,
                ..CommandReply::default()
            })),
            ..plain_result(id, ResultCode::Ok, "")
        },
        Err((code, why)) => plain_result(id, code, &why),
    }
}

fn event(kind: &str, source: Option<u32>, target: Option<u32>, data: Data) -> Event {
    let who = |id: u32| EntityRef {
        game: GAME_ID.into(),
        session: String::new(),
        id: entity_id(id),
    };
    Event {
        r#type: kind.into(),
        source: source.map(who),
        target: target.map(who),
        data,
        ..Event::default()
    }
}

fn me(all: &[Someone]) -> Option<&Someone> {
    all.iter().find(|s| s.player)
}

impl Coop {
    /// Há sala aberta: as leituras precisam ser rápidas.
    pub fn is_open(&self) -> bool {
        self.room.is_open()
    }

    pub fn is_friend(&self, id: u32) -> bool {
        self.room.is_friend(id)
    }

    /// `None` = a resposta sai depois, em [`Coop::tick`].
    pub fn answer(
        &mut self,
        game: &mut impl Engine,
        command: &Command,
        request: &CoopRequest,
        all: &[Someone],
        now: i64,
    ) -> Option<CommandResult> {
        let id = command.request_id;
        if let Some(Action::PuppetSpawn(p)) = &request.action {
            let done = self.conceive(game, id, p, all, now);
            return done.err().map(|e| answer(id, Err(e)));
        }
        Some(answer(id, self.act(game, request, all, now)))
    }

    fn conceive(
        &mut self,
        game: &mut impl Engine,
        request: u64,
        p: &CoopPuppetSpawn,
        all: &[Someone],
        now: i64,
    ) -> Result<(), Fault> {
        me(all).ok_or_else(closed)?;
        let at = p.position.unwrap_or_default();
        if p.key == 0 || ![at.x, at.y, at.z].iter().all(|v| v.is_finite()) {
            return Err(wrong("falta a chave, ou a posição é inválida"));
        }
        self.forget(game, p.key);
        self.births.push(Birth {
            request: Some(request),
            spawn: p.clone(),
            until: now + BIRTH_MS,
        });
        Ok(())
    }

    fn act(
        &mut self,
        game: &mut impl Engine,
        request: &CoopRequest,
        all: &[Someone],
        now: i64,
    ) -> Result<Data, Fault> {
        let find = |id: u32| all.iter().find(|s| s.id == id);
        let action = request.action.as_ref();
        match action.ok_or_else(|| wrong("falta a ação"))? {
            Action::Stream(s) => {
                self.room.stream(s.enabled, s.period_ms, s.interpolation_ms);
            }
            Action::Share(s) => {
                let who = match s.entity_id.as_str() {
                    "" => None,
                    id => Some(parse(id).and_then(find).ok_or_else(missing)?.id),
                };
                self.room.share(s.key, who, s.every);
            }
            Action::Unshare(s) => self.room.unshare(s.key),
            Action::PuppetBind(b) => {
                let who = parse(&b.entity_id).and_then(find).ok_or_else(missing)?;
                if who.player || !who.alive() || self.room.is_friend(who.id) {
                    let why = "esse personagem não pode ser ligado: morreu ou é um jogador";
                    return Err((ResultCode::Unavailable, why.into()));
                }
                self.forget(game, b.key);
                self.room.follow(b.key, who.id, Role::Bound, None);
            }
            Action::PuppetRemove(r) => self.forget(game, r.key),
            // Só `answer` cria: a resposta sai depois.
            Action::PuppetSpawn(_) => return Err(wrong("pedido fora de hora")),
            // O corpo do amigo usa a própria armadura.
            Action::PuppetEquip(e) => drop(self.puppet(e.key)?),
            Action::PuppetAction(a) => {
                let who = self.puppet(a.key)?;
                if matches!(a.action.as_str(), "attack" | "power_attack") {
                    self.room.echo(who, now);
                    game.strike(who);
                }
            }
            Action::Life(l) => self.life(game, l, all)?,
            Action::Guard(g) => {
                let id = parse(&g.entity_id).ok_or_else(missing)?;
                let id = self.room.current(id);
                self.room.guard(id, g.enabled, find(id));
            }
            // Cada jogo entrega o seu saque: a sala não tem o que dividir nem o que fechar.
            Action::LootRead(_) => {
                let none = Kind::ListValue(ValueList::default());
                return Ok(HashMap::from([(
                    "items".into(),
                    Value { kind: Some(none) },
                )]));
            }
            Action::LootLock(_) => {}
            Action::ProgressWatch(w) => return self.watch(game, w.enabled, now),
            Action::ProgressApply(a) => {
                me(all).ok_or_else(closed)?;
                self.look(game, now)?;
                let mut asked = self.progress.sort(&a.marks);
                let wanted = std::mem::take(&mut asked.wanted);
                let done = if wanted.is_empty() {
                    Vec::new()
                } else {
                    let done = game.raise(&wanted);
                    done.map_err(|why| (ResultCode::Unavailable, why))?
                };
                return Ok(self.progress.done(asked, done));
            }
            Action::Reset(_) => self.reset(game),
            Action::LootTake(_) | Action::LootRemove(_) | Action::Experience(_) => {
                let why = "neste jogo cada um recebe o próprio saque";
                return Err((ResultCode::Unsupported, why.into()));
            }
            Action::Door(_) => {
                let why = "neste jogo as portas vão pelo progresso dividido";
                return Err((ResultCode::Unsupported, why.into()));
            }
        }
        Ok(Data::new())
    }

    fn puppet(&self, key: u32) -> Result<u32, Fault> {
        self.room.puppet(key).ok_or_else(missing)
    }

    fn life(&mut self, game: &mut impl Engine, l: &CoopLife, all: &[Someone]) -> Result<(), Fault> {
        let id = match (l.key, l.entity_id.as_str()) {
            (0, "") => me(all).ok_or_else(closed)?.id,
            (0, id) => self.room.current(parse(id).ok_or_else(missing)?),
            (key, _) => self.puppet(key)?,
        };
        let who = all.iter().find(|s| s.id == id);
        if ![l.damage, l.health, l.max_health]
            .iter()
            .all(|v| v.is_finite())
        {
            return Err(wrong("vida inválida"));
        }
        // Quem ainda não voltou à leitura recebe a vida quando voltar.
        let Some(who) = who else {
            return self.room.is_puppet(id).then_some(()).ok_or_else(missing);
        };
        if l.damage > 0.0 {
            let lost = l.damage.min(f64::from(who.health[0])).ceil() as i32;
            if who.alive() && !self.room.is_friend(id) {
                self.room.owed(id, who.health[0] - lost);
                game.add_health(id, -lost);
            }
            return Ok(());
        }
        let max = if l.max_health > 0.0 {
            l.max_health
        } else {
            who.health[1].into()
        };
        if self.room.is_friend(id) && !who.alive() {
            // Levantou, ou voltou da fogueira: um corpo novo.
            if !l.dead && l.health > 0.0 {
                game.remove(id);
            }
            return Ok(());
        }
        if let Some(right) = self.room.impose(who, l.health, max, l.dead) {
            self.room.owed(id, right);
            game.set_health(id, right);
        }
        Ok(())
    }

    fn watch(&mut self, game: &mut impl Engine, on: bool, now: i64) -> Result<Data, Fault> {
        // Já ligado, o que mudou desde a última leitura ainda é novidade.
        if on {
            self.look(game, now)?;
        }
        self.progress.watching = on;
        let mut data = HashMap::from([
            ("marks".to_string(), self.progress.catalog()),
            (
                "open".into(),
                Value {
                    kind: Some(Kind::BoolValue(true)),
                },
            ),
        ]);
        if let Some(saves) = game.saves() {
            data.insert("saves".into(), string_value(&saves));
            data.insert("save_files".into(), string_value("*.sl2"));
        }
        Ok(data)
    }

    /// Lê o progresso. O que mudou desde a última leitura fica para o próximo passo contar.
    fn look(&mut self, game: &mut impl Engine, now: i64) -> Result<(), Fault> {
        let marks = game.marks().ok_or_else(closed)?;
        let news = self.progress.read(marks, now);
        self.room.news.extend(news);
        Ok(())
    }

    /// O corpo desta chave, nascido ou por nascer, não é mais dela.
    fn forget(&mut self, game: &mut impl Engine, key: u32) {
        // O que o jogo já está criando nasce e some: ver `born`.
        let first = usize::from(self.making);
        let mut i = 0;
        self.births.retain_mut(|b| {
            i += 1;
            if b.spawn.key != key {
                return true;
            }
            if i > first {
                self.room.late.extend(b.request);
                return false;
            }
            self.room.late.extend(b.request.take());
            b.spawn.key = 0;
            true
        });
        if let Some((id, Role::Friend | Role::Copy)) = self.room.unfollow(key) {
            game.remove(id);
        }
    }

    /// Fim da sala: tudo volta a ser do jogo.
    pub fn reset(&mut self, game: &mut impl Engine) {
        for key in self.births.iter().map(|b| b.spawn.key).collect::<Vec<_>>() {
            self.forget(game, key);
        }
        for id in self.room.clear() {
            game.remove(id);
        }
        self.progress.watching = false;
    }

    pub fn incoming(&mut self, frame: &CoopPoseFrame, now: i64) {
        self.room.incoming(frame, now);
    }

    /// Um passo, com quem está no mundo agora; vazio = no menu ou carregando. `place` = o mapa da pessoa.
    pub fn tick(&mut self, game: &mut impl Engine, all: &[Someone], place: &str, now: i64) -> Out {
        let mut out = Out::default();
        let refused = || {
            let why = "o pedido do corpo foi retirado";
            Err((ResultCode::Unavailable, why.to_string()))
        };
        let late = std::mem::take(&mut self.room.late);
        out.results
            .extend(late.into_iter().map(|id| answer(id, refused())));
        self.born(game, all, now, &mut out);
        let Some(player) = me(all) else {
            self.progress.leave();
            self.room.leave();
            return out;
        };
        if self.progress.watching && now - self.looked_ms >= MARKS_MS {
            self.looked_ms = now;
            let _ = self.look(game, now);
        }
        let news = std::mem::take(&mut self.room.news);
        let told = |data| event("coop.progress", Some(player.id), None, data);
        out.events.extend(news.into_iter().map(told));
        self.room.see(all, place, now);
        for hit in self.room.echoes(all, now) {
            game.add_health(hit.id, hit.back);
        }
        for hit in self.room.hits(all) {
            if hit.back > 0 {
                game.add_health(hit.id, hit.back);
            }
            if hit.amount > 0.0 {
                let data = HashMap::from([
                    (
                        "amount".to_string(),
                        Value {
                            kind: Some(Kind::DoubleValue(hit.amount)),
                        },
                    ),
                    ("cause".into(), string_value("attack")),
                ]);
                let who = self.room.first(hit.id);
                out.events
                    .push(event("coop.hit", Some(who), Some(player.id), data));
            }
        }
        if self.room.struck(player) {
            let data = HashMap::from([("action".to_string(), string_value("attack"))]);
            out.events
                .push(event("coop.action", Some(player.id), None, data));
        }
        for (id, step) in self.room.steps(all, now) {
            match step {
                Step::Go(way) => game.steer(id, way),
                Step::Jump(at, yaw) => game.place(id, at, yaw),
                Step::Again => self.room.drop_body(id),
            }
        }
        for (old, spawn) in self.room.lost(all, now) {
            if self.births.iter().all(|b| b.spawn.key != spawn.key) {
                // Pode só ter caído longe demais para ser lido.
                game.remove(old);
                self.births.push(Birth {
                    request: None,
                    spawn,
                    until: now + BIRTH_MS,
                });
            }
        }
        out.poses = self.room.outgoing(now);
        out
    }

    /// Um corpo por vez: o jogo só tem um lugar para o pedido.
    fn born(&mut self, game: &mut impl Engine, all: &[Someone], now: i64, out: &mut Out) {
        let Some(birth) = self.births.first() else {
            return;
        };
        let mut end = None;
        if self.making {
            if let Some(id) = game.made() {
                end = Some(Ok(id));
            } else if now >= birth.until {
                end = Some(Err((
                    ResultCode::Timeout,
                    "o jogo não criou o corpo a tempo".to_string(),
                )));
            }
        } else if me(all).is_some() {
            let p = birth.spawn.position.unwrap_or_default();
            let make = Make {
                record: birth.spawn.base.clone(),
                at: [p.x, p.y, p.z].map(|v| v as f32),
                yaw: birth.spawn.rotation.unwrap_or_default().yaw,
            };
            match game.make(&make) {
                Ok(()) => self.making = true,
                Err(why) => end = Some(Err((ResultCode::Unavailable, why))),
            }
        } else if now >= birth.until {
            end = Some(Err(closed()));
        }
        let Some(end) = end else { return };
        self.making = false;
        let birth = self.births.remove(0);
        let done = end.map(|id| {
            // Ninguém o quer mais.
            if birth.spawn.key == 0 {
                game.remove(id);
                return Data::new();
            }
            let role = if birth.spawn.base.is_empty() {
                game.befriend(id);
                Role::Friend
            } else {
                Role::Copy
            };
            if birth.request.is_some() {
                if role == Role::Friend && !birth.spawn.name.is_empty() {
                    game.say(&format!("{} está com você", birth.spawn.name));
                }
                let spawn = birth.spawn.clone();
                self.room.follow(birth.spawn.key, id, role, Some(spawn));
            } else if !self.room.replace(birth.spawn.key, id) {
                game.remove(id);
            }
            HashMap::from([("entity_id".into(), string_value(&entity_id(id)))])
        });
        match birth.request {
            Some(request) => out.results.push(answer(request, done)),
            None if done.is_err() => self.room.wait(birth.spawn.key, now),
            None => {}
        }
    }
}
