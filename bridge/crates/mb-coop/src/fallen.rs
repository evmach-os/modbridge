//! Quem morre com a sala aberta espera: não volta sozinho, e assiste um amigo por uma câmera atrás dele. Quem decide a hora e o lugar de
//! voltar é o host C#; aqui ficam a espera, a câmera e os avisos ("morri", "descansei", "voltei").

use std::collections::HashSet;

use crate::Engine;
use crate::spot::Ground;

/// Dá tempo de a pessoa ver que morreu.
const SAD_MS: i64 = 3_500;
/// O lugar do descanso só vale depois de o jogo guardá-lo.
const REST_MS: i64 = 600;
/// Sem ver o amigo por este tempo, a câmera volta para o corpo da pessoa.
const LOST_MS: i64 = 2_000;
/// Depois de a pessoa girar a câmera, quanto tempo até ela voltar para trás do amigo.
const FREE_MS: i64 = 2_500;

/// Para onde a câmera olha: a altura dos ombros.
const SHOULDERS_M: f32 = 1.5;
const BEHIND_M: f32 = 3.8;
/// Nunca mais perto do que isto, nem encostada numa parede.
const CLOSEST_M: f32 = 0.6;
const WALL_M: f32 = 0.25;
/// Inclinação, em graus; positiva = a câmera acima do amigo.
const ABOVE: f32 = 14.0;
const PITCH: [f32; 2] = [-25.0, 65.0];
/// Graus por segundo com o analógico no fim.
const TURN: f32 = 140.0;
/// Em quanto tempo a câmera alcança o lugar e o giro do amigo.
const FOLLOW_MS: f32 = 90.0;
const SWING_MS: f32 = 700.0;
/// Um salto maior que isto é um teleporte: a câmera vai junto.
const LEAP_M: f32 = 8.0;

/// Onde a câmera fica e o que ela olha.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct View {
    pub eye: [f32; 3],
    pub look: [f32; 3],
}

/// O que quem assiste faz com os controles.
#[derive(Clone, Copy, Debug, Default, PartialEq, serde::Serialize, serde::Deserialize)]
pub struct Gaze {
    /// De -1 a 1: para a direita e para cima.
    pub turn: [f32; 2],
    /// O botão de ver outro amigo está apertado.
    pub next: bool,
}

/// O analógico parado no meio nunca lê zero.
const DEAD_ZONE: f32 = 0.24;

impl Gaze {
    /// O analógico como o controle o entrega. Fora do meio, o giro começa do zero, sem salto.
    pub fn read(stick: [i16; 2], next: bool) -> Self {
        let turn = stick.map(|v| {
            let v = f32::from(v) / 32767.0;
            let past = (v.abs() - DEAD_ZONE) / (1.0 - DEAD_ZONE);
            if past <= 0.0 {
                0.0
            } else {
                past.min(1.0).copysign(v)
            }
        });
        Self { turn, next }
    }
}

impl View {
    /// Direita, cima e frente da câmera, com Y para cima e `cima x frente = direita`. `None` = ela olha para si mesma ou reto para cima.
    pub fn axes(&self) -> Option<[[f32; 3]; 3]> {
        let cross = |a: [f32; 3], b: [f32; 3]| {
            [0, 1, 2].map(|i| a[(i + 1) % 3] * b[(i + 2) % 3] - a[(i + 2) % 3] * b[(i + 1) % 3])
        };
        let unit = |v: [f32; 3]| {
            let long = v.iter().map(|v| v * v).sum::<f32>().sqrt();
            (long > 1e-4).then(|| v.map(|v| v / long))
        };
        let ahead = unit([0, 1, 2].map(|i| self.look[i] - self.eye[i]))?;
        let right = unit(cross([0.0, 1.0, 0.0], ahead))?;
        Some([right, cross(ahead, right), ahead])
    }
}

/// Um amigo da sala, no lugar em que está agora.
pub struct Friend {
    pub key: u32,
    pub name: String,
    pub at: [f32; 3],
    /// Graus do contrato.
    pub yaw: f32,
}

/// O que contar à sala.
#[derive(Clone, Debug, PartialEq)]
pub enum News {
    /// Morreu, e o jogo o faria nascer em `home`.
    Fell {
        home: String,
    },
    Back,
    Rested {
        place: String,
    },
}

