//! # mb-vr-rules
//!
//! As regras de gestos que os projetos mandam ao jogo (CONTRACTS §27.6). Não conhece jogo, protocolo nem headset.
//!
//! ```text
//!  RuleSpec (o que o projeto pediu) ─► [Rules::build: confere e ordena] ─► Slot ─► [Reader: a cada quadro] ─► Fired
//! ```
//!
//! Uma regra muda um gesto padrão do jogo (`gesture`) ou cria um gesto num lugar do corpo (`place` ou `at`). A ação é uma
//! do jogo, `none` (nada) ou vazia (evento para o projeto).
//!
//! **Quem ganha:** a prioridade maior; no empate, quem chegou primeiro. Uma regra sempre ganha do gesto padrão no mesmo
//! aperto. A que perde fica esperando: volta a valer quando a outra sai.
//!
//! **O que nenhuma regra alcança:** menu, pausa, voltar, sair do veículo e recentralizar. Os botões do polegar e o de menu não
//! existem para as regras ([`Button`]), os gestos com essas ações não mudam ([`PROTECTED`]), e com [`Frame::playing`] falso
//! nenhuma regra sai nem segura botão.
//!
//! O [`Reader`] não aloca nem espera. Espaço e mãos são os do `mb-gesture`.

mod body;
mod protocol;
mod reader;
mod slot;

pub use body::{Body, Fit, PLACES, Spot};
pub use mb_gesture::Hand;
pub use reader::{Fired, Frame, HandFrame, Out, Reader};
pub use slot::{Follow, Slot};

use std::sync::atomic::{AtomicU64, Ordering};

/// Regras de um projeto.
pub const MAX_RULES: usize = 32;
/// Regras de todos os projetos juntos.
pub const MAX_TOTAL: usize = 64;
/// Ação que não faz nada: desliga o gesto.
pub const NONE: &str = "none";
pub const EVENT: &str = "vr.rule";
/// Sem elas o jogador fica preso: um gesto padrão com uma destas ações não muda nem desliga.
pub const PROTECTED: [&str; 6] = [
    "menu",
    "pause",
    "back",
    "vehicle.exit",
    "recenter",
    "vr.off",
];

const MAX_NAME: usize = 64;
const DEFAULT_HOLD_MS: u32 = 500;
const DEFAULT_DISTANCE: f32 = 0.3;
const DEFAULT_RADIUS: f32 = 0.15;
const PRIORITY: i32 = 100;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum RuleHand {
    #[default]
    Any,
    Left,
    Right,
    /// A direita; a esquerda no modo canhoto.
    Main,
    Other,
}

/// Só os que uma regra pode tomar do jogo. Os do polegar e o de menu são sempre do jogador.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Button {
    /// Lateral, do dedo médio.
    #[default]
    Grip,
    Trigger,
    /// Apertar o analógico.
    Stick,
}

impl Button {
    pub const ALL: [Button; 3] = [Button::Grip, Button::Trigger, Button::Stick];

