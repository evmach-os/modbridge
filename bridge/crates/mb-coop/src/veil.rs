//! O convidado só vê os inimigos que existem no jogo de quem hospeda.
//!
//! Quem hospeda diz que lugares o jogo dele tem carregados e que inimigos há neles ([`mb_shim::v1::CoopConfirmed`]). O que sobra aqui fica
//! escondido ([`crate::Engine::veil`]): não se vê, não se ouve, não pensa e não luta, mas continua existindo, e volta igual.
//!
//! Ninguém some na frente de quem joga: quem já apareceu só se esconde longe e fora da vista. E quem nasce depois que o lugar já estava
//! aberto, por um gatilho que a pessoa daqui pisou, não sobra: pede-se a quem hospeda que o faça nascer lá também ([`Step::Ask`]).

use std::collections::{HashMap, HashSet};

use mb_shim::v1::CoopConfirmed;

/// A notícia de quem hospeda vale por este tempo. Vem uma por segundo.
const FRESH_MS: i64 = 3_000;
/// Depois de uma queda, esconder de novo só com notícia sem falha por este tempo.
const FIRM_MS: i64 = 5_000;
/// Quem nasce num lugar que quem hospeda ainda não confirmou espera escondido até aqui.
pub const PATIENCE_MS: i64 = 5_000;
/// Nascido depois disto da abertura do lugar: foi um gatilho, e não o mapa.
const LATE_MS: i64 = 5_000;
/// Pedir de novo a quem hospeda, enquanto ele não responde, e quantas vezes.
const ASK_MS: i64 = 2_000;
const ASKS: u32 = 10;
/// Depois dessas vezes, de quanto em quanto tempo: quem hospeda pode estar morto, e voltar bem mais tarde.
const LATER_MS: i64 = 10_000;
/// Quem a pessoa daqui feriu há menos que isto não some.
const HURT_MS: i64 = 10_000;
/// Quem já apareceu só some a esta distância, e fora da vista.
const FAR_M: f32 = 25.0;

/// Um inimigo do jogo daqui, na leitura de agora.
#[derive(Clone, Debug, PartialEq)]
pub struct Local {
    pub id: u32,
    /// O lugar a que ele pertence, no nome que o jogo usa em [`crate::Engine::places`].
    pub place: String,
    pub far_m: f32,
    pub health: i32,
    pub alert: bool,
    /// Já é de quem hospeda: ligado, ou uma cópia.
    pub shared: bool,
    /// Ainda não entrou no mundo ([`crate::wake`]): ninguém o vê, e não há o que esconder nem pedir.
    pub waits: bool,
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Step {
    Hide(u32),
    Show(u32),
    /// Quem hospeda deve fazer este nascer lá também.
    Ask(u32),
    /// Um que se pediria caiu aqui antes de ser de quem hospeda: lá também cai.
    Fell(u32),
}

/// Uma chave do jogo (desenhar, colidir, pensar) em quem está escondido, e o que ela vale quando ele volta.
#[derive(Clone, Copy, Debug, Default)]
pub struct Kept(Option<bool>);

impl Kept {
    /// `now` = como ela está; `hidden` = o valor de quem está escondido. Verdadeiro = é preciso trocá-la. O que o jogo põe enquanto ele está
    /// escondido é o que vale na volta: quem é escondido ainda nascendo tem as chaves desligadas, e o jogo só as liga depois.
    pub fn hide(&mut self, now: bool, hidden: bool) -> bool {
        if self.0.is_none() || now != hidden {
            self.0 = Some(now);
        }
        now != hidden
    }

    /// Como ela fica quando ele volta; `None` = nunca foi lida.
    pub fn back(self) -> Option<bool> {
        self.0
    }
}

struct Foe {
    born: i64,
    hidden: bool,
    /// Nasceu de um gatilho, com o lugar já aberto.
    late: bool,
    asked: Option<i64>,
    asks: u32,
    health: i32,
    hurt: Option<i64>,
    /// Estava à espera na leitura de antes.
    waited: bool,
}

#[derive(Default)]
pub struct Veil {
    places: HashSet<String>,
    /// Lugares que quem hospeda ainda carrega, e desde quando ele o diz.
    coming: HashMap<String, i64>,
    known: HashSet<u32>,
    /// Quem hospeda já os derrotou, ou não os tem: não nascem lá.
    refused: HashSet<u32>,
    /// Quem hospeda está morto, assistindo: quem joga aqui leva a fase, e o que nasce aqui vale.
    leads: bool,
    heard: Option<i64>,
    /// Desde quando a notícia chega sem falha, e se já houve uma falha.
    since: i64,
    fell: bool,
    /// Os lugares carregados aqui, e desde quando.
    open: HashMap<String, i64>,
    foes: HashMap<u32, Foe>,
    /// Os que caíram aqui sem quem hospeda os ter: quando se disse, e quantas vezes. O corpo pode já ter sumido.
    fallen: HashMap<u32, (i64, u32)>,
    /// Já houve um passo desde que a notícia voltou: quem é novo acabou de nascer, e ninguém o viu ainda.
    watching: bool,
    /// Quem voltou a aparecer, e por quê: para o registro.
    notes: Vec<String>,
}

impl Veil {
    /// As linhas desde a última vez.
    pub fn notes(&mut self) -> Vec<String> {
        std::mem::take(&mut self.notes)
    }

