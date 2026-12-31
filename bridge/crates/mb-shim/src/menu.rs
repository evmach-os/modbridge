//! A sala no menu do ModBridge dentro do jogo (`CoopRequest.menu` e o evento `coop.menu`, CONTRACTS §26.14).
//!
//! Quem desenha o menu se oferece com [`serve`] antes de o jogo se ligar. Como no [`crate::invite`], tudo é respondido aqui, sem esperar o
//! quadro do jogo: vale no menu, carregando e sem sala.

use std::collections::HashMap;
use std::sync::{Arc, Mutex, OnceLock, PoisonError, Weak};

use crate::link::{Shared, plain_result, string_value};
use crate::v1::{Capability, CommandResult, CoopMenu, Event, ResultCode};

/// Também o nome do evento.
pub const CAPABILITY: &str = "coop.menu";

/// Recebe a sala a cada mudança, e nada quando o ModBridge sai. Não pode demorar: é a linha de execução da rede.
pub type Handler = fn(Option<&CoopMenu>);

static HANDLER: OnceLock<Handler> = OnceLock::new();
static LINK: Mutex<Weak<Shared>> = Mutex::new(Weak::new());

/// Só o primeiro vale.
pub fn serve(handler: Handler) {
    let _ = HANDLER.set(handler);
}

/// Pede algo da sala: `open`, `invite`, `copy`, `accept`, `refuse` ou `leave`. `false` = ninguém ouviria: o ModBridge não está ligado.
pub fn ask(action: &str, peer: Option<&str>) -> bool {
    let link = LINK.lock().unwrap_or_else(PoisonError::into_inner);
    let Some(link) = link.upgrade().filter(|l| l.connected()) else {
        return false;
    };
    let mut data = HashMap::from([("action".to_string(), string_value(action))]);
    data.extend(peer.map(|p| ("peer".to_string(), string_value(p))));
    link.emit(Event {
        r#type: CAPABILITY.into(),
        data,
        ..Event::default()
    });
    true
}

pub(crate) fn attach(link: &Arc<Shared>) {
    *LINK.lock().unwrap_or_else(PoisonError::into_inner) = Arc::downgrade(link);
}

pub(crate) fn announce(mut capabilities: Vec<Capability>) -> Vec<Capability> {
    if HANDLER.get().is_some() && capabilities.iter().all(|c| c.name != CAPABILITY) {
        capabilities.push(Capability {
            name: CAPABILITY.into(),
            version: 1,
            ..Capability::default()
        });
    }
    capabilities
}

pub(crate) fn answer(request_id: u64, room: &CoopMenu) -> CommandResult {
    match HANDLER.get() {
        Some(handler) => {
            handler(Some(room));
            plain_result(request_id, ResultCode::Ok, "")
        }
        None => {
            let why = "este jogo não tem o menu do ModBridge";
            plain_result(request_id, ResultCode::Unsupported, why)
        }
    }
}

/// A ligação caiu: o que se sabia da sala não vale mais.
pub(crate) fn lost() {
    if let Some(handler) = HANDLER.get() {
        handler(None);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    static SEEN: Mutex<Vec<Option<bool>>> = Mutex::new(Vec::new());

    // Um teste só: quem atende vale para o processo inteiro.
    #[test]
    fn whoever_serves_is_announced_and_told() {
        assert!(announce(Vec::new()).is_empty());
        let room = CoopMenu {
            open: true,
            ..CoopMenu::default()
        };
        assert_eq!(answer(7, &room).code, ResultCode::Unsupported as i32);
        serve(|room| SEEN.lock().unwrap().push(room.map(|r| r.open)));
        let told = announce(announce(Vec::new()));
        assert_eq!(told.len(), 1);
        assert_eq!(told[0].name, CAPABILITY);
        assert_eq!(answer(7, &room).code, ResultCode::Ok as i32);
        lost();
        assert_eq!(*SEEN.lock().unwrap(), [Some(true), None]);
        // Sem ligação, o pedido não fica guardado para depois.
        assert!(!ask("leave", None));
    }
}
