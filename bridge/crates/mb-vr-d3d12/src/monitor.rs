//! O jogo no monitor, sem headset: a baixa latência e os quadros gerados do ModBridge também servem aí.
//!
//! Só acompanha a imagem do jogo, com os mesmos ganchos do VR. Nunca os dois ao mesmo tempo: quem manda é o `control`.

use std::sync::Arc;
use std::sync::atomic::{AtomicBool, Ordering::*};
use std::thread::JoinHandle;
use std::time::{Duration, Instant};

use crate::capture::Capture;
use crate::config::MonitorFrames;
use crate::session::QueueWatch;
use crate::{Log, flat, hooks};

const POLL: Duration = Duration::from_millis(20);
/// De quanto em quanto tempo ver se o jogo entregou uma imagem, quando geramos quadros.
const TICK: Duration = Duration::from_micros(500);
/// Uma falha dos quadros gerados não pode virar uma por quadro.
const CALM_DOWN: Duration = Duration::from_secs(3);
const MAX_FAILURES: u32 = 3;
/// Com a fila do jogo já conhecida só resta ver se ele trocou de device.
const CALM: Duration = Duration::from_millis(250);

pub struct Monitor {
    stop: Arc<AtomicBool>,
    capture: Arc<Capture>,
    thread: Option<JoinHandle<()>>,
}

impl Monitor {
    pub fn start(capture: Capture, frames: MonitorFrames, log: Log) -> Result<Self, String> {
        let capture = Arc::new(capture);
        let stop = Arc::new(AtomicBool::new(false));
        let (theirs, end) = (capture.clone(), stop.clone());
        let thread = std::thread::Builder::new()
            .name("modbridge-monitor".into())
            .spawn(move || {
                if let Err(e) = follow(&theirs, &end, frames, &log) {
                    log.line(format!("sem VR: não acompanho a imagem do jogo: {e}"));
                }
            })
            .map_err(|e| e.to_string())?;
        Ok(Self {
            stop,
            capture,
            thread: Some(thread),
        })
    }
}

impl Drop for Monitor {
    fn drop(&mut self) {
        self.stop.store(true, Release);
        self.capture.stop();
        if let Some(t) = self.thread.take() {
            t.thread().unpark();
            let _ = t.join();
        }
        hooks::remove();
    }
}

fn follow(
    capture: &Arc<Capture>,
    stop: &AtomicBool,
    frames: MonitorFrames,
    log: &Log,
) -> Result<(), String> {
    hooks::install(capture)?;
    let mut watch = QueueWatch::default();
    let mut shown = None;
    let mut failures = 0;
    while !stop.load(Acquire) {
        if let Some(reason) = capture.failure() {
            return Err(reason);
        }
        if capture.is_lost() {
            capture.rearm();
        }
        watch.update(capture)?;
        let known = capture.source().is_some();
        if known && frames != MonitorFrames::Game && failures < MAX_FAILURES {
            match flat::step(&mut shown, capture, frames) {
                Ok(next) => {
                    let rest = next.map_or(TICK, |at| at.saturating_duration_since(Instant::now()));
                    std::thread::sleep(rest.min(TICK));
                    continue;
                }
                Err(e) => {
                    // Sem a nossa saída, aparece a imagem do jogo.
                    failures += 1;
                    log.line(format!("sem VR: os quadros gerados pararam: {e}"));
                    flat::stop(&mut shown, capture);
                    capture.set_want(false);
                    std::thread::park_timeout(CALM_DOWN);
                }
            }
        }
        std::thread::park_timeout(if known { CALM } else { POLL });
    }
    flat::stop(&mut shown, capture);
    Ok(())
}
