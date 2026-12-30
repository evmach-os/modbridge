//! Barramento de eventos (tokio `broadcast`) e filtros do `Events.Subscribe`.
//!
//! Regras de filtro (`SubscribeRequest`):
//! - `session`: vazio = todas as sessões;
//! - `types`: vazio = todos; aceita curinga de prefixo (`entity.*`) e `*`;
//! - `entity_ids`: vazio = todas; casa com `source.id`, `target.id`, o `ref.id` da
//!   entidade do payload ou o observador do payload de percepção;
//! - `include_entity_updates`: só então os eventos `entity.updated` (um por entidade
//!   alterada no tick) são entregues — mesmo que `types` não os cite.
//!
//! Os eventos de sessão ([`BRIDGE_EVENT_TYPES`]) são gerados pelo próprio bridge e não
//! exigem capacidade nenhuma da sessão. Os demais são cobertos por uma capacidade
//! ([`covering_capability`], CONTRACTS §4 "Eventos e capacidades").

use std::collections::HashSet;
use std::fmt;
use std::sync::Arc;
use std::sync::atomic::{AtomicUsize, Ordering};

use mb_proto::v1::{Event, SubscribeRequest, event};
use tokio::sync::broadcast;
use tracing::warn;

/// Tipo do evento sintético de atualização de entidade.
pub const ENTITY_UPDATED: &str = "entity.updated";

/// Sessão criada (primeiro link de um `(game, instance_id)`). data: `game`, `reason`.
pub const SESSION_OPENED: &str = "session.opened";

/// Sessão encerrada (último link saiu). data: `game`, `reason`.
pub const SESSION_CLOSED: &str = "session.closed";

/// Protocolo 1.1: as capacidades da sessão mudaram (`CapabilitiesUpdate` de um link, ou um
/// lado entrou/saiu de uma sessão que continua aberta). data: `added`, `removed` (listas de
/// nomes), `reason`, `game`.
pub const SESSION_CAPABILITIES_CHANGED: &str = "session.capabilities_changed";

/// Eventos gerados pelo bridge sobre a sessão (não exigem capacidade).
pub const BRIDGE_EVENT_TYPES: &[&str] =
    &[SESSION_OPENED, SESSION_CLOSED, SESSION_CAPABILITIES_CHANGED];

/// Protocolo 1.2 (CONTRACTS §14.1): parâmetros ajustáveis de uma entidade mudaram.
/// source = entidade; data: `changed` (mapa nome → valor). Coberto por `entity.parameters`.
pub const ENTITY_PARAMETERS_CHANGED: &str = "entity.parameters_changed";

/// Protocolo 1.6: andamento de uma ação longa do companheiro (`obtain`, `explore`...).
/// source = companheiro; data: `action`, `step`, `detail` (texto curto), `progress` (0..1,
/// opcional). Coberto por `events.companion`.
pub const COMPANION_TASK_PROGRESS: &str = "companion.task_progress";

/// Protocolo 1.6: o companheiro se curou com um minério. data: `item`, `amount`, `health`,
/// `source` (`given` | `backpack`). Coberto por `events.companion`.
pub const COMPANION_HEALED: &str = "companion.healed";

/// Protocolo 1.6: a vida do companheiro chegou a 0 e ele desligou (não morre). data: `cause`.
/// Coberto por `events.companion`.
pub const COMPANION_SHUTDOWN: &str = "companion.shutdown";

/// Protocolo 1.6: o companheiro desligado religou. data: `health`. Coberto por
/// `events.companion`.
pub const COMPANION_REBOOTED: &str = "companion.rebooted";

/// Protocolo 1.9 (CONTRACTS §22.5): o jogo tomou o controle da companheira (cena, diálogo,
/// carregamento, sangramento). data: `cause` (`dialogue`, `scene`, `load`, `downed`, `game`).
/// Enquanto durar, toda ordem a ela responde `UNAVAILABLE`. Coberto por `events.companion`.
pub const COMPANION_CONTROL_RELEASED: &str = "companion.control_released";

/// Protocolo 1.9: o jogo devolveu o controle da companheira. data: `cause` (a do released). A
/// ordem anterior não é retomada sozinha. Coberto por `events.companion`.
pub const COMPANION_CONTROL_RESTORED: &str = "companion.control_restored";

