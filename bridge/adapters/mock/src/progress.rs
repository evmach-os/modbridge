//! Protocolo 1.15: um save simulado com porta, atalho, alavanca e chefe, para testar o progresso do co-op sem jogo (CONTRACTS
//! §26.8). `/mb progress <chave> [estado]` é o jogador fazendo a coisa no mundo dele; `/mb progress load` volta ao save do começo.

use std::collections::{HashMap, HashSet};

use mb_proto::data;
use mb_proto::v1::coop_request::Action;
use mb_proto::v1::{
    CommandResult, CoopProgressApply, CoopRequest, ResultCode, Value, ValueList, ValueMap, value,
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
        Value {
            kind: Some(value::Kind::ListValue(ValueList {
                values: values.collect(),
            })),
        }
    }

    fn apply(&mut self, r: &CoopProgressApply) -> HashMap<String, Value> {
        let mut applied = Vec::new();
        let mut refused = HashSet::new();
        for asked in &r.marks {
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
            Some(Action::ProgressApply(a)) => reply(self.progress.apply(&a)),
            Some(Action::Reset(_)) => {
                self.progress.watching = false;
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
            self.progress.states.clear();
            return Ok(("save antigo".into(), HashMap::new()));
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
    use mb_proto::v1::{ChatRequest, Command, CoopProgressMark, CoopProgressWatch, CoopReset};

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
            Some(4)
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
            old: false,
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

        coop(&mut w, Action::Reset(CoopReset {}));
        play(&mut w, "load");
        assert_eq!(play(&mut w, "mock:boss:giant"), 0, "a sala acabou");
    }
}