    /// O que quem hospeda confirma. Devolve quem estava escondido e agora é de lá: volta antes de qualquer outra ordem.
    pub fn hear(&mut self, word: &CoopConfirmed, now: i64) -> Vec<u32> {
        if !word.enabled {
            return self.lose();
        }
        if !self.is_fresh(now) {
            self.since = now;
        }
        self.heard = Some(now);
        self.places = word.places.iter().cloned().collect();
        let coming = word.coming.iter();
        self.coming = coming
            .map(|p| (p.clone(), self.coming.get(p).copied().unwrap_or(now)))
            .collect();
        let ids = |all: &[String]| all.iter().filter_map(|id| crate::parse(id)).collect();
        self.known = ids(&word.entity_ids);
        self.refused = ids(&word.refused);
        self.leads = word.leads;
        let known = self.known.iter().copied().collect::<Vec<_>>();
        known.into_iter().filter(|id| self.show(*id)).collect()
    }

    /// Ele passa a ser de quem hospeda, ou acabou de sê-lo. Verdadeiro = estava escondido.
    pub fn show(&mut self, id: u32) -> bool {
        let foe = self.foes.get_mut(&id);
        foe.is_some_and(|f| std::mem::take(&mut f.hidden))
    }

    #[cfg(test)]
    fn open(&mut self, place: &str, now: i64) {
        self.open.insert(place.into(), now);
    }

    #[cfg(test)]
    pub fn hides(&self, id: u32) -> bool {
        self.foes.get(&id).is_some_and(|f| f.hidden)
    }

    /// Quem hospeda caiu, ou não diz mais nada: todos voltam na hora.
    fn lose(&mut self) -> Vec<u32> {
        self.fell |= self.heard.take().is_some();
        self.watching = false;
        let hidden = self.foes.iter_mut().filter(|(_, f)| f.hidden);
        let back: Vec<_> = hidden
            .map(|(id, f)| {
                f.hidden = false;
                *id
            })
            .collect();
        if !back.is_empty() {
            let n = back.len();
            (self.notes).push(format!("{n} de volta: sem notícia de quem hospeda"));
        }
        back
    }

    /// Fim da sala. Devolve quem estava escondido.
    pub fn clear(&mut self) -> Vec<u32> {
        let hidden = self.lose();
        *self = Self::default();
        hidden
    }

    fn is_fresh(&self, now: i64) -> bool {
        self.heard.is_some_and(|at| now - at < FRESH_MS)
    }

    /// Quem hospeda já disse algo, e a sala usa isto?
    pub fn is_on(&self) -> bool {
        self.heard.is_some()
    }

    /// Um passo. `places` = os lugares carregados aqui; `spares` = chefe, cena ou preso a alguém; `sees` = está na tela de quem joga.
    pub fn step(
        &mut self,
        all: &[Local],
        places: &[String],
        spares: impl Fn(u32) -> bool,
        sees: impl Fn(u32) -> bool,
        now: i64,
    ) -> Vec<Step> {
        if !self.is_fresh(now) {
            return self.lose().into_iter().map(Step::Show).collect();
        }
        // No primeiro passo, o que está aberto já estava, e quem está de pé a pessoa já pode ter visto.
        let first = !std::mem::replace(&mut self.watching, true);
        let since = if first { now - LATE_MS - 1 } else { now };
        let open = places.iter();
        self.open = open
            .map(|p| (p.clone(), self.open.get(p).copied().unwrap_or(since)))
            .collect();
        self.foes.retain(|id, _| all.iter().any(|l| l.id == *id));
        let firm = !self.fell || now - self.since >= FIRM_MS;
        let mut steps = Vec::new();
        for l in all {
            let opened = self.open.get(&l.place).copied();
            let new = !self.foes.contains_key(&l.id);
            let foe = self.foes.entry(l.id).or_insert_with(|| Foe {
                born: now,
                hidden: false,
                // Nascido com a rede caída: foi o jogo daqui que andou.
                late: if first {
                    self.fell
                } else {
                    opened.is_some_and(|at| now - at > LATE_MS)
                },
                asked: None,
                asks: 0,
                health: l.health,
                hurt: None,
                waited: false,
            });
            // Saiu da espera, ou caiu nela: foi alguém daqui, e não o mapa.
            foe.late |= foe.waited && (!l.waits || l.health <= 0);
            foe.waited = l.waits;
            // Com a rede caída cada jogo andou sozinho: o que caiu nesse tempo não se conta depois.
            let fell = !first && foe.health > 0 && l.health <= 0;
            if l.health < foe.health && !l.shared {
                foe.hurt = Some(now);
            }
            foe.health = l.health;
            let theirs = l.shared || self.known.contains(&l.id);
            // O que já foi dele, ou nasceu com ele morto, é da sala: se faltar lá, pede-se, em vez de sumir.
            foe.late |= theirs || self.leads;
            let refused = self.refused.contains(&l.id);
            let confirmed = self.places.contains(&l.place);
            if fell && !l.shared && foe.late {
                self.fallen.insert(l.id, (now - ASK_MS, 0));
            } else if l.health > 0 {
                self.fallen.remove(&l.id);
            }
            let spared = !theirs && l.health > 0 && !l.waits && spares(l.id);
            let extra = !theirs && l.health > 0 && !l.waits && !spared;
            if extra && foe.late {
                // Recusado, pede-se de longe em longe: um save carregado lá pode trazê-lo de volta, e a recusa não vale para sempre.
                let soon = foe.asks < ASKS && !refused;
                let every = if soon { ASK_MS } else { LATER_MS };
                let due = foe.asked.is_none_or(|at| now - at >= every);
                if due {
                    foe.asked = Some(now);
                    foe.asks += 1;
                    steps.push(Step::Ask(l.id));
                }
            }
            // Sem resposta, quem nasceu de um gatilho fica: some só o que quem hospeda disse não ter.
            let unwanted = extra
                && firm
                && !self.leads
                && if foe.late {
                    refused
                } else {
                    let from = self.coming.get(&l.place).copied().unwrap_or(foe.born);
                    confirmed || now - from.max(foe.born) < PATIENCE_MS
                };
            let calm = foe.hurt.is_none_or(|at| now - at >= HURT_MS) && !l.alert;
            // Só o que quem hospeda confirmou não ter some depois de ter aparecido.
            let may =
                new && !first || (confirmed || refused) && calm && l.far_m >= FAR_M && !sees(l.id);
            if unwanted && !foe.hidden && may {
                foe.hidden = true;
                steps.push(Step::Hide(l.id));
            } else if !unwanted && (foe.hidden || new) {
                if foe.hidden {
                    let why = if theirs {
                        "é de quem hospeda"
                    } else if l.health <= 0 {
                        "morreu"
                    } else if l.waits {
                        "voltou a esperar"
                    } else if spared {
                        "chefe, em cena ou preso a alguém"
                    } else if !firm {
                        "a rede acabou de voltar"
                    } else if self.leads {
                        "quem hospeda está morto"
                    } else if foe.late {
                        "nasceu de um gatilho daqui"
                    } else {
                        "quem hospeda não confirmou o lugar a tempo"
                    };
                    let (id, place) = (l.id, &l.place);
                    (self.notes).push(format!("de volta {id:#010x}, do lugar {place}: {why}"));
                }
                // Também na primeira vez: ele pode ter ficado escondido de quando saiu da leitura.
                foe.hidden = false;
                steps.push(Step::Show(l.id));
            }
        }
        // Vale até quem hospeda dizer que ele também caiu lá, ou por algumas vezes.
        let refused = &self.refused;
        self.fallen.retain(|id, (at, asks)| {
            if now - *at >= ASK_MS {
                (*at, *asks) = (now, *asks + 1);
                steps.push(Step::Fell(*id));
            }
            *asks < ASKS && !refused.contains(id)
        });
        steps
    }
}

#[cfg(test)]
mod tests {
    use mb_shim::v1::command_result::Payload;
    use mb_shim::v1::coop_request::Action;
    use mb_shim::v1::{
        Command, CoopLife, CoopPuppetBind, CoopRequest, CoopShare, CoopStream, CoopSummon,
    };

