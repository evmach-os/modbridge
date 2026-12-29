//! Como a partida em co-op está indo, no `bridge.log`: o jogo conta a cada 30 s como segue cada amigo (`coop.quality`), aqui entram o ping
//! e a perda da conexão, e uma linha só sai quando algo mudou. Sem endereço, nome nem convite.

use std::collections::HashMap;

use mb_proto::v1::{CoopRoom, Event, value::Kind};

pub const TYPE: &str = "coop.quality";

#[derive(Clone, Copy, Debug, PartialEq)]
struct Last {
    ping: f64,
    loss: f64,
    jitter: f64,
    apart: f64,
}

/// O que já foi escrito de cada participante.
#[derive(Default)]
pub struct Lines(HashMap<u32, Last>);

impl Lines {
    pub fn line(&mut self, event: &Event, room: &CoopRoom) -> Option<String> {
        let number = |name: &str| match event.data.get(name)?.kind.as_ref()? {
            Kind::DoubleValue(v) if v.is_finite() => Some(*v),
            Kind::IntValue(v) => Some(*v as f64),
            _ => None,
        };
        let peer = (number("key")? as u32) >> 24;
        let jumps = number("jumps")?;
        // O texto vem do jogo: curto e sem quebra de linha.
        let why: String = match event.data.get("why").and_then(|v| v.kind.as_ref()) {
            Some(Kind::StringValue(w)) => w.chars().filter(|c| !c.is_control()).take(120).collect(),
            _ => String::new(),
        };
        // Quem é convidado só tem conexão com quem hospeda.
        let link = (room.peers.iter()).find(|p| p.id == peer);
        let new = Last {
            ping: link.map_or(0.0, |p| p.rtt_ms.into()),
            loss: link.map_or(0.0, |p| p.loss * 100.0),
            jitter: number("jitter_ms")?,
            apart: number("apart_p95")?,
        };
        let old = self.0.get(&peer);
        let same = old.is_some_and(|o| {
            (o.ping - new.ping).abs() < 20.0
                && (o.loss - new.loss).abs() < 0.5
                && (o.jitter - new.jitter).abs() < 5.0
                && (o.apart - new.apart).abs() < 0.5
        });
        if same && jumps == 0.0 {
            return None;
        }
        self.0.insert(peer, new);
        let why = if why.is_empty() {
            why
        } else {
            format!(" ({why})")
        };
        Some(format!(
            "co-op, amigo {peer}: ping {:.0} ms, oscilação {:.0} ms, perda {:.1}%, distância p95 {:.2} m, saltos {jumps:.0}{why}",
            new.ping, new.jitter, new.loss, new.apart
        ))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_proto::v1::{CoopPeer, Value};

    fn event(apart: f64, jumps: f64) -> Event {
        let number = |v| Value {
            kind: Some(Kind::DoubleValue(v)),
        };
        let why = Value {
            kind: Some(Kind::StringValue("preso 1\n".into())),
        };
        Event {
            r#type: TYPE.into(),
            data: HashMap::from([
                ("key".to_string(), number(f64::from(2 << 24 | 1))),
                ("apart_p95".into(), number(apart)),
                ("jitter_ms".into(), number(3.0)),
                ("jumps".into(), number(jumps)),
                (
                    "why".into(),
                    if jumps > 0.0 { why } else { Value::default() },
                ),
            ]),
            ..Event::default()
        }
    }

    #[test]
    fn a_line_only_when_something_changed_and_never_who_it_is() {
        let room = CoopRoom {
            peers: vec![CoopPeer {
                id: 2,
                name: "Fulano".into(),
                rtt_ms: 76,
                loss: 0.01,
                ..CoopPeer::default()
            }],
            ..CoopRoom::default()
        };
        let mut lines = Lines::default();
        let first = lines.line(&event(0.6, 0.0), &room).unwrap();
        assert_eq!(
            first,
            "co-op, amigo 2: ping 76 ms, oscilação 3 ms, perda 1.0%, distância p95 0.60 m, saltos 0"
        );
        assert_eq!(lines.line(&event(0.7, 0.0), &room), None);
        let jump = lines.line(&event(0.7, 1.0), &room).unwrap();
        assert!(jump.ends_with("saltos 1 (preso 1)"), "{jump}");
        assert_eq!(lines.line(&Event::default(), &room), None);
    }
}
