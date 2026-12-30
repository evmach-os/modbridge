//! Os valores que escolhem a mistura de um movimento: a direção do passo, a força do analógico, a pressa. Um "andar" é uma mistura de
//! várias caminhadas, e o corpo que só sabe o número dele toca a mistura crua: o quadril vira para o lado e o passo sai do ritmo.
//!
//! Ficam nas variáveis do corpo (`UserVariablesHub`), com nome. Quais nomes contam é de cada jogo; ler, contar num texto e pôr em outro
//! corpo é daqui.
//!
//! ```text
//! v:500,916,-20,x                      os valores, em milésimos, na ordem que o jogo diz; `x` = este não se sabe
//! ```

use std::collections::HashMap;
use std::sync::Mutex;

use crate::db::Db;
use crate::engine::Object;
use crate::object::{function, some, text};

type Get = extern "system-unwind" fn(Object, Object) -> Object;
type Number = extern "system-unwind" fn(Object, Object) -> u32;
type By = extern "system-unwind" fn(Object, Object, u32) -> Object;
type Real = extern "system-unwind" fn(Object, Object) -> f32;
type SetReal = extern "system-unwind" fn(Object, Object, f32);
type Set = extern "system-unwind" fn(Object, Object, u32);

const PART: &str = "v:";
const SIDES: &str = "s:";
const UNKNOWN: &str = "x";
/// Quantos valores cabem num texto, e o maior de cada tipo: vêm de outro computador.
const MOST: usize = 24;
const LARGEST: f32 = 400.0;
/// Quanto um valor muda antes de se dizer de novo.
const DRIFT: f32 = 0.03;
/// Em quanto tempo o corpo chega ao valor do amigo.
const REACH_S: f32 = 0.12;
/// Variáveis que se olham num corpo.
const VARIABLES: u32 = 256;
/// Corpos de que se guarda onde as variáveis estão.
const BODIES: usize = 256;

/// O que um valor é.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Kind {
    Real,
    /// Uma direção: 0 e 1 são o mesmo lado.
    Turn,
    /// Um número inteiro, que muda de uma vez.
    Whole,
}

/// Uma variável do jogo que conta para os movimentos.
#[derive(Clone, Copy, Debug)]
pub struct Named {
    pub name: &'static str,
    pub kind: Kind,
}

/// Quanto falta de `from` até `to`, pelo lado mais curto se for uma direção.
fn apart(kind: Kind, from: f32, to: f32) -> f32 {
    match kind {
        Kind::Turn => (to - from + 0.5).rem_euclid(1.0) - 0.5,
        Kind::Real | Kind::Whole => to - from,
    }
}

/// O próximo valor. `begins` = a direção com que um movimento começa agora: vale já. É ela que escolhe por que lado ele vira, e quem chegasse
/// aos poucos passaria por lados que o amigo não escolheu, e viraria ao contrário.
fn step(kind: Kind, now: f32, to: f32, begins: Option<f32>, passed: f32) -> f32 {
    match begins {
        Some(side) if kind == Kind::Turn => {
            if side.is_finite() {
                side
            } else {
                to
            }
        }
        _ if now.is_finite() => toward(kind, now, to, passed),
        _ => to,
    }
}

/// O próximo valor, a caminho de `to`.
fn toward(kind: Kind, now: f32, to: f32, passed: f32) -> f32 {
    let far = apart(kind, now, to);
    let part = (passed / REACH_S).clamp(0.0, 1.0);
    if kind == Kind::Whole || part >= 1.0 || far.abs() < 0.002 {
        return to;
    }
    let next = now + far * part;
    if kind == Kind::Turn {
        next.rem_euclid(1.0)
    } else {
        next
    }
}

pub(crate) fn write(all: &[f32]) -> Option<String> {
    let thousand = |v: &f32| match v.is_finite() && v.abs() <= LARGEST {
        true => ((v * 1000.0).round() as i32).to_string(),
        false => UNKNOWN.into(),
    };
    let all: Vec<_> = all.iter().take(MOST).map(thousand).collect();
    (!all.is_empty()).then(|| format!("{PART}{}", all.join(",")))
}

