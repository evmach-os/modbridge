//! Convites da sala por uma loja de jogos (`CoopRequest.invite`, CONTRACTS §26.10).
//!
//! Quem sabe falar com a loja se oferece com [`serve`] antes de o jogo se ligar. Daí em diante a capacidade é anunciada e os pedidos são
//! respondidos aqui mesmo, sem passar pelo adaptador nem esperar o quadro do jogo: valem no menu e carregando.

use std::sync::OnceLock;

use crate::link::{plain_result, string_value};
use crate::v1::{
    Capability, CommandReply, CommandResult, CoopInvite, ResultCode, command_result::Payload,
};

pub const CAPABILITY: &str = "coop.invite";

/// Recebe o convite a mandar, ou vazio para buscar o que chegou. Não pode demorar: é a linha de execução da rede.
pub type Handler = fn(&str) -> Result<Option<String>, String>;

static HANDLER: OnceLock<Handler> = OnceLock::new();

/// Só o primeiro vale.
pub fn serve(handler: Handler) {
    let _ = HANDLER.set(handler);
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

pub(crate) fn answer(request_id: u64, ask: &CoopInvite) -> CommandResult {
    let Some(handler) = HANDLER.get() else {
        let why = "este jogo não convida pela loja";
        return plain_result(request_id, ResultCode::Unsupported, why);
    };
    match handler(&ask.send) {
        Ok(arrived) => CommandResult {
            payload: Some(Payload::Reply(CommandReply {
                data: (arrived.iter())
                    .map(|invite| ("invite".to_string(), string_value(invite)))
                    .collect(),
                ..CommandReply::default()
            })),
            ..plain_result(request_id, ResultCode::Ok, "")
        },
        Err(why) => plain_result(request_id, ResultCode::Unavailable, &why),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    // Um teste só: quem atende vale para o processo inteiro.
    #[test]
    fn whoever_serves_is_announced_and_answers() {
        assert!(announce(Vec::new()).is_empty());
        let ask = |send: &str| answer(7, &CoopInvite { send: send.into() });
        assert_eq!(ask("").code, ResultCode::Unsupported as i32);

        serve(|send| match send {
            "" => Ok(Some("MB1-A".into())),
            "MB1-B" => Ok(None),
            _ => Err("não deu".into()),
        });
        let told = announce(announce(Vec::new()));
        assert_eq!(told.len(), 1);
        assert_eq!(told[0].name, CAPABILITY);
        let Some(Payload::Reply(reply)) = ask("").payload else {
            panic!("sem resposta");
        };
        assert_eq!(reply.data["invite"], string_value("MB1-A"));
        assert_eq!(ask("MB1-B").code, ResultCode::Ok as i32);
        let wrong = ask("x");
        assert_eq!(
            (wrong.code, wrong.message.as_str()),
            (ResultCode::Unavailable as i32, "não deu")
        );
    }
}
