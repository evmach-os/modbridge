//! As marcas que o jogo só sabe dizer quando estão ligadas, como as da história: são milhares, e só interessam as que ligam com a sala
//! aberta. A que liga aparece desligada numa leitura e ligada na outra, e assim vira novidade mesmo que o jogo tenha carregado no meio.

use std::collections::HashSet;

#[derive(Default)]
pub struct Told {
    known: HashSet<u32>,
    fresh: HashSet<u32>,
    began: bool,
}

impl Told {
    /// Uma leitura: as que estão ligadas agora. Devolve o que mostrar à sala. A primeira é o ponto de partida.
    pub fn read(&mut self, on: impl IntoIterator<Item = u32>) -> Vec<(u32, bool)> {
        let on = on.into_iter();
        if !std::mem::replace(&mut self.began, true) {
            self.known = on.collect();
            return self.known.iter().map(|id| (*id, true)).collect();
        }
        let one = |id| {
            let old = self.known.contains(&id) || self.fresh.remove(&id);
            if old {
                self.known.insert(id);
            } else {
                self.fresh.insert(id);
            }
            (id, old)
        };
        on.map(one).collect()
    }

    /// Ainda não leu nada desta sala.
    pub fn is_new(&self) -> bool {
        !self.began
    }

    /// Ligada aqui por conta de um amigo: não é novidade.
    pub fn given(&mut self, id: u32) {
        self.known.insert(id);
    }

    /// Estas deixaram de valer: devolve as que eram conhecidas, para a sala saber que não estão mais ligadas.
    pub fn lose(&mut self, gone: impl Fn(u32) -> bool) -> Vec<u32> {
        self.fresh.retain(|id| !gone(*id));
        self.known.extract_if(|id| gone(*id)).collect()
    }

    /// Fim da sala.
    pub fn forget(&mut self) {
        *self = Self::default();
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn what_turns_on_shows_off_once_and_then_on() {
        let mut t = Told::default();
        assert_eq!(t.read([1]), [(1, true)], "de antes da sala");
        assert_eq!(t.read([1, 2]), [(1, true), (2, false)]);
        assert_eq!(t.read([1, 2]), [(1, true), (2, true)]);
        t.given(3);
        assert_eq!(t.read([3]), [(3, true)], "veio de um amigo");
        // Um save anterior e de novo: já foi contada.
        assert_eq!(t.read([2]), [(2, true)]);
        assert_eq!(t.lose(|id| id == 2), [2]);
        assert_eq!(t.read([2]), [(2, false)], "de novo, é novidade");
        t.forget();
        assert_eq!(t.read([9]), [(9, true)]);
    }
}
