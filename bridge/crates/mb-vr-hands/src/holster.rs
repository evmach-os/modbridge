//! Em que lugar do corpo fica cada arma.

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

#[cfg(test)]
mod tests {
    use super::{Size::*, arrange};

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
