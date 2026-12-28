//! # mb-framegen
//!
//! Desliga a geração de quadros de um jogo enquanto alguém precisa (o VR) e depois devolve a escolha dele, sem mexer
//! em menus nem em arquivos de configuração. **Não conhece nenhum jogo.**
//!
//! As bibliotecas são as públicas: DLSS (Streamline 2), FSR (FidelityFX API) e XeSS. O jogo diz a elas, numa chamada,
//! se quer quadros gerados. Um gancho nessa chamada troca só esse campo, numa cópia, enquanto [`suspend`] vale.
//!
//! - Nada é enganchado antes do primeiro [`suspend`]. Depois os ganchos ficam, e fora da suspensão só repassam.
//! - Só agimos dentro de chamadas do próprio jogo: na thread e no momento que ele já usa.
//! - Biblioteca ausente ou estrutura desconhecida: não mexe, e o [`Report`] diz por quê.
//!
//! À parte, [`per_eye`] dá um DLSS a cada olho quando o jogo faz um só para os dois, [`scale`] faz cada modo do DLSS ter o tamanho dele, e [`watch_cameras`] diz com que câmera cada imagem foi feita, para o VR pôr a imagem no lugar certo.
//!
//! A DLL que contém este crate não pode ser descarregada depois do primeiro [`suspend`].

#![cfg(all(windows, target_arch = "x86_64"))]

mod camera;
mod dlss;
mod follower;
mod fsr;
#[cfg(all(test, windows, target_arch = "x86_64"))]
#[path = "../../mb-vr/examples/vr-teste/gpu.rs"]
#[allow(dead_code)]
mod gpu_de_teste;
mod library;
pub mod per_eye;
pub mod reflex;
pub mod scale;
mod seen;
mod sl;
mod xess;

use std::fmt;
use std::sync::atomic::{AtomicU32, Ordering::*};
use std::sync::{Mutex, MutexGuard, PoisonError};

pub use camera::{
    FrameCamera, camera_of, number_of, presenting_camera, presenting_frame, stop_watching_cameras,
    watch_cameras,
};
#[cfg(debug_assertions)]
pub use dlss::probe;
pub use follower::Follower;
use library::Missing;
use mb_loader::hooks::InlineHook;
use seen::Seen;

/// Cresce a cada mudança; ímpar = suspenso. Os desvios comparam com o que aplicaram por último.
static EPOCH: AtomicU32 = AtomicU32::new(0);

fn is_forced(epoch: u32) -> bool {
    epoch & 1 == 1
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Library {
    Dlss,
    Fsr,
    Xess,
}

impl fmt::Display for Library {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(match self {
            Library::Dlss => "DLSS",
            Library::Fsr => "FSR",
            Library::Xess => "XeSS",
        })
    }
}

/// Situação de uma biblioteca.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum State {
    /// Nunca houve um [`suspend`].
    Untouched,
    /// O jogo não carregou a biblioteca.
    Absent,
    /// Está no jogo, mas ele não a carregou: é o normal com a opção desligada no menu.
    Idle,
    /// Não conseguimos agir. O motivo é para o log.
    Unavailable(String),
    /// Pronto, mas o jogo ainda não usou a biblioteca desde o último pedido. É o normal nas que ele não está usando.
    Waiting,
    /// Desligada por nós. `game_wants` é a escolha atual do jogo, que volta no [`restore`].
    Off { game_wants: bool },
    /// Como o jogo pediu.
    Game { on: bool },
}

impl fmt::Display for State {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            State::Untouched => write!(f, "sem mudança"),
            State::Absent => write!(f, "não está no jogo"),
            State::Idle => write!(f, "não carregada pelo jogo"),
            State::Unavailable(reason) => write!(f, "não consegui mudar: {reason}"),
            State::Waiting => write!(f, "sem uso pelo jogo até agora"),
            State::Off { game_wants: true } => write!(f, "desligada (volta ao sair)"),
            State::Off { game_wants: false } => {
                write!(f, "desligada, e o jogo também não a quer agora")
            }
            State::Game { on: true } => write!(f, "ligada pelo jogo"),
            State::Game { on: false } => write!(f, "desligada pelo jogo"),
        }
    }
}

/// O que se sabe de cada biblioteca.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Report {
    pub suspended: bool,
    pub libraries: [(Library, State); 3],
}

