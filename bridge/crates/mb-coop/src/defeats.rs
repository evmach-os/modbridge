//! Cada inimigo morto conta uma baixa neste jogo, seja quem for que o matou: nunca nenhuma, nunca duas. A que o próprio jogo viu ele conta
//! sozinho; a que chega pela sala o adaptador registra pela função do jogo, a não ser que aqui se diga que não é nova
//! ([`crate::Engine::uncounted`]).
//!
//! Quem já estava morto quando os dois se encontraram não conta, como em [`crate::bounty`]. Quem morreu com a rede caída conta, se foi visto
//! vivo pouco antes.

use std::collections::{HashMap, HashSet};

/// A rede caiu e voltou dentro deste tempo: a luta é a mesma.
const SAME_FIGHT_MS: i64 = 120_000;

#[derive(Default)]
pub struct Defeats {
    /// Quando cada inimigo da sala foi visto vivo pela última vez.
    met: HashMap<u64, i64>,
    /// Já contados. A área pode recarregar aqui e trazer vivo, por um instante, quem a sala já deu por morto.
    counted: HashSet<u64>,
}

impl Defeats {
    /// Lido neste jogo. `ours` = é este jogo que diz se ele vive; `met` = a sala já falou dele.
    pub fn seen(&mut self, who: u64, alive: bool, ours: bool, met: bool, now: i64) {
        if !alive {
            // O jogo daqui viu a morte e a contou, ou já contamos nós.
            self.met.remove(&who);
            self.counted.insert(who);
            return;
        }
        if ours {
            self.lives(who);
        } else if met && !self.counted.contains(&who) {
            self.met.insert(who, now);
        }
    }

    /// Quem manda nele diz que está vivo: se tinha caído, voltou, e a próxima morte é outra.
    pub fn lives(&mut self, who: u64) {
        self.counted.remove(&who);
    }

    /// A primeira notícia dele, logo depois de ligado, já veio morta.
    pub fn found_dead(&mut self, who: u64, now: i64) {
        self.met.retain(|_, at| now - *at < SAME_FIGHT_MS);
        if !self.met.contains_key(&who) {
            self.counted.insert(who);
        }
    }

    /// Cai agora, por conta da sala. Verdadeiro = é uma baixa nova.
    pub fn fell(&mut self, who: u64) -> bool {
        self.met.remove(&who);
        self.counted.insert(who)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn each_death_counts_once_whoever_repeats_it() {
        let mut d = Defeats::default();
        d.seen(7, true, false, true, 0);
        assert!(d.fell(7));
        assert!(!d.fell(7), "a mensagem repetida");
        // A área recarregou aqui: ele aparece vivo até a sala o derrubar de novo.
        d.seen(7, true, false, true, 900);
        assert!(!d.fell(7), "o mesmo morto");
        // Voltou no jogo de quem manda: é outra morte.
        d.lives(7);
        assert!(d.fell(7));
        // O jogo daqui matou e já contou.
        d.seen(8, true, true, false, 0);
        d.seen(8, false, true, false, 10);
        assert!(!d.fell(8));
        // E, quando é este jogo que manda, basta lê-lo de pé.
        d.seen(8, true, true, false, 9_000);
        assert!(d.fell(8));
    }

    #[test]
    fn who_was_already_dead_does_not_count_unless_the_line_fell_mid_fight() {
        let mut d = Defeats::default();
        d.found_dead(7, 0);
        assert!(!d.fell(7), "morreu antes de nos encontrarmos");
        // Visto vivo; a rede caiu, morreu, e ela voltou.
        d.seen(8, true, false, true, 1_000);
        d.seen(8, true, true, false, 5_000);
        d.found_dead(8, 30_000);
        assert!(d.fell(8));
        // Muito tempo depois, ou noutra sala, já não é a mesma luta.
        d.seen(9, true, false, true, 1_000);
        d.found_dead(9, 1_000 + SAME_FIGHT_MS);
        assert!(!d.fell(9));
    }
}
