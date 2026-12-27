//! Uma thread que segue "suspenso ou não", para quem não pode esperar nem repetir o pedido.

use std::io;
use std::sync::mpsc::{self, Receiver, RecvTimeoutError, Sender};
use std::time::{Duration, Instant};

use std::mem::discriminant;

use crate::{Report, State, restore, status, suspend};

/// De quanto em quanto tempo procurar bibliotecas que faltavam e reler o estado.
const CHECK: Duration = Duration::from_secs(1);
/// Depois disto sem confirmação, avisa uma vez.
const PATIENCE: Duration = Duration::from_secs(3);

/// Soltar devolve a escolha do jogo e encerra a thread.
#[derive(Debug, Clone)]
pub struct Follower(Sender<bool>);

impl Follower {
    /// Cria a thread, sem enganchar nada. `log` recebe uma linha a cada mudança.
    pub fn start(log: impl Fn(&str) + Send + 'static) -> io::Result<Self> {
        let (sender, receiver) = mpsc::channel();
        std::thread::Builder::new()
            .name("mb-framegen".into())
            .spawn(move || follow(&receiver, &log))?;
        Ok(Self(sender))
    }

    /// Volta na hora. Repetir o mesmo valor não faz nada.
    pub fn set(&self, suspended: bool) {
        let _ = self.0.send(suspended);
    }
}

fn follow(receiver: &Receiver<bool>, log: &impl Fn(&str)) {
    let mut wanted = false;
    let mut told: Option<Report> = None;
    let mut since = Instant::now();
    let mut warned = false;
    loop {
        // Sem nada pedido até hoje não há o que acompanhar: dorme até o primeiro pedido.
        let next = match told {
            None => receiver.recv().map_err(|_| RecvTimeoutError::Disconnected),
            Some(_) => receiver.recv_timeout(CHECK),
        };
        match next {
            Ok(value) if value != wanted => {
                wanted = value;
                since = Instant::now();
                warned = false;
            }
            Ok(_) => continue,
            Err(RecvTimeoutError::Timeout) => {}
            Err(RecvTimeoutError::Disconnected) => {
                restore();
                return;
            }
        }
        let now = match wanted {
            true => suspend(),
            false if status().suspended => restore(),
            false => status(),
        };
        if told.as_ref().is_none_or(|t| !same(t, &now)) {
            log(&format!(
                "geração de quadros {}: {now}",
                if wanted {
                    "suspensa"
                } else {
                    "devolvida ao jogo"
                }
            ));
        }
        if wanted && !warned && since.elapsed() >= PATIENCE && now.in_doubt() {
            warned = true;
            log(
                "aviso: não confirmei a geração de quadros desligada; se a imagem no headset falhar, desligue-a no menu do jogo",
            );
        }
        told = Some(now);
    }
}

/// A escolha do jogo muda a cada menu que ele abre: sozinha, não vale uma linha no log.
fn same(a: &Report, b: &Report) -> bool {
    a.suspended == b.suspended
        && a.libraries
            .iter()
            .zip(&b.libraries)
            .all(|((_, a), (_, b))| match (a, b) {
                (State::Unavailable(a), State::Unavailable(b)) => a == b,
                _ => discriminant(a) == discriminant(b),
            })
}
