//! Barras com nome: vida, foco, vigor, a vida de um chefe. Servem ao HUD da mão ([`crate::wrist::Board`]) e às que aparecem embaixo da
//! vista só quando mudam ([`Heed`]).

use std::time::{Duration, Instant};

use crate::style::Color;

#[derive(Debug, Clone, Default, PartialEq)]
pub struct Bar {
    /// Vazio = só a barra.
    pub name: String,
    /// De 0 a 1.
    pub part: f32,
    /// Quanto há e quanto cabe, se é para mostrar.
    pub value: Option<[i32; 2]>,
    pub color: Color,
}

/// Quanto uma barra fica à vista depois da última mudança.
const STAYS: Duration = Duration::from_secs(3);
/// Menos que isto não é uma mudança.
const MOVED: f32 = 0.004;

/// Decide que barras aparecem embaixo da vista: as que mudaram há pouco, e as que o jogo pede sempre.
#[derive(Debug, Default)]
pub struct Heed {
    /// Quem é, quanto tinha, e quando mudou.
    last: Vec<(&'static str, f32, Option<Instant>)>,
}

impl Heed {
    /// `all`: quem é cada uma, a barra, e se ela fica sempre à vista. A primeira leitura não é uma mudança.
    pub fn step(&mut self, now: Instant, all: Vec<(&'static str, Bar, bool)>) -> Vec<Bar> {
        self.last
            .retain(|(key, ..)| all.iter().any(|a| a.0 == *key));
        let mut shown = Vec::new();
        for (key, bar, always) in all {
            let at = match self.last.iter().position(|l| l.0 == key) {
                Some(at) => at,
                None => {
                    self.last.push((key, bar.part, None));
                    self.last.len() - 1
                }
            };
            let (_, part, changed) = &mut self.last[at];
            if (bar.part - *part).abs() > MOVED {
                (*part, *changed) = (bar.part, Some(now));
            }
            let fresh = changed.is_some_and(|at| now.saturating_duration_since(at) < STAYS);
            if always || fresh {
                shown.push(bar);
            }
        }
        shown
    }

    /// Nada do que já foi visto conta: a partida fechou, ou a pessoa saiu do corpo.
    pub fn forget(&mut self) {
        self.last.clear();
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn bar(part: f32) -> Bar {
        Bar {
            part,
            ..Default::default()
        }
    }

    #[test]
    fn a_bar_shows_when_it_changes_and_leaves_later() {
        let (mut heed, begin) = (Heed::default(), Instant::now());
        let mut at = |s: f32, life: f32| {
            let now = begin + Duration::from_secs_f32(s);
            heed.step(now, vec![("life", bar(life), false)]).len()
        };
        assert_eq!(at(0.0, 1.0), 0, "ao entrar, nada mudou");
        assert_eq!(at(1.0, 0.7), 1);
        assert_eq!(at(3.9, 0.7), 1);
        assert_eq!(at(4.1, 0.7), 0);
        // Encher devagar também é mudar.
        assert_eq!(at(5.0, 0.701), 0);
        assert_eq!(at(5.1, 0.706), 1);
    }

    #[test]
    fn a_boss_stays_while_there_is_one() {
        let (mut heed, now) = (Heed::default(), Instant::now());
        let boss = || vec![("boss", bar(1.0), true)];
        assert_eq!(heed.step(now, boss()).len(), 1);
        assert_eq!(heed.step(now + STAYS * 2, boss()).len(), 1);
        assert_eq!(heed.step(now + STAYS * 2, vec![]).len(), 0);
    }
}
