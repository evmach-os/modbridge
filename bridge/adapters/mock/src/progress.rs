//! Protocolo 1.15: um save simulado com porta, atalho, alavanca e chefe, para testar o progresso do co-op sem jogo (CONTRACTS
//! §26.8). `/mb progress <chave> [estado]` é o jogador fazendo a coisa no mundo dele; `/mb progress load` volta ao save do começo.
//!
//! Tem também uma campanha de mentira pelas seis formas: a história (`mock:story`, etapa), o gigante (`mock:choice:giant`, escolha: `spare`
//! ou `kill`), o karma (`mock:karma`, valor: quanto somar) e o grupo (`mock:party`, `ana=dead`). E uma
//! cena que pede todos prontos (`mock:scene:crypt`); `/mb progress away` e `/mb progress there` dizem se o lugar dela
//! carregou aqui, e `/mb progress reach`, que o jogador chegou a ela.

use std::collections::{HashMap, HashSet};

use mb_proto::data;
use mb_proto::v1::coop_request::Action;
use mb_proto::v1::{
    CommandResult, CoopProgressApply, CoopProgressMark, CoopProgressMember, CoopRequest,
    ResultCode, Value, ValueList, ValueMap, value,
};

use crate::commands::{fail, ok_reply};
use crate::world::{MockWorld, PLAYER_ID};

struct Mark {
    key: &'static str,
    kind: &'static str,
    name: &'static str,
    max: u32,
}

const MARKS: [Mark; 4] = [
    mark("mock:door:cellar", "world", "Porta do porão", 1),
    mark("mock:shortcut:tower", "world", "Atalho da torre", 1),
    mark("mock:lever:bridge", "world", "Alavanca da ponte", 2),
    mark("mock:boss:giant", "milestone", "Gigante da ponte", 1),
];

const fn mark(key: &'static str, kind: &'static str, name: &'static str, max: u32) -> Mark {
    Mark {
        key,
        kind,
        name,
        max,
    }
}

#[derive(Debug, Default)]
pub(crate) struct Progress {
    watching: bool,
    /// O último convite mandado: aqui, quem convida é também quem aceita.
    invite: Option<String>,
    states: HashMap<&'static str, u32>,
    choice: String,
    karma: i64,
    ana: String,
    scene: bool,
    /// O jogador chegou à cena, e ela espera a sala.
    held: bool,
    /// O lugar da cena ainda não carregou.
    away: bool,
    /// As somas que já entraram.
    once: HashSet<String>,
}

const STORY: &str = "mock:story";
const STORY_LAST: u32 = 3;
const CHOICE: &str = "mock:choice:giant";
const PATHS: [(&str, &str); 2] = [("spare", "Poupar o gigante"), ("kill", "Matar o gigante")];
const KARMA: &str = "mock:karma";
const KARMA_MOST: i64 = 100;
const PARTY: &str = "mock:party";
const SCENE: &str = "mock:scene:crypt";

fn list_of(values: Vec<Value>) -> Value {
    Value {
        kind: Some(value::Kind::ListValue(ValueList { values })),
    }
}

fn map_of(fields: HashMap<String, Value>) -> Value {
    Value {
        kind: Some(value::Kind::MapValue(ValueMap { fields })),
    }
}

impl Progress {
    fn state(&self, key: &str) -> u32 {
        self.states.get(key).copied().unwrap_or(0)
    }

    /// Nunca baixa. Verdadeiro = mudou.
    fn raise(&mut self, mark: &Mark, state: u32) -> bool {
        let new = state.min(mark.max);
        let changed = new > self.state(mark.key);
        if changed {
            self.states.insert(mark.key, new);
        }
        changed
    }

    fn catalog(&self) -> Value {
        let values = MARKS.iter().map(|m| {
            let fields = data([
                ("key", Value::from(m.key)),
                ("kind", Value::from(m.kind)),
                ("name", Value::from(m.name)),
                ("state", Value::from(i64::from(self.state(m.key)))),
                ("max", Value::from(i64::from(m.max))),
            ]);
            Value {
                kind: Some(value::Kind::MapValue(ValueMap { fields })),
            }
        });
        let shaped = [STORY, CHOICE, KARMA, PARTY, SCENE]
            .map(|key| map_of(self.line(key).unwrap_or_default()));
        Value {
            kind: Some(value::Kind::ListValue(ValueList {
                values: values.chain(shaped).collect(),
            })),
        }
    }

