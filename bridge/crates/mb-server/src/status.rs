//! Conversão de erros do core e da mídia em status gRPC (CONTRACTS §7 e §10.1).

use mb_core::{CoreError, ErrorKind};
use mb_media::MediaError;
use mb_proto::v1::ResultCode;
use tonic::{Code, Status};

/// Código gRPC para um `ResultCode` do jogo.
pub fn code_for_result(code: ResultCode) -> Code {
    match code {
        ResultCode::Ok => Code::Ok,
        ResultCode::Error => Code::Internal,
        ResultCode::NotFound => Code::NotFound,
        ResultCode::Unsupported => Code::Unimplemented,
        ResultCode::InvalidArgument => Code::InvalidArgument,
        ResultCode::Timeout => Code::DeadlineExceeded,
        ResultCode::Unavailable => Code::Unavailable,
    }
}

/// Código gRPC para uma classe de erro do core.
pub fn code_for_kind(kind: ErrorKind) -> Code {
    match kind {
        ErrorKind::NotFound => Code::NotFound,
        ErrorKind::FailedPrecondition => Code::FailedPrecondition,
        ErrorKind::Unimplemented => Code::Unimplemented,
        ErrorKind::Unavailable => Code::Unavailable,
        ErrorKind::DeadlineExceeded => Code::DeadlineExceeded,
        ErrorKind::InvalidArgument => Code::InvalidArgument,
        ErrorKind::Internal => Code::Internal,
    }
}

/// Status gRPC para um erro do core.
pub fn status_from_core(err: CoreError) -> Status {
    Status::new(code_for_kind(err.kind()), err.to_string())
}

/// Status gRPC para um erro do mb-media: Unavailable → UNAVAILABLE, InvalidArgument →
/// INVALID_ARGUMENT, Unsupported → UNIMPLEMENTED, Failed → INTERNAL.
pub fn status_from_media(err: MediaError) -> Status {
    let message = err.to_string();
    match err {
        MediaError::Unavailable(_) => Status::unavailable(message),
        MediaError::InvalidArgument(_) => Status::invalid_argument(message),
        MediaError::Unsupported(_) => Status::unimplemented(message),
        MediaError::Failed(_) => Status::internal(message),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn result_codes_follow_contract() {
        assert_eq!(code_for_result(ResultCode::Ok), Code::Ok);
        assert_eq!(code_for_result(ResultCode::Error), Code::Internal);
        assert_eq!(code_for_result(ResultCode::NotFound), Code::NotFound);
        assert_eq!(
            code_for_result(ResultCode::Unsupported),
            Code::Unimplemented
        );
        assert_eq!(
            code_for_result(ResultCode::InvalidArgument),
            Code::InvalidArgument
        );
        assert_eq!(code_for_result(ResultCode::Timeout), Code::DeadlineExceeded);
        assert_eq!(code_for_result(ResultCode::Unavailable), Code::Unavailable);
    }

    #[test]
    fn core_errors_follow_contract() {
        assert_eq!(
            status_from_core(CoreError::SessionNotFound("x".into())).code(),
            Code::NotFound
        );
        assert_eq!(
            status_from_core(CoreError::NoSession).code(),
            Code::FailedPrecondition
        );
        assert_eq!(
            status_from_core(CoreError::AmbiguousSession {
                count: 2,
                ids: "a, b".into()
            })
            .code(),
            Code::FailedPrecondition
        );
        assert_eq!(
            status_from_core(CoreError::Unsupported("c".into())).code(),
            Code::Unimplemented
        );
        assert_eq!(
            status_from_core(CoreError::Timeout("t".into())).code(),
            Code::DeadlineExceeded
        );
        assert_eq!(
            status_from_core(CoreError::from_result(ResultCode::InvalidArgument, "x")).code(),
            Code::InvalidArgument
        );
    }

    #[test]
    fn media_errors_follow_contract() {
        assert_eq!(
            status_from_media(MediaError::Unavailable("u".into())).code(),
            Code::Unavailable
        );
        assert_eq!(
            status_from_media(MediaError::InvalidArgument("i".into())).code(),
            Code::InvalidArgument
        );
        assert_eq!(
            status_from_media(MediaError::Unsupported("s".into())).code(),
            Code::Unimplemented
        );
        assert_eq!(
            status_from_media(MediaError::Failed("f".into())).code(),
            Code::Internal
        );
    }
}
