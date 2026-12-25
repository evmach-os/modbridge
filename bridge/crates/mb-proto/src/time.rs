//! Relógio de parede em Unix epoch (ms / µs), como o protocolo exige.

use std::time::{SystemTime, UNIX_EPOCH};

/// Milissegundos desde o Unix epoch (0 se o relógio estiver antes de 1970).
pub fn now_unix_ms() -> i64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| i64::try_from(d.as_millis()).unwrap_or(i64::MAX))
        .unwrap_or(0)
}

/// Microssegundos desde o Unix epoch (0 se o relógio estiver antes de 1970).
pub fn now_unix_us() -> i64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| i64::try_from(d.as_micros()).unwrap_or(i64::MAX))
        .unwrap_or(0)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn clock_is_after_2020() {
        assert!(now_unix_ms() > 1_577_836_800_000);
        assert!(now_unix_us() > 1_577_836_800_000_000);
    }
}
