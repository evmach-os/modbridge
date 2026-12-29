//! A área em que cada um está. O jogo só carrega o lugar para onde leva alguém quando ouve qual é a área dele: cada jogo conta aos
//! outros onde a pessoa está, junto do que o corpo dela faz.

use std::cell::Cell;

use mb_re_types::db::Db;
use mb_re_types::engine::Object;
use mb_re_types::object::{function, some};
use mb_re_types::words::Words;

const AREA: &str = "a:";
const NAME: &str = "chainsaw.StageIdentifier";
/// Além disto o lugar pedido não é o de um amigo.
const NEAR_M: f32 = 12.0;

type Create = extern "system-unwind" fn(Object, Object) -> Object;
type Fill = extern "system-unwind" fn(Object, Object, i32);
type GetStatic = extern "system-unwind" fn(Object) -> Object;
type Ask = extern "system-unwind" fn(Object, Object, i32, *const Wish, i32);

/// O que se quer de uma área (`System.Nullable` de `EnvSceneStatus`), passado pelo endereço. Sem nada, o jogo volta a decidir.
#[repr(C)]
#[derive(Default)]
struct Wish {
    has: u8,
    status: i32,
}

const RUN: Wish = Wish { has: 1, status: 3 };
/// De quem é o pedido: o jogo segue o de número mais alto, e este não é o que ele usa enquanto se joga.
const OURS: i32 = 3;
const SCENES: &str = "chainsaw.EnvSceneManager";

pub struct Calls {
    words: Words,
    create: Create,
    fill: Fill,
    scenes: GetStatic,
    ask: Ask,
    /// A área que se pediu ao jogo para carregar.
    asked: Cell<Option<i32>>,
}

impl Calls {
    pub fn find(types: &Db) -> Result<Self, String> {
        let make = "CreateInstance";
        // SAFETY: as assinaturas são as que o banco diz, no formato do motor.
        unsafe {
            Ok(Self {
                words: Words::find(types)?,
                create: function(types, "System.Activator", make, &["System.Type"])?,
                fill: function(types, NAME, ".ctor", &["chainsaw.StageID"])?,
                scenes: function(types, SCENES, "get_Instance", &[])?,
                ask: function(types, SCENES, "requestToChangeStatus", &[])?,
                asked: Cell::new(None),
            })
        }
    }

    /// O jogo carrega esta área, com a pessoa parada onde está. `None` = volta a escolher sozinho.
    pub fn load(&self, c: Object, area: Option<i32>) {
        if self.asked.get() == area {
            return;
        }
        let Some(scenes) = some((self.scenes)(c)) else {
            return;
        };
        if let Some(before) = self.asked.replace(area) {
            (self.ask)(c, scenes, before, &Wish::default(), OURS);
        }
        if let Some(area) = area {
            (self.ask)(c, scenes, area, &RUN, OURS);
        }
    }

    /// A área, como o jogo a recebe. Só vale até o fim da etapa.
    pub fn name(&self, c: Object, area: i32) -> Option<Object> {
        let made = some((self.create)(c, self.words.class(c, NAME)?))?;
        (self.fill)(c, made, area);
        Some(made)
    }
}

pub fn write(area: i32) -> String {
    format!("{AREA}{area}")
}

/// O texto vem de outro computador: só um número com cara de área passa.
pub fn read(text: &str) -> Option<i32> {
    let said = text.split(' ').find_map(|p| p.strip_prefix(AREA))?;
    (said.parse().ok()).filter(|area| (10_000..1_000_000).contains(area))
}

/// Onde está cada amigo, e a área, de quem já a disse.
pub type Friends = [([f32; 3], Option<i32>)];

/// Há um amigo neste lugar?
pub fn is_theirs(place: [f32; 3], friends: &Friends) -> bool {
    friends.iter().any(|(at, _)| far(*at, place) <= NEAR_M)
}

fn far(a: [f32; 3], b: [f32; 3]) -> f32 {
    (a[0] - b[0]).hypot(a[2] - b[2])
}

/// A área do amigo que está mais perto deste lugar.
pub fn of(place: [f32; 3], friends: &Friends) -> Option<i32> {
    let near = (friends.iter()).filter_map(|(at, area)| Some((far(*at, place), (*area)?)));
    let near = near.filter(|(far, _)| *far <= NEAR_M);
    near.min_by(|a, b| a.0.total_cmp(&b.0))
        .map(|(_, area)| area)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_area_goes_with_what_the_body_does() {
        let said = format!("0:1000.160.0.0.0 d:7 {}", write(45_984));
        assert_eq!(read(&said), Some(45_984));
        assert!(
            !super::super::moves::read(&said).is_empty(),
            "os movimentos continuam lá"
        );
        for bad in ["", "a:", "a:x", "a:-1", "a:7", "a:99999999999"] {
            assert_eq!(read(bad), None, "{bad}");
        }
    }

    #[test]
    fn a_place_has_the_area_of_the_friend_beside_it() {
        let friends = [
            ([0.0; 3], Some(40_100)),
            ([8.0, 0.0, 0.0], Some(40_200)),
            ([90.0, 0.0, 0.0], None),
        ];
        assert_eq!(of([6.0, 3.0, 0.0], &friends), Some(40_200));
        assert_eq!(of([50.0, 0.0, 0.0], &friends), None);
        // Sem a área ainda, é o lugar de um amigo do mesmo jeito: ninguém vai antes de haver chão.
        assert!(of([90.0; 3], &friends).is_none());
        assert!(is_theirs([90.0, 0.0, 1.0], &friends));
        assert!(!is_theirs([50.0, 0.0, 0.0], &friends));
    }
}
