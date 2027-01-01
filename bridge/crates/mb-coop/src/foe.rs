//! O corpo de um inimigo dividido, num jogo que o põe no lugar a cada quadro. O lugar é sempre o de um jogo só ([`Led`]): o de quem hospeda
//! ou, enquanto o inimigo luta com um convidado, o desse convidado, que o pede emprestado ([`Twin::fights`]). E, no jogo de quem hospeda, de
//! quem cada inimigo vai atrás.

use crate::loan::between_blows;
use std::time::{Duration, Instant};

use mb_coop_pose::Pose;

/// Sem notícia por este tempo, quem manda é o jogo daqui.
const NEWS: Duration = Duration::from_millis(500);
/// Quanto dura a reação a um golpe daqui.
const REACTION: Duration = Duration::from_millis(700);
/// A que distância da pessoa daqui a luta passa a ser dela, e a que distância deixa de ser.
const FIGHT_M: f32 = 3.0;
const LEAVE_M: f32 = 5.0;
/// Um pouco antes, para o empréstimo já ter chegado quando os dois se encontram.
const ASK_M: f32 = 4.0;
/// Quem levou um golpe daqui fica com o jogo daqui até acabar de cambalear: é nesse tempo que o chute e o golpe final valem.
const STAGGER: Duration = Duration::from_secs(4);
/// Quem passou a ser do jogo daqui fica por este tempo, e só é devolvido entre dois golpes: com os dois batendo nele, não vai e volta. Um golpe
/// que nunca acaba não o prende.
const TURN: Duration = Duration::from_secs(2);
/// Longe assim do lugar dele no outro jogo, ele volta para lá.
const ASTRAY_M: f32 = 8.0;
/// Quanto demora a voltar ao lugar do outro jogo depois da luta, em segundos.
const RETURN_S: f32 = 0.25;
/// Levado de uma vez ao lugar de lá, o jogo ganha este tempo para o corpo chegar, antes de outra tentativa.
const CARRY: Duration = Duration::from_millis(500);
/// Posto no lugar a cada quadro, o corpo fica a centímetros dele. A mais do que isto, e por este tempo, algo o segura: o alto de um morro de que
/// ele desceu só no outro jogo, por exemplo. Aí ele é levado de uma vez, como quem está longe.
const STUCK_M: f32 = 1.0;
const STUCK: Duration = Duration::from_millis(500);
/// Sem perguntar por este tempo, a conta recomeça: nesse meio o jogo daqui o moveu.
const ASKED: Duration = Duration::from_millis(250);

fn apart(a: [f32; 3], b: [f32; 3]) -> f32 {
    (0..3).map(|i| (a[i] - b[i]).powi(2)).sum::<f32>().sqrt()
}

/// Até onde um inimigo vai atrás de um amigo, e quanto mais perto o outro tem de estar para quem ainda não persegue ninguém mudar de alvo.
const CHASE_M: f32 = 30.0;
const SWITCH_M: f32 = 1.5;
/// Quem já persegue alguém só o larga por outro a menos desta parte da distância. O caminho até um telhado dá a volta e passa mais perto de quem
/// está na rua: pela menor distância, ele desistiria no meio do caminho.
const LEAVE: f32 = 0.5;
/// De quão perto ele nota um amigo, sem ainda perseguir ninguém.
const NOTICE_M: f32 = 6.0;

pub fn notices(foe: [f32; 3], friend: [f32; 3]) -> bool {
    apart(foe, friend) <= NOTICE_M
}

