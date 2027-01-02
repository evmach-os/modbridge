//! Uma cena da história começa para a sala inteira: quem chega primeiro a segura, ainda livre para andar, até os amigos por perto chegarem.
//! Aqui está quando ela espera, até quando, e quando se desiste de esperar. O adaptador diz que cena o jogo pediu ([`Scenes::ask`]), pergunta a
//! cada quadro se já é a hora ([`Scenes::pass`]), e só ele sabe segurar e soltar a cena no jogo.

use std::collections::{BTreeMap, HashSet};
use std::time::{Duration, Instant};

use crate::{Line, Now, To, Topic, Write};

/// Noutra área, até onde se leva um amigo à cena. Por quem está mais longe não se espera: ele vê a cena quando passar por lá. Na mesma área,
/// ele é levado de qualquer distância.
const NEAR_M: f32 = 60.0;
/// A sala espera um minuto. Passou disto, ninguém vai responder.
const LONGEST: Duration = Duration::from_secs(65);
/// A sala lê a história duas vezes por segundo. Calada há mais do que isto, não há quem solte.
const SILENCE: Duration = Duration::from_secs(3);
/// Uma cena logo depois de outra é a continuação dela.
const NEXT: Duration = Duration::from_millis(1500);
/// A espera mais curta do que isto não precisa de aviso.
const WORTH_SAYING: Duration = Duration::from_millis(2500);

/// A cena mostra o personagem da história, e não a roupa que a pessoa veste no co-op: ela espera a troca, mas não mais do que isto.
const CHANGE: Duration = Duration::from_secs(2);
/// O jogo leva um instante para se dizer em cena. Fora de cena há mais do que isto, ela acabou sem avisar.
const STARTS: Duration = Duration::from_secs(3);

/// Daqui até o lugar exato é um passo, e não precisa escurecer a tela.
const ARRIVED_M: f32 = 3.0;
/// Levada ao lugar, ela precisa de um instante para pousar antes de o jogo daqui acionar a mesma cena.
const LANDS: Duration = Duration::from_millis(300);
/// O jogo pode recusar na hora (ainda andando, arma na mão): tenta de novo, por pouco tempo. Depois, a própria pessoa a aciona.
const AGAIN: Duration = Duration::from_millis(500);
const TRIES: Duration = Duration::from_secs(5);
/// No mesmo andar.
const FLOOR_M: f32 = 1.5;

/// O tipo e o número da cena, os mesmos em todos os computadores.
pub type SceneId = (i32, i32);

pub fn scene_key((kind, id): SceneId) -> String {
    format!("scene:{kind}:{id}")
}

/// Uma cena pedida e ainda não começada.
struct Held {
    /// O endereço do trabalho do jogo, só para comparar.
    work: usize,
    which: SceneId,
    since: Instant,
    /// A última vez que o jogo passou por ela.
    alive: Instant,
    /// Pode começar.
    go: bool,
    /// Desde quando ela só espera a troca de roupa.
    changes: Option<Instant>,
    said: bool,
    /// Onde a pessoa daqui estava quando a acionou.
    at: Option<[f32; 3]>,
}

/// As cenas daqui, para a sala.
#[derive(Default)]
pub struct Scenes {
    /// Há um amigo perto, e a pessoa daqui está de pé.
    company: bool,
    /// A última leitura da sala.
    heard: Option<Instant>,
    /// A sala não respondeu uma vez: não se espera mais por ela.
    mute: bool,
    held: Option<Held>,
    /// As pedidas aqui, e se a sala já soube que elas ainda não tinham começado.
    asked: BTreeMap<SceneId, bool>,
    begun: HashSet<SceneId>,
    /// As que um amigo já viu: aqui elas começam na hora.
    theirs: HashSet<SceneId>,
    ended: Option<Instant>,
    /// A pessoa daqui veste a roupa de outro personagem.
    costumed: bool,
    /// A cena da história que passa agora: o trabalho dela, e a última vez que o jogo se disse em cena.
    playing: Option<(usize, Instant)>,
    /// Quando a última da história acabou. Os movimentos curtos não contam.
    over: Option<Instant>,
    /// As que o save daqui já tem, e as de um amigo a que a pessoa já foi levada.
    seen: HashSet<SceneId>,
    joined: HashSet<SceneId>,
    /// A cena que o jogo daqui deve acionar: desde quando, e a próxima tentativa.
    firing: Option<(SceneId, Instant, Instant)>,
}

