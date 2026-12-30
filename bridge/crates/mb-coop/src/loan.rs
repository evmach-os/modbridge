//! A luta emprestada, do lado de quem hospeda: de que participante é o jogo que move cada inimigo dele. Quem hospeda empresta e toma de
//! volta; o convidado só pede. Há sempre um dono só, e quem para de falar o perde.

/// `CoopFight`.
pub(crate) const ASKS: i32 = 1;
pub(crate) const LEADS: i32 = 2;
pub(crate) const GIVES_BACK: i32 = 3;

/// O pedido vale por este tempo, e o empréstimo acaba depois deste silêncio.
const ASK_MS: i64 = 250;
const LEASE_MS: i64 = 500;
/// Emprestado, e ele não assumiu: volta, e por um tempo não pode pedir outra vez.
const START_MS: i64 = 1_000;
const REST_MS: i64 = 1_000;
/// De volta a quem hospeda, a luta fica com ele por este tempo, se ele está nela: com os dois batendo no mesmo inimigo, ele não vai e volta.
const TURN_MS: i64 = 2_000;
const CONTEST_M: f32 = 5.0;
/// O inimigo só troca de jogo entre dois golpes. Um que nunca acaba não segura o pedido para sempre.
const BLOW_MS: i64 = 2_500;
/// Logo depois de um golpe é a hora certa: a troca leva um instante pela rede, e o próximo golpe não a pega no meio. Mas não antes do começo
/// deste intervalo, para a cópia do outro jogo, que vem atrasada, acabar o golpe também.
const JUST_MS: std::ops::RangeInclusive<i64> = 200..=450;
/// A esta distância de quem hospeda, a luta é dele, se for o mais perto.
const KEEP_M: f32 = 3.0;

#[derive(Clone, Copy, Debug)]
struct Holder {
    peer: u32,
    since: i64,
    heard: i64,
    leads: bool,
}

#[derive(Debug, Default)]
pub(crate) struct Loan {
    /// Quem pede, e quando se ouviu.
    asks: Vec<(u32, i64)>,
    holder: Option<Holder>,
    rest: Option<(u32, i64)>,
    /// Quando voltou a quem hospeda, e desde quando dá o golpe de agora.
    back: Option<i64>,
    blow: Option<i64>,
    /// Quando acabou o último.
    quiet: Option<i64>,
}

/// É hora de o inimigo trocar de jogo? `blow` = há quanto tempo dá o golpe de agora; `quiet` = há quanto tempo acabou o último, em ms.
pub(crate) fn between_blows(blow: Option<i64>, quiet: Option<i64>) -> bool {
    match (blow, quiet) {
        (Some(long), _) => long >= BLOW_MS,
        (None, Some(long)) => JUST_MS.contains(&long) || long >= BLOW_MS,
        (None, None) => true,
    }
}

impl Loan {
    /// Um convidado falou deste inimigo. Verdadeiro = a pose dele diz onde o inimigo está.
    pub fn hear(&mut self, peer: u32, fight: i32, now: i64) -> bool {
        self.asks.retain(|(p, _)| *p != peer);
        let holds = self.holder.as_mut().filter(|h| h.peer == peer);
        if fight == GIVES_BACK {
            if holds.is_some() {
                (self.holder, self.back) = (None, Some(now));
            }
            return false;
        }
        if !matches!(fight, ASKS | LEADS) {
            return false;
        }
        self.asks.push((peer, now));
        let Some(h) = holds else { return false };
        h.heard = now;
        // Quem já assumiu não volta a pedir: um pacote atrasado não muda nada.
        h.leads |= fight == LEADS;
        fight == LEADS
    }

    /// De quem é agora. `me` = a que distância dele está quem hospeda; `of`, cada participante. Os dois no jogo daqui. `strikes` = ele está no
    /// meio de um golpe.
    pub fn decide(&mut self, me: f32, of: impl Fn(u32) -> f32, strikes: bool, now: i64) {
        self.rest = self.rest.filter(|(_, until)| now < *until);
        if let Some(h) = self.holder {
            let idle = !h.leads && now - h.since > START_MS;
            if idle {
                self.rest = Some((h.peer, now + REST_MS));
            }
            if !idle && now - h.heard <= LEASE_MS {
                // O golpe de antes do empréstimo não conta no próximo.
                (self.blow, self.quiet) = (None, None);
                return;
            }
            (self.holder, self.back) = (None, Some(now));
        }
        if strikes {
            (self.blow, self.quiet) = (self.blow.or(Some(now)), None);
        } else if self.blow.take().is_some() {
            self.quiet = Some(now);
        }
        let ago = |at: Option<i64>| at.map(|at| now - at);
        let mid_blow = !between_blows(ago(self.blow), None);
        let waits = !between_blows(ago(self.blow), ago(self.quiet));
        let recent = self.back.is_some_and(|at| now - at < TURN_MS);
        self.asks.retain(|(_, heard)| now - heard <= ASK_MS);
        let rests = |peer: u32| self.rest.is_some_and(|(p, _)| p == peer);
        let near = (self.asks.iter())
            .map(|(peer, _)| (of(*peer), *peer))
            .filter(|(_, peer)| !rests(*peer))
            .min_by(|a, b| a.0.total_cmp(&b.0).then(a.1.cmp(&b.1)));
        if let Some((far, peer)) = near
            && !(me <= KEEP_M && me <= far)
            && !(mid_blow || (recent || waits) && me <= CONTEST_M)
        {
            self.holder = Some(Holder {
                peer,
                since: now,
                heard: now,
                leads: false,
            });
        }
    }