    use super::*;

    const HERE: &str = "40510";

    #[test]
    fn who_is_hidden_while_being_born_comes_back_whole() {
        let mut draws = Kept::default();
        assert_eq!(draws.back(), None);
        assert!(!draws.hide(false, false), "ainda nascendo, já desligada");
        assert_eq!(draws.back(), Some(false));
        assert!(draws.hide(true, false), "o jogo a liga: desliga-se de novo");
        assert!(!draws.hide(false, false));
        assert_eq!(draws.back(), Some(true), "e na volta ela fica ligada");
        // Quem já estava de pé, e a chave que o jogo mantém desligada.
        let (mut stood, mut off) = (Kept::default(), Kept::default());
        assert!(stood.hide(true, false) && !stood.hide(false, false));
        assert!(!off.hide(false, false) && !off.hide(false, false));
        assert_eq!((stood.back(), off.back()), (Some(true), Some(false)));
    }

    struct Scene {
        veil: Veil,
        now: i64,
        all: Vec<Local>,
        word: Option<CoopConfirmed>,
        told: i64,
        seen: HashSet<u32>,
        spared: HashSet<u32>,
        log: Vec<(i64, Step)>,
    }

    fn local(id: u32) -> Local {
        Local {
            id,
            place: HERE.into(),
            far_m: 10.0,
            health: 100,
            alert: false,
            shared: false,
            waits: false,
        }
    }

    fn word(places: &[&str], ids: &[u32]) -> CoopConfirmed {
        CoopConfirmed {
            enabled: true,
            places: places.iter().map(|p| (*p).into()).collect(),
            entity_ids: ids.iter().map(|id| crate::entity_id(*id)).collect(),
            ..CoopConfirmed::default()
        }
    }

    impl Scene {
        fn new(word: Option<CoopConfirmed>, all: Vec<Local>) -> Self {
            let mut veil = Veil::default();
            if let Some(word) = &word {
                // A sala já vinha de antes: o lugar carrega agora, com todos dentro.
                veil.hear(word, 0);
                veil.step(&[], &[], |_| false, |_| false, 0);
            }
            Self {
                veil,
                now: 0,
                all,
                word,
                told: i64::MIN / 2,
                seen: HashSet::new(),
                spared: HashSet::new(),
                log: Vec::new(),
            }
        }

        fn say(&mut self, word: CoopConfirmed) {
            self.word = Some(word);
            self.told = i64::MIN / 2;
        }

        fn run(&mut self, ms: i64) {
            let end = self.now + ms;
            while self.now < end {
                self.now += 20;
                if let Some(word) = &self.word
                    && self.now - self.told >= 1_000
                {
                    self.told = self.now;
                    let shown = self.veil.hear(word, self.now);
                    let shown = shown.into_iter().map(Step::Show);
                    self.log.extend(shown.map(|s| (self.now, s)));
                }
                let (seen, spared) = (&self.seen, &self.spared);
                let steps = self.veil.step(
                    &self.all,
                    &[HERE.into()],
                    |id| spared.contains(&id),
                    |id| seen.contains(&id),
                    self.now,
                );
                self.log.extend(steps.into_iter().map(|s| (self.now, s)));
            }
        }

        fn hidden(&self) -> Vec<u32> {
            let all = self.all.iter().map(|l| l.id);
            all.filter(|id| self.veil.hides(*id)).collect()
        }

        fn asks(&self) -> usize {
            let ask = |s: &&(i64, Step)| matches!(s.1, Step::Ask(_));
            self.log.iter().filter(ask).count()
        }
    }

