//! Protocolo 1.13: o último quadro de VR de cada sessão (CONTRACTS §27).

use std::time::{Duration, Instant};

use mb_proto::v1::{VrFrame, VrStatus};
use tokio::sync::watch;

use super::{Core, SessionData};
use crate::capability::{self, Requirement, names};
use crate::error::CoreError;
use crate::link::LinkId;

/// Sem quadro há mais que isto, o VR ligado deixa de valer: o jogo parou.
const MAX_AGE: Duration = Duration::from_secs(1);

/// O último quadro e quem o mandou.
#[derive(Debug, Clone)]
pub struct VrSeen {
    pub frame: VrFrame,
    at: Instant,
    link: LinkId,
}

/// Quem acompanha recebe sempre o mais novo; os que passaram não importam.
pub type VrReceiver = watch::Receiver<Option<VrSeen>>;

/// O quadro guardado na sessão. Some com ela, e quem acompanha fica sabendo.
pub(super) struct VrFeed(watch::Sender<Option<VrSeen>>);

impl VrFeed {
    pub fn new() -> Self {
        VrFeed(watch::Sender::new(None))
    }

    pub fn remove_link(&self, link: LinkId) {
        self.0.send_if_modified(|seen| {
            let gone = seen.as_ref().is_some_and(|s| s.link == link);
            if gone {
                *seen = None;
            }
            gone
        });
    }

    /// O estado de agora, com o motivo quando não está ativo.
    fn status(&self) -> VrStatus {
        let seen = self.0.borrow();
        let Some(seen) = seen.as_ref() else {
            return VrStatus {
                failure: "o jogo ainda não informou o estado do VR".into(),
                ..Default::default()
            };
        };
        let mut status = seen.frame.status.clone().unwrap_or_default();
        if status.active && seen.at.elapsed() > MAX_AGE {
            status.active = false;
            status.failure = "o jogo parou de mandar os quadros do VR".into();
        }
        status
    }
}

/// Exigência de ler o quadro.
const FRAME: Requirement = Requirement::AnyOf(&[names::VR_POSE, names::VR_INPUT]);

impl Core {
    /// Quadro de VR vindo do jogo.
    pub fn on_vr_frame(&self, link: LinkId, frame: VrFrame) {
        let reg = self.registry.read();
        if let Some(session) = reg.session_of_link(link) {
            session.vr.0.send_replace(Some(VrSeen {
                frame,
                at: Instant::now(),
                link,
            }));
        }
    }

    /// Estado do VR. Desligado não é erro: vem com o motivo.
    pub fn vr_status(&self, session: &str) -> Result<VrStatus, CoreError> {
        let reg = self.registry.read();
        let s = require(reg.resolve(session)?, Requirement::One(names::VR_STATUS))?;
        Ok(s.vr.status())
    }

    /// O último quadro. VR desligado: `Unavailable` com o motivo.
    pub fn vr_frame(&self, session: &str) -> Result<VrFrame, CoreError> {
        let reg = self.registry.read();
        let s = require(reg.resolve(session)?, FRAME)?;
        active(s)?;
        let frame = s.vr.0.borrow().as_ref().map(|seen| seen.frame.clone());
        frame.ok_or_else(|| CoreError::Unavailable(format!("{}: sem quadro de VR", s.id)))
    }

    /// Acompanha os quadros, inclusive os de VR desligado. Termina quando a sessão fecha.
    pub fn watch_vr(&self, session: &str) -> Result<VrReceiver, CoreError> {
        let reg = self.registry.read();
        Ok(require(reg.resolve(session)?, FRAME)?.vr.0.subscribe())
    }

    /// Confere a vibração antes de mandar ao jogo.
    pub fn check_vr_haptics(&self, session: &str) -> Result<(), CoreError> {
        let reg = self.registry.read();
        active(require(
            reg.resolve(session)?,
            Requirement::One(names::VR_HAPTICS),
        )?)
    }
}

pub(super) fn require(s: &SessionData, what: Requirement) -> Result<&SessionData, CoreError> {
    if what.is_satisfied_by(|name| capability::has(&s.capabilities, name)) {
        return Ok(s);
    }
    Err(CoreError::Unsupported(format!(
        "{}: a sessão não declarou a capacidade {}",
        s.id,
        what.describe()
    )))
}

fn active(s: &SessionData) -> Result<(), CoreError> {
    let status = s.vr.status();
    if status.active {
        return Ok(());
    }
    let why = if status.failure.is_empty() {
        "desligado"
    } else {
        status.failure.as_str()
    };
    Err(CoreError::Unavailable(format!(
        "{}: o VR não está ativo: {why}",
        s.id
    )))
}
