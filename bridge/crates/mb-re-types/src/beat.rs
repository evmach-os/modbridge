//! Em que ponto de cada movimento um corpo está, num texto que só muda quando é preciso: o movimento mudou, ou o corpo saiu do passo que quem
//! ouve consegue seguir sozinho.
//!
//! ```text
//! 0:1000.160.0.0.0.42.100.100.1        a camada, o banco, o movimento, as juntas, a soma, o recomeço; e, desde a versão nova,
//!                                      o quadro, a velocidade e o peso em centésimos, e se dá a volta (1) ou é no espelho (2); e, por fim,
//!                                      o último quadro do movimento e como se passou a ele ([`Fade`]): os quadros, o modo e a curva
//! b:268435456                          a variação dos bancos
//! v:500,916                            os valores da mistura ([`crate::blend`])
//! s:x,983                              as direções no começo do movimento, se já mudaram: são elas que escolhem por que lado ele vira
//! x:4.3.30.2.1                         uma camada que acaba de se calar: as juntas dela, e os quadros, o modo e a curva com que sai
//! j:3735928559                         de que arquivo são os movimentos que outra coisa lhe empresta agora ([`lent`])
//! ```
//!
//! Quem não conhece o que é novo lê só o começo de cada parte, e quem ouve um texto antigo toca o movimento desde o começo.

use std::collections::HashMap;
use std::time::{Duration, Instant};

use crate::blend::{self, Named};
use crate::layers::{LAYERS, Move, NONE, Seen, Tracker, one};

/// Os quadros de um movimento por segundo, na velocidade 1.
pub const FPS: f32 = 60.0;
const KIND: &str = "b:";
const LENT: &str = "j:";
const GONE: &str = "x:";
/// Até quando se diz como uma camada se calou: um texto pode se perder no caminho.
const LEAVING: Duration = Duration::from_secs(1);
const LOOPS: u32 = 1;
const MIRRORED: u32 = 2;
/// Mais depressa que isto é o jogo pulando um movimento, e não alguém se mexendo.
const FASTEST: f32 = 4.0;
/// Quadros que quem ouve pode estar errado antes de se dizer de novo, e quanto do peso.
const DRIFT: f32 = 4.0;
const WEIGHT: f32 = 0.12;
/// Uma camada com menos que isto não se vê.
const FAINT: f32 = 0.02;
/// Sem um movimento novo, o texto muda no máximo a cada tanto; e, mesmo sem nada novo, muda: quem chegou depois ainda não o ouviu.
const HOLD: Duration = Duration::from_millis(150);
const REPEAT: Duration = Duration::from_secs(3);
/// Em quanto tempo a velocidade medida acompanha a de verdade, e uma pausa que não conta.
const LEARN_S: f32 = 0.2;
const PAUSE_S: f32 = 0.5;

/// Como o jogo passa do movimento anterior a este: em quantos quadros, e o número do modo e o da curva no motor
/// (`via.motion.InterpolationMode` e `InterpolationCurve`). Cada passagem tem a sua: com uma só para todas, o braço salta.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Fade {
    pub frames: f32,
    pub mode: u32,
    pub curve: u32,
}

impl Fade {
    /// O que não existe no motor não vale: vem de outro computador.
    fn of(frames: u32, mode: u32, curve: u32) -> Option<Self> {
        let fine = frames <= 240 && mode <= 7 && curve <= 3;
        fine.then_some(Self {
            frames: frames as f32,
            mode,
            curve,
        })
    }
}

/// Uma camada que se cala: o jogo troca as juntas dela e a leva até o vazio, de um jeito que muda com o que ela tocava.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Leave {
    pub layer: u32,
    pub mask: u32,
    pub fade: Fade,
}