#[derive(Default)]
struct Watch {
    key: Option<u32>,
    look: Option<[f32; 3]>,
    yaw: f32,
    pitch: f32,
    turned_ms: Option<i64>,
    seen_ms: i64,
    last_ms: i64,
    pressed: bool,
}

#[derive(Default)]
pub struct Fallen {
    hold: bool,
    /// Desde quando está morto.
    since: Option<i64>,
    released: bool,
    /// Voltou por ordem da sala, e não é para sair do lugar.
    brought: bool,
    rest: Option<(String, i64, bool)>,
    watch: Watch,
    /// Onde está quem ela assiste, ou vai assistir.
    beside: Option<[f32; 3]>,
    /// As chaves dos amigos que também estão mortos.
    others: HashSet<u32>,
}

/// Quanto do caminho andar em `past` ms.
fn part(past: f32, whole: f32) -> f32 {
    1.0 - (-past / whole).exp()
}

/// A volta mais curta, em graus.
fn short(angle: f32) -> f32 {
    (angle + 180.0).rem_euclid(360.0) - 180.0
}

impl Watch {
    fn choose(&mut self, friends: &[Friend], next: bool, now: i64) -> bool {
        let here = friends.iter().position(|f| Some(f.key) == self.key);
        let one = match here {
            Some(i) if next => &friends[(i + 1) % friends.len()],
            Some(_) => return false,
            None => match friends.first() {
                // Quem sumiu pode só estar trocando de corpo.
                Some(f) if self.key.is_none() || now - self.seen_ms >= LOST_MS => f,
                _ => return false,
            },
        };
        let new = Some(one.key) != self.key;
        self.key = Some(one.key);
        if new {
            (self.look, self.turned_ms) = (None, None);
        }
        new
    }

    fn view(&mut self, f: &Friend, gaze: Gaze, ground: Option<&dyn Ground>, now: i64) -> View {
        let past = (now - self.last_ms).clamp(0, 100) as f32;
        let goal = [f.at[0], f.at[1] + SHOULDERS_M, f.at[2]];
        let look = match self.look {
            Some(at) if crate::spot::flat(at, goal).hypot(at[1] - goal[1]) < LEAP_M => {
                let k = part(past, FOLLOW_MS);
                std::array::from_fn(|i| at[i] + (goal[i] - at[i]) * k)
            }
            _ => {
                (self.yaw, self.pitch) = (f.yaw, ABOVE);
                goal
            }
        };
        self.look = Some(look);
        let [right, up] = gaze.turn.map(|v| if v.is_finite() { v } else { 0.0 });
        if right != 0.0 || up != 0.0 {
            self.turned_ms = Some(now);
            // No contrato o giro cresce para a esquerda.
            self.yaw -= right * TURN * past / 1000.0;
            self.pitch -= up * TURN * past / 1000.0;
        } else if self.turned_ms.is_none_or(|at| now - at >= FREE_MS) {
            let k = part(past, SWING_MS);
            self.yaw += short(f.yaw - self.yaw) * k;
            self.pitch += (ABOVE - self.pitch) * k;
        }
        self.yaw = short(self.yaw);
        self.pitch = self.pitch.clamp(PITCH[0], PITCH[1]);
        let (sin, cos) = self.yaw.to_radians().sin_cos();
        let (high, flat) = self.pitch.to_radians().sin_cos();
        // A frente do giro 0 é +Z, e ele cresce para -X; a câmera fica do outro lado.
        let back = [sin * flat, high, -cos * flat];
        let at = |by: f32| std::array::from_fn(|i| look[i] + back[i] * by);
        let wall = ground.and_then(|g| g.hit(look, at(BEHIND_M + WALL_M)));
        let free = wall.map_or(BEHIND_M, |hit| {
            let far = (0..3).map(|i| (hit[i] - look[i]).powi(2)).sum::<f32>();
            (far.sqrt() - WALL_M).clamp(CLOSEST_M, BEHIND_M)
        });
        View {
            eye: at(free),
            look,
        }
    }
}

