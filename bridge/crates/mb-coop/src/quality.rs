//! Como o corpo de um amigo está seguindo o dele, para o registro: uma conta a cada [`EVERY_MS`].

use crate::chase::Why;

pub const EVERY_MS: i64 = 30_000;
/// Menos leituras que isto não dizem nada.
const ENOUGH: usize = 50;

#[derive(Default)]
pub struct Quality {
    since: Option<i64>,
    /// Distâncias, em centímetros.
    apart: Vec<u16>,
    jumps: [u32; 4],
    longest: f32,
}

#[derive(Clone, Debug, PartialEq)]
pub struct Report {
    pub key: u32,
    pub apart_p95: f32,
    /// Quanto os quadros dele oscilam na chegada, em ms.
    pub jitter_ms: f32,
    pub jumps: u32,
    /// Quantos de cada motivo, e o maior.
    pub why: String,
}

impl Quality {
    pub fn saw(&mut self, apart: f32) {
        self.apart.push((apart * 100.0).clamp(0.0, 65_000.0) as u16);
    }

    pub fn jumped(&mut self, why: Why, by: f32) {
        self.jumps[why as usize] += 1;
        self.longest = self.longest.max(by);
    }

    pub fn report(&mut self, key: u32, jitter_ms: f32, now: i64) -> Option<Report> {
        if now - *self.since.get_or_insert(now) < EVERY_MS {
            return None;
        }
        let mut old = std::mem::take(self);
        self.since = Some(now);
        let jumps = old.jumps.iter().sum();
        if old.apart.len() < ENOUGH && jumps == 0 {
            return None;
        }
        old.apart.sort_unstable();
        let at = old.apart.len().saturating_sub(1) * 95 / 100;
        let names = ["levado", "altura", "preso", "longe"];
        let mut why: Vec<String> = (names.iter().zip(old.jumps))
            .filter(|(_, n)| *n > 0)
            .map(|(name, n)| format!("{name} {n}"))
            .collect();
        if jumps > 0 {
            why.push(format!("maior {:.1} m", old.longest));
        }
        Some(Report {
            key,
            apart_p95: f32::from(old.apart.get(at).copied().unwrap_or(0)) / 100.0,
            jitter_ms,
            jumps,
            why: why.join(", "),
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn one_line_each_half_minute_and_none_without_the_friend() {
        let mut q = Quality::default();
        assert_eq!(q.report(7, 2.0, 0), None);
        for n in 0..100u8 {
            q.saw(f32::from(n) / 100.0);
        }
        q.jumped(Why::Stuck, 2.5);
        assert_eq!(q.report(7, 2.0, 29_999), None);
        let r = q.report(7, 2.0, 30_000).unwrap();
        assert_eq!((r.jumps, r.apart_p95), (1, 0.94));
        assert_eq!(r.why, "preso 1, maior 2.5 m");
        assert_eq!(q.report(7, 2.0, 60_000), None);
    }
}
