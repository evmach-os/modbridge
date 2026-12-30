//! # mb-measure
//!
//! Quanto dura cada quadro de um jogo. Não conhece nenhum jogo, não abre arquivo nem rede.
//!
//! | módulo | o que faz | onde roda |
//! | --- | --- | --- |
//! | [`ring`] | guarda o tempo dos quadros, sem trava e sem alocar | na thread do jogo |
//! | [`batch`] | os quadros de um segundo, para mandar e para ler | na DLL e no bridge |
//! | [`tail`] | 1% low, 0,1% low, percentil 99,9 e quantos passaram das metas | em todo lugar |
//! | [`slow`] | quais quadros lentos vão para o registro, e as linhas dele | no bridge |

pub mod batch;
pub mod ring;
pub mod slow;
pub mod tail;

pub use batch::{Batch, Field, Scene};
pub use ring::{Frame, Ring};
pub use tail::Tail;
