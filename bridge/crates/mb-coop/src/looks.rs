//! A aparência de cada jogador. O jogo diz quais oferece; a sala dá uma a cada um, sem repetir; e aqui se confere o que chegou.
//!
//! O id é o mesmo em todos os computadores. Uma aparência que este jogo não tem (um mod que só o amigo instalou) vira a segunda da
//! lista: a primeira é a do herói da história, que fica com quem hospeda.

use mb_shim::v1::{Value, ValueList, ValueMap, value::Kind};

/// Quem hospeda, sem escolher nada: a pessoa do próprio jogo.
pub const DEFAULT_LOOK: &str = "";

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Look {
    pub id: String,
    pub name: String,
}

impl Look {
    pub fn new(id: &str, name: &str) -> Self {
        Self {
            id: id.into(),
            name: name.into(),
        }
    }
}

/// O parâmetro `looks` da capacidade `coop.puppet`: o que a tela oferece e a sala distribui, nesta ordem. A primeira é a do herói.
pub fn offered(looks: &[Look]) -> Value {
    let text = |t: &str| Value {
        kind: Some(Kind::StringValue(t.into())),
    };
    let one = |l: &Look| {
        let fields = [
            ("id".to_string(), text(&l.id)),
            ("name".into(), text(&l.name)),
        ];
        Value {
            kind: Some(Kind::MapValue(ValueMap {
                fields: fields.into(),
            })),
        }
    };
    Value {
        kind: Some(Kind::ListValue(ValueList {
            values: looks.iter().map(one).collect(),
        })),
    }
}

/// A aparência pedida para um amigo, se este jogo a tem; senão, a primeira que não é a do herói.
pub fn choose<'a>(looks: &'a [Look], asked: &str) -> Option<&'a Look> {
    let known = looks.iter().find(|l| l.id == asked);
    known.or(looks.get(1)).or(looks.first())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn an_unknown_look_becomes_someone_who_is_not_the_hero() {
        let all = [Look::new("a", "A"), Look::new("b", "B")];
        assert_eq!(choose(&all, "a").unwrap().name, "A");
        assert_eq!(choose(&all, "mod:x").unwrap().name, "B");
        assert_eq!(choose(&all, DEFAULT_LOOK).unwrap().name, "B");
        assert_eq!(choose(&[], "a"), None);
    }
}