impl Fallen {
    /// A sala liga ou desliga a espera. Desligar solta quem estiver esperando.
    pub fn hold(&mut self, game: &mut impl Engine, on: bool) {
        if !on {
            self.release(game, "");
            self.others.clear();
            self.rest = None;
        }
        if self.hold != on {
            self.hold = on;
            game.hold(on);
        }
    }

    /// Pode voltar: em `place`, ou onde o jogo quiser se for vazio.
    pub fn release(&mut self, game: &mut impl Engine, place: &str) {
        if self.since.is_none() || self.released {
            return;
        }
        (self.released, self.brought) = (true, !place.is_empty());
        self.watch = Watch::default();
        game.watch(None);
        game.release(place);
    }

    pub fn others(&mut self, keys: &[u32]) {
        self.others = keys.iter().copied().collect();
    }

    pub fn is_down(&self, key: u32) -> bool {
        self.others.contains(&key)
    }

    /// Acabou de voltar para o lugar que a sala escolheu?
    pub fn brought_back(&mut self, alive: Option<bool>) -> bool {
        alive == Some(true) && std::mem::take(&mut self.brought)
    }

    /// Um passo. `alive`: `None` = no menu ou carregando.
    pub fn tick(
        &mut self,
        game: &mut impl Engine,
        alive: Option<bool>,
        friends: impl FnOnce() -> Vec<Friend>,
        now: i64,
    ) -> Vec<News> {
        let mut news = Vec::new();
        match alive {
            None => {
                (self.rest, self.beside) = (None, None);
                if std::mem::take(&mut self.watch).key.is_some() {
                    game.watch(None);
                }
            }
            Some(true) => {
                self.beside = None;
                if self.since.take().is_some() {
                    self.released = false;
                    self.watch = Watch::default();
                    game.watch(None);
                    // A próxima morte espera de novo.
                    game.hold(self.hold);
                    news.push(News::Back);
                }
                if self.hold {
                    news.extend(self.rested(game, now));
                }
            }
            Some(false) if self.hold && self.since.is_none() => {
                (self.since, self.rest) = (Some(now), None);
                let home = game.home().unwrap_or_default();
                news.push(News::Fell { home });
            }
            Some(false) => {
                if let Some(since) = self.since.filter(|_| !self.released) {
                    let friends = self.standing(friends());
                    if now - since >= SAD_MS {
                        self.look(game, &friends, now);
                    }
                    // O cenário demora a carregar: começa antes de a câmera ir.
                    let chosen = friends.iter().find(|f| Some(f.key) == self.watch.key);
                    let next = || friends.first().filter(|_| self.watch.key.is_none());
                    self.beside = chosen.or_else(next).map(|f| f.at).or(self.beside);
                }
            }
        }
        news
    }

    /// Onde está o amigo que ela assiste, ou vai assistir. O corpo dela ficou para trás, e é por ele que o jogo carrega o cenário.
    pub fn beside(&self) -> Option<[f32; 3]> {
        self.beside
    }

    /// Os amigos de pé, sempre na mesma ordem.
    fn standing(&self, mut friends: Vec<Friend>) -> Vec<Friend> {
        friends.retain(|f| !self.others.contains(&f.key));
        friends.sort_by_key(|f| f.key);
        friends
    }

    /// O amigo que ela assiste agora.
    pub fn watched(&self) -> Option<u32> {
        self.watch.key
    }

    fn rested(&mut self, game: &mut impl Engine, now: i64) -> Option<News> {
        let Some(place) = game.resting() else {
            self.rest = None;
            return None;
        };
        if self.rest.as_ref().is_none_or(|(old, ..)| *old != place) {
            self.rest = Some((place, now, false));
            return None;
        }
        let (place, since, told) = self.rest.as_mut()?;
        if *told || now - *since < REST_MS {
            return None;
        }
        *told = true;
        Some(News::Rested {
            place: place.clone(),
        })
    }

