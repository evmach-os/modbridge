//! Os movimentos de um corpo: ler o que cada camada da animação está tocando, contar isso num texto curto, e tocar o mesmo em outro corpo
//! que tenha os mesmos bancos. É assim que um amigo ou um inimigo do co-op se mexe como no jogo de onde vem.
//!
//! Aqui um corpo é o `via.motion.Motion` dele: achá-lo a partir de um personagem é de cada jogo.

use std::collections::HashMap;
use std::time::{Duration, Instant};

pub use crate::beat::{Beat, Fade, Heard, Leave, Teller, Timed, file, lent};
use crate::blend::{Blends, Named};
use crate::db::Db;
use crate::engine::Object;
use crate::object::{function, some, text};
use crate::words::Words;

type Number = extern "system-unwind" fn(Object, Object) -> u32;
type Real = extern "system-unwind" fn(Object, Object) -> f32;
type Set = extern "system-unwind" fn(Object, Object, u32);
type SetReal = extern "system-unwind" fn(Object, Object, f32);
type SetObject = extern "system-unwind" fn(Object, Object, u32, Object);
type By = extern "system-unwind" fn(Object, Object, u32) -> Object;
type Get = extern "system-unwind" fn(Object, Object) -> Object;
type Give = extern "system-unwind" fn(Object, Object, Object);
type Do = extern "system-unwind" fn(Object, Object);
type Is = extern "system-unwind" fn(Object, Object) -> bool;
type Switch = extern "system-unwind" fn(Object, Object, bool);
type Has = extern "system-unwind" fn(Object, Object, u32, u32) -> bool;
type Change = extern "system-unwind" fn(Object, Object, u32, u32, f32, f32, u32, u32);

/// Nenhum movimento.
pub(crate) const NONE: u32 = u32::MAX;
/// Camadas que se olham, e quantas cabem num texto.
pub(crate) const LAYERS: u32 = 16;
/// Como se passa de um movimento a outro quando ninguém diz: `via.motion.InterpolationMode.CrossFade` e `InterpolationCurve.Smooth`.
const FADE: Fade = Fade {
    frames: 8.0,
    mode: 2,
    curve: 1,
};
/// Uma camada que se cala: o motor a leva até o vazio, aos poucos, como no corpo de quem joga. Zerar o peso dela faz o braço saltar.
const LEAVES: Fade = Fade {
    frames: 30.0,
    mode: 2,
    curve: 3,
};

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
    all.iter().map(one).collect::<Vec<_>>().join(" ")
}

pub(crate) fn one(m: &Move) -> String {
    format!(
        "{}:{}.{}.{}.{}.{}",
        m.layer, m.bank, m.id, m.mask, m.mode, m.again
    )
}