impl Leave {
    fn read(part: &str) -> Option<Self> {
        let all: Option<Vec<u32>> = (part.strip_prefix(GONE)?.split('.'))
            .map(|n| n.parse().ok())
            .collect();
        let [layer, mask, frames, mode, curve] = all?[..] else {
            return None;
        };
        (1..LAYERS).contains(&layer).then_some(())?;
        let fade = Fade::of(frames, mode, curve)?;
        Some(Self { layer, mask, fade })
    }

    fn write(&self) -> String {
        let Fade {
            frames,
            mode,
            curve,
        } = self.fade;
        let frames = frames.round() as u32;
        format!("{GONE}{}.{}.{frames}.{mode}.{curve}", self.layer, self.mask)
    }
}

/// O ponto de um movimento.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Beat {
    pub frame: f32,
    /// 1 = [`FPS`] quadros por segundo.
    pub rate: f32,
    pub weight: f32,
    pub loops: bool,
    pub mirrored: bool,
    /// O último quadro do movimento no jogo dele. Uma mistura muda de tamanho conforme os seus valores: o mesmo ponto dela é outro quadro.
    /// 0 = quem mandou não diz.
    pub end: f32,
    /// `None` = quem mandou não diz.
    pub fade: Option<Fade>,
}

/// O quadro `frame` de um movimento de tamanho `from`, noutro de tamanho `to`: a mesma fração dele. 0 = não se sabe, e fica o quadro.
fn fitted(frame: f32, from: f32, to: f32) -> f32 {
    if from > 0.0 && to > 0.0 {
        frame / from * to
    } else {
        frame
    }
}

impl Beat {
    /// O quadro `seconds` depois. `end` = o último; 0 = não se sabe.
    fn after(&self, seconds: f32, end: f32) -> f32 {
        let frame = fitted(self.frame, self.end, end) + self.rate * FPS * seconds;
        match end > 0.0 {
            true if self.loops => frame.rem_euclid(end),
            true => frame.min(end),
            false => frame,
        }
    }

    /// Quantos quadros faltam de `frame` até `due`, pelo lado mais curto da volta.
    pub fn behind(&self, frame: f32, due: f32, end: f32) -> f32 {
        let far = due - frame;
        if self.loops && end > 0.0 {
            (far + end / 2.0).rem_euclid(end) - end / 2.0
        } else {
            far
        }
    }
}

/// Um movimento e o ponto dele. `None` = quem mandou não diz.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Timed {
    pub what: Move,
    pub beat: Option<Beat>,
}

/// O que se ouviu de um corpo, e quando.
#[derive(Clone, Debug)]
pub struct Heard {
    pub all: Vec<Timed>,
    /// Que variação dos bancos ele usa.
    pub kind: Option<u32>,
    /// Os valores que escolhem a mistura de cada movimento. Vazio = quem mandou não diz.
    pub values: Vec<f32>,
    /// As direções no começo do movimento de agora; NaN, ou vazio = as mesmas de `values`.
    pub sides: Vec<f32>,
    /// Como se calaram as camadas que não tocam mais. A que falta aqui sai do jeito de sempre.
    pub gone: Vec<Leave>,
    /// Quem ele golpeia, quem o agarra ou a peça que ele usa lhe empresta movimentos: de que arquivo.
    pub lent: Option<u32>,
    at: Instant,
}

/// O número do arquivo de onde vêm os movimentos emprestados. O número do banco não serve: é o mesmo para todos os que emprestam.
pub fn file(path: &str) -> u32 {
    let step = |n: u32, b: u8| (n ^ u32::from(b.to_ascii_lowercase())).wrapping_mul(0x0100_0193);
    path.bytes().fold(0x811C_9DC5, step)
}

/// Conta de que arquivo são os movimentos emprestados.
pub fn lent(file: u32) -> String {
    format!("{LENT}{file}")
}

