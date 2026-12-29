//! O corpo do personagem vai atrás de quem anda pela sala.
//!
//! O jogo só anda pelo analógico: quem dá um passo de verdade leva os olhos, e o corpo fica. Aqui, passando de uma folga, o personagem
//! anda até ela com as próprias pernas, e por isso para nas paredes. O que ele anda sai da conta da cabeça, e a vista não se mexe.

use std::time::{Duration, Instant};

use mb_vr::math::{Quat, Vec3};

/// Mais longe que isto, em metros, ele vai atrás; mais perto que o outro, chegou.
const FAR: f32 = 0.25;
const NEAR: f32 = 0.1;
/// Depois do último pedido ele ainda anda um pouco: conta até parar, no máximo por este tempo.
const COAST: Duration = Duration::from_secs(2);
/// Parado: menos que isto, em metros por segundo, por este tempo.
const STILL: f32 = 0.05;
const RESTS: Duration = Duration::from_millis(150);
/// Parado, ele ainda troca o pé e gira no lugar: até este tanto a vista não vai junto. Mais que isso, algo o leva (uma plataforma), e ela
/// vai.
const SHUFFLE: f32 = 0.2;
/// O corpo é desenhado embaixo da cabeça até esta distância de onde ele pisa; daí em diante, uma parede o segura.
const UNDER: f32 = 0.6;
/// Sem chegar mais perto por este tempo, há algo no caminho.
const STUCK: Duration = Duration::from_millis(600);
const CLOSER: f32 = 0.03;
/// Num quadro ninguém anda tanto: a vista foi centralizada, ou o personagem foi levado a outro lugar.
const JUMP: f32 = 0.3;

#[derive(Debug, Default, Clone, Copy)]
pub struct Stroll {
    /// O que ele já andou por ela, no espaço do headset.
    taken: Vec3,
    last: Option<(Vec3, Vec3)>,
    going: bool,
    /// Ainda conta o que ele anda, até aqui.
    counts: Option<Instant>,
    at: Option<Instant>,
    /// Desde quando está parado.
    rests: Option<Instant>,
    /// Parou depois de andar pelo analógico.
    settled: bool,
    /// Quanto saiu do lugar sem ninguém pedir.
    shuffled: Vec3,
    /// O mais perto que chegou, e quando.
    best: Option<(f32, Instant)>,
    /// Onde a cabeça estava quando algo o barrou.
    barred: Option<Vec3>,
}

/// Só no chão: a altura é da pessoa.
fn flat(v: Vec3) -> Vec3 {
    Vec3::new(v.x, 0.0, v.z)
}

impl Stroll {
    pub const fn new() -> Self {
        Self {
            taken: Vec3::ZERO,
            last: None,
            going: false,
            counts: None,
            at: None,
            rests: None,
            settled: false,
            shuffled: Vec3::ZERO,
            best: None,
            barred: None,
        }
    }

    /// O quanto tirar do lugar da cabeça, no espaço do headset.
    pub fn taken(&self) -> Vec3 {
        self.taken
    }

    /// Quanto desenhar o corpo fora de onde ele pisa, no espaço do headset, para a pessoa o ver sempre embaixo da cabeça.
    pub fn under(&self, head: Vec3) -> Vec3 {
        let away = flat(head) - self.taken;
        away * (UNDER / away.length().max(UNDER))
    }

    /// Uma vez por quadro. `head` = a cabeça no espaço do headset; `front` = a frente dele no mundo; `body` = onde o personagem pisa. O
    /// mundo vem nos eixos do headset, em metros. `free` = a pessoa não está andando pelo analógico, e o jogo não move o corpo sozinho.
    /// Devolve para onde o personagem deve andar, no mundo.
    pub fn step(
        &mut self,
        head: Vec3,
        front: Quat,
        body: Vec3,
        free: bool,
        now: Instant,
    ) -> Option<Vec3> {
        let (head, body) = (flat(head), flat(body));
        let (old_head, old_body) = self.last.replace((head, body)).unwrap_or((head, body));
        if (head - old_head).length() > JUMP {
            self.taken = Vec3::ZERO;
            self.stop();
        }
        let walked = body - old_body;
        let dt = (self.at.replace(now)).map_or(0.0, |at| (now - at).as_secs_f32());
        if walked.length() > STILL * dt {
            self.rests = None;
        } else {
            self.rests.get_or_insert(now);
        }
        let rested = self.rests.is_some_and(|since| now - since >= RESTS);
        self.counts = self.counts.filter(|until| now < *until && !rested);
        if free && walked.length() < JUMP {
            let mut ours = self.counts.is_some();
            if ours {
                self.shuffled = Vec3::ZERO;
            } else if self.settled {
                let shuffled = self.shuffled + walked;
                ours = shuffled.length() < SHUFFLE;
                self.shuffled = shuffled;
            }
            if ours {
                self.taken = self.taken + front.conjugate().rotate(walked);
            }
            // Quem soltou o analógico ainda desliza, e a vista com ele.
            self.settled |= rested;
        }
        let away = head - self.taken;
        let far = away.length();
        if !free {
            self.stop();
            return None;
        }
        if self
            .barred
            .is_some_and(|at| (head - at).length() > FAR * 0.5)
        {
            self.barred = None;
        }
        if !self.going {
            self.going = far > FAR && self.barred.is_none();
            self.best = None;
        } else if far < NEAR {
            self.going = false;
        }
        if !self.going {
            return None;
        }
        match self.best {
            Some((best, since)) if far > best - CLOSER => {
                if now - since > STUCK {
                    self.going = false;
                    self.barred = Some(head);
                    return None;
                }
            }
            _ => self.best = Some((far, now)),
        }
        self.counts = Some(now + COAST);
        Some(front.rotate(away) * (1.0 / far))
    }