/// Protocolo 1.9: a companheira caiu (sangramento no Skyrim; no Minecraft sai junto com o
/// `companion.shutdown`). data: `cause` (`damage`, `fall`, `drown`, `fire`...), `health`. Coberto
/// por `events.companion`.
pub const COMPANION_DOWNED: &str = "companion.downed";

/// Protocolo 1.9: a companheira se levantou (no Minecraft, junto com o `companion.rebooted`).
/// data: `health`. Coberto por `events.companion`.
pub const COMPANION_RECOVERED: &str = "companion.recovered";

/// Protocolo 1.9: a companheira ficou longe demais do dono. data: `distance_m`, `reason` (`far`,
/// `other_cell`). Coberto por `events.companion`.
pub const COMPANION_LOST: &str = "companion.lost";

/// Eventos conhecidos do companheiro (todos cobertos por `events.companion`): os do protocolo
/// 1.0–1.4 (`companion.interact`, `companion.action_finished`, `companion.item_received`), os
/// do 1.6 e os do 1.9.
pub const COMPANION_EVENT_TYPES: &[&str] = &[
    "companion.interact",
    "companion.action_finished",
    "companion.item_received",
    COMPANION_TASK_PROGRESS,
    COMPANION_HEALED,
    COMPANION_SHUTDOWN,
    COMPANION_REBOOTED,
    COMPANION_CONTROL_RELEASED,
    COMPANION_CONTROL_RESTORED,
    COMPANION_DOWNED,
    COMPANION_RECOVERED,
    COMPANION_LOST,
];

/// Protocolo 1.9: uma fala de diálogo. source = quem fala, target = quem ouve; data: `text`,
/// `topic`, `choice` (bool: escolha do jogador), `speaker_name`. Coberto por `events.dialogue`.
pub const DIALOGUE_LINE: &str = "dialogue.line";

/// Protocolo 1.9: uma missão mudou. data: `quest` (id), `name`, `stage` (int), `objective`
/// (texto), `state` (`started`, `objective`, `completed`, `failed`). Coberto por `events.quest`.
pub const QUEST_UPDATED: &str = "quest.updated";

/// Protocolo 1.9: o jogador entrou num lugar. source = jogador; data: `location` (id), `name`,
/// `kind` (`city`, `town`, `dungeon`, `interior`, `wilderness`, `other`), `discovered` (bool:
/// primeira vez), `previous`. Coberto por `events.location`.
pub const LOCATION_CHANGED: &str = "location.changed";

/// Protocolo 1.7: andamento de uma ação longa do piloto automático do protagonista (`walk`,
/// `mine_block`, `collect`, `eat`). source = jogador; data: `action`, `step`, `detail` (texto
/// curto), `progress` (0..1, opcional). Coberto por `player.autopilot`.
pub const PLAYER_TASK_PROGRESS: &str = "player.task_progress";

/// Protocolo 1.7: fim de uma ação longa do piloto automático. source = jogador; data: `action`,
/// `success`, `reason` (na falha ou na interrupção) e os dados da ação. Coberto por
/// `player.autopilot`.
pub const PLAYER_TASK_FINISHED: &str = "player.task_finished";

/// Eventos do piloto automático do protagonista (protocolo 1.7, cobertos por `player.autopilot`).
pub const PLAYER_TASK_EVENT_TYPES: &[&str] = &[PLAYER_TASK_PROGRESS, PLAYER_TASK_FINISHED];

/// Protocolo 1.15 (CONTRACTS §29): o tempo dos quadros do jogo, uma vez por segundo. Só chega a quem o pede pelo nome: para os outros
/// seria um aviso por segundo sem uso.
pub const PERFORMANCE_FRAMES: &str = "performance.frames";