/// O que não der para ler fica de fora: o texto vem de outro computador.
pub fn read(text: &str) -> Vec<Move> {
    let all = Heard::read(text, Instant::now()).all;
    all.into_iter().map(|t| t.what).collect()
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
    /// 1 = a velocidade com que foi feito.
    pub speed: f32,
    /// Quanto a camada conta: de 0 a 1.
    pub weight: f32,
    pub loops: bool,
    /// Tocado no espelho: a esquerda faz o que era da direita.
    pub mirrored: bool,
    /// Como o jogo passou a ele.
    pub fade: Option<Fade>,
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

/// De quanto em quanto tempo conferir se os bancos do corpo ainda são os que pusemos.
const FIT_AGAIN: Duration = Duration::from_secs(1);
/// Um banco leva uns quadros para carregar: só depois disto o movimento falta mesmo.
const LACKS: Duration = Duration::from_millis(700);
/// O corpo perto assim do quadro do amigo segue no passo dele; mais longe, corre ou espera; e daqui em diante, vai direto ao quadro certo.
const CLOSE: f32 = 0.75;
const FAR: f32 = 15.0;
/// Em quanto tempo ele alcança o quadro do amigo, e uma camada chega ao peso pedido.
const CATCH_S: f32 = 0.3;
const FADE_S: f32 = 0.12;

/// O que uma camada do corpo toca agora.
#[derive(Clone, Copy, Debug, PartialEq)]
struct On {
    what: Move,
    weight: f32,
    speed: f32,
    /// Trocaram-se os bancos: é tocado de novo, agora do lugar certo.
    stale: bool,
    /// Acabou de ser pedido: o motor ainda está no anterior.
    fresh: bool,
}

/// O que um corpo nosso está tocando.
#[derive(Default)]
pub struct Playing {
    now: HashMap<u32, On>,
    /// Em que camada do corpo toca cada camada do amigo: o corpo de um policial tem menos que o de quem joga.
    places: HashMap<u32, u32>,
    /// As que se calaram, da mais antiga à mais nova. O lugar continua delas, porque o motor ainda as leva até o vazio: outra que o tomasse
    /// na hora cortaria isso no meio, e o corpo inteiro saltava.
    left: Vec<u32>,
    fitted: Option<Instant>,
    /// Os bancos fixos que já se tentou pôr, e o tipo de banco do amigo.
    asset: Option<String>,
    kind: Option<u32>,
    /// Os bancos que fizemos para este corpo. Só para reconhecê-los na lista dele: quem os guarda, e os solta, é o corpo.
    made: Vec<usize>,
    /// Os movimentos que faltam: desde quando, e se já se disse.
    lacks: HashMap<(u32, u32), (Instant, bool)>,
    stepped: Option<Instant>,
    /// Os valores da mistura que pusemos por último.
    reached: Vec<f32>,
}

/// De onde vêm os movimentos do corpo de um amigo. Nada aqui muda no corpo de quem empresta.
#[derive(Default)]
pub struct Banks {
    /// Os da arma na mão do amigo.
    pub weapon: Vec<Object>,
    /// Os da arma na mão de quem empresta: não valem para o amigo.
    pub not: Vec<Object>,
    /// Os das peças do cenário perto dele (`via.motion.MotionBankResourceHolder`): uma escada empresta os seus só a quem a usa, e quem
    /// empresta aqui pode estar longe dela.
    pub scene: Vec<Object>,
}

/// Um banco que se quer num corpo: os arquivos dele e, se veio de outro banco, os ajustes.
#[derive(Clone, Copy)]
struct Source {
    files: [Option<Object>; 2],
    tuned: Option<Tuned>,
}

#[derive(Clone, Copy, PartialEq)]
struct Tuned {
    numbers: [u32; 5],
    switches: [bool; 3],
}

/// Os bancos feitos por nós. O motor supõe que cada `DynamicMotionBank` está num corpo só: guarda nele quem é o dono, e cada corpo monta os
/// seus na sua thread. O mesmo objeto em dois corpos é montado pelas duas ao mesmo tempo, e o jogo fecha (visto em 30/12/2026).
struct Own {
    /// Um banco novo e vazio.
    make: Box<dyn Fn(Object) -> Option<Object> + Send + Sync>,
    files: [(Get, Give); 2],
    numbers: [(Number, Set); 5],
    switches: [(Is, Switch); 3],
    /// O mesmo arquivo. O jogo entrega um objeto novo a cada pergunta: comparar os objetos nunca daria igual.
    same: extern "system-unwind" fn(Object, Object, Object) -> bool,
}

impl Own {
    fn find(types: &Db) -> Result<Self, String> {
        type Create = extern "system-unwind" fn(Object, Object) -> Object;
        const TYPE: &[&str] = &["System.Type"];
        // SAFETY: as assinaturas são as que o banco diz, no formato do motor.
        unsafe {
            let words = Words::find(types)?;
            let create: Create = function(types, "System.Activator", "CreateInstance", TYPE)?;
            let number = |name: &str| {
                Ok::<_, String>((
                    function(types, EXTRA, &format!("get_{name}"), &[])?,
                    function(types, EXTRA, &format!("set_{name}"), &[])?,
                ))
            };
            let switch = |name: &str| {
                Ok::<_, String>((
                    function(types, EXTRA, &format!("get_{name}"), &[])?,
                    function(types, EXTRA, &format!("set_{name}"), &[])?,
                ))
            };
            let file = |name: &str| {
                Ok::<_, String>((
                    function(types, EXTRA, &format!("get_{name}"), &[])?,
                    function(types, EXTRA, &format!("set_{name}"), &[])?,
                ))
            };
            Ok(Self {
                make: Box::new(move |c| some(create(c, words.class(c, EXTRA)?))),
                files: [file("MotionBank")?, file("MotionList")?],
                numbers: [
                    number("Priority")?,
                    number("Order")?,
                    number("BankID")?,
                    number("BankType")?,
                    number("BankTypeMaskBit")?,
                ],
                switches: [
                    switch("OverwriteBankID")?,
                    switch("OverwriteBankType")?,
                    switch("OverwriteBankTypeMaskBit")?,
                ],
                same: function(types, "via.ResourceHolder", "Equals", &["System.Object"])?,
            })
        }
    }

    fn read(&self, c: Object, bank: Object) -> Source {
        Source {
            files: self.files.map(|(get, _)| some(get(c, bank))),
            tuned: Some(Tuned {
                numbers: self.numbers.map(|(get, _)| get(c, bank)),
                switches: self.switches.map(|(get, _)| get(c, bank)),
            }),
        }
    }

    /// Os mesmos arquivos e os mesmos ajustes. Sem ajustes pedidos, quaisquer servem.
    fn alike(&self, c: Object, a: &Source, b: &Source) -> bool {
        let tuned = a.tuned.zip(b.tuned).is_none_or(|(a, b)| a == b);
        tuned && (a.files.iter().zip(b.files)).all(|(a, b)| self.same_file(c, *a, b))
    }

    fn same_file(&self, c: Object, a: Option<Object>, b: Option<Object>) -> bool {
        match (a, b) {
            (Some(a), Some(b)) => (self.same)(c, a, b),
            (a, b) => a.is_none() && b.is_none(),
        }
    }

    fn copy(&self, c: Object, from: &Source) -> Option<Object> {
        let made = (self.make)(c)?;
        for ((_, set), file) in self.files.iter().zip(from.files) {
            if let Some(file) = file {
                set(c, made, file);
            }
        }
        if let Some(tuned) = from.tuned {
            for ((_, set), n) in self.numbers.iter().zip(tuned.numbers) {
                set(c, made, n);
            }
            for ((_, set), on) in self.switches.iter().zip(tuned.switches) {
                set(c, made, on);
            }
        }
        Some(made)
    }
}

/// Para cada coisa pedida, na mesma ordem, uma de `has` que ainda não serviu a outra, ou uma nova. Refazer o que já existe faria o corpo
/// carregar tudo outra vez.
fn kept_or_made<T: Copy, W>(
    has: &[T],
    wanted: &[W],
    same: impl Fn(&T, &W) -> bool,
    make: impl Fn(&W) -> Option<T>,
) -> Vec<T> {
    let mut left = has.to_vec();
    let one = |w| match left.iter().position(|t| same(t, w)) {
        Some(at) => Some(left.remove(at)),
        None => make(w),
    };
    wanted.iter().filter_map(one).collect()
}

/// Misturas que uma camada pode guardar: o número vem do jogo, e cada uma custa memória e tempo.
const MOST_KEPT: u32 = 8;

const EXTRA: &str = "via.motion.DynamicMotionBank";

impl Playing {
    /// O que falta tocar, e as camadas que se calam.
    fn news(&self, wanted: &[Move]) -> (Vec<Move>, Vec<u32>) {
        let on = |m: &Move| self.now.get(&m.layer).filter(|on| !on.stale);
        let new = wanted
            .iter()
            .filter(|m| on(m).map(|on| on.what) != Some(**m));
        let quiet = |layer: &&u32| **layer != 0 && wanted.iter().all(|m| m.layer != **layer);
        let quiet = self.now.keys().filter(quiet).copied().collect();
        (new.copied().collect(), quiet)
    }

    /// A camada de um corpo com `count` delas onde a camada `layer` do amigo toca: a mesma, se der, ou a mais alta sem uso.
    fn place(&mut self, layer: u32, count: u32) -> Option<u32> {
        if layer == 0 {
            return (count > 0).then_some(0);
        }
        self.left.retain(|l| *l != layer);
        if let Some(at) = self.places.get(&layer) {
            return Some(*at);
        }
        let free = |at: &u32| self.places.values().all(|used| used != at);
        let same = Some(layer).filter(|l| *l < count && free(l));
        let at = same.or_else(|| (1..count).rev().find(free));
        let at = match at {
            Some(at) => at,
            // Sem lugar livre, o de quem se calou há mais tempo.
            None if !self.left.is_empty() => self.places.remove(&self.left.remove(0))?,
            None => return None,
        };
        self.places.insert(layer, at);
        Some(at)
    }

    /// Uma camada se cala. Onde ela tocava.
    fn leave(&mut self, layer: u32) -> Option<u32> {
        self.now.remove(&layer);
        let at = self.places.get(&layer).copied()?;
        self.left.push(layer);
        Some(at)
    }

    /// O corpo todo passa agora a outro movimento? O mesmo, tocado de novo por causa dos bancos, não conta.
    fn begins(&self, wanted: &[Move]) -> bool {
        let next = wanted.iter().find(|m| m.layer == 0);
        next.is_some_and(|m| self.now.get(&0).map(|on| on.what) != Some(*m))
    }

    /// Os bancos mudaram: tudo o que toca é tocado de novo.
    fn again(&mut self) {
        self.now.values_mut().for_each(|on| on.stale = true);
    }

    /// A arma do amigo ou a de quem empresta mudou: os bancos são conferidos já no próximo quadro.
    pub fn refit(&mut self) {
        self.fitted = None;
    }

    /// O movimento falta há tempo demais? E é a primeira vez que se nota?
    fn lacking(&mut self, m: &Move, now: Instant) -> (bool, bool) {
        let (since, said) = self.lacks.entry((m.bank, m.id)).or_insert((now, false));
        let lacks = now.duration_since(*since) >= LACKS;
        (lacks, lacks && !std::mem::replace(said, lacks))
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
    rate: Real,
    set_rate: SetReal,
    frame: Real,
    set_frame: SetReal,
    end: Real,
    speed: Real,
    set_speed: SetReal,
    loops: Is,
    mirrored: Is,
    set_mirrored: Switch,
    /// Os quadros, o modo e a curva da última passagem.
    fade: (Real, Number, Number),
    /// Quantas misturas a camada guarda além da que corre (`AdditionalInterpolationNum`). Falta em versões do motor.
    kept: Option<(Number, Set)>,
    has: Has,
    change: Change,
    extra_count: Number,
    set_extra_count: Set,
    extra: By,
    set_extra: SetObject,
    asset: Get,
    set_asset: Give,
    path: Get,
    setup: Do,
    kind: Number,
    set_kind: Set,
    blends: Result<Blends, String>,
    own: Own,
}

impl Calls {
    /// `named` = as variáveis do jogo que escolhem a mistura dos movimentos. Num jogo que não as tem, os movimentos seguem sem elas.
    pub fn find(types: &Db, named: &'static [Named]) -> Result<Self, String> {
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
                rate: function(types, LAYER, "get_BlendRate", &[])?,
                set_rate: function(types, LAYER, "set_BlendRate", &[])?,
                frame: function(types, LAYER, "get_Frame", &[])?,
                set_frame: function(types, LAYER, "set_Frame", &[])?,
                end: function(types, LAYER, "get_EndFrame", &[])?,
                speed: function(types, LAYER, "get_Speed", &[])?,
                set_speed: function(types, LAYER, "set_Speed", &[])?,
                loops: function(types, LAYER, "get_Loop", &[])?,
                mirrored: function(types, LAYER, "get_MirrorSymmetry", &[])?,
                set_mirrored: function(types, LAYER, "set_MirrorSymmetry", &[])?,
                fade: (
                    function(types, LAYER, "get_InterpolationFrame", &[])?,
                    function(types, LAYER, "get_LastInterpolationMode", &[])?,
                    function(types, LAYER, "get_InterpolationCurve", &[])?,
                ),
                kept: function(types, LAYER, "get_AdditionalInterpolationNum", &[])
                    .ok()
                    .zip(function(types, LAYER, "set_AdditionalInterpolationNum", &[]).ok()),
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
                asset: function(types, MOTION, "get_MotionBankAsset", &[])?,
                set_asset: function(types, MOTION, "set_MotionBankAsset", &[])?,
                path: function(types, "via.ResourceHolder", "get_ResourcePath", &[])?,
                setup: function(types, MOTION, "setupMotionBank", &[])?,
                kind: function(types, MOTION, "get_TargetBankType", &[])?,
                set_kind: function(types, MOTION, "set_TargetBankType", &[])?,
                blends: Blends::find(types, named),
                own: Own::find(types)?,
            })
        }
    }

    fn fade_of(&self, c: Object, at: Object) -> Option<Fade> {
        let frames = (self.fade.0)(c, at);
        frames.is_finite().then(|| Fade {
            frames: frames.max(0.0),
            mode: (self.fade.1)(c, at),
            curve: (self.fade.2)(c, at),
        })
    }

    /// O que as `most` primeiras camadas de um corpo tocam. Uma que o motor leva até o vazio vem sem movimento ([`NONE`]), com as juntas e a
    /// passagem dela; a do corpo todo nunca vem assim.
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
            let quiet = now.bank == NONE || now.id == NONE;
            (!quiet || layer > 0).then(|| Seen {
                now: Move {
                    id: if quiet { NONE } else { now.id },
                    ..now
                },
                frame: (self.frame)(c, at),
                end: (self.end)(c, at),
                speed: (self.speed)(c, at),
                weight: if layer == 0 { 1.0 } else { (self.rate)(c, at) },
                loops: (self.loops)(c, at),
                mirrored: (self.mirrored)(c, at),
                fade: self.fade_of(c, at),
            })
        };
        (0..count).filter_map(one).collect()
    }

    /// Os valores que escolhem a mistura dos movimentos dele agora.
    pub fn values(&self, c: Object, motion: Object) -> Vec<f32> {
        (self.blends.as_ref()).map_or_else(|_| Vec::new(), |b| b.seen(c, motion))
    }

    /// As variáveis de número que a lista do jogo não diz, para o registro.
    pub fn values_left_out(&self) -> Vec<String> {
        (self.blends.as_ref()).map_or_else(|_| Vec::new(), Blends::left_out)
    }

    /// Por que os valores da mistura não funcionam neste jogo, para o registro.
    pub fn no_values(&self) -> Option<&str> {
        self.blends.as_ref().err().map(String::as_str)
    }

    /// Que variação dos bancos o corpo usa agora (ferido, na água, com pouca luz): o mesmo número de movimento muda com ela.
    pub fn kind(&self, c: Object, motion: Object) -> u32 {
        (self.kind)(c, motion)
    }

    /// O número do arquivo de um banco (`via.motion.MotionBankResourceHolder`), igual em todos os computadores.
    pub fn file(&self, c: Object, holder: Object) -> Option<u32> {
        text((self.path)(c, holder)).map(|path| file(&path))
    }

    /// O mesmo, de um banco que está num corpo (`via.motion.DynamicMotionBank`).
    pub fn file_of(&self, c: Object, bank: Object) -> Option<u32> {
        let holder = some((self.own.files[0].0)(c, bank))?;
        self.file(c, holder)
    }

    /// Quantas camadas o corpo tem.
    pub fn layers(&self, c: Object, motion: Object) -> u32 {
        (self.count)(c, motion)
    }

    /// O corpo tem todos os movimentos de `wanted`? Em todas as camadas: o de uma peça do cenário toca por cima, com a de baixo parada.
    pub fn knows(&self, c: Object, motion: Object, wanted: &Heard) -> bool {
        (wanted.all.iter()).all(|t| (self.has)(c, motion, t.what.bank, t.what.id))
    }

    /// Toca em `motion` o que falta de `wanted`, com os bancos que ele já tem.
    pub fn play(&self, c: Object, motion: Object, playing: &mut Playing, wanted: &[Move]) {
        let (new, quiet) = playing.news(wanted);
        self.hush(c, motion, playing, quiet);
        for m in new {
            if (self.has)(c, motion, m.bank, m.id) {
                self.start(c, motion, playing, m, None, None);
            }
        }
    }

    fn hush(&self, c: Object, motion: Object, playing: &mut Playing, quiet: Vec<u32>) {
        for layer in quiet {
            playing.now.remove(&layer);
            let at = playing.places.remove(&layer);
            if let Some(at) = at.and_then(|at| some((self.layer)(c, motion, at))) {
                (self.set_rate)(c, at, 0.0);
            }
        }
    }

    /// O mesmo, para o corpo de um amigo: o peso fica, e o motor leva a camada até o vazio, como no jogo dele (`gone`).
    fn fade_out(
        &self,
        c: Object,
        motion: Object,
        playing: &mut Playing,
        quiet: Vec<u32>,
        gone: &[Leave],
    ) {
        for layer in quiet {
            let at = playing.leave(layer);
            if let Some(at) = at.and_then(|at| some((self.layer)(c, motion, at))) {
                let how = gone.iter().find(|l| l.layer == layer);
                if let Some(how) = how {
                    (self.set_mask)(c, at, how.mask);
                }
                let Fade {
                    frames,
                    mode,
                    curve,
                } = how.map_or(LEAVES, |how| how.fade);
                (self.change)(c, at, 0, NONE, 0.0, frames, mode, curve);
            }
        }
    }

    /// Quantas misturas cada camada de um corpo guarda, para o registro.
    pub fn kept(&self, c: Object, motion: Object) -> Vec<u32> {
        let Some((get, _)) = self.kept else {
            return Vec::new();
        };
        let all = 0..(self.count)(c, motion).min(LAYERS);
        all.filter_map(|l| Some(get(c, some((self.layer)(c, motion, l))?)))
            .collect()
    }

    /// A camada `at` guarda tantas misturas quanto a camada `layer` de quem empresta. Um movimento que corta uma mistura no meio precisa de lugar
    /// para ela: sem ele, o motor larga parada a pose de antes, e o quadril do amigo ia até 30 graus para longe a cada golpe encadeado.
    fn keep_as_many(&self, c: Object, lender: Object, layer: u32, at: Object) {
        let Some((get, set)) = self.kept else { return };
        if layer >= (self.count)(c, lender) {
            return;
        }
        let Some(from) = some((self.layer)(c, lender, layer)) else {
            return;
        };
        let wanted = get(c, from).min(MOST_KEPT);
        if get(c, at) < wanted {
            set(c, at, wanted);
        }
    }

    /// Começa um movimento, no quadro em que o amigo está nele.
    fn start(
        &self,
        c: Object,
        motion: Object,
        playing: &mut Playing,
        m: Move,
        beat: Option<(Beat, f32)>,
        lender: Option<Object>,
    ) {
        let at = playing.place(m.layer, (self.count)(c, motion));
        let Some(at) = at.and_then(|at| some((self.layer)(c, motion, at))) else {
            return;
        };
        if let Some(lender) = lender {
            self.keep_as_many(c, lender, m.layer, at);
        }
        let before = playing.now.get(&m.layer).copied();
        // Trocaram-se só os bancos: o movimento é o mesmo, e a passagem do jogo dele já foi.
        let same = before.is_some_and(|on| on.what == m);
        let fade = beat.and_then(|(b, _)| b.fade).filter(|_| !same);
        let fade = fade.unwrap_or(FADE);
        // Uma camada nova já entra com o peso do amigo: ela estava no vazio, e é o motor que a traz de lá aos poucos.
        let weight = beat.map_or(1.0, |(b, _)| before.map_or(b.weight, |on| on.weight));
        if m.layer > 0 {
            (self.set_mask)(c, at, m.mask);
            (self.set_mode)(c, at, m.mode);
            (self.set_rate)(c, at, weight);
        }
        let mut speed = 1.0;
        let mut frame = 0.0;
        if let Some((beat, due)) = beat {
            (speed, frame) = (beat.rate, due);
            if (self.mirrored)(c, at) != beat.mirrored {
                (self.set_mirrored)(c, at, beat.mirrored);
            }
            (self.set_speed)(c, at, speed);
        }
        let Fade {
            frames,
            mode,
            curve,
        } = fade;
        (self.change)(c, at, m.bank, m.id, frame, frames, mode, curve);
        let on = On {
            what: m,
            weight,
            speed,
            stale: false,
            fresh: true,
        };
        playing.now.insert(m.layer, on);
    }

    /// `motion`, o corpo de um amigo, faz o que ele faz no jogo dele: os movimentos de quem joga, no mesmo quadro, na mesma velocidade e com o
    /// mesmo peso. `lender` é quem joga aqui, que tem os bancos dele; `banks` só é perguntado quando é hora de conferi-los. Um movimento
    /// que não existe aqui dá lugar a `instead`, e volta na lista a primeira vez que falta.
    #[expect(clippy::too_many_arguments, reason = "um só lugar a chama")]
    pub fn mirror(
        &self,
        c: Object,
        motion: Object,
        playing: &mut Playing,
        heard: &Heard,
        lender: Object,
        banks: impl FnOnce() -> Banks,
        instead: &[Move],
        now: Instant,
    ) -> Vec<Move> {
        let old = |at: Option<Instant>| at.is_none_or(|t| now.duration_since(t) >= FIT_AGAIN);
        if old(playing.fitted) {
            playing.fitted = Some(now);
            if self.fit(c, lender, motion, &banks(), playing) {
                playing.again();
            }
        }
        if let Some(kind) = heard.kind {
            if (self.kind)(c, motion) != kind {
                (self.set_kind)(c, motion, kind);
            }
            if playing.kind.replace(kind) != Some(kind) {
                playing.again();
            }
        }
        let passed = playing.stepped.replace(now);
        let passed = passed.map_or(0.0, |t| now.duration_since(t).as_secs_f32());
        let wanted: Vec<Move> = heard.all.iter().map(|t| t.what).collect();
        if let Ok(blends) = &self.blends {
            let begins = playing.begins(&wanted).then_some(&heard.sides[..]);
            let reached = &mut playing.reached;
            blends.follow(c, motion, reached, &heard.values, begins, passed);
        }
        let (new, quiet) = playing.news(&wanted);
        self.fade_out(c, motion, playing, quiet, &heard.gone);
        let mut lacking = Vec::new();
        for m in new {
            if (self.has)(c, motion, m.bank, m.id) {
                playing.lacks.remove(&(m.bank, m.id));
                let beat = heard.beat(m.layer).map(|b| (b, heard.due(&b, 0.0, now)));
                self.start(c, motion, playing, m, beat, Some(lender));
                continue;
            }
            let (lacks, first) = playing.lacking(&m, now);
            if first {
                lacking.push(m);
            }
            if !lacks {
                continue;
            }
            if m.layer > 0 {
                self.fade_out(c, motion, playing, vec![m.layer], &[]);
            } else if let Some(other) = instead.iter().find(|o| o.layer == 0)
                && playing.now.get(&0).map(|on| on.what) != Some(*other)
                && (self.has)(c, motion, other.bank, other.id)
            {
                self.start(c, motion, playing, *other, None, Some(lender));
            }
        }
        self.keep_up(c, motion, playing, heard, passed, now);
        lacking
    }

    /// Cada camada segue o quadro, a velocidade e o peso do amigo, sem recomeçar o movimento.
    fn keep_up(
        &self,
        c: Object,
        motion: Object,
        playing: &mut Playing,
        heard: &Heard,
        passed: f32,
        now: Instant,
    ) {
        for timed in &heard.all {
            let layer = timed.what.layer;
            let on = (playing.now.get_mut(&layer)).filter(|on| on.what == timed.what);
            let Some((on, beat)) = on.zip(timed.beat) else {
                continue;
            };
            let place = playing.places.get(&layer).copied().unwrap_or(0);
            let Some(at) = some((self.layer)(c, motion, place)) else {
                continue;
            };
            if layer > 0 {
                let weight = toward(on.weight, beat.weight, passed / FADE_S);
                if weight != on.weight {
                    (self.set_rate)(c, at, weight);
                    on.weight = weight;
                }
            }
            // O motor só troca de movimento no próximo passo dele, embora já diga o número do novo: até lá, o quadro ainda é do anterior, e
            // acertá-lo o jogaria para o começo, bem quando se passa dele para o novo. O braço do amigo saltava 80 graus.
            if std::mem::take(&mut on.fresh) {
                continue;
            }
            let end = (self.end)(c, at);
            let behind = beat.behind((self.frame)(c, at), heard.due(&beat, end, now), end);
            let speed = catch_up(beat.rate, behind);
            if speed.is_none() {
                (self.set_frame)(c, at, heard.due(&beat, end, now));
            }
            let speed = speed.unwrap_or(beat.rate);
            if (speed - on.speed).abs() > 0.01 {
                (self.set_speed)(c, at, speed);
                on.speed = speed;
            }
        }
    }

    /// Põe em `to` bancos iguais aos de quem joga: os fixos e os que `from` tem, com os da arma do amigo no lugar dos da arma de `from`. O arquivo
    /// é o mesmo, mas o banco nunca é ([`Own`]). Verdadeiro = algo mudou. O número de um banco não basta: um policial tem outros movimentos
    /// sob os mesmos números.
    fn fit(
        &self,
        c: Object,
        from: Object,
        to: Object,
        banks: &Banks,
        playing: &mut Playing,
    ) -> bool {
        let asset = |of| some((self.asset)(c, of));
        let path = |of| text((self.path)(c, asset(of)?));
        let mut changed = false;
        // Uma vez só por recurso: se o jogo não aceitar, insistir a cada segundo recarregaria tudo.
        if let Some(theirs) = path(from)
            && path(to).as_ref() != Some(&theirs)
            && playing.asset.as_ref() != Some(&theirs)
            && let Some(asset) = asset(from)
        {
            (self.set_asset)(c, to, asset);
            (self.setup)(c, to);
            playing.asset = Some(theirs);
            changed = true;
        }
        let all = |of| {
            let count = (self.extra_count)(c, of).min(BANKS);
            (0..count).map(move |i| (self.extra)(c, of, i))
        };
        let read = |bank| self.own.read(c, bank);
        let lent = together(all(from).filter_map(some), banks);
        let mut wanted: Vec<_> = lent.into_iter().map(read).collect();
        for holder in &banks.scene {
            let scene = Source {
                files: [Some(*holder), None],
                tuned: None,
            };
            // Por último, e por isso ganham de um banco com o mesmo número: é dali que vem o que o amigo usa agora.
            if !(wanted.iter()).any(|w| self.own.same_file(c, w.files[0], scene.files[0])) {
                wanted.push(scene);
            }
        }
        wanted.truncate(BANKS as usize);
        let has: Vec<_> = all(to).collect();
        let ours = has.iter().filter(|b| playing.made.contains(&b.addr()));
        let ours: Vec<_> = ours.map(|b| (*b, read(*b))).collect();
        let same = |have: &(Object, Source), want: &Source| self.own.alike(c, &have.1, want);
        let make = |want: &Source| self.own.copy(c, want).map(|made| (made, *want));
        let new = kept_or_made(&ours, &wanted, same, make);
        let new: Vec<_> = new.into_iter().map(|(bank, _)| bank).collect();
        if has != new {
            self.place(c, to, &new);
            changed = true;
        }
        playing.made = new.iter().map(|b| b.addr()).collect();
        changed
    }

    /// Troca a lista de bancos de um corpo por `new`. Um banco que só muda de lugar não pode ficar sem ninguém que o guarde no meio da troca: o
    /// motor o apagaria na hora. Por isso a lista nova entra primeiro no fim da antiga.
    fn place(&self, c: Object, to: Object, new: &[Object]) {
        let (old, count) = ((self.extra_count)(c, to), new.len() as u32);
        let put = |from: u32| {
            for (i, bank) in (from..).zip(new) {
                (self.set_extra)(c, to, i, *bank);
            }
        };
        (self.set_extra_count)(c, to, old + count);
        put(old);
        put(0);
        // Esvaziar antes de encurtar: só assim o banco que sai deixa de apontar para este corpo.
        for i in count..old + count {
            (self.set_extra)(c, to, i, std::ptr::null_mut());
        }
        (self.set_extra_count)(c, to, count);
        // Quem sai de um lugar fica sem dono, mesmo que esteja em outro: posto de novo, volta a ter.
        put(0);
        (self.setup)(c, to);
    }
}

