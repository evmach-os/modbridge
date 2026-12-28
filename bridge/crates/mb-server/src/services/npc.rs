//! `Npc`: leitura e comando de NPCs.

use mb_proto::v1::command::Op;
use mb_proto::v1::npc_server::Npc;
use mb_proto::v1::{
    AttackTargetRequest, CommandReply, EntityState, FollowRequest, GetNpcRequest, ListNpcsRequest,
    ListNpcsResponse, LookAtRequest, MoveToRequest, PlayAnimationRequest, SayRequest,
};
use tonic::{Request, Response, Status};

use crate::context::ControlContext;
use crate::payload;

/// Serviço `Npc`.
#[derive(Debug, Clone)]
pub struct NpcService {
    ctx: ControlContext,
}

impl NpcService {
    /// Cria o serviço.
    pub fn new(ctx: ControlContext) -> Self {
        Self { ctx }
    }
}

fn require_npc(npc_id: &str) -> Result<(), Status> {
    if npc_id.trim().is_empty() {
        Err(Status::invalid_argument("`npc_id` é obrigatório"))
    } else {
        Ok(())
    }
}

#[tonic::async_trait]
impl Npc for NpcService {
    async fn list_npcs(
        &self,
        request: Request<ListNpcsRequest>,
    ) -> Result<Response<ListNpcsResponse>, Status> {
        let req = request.into_inner();
        let session = req.session.clone();
        let result = self.ctx.run(&session, Op::ListNpcs(req)).await?;
        Ok(Response::new(payload::npcs(result)?))
    }

    async fn get_npc(
        &self,
        request: Request<GetNpcRequest>,
    ) -> Result<Response<EntityState>, Status> {
        let req = request.into_inner();
        require_npc(&req.npc_id)?;
        let session = req.session.clone();
        let result = self.ctx.run(&session, Op::GetNpc(req)).await?;
        Ok(Response::new(payload::entity(result)?))
    }

    async fn move_to(
        &self,
        request: Request<MoveToRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        require_npc(&req.npc_id)?;
        if req.position.is_none() {
            return Err(Status::invalid_argument("MoveTo exige `position`"));
        }
        let session = req.session.clone();
        self.ctx.reply(&session, Op::MoveTo(req)).await
    }

    async fn follow(
        &self,
        request: Request<FollowRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        require_npc(&req.npc_id)?;
        let session = req.session.clone();
        self.ctx.reply(&session, Op::Follow(req)).await
    }

    async fn attack_target(
        &self,
        request: Request<AttackTargetRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        require_npc(&req.npc_id)?;
        let session = req.session.clone();
        self.ctx.reply(&session, Op::AttackTarget(req)).await
    }

    async fn look_at(
        &self,
        request: Request<LookAtRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        require_npc(&req.npc_id)?;
        if req.target.is_none() {
            return Err(Status::invalid_argument(
                "LookAt exige `position` ou `entity_id`",
            ));
        }
        let session = req.session.clone();
        self.ctx.reply(&session, Op::LookAt(req)).await
    }

    async fn play_animation(
        &self,
        request: Request<PlayAnimationRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        require_npc(&req.npc_id)?;
        if req.animation.trim().is_empty() {
            return Err(Status::invalid_argument("PlayAnimation exige `animation`"));
        }
        let session = req.session.clone();
        self.ctx.reply(&session, Op::PlayAnimation(req)).await
    }

    async fn say(&self, request: Request<SayRequest>) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        require_npc(&req.npc_id)?;
        if req.text.is_empty() {
            return Err(Status::invalid_argument("Say exige `text`"));
        }
        let session = req.session.clone();
        self.ctx.reply(&session, Op::Say(req)).await
    }
}
