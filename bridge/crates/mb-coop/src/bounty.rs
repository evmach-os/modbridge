//! O que vale derrotar um inimigo da sala (CONTRACTS §26.5): cada pessoa recebe uma vez só. O jogo daqui também quer dar, quando a cópia
//! do inimigo cai aqui; o adaptador segura isso e conta para cá ([`Bounty::earned`]), e quem manda pagar é a sala ([`Bounty::pay`]).
//!
//! A conta que vale é a do jogo daqui, quando ele a fez: ela já tem a dificuldade deste save. Se a sala não disser nada (a pessoa não lutou, mas
//! o jogo dela pagaria), o que ficou guardado sai sozinho: ninguém perde o que o jogo daria.

use std::collections::HashMap;

/// A sala decide em menos de um segundo depois da derrota.
const WAIT_MS: i64 = 4_000;
/// O mesmo inimigo só pode voltar depois de um descanso ou de uma tela de carregamento.
const PAID_MS: i64 = 20_000;
/// O jogo paga até este tempo depois de alguém cair; e, se o valor não é o da tabela (partidas mais difíceis), até este outro.
const FALL_MS: i64 = 10_000;
const ROUGH_MS: i64 = 2_000;
/// O pagamento pode chegar um instante antes de a queda ser lida.
const NAMELESS_MS: i64 = 400;

/// Alguém que caiu neste jogo, e o que vale.
struct Fall {
    enemy: u32,
    worth: i32,
    at: i64,
    seen: i64,
    /// O pagamento dele já foi achado.
    known: bool,
}

#[derive(Default)]
pub struct Bounty {
    /// O que o jogo quis dar por cada inimigo, e quando.
    held: HashMap<u32, (i32, i64)>,
    /// Os já pagos.
    paid: HashMap<u32, i64>,
    falls: Vec<Fall>,
    /// O que o jogo quis dar sem dizer por quem, e quando.
    nameless: Vec<(i32, i64)>,
}

impl Bounty {
    fn settle(&mut self, enemy: u32, now: i64) -> bool {
        self.paid.retain(|_, at| now - *at < PAID_MS);
        self.paid.insert(enemy, now).is_none()
    }

    /// O jogo daqui quis dar isto por `enemy`. `shared` = ele é da sala. Devolve o que dar já.
    pub fn earned(&mut self, enemy: u32, amount: i32, shared: bool, now: i64) -> Option<i32> {
        if shared {
            self.paid.retain(|_, at| now - *at < PAID_MS);
            if !self.paid.contains_key(&enemy) {
                self.held.entry(enemy).or_insert((amount, now));
            }
            return None;
        }
        self.settle(enemy, now).then_some(amount)
    }

    /// Um inimigo lido agora. Vale chamar a cada leitura.
    pub fn seen(&mut self, enemy: u32, worth: i32, alive: bool, now: i64) {
        let found = self.falls.iter().position(|f| f.enemy == enemy);
        match found {
            Some(i) if alive => {
                self.falls.remove(i);
            }
            Some(i) => self.falls[i].seen = now,
            None if !alive && worth > 0 => self.falls.push(Fall {
                enemy,
                worth,
                at: now,
                seen: now,
                known: false,
            }),
            None => {}
        }
    }

    /// O jogo daqui quis dar isto sem dizer por quem.
    pub fn nameless(&mut self, amount: i32, now: i64) {
        self.nameless.push((amount, now));
    }

    /// Por quem era cada pagamento sem nome. `None` = por ninguém que caiu: é de outra coisa, e sai inteiro.
    pub fn named(&mut self, now: i64) -> Vec<(Option<u32>, i32)> {
        self.falls.retain(|f| now - f.seen < FALL_MS);
        let mut out = Vec::new();
        let falls = &mut self.falls;
        self.nameless.retain(|&(amount, at)| {
            let open = |f: &Fall, ms: i64| !f.known && now - f.at < ms;
            let exact = falls
                .iter()
                .position(|f| open(f, FALL_MS) && f.worth == amount);
            let rough = |f: &Fall| {
                let most = f.worth.saturating_mul(8);
                open(f, ROUGH_MS) && (f.worth..=most).contains(&amount)
            };
            let late = now - at >= NAMELESS_MS;
            let found = exact.or_else(|| falls.iter().position(rough).filter(|_| late));
            if let Some(i) = found {
                falls[i].known = true;
                out.push((Some(falls[i].enemy), amount));
            } else if late {
                out.push((None, amount));
            }
            found.is_none() && !late
        });
        out
    }

    /// A sala mandou pagar. `enemy` = `None` se ele não existe neste jogo. Devolve o que dar.
    pub fn pay(&mut self, enemy: Option<u32>, amount: i32, now: i64) -> Option<i32> {
        let Some(enemy) = enemy else {
            return Some(amount);
        };
        let own = self.held.remove(&enemy).map(|(own, _)| own);
        self.settle(enemy, now).then_some(own.unwrap_or(amount))
    }

