//! Fazer coisas dentro de um quadro do jogo, na linha de execução dele: chamar uma função do jogo de outra linha o derrubaria. O gancho
//! fica em quem cria personagens a pedido, que o jogo atualiza a cada quadro com uma partida aberta, mesmo sem foco.

use std::sync::atomic::{AtomicU8, AtomicUsize, Ordering::*};
use std::sync::{Arc, Mutex, MutexGuard, OnceLock, PoisonError, mpsc};
use std::time::Duration;

use mb_loader::hooks::VtableHook;
use mb_loader::memory::{Memory, ProcessMemory};

/// A função de cada quadro, na tabela da classe.
const UPDATE: usize = 2;
/// O jogo parado (carregando, fechando) não roda o quadro.
const PATIENCE: Duration = Duration::from_millis(500);
/// Quem começou termina: só um travamento do jogo passa disto.
const RUNNING: Duration = Duration::from_secs(5);

type Update = unsafe extern "system" fn(usize, usize);
type Job = Box<dyn FnOnce() + Send>;

const WAITING: u8 = 0;
const STARTED: u8 = 1;
const GIVEN_UP: u8 = 2;

static ORIGINAL: AtomicUsize = AtomicUsize::new(0);
static JOBS: Mutex<Vec<Job>> = Mutex::new(Vec::new());
/// O que roda em todo quadro.
static EACH: OnceLock<fn()> = OnceLock::new();

fn jobs() -> MutexGuard<'static, Vec<Job>> {
    JOBS.lock().unwrap_or_else(PoisonError::into_inner)
}

/// Faz o que está na fila. Um pânico não pode atravessar o jogo.
fn drain() {
    let all = std::mem::take(&mut *jobs());
    for job in all {
        if std::panic::catch_unwind(std::panic::AssertUnwindSafe(job)).is_err() {
            tracing::error!("erro interno dentro de um quadro do jogo");
        }
    }
}

unsafe extern "system" fn update(creator: usize, about: usize) {
    // SAFETY: gravado antes de o gancho existir; os argumentos são os do jogo.
    unsafe { std::mem::transmute::<usize, Update>(ORIGINAL.load(Acquire))(creator, about) };
    let _time = crate::spent::FRAME.start();
    drain();
    if let Some(work) = EACH.get()
        && std::panic::catch_unwind(work).is_err()
    {
        tracing::error!("erro interno dentro de um quadro do jogo");
    }
}

/// Roda `work` no próximo quadro e espera. `None` = o jogo está parado, e `work` não rodou nem vai rodar.
fn soon<T: Send + 'static>(work: impl FnOnce() -> T + Send + 'static) -> Option<T> {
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

/// `table` = a tabela de funções de quem cria personagens.
pub fn run<T: Send + 'static>(
    table: u64,
    work: impl FnOnce() -> T + Send + 'static,
) -> Result<T, String> {
    start(table)?;
    soon(work).ok_or_else(|| "o jogo está parado ou carregando".into())
}

/// Roda `work` em todos os quadros daqui em diante. Só há um.
pub fn each(table: u64, work: fn()) -> Result<(), String> {
    let _ = EACH.set(work);
    start(table)
}

/// Liga o gancho, uma vez.
fn start(table: u64) -> Result<(), String> {
    if ORIGINAL.load(Acquire) != 0 {
        return Ok(());
    }
    (ProcessMemory.ptr(table)).ok_or("não achei onde entrar no quadro do jogo")?;
    let mut object = std::ptr::with_exposed_provenance_mut::<usize>(table as usize);
    // SAFETY: a tabela é do executável do jogo, que nunca sai da memória, e o desvio tem a assinatura da função desta versão.
    unsafe {
        let mut hook = VtableHook::new((&raw mut object).cast(), UPDATE, update as Update as usize)
            .map_err(|e| e.to_string())?;
        ORIGINAL.store(hook.original(), Release);
        hook.install().map_err(|e| {
            ORIGINAL.store(0, Release);
            e.to_string()
        })?;
        std::mem::forget(hook);
    }
    Ok(())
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
        drain();
        assert_eq!(ran.load(Acquire), 0);
        let game = std::thread::spawn(|| {
            for _ in 0..200 {
                drain();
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
