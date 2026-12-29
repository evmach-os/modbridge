//! # mb-server
//!
//! Servidor gRPC do Control API (`control.proto`), usado pelo host C#.
//!
//! - Serviços de jogo (`Player`, `World`, `Npc`, `Companion`, `Perception`): cada RPC
//!   vira um `Command` com o `op` correspondente, executado pelo [`mb_core::Core`]; o
//!   payload do `CommandResult` vira a resposta do RPC e o `ResultCode` vira status
//!   gRPC (CONTRACTS §7).
//! - `Session`: lista sessões, capacidades (sessão + `input.*`/`media.*` do bridge) e
//!   ping (direto, ou `LinkPing` até o jogo quando `session` vem preenchido).
//! - `Input` e `Media`: delegam ao `mb_media::Media`; sem mídia (`--no-media`),
//!   respondem `UNAVAILABLE`.
//! - `Events.Subscribe`: stream filtrado do barramento de eventos do core.
//!
//! Transportes: named pipe (Windows) ou socket Unix, e TCP, ao mesmo tempo
//! ([`transport::start`]).

pub mod context;
pub mod payload;
mod quality;
pub mod services;
pub mod status;
pub mod transport;

pub use context::ControlContext;
pub use status::{code_for_result, status_from_core, status_from_media};
pub use transport::{
    ControlServer, ControlServerConfig, DEFAULT_PIPE_NAME, DEFAULT_TCP_ADDR, pipe_path, start,
};
