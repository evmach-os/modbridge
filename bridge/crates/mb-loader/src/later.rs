//! Grava um arquivo inteiro sem parar o quadro: outra thread escreve. Um disco parado já segurou o jogo por 10 segundos no meio de uma escrita.
//!
//! O arquivo novo entra no lugar do velho de uma vez, e quem lê no meio vê o de antes. De vários pedidos para o mesmo arquivo, só o último
//! conta. O que ainda espera quando o jogo fecha é gravado antes de a DLL sair. Para juntar linhas a um registro, use
//! [`crate::filelog::append_later`].

use std::ffi::OsString;
use std::io;
use std::path::{Path, PathBuf};
use std::sync::{Arc, Condvar, Mutex, MutexGuard, Once, PoisonError};

/// Quem ouve o erro, na thread que grava.
type Told = Box<dyn FnOnce(io::Error) + Send>;

struct Asked {
    path: PathBuf,
    text: Arc<[u8]>,
    told: Option<Told>,
}

#[derive(Default)]
struct State {
    waiting: Vec<Asked>,
    /// O que a thread grava agora: se o jogo fechar no meio, é gravado de novo.
    now: Option<(PathBuf, Arc<[u8]>)>,
}

static STATE: Mutex<State> = Mutex::new(State {
    waiting: Vec::new(),
    now: None,
});
static CHANGED: Condvar = Condvar::new();

fn state() -> MutexGuard<'static, State> {
    STATE.lock().unwrap_or_else(PoisonError::into_inner)
}

/// Um pedido novo tira o que ainda esperava para o mesmo arquivo, e vai para o fim: quem pede dois arquivos os vê aparecer nessa ordem.
fn queue(waiting: &mut Vec<Asked>, new: Asked) {
    waiting.retain(|old| old.path != new.path);
    waiting.push(new);
}

/// Troca o arquivo por este texto, daqui a pouco. `told` só é chamado se não der.
pub fn write(
    path: PathBuf,
    text: impl Into<Vec<u8>>,
    told: impl FnOnce(io::Error) + Send + 'static,
) {
    start();
    let new = Asked {
        path,
        text: Arc::from(text.into()),
        told: Some(Box::new(told)),
    };
    queue(&mut state().waiting, new);
    CHANGED.notify_all();
}

/// Espera tudo o que foi pedido até aqui ir para o disco. Para os testes: dentro do quadro, seria parar o jogo.
pub fn wait() {
    let busy = |s: &mut State| s.now.is_some() || !s.waiting.is_empty();
    drop(CHANGED.wait_while(state(), busy));
}

fn start() {
    unsafe extern "C" {
        /// Numa DLL, roda quando ela sai do processo.
        fn atexit(then: extern "C" fn()) -> i32;
    }
    extern "C" fn leaving() {
        // As outras threads já acabaram, e uma delas pode ter ficado com a chave.
        let Ok(mut state) = STATE.try_lock() else {
            return;
        };
        let now = state.now.take();
        let rest = state.waiting.drain(..).map(|a| (a.path, a.text));
        for (path, text) in now.into_iter().chain(rest) {
            _ = replace(&path, &text);
        }
    }
    static ONCE: Once = Once::new();
    ONCE.call_once(|| {
        // SAFETY: função desta DLL, que vive até ela sair.
        unsafe { atexit(leaving) };
        let name = std::thread::Builder::new().name("modbridge disco".into());
        _ = name.spawn(|| {
            loop {
                let idle = |s: &mut State| s.waiting.is_empty();
                let mut ready =
                    (CHANGED.wait_while(state(), idle)).unwrap_or_else(PoisonError::into_inner);
                let Asked { path, text, told } = ready.waiting.remove(0);
                ready.now = Some((path.clone(), text.clone()));
                drop(ready);
                if let (Err(e), Some(told)) = (replace(&path, &text), told) {
                    told(e);
                }
                state().now = None;
                CHANGED.notify_all();
            }
        });
    });
}

fn replace(path: &Path, text: &[u8]) -> io::Result<()> {
    let mut new = OsString::from(path);
    new.push(".novo");
    std::fs::write(&new, text)?;
    // Quem lê o velho agora impede a troca, e não a escrita por cima.
    std::fs::rename(&new, path).or_else(|_| {
        std::fs::write(path, text)?;
        _ = std::fs::remove_file(&new);
        Ok(())
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_last_text_of_each_file_is_the_one_that_stays() {
        let dir = std::env::temp_dir().join(format!("mb-later-{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        for i in 0..200 {
            write(dir.join("a.txt"), format!("{i}"), |e| panic!("{e}"));
            write(dir.join("b.txt"), format!("b{i}"), |e| panic!("{e}"));
        }
        let (told, hears) = std::sync::mpsc::channel();
        let nowhere = dir.join("não existe").join("c.txt");
        write(nowhere, "c", move |e| _ = told.send(e.kind()));
        wait();
        let read = |name| std::fs::read_to_string(dir.join(name)).unwrap();
        assert_eq!(
            (read("a.txt"), read("b.txt")),
            ("199".into(), "b199".into())
        );
        assert_eq!(hears.recv(), Ok(io::ErrorKind::NotFound));
        assert_eq!(
            std::fs::read_dir(&dir).unwrap().count(),
            2,
            "sobra de arquivo"
        );
        std::fs::remove_dir_all(dir).unwrap();
    }

    #[test]
    fn with_the_disk_stuck_each_file_waits_once() {
        let mut waiting = Vec::new();
        for i in 0..5_000u32 {
            let path = PathBuf::from(["a", "b"][i as usize % 2]);
            let text = i.to_le_bytes().as_slice().into();
            queue(
                &mut waiting,
                Asked {
                    path,
                    text,
                    told: None,
                },
            );
        }
        let left =
            |waiting: &[Asked]| -> Vec<_> { waiting.iter().map(|a| a.text.to_vec()).collect() };
        assert_eq!(
            left(&waiting),
            [4_998u32, 4_999].map(|i| i.to_le_bytes().to_vec())
        );
        // O último pedido é o último a aparecer.
        let path = PathBuf::from("a");
        let text = [7].as_slice().into();
        queue(
            &mut waiting,
            Asked {
                path,
                text,
                told: None,
            },
        );
        assert_eq!(left(&waiting), [4_999u32.to_le_bytes().to_vec(), vec![7]]);
    }
}
