//! O progresso pelas seis formas (CONTRACTS §26.8), para o jogo que publica a lista inteira dele. O adaptador lê o save e escreve nele
//! ([`crate::Engine::lines`] e [`crate::Engine::write`]); aqui se descobre o que mudou jogando, se confere o que veio de fora e se cuida de
//! não repetir. Quem decide um conflito é o host C#. As marcas antigas ([`crate::Mark`]) continuam ao lado, sem mudar nada.

use std::collections::{BTreeMap, HashMap, VecDeque};

use mb_shim::link::string_value;
use mb_shim::v1::{CoopProgressMark, CoopProgressMember, Value, ValueMap, value::Kind};

use crate::ally::{Ally, AllyState};
use crate::progress::list;

/// O aviso e a lista vão por caminhos diferentes: se a lista chegasse antes já com a novidade, a sala a tomaria por antiga.
const ON_THE_WAY_MS: i64 = 3_000;
/// Depois disto uma cena segura começa sozinha: a sala, que espera menos, não respondeu.
const HELD_MS: i64 = 90_000;
/// Quantos pedidos de soma se lembram, para o repetido não somar de novo.
const MOST_ONCE: usize = 1_024;

/// Alguém de um grupo.
#[derive(Clone, Debug, Default, PartialEq, Eq, serde::Serialize, serde::Deserialize)]
pub struct Member {
    /// O mesmo em todos os computadores.
    pub id: String,
    pub name: String,
    /// `in`, `out`, ou como ele está, nas palavras de [`AllyState`].
    pub state: String,
    /// De quem ele é; vazio = de ninguém em especial.
    pub owner: String,
}

impl Member {
    /// O aliado que a sala já segue, como membro de um grupo.
    pub fn of(ally: &Ally, id: &str, name: &str) -> Self {
        Self::with(ally.state, id, name)
    }

    pub fn with(state: AllyState, id: &str, name: &str) -> Self {
        Self {
            id: id.into(),
            name: name.into(),
            state: state.name().into(),
            owner: String::new(),
        }
    }

    fn same(a: &[Self], b: &[Self]) -> bool {
        let fits = |x: &Self| {
            b.iter()
                .any(|y| (&x.id, &x.state, &x.owner) == (&y.id, &y.state, &y.owner))
        };
        a.len() == b.len() && a.iter().all(fits)
    }
}

/// Como uma coisa está no save.
#[derive(Clone, Debug, PartialEq, serde::Serialize, serde::Deserialize)]
pub enum Now {
    Mark(bool),
    /// `round`: cresce quando a sala volta a um ponto anterior da história, e recomeça do zero com ela. `last`: a última etapa.
    Stage {
        round: u32,
        state: u32,
        last: u32,
    },
    /// Entregue a esta pessoa?
    Grant(bool),
    /// O caminho tomado; vazio = ainda nenhum.
    Choice {
        taken: String,
        /// O nome de cada caminho para o jogo, e o de mostrar.
        paths: Vec<(String, String)>,
    },
    Value {
        now: i64,
        low: i64,
        high: i64,
    },
    Group(Vec<Member>),
}

impl Now {
    /// Uma etapa a partir do lugar de [`crate::chapter_at`].
    pub fn at(place: u32, last: u32) -> Self {
        let (round, state) = crate::chapter::split(place);
        Self::Stage { round, state, last }
    }

    fn shape(&self) -> &'static str {
        match self {
            Self::Mark(_) => "mark",
            Self::Stage { .. } => "stage",
            Self::Grant(_) => "grant",
            Self::Choice { .. } => "choice",
            Self::Value { .. } => "value",
            Self::Group(_) => "group",
        }
    }
}

/// Quando algo vindo de fora passa a valer aqui.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, serde::Serialize, serde::Deserialize)]
pub enum When {
    #[default]
    Now,
    Reload,
    /// Quando a pessoa chegar lá.
    There,
    /// Só no mundo de quem hospeda.
    Never,
}