    #[test]
    fn the_extra_one_is_never_seen_and_returns_when_the_host_has_it() {
        let mut s = Scene::new(Some(word(&[HERE], &[1])), vec![local(1), local(2)]);
        s.run(20);
        assert_eq!(s.hidden(), [2], "já no primeiro quadro");
        s.run(20_000);
        assert_eq!(s.hidden(), [2]);
        s.say(word(&[HERE], &[1, 2]));
        s.run(20);
        assert!(s.hidden().is_empty(), "aparece assim que ele o anuncia");
        assert_eq!(s.asks(), 0, "o do mapa não se pede");
    }

    #[test]
    fn an_old_host_hides_nobody() {
        let mut s = Scene::new(None, vec![local(1), local(2)]);
        s.run(20_000);
        assert!(s.log.is_empty());
    }

    #[test]
    fn a_place_the_host_is_still_loading_keeps_them_waiting_and_not_for_long() {
        let coming = CoopConfirmed {
            coming: vec![HERE.into()],
            ..word(&[], &[])
        };
        // Quem hospeda chega a tempo: um aparece uma vez, e o outro nunca se viu.
        let mut s = Scene::new(Some(coming.clone()), vec![local(1), local(2)]);
        s.run(2_000);
        assert_eq!(s.hidden(), [1, 2]);
        s.say(word(&[HERE], &[1]));
        s.run(10_000);
        assert_eq!(s.hidden(), [2]);
        assert!(!s.log.iter().any(|(_, s)| *s == Step::Show(2)));
        // Quem hospeda não chega: aparecem, e não somem mais na frente da pessoa.
        for word in [coming, word(&[], &[])] {
            let mut s = Scene::new(Some(word), vec![local(1)]);
            s.run(PATIENCE_MS - 100);
            assert_eq!(s.hidden(), [1]);
            s.run(300);
            assert!(s.hidden().is_empty());
            s.say(self::word(&[HERE], &[]));
            s.run(10_000);
            assert!(s.hidden().is_empty());
        }
    }

    #[test]
    fn nobody_vanishes_in_front_of_the_person() {
        let mut s = Scene::new(None, vec![local(1)]);
        s.veil.fell = false;
        s.word = Some(word(&["outro"], &[]));
        s.run(PATIENCE_MS + 100);
        s.say(word(&[HERE], &[]));
        s.run(1_000);
        assert!(s.hidden().is_empty(), "perto");
        s.all[0].far_m = 40.0;
        s.seen.insert(1);
        s.run(1_000);
        assert!(s.hidden().is_empty(), "longe, mas na tela");
        s.seen.clear();
        s.all[0].alert = true;
        s.run(1_000);
        assert!(s.hidden().is_empty(), "persegue alguém");
        s.all[0].alert = false;
        s.all[0].health = 50;
        s.run(HURT_MS - 100);
        assert!(s.hidden().is_empty(), "ferido há pouco");
        s.run(300);
        assert_eq!(s.hidden(), [1]);
    }

    #[test]
    fn who_enters_a_room_in_the_middle_of_a_fight_sees_nobody_vanish() {
        let mut s = Scene::new(None, vec![local(1), local(2)]);
        s.all[1].far_m = 60.0;
        s.run(1_000);
        s.word = Some(word(&[HERE], &[]));
        s.run(10_000);
        assert_eq!(s.hidden(), [2], "só o que está longe e fora da vista");
        assert_eq!(s.asks(), 0, "já estavam no mapa");
        // O mesmo com quem nasceu enquanto a rede estava caída.
        let word = s.word.take();
        s.run(FRESH_MS + 100);
        s.all.push(local(3));
        s.run(1_000);
        s.word = word;
        s.run(FIRM_MS + 5_000);
        assert_eq!(s.hidden(), [2]);
    }

    #[test]
    fn with_the_host_dead_the_game_here_goes_on_and_the_waves_are_kept_for_the_return() {
        let mut s = Scene::new(Some(word(&[HERE], &[1])), vec![local(1), local(2)]);
        s.run(3_000);
        assert_eq!(s.hidden(), [2]);
        // Ele morre: o jogo dele para, e a lista fica velha ou vazia. Aqui ninguém fica escondido, nem as ondas que nascem.
        let dead = CoopConfirmed {
            leads: true,
            ..word(&[HERE], &[])
        };
        s.say(dead);
        s.run(20);
        assert!(s.hidden().is_empty());
        for wave in 0..5 {
            s.all.extend((0..4).map(|i| local(10 + wave * 4 + i)));
            s.run(12_000);
            assert!(s.hidden().is_empty(), "a onda {wave} está toda à vista");
        }
        // Os da primeira onda morrem; o resto está longe e fora da vista quando ele volta.
        s.all.retain(|l| l.id >= 14);
        for l in &mut s.all {
            l.far_m = 60.0;
        }
        let asked = s.asks();
        s.say(word(&[HERE], &[]));
        s.run(LATER_MS + 100);
        assert!(s.hidden().is_empty(), "nada some só porque ele voltou");
        assert!(s.asks() >= asked + s.all.len(), "e todos são pedidos a ele");
        s.say(word(&[HERE], &(14..30).collect::<Vec<_>>()));
        let asked = s.asks();
        s.run(20_000);
        assert_eq!((s.hidden().len(), s.asks()), (0, asked));
    }

    #[test]
    fn what_was_the_hosts_and_went_missing_there_is_asked_for_and_does_not_vanish() {
        let mut s = Scene::new(Some(word(&[HERE], &[1])), vec![local(1)]);
        s.run(2_000);
        s.all[0].far_m = 60.0;
        s.say(word(&[HERE], &[]));
        s.run(5_000);
        assert!(s.hidden().is_empty());
        assert!(s.asks() > 0);
    }

