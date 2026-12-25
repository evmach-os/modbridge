//! Preenche `EntityRef.game`/`EntityRef.session` (e `Event.session`/`timestamp_ms`)
//! quando o shim os deixa vazios. Shims simples só precisam mandar o `id`.

use mb_proto::v1::command_result::Payload;
use mb_proto::v1::{CommandResult, EntityRef, EntityState, Event, PerceptionReport, event};

/// Completa uma referência não vazia.
pub fn entity_ref(r: &mut EntityRef, game: &str, session: &str) {
    if r.id.is_empty() {
        return;
    }
    if r.game.is_empty() {
        r.game = game.to_string();
    }
    if r.session.is_empty() {
        r.session = session.to_string();
    }
}

/// Completa as referências de uma entidade (`ref` e `target`).
pub fn entity(e: &mut EntityState, game: &str, session: &str) {
    if let Some(r) = e.r#ref.as_mut() {
        entity_ref(r, game, session);
    }
    if let Some(t) = e.target.as_mut() {
        entity_ref(t, game, session);
    }
}

/// Completa as referências de um relatório de percepção.
pub fn perception(p: &mut PerceptionReport, game: &str, session: &str) {
    if let Some(o) = p.observer.as_mut() {
        entity_ref(o, game, session);
    }
    for seen in &mut p.seen {
        if let Some(r) = seen.entity.as_mut() {
            entity_ref(r, game, session);
        }
    }
    for heard in &mut p.heard {
        if let Some(r) = heard.source.as_mut() {
            entity_ref(r, game, session);
        }
    }
}

/// Completa as referências do payload de um `CommandResult`.
pub fn result(r: &mut CommandResult, game: &str, session: &str) {
    match r.payload.as_mut() {
        Some(Payload::Reply(reply)) => {
            if let Some(e) = reply.entity.as_mut() {
                entity(e, game, session);
            }
        }
        Some(Payload::Players(p)) => {
            for e in &mut p.players {
                entity(e, game, session);
            }
        }
        Some(Payload::Npcs(n)) => {
            for e in &mut n.npcs {
                entity(e, game, session);
            }
        }
        Some(Payload::Entity(e)) => entity(e, game, session),
        Some(Payload::Perception(p)) => perception(p, game, session),
        Some(Payload::Companions(c)) => {
            for e in &mut c.companions {
                entity(e, game, session);
            }
        }
        Some(Payload::Inventory(inv)) => {
            // `player` é o dono do inventário: o jogador (1.3) ou o companheiro (1.4,
            // `get_companion_inventory`).
            if let Some(p) = inv.player.as_mut() {
                entity_ref(p, game, session);
            }
        }
        Some(Payload::World(_) | Payload::Blocks(_) | Payload::Objects(_)) | None => {}
    }
}

/// Completa sessão, horário e referências de um evento vindo do jogo.
pub fn event(ev: &mut Event, game: &str, session: &str, now_ms: i64) {
    if ev.session.is_empty() {
        ev.session = session.to_string();
    }
    if ev.timestamp_ms == 0 {
        ev.timestamp_ms = now_ms;
    }
    if let Some(s) = ev.source.as_mut() {
        entity_ref(s, game, session);
    }
    if let Some(t) = ev.target.as_mut() {
        entity_ref(t, game, session);
    }
    match ev.payload.as_mut() {
        Some(event::Payload::Entity(e)) => entity(e, game, session),
        Some(event::Payload::Perception(p)) => perception(p, game, session),
        None => {}
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn fills_only_missing_fields() {
        let mut r = EntityRef::new("", "", "e1");
        entity_ref(&mut r, "g", "g-1");
        assert_eq!(r, EntityRef::new("g", "g-1", "e1"));

        let mut empty = EntityRef::default();
        entity_ref(&mut empty, "g", "g-1");
        assert_eq!(
            empty,
            EntityRef::default(),
            "referência vazia continua vazia"
        );

        let mut other = EntityRef::new("x", "x-9", "e2");
        entity_ref(&mut other, "g", "g-1");
        assert_eq!(other.session, "x-9");
    }

    #[test]
    fn event_gets_session_and_time() {
        let mut ev = Event {
            r#type: "entity.died".into(),
            source: Some(EntityRef::new("", "", "z")),
            ..Default::default()
        };
        event(&mut ev, "g", "g-1", 123);
        assert_eq!(ev.session, "g-1");
        assert_eq!(ev.timestamp_ms, 123);
        assert_eq!(ev.source.map(|s| s.game), Some("g".to_string()));
    }
}
