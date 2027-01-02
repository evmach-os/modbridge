//! O que os inimigos arremessam no jogo de um amigo. O que uma pessoa arremessa não vai por aqui. Quem conta é o jogo em que o objeto
//! nasceu: que nasceu, e onde acabou. Os outros criam uma cópia só para ver e ouvir, que nunca é contada de volta.
//!
//! Vai como mais uma ação da pessoa (`coop.action`, [`THROWN`]): uma versão que não a conhece a ignora.

use std::collections::{HashMap, HashSet};

use serde::{Deserialize, Serialize};

/// O nome da ação.
pub(crate) const THROWN: &str = "thrown";
/// Nada fica no ar tanto tempo: o fim se perdeu, ou ficou velho. Também por quanto tempo um número não se repete.
const LONGEST_MS: i64 = 60_000;
/// Mais longe do que isto de quem joga aqui, em metros, não se vê nem se ouve.
const FAR: f32 = 150.0;
/// Nada se arremessa mais depressa, em m/s: o número não faz sentido.
const FASTEST: f32 = 400.0;
/// No ar ao mesmo tempo, de um amigo só.
const MOST: usize = 24;

/// Um objeto que saiu da mão de um inimigo.
#[derive(Debug, Clone, Copy, PartialEq, Serialize, Deserialize)]
pub struct Toss {
    /// Dado pelo jogo em que nasceu: não se repete na mesma partida.
    pub number: u32,
    /// O que é, no número que o mesmo jogo entende.
    pub kind: u32,
    /// O inimigo que o jogou.
    pub foe: u32,
    pub at: [f32; 3],
    /// Em m/s.
    pub speed: [f32; 3],
    /// Um quatérnio, `xyzw`.
    pub turn: [f32; 4],
}

/// O que aconteceu com um objeto arremessado.
#[derive(Debug, Clone, Copy, PartialEq, Serialize, Deserialize)]
pub enum Throw {
    Out(Toss),
    End {
        number: u32,
        at: [f32; 3],
        /// Explodiu, ou fez o que faz ao bater. Falso: só sumiu.
        bang: bool,
    },
    /// Um tiro daqui estourou o que este inimigo tinha na mão, e quem o move é outro jogo: é lá que ele tem de perdê-lo. A explosão de lá não
    /// fere inimigo nenhum: a daqui já feriu.
    Burst {
        number: u32,
        kind: u32,
        foe: u32,
    },
}

impl Throw {
    /// O inimigo de quem se fala, trocado pelo número que vale do outro lado.
    pub(crate) fn of(self, other: impl Fn(u32) -> u32) -> Self {
        match self {
            Self::Out(t) => Self::Out(Toss {
                foe: other(t.foe),
                ..t
            }),
            Self::Burst { number, kind, foe } => Self::Burst {
                number,
                kind,
                foe: other(foe),
            },
            Self::End { .. } => self,
        }
    }

    pub(crate) fn write(&self) -> String {
        let join = |all: &[f32]| {
            let all = all.iter().map(|v| format!("{v:.3}"));
            all.collect::<Vec<_>>().join(" ")
        };
        match self {
            Self::Out(t) => format!(
                "out {} {} {} {} {} {}",
                t.number,
                t.kind,
                t.foe,
                join(&t.at),
                join(&t.speed),
                join(&t.turn)
            ),
            Self::End { number, at, bang } => {
                format!("end {number} {} {}", join(at), u8::from(*bang))
            }
            Self::Burst { number, kind, foe } => format!("burst {number} {kind} {foe}"),
        }
    }

    /// `None` = não se entende, ou os números não fazem sentido: vem de outro computador.
    pub(crate) fn read(text: &str) -> Option<Self> {
        fn reals<const N: usize>(words: &[&str]) -> Option<[f32; N]> {
            let all: Option<Vec<f32>> = words.iter().map(|w| w.parse().ok()).collect();
            let all: [f32; N] = all?.try_into().ok()?;
            all.iter().all(|v| v.is_finite()).then_some(all)
        }
        let words: Vec<_> = text.split(' ').collect();
        match words.as_slice() {
            ["out", number, kind, foe, rest @ ..] if rest.len() == 10 => {
                let speed: [f32; 3] = reals(&rest[3..6])?;
                let fast = speed.iter().map(|v| v * v).sum::<f32>();
                (fast <= FASTEST * FASTEST).then_some(())?;
                Some(Self::Out(Toss {
                    number: number.parse().ok()?,
                    kind: kind.parse().ok()?,
                    // Zero: foi uma pessoa, e isso não se copia.
                    foe: foe.parse().ok().filter(|id| *id != 0)?,
                    at: reals(&rest[..3])?,
                    speed,
                    turn: reals(&rest[6..])?,
                }))
            }
            ["end", number, at @ .., bang] => Some(Self::End {
                number: number.parse().ok()?,
                at: reals(at)?,
                bang: *bang == "1",
            }),
            ["burst", number, kind, foe] => Some(Self::Burst {
                number: number.parse().ok()?,
                kind: kind.parse().ok()?,
                foe: foe.parse().ok().filter(|id| *id != 0)?,
            }),
            _ => None,
        }
    }
}

/// Um que um amigo contou.
struct Heard {
    since: i64,
    over: bool,
}

#[derive(Default)]
pub(crate) struct Thrown {
    /// Os daqui que os amigos sabem que estão no ar.
    ours: HashSet<u32>,
    theirs: HashMap<(u32, u32), Heard>,
}

