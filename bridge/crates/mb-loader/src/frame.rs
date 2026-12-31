//! Fazer coisas dentro de um quadro do jogo, na linha de execução dele: chamar uma função do jogo de outra linha o derrubaria. Aqui fica a
//! fila; o gancho é de cada jogo, que chama [`turn`] uma vez por quadro.

use std::sync::atomic::{AtomicU8, Ordering::*};
use std::sync::{Arc, Mutex, MutexGuard, OnceLock, PoisonError, mpsc};
use std::time::Duration;

/// O jogo parado (carregando, fechando) não roda o quadro.
const PATIENCE: Duration = Duration::from_millis(500);
/// Quem começou termina: só um travamento do jogo passa disto.
const RUNNING: Duration = Duration::from_secs(5);

type Job = Box<dyn FnOnce() + Send>;

const WAITING: u8 = 0;
const STARTED: u8 = 1;
const GIVEN_UP: u8 = 2;

static JOBS: Mutex<Vec<Job>> = Mutex::new(Vec::new());
/// O que roda em todo quadro.
static EACH: OnceLock<fn()> = OnceLock::new();

fn jobs() -> MutexGuard<'static, Vec<Job>> {
    JOBS.lock().unwrap_or_else(PoisonError::into_inner)
}

/// Um pânico não pode atravessar o jogo.
fn safely(work: impl FnOnce()) -> bool {
    std::panic::catch_unwind(std::panic::AssertUnwindSafe(work)).is_ok()
}

/// Um quadro do jogo: faz o que está na fila, e o que roda em todos. Devolve quantos falharam, para o jogo pôr no log dele.
pub fn turn() -> usize {
    let all = std::mem::take(&mut *jobs());
    let mut failed = all
        .into_iter()
        .filter_map(|job| (!safely(job)).then_some(()))
        .count();
    if let Some(work) = EACH.get() {
        failed += usize::from(!safely(work));
    }
    failed
}

/// Roda `work` em todos os quadros daqui em diante. Só há um: o primeiro.
pub fn each(work: fn()) {
    let _ = EACH.set(work);
}

/// Roda `work` no próximo quadro e espera. `None` = o jogo está parado, e `work` não rodou nem vai rodar.
pub fn soon<T: Send + 'static>(work: impl FnOnce() -> T + Send + 'static) -> Option<T> {
    let state = Arc::new(AtomicU8::new(WAITING));
    let (tell, told) = mpsc::channel();
    let mine = state.clone();
    jobs().push(Box::new(move || {
        let free = mine.compare_exchange(WAITING, STARTED, AcqRel, Acquire);
        if free.is_ok() {
            let _ = tell.send(work());
        }
    }));
    if let Ok(done) = told.recv_timeout(PATIENCE) {
        return Some(done);
    }
    let late = state.compare_exchange(WAITING, GIVEN_UP, AcqRel, Acquire);
    late.err().and_then(|_| told.recv_timeout(RUNNING).ok())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn work_runs_in_the_frame_or_never() {
        // Um jogo parado: ninguém roda a fila, e o que venceu não roda depois.
        let ran = Arc::new(AtomicU8::new(0));
        let mark = ran.clone();
        assert_eq!(soon(move || mark.store(1, Release)), None);
        turn();
        assert_eq!(ran.load(Acquire), 0);
        let game = std::thread::spawn(|| {
            for _ in 0..200 {
                turn();
                std::thread::sleep(Duration::from_millis(5));
            }
        });
        assert_eq!(soon(|| 7), Some(7));
        // Um erro nosso não derruba o quadro.
        assert_eq!(soon(|| -> i32 { panic!("teste") }), None);
        assert_eq!(soon(|| 8), Some(8));
        game.join().unwrap();
    }
}
