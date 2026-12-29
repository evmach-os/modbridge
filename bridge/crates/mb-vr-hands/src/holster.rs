//! Em que lugar do corpo fica cada arma.

use crate::body::Place;

/// Longas vão de preferência nos ombros; curtas, nos quadris.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Size {
    Long,
    Short,
}

/// O espaço de arma que fica em cada lugar: ombro da mão da arma, o outro, quadril da mão da arma, o outro.
///
/// Primeiro cada uma no seu tipo de lugar; a que sobrar vai para o livre mais perto dele.
pub fn arrange(slots: [Option<Size>; 3]) -> [Option<usize>; 4] {
    let mut places = [None; 4];
    let order = |size| match size {
        Size::Long => [0, 1, 2, 3],
        Size::Short => [2, 3, 0, 1],
    };
    for preferred in [2, 4] {
        for (slot, size) in slots.iter().enumerate() {
            let Some(size) = size else { continue };
            if places.contains(&Some(slot)) {
                continue;
            }
            let mut near = order(*size).into_iter().take(preferred);
            if let Some(p) = near.find(|p| places[*p].is_none()) {
                places[p] = Some(slot);
            }
        }
    }
    places
}

/// O que cada arma é, para quem usa o corpo todo: peito, dois coldres e costas.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Piece {
    /// Faca e outra lâmina curta.
    Knife,
    /// Outra branca que cabe na cintura: cassetete, facão, espada na bainha.
    Club,
    /// Branca grande demais para a cintura: marreta, taco.
    Great,
    /// De fogo, de uma mão.
    Pistol,
    /// De fogo, de duas mãos.
    Long,
    /// Só um lugar: o peito, do lado da mão da arma.
    Grenade,
}

/// O lugar de cada espaço de arma. Para canhotos vale o mesmo, com o corpo no espelho.
///
/// Primeiro cada uma no lugar dela; a que ficou sem vai para o que sobrou da lista dela, que acaba sempre nas costas. São cinco lugares
/// para três armas: nenhuma fica sem.
pub fn stow(slots: [Option<Piece>; 3]) -> [Option<Place>; 3] {
    use Place::*;
    let order: fn(Piece) -> &'static [Place] = |piece| match piece {
        Piece::Knife => &[OtherChest, OtherHip, Shoulder, OtherShoulder, Back],
        Piece::Club => &[OtherHip, Shoulder, OtherShoulder, Back],
        Piece::Pistol => &[Hip, OtherHip, Shoulder, OtherShoulder, Back],
        Piece::Great | Piece::Long => &[Shoulder, OtherShoulder, Back],
        Piece::Grenade => &[Chest],
    };
    let mut out = [None; 3];
    // Na primeira volta, só o lugar preferido.
    for first in [true, false] {
        for (i, piece) in slots.iter().enumerate() {
            let Some(piece) = piece.filter(|_| out[i].is_none()) else {
                continue;
            };
            let all = order(piece);
            let some = if first { &all[..1] } else { all };
            out[i] = some.iter().copied().find(|p| !out.contains(&Some(*p)));
        }
    }
    out
}

#[cfg(test)]
mod tests {
    use super::{Piece, Place, Size::*, arrange, stow};

    #[test]
    fn every_three_weapons_have_a_place_each() {
        use Piece::*;
        use Place::*;
        let kinds = [
            None,
            Some(Knife),
            Some(Club),
            Some(Great),
            Some(Pistol),
            Some(Long),
        ];
        for a in kinds {
            for b in kinds {
                for c in kinds {
                    let slots = [a, b, c];
                    let places = stow(slots);
                    for (i, (piece, place)) in slots.iter().zip(places).enumerate() {
                        assert_eq!(piece.is_some(), place.is_some(), "{slots:?} {places:?}");
                        let (Some(piece), Some(place)) = (piece, place) else {
                            continue;
                        };
                        assert!(!places[i + 1..].contains(&Some(place)), "{slots:?}");
                        let first = |p| slots.iter().position(|s| *s == Some(p)) == Some(i);
                        // A primeira de cada tipo fica no lugar dela, a não ser que outro tipo, com a mesma preferência, venha antes.
                        match piece {
                            Knife if first(Knife) => assert_eq!(place, OtherChest),
                            Club if first(Club) => assert_eq!(place, OtherHip),
                            Pistol if first(Pistol) => assert_eq!(place, Hip),
                            Great | Long => {
                                assert!(
                                    matches!(place, Shoulder | OtherShoulder | Back),
                                    "{slots:?}"
                                )
                            }
                            Grenade => unreachable!(),
                            _ => assert!(!matches!(place, OtherChest | Hip), "{slots:?}"),
                        }
                    }
                }
            }
        }
    }

    #[test]
    fn the_usual_sets_look_as_people_wear_them() {
        use Piece::*;
        use Place::*;
        let at = |a, b, c| stow([Some(a), Some(b), Some(c)]).map(Option::unwrap);
        assert_eq!(at(Pistol, Long, Knife), [Hip, Shoulder, OtherChest]);
        assert_eq!(at(Long, Pistol, Long), [Shoulder, Hip, OtherShoulder]);
        assert_eq!(at(Pistol, Pistol, Long), [Hip, OtherHip, Shoulder]);
        // O coldre esquerdo é da branca; a segunda pistola vai para as costas.
        assert_eq!(at(Pistol, Pistol, Club), [Hip, Shoulder, OtherHip]);
        assert_eq!(at(Pistol, Pistol, Pistol), [Hip, OtherHip, Shoulder]);
        assert_eq!(at(Long, Long, Great), [Shoulder, OtherShoulder, Back]);
        assert_eq!(at(Knife, Knife, Great), [OtherChest, OtherHip, Shoulder]);
    }

    #[test]
    fn weapons_go_where_their_size_fits() {
        assert_eq!(
            arrange([Some(Short), Some(Long), Some(Short)]),
            [Some(1), None, Some(0), Some(2)]
        );
        assert_eq!(arrange([None; 3]), [None; 4]);
        // Três longas: a última não tira o lugar de ninguém e vai para o quadril.
        assert_eq!(arrange([Some(Long); 3]), [Some(0), Some(1), Some(2), None]);
        assert_eq!(
            arrange([Some(Short), Some(Short), Some(Short)]),
            [Some(2), None, Some(0), Some(1)]
        );
        assert_eq!(arrange([Some(Long), Some(Long), Some(Long)])[2], Some(2));
    }
}
