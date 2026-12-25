//! `Input`: teclado/mouse (SendInput) e controle virtual (ViGEmBus), via `mb-media`.

use mb_proto::v1::input_server::Input;
use mb_proto::v1::{
    CommandReply, GetInputStatusRequest, InputStatus, ResultCode, SendGamepadRequest,
    SendKeysRequest, SendMouseRequest,
};
use tonic::{Request, Response, Status};

use crate::context::ControlContext;
use crate::status::status_from_media;

/// Serviço `Input`.
#[derive(Debug, Clone)]
pub struct InputService {
    ctx: ControlContext,
}

impl InputService {
    /// Cria o serviço.
    pub fn new(ctx: ControlContext) -> Self {
        Self { ctx }
    }
}

fn ok(message: &str) -> Response<CommandReply> {
    Response::new(CommandReply {
        code: ResultCode::Ok as i32,
        message: message.to_string(),
        data: Default::default(),
        entity: None,
    })
}

#[tonic::async_trait]
impl Input for InputService {
    async fn send_keys(
        &self,
        request: Request<SendKeysRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let media = self.ctx.media()?;
        media
            .send_keys(request.into_inner())
            .await
            .map_err(status_from_media)?;
        Ok(ok("teclas enviadas"))
    }

    async fn send_mouse(
        &self,
        request: Request<SendMouseRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let media = self.ctx.media()?;
        media
            .send_mouse(request.into_inner())
            .await
            .map_err(status_from_media)?;
        Ok(ok("ações de mouse enviadas"))
    }

    async fn send_gamepad(
        &self,
        request: Request<SendGamepadRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let media = self.ctx.media()?;
        media
            .send_gamepad(request.into_inner())
            .await
            .map_err(status_from_media)?;
        Ok(ok("estado do controle enviado"))
    }

    async fn get_input_status(
        &self,
        _request: Request<GetInputStatusRequest>,
    ) -> Result<Response<InputStatus>, Status> {
        let media = self.ctx.media()?;
        Ok(Response::new(media.input_status()))
    }
}
