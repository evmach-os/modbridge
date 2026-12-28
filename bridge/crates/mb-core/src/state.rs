//! Estado por sessão, montado a partir dos `TickSnapshot` (deltas).
//!
//! Cada link (lado) tem seu próprio estado: um snapshot completo (`full = true`) de um
//! lado substitui só o estado daquele lado. As consultas juntam os lados na ordem de
//! conexão (o primeiro lado que conhece a entidade vence).

use std::collections::{HashMap, HashSet};

use mb_proto::v1::{EntityState, TickSnapshot, WorldState};

use crate::link::LinkId;

/// Estado conhecido de um link.
#[derive(Debug, Clone, Default)]
pub struct LinkState {
    /// Entidades por ID.
    pub entities: HashMap<String, EntityState>,
    /// Último estado de mundo recebido.
    pub world: Option<WorldState>,
    /// `seq` do último snapshot.
    pub last_seq: u64,
    /// `game_time_ms` do último snapshot.
    pub game_time_ms: i64,
    /// Já recebeu um snapshot completo.
    pub synced: bool,
    /// Já pediu `ResyncRequest` e espera o snapshot completo.
    pub resync_requested: bool,
    /// Snapshots aplicados.
    pub snapshots: u64,
}

/// Resultado de [`StateStore::apply`].
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct ApplyOutcome {
    /// O bridge deve mandar `ResyncRequest` para este link.
    pub resync_needed: bool,
    /// Entidades inseridas/atualizadas.
    pub upserted: usize,
    /// Entidades removidas.
    pub removed: usize,
}

/// Estado de uma sessão (todos os links).
#[derive(Debug, Clone, Default)]
pub struct StateStore {
    links: Vec<(LinkId, LinkState)>,
}

impl StateStore {
    /// Estado vazio.
    pub fn new() -> Self {
        Self::default()
    }

    fn link_mut(&mut self, link_id: LinkId) -> &mut LinkState {
        let pos = match self.links.iter().position(|(id, _)| *id == link_id) {
            Some(pos) => pos,
            None => {
                self.links.push((link_id, LinkState::default()));
                self.links.len() - 1
            }
        };
        &mut self.links[pos].1
    }

