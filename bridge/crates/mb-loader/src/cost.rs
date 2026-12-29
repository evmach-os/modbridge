//! Quanto tempo do jogo o ModBridge gasta em cada quadro, por gancho. Desligado, medir custa uma leitura de memória comum; ligado, duas
//! consultas ao relógio por vez. Quem mostra os quadros chama [`frame`] no fim de cada um.

use std::sync::atomic::{AtomicBool, AtomicU64, Ordering::*};
use std::time::Instant;

static WATCHING: AtomicBool = AtomicBool::new(false);

/// Um trecho nosso que roda dentro do jogo.
pub struct Cost {
    name: &'static str,
    /// Neste quadro, em todos, e no pior deles, em nanossegundos.
    now: AtomicU64,
    all: AtomicU64,
    worst: AtomicU64,
    times: AtomicU64,
}

/// Conta até sair de vista.
pub struct Timer(Option<(&'static Cost, Instant)>);

impl Drop for Timer {
    fn drop(&mut self) {
        if let Some((cost, from)) = self.0 {
            cost.add(from.elapsed().as_nanos() as u64);
        }
    }
}

impl Cost {
    pub const fn new(name: &'static str) -> Self {
        Self {
            name,
            now: AtomicU64::new(0),
            all: AtomicU64::new(0),
            worst: AtomicU64::new(0),
            times: AtomicU64::new(0),
        }
    }

    pub fn start(&'static self) -> Timer {
        Timer(WATCHING.load(Relaxed).then(|| (self, Instant::now())))
    }

    fn add(&self, ns: u64) {
        self.now.fetch_add(ns, Relaxed);
        self.times.fetch_add(1, Relaxed);
    }

    fn turn(&self) {
        let ns = self.now.swap(0, Relaxed);
        self.all.fetch_add(ns, Relaxed);
        self.worst.fetch_max(ns, Relaxed);
    }

    fn clear(&self) {
        for n in [&self.now, &self.all, &self.worst, &self.times] {
            n.store(0, Relaxed);
        }
    }

    /// Milissegundos por quadro, no pior quadro, e vezes por quadro.
    pub fn told(&self, frames: u64) -> [f64; 3] {
        let per = |n: &AtomicU64| n.load(Relaxed) as f64 / frames.max(1) as f64;
        [
            per(&self.all) / 1e6,
            self.worst.load(Relaxed) as f64 / 1e6,
            per(&self.times),
        ]
    }
}

/// Liga, do zero, ou desliga.
pub fn watch(on: bool, all: &[&'static Cost]) {
    WATCHING.store(false, Relaxed);
    if on {
        all.iter().for_each(|c| c.clear());
        WATCHING.store(true, Relaxed);
    }
}

pub fn watching() -> bool {
    WATCHING.load(Relaxed)
}

/// Um quadro acabou.
pub fn frame(all: &[&'static Cost]) {
    if watching() {
        all.iter().for_each(|c| c.turn());
    }
}

/// Uma linha por trecho.
pub fn report(all: &[&'static Cost], frames: u64) -> String {
    let line = |c: &&'static Cost| {
        let [ms, worst, times] = c.told(frames);
        format!(
            "{}: {ms:.3} ms por quadro, pior {worst:.3} ms, {times:.1} vezes",
            c.name
        )
    };
    all.iter().map(line).collect::<Vec<_>>().join("\n")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn each_frame_is_counted_apart_and_only_while_watching() {
        static HOOK: Cost = Cost::new("gancho");
        let all: &[&'static Cost] = &[&HOOK];
        drop(HOOK.start());
        assert_eq!(HOOK.told(1), [0.0; 3], "desligado, não conta");
        watch(true, all);
        for ns in [1_000_000, 3_000_000] {
            HOOK.add(ns);
            frame(all);
        }
        assert_eq!(HOOK.told(2), [2.0, 3.0, 1.0]);
        assert_eq!(
            report(all, 2),
            "gancho: 2.000 ms por quadro, pior 3.000 ms, 1.0 vezes"
        );
        drop(HOOK.start());
        assert!(HOOK.told(2)[2] > 1.0);
        watch(false, all);
        watch(true, all);
        assert_eq!(HOOK.told(2), [0.0; 3], "ligar de novo começa do zero");
        watch(false, all);
    }
}
