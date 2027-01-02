//! O que cada inimigo é: a categoria ([`Rank`]) diz quão forte, e o tipo ([`Breed`]), como ele luta. Cada conector tem a sua lista,
//! `dados/tipos.csv`, e mudar um inimigo é mudar uma linha dela. O que isso faz mora aqui.
//!
//! As primeiras colunas são `numero`, `codigo`, `categoria`, `tipo` e `sabe` (`sim` = começada a luta, sabe onde estão todos, como um chefe). Uma linha com número vale para aquele inimigo; só com o código, para todos do modelo.

use std::collections::HashMap;
use std::time::Duration;

use crate::{FightRules, Nature, Weights};

/// Quão forte ele é. A vida e o dano de cada uma vêm da sala ([`crate::Coop::harm`]).
#[derive(
    Clone,
    Copy,
    Debug,
    Default,
    PartialEq,
    Eq,
    PartialOrd,
    Ord,
    Hash,
    serde::Serialize,
    serde::Deserialize,
)]
pub enum Rank {
    /// Vem em bando, e cai com pouco.
    Weak,
    #[default]
    Common,
    Elite,
    Miniboss,
    Boss,
}

const RANKS: [(&str, Rank); 5] = [
    ("fraco", Rank::Weak),
    ("comum", Rank::Common),
    ("elite", Rank::Elite),
    ("subchefe", Rank::Miniboss),
    ("chefe", Rank::Boss),
];

impl Rank {
    #[must_use]
    pub fn named(name: &str) -> Option<Self> {
        RANKS.iter().find(|(n, _)| *n == name).map(|(_, r)| *r)
    }

    #[must_use]
    pub fn name(self) -> &'static str {
        RANKS[self as usize].0
    }
}

/// Como ele luta.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Hash)]
pub enum Breed {
    #[default]
    Common,
    /// Grande e lento: vai atrás de quem bate mais nele.
    Brute,
    /// Vai atrás de quem está ferido ou sozinho.
    Stalker,
    Shooter,
    /// Cuida de um lugar.
    Guard,
    /// Não desiste nunca.
    Chaser,
    /// Não enxerga: ouve, e sente quem chega perto.
    Blind,
    /// Um animal: fareja, cerca quem está sozinho e foge ferido.
    Beast,
}

const NAMES: [(&str, Breed); 8] = [
    ("comum", Breed::Common),
    ("bruto", Breed::Brute),
    ("caçador", Breed::Stalker),
    ("atirador", Breed::Shooter),
    ("guarda", Breed::Guard),
    ("perseguidor", Breed::Chaser),
    ("cego", Breed::Blind),
    ("bicho", Breed::Beast),
];

impl Breed {
    #[must_use]
    pub fn named(name: &str) -> Option<Self> {
        NAMES.iter().find(|(n, _)| *n == name).map(|(_, b)| *b)
    }

    #[must_use]
    pub fn name(self) -> &'static str {
        NAMES.iter().find(|(_, b)| *b == self).map_or("", |n| n.0)
    }

    #[must_use]
    pub fn weights(self) -> Weights {
        match self {
            Self::Common => Weights::COMMON,
            Self::Brute => Weights::BRUTE,
            Self::Stalker | Self::Beast => Weights::STALKER,
            Self::Shooter => Weights::SHOOTER,
            Self::Guard => Weights::GUARD,
            Self::Chaser => Weights::CHASER,
            // Quem faz barulho batendo nele está mais perto: não há frente nem vista.
            Self::Blind => Weights {
                front: 0.0,
                sight: 0.0,
                first: 0.0,
                ..Weights::COMMON
            },
        }
    }

    #[must_use]
    pub fn nature(self) -> Nature {
        let own = Nature::COMMON;
        match self {
            Self::Common => own,
            Self::Brute => Nature { hears: 0.5, ..own },
            Self::Chaser => Nature::CHASER,
            Self::Stalker => Nature {
                sees_m: 30.0,
                hears: 1.5,
                smells_m: 3.0,
                seeks: Duration::from_secs(60),
                ..own
            },
            Self::Shooter => Nature {
                sees_m: 45.0,
                ..own
            },
            // Volta logo ao lugar dele.
            Self::Guard => Nature {
                seeks: Duration::from_secs(10),
                ..own
            },
            Self::Blind => Nature {
                sees_m: 0.0,
                hears: 1.5,
                smells_m: 3.0,
                forgets: Duration::from_secs(5),
                ..own
            },
            Self::Beast => Nature {
                wide: 100.0,
                hears: 1.5,
                smells_m: 6.0,
                flees_below: 0.2,
                ..own
            },
        }
    }
}