impl Report {
    pub fn get(&self, library: Library) -> &State {
        &self.libraries[library as usize].1
    }

    /// Alguma biblioteca em uso já obedeceu ao último pedido.
    pub fn confirmed(&self) -> bool {
        self.libraries
            .iter()
            .any(|(_, s)| matches!(s, State::Off { .. } | State::Game { .. }))
    }

    /// Pode haver geração de quadros ligada sem que tenhamos conseguido desligar.
    pub fn in_doubt(&self) -> bool {
        !self.confirmed()
            && self.libraries.iter().any(|(library, s)| match s {
                State::Unavailable(_) => true,
                // O jogo só carrega a do DLSS quando ela está ligada; as outras ficam sempre carregadas.
                State::Waiting => *library == Library::Dlss,
                _ => false,
            })
    }
}

impl fmt::Display for Report {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        for (i, (library, state)) in self.libraries.iter().enumerate() {
            write!(f, "{}{library}: {state}", if i > 0 { "; " } else { "" })?;
        }
        Ok(())
    }
}

struct Entry {
    library: Library,
    install: fn() -> Result<Vec<InlineHook>, Missing>,
    seen: &'static Seen,
    /// `None` = nunca tentamos. Os ganchos nunca são soltos: soltar removeria.
    installed: Option<Result<Vec<InlineHook>, Missing>>,
}

static ENTRIES: Mutex<[Entry; 3]> = Mutex::new([
    Entry {
        library: Library::Dlss,
        install: dlss::install,
        seen: &dlss::SEEN,
        installed: None,
    },
    Entry {
        library: Library::Fsr,
        install: fsr::install,
        seen: &fsr::SEEN,
        installed: None,
    },
    Entry {
        library: Library::Xess,
        install: xess::install,
        seen: &xess::SEEN,
        installed: None,
    },
]);

/// Desliga a geração de quadros até o [`restore`]. Vale a partir do próximo quadro do jogo: acompanhe com [`status`].
///
/// Repetir é inofensivo e procura de novo as bibliotecas que faltavam. Chame de uma thread própria: a primeira vez
/// instala os ganchos e pode levar alguns décimos de segundo. Não chame de dentro de um `DllMain`.
pub fn suspend() -> Report {
    EPOCH.fetch_or(1, AcqRel);
    let mut entries = entries();
    for e in entries.iter_mut() {
        // Um gancho recusado não melhora tentando de novo.
        if !matches!(e.installed, Some(Ok(_) | Err(Missing::Refused(_)))) {
            e.installed = Some((e.install)());
        }
    }
    report(&entries)
}

/// Devolve a escolha **atual** do jogo, que pode ter mudado durante a suspensão. Vale a partir do próximo quadro.
/// Sem suspensão, não faz nada.
pub fn restore() -> Report {
    let _ = EPOCH.try_update(AcqRel, Acquire, |e| is_forced(e).then(|| e.wrapping_add(1)));
    status()
}

/// O jogo quer quadros gerados agora? Vale durante a suspensão também. Só atômicos: serve em qualquer thread, a cada quadro.
pub fn game_wants() -> bool {
    let epoch = EPOCH.load(Acquire);
    [&dlss::SEEN, &fsr::SEEN, &xess::SEEN].iter().any(|seen| {
        matches!(
            seen.state(epoch),
            State::Off { game_wants: true } | State::Game { on: true }
        )
    })
}

/// Só lê; não procura nem engancha nada.
pub fn status() -> Report {
    report(&entries())
}

fn entries() -> MutexGuard<'static, [Entry; 3]> {
    ENTRIES.lock().unwrap_or_else(PoisonError::into_inner)
}

fn report(entries: &[Entry; 3]) -> Report {
    let epoch = EPOCH.load(Acquire);
    let state = |e: &Entry| match &e.installed {
        None => State::Untouched,
        Some(Err(Missing::Absent)) => State::Absent,
        Some(Err(Missing::Idle)) => State::Idle,
        Some(Err(Missing::Reason(reason) | Missing::Refused(reason))) => {
            State::Unavailable(reason.clone())
        }
        Some(Ok(_)) => e.seen.state(epoch),
    };
    Report {
        suspended: is_forced(epoch),
        libraries: entries.each_ref().map(|e| (e.library, state(e))),
    }
}