/// Bancos que um corpo pode ter por causa da arma, da roupa e do lugar.
const BANKS: u32 = 64;

/// Os bancos do corpo de um amigo: os de quem empresta que não são da arma deste, e depois os da arma do amigo. A ordem é a do jogo: quando dois
/// bancos têm o mesmo número, vale o último. Com os da arma na frente, os movimentos comuns tomavam o lugar dos dela.
pub fn together(lent: impl Iterator<Item = Object>, banks: &Banks) -> Vec<Object> {
    let mut seen = std::collections::HashSet::new();
    let own = banks.weapon.iter().copied();
    let mut own: Vec<_> = own.filter(|b| seen.insert(*b)).collect();
    own.truncate(BANKS as usize);
    let lent = lent.filter(|b| !banks.not.contains(b) && seen.insert(*b));
    let mut all: Vec<_> = lent.take(BANKS as usize - own.len()).collect();
    all.extend(own);
    all
}

fn toward(now: f32, to: f32, step: f32) -> f32 {
    now + (to - now).clamp(-step, step)
}

/// A velocidade para o corpo `behind` quadros atrás alcançar o amigo. `None` = longe demais: vai direto ao quadro.
fn catch_up(rate: f32, behind: f32) -> Option<f32> {
    if behind.abs() > FAR {
        return None;
    }
    let more = if behind.abs() < CLOSE {
        0.0
    } else {
        behind / (crate::beat::FPS * CATCH_S)
    };
    Some((rate + more).clamp(0.0, rate + 1.0))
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
            speed: 1.0,
            weight: 1.0,
            loops: false,
            mirrored: false,
            fade: None,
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
    fn a_layer_on_its_way_out_keeps_its_place() {
        let mut p = Playing::default();
        assert_eq!([1, 3, 4, 5].map(|l| p.place(l, 6)), [1, 3, 4, 5].map(Some));
        assert_eq!(p.leave(5), Some(5));
        assert_eq!(p.place(6, 6), Some(2), "a 5 ainda está saindo");
        assert_eq!(p.place(5, 6), Some(5), "voltou para o lugar dela");
        assert_eq!(p.place(7, 6), None, "todas tocam");
        assert_eq!((p.leave(4), p.leave(1)), (Some(4), Some(1)));
        assert_eq!(p.place(7, 6), Some(4), "o de quem saiu primeiro");
        assert_eq!(p.place(4, 6), Some(1));
        assert_eq!(p.place(1, 6), None);
    }

    #[test]
    fn only_what_changed_is_played() {
        let mut p = Playing::default();
        let all = read("0:1.2.0.0.0 6:1.3.0.0.0");
        assert_eq!(p.news(&all).0, all);
        let on = |what: &Move| On {
            what: *what,
            weight: 1.0,
            speed: 1.0,
            stale: false,
            fresh: false,
        };
        p.now.extend(all.iter().map(|m| (m.layer, on(m))));
        assert_eq!(p.news(&all), (vec![], vec![]));
        assert_eq!(p.news(&all[..1]), (vec![], vec![6]));
        // Bancos trocados: tudo de novo, até cada um começar.
        p.again();
        assert_eq!(p.news(&all).0, all);
    }

    #[test]
    fn a_friends_weapon_brings_its_own_moves() {
        let mut at = [0u8; 5];
        let [a, b, mine, theirs, _] = std::array::from_fn(|i| (&raw mut at[i]).cast());
        let banks = Banks {
            weapon: vec![theirs],
            not: vec![mine],
            ..Banks::default()
        };
        let all = |banks| together([a, mine, b].into_iter(), banks);
        // Por último: o jogo fica com o último de cada número, e os comuns não podem tomar o lugar dos da arma.
        assert_eq!(all(&banks), [a, b, theirs]);
        // A mesma arma nos dois: o banco dela fica, uma vez.
        let same = Banks {
            weapon: vec![mine],
            not: vec![mine],
            ..Banks::default()
        };
        assert_eq!(all(&same), [a, b, mine]);
        assert_eq!(all(&Banks::default()), [a, mine, b]);
    }

    #[test]
    fn a_body_behind_hurries_and_one_far_behind_goes_straight_there() {
        assert_eq!(catch_up(1.0, 0.5), Some(1.0));
        let faster = catch_up(1.0, 6.0).unwrap();
        assert!(faster > 1.2 && faster < 2.0, "{faster}");
        assert!(catch_up(1.0, -6.0).unwrap() < 0.8);
        assert_eq!(catch_up(0.0, -6.0), Some(0.0), "não anda para trás");
        assert_eq!(catch_up(1.0, 40.0), None);
    }

    #[test]
    fn a_move_that_never_comes_is_told_once() {
        let mut p = Playing::default();
        let m = read("0:4400.12.0.0.0")[0];
        let now = Instant::now();
        assert_eq!(p.lacking(&m, now), (false, false), "ainda carrega");
        assert_eq!(p.lacking(&m, now + LACKS), (true, true));
        assert_eq!(p.lacking(&m, now + LACKS * 2), (true, false));
    }
}

