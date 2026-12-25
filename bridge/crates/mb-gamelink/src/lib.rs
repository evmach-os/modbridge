//! # mb-gamelink
//!
//! Servidor TCP do Game Link (padrão `127.0.0.1:47800`), entre o shim dentro do jogo e
//! o bridge. Cada mensagem é um protobuf com prefixo de tamanho varint
//! (`writeDelimitedTo` no Java, `encode_length_delimited` no Rust).
//!
//! Fluxo de uma conexão (CONTRACTS §6):
//! 1. o shim manda `Hello` em até 5 s (senão a conexão fecha);
//! 2. `major` diferente de 1 → `HelloAck { accepted: false, reason }` e fecha; senão o
//!    link entra no core e recebe `HelloAck` (protocolo 1.6, também para shims 1.0 a 1.5) com
//!    `session_id`, heartbeat de 1000 ms e timeout de 5000 ms;
//! 3. o bridge manda `LinkPing` a cada segundo; `LinkPing` do shim é respondido na
//!    hora; sem nenhuma mensagem do shim por 5 s, o link cai;
//! 4. `TickSnapshot`, `CommandResult` e `CapabilitiesUpdate` (1.1: o shim troca as
//!    capacidades do link) vão para o core; `ResyncRequest` é mandado quando o core pede;
//!    `Goodbye` encerra.
//!
//! Leitura e escrita rodam em tasks separadas; a escrita consome uma fila (nunca
//! bloqueia quem envia).

pub mod codec;
pub mod server;

pub use codec::{BridgeCodec, DEFAULT_MAX_FRAME, DelimitedCodec, ShimCodec};
pub use server::{DEFAULT_ADDR, GameLinkConfig, GameLinkServer, start};
