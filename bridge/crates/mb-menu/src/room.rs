//! A sala do co-op, como o ModBridge a conta ao jogo, e o que a pessoa pede dela pelo menu. O convite em si nunca chega aqui: quem o copia ou
//! manda é o ModBridge.

use std::sync::{Mutex, PoisonError};

#[derive(Debug, Clone, PartialEq, Default)]
pub struct Person {
    pub name: String,
    /// Em milésimos de segundo. `None` = ainda sem medida.
    pub ping: Option<u32>,
    /// A parte dos pacotes que se perde, de 0 a 1.
    pub loss: Option<f64>,
    /// Quem está neste computador.
    pub me: bool,
}

/// Quem pediu para entrar e espera a resposta.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Asks {
    pub peer: String,
    pub name: String,
}

#[derive(Debug, Clone, PartialEq, Default)]
pub struct Room {
    pub open: bool,
    pub people: Vec<Person>,
    pub asks: Vec<Asks>,
    pub can_open: bool,
    /// Há como convidar pela loja do jogo.
    pub can_invite: bool,
    pub can_copy: bool,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Wish {
    Open,
    Invite,
    Copy,
    Accept(String),
    Refuse(String),
    Leave,
}

impl Wish {
    /// O nome no evento `coop.menu`, e de quem se fala.
    pub fn words(&self) -> (&'static str, Option<&str>) {
        match self {
            Self::Open => ("open", None),
            Self::Invite => ("invite", None),
            Self::Copy => ("copy", None),
            Self::Accept(peer) => ("accept", Some(peer)),
            Self::Refuse(peer) => ("refuse", Some(peer)),
            Self::Leave => ("leave", None),
        }
    }
}

type Send = Box<dyn Fn(&Wish) -> bool + std::marker::Send>;
static OUT: Mutex<Option<Send>> = Mutex::new(None);

/// Por onde os pedidos saem. `false` = não saiu: o ModBridge não está ligado.
pub fn connect(send: impl Fn(&Wish) -> bool + std::marker::Send + 'static) {
    *OUT.lock().unwrap_or_else(PoisonError::into_inner) = Some(Box::new(send));
}

pub(crate) fn ask(wish: &Wish) -> bool {
    let out = OUT.lock().unwrap_or_else(PoisonError::into_inner);
    out.as_ref().is_some_and(|send| send(wish))
}