/// As direções com que um movimento começou, as que já são outras. `None` = nenhuma.
pub(crate) fn write_sides(named: &[Named], begun: &[f32], now: &[f32]) -> Option<String> {
    let one = |((named, begun), now): ((&Named, &f32), &f32)| {
        let other = named.kind == Kind::Turn && apart(Kind::Turn, *begun, *now).abs() > DRIFT;
        if other { *begun } else { f32::NAN }
    };
    let mut all: Vec<f32> = named.iter().zip(begun).zip(now).map(one).collect();
    let last = all.iter().rposition(|v| v.is_finite())?;
    all.truncate(last + 1);
    write(&all).map(|text| text.replacen(PART, SIDES, 1))
}

pub(crate) fn read_sides(text: &str) -> Vec<f32> {
    read_part(text, SIDES)
}

/// Vazio = quem mandou não diz. Um valor impossível derruba a lista toda: a ordem dos outros deixaria de valer.
pub(crate) fn read(text: &str) -> Vec<f32> {
    read_part(text, PART)
}

fn read_part(text: &str, part: &str) -> Vec<f32> {
    let Some(all) = text.split(' ').find_map(|p| p.strip_prefix(part)) else {
        return Vec::new();
    };
    let one = |n: &str| match n {
        UNKNOWN => Some(f32::NAN),
        n => Some(n.parse::<i32>().ok()? as f32 / 1000.0).filter(|v| v.abs() <= LARGEST),
    };
    let all: Option<Vec<f32>> = all.split(',').map(one).collect();
    all.filter(|a| a.len() <= MOST).unwrap_or_default()
}

/// Mudou o bastante para se dizer de novo? Uma direção que dá a volta conta como mudança grande, e isso só custa um texto.
pub(crate) fn moved(before: &[f32], now: &[f32]) -> bool {
    let differ = |(a, b): (&f32, &f32)| a.is_nan() != b.is_nan() || (a - b).abs() > DRIFT;
    before.len() != now.len() || before.iter().zip(now).any(differ)
}

/// Onde estão as variáveis de um corpo: quantas ele tem ao todo, e, de cada uma das nossas, a posição e o número do nome.
struct Places {
    count: u32,
    at: Vec<Option<(u32, u32)>>,
}

pub struct Blends {
    named: &'static [Named],
    hub: Get,
    count: Number,
    at: By,
    name: Get,
    real: Real,
    set_real: SetReal,
    whole: Number,
    set_whole: Set,
    places: Mutex<HashMap<usize, Places>>,
    hash: Number,
    type_kind: Number,
    odd: Mutex<Vec<String>>,
}

impl Blends {
    pub fn find(types: &Db, named: &'static [Named]) -> Result<Self, String> {
        const HUB: &str = "via.userdata.UserVariablesHub";
        const ONE: &str = "via.userdata.Variable";
        // SAFETY: as assinaturas são as que o banco diz, no formato do motor.
        unsafe {
            Ok(Self {
                named,
                hub: function(types, "via.motion.Motion", "get_VariablesHub", &[])?,
                count: function(types, HUB, "get_VariableSum", &[])?,
                at: function(types, HUB, "getVariableFromIndex", &["System.UInt32"])?,
                name: function(types, ONE, "get_Name", &[])?,
                hash: function(types, ONE, "get_NameHash", &[])?,
                real: function(types, ONE, "get_F32", &[])?,
                set_real: function(types, ONE, "set_F32", &[])?,
                whole: function(types, ONE, "get_U32", &[])?,
                set_whole: function(types, ONE, "set_U32", &[])?,
                type_kind: function(types, ONE, "get_TypeKind", &[])?,
                places: Mutex::default(),
                odd: Mutex::default(),
            })
        }
    }

    /// As variáveis de um corpo, na ordem de `named`. Cada tipo de personagem tem as suas: a que falta fica vazia, e as outras valem.
    fn of(&self, c: Object, motion: Object) -> Vec<Option<Object>> {
        let Some(hub) = some((self.hub)(c, motion)) else {
            return Vec::new();
        };
        let count = (self.count)(c, hub).min(VARIABLES);
        let one = |i| some((self.at)(c, hub, i));
        let mut all = self.places.lock().unwrap_or_else(|e| e.into_inner());
        if let Some(known) = all.get(&hub.addr()).filter(|p| p.count == count) {
            let still = |(i, hash)| one(i).filter(|v| (self.hash)(c, *v) == hash);
            let found: Vec<_> = known.at.iter().map(|p| p.and_then(still)).collect();
            // O corpo mudou de tipo no mesmo endereço: procura de novo.
            if found
                .iter()
                .zip(&known.at)
                .all(|(v, p)| v.is_some() == p.is_some())
            {
                return found;
            }
        }
        let mut at = vec![None; self.named.len()];
        let mut found = vec![None; self.named.len()];
        for (i, v) in (0..count).filter_map(|i| Some((i, one(i)?))) {
            let name = text((self.name)(c, v));
            let ours = |n: &Named| name.as_deref() == Some(n.name);
            if let Some(k) = self.named.iter().position(ours) {
                (at[k], found[k]) = (Some((i, (self.hash)(c, v))), Some(v));
            } else if matches!((self.type_kind)(c, v), SIGNED | WHOLE | REAL) {
                wonder(
                    &self.odd,
                    name.unwrap_or_else(|| format!("sem nome, a {i}")),
                );
            }
        }
        if all.len() >= BODIES {
            all.clear();
        }
        all.insert(hub.addr(), Places { count, at });
        found
    }

