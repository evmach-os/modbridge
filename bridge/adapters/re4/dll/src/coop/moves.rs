//! Os movimentos de um corpo deste jogo. Ler, contar e tocar é do compartilhado (`mb_re_types::layers`); aqui fica como achar a animação de
//! um personagem, e o que só este jogo tem.

use mb_re_types::db::Db;
use mb_re_types::engine::Object;
pub use mb_re_types::layers::{Move, Playing, Seen, Tracker, from_number, number, read, write};
use mb_re_types::object::{function, some};

type Get = extern "system-unwind" fn(Object, Object) -> Object;
type Do = extern "system-unwind" fn(Object, Object);
type Switch = extern "system-unwind" fn(Object, Object, bool);

/// Parado de pé (`cha0_general`), o de quem ainda não disse nada.
pub const STANDING: &str = "0:1000.160.0.0.0";
/// Agachado, o de quem caiu.
pub const DOWN: &str = "0:1000.1160.0.0.0";

pub struct Calls {
    layers: mb_re_types::layers::Calls,
    updater: Get,
    motion: Get,
    fsm: Get,
    enable: Switch,
    build: Do,
}

impl Calls {
    pub fn find(types: &Db) -> Result<Self, String> {
        const BODY: &str = "chainsaw.CharacterBodyUpdater";
        // SAFETY: as assinaturas são as que o banco diz, no formato do motor.
        unsafe {
            Ok(Self {
                layers: mb_re_types::layers::Calls::find(types)?,
                updater: function(types, "chainsaw.CharacterContext", "get_BodyUpdater", &[])?,
                motion: function(types, BODY, "get_Motion", &[])?,
                fsm: function(types, BODY, "get_MotionFsm", &[])?,
                enable: function(types, "via.motion.MotionFsm2", "set_Enabled", &[])?,
                build: function(types, BODY, "setupMotionJackLayer", &[])?,
            })
        }
    }

    fn motion_of(&self, c: Object, who: Object) -> Option<Object> {
        some((self.motion)(c, some((self.updater)(c, who))?))
    }

    /// O que as `most` primeiras camadas de alguém tocam.
    pub fn seen(&self, c: Object, who: Object, most: u32) -> Vec<Seen> {
        let motion = self.motion_of(c, who);
        motion.map_or_else(Vec::new, |m| self.layers.seen(c, m, most))
    }

    /// Um policial nasce com uma camada só; o jogo sabe criar mais cinco, e nelas tocam os braços: mira, faca, recarga.
    pub fn complete(&self, c: Object, who: Object) {
        let count = (self.motion_of(c, who)).map_or(0, |m| self.layers.layers(c, m));
        if count == 1
            && let Some(updater) = some((self.updater)(c, who))
        {
            (self.build)(c, updater);
        }
    }

    /// A inteligência do jogo volta a escolher os movimentos dele, ou deixa de escolher.
    pub fn think(&self, c: Object, who: Object, on: bool) {
        let fsm = some((self.updater)(c, who)).and_then(|u| some((self.fsm)(c, u)));
        if let Some(fsm) = fsm {
            (self.enable)(c, fsm, on);
        }
    }

    /// Toca em `who` o que falta de `wanted`. `lender` tem os bancos da arma na mão, que o corpo de um amigo não carrega.
    pub fn play(
        &self,
        c: Object,
        who: Object,
        playing: &mut Playing,
        wanted: &[Move],
        lender: Option<Object>,
    ) {
        if let Some(motion) = self.motion_of(c, who) {
            let lender = lender.and_then(|l| self.motion_of(c, l));
            (self.layers).play(c, motion, playing, wanted, lender);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn standing_and_down_can_be_read() {
        assert!(!read(STANDING).is_empty() && !read(DOWN).is_empty());
    }
}
