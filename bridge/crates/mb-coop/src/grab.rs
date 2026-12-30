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
}

impl Grab {
    pub fn text(self) -> String {
        format!(
            "{NAME} {} {} {}",
            self.number,
            self.kind,
            u8::from(self.holds)
        )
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
        all.next().is_none().then_some(Self {
            number,
            kind,
            holds,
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

#[cfg(test)]
mod tests {
    use super::*;

    const GRAB: Grab = Grab {
        number: 11_000,
        kind: 7,
        holds: true,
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
        for bad in [
            "",
            "68010",
            "grab",
            "grab 1 2",
            "grab 1 2 3",
            "grab x 2 1",
            "grab 1 2 1 4",
            "grab -1 2 1",
        ] {
            assert_eq!(Grab::parse(bad), None, "{bad}");
        }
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