    fn look(&mut self, game: &mut impl Engine, friends: &[Friend], now: i64) {
        let gaze = game.gaze();
        let next = gaze.next && !self.watch.pressed;
        self.watch.pressed = gaze.next;
        let new = self.watch.choose(friends, next, now);
        if let Some(f) = friends.iter().find(|f| Some(f.key) == self.watch.key) {
            let view = self.watch.view(f, gaze, game.ground(), now);
            self.watch.seen_ms = now;
            game.watch(Some(view));
            if new {
                game.say(&format!(
                    "Assistindo {}. Você volta quando alguém descansar.",
                    f.name
                ));
            }
        } else if self.watch.key.is_some() && now - self.watch.seen_ms >= LOST_MS {
            self.watch.key = None;
            game.watch(None);
            game.say(
                "Seu amigo está longe demais para ver daqui. Você volta quando alguém descansar.",
            );
        }
        self.watch.last_ms = now;
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{Make, Mark};

    #[derive(Default)]
    struct Game {
        held: Vec<bool>,
        released: Vec<String>,
        view: Option<View>,
        said: Vec<String>,
        gaze: Gaze,
        resting: Option<String>,
        wall: Option<f32>,
    }

    impl Ground for Game {
        /// Uma parede de um lado a outro, em `z`.
        fn hit(&self, from: [f32; 3], to: [f32; 3]) -> Option<[f32; 3]> {
            let z = self.wall?;
            let k = (z - from[2]) / (to[2] - from[2]);
            (0.0..=1.0)
                .contains(&k)
                .then(|| std::array::from_fn(|i| from[i] + (to[i] - from[i]) * k))
        }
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
        fn say(&mut self, text: &str) {
            self.said.push(text.into());
        }
        fn ground(&self) -> Option<&dyn Ground> {
            Some(self)
        }
        fn hold(&mut self, on: bool) {
            self.held.push(on);
        }
        fn release(&mut self, place: &str) {
            self.released.push(place.into());
        }
        fn home(&self) -> Option<String> {
            Some("casa".into())
        }
        fn resting(&self) -> Option<String> {
            self.resting.clone()
        }
        fn watch(&mut self, view: Option<View>) {
            self.view = view;
        }
        fn gaze(&mut self) -> Gaze {
            self.gaze
        }
    }

    fn friend(key: u32, x: f32) -> Friend {
        Friend {
            key,
            name: format!("F{key}"),
            at: [x, 0.0, 0.0],
            yaw: 0.0,
        }
    }

    /// Morto, com a câmera já no primeiro amigo. Devolve a hora.
    fn dead(f: &mut Fallen, g: &mut Game) -> i64 {
        f.hold(g, true);
        let fell = f.tick(g, Some(false), Vec::new, 0);
        assert_eq!(
            fell,
            [News::Fell {
                home: "casa".into()
            }]
        );
        assert!(
            f.tick(g, Some(false), || vec![friend(2, 5.0)], 100)
                .is_empty()
        );
        assert_eq!(g.view, None, "primeiro ele vê que morreu");
        f.tick(
            g,
            Some(false),
            || vec![friend(3, 50.0), friend(2, 5.0)],
            SAD_MS,
        );
        SAD_MS
    }

    #[test]
    fn a_resting_stick_does_not_turn() {
        let turn = |x, y| Gaze::read([x, y], false).turn;
        assert_eq!(turn(4_000, -4_000), [0.0; 2]);
        assert_eq!(turn(32_767, -32_768), [1.0, -1.0]);
        let [x, _] = turn(9_000, 0);
        assert!(x > 0.0 && x < 0.1, "{x}: começa devagar");
    }

    #[test]
    fn the_watching_camera_has_its_axes() {
        let view = View {
            eye: [1.0, 2.0, 3.0],
            look: [1.0, 2.0, 8.0],
        };
        let want = [[1.0, 0.0, 0.0], [0.0, 1.0, 0.0], [0.0, 0.0, 1.0]];
        assert_eq!(view.axes(), Some(want));
        for look in [[1.0, 2.0, 3.0], [1.0, 9.0, 3.0]] {
            assert_eq!(View { look, ..view }.axes(), None);
        }
    }

    #[test]
    fn who_dies_watches_from_behind_until_released() {
        let (mut f, mut g) = (Fallen::default(), Game::default());
        dead(&mut f, &mut g);
        let view = g.view.unwrap();
        assert_eq!(view.look, [5.0, SHOULDERS_M, 0.0]);
        // O amigo olha para +Z: a câmera fica atrás e acima.
        assert!(
            view.eye[2] < -3.0 && view.eye[1] > SHOULDERS_M && (view.eye[0] - 5.0).abs() < 0.01
        );
        f.release(&mut g, "fogueira");
        f.release(&mut g, "outra");
        assert_eq!(
            (g.view, &g.released[..]),
            (None, &["fogueira".to_string()][..])
        );
        // Até ele voltar, nada mexe na câmera.
        f.tick(&mut g, Some(false), || vec![friend(2, 5.0)], SAD_MS + 50);
        f.tick(&mut g, None, Vec::new, SAD_MS + 100);
        assert_eq!(g.view, None);
        assert_eq!(f.tick(&mut g, Some(true), Vec::new, 9_000), [News::Back]);
        assert!(f.brought_back(Some(true)) && !f.brought_back(Some(true)));
        assert!(f.tick(&mut g, Some(true), Vec::new, 9_050).is_empty());
        // Vale de novo na próxima morte.
        assert_eq!(f.tick(&mut g, Some(false), Vec::new, 9_100).len(), 1);
    }

    #[test]
    fn a_button_and_a_death_change_who_is_watched() {
        let (mut f, mut g) = (Fallen::default(), Game::default());
        let mut now = dead(&mut f, &mut g);
        let mut step = |f: &mut Fallen, g: &mut Game, next, by| {
            now += by;
            g.gaze.next = next;
            f.tick(
                g,
                Some(false),
                || vec![friend(2, 5.0), friend(3, 50.0)],
                now,
            );
            g.view.map(|v| v.look[0])
        };
        assert_eq!(step(&mut f, &mut g, true, 20), Some(50.0));
        assert_eq!(step(&mut f, &mut g, true, 20), Some(50.0), "um toque só");
        step(&mut f, &mut g, false, 20);
        assert_eq!(step(&mut f, &mut g, true, 20), Some(5.0));
        // Ele também morreu: sobra o outro.
        f.others(&[2]);
        assert_eq!(step(&mut f, &mut g, false, LOST_MS), Some(50.0));
        f.others(&[2, 3]);
        step(&mut f, &mut g, false, 20);
        assert_eq!(step(&mut f, &mut g, false, LOST_MS), None);
        assert!(g.said.last().unwrap().contains("longe"));
    }

    #[test]
    fn the_world_beside_the_friend_is_wanted_from_the_fall_to_the_return() {
        let (mut f, mut g) = (Fallen::default(), Game::default());
        f.hold(&mut g, true);
        f.tick(&mut g, Some(true), || vec![friend(2, 5.0)], 0);
        assert_eq!(f.beside(), None, "de pé, o jogo já sabe onde ela está");
        f.tick(&mut g, Some(false), Vec::new, 10);
        f.tick(
            &mut g,
            Some(false),
            || vec![friend(3, 50.0), friend(2, 5.0)],
            20,
        );
        assert_eq!(
            (f.beside(), g.view),
            (Some([5.0, 0.0, 0.0]), None),
            "antes de a câmera ir"
        );
        // Assistindo, ele anda; depois some por um instante, e então ela passa para o outro.
        f.tick(&mut g, Some(false), || vec![friend(2, 9.0)], SAD_MS + 10);
        f.tick(&mut g, Some(false), || vec![friend(2, 90.0)], SAD_MS + 20);
        assert_eq!(f.beside(), Some([90.0, 0.0, 0.0]));
        f.tick(&mut g, Some(false), || vec![friend(3, 50.0)], SAD_MS + 40);
        assert_eq!(f.beside(), Some([90.0, 0.0, 0.0]), "ainda a mesma cena");
        f.tick(
            &mut g,
            Some(false),
            || vec![friend(3, 50.0)],
            SAD_MS + 40 + LOST_MS,
        );
        assert_eq!(f.beside(), Some([50.0, 0.0, 0.0]));
        f.release(&mut g, "casa");
        f.tick(&mut g, Some(true), Vec::new, 9_000);
        assert_eq!(f.beside(), None, "de volta");
        f.tick(&mut g, Some(false), Vec::new, 9_100);
        f.tick(&mut g, Some(false), || vec![friend(2, 5.0)], 9_200);
        f.tick(&mut g, None, Vec::new, 9_300);
        assert_eq!(f.beside(), None, "carregou outra partida");
    }

    #[test]
    fn nothing_is_watched_once_there_is_no_one_to_watch() {
        // Quem caiu e já assiste a um amigo.
        let watching = || {
            let (mut f, mut g) = (Fallen::default(), Game::default());
            f.hold(&mut g, true);
            f.tick(&mut g, Some(false), Vec::new, 0);
            for now in [SAD_MS, SAD_MS + 16] {
                f.tick(&mut g, Some(false), || vec![friend(2, 5.0)], now);
            }
            assert!(g.view.is_some());
            (f, g)
        };
        let later = SAD_MS + 32 + LOST_MS;
        // Ele saiu da sala, foi para longe ou a rede dele caiu.
        let (mut f, mut g) = watching();
        f.tick(&mut g, Some(false), Vec::new, later);
        assert_eq!(g.view, None, "ninguém à vista");
        // Ele caiu também.
        let (mut f, mut g) = watching();
        f.others(&[2]);
        f.tick(&mut g, Some(false), || vec![friend(2, 5.0)], later);
        assert_eq!(g.view, None, "o amigo caiu");
        // O jogo daqui foi ao menu ou carrega um save.
        let (mut f, mut g) = watching();
        f.tick(&mut g, None, Vec::new, later);
        assert_eq!(g.view, None, "carregando");
        // De pé outra vez, sem a sala mandar.
        let (mut f, mut g) = watching();
        f.tick(&mut g, Some(true), || vec![friend(2, 5.0)], later);
        assert_eq!(g.view, None, "de pé");
        // A sala acabou.
        let (mut f, mut g) = watching();
        f.hold(&mut g, false);
        assert_eq!(g.view, None, "sem sala");
    }

    #[test]
    fn the_camera_turns_by_hand_and_stops_at_walls() {
        let (mut f, mut g) = (Fallen::default(), Game::default());
        let now = dead(&mut f, &mut g);
        g.gaze.turn = [1.0, 0.0];
        f.tick(&mut g, Some(false), || vec![friend(2, 5.0)], now + 100);
        let view = g.view.unwrap();
        // Olhar para a direita leva a câmera para o outro lado: a frente dela passa a ter +X.
        assert!(view.eye[0] < 5.0 - 0.3, "{view:?}");
        g.gaze.turn = [0.0; 2];
        g.wall = Some(-1.0);
        f.tick(&mut g, Some(false), || vec![friend(2, 5.0)], now + 200);
        assert!(g.view.unwrap().eye[2] > -1.0);
    }

    #[test]
    fn a_rest_is_told_once_and_only_when_it_lasts() {
        let (mut f, mut g) = (Fallen::default(), Game::default());
        f.hold(&mut g, true);
        let tick = |f: &mut Fallen, g: &mut Game, place: Option<&str>, now| {
            g.resting = place.map(String::from);
            f.tick(g, Some(true), Vec::new, now)
        };
        assert!(tick(&mut f, &mut g, Some("a"), 0).is_empty());
        // O jogo só guardou a fogueira nova depois de sentar.
        assert!(tick(&mut f, &mut g, Some("b"), 500).is_empty());
        let told = News::Rested { place: "b".into() };
        assert_eq!(tick(&mut f, &mut g, Some("b"), 500 + REST_MS), [told]);
        assert!(tick(&mut f, &mut g, Some("b"), 5_000).is_empty());
        tick(&mut f, &mut g, None, 6_000);
        tick(&mut f, &mut g, Some("b"), 7_000);
        assert_eq!(tick(&mut f, &mut g, Some("b"), 8_000).len(), 1);
    }

    #[test]
    fn without_the_room_the_game_is_as_it_was() {
        let (mut f, mut g) = (Fallen::default(), Game::default());
        assert!(f.tick(&mut g, Some(false), Vec::new, 0).is_empty());
        f.tick(&mut g, Some(false), || vec![friend(2, 5.0)], 60_000);
        assert!(g.view.is_none() && g.held.is_empty() && g.released.is_empty());
        // A sala fecha com a pessoa morta: volta como no jogo.
        f.tick(&mut g, Some(true), Vec::new, 61_000);
        dead(&mut f, &mut g);
        f.hold(&mut g, false);
        assert_eq!((g.view, &g.released[..]), (None, &[String::new()][..]));
        assert_eq!(g.held.last(), Some(&false));
    }
}