    /// Uma linha das formas novas, como está agora.
    fn line(&self, key: &str) -> Option<HashMap<String, Value>> {
        let base = |kind: &str, shape: &str, topic: &str, name: &str| {
            data([
                ("key", Value::from(key)),
                ("kind", Value::from(kind)),
                ("shape", Value::from(shape)),
                ("topic", Value::from(topic)),
                ("name", Value::from(name)),
            ])
        };
        let mut f = match key {
            STORY => base("milestone", "stage", "main", "A ponte"),
            CHOICE => base("choice", "choice", "main", "O destino do gigante"),
            KARMA => base("value", "value", "karma", "Karma"),
            PARTY => base("group", "group", "allies", "O grupo"),
            SCENE => base("milestone", "mark", "main", "A cripta"),
            _ => return None,
        };
        f.extend(match key {
            STORY => data([
                ("state", Value::from(i64::from(self.state(STORY)))),
                ("max", Value::from(i64::from(STORY_LAST))),
            ]),
            CHOICE => data([
                ("choice", Value::from(self.choice.as_str())),
                (
                    "paths",
                    list_of(
                        PATHS
                            .map(|(id, name)| map_of(data([("id", id), ("name", name)])))
                            .into(),
                    ),
                ),
                ("needs", Value::from(vec![format!("{STORY}=1")])),
            ]),
            KARMA => data([
                ("value", Value::from(self.karma)),
                ("low", Value::from(-KARMA_MOST)),
                ("high", Value::from(KARMA_MOST)),
            ]),
            SCENE => data([
                ("state", Value::from(i64::from(self.scene))),
                ("together", Value::from(true)),
                ("ready", Value::from(self.held)),
            ]),
            _ => {
                let state = if self.ana.is_empty() { "in" } else { &self.ana };
                let ana = data([("id", "ana"), ("name", "Ana"), ("state", state)]);
                data([("members", list_of(vec![map_of(ana)]))])
            }
        });
        Some(f)
    }

    /// Falso = o pedido não faz sentido nesta linha.
    fn write(&mut self, m: &CoopProgressMark) -> bool {
        match m.key.as_str() {
            STORY if m.state <= STORY_LAST => {
                let now = self.state(STORY).max(m.state);
                self.states.insert(STORY, now);
            }
            CHOICE if PATHS.iter().any(|(id, _)| *id == m.choice) => {
                if !self.choice.is_empty() && self.choice != m.choice {
                    return false;
                }
                self.choice.clone_from(&m.choice);
            }
            KARMA if m.delta != 0 && !m.once.is_empty() => {
                if self.once.insert(m.once.clone()) {
                    self.karma = (self.karma + m.delta).clamp(-KARMA_MOST, KARMA_MOST);
                }
            }
            PARTY if m.members.len() == 1 && m.members[0].id == "ana" => {
                self.ana.clone_from(&m.members[0].state);
            }
            SCENE => self.scene = true,
            _ => return false,
        }
        true
    }

    /// O jogador fez isto agora. `None` = nada mudou, ou não existe.
    fn did(&mut self, key: &str, what: &str) -> Option<HashMap<String, Value>> {
        let before = self.line(key)?;
        let mut asked = CoopProgressMark {
            key: key.into(),
            state: what.parse().unwrap_or(1),
            choice: what.into(),
            ..Default::default()
        };
        let mut delta = 0;
        match key {
            KARMA => {
                let old = self.karma;
                let by: i64 = what.parse().ok()?;
                self.karma = (old + by).clamp(-KARMA_MOST, KARMA_MOST);
                delta = self.karma - old;
            }
            PARTY => {
                let (id, state) = what.split_once('=')?;
                asked.members.push(CoopProgressMember {
                    id: id.into(),
                    state: state.into(),
                    ..Default::default()
                });
                self.write(&asked);
            }
            _ => {
                self.write(&asked);
            }
        }
        let mut now = self.line(key)?;
        if now == before {
            return None;
        }
        now.remove("ready"); // num aviso, é o de quem chegou a uma cena
        if delta != 0 {
            now.insert("delta".into(), Value::from(delta));
        }
        Some(now)
    }

    fn apply(&mut self, r: &CoopProgressApply) -> HashMap<String, Value> {
        let mut applied = Vec::new();
        let mut refused = HashSet::new();
        for asked in &r.marks {
            if asked.key == SCENE && self.away {
                continue; // ainda não: a sala pede de novo
            }
            if self.line(&asked.key).is_some() {
                if self.write(asked) {
                    applied.push(asked.key.clone());
                } else {
                    refused.insert(asked.key.clone());
                }
                continue;
            }
            match MARKS.iter().find(|m| m.key == asked.key) {
                Some(m) if asked.state <= m.max => {
                    self.raise(m, asked.state);
                    applied.push(asked.key.clone());
                }
                _ => {
                    refused.insert(asked.key.clone());
                }
            }
        }
        data([
            ("applied", applied),
            ("refused", refused.into_iter().collect::<Vec<_>>()),
        ])
    }
}