/// A categoria e o tipo de um inimigo.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct FoeKind {
    pub rank: Rank,
    pub breed: Breed,
    /// Um especial, que no jogo dele sabe onde a pessoa está sem a ver.
    pub knows: bool,
}

impl FoeKind {
    #[must_use]
    pub fn is_boss(self) -> bool {
        self.rank == Rank::Boss
    }

    /// Começada a luta, sabe onde estão todos: é assim que os chefes são, e um amigo conta como a pessoa. Antes dela, tem de notar alguém.
    #[must_use]
    pub fn knows_all(self, fighting: bool) -> bool {
        fighting && (self.knows || self.is_boss())
    }

    #[must_use]
    pub fn weights(self) -> Weights {
        let own = self.breed.weights();
        match (self.rank, self.breed) {
            (Rank::Boss, Breed::Common) => Weights::BOSS,
            // A arena é grande, e ele fica mais tempo com cada um.
            (Rank::Boss, _) => Weights {
                reach_m: own.reach_m.max(Weights::BOSS.reach_m),
                holds: Weights::BOSS.holds,
                ..own
            },
            _ => own,
        }
    }

    #[must_use]
    pub fn nature(self) -> Nature {
        let strong = self.rank >= Rank::Elite;
        let own = match (self.rank, self.breed) {
            (Rank::Boss, Breed::Common) => Nature::BOSS,
            (Rank::Boss, breed) => Nature {
                forgets: Nature::BOSS.forgets,
                ..breed.nature()
            },
            (_, breed) => breed.nature(),
        };
        let seeks = Duration::from_secs(match self.rank {
            Rank::Weak => 10,
            Rank::Common => 30,
            Rank::Elite => 45,
            Rank::Miniboss => 60,
            Rank::Boss => 120,
        });
        Nature {
            seeks: match self.breed {
                // O tipo manda: um não larga o posto, e o outro não larga a presa.
                Breed::Guard | Breed::Chaser => own.seeks,
                Breed::Stalker => own.seeks.max(seeks),
                _ => seeks,
            },
            flees_below: match self.rank {
                Rank::Weak => own.flees_below.max(0.2),
                _ if strong => 0.0,
                _ => own.flees_below,
            },
            rages: strong || self.breed == Breed::Chaser,
            ..own
        }
    }

    /// Por quanto tempo não sente outro golpe de um amigo ([`crate::Hurt::may_for`]).
    #[must_use]
    pub fn rest(self, rules: FightRules, enraged: bool) -> Duration {
        rules.rest(self.rank, enraged)
    }
}

/// A lista de um jogo.
#[derive(Debug, Default)]
pub struct Breeds(HashMap<String, FoeKind>);

impl Breeds {
    /// # Errors
    /// A linha com uma categoria ou um tipo que não existe, ou sem número nem código.
    pub fn read(csv: &str) -> Result<Self, String> {
        let mut all = HashMap::new();
        for line in csv.lines().skip(1).filter(|l| !l.trim().is_empty()) {
            let mut parts = line.split(',').map(str::trim);
            let [number, code, rank, name, knows] =
                std::array::from_fn(|_| parts.next().unwrap_or_default());
            let kind = Rank::named(rank).zip(Breed::named(name));
            let (rank, breed) = kind.ok_or_else(|| format!("não conheço: {line}"))?;
            let key = if number.is_empty() { code } else { number };
            if key.is_empty() {
                return Err(format!("sem número nem código: {line}"));
            }
            let knows = knows == "sim";
            all.insert(key.to_string(), FoeKind { rank, breed, knows });
        }
        Ok(Self(all))
    }

