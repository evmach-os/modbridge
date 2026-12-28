//! O ritmo de envio. O controle comum da internet (Cubic) foi feito para baixar arquivos: a cada pacote perdido ele corta o
//! envio, e com 1% de perda, normal no Wi-Fi, as poses esperavam na fila. A sala manda pouco e sempre o mesmo tanto, então
//! aqui ele vale, mas nunca abaixo de um mínimo.

use std::any::Any;
use std::sync::Arc;
use std::time::Instant;

use quinn::congestion::{Controller, ControllerFactory, ControllerMetrics, CubicConfig};

/// Bytes a caminho sempre permitidos, por ligação. Uma sala de 8 manda uns 100 KB/s a cada um: cabe com 200 ms de ida e volta.
/// Continua sendo um teto: numa rede entupida, não se manda mais que isto por ida e volta.
const FLOOR: u64 = 24 * 1024;

#[derive(Default)]
pub struct Steady(Arc<CubicConfig>);

impl ControllerFactory for Steady {
    fn build(self: Arc<Self>, now: Instant, current_mtu: u16) -> Box<dyn Controller> {
        Box::new(Floored(self.0.clone().build(now, current_mtu)))
    }
}

struct Floored(Box<dyn Controller>);

impl Controller for Floored {
    fn on_sent(&mut self, now: Instant, bytes: u64, last_packet_number: u64) {
        self.0.on_sent(now, bytes, last_packet_number);
    }

    fn on_ack(
        &mut self,
        now: Instant,
        sent: Instant,
        bytes: u64,
        app_limited: bool,
        rtt: &quinn_proto::RttEstimator,
    ) {
        self.0.on_ack(now, sent, bytes, app_limited, rtt);
    }

    fn on_end_acks(
        &mut self,
        now: Instant,
        in_flight: u64,
        app_limited: bool,
        largest_packet_num_acked: Option<u64>,
    ) {
        self.0
            .on_end_acks(now, in_flight, app_limited, largest_packet_num_acked);
    }

    fn on_congestion_event(
        &mut self,
        now: Instant,
        sent: Instant,
        is_persistent_congestion: bool,
        lost_bytes: u64,
    ) {
        self.0
            .on_congestion_event(now, sent, is_persistent_congestion, lost_bytes);
    }

    fn on_mtu_update(&mut self, new_mtu: u16) {
        self.0.on_mtu_update(new_mtu);
    }

    fn window(&self) -> u64 {
        self.0.window().max(FLOOR)
    }

    fn metrics(&self) -> ControllerMetrics {
        let mut m = self.0.metrics();
        m.congestion_window = self.window();
        m
    }

    fn clone_box(&self) -> Box<dyn Controller> {
        Box::new(Self(self.0.clone_box()))
    }

    fn initial_window(&self) -> u64 {
        self.0.initial_window().max(FLOOR)
    }

    fn into_any(self: Box<Self>) -> Box<dyn Any> {
        self
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn losses_never_stop_the_poses() {
        let start = Instant::now();
        let mut c = Arc::new(Steady::default()).build(start, 1_200);
        for n in 1..200 {
            let now = start + std::time::Duration::from_millis(n * 100);
            c.on_congestion_event(now, now, n % 10 == 0, 1_200);
        }
        assert_eq!(c.window(), FLOOR);
        assert_eq!(c.clone_box().window(), FLOOR);
    }
}
