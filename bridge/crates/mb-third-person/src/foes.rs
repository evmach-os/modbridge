//! Inimigos para quem anda mirando e desvia: eles foram feitos para uma pessoa parada. Chegam mais depressa, esperam menos entre um
//! ataque e outro e se recuperam antes. A vida, o dano e o golpe em si não mudam: de perto, o ritmo é o do jogo.

/// O que um inimigo está fazendo.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Doing {
    /// Andando, esperando ou atacando.
    Moving,
    /// Sentindo um tiro ou um golpe.
    Hurt,
    Other,
}

/// De quem está mais perto que isto (metros) o ritmo é o do jogo: é a distância dos golpes, que a pessoa aprende a ler.
const NEAR: f32 = 2.5;
/// Daqui em diante, o ritmo é o inteiro.
const FAR: f32 = 5.0;
/// O que se soma ao ritmo com o jogo no mais fácil e no mais difícil.
const COMING: [f32; 2] = [0.08, 0.25];
const RISING: [f32; 2] = [0.05, 0.2];
const WAITING: [f32; 2] = [0.2, 0.7];

fn between(share: f32, [low, high]: [f32; 2]) -> f32 {
    low + (high - low) * share.clamp(0.0, 1.0)
}

/// A velocidade da animação, em relação à do jogo. `hard` vai de 0 a 1.
pub fn pace(doing: Doing, metres: f32, hard: f32) -> f32 {
    match doing {
        Doing::Moving => {
            let far = ((metres - NEAR) / (FAR - NEAR)).clamp(0.0, 1.0);
            1.0 + far * between(hard, COMING)
        }
        Doing::Hurt => 1.0 + between(hard, RISING),
        Doing::Other => 1.0,
    }
}

/// Quanto tirar a mais, em `dt`, da espera entre dois ataques.
pub fn hurry(hard: f32, dt: f32) -> f32 {
    between(hard, WAITING) * dt
}

/// Muda a velocidade de cada um sem perder a que o jogo escolheu, e a devolve.
#[derive(Debug, Default)]
pub struct Paces(Vec<Kept>);

#[derive(Debug, Clone, Copy)]
struct Kept {
    who: u64,
    /// A do jogo e a que pusemos.
    own: f32,
    ours: f32,
    seen: bool,
}

impl Paces {
    pub const fn new() -> Self {
        Self(Vec::new())
    }

    /// `now` é a que está no jogo. O que pôr no lugar, se mudar.
    pub fn set(&mut self, who: u64, now: f32, pace: f32) -> Option<f32> {
        if !now.is_finite() {
            return None;
        }
        let found = self.0.iter().position(|k| k.who == who);
        let own = match found {
            // O jogo não mexeu desde a nossa.
            Some(i) if self.0[i].ours == now => self.0[i].own,
            _ => now,
        };
        let ours = own * pace;
        let kept = Kept {
            who,
            own,
            ours,
            seen: true,
        };
        match found {
            Some(i) => self.0[i] = kept,
            None if ours == now => return None,
            None => self.0.push(kept),
        }
        (ours != now).then_some(ours)
    }

    /// No fim de cada quadro: esquece quem não apareceu nele.
    pub fn sweep(&mut self) {
        self.0.retain(|k| k.seen);
        self.0.iter_mut().for_each(|k| k.seen = false);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn close_blows_keep_the_games_timing() {
        for hard in [0.0, 1.0] {
            assert_eq!(pace(Doing::Moving, 1.5, hard), 1.0);
            assert_eq!(pace(Doing::Other, 9.0, hard), 1.0);
        }
        assert!(pace(Doing::Moving, 8.0, 1.0) > pace(Doing::Moving, 8.0, 0.0));
        assert!(pace(Doing::Moving, 8.0, 5.0) <= 1.25);
    }

    #[test]
    fn it_never_piles_up_and_gives_the_games_back() {
        let mut paces = Paces::new();
        let mut now = 1.0;
        for _ in 0..100 {
            now = paces.set(7, now, 1.2).unwrap_or(now);
            paces.sweep();
        }
        assert!((now - 1.2).abs() < 1e-6);
        // O jogo escolheu outra: a nossa parte dela.
        assert_eq!(paces.set(7, 0.5, 1.2), Some(0.6));
        assert_eq!(paces.set(7, 0.6, 1.0), Some(0.5));
        assert_eq!(paces.set(7, 0.5, 1.0), None);
    }

    #[test]
    fn a_place_used_by_another_starts_again() {
        let mut paces = Paces::new();
        paces.set(7, 1.0, 1.2);
        paces.sweep();
        paces.sweep();
        assert_eq!(paces.set(7, 1.2, 1.0), None);
    }
}