    /// Junta um snapshot do link.
    ///
    /// - `full = true`: substitui o estado do link;
    /// - delta antes do primeiro completo, ou `seq` voltando para trás (shim
    ///   reiniciado sem mandar completo): pede resync (uma vez, até chegar o completo);
    /// - entidades vêm com estado completo; se um delta vier sem `goals`, os goals
    ///   anteriores são mantidos ("só preenchido quando mudou");
    /// - protocolo 1.2: `parameters` de um delta são juntados aos anteriores (os nomes
    ///   recebidos substituem; os ausentes continuam). Um snapshot completo substitui tudo
    ///   (ex.: troca de avatar, em que o conjunto de parâmetros muda).
    pub fn apply(&mut self, link_id: LinkId, snap: &TickSnapshot) -> ApplyOutcome {
        let ls = self.link_mut(link_id);
        let mut out = ApplyOutcome::default();

        if snap.full {
            ls.entities.clear();
            ls.world = None;
            ls.synced = true;
            ls.resync_requested = false;
        } else {
            let went_back =
                ls.synced && snap.seq != 0 && ls.last_seq != 0 && snap.seq <= ls.last_seq;
            if went_back {
                ls.synced = false;
            }
            if !ls.synced && !ls.resync_requested {
                out.resync_needed = true;
                ls.resync_requested = true;
            }
        }

        for e in &snap.entities {
            let id = match e.r#ref.as_ref() {
                Some(r) if !r.id.is_empty() => r.id.clone(),
                _ => continue,
            };
            let mut incoming = e.clone();
            if !snap.full {
                if let Some(prev) = ls.entities.get(&id) {
                    if incoming.goals.is_empty() {
                        incoming.goals = prev.goals.clone();
                    }
                    if !prev.parameters.is_empty() {
                        let mut merged = prev.parameters.clone();
                        merged.extend(std::mem::take(&mut incoming.parameters));
                        incoming.parameters = merged;
                    }
                }
            }
            ls.entities.insert(id, incoming);
            out.upserted += 1;
        }
        for id in &snap.removed {
            if ls.entities.remove(id).is_some() {
                out.removed += 1;
            }
        }
        if let Some(w) = &snap.world {
            ls.world = Some(w.clone());
        }
        ls.last_seq = snap.seq;
        ls.game_time_ms = snap.game_time_ms;
        ls.snapshots += 1;
        out
    }

    /// Esquece o estado de um link (quando ele cai).
    pub fn remove_link(&mut self, link_id: LinkId) {
        self.links.retain(|(id, _)| *id != link_id);
    }

    /// Estado de um link.
    pub fn link(&self, link_id: LinkId) -> Option<&LinkState> {
        self.links
            .iter()
            .find(|(id, _)| *id == link_id)
            .map(|(_, ls)| ls)
    }

    /// Entidade por ID (primeiro lado que a conhece).
    pub fn entity(&self, id: &str) -> Option<&EntityState> {
        self.links.iter().find_map(|(_, ls)| ls.entities.get(id))
    }

    /// Todas as entidades conhecidas, sem repetição, ordenadas por ID.
    pub fn entities(&self) -> Vec<EntityState> {
        let mut seen: HashSet<&str> = HashSet::new();
        let mut out: Vec<EntityState> = Vec::new();
        for (_, ls) in &self.links {
            for (id, e) in &ls.entities {
                if seen.insert(id.as_str()) {
                    out.push(e.clone());
                }
            }
        }
        out.sort_by(|a, b| entity_id(a).cmp(entity_id(b)));
        out
    }

    /// Quantidade de entidades distintas.
    pub fn entity_count(&self) -> usize {
        let mut seen: HashSet<&str> = HashSet::new();
        for (_, ls) in &self.links {
            for id in ls.entities.keys() {
                seen.insert(id.as_str());
            }
        }
        seen.len()
    }

    /// Último estado de mundo (primeiro lado que o conhece).
    pub fn world(&self) -> Option<&WorldState> {
        self.links.iter().find_map(|(_, ls)| ls.world.as_ref())
    }

    /// Maior `game_time_ms` visto entre os lados.
    pub fn game_time_ms(&self) -> i64 {
        self.links
            .iter()
            .map(|(_, ls)| ls.game_time_ms)
            .max()
            .unwrap_or(0)
    }
}

