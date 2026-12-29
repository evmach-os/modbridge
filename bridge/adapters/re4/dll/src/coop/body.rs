//! O corpo de um amigo: um dos personagens que o jogo usa nas cenas, que não decide nada. O jogo cria, veste e desenha; aqui vão o lugar, o
//! giro e o movimento, que é um dos de quem joga.

use std::time::{Duration, Instant};

use mb_coop::{Look, Pose, choose};
use mb_re_types::db::Db;
use mb_re_types::engine::Object;
use mb_re_types::object::{Four, function, some};

use super::moves::{self, Move, Playing};
use super::{Tools, weapon};
use crate::link::turn;

type Get = extern "system-unwind" fn(Object, Object) -> Object;
type Is = extern "system-unwind" fn(Object, Object) -> bool;
type Switch = extern "system-unwind" fn(Object, Object, bool);
type Place = extern "system-unwind" fn(Object, Object, *const Four);

/// O id, o nome e a ficha do jogo que cria cada um.
const LOOKS: [(&str, &str, &str); 2] = [
    (
        "policial-motorista",
        "Policial motorista",
        "chainsaw.Ch2b1z0SpawnParam",
    ),
    (
        "policial-passageiro",
        "Policial do passageiro",
        "chainsaw.Ch2b0z0SpawnParam",
    ),
];

/// A primeira é a do herói, que ainda não sabemos vestir em outra pessoa: vira a do primeiro policial.
pub fn looks() -> Vec<Look> {
    let hero = Look::new("leon", "Leon");
    let all = LOOKS.iter().map(|(id, name, _)| Look::new(id, name));
    std::iter::once(hero).chain(all).collect()
}

pub fn sheet(look: &str) -> &'static str {
    let looks = looks();
    let id = choose(&looks, look).map_or("", |l| &l.id);
    let found = LOOKS.iter().find(|l| l.0 == id);
    found.unwrap_or(&LOOKS[0]).2
}

/// A ficha de um tipo de personagem: `ch1_c0z0` é criado pela `Ch1c0z0SpawnParam`.
pub fn sheet_of(kind: &str) -> Option<String> {
    let (family, rest) = kind.strip_prefix("ch")?.split_once('_')?;
    let plain = |t: &str| !t.is_empty() && t.chars().all(|c| c.is_ascii_alphanumeric());
    (plain(family) && plain(rest)).then(|| format!("chainsaw.Ch{family}{rest}SpawnParam"))
}

pub struct Doing {
    pub aiming: bool,
    pub shooting: bool,
    /// Joga uma granada, ou luta de faca ou chute.
    pub attacking: bool,
    pub crouched: bool,
}

impl Calls {
    /// Leva um corpo ao lugar e ao giro de uma pose.
    pub fn put(&self, c: Object, body: Object, pose: &Pose) -> Option<()> {
        let spot = some((self.transform)(c, body))?;
        let [x, y, z] = pose.at;
        (self.place)(c, spot, &Four([x, y, z, 0.0]));
        (self.turn)(c, spot, &turn(pose.yaw));
        Some(())
    }

    /// O mesmo, com o personagem dono do corpo.
    pub fn put_who(&self, c: Object, who: Object, pose: &Pose) -> Option<()> {
        self.put(c, some((self.body)(c, who))?, pose)
    }

    pub fn body_of(&self, c: Object, who: Object) -> Option<Object> {
        some((self.body)(c, who))
    }
}

pub struct Calls {
    aiming: Is,
    shooting: Is,
    throwing: Is,
    fighting: Is,
    crouched: Is,
    body: Get,
    transform: Get,
    draw: Switch,
    place: Place,
    turn: Place,
}

impl Calls {
    pub fn find(types: &Db) -> Result<Self, String> {
        const PLAYER: &str = "chainsaw.PlayerBaseContext";
        const SPOT: &str = "via.Transform";
        // SAFETY: as assinaturas são as que o banco diz, no formato do motor.
        unsafe {
            Ok(Self {
                aiming: function(types, PLAYER, "get_IsHolding", &[])?,
                shooting: function(types, PLAYER, "get_IsShooting", &[])?,
                throwing: function(types, PLAYER, "get_IsThrowing", &[])?,
                fighting: function(types, PLAYER, "get_IsCombating", &[])?,
                crouched: function(types, PLAYER, "get_IsCrouch", &[])?,
                body: function(
                    types,
                    "chainsaw.CharacterContext",
                    "get_BodyGameObject",
                    &[],
                )?,
                transform: function(types, "via.GameObject", "get_Transform", &[])?,
                draw: function(types, "via.GameObject", "set_DrawSelf", &[])?,
                place: function(types, SPOT, "set_Position", &[])?,
                turn: function(types, SPOT, "set_Rotation", &[])?,
            })
        }
    }

    pub fn doing(&self, c: Object, me: Object) -> Doing {
        Doing {
            aiming: (self.aiming)(c, me),
            shooting: (self.shooting)(c, me),
            attacking: (self.throwing)(c, me) || (self.fighting)(c, me),
            crouched: (self.crouched)(c, me),
        }
    }
}

