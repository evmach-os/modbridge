//! A conversa de um jogo com o ModBridge, feita dentro do quadro dele: publica quem está no mundo, conta o que aconteceu e entrega os
//! pedidos. O jogo só diz como ler e como fazer ([`Game`]).
//!
//! Tudo acontece na thread que chama [`Session::frame`]: a rede é outra thread, e aqui só se mexe em filas. Por isso o jogo pode chamar
//! as próprias funções sem passar o trabalho de uma thread para outra.

use std::collections::HashMap;
use std::path::Path;
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

use crate::frames::Scene;
use crate::link::{Identity, Link, STATE_CONNECTED, plain_result, string_value};
use crate::reading::{self, Tracker};
use crate::v1::{
    Capability, Command, CommandReply, CommandResult, CoopPoseFrame, EntityRef, EntityState, Event,
    ResultCode, SetEntityParametersRequest, Side, Value, ValueList, Vec3, command_result::Payload,
    value::Kind,
};
use crate::{config, log};

const TICK: Duration = Duration::from_millis(50);

/// Por que não deu: o código e a explicação para quem pediu.
pub type Fault = (ResultCode, String);

/// O que fazer com um pedido.
#[derive(Debug)]
#[expect(clippy::large_enum_variant, reason = "vive só entre o jogo e a fila")]
pub enum Reply {
    /// Feito, com o que responder além do "certo".
    Done(Option<Payload>),
    /// A resposta sai depois, por [`Game::late`].
    Later,
    /// É só leitura: responder com o último estado.
    Read,
}

pub trait Game {
    /// Quem está no mundo agora. Vazio = sem partida.
    fn beings(&mut self) -> Vec<EntityState>;
    fn act(&mut self, command: &Command, now: &[EntityState]) -> Result<Reply, Fault>;
    /// As respostas que faltavam, pelo número do pedido.
    fn late(&mut self) -> Vec<(u64, Result<Option<Payload>, Fault>)> {
        Vec::new()
    }
    /// O que mudou na partida, além do que se vê nas entidades.
    fn news(&mut self, _now: &[EntityState]) -> Vec<Event> {
        Vec::new()
    }
    /// Com uma sala de amigos aberta, as poses vão e vêm a cada quadro, e os pedidos não esperam a próxima leitura.
    fn quick(&self) -> bool {
        false
    }
    /// As poses que chegaram; devolve as daqui, se for a hora.
    fn poses(&mut self, _arrived: Vec<CoopPoseFrame>) -> Option<CoopPoseFrame> {
        None
    }
    /// A conexão caiu: ninguém espera mais resposta.
    fn alone(&mut self) {}
}

/// Quem é o jogo.
pub struct Who<'a> {
    pub game: &'a str,
    pub game_version: &'a str,
    pub shim_version: &'a str,
    /// A pasta com o `modbridge.toml`, se houver, e o log da conversa.
    pub dir: &'a Path,
}

pub struct Session {
    link: Link,
    tracker: Tracker,
    before: Vec<EntityState>,
    told: Option<Instant>,
    connected: bool,
}

fn unix_us() -> i64 {
    let now = SystemTime::now().duration_since(UNIX_EPOCH);
    now.map_or(0, |d| d.as_micros() as i64)
}

fn result(id: u64, done: Result<Option<Payload>, Fault>) -> CommandResult {
    match done {
        Ok(payload) => {
            let reply = || {
                Payload::Reply(CommandReply {
                    code: ResultCode::Ok as i32,
                    ..CommandReply::default()
                })
            };
            CommandResult {
                payload: Some(payload.unwrap_or_else(reply)),
                ..plain_result(id, ResultCode::Ok, "")
            }
        }
        Err((code, why)) => plain_result(id, code, &why),
    }
}

impl Session {
    /// Começa a conectar, sem esperar.
    pub fn start(who: &Who, capabilities: Vec<Capability>) -> Self {
        let game = who.game;
        let shown = |p: std::path::PathBuf| p.display().to_string();
        let settings = config::resolve(
            &config::CreateConfig {
                game: game.into(),
                game_version: String::new(),
                shim_version: String::new(),
                instance_id: String::new(),
                side: None,
                address: None,
                config_path: Some(who.dir.join("modbridge.toml"))
                    .filter(|p| p.is_file())
                    .map(shown),
                log_path: Some(shown(who.dir.join(format!("modbridge-{game}.log")))),
                capabilities: Vec::new(),
                hello_extra: HashMap::new(),
            },
            std::env::var(config::ENV_ADDRESS).ok(),
        );
        if let Err(e) = log::configure(settings.log_path.as_deref(), settings.log_level) {
            tracing::warn!("sem arquivo de log: {e}");
        }
        settings.warnings.iter().for_each(|w| tracing::warn!("{w}"));
        let process_id = std::process::id();
        let id = Identity {
            game: game.into(),
            game_version: who.game_version.into(),
            shim_version: who.shim_version.into(),
            instance_id: format!("{game}-{process_id}-{}", unix_us()),
            side: Side::Both,
            process_id,
        };
        Self::over(Link::start(
            id,
            settings.address,
            settings.enabled,
            capabilities,
            HashMap::new(),
        ))
    }

