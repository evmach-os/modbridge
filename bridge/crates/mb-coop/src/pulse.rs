//! O caminho de cada golpe, para o log: o que saiu daqui, o que quem hospeda respondeu e quanto demorou. Uma vida que não muda no outro
//! jogo se explica por aqui. Escreve quando algo acontece, no máximo uma linha por segundo de cada inimigo.

use std::collections::HashMap;

use crate::Someone;

const CALM_MS: i64 = 1_000;
/// Um golpe sem resposta por este tempo se perdeu.
const LOST_MS: i64 = 2_000;

#[derive(Default)]
struct One {
    /// O que já saiu sem resposta: quanto, e desde quando.
    sent: Option<(f64, i64)>,
    /// Já se disse que ninguém respondeu.
    lost: bool,
    told_ms: Option<i64>,
    hidden: u32,
    health: Option<i32>,
    /// Já se disse que perdeu vida sem ninguém contar.
    bare: bool,
}

#[derive(Default)]
pub(crate) struct Pulse {
    all: HashMap<u32, One>,
    lines: Vec<String>,
}

impl Pulse {
    fn tell(&mut self, id: u32, always: bool, now: i64, what: &str) {
        let one = self.all.entry(id).or_default();
        if !always && one.told_ms.is_some_and(|at| now - at < CALM_MS) {
            one.hidden += 1;
            return;
        }
        let more = match std::mem::take(&mut one.hidden) {
            0 => String::new(),
            n => format!(" (e mais {n} antes)"),
        };
        one.told_ms = Some(now);
        self.lines.push(format!("vida de {id:#010x}: {what}{more}"));
    }

    /// Um golpe daqui foi contado a quem hospeda.
    pub fn sent(&mut self, id: u32, amount: f64, now: i64) {
        self.all
            .entry(id)
            .or_default()
            .sent
            .get_or_insert((0.0, now))
            .0 += amount;
        self.tell(id, false, now, &format!("golpe daqui de {amount:.0}"));
    }

    /// Um golpe de um amigo chegou, para um inimigo daqui.
    pub fn came(&mut self, who: &Someone, amount: f64, taken: bool, now: i64) {
        let had = who.health[0];
        let what = match taken {
            true => format!("golpe de um amigo de {amount:.0}, tinha {had}"),
            false => format!("golpe de um amigo de {amount:.0} sem efeito, tinha {had}"),
        };
        self.tell(who.id, false, now, &what);
    }

    /// Quem hospeda disse quanta vida há; `set` = o que isso mudou aqui.
    pub fn answered(&mut self, who: &Someone, host: [f64; 2], set: Option<i32>, now: i64) {
        let one = self.all.entry(who.id).or_default();
        let Some((amount, at)) = one.sent.take() else {
            return;
        };
        let lost = std::mem::take(&mut one.lost);
        let [health, max] = host;
        let here = set.map_or("nada mudou".into(), |v| format!("passou a {v}"));
        let what = format!(
            "resposta a {amount:.0} em {} ms: {health:.0} de {max:.0} no host; aqui tinha {} e {here}",
            now - at,
            who.health[0]
        );
        self.tell(who.id, lost, now, &what);
    }

    /// Um passo. `copies` = os inimigos que seguem os de quem hospeda, e o que a sala guarda da vida de cada um.
    pub fn watch(&mut self, all: &[Someone], copies: &[(u32, Option<String>)], now: i64) {
        self.all.retain(|id, _| all.iter().any(|s| s.id == *id));
        for (id, guard) in copies {
            let Some(who) = all.iter().find(|s| s.id == *id) else {
                continue;
            };
            let one = self.all.entry(*id).or_default();
            let before = one.health.replace(who.health[0]);
            let kept = guard.as_deref().unwrap_or("nenhuma");
            if one.sent.is_some_and(|(_, at)| now - at >= LOST_MS) && !one.lost {
                one.lost = true;
                let what = format!(
                    "SEM RESPOSTA há {LOST_MS} ms; aqui {} de {}, guarda: {kept}",
                    who.health[0], who.health[1]
                );
                self.tell(*id, true, now, &what);
            } else if guard.is_none() && !one.bare && before.is_some_and(|b| who.health[0] < b) {
                one.bare = true;
                let what = format!("SEM GUARDA: caiu para {} e ninguém contou", who.health[0]);
                self.tell(*id, true, now, &what);
            }
        }
    }

    /// O que outra parte tem a dizer no registro.
    pub fn note(&mut self, lines: Vec<String>) {
        self.lines.extend(lines);
    }

    pub fn lines(&mut self) -> Vec<String> {
        std::mem::take(&mut self.lines)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn foe(health: i32) -> Someone {
        Someone {
            id: 5,
            health: [health, 1000],
            ..Someone::default()
        }
    }

    #[test]
    fn a_blow_and_its_answer_make_few_lines() {
        let mut p = Pulse::default();
        for i in 0..30 {
            p.sent(5, 10.0, i * 16);
        }
        assert_eq!(p.lines().len(), 1, "trinta golpes seguidos, uma linha");
        p.answered(&foe(700), [700.0, 1000.0], None, 1_200);
        let all = p.lines();
        assert!(
            all[0].contains("resposta a 300 em 1200 ms: 700 de 1000"),
            "{all:?}"
        );
        assert!(all[0].contains("e mais 29 antes"), "{all:?}");
        p.answered(&foe(700), [700.0, 1000.0], None, 5_000);
        assert!(
            p.lines().is_empty(),
            "sem golpe, a vida repetida não é novidade"
        );
    }

    #[test]
    fn a_blow_nobody_answers_is_told_once_with_the_guard() {
        let mut p = Pulse::default();
        let copies = [(5, Some("certo 900".to_string()))];
        p.sent(5, 100.0, 0);
        p.lines();
        for now in (0..10_000).step_by(16) {
            p.watch(&[foe(900)], &copies, now);
        }
        let all = p.lines();
        assert_eq!(all.len(), 1, "{all:?}");
        assert!(all[0].contains("SEM RESPOSTA") && all[0].contains("certo 900"));
        // A resposta que chega tarde também aparece.
        p.answered(&foe(900), [800.0, 1000.0], Some(800), 10_100);
        assert_eq!(p.lines().len(), 1);
    }

    #[test]
    fn life_lost_without_a_guard_is_told_once() {
        let mut p = Pulse::default();
        for (i, health) in [1000, 900, 800].into_iter().enumerate() {
            p.watch(&[foe(health)], &[(5, None)], i as i64 * 16);
        }
        let all = p.lines();
        assert!(all.len() == 1 && all[0].contains("SEM GUARDA"), "{all:?}");
        p.watch(&[], &[], 100);
        assert!(p.all.is_empty());
    }
}