    /// O do número, ou o do modelo; quem não está na lista é comum.
    #[must_use]
    pub fn of(&self, number: u32, code: &str) -> FoeKind {
        self.find(number, code).unwrap_or_default()
    }

    #[must_use]
    pub fn find(&self, number: u32, code: &str) -> Option<FoeKind> {
        let own = self.0.get(&number.to_string());
        own.or_else(|| self.0.get(code)).copied()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_list_says_the_rank_and_the_kind_of_each_one() {
        let list = "numero,codigo,categoria,tipo,sabe,como,nota\n7,a1,subchefe,perseguidor,sim,lido,\"um, dois\"\n,a1,elite,bruto,,lido,\n";
        let all = Breeds::read(list).unwrap();
        let kind = |rank, breed, knows| FoeKind { rank, breed, knows };
        assert_eq!(all.of(7, "a1"), kind(Rank::Miniboss, Breed::Chaser, true));
        assert_eq!(all.of(8, "a1"), kind(Rank::Elite, Breed::Brute, false));
        assert_eq!(
            (all.of(9, "b2"), all.find(9, "b2")),
            (FoeKind::default(), None)
        );
        for bad in ["1,,comum,monstro", "1,,rei,comum", ",,comum,bruto"] {
            assert!(Breeds::read(&format!("numero,codigo,categoria,tipo\n{bad}\n")).is_err());
        }
        for (name, breed) in NAMES {
            assert_eq!((Breed::named(name), breed.name()), (Some(breed), name));
        }
        for (i, (name, rank)) in RANKS.into_iter().enumerate() {
            assert_eq!((Rank::named(name), rank.name()), (Some(rank), name));
            assert_eq!(rank as usize, i, "a ordem é a do contrato");
        }
    }

    #[test]
    fn each_kind_behaves_in_its_own_way() {
        assert!(Breed::Chaser.nature().chases && Breed::Chaser.weights().chases);
        assert!(Breed::Blind.nature().sees_m < 5.0);
        assert!(Breed::Beast.nature().flees_below > 0.0);
        assert!(Breed::Common.nature().flees_below <= 0.0);
        let boss = |breed| FoeKind {
            rank: Rank::Boss,
            breed,
            knows: false,
        };
        assert!(boss(Breed::Blind).nature().sees_m < 5.0, "cego é cego");
        assert!(boss(Breed::Chaser).nature().chases);
        assert!(boss(Breed::Common).knows_all(true) && !boss(Breed::Common).knows_all(false));
        assert!(boss(Breed::Blind).weights().reach_m >= 60.0);
        let of = |rank, breed| {
            FoeKind {
                rank,
                breed,
                knows: false,
            }
            .nature()
        };
        assert!(of(Rank::Weak, Breed::Common).flees_below > 0.0);
        assert!(of(Rank::Elite, Breed::Beast).flees_below <= 0.0);
        assert!(!of(Rank::Common, Breed::Common).rages && of(Rank::Elite, Breed::Common).rages);
        let seeks = |rank, breed| of(rank, breed).seeks.as_secs();
        assert_eq!(seeks(Rank::Weak, Breed::Common), 10);
        assert_eq!(seeks(Rank::Elite, Breed::Common), 45);
        assert_eq!(seeks(Rank::Elite, Breed::Guard), 10);
        assert_eq!(seeks(Rank::Common, Breed::Stalker), 60);
        assert!(seeks(Rank::Common, Breed::Chaser) > 1_000_000);
    }
}
