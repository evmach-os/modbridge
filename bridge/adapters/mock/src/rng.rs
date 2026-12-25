//! Gerador pseudoaleatório xorshift64 determinístico (sem dependências).

/// Gerador xorshift64. Mesma semente = mesma sequência.
#[derive(Debug, Clone)]
pub struct XorShift64 {
    state: u64,
}

const GOLDEN: u64 = 0x9E37_79B9_7F4A_7C15;

impl XorShift64 {
    /// Cria o gerador a partir de uma semente qualquer (inclusive 0).
    pub fn new(seed: u64) -> Self {
        let mut state = seed ^ GOLDEN;
        if state == 0 {
            state = GOLDEN;
        }
        let mut rng = Self { state };
        // Descarta o primeiro valor para espalhar sementes pequenas.
        rng.next_u64();
        rng
    }

    /// Próximo valor de 64 bits.
    pub fn next_u64(&mut self) -> u64 {
        let mut x = self.state;
        x ^= x << 13;
        x ^= x >> 7;
        x ^= x << 17;
        self.state = x;
        x
    }

    /// Real uniforme em `[0, 1)`.
    pub fn next_f64(&mut self) -> f64 {
        (self.next_u64() >> 11) as f64 * (1.0 / (1u64 << 53) as f64)
    }

    /// Real uniforme em `[lo, hi)`.
    pub fn range_f64(&mut self, lo: f64, hi: f64) -> f64 {
        lo + (hi - lo) * self.next_f64()
    }

    /// Inteiro uniforme em `[lo, hi)` (`lo` se o intervalo for vazio).
    pub fn range_i64(&mut self, lo: i64, hi: i64) -> i64 {
        if hi <= lo {
            return lo;
        }
        let span = hi.abs_diff(lo);
        lo.wrapping_add((self.next_u64() % span) as i64)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn deterministic_for_same_seed() {
        let mut a = XorShift64::new(42);
        let mut b = XorShift64::new(42);
        for _ in 0..100 {
            assert_eq!(a.next_u64(), b.next_u64());
        }
        let mut c = XorShift64::new(43);
        assert_ne!(XorShift64::new(42).next_u64(), c.next_u64());
    }

    #[test]
    fn zero_seed_works_and_ranges_hold() {
        let mut r = XorShift64::new(0);
        for _ in 0..1000 {
            let f = r.next_f64();
            assert!((0.0..1.0).contains(&f));
            let i = r.range_i64(-5, 5);
            assert!((-5..5).contains(&i));
            let g = r.range_f64(2.0, 3.0);
            assert!((2.0..3.0).contains(&g));
        }
        assert_eq!(r.range_i64(7, 7), 7);
    }
}
