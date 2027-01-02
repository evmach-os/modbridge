//! As regras da luta que a sala escolheu: quem o inimigo ataca, e se ela é normal ou difícil. O dano nunca muda.
//!
//! Difícil não é só mais vida: o inimigo percebe antes, avisa de mais longe, procura por mais tempo, divide a atenção entre todos e aguenta
//! melhor o golpe que o interromperia. Cada jogo passa os seus [`Weights`] e [`Nature`] por aqui e usa o que volta.

use std::time::Duration;

use mb_shim::v1::{CoopTarget, CoopTerms};

use crate::{Nature, Weights};

/// Uma rajada não deixa ninguém preso no susto.
pub(crate) const REST: Duration = Duration::from_millis(900);

/// Como se escolhe quem o inimigo ataca.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum Target {
    /// A pontuação de [`crate::Aims`].
    #[default]
    Balanced,
    /// Só a distância.
    Nearest,
    /// A do próprio jogo, onde ele sabe escolher entre várias pessoas.
    Game,
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct FightRules {
    pub target: Target,
    pub hard: bool,
    /// Há mais alguém na sala. Sozinho, tudo é como no jogo.
    pub together: bool,
}

impl FightRules {
    pub(crate) fn of(asked: &CoopTerms) -> Self {
        Self {
            target: match asked.target() {
                CoopTarget::Balanced => Target::Balanced,
                CoopTarget::Nearest => Target::Nearest,
                CoopTarget::Game => Target::Game,
            },
            hard: asked.hard,
            together: asked.players > 1,
        }
    }

    fn is_hard(self) -> bool {
        self.hard && self.together
    }

    /// Os pesos deste inimigo nesta sala.
    #[must_use]
    pub fn weights(self, own: Weights) -> Weights {
        let own = match self.target {
            Target::Nearest => Weights {
                reach_m: own.reach_m,
                chases: own.chases,
                ..Weights::NEAREST
            },
            Target::Balanced | Target::Game => own,
        };
        if !self.is_hard() {
            return own;
        }
        // A vez de cada um chega mais depressa: ninguém luta sossegado.
        Weights {
            tires_s: own.tires_s * 0.7,
            ..own
        }
    }

    /// Como ele percebe as coisas nesta sala.
    #[must_use]
    pub fn nature(self, own: Nature) -> Nature {
        if !self.is_hard() {
            return own;
        }
        Nature {
            sees_m: own.sees_m * 1.25,
            quick_s: own.quick_s * 0.7,
            tells_m: own.tells_m * 2.0,
            forgets: own.forgets.saturating_mul(3) / 2,
            seeks: own.seeks.saturating_mul(2),
            ..own
        }
    }

    /// Depois de sentir o golpe de um amigo, por quanto tempo ele não sente outro ([`crate::Hurt`]). `strong` = forte, sem ser chefe.
    #[must_use]
    pub fn rest(self, boss: bool, strong: bool) -> Duration {
        let times = match (self.together, self.hard, boss, strong) {
            (true, true, true, _) => 2.5,
            (true, true, _, true) => 1.75,
            (true, false, true, _) => 1.5,
            _ => 1.0,
        };
        REST.mul_f32(times)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn rules(target: Target, hard: bool, together: bool) -> FightRules {
        FightRules {
            target,
            hard,
            together,
        }
    }

    #[test]
    fn hard_is_more_pressure_and_only_with_someone_else() {
        let (normal, hard) = (Weights::COMMON, Nature::COMMON);
        let on = rules(Target::Balanced, true, true);
        assert!(on.weights(normal).tires_s < normal.tires_s);
        assert!(on.nature(hard).sees_m > hard.sees_m && on.nature(hard).seeks > hard.seeks);
        let alone = rules(Target::Balanced, true, false);
        assert_eq!(alone.weights(normal).tires_s, normal.tires_s);
        assert_eq!(alone.nature(hard).sees_m, hard.sees_m);
        assert_eq!(alone.rest(true, false), REST);
        // Quem nunca desiste continua assim, sem estourar a conta.
        assert!(on.nature(Nature::CHASER).seeks >= Nature::CHASER.seeks);
    }

    #[test]
    fn only_bosses_and_the_strong_stand_the_blows() {
        let (normal, hard) = (
            rules(Target::Balanced, false, true),
            rules(Target::Balanced, true, true),
        );
        assert_eq!(normal.rest(false, true), REST);
        assert_eq!(hard.rest(false, false), REST, "o comum cai como sempre");
        assert!(
            normal.rest(true, false) > REST && hard.rest(true, false) > normal.rest(true, false)
        );
        assert!(hard.rest(false, true) > REST);
    }

    #[test]
    fn what_the_room_asks_is_what_it_gets() {
        let mut asked = CoopTerms {
            players: 2,
            hard: true,
            ..CoopTerms::default()
        };
        assert_eq!(FightRules::of(&asked), rules(Target::Balanced, true, true));
        asked.set_target(CoopTarget::Nearest);
        assert_eq!(FightRules::of(&asked).target, Target::Nearest);
        asked.target = 99;
        assert_eq!(FightRules::of(&asked).target, Target::Balanced);
    }
}
