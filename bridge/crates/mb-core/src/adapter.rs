//! A trait [`GameAdapter`] e o registro de adaptadores.
//!
//! O [`GenericAdapter`] serve a todo jogo que fala o Game Link: valem as capacidades que o jogo anuncia, e cada
//! operação vai ao lado dela. Só tem adaptador próprio quem o bridge acessa de outro jeito. O core nunca cita um jogo pelo nome: quem registra as fábricas no
//! [`AdapterRegistry`] é o `bridge-app`.

use std::collections::BTreeMap;
use std::fmt;
use std::sync::Arc;

use async_trait::async_trait;
use mb_proto::v1::command::Op;
use mb_proto::v1::{Command, CommandResult, SessionInfo, Side, TickSnapshot};

use crate::engine::Core;

/// Para onde uma operação vai dentro de uma sessão.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RouteTarget {
    /// Qualquer link da sessão (o primeiro conectado).
    Any,
    /// Um lado específico. Um link `SIDE_BOTH` atende qualquer lado. Sem link do lado
    /// pedido, o comando falha com `UNAVAILABLE`.
    Side(Side),
    /// Protocolo 1.1 (CONTRACTS §13.1): prefere o link desse lado (ou um `SIDE_BOTH`); sem
    /// ele, usa qualquer link conectado que tenha declarado a capacidade exigida pela operação
    /// ([`requirement`](crate::capability::requirement)); senão `UNAVAILABLE`. Ex.: o lado
    /// cliente num servidor remoto repassa (relé) as operações de servidor que o
    /// servidor lhe concedeu.
    Prefer(Side),
    /// Protocolo 1.7 (CONTRACTS §20): todos os links conectados que declararam a capacidade exigida
    /// pela operação ([`requirement`](crate::capability::requirement)) — ex.: o `stop` do piloto
    /// automático vai ao lado cliente (teclas) e ao servidor (tarefas). Cada link recebe
    /// o comando; a resposta é a primeira OK (na ordem dos links, com o `data` das outras respostas OK
    /// somado sem sobrescrever) ou, se todos falharem, o primeiro erro. Sem link capaz, `UNAVAILABLE`.
    All,
    /// Do lado que a operação é ([`route_for`](crate::sides::route_for)), se algum link da sessão é só cliente ou só
    /// servidor; numa sessão de um link só, o mesmo que [`Any`](Self::Any).
    BySide,
    /// O próprio adaptador responde, em processo, sem passar por link
    /// (ver [`GameAdapter::execute_local`]).
    Local,
}

/// Adaptador de um jogo.
///
/// Uma instância é criada por sessão (pela fábrica registrada no
/// [`AdapterRegistry`]), então o adaptador pode guardar estado da sessão.
#[async_trait]
pub trait GameAdapter: Send + Sync + 'static {
    /// Identificador do jogo, igual ao `Hello.game` (ex.: `"mock"`).
    fn game(&self) -> &str;

    /// Capacidades que o adaptador sabe atender (constante do crate do adaptador).
    ///
    /// As capacidades efetivas da sessão são a união das declaradas pelos links no
    /// `Hello` (ou no último `CapabilitiesUpdate` de cada link); esta lista serve para
    /// validar/registrar divergências e para distinguir `UNAVAILABLE` (o adaptador declara,
    /// mas nenhum link conectado traz) de `UNIMPLEMENTED` (ninguém declara).
    fn capabilities(&self) -> &'static [&'static str];

    /// Escolhe o link (lado) que executa a operação.
    fn route(&self, _op: &Op) -> RouteTarget {
        RouteTarget::Any
    }

    /// Chamado quando um link entra na sessão (a sessão já inclui o novo lado).
    fn on_link_opened(&self, _session: &SessionInfo, _side: Side) {}

    /// Chamado quando um link sai da sessão.
    fn on_link_closed(&self, _session_id: &str, _side: Side, _reason: &str) {}

    /// Chamado a cada `TickSnapshot` recebido (depois de juntar no estado).
    fn on_snapshot(&self, _session_id: &str, _snapshot: &TickSnapshot) {}

    /// Execução em processo para operações roteadas como [`RouteTarget::Local`].
    /// `None` = o adaptador não atende (o core responde `UNIMPLEMENTED`).
    async fn execute_local(
        &self,
        _core: &Core,
        _session_id: &str,
        _command: &Command,
    ) -> Option<CommandResult> {
        None
    }
}

