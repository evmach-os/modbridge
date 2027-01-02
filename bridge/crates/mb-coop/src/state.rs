//! O que uma pessoa só diz quando muda: o que pede ao corpo, a cena em que está e o que tem na mão. Quem está parado não muda nada, e quem
//! recebe pode ainda não ter o corpo: o aviso se perderia, e o corpo ficaria como nasceu até a pessoa se mexer.
//!
//! Por isso os dois lados cuidam dele. Quem diz repete de tempos em tempos, e quem acaba de entrar também ouve. Quem recebe guarda o último, o
//! dá ao corpo que nasce ou que volta, e não o dá duas vezes ao mesmo corpo: repetir uma cena a recomeçaria.

use std::collections::HashMap;

/// De quanto em quanto tempo quem diz repete.
const AGAIN_MS: i64 = 1_000;
/// Quantas pessoas cabem.
const MOST: usize = 64;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum What {
    Ask,
    Scene,
    Hand,
}

const ALL: [What; 3] = [What::Hand, What::Ask, What::Scene];

#[derive(Debug, Default)]
struct Last {
    text: Option<String>,
    /// O corpo que já o recebeu.
    given: Option<u32>,
}

#[derive(Debug, Default)]
pub struct States {
    all: HashMap<u32, [Last; 3]>,
    told_ms: Option<i64>,
}

impl States {
    /// É hora de quem diz repetir tudo?
    pub fn again(&mut self, now: i64) -> bool {
        let due = self.told_ms.is_none_or(|at| now - at >= AGAIN_MS);
        if due {
            self.told_ms = Some(now);
        }
        due
    }

    /// Um amigo disse isto. `body` = o corpo dele aqui, se já existe. Verdadeiro = dar ao corpo agora.
    pub fn hear(&mut self, key: u32, what: What, text: &str, body: Option<u32>) -> bool {
        if !self.all.contains_key(&key) && self.all.len() >= MOST {
            return body.is_some();
        }
        let last = &mut self.all.entry(key).or_default()[what as usize];
        if last.text.as_deref() != Some(text) {
            *last = Last {
                text: Some(text.into()),
                given: None,
            };
        }
        let new = body.is_some() && last.given != body;
        if new {
            last.given = body;
        }
        new
    }

    /// O amigo tem um corpo novo: tudo o que dar a ele. O número não diz se é novo: há jogo que dá a todos o do corpo que sumiu.
    pub fn born(&mut self, key: u32, body: u32) -> Vec<(What, String)> {
        let Some(all) = self.all.get_mut(&key) else {
            return Vec::new();
        };
        let give = |what: What| {
            let last = &mut all[what as usize];
            let text = last.text.clone()?;
            last.given = Some(body);
            Some((what, text))
        };
        ALL.into_iter().filter_map(give).collect()
    }

    pub fn leave(&mut self, key: u32) {
        self.all.remove(&key);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_body_gets_each_state_once_however_often_it_is_told() {
        let mut s = States::default();
        assert!(!s.hear(9, What::Scene, "80100", None), "ainda sem corpo");
        assert!(!s.hear(9, What::Hand, "4", None));
        let first = [(What::Hand, "4".into()), (What::Scene, "80100".into())];
        assert_eq!(s.born(9, 100), first);
        assert!(!s.hear(9, What::Scene, "80100", Some(100)), "repetida");
        assert!(s.hear(9, What::Scene, "", Some(100)));
        assert!(s.hear(9, What::Scene, "80100", Some(100)), "outra vez");
        assert_eq!(s.born(9, 100), first, "outro corpo, com o mesmo número");
        assert!(!s.hear(9, What::Scene, "80100", Some(100)), "já a tem");
        assert_eq!(s.born(9, 101), first, "o corpo que volta");
        s.leave(9);
        assert!(s.born(9, 102).is_empty());
    }
}
