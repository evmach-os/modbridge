//! A conta de quando começar um quadro, para a placa que não tem o Reflex.
//!
//! Sem ela, com a placa no limite, o jogo entrega quadros mais depressa do que ela desenha: eles fazem fila, e os comandos já
//! lidos esperam junto. Aqui o quadro começa a tempo de chegar à placa quando ela termina o anterior.

use std::collections::VecDeque;
use std::time::{Duration, Instant};

/// Sem quadro por este tempo (carregando, alt-tab), a conta recomeça.
const PAUSE: Duration = Duration::from_millis(250);
const LONGEST: Duration = Duration::from_millis(100);
/// Começar um pouco cedo demais só custa este tempo; tarde demais, a placa para.
const MARGIN: f64 = 0.000_7;
/// Quanto cada quadro muda as médias.
const NEW: f64 = 0.1;
const MOST: usize = 8;
/// Sem nenhuma entrega por este tempo, com o jogo parado no começo de um quadro, não há mais nenhum a caminho.
const DRAINED: Duration = Duration::from_millis(90);
const DRAIN_AT_MOST: Duration = Duration::from_millis(300);

/// Em segundos: a média, e quanto ela costuma errar.
#[derive(Debug, Default, Clone, Copy)]
struct Usual {
    value: Option<f64>,
    off: f64,
}

impl Usual {
    fn add(&mut self, v: f64) {
        let old = self.value.unwrap_or(v);
        self.off += ((v - old).abs() - self.off) * NEW;
        self.value = Some(old + (v - old) * NEW);
    }
}

#[derive(Debug, Default)]
pub struct Queue {
    /// Quadros que começaram e ainda não foram entregues à placa.
    started: VecDeque<Instant>,
    /// Entregues e ainda não prontos.
    given: VecDeque<(u64, Instant)>,
    number: u64,
    /// A última entrega.
    presented: Option<Instant>,
    /// Quando a placa terminou o último.
    done: Option<Instant>,
    /// Do começo do quadro até ele ser entregue.
    lead: Usual,
    /// Quanto a placa leva em cada um.
    work: Usual,
}

impl Queue {
    /// O jogo quer começar um quadro em `now`: quando ele deve começar. Com `hold` falso, na hora.
    pub fn start(&mut self, now: Instant, hold: bool) -> Instant {
        let quiet = |at: Instant| now.saturating_duration_since(at) > PAUSE;
        if self.started.back().is_some_and(|s| quiet(*s)) {
            self.started.clear();
        }
        if self.done.is_some_and(quiet) {
            self.done = None;
        }
        let at = self.best().filter(|_| hold).unwrap_or(now);
        let at = at.clamp(now, now + LONGEST);
        if self.started.len() == MOST {
            self.started.pop_front();
        }
        self.started.push_back(at);
        at
    }

    /// Quem entra com o jogo andando não viu começar os quadros que já estão a caminho, e contaria um a menos para sempre. O jogo
    /// parou em `from`: eles já saíram todos? `true` = a conta recomeçou certa.
    pub fn drained(&mut self, from: Instant, now: Instant) -> bool {
        let last = self.presented.map_or(from, |p| p.max(from));
        let over = now.saturating_duration_since(last) >= DRAINED
            || now.saturating_duration_since(from) >= DRAIN_AT_MOST;
        if over {
            self.started.clear();
        }
        over
    }

    fn best(&self) -> Option<Instant> {
        let (done, lead, work) = (self.done?, self.lead.value?, self.work.value?);
        let ahead = self.started.len() + self.given.len();
        if ahead == 0 {
            return None;
        }
        let free = done + Duration::from_secs_f64(work * ahead as f64);
        free.checked_sub(Duration::from_secs_f64(lead + self.lead.off + MARGIN))
    }

    /// Tudo do quadro já foi entregue à placa. Devolve o número dele, para [`Self::finished`].
    pub fn present(&mut self, now: Instant) -> u64 {
        if let Some(s) = self.started.pop_front() {
            let took = now.saturating_duration_since(s);
            if took < PAUSE {
                self.lead.add(took.as_secs_f64());
            }
        }
        self.presented = Some(now);
        self.number += 1;
        self.given.push_back((self.number, now));
        self.number
    }

