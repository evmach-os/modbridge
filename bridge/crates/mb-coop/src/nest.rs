//! De onde nasce um inimigo do mapa. O jogo pode pôr a ficha dele noutro lugar, e mudar o que ele faz e usa, antes de o autorizar a nascer:
//! um reforço que surge longe da câmera, um bicho que sai de um corpo. O número sozinho não diz nada disso: quem pede a um amigo que ele
//! nasça lá também manda como a ficha estava naquele instante.

use mb_shim::link::string_value;
use mb_shim::v1::{CoopBirth, Value, ValueList, value::Kind};

use crate::spot::{Ground, loaded};

/// O texto que só o jogo entende não passa disto.
const SHEET_MAX: usize = 256;
const PLACE_MAX: usize = 64;
/// Fora disto não é um lugar de nenhum mapa.
const FAR_M: f32 = 1_000_000.0;
/// A ficha daqui já está ali: não há o que conferir.
const SAME_M: f32 = 0.5;

/// Como a ficha estava quando o jogo o autorizou a nascer.
#[derive(Clone, Debug, Default, PartialEq, serde::Serialize, serde::Deserialize)]
pub struct Nest {
    pub at: [f32; 3],
    /// Em graus do contrato.
    pub yaw: f32,
    /// O lugar dele, no nome de [`crate::Engine::places`]. Vazio = não se sabe.
    pub place: String,
    /// O resto da ficha, num texto que só este mesmo jogo entende.
    pub sheet: String,
}

impl Nest {
    /// Para a leitura do inimigo (`extra["birth"]`) e para o evento `coop.stray`: x, y, z, giro, lugar e ficha.
    pub fn value(&self) -> Value {
        let number = |n: f32| Value {
            kind: Some(Kind::DoubleValue(n.into())),
        };
        let [x, y, z] = self.at;
        let mut values: Vec<_> = [x, y, z, self.yaw].map(number).into();
        values.extend([&self.place, &self.sheet].map(|t| string_value(t)));
        Value {
            kind: Some(Kind::ListValue(ValueList { values })),
        }
    }

    /// O que veio de um amigo. `None` = estragado: vale a ficha daqui.
    pub fn read(from: &CoopBirth) -> Option<Self> {
        let at = from.position.as_ref()?;
        let at = [at.x, at.y, at.z].map(|n| n as f32);
        let fine = at.iter().all(|n| n.abs() < FAR_M)
            && from.yaw.is_finite()
            && from.place.len() <= PLACE_MAX
            && from.sheet.len() <= SHEET_MAX;
        fine.then(|| Self {
            at,
            yaw: from.yaw,
            place: from.place.clone(),
            sheet: from.sheet.clone(),
        })
    }

    /// Ele cabe aqui agora? O lugar tem de estar carregado, com chão embaixo. `own` = onde a ficha daqui está.
    pub fn fits(
        &self,
        places: &[String],
        ground: Option<&dyn Ground>,
        own: Option<[f32; 3]>,
    ) -> bool {
        let open = self.place.is_empty() || places.is_empty() || places.contains(&self.place);
        let near = |own: [f32; 3]| (0..3).all(|i| (own[i] - self.at[i]).abs() < SAME_M);
        open && (own.is_some_and(near) || ground.is_none_or(|g| loaded(g, self.at)))
    }
}

#[cfg(test)]
mod tests {
    use mb_shim::v1::Vec3;

    use super::*;

    struct Floor;
    impl Ground for Floor {
        /// Só há chão, na altura 0, com x abaixo de 100.
        fn hit(&self, from: [f32; 3], to: [f32; 3]) -> Option<[f32; 3]> {
            let crosses = from[1] >= 0.0 && to[1] <= 0.0 && from[0] < 100.0;
            crosses.then_some([from[0], 0.0, from[2]])
        }
    }

    fn birth(x: f32) -> Nest {
        Nest {
            at: [x, 0.5, 3.0],
            yaw: 90.0,
            place: "praça".into(),
            sheet: "role:1".into(),
        }
    }

    #[test]
    fn a_place_not_loaded_or_without_floor_waits() {
        let here = ["praça".to_string()];
        assert!(birth(5.0).fits(&here, Some(&Floor), None));
        assert!(!birth(200.0).fits(&here, Some(&Floor), None), "sem chão");
        assert!(!birth(5.0).fits(&["igreja".into()], Some(&Floor), None));
        // A ficha daqui já está ali: foi o mapa que a pôs.
        assert!(birth(200.0).fits(&here, Some(&Floor), Some([200.2, 0.5, 3.0])));
        assert!(birth(200.0).fits(&[], None, None), "o jogo não sabe dizer");
    }

    #[test]
    fn what_comes_broken_is_not_used() {
        let from = |x: f64, sheet: &str| CoopBirth {
            position: Some(Vec3 { x, y: 0.5, z: 3.0 }),
            yaw: 90.0,
            place: "praça".into(),
            sheet: sheet.into(),
        };
        assert_eq!(Nest::read(&from(5.0, "role:1")), Some(birth(5.0)));
        assert_eq!(Nest::read(&from(f64::NAN, "")), None);
        assert_eq!(Nest::read(&from(1e9, "")), None);
        assert_eq!(Nest::read(&from(5.0, &"x".repeat(257))), None);
        assert_eq!(Nest::read(&CoopBirth::default()), None);
    }
}
