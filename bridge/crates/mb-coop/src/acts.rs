//! O que o jogo manda um corpo fazer, pelo nome que ele mesmo usa: subir um degrau, beber, levar o susto de um golpe aparado. Um número de
//! animação só diz o que se vê; com o nome, o corpo do outro mundo entra no mesmo estado. Vai como um movimento
//! ([`crate::Someone::scene`]): os nomes em ordem, e, quando quem faz é um inimigo perto da pessoa, o tipo dele depois de `@`.

const NAME: &str = "acts";
/// Num passo cabem poucos; mais que isto não veio de um jogo.
const MOST: usize = 8;
const LONGEST: usize = 64;
/// Quanto um movimento solto fica dito: o bastante para a sala o mandar.
const SAID_MS: i64 = 1_000;

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Deed {
    pub name: String,
    /// O tipo do inimigo, no número do jogo; `None` = a própria pessoa.
    pub kind: Option<u32>,
}

/// O que a pessoa anda fazendo. O número no começo faz de cada vez uma novidade, mesmo com o mesmo nome.
#[derive(Debug, Default)]
pub struct Deeds {
    count: u32,
    text: String,
    until: i64,
}

impl Deeds {
    /// O que passou desde a última vez. `stays` = ela continua no meio de algo (numa escada): o texto não acaba.
    pub fn tell(&mut self, new: &[Deed], stays: bool, now: i64) -> &str {
        if !new.is_empty() {
            self.count = self.count.wrapping_add(1);
            self.text = format!("{NAME} {}", self.count);
            for act in new.iter().rev().take(MOST).rev() {
                self.text.push(' ');
                self.text.push_str(&act.name);
                if let Some(kind) = act.kind {
                    self.text.push_str(&format!("@{kind}"));
                }
            }
            self.until = now + SAID_MS;
        } else if !stays && now >= self.until {
            self.text.clear();
        }
        &self.text
    }
}

impl Deed {
    fn parse(text: &str) -> Option<Self> {
        let (name, kind) = match text.split_once('@') {
            Some((name, kind)) => (name, Some(kind.parse().ok()?)),
            None => (text, None),
        };
        let fine = |c: char| c.is_ascii_alphanumeric() || c == '_';
        (!name.is_empty() && name.len() <= LONGEST && name.chars().all(fine)).then(|| Self {
            name: name.into(),
            kind,
        })
    }

    /// Vem de outro computador: uma palavra fora do lugar e nada vale.
    pub fn read(text: &str) -> Option<Vec<Self>> {
        let mut all = text.split(' ');
        (all.next()? == NAME).then_some(())?;
        all.next()?.parse::<u32>().ok()?;
        let all = all.map(Self::parse).collect::<Option<Vec<_>>>()?;
        (1..=MOST).contains(&all.len()).then_some(all)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn act(name: &str, kind: Option<u32>) -> Deed {
        Deed {
            name: name.into(),
            kind,
        }
    }

    #[test]
    fn each_step_is_news_and_it_ends() {
        let mut acts = Deeds::default();
        assert_eq!(acts.tell(&[], false, 0), "");
        let step = [act("Up", None)];
        assert_eq!(acts.tell(&step, true, 10), "acts 1 Up");
        assert_eq!(acts.tell(&step, true, 20), "acts 2 Up");
        assert_eq!(acts.tell(&[], true, 5_000), "acts 2 Up", "na escada");
        assert_eq!(acts.tell(&[], false, 5_000), "");
        let two = [act("Drink", None), act("Parried", Some(110))];
        assert_eq!(acts.tell(&two, false, 6_000), "acts 3 Drink Parried@110");
        assert_eq!(acts.tell(&[], false, 6_500), "acts 3 Drink Parried@110");
        assert_eq!(acts.tell(&[], false, 7_000), "");
    }

    #[test]
    fn only_names_come_in() {
        let two = vec![act("Drink", None), act("Parried", Some(110))];
        assert_eq!(Deed::read("acts 3 Drink Parried@110"), Some(two));
        let many = format!("acts 1{}", " a".repeat(MOST + 1));
        let long = format!("acts 1 {}", "a".repeat(LONGEST + 1));
        for bad in [
            "",
            "68010",
            "acts",
            "acts 1",
            "acts x a",
            "acts 1 a b@x",
            "acts 1 ../a",
            "acts 1  a",
            "acts 1 @3",
            &many,
            &long,
        ] {
            assert_eq!(Deed::read(bad), None, "{bad}");
        }
    }

    #[test]
    fn the_last_ones_matter_most() {
        let all: Vec<_> = (0..10).map(|n| act(&format!("n{n}"), None)).collect();
        let text = Deeds::default().tell(&all, false, 0).to_string();
        let read = Deed::read(&text).unwrap();
        assert_eq!((read.len(), &*read[0].name), (MOST, "n2"));
    }
}