/// De quanto em quanto tempo tentar de novo uma arma que o jogo ainda não carregou.
const AGAIN: Duration = Duration::from_secs(2);
/// A sala repete a cada quadro que o amigo está caído: sem ouvir isso por este tempo, ele se levantou.
const RISE: Duration = Duration::from_millis(300);
/// Sem lugar novo por este tempo (longe demais, ou sem sinal), o corpo some até o amigo voltar.
const HIDE: Duration = Duration::from_secs(2);
/// Tiros que chegam juntos, depois de uma falha da rede, não saem todos.
const MOST_SHOTS: u32 = 2;

#[derive(Default)]
pub struct Body {
    pub pose: Pose,
    /// Quando se ouviu pela última vez que ele está caído, e onde ele está.
    fell: Option<Instant>,
    guided: Option<Instant>,
    hidden: bool,
    wanted: Vec<Move>,
    /// As portas que ele abriu no jogo dele e ainda estão abertas lá.
    pub doors: Vec<u32>,
    pub area: Option<i32>,
    playing: Playing,
    hand: Option<i32>,
    /// O que está na mão do corpo, e quando se tentou pôr.
    armed: Option<i32>,
    tried: Option<Instant>,
    /// Os tiros dele que ainda não apareceram aqui.
    shots: u32,
    /// Já se disse que o tiro dele saiu sem som ou sem clarão.
    mute: bool,
}

impl Body {
    pub fn new(pose: Pose) -> Self {
        Self {
            pose,
            wanted: moves::read(moves::STANDING),
            ..Self::default()
        }
    }

    /// Os movimentos do amigo no jogo dele, a partir de agora.
    pub fn ask(&mut self, what: &str) {
        self.doors = super::things::doors_in(what);
        self.area = super::area::read(what).or(self.area);
        let all = moves::read(what);
        if !all.is_empty() {
            self.wanted = all;
        }
    }

    pub fn equip(&mut self, hand: &str) {
        self.hand = weapon::number(hand);
        self.tried = None;
    }

    pub fn shoot(&mut self) {
        self.shots = (self.shots + 1).min(MOST_SHOTS);
    }

    pub fn fall(&mut self) {
        self.fell = Some(Instant::now());
    }

    /// Está caído no jogo dele?
    pub fn is_down(&self) -> bool {
        self.fell.is_some_and(|at| at.elapsed() < RISE)
    }

    pub fn guide(&mut self, pose: Pose) {
        (self.pose, self.guided) = (pose, Some(Instant::now()));
    }

    /// Um quadro. `me` é quem joga aqui, que empresta os movimentos e o modelo das armas.
    pub fn follow(&mut self, c: Object, all: &Tools, me: Object, who: Object) -> Option<()> {
        let body = some((all.body.body)(c, who))?;
        all.body.put(c, body, &self.pose)?;
        let hidden = self.guided.is_some_and(|at| at.elapsed() >= HIDE);
        if hidden != self.hidden {
            (all.body.draw)(c, body, !hidden);
            self.hidden = hidden;
        }
        all.moves.think(c, who, false);
        all.moves.complete(c, who);
        let down = self.is_down().then(|| moves::read(moves::DOWN));
        let wanted = down.as_deref().unwrap_or(&self.wanted);
        (all.moves).play(c, who, &mut self.playing, wanted, Some(me));
        let waited = self.tried.is_none_or(|at| at.elapsed() >= AGAIN);
        if self.hand != self.armed && waited {
            self.tried = Some(Instant::now());
            match self.hand {
                Some(id) => all.weapon.give(c, me, body, id)?,
                None => all.weapon.drop(c, body),
            }
            self.armed = self.hand;
        }
        if self.shots > 0 && !hidden {
            self.shots -= 1;
            let [heard, seen] = all.weapon.fire(c, me, body, self.armed?)?;
            if (heard, seen) != (true, true) && !std::mem::replace(&mut self.mute, true) {
                super::tell(&format!("tiro do amigo: som {heard}, clarão {seen}"));
            }
        }
        Some(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn everyone_who_joins_is_a_policeman() {
        assert_eq!(sheet(""), LOOKS[0].2);
        assert_eq!(sheet("mod:x"), LOOKS[0].2);
        assert_eq!(sheet("policial-passageiro"), LOOKS[1].2);
    }

    #[test]
    fn a_body_keeps_the_last_moves_it_understood() {
        let mut b = Body::new(Pose::default());
        assert_eq!(moves::write(&b.wanted), moves::STANDING);
        b.ask("0:1.2.0.0.0");
        b.ask("não entendo");
        assert_eq!(b.wanted[0].id, 2);
        b.fall();
        assert!(b.is_down());
        b.fell = Instant::now().checked_sub(RISE);
        assert!(!b.is_down(), "a sala parou de dizer que caiu");
        assert_eq!(b.wanted[0].id, 2, "e volta ao que o amigo faz");
        b.equip("wp4100");
        assert_eq!(b.hand, Some(4100));
        (0..9).for_each(|_| b.shoot());
        assert_eq!(b.shots, MOST_SHOTS, "sem uma rajada atrasada");
    }

    #[test]
    fn a_kind_names_its_sheet() {
        let sheet = sheet_of("ch1_c0z0");
        assert_eq!(sheet.as_deref(), Some("chainsaw.Ch1c0z0SpawnParam"));
        assert_eq!(sheet_of("ch1_c0z0.X"), None);
        assert_eq!(sheet_of("Invalid"), None);
    }
}
