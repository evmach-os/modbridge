//! Quem assiste a um amigo vê pela câmera ao lado dele, mas o jogo continua com a câmera dele junto do corpo que caiu. É por ela que muitos
//! jogos escolhem os móveis que aparecem dentro das casas, a luz e o som do lugar. Aqui se decide quando a câmera do jogo fica mesmo ao lado
//! do amigo, e quando volta a ser só dele. O corpo de quem caiu não sai do lugar, e o que a câmera aciona além da imagem e do som fica
//! desligado enquanto isso.

/// O que o adaptador faz neste quadro.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Moves {
    /// Põe a câmera do jogo ao lado do amigo.
    pub place: bool,
    /// Devolve a câmera ao jogo.
    pub free: bool,
    /// Liga ou desliga o que a câmera aciona além da imagem e do som.
    pub reach: Option<bool>,
}

/// A câmera do jogo está conosco?
#[derive(Debug, Default)]
pub struct Stand {
    ours: bool,
}

impl Stand {
    pub const fn new() -> Self {
        Self { ours: false }
    }

    /// Um quadro. `watching`: a pessoa assiste a um amigo. `held`: a câmera do jogo está presa; ele pode recusar a devolução, como num menu, e
    /// aí se tenta de novo no quadro seguinte. Presa sem ter sido por nós, é do jogo, e não se mexe.
    pub fn step(&mut self, watching: bool, held: bool) -> Moves {
        let before = self.ours;
        if watching && (before || !held) {
            self.ours = true;
            return Moves {
                place: true,
                free: before,
                reach: (!before).then_some(false),
            };
        }
        self.ours &= held;
        Moves {
            place: false,
            free: self.ours,
            reach: (before && !self.ours).then_some(true),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Um jogo com a trava da câmera: `at` é onde ele acha que ela está.
    #[derive(Default)]
    struct Game {
        held: bool,
        refuses: bool,
        reaches: bool,
        at: f32,
    }

    impl Game {
        fn step(&mut self, stand: &mut Stand, friend: Option<f32>) {
            let moves = stand.step(friend.is_some(), self.held);
            if let Some(on) = moves.reach {
                self.reaches = on;
            }
            if moves.free && !self.refuses {
                self.held = false;
            }
            // Presa, ela não aceita outro lugar.
            if let Some(friend) = friend.filter(|_| moves.place && !self.held) {
                (self.at, self.held) = (friend, true);
            }
            // O próprio jogo a leva para junto da pessoa.
            if !self.held {
                self.at = 0.0;
            }
        }
    }

    #[test]
    fn the_games_own_camera_follows_the_friend_and_comes_back_whole() {
        let (mut stand, mut game) = (Stand::new(), Game::default());
        game.reaches = true;
        game.step(&mut stand, None);
        assert_eq!((game.at, game.held, game.reaches), (0.0, false, true));
        // Assiste, o amigo anda, e depois é outro amigo, noutra casa.
        for friend in [80.0, 81.0, 400.0] {
            game.step(&mut stand, Some(friend));
            assert_eq!((game.at, game.held, game.reaches), (friend, true, false));
        }
        // De volta, com um menu que segura a câmera por alguns quadros.
        game.refuses = true;
        for _ in 0..3 {
            game.step(&mut stand, None);
            assert!(game.held && !game.reaches);
        }
        game.refuses = false;
        game.step(&mut stand, None);
        game.step(&mut stand, None);
        assert_eq!((game.at, game.held, game.reaches), (0.0, false, true));
        assert_eq!(
            stand.step(false, false),
            Moves::default(),
            "nada fica preso"
        );
    }

    #[test]
    fn a_camera_the_game_holds_itself_is_left_alone() {
        let mut stand = Stand::new();
        assert_eq!(stand.step(false, true), Moves::default());
        assert_eq!(stand.step(true, true), Moves::default());
        assert!(stand.step(true, false).place);
    }
}