/// O aviso de que a pessoa daqui acionou uma cena e espera os outros, no texto do que o corpo dela faz.
const CALLS: &str = "cena:";

/// A cena que um amigo acionou e ainda segura, e onde ele estava.
pub fn calls(text: &str) -> Option<(SceneId, [f32; 3])> {
    let one = text.split(' ').find_map(|w| w.strip_prefix(CALLS))?;
    let mut parts = one.split(':');
    let which = (parts.next()?.parse().ok()?, parts.next()?.parse().ok()?);
    let mut at = [0.0; 3];
    for axis in &mut at {
        *axis = parts.next()?.parse().ok().filter(|n: &f32| n.is_finite())?;
    }
    Some((which, at))
}

/// Para onde levar a pessoa daqui.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Pull {
    pub which: SceneId,
    pub at: [f32; 3],
    /// Ela não está a poucos passos: a tela escurece por um instante (menos de 100 ms ao todo), para o salto não assustar.
    pub far: bool,
}

/// Quem está em `from` pode ser levado a uma cena em `to`? `same_area`: o jogo os tem na mesma área.
pub fn in_reach(from: [f32; 3], to: [f32; 3], same_area: bool) -> bool {
    same_area || (0..3).map(|k| (to[k] - from[k]).powi(2)).sum::<f32>() < NEAR_M * NEAR_M
}

impl Scenes {
    /// Uma vez por quadro, com o lugar da pessoa daqui: o da cena é o de quando ela a acionou.
    pub fn stands(&mut self, me: [f32; 3]) {
        if let Some(held) = self.held.as_mut() {
            held.at.get_or_insert(me);
        }
    }

    /// O que os amigos precisam saber da cena que espera aqui ([`calls`]).
    pub fn text(&self) -> Option<String> {
        let held = self.held.as_ref().filter(|h| !h.go)?;
        let ((kind, id), [x, y, z]) = (held.which, held.at?);
        Some(format!("{CALLS}{kind}:{id}:{x:.2}:{y:.2}:{z:.2}"))
    }

    /// Um amigo acionou uma cena: a pessoa daqui vai para junto dele. Uma vez por cena, e nunca a uma que ela já viu ou acionou. `friends`: só
    /// os que [`in_reach`] aceita. O jogo a leva quando o lugar tiver chão, diz [`Scenes::landed`], e a cena se aciona sozinha
    /// ([`Scenes::fires`]).
    pub fn joins(
        &mut self,
        me: [f32; 3],
        friends: &[(SceneId, [f32; 3])],
        now: Instant,
    ) -> Option<Pull> {
        if self.held.is_some() || self.firing.is_some() {
            return None;
        }
        let known = [&self.seen, &self.begun, &self.theirs, &self.joined];
        let new = |which: &SceneId| !known.iter().any(|all| all.contains(which));
        let (which, at) = *friends.iter().find(|(w, _)| new(w))?;
        self.joined.insert(which);
        self.firing = Some((which, now, now + LANDS));
        let far =
            (at[0] - me[0]).hypot(at[2] - me[2]) > ARRIVED_M || (at[1] - me[1]).abs() > FLOOR_M;
        Some(Pull { which, at, far })
    }

    /// Ela chegou ao lugar agora: o tempo de acionar a cena conta daqui, e não do pedido.
    pub fn landed(&mut self, now: Instant) {
        if let Some((_, since, next)) = self.firing.as_mut() {
            (*since, *next) = (now, now + LANDS);
        }
    }

    /// O jogo não a pôde levar: ninguém aciona nada por ela, de longe.
    pub fn stays(&mut self) {
        self.firing = None;
    }

    /// Uma vez por quadro. A cena que o jogo daqui deve acionar agora, pelo mesmo caminho que o amigo usou. Para de pedir quando ela foi
    /// acionada, quando nenhum amigo a espera mais, ou quando o jogo não a aceitou a tempo.
    pub fn fires(&mut self, friends: &[(SceneId, [f32; 3])], now: Instant) -> Option<SceneId> {
        let (which, since, next) = self.firing?;
        let wanted = friends.iter().any(|(w, _)| *w == which);
        let begun = self.held.is_some() || self.asked.contains_key(&which);
        if begun || !wanted || now.saturating_duration_since(since) > TRIES {
            self.firing = None;
            return None;
        }
        if now < next {
            return None;
        }
        self.firing = Some((which, since, now + AGAIN));
        Some(which)
    }