    /// Com uma conexão já criada.
    pub fn over(link: Link) -> Self {
        Self {
            link,
            tracker: Tracker::default(),
            before: Vec::new(),
            told: None,
            connected: false,
        }
    }

    pub fn connected(&self) -> bool {
        self.connected
    }

    /// Manda o tempo dos quadros uma vez por segundo, para o registro dos lentos e para quem mede ([`crate::frames`]).
    pub fn report_frames(&self, hooks: Vec<String>, look: fn() -> Scene) {
        if let Err(e) = crate::frames::report(&self.link, &crate::frames::RING, hooks, look) {
            tracing::warn!("sem o tempo dos quadros: {e}");
        }
    }

    /// Uma vez por quadro. Entre uma leitura e outra passam 50 ms; sem ninguém do outro lado, não lê nada.
    pub fn frame(&mut self, game: &mut impl Game) {
        let resting = self.told.is_some_and(|at| at.elapsed() < TICK);
        if resting && !(self.connected && game.quick()) {
            return;
        }
        if !resting {
            self.told = Some(Instant::now());
        }
        let was = std::mem::replace(&mut self.connected, self.link.state() == STATE_CONNECTED);
        if !self.connected {
            if was {
                game.alone();
                self.before.clear();
            }
            return;
        }
        let captured_us = unix_us();
        // Nos quadros do meio, com uma sala aberta, contar tudo de todos só vale se alguém perguntar: o resto usa a última leitura.
        let mut read = (!resting).then(|| game.beings());
        while let Some(command) = self.link.poll_command() {
            let id = command.request_id;
            let now = &*read.get_or_insert_with(|| game.beings());
            self.link.send_result(match game.act(&command, now) {
                Ok(Reply::Done(payload)) => result(id, Ok(payload)),
                Ok(Reply::Later) => continue,
                Ok(Reply::Read) => reading::answer(&command, now),
                Err(why) => result(id, Err(why)),
            });
        }
        for (id, done) in game.late() {
            self.link.send_result(result(id, done));
        }
        for event in game.news(read.as_deref().unwrap_or(&self.before)) {
            self.link.emit_event(event);
        }
        let arrived: Vec<_> = std::iter::from_fn(|| self.link.poll_coop_poses()).collect();
        if let Some(frame) = game.poses(arrived) {
            self.link.send_coop_poses(frame);
        }
        let Some(now) = read.filter(|_| !resting) else {
            return;
        };
        // Entrar numa partida não é "apareceu todo mundo", nem sair é "sumiu todo mundo".
        if !self.before.is_empty() && !now.is_empty() {
            for event in reading::events(&self.before, &now) {
                self.link.emit_event(event);
            }
        }
        self.before.clone_from(&now);
        match self.tracker.diff(now, self.link.take_resync()) {
            Some(mut snapshot) => {
                snapshot.captured_us = captured_us;
                self.link.send_snapshot(snapshot);
            }
            None => self.link.state_unchanged(captured_us),
        }
    }
}

// ------------------------------------------------------------------ o que os pedidos têm em comum

pub fn wrong(why: impl Into<String>) -> Fault {
    (ResultCode::InvalidArgument, why.into())
}

pub fn unavailable(why: impl Into<String>) -> Fault {
    (ResultCode::Unavailable, why.into())
}

pub fn missing(why: impl Into<String>) -> Fault {
    (ResultCode::NotFound, why.into())
}

/// A posição de um pedido, que precisa existir e ser um lugar de verdade.
pub fn point(v: Option<&Vec3>) -> Result<[f32; 3], Fault> {
    let v = v.ok_or_else(|| wrong("falta a posição"))?;
    let all = [v.x, v.y, v.z].map(|v| v as f32);
    let good = all.iter().all(|v| v.is_finite());
    good.then_some(all).ok_or_else(|| wrong("posição inválida"))
}

/// A entidade de um pedido. Sem dizer qual, é quem joga.
pub fn entity<'a>(now: &'a [EntityState], id: &str) -> Result<&'a EntityState, Fault> {
    let is = |e: &&EntityState| match id {
        "" => e.tags.iter().any(|t| t == "local"),
        id => e.r#ref.as_ref().is_some_and(|r| r.id == id),
    };
    now.iter().find(is).ok_or_else(|| match id {
        "" => (
            ResultCode::Unavailable,
            "entre na sua partida primeiro: o jogo está no menu ou carregando".into(),
        ),
        _ => missing("essa entidade não está por perto"),
    })
}