/// O amigo que este inimigo persegue; `None` = quem joga aqui (`me`, se estiver de pé). `before` = o de antes; `chasing` = ele já viu alguém e
/// está atrás dele.
pub fn prey(
    foe: [f32; 3],
    me: Option<[f32; 3]>,
    friends: &[(u32, [f32; 3])],
    before: Option<u32>,
    chasing: bool,
) -> Option<u32> {
    let weight = |far: f32, kept: bool| match (kept, chasing && far <= CHASE_M) {
        (true, true) => far * LEAVE,
        (true, false) => far - SWITCH_M,
        (false, _) => far,
    };
    let near = friends
        .iter()
        .map(|(code, at)| (apart(foe, *at), *code))
        .filter(|(far, _)| *far <= CHASE_M)
        .map(|(far, code)| (weight(far, before == Some(code)), code));
    let (friend, code) = near.min_by(|a, b| a.0.total_cmp(&b.0))?;
    let mine = me.map(|me| weight(apart(foe, me), before.is_none()));
    mine.is_none_or(|mine| friend < mine).then_some(code)
}

/// De quem é o inimigo, pelo que a sala diz.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum Led {
    /// Quem hospeda tem um conector antigo, que não empresta: corpo a corpo, o jogo daqui luta sozinho.
    #[default]
    Unsaid,
    /// Outro jogo o move.
    Away,
    /// O jogo daqui o move, e a sala o segue.
    Here,
    /// A sala o soltou: é todo do jogo daqui.
    Back,
}

/// Quem manda no inimigo neste quadro.
#[derive(Debug, PartialEq)]
pub enum Lead {
    /// O outro jogo: ponha-o aqui.
    Host(Pose),
    /// O lugar é o do outro jogo, e o movimento é o daqui: ele acaba de levar um golpe. `now_free` = começou agora.
    React { pose: Pose, now_free: bool },
    /// O jogo daqui. `now_free` = acabou de passar a ser dele; `now_fights` = acabou de ir para cima da pessoa daqui.
    Here { now_free: bool, now_fights: bool },
}

/// Volta aos poucos ao lugar que a sala diz, depois que o jogo daqui moveu o corpo.
#[derive(Clone, Copy, Debug, Default)]
pub struct Back(Option<(Instant, [f32; 3])>);

impl Back {
    /// O jogo daqui o deixou em `at`; o lugar certo é `to`. Longe demais, ele vai direto.
    pub fn from(&mut self, at: [f32; 3], to: [f32; 3], now: Instant) {
        let gap = std::array::from_fn(|i| at[i] - to[i]);
        self.0 = (apart(gap, [0.0; 3]) <= ASTRAY_M).then_some((now, gap));
    }

    /// Onde pô-lo agora, para ele chegar a `to`.
    pub fn toward(&self, to: [f32; 3], now: Instant) -> [f32; 3] {
        self.0.map_or(to, |(since, gap)| {
            let rest = (-(now - since).as_secs_f32() / RETURN_S).exp();
            std::array::from_fn(|i| to[i] + gap[i] * rest)
        })
    }
}

#[derive(Default)]
pub struct Twin {
    pose: Pose,
    heard: Option<Instant>,
    life: Option<i32>,
    hurt: Option<Instant>,
    led: Led,
    /// O jogo daqui está com ele.
    free: bool,
    /// O jogo daqui só o mexe no lugar, enquanto o empréstimo não chega.
    loose: bool,
    /// Está em cima da pessoa daqui.
    fights: bool,
    /// A volta ao lugar de lá.
    back: Back,
    /// Desde quando está emprestado ao jogo daqui, e desde quando dá o golpe de agora.
    ours: Option<Instant>,
    blow: Option<Instant>,
    /// Quando acabou o último.
    quiet: Option<Instant>,
    /// A pessoa daqui está de pé e ao alcance: só então ele fica até o fim do golpe.
    at_hand: bool,
    /// Quando foi levado de uma vez pela última vez.
    carried: Option<Instant>,
    /// Desde quando não chega ao lugar, e a última vez que se olhou.
    stuck: Option<(Instant, Instant)>,
}

