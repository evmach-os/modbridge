//! Tempo máximo de um trecho de script. Conta do momento em que o script volta a rodar até pausar ou terminar: esperar o
//! jogo não gasta. Só estoura quem gastou CPU, ou quem passou de dez vezes o limite sem receber CPU.

use std::sync::atomic::{AtomicBool, AtomicU64, Ordering::Relaxed};
use std::time::{Duration, Instant};

const WITHOUT_CPU: u64 = 10;

pub struct Clock {
    base: Instant,
    limit: AtomicU64,
    start: AtomicU64,
    outside: AtomicU64,
    cpu: AtomicU64,
    expired: AtomicBool,
}

impl Clock {
    pub fn new() -> Self {
        Self {
            base: Instant::now(),
            limit: AtomicU64::new(u64::MAX),
            start: AtomicU64::new(0),
            outside: AtomicU64::new(0),
            cpu: AtomicU64::new(0),
            expired: AtomicBool::new(false),
        }
    }

    fn now(&self) -> u64 {
        self.base.elapsed().as_nanos() as u64
    }

    /// Começa um trecho.
    pub fn begin(&self, limit: Duration) {
        self.limit.store(limit.as_nanos() as u64, Relaxed);
        self.outside.store(0, Relaxed);
        self.expired.store(false, Relaxed);
        self.cpu.store(thread_cpu(), Relaxed);
        self.start.store(self.now(), Relaxed);
    }

    /// Desconta o tempo gasto em quem carregou o motor.
    pub fn discount(&self, d: Duration) {
        self.outside.fetch_add(d.as_nanos() as u64, Relaxed);
    }

    /// Consultado pelo interpretador: o trecho passou do limite?
    pub fn check(&self) -> bool {
        if self.expired() {
            return true;
        }
        let limit = self.limit.load(Relaxed);
        let spent =
            (self.now() - self.start.load(Relaxed)).saturating_sub(self.outside.load(Relaxed));
        if spent < limit {
            return false;
        }
        let cpu = thread_cpu().saturating_sub(self.cpu.load(Relaxed));
        let over = cpu >= limit || spent >= limit.saturating_mul(WITHOUT_CPU);
        if over {
            self.expired.store(true, Relaxed);
        }
        over
    }

    pub fn expired(&self) -> bool {
        self.expired.load(Relaxed)
    }
}

/// CPU gasta por esta thread, em ns.
#[cfg(windows)]
fn thread_cpu() -> u64 {
    #[link(name = "kernel32")]
    unsafe extern "system" {
        fn GetCurrentThread() -> isize;
        fn GetThreadTimes(t: isize, a: *mut u64, b: *mut u64, k: *mut u64, u: *mut u64) -> i32;
    }
    let (mut a, mut b, mut k, mut u) = (0, 0, 0, 0);
    // SAFETY: quatro variáveis locais do tamanho de um FILETIME, e a thread é a atual.
    if unsafe { GetThreadTimes(GetCurrentThread(), &mut a, &mut b, &mut k, &mut u) } == 0 {
        return u64::MAX;
    }
    (k + u) * 100
}

#[cfg(not(windows))]
fn thread_cpu() -> u64 {
    0 // sem medida, só estoura em dez vezes o limite
}