/// Os números de um pedido de mudança, todos conferidos antes de mudar o primeiro. `known` diz se o nome é um dos que mudam.
pub fn numbers(
    ask: &SetEntityParametersRequest,
    known: impl Fn(&str) -> bool,
) -> Result<Vec<(&str, f64)>, Fault> {
    let mut all = Vec::with_capacity(ask.parameters.len());
    for (name, value) in &ask.parameters {
        if !known(name) {
            return Err(wrong(format!("{name}: este jogo não muda isso")));
        }
        let number = match value.kind {
            Some(Kind::IntValue(v)) => v as f64,
            Some(Kind::DoubleValue(v)) if v.is_finite() => v,
            _ => return Err(wrong(format!("{name}: precisa ser um número"))),
        };
        all.push((name.as_str(), number));
    }
    all.sort_by_key(|(name, _)| *name);
    Ok(all)
}

pub fn int(v: impl Into<i64>) -> Value {
    Value {
        kind: Some(Kind::IntValue(v.into())),
    }
}

pub fn yes(v: bool) -> Value {
    Value {
        kind: Some(Kind::BoolValue(v)),
    }
}

pub fn texts(all: &[&str]) -> Value {
    Value {
        kind: Some(Kind::ListValue(ValueList {
            values: all.iter().map(|t| string_value(t)).collect(),
        })),
    }
}

/// Uma capacidade, com o que há para dizer dela.
pub fn capability(name: &str, params: &[(&str, Value)]) -> Capability {
    Capability {
        name: name.into(),
        version: 1,
        params: params
            .iter()
            .map(|(k, v)| ((*k).into(), v.clone()))
            .collect(),
    }
}

/// Onde a pessoa está, e o aviso de quando muda (`location.changed`).
#[derive(Default)]
pub struct Whereabouts {
    here: Option<String>,
}

impl Whereabouts {
    /// O primeiro lugar depois de entrar na partida não é uma mudança.
    pub fn at(&mut self, who: Option<&EntityRef>, id: &str, name: &str) -> Option<Event> {
        if id.is_empty() || self.here.as_deref() == Some(id) {
            return None;
        }
        let previous = self.here.replace(id.into())?;
        let data = [("location", id), ("name", name), ("previous", &previous)];
        Some(Event {
            r#type: "location.changed".into(),
            source: who.cloned(),
            data: data
                .iter()
                .map(|(k, v)| ((*k).into(), string_value(v)))
                .collect(),
            ..Event::default()
        })
    }

    pub fn leave(&mut self) {
        self.here = None;
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn someone(id: &str, tags: &[&str]) -> EntityState {
        EntityState {
            r#ref: Some(EntityRef {
                id: id.into(),
                ..EntityRef::default()
            }),
            tags: tags.iter().map(|t| (*t).into()).collect(),
            ..EntityState::default()
        }
    }

    #[test]
    fn no_id_means_who_plays() {
        let all = [someone("a", &["npc"]), someone("b", &["player", "local"])];
        assert_eq!(entity(&all, "").unwrap(), &all[1]);
        assert_eq!(entity(&all, "a").unwrap(), &all[0]);
        assert_eq!(entity(&all, "c").unwrap_err().0, ResultCode::NotFound);
        assert_eq!(
            entity(&all[..1], "").unwrap_err().0,
            ResultCode::Unavailable
        );
    }

    #[test]
    fn one_bad_number_refuses_all() {
        let ask = |all: &[(&str, Value)]| SetEntityParametersRequest {
            parameters: all.iter().map(|(k, v)| ((*k).into(), v.clone())).collect(),
            ..SetEntityParametersRequest::default()
        };
        let known = |n: &str| matches!(n, "health" | "money");
        let both = ask(&[("money", int(5)), ("health", int(7))]);
        assert_eq!(
            numbers(&both, known).unwrap(),
            [("health", 7.0), ("money", 5.0)]
        );
        for bad in [
            ("speed", int(1)),
            ("money", string_value("5")),
            ("money", yes(true)),
        ] {
            let ask = ask(&[("health", int(7)), bad]);
            assert_eq!(
                numbers(&ask, known).unwrap_err().0,
                ResultCode::InvalidArgument
            );
        }
    }

    #[test]
    fn places_must_be_real() {
        let v = |x| Vec3 { x, y: 2.0, z: 3.0 };
        assert_eq!(point(Some(&v(1.0))).unwrap(), [1.0, 2.0, 3.0]);
        assert!(point(Some(&v(f64::NAN))).is_err() && point(Some(&v(1e300))).is_err());
        assert!(point(None).is_err());
    }

    #[test]
    fn the_first_place_is_not_a_change() {
        let mut place = Whereabouts::default();
        assert!(place.at(None, "", "").is_none());
        assert!(place.at(None, "1", "Vila").is_none());
        assert!(place.at(None, "1", "Vila").is_none());
        let event = place.at(None, "2", "Lago").unwrap();
        assert_eq!(event.data["previous"], string_value("1"));
        assert_eq!(event.data["name"], string_value("Lago"));
        place.leave();
        assert!(place.at(None, "1", "Vila").is_none());
    }
}
