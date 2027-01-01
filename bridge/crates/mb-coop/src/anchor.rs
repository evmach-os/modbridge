//! O movimento preso a um ponto do mundo: subir a escada, puxar a alavanca, abrir o baú, sentar na fogueira. O jogo leva a pessoa ao lugar e
//! à direção exatos antes de começar; o corpo dela no outro jogo vem uns quadros atrás, e o faria de onde estivesse, de lado ou de costas.
//!
//! Por isso o movimento ([`crate::Someone::fixed`]) vai com o lugar e a direção de quem o faz, e o corpo é posto ali antes de o repetir. O
//! jogo ainda pode estar levando a pessoa ao ponto quando o movimento começa: nesse começo, o ponto vai de novo quando muda.

use crate::Someone;

const MARK: &str = " at:";
/// Quanto o jogo leva para acabar de pôr a pessoa no ponto, e de quanto em quanto tempo se conta.
const SETTLES_MS: i64 = 700;
const AGAIN_MS: i64 = 60;
/// Mais perto que isto do ponto, o corpo já está certo: mexer nele só tremeria.
const FINE_M: f32 = 0.03;
const FINE_DEG: f32 = 2.0;
/// Longe disto ninguém anda: não veio de um jogo.
const FAR_M: f32 = 1e6;

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Spot {
    pub at: [f32; 3],
    pub yaw: f32,
}

impl Spot {
    pub fn of(s: &Someone) -> Self {
        Self {
            at: s.at,
            yaw: s.yaw,
        }
    }

    /// Está fora do ponto? `level` = a altura não conta: numa escada ela muda a cada degrau.
    pub fn is_off(&self, now: Self, level: bool) -> bool {
        let up = if level { 0.0 } else { self.at[1] - now.at[1] };
        let far = (self.at[0] - now.at[0]).hypot(self.at[2] - now.at[2]);
        let turn = (self.yaw - now.yaw + 180.0).rem_euclid(360.0) - 180.0;
        far.hypot(up) > FINE_M || turn.abs() > FINE_DEG
    }

    fn after(self, text: &str) -> String {
        let [x, y, z] = self.at;
        format!("{text}{MARK}{x:.3},{y:.3},{z:.3},{:.1}", self.yaw)
    }
}

/// O movimento, e o ponto dele se veio com um. Vem de outro computador: um ponto estranho não vale.
pub fn split(text: &str) -> (&str, Option<Spot>) {
    let Some((what, spot)) = text.rsplit_once(MARK) else {
        return (text, None);
    };
    let all: Option<Vec<f32>> = spot.split(',').map(|n| n.parse().ok()).collect();
    let spot = match all.as_deref() {
        Some(&[x, y, z, yaw]) if [x, y, z, yaw].iter().all(|v| v.abs() < FAR_M) => {
            Some(Spot { at: [x, y, z], yaw })
        }
        _ => None,
    };
    (what, spot)
}

/// De quem faz: o que já se contou do movimento em curso.
#[derive(Debug, Default)]
pub struct Anchor {
    /// Quando ele se prendeu, quando se contou por último e o que se contou.
    held: Option<(i64, i64, Spot)>,
}

impl Anchor {
    /// O texto a mandar agora, se for a hora. `new` = o movimento mudou.
    pub fn tell(&mut self, me: &Someone, new: bool, now: i64) -> Option<String> {
        if !me.fixed || me.scene.is_empty() {
            self.held = None;
            return new.then(|| me.scene.clone());
        }
        let spot = Spot::of(me);
        let (since, told, last) = *self.held.get_or_insert((now, now, spot));
        let late = now - since <= SETTLES_MS && now - told >= AGAIN_MS && last.is_off(spot, true);
        (new || late).then(|| {
            self.held = Some((since, now, spot));
            spot.after(&me.scene)
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn me(scene: &str, x: f32, yaw: f32) -> Someone {
        Someone {
            scene: scene.into(),
            fixed: !scene.is_empty(),
            at: [x, 1.0, 0.0],
            yaw,
            ..Someone::default()
        }
    }

    #[test]
    fn the_spot_goes_with_the_move_and_comes_back() {
        let mut a = Anchor::default();
        let text = a.tell(&me("acts 1 Up", -2.5, 90.0), true, 0).unwrap();
        let spot = Spot {
            at: [-2.5, 1.0, 0.0],
            yaw: 90.0,
        };
        assert_eq!(split(&text), ("acts 1 Up", Some(spot)));
        assert_eq!(split("80100"), ("80100", None));
        for bad in [
            "1",
            "1,2,3",
            "1,2,3,x",
            "1,2,3,NaN",
            "1,inf,3,4",
            "1,2,3,4,5",
        ] {
            assert_eq!(split(&format!("80100 at:{bad}")), ("80100", None), "{bad}");
        }
    }

    #[test]
    fn it_is_told_again_only_while_the_game_still_brings_the_person_there() {
        let mut a = Anchor::default();
        assert!(a.tell(&me("Up", 0.0, 0.0), true, 0).is_some());
        assert!(a.tell(&me("Up", 0.2, 40.0), false, 20).is_none(), "cedo");
        assert!(a.tell(&me("Up", 0.2, 40.0), false, 80).is_some());
        assert!(a.tell(&me("Up", 0.2, 40.0), false, 200).is_none(), "parou");
        assert!(a.tell(&me("Up", 0.5, 40.0), false, 900).is_none(), "já foi");
        assert!(a.tell(&me("Up 2", 0.5, 40.0), true, 950).is_some());
        assert_eq!(a.tell(&me("", 0.5, 40.0), true, 960).as_deref(), Some(""));
        // Outra escada, do começo.
        assert!(a.tell(&me("Up", 3.0, 0.0), true, 5_000).is_some());
        assert!(a.tell(&me("Up", 3.0, 30.0), false, 5_100).is_some());
    }

    #[test]
    fn a_small_error_is_left_alone() {
        let spot = |x, y, yaw| Spot {
            at: [x, y, 0.0],
            yaw,
        };
        let right = spot(0.0, 0.0, 179.5);
        assert!(!right.is_off(spot(0.02, 0.0, -179.5), false));
        assert!(right.is_off(spot(0.05, 0.0, 179.5), false));
        assert!(right.is_off(spot(0.0, 0.0, 170.0), false));
        assert!(right.is_off(spot(0.0, 0.5, 179.5), false));
        assert!(!right.is_off(spot(0.0, 0.5, 179.5), true), "outro degrau");
    }
}