    /// A placa terminou o quadro `number` em `at`.
    pub fn finished(&mut self, number: u64, at: Instant) {
        while let Some((n, given)) = self.given.front().copied().filter(|(n, _)| *n <= number) {
            self.given.pop_front();
            // Se ela já estava parada, o começo de verdade foi antes da entrega: a conta sai curta, e assim só espera menos.
            let began = self.done.map_or(given, |d| d.max(given));
            let took = at.saturating_duration_since(began);
            if n == number && took < PAUSE {
                self.work.add(took.as_secs_f64());
            }
        }
        self.done = Some(at);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    struct Seen {
        /// Quadros por segundo.
        rate: f64,
        /// Do começo do quadro até a placa terminar, em ms.
        response: f64,
        waited: f64,
    }

    /// Um jogo que leva `cpu` e `gpu` ms por quadro, com no máximo 3 quadros à frente da placa.
    fn play(cpu: impl Fn(u32) -> f64, gpu: impl Fn(u32) -> f64, hold: bool) -> Seen {
        const FRAMES: u32 = 600;
        let ms = |v: f64| Duration::from_secs_f64(v / 1e3);
        let (mut q, zero) = (Queue::default(), Instant::now());
        let mut now = zero;
        let mut busy = zero;
        let mut flying: VecDeque<(u64, Instant)> = VecDeque::new();
        let (mut response, mut waited, mut count, mut from) = (0.0, 0.0, 0, None);
        let settle = |q: &mut Queue, flying: &mut VecDeque<(u64, Instant)>, now: Instant| {
            while let Some((n, at)) = flying.front().copied().filter(|(_, at)| *at <= now) {
                q.finished(n, at);
                flying.pop_front();
            }
        };
        for i in 0..FRAMES {
            settle(&mut q, &mut flying, now);
            let start = q.start(now, hold);
            let given = start + ms(cpu(i));
            settle(&mut q, &mut flying, given);
            let n = q.present(given);
            busy = busy.max(given) + ms(gpu(i));
            flying.push_back((n, busy));
            if i >= 100 {
                from.get_or_insert(start);
                count += 1;
                response += (busy - start).as_secs_f64() * 1e3;
                waited += (start - now).as_secs_f64() * 1e3;
            }
            // O `Present` só volta com lugar na fila.
            now = given;
            if flying.len() >= 3 {
                now = now.max(flying[flying.len() - 3].1);
            }
        }
        let n = f64::from(count);
        Seen {
            rate: n / (busy - from.unwrap()).as_secs_f64(),
            response: response / n,
            waited: waited / n,
        }
    }

    #[test]
    fn com_a_placa_no_limite_a_fila_some_e_a_velocidade_fica() {
        let free = play(|_| 5.0, |_| 16.0, false);
        let held = play(|_| 5.0, |_| 16.0, true);
        assert!(free.response > 45.0, "{}", free.response);
        assert!(held.response < 24.0, "{}", held.response);
        assert!(held.rate > free.rate * 0.98, "{} {}", held.rate, free.rate);
    }

    #[test]
    fn com_o_processador_no_limite_ninguem_espera() {
        let held = play(|_| 14.0, |_| 6.0, true);
        assert!(held.waited < 0.1, "{}", held.waited);
        assert!(held.rate > 71.0, "{}", held.rate);
    }

    #[test]
    fn quadros_irregulares_nao_deixam_a_placa_parada() {
        let cpu = |i: u32| 5.0 + f64::from(i * 7919 % 100) / 50.0;
        let gpu = |i: u32| 15.0 + f64::from(i * 104_729 % 100) / 50.0;
        let (free, held) = (play(cpu, gpu, false), play(cpu, gpu, true));
        assert!(held.rate > free.rate * 0.97, "{} {}", held.rate, free.rate);
        assert!(held.response < free.response * 0.6, "{}", held.response);
    }

    #[test]
    fn uma_cena_mais_leve_nao_fica_presa_no_ritmo_antigo() {
        let held = play(|_| 4.0, |i| if i < 100 { 30.0 } else { 10.0 }, true);
        assert!(held.rate > 92.0, "{}", held.rate);
    }

    #[test]
    fn entrar_com_o_jogo_andando_espera_os_que_estao_a_caminho() {
        let (mut q, zero) = (Queue::default(), Instant::now());
        let at = |ms: u64| zero + Duration::from_millis(ms);
        q.start(at(0), false);
        assert!(!q.drained(at(10), at(20)));
        q.present(at(40));
        q.start(at(41), false);
        assert!(!q.drained(at(10), at(125)), "saiu um há 85 ms");
        assert!(q.drained(at(10), at(131)));
        assert!(q.started.is_empty());
        q.present(at(300));
        assert!(q.drained(at(10), at(311)), "não segura o jogo para sempre");
    }

    #[test]
    fn depois_de_uma_pausa_comeca_na_hora() {
        let mut q = Queue::default();
        let mut now = Instant::now();
        for _ in 0..50 {
            now = q.start(now, true) + Duration::from_millis(5);
            let n = q.present(now);
            q.finished(n, now + Duration::from_millis(16));
        }
        let back = now + Duration::from_secs(3);
        assert_eq!(q.start(back, true), back);
    }
}
