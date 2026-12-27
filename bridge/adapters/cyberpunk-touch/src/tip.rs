//! Onde está a ponta do indicador: a do esqueleto do jogador, ou uma estimativa a partir do controle.

use mb_vr::math::Vec3;

/// O indicador que se vê no jogo.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Index {
    /// A ponta, no mundo do jogo.
    pub at: Vec3,
    /// Esticado. Com o punho fechado ou em pinça, a mão perto da tela não aperta.
    pub straight: bool,
}

/// A ponta que toca as telas.
#[derive(Debug, Clone, Copy, PartialEq)]
pub(crate) struct Tip {
    pub at: Vec3,
    /// Veio do esqueleto, e não da estimativa.
    pub seen: bool,
}

/// `grip` é a empunhadura e `forward`, para onde o controle aponta; `None` = o headset não vê a mão. `estimate` é a
/// distância até a ponta quando o esqueleto não diz onde ela está, e `adjust` é o ajuste do usuário, somado nos dois casos.
pub(crate) fn tip(
    aim: Option<(Vec3, Vec3)>,
    index: Option<Index>,
    estimate: f32,
    adjust: f32,
) -> Option<Tip> {
    let (grip, forward) = aim?;
    let index = index.filter(|i| [i.at.x, i.at.y, i.at.z].iter().all(|v| v.is_finite()));
    match index {
        Some(i) => i.straight.then(|| Tip {
            at: i.at + forward * adjust,
            seen: true,
        }),
        None => Some(Tip {
            at: grip + forward * (estimate + adjust),
            seen: false,
        }),
    }
}

/// Trocar entre o esqueleto e a estimativa move a ponta alguns centímetros de uma vez: isso não é um toque.
pub(crate) fn jumped(before: Option<bool>, now: Option<Tip>) -> bool {
    now.is_some_and(|t| before.is_some_and(|b| b != t.seen))
}

#[cfg(test)]
mod tests {
    use super::*;

    const GRIP: Vec3 = Vec3::new(1.0, 2.0, 3.0);
    const AIM: Option<(Vec3, Vec3)> = Some((GRIP, Vec3::new(0.0, 1.0, 0.0)));

    fn index(x: f32, straight: bool) -> Option<Index> {
        let at = Vec3::new(x, 2.2, 3.0);
        Some(Index { at, straight })
    }

    #[test]
    fn sem_o_esqueleto_vale_a_estimativa() {
        let t = tip(AIM, None, 0.1, 0.02).unwrap();
        assert!((t.at - Vec3::new(1.0, 2.12, 3.0)).length() < 1e-5 && !t.seen);
        // Um lugar que não é número também não serve.
        assert!(!tip(AIM, index(f32::NAN, true), 0.1, 0.0).unwrap().seen);
        assert!(!tip(AIM, index(f32::NAN, false), 0.1, 0.0).unwrap().seen);
        assert_eq!(tip(None, None, 0.1, 0.0), None);
    }

    #[test]
    fn com_o_esqueleto_so_o_indicador_reto_toca() {
        let t = tip(AIM, index(1.0, true), 0.1, 0.01).unwrap();
        assert!((t.at - Vec3::new(1.0, 2.21, 3.0)).length() < 1e-5 && t.seen);
        assert_eq!(tip(AIM, index(1.0, false), 0.1, 0.0), None);
        // O headset perdeu a mão: o esqueleto está parado, não vale.
        assert_eq!(tip(None, index(1.0, true), 0.1, 0.0), None);
    }

    #[test]
    fn trocar_de_fonte_recomeca_o_toque() {
        let (seen, guess) = (
            tip(AIM, index(1.0, true), 0.1, 0.0),
            tip(AIM, None, 0.1, 0.0),
        );
        assert!(jumped(Some(false), seen) && jumped(Some(true), guess));
        assert!(!jumped(Some(true), seen) && !jumped(None, seen) && !jumped(Some(true), None));
    }
}