    /// As variáveis de número que os corpos têm e a lista do jogo não diz, para o registro: qualquer uma pode escolher uma mistura.
    pub fn left_out(&self) -> Vec<String> {
        self.odd.lock().unwrap_or_else(|e| e.into_inner()).clone()
    }

    fn value(&self, c: Object, kind: Kind, of: Object) -> f32 {
        match kind {
            // Com sinal: "nenhum" é o maior número de 32 bits, que é também o -1.
            Kind::Whole => (self.whole)(c, of) as i32 as f32,
            Kind::Real | Kind::Turn => (self.real)(c, of),
        }
    }

    /// Os valores de um corpo; um que ele não tem, ou que não faz sentido, vem como NaN. Vazio = ele não tem nenhum.
    pub fn seen(&self, c: Object, motion: Object) -> Vec<f32> {
        let one = |(named, of): (&Named, Option<Object>)| {
            let value = of.map(|of| self.value(c, named.kind, of));
            value.filter(|v| v.abs() <= LARGEST).unwrap_or(f32::NAN)
        };
        let all = self.of(c, motion);
        if all.iter().all(Option::is_none) {
            return Vec::new();
        }
        self.named.iter().zip(all).map(one).collect()
    }

    /// Leva os valores de um corpo aos de `wanted`, em `passed` segundos. `reached` guarda onde estávamos: o jogo pode reescrever os do
    /// corpo a cada quadro. Vazio = o primeiro valor vale já. `begins` = um movimento começa agora, e as direções dele, se já são outras.
    pub fn follow(
        &self,
        c: Object,
        motion: Object,
        reached: &mut Vec<f32>,
        wanted: &[f32],
        begins: Option<&[f32]>,
        passed: f32,
    ) {
        if wanted.is_empty() {
            return;
        }
        reached.resize(self.named.len(), f32::NAN);
        let all = self.of(c, motion);
        let each = (self.named.iter().zip(all)).zip(wanted).zip(reached);
        for (i, (((named, of), to), at)) in each.enumerate() {
            let Some(of) = of.filter(|_| to.is_finite()) else {
                continue;
            };
            let begins = begins.map(|sides| sides.get(i).copied().unwrap_or(f32::NAN));
            *at = step(named.kind, *at, *to, begins, passed);
            match named.kind {
                Kind::Whole => (self.set_whole)(c, of, whole(SIGNED, *at)),
                Kind::Real | Kind::Turn => (self.set_real)(c, of, *at),
            }
        }
    }
}

/// Todas as variáveis de número de um corpo, na ordem do próprio jogo. Serve a qualquer tipo de personagem sem dizer nomes: os dois corpos são
/// do mesmo tipo, e a ordem é a mesma nos dois jogos. As de sim ou não ficam de fora: são ordens para a inteligência, e não mistura.
pub struct Numbers {
    hub: Get,
    count: Number,
    at: By,
    name: Get,
    hash: Number,
    kind: Number,
    real: Real,
    set_real: SetReal,
    /// Com sinal ou sem, os 32 bits são os mesmos.
    signed: Number,
    set_signed: Set,
    whole: Number,
    set_whole: Set,
    known: Mutex<HashMap<usize, Known>>,
    odd: Mutex<Vec<String>>,
}

struct Known {
    count: u32,
    /// A posição, o número do nome e o tipo.
    all: Vec<(u32, u32, u32)>,
}

/// `via.userdata.TypeKind`.
const FLAG: u32 = 2;
const SIGNED: u32 = 7;
const WHOLE: u32 = 8;
const REAL: u32 = 11;
const TRIGGER: u32 = 16;