impl When {
    fn word(self) -> &'static str {
        match self {
            Self::Now => "now",
            Self::Reload => "reload",
            Self::There => "there",
            Self::Never => "never",
        }
    }
}

/// O assunto, para a pessoa ligar e desligar.
#[derive(Clone, Copy, Debug, PartialEq, Eq, serde::Serialize, serde::Deserialize)]
pub enum Topic {
    World,
    Boss,
    Main,
    Side,
    Karma,
    Reputation,
    Allies,
    Items,
}

impl Topic {
    fn word(self) -> &'static str {
        match self {
            Self::World => "world",
            Self::Boss => "boss",
            Self::Main => "main",
            Self::Side => "side",
            Self::Karma => "karma",
            Self::Reputation => "reputation",
            Self::Allies => "allies",
            Self::Items => "items",
        }
    }
}

/// Uma linha da lista do progresso.
#[derive(Clone, Debug, PartialEq, serde::Serialize, serde::Deserialize)]
pub struct Line {
    /// Igual em todos os computadores com a mesma versão do jogo. `flag:` e `item:` no começo são das marcas antigas.
    pub key: String,
    pub topic: Topic,
    /// O nome que o jogo mostra; vazio = divide sem avisar.
    pub name: String,
    pub now: Now,
    pub apply: When,
    /// O que precisa estar feito antes: `chave`, `chave=etapa` ou `chave=caminho`.
    pub needs: Vec<String>,
    /// O que esta escolha fecha.
    pub closes: Vec<String>,
    /// A cena que a pessoa precisa ter visto para o nome aparecer; vazio = pode mostrar.
    pub seen: String,
    /// Numa etapa: o jogo sabe ir direto, sem passar pelas do meio.
    pub jump: bool,
    /// Só começa com todos prontos (uma cena, a porta de um chefe). `Some(true)` = a pessoa chegou, e o jogo a segura até um
    /// [`To::Begin`]. Só se segura com a sala aberta; ao fim dela, o adaptador a solta.
    pub together: Option<bool>,
}

impl Line {
    pub fn new(key: impl Into<String>, topic: Topic, name: impl Into<String>, now: Now) -> Self {
        Self {
            key: key.into(),
            topic,
            name: name.into(),
            now,
            apply: When::Now,
            needs: Vec::new(),
            closes: Vec::new(),
            seen: String::new(),
            jump: false,
            together: None,
        }
    }

    fn fields(&self) -> HashMap<String, Value> {
        let kind = match (&self.now, self.topic) {
            (Now::Grant(_), _) => "loot",
            // Um programa de antes das formas não as conhece, e deixa a linha de fora.
            (Now::Choice { .. } | Now::Value { .. } | Now::Group(_), _) => self.now.shape(),
            (_, Topic::World | Topic::Items) => "world",
            _ => "milestone",
        };
        let texts = |all: &[String]| list(all.iter().map(|t| string_value(t)).collect());
        let mut f = HashMap::from([
            ("key".into(), string_value(&self.key)),
            ("kind".into(), string_value(kind)),
            ("shape".into(), string_value(self.now.shape())),
            ("topic".into(), string_value(self.topic.word())),
            ("name".into(), string_value(&self.name)),
            ("apply".into(), string_value(self.apply.word())),
        ]);
        if !self.needs.is_empty() {
            f.insert("needs".into(), texts(&self.needs));
        }
        if !self.closes.is_empty() {
            f.insert("closes".into(), texts(&self.closes));
        }
        if !self.seen.is_empty() {
            f.insert("seen".into(), string_value(&self.seen));
        }
        if self.jump {
            f.insert("jump".into(), flag(true));
        }
        if let Some(ready) = self.together {
            f.insert("together".into(), flag(true));
            f.insert("ready".into(), flag(ready));
        }
        match &self.now {
            Now::Mark(on) | Now::Grant(on) => {
                f.insert("state".into(), whole(i64::from(*on)));
            }
            Now::Stage { round, state, last } => {
                f.insert("round".into(), whole(i64::from(*round)));
                f.insert("state".into(), whole(i64::from(*state)));
                f.insert("max".into(), whole(i64::from(*last)));
            }
            Now::Choice { taken, paths } => {
                f.insert("choice".into(), string_value(taken));
                f.insert("state".into(), whole(i64::from(!taken.is_empty())));
                let paths = paths.iter().map(|(id, name)| {
                    map([
                        ("id".into(), string_value(id)),
                        ("name".into(), string_value(name)),
                    ])
                });
                f.insert("paths".into(), list(paths.collect()));
            }
            Now::Value { now, low, high } => {
                f.insert("value".into(), whole(*now));
                f.insert("low".into(), whole(*low));
                f.insert("high".into(), whole(*high));
            }
            Now::Group(all) => {
                f.insert("members".into(), members(all));
            }
        }
        f
    }
}

