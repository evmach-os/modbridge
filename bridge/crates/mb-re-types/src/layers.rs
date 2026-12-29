//! Os movimentos de um corpo: ler o que cada camada da animação está tocando, contar isso num texto curto, e tocar o mesmo em outro corpo
//! que tenha os mesmos bancos. É assim que um amigo ou um inimigo do co-op se mexe como no jogo de onde vem.
//!
//! Aqui um corpo é o `via.motion.Motion` dele: achá-lo a partir de um personagem é de cada jogo.

use std::collections::HashMap;
use std::time::{Duration, Instant};

use crate::db::Db;
use crate::engine::Object;
use crate::object::{function, some};

type Number = extern "system-unwind" fn(Object, Object) -> u32;
type Real = extern "system-unwind" fn(Object, Object) -> f32;
type Set = extern "system-unwind" fn(Object, Object, u32);
type SetReal = extern "system-unwind" fn(Object, Object, f32);
type SetObject = extern "system-unwind" fn(Object, Object, u32, Object);
type By = extern "system-unwind" fn(Object, Object, u32) -> Object;
type Has = extern "system-unwind" fn(Object, Object, u32, u32) -> bool;
type Change = extern "system-unwind" fn(Object, Object, u32, u32, f32, f32, u32, u32);

/// Nenhum movimento.
const NONE: u32 = u32::MAX;
/// Camadas que se olham, e quantas cabem num texto.
const LAYERS: u32 = 16;
/// Quadros para passar de um movimento a outro; `via.motion.InterpolationMode.CrossFade` e `InterpolationCurve.Smooth`.
const BLEND: f32 = 8.0;
const CROSS_FADE: u32 = 2;
const SMOOTH: u32 = 1;

/// O que uma camada toca.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Move {
    pub layer: u32,
    pub bank: u32,
    pub id: u32,
    /// Que juntas ela mexe, e como se soma às de baixo.
    pub mask: u32,
    pub mode: u32,
    /// Muda cada vez que o mesmo movimento recomeça.
    pub again: u32,
}

pub fn write(all: &[Move]) -> String {
    let one = |m: &Move| {
        format!(
            "{}:{}.{}.{}.{}.{}",
            m.layer, m.bank, m.id, m.mask, m.mode, m.again
        )
    };
    all.iter().map(one).collect::<Vec<_>>().join(" ")
}

/// O que não der para ler fica de fora: o texto vem de outro computador.
pub fn read(text: &str) -> Vec<Move> {
    let one = |part: &str| {
        let (layer, rest) = part.split_once(':')?;
        let mut all = rest.split('.').map(|n| n.parse().ok());
        let mut next = || all.next().flatten();
        let m = Move {
            layer: layer.parse().ok().filter(|l| *l < LAYERS)?,
            bank: next()?,
            id: next()?,
            mask: next()?,
            mode: next()?,
            again: next()?,
        };
        (m.bank != NONE && m.id != NONE).then_some(m)
    };
    text.split(' ')
        .take(LAYERS as usize)
        .filter_map(one)
        .collect()
}

/// Um movimento num número só, para os inimigos: o banco, o movimento e se recomeçou.
pub fn number(m: &Move) -> Option<u32> {
    let fits = m.bank < 0x8000 && m.id < 0x1_0000;
    fits.then_some((m.again & 1) << 31 | m.bank << 16 | m.id)
}

pub fn from_number(n: u32) -> Move {
    Move {
        layer: 0,
        bank: n >> 16 & 0x7FFF,
        id: n & 0xFFFF,
        mask: 0,
        mode: 0,
        again: n >> 31,
    }
}

/// O que se viu de uma camada: o movimento, o quadro dele e o último.
#[derive(Clone, Copy, Debug)]
pub struct Seen {
    pub now: Move,
    pub frame: f32,
    pub end: f32,
}

/// Nota quando o mesmo movimento recomeça no meio: dois tiros, dois golpes.
#[derive(Default)]
pub struct Tracker(HashMap<u32, Seen>);

impl Tracker {
    pub fn follow(&mut self, all: Vec<Seen>) -> Vec<Move> {
        let mut now = Vec::new();
        self.0
            .retain(|layer, _| all.iter().any(|s| s.now.layer == *layer));
        for mut seen in all {
            if let Some(old) = self.0.get(&seen.now.layer) {
                let same = (old.now.bank, old.now.id) == (seen.now.bank, seen.now.id);
                // Quem chegou ao fim e voltou ao começo é um movimento que se repete.
                let early = old.frame < old.end * 0.9;
                let restarted = same && seen.frame + 1.0 < old.frame && early;
                seen.now.again = if restarted {
                    old.now.again ^ 1
                } else {
                    old.now.again
                };
            }
            self.0.insert(seen.now.layer, seen);
            now.push(seen.now);
        }
        now
    }
}