    #[test]
    fn a_boss_a_scene_and_a_grab_are_spared_and_so_is_who_is_shared() {
        let mut s = Scene::new(Some(word(&[HERE], &[])), vec![local(1), local(2)]);
        s.spared.insert(1);
        s.all[1].shared = true;
        s.run(5_000);
        assert!(s.hidden().is_empty());
    }

    #[test]
    fn who_a_trigger_brings_is_asked_for_and_stays_until_the_host_answers() {
        let mut s = Scene::new(Some(word(&[HERE], &[])), Vec::new());
        s.run(LATE_MS + 1_000);
        s.all = vec![local(1), local(2)];
        s.run(1_000);
        assert!(s.hidden().is_empty(), "a emboscada não some");
        assert_eq!(s.asks(), 2);
        s.say(CoopConfirmed {
            refused: vec![crate::entity_id(2)],
            ..word(&[HERE], &[1])
        });
        s.run(10_000);
        assert_eq!(s.asks(), 3, "recusado: só de dez em dez segundos");
        assert!(s.hidden().is_empty(), "e o recusado não some na frente");
        s.all[1].far_m = 40.0;
        s.run(100);
        assert_eq!(s.hidden(), [2]);
        // Sem resposta nenhuma, pede algumas vezes e ele fica.
        s.all.push(local(3));
        s.run(60_000);
        let refused = 3 + 6;
        assert_eq!(s.asks(), refused + ASKS as usize + 4, "mais devagar no fim");
        assert_eq!(s.hidden(), [2]);
    }

    #[test]
    fn a_fall_brings_everybody_back_and_hiding_again_waits() {
        let mut s = Scene::new(Some(word(&[HERE], &[])), (1..=30).map(local).collect());
        s.run(3_000);
        assert_eq!(s.hidden().len(), 30);
        let word = s.word.take();
        s.run(FRESH_MS + 100);
        assert!(s.hidden().is_empty());
        s.word = word;
        for l in &mut s.all {
            l.far_m = 60.0;
        }
        s.run(FIRM_MS - 1_000);
        assert!(s.hidden().is_empty(), "a notícia ainda não é firme");
        // Um engasgo recomeça a conta.
        let word = s.word.take();
        s.run(FRESH_MS + 100);
        s.word = word;
        s.run(FIRM_MS - 1_000);
        assert!(s.hidden().is_empty());
        s.run(2_000);
        assert_eq!(s.hidden().len(), 30);
        assert_eq!(s.veil.clear().len(), 30, "o fim da sala devolve todos");
        assert!(!s.veil.is_on());
    }

    #[test]
    fn the_hosts_goodbye_brings_them_back_at_once() {
        let mut s = Scene::new(Some(word(&[HERE], &[])), vec![local(1)]);
        s.run(100);
        s.say(CoopConfirmed::default());
        s.run(20);
        assert!(s.hidden().is_empty());
    }

    #[test]
    fn who_comes_back_to_the_reading_is_put_right() {
        let mut s = Scene::new(Some(word(&[HERE], &[])), vec![local(1)]);
        s.run(100);
        let all = std::mem::take(&mut s.all);
        s.run(100);
        s.all = all;
        s.say(word(&[HERE], &[1]));
        s.run(20);
        assert_eq!(s.log.last().map(|l| l.1), Some(Step::Show(1)));
    }

    /// Um jogo com uma pessoa (1) e inimigos (de 50 em diante).
    #[derive(Default)]
    struct Town {
        foes: HashMap<u32, i32>,
        hidden: HashSet<u32>,
        dead: HashSet<u32>,
        off: HashSet<u32>,
        births: HashMap<u32, crate::Nest>,
        /// À espera: criados, e ainda fora do mundo.
        waiting: HashSet<u32>,
        /// Quem se mandou sair, uma vez por pedido.
        roused: Vec<u32>,
        /// O jogo ainda não o deixa sair.
        stuck: bool,
        /// Como cada um nasceu a pedido.
        came: Vec<(u32, Option<crate::Nest>)>,
    }

    /// Há chão até 100 m.
    struct Floor;
    impl crate::Ground for Floor {
        fn hit(&self, from: [f32; 3], to: [f32; 3]) -> Option<[f32; 3]> {
            let crosses = from[1] >= 0.0 && to[1] <= 0.0 && from[0] < 100.0;
            crosses.then_some([from[0], 0.0, from[2]])
        }
    }

    impl crate::Engine for Town {
        fn make(&mut self, _: &crate::Make) -> Result<(), String> {
            Err("aqui não se cria".into())
        }
        fn made(&mut self) -> Option<u32> {
            None
        }
        fn befriend(&mut self, _: u32) {}
        fn remove(&mut self, _: u32) {}
        fn place(&mut self, _: u32, _: [f32; 3], _: f32) {}
        fn strike(&mut self, _: u32) {}
        fn set_health(&mut self, id: u32, health: i32) {
            assert!(!self.hidden.contains(&id), "só morre quem já voltou");
            self.foes.insert(id, health);
        }
        fn add_health(&mut self, _: u32, _: i32) {}
        fn rouse(&mut self, id: u32) {
            self.roused.push(id);
            if !self.stuck {
                self.waiting.remove(&id);
            }
        }
        fn marks(&mut self) -> Option<Vec<crate::Mark>> {
            None
        }
        fn raise(&mut self, _: &[u32]) -> Result<Vec<(u32, bool)>, String> {
            Ok(Vec::new())
        }
        fn saves(&self) -> Option<String> {
            None
        }
        fn say(&mut self, _: &str) {}
        fn places(&mut self) -> Vec<String> {
            vec![HERE.into()]
        }
        fn place_of(&self, _: u32) -> Option<String> {
            Some(HERE.into())
        }
        fn spares(&self, _: u32) -> bool {
            false
        }
        fn sees(&self, _: u32) -> bool {
            false
        }
        fn veil(&mut self, id: u32, on: bool) {
            if on {
                self.hidden.insert(id);
            } else {
                self.hidden.remove(&id);
            }
        }
        fn ground(&self) -> Option<&dyn crate::Ground> {
            Some(&Floor)
        }
        fn birth(&self, id: u32) -> Option<crate::Nest> {
            self.births.get(&id).cloned()
        }
        fn summon(
            &mut self,
            id: u32,
            birth: Option<&crate::Nest>,
        ) -> Result<crate::Summoned, String> {
            if self.dead.contains(&id) {
                return Ok(crate::Summoned::Fallen);
            }
            if self.off.contains(&id) {
                return Ok(crate::Summoned::Later);
            }
            if self.foes.insert(id, 100).is_none() {
                self.came.push((id, birth.cloned()));
            }
            Ok(crate::Summoned::Comes)
        }
    }

