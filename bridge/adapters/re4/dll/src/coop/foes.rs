//! Os inimigos de quem hospeda, no jogo de quem entrou: o lugar e os movimentos são os de lá. Quando a pessoa daqui acerta um, ele reage
//! por um instante como o jogo manda, e quando a notícia para de vir ele volta a ser do jogo.
//!
//! Corpo a corpo com a pessoa daqui, quem luta é o jogo daqui: agarrar, ferir e se soltar só existem inteiros nele.

use std::collections::HashMap;
use std::time::Instant;

use mb_coop::{Lead, Pose, Twin};

use super::moves::{self, Move, Playing};
use crate::link::{Being, Is, Remake};

#[derive(Default)]
struct Foe {
    twin: Twin,
    wanted: Option<Move>,
    playing: Playing,
}

#[derive(Default)]
pub struct Foes(HashMap<u32, Foe>);

impl Foes {
    /// O jogo de quem hospeda é que manda neste.
    pub fn knows(&self, id: u32) -> bool {
        self.0.contains_key(&id)
    }

    pub fn guide(&mut self, id: u32, pose: &Pose) {
        let foe = self.0.entry(id).or_default();
        foe.twin.guide(*pose, Instant::now());
    }

    pub fn play(&mut self, id: u32, which: u32) {
        self.0.entry(id).or_default().wanted = Some(moves::from_number(which));
    }

    /// A vida dele mudou por ordem da sala: não é um tiro daqui, e quem morre morre pelo jogo.
    pub fn told(&mut self, id: u32, health: i32) {
        if let Some(foe) = self.0.get_mut(&id) {
            foe.twin.told(health);
        }
    }

    /// Um quadro. `me` é quem joga aqui, se estiver de pé; `friends`, onde estão os amigos.
    pub fn step(
        &mut self,
        game: &Remake,
        all: &[Being],
        me: Option<&Being>,
        friends: &[[f32; 3]],
        calls: &moves::Calls,
        put: impl Fn(&Being, &Pose),
    ) {
        let (c, now) = (game.context(), Instant::now());
        self.0.retain(|id, foe| {
            let Some(b) = all.iter().find(|b| b.code == *id && b.is == Is::Foe) else {
                // Longe daqui ele não é lido; a notícia é que diz se ainda existe.
                return foe.twin.is_shared(now);
            };
            let life = game.life(b).map_or(0, |l| l[0]);
            let at = game.place(b).0;
            let mine = me.map(|me| game.place(me).0);
            match foe.twin.step(at, life, mine, friends, now) {
                Lead::Host(pose) => put(b, &pose),
                Lead::Here {
                    now_free,
                    now_fights,
                } => {
                    if now_free {
                        calls.think(c, b.who, true);
                        foe.playing = Playing::default();
                    }
                    if let Some(me) = me.filter(|_| now_fights) {
                        game.point_out(b, me);
                    }
                    return life > 0 && foe.twin.is_shared(now);
                }
            }
            // Até se saber o que ele faz lá, os movimentos são os daqui.
            if let Some(wanted) = foe.wanted {
                calls.think(c, b.who, false);
                calls.play(c, b.who, &mut foe.playing, &[wanted], None);
            }
            true
        });
    }

    /// Fim da sala: todos voltam a ser do jogo.
    pub fn end(&mut self, game: &Remake, all: &[Being], calls: &moves::Calls) {
        for (id, _) in self.0.drain() {
            if let Some(b) = all.iter().find(|b| b.code == id) {
                calls.think(game.context(), b.who, true);
            }
        }
    }
}
