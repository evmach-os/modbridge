//! Para o jogo que é lido de fora e leva uns quadros para mostrar a vida que se escreveu nele: até lá, a leitura diz a de antes, e a sala
//! tomaria a diferença por golpe ou por cura. Aqui a leitura passa a dizer o que a sala escreveu, mais o que mudou de verdade desde então.

use std::collections::HashMap;

/// Sem a vida nova por este tempo, ela é escrita de novo; e quantas vezes.
const AGAIN_MS: i64 = 300;
const TRIES: u32 = 10;
/// O jogo arredonda.
const NEAR: i32 = 1;

struct Wrote {
    /// O que a leitura diz enquanto nada muda.
    was: i32,
    /// O que isso quer dizer.
    want: i32,
    at_ms: i64,
    tries: u32,
}

#[derive(Default)]
pub struct Echo(HashMap<u32, Wrote>);

impl Echo {
    /// Escreveu-se `want` em quem a leitura mostra com `was`.
    pub fn wrote(&mut self, id: u32, was: i32, want: i32, now: i64) {
        let wrote = Wrote {
            was,
            want,
            at_ms: now,
            tries: 0,
        };
        self.0.insert(id, wrote);
    }

    /// A vida certa de quem a leitura mostra com `read`.
    pub fn read(&mut self, id: u32, read: i32) -> i32 {
        let Some(w) = self.0.get_mut(&id) else {
            return read;
        };
        if read == w.was {
            return w.want;
        }
        if (read - w.want).abs() <= NEAR && read > 0 {
            w.was = read;
        } else if w.want > w.was && read < w.was && read > 0 {
            // Outro golpe, antes de o jogo devolver a vida.
            w.want = (w.want - (w.was - read)).max(1);
            w.was = read;
        } else if (w.want..w.was).contains(&read) {
            w.was = read;
        } else {
            self.0.remove(&id);
            return read;
        }
        w.want
    }

    /// Em quem a vida não apareceu, e qual escrever de novo.
    pub fn again(&mut self, now: i64) -> Vec<(u32, i32)> {
        let mut all = Vec::new();
        self.0.retain(|id, w| {
            if (w.was - w.want).abs() > NEAR && now - w.at_ms >= AGAIN_MS {
                (w.at_ms, w.tries) = (now, w.tries + 1);
                all.push((*id, w.want));
            }
            w.tries <= TRIES
        });
        all
    }

    pub fn forget(&mut self, id: u32) {
        self.0.remove(&id);
    }

    pub fn clear(&mut self) {
        self.0.clear();
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_life_given_back_is_not_a_second_blow() {
        let mut echo = Echo::default();
        assert_eq!(echo.read(5, 60), 60);
        echo.wrote(5, 60, 80, 0);
        assert_eq!(echo.read(5, 60), 80, "a leitura ainda é a de antes");
        assert_eq!(echo.read(5, 50), 70, "outro golpe, de 10");
        assert_eq!(echo.read(5, 69), 70, "o jogo arredonda");
        assert_eq!(echo.read(5, 69), 70);
        assert_eq!(echo.read(5, 40), 41, "um golpe depois, de 29");
        assert_eq!(echo.read(5, 40), 41);
    }

    #[test]
    fn a_life_taken_is_not_a_cure_until_it_shows() {
        let mut echo = Echo::default();
        echo.wrote(5, 100, 50, 0);
        assert_eq!([100, 90, 50, 49].map(|r| echo.read(5, r)), [50; 4]);
        assert_eq!(echo.read(5, 0), 0, "morreu");
    }

    #[test]
    fn what_the_game_swallowed_is_written_again() {
        let mut echo = Echo::default();
        echo.wrote(5, 60, 80, 0);
        assert!(echo.again(200).is_empty());
        assert_eq!(echo.again(300), [(5, 80)]);
        assert!(echo.again(400).is_empty());
        echo.read(5, 80);
        assert!(echo.again(9_000).is_empty());
    }
}