/// O `fit` inteiro, com um motor de mentira que conta quem guarda cada banco, como o de verdade.
#[cfg(test)]
mod fit_tests {
    use super::*;
    use std::cell::RefCell;

    #[derive(Clone, Default)]
    struct Bank {
        file: usize,
        list: usize,
        numbers: [u32; 5],
        switches: [bool; 3],
        /// Quantos lugares o guardam, e em que corpo ele diz estar.
        kept: u32,
        owner: usize,
    }

    #[derive(Default)]
    struct World {
        bodies: HashMap<usize, Vec<usize>>,
        banks: HashMap<usize, Bank>,
        made: usize,
        /// Trocas numa lista de bancos.
        writes: usize,
        /// Os movimentos que começaram, e como se passou a eles.
        fades: Vec<(u32, Fade)>,
        /// O que a camada toca, e os quadros a que se levou cada movimento.
        plays: u32,
        frames: Vec<(u32, f32)>,
        rates: Vec<f32>,
        masks: Vec<u32>,
        /// Quantas misturas cada camada guarda, e as vezes em que isso mudou.
        kept: HashMap<usize, u32>,
        kept_writes: usize,
    }

    thread_local!(static WORLD: RefCell<World> = RefCell::default());

    fn world<T>(f: impl FnOnce(&mut World) -> T) -> T {
        WORLD.with_borrow_mut(f)
    }