fn whole(v: i64) -> Value {
    Value {
        kind: Some(Kind::IntValue(v)),
    }
}

fn flag(v: bool) -> Value {
    Value {
        kind: Some(Kind::BoolValue(v)),
    }
}

fn map<const N: usize>(fields: [(String, Value); N]) -> Value {
    Value {
        kind: Some(Kind::MapValue(ValueMap {
            fields: fields.into(),
        })),
    }
}

fn members(all: &[Member]) -> Value {
    let one = |m: &Member| {
        map([
            ("id".into(), string_value(&m.id)),
            ("name".into(), string_value(&m.name)),
            ("state".into(), string_value(&m.state)),
            ("owner".into(), string_value(&m.owner)),
        ])
    };
    list(all.iter().map(one).collect())
}

/// O que gravar numa linha. Já conferido: a linha existe, a etapa e o caminho são dela, e o save ainda não está assim.
#[derive(Clone, Debug, PartialEq)]
pub struct Write {
    pub key: String,
    pub to: To,
    /// Já era assim no mundo de quem hospeda: o jogo não paga por isso.
    pub old: bool,
}

#[derive(Clone, Debug, PartialEq)]
pub enum To {
    /// Faça a marca, ou entregue o item.
    Done,
    Stage {
        round: u32,
        state: u32,
    },
    Choice(String),
    /// Solte a cena que está segura. O que ela mudar no save é novidade daqui.
    Begin,
    /// Some isto, sem sair dos limites do jogo.
    Add(i64),
    Group(Vec<Member>),
}

/// O que pedir ao jogo, e o que já tem resposta.
#[derive(Debug, Default, PartialEq)]
pub struct Sorted {
    pub writes: Vec<Write>,
    pub applied: Vec<String>,
    pub refused: Vec<String>,
    /// De cada soma, o nome dela.
    once: HashMap<String, String>,
}

#[derive(Default)]
pub struct Campaign {
    known: BTreeMap<String, Line>,
    /// O que virou novidade, quando, e como estava antes.
    news: HashMap<String, (i64, Line)>,
    once: VecDeque<String>,
    /// As cenas que o jogo daqui segura, e desde quando.
    held: HashMap<String, i64>,
}

impl Campaign {
    /// Fora da partida: a próxima leitura é o ponto de partida.
    pub fn leave(&mut self) {
        self.known.clear();
        self.news.clear();
        self.held.clear();
    }

    /// As cenas seguras há tempo demais.
    pub fn overdue(&mut self, now: i64) -> Vec<Write> {
        let late = self.held.extract_if(|_, at| now - *at >= HELD_MS);
        let begin = |(key, _)| Write {
            key,
            to: To::Begin,
            old: false,
        };
        late.map(begin).collect()
    }

    pub fn has(&self, key: &str) -> bool {
        self.known.contains_key(key)
    }