    pub fn stop(&mut self) {
        (self.holder, self.asks) = (None, Vec::new());
        (self.back, self.blow, self.quiet) = (None, None, None);
    }

    /// Com quem está.
    pub fn to(&self) -> Option<u32> {
        self.holder.map(|h| h.peer)
    }

    /// Quem já o move.
    pub fn leader(&self) -> Option<u32> {
        self.holder.filter(|h| h.leads).map(|h| h.peer)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const FAR: f32 = f32::INFINITY;

    #[test]
    fn two_who_ask_get_one_answer_and_the_holder_keeps_it() {
        let mut loan = Loan::default();
        assert!(!loan.hear(3, ASKS, 0) && !loan.hear(2, ASKS, 0));
        loan.decide(FAR, |p| if p == 2 { 2.0 } else { 1.0 }, false, 0);
        assert_eq!((loan.to(), loan.leader()), (Some(3), None), "o mais perto");
        assert!(loan.hear(3, LEADS, 50));
        // O outro chega mais perto, e até diz que é dele: não vale.
        assert!(!loan.hear(2, LEADS, 60));
        loan.decide(FAR, |p| if p == 2 { 0.5 } else { 1.0 }, false, 60);
        assert_eq!(loan.leader(), Some(3));
        // Devolveu: o que ainda pede fica com ele.
        assert!(!loan.hear(3, GIVES_BACK, 100));
        loan.decide(FAR, |_| 1.0, false, 100);
        assert_eq!(loan.to(), Some(2));
        let mut same = Loan::default();
        same.hear(4, ASKS, 0);
        same.hear(2, ASKS, 0);
        same.decide(FAR, |_| 1.0, false, 0);
        assert_eq!(same.to(), Some(2), "empate: o número menor");
    }

    #[test]
    fn a_silent_holder_loses_it_and_who_never_takes_it_rests() {
        let mut loan = Loan::default();
        loan.hear(2, ASKS, 0);
        loan.decide(FAR, |_| 1.0, false, 0);
        loan.hear(2, LEADS, 100);
        loan.decide(FAR, |_| 1.0, false, 100 + LEASE_MS);
        assert_eq!(loan.leader(), Some(2));
        loan.decide(FAR, |_| 1.0, false, 101 + LEASE_MS);
        assert_eq!(loan.to(), None, "a conexão caiu");
        // Só pede, e nunca assume.
        let mut had = Vec::new();
        for now in (2_000..5_000).step_by(100) {
            loan.hear(2, ASKS, now);
            loan.decide(FAR, |_| 1.0, false, now);
            had.push(loan.to().is_some());
        }
        assert!(had[0] && had.contains(&false));
        assert!(had.iter().filter(|on| **on).count() < 25);
    }

    #[test]
    fn it_changes_hands_only_between_blows_and_not_right_away() {
        let mut loan = Loan::default();
        loan.hear(2, ASKS, 0);
        loan.decide(4.0, |_| 1.0, true, 0);
        assert_eq!(loan.to(), None, "no meio de um golpe");
        loan.decide(4.0, |_| 1.0, false, 100);
        assert_eq!(loan.to(), None, "a cópia ainda não acabou o dela");
        loan.hear(2, ASKS, 300);
        loan.decide(4.0, |_| 1.0, false, 300);
        assert_eq!(loan.to(), Some(2));
        loan.hear(2, LEADS, 310);
        loan.decide(4.0, |_| 1.0, false, 310);
        loan.hear(2, GIVES_BACK, 320);
        loan.hear(2, ASKS, 400);
        loan.decide(4.0, |_| 1.0, false, 400);
        assert_eq!(loan.to(), None, "acabou de voltar");
        loan.hear(2, ASKS, 400 + TURN_MS);
        loan.decide(4.0, |_| 1.0, false, 400 + TURN_MS);
        assert_eq!(loan.to(), Some(2));
        // Quem hospeda está fora da luta: não há disputa, e o pedido vale na hora.
        loan.hear(2, GIVES_BACK, 3_000);
        loan.hear(2, ASKS, 3_010);
        loan.decide(9.0, |_| 1.0, false, 3_010);
        assert_eq!(loan.to(), Some(2));
        // Um golpe que nunca acaba não segura o pedido para sempre.
        let mut stuck = Loan::default();
        for now in (0..=BLOW_MS).step_by(100) {
            stuck.hear(2, ASKS, now);
            stuck.decide(4.0, |_| 1.0, true, now);
        }
        assert_eq!(stuck.to(), Some(2));
    }

    #[test]
    fn the_host_keeps_the_fight_that_is_with_the_host() {
        let mut loan = Loan::default();
        loan.hear(2, ASKS, 0);
        loan.decide(1.0, |_| 2.0, false, 0);
        assert_eq!(loan.to(), None);
        loan.decide(2.5, |_| 1.0, false, 0);
        assert_eq!(loan.to(), Some(2), "o convidado está mais perto");
        loan.stop();
        assert_eq!(loan.to(), None);
    }
}
