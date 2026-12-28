//! O progresso dividido (CONTRACTS §26.8): chefes, fogueiras e portas, cada um uma marca de evento do save. Nada aqui baixa uma marca.

use std::collections::{BTreeMap, HashMap};

use mb_shim::link::string_value;
use mb_shim::v1::{CoopProgressMark, Value, ValueList, ValueMap, value::Kind};

/// Uma marca que o jogo divide, como está agora.
#[derive(Clone, Debug, PartialEq)]
pub struct Mark {
    pub id: u32,
    /// Marco (chefe, fogueira); senão, do mundo (porta).
    pub milestone: bool,
    pub name: String,
    pub on: bool,
}

#[derive(Default)]
pub struct Progress {
    pub watching: bool,
    known: BTreeMap<u32, Mark>,
    /// O que virou novidade, e quando.
    news: HashMap<u32, i64>,
}

/// O aviso e a lista vão por caminhos diferentes: se a lista chegasse antes já com a novidade, a sala a tomaria por antiga.
const ON_THE_WAY_MS: i64 = 3_000;

fn key(id: u32) -> String {
    format!("flag:{id}")
}

fn number(v: u32) -> Value {
    Value {
        kind: Some(Kind::IntValue(v.into())),
    }
}

fn list(values: Vec<Value>) -> Value {
    Value {
        kind: Some(Kind::ListValue(ValueList { values })),
    }
}

impl Mark {
    fn fields(&self) -> HashMap<String, Value> {
        let kind = if self.milestone { "milestone" } else { "world" };
        HashMap::from([
            ("key".into(), string_value(&key(self.id))),
            ("kind".into(), string_value(kind)),
            ("name".into(), string_value(&self.name)),
            ("state".into(), number(self.on.into())),
        ])
    }
}

/// As portas de cada mapa têm um número de oito algarismos: 6, o mapa (três) e o milhar zero. Só elas valem sem estar na lista.
fn is_door(id: u32) -> bool {
    let area = id / 100_000 % 100;
    id / 10_000_000 == 6 && (30..90).contains(&area) && id / 1000 % 10 == 0
}

/// O que gravar, e o que este jogo não divide.
#[derive(Debug, Default, PartialEq)]
pub struct Asked {
    pub wanted: Vec<u32>,
    pub applied: Vec<String>,
    pub refused: Vec<String>,
}

impl Progress {
    /// Fora da partida: a próxima leitura é o ponto de partida, e não novidade.
    pub fn leave(&mut self) {
        self.known.clear();
        self.news.clear();
    }

    /// Uma leitura. Devolve o que acaba de acontecer. Uma marca que ainda não conhecíamos (o mapa dela carregou agora) não é novidade.
    pub fn read(&mut self, marks: Vec<Mark>, now: i64) -> Vec<HashMap<String, Value>> {
        let mut news = Vec::new();
        self.news.retain(|_, at| now - *at < ON_THE_WAY_MS);
        for mark in marks {
            let old = self.known.get(&mark.id).map(|m| m.on);
            if old == Some(false) && mark.on && self.watching {
                news.push(mark.fields());
                self.news.insert(mark.id, now);
            }
            self.known.insert(mark.id, mark);
        }
        news
    }

    pub fn catalog(&self) -> Value {
        let marks = self.known.values().map(|m| {
            let mut fields = m.fields();
            if self.news.contains_key(&m.id) {
                fields.insert("state".into(), number(0));
            }
            fields.insert("max".into(), number(1));
            Value {
                kind: Some(Kind::MapValue(ValueMap { fields })),
            }
        });
        list(marks.collect())
    }

    pub fn sort(&self, marks: &[CoopProgressMark]) -> Asked {
        let mut all = Asked::default();
        for m in marks {
            let id = m.key.strip_prefix("flag:");
            let id = id.and_then(|n| n.parse::<u32>().ok());
            let id = id.filter(|id| key(*id) == m.key && m.state <= 1);
            match id.map(|id| (id, self.known.get(&id))) {
                Some((id, known)) if known.is_some() || is_door(id) => {
                    if m.state == 0 || known.is_some_and(|k| k.on) {
                        all.applied.push(m.key.clone());
                    } else {
                        all.wanted.push(id);
                    }
                }
                _ => all.refused.push(m.key.clone()),
            }
        }
        all
    }