    /// Uma leitura. Devolve o que a pessoa acaba de fazer. Uma linha que ainda não se conhecia não é novidade.
    pub fn read(
        &mut self,
        lines: Vec<Line>,
        watching: bool,
        now: i64,
    ) -> Vec<HashMap<String, Value>> {
        self.news.retain(|_, (at, _)| now - *at < ON_THE_WAY_MS);
        let mut news = Vec::new();
        for line in lines {
            let holds = line.together == Some(true) && watching;
            if holds != self.held.contains_key(&line.key) {
                news.push(HashMap::from([
                    ("key".into(), string_value(&line.key)),
                    ("ready".into(), flag(holds)),
                ]));
                if holds {
                    self.held.insert(line.key.clone(), now);
                } else {
                    self.held.remove(&line.key);
                }
            }
            if let Some(old) = self.known.get(&line.key)
                && watching
                && let Some(told) = changed(old, &line)
            {
                news.push(told);
                let before = old.clone();
                self.news.insert(line.key.clone(), (now, before));
            }
            self.known.insert(line.key.clone(), line);
        }
        news
    }

    /// A lista, como a sala a deve ver agora.
    pub fn catalog(&self) -> Vec<Value> {
        let one = |line: &Line| {
            // Um valor e um grupo valem pelo que são agora: a sala soma as mudanças, e não a lista.
            let shown = match (&line.now, self.news.get(&line.key)) {
                (Now::Mark(_) | Now::Stage { .. } | Now::Grant(_), Some((_, before))) => before,
                _ => line,
            };
            Value {
                kind: Some(Kind::MapValue(ValueMap {
                    fields: shown.fields(),
                })),
            }
        };
        self.known.values().map(one).collect()
    }

    /// Confere os pedidos da sala. Vem de outro computador: o que não faz sentido é recusado.
    pub fn sort(&self, marks: &[&CoopProgressMark]) -> Sorted {
        let mut all = Sorted::default();
        for m in marks {
            let key = m.key.clone();
            let Some(line) = self.known.get(&m.key) else {
                all.refused.push(key);
                continue;
            };
            // `Some(None)` = já está assim.
            let to = match &line.now {
                Now::Mark(false) if m.state == 1 && line.together == Some(true) => {
                    Some(Some(To::Begin))
                }
                Now::Mark(on) | Now::Grant(on) => (m.state == 1).then(|| (!on).then_some(To::Done)),
                Now::Stage { round, state, last } => (1..=*last).contains(&m.state).then(|| {
                    let ahead = (m.round, m.state) > (*round, *state);
                    ahead.then_some(To::Stage {
                        round: m.round,
                        state: m.state,
                    })
                }),
                Now::Choice { taken, paths } => {
                    let fine = paths.iter().any(|(id, _)| *id == m.choice);
                    // Um caminho tomado não se troca.
                    let free = taken.is_empty() || *taken == m.choice;
                    (fine && free).then(|| taken.is_empty().then(|| To::Choice(m.choice.clone())))
                }
                Now::Value { .. } => (m.delta != 0 && !m.once.is_empty()).then(|| {
                    let new = !self.once.contains(&m.once);
                    new.then_some(To::Add(m.delta))
                }),
                Now::Group(here) => {
                    let there: Vec<_> = m.members.iter().map(member).collect();
                    let fine = there.iter().all(|m| !m.id.is_empty());
                    fine.then(|| (!Member::same(here, &there)).then_some(To::Group(there)))
                }
            };
            match to.filter(|_| line.apply != When::Never) {
                None => all.refused.push(key),
                Some(None) => all.applied.push(key),
                Some(Some(to)) => {
                    if matches!(to, To::Add(_)) {
                        all.once.insert(key.clone(), m.once.clone());
                    }
                    all.writes.push(Write {
                        key,
                        to,
                        old: m.old,
                    });
                }
            }
        }
        all
    }

