//! As condições da luta com mais gente: a vida dos inimigos e a dificuldade de quem hospeda. Cada jogo muda os inimigos que tem, todos na
//! mesma proporção: o golpe de um amigo vai na escala de quem hospeda ([`crate::room`]), e assim nada conta duas vezes.

use std::borrow::Cow;
use std::collections::{HashMap, HashSet};

use mb_shim::v1::CoopTerms;

use crate::{Engine, FightRules, Rank, Someone, Target};

/// Fora disto o pedido está errado.
const SANE: std::ops::RangeInclusive<f64> = 0.1..=10.0;
/// O nome de uma dificuldade é curto.
const NAME_MAX: usize = 128;

/// A vida cheia de um inimigo que mudamos: a que o jogo lhe deu e a de agora.
struct Life {
    own: i32,
    now: i32,
}

/// Um inimigo que acaba de mudar de vida: `[a de agora, a cheia]`, antes e depois.
pub struct Resized {
    pub id: u32,
    pub before: [i32; 2],
    pub after: [i32; 2],
}

pub struct Terms {
    /// Por categoria ([`Rank`]): quanto da própria vida ela tem, e quanto vale o dano dela.
    health: [f64; 5],
    damage: [f64; 5],
    fight: FightRules,
    players: u32,
    /// A de quem hospeda; vazia = cada um na sua.
    difficulty: String,
    /// Fica depois do fim da sala, até cada um ter a vida de volta: o inimigo de uma área descarregada só reaparece quando ela volta.
    lives: HashMap<u32, Life>,
    refused: HashSet<(u32, i32)>,
    /// A dificuldade daqui, como já foi contada.
    told: Option<String>,
}

impl Default for Terms {
    fn default() -> Self {
        Self {
            health: [1.0; 5],
            damage: [1.0; 5],
            fight: FightRules::default(),
            players: 1,
            difficulty: String::new(),
            lives: HashMap::new(),
            refused: HashSet::new(),
            told: None,
        }
    }
}

fn part(of: i32, by: f64, most: i32) -> i32 {
    ((f64::from(of) * by).round() as i32).clamp(1, most.max(1))
}

/// Um multiplicador para cada categoria de inimigo: do dano, que o adaptador só aplica no golpe que a pessoa daqui leva, ou da vida.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct ByRank([f64; 5]);

impl Default for ByRank {
    fn default() -> Self {
        Self([1.0; 5])
    }
}

impl ByRank {
    /// Nada muda em nenhuma categoria.
    #[must_use]
    pub fn is_the_games(self) -> bool {
        self == Self::default()
    }

    /// O multiplicador, para um jogo que aceita um pronto.
    #[must_use]
    pub fn by(self, rank: Rank) -> f64 {
        self.0[rank as usize]
    }

    /// O golpe de `damage` de um inimigo desta categoria. Nenhum golpe some.
    #[must_use]
    pub fn of(self, rank: Rank, damage: i32) -> i32 {
        if damage <= 0 {
            return damage;
        }
        ((f64::from(damage) * self.by(rank)).round() as i32).max(1)
    }
}

