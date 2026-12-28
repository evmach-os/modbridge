//! O que todo jogo faz com o que leu: mandar só o que mudou ([`Tracker`]), contar o que aconteceu ([`events`]) e responder as
//! perguntas ([`answer`]).

use std::collections::{BTreeMap, HashMap, HashSet};

use crate::link::plain_result;
use crate::v1::{
    Command, CommandResult, EntityState, Event, GetPlayersResponse, ListNpcsRequest,
    ListNpcsResponse, ResultCode, TickSnapshot, Value, ValueMap, command::Op,
    command_result::Payload, event, value::Kind,
};

const POSITION_EPSILON_M: f64 = 0.01;
const ANGLE_EPSILON_DEG: f32 = 0.2;
const HEALTH_EPSILON: f64 = 0.01;

fn distance(a: [f64; 3], b: [f64; 3]) -> f64 {
    a.iter()
        .zip(b)
        .map(|(x, y)| (x - y).powi(2))
        .sum::<f64>()
        .sqrt()
}

/// Mudou o bastante para valer um envio?
fn changed(a: &EntityState, b: &EntityState) -> bool {
    let moved = match (&a.position, &b.position) {
        (Some(p), Some(q)) => distance([p.x, p.y, p.z], [q.x, q.y, q.z]) > POSITION_EPSILON_M,
        (p, q) => p.is_some() != q.is_some(),
    };
    let turned = match (&a.rotation, &b.rotation) {
        (Some(p), Some(q)) => [(p.yaw, q.yaw), (p.pitch, q.pitch), (p.roll, q.roll)]
            .iter()
            .any(|(x, y)| ((x - y + 540.0).rem_euclid(360.0) - 180.0).abs() > ANGLE_EPSILON_DEG),
        (p, q) => p.is_some() != q.is_some(),
    };
    let others = |s: &EntityState| s.extra.iter().filter(|(k, _)| *k != "camera").count();
    moved
        || turned
        || (a.health - b.health).abs() > HEALTH_EPSILON
        || (a.max_health - b.max_health).abs() > HEALTH_EPSILON
        || a.alive != b.alive
        || a.r#type != b.r#type
        || a.parameters != b.parameters
        || others(a) != others(b)
        || a.extra
            .iter()
            .any(|(k, v)| k != "camera" && b.extra.get(k) != Some(v))
}

/// O último estado enviado.
#[derive(Default)]
pub struct Tracker {
    sent: BTreeMap<String, EntityState>,
}

impl Tracker {
    /// Snapshot com o que mudou; `None` se nada mudou. `full` manda tudo.
    pub fn diff(&mut self, now: Vec<EntityState>, full: bool) -> Option<TickSnapshot> {
        let mut snapshot = TickSnapshot {
            full,
            ..TickSnapshot::default()
        };
        let mut present = HashSet::new();
        for e in now {
            let Some(id) = e.r#ref.as_ref().map(|r| r.id.clone()) else {
                continue;
            };
            if full || self.sent.get(&id).is_none_or(|old| changed(old, &e)) {
                self.sent.insert(id.clone(), e.clone());
                snapshot.entities.push(e);
            }
            present.insert(id);
        }
        self.sent.retain(|id, _| {
            let keep = present.contains(id);
            if !keep && !full {
                snapshot.removed.push(id.clone());
            }
            keep
        });
        (full || !snapshot.entities.is_empty() || !snapshot.removed.is_empty()).then_some(snapshot)
    }
}

fn has_tag(e: &EntityState, tag: &str) -> bool {
    e.tags.iter().any(|t| t == tag)
}