impl MockWorld {
    /// O jogo simulado divide só o progresso; o resto do co-op ele aceita sem fazer nada, ou recusa.
    pub(crate) fn cmd_coop(&mut self, r: CoopRequest) -> Result<CommandResult, CommandResult> {
        let reply = |d| Ok(ok_reply("co-op", d, None));
        match r.action {
            Some(Action::ProgressWatch(w)) => {
                self.progress.watching = w.enabled;
                reply(HashMap::from([("marks".into(), self.progress.catalog())]))
            }
            Some(Action::ProgressApply(a)) => {
                let done = self.progress.apply(&a);
                if self.progress.scene && std::mem::take(&mut self.progress.held) {
                    // A cena que esperava começou: é novidade daqui.
                    let told = self.progress.line(SCENE).unwrap_or_default();
                    let told = told.into_iter().filter(|(k, _)| k != "ready").collect();
                    self.push_event("coop.progress", Some(PLAYER_ID), None, told, None);
                }
                reply(done)
            }
            Some(Action::Reset(_)) => {
                self.progress.watching = false;
                // Sem sala, não há quem esperar.
                self.progress.scene |= std::mem::take(&mut self.progress.held);
                reply(HashMap::new())
            }
            Some(Action::Invite(i)) if i.send.is_empty() => {
                let arrived = self.progress.invite.take().map(Value::from);
                reply(arrived.map(|v| ("invite".into(), v)).into_iter().collect())
            }
            Some(Action::Invite(i)) => {
                self.progress.invite = Some(i.send);
                reply(HashMap::new())
            }
            // O jogo simulado não desenha o menu.
            Some(Action::Menu(_)) => reply(HashMap::new()),
            Some(Action::Stream(_) | Action::Share(_) | Action::Unshare(_)) => {
                reply(HashMap::new())
            }
            _ => Err(fail(
                ResultCode::Unsupported,
                "o jogo simulado só divide o progresso",
            )),
        }
    }

    /// `/mb progress ...` (sem o `progress`).
    pub(crate) fn progress_command(
        &mut self,
        args: &str,
    ) -> Result<(String, HashMap<String, Value>), CommandResult> {
        let mut words = args.split_whitespace();
        let key = words.next().unwrap_or_default();
        if key == "load" {
            let watching = self.progress.watching;
            self.progress = Progress {
                watching,
                ..Progress::default()
            };
            return Ok(("save antigo".into(), HashMap::new()));
        }
        if matches!(key, "away" | "there") {
            self.progress.away = key == "away";
            return Ok((key.into(), HashMap::new()));
        }
        if key == "reach" && !self.progress.scene && !self.progress.held {
            self.progress.away = false;
            // Fora de uma sala ela começa na hora.
            self.progress.held = self.progress.watching;
            self.progress.scene = !self.progress.held;
            if self.progress.held {
                let told = data([("key", Value::from(SCENE)), ("ready", Value::from(true))]);
                self.push_event("coop.progress", Some(PLAYER_ID), None, told, None);
            }
            return Ok((key.into(), HashMap::new()));
        }
        if self.progress.line(key).is_some() {
            let what = words.next().unwrap_or("1").to_string();
            let told = self.progress.did(key, &what);
            if let Some(told) = told.filter(|_| self.progress.watching) {
                self.push_event("coop.progress", Some(PLAYER_ID), None, told, None);
            }
            let now = self.progress.line(key).unwrap_or_default();
            return Ok((key.into(), now));
        }
        let Some(m) = MARKS.iter().find(|m| m.key == key) else {
            let known: Vec<String> = MARKS
                .iter()
                .map(|m| format!("{}={}", m.key, self.progress.state(m.key)))
                .collect();
            return if key.is_empty() {
                Ok(("progresso".into(), data([("progress", known)])))
            } else {
                Err(fail(
                    ResultCode::InvalidArgument,
                    format!("/mb progress: `{key}` não existe ({})", known.join(", ")),
                ))
            };
        };
        let state = words.next().and_then(|w| w.parse().ok()).unwrap_or(1);
        if self.progress.raise(m, state) && self.progress.watching {
            self.push_event(
                "coop.progress",
                Some(PLAYER_ID),
                None,
                data([
                    ("key", Value::from(m.key)),
                    ("kind", Value::from(m.kind)),
                    ("name", Value::from(m.name)),
                    ("state", Value::from(i64::from(self.progress.state(m.key)))),
                ]),
                None,
            );
        }
        let now = i64::from(self.progress.state(m.key));
        Ok((m.name.into(), data([("state", now)])))
    }
}

