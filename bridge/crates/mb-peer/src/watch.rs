//! Como anda a rede com cada pessoa, para o registro. "Travou", "não morreu" e "sumiu" quase sempre começam numa falha daqui, e sem isto o
//! registro de quem jogou não diz se houve uma.

use std::time::{Duration, Instant};

/// De quanto em quanto tempo sai uma linha.
const EVERY: Duration = Duration::from_secs(60);
/// Sem pose por mais que isto, os jogos já dão o outro por calado.
const GAP: Duration = Duration::from_millis(500);
/// Mais que isto não é falha da rede: o jogo de lá está parado ou carregando.
const PAUSE: Duration = Duration::from_secs(10);

#[derive(Default)]
pub struct Watch {
    begun: Option<Instant>,
    pings: Vec<u32>,
    /// Enviados e perdidos no começo do minuto, e agora.
    packets: [(u64, u64); 2],
    pose: Option<Instant>,
    longest: Duration,
    gaps: u32,
}

impl Watch {
    /// Chegou uma pose.
    pub fn pose(&mut self, now: Instant) {
        let Some(last) = self.pose.replace(now) else {
            return;
        };
        let gap = now.saturating_duration_since(last);
        if gap < PAUSE {
            self.longest = self.longest.max(gap);
            self.gaps += u32::from(gap > GAP);
        }
    }

    /// Uma vez por segundo. Devolve a linha do minuto, quando é hora.
    pub fn second(&mut self, ping_ms: u32, sent: u64, lost: u64, now: Instant) -> Option<String> {
        let begun = *self.begun.get_or_insert_with(|| {
            self.packets[0] = (sent, lost);
            now
        });
        self.pings.push(ping_ms);
        self.packets[1] = (sent, lost);
        (now - begun >= EVERY).then(|| {
            let line = self.line();
            let (pose, last) = (self.pose, self.packets[1]);
            *self = Self {
                begun: Some(now),
                packets: [last, last],
                pose,
                ..Self::default()
            };
            line
        })
    }

    /// O que se viu desde a última linha.
    pub fn line(&self) -> String {
        let mut pings = self.pings.clone();
        pings.sort_unstable();
        let at = |i: usize| pings.get(i).copied().unwrap_or_default();
        let [(sent, lost), (all, gone)] = self.packets;
        let sent = all.saturating_sub(sent).max(1);
        let loss = gone.saturating_sub(lost) as f64 * 100.0 / sent as f64;
        format!(
            "ping de {} a {} ms, no meio {}; perda de {loss:.1} %; maior tempo sem pose {} ms, {} vezes acima de {} ms",
            at(0),
            at(pings.len().saturating_sub(1)),
            at(pings.len() / 2),
            self.longest.as_millis(),
            self.gaps,
            GAP.as_millis(),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_minute_makes_one_line_and_starts_over() {
        let t = Instant::now();
        let at = |ms: u64| t + Duration::from_millis(ms);
        let mut w = Watch::default();
        for ms in [0, 30, 60, 760, 790] {
            w.pose(at(ms));
        }
        let mut lines = Vec::new();
        for s in 0..=60u64 {
            let ping = if s == 30 { 400 } else { 80 };
            lines.extend(w.second(ping, 1_000 + s * 100, 5 + s, at(s * 1_000)));
        }
        assert_eq!(
            lines,
            [
                "ping de 80 a 400 ms, no meio 80; perda de 1.0 %; maior tempo sem pose 700 ms, 1 vezes acima de 500 ms"
            ]
        );
        assert!(w.line().contains("sem pose 0 ms, 0 vezes"), "recomeçou");
    }

    #[test]
    fn a_loading_game_is_not_a_bad_network() {
        let t = Instant::now();
        let mut w = Watch::default();
        w.pose(t);
        w.pose(t + Duration::from_secs(25));
        assert!(w.line().contains("sem pose 0 ms"));
    }
}
