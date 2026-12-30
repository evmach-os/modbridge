//! O inimigo à espera: o jogo já o criou, mas ele ainda não entrou no mundo (atrás de uma porta, num armário, num monte). Ele sai quando alguém
//! chega perto, e cada jogo só olha quem joga nele.
//!
//! Ninguém liga, esconde nem conta um que espera ([`crate::Someone::waits`]). Quando sai num jogo, a sala o acorda no outro
//! ([`crate::Engine::rouse`]): no convidado, porque foi ligado ao de quem hospeda; em quem hospeda, porque o convidado o pediu, como a qualquer
//! inimigo que um gatilho fez nascer ([`crate::veil`]). O pedido se repete até ele sair, e acordar quem já saiu não faz nada.

use std::collections::HashMap;

/// De quanto em quanto tempo se insiste com quem ainda não saiu.
const AGAIN_MS: i64 = 1_000;

#[derive(Debug, Default)]
pub struct Wake(HashMap<u32, i64>);

impl Wake {
    /// Acordá-lo agora?
    pub fn due(&mut self, id: u32, now: i64) -> bool {
        let due = self.0.get(&id).is_none_or(|at| now - at >= AGAIN_MS);
        if due {
            self.0.insert(id, now);
        }
        due
    }

    /// Só fica quem ainda espera.
    pub fn keep(&mut self, waits: impl Fn(u32) -> bool) {
        self.0.retain(|id, _| waits(*id));
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn it_insists_once_a_second_and_forgets_who_came_out() {
        let mut w = Wake::default();
        assert!(w.due(7, 0));
        assert!(!w.due(7, 900), "o mesmo aviso de novo");
        assert!(w.due(8, 900), "cada um tem a sua vez");
        assert!(w.due(7, 1_000));
        w.keep(|id| id != 7);
        assert!(w.due(7, 1_001), "saiu, morreu e voltou a esperar");
        assert!(!w.due(8, 1_001));
    }
}
