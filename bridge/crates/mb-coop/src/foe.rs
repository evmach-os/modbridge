//! O inimigo dividido no jogo de quem entrou, num jogo que põe o corpo no lugar a cada quadro: o lugar é o do host, menos enquanto ele reage
//! a um golpe daqui ou luta corpo a corpo com a pessoa daqui. E, no jogo do host, de quem cada inimigo vai atrás.

use std::time::{Duration, Instant};

use mb_coop_pose::Pose;

/// Sem notícia por este tempo, quem manda é o jogo daqui.
const NEWS: Duration = Duration::from_millis(500);
/// Quanto dura a reação a um golpe daqui.
const REACTION: Duration = Duration::from_millis(700);
/// A que distância da pessoa daqui a luta passa a ser dela, e a que distância deixa de ser.
const FIGHT_M: f32 = 3.0;
const LEAVE_M: f32 = 5.0;
/// Longe assim do lugar dele no outro jogo, ele volta para lá.
const ASTRAY_M: f32 = 8.0;
/// Quanto demora a voltar ao lugar do outro jogo depois da luta, em segundos.
const RETURN_S: f32 = 0.25;

fn apart(a: [f32; 3], b: [f32; 3]) -> f32 {
    (0..3).map(|i| (a[i] - b[i]).powi(2)).sum::<f32>().sqrt()
}

/// Até onde um inimigo vai atrás de um amigo, e quanto mais perto o outro tem de estar para ele mudar de alvo.
const CHASE_M: f32 = 30.0;
const SWITCH_M: f32 = 1.5;
/// De quão perto ele nota um amigo, sem ainda perseguir ninguém.
const NOTICE_M: f32 = 6.0;

pub fn notices(foe: [f32; 3], friend: [f32; 3]) -> bool {
    apart(foe, friend) <= NOTICE_M
}

/// O amigo que este inimigo persegue; `None` = quem joga aqui (`me`, se estiver de pé). `before` = o de antes.
pub fn prey(
    foe: [f32; 3],
    me: Option<[f32; 3]>,
    friends: &[(u32, [f32; 3])],
    before: Option<u32>,
) -> Option<u32> {
    let kept = |on: bool| if on { SWITCH_M } else { 0.0 };
    let far = |(code, at): &(u32, [f32; 3])| (apart(foe, *at) - kept(before == Some(*code)), *code);
    let near = friends.iter().map(far).filter(|(d, _)| *d <= CHASE_M);
    let (friend, code) = near.min_by(|a, b| a.0.total_cmp(&b.0))?;
    let mine = me.map(|me| apart(foe, me) - kept(before.is_none()));
    mine.is_none_or(|mine| friend < mine).then_some(code)
}

/// Quem manda no inimigo neste quadro.
#[derive(Debug, PartialEq)]
pub enum Lead {
    /// O jogo do host: ponha-o aqui.
    Host(Pose),
    /// O jogo daqui. `now_free` = acabou de passar a ser dele; `now_fights` = acabou de ir para cima da pessoa daqui.
    Here { now_free: bool, now_fights: bool },
}

#[derive(Default)]
pub struct Twin {
    pose: Pose,
    heard: Option<Instant>,
    life: Option<i32>,
    hurt: Option<Instant>,
    /// O jogo daqui está com ele.
    free: bool,
    /// Está em cima da pessoa daqui.
    fights: bool,
    /// Quando voltou a seguir o de lá, e de que distância.
    back: Option<(Instant, [f32; 3])>,
}

impl Twin {
    /// O host contou onde ele está.
    pub fn guide(&mut self, pose: Pose, now: Instant) {
        (self.pose, self.heard) = (pose, Some(now));
    }

    /// A vida dele mudou por ordem da sala: não é um golpe daqui, e quem morre morre pelo jogo.
    pub fn told(&mut self, health: i32) {
        self.life = Some(health);
        if health <= 0 {
            self.heard = None;
        }
    }

    /// O host ainda fala dele?
    pub fn is_shared(&self, now: Instant) -> bool {
        self.heard.is_some_and(|at| now - at < NEWS)
    }

    /// Um quadro. `at` é onde ele está neste jogo; `me`, quem joga aqui, se estiver de pé; `friends`, os amigos de pé.
    pub fn step(
        &mut self,
        at: [f32; 3],
        life: i32,
        me: Option<[f32; 3]>,
        friends: &[[f32; 3]],
        now: Instant,
    ) -> Lead {
        let was = self.fights;
        self.fights &= me.is_some();
        let duel = me.is_some_and(|me| self.duels(at, me, friends));
        if self.follows(life, now) && !duel {
            return Lead::Host(self.spot(at, now));
        }
        Lead::Here {
            now_free: !std::mem::replace(&mut self.free, true),
            now_fights: duel && !was,
        }
    }

    /// Segue o de lá neste instante?
    fn follows(&mut self, life: i32, now: Instant) -> bool {
        if self.life.replace(life).is_some_and(|old| life < old) {
            self.hurt = Some(now);
        }
        let reacting = self.hurt.is_some_and(|at| now - at < REACTION);
        life > 0 && self.is_shared(now) && !reacting
    }

    /// A luta é com a pessoa daqui? `at` é onde ele está neste jogo; `friends`, os amigos de pé.
    fn duels(&mut self, at: [f32; 3], me: [f32; 3], friends: &[[f32; 3]]) -> bool {
        let limit = if self.fights { LEAVE_M } else { FIGHT_M };
        let from = if self.fights { at } else { self.pose.at };
        let near = apart(from, me);
        let other = friends.iter().any(|f| apart(self.pose.at, *f) < near);
        self.fights = near <= limit && !other && apart(at, self.pose.at) <= ASTRAY_M;
        self.fights
    }