impl Heard {
    /// O que não der para ler fica de fora: o texto vem de outro computador.
    pub fn read(text: &str, now: Instant) -> Self {
        let parts = || text.split(' ');
        let number = |of| parts().find_map(|p| p.strip_prefix(of)?.parse().ok());
        Self {
            all: parts().take(LAYERS as usize).filter_map(timed).collect(),
            kind: number(KIND),
            lent: number(LENT),
            values: blend::read(text),
            sides: blend::read_sides(text),
            gone: (parts().filter_map(Leave::read))
                .take(LAYERS as usize)
                .collect(),
            at: now,
        }
    }

    pub fn beat(&self, layer: u32) -> Option<Beat> {
        let found = self.all.iter().find(|t| t.what.layer == layer);
        found.and_then(|t| t.beat)
    }

    /// O quadro em que o amigo deve estar agora.
    pub fn due(&self, beat: &Beat, end: f32, now: Instant) -> f32 {
        beat.after(now.duration_since(self.at).as_secs_f32(), end)
    }
}

fn timed(part: &str) -> Option<Timed> {
    let (layer, rest) = part.split_once(':')?;
    let mut all = rest.split('.').map(|n| n.parse::<u32>().ok());
    let mut next = || all.next().flatten();
    let what = Move {
        layer: layer.parse().ok().filter(|l| *l < LAYERS)?,
        bank: next()?,
        id: next()?,
        mask: next()?,
        mode: next()?,
        again: next()?,
    };
    if what.bank == NONE || what.id == NONE {
        return None;
    }
    let mut beat = || {
        let (frame, rate, weight, flags) = (next()?, next()?, next()?, next()?);
        Some(Beat {
            frame: frame.min(100_000) as f32,
            rate: (rate as f32 / 100.0).min(FASTEST),
            weight: (weight as f32 / 100.0).min(1.0),
            loops: flags & LOOPS != 0,
            mirrored: flags & MIRRORED != 0,
            end: next().unwrap_or(0).min(100_000) as f32,
            fade: match (next(), next(), next()) {
                (Some(frames), Some(mode), Some(curve)) => Fade::of(frames, mode, curve),
                _ => None,
            },
        })
    };
    Some(Timed { what, beat: beat() })
}

fn write(t: &Timed) -> String {
    let what = one(&t.what);
    let Some(b) = t.beat else { return what };
    let hundred = |v: f32| (v * 100.0).round() as u32;
    let flags = if b.loops { LOOPS } else { 0 } | if b.mirrored { MIRRORED } else { 0 };
    let (frame, rate, weight) = (b.frame.round() as u32, hundred(b.rate), hundred(b.weight));
    let end = match (b.end.round() as u32, b.fade) {
        (0, None) => String::new(),
        (end, None) => format!(".{end}"),
        (end, Some(f)) => format!(".{end}.{}.{}.{}", f.frames.round() as u32, f.mode, f.curve),
    };
    format!("{what}.{frame}.{rate}.{weight}.{flags}{end}")
}

/// Uma camada, na última leitura.
struct Line {
    what: Move,
    frame: f32,
    end: f32,
    rate: f32,
}

/// Conta a outro jogo o que um corpo faz.
#[derive(Default)]
pub struct Teller {
    tracker: Tracker,
    lines: HashMap<u32, Line>,
    seen: Option<Instant>,
    said: Vec<Timed>,
    kind: Option<u32>,
    values: Vec<f32>,
    told: Option<Instant>,
    text: String,
    named: &'static [Named],
    /// O movimento do corpo todo, e os valores com que começou.
    begun: Option<(Move, Vec<f32>)>,
    gone: Vec<(Leave, Instant)>,
}

impl Teller {
    /// `named` = o que cada valor é. Sem isto, não se conta por que lado um movimento começou.
    pub fn of(named: &'static [Named]) -> Self {
        Self {
            named,
            ..Self::default()
        }
    }