    /// Uma vez por quadro: a pessoa daqui ainda veste a roupa de outro personagem?
    pub fn wears(&mut self, costume: bool) {
        self.costumed = costume;
    }

    /// Uma vez por quadro: o jogo está em cena?
    pub fn plays(&mut self, on: bool, now: Instant) {
        if let Some((_, at)) = self.playing.as_mut().filter(|_| on) {
            *at = now;
        }
    }

    /// Hora de a pessoa vestir a roupa que é dela: uma cena vai começar, passa agora, ou acabou e outra pode vir logo atrás.
    pub fn undresses(&self, now: Instant) -> bool {
        self.held.as_ref().is_some_and(|h| h.go)
            || (self.playing).is_some_and(|(_, at)| now.saturating_duration_since(at) < STARTS)
            || (self.over).is_some_and(|at| now.saturating_duration_since(at) < NEXT)
    }

    /// A cena foi pedida aqui.
    pub fn note(&mut self, which: SceneId) {
        self.asked.entry(which).or_default();
    }

    /// O jogo pede uma cena. Verdadeiro = ela espera.
    pub fn ask(&mut self, work: usize, which: SceneId, now: Instant) -> bool {
        self.note(which);
        let since = |at: Option<Instant>| at.map(|at| now.saturating_duration_since(at));
        let answers = since(self.heard).is_some_and(|t| t < SILENCE);
        let follows = since(self.ended).is_some_and(|t| t < NEXT);
        // Uma cena que o jogo abandonou sem avisar não segura as outras.
        let busy = (self.held.as_ref())
            .is_some_and(|h| h.work != work && now.saturating_duration_since(h.alive) < SILENCE);
        let known = self.begun.contains(&which) || self.theirs.contains(&which);
        let alone = !self.company || self.mute || !answers || follows || known;
        // Sem amigos a esperar, ela ainda espera a roupa.
        if busy || (alone && !self.costumed) {
            self.playing = Some((work, now));
            return false;
        }
        self.held = Some(Held {
            work,
            which,
            since: now,
            alive: now,
            go: alone,
            changes: None,
            said: false,
            at: None,
        });
        true
    }

    pub fn waits(&self) -> bool {
        (self.held.as_ref()).is_some_and(|h| !h.go || self.costumed)
    }

    /// Ela começou de verdade.
    pub fn began(&mut self, which: SceneId) {
        self.begun.insert(which);
    }

    /// O jogo passa pela cena, uma vez por quadro. `None` = não é uma das que esperam; verdadeiro = é agora.
    pub fn pass(&mut self, work: usize, now: Instant) -> Option<bool> {
        let held = self.held.as_mut().filter(|h| h.work == work)?;
        held.alive = now;
        if held.go {
            let since = *held.changes.get_or_insert(now);
            if self.costumed && now.saturating_duration_since(since) < CHANGE {
                return Some(false);
            }
            self.held = None;
            self.playing = Some((work, now));
            return Some(true);
        }
        Some(false)
    }

    /// Verdadeiro = ela acabou antes de começar.
    pub fn end(&mut self, work: usize, now: Instant) -> bool {
        if self.held.as_ref().is_some_and(|h| h.work == work) {
            self.held = None;
            return true;
        }
        self.ended = Some(now);
        if self.playing.is_some_and(|(of, _)| of == work) {
            self.playing = None;
            self.over = Some(now);
        }
        false
    }

    /// Uma vez por quadro. Devolve o que dizer à pessoa, e o que anotar.
    pub fn step(&mut self, company: bool, now: Instant) -> (bool, Option<&'static str>) {
        self.company = company;
        let silent = self
            .heard
            .is_none_or(|at| now.saturating_duration_since(at) >= SILENCE);
        let Some(held) = self.held.as_mut().filter(|h| !h.go) else {
            return (false, None);
        };
        let waited = now.saturating_duration_since(held.since);
        let why = if !company {
            Some("não há mais ninguém por perto")
        } else if silent {
            Some("a sala parou de ouvir")
        } else if waited >= LONGEST {
            self.mute = true;
            Some("a sala não respondeu")
        } else {
            None
        };
        held.go = why.is_some();
        let say = why.is_none() && waited >= WORTH_SAYING && !held.said;
        held.said |= say;
        (say, why)
    }

