//! Uma internet de mentira entre o convidado e o host, para os testes neste computador: atrasa (sem trocar a ordem), oscila, engasga de vez
//! em quando e perde pacotes. Sem ela, os dois lados conversam em microssegundos, e o que treme ou se desencontra numa partida de verdade
//! não aparece.

use std::cmp::Reverse;
use std::collections::BinaryHeap;
use std::net::{SocketAddr, UdpSocket};
use std::sync::{Arc, Mutex, PoisonError};
use std::time::{Duration, Instant};

/// Os tempos são de um caminho só: o ping é o dobro.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Rough {
    pub delay_ms: f64,
    /// Quanto cada pacote varia, para mais ou para menos.
    pub jitter_ms: f64,
    /// De 0 a 100.
    pub loss: f64,
    /// Um engasgo deste tamanho, em média a cada `hiccup_every_ms`. Zero = nunca.
    pub hiccup_ms: f64,
    pub hiccup_every_ms: f64,
}

impl Rough {
    /// Duas casas longe uma da outra, as duas no cabo: o ping quase não oscila, perdem-se cinco pacotes em mil, e há um engasgo pequeno a cada
    /// 20 s.
    pub fn wired(ping_ms: f64) -> Self {
        Self {
            delay_ms: ping_ms / 2.0,
            jitter_ms: 3.0,
            loss: 0.5,
            hiccup_ms: 30.0,
            hiccup_every_ms: 20_000.0,
        }
    }

    /// Fica na frente do host. Devolve a porta que o convidado deve usar, neste computador.
    pub fn stand_before(self, host: SocketAddr, seed: u64) -> std::io::Result<u16> {
        type Late = Arc<Mutex<BinaryHeap<Reverse<(Instant, u64, bool, Vec<u8>)>>>>;
        let inside = UdpSocket::bind("127.0.0.1:0")?;
        let outside = UdpSocket::bind("127.0.0.1:0")?;
        outside.connect(host)?;
        let port = inside.local_addr()?.port();
        let (late, guest) = (Late::default(), Arc::new(Mutex::new(None)));
        for to_host in [true, false] {
            let from = if to_host { &inside } else { &outside }.try_clone()?;
            let (late, guest) = (late.clone(), guest.clone());
            std::thread::spawn(move || {
                let mut dice = Dice(seed * 2 + u64::from(to_host) + 0x9E37_79B9);
                let mut buffer = [0u8; 2_048];
                let mut last = Instant::now();
                for n in 0u64.. {
                    let Ok((len, who)) = from.recv_from(&mut buffer) else {
                        continue;
                    };
                    if to_host {
                        *guest.lock().unwrap_or_else(PoisonError::into_inner) = Some(who);
                    }
                    let now = Instant::now();
                    let Some(wait) = self.wait(&mut dice, now.saturating_duration_since(last))
                    else {
                        continue;
                    };
                    let due = last.max(now + wait);
                    last = due;
                    let mut late = late.lock().unwrap_or_else(PoisonError::into_inner);
                    late.push(Reverse((due, n, to_host, buffer[..len].to_vec())));
                }
            });
        }
        std::thread::spawn(move || {
            loop {
                let ready = {
                    let mut late = late.lock().unwrap_or_else(PoisonError::into_inner);
                    let due = late.peek().is_some_and(|l| l.0.0 <= Instant::now());
                    due.then(|| late.pop()).flatten()
                };
                let guest = *guest.lock().unwrap_or_else(PoisonError::into_inner);
                match (ready, guest) {
                    (Some(Reverse((_, _, true, raw))), _) => drop(outside.send(&raw)),
                    (Some(Reverse((_, _, false, raw))), Some(to)) => {
                        drop(inside.send_to(&raw, to));
                    }
                    _ => std::thread::sleep(Duration::from_micros(300)),
                }
            }
        });
        Ok(port)
    }

    /// Quanto este pacote espera; `None` = perdido. `quiet` = desde o último.
    fn wait(&self, dice: &mut Dice, quiet: Duration) -> Option<Duration> {
        if dice.roll() * 100.0 < self.loss {
            return None;
        }
        let mut wait = self.delay_ms + (dice.roll() * 2.0 - 1.0) * self.jitter_ms;
        // Cerca de um pacote a cada 15 ms numa sala com poses; com menos do que isso, o tempo parado conta.
        let step = (quiet.as_secs_f64() * 1_000.0).clamp(15.0, 100.0);
        if self.hiccup_every_ms > 0.0 && dice.roll() * self.hiccup_every_ms < step {
            wait += self.hiccup_ms;
        }
        Some(Duration::from_secs_f64(wait.max(0.0) / 1_000.0))
    }
}

/// Sempre a mesma sequência para a mesma semente: o teste se repete igual.
struct Dice(u64);

impl Dice {
    fn roll(&mut self) -> f64 {
        self.0 ^= self.0 << 13;
        self.0 ^= self.0 >> 7;
        self.0 ^= self.0 << 17;
        (self.0 >> 11) as f64 / (1u64 << 53) as f64
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn it_wavers_around_the_ping_and_loses_a_little() {
        let (net, mut dice) = (Rough::wired(75.0), Dice(7));
        let all: Vec<_> = (0..20_000)
            .map(|_| net.wait(&mut dice, Duration::from_millis(15)))
            .collect();
        let lost = all.iter().filter(|w| w.is_none()).count();
        assert!((60..150).contains(&lost), "{lost}");
        let mut ms: Vec<f64> = (all.iter().flatten())
            .map(|w| w.as_secs_f64() * 1_000.0)
            .collect();
        ms.sort_by(f64::total_cmp);
        assert!((ms[ms.len() / 2] - 37.5).abs() < 1.0);
        assert!(ms[0] >= 34.5 && ms[0] < 35.0);
        assert!(ms[ms.len() - 1] > 64.0, "um engasgo");
    }

    #[test]
    fn what_crosses_arrives_late_and_in_order() {
        let host = UdpSocket::bind("127.0.0.1:0").unwrap();
        let still = Rough {
            loss: 0.0,
            hiccup_every_ms: 0.0,
            ..Rough::wired(40.0)
        };
        let port = still.stand_before(host.local_addr().unwrap(), 1).unwrap();
        let guest = UdpSocket::bind("127.0.0.1:0").unwrap();
        for s in [&host, &guest] {
            s.set_read_timeout(Some(Duration::from_secs(5))).unwrap();
        }
        let began = Instant::now();
        for n in 0..20u8 {
            guest.send_to(&[n], ("127.0.0.1", port)).unwrap();
        }
        let mut buffer = [0u8; 8];
        for n in 0..20u8 {
            let (_, who) = host.recv_from(&mut buffer).unwrap();
            assert_eq!(buffer[0], n);
            assert_ne!(who, guest.local_addr().unwrap());
            if n == 0 {
                host.send_to(&[99], who).unwrap();
            }
        }
        assert!(began.elapsed() >= Duration::from_millis(14));
        guest.recv_from(&mut buffer).unwrap();
        assert_eq!(buffer[0], 99);
    }
}
