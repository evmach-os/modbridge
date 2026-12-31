//! Quanto tempo do jogo o ModBridge gasta em cada quadro, por gancho. Desligado, medir custa uma leitura de memória comum; ligado, duas
//! consultas ao relógio por vez. Quem mostra os quadros chama [`frame`] no fim de cada um.
//!
//! Dois podem ligar, sem um desligar o outro: um teste ([`watch`], [`measure`]) e o registro dos quadros lentos ([`keep`], [`spent`]).

use std::sync::atomic::{AtomicU8, AtomicU64, Ordering::*};
use std::sync::{Mutex, MutexGuard, PoisonError};
use std::time::{Duration, Instant};

/// Quem está medindo: um bit para cada um.
static WATCHING: AtomicU8 = AtomicU8::new(0);
const TEST: u8 = 1;
const REGISTER: u8 = 2;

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
        Timer((WATCHING.load(Relaxed) != 0).then(|| (self, Instant::now())))
    }

    fn add(&self, ns: u64) {
        self.now.fetch_add(ns, Relaxed);
        self.times.fetch_add(1, Relaxed);
    }

    fn turn(&self) -> u64 {
        let ns = self.now.swap(0, Relaxed);
        self.all.fetch_add(ns, Relaxed);
        self.worst.fetch_max(ns, Relaxed);
        ns
    }

    pub fn name(&self) -> &'static str {
        self.name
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
    WATCHING.fetch_and(!TEST, Relaxed);
    if on {
        all.iter().for_each(|c| c.clear());
        WATCHING.fetch_or(TEST, Relaxed);
    }
}

/// O registro dos quadros lentos quer o tempo de cada trecho, sempre.
pub fn keep(on: bool) {
    if on {
        WATCHING.fetch_or(REGISTER, Relaxed);
    } else {
        WATCHING.fetch_and(!REGISTER, Relaxed);
    }
}

/// Um quadro acabou: quanto dele foi de `all`, em microssegundos, e qual gastou mais. `None` = ninguém está medindo.
pub fn spent(all: &[&'static Cost]) -> Option<(u32, u8)> {
    if WATCHING.load(Relaxed) == 0 {
        return None;
    }
    let (mut sum, mut top) = (0, (0, 0));
    for (i, cost) in all.iter().enumerate() {
        let ns = cost.turn();
        sum += ns;
        top = top.max((ns, i));
    }
    Some(((sum / 1000).min(u64::from(u32::MAX)) as u32, top.1 as u8))
}

pub fn watching() -> bool {
    WATCHING.load(Relaxed) & TEST != 0
}

/// Um quadro acabou.
pub fn frame(all: &[&'static Cost]) {
    if watching() {
        all.iter().for_each(|c| _ = c.turn());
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

/// O quadro anterior, e o tempo de cada um, enquanto se mede.
static BEATS: Mutex<(Option<Instant>, Vec<f64>)> = Mutex::new((None, Vec::new()));

fn beats() -> MutexGuard<'static, (Option<Instant>, Vec<f64>)> {
    BEATS.lock().unwrap_or_else(PoisonError::into_inner)
}

/// Um quadro foi mostrado: fecha a conta dele e guarda quanto durou.
pub fn beat(all: &[&'static Cost]) {
    if !watching() {
        return;
    }
    frame(all);
    let now = Instant::now();
    let mut beats = beats();
    if let Some(before) = beats.0.replace(now) {
        beats.1.push((now - before).as_secs_f64() * 1e3);
    }
}

/// Mede por uns segundos: os quadros e cada trecho. Trava quem chama, e não o jogo.
pub fn measure(seconds: u64, all: &[&'static Cost]) -> String {
    *beats() = (None, Vec::new());
    watch(true, all);
    std::thread::sleep(Duration::from_secs(seconds));
    watch(false, all);
    let times = std::mem::take(&mut beats().1);
    let frames = times.len() as u64;
    format!("{}\n{}", told(times), report(all, frames))
}

/// O resumo de uma lista de quadros, em milissegundos.
fn told(mut all: Vec<f64>) -> String {
    all.sort_by(f64::total_cmp);
    let at = |part: f64| all.get((all.len() as f64 * part) as usize).copied();
    let [half, p95, p99] = [0.5, 0.95, 0.99].map(|p| at(p).unwrap_or(f64::NAN));
    let mean = all.iter().sum::<f64>() / all.len().max(1) as f64;
    let worst = all.last().copied().unwrap_or(f64::NAN);
    format!(
        "{} quadros: média {mean:.2} ms, metade {half:.2}, p95 {p95:.2}, p99 {p99:.2}, pior {worst:.2}",
        all.len()
    )
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_worst_frame_is_not_hidden_by_the_mean() {
        let mut all = vec![10.0; 99];
        all.push(110.0);
        let said = told(all);
        assert_eq!(
            said,
            "100 quadros: média 11.00 ms, metade 10.00, p95 10.00, p99 110.00, pior 110.00"
        );
        assert!(told(Vec::new()).starts_with("0 quadros"));
    }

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
        // O registro mede sozinho, e um teste que acaba não o desliga.
        static OTHER: Cost = Cost::new("outro");
        let both: &[&'static Cost] = &[&HOOK, &OTHER];
        assert_eq!(spent(both), None, "desligado, não mede");
        keep(true);
        assert!(!watching(), "o registro não é um teste");
        HOOK.add(1_500_000);
        OTHER.add(2_000_000);
        assert_eq!(spent(both), Some((3_500, 1)));
        assert_eq!(spent(both), Some((0, 1)), "já fechou a conta");
        watch(true, both);
        watch(false, both);
        assert!(OTHER.start().0.is_some());
        keep(false);
        assert!(OTHER.start().0.is_none());
    }
}