fn matches(e: &EntityState, r: &ListNpcsRequest) -> bool {
    let near = match (&r.near, &e.position) {
        (Some(c), Some(p)) if r.radius_m > 0.0 => {
            distance([c.x, c.y, c.z], [p.x, p.y, p.z]) <= r.radius_m
        }
        _ => true,
    };
    near && (r.r#type.is_empty() || r.r#type == e.r#type)
}

/// Responde um comando com a última leitura.
pub fn answer(command: &Command, now: &[EntityState]) -> CommandResult {
    let ok = |payload| CommandResult {
        payload: Some(payload),
        ..plain_result(command.request_id, ResultCode::Ok, "")
    };
    let npcs = || now.iter().filter(|e| has_tag(e, "npc"));
    match &command.op {
        Some(Op::GetPlayers(_)) => ok(Payload::Players(GetPlayersResponse {
            players: now
                .iter()
                .filter(|e| has_tag(e, "player"))
                .cloned()
                .collect(),
        })),
        Some(Op::ListNpcs(r)) => {
            let limit = if r.limit == 0 {
                usize::MAX
            } else {
                r.limit as usize
            };
            ok(Payload::Npcs(ListNpcsResponse {
                npcs: npcs()
                    .filter(|e| matches(e, r))
                    .take(limit)
                    .cloned()
                    .collect(),
            }))
        }
        Some(Op::GetNpc(r)) => {
            match npcs().find(|e| e.r#ref.as_ref().is_some_and(|x| x.id == r.npc_id)) {
                Some(e) => ok(Payload::Entity(e.clone())),
                None => plain_result(
                    command.request_id,
                    ResultCode::NotFound,
                    "esse NPC não está por perto",
                ),
            }
        }
        _ => plain_result(
            command.request_id,
            ResultCode::Unsupported,
            "este jogo não faz isso",
        ),
    }
}

fn value(kind: Kind) -> Value {
    Value { kind: Some(kind) }
}

/// O que aconteceu entre duas leituras. Quem causou não aparece: a leitura só mostra o resultado.
pub fn events(before: &[EntityState], now: &[EntityState]) -> Vec<Event> {
    let id = |e: &EntityState| e.r#ref.as_ref().map(|r| r.id.clone());
    let old: HashMap<_, _> = before.iter().map(|e| (id(e), e)).collect();
    let new: HashSet<_> = now.iter().map(id).collect();
    let told = |kind: &str, e: &EntityState, data: Vec<(&str, Value)>| Event {
        r#type: kind.into(),
        source: e.r#ref.clone(),
        data: data.into_iter().map(|(k, v)| (k.into(), v)).collect(),
        ..Event::default()
    };
    let kind = |e: &EntityState| ("type", value(Kind::StringValue(e.r#type.clone())));
    let mut all = Vec::new();
    for e in now {
        let Some(was) = old.get(&id(e)) else {
            all.push(Event {
                payload: Some(event::Payload::Entity(e.clone())),
                ..told("entity.spawned", e, vec![])
            });
            continue;
        };
        let lost = was.health - e.health;
        if lost > HEALTH_EPSILON && was.alive {
            let amount = value(Kind::DoubleValue(lost));
            all.push(told("entity.damaged", e, vec![("amount", amount), kind(e)]));
        }
        if was.alive && !e.alive {
            all.push(told("entity.died", e, vec![kind(e)]));
        }
        let changed: HashMap<_, _> = e
            .parameters
            .iter()
            .filter(|(k, v)| was.parameters.get(*k) != Some(v))
            .map(|(k, v)| (k.clone(), v.clone()))
            .collect();
        if !changed.is_empty() {
            let changed = value(Kind::MapValue(ValueMap { fields: changed }));
            all.push(told(
                "entity.parameters_changed",
                e,
                vec![("changed", changed)],
            ));
        }
    }
    for e in before.iter().filter(|e| !new.contains(&id(e))) {
        all.push(told("entity.removed", e, vec![]));
    }
    all
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::v1::EntityRef;

    fn entity(id: &str, health: f64) -> EntityState {
        EntityState {
            r#ref: Some(EntityRef {
                id: id.into(),
                ..EntityRef::default()
            }),
            health,
            alive: health > 0.0,
            ..EntityState::default()
        }
    }

    #[test]
    fn what_happened_between_two_readings() {
        let before = [entity("a", 10.0), entity("b", 5.0), entity("c", 0.0)];
        let mut calm = entity("c", 0.0);
        calm.parameters
            .insert("souls".into(), value(Kind::IntValue(3)));
        let now = [entity("a", 0.0), calm, entity("d", 1.0)];
        let names: Vec<_> = events(&before, &now)
            .into_iter()
            .map(|e| {
                let who = e.source.unwrap().id;
                format!("{} {who}", e.r#type)
            })
            .collect();
        assert_eq!(
            names,
            [
                "entity.damaged a",
                "entity.died a",
                "entity.parameters_changed c",
                "entity.spawned d",
                "entity.removed b"
            ]
        );
        assert!(events(&now, &now).is_empty());
    }
}