/// Capacidade da sessão que cobre (anuncia) o tipo de evento (CONTRACTS §4 e §14.1).
///
/// - eventos de sessão (`session.*`) e o `entity.updated` sintético: `None` (gerados pelo bridge);
/// - `entity.parameters_changed`: `entity.parameters`;
/// - `player.task_progress` e `player.task_finished` (protocolo 1.7): `player.autopilot`;
/// - demais `entity.*` e `player.chat`: `events.entity`;
/// - `sound.played`: `perception.hearing`;
/// - `perception.changed`: `events.perception`;
/// - `companion.*`: `events.companion` (inclusive os do protocolo 1.6 e 1.9,
///   [`COMPANION_EVENT_TYPES`]);
/// - protocolo 1.9: `dialogue.*` → `events.dialogue`, `quest.*` → `events.quest`,
///   `location.*` → `events.location`;
/// - protocolo 1.11: `coop.*` → `coop.pose`; 1.15: `coop.progress` → `coop.progress`;
/// - protocolo 1.13: `vr.*` → `vr.gesture`; 1.14: `vr.rule` → `vr.rules`;
/// - tipo desconhecido: `None`.
///
/// O filtro do `Subscribe` não depende disto (um jogo pode mandar qualquer tipo); a tabela serve
/// para documentação, ferramentas e para os adaptadores conferirem o que anunciam.
pub fn covering_capability(event_type: &str) -> Option<&'static str> {
    use crate::capability::names;
    let ty = event_type.trim();
    if ty == ENTITY_UPDATED || BRIDGE_EVENT_TYPES.contains(&ty) || ty.starts_with("session.") {
        None
    } else if ty == ENTITY_PARAMETERS_CHANGED {
        Some(names::ENTITY_PARAMETERS)
    } else if PLAYER_TASK_EVENT_TYPES.contains(&ty) {
        Some(names::PLAYER_AUTOPILOT)
    } else if ty.starts_with("entity.") || ty == "player.chat" {
        Some(names::EVENTS_ENTITY)
    } else if ty == "sound.played" {
        Some(names::PERCEPTION_HEARING)
    } else if ty == "perception.changed" {
        Some(names::EVENTS_PERCEPTION)
    } else if ty.starts_with("companion.") {
        Some(names::EVENTS_COMPANION)
    } else if ty.starts_with("dialogue.") {
        Some(names::EVENTS_DIALOGUE)
    } else if ty.starts_with("quest.") {
        Some(names::EVENTS_QUEST)
    } else if ty.starts_with("location.") {
        Some(names::EVENTS_LOCATION)
    } else if ty == names::COOP_PROGRESS {
        Some(names::COOP_PROGRESS)
    } else if ty == names::COOP_MENU {
        Some(names::COOP_MENU)
    } else if ty.starts_with("coop.") {
        Some(names::COOP_POSE)
    } else if ty == mb_vr_rules::EVENT {
        Some(names::VR_RULES)
    } else if ty.starts_with("vr.") {
        Some(names::VR_GESTURE)
    } else {
        None
    }
}

/// Item do barramento.
#[derive(Debug, Clone)]
pub struct BusEvent {
    /// O evento (compartilhado entre assinantes).
    pub event: Arc<Event>,
    /// `true` para `entity.updated` (opt-in do assinante).
    pub entity_update: bool,
}

/// Barramento de eventos do bridge.
pub struct EventBus {
    tx: broadcast::Sender<BusEvent>,
    update_subscribers: Arc<AtomicUsize>,
}

impl fmt::Debug for EventBus {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("EventBus")
            .field("receivers", &self.tx.receiver_count())
            .field(
                "update_subscribers",
                &self.update_subscribers.load(Ordering::Relaxed),
            )
            .finish()
    }
}

impl EventBus {
    /// Cria o barramento com a capacidade dada (eventos guardados por assinante lento).
    pub fn new(capacity: usize) -> Self {
        let (tx, _rx) = broadcast::channel(capacity.max(16));
        Self {
            tx,
            update_subscribers: Arc::new(AtomicUsize::new(0)),
        }
    }

    /// Publica um evento (sem assinantes, o evento é descartado).
    pub fn publish(&self, event: Event) {
        let _ = self.tx.send(BusEvent {
            event: Arc::new(event),
            entity_update: false,
        });
    }

    /// Publica um `entity.updated` (só chega a quem pediu `include_entity_updates`).
    pub fn publish_entity_update(&self, event: Event) {
        let _ = self.tx.send(BusEvent {
            event: Arc::new(event),
            entity_update: true,
        });
    }

    /// Há algum assinante pedindo `entity.updated`? (evita gerar eventos à toa)
    pub fn wants_entity_updates(&self) -> bool {
        self.update_subscribers.load(Ordering::Relaxed) > 0
    }

    /// Quantidade de receptores ativos.
    pub fn receiver_count(&self) -> usize {
        self.tx.receiver_count()
    }

    /// Assina com filtro.
    pub fn subscribe(&self, filter: EventFilter) -> Subscription {
        let guard = if filter.include_entity_updates {
            self.update_subscribers.fetch_add(1, Ordering::Relaxed);
            Some(UpdatesGuard(self.update_subscribers.clone()))
        } else {
            None
        };
        Subscription {
            rx: self.tx.subscribe(),
            filter,
            _guard: guard,
        }
    }

