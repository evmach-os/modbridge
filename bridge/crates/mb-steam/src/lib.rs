//! # mb-steam
//!
//! Convidar um amigo da Steam para a sala do co-op, em qualquer jogo de 64 bits que já usa a Steam. A Steam leva só o texto do convite;
//! o mundo continua pela conexão do ModBridge.
//!
//! - Quem convida: a janela de convites da própria Steam abre dentro do jogo, e é a pessoa que escolhe quem chamar.
//! - Quem aceita com o jogo aberto recebe o convite por um aviso da Steam; com ele fechado, a Steam abre o jogo com o convite na linha
//!   de comando.
//! - O convite espera aqui até o ModBridge buscá-lo. Se ele estiver fechado, é aberto.
//!
//! Só usa a `steam_api64.dll` que o jogo carregou. Nenhum nome ou número de amigo é lido, guardado ou registrado.
//!
//! O adaptador chama [`start`] uma vez, antes de ligar o Game Link. O resto (capacidade e pedidos) é do `mb-shim`.

mod mail;
#[cfg(all(windows, target_arch = "x86_64", feature = "trava-conquistas"))]
pub mod no_prizes;
#[cfg(all(windows, target_arch = "x86_64"))]
mod program;
#[cfg(all(windows, target_arch = "x86_64"))]
mod steam;

pub use mail::{MAX_INVITE, connect_line, invite_in};

/// Liga os convites. `home` é a pasta de dados do ModBridge. Em erro o jogo segue igual, só sem o botão.
#[cfg(all(windows, target_arch = "x86_64"))]
pub fn start(
    home: &std::path::Path,
    log: impl Fn(&str) + Send + Sync + 'static,
) -> Result<(), String> {
    steam::start(home, Box::new(log))
}