    /// Nota as camadas que tocavam e se calaram.
    fn leave(&mut self, seen: &[Seen], now: Instant) {
        let quiet = |s: &&Seen| s.now.id == NONE;
        self.gone.retain(|(l, at)| {
            let plays = seen.iter().any(|s| s.now.layer == l.layer && !quiet(&s));
            !plays && now.duration_since(*at) < LEAVING
        });
        for s in seen.iter().filter(quiet) {
            let (layer, mask) = (s.now.layer, s.now.mask);
            if let Some(fade) = s.fade.filter(|_| self.lines.contains_key(&layer)) {
                self.gone.push((Leave { layer, mask, fade }, now));
            }
        }
    }

    /// As direções com que o movimento de agora começou. Um que se repete segue as de agora, e não as do começo.
    fn sides(&mut self, all: &[(Timed, f32)], values: &[f32]) -> Option<String> {
        let first = all.iter().find(|(t, _)| t.what.layer == 0)?.0;
        if self.begun.as_ref().is_none_or(|(m, _)| *m != first.what) {
            self.begun = Some((first.what, values.to_vec()));
        }
        let (_, begun) = self.begun.as_ref()?;
        let once = first.beat.is_some_and(|b| !b.loops);
        once.then(|| blend::write_sides(self.named, begun, values))?
    }

    /// Uma leitura por quadro. O texto só muda quando há o que dizer.
    pub fn tell(
        &mut self,
        mut seen: Vec<Seen>,
        kind: Option<u32>,
        values: Vec<f32>,
        now: Instant,
    ) -> &str {
        self.leave(&seen, now);
        seen.retain(|s| s.now.id != NONE && (s.now.layer == 0 || s.weight >= FAINT));
        let passed = self.seen.replace(now);
        let passed = passed.map_or(0.0, |t| now.duration_since(t).as_secs_f32());
        let moves = self.tracker.follow(seen.clone());
        let mut all = Vec::with_capacity(seen.len());
        for (s, what) in seen.iter().zip(&moves) {
            let rate = self.rate(s, *what, passed);
            let beat = Beat {
                frame: s.frame.max(0.0),
                rate,
                weight: if s.weight > 1.0 - FAINT {
                    1.0
                } else {
                    s.weight
                },
                loops: s.loops,
                mirrored: s.mirrored,
                end: s.end.max(0.0),
                fade: s.fade,
            };
            all.push((
                Timed {
                    what: *what,
                    beat: Some(beat),
                },
                s.end,
            ));
        }
        (self.lines).retain(|layer, _| moves.iter().any(|m| m.layer == *layer));
        let sides = self.sides(&all, &values);
        let ready = (self.told).is_none_or(|t| now.duration_since(t) >= HOLD);
        let blends = ready && blend::moved(&self.values, &values);
        if blends || self.is_news(&all, kind, now) {
            self.said = all.into_iter().map(|(t, _)| t).collect();
            (self.kind, self.values, self.told) = (kind, values, Some(now));
            let parts = self.said.iter().map(write);
            let parts = parts.chain(kind.map(|k| format!("{KIND}{k}")));
            let parts = parts.chain(blend::write(&self.values)).chain(sides);
            let parts = parts.chain(self.gone.iter().map(|(l, _)| l.write()));
            self.text = parts.collect::<Vec<_>>().join(" ");
        }
        &self.text
    }

    /// A velocidade medida: a que o jogo diz não conta o que mais ele acelera ou freia.
    fn rate(&mut self, s: &Seen, what: Move, passed: f32) -> f32 {
        let said = if s.speed.is_finite() { s.speed } else { 1.0 };
        let new = Line {
            what,
            frame: s.frame,
            end: s.end,
            rate: said.clamp(0.0, FASTEST),
        };
        let Some(old) = self.lines.get_mut(&what.layer).filter(|l| l.what == what) else {
            let rate = new.rate;
            self.lines.insert(what.layer, new);
            return rate;
        };
        let walked = s.frame - fitted(old.frame, old.end, s.end);
        (old.frame, old.end) = (s.frame, s.end);
        // Quem deu a volta não diz a velocidade.
        if walked >= 0.0 && passed > 0.0 && passed < PAUSE_S {
            let real = (walked / (FPS * passed)).min(FASTEST);
            old.rate += (real - old.rate) * (passed / LEARN_S).min(1.0);
        }
        old.rate
    }