/// Fábrica de adaptadores (uma instância por sessão).
pub type AdapterFactory = Arc<dyn Fn() -> Arc<dyn GameAdapter> + Send + Sync>;

/// Registro de fábricas de adaptadores, por id de jogo.
#[derive(Clone, Default)]
pub struct AdapterRegistry {
    factories: BTreeMap<String, AdapterFactory>,
}

impl AdapterRegistry {
    /// Registro vazio.
    pub fn new() -> Self {
        Self::default()
    }

    /// Registra (ou substitui) a fábrica de um jogo.
    pub fn register<F>(&mut self, game: impl Into<String>, factory: F) -> &mut Self
    where
        F: Fn() -> Arc<dyn GameAdapter> + Send + Sync + 'static,
    {
        self.factories.insert(game.into(), Arc::new(factory));
        self
    }

    /// Variante encadeável de [`register`](Self::register).
    pub fn with<F>(mut self, game: impl Into<String>, factory: F) -> Self
    where
        F: Fn() -> Arc<dyn GameAdapter> + Send + Sync + 'static,
    {
        self.register(game, factory);
        self
    }

    /// Jogos registrados.
    pub fn games(&self) -> Vec<String> {
        self.factories.keys().cloned().collect()
    }

    /// Há adaptador para o jogo?
    pub fn contains(&self, game: &str) -> bool {
        self.factories.contains_key(game)
    }

    /// Cria um adaptador para o jogo, se houver fábrica.
    pub fn create(&self, game: &str) -> Option<Arc<dyn GameAdapter>> {
        self.factories.get(game).map(|f| f())
    }

    /// Cria o adaptador do jogo ou um [`GenericAdapter`] se o jogo não for conhecido.
    pub fn create_or_generic(&self, game: &str) -> Arc<dyn GameAdapter> {
        match self.create(game) {
            Some(a) => a,
            None => Arc::new(GenericAdapter::new(game)),
        }
    }
}

impl fmt::Debug for AdapterRegistry {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("AdapterRegistry")
            .field("games", &self.games())
            .finish()
    }
}

/// O adaptador de todo jogo que não registra um: manda cada operação ao lado dela ([`RouteTarget::BySide`]) e não
/// declara capacidades próprias (valem as que o jogo anuncia).
#[derive(Debug, Clone)]
pub struct GenericAdapter {
    game: String,
}

impl GenericAdapter {
    /// Cria o adaptador genérico para um id de jogo.
    pub fn new(game: impl Into<String>) -> Self {
        Self { game: game.into() }
    }
}

#[async_trait]
impl GameAdapter for GenericAdapter {
    fn game(&self) -> &str {
        &self.game
    }

    fn capabilities(&self) -> &'static [&'static str] {
        &[]
    }

    fn route(&self, _op: &Op) -> RouteTarget {
        RouteTarget::BySide
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    struct Fixed;

    #[async_trait]
    impl GameAdapter for Fixed {
        fn game(&self) -> &str {
            "fixed"
        }
        fn capabilities(&self) -> &'static [&'static str] {
            &["player.query"]
        }
        fn route(&self, _op: &Op) -> RouteTarget {
            RouteTarget::Side(Side::Server)
        }
    }

    #[test]
    fn registry_creates_and_falls_back() {
        let reg = AdapterRegistry::new().with("fixed", || Arc::new(Fixed) as Arc<dyn GameAdapter>);
        assert!(reg.contains("fixed"));
        assert_eq!(reg.games(), vec!["fixed".to_string()]);
        let a = reg.create("fixed").expect("fábrica registrada");
        assert_eq!(a.game(), "fixed");
        assert_eq!(a.capabilities(), &["player.query"]);
        assert!(reg.create("unknown").is_none());
        let g = reg.create_or_generic("unknown");
        assert_eq!(g.game(), "unknown");
        assert!(g.capabilities().is_empty());
        assert_eq!(
            g.route(&Op::GetPlayers(Default::default())),
            RouteTarget::BySide
        );
    }
}