    /// O jogo gravou (verdadeiro) ou ainda não pôde. O que nós gravamos não vira novidade.
    pub fn done(&mut self, sorted: &mut Sorted, done: &[bool]) {
        for (w, on) in std::mem::take(&mut sorted.writes).into_iter().zip(done) {
            if !on {
                continue; // a sala pede de novo
            }
            if let Some(line) = self.known.get_mut(&w.key) {
                match (&mut line.now, w.to) {
                    (Now::Mark(on) | Now::Grant(on), To::Done) => *on = true,
                    (Now::Stage { round, state, .. }, To::Stage { round: r, state: s }) => {
                        (*round, *state) = (r, s);
                    }
                    (Now::Choice { taken, .. }, To::Choice(path)) => *taken = path,
                    (Now::Value { now, low, high }, To::Add(by)) => {
                        *now = now.saturating_add(by).max(*low).min(*high);
                    }
                    (Now::Group(here), To::Group(all)) => *here = all,
                    _ => {}
                }
            }
            if let Some(once) = sorted.once.remove(&w.key) {
                if self.once.len() >= MOST_ONCE {
                    self.once.pop_front();
                }
                self.once.push_back(once);
            }
            sorted.applied.push(w.key);
        }
    }
}

fn member(m: &CoopProgressMember) -> Member {
    Member {
        id: m.id.clone(),
        name: m.name.clone(),
        state: m.state.clone(),
        owner: m.owner.clone(),
    }
}

