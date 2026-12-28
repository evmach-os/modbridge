//! Erros do core e sua classificação (o `mb-server` converte em status gRPC).

use mb_proto::v1::ResultCode;
use thiserror::Error;

/// Classe do erro, independente de transporte. Mapeamento para gRPC em
/// `docs/CONTRACTS.md` §7.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ErrorKind {
    /// gRPC `NOT_FOUND`.
    NotFound,
    /// gRPC `FAILED_PRECONDITION`.
    FailedPrecondition,
    /// gRPC `UNIMPLEMENTED`.
    Unimplemented,
    /// gRPC `UNAVAILABLE`.
    Unavailable,
    /// gRPC `DEADLINE_EXCEEDED`.
    DeadlineExceeded,
    /// gRPC `INVALID_ARGUMENT`.
    InvalidArgument,
    /// gRPC `INTERNAL`.
    Internal,
}

/// Erro de uma operação do core.
#[derive(Debug, Clone, PartialEq, Error)]
pub enum CoreError {
    /// A sessão pedida não existe.
    #[error("sessão não encontrada: {0}")]
    SessionNotFound(String),
    /// `session` vazio e nenhuma sessão conectada.
    #[error("nenhuma sessão conectada; conecte um jogo ou informe `session`")]
    NoSession,
    /// `session` vazio e mais de uma sessão conectada.
    #[error("há {count} sessões conectadas ({ids}); informe `session`")]
    AmbiguousSession {
        /// Quantidade de sessões.
        count: usize,
        /// IDs das sessões, separados por vírgula.
        ids: String,
    },
    /// Capacidade não declarada pela sessão (ou operação sem suporte).
    #[error("{0}")]
    Unsupported(String),
    /// Sessão/lado desconectado, link fechado.
    #[error("{0}")]
    Unavailable(String),
    /// O jogo não respondeu no prazo.
    #[error("{0}")]
    Timeout(String),
    /// Argumento inválido (inclui Hello inválido).
    #[error("{0}")]
    InvalidArgument(String),
    /// O jogo respondeu um `CommandResult` com código diferente de OK.
    #[error("{message}")]
    Game {
        /// Código devolvido pelo jogo.
        code: ResultCode,
        /// Mensagem devolvida pelo jogo.
        message: String,
    },
    /// Falha interna do bridge.
    #[error("{0}")]
    Internal(String),
}

impl CoreError {
    /// Constrói o erro a partir de um `ResultCode` devolvido pelo jogo.
    pub fn from_result(code: ResultCode, message: impl Into<String>) -> Self {
        let mut message = message.into();
        if message.is_empty() {
            message = format!("o jogo respondeu {}", code.as_str_name());
        }
        CoreError::Game { code, message }
    }

    /// Classe do erro (para mapear em status gRPC).
    pub fn kind(&self) -> ErrorKind {
        match self {
            CoreError::SessionNotFound(_) => ErrorKind::NotFound,
            CoreError::NoSession | CoreError::AmbiguousSession { .. } => {
                ErrorKind::FailedPrecondition
            }
            CoreError::Unsupported(_) => ErrorKind::Unimplemented,
            CoreError::Unavailable(_) => ErrorKind::Unavailable,
            CoreError::Timeout(_) => ErrorKind::DeadlineExceeded,
            CoreError::InvalidArgument(_) => ErrorKind::InvalidArgument,
            CoreError::Internal(_) => ErrorKind::Internal,
            CoreError::Game { code, .. } => kind_for_result(*code),
        }
    }

    /// `ResultCode` equivalente (útil para responder a um shim ou a um link em processo).
    pub fn result_code(&self) -> ResultCode {
        match self {
            CoreError::Game { code, .. } => *code,
            other => match other.kind() {
                ErrorKind::NotFound => ResultCode::NotFound,
                ErrorKind::Unimplemented => ResultCode::Unsupported,
                ErrorKind::Unavailable | ErrorKind::FailedPrecondition => ResultCode::Unavailable,
                ErrorKind::DeadlineExceeded => ResultCode::Timeout,
                ErrorKind::InvalidArgument => ResultCode::InvalidArgument,
                ErrorKind::Internal => ResultCode::Error,
            },
        }
    }
}

/// Classe de erro para um `ResultCode` (CONTRACTS §7). `OK` não é erro; se aparecer
/// aqui, é tratado como interno.
pub fn kind_for_result(code: ResultCode) -> ErrorKind {
    match code {
        ResultCode::Ok | ResultCode::Error => ErrorKind::Internal,
        ResultCode::NotFound => ErrorKind::NotFound,
        ResultCode::Unsupported => ErrorKind::Unimplemented,
        ResultCode::InvalidArgument => ErrorKind::InvalidArgument,
        ResultCode::Timeout => ErrorKind::DeadlineExceeded,
        ResultCode::Unavailable => ErrorKind::Unavailable,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn result_codes_map_to_kinds() {
        assert_eq!(kind_for_result(ResultCode::Error), ErrorKind::Internal);
        assert_eq!(kind_for_result(ResultCode::NotFound), ErrorKind::NotFound);
        assert_eq!(
            kind_for_result(ResultCode::Unsupported),
            ErrorKind::Unimplemented
        );
        assert_eq!(
            kind_for_result(ResultCode::InvalidArgument),
            ErrorKind::InvalidArgument
        );
        assert_eq!(
            kind_for_result(ResultCode::Timeout),
            ErrorKind::DeadlineExceeded
        );
        assert_eq!(
            kind_for_result(ResultCode::Unavailable),
            ErrorKind::Unavailable
        );
    }

    #[test]
    fn session_errors() {
        assert_eq!(CoreError::NoSession.kind(), ErrorKind::FailedPrecondition);
        assert_eq!(
            CoreError::AmbiguousSession {
                count: 2,
                ids: "a-1, b-1".into()
            }
            .kind(),
            ErrorKind::FailedPrecondition
        );
        assert_eq!(
            CoreError::SessionNotFound("x".into()).kind(),
            ErrorKind::NotFound
        );
    }

    #[test]
    fn game_error_has_default_message() {
        let e = CoreError::from_result(ResultCode::NotFound, "");
        assert!(e.to_string().contains("RESULT_CODE_NOT_FOUND"));
        assert_eq!(e.result_code(), ResultCode::NotFound);
    }
}