    fn at(of: usize) -> Object {
        std::ptr::with_exposed_provenance_mut(of)
    }

    /// Lugares que parecem endereços do jogo.
    const LEON: usize = 0x1_0000_0000;
    const FRIEND: usize = 0x1_0000_1000;
    const BANK: usize = 0x2_0000_0000;
    const MADE: usize = 0x3_0000_0000;
    const FILE: usize = 0x4_0000_0000;

    impl World {
        fn bank(&mut self, at: Object) -> &mut Bank {
            self.banks.get_mut(&at.addr()).expect("um banco já apagado")
        }

        fn drop(&mut self, bank: usize) {
            if bank == 0 {
                return;
            }
            let b = self.banks.get_mut(&bank).expect("apagado duas vezes");
            b.kept -= 1;
            if b.kept == 0 {
                self.banks.remove(&bank);
            }
        }

        /// Um banco do jogo, guardado também pela arma ou pela roupa.
        fn add(&mut self, bank: usize, file: usize) {
            let new = Bank {
                file: FILE + file * 0x100,
                kept: 1,
                ..Bank::default()
            };
            self.banks.insert(BANK + bank * 0x100, new);
        }

        fn body(&mut self, of: usize, banks: &[usize]) {
            let banks: Vec<_> = banks.iter().map(|b| BANK + b * 0x100).collect();
            for bank in &banks {
                let bank = self.bank(at(*bank));
                bank.kept += 1;
                bank.owner = of;
            }
            self.bodies.insert(of, banks);
        }