    struct Play {
        coop: crate::Coop,
        town: Town,
        now: i64,
        events: Vec<mb_shim::v1::Event>,
    }

    impl Play {
        fn new(foes: &[u32]) -> Self {
            let rules = crate::Rules {
                game: "teste",
                saves: "",
                unlisted: |_| false,
                guided: true,
                mirrored: true,
                around: f32::INFINITY,
            };
            let mut play = Self {
                coop: crate::Coop::new(rules),
                town: Town::default(),
                now: 1_000,
                events: Vec::new(),
            };
            play.town.foes = foes.iter().map(|id| (*id, 100)).collect();
            play.ask(Action::Stream(CoopStream {
                enabled: true,
                ..CoopStream::default()
            }));
            play.ask(Action::Share(CoopShare {
                key: 2 << 24 | 1,
                ..CoopShare::default()
            }));
            play
        }

        fn all(&self) -> Vec<crate::Someone> {
            let one = |id: u32, health: i32| crate::Someone {
                id,
                player: id == 1,
                foe: id != 1,
                health: [health, 100],
                waits: self.town.waiting.contains(&id),
                ..crate::Someone::default()
            };
            let foes = self.town.foes.iter().map(|(id, life)| one(*id, *life));
            std::iter::once(one(1, 100)).chain(foes).collect()
        }

        fn ask(&mut self, action: Action) -> mb_shim::v1::CommandResult {
            let request = CoopRequest {
                action: Some(action),
                ..CoopRequest::default()
            };
            let (all, command) = (self.all(), Command::default());
            let said = (self.coop).answer(&mut self.town, &command, &request, &all, self.now);
            said.expect("responde na hora")
        }

        fn step(&mut self) {
            self.now += 20;
            let all = self.all();
            let out = self.coop.tick(&mut self.town, &all, "vila", self.now);
            self.events.extend(out.events);
        }

        fn hidden(&self) -> Vec<u32> {
            let mut all: Vec<_> = self.town.hidden.iter().copied().collect();
            all.sort_unstable();
            all
        }
    }

    #[test]
    fn a_hidden_one_returns_to_be_linked_to_die_and_when_the_room_ends() {
        let mut p = Play::new(&[50, 51, 52]);
        p.step();
        assert!(p.hidden().is_empty(), "quem hospeda ainda não disse nada");
        let mut p = Play::new(&[]);
        p.ask(Action::Confirmed(word(&[HERE], &[50])));
        p.step();
        p.town.foes = [50, 51, 52].map(|id| (id, 100)).into();
        // O lugar acaba de carregar.
        p.coop.veil.open(HERE, p.now);
        p.step();
        assert_eq!(p.hidden(), [51, 52]);
        // Ligado sem que a lista nova tenha chegado: volta antes, e a morte de lá o mata aqui.
        p.ask(Action::PuppetBind(CoopPuppetBind {
            key: 1 << 24 | 0x100,
            entity_id: crate::entity_id(51),
        }));
        assert_eq!(p.hidden(), [52]);
        p.ask(Action::Life(CoopLife {
            key: 1 << 24 | 0x100,
            dead: true,
            max_health: 100.0,
            ..CoopLife::default()
        }));
        assert_eq!(p.town.foes[&51], 0);
        p.step();
        assert_eq!(p.hidden(), [52]);
        p.ask(Action::Reset(Default::default()));
        assert!(p.hidden().is_empty());
        p.step();
        assert!(p.hidden().is_empty());
    }