impl Terms {
    pub fn set(&mut self, asked: &CoopTerms) -> Result<(), &'static str> {
        // A lista que não veio: o jogo como é.
        let each = |given: &[f64]| match given {
            [] => Ok([1.0; 5]),
            all => <[f64; 5]>::try_from(all).map_err(|_| "faltam categorias"),
        };
        let health = each(&asked.rank_health)?;
        let damage = each(&asked.rank_damage)?;
        if !damage.iter().all(|n| (0.0..=10.0).contains(n)) {
            return Err("dano dos inimigos inválido");
        }
        if !health.iter().all(|n| SANE.contains(n)) {
            return Err("vida dos inimigos inválida");
        }
        if asked.difficulty.len() > NAME_MAX {
            return Err("dificuldade inválida");
        }
        (self.health, self.players) = (health, asked.players.max(1));
        (self.damage, self.fight) = (damage, FightRules::of(asked));
        self.difficulty.clone_from(&asked.difficulty);
        Ok(())
    }

    /// Quanto vale o dano que os inimigos dão a uma pessoa.
    pub fn harm(&self) -> ByRank {
        if self.players > 1 {
            ByRank(self.damage)
        } else {
            ByRank::default()
        }
    }

    /// Quanto da própria vida cada categoria tem, para o jogo que faz essa conta ([`Engine::grows`]).
    pub fn health(&self) -> ByRank {
        if self.players > 1 {
            ByRank(self.health)
        } else {
            ByRank::default()
        }
    }

    pub fn fight(&self) -> FightRules {
        self.fight
    }

    /// Fim da sala. O que já mudou é desfeito em [`Terms::step`], quando cada inimigo estiver à vista.
    pub fn clear(&mut self) {
        let lives = std::mem::take(&mut self.lives);
        *self = Self {
            lives,
            ..Self::default()
        };
    }

    /// Conta a dificuldade de novo: há uma sala nova.
    pub fn again(&mut self) {
        self.told = None;
    }

    /// Há inimigos com a vida mudada por nós?
    pub fn owes(&self) -> bool {
        !self.lives.is_empty()
    }

    /// A dificuldade em que quem está aqui escolheu jogar, se mudou desde a última vez que foi contada.
    pub fn news(&mut self, game: &impl Engine) -> Option<String> {
        let own = game.difficulty().filter(|d| !d.is_empty())?;
        (self.told.as_ref() != Some(&own)).then(|| self.told.insert(own).clone())
    }

    /// Um passo, também com o jogo carregando: a dificuldade vale desde antes de os inimigos nascerem. `spared` = quem não é inimigo na
    /// sala. Devolve quem está no mundo com a vida que ficou, e quem mudou.
    pub fn step<'a>(
        &mut self,
        game: &mut impl Engine,
        all: &'a [Someone],
        open: bool,
        spared: impl Fn(u32) -> bool,
    ) -> (Cow<'a, [Someone]>, Vec<Resized>) {
        let host = (open && !self.difficulty.is_empty()).then_some(self.difficulty.as_str());
        game.play_at(host);
        let players = if open { self.players } else { 1 };
        // O equilíbrio do próprio jogo só vale na mecânica dele: nas outras, fica como com uma pessoa.
        let native = self.fight.target == Target::Game;
        game.balance(if native { players } else { 1 });
        let mut all = Cow::Borrowed(all);
        let mut changed = Vec::new();
        if game.grows() {
            return (all, changed);
        }
        for i in 0..all.len() {
            let who = &all[i];
            let (id, before) = (who.id, who.health);
            let [now, most] = before;
            if !who.foe || who.player || now <= 0 || most <= 0 || spared(id) {
                continue;
            }
            // Outra vida cheia, que não a nossa, foi o jogo quem deu: ele nasceu de novo, ou é um chefe em outra fase.
            let known = self.lives.get(&id).filter(|l| l.now == most);
            let own = known.map_or(most, |l| l.own);
            let by = if players < 2 {
                1.0
            } else {
                self.health[who.rank as usize]
            };
            let full = part(own, by, i32::MAX);
            if full == most {
                if full == own {
                    self.lives.remove(&id);
                }
                continue;
            }
            if self.refused.contains(&(id, most)) {
                continue;
            }
            let after = [part(now, f64::from(full) / f64::from(most), full), full];
            if !game.toughen(id, after, own) {
                self.refused.insert((id, most));
                game.note(&format!(
                    "a vida cheia do inimigo {id:#x} não mudou: continua {most}"
                ));
                continue;
            }
            if full == own {
                self.lives.remove(&id);
            } else {
                self.lives.insert(id, Life { own, now: full });
            }
            all.to_mut()[i].health = after;
            changed.push(Resized { id, before, after });
        }
        (all, changed)
    }
}

#[cfg(test)]
mod tests {
    use std::collections::BTreeMap;

    use super::*;
    use crate::{Make, Mark};

    #[derive(Default)]
    struct Game {
        /// A vida de cada um, e a cheia.
        lives: BTreeMap<u32, [i32; 2]>,
        native: bool,
        grows: bool,
        stubborn: bool,
        own: &'static str,
        at: Option<String>,
        players: u32,
        writes: u32,
        notes: Vec<String>,
    }

    impl Engine for Game {
        fn make(&mut self, _: &Make) -> Result<(), String> {
            Ok(())
        }
        fn made(&mut self) -> Option<u32> {
            None
        }
        fn befriend(&mut self, _: u32) {}
        fn remove(&mut self, _: u32) {}
        fn place(&mut self, _: u32, _: [f32; 3], _: f32) {}
        fn strike(&mut self, _: u32) {}
        fn set_health(&mut self, _: u32, _: i32) {}
        fn add_health(&mut self, _: u32, _: i32) {}
        fn marks(&mut self) -> Option<Vec<Mark>> {
            None
        }
        fn raise(&mut self, _: &[u32]) -> Result<Vec<(u32, bool)>, String> {
            Ok(Vec::new())
        }
        fn saves(&self) -> Option<String> {
            None
        }
        fn say(&mut self, _: &str) {}
        fn note(&mut self, text: &str) {
            self.notes.push(text.into());
        }
        fn toughen(&mut self, id: u32, life: [i32; 2], _: i32) -> bool {
            self.writes += 1;
            if !self.stubborn {
                self.lives.insert(id, life);
            }
            !self.stubborn
        }
        fn grows(&self) -> bool {
            self.grows
        }
        fn balance(&mut self, players: u32) -> bool {
            self.players = players;
            self.native
        }
        fn difficulty(&self) -> Option<String> {
            Some(self.own.into())
        }
        fn play_at(&mut self, difficulty: Option<&str>) {
            self.at = difficulty.map(Into::into);
        }
    }