/// O que contar à sala. O que voltou atrás é um save anterior, e não algo feito; só um valor desce jogando.
fn changed(old: &Line, new: &Line) -> Option<HashMap<String, Value>> {
    let mut told = new.fields();
    told.remove("ready"); // num aviso, é o de quem chegou a uma cena
    match (&old.now, &new.now) {
        (Now::Mark(false), Now::Mark(true)) | (Now::Grant(false), Now::Grant(true)) => {}
        (
            Now::Stage { round, state, .. },
            Now::Stage {
                round: r, state: s, ..
            },
        ) if (r, s) > (round, state) => {}
        (Now::Choice { taken, .. }, Now::Choice { taken: path, .. })
            if taken.is_empty() && !path.is_empty() => {}
        (Now::Value { now, .. }, Now::Value { now: n, .. }) if now != n => {
            told.insert("delta".into(), whole(n.saturating_sub(*now)));
        }
        (Now::Group(a), Now::Group(b)) if !Member::same(a, b) => {}
        _ => return None,
    }
    Some(told)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn value(now: i64) -> Now {
        Now::Value {
            now,
            low: 0,
            high: 100,
        }
    }

    fn lines(boss: bool, place: u32, taken: &str, karma: i64, ally: AllyState) -> Vec<Line> {
        let paths = ["poupar", "matar"].map(|p| (p.to_string(), p.to_uppercase()));
        let story = Now::at(place, 16);
        vec![
            Line::new("chefe", Topic::Boss, "Chefe", Now::Mark(boss)),
            Line {
                jump: true,
                ..Line::new("capitulo", Topic::Main, "Capítulo", story)
            },
            Line {
                closes: vec!["vinganca".into()],
                needs: vec!["chefe".into()],
                ..Line::new(
                    "destino",
                    Topic::Main,
                    "O destino",
                    Now::Choice {
                        taken: taken.into(),
                        paths: paths.into(),
                    },
                )
            },
            Line::new("karma", Topic::Karma, "Karma", value(karma)),
            Line::new(
                "grupo",
                Topic::Allies,
                "Grupo",
                Now::Group(vec![Member::with(ally, "ana", "Ana")]),
            ),
        ]
    }

    fn ask(key: &str) -> CoopProgressMark {
        CoopProgressMark {
            key: key.into(),
            state: 1,
            ..Default::default()
        }
    }

    fn start() -> Campaign {
        let mut c = Campaign::default();
        let first = c.read(lines(false, 3, "", 50, AllyState::Following), true, 0);
        assert!(first.is_empty(), "a primeira leitura é o ponto de partida");
        c
    }

    #[test]
    fn what_changes_while_playing_is_told_in_each_shape() {
        let mut c = start();
        let news = c.read(lines(true, 4, "matar", 45, AllyState::Dead), true, 10);
        let by = |key: &str| {
            let one = news.iter().find(|n| n["key"] == string_value(key));
            one.unwrap_or_else(|| panic!("sem {key}"))
        };
        assert_eq!(news.len(), 5);
        assert_eq!(by("chefe")["kind"], string_value("milestone"));
        assert_eq!(by("capitulo")["state"], whole(4));
        assert_eq!(by("destino")["choice"], string_value("matar"));
        assert_eq!(by("karma")["delta"], whole(-5));
        assert!(by("grupo").contains_key("members"));
        // Nada mudou: nada a contar. E um save anterior não é algo feito, fora o valor, que desce jogando.
        assert!(
            c.read(lines(true, 4, "matar", 45, AllyState::Dead), true, 20)
                .is_empty()
        );
        let back = c.read(lines(false, 3, "", 45, AllyState::Dead), true, 30);
        assert!(back.is_empty(), "{back:?}");
        c.leave();
        assert!(
            c.read(lines(true, 5, "matar", 9, AllyState::Dead), true, 40)
                .is_empty()
        );
    }

    #[test]
    fn a_new_round_is_ahead_of_any_chapter() {
        let mut c = start();
        let news = c.read(
            lines(
                false,
                crate::chapter::at(1, 2),
                "",
                50,
                AllyState::Following,
            ),
            true,
            10,
        );
        assert_eq!(news.len(), 1);
        assert_eq!(
            (&news[0]["round"], &news[0]["state"]),
            (&whole(1), &whole(2))
        );
        let old = CoopProgressMark {
            state: 9,
            ..ask("capitulo")
        };
        assert_eq!(c.sort(&[&old]).applied, ["capitulo"], "já passou disso");
    }

    #[test]
    fn what_comes_from_outside_is_checked_written_once_and_not_told_back() {
        let mut c = start();
        let stage = CoopProgressMark {
            state: 7,
            ..ask("capitulo")
        };
        let path = |p: &str| CoopProgressMark {
            choice: p.into(),
            ..ask("destino")
        };
        let add = CoopProgressMark {
            delta: 80,
            once: "a:1".into(),
            ..ask("karma")
        };
        let group = CoopProgressMark {
            members: vec![CoopProgressMember {
                id: "ana".into(),
                state: "dead".into(),
                ..Default::default()
            }],
            ..ask("grupo")
        };
        let good = path("poupar");
        let mut all = c.sort(&[&ask("chefe"), &stage, &good, &add, &group]);
        assert_eq!((all.writes.len(), all.refused.len()), (5, 0));
        assert_eq!(all.writes[1].to, To::Stage { round: 0, state: 7 });
        c.done(&mut all, &[true; 5]);
        assert_eq!(all.applied.len(), 5);
        // O valor parou no limite do jogo.
        let after = lines(true, 7, "poupar", 100, AllyState::Dead);
        assert!(
            c.read(after, true, 10).is_empty(),
            "não volta como novidade"
        );
        // Repetido, não soma de novo nem grava de novo.
        let again = c.sort(&[&ask("chefe"), &stage, &good, &add, &group]);
        assert_eq!((again.applied.len(), again.writes.len()), (5, 0));
        // Um caminho não se troca; o que não existe não entra.
        let far = CoopProgressMark {
            state: 17,
            ..ask("capitulo")
        };
        let bad = c.sort(&[
            &path("matar"),
            &path("fugir"),
            &far,
            &ask("karma"),
            &ask("x"),
        ]);
        assert_eq!((bad.refused.len(), bad.applied.len()), (5, 0));
    }

    #[test]
    fn what_the_game_could_not_write_is_asked_again() {
        let mut c = start();
        let mut all = c.sort(&[&ask("chefe")]);
        c.done(&mut all, &[false]);
        assert!(all.applied.is_empty() && all.refused.is_empty());
        assert_eq!(c.sort(&[&ask("chefe")]).writes.len(), 1);
    }

    #[test]
    fn a_line_for_the_host_only_is_never_written() {
        let mut c = Campaign::default();
        let line = Line {
            apply: When::Never,
            ..Line::new("cena", Topic::Main, "", Now::Mark(false))
        };
        c.read(vec![line], true, 0);
        assert_eq!(c.sort(&[&ask("cena")]).refused, ["cena"]);
    }

    /// O que um jogo conta, como chega ao outro.
    fn sent(news: &HashMap<String, Value>) -> CoopProgressMark {
        let Some(Kind::StringValue(key)) = &news["key"].kind else {
            panic!("sem chave");
        };
        ask(key)
    }

    #[test]
    fn two_worlds_the_scene_waits_for_the_place_and_comes_once() {
        let world = |scene, ready| {
            let line = Line::new("cena", Topic::Main, "A cripta", Now::Mark(scene));
            let together = Some(ready);
            vec![Line { together, ..line }]
        };
        let (mut a, mut b) = (Campaign::default(), Campaign::default());
        a.read(world(false, false), true, 0);
        b.read(world(false, false), true, 0);
        let fields = b.known["cena"].fields();
        assert_eq!(
            (&fields["together"], &fields["ready"]),
            (&flag(true), &flag(false))
        );

        let news = a.read(world(true, false), true, 10);
        let mark = sent(&news[0]);
        // Longe, ou carregando: o jogo de B diz que ainda não, e nada se perde.
        for _ in 0..3 {
            let mut all = b.sort(&[&mark]);
            b.done(&mut all, &[false]);
            assert!(all.applied.is_empty() && all.refused.is_empty());
        }
        let mut all = b.sort(&[&mark]);
        b.done(&mut all, &[true]);
        assert_eq!(all.applied, ["cena"]);
        assert!(
            b.read(world(true, false), true, 20).is_empty(),
            "não volta para A"
        );
        assert!(b.sort(&[&mark]).writes.is_empty(), "nem se repete");
    }

    #[test]
    fn a_scene_is_held_until_the_room_lets_it_begin() {
        let scene = |done, held| {
            let line = Line::new("cena", Topic::Main, "", Now::Mark(done));
            let together = Some(held);
            vec![Line { together, ..line }]
        };
        let ready = |on| {
            HashMap::from([
                ("key".into(), string_value("cena")),
                ("ready".into(), flag(on)),
            ])
        };
        let mut c = Campaign::default();
        assert!(c.read(scene(false, false), true, 0).is_empty());
        assert_eq!(c.read(scene(false, true), true, 10), [ready(true)]);
        assert!(
            c.read(scene(false, true), true, 20).is_empty(),
            "uma vez só"
        );
        let mut all = c.sort(&[&ask("cena")]);
        assert_eq!(all.writes[0].to, To::Begin);
        c.done(&mut all, &[true]);
        // Ela começou: o que muda é novidade, para quem não estava lá.
        let news = c.read(scene(true, false), true, 30);
        assert_eq!((news.len(), &news[0]), (2, &ready(false)));
        assert_eq!(news[1]["state"], whole(1));

        // A sala nunca respondeu.
        c.leave();
        c.read(scene(false, true), true, 40);
        assert!(c.overdue(40 + HELD_MS - 1).is_empty());
        assert_eq!(c.overdue(40 + HELD_MS)[0].to, To::Begin);
    }

    #[test]
    fn the_list_waits_for_the_news() {
        let mut c = start();
        let state = |c: &Campaign| match &c.catalog()[1].kind {
            Some(Kind::MapValue(m)) => (m.fields["key"].clone(), m.fields["state"].clone()),
            _ => panic!("sem campos"),
        };
        let done = || lines(true, 3, "", 50, AllyState::Following);
        c.read(done(), true, 10);
        assert_eq!(state(&c), (string_value("chefe"), whole(0)));
        c.read(done(), true, 10 + ON_THE_WAY_MS);
        assert_eq!(state(&c), (string_value("chefe"), whole(1)));
    }
}