#[cfg(test)]
mod tests {
    use mb_proto::v1::command::Op;
    use mb_proto::v1::command_result::Payload;
    use mb_proto::v1::{ChatRequest, Command, CoopProgressWatch, CoopReset};

    use super::*;

    fn run(w: &mut MockWorld, op: Op) -> CommandResult {
        w.apply(Command {
            request_id: 1,
            timeout_ms: 1000,
            op: Some(op),
        })
    }

    fn coop(w: &mut MockWorld, action: Action) -> HashMap<String, Value> {
        let op = Op::Coop(CoopRequest {
            session: String::new(),
            action: Some(action),
        });
        match run(w, op).payload {
            Some(Payload::Reply(r)) => r.data,
            other => panic!("{other:?}"),
        }
    }

    fn play(w: &mut MockWorld, what: &str) -> usize {
        let op = Op::Chat(ChatRequest {
            message: format!("/mb progress {what}"),
            ..Default::default()
        });
        assert_eq!(run(w, op).code, ResultCode::Ok as i32);
        let events = w.take_snapshot().map(|s| s.events).unwrap_or_default();
        events
            .iter()
            .filter(|e| e.r#type == "coop.progress")
            .count()
    }

    fn list(d: &HashMap<String, Value>, name: &str) -> Vec<String> {
        let values = d.get(name).and_then(Value::as_list).expect("lista");
        values
            .iter()
            .filter_map(|v| v.as_str().map(String::from))
            .collect()
    }

    #[test]
    fn only_what_happens_while_watched_is_told_and_nothing_goes_back() {
        let mut w = MockWorld::new(1, "mock-1");
        assert_eq!(play(&mut w, "mock:door:cellar"), 0, "a sala está fechada");
        let d = coop(
            &mut w,
            Action::ProgressWatch(CoopProgressWatch { enabled: true }),
        );
        assert_eq!(
            d.get("marks").and_then(Value::as_list).map(|l| l.len()),
            Some(9)
        );
        assert_eq!(play(&mut w, "mock:door:cellar"), 0, "já estava aberta");
        assert_eq!(play(&mut w, "mock:boss:giant"), 1);
        assert_eq!(play(&mut w, "mock:lever:bridge 2"), 1);
        assert_eq!(play(&mut w, "mock:lever:bridge 1"), 0, "nada volta");

        let marks = [
            ("mock:lever:bridge", 1),
            ("mock:shortcut:tower", 1),
            ("mock:nada", 1),
            ("mock:door:cellar", 9),
        ];
        let marks = marks.map(|(key, state)| CoopProgressMark {
            key: key.into(),
            state,
            ..Default::default()
        });
        let d = coop(
            &mut w,
            Action::ProgressApply(CoopProgressApply {
                marks: marks.into(),
            }),
        );
        assert_eq!(
            list(&d, "applied"),
            ["mock:lever:bridge", "mock:shortcut:tower"]
        );
        assert_eq!(list(&d, "refused").len(), 2);
        assert_eq!(w.progress.state("mock:lever:bridge"), 2);
        let events = w.take_snapshot().map(|s| s.events).unwrap_or_default();
        assert!(
            events.is_empty(),
            "o que veio de fora não volta: {events:?}"
        );

        // As formas novas: cada uma vira aviso quando muda jogando, e nada do que veio de fora volta.
        assert_eq!(play(&mut w, "mock:story 2"), 1);
        assert_eq!(play(&mut w, "mock:choice:giant spare"), 1);
        assert_eq!(play(&mut w, "mock:choice:giant kill"), 0, "não se troca");
        assert_eq!(play(&mut w, "mock:karma -5"), 1);
        assert_eq!(play(&mut w, "mock:party ana=dead"), 1);
        let add = CoopProgressMark {
            key: KARMA.into(),
            state: 1,
            delta: 7,
            once: "a:1".into(),
            ..Default::default()
        };
        for _ in 0..2 {
            let marks = vec![add.clone()];
            let d = coop(&mut w, Action::ProgressApply(CoopProgressApply { marks }));
            assert_eq!(list(&d, "applied"), [KARMA]);
        }
        assert_eq!(w.progress.karma, 2, "repetido, não soma de novo");

        coop(&mut w, Action::Reset(CoopReset {}));
        play(&mut w, "load");
        assert_eq!(play(&mut w, "mock:boss:giant"), 0, "a sala acabou");
    }
}
