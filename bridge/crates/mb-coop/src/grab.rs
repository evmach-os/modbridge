//! Alguém preso no golpe de outro: o golpe pelas costas, o contra-ataque, o chefe que agarra. Cada jogo decide sozinho quem prende quem, pelo
//! lugar dos corpos, e em dois mundos os lugares nunca são iguais. Por isso quem decide é o jogo da pessoa envolvida, e o outro prende os
//! mesmos dois. Vai como um movimento ([`crate::Someone::scene`]).

const NAME: &str = "grab";

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Grab {
    /// Que golpe é, no número do jogo.
    pub number: u32,
    /// O tipo do outro, no número do jogo.
    pub kind: u32,
    /// A pessoa é quem agarra? Falso: ela foi agarrada.
    pub holds: bool,
    /// Quem é o outro, no número que ele tem nos jogos dos dois. `None` = o jogo não tem um número assim.
    pub who: Option<u32>,
}

impl Grab {
    pub fn text(self) -> String {
        let who = self.who.map_or_else(String::new, |id| format!(" {id}"));
        let holds = u8::from(self.holds);
        format!("{NAME} {} {} {holds}{who}", self.number, self.kind)
    }

    /// Vem de outro computador: qualquer coisa fora do lugar não é um agarrão.
    pub fn parse(text: &str) -> Option<Self> {
        let mut all = text.split(' ');
        (all.next()? == NAME).then_some(())?;
        let number = all.next()?.parse().ok()?;
        let kind = all.next()?.parse().ok()?;
        let holds = match all.next()? {
            "0" => false,
            "1" => true,
            _ => return None,
        };
        let who = all.next().map(str::parse).transpose().ok()?;
        all.next().is_none().then_some(Self {
            number,
            kind,
            holds,
            who,
        })
    }

    /// Quem é o outro aqui: o do mesmo tipo mais perto de `at`, o corpo do amigo, até `reach` metros. `all` = quem pode ser, o tipo e o lugar.
    pub fn other<T>(
        self,
        at: [f32; 3],
        reach: f32,
        all: impl IntoIterator<Item = (T, u32, [f32; 3])>,
    ) -> Option<T> {
        nearest(self.kind, at, reach, all)
    }

    /// O mesmo, num jogo em que cada um tem o seu número: num grupo, vale o que o agarrou, e não o mais perto. Sem ele por perto, o mais perto.
    pub fn very<T>(
        self,
        at: [f32; 3],
        reach: f32,
        all: impl IntoIterator<Item = (T, u32, u32, [f32; 3])>,
    ) -> Option<T> {
        let (its, rest): (Vec<_>, Vec<_>) =
            (all.into_iter()).partition(|(_, id, ..)| Some(*id) == self.who);
        let near = |all: Vec<(T, u32, u32, _)>| {
            self.other(at, reach, all.into_iter().map(|(t, _, k, at)| (t, k, at)))
        };
        near(its).or_else(|| near(rest))
    }
}

/// O deste tipo mais perto de `at`, até `reach` metros.
pub fn nearest<T>(
    kind: u32,
    at: [f32; 3],
    reach: f32,
    all: impl IntoIterator<Item = (T, u32, [f32; 3])>,
) -> Option<T> {
    let far = |b: [f32; 3]| (0..3).map(|i| (b[i] - at[i]).powi(2)).sum::<f32>().sqrt();
    all.into_iter()
        .filter(|(_, its, _)| *its == kind)
        .map(|(who, _, b)| (who, far(b)))
        .filter(|(_, far)| *far <= reach)
        .min_by(|a, b| a.1.total_cmp(&b.1))
        .map(|(who, _)| who)
}

/// O jogo daqui demora um pouco a prender os dois, e entre um golpe e o seguinte eles se soltam por um instante.
const SETTLE_MS: i64 = 600;
/// Por quanto tempo se tenta, e de quanto em quanto.
const TRY_MS: i64 = 900;
const TRY_EVERY_MS: i64 = 100;
/// Nenhum agarrão dura tanto: o fim se perdeu.
const LONGEST_MS: i64 = 20_000;

