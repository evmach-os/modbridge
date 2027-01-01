//! Os bichos do cenário que se assustam e fogem: os corvos, as galinhas, os peixes. Cada jogo tem os seus, e só foge de quem joga nele. Quando
//! um daqui foge, os amigos ficam sabendo, e o mesmo bicho foge nos outros jogos. O que foge por causa de um amigo não é contado de volta:
//! senão o susto iria e voltaria sem fim.

use std::collections::{BTreeMap, BTreeSet};
use std::time::{Duration, Instant};

const WORD: &str = "foge:";
/// Por quanto tempo se conta um susto: o bastante para chegar a todos.
const TELL: Duration = Duration::from_millis(1000);

/// Os bichos que fogem no jogo de um amigo.
pub fn read(text: &str) -> Vec<u32> {
    let all = text.split(' ').filter_map(|w| w.strip_prefix(WORD));
    all.filter_map(|n| n.parse().ok()).collect()
}

#[derive(Default)]
pub struct Herd {
    /// Os que fogem agora, desde quando, e se foi por causa de alguém daqui.
    running: BTreeMap<u32, (Instant, bool)>,
    /// Os que um amigo assustou, enquanto ele o diz.
    scared: BTreeSet<u32>,
}

impl Herd {
    /// `seen`: os carregados aqui, e se cada um foge; `told`: os que fogem nos outros jogos. Devolve os que devem fugir agora.
    pub fn step(&mut self, seen: &[(u32, bool)], told: &[u32], now: Instant) -> Vec<u32> {
        let runs = |id: &u32| seen.iter().any(|(n, runs)| n == id && *runs);
        self.running.retain(|id, _| runs(id));
        for (id, _) in seen.iter().filter(|(_, runs)| *runs) {
            let ours = !self.scared.contains(id) && !told.contains(id);
            self.running.entry(*id).or_insert((now, ours));
        }
        self.scared.retain(|id| told.contains(id));
        let calm = seen.iter().filter(|(_, runs)| !runs).map(|(id, _)| *id);
        let new: Vec<_> = calm
            .filter(|id| told.contains(id) && !self.scared.contains(id))
            .collect();
        self.scared.extend(&new);
        new
    }

    /// Para os amigos: os que acabaram de se assustar com a pessoa daqui.
    pub fn text(&self, now: Instant) -> Option<String> {
        let told = self
            .running
            .iter()
            .filter(|(_, (since, ours))| *ours && now.saturating_duration_since(*since) < TELL);
        let words: Vec<_> = told.map(|(id, _)| format!("{WORD}{id}")).collect();
        (!words.is_empty()).then(|| words.join(" "))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_scare_goes_to_the_friends_and_does_not_come_back() {
        let t = Instant::now();
        let (mut mine, mut theirs) = (Herd::default(), Herd::default());
        assert!(mine.step(&[(7, true), (8, false)], &[], t).is_empty());
        let told = read(&format!("5,1 {}", mine.text(t).unwrap()));
        assert_eq!(told, [7]);
        assert_eq!(theirs.step(&[(7, false), (8, false)], &told, t), [7]);
        assert!(theirs.step(&[(7, true), (8, false)], &told, t).is_empty());
        assert_eq!(theirs.text(t), None, "sem eco");
        assert_eq!(mine.text(t + TELL), None, "o aviso passa");
    }

    #[test]
    fn one_that_cannot_run_is_asked_once_and_can_be_scared_again_later() {
        let t = Instant::now();
        let mut herd = Herd::default();
        assert_eq!(herd.step(&[(7, false)], &[7], t), [7]);
        assert!(herd.step(&[(7, false)], &[7], t).is_empty());
        assert!(herd.step(&[(7, false)], &[], t).is_empty());
        assert_eq!(herd.step(&[(7, false)], &[7], t), [7]);
        assert!(herd.step(&[], &[9], t).is_empty(), "longe daqui");
    }
}
