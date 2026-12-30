//! Medir: o registro dos quadros lentos, que o bridge grava sozinho, e o `modbridge medir`.
//!
//! Tudo fica no computador, na pasta [`folder`], e nada leva nome de pessoa, de máquina nem caminho.

pub mod clock;
#[cfg(windows)]
mod gpu;
pub mod log;
pub mod machine;
pub mod record;
pub mod run;
pub mod usage;

use std::path::{Path, PathBuf};

use mb_measure::{Batch, Field};
use mb_proto::v1::{Event, value::Kind};

/// Dentro da pasta de dados.
pub fn folder(home: &Path) -> PathBuf {
    home.join("desempenho")
}

/// Os quadros que um evento traz.
pub fn batch_of(event: &Event) -> Option<Batch> {
    Batch::read(|name| {
        Some(match event.data.get(name)?.kind.clone()? {
            Kind::StringValue(text) => Field::Text(text),
            Kind::IntValue(n) => Field::Int(n),
            Kind::BoolValue(yes) => Field::Yes(yes),
            Kind::BytesValue(bytes) => Field::Bytes(bytes),
            _ => return None,
        })
    })
}