    /// Ele já estava morto no mundo de quem hospeda: cai aqui também, sem pagar.
    pub fn old(&mut self, enemy: u32, now: i64) {
        self.held.remove(&enemy);
        self.settle(enemy, now);
    }

    /// O que a sala não disse de quem era. Com ela fechada, tudo.
    pub fn late(&mut self, open: bool, now: i64) -> Vec<i32> {
        let due: Vec<u32> = (self.held.iter())
            .filter(|(_, (_, at))| !open || now - at >= WAIT_MS)
            .map(|(enemy, _)| *enemy)
            .collect();
        due.into_iter()
            .filter_map(|enemy| {
                let (amount, _) = self.held.remove(&enemy)?;
                self.settle(enemy, now).then_some(amount)
            })
            .collect()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn whoever_speaks_first_it_is_paid_once() {
        // O jogo e depois a sala: vale a conta do jogo.
        let mut b = Bounty::default();
        assert_eq!(b.earned(7, 60, true, 0), None);
        assert_eq!(b.pay(Some(7), 50, 600), Some(60));
        assert_eq!(b.pay(Some(7), 50, 700), None);
        assert!(b.late(true, 10_000).is_empty());
        // A sala e depois o jogo.
        assert_eq!(b.pay(Some(8), 50, 0), Some(50));
        assert_eq!(b.earned(8, 60, true, 900), None);
        assert!(b.late(true, 10_000).is_empty());
        // O inimigo voltou depois de um descanso: vale de novo.
        assert_eq!(b.pay(Some(8), 50, PAID_MS), Some(50));
        // Ele não existe aqui.
        assert_eq!(b.pay(None, 30, 0), Some(30));
        assert_eq!(b.pay(None, 30, 0), Some(30));
    }

    #[test]
    fn what_the_game_would_give_is_never_lost_nor_doubled() {
        let mut b = Bounty::default();
        b.earned(7, 60, true, 0);
        assert!(b.late(true, WAIT_MS - 1).is_empty());
        assert_eq!(b.late(true, WAIT_MS), [60]);
        // A sala falou tarde demais.
        assert_eq!(b.pay(Some(7), 50, WAIT_MS + 500), None);
        // Um inimigo só daqui sai na hora; se a sala ainda falar dele, já foi pago.
        assert_eq!(b.earned(9, 40, false, 0), Some(40));
        assert_eq!(b.pay(Some(9), 40, 100), None);
        // A sala fechou.
        b.earned(10, 20, true, 5_000);
        assert_eq!(b.late(false, 5_001), [20]);
    }

    #[test]
    fn a_payment_without_a_name_finds_who_fell() {
        let mut b = Bounty::default();
        b.seen(7, 20, true, 0);
        // O pagamento chega antes de a queda ser lida.
        b.nameless(20, 100);
        assert!(b.named(100).is_empty());
        b.seen(7, 20, false, 130);
        assert_eq!(b.named(130), [(Some(7), 20)]);
        // O mesmo corpo no chão não serve para outro pagamento: este é de um item ou de um chefe.
        b.seen(7, 20, false, 200);
        b.nameless(20, 200);
        assert!(b.named(200).is_empty());
        assert_eq!(b.named(200 + NAMELESS_MS), [(None, 20)]);
        // Dois iguais ao mesmo tempo, um pagamento para cada.
        b.seen(8, 20, false, 1_000);
        b.seen(9, 20, false, 1_000);
        b.nameless(20, 1_010);
        b.nameless(20, 1_020);
        assert_eq!(b.named(1_030), [(Some(8), 20), (Some(9), 20)]);
        // Numa partida mais difícil ele rende mais do que a tabela diz.
        b.seen(10, 100, false, 5_000);
        b.nameless(320, 5_010);
        assert_eq!(b.named(5_010 + NAMELESS_MS), [(Some(10), 320)]);
        // Quem levantou pode cair e render de novo.
        b.seen(7, 20, true, 30_000);
        b.seen(7, 20, false, 31_000);
        b.nameless(20, 31_000);
        assert_eq!(b.named(31_000), [(Some(7), 20)]);
    }

    #[test]
    fn who_was_already_dead_there_is_worth_nothing() {
        let mut b = Bounty::default();
        b.old(7, 0);
        assert_eq!(b.earned(7, 60, true, 10), None);
        assert!(b.late(true, WAIT_MS + 10).is_empty());
        // Voltou depois de um descanso: vale.
        b.earned(7, 60, true, PAID_MS);
        assert_eq!(b.late(true, PAID_MS + WAIT_MS), [60]);
    }
}