    /// Receptor bruto (sem filtro, inclui `entity.updated`).
    pub fn subscribe_raw(&self) -> broadcast::Receiver<BusEvent> {
        self.tx.subscribe()
    }
}

struct UpdatesGuard(Arc<AtomicUsize>);

impl Drop for UpdatesGuard {
    fn drop(&mut self) {
        self.0.fetch_sub(1, Ordering::Relaxed);
    }
}

/// Assinatura filtrada do barramento.
pub struct Subscription {
    rx: broadcast::Receiver<BusEvent>,
    filter: EventFilter,
    _guard: Option<UpdatesGuard>,
}

impl Subscription {
    /// Próximo evento que passa no filtro; `None` quando o barramento fecha.
    /// Cancel-safe (pode ser usado em `tokio::select!`).
    pub async fn recv(&mut self) -> Option<Event> {
        loop {
            match self.rx.recv().await {
                Ok(item) => {
                    if self.filter.matches(&item) {
                        return Some(item.event.as_ref().clone());
                    }
                }
                Err(broadcast::error::RecvError::Lagged(skipped)) => {
                    warn!(
                        skipped,
                        "assinante de eventos atrasado; eventos descartados"
                    );
                }
                Err(broadcast::error::RecvError::Closed) => return None,
            }
        }
    }

    /// Versão não bloqueante de [`recv`](Self::recv): `None` se não há evento pronto.
    pub fn try_recv(&mut self) -> Option<Event> {
        loop {
            match self.rx.try_recv() {
                Ok(item) => {
                    if self.filter.matches(&item) {
                        return Some(item.event.as_ref().clone());
                    }
                }
                Err(broadcast::error::TryRecvError::Lagged(_)) => continue,
                Err(_) => return None,
            }
        }
    }

    /// Filtro desta assinatura.
    pub fn filter(&self) -> &EventFilter {
        &self.filter
    }
}

/// Filtro de eventos.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct EventFilter {
    /// Sessão (None = todas).
    pub session: Option<String>,
    /// Padrões de tipo (vazio = todos).
    pub types: Vec<String>,
    /// IDs de entidade (vazio = todas).
    pub entity_ids: HashSet<String>,
    /// Entregar `entity.updated`.
    pub include_entity_updates: bool,
}

impl EventFilter {
    /// Filtro que aceita todos os eventos (exceto `entity.updated`).
    pub fn all() -> Self {
        Self::default()
    }

    /// Filtro a partir do pedido gRPC.
    pub fn from_request(req: &SubscribeRequest) -> Self {
        Self {
            session: Some(req.session.trim().to_string()).filter(|s| !s.is_empty()),
            types: req
                .types
                .iter()
                .map(|t| t.trim().to_string())
                .filter(|t| !t.is_empty())
                .collect(),
            entity_ids: req
                .entity_ids
                .iter()
                .map(|s| s.trim().to_string())
                .filter(|s| !s.is_empty())
                .collect(),
            include_entity_updates: req.include_entity_updates,
        }
    }

    /// O item passa no filtro?
    pub fn matches(&self, item: &BusEvent) -> bool {
        self.matches_event(&item.event, item.entity_update)
    }