    pub fn bit(self) -> u8 {
        1 << self as u8
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum When {
    #[default]
    Press,
    /// Apertado no lugar por `hold_ms`.
    Hold,
    /// Soltou, sem que um `Hold` ou `Move` do mesmo lugar tenha saído antes.
    Release,
    /// Com o botão apertado, levou a mão a `distance` metros de onde apertou.
    Move,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Anchor {
    /// A partir dos olhos, virado para onde o corpo está. Olhar para o lado não move o lugar.
    #[default]
    Body,
    /// Preso à cabeça: gira com ela.
    Head,
    /// Preso ao punho da outra mão.
    OtherHand,
}

/// Uma regra como o projeto a escreveu. Zeros e vazios = o padrão.
#[derive(Debug, Clone, PartialEq, Default)]
pub struct RuleSpec {
    pub name: String,
    /// Gesto padrão do jogo a mudar. Vazio = gesto novo, em `place` ou `at`.
    pub gesture: String,
    /// Ação do jogo, [`NONE`] ou vazio (evento).
    pub action: String,
    pub priority: i32,
    pub hand: RuleHand,
    pub button: Button,
    pub when: When,
    /// Um dos nomes de [`PLACES`].
    pub place: String,
    pub anchor: Anchor,
    /// Direita, cima e frente, em metros a partir da âncora. No modo canhoto, direita e esquerda se invertem.
    pub at: Option<[f32; 3]>,
    pub radius: f32,
    pub hold_ms: u32,
    pub distance: f32,
}

/// O que o jogo sabe fazer.
#[derive(Debug, Clone, PartialEq, Default)]
pub struct Catalog {
    pub actions: Vec<String>,
    /// Gestos padrão, com a ação de cada um. Uma ação que não está em `actions` não acontece uma vez, dura (mirar, bloquear): o gesto
    /// dela só pode ser desligado.
    pub gestures: Vec<(String, String)>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Action {
    /// Posição em [`Catalog::actions`].
    Game(usize),
    /// Evento [`EVENT`] para o projeto dono.
    Project,
    Nothing,
}

/// Uma regra já conferida.
#[derive(Debug, Clone, PartialEq)]
pub struct Rule {
    pub name: String,
    pub owner: u32,
    pub action: Action,
    /// Vazio em gesto padrão ou lugar próprio.
    pub place: String,
    /// `None` = muda um gesto padrão.
    pub when: Option<When>,
}

/// Gesto num lugar do corpo.
#[derive(Debug, Clone)]
struct Trigger {
    rule: usize,
    /// Do mesmo projeto e no mesmo lugar: dividem o aperto.
    group: usize,
    spot: Spot,
    hand: RuleHand,
    button: Button,
    when: When,
    hold_s: f64,
    distance: f32,
}

/// A tabela pronta para usar. Troca-se inteira.
#[derive(Debug, Clone, Default)]
pub struct Rules {
    /// Distingue uma tabela da outra. 0 = vazia.
    id: u64,
    rules: Vec<Rule>,
    /// Na ordem de quem ganha.
    triggers: Vec<Trigger>,
    /// Por gesto de [`Catalog::gestures`]: a regra que o mudou.
    gestures: Vec<Option<usize>>,
    /// Por regra: a que ganha dela sempre.
    blocked: Vec<Option<usize>>,
}

impl Rules {
    /// Confere e monta a tabela. `rules`: dono e regra, na ordem de chegada. O erro diz a regra e o motivo.
    pub fn build(catalog: &Catalog, rules: &[(u32, RuleSpec)]) -> Result<Rules, String> {
        static NEXT: AtomicU64 = AtomicU64::new(1);
        if rules.is_empty() {
            return Ok(Rules::default());
        }
        if rules.len() > MAX_TOTAL {
            return Err(format!(
                "{} regras somando todos os projetos; o limite é {MAX_TOTAL}",
                rules.len()
            ));
        }
        let mut spots = Vec::with_capacity(rules.len());
        for (i, (owner, spec)) in rules.iter().enumerate() {
            let before = || rules[..i].iter().filter(|(o, _)| o == owner);
            if before().count() >= MAX_RULES {
                return Err(format!("um projeto pode ter até {MAX_RULES} regras"));
            }
            let spot =
                check(catalog, spec).map_err(|why| format!("regra {}: {why}", title(i, spec)))?;
            if let Some((_, other)) = before().find(|(_, o)| label(o) == label(spec)) {
                return Err(format!(
                    "duas regras com o nome \"{}\"; dê um nome a cada uma",
                    label(other)
                ));
            }
            if let Some((_, other)) = before()
                .find(|(_, o)| o.when == spec.when && (same_input(o, spec) || same_input(spec, o)))
            {
                return Err(format!(
                    "as regras \"{}\" e \"{}\" pedem o mesmo movimento",
                    label(other),
                    label(spec)
                ));
            }
            spots.push(spot);
        }

        let mut order: Vec<usize> = (0..rules.len()).collect();
        order.sort_by_key(|&i| -rules[i].1.priority);
        let mut out = Rules {
            id: NEXT.fetch_add(1, Ordering::Relaxed),
            rules: rules
                .iter()
                .map(|(owner, s)| compiled(catalog, *owner, s))
                .collect(),
            triggers: Vec::with_capacity(rules.len()),
            gestures: vec![None; catalog.gestures.len()],
            blocked: vec![None; rules.len()],
        };
        for (n, &i) in order.iter().enumerate() {
            let (owner, spec) = &rules[i];
            let winner = order[..n].iter().copied().find(|&w| {
                let (other, first) = &rules[w];
                other != owner && same_input(first, spec)
            });
            out.blocked[i] = winner;
            if let Some(g) = catalog
                .gestures
                .iter()
                .position(|(name, _)| *name == spec.gesture)
            {
                out.gestures[g] = out.gestures[g].or(Some(i));
            }
            let Some(spot) = spots[i] else { continue };
            let same = out
                .triggers
                .iter()
                .find(|t| rules[t.rule].0 == *owner && t.spot == spot);
            out.triggers.push(Trigger {
                rule: i,
                group: same.map_or(i, |t| t.group),
                spot,
                hand: spec.hand,
                button: spec.button,
                when: spec.when,
                hold_s: f64::from(or(spec.hold_ms, DEFAULT_HOLD_MS)) / 1000.0,
                distance: if spec.distance == 0.0 {
                    DEFAULT_DISTANCE
                } else {
                    spec.distance
                },
            });
        }
        Ok(out)
    }

    pub fn is_empty(&self) -> bool {
        self.rules.is_empty()
    }

    pub fn rule(&self, index: usize) -> &Rule {
        &self.rules[index]
    }

    /// A regra que mudou este gesto padrão (posição em [`Catalog::gestures`]). `None` = vale o padrão.
    pub fn gesture(&self, index: usize) -> Option<usize> {
        self.gestures.get(index).copied().flatten()
    }

    /// A regra de outro projeto que ganha sempre desta.
    pub fn blocked_by(&self, index: usize) -> Option<usize> {
        self.blocked[index]
    }
}

/// O nome que vai no evento: numa mudança de gesto, o do gesto serve.
pub fn label(spec: &RuleSpec) -> &str {
    if spec.name.is_empty() {
        &spec.gesture
    } else {
        &spec.name
    }
}

fn title(i: usize, spec: &RuleSpec) -> String {
    match label(spec) {
        "" => format!("nº {}", i + 1),
        name => format!("\"{name}\""),
    }
}

fn or(v: u32, default: u32) -> u32 {
    if v == 0 { default } else { v }
}

fn compiled(catalog: &Catalog, owner: u32, spec: &RuleSpec) -> Rule {
    Rule {
        name: label(spec).to_string(),
        owner,
        action: match spec.action.as_str() {
            "" => Action::Project,
            name => catalog
                .actions
                .iter()
                .position(|a| a == name)
                .map_or(Action::Nothing, Action::Game),
        },
        place: spec.place.clone(),
        when: spec.gesture.is_empty().then_some(spec.when),
    }
}

/// `a` pega tudo o que `b` pegaria: o mesmo gesto, ou o mesmo botão no mesmo lugar, com a mesma mão. Lugares que só se cruzam não contam: ali decide a
/// ordem, a cada aperto.
fn same_input(a: &RuleSpec, b: &RuleSpec) -> bool {
    if !a.gesture.is_empty() || !b.gesture.is_empty() {
        return a.gesture == b.gesture;
    }
    // "Any" cobre as outras; esquerda e principal podem ser a mesma mão, mas só o jogo sabe.
    let hands = a.hand == b.hand || a.hand == RuleHand::Any;
    hands
        && a.button == b.button
        && (&a.place, a.anchor, a.at, a.radius) == (&b.place, b.anchor, b.at, b.radius)
}

fn check(catalog: &Catalog, s: &RuleSpec) -> Result<Option<Spot>, String> {
    let list = |names: &mut dyn Iterator<Item = &str>| {
        let all: Vec<_> = names.collect();
        if all.is_empty() {
            "nenhum".into()
        } else {
            all.join(", ")
        }
    };
    let range = |what: &str, v: f32, min: f32, max: f32| {
        if (min..=max).contains(&v) {
            return Ok(());
        }
        Err(format!("{what} vai de {min} a {max} (veio {v})"))
    };
    if s.name.chars().count() > MAX_NAME {
        return Err(format!("o nome passa de {MAX_NAME} letras"));
    }
    range(
        "priority",
        s.priority as f32,
        -PRIORITY as f32,
        PRIORITY as f32,
    )?;
    if !matches!(s.action.as_str(), "" | NONE) && !catalog.actions.contains(&s.action) {
        return Err(format!(
            "este jogo não tem a ação \"{}\"; tem: {}",
            s.action,
            list(&mut catalog.actions.iter().map(String::as_str))
        ));
    }
    if !s.gesture.is_empty() {
        let Some((_, usual)) = catalog.gestures.iter().find(|(name, _)| *name == s.gesture) else {
            return Err(format!(
                "este jogo não tem o gesto \"{}\"; tem: {}",
                s.gesture,
                list(&mut catalog.gestures.iter().map(|(n, _)| n.as_str()))
            ));
        };
        if PROTECTED.contains(&usual.as_str()) {
            return Err(format!(
                "o gesto \"{}\" faz \"{usual}\", que nenhum projeto pode mudar: sem ele o jogador ficaria preso",
                s.gesture
            ));
        }
        if s.action != NONE && !catalog.actions.contains(usual) {
            return Err(format!(
                "o gesto \"{}\" dura enquanto a mão está ali, e uma ação acontece uma vez: ele só pode ser desligado, com action \"{NONE}\"",
                s.gesture
            ));
        }
        // Um campo ignorado em silêncio faria o autor procurar o erro no lugar errado.
        let kept = RuleSpec {
            name: s.name.clone(),
            gesture: s.gesture.clone(),
            action: s.action.clone(),
            priority: s.priority,
            ..RuleSpec::default()
        };
        if *s != kept {
            return Err(
                "com `gesture` só valem name, action e priority; lugar, mão e botão são os do jogo"
                    .into(),
            );
        }
        return Ok(None);
    }
    if s.name.is_empty() {
        return Err("falta o nome (ou `gesture`, para mudar um gesto do jogo)".into());
    }
    if s.radius != 0.0 {
        range("radius", s.radius, 0.03, 0.5)?;
    }
    if s.hold_ms != 0 {
        range("hold_ms", s.hold_ms as f32, 100.0, 5000.0)?;
    }
    if s.distance != 0.0 {
        range("distance", s.distance, 0.05, 1.0)?;
    }
    let mut spot = match (s.place.as_str(), s.at) {
        ("", None) => return Err("falta o lugar: `place` ou `at`".into()),
        ("", Some(at)) => {
            for v in at {
                range("at", v, -1.5, 1.5)?;
            }
            Spot::new(s.anchor, at, DEFAULT_RADIUS)
        }
        (_, Some(_)) => return Err("use `place` ou `at`, não os dois".into()),
        (name, None) => {
            let Some((_, spot)) = PLACES.iter().find(|(n, _)| *n == name) else {
                return Err(format!(
                    "não existe o lugar \"{name}\"; existem: {}",
                    list(&mut PLACES.iter().map(|(n, _)| *n))
                ));
            };
            if s.anchor != Anchor::Body {
                return Err("`anchor` só vale com `at`".into());
            }
            *spot
        }
    };
    if s.radius != 0.0 {
        spot.radius = s.radius;
    }
    Ok(Some(spot))
}

#[cfg(test)]
mod tests;