    fn is_news(&self, all: &[(Timed, f32)], kind: Option<u32>, now: Instant) -> bool {
        let Some(told) = self.told.filter(|_| all.len() == self.said.len()) else {
            return true;
        };
        let passed = now.duration_since(told);
        if kind != self.kind || passed >= REPEAT {
            return true;
        }
        let mut pairs = all.iter().zip(&self.said);
        pairs.any(|((now, end), said)| {
            let (Some(b), Some(before)) = (now.beat, said.beat) else {
                return true;
            };
            let same =
                now.what == said.what && (b.loops, b.mirrored) == (before.loops, before.mirrored);
            let due = before.after(passed.as_secs_f32(), *end);
            let apart = b.behind(b.frame, due, *end).abs() > DRIFT;
            let whole = b.weight == 1.0 && before.weight < 1.0;
            let weighs = whole || (b.weight - before.weight).abs() > WEIGHT;
            !same || passed >= HOLD && (apart || weighs)
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::layers::read;

    const END: f32 = 90.0;

    fn seen(id: u32, frame: f32, weight: f32) -> Seen {
        Seen {
            now: Move {
                id,
                ..read("0:1000.160.0.0.0")[0]
            },
            frame,
            end: END,
            speed: 1.0,
            weight,
            loops: true,
            mirrored: false,
            fade: None,
        }
    }

    /// O braço do amigo saltava até 80 graus entre dois movimentos: a passagem era sempre a mesma, e não a do jogo dele.
    #[test]
    fn how_one_move_gives_way_to_the_next_goes_with_it() {
        let start = Instant::now();
        let fade = Some(Fade {
            frames: 20.0,
            mode: 1,
            curve: 3,
        });
        let one = Seen {
            fade,
            ..seen(2, 5.0, 1.0)
        };
        let mut teller = Teller::default();
        let text = teller.tell(vec![one], None, Vec::new(), start).to_string();
        let heard = |text: &str| Heard::read(text, start).beat(0).unwrap();
        assert_eq!(heard(&text).fade, fade);
        // Quem não diz, e o que não existe no motor.
        assert_eq!(heard("0:1000.2.0.0.0.5.100.100.1.90").fade, None);
        assert_eq!(heard("0:1000.2.0.0.0.5.100.100.1.90.20.99.1").fade, None);
        assert_eq!(heard("0:1000.2.0.0.0.5.100.100.1.90.20.99.1").end, 90.0);
    }

    /// Ao baixar a arma, as camadas dos braços trocam de juntas e saem cada uma do seu jeito. Sem isto, o amigo saltava 15 graus.
    #[test]
    fn how_a_layer_goes_quiet_goes_with_it() {
        let start = Instant::now();
        let fade = |frames, mode, curve| Fade {
            frames,
            mode,
            curve,
        };
        let arm = |id, mask, fade| {
            let mut s = seen(id, 5.0, 1.0);
            (s.now.layer, s.now.mask, s.speed, s.fade) = (4, mask, 0.0, Some(fade));
            s
        };
        let legs = || Seen {
            speed: 0.0,
            ..seen(160, 5.0, 1.0)
        };
        let mut t = Teller::default();
        let mut tell = |ms, arm| {
            let all = vec![legs(), arm];
            t.tell(all, None, Vec::new(), at(start, ms)).to_string()
        };
        let quiet = arm(NONE, 3, fade(30.0, 2, 1));
        let first = tell(0, quiet);
        assert!(!first.contains("x:"), "nunca tocou: {first}");
        tell(100, arm(158, 10, fade(20.0, 2, 3)));
        let text = tell(200, quiet);
        assert!(text.ends_with(" x:4.3.30.2.1"), "{text}");
        let heard = Heard::read(&text, start);
        let gone = Leave {
            layer: 4,
            mask: 3,
            fade: fade(30.0, 2, 1),
        };
        assert_eq!((heard.gone, heard.all.len()), (vec![gone], 1));
        // Voltou a tocar; e, calada há muito, não se diz mais.
        assert!(!tell(300, arm(158, 10, fade(20.0, 2, 3))).contains("x:"));
        assert!(tell(400, quiet).contains("x:"));
        assert!(!tell(9_000, quiet).contains("x:"));
        for bad in ["", "4.3.30.2", "0.3.30.2.1", "16.3.30.2.1", "4.3.999.2.1"] {
            let text = format!("0:1000.160.0.0.0 x:{bad}");
            let heard = Heard::read(&text, start);
            assert_eq!((heard.gone.len(), heard.all.len()), (0, 1), "{bad}");
        }
    }

    /// Meia-volta: quem ouve tarde ainda sabe por que lado ela começou.
    #[test]
    fn the_side_a_move_began_with_goes_while_it_lasts() {
        const TURN: &[Named] = &[Named {
            name: "",
            kind: blend::Kind::Turn,
        }];
        let start = Instant::now();
        let mut t = Teller::of(TURN);
        let mut tell = |ms, id, loops, way| {
            let one = Seen {
                loops,
                ..seen(id, ms as f32 * 0.06, 1.0)
            };
            t.tell(vec![one], None, vec![way], at(start, ms))
                .to_string()
        };
        let first = tell(0, 490, false, 0.983);
        assert!(!first.contains("s:"), "é a de agora: {first}");
        let later = tell(400, 490, false, 0.45);
        assert!(later.contains("v:450 s:983"), "{later}");
        assert_eq!(Heard::read(&later, start).sides, [0.983]);
        assert!(!tell(500, 403, true, 0.45).contains("s:"));
        let walk = tell(900, 403, true, 0.2);
        assert!(!walk.contains("s:"), "um que se repete: {walk}");
    }

    fn at(start: Instant, ms: u64) -> Instant {
        start + Duration::from_millis(ms)
    }

    #[test]
    fn who_lends_the_moves_goes_with_them() {
        let one = file("Motion/Enemy/A.motbank");
        assert_eq!(one, file("motion/enemy/a.motbank"));
        assert_ne!(one, file("motion/enemy/b.motbank"));
        let text = format!("2:9999.1030.0.0.0 {}", lent(one));
        let heard = Heard::read(&text, Instant::now());
        assert_eq!((heard.lent, heard.all.len()), (Some(one), 1));
        let sized = Heard::read(
            &format!("2:9.1.0.0.0.5.100.100.1.60 {}", lent(one)),
            Instant::now(),
        );
        assert_eq!((sized.lent, sized.beat(2).unwrap().end), (Some(one), 60.0));
        for none in ["2:9999.1030.0.0.0", "j:x", "j:"] {
            assert_eq!(Heard::read(none, Instant::now()).lent, None);
        }
    }

    #[test]
    fn the_point_of_a_move_goes_and_comes_back_and_old_texts_still_work() {
        let now = Instant::now();
        let text = "0:1000.160.0.0.1.42.95.100.1 6:4000.90.12.1.0.7.100.50.2 b:512 d:7";
        let heard = Heard::read(text, now);
        assert_eq!((heard.all.len(), heard.kind), (2, Some(512)));
        let beat = heard.beat(0).unwrap();
        assert_eq!((beat.frame, beat.rate, beat.loops), (42.0, 0.95, true));
        let high = heard.beat(6).unwrap();
        assert!(high.weight == 0.5 && high.mirrored && !high.loops);
        assert_eq!(write(&heard.all[1]), "6:4000.90.12.1.0.7.100.50.2");
        // De um conector antigo.
        let old = Heard::read("0:1000.160.0.0.1", now);
        assert_eq!((old.all.len(), old.beat(0), old.kind), (1, None, None));
        // O antigo lê os cinco primeiros números e deixa o resto.
        let first: Vec<_> = text.split(' ').next().unwrap().split('.').take(5).collect();
        assert_eq!(first.join("."), "0:1000.160.0.0.1");
        let bad = Heard::read("0:1.2.0.0.0.9.4294967295.999.0 b:-3", now);
        let beat = bad.beat(0).unwrap();
        assert_eq!((beat.rate, beat.weight, bad.kind), (FASTEST, 1.0, None));
    }

    #[test]
    fn a_walk_is_told_a_few_times_and_the_listener_keeps_the_step() {
        let start = Instant::now();
        let mut teller = Teller::default();
        let (mut texts, mut heard, mut worst) = (0, None, 0.0f32);
        let mut last = String::new();
        for i in 0..600u64 {
            let now = at(start, i * 16);
            // Anda a 1,3 da velocidade que o jogo diz.
            let frame = (i as f32 * 0.016 * FPS * 1.3) % END;
            let text = teller.tell(vec![seen(160, frame, 1.0)], None, Vec::new(), now);
            if text != last {
                last = text.into();
                texts += 1;
                heard = Some(Heard::read(&last, now));
            }
            let heard = heard.as_ref().unwrap();
            let beat = heard.beat(0).unwrap();
            let due = heard.due(&beat, END, now);
            worst = worst.max(beat.behind(frame, due, END).abs());
        }
        assert!(texts <= 8, "{texts} textos em 10 s");
        assert!(worst < DRIFT + 2.0, "{worst} quadros");
    }

    /// Quem vira parado com a arma na mira: a mistura encolhe de 432 quadros para 130 e volta, e o quadro salta com ela. Pela rede, com 75 ms e
    /// um texto perdido a cada tanto, o corpo de lá fica na mesma fração do movimento. Pelo quadro, ele ficava meia volta fora.
    #[test]
    fn a_blend_that_shrinks_and_grows_keeps_its_point() {
        let (start, late) = (Instant::now(), 75);
        // O tamanho em cada instante, e onde ela está: anda sempre na velocidade 1, e dá a volta.
        let size = |ms: u64| match ms % 3000 {
            t if t < 1000 => 432.0,
            t if t < 1400 => 432.0 - 302.0 * (t - 1000) as f32 / 400.0,
            t if t < 2200 => 130.0,
            t if t < 2600 => 130.0 + 302.0 * (t - 2200) as f32 / 400.0,
            _ => 432.0f32,
        };
        let (mut teller, mut part, mut last) = (Teller::default(), 0.0f32, String::new());
        let (mut wire, mut heard) = (Vec::new(), None);
        let (mut texts, mut off, mut old) = (0u32, Vec::new(), Vec::new());
        let mut past = std::collections::VecDeque::new();
        for ms in (0..30_000u64).step_by(16) {
            let now = at(start, ms);
            let end = size(ms);
            part = (part + FPS * 0.016 / end).fract();
            let one = Seen {
                end,
                ..seen(160, part * end, 1.0)
            };
            let text = teller.tell(vec![one], None, Vec::new(), now);
            if text != last {
                last = text.into();
                texts += 1;
                // 0,5% de perda seria um em duzentos: aqui, um em vinte.
                if !texts.is_multiple_of(20) {
                    wire.push((ms + late, last.clone()));
                }
            }
            past.push_back((part, end));
            if let Some(i) = wire.iter().position(|(due, _)| *due <= ms) {
                heard = Some(Heard::read(&wire.remove(i).1, now));
            }
            let Some(heard) = heard.as_ref().filter(|_| past.len() > 5) else {
                continue;
            };
            // O que o outro fazia há 75 ms é o que se deve ver.
            let (then, end) = past[past.len() - 1 - late as usize / 16];
            let beat = heard.beat(0).unwrap();
            let apart = |b: Beat| (b.behind(then * end, heard.due(&b, end, now), end) / end).abs();
            off.push(apart(beat));
            old.push(apart(Beat { end: 0.0, ..beat }));
        }
        let worst = |all: &mut Vec<f32>| {
            all.sort_by(f32::total_cmp);
            all[all.len() * 95 / 100]
        };
        let (new, old) = (worst(&mut off), worst(&mut old));
        assert!(new < 0.08, "{new} do movimento");
        assert!(old > 0.2, "o defeito que isto conserta: {old}");
        assert!(texts < 200, "{texts} textos em 30 s");
    }

    #[test]
    fn the_size_of_a_move_goes_at_the_end_and_can_be_missing() {
        let now = Instant::now();
        let text = "0:2.160.0.0.0.200.100.100.1.400";
        let new = Heard::read(text, now);
        let beat = new.beat(0).unwrap();
        assert_eq!(write(&new.all[0]), text);
        // Metade do movimento, seja qual for o tamanho dele aqui.
        assert_eq!(new.due(&beat, 130.0, now), 65.0);
        // Um conector antigo não o manda: vale o quadro, como antes.
        let old = Heard::read("0:2.160.0.0.0.100.100.100.1", now);
        let beat = old.beat(0).unwrap();
        assert_eq!((beat.end, old.due(&beat, 130.0, now)), (0.0, 100.0));
    }

    #[test]
    fn a_new_move_is_told_at_once_and_a_fading_layer_without_a_flood() {
        let start = Instant::now();
        let mut t = Teller::default();
        let mut tell = |ms, id, weight| {
            let mut high = seen(90, 5.0, weight);
            (high.now.layer, high.speed) = (4, 0.0);
            let mut low = seen(id, 5.0, 1.0);
            low.speed = 0.0;
            t.tell(vec![low, high], Some(0), Vec::new(), at(start, ms))
                .to_string()
        };
        let first = tell(0, 160, 0.0);
        assert!(!first.contains("4:"), "a camada que não se vê: {first}");
        let second = tell(10, 161, 0.0);
        assert_ne!(first, second);
        let mut texts = std::collections::HashSet::new();
        for i in 0..50 {
            texts.insert(tell(20 + i * 10, 161, (i as f32 / 20.0).min(1.0)));
        }
        assert!(texts.len() <= 5, "{}", texts.len());
        let last = tell(900, 161, 1.0);
        assert!(last.contains("4:1000.90.0.0.0.5.0.100."), "{last}");
        assert_ne!(tell(5_000, 161, 1.0), "", "quem chega depois ouve de novo");
    }

    #[test]
    fn a_turning_walk_tells_its_direction_without_a_flood() {
        let start = Instant::now();
        let mut t = Teller::default();
        let mut texts = std::collections::HashSet::new();
        let mut last = String::new();
        for i in 0..100u64 {
            let mut still = seen(403, 5.0, 1.0);
            still.speed = 0.0;
            let way = vec![0.5 + i as f32 / 200.0];
            last = t.tell(vec![still], None, way, at(start, i * 10)).into();
            texts.insert(last.clone());
        }
        assert!((3..=8).contains(&texts.len()), "{}", texts.len());
        let heard = Heard::read(&last, start);
        assert!((heard.values[0] - 0.995).abs() < 0.1, "{last}");
    }

    #[test]
    fn the_shorter_way_around_a_loop() {
        let beat = Beat {
            frame: 0.0,
            rate: 1.0,
            weight: 1.0,
            loops: true,
            mirrored: false,
            end: END,
            fade: None,
        };
        assert_eq!(beat.behind(88.0, 2.0, END), 4.0);
        let once = Beat {
            loops: false,
            ..beat
        };
        assert_eq!(once.after(60.0, END), END, "para no fim");
    }
}