        /// Os arquivos de um corpo, na ordem.
        fn files(&self, of: usize) -> Vec<usize> {
            let file = |b: &usize| (self.banks[b].file - FILE) / 0x100;
            self.bodies[&of].iter().map(file).collect()
        }
    }

    extern "system-unwind" fn count(_: Object, of: Object) -> u32 {
        world(|w| w.bodies[&of.addr()].len() as u32)
    }

    extern "system-unwind" fn set_count(_: Object, of: Object, count: u32) {
        world(|w| {
            let all = w.bodies.get_mut(&of.addr()).unwrap();
            let gone = all.split_off(all.len().min(count as usize));
            all.resize(count as usize, 0);
            gone.into_iter().for_each(|b| w.drop(b));
            w.writes += 1;
        });
    }

    extern "system-unwind" fn extra(_: Object, of: Object, i: u32) -> Object {
        world(|w| at(w.bodies[&of.addr()][i as usize]))
    }

    /// Como `re4.exe+3fd0cf0`: solta o antigo, que fica sem dono, e o novo ganha este se não tiver nenhum.
    extern "system-unwind" fn set_extra(_: Object, of: Object, i: u32, bank: Object) {
        world(|w| {
            let slot = &mut w.bodies.get_mut(&of.addr()).unwrap()[i as usize];
            let old = std::mem::replace(slot, bank.addr());
            if old != 0 {
                w.bank(at(old)).owner = 0;
            }
            if !bank.is_null() {
                let new = w.bank(bank);
                new.kept += 1;
                if new.owner == 0 {
                    new.owner = of.addr();
                }
            }
            w.drop(old);
            w.writes += 1;
        });
    }

    extern "system-unwind" fn file(_: Object, bank: Object) -> Object {
        world(|w| at(w.bank(bank).file))
    }

    extern "system-unwind" fn set_file(_: Object, bank: Object, file: Object) {
        world(|w| w.bank(bank).file = file.addr());
    }

    extern "system-unwind" fn movements(_: Object, bank: Object) -> Object {
        world(|w| at(w.bank(bank).list))
    }

    extern "system-unwind" fn set_movements(_: Object, bank: Object, list: Object) {
        world(|w| w.bank(bank).list = list.addr());
    }

    extern "system-unwind" fn tuned<const N: usize>(_: Object, bank: Object) -> u32 {
        world(|w| w.bank(bank).numbers[N])
    }

    extern "system-unwind" fn tune<const N: usize>(_: Object, bank: Object, to: u32) {
        world(|w| w.bank(bank).numbers[N] = to);
    }

    extern "system-unwind" fn switched<const N: usize>(_: Object, bank: Object) -> bool {
        world(|w| w.bank(bank).switches[N])
    }

    extern "system-unwind" fn switch<const N: usize>(_: Object, bank: Object, to: bool) {
        world(|w| w.bank(bank).switches[N] = to);
    }

    extern "system-unwind" fn same(_: Object, a: Object, b: Object) -> bool {
        a == b
    }

    extern "system-unwind" fn nothing(_: Object, _: Object) -> Object {
        std::ptr::null_mut()
    }