    #[test]
    fn a_trigger_here_is_told_and_the_host_makes_it_be_born() {
        let mut guest = Play::new(&[]);
        for _ in 0..350 {
            guest.ask(Action::Confirmed(word(&[HERE], &[])));
            guest.step();
        }
        guest.town.foes.insert(50, 100);
        guest.step();
        let strays = guest.events.iter().filter(|e| e.r#type == "coop.stray");
        let strays: Vec<_> = strays
            .map(|e| e.source.clone().unwrap_or_default().id)
            .collect();
        assert_eq!(strays, [crate::entity_id(50)]);
        assert!(guest.hidden().is_empty());

        let mut host = Play::new(&[]);
        host.town.dead.insert(51);
        let summon = |id| {
            Action::Summon(CoopSummon {
                entity_id: crate::entity_id(id),
                ..CoopSummon::default()
            })
        };
        let said = |r: mb_shim::v1::CommandResult| match r.payload {
            Some(Payload::Reply(r)) => r.data.into_keys().collect::<Vec<_>>(),
            _ => Vec::new(),
        };
        assert!(said(host.ask(summon(50))).is_empty());
        assert!(host.town.foes.contains_key(&50));
        assert_eq!(said(host.ask(summon(51))), ["refused"]);
    }

    /// Um pedido com a ficha do amigo, e o que se respondeu.
    fn call(play: &mut Play, id: u32, birth: Option<crate::Nest>) -> Vec<String> {
        let birth = birth.map(|b| mb_shim::v1::CoopBirth {
            position: Some(mb_shim::v1::Vec3 {
                x: b.at[0].into(),
                y: b.at[1].into(),
                z: b.at[2].into(),
            }),
            yaw: b.yaw,
            place: b.place,
            sheet: b.sheet,
        });
        let entity_id = crate::entity_id(id);
        let said = play.ask(Action::Summon(CoopSummon {
            entity_id,
            birth,
            fell: false,
        }));
        match said.payload {
            Some(Payload::Reply(r)) => r.data.into_keys().collect(),
            other => panic!("{other:?}"),
        }
    }

    fn born_at(x: f32) -> crate::Nest {
        crate::Nest {
            at: [x, 0.0, 2.0],
            yaw: 45.0,
            place: HERE.into(),
            sheet: "role:7".into(),
        }
    }

    #[test]
    fn who_is_asked_for_is_born_where_the_other_game_put_him() {
        let mut p = Play::new(&[]);
        assert!(call(&mut p, 50, Some(born_at(5.0))).is_empty());
        // O pedido de uma versão antiga vale como antes.
        assert!(call(&mut p, 51, None).is_empty());
        // Os dois jogos o criaram: continua um só, como estava.
        assert!(call(&mut p, 50, Some(born_at(9.0))).is_empty());
        assert_eq!(p.town.came, [(50, Some(born_at(5.0))), (51, None)]);
    }

    #[test]
    fn a_place_or_a_scene_not_ready_is_not_a_refusal() {
        let mut p = Play::new(&[]);
        assert_eq!(call(&mut p, 50, Some(born_at(500.0))), ["waiting"]);
        let elsewhere = crate::Nest {
            place: "castelo".into(),
            ..born_at(5.0)
        };
        assert_eq!(call(&mut p, 50, Some(elsewhere)), ["waiting"]);
        p.town.off.insert(50);
        assert_eq!(call(&mut p, 50, Some(born_at(5.0))), ["waiting"]);
        assert!(p.town.came.is_empty(), "não nasce no lugar da ficha");
        p.town.off.clear();
        assert!(call(&mut p, 50, Some(born_at(5.0))).is_empty());
        p.town.dead.insert(51);
        assert_eq!(call(&mut p, 51, Some(born_at(5.0))), ["refused"]);
    }

    #[test]
    fn a_refused_one_is_still_asked_for_but_rarely() {
        let mut guest = Play::new(&[]);
        for _ in 0..350 {
            guest.ask(Action::Confirmed(word(&[HERE], &[])));
            guest.step();
        }
        guest.town.foes.insert(50, 100);
        guest.town.births.insert(50, born_at(5.0));
        guest.step();
        let first = guest.events.iter().find(|e| e.r#type == "coop.stray");
        assert_eq!(first.unwrap().data["birth"], born_at(5.0).value());
        let refused = CoopConfirmed {
            refused: vec![crate::entity_id(50)],
            ..word(&[HERE], &[])
        };
        for _ in 0..1_500 {
            guest.ask(Action::Confirmed(refused.clone()));
            guest.step();
        }
        let asked = guest.events.iter().filter(|e| e.r#type == "coop.stray");
        assert_eq!(asked.count(), 1 + 3, "trinta segundos, a cada dez");
    }

    /// Um convidado que joga há sete segundos com o 50 à espera, e o que quem hospeda disse por último.
    fn guest_beside_one_who_waits() -> Play {
        let mut guest = Play::new(&[50]);
        guest.town.waiting.insert(50);
        guest.run(7_000, &word(&[HERE], &[]));
        guest
    }

    impl Play {
        fn run(&mut self, ms: i64, said: &CoopConfirmed) {
            for _ in 0..ms / 20 {
                self.ask(Action::Confirmed(said.clone()));
                self.step();
            }
        }

        /// O que se pediu a quem hospeda: quem, e se já caiu aqui.
        fn told(&mut self) -> Vec<(String, bool)> {
            let all = std::mem::take(&mut self.events).into_iter();
            all.filter(|e| e.r#type == "coop.stray")
                .map(|e| {
                    let fell = e.data.contains_key("fell");
                    (e.source.unwrap_or_default().id, fell)
                })
                .collect()
        }

        fn bind(&mut self, id: u32) {
            self.ask(Action::PuppetBind(CoopPuppetBind {
                key: 1 << 24 | 0x100,
                entity_id: crate::entity_id(id),
            }));
        }

        fn summon(&mut self, id: u32, fell: bool) -> Vec<String> {
            let said = self.ask(Action::Summon(CoopSummon {
                entity_id: crate::entity_id(id),
                birth: None,
                fell,
            }));
            match said.payload {
                Some(Payload::Reply(r)) => r.data.into_keys().collect(),
                other => panic!("{other:?}"),
            }
        }
    }

    #[test]
    fn who_waits_is_neither_hidden_nor_asked_for() {
        let mut guest = guest_beside_one_who_waits();
        guest.run(30_000, &word(&[HERE], &[]));
        assert!(guest.told().is_empty() && guest.hidden().is_empty());
        assert!(guest.town.roused.is_empty(), "ninguém chegou perto");
    }

    #[test]
    fn only_the_guest_comes_near_and_the_host_lets_him_out_too() {
        let mut guest = guest_beside_one_who_waits();
        guest.town.waiting.clear();
        guest.run(20, &word(&[HERE], &[]));
        assert_eq!(guest.told(), [(crate::entity_id(50), false)], "na hora");
        assert!(guest.hidden().is_empty(), "não some na frente dele");

        let mut host = Play::new(&[50]);
        host.town.waiting.insert(50);
        host.town.stuck = true;
        for _ in 0..3 {
            assert!(host.summon(50, false).is_empty());
        }
        assert_eq!(host.town.roused, [50], "o aviso repetido vale um");
        host.now += 2_000;
        host.town.stuck = false;
        host.summon(50, false);
        assert_eq!(host.town.roused, [50, 50], "ainda esperava: outra vez");
        host.now += 2_000;
        host.summon(50, false);
        assert_eq!(host.town.roused.len(), 2, "já saiu");
        // O aviso perdido vem de novo.
        guest.run(2_000, &word(&[HERE], &[]));
        assert_eq!(guest.told().len(), 1);
    }

    #[test]
    fn only_the_host_comes_near_and_the_guest_or_who_enters_later_sees_him_out() {
        // Quem entra depois encontra o mesmo: o dele ainda espera, e o de lá já saiu.
        for ms in [20, 7_000] {
            let mut guest = Play::new(&[50]);
            guest.town.waiting.insert(50);
            guest.run(ms, &word(&[HERE], &[]));
            guest.run(20, &word(&[HERE], &[50]));
            assert!(guest.town.roused.is_empty(), "anunciado, e não ligado");
            guest.bind(50);
            guest.run(3_000, &word(&[HERE], &[50]));
            assert_eq!(guest.town.roused, [50]);
            assert!(guest.told().is_empty());
        }
    }

    #[test]
    fn both_come_near_almost_together_and_he_comes_out_once() {
        let mut guest = guest_beside_one_who_waits();
        guest.town.waiting.clear();
        guest.run(80, &word(&[HERE], &[]));
        assert_eq!(guest.told().len(), 1);
        // Lá ele já saiu sozinho; o pedido chega 75 ms depois.
        let mut host = Play::new(&[50]);
        assert!(host.summon(50, false).is_empty());
        guest.bind(50);
        guest.run(5_000, &word(&[HERE], &[50]));
        assert!(host.town.roused.is_empty() && guest.town.roused.is_empty());
        assert!(guest.told().is_empty() && host.town.came.is_empty());
    }

    #[test]
    fn with_the_host_dead_and_watching_he_comes_out_there_too() {
        let leads = CoopConfirmed {
            leads: true,
            ..word(&[HERE], &[])
        };
        let mut guest = Play::new(&[50]);
        guest.town.waiting.insert(50);
        guest.run(7_000, &leads);
        assert!(guest.told().is_empty(), "à espera não se pede");
        guest.town.waiting.clear();
        guest.run(20, &leads);
        assert_eq!(guest.told(), [(crate::entity_id(50), false)]);
    }

    #[test]
    fn a_death_while_waiting_or_just_out_counts_in_both_games() {
        for waits in [true, false] {
            let mut guest = guest_beside_one_who_waits();
            if !waits {
                guest.town.waiting.clear();
                guest.run(20, &word(&[HERE], &[]));
                guest.told();
            }
            guest.town.foes.insert(50, 0);
            guest.run(20, &word(&[HERE], &[]));
            // O corpo já saiu do mundo, e o aviso continua até quem hospeda responder.
            guest.town.foes.clear();
            guest.run(4_000, &word(&[HERE], &[50]));
            let told = guest.told();
            assert_eq!(told, vec![(crate::entity_id(50), true); told.len()]);
            assert!(told.len() >= 2, "{told:?}");
            let refused = CoopConfirmed {
                refused: vec![crate::entity_id(50)],
                ..word(&[HERE], &[])
            };
            guest.run(100, &refused);
            guest.told();
            guest.run(10_000, &refused);
            assert!(guest.told().is_empty(), "lá também caiu");
        }
        let mut host = Play::new(&[50]);
        host.town.waiting.insert(50);
        host.summon(50, true);
        assert_eq!(host.town.foes[&50], 0);
        // Ainda não nasceu lá: nasce, e cai quando o aviso vier de novo.
        assert_eq!(host.summon(51, true), ["waiting"]);
        host.summon(51, true);
        assert_eq!(host.town.foes[&51], 0);
    }

    #[test]
    fn with_the_host_dead_who_falls_before_being_linked_falls_there_too() {
        let word = CoopConfirmed {
            leads: true,
            ..word(&[HERE], &[])
        };
        let mut s = Scene::new(Some(word), vec![]);
        s.run(8_000);
        // Uma onda nova, que só nasceu aqui: pede-se, e a pessoa daqui o derruba antes de a sala o ligar.
        s.all = vec![local(60)];
        s.run(300);
        assert!(s.log.iter().any(|(_, step)| *step == Step::Ask(60)));
        s.word.as_mut().unwrap().entity_ids = vec![crate::entity_id(60)];
        s.all[0].health = 0;
        s.run(100);
        s.all.clear();
        s.log.clear();
        s.run(5_000);
        let fell = |(_, step): &&(i64, Step)| *step == Step::Fell(60);
        assert!(s.log.iter().filter(fell).count() >= 2, "{:?}", s.log);
        assert!(s.hidden().is_empty());
    }

    #[test]
    fn a_death_the_room_brought_or_the_fall_of_the_network_is_not_told() {
        let mut guest = guest_beside_one_who_waits();
        guest.town.waiting.clear();
        guest.bind(50);
        guest.run(100, &word(&[HERE], &[50]));
        guest.told();
        guest.town.foes.insert(50, 0);
        guest.run(5_000, &word(&[HERE], &[50]));
        assert!(guest.told().is_empty(), "já era de quem hospeda");

        let mut guest = guest_beside_one_who_waits();
        guest.now += 10_000;
        guest.step();
        guest.town.foes.insert(50, 0);
        guest.now += 1_000;
        guest.run(5_000, &word(&[HERE], &[]));
        assert!(guest.told().is_empty(), "sem rede, cada jogo andou sozinho");
    }
}
