//! O cenário em volta de outra pessoa. O jogo escolhe o que carregar pelo lugar de quem joga aqui: cada pedaço do mapa, com o quanto ele
//! precisa estar pronto. Quem assiste a um amigo precisa também dos pedaços que o jogo escolheria se ela estivesse ao lado dele.

use std::collections::BTreeMap;

/// Cada pedaço e o quanto ele tem de estar pronto: um número maior é mais pronto.
pub type Pieces<P> = BTreeMap<P, i32>;

/// O que pedir ao jogo: tudo de `theirs`, e nunca menos do que `own`, o que ele já quer para a pessoa daqui.
pub fn around<P: Ord + Copy>(
    own: &Pieces<P>,
    theirs: impl IntoIterator<Item = (P, i32)>,
) -> Pieces<P> {
    let mut all = Pieces::new();
    for (piece, ready) in theirs {
        let least = own.get(&piece).copied().unwrap_or(0).max(ready);
        // O que ninguém quer pronto não se pede: o pedido o seguraria como está.
        if least > 0 {
            let old = all.entry(piece).or_insert(least);
            *old = least.max(*old);
        }
    }
    all
}

/// O que muda de um pedido para o outro; `None` = o jogo volta a decidir. O que se solta vem por último: um pedaço nunca fica sem dono.
pub fn changes<P: Ord + Copy>(before: &Pieces<P>, now: &Pieces<P>) -> Vec<(P, Option<i32>)> {
    let new = now.iter().filter(|(p, ready)| before.get(p) != Some(ready));
    let gone = before.keys().filter(|p| !now.contains_key(p));
    (new.map(|(p, ready)| (*p, Some(*ready))))
        .chain(gone.map(|p| (*p, None)))
        .collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn who_watches_gets_all_the_game_would_load_beside_the_friend() {
        let own = Pieces::from([("praça", 3), ("celeiro", 2), ("casa", 1)]);
        let house = [("casa", 3), ("móveis", 3), ("celeiro", 1), ("torre", 0)];
        let all = around(&own, house);
        assert_eq!(
            all,
            Pieces::from([("casa", 3), ("móveis", 3), ("celeiro", 2)]),
            "a casa inteira, e o celeiro não fica menos pronto do que já estava"
        );
        let two = around(&own, [("móveis", 1), ("móveis", 2)]);
        assert_eq!(two["móveis"], 2, "vale o maior pedido");
    }

    #[test]
    fn only_what_changed_is_asked_and_the_rest_goes_back_to_the_game() {
        let old = Pieces::from([("casa", 3), ("móveis", 3), ("rua", 1)]);
        let new = Pieces::from([("casa", 3), ("rua", 2), ("igreja", 3)]);
        assert_eq!(
            changes(&old, &new),
            [("igreja", Some(3)), ("rua", Some(2)), ("móveis", None)]
        );
        assert!(changes(&new, &new).is_empty());
        assert_eq!(changes(&new, &Pieces::new()).len(), 3, "no fim, tudo volta");
    }
}