impl Thrown {
    /// O que contar aos amigos do que houve aqui. `first` = o número do inimigo que vale nos dois jogos.
    pub fn tell(&mut self, news: Vec<Throw>, first: impl Fn(u32) -> u32) -> Vec<String> {
        let one = |throw| {
            let throw = match throw {
                Throw::Out(t) => {
                    let new = self.ours.len() < MOST && self.ours.insert(t.number);
                    new.then_some(throw)
                }
                Throw::Burst { .. } => Some(throw),
                Throw::End { number, .. } => self.ours.remove(&number).then_some(throw),
            };
            throw.map(|t| t.of(&first).write())
        };
        news.into_iter().filter_map(one).collect()
    }

    /// O que o amigo `key` contou, se for novo e de perto. `me` = onde está quem joga aqui.
    pub fn hear(&mut self, key: u32, text: &str, me: [f32; 3], now: i64) -> Option<Throw> {
        self.theirs.retain(|_, h| now - h.since < LONGEST_MS);
        let throw = Throw::read(text)?;
        match throw {
            Throw::Out(t) => {
                let gap = (0..3).map(|i| (t.at[i] - me[i]).powi(2)).sum::<f32>();
                let flying = self
                    .theirs
                    .iter()
                    .filter(|((k, _), h)| *k == key && !h.over);
                let fits = gap <= FAR * FAR && flying.count() < MOST;
                if !fits || self.theirs.contains_key(&(key, t.number)) {
                    return None;
                }
                let new = Heard {
                    since: now,
                    over: false,
                };
                self.theirs.insert((key, t.number), new);
            }
            Throw::Burst { number, .. } => {
                if self.theirs.contains_key(&(key, number)) {
                    return None;
                }
                let new = Heard {
                    since: now,
                    over: true,
                };
                self.theirs.insert((key, number), new);
            }
            Throw::End { number, .. } => {
                let heard = self.theirs.get_mut(&(key, number)).filter(|h| !h.over)?;
                heard.over = true;
            }
        }
        Some(throw)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const ME: [f32; 3] = [10.0, 0.0, 10.0];

    fn toss(number: u32) -> Throw {
        Throw::Out(Toss {
            number,
            kind: 7,
            foe: 0x1234_5678,
            at: [1.0, 2.0, -3.5],
            speed: [0.0, 4.25, 12.0],
            turn: [0.0, 0.0, 0.0, 1.0],
        })
    }

    fn end(number: u32) -> Throw {
        Throw::End {
            number,
            at: [4.0, 0.0, 4.0],
            bang: true,
        }
    }

    #[test]
    fn what_is_written_is_read_back_and_nonsense_is_not() {
        for one in [toss(3), end(3)] {
            assert_eq!(Throw::read(&one.write()), Some(one));
        }
        for bad in [
            "",
            "out 1 2",
            "end 1 NaN 0 0 1",
            "end 1 0 0 1",
            "out 1 2 5 0 0 0 9999 0 0 0 0 0 1",
            "out 1 2 5 0 inf 0 1 0 0 0 0 0 1",
            // De uma pessoa.
            "out 1 2 0 0 0 0 1 0 0 0 0 0 1",
        ] {
            assert_eq!(Throw::read(bad), None, "{bad}");
        }
    }

    /// Duas salas: o que um conta o outro cria uma vez, e acaba uma vez.
    #[test]
    fn each_throw_is_born_and_ends_once() {
        let (mut ana, mut bruno) = (Thrown::default(), Thrown::default());
        let first = |id| id + 1;
        let told = ana.tell(vec![toss(3), toss(3), end(9)], first);
        assert_eq!(told.len(), 1, "repetido, e um fim de quem ninguém conhece");
        let Some(Throw::Out(born)) = bruno.hear(1, &told[0], ME, 0) else {
            panic!("não nasceu");
        };
        assert_eq!(born.foe, 0x1234_5679, "o número que vale nos dois");
        assert_eq!(bruno.hear(1, &told[0], ME, 5), None, "outra vez");
        let told = ana.tell(vec![end(3), end(3)], first);
        assert_eq!(told.len(), 1);
        assert_eq!(bruno.hear(1, &told[0], ME, 50), Some(end(3)));
        assert_eq!(bruno.hear(1, &told[0], ME, 60), None, "já acabou");
        assert_eq!(bruno.hear(1, &toss(3).write(), ME, 70), None, "atrasado");
        let burst = Throw::Burst {
            number: 4,
            kind: 7,
            foe: 50,
        };
        let told = ana.tell(vec![burst], first);
        let heard = bruno.hear(1, &told[0], ME, 75);
        assert!(matches!(heard, Some(Throw::Burst { foe: 51, .. })));
        assert_eq!(bruno.hear(1, &told[0], ME, 76), None, "estoura uma vez");
        // O mesmo número, de outro amigo, é outro objeto.
        assert!(bruno.hear(2, &toss(3).write(), ME, 80).is_some());
    }

    #[test]
    fn what_is_far_or_old_is_left_out() {
        let mut t = Thrown::default();
        let far = [900.0, 0.0, 0.0];
        assert_eq!(t.hear(1, &toss(1).write(), far, 0), None);
        assert_eq!(t.hear(1, &end(1).write(), ME, 1), None, "nunca nasceu aqui");
        assert!(t.hear(1, &toss(2).write(), ME, 2).is_some());
        assert_eq!(t.hear(1, &end(2).write(), ME, 2 + LONGEST_MS), None);
    }
}
