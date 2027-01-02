//! A mecânica dos inimigos que a sala escolheu, e se a luta é normal ou difícil.
//!
//! Na mecânica do ModBridge, difícil não é só mais vida: o inimigo percebe antes, avisa de mais longe, procura por mais tempo, divide a atenção entre todos e aguenta
//! melhor o golpe que o interromperia. Cada jogo passa os seus [`Weights`] e [`Nature`] por aqui e usa o que volta.

use std::time::Duration;

use mb_shim::v1::{CoopTarget, CoopTerms};

use crate::{Nature, Rank, Weights};

/// Quanto um inimigo leva para reagir ao que viu ou ouviu, no normal e no difícil, e o mínimo de qualquer um: ninguém adivinha um botão.
pub(crate) const REACTS: Duration = Duration::from_millis(300);
const HARD_REACTS: Duration = Duration::from_millis(200);
const LEAST_REACTS: Duration = Duration::from_millis(150);
/// Quanto leva para decidir o próximo ataque. No difícil, um pouco menos por amigo, em porcentagem.
const DECIDES: Duration = Duration::from_millis(750);
const HARD_DECIDES: Duration = Duration::from_millis(500);
const LEAST_DECIDES: Duration = Duration::from_millis(250);
const QUICKER_EACH: u32 = 5;
/// A conta por pessoa para de crescer aqui.
const MOST_PEOPLE: u32 = 6;
/// O enfurecido decide em menos tempo (em porcentagem), e aguenta mais ser interrompido.
const ENRAGED: u32 = 85;
const ENRAGED_RESTS: f32 = 1.5;
/// Uma rajada não deixa ninguém preso no susto.
pub(crate) const REST: Duration = Duration::from_millis(900);

/// A mecânica dos inimigos: como se escolhe quem eles atacam.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum Target {
    /// A do ModBridge: a pontuação de [`crate::Aims`], com o tipo de cada um ([`crate::Breed`]).
    #[default]
    Balanced,
    /// A simples: só a distância, e difícil é só mais vida.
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
    /// Quantas pessoas, com quem hospeda.
    pub players: u32,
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
            players: asked.players,
        }
    }

    fn is_hard(self) -> bool {
        self.hard && self.together && self.target == Target::Balanced
    }

    /// Os pesos deste inimigo nesta sala.
    #[must_use]
    pub fn weights(self, own: Weights) -> Weights {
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
            sees_m: own.sees_m * 1.1,
            hears: own.hears * 1.1,
            quick_s: own.quick_s * 0.9,
            reacts: own.reacts.min(HARD_REACTS).max(LEAST_REACTS),
            tells_m: own.tells_m * 2.0,
            forgets: own.forgets.saturating_mul(3) / 2,
            seeks: own.seeks.saturating_mul(2),
            ..own
        }
    }

    /// Quanto ele espera entre um ataque e a decisão do próximo. Vazio = nesta mecânica quem decide é o jogo.
    #[must_use]
    pub fn decides(self, enraged: bool) -> Option<Duration> {
        (self.together && self.target == Target::Balanced).then_some(())?;
        let friends = self.players.clamp(1, MOST_PEOPLE) - 1;
        let own = if self.hard {
            HARD_DECIDES * (100 - QUICKER_EACH * friends) / 100
        } else {
            DECIDES
        };
        Some(if enraged { own * ENRAGED / 100 } else { own }.max(LEAST_DECIDES))
    }

    /// Quantos desta categoria atacam a mesma pessoa ao mesmo tempo. Vazio = sem limite nosso.
    #[must_use]
    pub fn crowd(self, rank: Rank) -> Option<usize> {
        (self.together && self.target == Target::Balanced).then_some(())?;
        match rank {
            Rank::Weak => Some(4),
            Rank::Common => Some(if self.hard { 3 } else { 2 }),
            Rank::Elite => Some(1),
            Rank::Miniboss | Rank::Boss => None,
        }
    }

    /// Depois de sentir o golpe de um amigo, por quanto tempo ele não sente outro ([`crate::Hurt`]).
    #[must_use]
    pub fn rest(self, rank: Rank, enraged: bool) -> Duration {
        let ours = self.together && self.target == Target::Balanced;
        let times = match (rank, self.is_hard()) {
            _ if !ours => 1.0,
            (Rank::Weak | Rank::Common, _) => 1.0,
            (Rank::Elite, false) => 1.2,
            (Rank::Elite, true) | (Rank::Boss, false) => 1.75,
            (Rank::Miniboss, false) => 1.5,
            (Rank::Miniboss, true) => 2.0,
            (Rank::Boss, true) => 2.5,
        };
        let more = if ours && enraged { ENRAGED_RESTS } else { 1.0 };
        REST.mul_f32(times * more)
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
            players: if together { 2 } else { 1 },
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
        assert_eq!(alone.rest(Rank::Boss, true), REST);
        assert_eq!(alone.decides(false), None);
        // Nas outras mecânicas, difícil é só a vida.
        for other in [Target::Nearest, Target::Game] {
            let on = rules(other, true, true);
            assert_eq!(on.nature(hard).sees_m, hard.sees_m);
            assert_eq!(
                [Rank::Elite, Rank::Boss].map(|r| on.rest(r, true)),
                [REST; 2]
            );
            assert_eq!(on.decides(true), None);
        }
        // Quem nunca desiste continua assim, sem estourar a conta.
        assert!(on.nature(Nature::CHASER).seeks >= Nature::CHASER.seeks);
    }

    #[test]
    fn the_stronger_the_better_it_stands_the_blows() {
        let (normal, hard) = (
            rules(Target::Balanced, false, true),
            rules(Target::Balanced, true, true),
        );
        for rules in [normal, hard] {
            let all = [Rank::Common, Rank::Elite, Rank::Miniboss, Rank::Boss]
                .map(|r| rules.rest(r, false));
            assert!(all.windows(2).all(|w| w[0] < w[1]), "{all:?}");
            assert_eq!(rules.rest(Rank::Weak, false), REST, "cai como sempre");
            assert!(rules.rest(Rank::Elite, true) > rules.rest(Rank::Elite, false));
        }
        assert!(hard.rest(Rank::Elite, false) > normal.rest(Rank::Elite, false));
    }

    #[test]
    fn hard_thinks_faster_with_each_friend_and_never_at_once() {
        let of = |hard, players, enraged| {
            let rules = FightRules {
                players,
                ..rules(Target::Balanced, hard, true)
            };
            rules.decides(enraged).unwrap().as_millis()
        };
        assert_eq!([2, 6].map(|n| of(false, n, false)), [750; 2]);
        assert_eq!(
            [2, 3, 4, 6, 8].map(|n| of(true, n, false)),
            [475, 450, 425, 375, 375]
        );
        assert_eq!(of(true, 8, true), 318);
        let reacts = |hard| {
            rules(Target::Balanced, hard, true)
                .nature(Nature::BOSS)
                .reacts
        };
        assert_eq!([reacts(false), reacts(true)], [REACTS, HARD_REACTS]);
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