    extern "system-unwind" fn done(_: Object, _: Object) {}
    extern "system-unwind" fn number(_: Object, _: Object) -> u32 {
        0
    }
    extern "system-unwind" fn real(_: Object, _: Object) -> f32 {
        0.0
    }
    extern "system-unwind" fn set(_: Object, _: Object, _: u32) {}
    extern "system-unwind" fn set_real(_: Object, _: Object, _: f32) {}
    extern "system-unwind" fn give(_: Object, _: Object, _: Object) {}
    extern "system-unwind" fn has(_: Object, _: Object, _: u32, _: u32) -> bool {
        true
    }
    extern "system-unwind" fn change(
        _: Object,
        _: Object,
        _: u32,
        id: u32,
        _: f32,
        frames: f32,
        mode: u32,
        curve: u32,
    ) {
        let fade = Fade {
            frames,
            mode,
            curve,
        };
        world(|w| {
            w.fades.push((id, fade));
            // Como o de verdade: já diz o número do novo, com o quadro ainda no anterior.
            w.plays = id;
        });
    }

    extern "system-unwind" fn one(_: Object, _: Object) -> u32 {
        1
    }

    extern "system-unwind" fn some_layer(_: Object, _: Object, _: u32) -> Object {
        at(BANK)
    }

    extern "system-unwind" fn ninety(_: Object, _: Object) -> f32 {
        90.0
    }

    extern "system-unwind" fn plays(_: Object, _: Object) -> u32 {
        world(|w| w.plays)
    }

    extern "system-unwind" fn set_frame(_: Object, _: Object, to: f32) {
        world(|w| w.frames.push((w.plays, to)));
    }

    /// Um movimento que não se repete chega ao fim e outro começa. O motor ainda toca o de antes, e acertar o quadro dele o levava de volta ao
    /// começo: o braço do amigo saltava 80 graus.
    #[test]
    fn a_move_gives_way_to_the_next_as_in_the_friends_game() {
        begin();
        // A camada de mentira.
        world(|w| w.add(0, 0));
        let calls = Calls {
            count: one,
            layer: some_layer,
            bank: number,
            id: plays,
            frame: ninety,
            set_frame,
            end: ninety,
            ..calls()
        };
        let mut playing = Playing::default();
        let now = Instant::now();
        let mut hear = |text: &str| {
            let (heard, banks) = (Heard::read(text, now), Banks::default);
            let c = std::ptr::null_mut();
            playing.fitted = Some(now);
            calls.mirror(
                c,
                at(FRIEND),
                &mut playing,
                &heard,
                at(LEON),
                banks,
                &[],
                now,
            );
            world(|w| (w.fades.pop(), std::mem::take(&mut w.frames)))
        };
        let told = Fade {
            frames: 20.0,
            mode: 5,
            curve: 3,
        };
        assert_eq!(
            hear("0:0.1.0.0.0.90.100.100.0.90"),
            (Some((1, FADE)), vec![])
        );
        // O 1 acabou, e o amigo já passou ao 2: passa-se como ele passou, e o quadro do 1 fica onde está.
        let next = "0:0.2.0.0.0.4.100.100.0.90.20.5.3";
        assert_eq!(
            hear(next),
            (Some((2, told)), vec![]),
            "o motor ainda está no 1"
        );
        // Trocado, ele é levado ao quadro certo.
        assert_eq!(hear(next), (None, vec![(2, 4.0)]));
        // Um valor sem sentido não passa.
        for odd in ["9999.1.1", "20.8.1", "20.1.4", "-3.1.1", "NaN.1.1"] {
            let (fade, _) = hear(&format!("0:0.4.0.0.0.0.100.100.0.90.{odd}"));
            assert_eq!(fade, Some((4, FADE)), "{odd}");
            hear("0:0.3.0.0.0.0.100.100.0.90");
        }
        // Quem só manda o número do movimento, como um inimigo copiado, fica com a passagem de sempre.
        assert_eq!(hear("0:0.5.0.0.0"), (Some((5, FADE)), vec![]));
    }

    /// A camada de cada corpo é outra.
    extern "system-unwind" fn own_layer(_: Object, body: Object, layer: u32) -> Object {
        at(body.addr() + 0x10 + layer as usize)
    }

    extern "system-unwind" fn kept(_: Object, layer: Object) -> u32 {
        world(|w| w.kept.get(&layer.addr()).copied().unwrap_or(0))
    }

    extern "system-unwind" fn keep(_: Object, layer: Object, to: u32) {
        world(|w| {
            w.kept.insert(layer.addr(), to);
            w.kept_writes += 1;
        });
    }

    /// A guarda com a faca, apertada depressa: a subida corta a descida no meio. O corpo de um policial não guardava a mistura cortada.
    #[test]
    fn the_friends_body_keeps_as_many_blends_as_the_lender() {
        begin();
        world(|w| w.add(0, 0));
        let calls = Calls {
            count: two,
            layer: own_layer,
            kept: Some((kept, keep)),
            ..calls()
        };
        let layer = |body: usize, l: usize| body + 0x10 + l;
        world(|w| {
            // As camadas de mentira.
            for body in [LEON, FRIEND] {
                (0..2).for_each(|l| _ = w.banks.insert(layer(body, l), Bank::default()));
            }
            w.kept.extend([
                (layer(LEON, 0), 3),
                (layer(LEON, 1), 5000),
                (layer(FRIEND, 0), 1),
            ]);
        });
        let mut playing = Playing::default();
        let now = Instant::now();
        let mut hear = |text: &str| {
            let heard = Heard::read(text, now);
            let (c, banks) = (std::ptr::null_mut(), Banks::default);
            playing.fitted = Some(now);
            let playing = &mut playing;
            calls.mirror(c, at(FRIEND), playing, &heard, at(LEON), banks, &[], now);
            let all = [0, 1].map(|l| world(|w| w.kept.get(&layer(FRIEND, l)).copied()));
            (all, world(|w| std::mem::take(&mut w.kept_writes)))
        };
        assert_eq!(hear("0:0.1.0.0.0.0.100.100.0.90"), ([Some(3), None], 1));
        assert_eq!(
            hear("0:0.2.0.0.0.0.100.100.0.90"),
            ([Some(3), None], 0),
            "só uma vez"
        );
        let arms = "0:0.2.0.0.0.0.100.100.0.90 1:0.7.0.0.0.0.100.100.0.90";
        assert_eq!(
            hear(arms),
            ([Some(3), Some(MOST_KEPT)], 1),
            "um número absurdo não passa"
        );
        let leon = world(|w| w.kept[&layer(LEON, 0)]);
        assert_eq!(leon, 3, "nada muda no corpo de quem empresta");
    }

    extern "system-unwind" fn two(_: Object, _: Object) -> u32 {
        2
    }

    extern "system-unwind" fn set_mask(_: Object, _: Object, to: u32) {
        world(|w| w.masks.push(to));
    }

    extern "system-unwind" fn set_rate(_: Object, _: Object, to: f32) {
        world(|w| w.rates.push(to));
    }