/// O que fazer com o corpo de um amigo neste quadro.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Hold {
    /// Nada o prende: ele segue a sala.
    Free,
    /// Peça ao jogo este agarrão e conte com [`Holding::started`]. Até ele pegar, o corpo segue a sala.
    Try(Grab),
    /// O jogo daqui move os dois; este é o outro.
    Kept(u32),
    /// Acabou: solte-o deste, e os dois voltam a seguir a sala.
    LetGo(u32),
}

#[derive(Clone, Copy, Debug)]
struct Held {
    grab: Grab,
    other: u32,
    since: i64,
    /// Quando foram vistos presos pela última vez.
    seen: i64,
}

/// O agarrão de um amigo, repetido no corpo dele: começa, troca de golpe e acaba quando o jogo do amigo diz.
#[derive(Clone, Copy, Debug, Default)]
pub struct Holding {
    wanted: Option<(Grab, i64)>,
    tried: Option<i64>,
    on: Option<Held>,
    /// O jogo daqui já o terminou: não se começa o mesmo de novo.
    done: bool,
}

impl Holding {
    /// O que o amigo faz agora, no texto que veio; vazio ou outra coisa = não está preso.
    pub fn hear(&mut self, text: &str, now: i64) {
        let grab = Grab::parse(text);
        if grab != self.wanted.map(|(grab, _)| grab) {
            self.wanted = grab.map(|grab| (grab, now));
            (self.tried, self.done) = (None, false);
        }
    }

    pub fn started(&mut self, other: u32, now: i64) {
        self.on = self.wanted.map(|(grab, _)| Held {
            grab,
            other,
            since: now,
            seen: now,
        });
    }

    /// Com quem ele está preso aqui.
    pub fn with(&self) -> Option<u32> {
        self.on.map(|on| on.other)
    }

