//! Quanto tempo o toque toma de cada quadro: média, 99% e pior.

use std::fmt;
use std::sync::atomic::{AtomicU32, AtomicU64, Ordering::Relaxed};
use std::time::Duration;

/// Cada faixa tem 10 µs; a última guarda tudo o que passa.
const STEP: u64 = 10_000;
const STEPS: usize = 400;

/// Só soma: pode ser usado em qualquer thread, sem trava.
pub struct Meter {
    steps: [AtomicU32; STEPS],
    total: AtomicU64,
    worst: AtomicU64,
}

impl Default for Meter {
    fn default() -> Self {
        Self::new()
    }
}

impl Meter {
    pub const fn new() -> Self {
        Self {
            steps: [const { AtomicU32::new(0) }; STEPS],
            total: AtomicU64::new(0),
            worst: AtomicU64::new(0),
        }
    }

    pub fn add(&self, time: Duration) {
        let ns = time.as_nanos() as u64;
        self.steps[((ns / STEP) as usize).min(STEPS - 1)].fetch_add(1, Relaxed);
        self.total.fetch_add(ns, Relaxed);
        self.worst.fetch_max(ns, Relaxed);
    }

    pub fn clear(&self) {
        for s in &self.steps {
            s.store(0, Relaxed);
        }
        self.total.store(0, Relaxed);
        self.worst.store(0, Relaxed);
    }
}

impl fmt::Display for Meter {
    fn fmt(&self, f: &mut fmt::Formatter) -> fmt::Result {
        let steps = self.steps.each_ref().map(|s| u64::from(s.load(Relaxed)));
        let count: u64 = steps.iter().sum();
        if count == 0 {
            return f.write_str("nenhum quadro");
        }
        let worst = self.worst.load(Relaxed);
        let mut seen = 0;
        let at = steps.iter().position(|n| {
            seen += n;
            seen * 100 >= count * 99
        });
        // O fim da faixa, sem passar do pior.
        let most = at
            .filter(|i| i + 1 < STEPS)
            .map_or(worst, |i| ((i as u64 + 1) * STEP).min(worst));
        write!(
            f,
            "média {} µs, 99% até {} µs, pior {} µs em {count} quadros",
            self.total.load(Relaxed) / count / 1000,
            most / 1000,
            worst / 1000
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn media_99_e_pior() {
        let m = Meter::new();
        assert_eq!(m.to_string(), "nenhum quadro");
        for _ in 0..99 {
            m.add(Duration::from_micros(95));
        }
        m.add(Duration::from_micros(9_000));
        assert_eq!(
            m.to_string(),
            "média 184 µs, 99% até 100 µs, pior 9000 µs em 100 quadros"
        );
        m.add(Duration::from_micros(9_000));
        assert!(m.to_string().contains("99% até 9000 µs"));
        m.clear();
        assert_eq!(m.to_string(), "nenhum quadro");
    }
}