    /// Os braços passam a seguir as pernas (ao mirar, por exemplo): a camada deles se cala. Zerar o peso dela fazia o cano saltar 34 graus.
    #[test]
    fn a_quiet_layer_fades_out_by_the_engine() {
        begin();
        world(|w| w.add(0, 0));
        let calls = Calls {
            count: two,
            layer: some_layer,
            set_rate,
            set_mask,
            ..calls()
        };
        let mut playing = Playing::default();
        let now = Instant::now();
        let mut hear = |text: &str| {
            let heard = Heard::read(text, now);
            let (c, banks) = (std::ptr::null_mut(), Banks::default);
            playing.fitted = Some(now);
            calls.mirror(
                c,
                at(FRIEND),
                &mut playing,
                &heard,
                at(LEON),
                banks,
                &[],
                now,
            );
            world(|w| (std::mem::take(&mut w.fades), std::mem::take(&mut w.rates)))
        };
        let legs = "0:0.1.0.0.0.0.100.100.0.90";
        let (_, rates) = hear(&format!("{legs} 1:0.7.0.0.0.0.100.60.0.90"));
        assert_eq!(rates, [0.6], "entra já com o peso do amigo");
        assert_eq!(hear(legs), (vec![(NONE, LEAVES)], vec![]));
        // Como o jogo dele diz: com outras juntas, e a passagem dele.
        hear(&format!("{legs} 1:0.7.10.0.0.0.100.60.0.90"));
        world(|w| w.masks.clear());
        let told = Fade { curve: 1, ..LEAVES };
        let gone = hear(&format!("{legs} x:1.3.30.2.1"));
        assert_eq!(gone, (vec![(NONE, told)], vec![]));
        assert_eq!(world(|w| std::mem::take(&mut w.masks)), [3]);
    }

    /// Um banco novo ainda não é guardado por ninguém.
    fn make(_: Object) -> Option<Object> {
        world(|w| {
            let bank = MADE + w.made * 0x100;
            w.made += 1;
            w.banks.insert(bank, Bank::default());
            Some(at(bank))
        })
    }

    fn calls() -> Calls {
        Calls {
            count: number,
            layer: extra,
            bank: number,
            id: number,
            mask: number,
            set_mask: set,
            mode: number,
            set_mode: set,
            rate: real,
            set_rate: set_real,
            frame: real,
            set_frame: set_real,
            end: real,
            speed: real,
            set_speed: set_real,
            loops: switched::<0>,
            mirrored: switched::<0>,
            set_mirrored: switch::<0>,
            fade: (real, number, number),
            kept: None,
            has,
            change,
            extra_count: count,
            set_extra_count: set_count,
            extra,
            set_extra,
            asset: nothing,
            set_asset: give,
            path: nothing,
            setup: done,
            kind: number,
            set_kind: set,
            blends: Err(String::new()),
            own: Own {
                make: Box::new(make),
                files: [(file, set_file), (movements, set_movements)],
                numbers: [
                    (tuned::<0>, tune::<0>),
                    (tuned::<1>, tune::<1>),
                    (tuned::<2>, tune::<2>),
                    (tuned::<3>, tune::<3>),
                    (tuned::<4>, tune::<4>),
                ],
                switches: [
                    (switched::<0>, switch::<0>),
                    (switched::<1>, switch::<1>),
                    (switched::<2>, switch::<2>),
                ],
                same,
            },
        }
    }

    fn fit(banks: &Banks, playing: &mut Playing) -> bool {
        calls().fit(std::ptr::null_mut(), at(LEON), at(FRIEND), banks, playing)
    }

    /// Nenhum banco nos dois corpos, cada um com o dono certo, e nada nosso esquecido.
    fn check() {
        world(|w| {
            let (leon, friend) = (&w.bodies[&LEON], &w.bodies[&FRIEND]);
            assert!(leon.iter().all(|b| !friend.contains(b)), "dividido");
            for (body, banks) in [(LEON, leon), (FRIEND, friend)] {
                assert!(banks.iter().all(|b| w.banks[b].owner == body), "sem dono");
            }
            let ours = w.banks.keys().filter(|b| (MADE..FILE).contains(b));
            assert_eq!(ours.count(), friend.len(), "sobrou banco nosso");
        });
    }

    fn weapon(weapon: usize, not: usize) -> Banks {
        Banks {
            weapon: vec![at(BANK + weapon * 0x100)],
            not: vec![at(BANK + not * 0x100)],
            ..Banks::default()
        }
    }

    /// Leon com o comum (1), a pistola (2) e outro comum (3); a espingarda é o 4. O corpo do amigo nasce com um dele (5).
    fn begin() {
        world(|w| {
            *w = World::default();
            (1..6).for_each(|i| w.add(i, i));
            w.body(LEON, &[1, 2, 3]);
            w.body(FRIEND, &[5]);
        });
    }

    #[test]
    fn the_two_bodies_never_share_a_bank() {
        begin();
        let mut playing = Playing::default();
        let shotgun = weapon(4, 2);
        assert!(fit(&shotgun, &mut playing));
        check();
        assert_eq!(world(|w| w.files(FRIEND)), [1, 3, 4], "a ordem de sempre");
        assert_eq!(world(|w| w.files(LEON)), [1, 2, 3], "o dele não muda");
        // Conferir de novo não faz nem mexe em nada.
        let before = world(|w| (w.made, w.writes));
        assert!(!fit(&shotgun, &mut playing));
        assert_eq!(world(|w| (w.made, w.writes)), before);
    }

    #[test]
    fn changing_weapons_many_times_leaves_nothing_behind() {
        begin();
        let mut playing = Playing::default();
        fit(&weapon(4, 2), &mut playing);
        for i in 0..100 {
            // A arma do amigo vai e volta, e os bancos do Leon trocam de lugar.
            world(|w| w.bodies.get_mut(&LEON).unwrap().rotate_left(1));
            let made = world(|w| w.made);
            assert!(fit(&weapon([2, 4][i % 2], 2), &mut playing));
            check();
            assert_eq!(world(|w| w.made), made + 1, "só o da arma é novo");
        }
        // O corpo sai: os bancos dele vão junto.
        set_count(at(0), at(FRIEND), 0);
        world(|w| assert!(w.banks.keys().all(|b| *b < MADE)));
    }

    #[test]
    fn the_copy_is_the_same_in_everything_else() {
        begin();
        world(|w| {
            let bank = w.bank(at(BANK + 0x300));
            bank.list = FILE + 0x9000;
            (bank.numbers, bank.switches) = ([1, 2, 3, 4, 5], [true, false, true]);
        });
        let mut playing = Playing::default();
        fit(&Banks::default(), &mut playing);
        world(|w| {
            let [a, b] = [LEON, FRIEND].map(|of| w.banks[&w.bodies[&of][2]].clone());
            assert_eq!((a.file, a.list), (b.file, b.list));
            assert_eq!((a.numbers, a.switches), (b.numbers, b.switches));
        });
        // O jogo mudou um ajuste: o do amigo é refeito.
        world(|w| w.bank(at(BANK + 0x300)).numbers[0] = 9);
        assert!(fit(&Banks::default(), &mut playing));
        assert!(!fit(&Banks::default(), &mut playing));
        check();
    }

    #[test]
    fn a_piece_of_the_scene_comes_last_and_once() {
        begin();
        let mut playing = Playing::default();
        let banks = Banks {
            // O 1 o amigo já tem, do Leon.
            scene: [7, 1, 7].map(|f| at(FILE + f * 0x100)).to_vec(),
            ..Banks::default()
        };
        fit(&banks, &mut playing);
        assert_eq!(world(|w| w.files(FRIEND)), [1, 2, 3, 7]);
        assert!(!fit(&banks, &mut playing));
        check();
        assert!(fit(&Banks::default(), &mut playing), "longe da peça");
        assert_eq!(world(|w| w.files(FRIEND)), [1, 2, 3]);
        check();
    }
}