    /// Um quadro. `together` = o jogo ainda diz que estes dois estão presos.
    pub fn step(&mut self, together: bool, now: i64) -> Hold {
        let wanted = self.wanted.map(|(grab, _)| grab);
        if let Some(on) = &mut self.on {
            if together {
                on.seen = now;
            }
            let lost = now - on.seen > SETTLE_MS || now - on.since > LONGEST_MS;
            if wanted.is_none() || lost {
                self.done = true;
                let other = on.other;
                self.on = None;
                return Hold::LetGo(other);
            }
            if wanted == Some(on.grab) {
                return Hold::Kept(on.other);
            }
        }
        let kept = self.on.map_or(Hold::Free, |on| Hold::Kept(on.other));
        let Some((grab, since)) = self.wanted.filter(|_| !self.done) else {
            return kept;
        };
        let waits = self.tried.is_some_and(|at| now - at < TRY_EVERY_MS);
        if waits || now - since > TRY_MS {
            return kept;
        }
        self.tried = Some(now);
        Hold::Try(grab)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const GRAB: Grab = Grab {
        number: 11_000,
        kind: 7,
        holds: true,
        who: None,
    };

    #[test]
    fn it_travels_as_a_text() {
        assert_eq!(GRAB.text(), "grab 11000 7 1");
        assert_eq!(Grab::parse(&GRAB.text()), Some(GRAB));
        let taken = Grab {
            holds: false,
            ..GRAB
        };
        assert_eq!(Grab::parse(&taken.text()), Some(taken));
        let known = Grab {
            who: Some(77),
            ..taken
        };
        assert_eq!(known.text(), "grab 11000 7 0 77");
        assert_eq!(Grab::parse(&known.text()), Some(known));
        for bad in [
            "",
            "68010",
            "grab",
            "grab 1 2",
            "grab 1 2 3",
            "grab x 2 1",
            "grab 1 2 1 x",
            "grab 1 2 1 4 5",
            "grab -1 2 1",
        ] {
            assert_eq!(Grab::parse(bad), None, "{bad}");
        }
    }

    #[test]
    fn a_grab_starts_changes_and_ends_with_the_friends() {
        let text = GRAB.text();
        let mut h = Holding::default();
        assert_eq!(h.step(false, 0), Hold::Free);
        h.hear(&text, 0);
        assert_eq!(h.step(false, 0), Hold::Try(GRAB));
        assert_eq!(h.step(false, 50), Hold::Free, "espera um pouco");
        assert_eq!(h.step(false, 100), Hold::Try(GRAB));
        h.started(5, 100);
        // O jogo leva uns quadros para prender.
        assert_eq!(h.step(false, 300), Hold::Kept(5));
        assert_eq!(h.step(true, 3_000), Hold::Kept(5));
        let next = Grab {
            number: 12_000,
            ..GRAB
        };
        h.hear(&next.text(), 3_100);
        assert_eq!(h.step(true, 3_100), Hold::Try(next));
        assert_eq!(h.step(true, 3_150), Hold::Kept(5), "não o solta no meio");
        h.started(5, 3_200);
        assert_eq!(h.step(true, 3_300), Hold::Kept(5));
        h.hear("", 3_400);
        assert_eq!(h.step(true, 3_400), Hold::LetGo(5));
        assert_eq!((h.step(true, 3_420), h.with()), (Hold::Free, None));
    }

    #[test]
    fn a_grab_that_ended_here_does_not_start_again() {
        let mut h = Holding::default();
        h.hear(&GRAB.text(), 0);
        h.started(5, 0);
        assert_eq!(h.step(true, 1_000), Hold::Kept(5));
        assert_eq!(h.step(false, 1_500), Hold::Kept(5));
        assert_eq!(h.step(false, 1_601), Hold::LetGo(5));
        assert_eq!(h.step(false, 1_800), Hold::Free);
        h.hear(&GRAB.text(), 1_900);
        assert_eq!(h.step(false, 1_900), Hold::Free, "é o mesmo");
        h.hear("", 2_000);
        h.hear(&GRAB.text(), 2_100);
        assert_eq!(h.step(false, 2_100), Hold::Try(GRAB));
        // Sem ninguém a quem prender, desiste; e um fim que se perdeu também acaba.
        assert_eq!(h.step(false, 3_100), Hold::Free);
        h.hear("", 4_000);
        h.hear(&GRAB.text(), 4_000);
        h.started(5, 4_000);
        let end = 4_000 + LONGEST_MS;
        for now in (4_000..=end).step_by(500) {
            assert_eq!(h.step(true, now), Hold::Kept(5));
        }
        assert_eq!(h.step(true, end + 1), Hold::LetGo(5));
    }

    #[test]
    fn in_a_crowd_it_is_the_one_who_did_it() {
        let at = |x: f32| [x, 0.0, 0.0];
        let all = [('a', 70, 7, at(0.5)), ('b', 71, 7, at(1.2))];
        let by = |id| Grab {
            who: Some(id),
            ..GRAB
        };
        assert_eq!(by(71).very(at(0.0), 4.0, all), Some('b'));
        assert_eq!(by(99).very(at(0.0), 4.0, all), Some('a'), "não está aqui");
        assert_eq!(by(71).very(at(0.0), 1.0, all), Some('a'), "está longe");
        assert_eq!(GRAB.very(at(0.0), 4.0, all), Some('a'));
    }

    #[test]
    fn the_other_is_the_closest_of_the_same_kind() {
        let at = |x: f32| [x, 0.0, 0.0];
        let all = [('a', 7, at(3.0)), ('b', 7, at(1.0)), ('c', 8, at(0.1))];
        assert_eq!(GRAB.other(at(0.0), 4.0, all), Some('b'));
        assert_eq!(GRAB.other(at(0.0), 0.5, all), None);
        assert_eq!(GRAB.other(at(0.0), 4.0, [('n', 7, at(f32::NAN))]), None);
    }
}