impl Twin {
    /// Longe do lugar de lá, como quem acaba de nascer noutro ponto? Então o jogo tem de levá-lo de uma vez, como leva uma pessoa: mover só o
    /// corpo, quadro a quadro, pode não bastar. O mesmo para quem está perto e não chega. `at` é onde ele está; `to`, onde devia. De tempos em
    /// tempos, enquanto ele não chega.
    pub fn strays(&mut self, at: [f32; 3], to: [f32; 3], now: Instant) -> bool {
        let gap = apart(at, to);
        if gap <= STUCK_M {
            (self.carried, self.stuck) = (None, None);
            return false;
        }
        let old = self.stuck.filter(|(_, last)| now - *last < ASKED);
        let since = old.map_or(now, |(since, _)| since);
        self.stuck = Some((since, now));
        if gap <= ASTRAY_M && now - since < STUCK {
            return false;
        }
        let due = self.carried.is_none_or(|t| now - t >= CARRY);
        if due {
            self.carried = Some(now);
        }
        due
    }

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

    /// De quem ele é, a cada notícia da sala.
    pub fn lead(&mut self, led: Led) {
        self.led = led;
        if led != Led::Here {
            (self.ours, self.blow, self.quiet) = (None, None, None);
        }
        if led == Led::Back {
            self.heard = None;
        }
    }

    /// A luta é da pessoa daqui: a sala pede o inimigo emprestado, e o devolve quando isto deixa de valer.
    pub fn fights(&self, now: Instant) -> bool {
        let staggers = self.hurt.is_some_and(|at| now - at < STAGGER);
        let within = |since: Option<Instant>, most| since.is_some_and(|at| now - at < most);
        let stays = self.at_hand && self.ours.is_some();
        let ago = |at: Option<Instant>| at.map(|at| (now - at).as_millis() as i64);
        let waits = !between_blows(ago(self.blow), ago(self.quiet));
        let stays = stays && (within(self.ours, TURN) || waits);
        self.life.is_some_and(|l| l > 0) && (self.fights || staggers || stays)
    }

    /// O jogo daqui diz se ele está no meio de um golpe. A cada quadro em que o move.
    pub fn strikes(&mut self, on: bool, now: Instant) {
        if on {
            (self.blow, self.quiet) = (self.blow.or(Some(now)), None);
        } else if self.blow.take().is_some() {
            self.quiet = Some(now);
        }
    }

    /// Neste quadro ele está preso a um amigo, e é o golpe que o move. Depois ele volta ao lugar de lá sem salto, e a vida que mudou não foi um
    /// golpe da pessoa daqui.
    pub fn taken(&mut self, life: i32) {
        (self.life, self.free, self.loose) = (Some(life), true, false);
    }