/// O valor de um tipo conhecido, a partir do que se ouviu.
fn whole(kind: u32, value: f32) -> u32 {
    match kind {
        SIGNED => value.round() as i32 as u32,
        _ => value.round().max(0.0) as u32,
    }
}

/// Guarda uma vez cada variável que a regra não leva.
fn wonder(odd: &Mutex<Vec<String>>, what: String) {
    let mut odd = odd.lock().unwrap_or_else(|e| e.into_inner());
    if odd.len() < BODIES && !odd.contains(&what) {
        odd.push(what);
    }
}

impl Numbers {
    pub fn find(types: &Db) -> Result<Self, String> {
        const HUB: &str = "via.userdata.UserVariablesHub";
        const ONE: &str = "via.userdata.Variable";
        // SAFETY: as assinaturas são as que o banco diz, no formato do motor.
        unsafe {
            Ok(Self {
                hub: function(types, "via.motion.Motion", "get_VariablesHub", &[])?,
                count: function(types, HUB, "get_VariableSum", &[])?,
                at: function(types, HUB, "getVariableFromIndex", &["System.UInt32"])?,
                name: function(types, ONE, "get_Name", &[])?,
                hash: function(types, ONE, "get_NameHash", &[])?,
                kind: function(types, ONE, "get_TypeKind", &[])?,
                real: function(types, ONE, "get_F32", &[])?,
                set_real: function(types, ONE, "set_F32", &[])?,
                signed: function(types, ONE, "get_S32", &[])?,
                set_signed: function(types, ONE, "set_S32", &[])?,
                whole: function(types, ONE, "get_U32", &[])?,
                set_whole: function(types, ONE, "set_U32", &[])?,
                known: Mutex::default(),
                odd: Mutex::default(),
            })
        }
    }

    fn of(&self, c: Object, motion: Object) -> Vec<(Object, u32)> {
        let Some(hub) = some((self.hub)(c, motion)) else {
            return Vec::new();
        };
        let count = (self.count)(c, hub).min(VARIABLES);
        let one = |i| some((self.at)(c, hub, i));
        let mut known = self.known.lock().unwrap_or_else(|e| e.into_inner());
        if let Some(k) = known.get(&hub.addr()).filter(|k| k.count == count) {
            let still = |(i, hash, kind): &(u32, u32, u32)| {
                let v = one(*i).filter(|v| (self.hash)(c, *v) == *hash)?;
                Some((v, *kind))
            };
            // Um que não confere: o corpo mudou de tipo no mesmo endereço.
            if let Some(all) = k.all.iter().map(still).collect() {
                return all;
            }
        }
        let (mut found, mut all) = (Vec::new(), Vec::new());
        for (i, v) in (0..count).filter_map(|i| Some((i, one(i)?))) {
            let kind = (self.kind)(c, v);
            if matches!(kind, FLAG | TRIGGER) {
                continue;
            }
            if !matches!(kind, SIGNED | WHOLE | REAL) || all.len() >= MOST {
                let name = text((self.name)(c, v)).unwrap_or_default();
                wonder(
                    &self.odd,
                    format!("{name}, a {i} de {count}, do tipo {kind}"),
                );
                continue;
            }
            all.push((i, (self.hash)(c, v), kind));
            found.push((v, kind));
        }
        if known.len() >= BODIES {
            known.clear();
        }
        known.insert(hub.addr(), Known { count, all });
        found
    }

    /// As variáveis que a regra não levou, para o registro; quem chama diz cada uma uma vez.
    pub fn left_out(&self) -> Vec<String> {
        self.odd.lock().unwrap_or_else(|e| e.into_inner()).clone()
    }

    pub fn seen(&self, c: Object, motion: Object) -> Vec<f32> {
        let one = |(v, kind): (Object, u32)| {
            let value = match kind {
                REAL => (self.real)(c, v),
                SIGNED => (self.signed)(c, v) as i32 as f32,
                _ => (self.whole)(c, v) as f32,
            };
            if value.abs() <= LARGEST {
                value
            } else {
                f32::NAN
            }
        };
        self.of(c, motion).into_iter().map(one).collect()
    }

    /// Põe os valores do outro corpo neste, como vieram: chegam quase a cada quadro, e a unidade de cada um é do jogo.
    pub fn put(&self, c: Object, motion: Object, wanted: &[f32]) {
        if wanted.is_empty() {
            return;
        }
        let all = self.of(c, motion).into_iter().zip(wanted);
        for ((v, kind), to) in all.filter(|(_, to)| to.is_finite()) {
            match kind {
                REAL => (self.set_real)(c, v, *to),
                SIGNED => (self.set_signed)(c, v, whole(kind, *to)),
                _ => (self.set_whole)(c, v, whole(kind, *to)),
            }
        }
    }
}

