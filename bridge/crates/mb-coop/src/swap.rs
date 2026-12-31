//! Um valor do jogo que vale outro enquanto a sala está aberta, sem que ninguém o grave: a dificuldade, por exemplo. O jogo lê o de quem
//! hospeda; em volta de cada função dele que grava, carrega ou anota um recorde, volta a ser o da pessoa.

/// Cada função devolve o que escrever no jogo; `None` = está certo como está.
#[derive(Debug)]
pub struct Swap<T> {
    own: Option<T>,
    host: Option<T>,
    /// O que está no jogo é o de quem hospeda.
    forced: bool,
    /// Quantas funções do jogo estão vendo o da pessoa agora.
    inside: u32,
    resting: bool,
}

impl<T: Copy + PartialEq> Swap<T> {
    pub const fn new() -> Self {
        Self {
            own: None,
            host: None,
            forced: false,
            inside: 0,
            resting: false,
        }
    }

    /// O da pessoa, mesmo que agora valha o outro.
    pub fn own(&self) -> Option<T> {
        self.own
    }

    /// O jogo vai gravar, carregar ou anotar.
    pub fn enter(&mut self) -> Option<T> {
        self.inside += 1;
        std::mem::take(&mut self.forced)
            .then_some(self.own)
            .flatten()
    }

    /// Terminou. O que ele deixou, `now`, é o da pessoa: pode ter carregado outra partida. `None` = não há partida para ler.
    pub fn leave(&mut self, now: Option<T>) -> Option<T> {
        self.inside = self.inside.saturating_sub(1);
        if self.inside > 0 {
            return None;
        }
        let now = now?;
        self.own = Some(now);
        let host = self.host.filter(|_| !self.resting);
        self.forced = host.is_some();
        host.filter(|h| *h != now)
    }

    /// Uma parte inteira do jogo, como o final, em que só vale o da pessoa. Só entre [`Swap::enter`] e [`Swap::leave`].
    pub fn rest(&mut self, on: bool) {
        self.resting = on;
    }

    /// A cada passo: o de quem hospeda, ou `None` = o da pessoa. `now` = o que está no jogo.
    pub fn want(&mut self, host: Option<T>, now: T) -> Option<T> {
        let before = std::mem::replace(&mut self.host, host);
        if self.inside > 0 {
            return None;
        }
        // Se não é o que pusemos, foi o jogo quem escreveu: a pessoa escolheu outro.
        if !self.forced || before != Some(now) {
            (self.own, self.forced) = (Some(now), false);
        }
        let right = host.filter(|_| !self.resting);
        self.forced = right.is_some();
        right.or(self.own).filter(|v| *v != now)
    }
}

impl<T: Copy + PartialEq> Default for Swap<T> {
    fn default() -> Self {
        Self::new()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    struct Game {
        swap: Swap<i32>,
        value: i32,
        saved: Vec<i32>,
    }

    impl Game {
        fn put(&mut self, new: Option<i32>) {
            self.value = new.unwrap_or(self.value);
        }
        fn step(&mut self, host: Option<i32>) -> i32 {
            let new = self.swap.want(host, self.value);
            self.put(new);
            self.value
        }
        /// Uma função do jogo que grava, ou que muda o valor.
        fn inside(&mut self, load: Option<i32>) {
            let new = self.swap.enter();
            self.put(new);
            self.saved.push(self.value);
            self.put(load);
            let new = self.swap.leave(Some(self.value));
            self.put(new);
        }
    }

    fn game() -> Game {
        Game {
            swap: Swap::new(),
            value: 20,
            saved: Vec::new(),
        }
    }

    #[test]
    fn the_hosts_is_played_and_the_own_is_saved() {
        let mut g = game();
        assert_eq!(g.step(None), 20);
        assert_eq!(g.step(Some(40)), 40);
        assert_eq!(g.swap.own(), Some(20));
        g.inside(None);
        assert_eq!((g.value, g.saved.as_slice()), (40, &[20][..]));
        assert_eq!(g.step(Some(30)), 30, "quem hospeda mudou");
        assert_eq!(g.step(None), 20, "a sala fechou");
        g.inside(None);
        assert_eq!(g.saved, [20, 20]);
    }

    #[test]
    fn another_save_brings_its_own_even_if_it_is_the_same_as_the_hosts() {
        let mut g = game();
        g.step(Some(40));
        g.inside(Some(40));
        assert_eq!(g.step(Some(40)), 40);
        assert_eq!(g.step(None), 40, "o save carregado já era assim");
        g.step(Some(20));
        // Por um caminho que ninguém acompanha.
        g.value = 30;
        assert_eq!(g.step(Some(20)), 20);
        assert_eq!(g.step(None), 30);
    }

    #[test]
    fn one_inside_the_other_only_goes_back_at_the_end() {
        let mut g = game();
        g.step(Some(40));
        let new = g.swap.enter();
        g.put(new);
        g.inside(None);
        assert_eq!(g.value, 20);
        assert_eq!(g.step(Some(40)), 20, "um passo no meio não atrapalha");
        let new = g.swap.leave(Some(g.value));
        g.put(new);
        assert_eq!((g.value, g.saved.as_slice()), (40, &[20][..]));
    }

    #[test]
    fn a_whole_part_of_the_game_sees_only_the_own() {
        let mut g = game();
        g.step(Some(40));
        let new = g.swap.enter();
        g.put(new);
        g.swap.rest(true);
        let new = g.swap.leave(Some(g.value));
        g.put(new);
        assert_eq!(g.step(Some(40)), 20);
        g.swap.rest(false);
        assert_eq!(g.step(Some(40)), 40);
    }
}
