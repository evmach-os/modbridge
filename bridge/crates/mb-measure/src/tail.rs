//! O que se diz de uma lista de quadros: a média esconde os engasgos, e as metas falam dos piores.

use std::time::Duration;

/// 99,9% dos quadros abaixo disto: mais de 50 por segundo.
pub const GOAL: Duration = Duration::from_millis(20);
/// O 0,1% low abaixo disto. É também o que o registro chama de quadro lento.
pub const SLOW: Duration = Duration::from_millis(16);
/// Com menos que isto, o percentil 99,9 é o de um ou dois quadros.
pub const ENOUGH: usize = 3000;
/// Com menos que isto, o 0,1% low é a média de menos de dez quadros.
pub const ENOUGH_FOR_LOW: usize = 10_000;

/// Tempos em milissegundos.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Tail {
    pub count: usize,
    pub mean: f32,
    pub p99: f32,
    /// 99,9% dos quadros ficam até aqui.
    pub p999: f32,
    /// A média dos quadros mais lentos: 1 em cada 100, e 1 em cada 1000.
    pub low1: f32,
    pub low01: f32,
    /// A parte dos quadros abaixo de [`GOAL`], de 0 a 1, e quantos não ficaram.
    pub under: f32,
    pub over: usize,
    /// Quantos não ficaram abaixo de [`SLOW`].
    pub slow: usize,
    pub worst: f32,
}

impl Tail {
    /// `waits`: o tempo de cada quadro, em segundos, em qualquer ordem.
    pub fn of(waits: &mut [f32]) -> Option<Self> {
        waits.sort_by(f32::total_cmp);
        let count = waits.len();
        let worst = waits.last()? * 1e3;
        // O menor tempo que cobre `part` de cada mil quadros.
        let at = |part: usize| waits[(count * part).div_ceil(1000).max(1) - 1] * 1e3;
        let mean = |some: &[f32]| {
            let all: f64 = some.iter().map(|w| f64::from(*w)).sum();
            (all / some.len() as f64 * 1e3) as f32
        };
        let low = |one_in: usize| mean(&waits[count - count.div_ceil(one_in)..]);
        let over = |limit: Duration| {
            let limit = limit.as_secs_f32();
            count - waits.partition_point(|w| *w < limit)
        };
        let late = over(GOAL);
        Some(Self {
            count,
            mean: mean(waits),
            p99: at(990),
            p999: at(999),
            low1: low(100),
            low01: low(1000),
            under: (count - late) as f32 / count as f32,
            over: late,
            slow: over(SLOW),
            worst,
        })
    }

    pub fn is_enough(&self) -> bool {
        self.count >= ENOUGH
    }

    /// 99,9% abaixo de [`GOAL`]?
    pub fn is_met(&self) -> bool {
        self.over * 1000 <= self.count
    }

    /// O 0,1% low abaixo de [`SLOW`]?
    pub fn is_quick(&self) -> bool {
        self.low01 < SLOW.as_secs_f32() * 1e3
    }

    /// A parte abaixo de [`GOAL`], em %, para baixo: 99,996 não é 100.
    pub fn under_percent(&self) -> f64 {
        let good = (self.count - self.over) as u64;
        (good * 10_000 / self.count as u64) as f64 / 100.0
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn near(a: f32, b: f32) -> bool {
        (a - b).abs() < 1e-2
    }

    #[test]
    fn the_tail_of_a_run() {
        assert_eq!(Tail::of(&mut []), None);
        // 4 lentos em 4000: na conta certa, ainda 99,9%.
        let mut all = vec![0.015; 3996];
        all.extend([0.030, 0.025, 0.050, 0.020]);
        let t = Tail::of(&mut all).unwrap();
        assert_eq!((t.count, t.over, t.slow), (4000, 4, 4));
        assert!(near(t.p999, 15.0) && near(t.worst, 50.0));
        assert!((t.under - 0.999).abs() < 1e-6);
        assert!(t.is_met() && t.is_enough());
        // Um a mais e não é.
        all[0] = 0.021;
        let t = Tail::of(&mut all).unwrap();
        assert!(!t.is_met() && t.over == 5 && t.p999 >= 20.0, "{t:?}");
        let few = Tail::of(&mut [0.01, 0.03]).unwrap();
        assert!(!few.is_enough() && !few.is_met());
        assert!(near(few.p999, 30.0));
    }

    #[test]
    fn the_lows_are_the_mean_of_the_slowest() {
        let mut all = vec![0.010; 9_900];
        all.extend(vec![0.015; 90]);
        all.extend(vec![0.030; 10]);
        let t = Tail::of(&mut all).unwrap();
        assert!(near(t.low01, 30.0) && near(t.low1, 16.5), "{t:?}");
        assert!(!t.is_quick() && t.is_met());
        assert_eq!((t.slow, t.under_percent()), (10, 99.9));
        // Um quadro só ainda tem um pior.
        let one = Tail::of(&mut [0.012]).unwrap();
        assert!(near(one.low01, 12.0) && near(one.low1, 12.0) && one.is_quick());
    }

    #[test]
    fn the_share_never_rounds_up() {
        let mut all = vec![0.01; 29_999];
        all.push(0.02);
        assert_eq!(Tail::of(&mut all).unwrap().under_percent(), 99.99);
    }
}