    const ME: u32 = 1;
    const PAL: u32 = 2;

    fn step(t: &mut Terms, g: &mut Game, open: bool) -> usize {
        let one = |(id, health): (&u32, &[i32; 2])| Someone {
            id: *id,
            player: *id == ME,
            foe: *id != ME,
            health: *health,
            ..Someone::default()
        };
        let all: Vec<_> = g.lives.iter().map(one).collect();
        let (seen, changed) = t.step(g, &all, open, |id| id == PAL);
        for s in seen.iter() {
            assert_eq!(s.health, g.lives[&s.id], "a leitura devolvida é a de agora");
        }
        changed.len()
    }

    fn room(players: u32) -> Terms {
        let mut t = Terms::default();
        let asked = CoopTerms {
            rank_health: vec![1.15; 5],
            players,
            difficulty: "dificil".into(),
            ..CoopTerms::default()
        };
        t.set(&asked).unwrap();
        t
    }

    fn world(all: &[(u32, [i32; 2])]) -> Game {
        Game {
            lives: all.iter().copied().collect(),
            ..Game::default()
        }
    }

    #[test]
    fn each_enemy_grows_once_and_goes_back_when_the_room_closes() {
        let mut g = world(&[
            (ME, [100, 100]),
            (PAL, [100, 100]),
            (7, [1000, 1000]),
            (8, [500, 1000]),
            (9, [0, 1000]),
        ]);
        let mut t = room(2);
        assert_eq!(step(&mut t, &mut g, true), 2);
        assert_eq!(g.lives[&7], [1150, 1150]);
        assert_eq!(g.lives[&8], [575, 1150], "a mesma proporção");
        assert_eq!(g.lives[&9], [0, 1000], "o morto fica como está");
        assert_eq!((g.lives[&ME], g.lives[&PAL]), ([100, 100], [100, 100]));
        assert_eq!(step(&mut t, &mut g, true), 0, "uma vez só");
        g.lives.insert(10, [200, 200]);
        assert_eq!(step(&mut t, &mut g, true), 1, "quem nasce depois também");
        assert_eq!(g.lives[&10], [230, 230]);
        t.clear();
        assert!(t.owes());
        step(&mut t, &mut g, false);
        assert_eq!((g.lives[&7], g.lives[&8]), ([1000, 1000], [500, 1000]));
        assert_eq!(g.lives[&10], [200, 200]);
        assert!(!t.owes());
    }

    #[test]
    fn a_game_that_does_the_sum_itself_is_only_told_the_rates() {
        let mut g = world(&[(7, [1000, 1000])]);
        g.grows = true;
        let mut t = room(2);
        assert_eq!(step(&mut t, &mut g, true), 0);
        assert_eq!((g.writes, t.health().by(Rank::Boss)), (0, 1.15));
        t.clear();
        assert!(t.health().is_the_games() && !t.owes());
    }

    #[test]
    fn alone_or_with_the_games_own_balance_nothing_changes() {
        let mut g = world(&[(7, [1000, 1000])]);
        step(&mut room(1), &mut g, true);
        assert_eq!(g.lives[&7], [1000, 1000], "sozinho na sala");
        g.native = true;
        let mut t = room(3);
        (t.fight.target, t.health) = (Target::Game, [1.0; 5]);
        step(&mut t, &mut g, true);
        assert_eq!((g.lives[&7], g.players), ([1000, 1000], 3));
        t.clear();
        step(&mut t, &mut g, false);
        assert_eq!((g.players, g.writes), (1, 0), "o do jogo também volta");
        step(&mut room(3), &mut g, true);
        assert_eq!(
            (g.lives[&7], g.players),
            ([1150; 2], 1),
            "só se a sala quiser"
        );
    }

    #[test]
    fn the_friend_who_leaves_takes_the_extra_life_along() {
        let mut g = world(&[(7, [600, 1000])]);
        let mut t = room(2);
        step(&mut t, &mut g, true);
        t.set(&CoopTerms {
            rank_health: vec![1.15; 5],
            players: 1,
            ..CoopTerms::default()
        })
        .unwrap();
        step(&mut t, &mut g, true);
        assert_eq!(g.lives[&7], [600, 1000]);
    }

