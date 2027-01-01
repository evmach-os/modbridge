//! O fracasso da missão (o tempo acabou, o veículo caiu, levaram quem se protegia) vale para a sala inteira: aconteceu no jogo de um, os outros
//! recomeçam também, cada um no seu último ponto de gravação. Senão um voltaria no tempo, e os amigos seguiriam num mundo que já não é o dele.
//! A morte de uma pessoa não é isto: ela cai, e espera ([`crate::Fallen`] não chama o fim de jogo).
//!
//! O que aconteceu é um número que só o conector entende; o jogo que o recebe confere se o conhece.

use std::collections::BTreeSet;
use std::time::{Duration, Instant};

const WORD: &str = "fim:";
/// Por quanto tempo se conta: o bastante para chegar a todos.
const TELL: Duration = Duration::from_secs(10);
/// Fracassos tão juntos são o mesmo: os jogos dos dois podem notá-lo sozinhos, ou um depois do outro.
const SAME: Duration = Duration::from_secs(45);
/// O jogo que acaba para de contar logo: quem estava carregando atende depois, até este tempo.
const OWED: Duration = Duration::from_secs(20);

/// O fracasso que um amigo conta.
pub fn read(text: &str) -> Option<u64> {
    text.split(' ')
        .find_map(|w| w.strip_prefix(WORD))?
        .parse()
        .ok()
}

#[derive(Default)]
pub struct Ends {
    /// O que aconteceu aqui primeiro, para contar aos amigos.
    own: Option<(u64, Instant)>,
    /// A última vez que o jogo daqui acabou, pelo motivo que for.
    last: Option<Instant>,
    /// Os amigos cujo aviso já foi atendido, enquanto o repetem.
    heard: BTreeSet<u32>,
    /// O que um amigo contou e o jogo daqui ainda não atendeu.
    owed: Option<(u64, Instant)>,
}

impl Ends {
    /// O jogo daqui pediu o fim sozinho.
    pub fn began(&mut self, what: u64, now: Instant) {
        if !self.is_same(now) {
            self.own = Some((what, now));
        }
        self.last = Some(now);
    }

    /// Para os amigos.
    pub fn text(&self, now: Instant) -> Option<String> {
        let (what, at) = self.own?;
        (now.saturating_duration_since(at) < TELL).then(|| format!("{WORD}{what}"))
    }

    /// Uma vez por quadro. `told`: cada amigo que conta um fracasso; `over`: o jogo daqui já está acabando. Devolve o que pedir ao jogo, dito de
    /// novo até ele aceitar.
    pub fn step(&mut self, told: &[(u32, u64)], over: bool, now: Instant) -> Option<u64> {
        self.heard.retain(|id| told.iter().any(|(n, _)| n == id));
        if over && (self.owed.is_some() || !told.is_empty()) {
            self.last = Some(now);
        }
        if self.is_same(now) {
            self.heard.extend(told.iter().map(|(id, _)| *id));
            self.owed = None;
        }
        if let Some((id, what)) = told.iter().find(|(id, _)| !self.heard.contains(id)) {
            self.heard.insert(*id);
            self.owed = Some((*what, now));
        }
        self.owed = (self.owed).filter(|(_, at)| now.saturating_duration_since(*at) < OWED);
        self.owed.map(|(what, _)| what)
    }

    fn is_same(&self, now: Instant) -> bool {
        self.last
            .is_some_and(|at| now.saturating_duration_since(at) < SAME)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn what_fails_in_one_game_fails_in_the_others_once_and_without_an_echo() {
        let t = Instant::now();
        let s = |n| t + Duration::from_secs(n);
        let (mut mine, mut theirs) = (Ends::default(), Ends::default());
        mine.began(70, t);
        let told = read(&format!("5,1 {} area:3", mine.text(t).unwrap())).unwrap();
        assert_eq!(theirs.step(&[(1, told)], false, t), Some(70));
        assert_eq!(theirs.step(&[(1, told)], false, t), Some(70), "até aceitar");
        assert_eq!(theirs.step(&[(1, told)], true, s(1)), None);
        // O jogo que acabou por causa do amigo não conta isso de volta.
        assert_eq!(theirs.text(s(1)), None);
        // Já recomeçou, e o aviso ainda chega: não acaba outra vez.
        assert_eq!(theirs.step(&[(1, told)], false, s(8)), None);
        assert_eq!(mine.text(t + TELL), None);
        // O próximo, minutos depois, vale.
        assert_eq!(theirs.step(&[], false, s(20)), None);
        assert_eq!(theirs.step(&[(1, 71)], false, s(200)), Some(71));
    }

    #[test]
    fn two_games_that_notice_the_same_failure_end_only_once() {
        let t = Instant::now();
        let mut ends = Ends::default();
        ends.began(70, t);
        let later = t + Duration::from_secs(5);
        assert_eq!(ends.step(&[(1, 70)], false, later), None);
        ends.began(70, later);
        assert_eq!(ends.text(t + TELL), None, "o mesmo não é contado de novo");
    }

    #[test]
    fn who_was_loading_when_it_was_told_still_ends_but_not_much_later() {
        let t = Instant::now();
        let mut ends = Ends::default();
        assert_eq!(ends.step(&[(1, 70)], false, t), Some(70));
        // O amigo já recomeça, e não conta mais.
        assert_eq!(ends.step(&[], false, t + Duration::from_secs(9)), Some(70));
        assert_eq!(ends.step(&[], false, t + OWED), None);
        assert_eq!(ends.step(&[(1, 71)], false, t + OWED), Some(71));
        assert_eq!(ends.step(&[], true, t + OWED), None, "atendido");
    }

    #[test]
    fn nonsense_from_a_friend_is_nothing() {
        for bad in ["", "fim:", "fim:x", "fim:-1", "afim:3"] {
            assert_eq!(read(bad), None, "{bad}");
        }
    }
}