    /// O evento passa no filtro? `entity_update` indica um `entity.updated` opt-in.
    pub fn matches_event(&self, ev: &Event, entity_update: bool) -> bool {
        if entity_update && !self.include_entity_updates {
            return false;
        }
        if let Some(session) = &self.session {
            if &ev.session != session {
                return false;
            }
        }
        if ev.r#type == PERFORMANCE_FRAMES && !self.types.contains(&ev.r#type) {
            return false;
        }
        if !entity_update
            && !self.types.is_empty()
            && !self.types.iter().any(|p| type_matches(p, &ev.r#type))
        {
            return false;
        }
        if !self.entity_ids.is_empty()
            && !event_entity_ids(ev).any(|id| self.entity_ids.contains(id))
        {
            return false;
        }
        true
    }
}

/// O tipo `ty` casa com o padrão? Aceita `*` (tudo) e prefixo com `*` (`entity.*`).
pub fn type_matches(pattern: &str, ty: &str) -> bool {
    if pattern == "*" {
        return true;
    }
    match pattern.strip_suffix('*') {
        Some(prefix) => ty.starts_with(prefix),
        None => pattern == ty,
    }
}

/// IDs de entidade citados pelo evento (source, target, payload).
fn event_entity_ids(ev: &Event) -> impl Iterator<Item = &str> {
    let source = ev.source.as_ref().map(|r| r.id.as_str());
    let target = ev.target.as_ref().map(|r| r.id.as_str());
    let payload = match &ev.payload {
        Some(event::Payload::Entity(e)) => e.r#ref.as_ref().map(|r| r.id.as_str()),
        Some(event::Payload::Perception(p)) => p.observer.as_ref().map(|r| r.id.as_str()),
        None => None,
    };
    [source, target, payload]
        .into_iter()
        .flatten()
        .filter(|id| !id.is_empty())
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_proto::v1::{EntityRef, EntityState};

    fn ev(ty: &str, session: &str, source: &str, target: &str) -> Event {
        Event {
            r#type: ty.to_string(),
            session: session.to_string(),
            timestamp_ms: 1,
            source: (!source.is_empty()).then(|| EntityRef::new("g", session, source)),
            target: (!target.is_empty()).then(|| EntityRef::new("g", session, target)),
            data: Default::default(),
            payload: None,
        }
    }

    #[test]
    fn wildcard_types() {
        assert!(type_matches("entity.*", "entity.died"));
        assert!(type_matches("*", "session.opened"));
        assert!(type_matches("player.chat", "player.chat"));
        assert!(!type_matches("entity.*", "entityx"));
        assert!(!type_matches("player.chat", "player.chat2"));
        for ty in BRIDGE_EVENT_TYPES {
            assert!(type_matches("session.*", ty), "{ty} é um evento de sessão");
        }
        assert!(type_matches(
            SESSION_CAPABILITIES_CHANGED,
            "session.capabilities_changed"
        ));
    }

    #[test]
    fn catalog_maps_events_to_capabilities() {
        assert_eq!(
            covering_capability(ENTITY_PARAMETERS_CHANGED),
            Some("entity.parameters")
        );
        assert_eq!(covering_capability("entity.died"), Some("events.entity"));
        assert_eq!(covering_capability("player.chat"), Some("events.entity"));
        assert_eq!(covering_capability("coop.menu"), Some("coop.menu"));
        assert_eq!(
            covering_capability("sound.played"),
            Some("perception.hearing")
        );
        assert_eq!(
            covering_capability("perception.changed"),
            Some("events.perception")
        );
        assert_eq!(
            covering_capability("companion.interact"),
            Some("events.companion")
        );
        // Protocolo 1.6: os eventos novos do companheiro também são `events.companion`.
        for ty in [
            COMPANION_TASK_PROGRESS,
            COMPANION_HEALED,
            COMPANION_SHUTDOWN,
            COMPANION_REBOOTED,
        ] {
            assert!(COMPANION_EVENT_TYPES.contains(&ty), "{ty}");
        }
        for ty in COMPANION_EVENT_TYPES {
            assert_eq!(covering_capability(ty), Some("events.companion"), "{ty}");
            assert!(type_matches("companion.*", ty), "{ty}");
        }
        // Protocolo 1.7: o andamento e o fim das ações do piloto automático.
        assert_eq!(PLAYER_TASK_PROGRESS, "player.task_progress");
        assert_eq!(PLAYER_TASK_FINISHED, "player.task_finished");
        for ty in PLAYER_TASK_EVENT_TYPES {
            assert_eq!(covering_capability(ty), Some("player.autopilot"), "{ty}");
            assert!(type_matches("player.*", ty), "{ty}");
            assert!(!type_matches("companion.*", ty), "{ty}");
        }
        // Protocolo 1.9: os eventos da companheira humana e dos RPGs.
        for ty in [
            COMPANION_CONTROL_RELEASED,
            COMPANION_CONTROL_RESTORED,
            COMPANION_DOWNED,
            COMPANION_RECOVERED,
            COMPANION_LOST,
        ] {
            assert!(COMPANION_EVENT_TYPES.contains(&ty), "{ty}");
        }
        assert_eq!(covering_capability(DIALOGUE_LINE), Some("events.dialogue"));
        assert_eq!(covering_capability(QUEST_UPDATED), Some("events.quest"));
        assert_eq!(
            covering_capability(LOCATION_CHANGED),
            Some("events.location")
        );
        assert_eq!(covering_capability("coop.door"), Some("coop.pose"));
        assert_eq!(covering_capability("coop.progress"), Some("coop.progress"));
        assert_eq!(covering_capability(SESSION_OPENED), None);
        assert_eq!(covering_capability(ENTITY_UPDATED), None);
        assert_eq!(covering_capability("x.y"), None);
        // `entity.*` assina também o novo evento de parâmetros.
        assert!(type_matches("entity.*", ENTITY_PARAMETERS_CHANGED));
        let f = EventFilter {
            types: vec![ENTITY_PARAMETERS_CHANGED.into()],
            ..Default::default()
        };
        assert!(f.matches_event(&ev(ENTITY_PARAMETERS_CHANGED, "g-1", "p", ""), false));
        assert!(!f.matches_event(&ev("entity.died", "g-1", "p", ""), false));
    }

    #[test]
    fn filter_by_type_session_and_entity() {
        let f = EventFilter {
            session: Some("g-1".into()),
            types: vec!["entity.*".into()],
            entity_ids: ["npc-1".to_string()].into_iter().collect(),
            include_entity_updates: false,
        };
        assert!(f.matches_event(&ev("entity.died", "g-1", "npc-1", ""), false));
        assert!(
            f.matches_event(&ev("entity.damaged", "g-1", "x", "npc-1"), false),
            "casa pelo target"
        );
        assert!(
            !f.matches_event(&ev("entity.died", "g-2", "npc-1", ""), false),
            "outra sessão"
        );
        assert!(
            !f.matches_event(&ev("player.chat", "g-1", "npc-1", ""), false),
            "outro tipo"
        );
        assert!(
            !f.matches_event(&ev("entity.died", "g-1", "npc-2", ""), false),
            "outra entidade"
        );
    }

    #[test]
    fn frame_times_only_reach_who_asks_by_name() {
        let frames = ev(PERFORMANCE_FRAMES, "g-1", "", "");
        for (types, wanted) in [
            (vec![], false),
            (vec!["*".to_string()], false),
            (vec![PERFORMANCE_FRAMES.to_string()], true),
        ] {
            let filter = EventFilter {
                types,
                ..EventFilter::default()
            };
            assert_eq!(filter.matches_event(&frames, false), wanted, "{filter:?}");
        }
    }

    #[test]
    fn entity_updates_are_opt_in() {
        let mut update = ev(ENTITY_UPDATED, "g-1", "", "");
        let mut state = EntityState::default();
        state.r#ref = Some(EntityRef::new("g", "g-1", "e-1"));
        update.payload = Some(event::Payload::Entity(state));

        let plain = EventFilter::all();
        assert!(!plain.matches_event(&update, true));

        let opted = EventFilter {
            include_entity_updates: true,
            types: vec!["player.chat".into()],
            ..Default::default()
        };
        assert!(opted.matches_event(&update, true), "não depende de `types`");

        let by_entity = EventFilter {
            include_entity_updates: true,
            entity_ids: ["e-1".to_string()].into_iter().collect(),
            ..Default::default()
        };
        assert!(by_entity.matches_event(&update, true), "casa pelo payload");
    }

    #[test]
    fn from_request_trims_and_drops_empty() {
        let req = SubscribeRequest {
            session: "  ".into(),
            types: vec![" entity.* ".into(), "".into()],
            entity_ids: vec!["".into(), "a".into()],
            include_entity_updates: true,
        };
        let f = EventFilter::from_request(&req);
        assert_eq!(f.session, None);
        assert_eq!(f.types, vec!["entity.*".to_string()]);
        assert_eq!(f.entity_ids.len(), 1);
        assert!(f.include_entity_updates);
    }

    #[tokio::test]
    async fn bus_delivers_filtered_and_counts_update_subscribers() {
        let bus = EventBus::new(64);
        assert!(!bus.wants_entity_updates());
        let mut chat = bus.subscribe(EventFilter {
            types: vec!["player.chat".into()],
            ..Default::default()
        });
        {
            let _updates = bus.subscribe(EventFilter {
                include_entity_updates: true,
                ..Default::default()
            });
            assert!(bus.wants_entity_updates());
        }
        assert!(
            !bus.wants_entity_updates(),
            "o guard decrementa ao soltar a assinatura"
        );

        bus.publish(ev("entity.died", "g-1", "a", ""));
        bus.publish(ev("player.chat", "g-1", "p", ""));
        let got = chat.recv().await.expect("evento");
        assert_eq!(got.r#type, "player.chat");
        assert!(chat.try_recv().is_none());
    }
}
