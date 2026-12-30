//! Só para as provas: onde vai o tempo de um quadro que saiu caro, trecho por trecho. Sem `MODBRIDGE_PROVA_TRECHOS` (o limite, em
//! microssegundos), cada chamada é uma leitura de memória.
//!
//! A thread que chama [`begin`] marca com [`lap`] o fim de cada trecho; [`end`] devolve o texto dos quadros que passaram do limite e, a cada
//! dez segundos, a média de cada trecho. Num quadro caro diz também quanto a thread trabalhou de fato: bem menos que o quadro quer dizer
//! que ela ficou parada (o Windows deu a vez a outra, ou esperava alguém), e não que o trecho é pesado.

use std::cell::RefCell;
use std::sync::OnceLock;
use std::time::{Duration, Instant};

const EVERY: Duration = Duration::from_secs(10);

#[derive(Default)]
struct Laps {
    begun: Option<Instant>,
    last: Option<Instant>,
    /// O nome, quanto levou neste quadro, em todos e no pior.
    all: Vec<(&'static str, [u64; 3])>,
    frames: u64,
    told: Option<Instant>,
    /// Os ciclos da thread no começo do quadro, e quantos ela gasta por microssegundo quando não para.
    spun: u64,
    pace: f64,
}

thread_local!(static LAPS: RefCell<Laps> = RefCell::default());

fn limit() -> Option<u64> {
    static LIMIT: OnceLock<Option<u64>> = OnceLock::new();
    *LIMIT.get_or_init(|| std::env::var("MODBRIDGE_PROVA_TRECHOS").ok()?.parse().ok())
}

pub fn begin() {
    if limit().is_some() {
        let now = Some(Instant::now());
        LAPS.with_borrow_mut(|l| (l.begun, l.last, l.spun) = (now, now, spun()));
    }
}

/// Acabou o trecho `name`, que começou no fim do anterior.
pub fn lap(name: &'static str) {
    if limit().is_some() {
        LAPS.with_borrow_mut(|l| l.lap(name, Instant::now()));
    }
}

pub fn end() -> Vec<String> {
    let Some(limit) = limit() else {
        return Vec::new();
    };
    LAPS.with_borrow_mut(|l| l.end(limit, Instant::now(), spun()))
}

/// Os ciclos que esta thread já gastou; parada, ela não gasta.
#[cfg(windows)]
fn spun() -> u64 {
    #[link(name = "kernel32")]
    unsafe extern "system" {
        fn GetCurrentThread() -> isize;
        fn QueryThreadCycleTime(thread: isize, cycles: *mut u64) -> i32;
    }
    let mut cycles = 0;
    // SAFETY: a própria thread, e o número é nosso.
    unsafe { QueryThreadCycleTime(GetCurrentThread(), &mut cycles) };
    cycles
}

#[cfg(not(windows))]
fn spun() -> u64 {
    0
}

impl Laps {
    fn lap(&mut self, name: &'static str, now: Instant) {
        let Some(last) = self.last.replace(now) else {
            return;
        };
        let us = (now - last).as_nanos() as u64 / 100;
        match self.all.iter_mut().find(|(n, _)| *n == name) {
            Some((_, [this, ..])) => *this += us,
            None => self.all.push((name, [us, 0, 0])),
        }
    }

    fn end(&mut self, limit: u64, now: Instant, spun: u64) -> Vec<String> {
        self.lap("resto", now);
        let Some(begun) = self.begun.take() else {
            return Vec::new();
        };
        self.last = None;
        let us = |tenths: u64| tenths as f64 / 10.0;
        let mut told = Vec::new();
        let whole = (now - begun).as_micros() as u64;
        let spun = spun.saturating_sub(self.spun) as f64;
        self.pace = self.pace.max(spun / whole.max(100) as f64);
        if whole >= limit {
            let mut top: Vec<_> = self.all.iter().map(|(n, t)| (t[0], *n)).collect();
            top.sort_by(|a, b| b.cmp(a));
            let top = top.iter().take(6).filter(|(t, _)| *t > 0);
            let top: Vec<_> = top.map(|(t, n)| format!("{n} {:.0}", us(*t))).collect();
            told.push(format!(
                "quadro caro, {whole} µs: {}; a thread trabalhou {:.0}",
                top.join(", "),
                spun / self.pace.max(1.0)
            ));
        }
        self.frames += 1;
        for (_, [this, sum, worst]) in &mut self.all {
            (*sum, *worst) = (*sum + *this, (*worst).max(*this));
            *this = 0;
        }
        if now - *self.told.get_or_insert(now) >= EVERY {
            let frames = self.frames as f64;
            let all = self.all.iter();
            let all: Vec<_> = all
                .map(|(n, [_, sum, worst])| {
                    format!("{n} {:.1}/{:.0}", us(*sum) / frames, us(*worst))
                })
                .collect();
            told.push(format!(
                "trechos, média/pior em µs, {frames} quadros: {}",
                all.join(", ")
            ));
            (self.told, self.frames) = (Some(now), 0);
            self.all.clear();
        }
        told
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn it_tells_what_took_the_time_of_a_dear_frame() {
        let start = Instant::now();
        let us = |n| start + Duration::from_micros(n);
        let mut laps = Laps::default();
        let mut frame = |from: u64, limit| {
            (laps.begun, laps.last, laps.spun) = (Some(us(from)), Some(us(from)), from * 2);
            laps.lap("ler", us(from + 100));
            laps.lap("portas", us(from + 3_500));
            // No terceiro quadro a thread ficou parada a maior parte do tempo.
            let worked = if from > 10_000 { 600 } else { 3_600 };
            laps.end(limit, us(from + 3_600), (from + worked) * 2)
        };
        assert!(frame(0, 5_000).is_empty());
        let told = frame(10_000, 3_000);
        assert_eq!(told.len(), 1);
        assert!(told[0].contains("3600 µs: portas 3400, ") && told[0].contains("ler 100"));
        assert!(told[0].ends_with("a thread trabalhou 3600"));
        let mean = frame(11_000_000, 3_000);
        assert!(mean[0].ends_with("a thread trabalhou 600"));
        assert!(mean[1].contains("3 quadros: ler 100.0/100, portas 3400.0/3400"));
    }
}