#[cfg(test)]
mod tests {
    #[test]
    fn a_whole_number_keeps_its_sign_only_where_there_is_one() {
        assert_eq!(whole(SIGNED, -3.0) as i32, -3);
        assert_eq!((whole(WHOLE, -3.0), whole(WHOLE, 2.0)), (0, 2));
        // "Nenhum" vai e volta pelo texto.
        let none = read(&write(&[u32::MAX as i32 as f32]).unwrap());
        assert_eq!(whole(SIGNED, none[0]), u32::MAX);
    }

    use super::*;

    #[test]
    fn the_values_go_and_come_back() {
        let said = write(&[0.5, 0.9156, -0.02, 3.0]).unwrap();
        assert_eq!(said, "v:500,916,-20,3000");
        let text = format!("0:1000.160.0.0.0 b:4 {said} a:7");
        assert_eq!(read(&text), [0.5, 0.916, -0.02, 3.0]);
        assert_eq!(write(&[]), None);
        let odd = write(&[0.5, f32::NAN, 4.0e9]).unwrap();
        assert_eq!(odd, "v:500,x,x");
        let back = read(&odd);
        assert!(back[0] == 0.5 && back[1].is_nan() && !moved(&back, &back.clone()));
    }

    #[test]
    fn what_makes_no_sense_is_left_out_whole() {
        let many = format!("v:{}", vec!["1"; MOST + 1].join(","));
        for bad in ["", "0:1.2.0.0.0", "v:", "v:500,y", "v:99999999", &many] {
            assert!(read(bad).is_empty(), "{bad}");
        }
    }

    #[test]
    fn a_direction_goes_by_the_shorter_side() {
        let next = toward(Kind::Turn, 0.95, 0.05, REACH_S / 2.0);
        assert!(!(0.01..0.99).contains(&next), "{next}");
        assert!((toward(Kind::Real, 0.0, 1.0, REACH_S / 2.0) - 0.5).abs() < 1.0e-4);
        assert_eq!(toward(Kind::Whole, 0.0, 3.0, 0.001), 3.0);
        assert_eq!(toward(Kind::Real, 0.2, 1.0, 5.0), 1.0);
    }

    /// De parado (0,477) para a meia-volta (0,983), o caminho mais curto passa por 0,2: o amigo virava pelo lado contrário ao do Leon.
    #[test]
    fn a_move_begins_with_the_side_the_friend_chose() {
        let (still, turn) = (0.477, 0.983);
        let slow = step(Kind::Turn, still, turn, None, 0.016);
        assert!(slow < still, "o defeito que isto conserta: {slow}");
        assert_eq!(step(Kind::Turn, still, turn, Some(f32::NAN), 0.016), turn);
        // O primeiro texto se perdeu: o que chega já diz outra direção, e o lado do começo.
        assert_eq!(step(Kind::Turn, still, 0.45, Some(turn), 0.016), turn);
        // Os outros valores seguem aos poucos, e o primeiro de todos vale já.
        assert!(step(Kind::Real, 0.0, 1.0, Some(f32::NAN), 0.016) < 0.2);
        assert_eq!(step(Kind::Real, f32::NAN, 1.0, None, 0.016), 1.0);
    }

    #[test]
    fn only_the_sides_that_changed_are_told() {
        let kinds = [Kind::Turn, Kind::Real, Kind::Turn, Kind::Turn];
        let named = kinds.map(|kind| Named { name: "", kind });
        let begun = [0.5, 0.0, 0.983, 0.01];
        let text = write_sides(&named, &begun, &[0.5, 1.0, 0.45, 0.99]).unwrap();
        assert_eq!(text, "s:x,x,983");
        assert_eq!(read_sides(&text)[2], 0.983);
        assert_eq!(write_sides(&named, &begun, &begun), None);
        assert!(read_sides("v:1,2").is_empty() && read_sides("s:1,NaN").is_empty());
    }

    #[test]
    fn a_tremble_is_not_news() {
        assert!(!moved(&[0.5, 1.0], &[0.51, 0.99]));
        assert!(moved(&[0.5, 1.0], &[0.55, 1.0]) && moved(&[], &[0.5]));
    }
}