/// De quanto em quanto tempo emprestar os bancos de novo: trocá-los faz o motor carregar, e a cada quadro ele nunca terminaria.
const LEND_AGAIN: Duration = Duration::from_secs(1);

/// O que um corpo nosso está tocando.
#[derive(Default)]
pub struct Playing {
    now: HashMap<u32, Move>,
    lent: Option<Instant>,
    /// Em que camada do corpo toca cada camada do amigo: o corpo de um policial tem menos que o de quem joga.
    places: HashMap<u32, u32>,
}

impl Playing {
    /// O que falta tocar, e as camadas que se calam.
    fn news(&self, wanted: &[Move]) -> (Vec<Move>, Vec<u32>) {
        let new = wanted.iter().filter(|m| self.now.get(&m.layer) != Some(m));
        let quiet = |layer: &&u32| **layer != 0 && wanted.iter().all(|m| m.layer != **layer);
        let quiet = self.now.keys().filter(quiet).copied().collect();
        (new.copied().collect(), quiet)
    }

    /// A camada de um corpo com `count` delas onde a camada `layer` do amigo toca: a mesma, se der, ou a mais alta sem uso.
    fn place(&mut self, layer: u32, count: u32) -> Option<u32> {
        if layer == 0 {
            return (count > 0).then_some(0);
        }
        if let Some(at) = self.places.get(&layer) {
            return Some(*at);
        }
        let free = |at: &u32| self.places.values().all(|used| used != at);
        let same = Some(layer).filter(|l| *l < count && free(l));
        let at = same.or_else(|| (1..count).rev().find(free))?;
        self.places.insert(layer, at);
        Some(at)
    }
}

pub struct Calls {
    count: Number,
    layer: By,
    bank: Number,
    id: Number,
    mask: Number,
    set_mask: Set,
    mode: Number,
    set_mode: Set,
    set_rate: SetReal,
    frame: Real,
    end: Real,
    has: Has,
    change: Change,
    extra_count: Number,
    set_extra_count: Set,
    extra: By,
    set_extra: SetObject,
}

impl Calls {
    pub fn find(types: &Db) -> Result<Self, String> {
        const MOTION: &str = "via.motion.Motion";
        const LAYER: &str = "via.motion.TreeLayer";
        const U: &str = "System.UInt32";
        const F: &str = "System.Single";
        // SAFETY: as assinaturas são as que o banco diz, no formato do motor.
        unsafe {
            Ok(Self {
                count: function(types, MOTION, "getLayerCount", &[])?,
                layer: function(types, MOTION, "getLayer", &[])?,
                bank: function(types, LAYER, "get_MotionBankID", &[])?,
                id: function(types, LAYER, "get_MotionID", &[])?,
                mask: function(types, LAYER, "get_JointMaskID", &[])?,
                set_mask: function(types, LAYER, "set_JointMaskID", &[])?,
                mode: function(types, LAYER, "get_BlendMode", &[])?,
                set_mode: function(types, LAYER, "set_BlendMode", &[])?,
                set_rate: function(types, LAYER, "set_BlendRate", &[])?,
                frame: function(types, LAYER, "get_Frame", &[])?,
                end: function(types, LAYER, "get_EndFrame", &[])?,
                has: function(types, MOTION, "hasMotion", &[U, U])?,
                change: function(
                    types,
                    LAYER,
                    "changeMotion",
                    &[
                        U,
                        U,
                        F,
                        F,
                        "via.motion.InterpolationMode",
                        "via.motion.InterpolationCurve",
                    ],
                )?,
                extra_count: function(types, MOTION, "getDynamicMotionBankCount", &[])?,
                set_extra_count: function(types, MOTION, "setDynamicMotionBankCount", &[])?,
                extra: function(types, MOTION, "getDynamicMotionBank", &[])?,
                set_extra: function(types, MOTION, "setDynamicMotionBank", &[])?,
            })
        }
    }

    /// O que as `most` primeiras camadas de um corpo tocam.
    pub fn seen(&self, c: Object, motion: Object, most: u32) -> Vec<Seen> {
        let count = (self.count)(c, motion).min(most).min(LAYERS);
        let one = |layer| {
            let at = some((self.layer)(c, motion, layer))?;
            let now = Move {
                layer,
                bank: (self.bank)(c, at),
                id: (self.id)(c, at),
                mask: (self.mask)(c, at),
                mode: (self.mode)(c, at),
                again: 0,
            };
            (now.bank != NONE && now.id != NONE).then(|| Seen {
                now,
                frame: (self.frame)(c, at),
                end: (self.end)(c, at),
            })
        };
        (0..count).filter_map(one).collect()
    }

    /// Quantas camadas o corpo tem.
    pub fn layers(&self, c: Object, motion: Object) -> u32 {
        (self.count)(c, motion)
    }

