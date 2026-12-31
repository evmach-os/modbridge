//! O progresso dividido (CONTRACTS §26.8): chefes, lugares de descanso e portas, cada um uma marca do save. Nada aqui baixa uma marca.
//!
//! O item que o jogo só entrega uma vez também tem uma marca, a de recebido. O que um pega com a sala aberta, cada um recebe no próprio jogo,
//! uma vez: quem já o tem não ganha de novo, e reconectar não repete.

use std::collections::{BTreeMap, BTreeSet, HashMap};

use mb_shim::link::string_value;
use mb_shim::v1::{CoopProgressMark, Value, ValueList, ValueMap, value::Kind};

/// Uma marca que o jogo divide, como está agora.
#[derive(Clone, Debug, PartialEq, serde::Serialize, serde::Deserialize)]
pub struct Mark {
    pub id: u32,
    /// Marco (chefe, fogueira); senão, do mundo (porta).
    pub milestone: bool,
    pub name: String,
    pub on: bool,
}

/// O que se fez, para a sala contar com palavras. Quem monta a frase é o programa.
#[derive(Clone, Copy, Debug, PartialEq, Eq, serde::Serialize, serde::Deserialize)]
pub enum Act {
    Door,
    Cell,
    Wall,
    Lever,
    Ladder,
    Bridge,
    Boss,
    Woke,
    Rest,
    /// Um personagem da história morreu.
    Death,
    /// Um item-chave: um para cada um.
    Key,
    /// Não é algo feito: um capítulo a que a sala pode voltar. Ligada = dá para voltar agora. Nunca vira novidade, e vai na lista com um
    /// tipo à parte, que um programa mais velho ignora.
    Back,
}

impl Act {
    pub fn word(self) -> &'static str {
        match self {
            Self::Door => "door",
            Self::Cell => "cell",
            Self::Wall => "wall",
            Self::Lever => "lever",
            Self::Ladder => "ladder",
            Self::Bridge => "bridge",
            Self::Boss => "boss",
            Self::Woke => "woke",
            Self::Rest => "rest",
            Self::Death => "death",
            Self::Key => "key",
            Self::Back => "back",
        }
    }
}

pub struct Progress {
    pub watching: bool,
    /// Que marcas valem sem estar na lista deste jogo.
    unlisted: fn(u32) -> bool,
    known: BTreeMap<u32, Mark>,
    /// O que foi feito em cada uma, e o nome de quem ou do lugar.
    acts: HashMap<u32, (Act, String)>,
    /// O que virou novidade, e quando.
    news: HashMap<u32, i64>,
    /// Os itens de entrega única, e se a pessoa já os recebeu.
    items: BTreeMap<u32, bool>,
    /// Os que ela tem a receber.
    owed: BTreeSet<u32>,
}

/// O aviso e a lista vão por caminhos diferentes: se a lista chegasse antes já com a novidade, a sala a tomaria por antiga.
const ON_THE_WAY_MS: i64 = 3_000;

pub fn key(id: u32) -> String {
    format!("flag:{id}")
}

fn item_key(id: u32) -> String {
    format!("item:{id}")
}

fn number(v: u32) -> Value {
    Value {
        kind: Some(Kind::IntValue(v.into())),
    }
}