fn entity_id(e: &EntityState) -> &str {
    e.r#ref.as_ref().map(|r| r.id.as_str()).unwrap_or("")
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_proto::v1::{AiGoal, EntityRef};

    fn ent(id: &str, x: f64) -> EntityState {
        EntityState {
            r#ref: Some(EntityRef::new("g", "g-1", id)),
            position: Some(mb_proto::v1::Vec3::new(x, 0.0, 0.0)),
            ..Default::default()
        }
    }

    fn snap(seq: u64, full: bool, entities: Vec<EntityState>, removed: Vec<&str>) -> TickSnapshot {
        TickSnapshot {
            seq,
            game_time_ms: seq as i64 * 50,
            full,
            entities,
            removed: removed.into_iter().map(String::from).collect(),
            world: None,
            events: Vec::new(),
            side: 0,
            ..Default::default()
        }
    }

    #[test]
    fn full_then_deltas_merge() {
        let mut st = StateStore::new();
        let out = st.apply(
            1,
            &snap(1, true, vec![ent("a", 1.0), ent("b", 2.0)], vec![]),
        );
        assert!(!out.resync_needed);
        assert_eq!(st.entity_count(), 2);

        let out = st.apply(
            1,
            &snap(2, false, vec![ent("a", 5.0), ent("c", 3.0)], vec!["b"]),
        );
        assert_eq!(out.upserted, 2);
        assert_eq!(out.removed, 1);
        let ids: Vec<String> = st
            .entities()
            .iter()
            .map(|e| entity_id(e).to_string())
            .collect();
        assert_eq!(ids, vec!["a", "c"]);
        assert_eq!(
            st.entity("a")
                .and_then(|e| e.position.as_ref())
                .map(|p| p.x),
            Some(5.0)
        );
        assert_eq!(st.game_time_ms(), 100);
    }

    #[test]
    fn full_resync_replaces_only_that_link() {
        let mut st = StateStore::new();
        st.apply(1, &snap(1, true, vec![ent("a", 1.0)], vec![]));
        st.apply(2, &snap(1, true, vec![ent("z", 1.0)], vec![]));
        st.apply(1, &snap(2, true, vec![ent("b", 1.0)], vec![]));
        assert!(st.entity("a").is_none(), "completo substitui o lado 1");
        assert!(st.entity("b").is_some());
        assert!(st.entity("z").is_some(), "o lado 2 continua");
        st.remove_link(2);
        assert!(st.entity("z").is_none());
    }

    #[test]
    fn delta_before_full_requests_resync_once() {
        let mut st = StateStore::new();
        assert!(
            st.apply(1, &snap(5, false, vec![ent("a", 1.0)], vec![]))
                .resync_needed
        );
        assert!(
            !st.apply(1, &snap(6, false, vec![], vec![])).resync_needed,
            "só pede uma vez"
        );
        assert!(!st.apply(1, &snap(7, true, vec![], vec![])).resync_needed);
        assert!(!st.apply(1, &snap(8, false, vec![], vec![])).resync_needed);
        assert!(
            !st.apply(1, &snap(20, false, vec![], vec![])).resync_needed,
            "lacuna de seq é normal"
        );
        assert!(
            st.apply(1, &snap(3, false, vec![], vec![])).resync_needed,
            "seq voltou"
        );
    }

    #[test]
    fn delta_without_goals_keeps_previous_goals() {
        let mut st = StateStore::new();
        let mut with_goals = ent("npc", 0.0);
        with_goals.goals.push(AiGoal {
            name: "wander".into(),
            priority: 5,
            running: true,
            extra: Default::default(),
        });
        st.apply(1, &snap(1, true, vec![with_goals], vec![]));
        st.apply(1, &snap(2, false, vec![ent("npc", 1.0)], vec![]));
        assert_eq!(st.entity("npc").map(|e| e.goals.len()), Some(1));
    }

    #[test]
    fn delta_parameters_merge_and_full_replaces() {
        use mb_proto::v1::Value;
        let mut st = StateStore::new();
        let mut first = ent("p", 0.0);
        first.parameters.insert("Emote".into(), Value::int(0));
        first.parameters.insert("Wave".into(), Value::bool(false));
        st.apply(1, &snap(1, true, vec![first], vec![]));

        let mut delta = ent("p", 1.0);
        delta.parameters.insert("Emote".into(), Value::int(3));
        st.apply(1, &snap(2, false, vec![delta], vec![]));
        let p = st.entity("p").expect("entidade");
        assert_eq!(
            p.parameters.get("Emote").and_then(Value::as_i64),
            Some(3),
            "nome recebido substitui"
        );
        assert_eq!(
            p.parameters.get("Wave").and_then(Value::as_bool),
            Some(false),
            "ausente continua"
        );
        assert_eq!(
            p.position.as_ref().map(|v| v.x),
            Some(1.0),
            "os outros campos vêm completos"
        );

        let mut full = ent("p", 2.0);
        full.parameters.insert("Color".into(), Value::double(0.5));
        st.apply(1, &snap(3, true, vec![full], vec![]));
        let p = st.entity("p").expect("entidade");
        assert_eq!(
            p.parameters.len(),
            1,
            "snapshot completo substitui os parâmetros"
        );
        assert!(p.parameters.contains_key("Color"));
    }

    #[test]
    fn world_is_kept_until_replaced() {
        let mut st = StateStore::new();
        let mut s = snap(1, true, vec![], vec![]);
        s.world = Some(WorldState {
            weather: "rain".into(),
            ..Default::default()
        });
        st.apply(1, &s);
        st.apply(1, &snap(2, false, vec![], vec![]));
        assert_eq!(st.world().map(|w| w.weather.as_str()), Some("rain"));
    }
}