    /// As cenas para a sala. `done`: as que o save desta pessoa já tem.
    pub fn lines(&mut self, done: &HashSet<SceneId>, first: SceneId, now: Instant) -> Vec<Line> {
        self.heard = Some(now);
        self.seen.clone_from(done);
        let waits = self.held.as_ref().filter(|h| !h.go).map(|h| h.which);
        // Sempre há uma linha: é por ela que os amigos sabem que o jogo daqui espera.
        let mut all: BTreeMap<SceneId, bool> = [(first, done.contains(&first))].into();
        all.extend(
            done.iter()
                .chain(&self.begun)
                .chain(&self.theirs)
                .map(|w| (*w, true)),
        );
        for (which, told) in &mut self.asked {
            // A sala precisa vê-la por começar uma vez: só assim o começo é novidade.
            if !std::mem::replace(told, true) || waits == Some(*which) {
                all.insert(*which, false);
            }
        }
        let one = |(which, on)| Line {
            together: Some(waits == Some(which)),
            ..Line::new(scene_key(which), Topic::World, "", Now::Mark(on))
        };
        all.into_iter().map(one).collect()
    }

    pub fn write(&mut self, write: &Write) {
        match &write.to {
            To::Begin => {
                if let Some(held) = self
                    .held
                    .as_mut()
                    .filter(|h| scene_key(h.which) == write.key)
                {
                    held.go = true;
                }
            }
            // O que ela muda na história vem pelas marcas. A cena mesma, esta pessoa vê quando chegar lá.
            To::Done => {
                let mut parts = write.key.split(':').skip(1).map(str::parse);
                if let (Some(Ok(kind)), Some(Ok(id))) = (parts.next(), parts.next()) {
                    self.theirs.insert((kind, id));
                }
            }
            _ => {}
        }
    }

    /// Fim da sala, ou outra partida: o que estiver esperando começa.
    pub fn forget(&mut self) {
        let held = self.held.take().map(|h| Held { go: true, ..h });
        *self = Self {
            held,
            ended: self.ended,
            playing: self.playing,
            over: self.over,
            ..Self::default()
        };
    }
}