    /// O que o jogo gravou (verdadeiro) ou não tem. Gravado por nós não vira novidade.
    pub fn done(&mut self, mut asked: Asked, all: Vec<(u32, bool)>) -> HashMap<String, Value> {
        for (id, on) in all {
            if on {
                if let Some(mark) = self.known.get_mut(&id) {
                    mark.on = true;
                }
                asked.applied.push(key(id));
            } else {
                asked.refused.push(key(id));
            }
        }
        let texts = |all: Vec<String>| list(all.iter().map(|t| string_value(t)).collect());
        HashMap::from([
            ("applied".into(), texts(asked.applied)),
            ("refused".into(), texts(asked.refused)),
        ])
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn mark(id: u32, on: bool) -> Mark {
        Mark {
            id,
            milestone: id < 60_000_000,
            name: "x".into(),
            on,
        }
    }

    fn asked(all: &[(&str, u32)]) -> Vec<CoopProgressMark> {
        let one = |(key, state): &(&str, u32)| CoopProgressMark {
            key: (*key).into(),
            state: *state,
        };
        all.iter().map(one).collect()
    }

    #[test]
    fn only_what_happens_while_playing_is_news() {
        let mut p = Progress {
            watching: true,
            ..Progress::default()
        };
        assert!(p.read(vec![mark(14_000_800, true)], 1).is_empty());
        assert!(
            p.read(vec![mark(64_000_250, true)], 1).is_empty(),
            "mapa novo"
        );
        p.read(vec![mark(13_000_800, false)], 1);
        let news = p.read(vec![mark(13_000_800, true)], 1);
        assert_eq!(news[0]["key"], string_value("flag:13000800"));
        assert_eq!(news[0]["kind"], string_value("milestone"));
        // A lista só a mostra feita depois que o aviso teve tempo de chegar.
        let state = |p: &Progress| match p.catalog().kind {
            Some(Kind::ListValue(l)) => match &l.values[0].kind {
                Some(Kind::MapValue(m)) => m.fields["state"].clone(),
                _ => number(9),
            },
            _ => number(9),
        };
        assert_eq!(state(&p), number(0));
        p.read(vec![mark(13_000_800, true)], 1 + ON_THE_WAY_MS);
        assert_eq!(state(&p), number(1));
        // O save anterior foi carregado.
        p.leave();
        assert!(p.read(vec![mark(13_000_800, false)], 1).is_empty());
        p.leave();
        assert!(p.read(vec![mark(13_000_800, true)], 1).is_empty());
    }

    #[test]
    fn what_came_from_a_friend_is_checked_and_not_told_back() {
        let mut p = Progress {
            watching: true,
            ..Progress::default()
        };
        p.read(vec![mark(14_000_800, true), mark(13_000_800, false)], 1);
        let all = p.sort(&asked(&[
            ("flag:14000800", 1),
            ("flag:13000800", 1),
            ("flag:63100251", 1), // porta de um mapa que não carregou aqui
            ("flag:63105251", 1),
            ("flag:013000800", 1),
            ("flag:13000800", 2),
            ("flag:6001", 1),
            ("boss", 1),
        ]));
        assert_eq!(all.wanted, [13_000_800, 63_100_251]);
        assert_eq!(all.applied, ["flag:14000800"]);
        assert_eq!(all.refused.len(), 5);
        let data = p.done(all, vec![(13_000_800, true), (63_100_251, false)]);
        let texts = |name: &str| match &data[name].kind {
            Some(Kind::ListValue(l)) => l.values.len(),
            _ => 0,
        };
        assert_eq!((texts("applied"), texts("refused")), (2, 6));
        assert!(p.read(vec![mark(13_000_800, true)], 1).is_empty());
    }
}
