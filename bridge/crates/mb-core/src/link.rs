//! Abstração de link: por onde o bridge fala com um lado de um jogo.
//!
//! - [`LinkTransport`]: lado de saída (bridge → jogo). O core só precisa enfileirar
//!   `BridgeMessage` (sem bloquear) e pedir o fechamento.
//! - Entrada (jogo → bridge): quem lê o link chama [`Core::dispatch`] com cada
//!   `ShimMessage`.
//! - [`ChannelTransport`]: implementação sobre um canal tokio, usada pelo Game Link
//!   TCP (uma task escritora consome o canal) e pelo [`InProcessLink`].
//! - [`InProcessLink`]: link em processo para adaptadores que simulam um jogo (o
//!   adaptador mock): recebe `Command` e devolve `CommandResult` sem rede.

use std::sync::Arc;

use mb_proto::v1::bridge_message::Msg as BridgeMsg;
use mb_proto::v1::shim_message::Msg as ShimMsg;
use mb_proto::v1::{
    BridgeMessage, CapabilitiesUpdate, Capability, CommandResult, Goodbye, Hello, HelloAck,
    LinkPong, ShimMessage, TickSnapshot,
};
use mb_proto::{bridge_message, shim_message};
use thiserror::Error;
use tokio::sync::mpsc;

use crate::engine::{Core, Dispatch};
use crate::error::CoreError;

/// Identificador de um link (conexão de um lado do jogo).
pub type LinkId = u64;

/// O link já foi fechado.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Error)]
#[error("link fechado")]
pub struct LinkClosed;

/// Lado de saída de um link (bridge → jogo).
pub trait LinkTransport: Send + Sync + 'static {
    /// Enfileira uma mensagem para o jogo. Nunca bloqueia.
    fn send(&self, msg: BridgeMessage) -> Result<(), LinkClosed>;

    /// Pede o fechamento: manda `Goodbye { reason }` (se ainda der) e encerra o link.
    fn close(&self, reason: &str);

    /// Descrição do outro lado (endereço TCP, "in-process:...").
    fn peer(&self) -> String;
}

/// Monta um `Goodbye`.
pub fn goodbye(reason: &str) -> BridgeMessage {
    bridge_message(BridgeMsg::Goodbye(Goodbye {
        reason: reason.to_string(),
    }))
}

/// Transporte sobre canal tokio sem limite (enfileirar nunca bloqueia).
///
/// Quem consome o receptor deve encerrar o link ao encontrar um `Goodbye`.
#[derive(Debug)]
pub struct ChannelTransport {
    tx: mpsc::UnboundedSender<BridgeMessage>,
    peer: String,
}

impl ChannelTransport {
    /// Cria o transporte e o receptor das mensagens enfileiradas.
    pub fn new(peer: impl Into<String>) -> (Arc<Self>, mpsc::UnboundedReceiver<BridgeMessage>) {
        let (tx, rx) = mpsc::unbounded_channel();
        (
            Arc::new(Self {
                tx,
                peer: peer.into(),
            }),
            rx,
        )
    }

    /// O receptor foi descartado?
    pub fn is_closed(&self) -> bool {
        self.tx.is_closed()
    }
}

impl LinkTransport for ChannelTransport {
    fn send(&self, msg: BridgeMessage) -> Result<(), LinkClosed> {
        self.tx.send(msg).map_err(|_| LinkClosed)
    }

    fn close(&self, reason: &str) {
        let _ = self.tx.send(goodbye(reason));
    }

    fn peer(&self) -> String {
        self.peer.clone()
    }
}

/// Link em processo: o "jogo" roda no próprio bridge.
///
/// O jogo simulado lê comandos com [`recv`](Self::recv) e responde com
/// [`send`](Self::send) / [`send_result`](Self::send_result) /
/// [`send_snapshot`](Self::send_snapshot). Ao ser descartado, o link sai da sessão.
pub struct InProcessLink {
    core: Arc<Core>,
    transport: Arc<ChannelTransport>,
    inbox: mpsc::UnboundedReceiver<BridgeMessage>,
    link_id: LinkId,
    session_id: String,
    closed: bool,
}