    #[test]
    fn a_boss_grows_more_than_the_others() {
        let one = |id, rank| Someone {
            id,
            rank,
            foe: true,
            health: [1000, 1000],
            ..Someone::default()
        };
        let (mut g, mut t) = (world(&[]), Terms::default());
        let mut asked = CoopTerms {
            rank_health: vec![1.1, 1.1, 1.1, 1.1, 1.4],
            players: 2,
            ..CoopTerms::default()
        };
        t.set(&asked).unwrap();
        t.step(
            &mut g,
            &[one(7, Rank::Common), one(8, Rank::Boss)],
            true,
            |_| false,
        );
        assert_eq!((g.lives[&7], g.lives[&8]), ([1100; 2], [1400; 2]));
        assert!(t.harm().is_the_games(), "sem a lista, o dano é o do jogo");
        asked.rank_health = vec![1.1, 1.2, 1.3, 1.4, 1.5];
        asked.rank_damage = vec![1.0, 1.0, 1.05, 1.07, 1.1];
        t.set(&asked).unwrap();
        t.step(
            &mut g,
            &[one(9, Rank::Weak), one(10, Rank::Elite)],
            true,
            |_| false,
        );
        assert_eq!((g.lives[&9], g.lives[&10]), ([1100; 2], [1300; 2]));
        let of = |rank, damage| t.harm().of(rank, damage);
        assert_eq!([of(Rank::Elite, 200), of(Rank::Boss, 200)], [210, 220]);
        assert_eq!([of(Rank::Weak, 1), of(Rank::Boss, 0)], [1, 0]);
        asked.rank_damage.pop();
        assert!(t.set(&asked).is_err(), "falta uma categoria");
        asked.rank_damage.clear();
        asked.rank_health[4] = 99.0;
        assert!(t.set(&asked).is_err());
    }

    #[test]
    fn a_boss_with_a_new_life_grows_from_the_new_one() {
        let mut g = world(&[(7, [1000, 1000])]);
        let mut t = room(2);
        step(&mut t, &mut g, true);
        g.lives.insert(7, [3000, 3000]);
        step(&mut t, &mut g, true);
        assert_eq!(g.lives[&7], [3450, 3450]);
        t.clear();
        step(&mut t, &mut g, false);
        assert_eq!(g.lives[&7], [3000, 3000]);
    }

    #[test]
    fn who_was_out_of_sight_at_the_end_goes_back_on_showing_up() {
        let mut g = world(&[(7, [1000, 1000])]);
        let mut t = room(2);
        step(&mut t, &mut g, true);
        let away = g.lives.remove(&7).unwrap();
        t.clear();
        step(&mut t, &mut g, false);
        assert!(t.owes());
        g.lives.insert(7, away);
        step(&mut t, &mut g, false);
        assert_eq!(g.lives[&7], [1000, 1000]);
        assert!(!t.owes());
    }

    #[test]
    fn a_game_that_refuses_is_asked_and_noted_once() {
        let mut g = world(&[(7, [1000, 1000])]);
        g.stubborn = true;
        let mut t = room(2);
        for _ in 0..3 {
            step(&mut t, &mut g, true);
        }
        assert_eq!((g.writes, g.notes.len()), (1, 1));
    }

    #[test]
    fn the_hosts_difficulty_lasts_as_long_as_the_room() {
        let mut g = world(&[]);
        g.own = "facil";
        let mut t = room(2);
        assert_eq!(t.news(&g).as_deref(), Some("facil"));
        assert_eq!(t.news(&g), None, "contada uma vez");
        step(&mut t, &mut g, true);
        assert_eq!(
            g.at.as_deref(),
            Some("dificil"),
            "mesmo com o jogo carregando"
        );
        t.clear();
        step(&mut t, &mut g, false);
        assert_eq!(g.at, None);
        assert_eq!(t.news(&g).as_deref(), Some("facil"), "outra sala, de novo");
    }

    #[test]
    fn nonsense_is_refused_and_a_missing_field_changes_nothing() {
        let mut t = room(2);
        for n in [f64::NAN, f64::INFINITY, -1.0, 0.01, 50.0] {
            let asked = CoopTerms {
                rank_health: vec![n; 5],
                ..CoopTerms::default()
            };
            assert!(t.set(&asked).is_err());
        }
        assert!((t.health[1] - 1.15).abs() < 1e-9, "o recusado não vale");
        t.set(&CoopTerms::default()).unwrap();
        assert!((t.health[1] - 1.0).abs() < 1e-9);
    }
}