    /// O jogo daqui o pôs numa reação sem ele perder vida, como quando a pessoa apara um golpe: a luta é dela.
    pub fn staggers(&mut self, now: Instant) {
        self.hurt = Some(now);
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
        self.at_hand = me.is_some_and(|me| apart(at, me) <= ASTRAY_M);
        if self.led == Led::Here {
            self.ours.get_or_insert(now);
        }
        let duel = me.is_some_and(|me| self.duels(at, me, friends));
        let follows = self.follows(life, now);
        match self.led {
            Led::Unsaid | Led::Back if follows && !duel => return Lead::Host(self.spot(at, now)),
            Led::Away if life > 0 && self.is_shared(now) => {
                let pose = self.spot(at, now);
                if follows {
                    self.loose = false;
                    return Lead::Host(pose);
                }
                let now_free = !std::mem::replace(&mut self.loose, true);
                return Lead::React { pose, now_free };
            }
            _ => self.loose = false,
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
        let limit = match (self.fights, self.led) {
            (true, _) => LEAVE_M,
            (_, Led::Away | Led::Here) => ASK_M,
            _ => FIGHT_M,
        };
        // Com o jogo daqui, a pose da sala é só o eco dele: vale o lugar de agora, e um amigo só um pouco mais perto não o toma.
        let leads = self.led == Led::Here;
        let (there, margin) = if leads {
            (at, SWITCH_M)
        } else {
            (self.pose.at, 0.0)
        };
        let from = if self.fights { at } else { self.pose.at };
        let near = apart(from, me);
        let other = friends.iter().any(|f| apart(there, *f) + margin < near);
        self.fights = near <= limit && !other && apart(at, there) <= ASTRAY_M;
        self.fights
    }

    /// O lugar do outro jogo, sem um salto depois da luta.
    fn spot(&mut self, at: [f32; 3], now: Instant) -> Pose {
        if self.free {
            self.back.from(at, self.pose.at, now);
            self.free = false;
        }
        let mut to = self.pose;
        to.at = self.back.toward(to.at, now);
        to
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Sessão de 01/01/2027: no jogo do amigo ele desceu o morro; no de quem hospeda, ficou em cima.
    #[test]
    fn who_is_held_on_top_of_a_hill_is_carried_down() {
        let t = Instant::now();
        let at = |ms| t + Duration::from_millis(ms);
        let (top, bottom) = ([0.0, 3.7, 0.0], [1.0, 0.0, 1.0]);
        let mut foe = Twin::default();
        let carried: Vec<_> = (0..1200)
            .step_by(20)
            .filter(|ms| foe.strays(top, bottom, at(*ms)))
            .collect();
        assert_eq!(carried, [500, 1000], "e de novo, se não bastou");
        // Chegou: nada mais a fazer, e um passo de atraso não conta.
        assert!(
            (1200..4000)
                .step_by(20)
                .all(|ms| !foe.strays([1.2, 0.0, 1.0], bottom, at(ms)))
        );
        // Depois de uma luta aqui, ele volta aos poucos: a conta recomeça.
        assert!(!foe.strays(top, bottom, at(4000)));
        assert!(!foe.strays(top, bottom, at(6000)));
    }

    #[test]
    fn a_distracted_foe_notices_only_a_friend_beside_it() {
        assert!(notices([0.0; 3], [4.0, 0.0, 4.0]));
        assert!(!notices([0.0; 3], [5.0, 0.0, 5.0]));
    }

    #[test]
    fn a_foe_goes_after_whoever_is_closest() {
        let (at, me) = ([0.0; 3], Some([5.0, 0.0, 0.0]));
        let friends = [(7, [2.0, 0.0, 0.0]), (8, [0.0, 0.0, 40.0])];
        assert_eq!(prey(at, me, &friends, None, false), Some(7));
        let near = Some([2.5, 0.0, 0.0]);
        assert_eq!(
            prey(at, near, &friends, None, false),
            None,
            "sem hesitar entre os dois"
        );
        assert_eq!(prey(at, near, &friends, Some(7), false), Some(7));
        assert_eq!(
            prey(at, Some([0.2, 0.0, 0.0]), &friends, Some(7), false),
            None
        );
        assert_eq!(
            prey(at, None, &friends, None, false),
            Some(7),
            "quem caiu não conta"
        );
        assert_eq!(
            prey(at, None, &friends[1..], None, false),
            None,
            "longe demais"
        );
    }

    /// O caminho de dois aldeões, gravado no jogo: do pé do telhado, onde o amigo está, até a escada, que fica do lado de quem joga aqui.
    #[test]
    fn a_foe_on_its_way_up_to_a_friend_does_not_leave_halfway() {
        let (me, friend) = ([22.0, 1.3, 0.5], [(7, [9.53, 3.31, -19.62])]);
        let way = [
            [10.0, 0.1, -19.8],
            [15.4, 0.2, -15.6],
            [16.7, 0.1, -9.4],
            [21.4, 0.1, -10.4],
        ];
        for at in way {
            assert_eq!(
                prey(at, Some(me), &friend, Some(7), true),
                Some(7),
                "{at:?}"
            );
        }
        assert_eq!(
            prey(way[2], Some(me), &friend, Some(7), false),
            None,
            "ainda não viu ninguém"
        );
        let beside = Some([17.5, 0.0, -8.0]);
        assert_eq!(
            prey(way[2], beside, &friend, Some(7), true),
            None,
            "alguém apareceu ao lado dele"
        );
    }

    #[test]
    fn a_foe_after_the_player_does_not_leave_for_a_friend_a_little_closer() {
        let at = [0.0; 3];
        let to = |x: f32| [(7, [x, 0.0, 0.0])];
        assert_eq!(prey(at, Some([0.0, 0.0, 10.0]), &to(7.0), None, true), None);
        assert_eq!(
            prey(at, Some([0.0, 0.0, 10.0]), &to(4.0), None, true),
            Some(7)
        );
        assert_eq!(
            prey(at, Some([0.0, 0.0, 40.0]), &to(25.0), None, true),
            Some(7),
            "o outro já está longe demais"
        );
        assert_eq!(
            prey(at, None, &to(25.0), None, true),
            Some(7),
            "quem joga aqui caiu"
        );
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
    fn a_foe_born_far_from_where_the_room_has_it_is_carried_there_at_once() {
        let start = Instant::now();
        let ms = |ms| start + Duration::from_millis(ms);
        let (nest, there) = ([-174.0, 7.5, 81.0], [-198.0, 8.9, 88.0]);
        let mut foe = Twin::default();
        foe.lead(Led::Away);
        foe.guide(
            Pose {
                at: there,
                ..Pose::default()
            },
            start,
        );
        let Lead::Host(pose) = foe.step(nest, 100, None, &[], start) else {
            panic!("quem o move é o outro jogo, desde o primeiro quadro");
        };
        assert_eq!(pose.at, there, "sem deslizar pelo mapa");
        assert!(foe.strays(nest, pose.at, start));
        assert!(!foe.strays(nest, pose.at, ms(100)), "um pedido por vez");
        assert!(foe.strays(nest, pose.at, ms(600)), "não chegou: de novo");
        assert!(!foe.strays(there, pose.at, ms(700)));
        assert!(foe.strays(nest, pose.at, ms(710)), "outro afastamento");
    }

    #[test]
    fn a_foe_that_held_a_friend_goes_back_without_a_jump() {
        let start = Instant::now();
        let mut foe = Twin::default();
        foe.guide(Pose::default(), start);
        foe.lead(Led::Away);
        foe.taken(100);
        foe.taken(40);
        let lead = foe.step([1.0, 0.0, 0.0], 40, None, &[], start);
        let Lead::Host(pose) = lead else {
            panic!("a vida que mudou presa não é um golpe daqui: {lead:?}");
        };
        assert_eq!(pose.at, [1.0, 0.0, 0.0]);
        foe.staggers(start);
        let lead = foe.step([1.0, 0.0, 0.0], 40, None, &[], start);
        assert!(matches!(lead, Lead::React { .. }) && foe.fights(start));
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
    fn with_a_loan_the_place_is_always_of_one_game() {
        let start = Instant::now();
        let ms = |n| start + Duration::from_millis(n);
        let mut foe = Twin::default();
        let me = Some([1.0, 0.0, 0.0]);
        foe.lead(Led::Away);
        foe.guide(Pose::default(), start);
        // Colado na pessoa: pede, e enquanto não vem segue o de lá.
        let near = foe.step([0.5, 0.0, 0.0], 900, me, &[], start);
        assert!(matches!(near, Lead::Host(p) if p.at == [0.0; 3]));
        assert!(foe.fights(start));
        // Veio: é do jogo daqui.
        foe.lead(Led::Here);
        foe.guide(Pose::default(), ms(100));
        let here = foe.step([0.5, 0.0, 0.0], 900, me, &[], ms(100));
        assert!(matches!(here, Lead::Here { now_free: true, .. }));
        // Tomaram de volta, ou venceu: na mesma hora ele segue o de lá, sem salto.
        foe.lead(Led::Away);
        foe.guide(Pose::default(), ms(200));
        let back = foe.step([2.0, 0.0, 0.0], 900, None, &[], ms(200));
        assert!(matches!(back, Lead::Host(p) if p.at == [2.0, 0.0, 0.0]));
        assert!(!foe.fights(ms(200)));
        // A sala o soltou: volta a ser do jogo, uma vez.
        foe.lead(Led::Back);
        let free = foe.step([0.0; 3], 900, me, &[], ms(210));
        assert!(matches!(free, Lead::Here { now_free: true, .. }));
        assert!(!foe.is_shared(ms(210)));
    }

    #[test]
    fn a_shot_from_afar_asks_for_the_foe_until_it_stops_staggering() {
        let start = Instant::now();
        let ms = |n| start + Duration::from_millis(n);
        let mut foe = Twin::default();
        foe.lead(Led::Away);
        foe.guide(Pose::default(), start);
        let far = Some([20.0, 0.0, 0.0]);
        let step = |foe: &mut Twin, life, at| foe.step([0.0; 3], life, far, &[], at);
        assert!(matches!(step(&mut foe, 900, start), Lead::Host(_)));
        assert!(!foe.fights(start));
        // O golpe aparece na hora, sem sair do lugar de lá.
        let hit = step(&mut foe, 700, ms(20));
        assert!(matches!(hit, Lead::React { now_free: true, .. }));
        let hit = step(&mut foe, 700, ms(40));
        assert!(matches!(
            hit,
            Lead::React {
                now_free: false,
                ..
            }
        ));
        assert!(foe.fights(ms(40)));
        // Emprestado: cambaleia até o fim, e o chute vale. Depois, volta.
        foe.lead(Led::Here);
        foe.guide(Pose::default(), ms(2_000));
        assert!(matches!(step(&mut foe, 700, ms(2_000)), Lead::Here { .. }));
        assert!(foe.fights(ms(2_000)) && !foe.fights(ms(4_100)));
        // Recusado: a reação é curta, e ele volta a seguir.
        foe.lead(Led::Away);
        foe.guide(Pose::default(), ms(2_100));
        assert!(matches!(step(&mut foe, 700, ms(2_100)), Lead::Host(_)));
    }

    #[test]
    fn a_borrowed_foe_goes_back_between_blows_and_not_right_away() {
        let start = Instant::now();
        let ms = |n| start + Duration::from_millis(n);
        let mut foe = Twin::default();
        let (me, friend) = ([3.0, 0.0, 0.0], [[0.5, 0.0, 0.0]]);
        let step = |foe: &mut Twin, me, now| {
            foe.lead(Led::Here);
            foe.guide(Pose::default(), now);
            foe.step([0.0; 3], 900, me, &friend, now)
        };
        // O amigo está bem mais perto, e mesmo assim ele fica o tempo mínimo.
        step(&mut foe, Some(me), start);
        assert!(foe.fights(ms(1_900)));
        // Passado esse tempo, o golpe em curso acaba aqui.
        foe.strikes(true, ms(1_800));
        step(&mut foe, Some(me), ms(2_100));
        assert!(foe.fights(ms(2_100)));
        foe.strikes(false, ms(2_200));
        assert!(!foe.fights(ms(2_400)));
        // Quem caiu ou se afastou o devolve na hora.
        foe.strikes(true, ms(2_300));
        step(&mut foe, None, ms(2_300));
        assert!(!foe.fights(ms(2_300)));
        step(&mut foe, Some([20.0, 0.0, 0.0]), ms(2_400));
        assert!(!foe.fights(ms(2_400)));
    }

    #[test]
    fn a_friend_only_takes_the_foe_when_clearly_closer() {
        let mut foe = Twin {
            fights: true,
            led: Led::Here,
            ..Twin::default()
        };
        let me = [2.0, 0.0, 0.0];
        assert!(foe.duels([0.0; 3], me, &[[1.0, 0.0, 0.0]]));
        assert!(!foe.duels([0.0; 3], me, &[[0.4, 0.0, 0.0]]));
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
