//! Tipo de erro público do crate (CONTRACTS §10.1).
//!
//! Mapeamento feito pelo `mb-server`: `Unavailable` → `UNAVAILABLE`, `InvalidArgument` →
//! `INVALID_ARGUMENT`, `Unsupported` → `UNIMPLEMENTED`, `Failed` → `INTERNAL`.

/// Erro devolvido pelas operações de [`crate::Media`] e de [`crate::gamepad_setup`].
#[derive(Debug, Clone, PartialEq, Eq, thiserror::Error)]
pub enum MediaError {
    /// O recurso existe, mas não está disponível agora (driver ausente, captura parada, timeout...).
    #[error("indisponível: {0}")]
    Unavailable(String),
    /// Argumento inválido na requisição (tecla desconhecida, índice fora do intervalo...).
    #[error("argumento inválido: {0}")]
    InvalidArgument(String),
    /// Operação não suportada nesta plataforma/sistema.
    #[error("não suportado: {0}")]
    Unsupported(String),
    /// Falha inesperada ao executar a operação.
    #[error("falha: {0}")]
    Failed(String),
}

#[cfg_attr(not(windows), allow(dead_code))]
impl MediaError {
    /// Atalho para [`MediaError::InvalidArgument`].
    pub(crate) fn invalid(msg: impl Into<String>) -> Self {
        MediaError::InvalidArgument(msg.into())
    }

    /// Atalho para [`MediaError::Failed`].
    pub(crate) fn failed(msg: impl Into<String>) -> Self {
        MediaError::Failed(msg.into())
    }

    /// Atalho para [`MediaError::Unavailable`].
    pub(crate) fn unavailable(msg: impl Into<String>) -> Self {
        MediaError::Unavailable(msg.into())
    }

    /// Erro padrão das plataformas sem implementação (tudo que não é Windows).
    #[allow(dead_code)]
    pub(crate) fn unsupported_platform() -> Self {
        MediaError::Unsupported("mb-media só funciona no Windows".to_string())
    }
}

impl From<tokio::task::JoinError> for MediaError {
    fn from(e: tokio::task::JoinError) -> Self {
        MediaError::Failed(format!("tarefa interna terminou com erro: {e}"))
    }
}

#[cfg(windows)]
impl From<windows::core::Error> for MediaError {
    fn from(e: windows::core::Error) -> Self {
        MediaError::Failed(format!(
            "{} (HRESULT 0x{:08X})",
            e.message(),
            e.code().0 as u32
        ))
    }
}