/// O que dizer à pessoa. Só vale enquanto se espera: some da tela quando a cena começa, ou quando não se espera mais.
pub const SCENE_WAITS: &str =
    "Uma cena da história começa quando os amigos chegarem aqui, ou em um minuto.";

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_scene_shows_the_one_of_the_story_and_not_the_costume() {
        let begin = Instant::now();
        let at = |ms| begin + Duration::from_millis(ms);
        let mut s = Scenes::default();
        assert!(!s.ask(1, CART, at(0)), "sem fantasia, nada a esperar");
        let mut s = Scenes::default();
        s.wears(true);
        assert!(!s.undresses(at(10)));
        assert!(s.ask(1, CART, at(20)));
        assert!(s.undresses(at(30)) && s.waits());
        assert_eq!(s.pass(1, at(30)), Some(false));
        // Trocou: ela começa na hora, e a roupa não volta entre uma cena e a que vem logo atrás.
        s.wears(false);
        assert_eq!(s.pass(1, at(300)), Some(true));
        assert!(!s.end(1, at(9_000)));
        assert!(s.undresses(at(9_100)) && !s.ask(2, FIRST, at(9_100)));
        assert!(s.undresses(at(11_000)), "a segunda mal começou");
        assert!(!s.undresses(at(13_000)));
    }

    /// Visto em 31/12/2026: a roupa voltou 0,8 s depois de a cena começar, antes de o jogo se dizer em cena.
    #[test]
    fn the_costume_waits_for_the_end_of_the_scene() {
        let begin = Instant::now();
        let at = |ms| begin + Duration::from_millis(ms);
        let mut s = Scenes::default();
        s.wears(true);
        assert!(s.ask(1, CART, at(0)));
        s.wears(false);
        assert_eq!(s.pass(1, at(200)), Some(true));
        assert!(s.undresses(at(1_000)), "a cena mal começou");
        s.plays(true, at(70_000));
        assert!(s.undresses(at(72_000)), "no meio dela");
        // Acabou sem avisar: a roupa volta assim mesmo.
        s.plays(false, at(74_000));
        assert!(!s.undresses(at(74_000)));
    }

    /// Empurrar uma porta também é um trabalho do jogo que começa e acaba.
    #[test]
    fn a_small_movement_does_not_change_anyones_clothes() {
        let mut s = Scenes::default();
        s.wears(true);
        assert!(!s.end(5, Instant::now()));
        assert!(!s.undresses(Instant::now()));
    }

    #[test]
    fn a_costume_that_never_changes_does_not_hold_the_story() {
        let begin = Instant::now();
        let mut s = Scenes::default();
        s.wears(true);
        assert!(s.ask(1, CART, begin));
        assert_eq!(s.pass(1, begin), Some(false));
        assert_eq!(s.pass(1, begin + CHANGE), Some(true));
    }

    const CART: SceneId = (1, 10_017);
    const FIRST: SceneId = (1, 10_000);

    fn after(from: Instant, ms: u64) -> Instant {
        from + Duration::from_millis(ms)
    }

    /// Com um amigo por perto, e a sala ouvindo.
    fn together(at: Instant) -> Scenes {
        let mut s = Scenes::default();
        s.step(true, at);
        assert_eq!(s.lines(&HashSet::new(), FIRST, at).len(), 1);
        s
    }

    fn line(s: &mut Scenes, at: Instant) -> (Now, Option<bool>) {
        let all = s.lines(&HashSet::new(), FIRST, at);
        let one = all.into_iter().find(|l| l.key == "scene:1:10017");
        one.map(|l| (l.now, l.together)).expect("a cena pedida")
    }

    fn begin(what: SceneId) -> Write {
        Write {
            key: scene_key(what),
            to: To::Begin,
            old: false,
        }
    }

    #[test]
    fn a_scene_waits_for_the_room_and_then_is_news() {
        let t = Instant::now();
        let mut s = together(t);
        assert!(s.ask(7, CART, t) && s.waits());
        assert_eq!(line(&mut s, t), (Now::Mark(false), Some(true)));
        assert_eq!(s.pass(7, t), Some(false));
        s.write(&begin(FIRST));
        assert!(s.waits(), "era para outra cena");
        s.write(&begin(CART));
        assert_eq!((s.waits(), s.pass(7, t)), (false, Some(true)));
        assert_eq!(s.pass(7, t), None, "agora ela é do jogo");
        s.begun.insert(CART);
        assert_eq!(line(&mut s, t), (Now::Mark(true), Some(false)));
    }

    #[test]
    fn nobody_is_kept_waiting() {
        let t = Instant::now();
        // Sozinho, ou com a sala calada, ela nem espera.
        let mut alone = Scenes::default();
        assert!(!alone.ask(7, CART, t));
        assert!(!together(t).ask(7, CART, after(t, 4_000)));
        // O amigo foi embora ou caiu; a sala se calou; a sala não respondeu.
        let mut left = together(t);
        assert!(left.ask(7, CART, t));
        assert!(left.step(false, t).1.is_some() && !left.waits());
        let mut silent = together(t);
        assert!(silent.ask(7, CART, t));
        assert!(silent.step(true, after(t, 3_000)).1.is_some() && !silent.waits());
        let mut unanswered = together(t);
        assert!(unanswered.ask(7, CART, t));
        let late = after(t, 65_000);
        assert!(line(&mut unanswered, late).1 == Some(true));
        assert!(unanswered.step(true, late).1.is_some() && !unanswered.waits());
        assert_eq!(unanswered.pass(7, late), Some(true));
        assert!(!unanswered.ask(8, FIRST, after(late, 10)), "uma vez basta");
        // Fim da sala.
        let mut over = together(t);
        assert!(over.ask(7, CART, t));
        over.forget();
        assert_eq!(over.pass(7, t), Some(true));
    }

    #[test]
    fn a_few_steps_from_the_friend_is_already_there() {
        let t = Instant::now();
        let spot = [10.0, 2.0, -3.5];
        // Quem acionou conta onde estava, mesmo que ande depois, e só enquanto espera.
        let mut first = together(t);
        assert_eq!(first.text(), None);
        assert!(first.ask(7, CART, t));
        first.stands(spot);
        first.stands([50.0, 2.0, 0.0]);
        let told = calls(&format!("5,1 {} area:3", first.text().unwrap())).unwrap();
        assert_eq!(told, (CART, spot));
        // O outro é levado de onde estiver, uma vez só. A poucos passos, e no mesmo andar, a tela nem escurece.
        let pull = |far| {
            let (which, at) = told;
            Some(Pull { which, at, far })
        };
        for (me, far) in [
            ([12.5, 2.3, -3.5], false),
            ([10.0, 5.0, -3.5], true),
            ([300.0, 2.0, 80.0], true),
        ] {
            let mut other = together(t);
            assert_eq!(other.joins(me, &[told], t), pull(far));
            assert_eq!(other.joins(me, &[told], t), None);
        }
        // Quem já a viu, ou já a acionou, fica onde está.
        let mut seen = together(t);
        seen.lines(&[CART].into(), FIRST, t);
        assert_eq!(seen.joins(spot, &[told], t), None);
        assert_eq!(first.joins(spot, &[told], t), None);
        first.write(&begin(CART));
        assert_eq!(first.text(), None, "já vai começar");
    }

    #[test]
    fn who_was_taken_there_starts_the_same_scene() {
        let t = Instant::now();
        let told = [(CART, [10.0, 2.0, -3.5])];
        let taken = || {
            let mut s = together(t);
            assert_eq!(s.fires(&told, t), None, "ninguém foi levado");
            assert!(s.joins([11.0, 2.0, -3.5], &told, t).is_some());
            assert_eq!(s.fires(&told, t), None, "ainda pousando");
            assert_eq!(s.fires(&told, after(t, 300)), Some(CART));
            s
        };
        // O jogo recusou: tenta de novo, e desiste.
        let mut refused = taken();
        assert_eq!(refused.fires(&told, after(t, 400)), None);
        assert_eq!(refused.fires(&told, after(t, 800)), Some(CART));
        assert_eq!(refused.fires(&told, after(t, 5_100)), None);
        assert_eq!(refused.fires(&told, after(t, 5_200)), None);
        // Acionada, não se aciona de novo.
        let mut asked = taken();
        assert!(asked.ask(7, CART, after(t, 350)));
        assert_eq!(asked.fires(&told, after(t, 900)), None);
        // O amigo desistiu dela.
        let mut alone = taken();
        assert_eq!(alone.fires(&[], after(t, 900)), None);
        assert_eq!(alone.fires(&told, after(t, 1_500)), None);
    }

    /// Um lugar longe pode levar segundos para carregar.
    #[test]
    fn the_time_to_start_counts_from_the_landing() {
        let t = Instant::now();
        let told = [(CART, [10.0, 2.0, -3.5])];
        let mut s = together(t);
        assert!(s.joins([300.0, 2.0, 0.0], &told, t).is_some());
        s.landed(after(t, 7_000));
        assert_eq!(s.fires(&told, after(t, 7_100)), None, "ainda pousando");
        assert_eq!(s.fires(&told, after(t, 7_300)), Some(CART));
    }

    #[test]
    fn a_broken_call_is_no_call() {
        for bad in [
            "",
            "cena:",
            "cena:1:2:3",
            "cena:1:2:a:b:c",
            "cena:1:2:NaN:0:0",
        ] {
            assert_eq!(calls(bad), None, "{bad}");
        }
    }

    #[test]
    fn what_follows_or_was_seen_by_a_friend_starts_at_once() {
        let t = Instant::now();
        let mut s = together(t);
        assert!(!s.end(3, t));
        assert!(!s.ask(7, CART, after(t, 200)), "é a continuação da outra");
        // Mesmo assim a sala a vê por começar uma vez, para o começo ser novidade.
        s.begun.insert(CART);
        assert_eq!(line(&mut s, t).0, Now::Mark(false));
        assert_eq!(line(&mut s, t).0, Now::Mark(true));
        let mut seen = together(t);
        seen.write(&Write {
            to: To::Done,
            ..begin(CART)
        });
        assert!(!seen.ask(7, CART, t));
        // Cancelada antes de começar, não deixa nada.
        let mut gone = together(t);
        assert!(gone.ask(7, CART, t) && gone.end(7, t) && !gone.waits());
    }

    #[test]
    fn the_person_is_told_once_and_only_if_it_takes_long() {
        let t = Instant::now();
        let mut s = together(t);
        s.ask(7, CART, t);
        assert!(!s.step(true, after(t, 1_000)).0);
        assert!(s.step(true, after(t, 2_600)).0);
        assert!(!s.step(true, after(t, 2_700)).0);
    }

    #[test]
    fn in_the_same_area_no_distance_is_too_far() {
        let me = [10.0, 0.0, 0.0];
        assert!(in_reach(me, [500.0, 0.0, 0.0], true));
        assert!(in_reach(me, [60.0, 0.0, 0.0], false));
        assert!(!in_reach(me, [75.0, 0.0, 0.0], false));
    }
}