    /// Toca em `motion` o que falta de `wanted`. `lender` é um corpo com os bancos que este não carrega, como os da arma na mão.
    pub fn play(
        &self,
        c: Object,
        motion: Object,
        playing: &mut Playing,
        wanted: &[Move],
        lender: Option<Object>,
    ) {
        let (new, quiet) = playing.news(wanted);
        if new.is_empty() && quiet.is_empty() {
            return;
        }
        for layer in quiet {
            playing.now.remove(&layer);
            let at = playing.places.remove(&layer);
            if let Some(at) = at.and_then(|at| some((self.layer)(c, motion, at))) {
                (self.set_rate)(c, at, 0.0);
            }
        }
        for m in new {
            if !(self.has)(c, motion, m.bank, m.id) {
                let waited = playing.lent.is_none_or(|at| at.elapsed() >= LEND_AGAIN);
                if let Some(from) = lender.filter(|_| waited) {
                    playing.lent = Some(Instant::now());
                    self.lend(c, from, motion);
                }
                // Um banco emprestado leva uns quadros para carregar.
                if !(self.has)(c, motion, m.bank, m.id) {
                    continue;
                }
            }
            let at = playing.place(m.layer, (self.count)(c, motion));
            let Some(at) = at.and_then(|at| some((self.layer)(c, motion, at))) else {
                continue;
            };
            if m.layer > 0 {
                (self.set_mask)(c, at, m.mask);
                (self.set_mode)(c, at, m.mode);
                (self.set_rate)(c, at, 1.0);
            }
            (self.change)(c, at, m.bank, m.id, 0.0, BLEND, CROSS_FADE, SMOOTH);
            playing.now.insert(m.layer, m);
        }
    }

    /// Os bancos que o jogo pôs num corpo por causa da arma dele valem também para o outro.
    fn lend(&self, c: Object, from: Object, to: Object) {
        let count = (self.extra_count)(c, from).min(LAYERS);
        if count == 0 {
            return;
        }
        if (self.extra_count)(c, to) < count {
            (self.set_extra_count)(c, to, count);
        }
        for i in 0..count {
            if let Some(bank) = some((self.extra)(c, from, i))
                && bank != (self.extra)(c, to, i)
            {
                (self.set_extra)(c, to, i, bank);
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn seen(id: u32, frame: f32) -> Seen {
        let now = Move {
            id,
            ..read("0:1000.160.0.0.0")[0]
        };
        Seen {
            now,
            frame,
            end: 100.0,
        }
    }

    #[test]
    fn a_text_says_what_every_layer_plays() {
        let all = read("0:1000.160.0.0.1 6:4000.90.12.1.0");
        assert_eq!((all[0].id, all[1].layer, all[1].mask), (160, 6, 12));
        assert_eq!(read(&write(&all)), all);
        // De outro computador pode vir qualquer coisa.
        for bad in [
            "",
            "0",
            "0:1.2",
            "99:1.2.0.0.0",
            "0:x.1.0.0.0",
            "0:1.4294967295.0.0.0",
        ] {
            assert!(read(bad).is_empty(), "{bad}");
        }
    }

    #[test]
    fn an_enemys_move_fits_a_number() {
        let m = Move {
            again: 1,
            ..read("0:1002.345.0.0.0")[0]
        };
        assert_eq!(from_number(number(&m).unwrap()), m);
        assert_eq!(number(&Move { bank: 0x8000, ..m }), None);
    }

    #[test]
    fn the_same_blow_twice_is_told_twice_and_a_walk_only_once() {
        let mut t = Tracker::default();
        let mut told = |id, frame| write(&t.follow(vec![seen(id, frame)]));
        let first = told(7, 0.0);
        assert_eq!(told(7, 40.0), first);
        let second = told(7, 1.0);
        assert_ne!(second, first, "recomeçou no meio");
        assert_eq!(told(7, 99.0), second);
        assert_eq!(told(7, 0.5), second, "deu a volta");
    }

    #[test]
    fn a_body_with_fewer_layers_plays_the_high_ones_too() {
        let mut p = Playing::default();
        assert_eq!(p.place(0, 6), Some(0));
        assert_eq!(p.place(4, 6), Some(4));
        assert_eq!(p.place(6, 6), Some(5), "a de cima, na mais alta sem uso");
        assert_eq!(p.place(9, 6), Some(3));
        assert_eq!(p.place(6, 6), Some(5), "não troca de lugar no meio");
        assert_eq!(p.place(2, 1), None, "um corpo ainda sem camadas");
    }

    #[test]
    fn only_what_changed_is_played() {
        let mut p = Playing::default();
        let all = read("0:1.2.0.0.0 6:1.3.0.0.0");
        assert_eq!(p.news(&all).0, all);
        p.now.extend(all.iter().map(|m| (m.layer, *m)));
        assert_eq!(p.news(&all), (vec![], vec![]));
        assert_eq!(p.news(&all[..1]), (vec![], vec![6]));
    }
}