pub fn list(values: Vec<Value>) -> Value {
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

/// O que gravar, e o que este jogo não divide.
#[derive(Debug, Default, PartialEq)]
pub struct Asked {
    pub wanted: Vec<u32>,
    pub applied: Vec<String>,
    pub refused: Vec<String>,
}

impl Progress {
    pub fn new(unlisted: fn(u32) -> bool) -> Self {
        Self {
            watching: false,
            unlisted,
            known: BTreeMap::new(),
            acts: HashMap::new(),
            news: HashMap::new(),
            items: BTreeMap::new(),
            owed: BTreeSet::new(),
        }
    }

    /// Fora da partida: a próxima leitura é o ponto de partida, e não novidade.
    pub fn leave(&mut self) {
        self.known.clear();
        self.news.clear();
        self.items.clear();
        self.owed.clear();
    }

    /// Uma leitura dos itens de entrega única. Devolve o que a pessoa acaba de receber, e o que o jogo tem de lhe dar.
    pub fn items(
        &mut self,
        all: Vec<(u32, bool)>,
        mut name: impl FnMut(u32) -> String,
    ) -> (Vec<HashMap<String, Value>>, Vec<u32>) {
        let mut news = Vec::new();
        for (id, got) in all {
            let old = self.items.insert(id, got);
            // O que veio de um amigo não volta como novidade.
            let given = got && self.owed.remove(&id);
            if old == Some(false) && got && !given && self.watching {
                news.push(HashMap::from([
                    ("key".into(), string_value(&item_key(id))),
                    ("kind".into(), string_value("loot")),
                    ("name".into(), string_value(&name(id))),
                    ("state".into(), number(1)),
                ]));
            }
        }
        (news, self.owed.iter().copied().collect())
    }

    /// Um item de um amigo: `Some(true)` = a pessoa já o tem, `Some(false)` = este jogo não o tem, `None` = está a caminho.
    fn item(&mut self, key: &str) -> Option<bool> {
        let id = key.strip_prefix("item:").and_then(|n| n.parse().ok());
        let Some(id) = id.filter(|id| item_key(*id) == key) else {
            return Some(false);
        };
        if self.items.is_empty() {
            return None; // ainda não foram lidos
        }
        match self.items.get(&id) {
            Some(false) => {
                self.owed.insert(id);
                None
            }
            got => Some(got.is_some()),
        }
    }

    /// O jogo diz com palavras o que cada marca é. Só pergunta das que acabou de conhecer.
    pub fn learn(&mut self, marks: &[Mark], mut act: impl FnMut(u32) -> Option<(Act, String)>) {
        for mark in marks.iter().filter(|m| !self.known.contains_key(&m.id)) {
            if let Some(told) = act(mark.id) {
                self.acts.insert(mark.id, told);
            }
        }
    }

    fn fields(&self, mark: &Mark) -> HashMap<String, Value> {
        let mut fields = mark.fields();
        if let Some((act, detail)) = self.acts.get(&mark.id) {
            fields.insert("act".into(), string_value(act.word()));
            fields.insert("detail".into(), string_value(detail));
            if *act == Act::Back {
                fields.insert("kind".into(), string_value("back"));
            }
        }
        fields
    }

    fn is_back(&self, id: u32) -> bool {
        matches!(self.acts.get(&id), Some((Act::Back, _)))
    }

    /// Uma leitura. Devolve o que acaba de acontecer. Uma marca que ainda não conhecíamos (o mapa dela carregou agora) não é novidade.
    pub fn read(&mut self, marks: Vec<Mark>, now: i64) -> Vec<HashMap<String, Value>> {
        let mut news = Vec::new();
        self.news.retain(|_, at| now - *at < ON_THE_WAY_MS);
        for mark in marks {
            let old = self.known.get(&mark.id).map(|m| m.on);
            if old == Some(false) && mark.on && self.watching && !self.is_back(mark.id) {
                news.push(self.fields(&mark));
                self.news.insert(mark.id, now);
            }
            self.known.insert(mark.id, mark);
        }
        news
    }

    pub fn catalog(&self) -> Value {
        let marks = self.known.values().map(|m| {
            let mut fields = self.fields(m);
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

    pub fn sort(&mut self, marks: &[CoopProgressMark]) -> Asked {
        let mut all = Asked::default();
        for m in marks {
            if m.key.starts_with("item:") {
                match self.item(&m.key).filter(|_| m.state == 1) {
                    Some(true) => all.applied.push(m.key.clone()),
                    Some(false) => all.refused.push(m.key.clone()),
                    None => {} // a sala pergunta de novo
                }
                continue;
            }
            let id = m.key.strip_prefix("flag:");
            let id = id.and_then(|n| n.parse::<u32>().ok());
            let id = id.filter(|id| key(*id) == m.key && m.state <= 1);
            match id.map(|id| (id, self.known.get(&id))) {
                Some((id, known)) if known.is_some() || (self.unlisted)(id) => {
                    // Uma volta ligada é a que se pode pedir, e não a que já foi feita.
                    if m.state == 0 || known.is_some_and(|k| k.on && !self.is_back(id)) {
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
            ..CoopProgressMark::default()
        };
        all.iter().map(one).collect()
    }

    #[test]
    fn what_was_done_goes_with_the_mark() {
        let mut p = Progress {
            watching: true,
            ..Progress::new(|_| false)
        };
        let door = |id| (id == 1).then(|| (Act::Door, "Torre".to_string()));
        let all = |on| vec![mark(1, on), mark(2, on)];
        p.learn(&all(false), door);
        p.read(all(false), 1);
        let news = p.read(all(true), 1);
        assert_eq!(news[0]["act"], string_value("door"));
        assert_eq!(news[0]["detail"], string_value("Torre"));
        assert!(!news[1].contains_key("act"), "o jogo não disse");
    }

    #[test]
    fn a_return_is_offered_and_asked_for_but_is_never_news() {
        let mut p = Progress {
            watching: true,
            ..Progress::new(|_| false)
        };
        let back = |on| vec![mark(7, on)];
        p.learn(&back(false), |_| Some((Act::Back, "Capítulo 2".into())));
        p.read(back(false), 1);
        assert!(p.read(back(true), 1).is_empty());
        let Some(Kind::ListValue(all)) = p.catalog().kind else {
            panic!("sem lista")
        };
        let Some(Kind::MapValue(one)) = &all.values[0].kind else {
            panic!("sem campos")
        };
        assert_eq!(one.fields["kind"], string_value("back"));
        assert_eq!(one.fields["detail"], string_value("Capítulo 2"));
        assert_eq!(one.fields["state"], number(1));
        assert_eq!(p.sort(&asked(&[("flag:7", 1)])).wanted, [7]);
    }

    #[test]
    fn only_what_happens_while_playing_is_news() {
        let mut p = Progress {
            watching: true,
            ..Progress::new(|id| id == 63_100_251)
        };
        assert!(p.read(vec![mark(14_000_800, true)], 1).is_empty());
        assert!(
            p.read(vec![mark(64_000_250, true)], 1).is_empty(),
            "mapa novo"
        );
        p.read(vec![mark(13_000_800, false)], 1);
        p.learn(&[mark(13_000_800, true)], |_| {
            panic!("já era conhecida, e sem palavras")
        });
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
    fn an_item_goes_once_to_each_player() {
        let mut p = Progress {
            watching: true,
            ..Progress::new(|_| false)
        };
        let name = |id| format!("item {id}");
        let ask = |id: u32| asked(&[(&format!("item:{id}"), 1)]);
        assert_eq!(p.sort(&ask(7)), Asked::default(), "ainda não leu");
        assert!(
            p.items(vec![(7, false), (8, true), (9, false)], name)
                .0
                .is_empty()
        );
        // Já o tem; não existe neste jogo; número que não é número.
        assert_eq!(p.sort(&ask(8)).applied, ["item:8"]);
        assert_eq!(p.sort(&ask(5)).refused, ["item:5"]);
        assert_eq!(p.sort(&asked(&[("item:07", 1)])).refused, ["item:07"]);
        // A caminho, quantas vezes a sala perguntar. Entregue, não volta como novidade e não sai de novo.
        assert_eq!(p.sort(&ask(7)), Asked::default());
        p.sort(&ask(7));
        assert_eq!(p.items(vec![(7, false)], name), (vec![], vec![7]));
        assert_eq!(p.items(vec![(7, true)], name), (vec![], vec![]));
        assert_eq!(p.sort(&ask(7)).applied, ["item:7"]);
        // O que ela mesma pega, os outros também recebem.
        let (news, owed) = p.items(vec![(9, true)], name);
        assert_eq!(news[0]["key"], string_value("item:9"));
        assert_eq!(news[0]["kind"], string_value("loot"));
        assert!(owed.is_empty());
        // Outra partida: começa do zero.
        p.leave();
        assert!(p.items(vec![(9, true)], name).0.is_empty());
    }

    #[test]
    fn what_came_from_a_friend_is_checked_and_not_told_back() {
        let mut p = Progress {
            watching: true,
            ..Progress::new(|id| id == 63_100_251)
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
