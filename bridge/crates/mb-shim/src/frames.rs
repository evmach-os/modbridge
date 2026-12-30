//! O tempo dos quadros do jogo, do gancho dele até o bridge.
//!
//! O jogo chama [`RING`]`.frame(...)` no começo de cada quadro, e só isso: uma leitura do relógio e uma gravação em memória. Uma thread
//! nossa manda o que juntou uma vez por segundo, no evento [`mb_measure::batch::EVENT`]. Quem escolhe os lentos e grava é o bridge.

use std::collections::HashMap;

use mb_measure::{Batch, Field, batch::EVENT};
pub use mb_measure::{Ring, Scene};

use crate::link::Link;
use crate::v1::{Event, Value, value::Kind};

/// Os quadros deste jogo.
pub static RING: Ring = Ring::new();

/// Passa a mandar os quadros de `ring`. `hooks`: os nomes dos trechos do conector; `look`: o que está ligado, perguntado uma vez por
/// segundo, fora da thread do jogo.
pub fn report(
    link: &Link,
    ring: &'static Ring,
    hooks: Vec<String>,
    look: fn() -> Scene,
) -> std::io::Result<()> {
    let mut from = 0;
    let connector = link.version().to_string();
    link.every_second(move || {
        let (frames, missed) = ring.take(&mut from);
        (!frames.is_empty()).then(|| {
            event(&Batch {
                scene: look(),
                connector: connector.clone(),
                hooks: hooks.clone(),
                frames,
                missed,
            })
        })
    })
}

fn event(batch: &Batch) -> Event {
    let value = |field| Value {
        kind: Some(match field {
            Field::Text(text) => Kind::StringValue(text),
            Field::Int(n) => Kind::IntValue(n),
            Field::Yes(yes) => Kind::BoolValue(yes),
            Field::Bytes(bytes) => Kind::BytesValue(bytes),
        }),
    };
    let data = batch.fields().into_iter();
    let data: HashMap<_, _> = data.map(|(k, v)| (k.to_string(), value(v))).collect();
    Event {
        r#type: EVENT.into(),
        data,
        ..Event::default()
    }
}
