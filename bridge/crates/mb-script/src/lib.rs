//! Motor de scripts Lua, JavaScript e TypeScript.
//!
//! O motor não conhece o ModBridge: quem o carrega começa tarefas ([`Engine::start`]) e recebe [`Event`]s. Uma tarefa que
//! precisa esperar pausa com [`Event::Call`] e continua em [`Engine::resume`]. Nada aqui abre disco, rede ou processo.

#![warn(missing_docs)]

mod capi;
mod clock;
mod js;
mod lua;

pub use serde_json::Value as Json;
use std::collections::BTreeMap;
use std::sync::Arc;
use std::time::Duration;

/// Arquivos do projeto: caminho relativo com `/` → texto.
pub type Sources = BTreeMap<String, String>;

/// Função respondida na hora, sem pausar (registro, estado): nome e argumento.
pub type SyncHost = Arc<dyn Fn(&str, Json) -> Result<Json, String> + Send + Sync>;

/// Tipos com funções que o host entrega aos scripts: nome → `{"methods": {"nome": espera?}, "properties": ["nome"]}`.
///
/// Um objeto atravessa como `{"$h": número, "$t": tipo}`. Os métodos chegam ao host como `invoke` (`{h, m, a}`), as
/// propriedades como a função síncrona `get` (`{h, p}`), e `release` devolve os números que o script soltou. As respostas de
/// `invoke` e `get` vêm como `{"v": valor, "o": tem objetos?}`.
pub type Types = Json;

/// Linguagem de um motor.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Language {
    /// Lua 5.4 (`.lua`).
    Lua,
    /// JavaScript e TypeScript (`.js`, `.ts`).
    JavaScript,
}

/// Limites, à escolha de quem carrega o motor.
#[derive(Clone, Copy, Debug)]
pub struct Limits {
    /// Memória de todos os scripts, em bytes.
    pub memory: usize,
    /// Tempo máximo de um trecho, entre voltar a rodar e pausar.
    pub slice: Duration,
    /// Tempo máximo para carregar cada arquivo.
    pub load: Duration,
}

impl Default for Limits {
    fn default() -> Self {
        Self {
            memory: 256 << 20,
            slice: Duration::from_millis(500),
            load: Duration::from_secs(5),
        }
    }
}

/// Por que uma tarefa falhou.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum ErrorKind {
    /// Erro do script.
    Script,
    /// Passou do tempo máximo e foi interrompida.
    Timeout,
    /// Cancelada por quem carregou o motor.
    Cancelled,
}

/// Erro com o lugar no arquivo original (linha 0 = desconhecida).
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct ScriptError {
    /// Tipo.
    pub kind: ErrorKind,
    /// Arquivo, como em [`Sources`].
    pub file: String,
    /// Linha, a partir de 1.
    pub line: u32,
    /// Coluna, a partir de 1 (0 = desconhecida).
    pub column: u32,
    /// Mensagem, sem o lugar.
    pub message: String,
}

impl std::fmt::Display for ScriptError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        if self.line > 0 {
            write!(f, "{}:{}: ", self.file, self.line)?;
        }
        f.write_str(&self.message)
    }
}

/// O que aconteceu num trecho.
#[derive(Clone, Debug, PartialEq)]
pub enum Event {
    /// A tarefa espera a resposta desta chamada ([`Engine::resume`]).
    Call {
        /// Tarefa.
        task: u64,
        /// Número da chamada.
        call: u64,
        /// Função pedida.
        name: String,
        /// Argumento.
        args: Json,
    },
    /// A tarefa terminou.
    Done {
        /// Tarefa.
        task: u64,
        /// O que a função devolveu.
        result: Json,
    },
    /// A tarefa falhou, estourou o tempo ou foi cancelada.
    Failed {
        /// Tarefa.
        task: u64,
        /// Erro.
        error: ScriptError,
    },
    /// Erro numa promessa que ninguém esperou (faltou um `await`).
    Unhandled {
        /// Tarefa que rodava.
        task: u64,
        /// Erro.
        error: ScriptError,
    },
}

/// O que um arquivo exporta: vira um componente.
#[derive(Clone, Debug, PartialEq)]
pub struct Component {
    /// Arquivo.
    pub file: String,
    /// Funções exportadas.
    pub functions: Vec<String>,
    /// Os outros campos (nome, evento, opções).
    pub fields: Json,
}

/// Um motor com os scripts de um projeto. Um trecho roda de cada vez.
pub trait Engine: Send {
    /// Componentes, na ordem dos arquivos.
    fn components(&self) -> &[Component];
    /// Começa uma função de um componente. `args[0]` é o objeto do `ctx` (ou nulo); os outros são os argumentos seguintes.
    fn start(&mut self, task: u64, component: usize, function: &str, args: &[Json]) -> Vec<Event>;
    /// Entrega a resposta de uma chamada. Chamada de tarefa já encerrada é ignorada.
    fn resume(&mut self, call: u64, result: Result<Json, String>) -> Vec<Event>;
    /// Encerra uma tarefa que está esperando.
    fn cancel(&mut self, task: u64) -> Vec<Event>;
    /// Memória em uso, em bytes.
    fn memory(&self) -> usize;
}

/// Carrega um projeto. Com erro em qualquer arquivo, devolve todos e não carrega nada.
pub fn load(
    language: Language,
    sources: &Sources,
    types: &Types,
    host: SyncHost,
    limits: Limits,
) -> Result<Box<dyn Engine>, Vec<ScriptError>> {
    Ok(match language {
        Language::Lua => Box::new(lua::LuaEngine::load(sources, types, host, limits)?),
        Language::JavaScript => Box::new(js::JsEngine::load(sources, types, host, limits)?),
    })
}

const TIMEOUT: &str = "passou do tempo máximo e foi interrompido (laço infinito?)";
const CANCELLED: &str = "cancelado";
