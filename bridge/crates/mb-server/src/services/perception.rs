//! `Perception`: o que NPCs veem e ouvem.

use mb_proto::v1::command::Op;
use mb_proto::v1::perception_server::Perception;
use mb_proto::v1::{
    CommandReply, GetPerceptionRequest, PerceptionReport, SetPerceptionParamsRequest,
};
use tonic::{Request, Response, Status};

use crate::context::ControlContext;
use crate::payload;

/// Serviço `Perception`.
#[derive(Debug, Clone)]
pub struct PerceptionService {
    ctx: ControlContext,
}

impl PerceptionService {
    /// Cria o serviço.
    pub fn new(ctx: ControlContext) -> Self {
        Self { ctx }
    }
}

#[tonic::async_trait]
impl Perception for PerceptionService {
    async fn get_perception(
        &self,
        request: Request<GetPerceptionRequest>,
    ) -> Result<Response<PerceptionReport>, Status> {
        let req = request.into_inner();
        let session = req.session.clone();
        let result = self.ctx.run(&session, Op::GetPerception(req)).await?;
        Ok(Response::new(payload::perception(result)?))
    }

    async fn set_perception_params(
        &self,
        request: Request<SetPerceptionParamsRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        if req.params.is_none() {
            return Err(Status::invalid_argument(
                "SetPerceptionParams exige `params`",
            ));
        }
        let session = req.session.clone();
        self.ctx.reply(&session, Op::SetPerceptionParams(req)).await
    }
}