    /// O lugar do outro jogo, sem um salto depois da luta.
    fn spot(&mut self, at: [f32; 3], now: Instant) -> Pose {
        if self.free {
            let gap = std::array::from_fn(|i| at[i] - self.pose.at[i]);
            self.back = (apart(gap, [0.0; 3]) <= ASTRAY_M).then_some((now, gap));
            self.free = false;
        }
        let mut to = self.pose;
        if let Some((since, gap)) = self.back {
            let rest = (-(now - since).as_secs_f32() / RETURN_S).exp();
            to.at = std::array::from_fn(|i| to.at[i] + gap[i] * rest);
        }
        to
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_distracted_foe_notices_only_a_friend_beside_it() {
        assert!(notices([0.0; 3], [4.0, 0.0, 4.0]));
        assert!(!notices([0.0; 3], [5.0, 0.0, 5.0]));
    }

    #[test]
    fn a_foe_goes_after_whoever_is_closest() {
        let (at, me) = ([0.0; 3], Some([5.0, 0.0, 0.0]));
        let friends = [(7, [2.0, 0.0, 0.0]), (8, [0.0, 0.0, 40.0])];
        assert_eq!(prey(at, me, &friends, None), Some(7));
        let near = Some([2.5, 0.0, 0.0]);
        assert_eq!(
            prey(at, near, &friends, None),
            None,
            "sem hesitar entre os dois"
        );
        assert_eq!(prey(at, near, &friends, Some(7)), Some(7));
        assert_eq!(prey(at, Some([0.2, 0.0, 0.0]), &friends, Some(7)), None);
        assert_eq!(
            prey(at, None, &friends, None),
            Some(7),
            "quem caiu não conta"
        );
        assert_eq!(prey(at, None, &friends[1..], None), None, "longe demais");
    }

    #[test]
    fn a_fight_hand_to_hand_is_of_the_one_who_is_there() {
        let (me, friend) = ([0.0; 3], [10.0, 0.0, 0.0]);
        let mut foe = Twin::default();
        foe.pose.at = [4.0, 0.0, 0.0];
        assert!(!foe.duels(foe.pose.at, me, &[friend]), "ainda longe");
        foe.pose.at = [2.0, 0.0, 0.0];
        assert!(foe.duels([2.0, 0.0, 0.0], me, &[friend]));
        assert!(foe.duels([4.0, 0.0, 0.0], me, &[friend]), "sem piscar");
        assert!(!foe.duels([6.0, 0.0, 0.0], me, &[friend]));
        assert!(
            !foe.duels([2.0, 0.0, 0.0], me, &[[1.5, 0.0, 0.0]]),
            "a luta é com o amigo"
        );
        foe.pose.at = [2.5, 0.0, 0.0];
        assert!(!foe.duels([2.5, 0.0, 12.0], me, &[]), "perdido daqui");
    }

    #[test]
    fn after_a_fight_a_foe_goes_back_without_a_jump() {
        let start = Instant::now();
        let mut foe = Twin {
            free: true,
            ..Twin::default()
        };
        assert_eq!(foe.spot([2.0, 0.0, 0.0], start).at, [2.0, 0.0, 0.0]);
        let later = foe.spot([2.0, 0.0, 0.0], start + Duration::from_millis(250));
        assert!((0.5..1.0).contains(&later.at[0]));
        let end = foe.spot([0.0; 3], start + Duration::from_secs(3));
        assert!(end.at[0] < 0.01);
    }

    #[test]
    fn a_foe_follows_the_hosts_until_hurt_or_forgotten() {
        let start = Instant::now();
        let after = |ms| start + Duration::from_millis(ms);
        let mut foe = Twin {
            heard: Some(start),
            ..Twin::default()
        };
        assert!(foe.follows(900, after(10)));
        assert!(!foe.follows(800, after(20)), "um golpe daqui: ele reage");
        foe.heard = Some(after(900));
        assert!(foe.follows(800, after(900)));
        assert!(!foe.follows(800, after(1_500)), "sem notícia, o jogo daqui");
        assert!(!foe.follows(0, after(910)), "quem morre cai pelo jogo");
    }

    #[test]
    fn the_rooms_word_on_health_is_not_a_blow() {
        let (mut foe, now) = (Twin::default(), Instant::now());
        foe.guide(Pose::default(), now);
        assert!(foe.follows(900, now));
        foe.told(700);
        assert!(foe.follows(700, now));
        foe.told(0);
        assert!(!foe.follows(700, now), "é a hora dele cair");
    }

    #[test]
    fn the_game_here_is_told_once_that_the_foe_is_its_own() {
        let (mut foe, now, at) = (Twin::default(), Instant::now(), [0.0; 3]);
        foe.guide(Pose::default(), now);
        let far = Some([9.0, 0.0, 0.0]);
        assert!(matches!(foe.step(at, 900, far, &[], now), Lead::Host(_)));
        let here = |now_free, now_fights| Lead::Here {
            now_free,
            now_fights,
        };
        let near = Some([1.0, 0.0, 0.0]);
        assert_eq!(foe.step(at, 900, near, &[], now), here(true, true));
        assert_eq!(foe.step(at, 900, near, &[], now), here(false, false));
        assert!(
            matches!(foe.step(at, 900, None, &[], now), Lead::Host(_)),
            "quem caiu não luta"
        );
    }
}