impl InProcessLink {
    /// Conecta um lado de jogo em processo (equivale ao Hello/HelloAck do Game Link).
    pub fn connect(core: &Arc<Core>, hello: &Hello) -> Result<(Self, HelloAck), CoreError> {
        let (transport, inbox) = ChannelTransport::new(format!("in-process:{}", hello.game));
        let opened = core.open_link(hello, transport.clone())?;
        let link = Self {
            core: core.clone(),
            transport,
            inbox,
            link_id: opened.link_id,
            session_id: opened.session_id.clone(),
            closed: false,
        };
        Ok((link, opened.ack))
    }

    /// ID do link.
    pub fn link_id(&self) -> LinkId {
        self.link_id
    }

    /// ID da sessão em que o link entrou.
    pub fn session_id(&self) -> &str {
        &self.session_id
    }

    /// Já foi fechado?
    pub fn is_closed(&self) -> bool {
        self.closed
    }

    /// Próxima mensagem do bridge (`Command`, `LinkPing`, `ResyncRequest`, `Goodbye`).
    /// Cancel-safe.
    pub async fn recv(&mut self) -> Option<BridgeMessage> {
        self.inbox.recv().await
    }

    /// Versão não bloqueante de [`recv`](Self::recv).
    pub fn try_recv(&mut self) -> Option<BridgeMessage> {
        self.inbox.try_recv().ok()
    }

    /// Entrega uma mensagem do jogo ao core. Respostas imediatas do core (`LinkPong`,
    /// `ResyncRequest`) voltam pela caixa de entrada. Devolve `false` se o link fechou.
    pub fn send(&mut self, msg: ShimMessage) -> bool {
        if self.closed {
            return false;
        }
        match self.core.dispatch(self.link_id, msg) {
            Dispatch::Nothing => true,
            Dispatch::Reply(reply) => {
                let _ = self.transport.send(reply);
                true
            }
            Dispatch::Close(reason) => {
                self.close(&reason);
                false
            }
        }
    }

    /// Devolve o resultado de um comando.
    pub fn send_result(&mut self, result: CommandResult) -> bool {
        self.send(shim_message(ShimMsg::Result(result)))
    }

    /// Manda um snapshot do tick.
    pub fn send_snapshot(&mut self, snapshot: TickSnapshot) -> bool {
        self.send(shim_message(ShimMsg::Snapshot(snapshot)))
    }

    /// Protocolo 1.13: manda o quadro de VR.
    pub fn send_vr_frame(&mut self, frame: mb_proto::v1::VrFrame) -> bool {
        self.send(shim_message(ShimMsg::VrFrame(frame)))
    }

    /// Responde um `LinkPing` do bridge.
    pub fn send_pong(&mut self, nonce: u64, sent_us: i64) -> bool {
        self.send(shim_message(ShimMsg::Pong(LinkPong { nonce, sent_us })))
    }

    /// Protocolo 1.1: substitui as capacidades declaradas por este link (`CapabilitiesUpdate`).
    pub fn send_capabilities(&mut self, capabilities: Vec<Capability>, reason: &str) -> bool {
        self.send(shim_message(ShimMsg::Capabilities(CapabilitiesUpdate {
            capabilities,
            reason: reason.to_string(),
            extra: Default::default(),
        })))
    }

    /// Junta `extra` ao `SessionInfo.extra` da sessão (ver [`Core::update_session_extra`]).
    /// Devolve `false` se o link já fechou.
    pub fn update_session_extra(
        &self,
        extra: std::collections::HashMap<String, mb_proto::v1::Value>,
    ) -> bool {
        !self.closed && self.core.update_session_extra(self.link_id, extra)
    }

    /// Tira o link da sessão (idempotente).
    pub fn close(&mut self, reason: &str) {
        if !self.closed {
            self.closed = true;
            self.core.close_link(self.link_id, reason);
        }
    }
}

impl Drop for InProcessLink {
    fn drop(&mut self) {
        self.close("link em processo descartado");
    }
}