    fn stop(&mut self) {
        (self.going, self.counts, self.best) = (false, None, None);
        (self.settled, self.shuffled) = (false, Vec3::ZERO);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const FRAME: Duration = Duration::from_millis(11);

    /// Anda como um personagem de jogo: 1,4 m/s, e demora a parar. `wall` = não passa deste x.
    struct Game {
        stroll: Stroll,
        body: Vec3,
        speed: Vec3,
        wall: f32,
        now: Instant,
        pushed: u32,
    }

    impl Game {
        fn new() -> Self {
            Self {
                stroll: Stroll::new(),
                body: Vec3::new(5.0, 0.0, 5.0),
                speed: Vec3::ZERO,
                wall: f32::INFINITY,
                now: Instant::now(),
                pushed: 0,
            }
        }

        /// Os olhos no mundo, depois deste quadro.
        fn frame(&mut self, head: Vec3, front: Quat, free: bool) -> Vec3 {
            self.now += FRAME;
            let way = self.stroll.step(head, front, self.body, free, self.now);
            self.pushed += u32::from(way.is_some());
            let eyes = self.body + front.rotate(head - self.stroll.taken());
            self.speed = self.speed.lerp(way.unwrap_or(Vec3::ZERO) * 1.4, 0.15);
            self.body = self.body + self.speed * FRAME.as_secs_f32();
            self.body.x = self.body.x.min(self.wall);
            eyes
        }
    }

    #[test]
    fn the_body_catches_up_and_the_view_stays() {
        for front in [0.0, 1.0, -2.5].map(Quat::from_yaw) {
            let mut game = Game::new();
            let head = Vec3::new(0.3, 1.6, -0.5);
            // O passo leva meio segundo.
            for i in 1..=45 {
                game.frame(head * (i as f32 / 45.0), front, true);
            }
            let start = game.frame(head, front, true);
            let shown = game.body + front.rotate(game.stroll.under(head));
            assert!(flat(shown - start).length() < 0.03, "{shown:?} {start:?}");
            let far = Vec3::new(5.0, 1.6, 0.0);
            assert!((game.stroll.under(far).length() - UNDER).abs() < 0.001);
            for _ in 0..200 {
                let eyes = game.frame(head, front, true);
                assert!(flat(eyes - start).length() < 0.03, "{eyes:?} {start:?}");
            }
            let away = flat(game.body - start).length();
            assert!(away < 0.2, "{away}");
        }
    }

    #[test]
    fn a_long_glide_or_a_turn_in_place_does_not_drag_the_view() {
        let mut game = Game::new();
        let head = Vec3::new(0.0, 1.6, -0.6);
        for i in 1..=45 {
            game.frame(head * (i as f32 / 45.0), Quat::IDENTITY, true);
        }
        let start = game.frame(head, Quat::IDENTITY, true);
        for _ in 0..300 {
            game.frame(head, Quat::IDENTITY, true);
        }
        // Ele troca o pé, 12 cm.
        for _ in 0..30 {
            game.body.x += 0.004;
            let eyes = game.frame(head, Quat::IDENTITY, true);
            assert!(flat(eyes - start).length() < 0.03, "{eyes:?} {start:?}");
        }
        // Uma plataforma o leva: a vista vai junto, menos aquele tanto.
        for _ in 0..200 {
            game.body.z += 0.01;
            game.frame(head, Quat::IDENTITY, true);
        }
        let eyes = game.frame(head, Quat::IDENTITY, true);
        assert!(flat(eyes - start).length() > 1.7, "{eyes:?} {start:?}");
    }

    #[test]
    fn a_wall_or_a_small_move_leaves_it_alone() {
        let mut game = Game::new();
        for _ in 0..100 {
            game.frame(Vec3::new(0.2, 1.6, 0.0), Quat::IDENTITY, true);
        }
        assert_eq!(game.pushed, 0);
        // Contra a parede ele tenta um pouco, e para.
        game.wall = 5.0;
        for x in 0..300 {
            let x = 0.2 + (x as f32 * 0.01).min(0.4);
            game.frame(Vec3::new(x, 1.6, 0.0), Quat::IDENTITY, true);
        }
        let tried = game.pushed;
        assert!(tried > 0 && tried < 200, "{tried}");
        for _ in 0..100 {
            game.frame(Vec3::new(0.6, 1.6, 0.0), Quat::IDENTITY, true);
        }
        assert_eq!(game.pushed, tried);
    }

    #[test]
    fn walking_by_the_stick_or_centering_the_view_counts_nothing() {
        let mut game = Game::new();
        let head = Vec3::new(0.0, 1.6, -0.6);
        for _ in 0..50 {
            game.frame(head, Quat::IDENTITY, false);
            game.body.x += 0.015;
        }
        assert_eq!((game.stroll.taken(), game.pushed), (Vec3::ZERO, 0));
        for _ in 0..150 {
            game.frame(head, Quat::IDENTITY, true);
        }
        assert!(game.stroll.taken().z < -0.4);
        game.frame(Vec3::new(0.0, 1.6, 0.0), Quat::IDENTITY, true);
        assert_eq!(game.stroll.taken(), Vec3::ZERO);
    }
}
