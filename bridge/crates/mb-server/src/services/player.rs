//! `Player`: protagonista.

use mb_proto::v1::command::Op;
use mb_proto::v1::player_server::Player;
use mb_proto::v1::{
    AttackRequest, ChatRequest, CommandReply, GetInventoryRequest, GetPlayersRequest,
    GetPlayersResponse, InventoryState, JumpRequest, LookRequest, PlayerTaskRequest,
    SelectSlotRequest, SetMovementRequest, SwapHandsRequest, TeleportRequest, UseItemRequest,
};
use tonic::{Request, Response, Status};

use crate::context::ControlContext;
use crate::payload;

/// Serviço `Player`.
#[derive(Debug, Clone)]
pub struct PlayerService {
    ctx: ControlContext,
}

impl PlayerService {
    /// Cria o serviço.
    pub fn new(ctx: ControlContext) -> Self {
        Self { ctx }
    }
}

#[tonic::async_trait]
impl Player for PlayerService {
    async fn get_players(
        &self,
        request: Request<GetPlayersRequest>,
    ) -> Result<Response<GetPlayersResponse>, Status> {
        let req = request.into_inner();
        let session = req.session.clone();
        let result = self.ctx.run(&session, Op::GetPlayers(req)).await?;
        Ok(Response::new(payload::players(result)?))
    }

    async fn set_movement(
        &self,
        request: Request<SetMovementRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        if !req.forward.is_finite() || !req.strafe.is_finite() {
            return Err(Status::invalid_argument(
                "forward/strafe devem ser números finitos",
            ));
        }
        let session = req.session.clone();
        self.ctx.reply(&session, Op::SetMovement(req)).await
    }

    async fn look(&self, request: Request<LookRequest>) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        if req.target.is_none() {
            return Err(Status::invalid_argument(
                "Look exige um alvo: rotation, delta, position ou entity_id",
            ));
        }
        let session = req.session.clone();
        self.ctx.reply(&session, Op::Look(req)).await
    }

    async fn jump(&self, request: Request<JumpRequest>) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        let session = req.session.clone();
        self.ctx.reply(&session, Op::Jump(req)).await
    }

    async fn teleport(
        &self,
        request: Request<TeleportRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        if req.position.is_none() {
            return Err(Status::invalid_argument("Teleport exige `position`"));
        }
        let session = req.session.clone();
        self.ctx.reply(&session, Op::Teleport(req)).await
    }

    async fn use_item(
        &self,
        request: Request<UseItemRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        let session = req.session.clone();
        self.ctx.reply(&session, Op::UseItem(req)).await
    }

    async fn attack(
        &self,
        request: Request<AttackRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        let session = req.session.clone();
        self.ctx.reply(&session, Op::Attack(req)).await
    }

    async fn chat(&self, request: Request<ChatRequest>) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        if req.message.is_empty() {
            return Err(Status::invalid_argument("Chat exige `message`"));
        }
        let session = req.session.clone();
        self.ctx.reply(&session, Op::Chat(req)).await
    }

    async fn get_inventory(
        &self,
        request: Request<GetInventoryRequest>,
    ) -> Result<Response<InventoryState>, Status> {
        let req = request.into_inner();
        let session = req.session.clone();
        let result = self.ctx.run(&session, Op::GetInventory(req)).await?;
        Ok(Response::new(payload::inventory(result)?))
    }

    async fn select_slot(
        &self,
        request: Request<SelectSlotRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        if req.slot < 0 {
            return Err(Status::invalid_argument("SelectSlot exige `slot` >= 0"));
        }
        let session = req.session.clone();
        self.ctx.reply(&session, Op::SelectSlot(req)).await
    }

    async fn swap_hands(
        &self,
        request: Request<SwapHandsRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        let session = req.session.clone();
        self.ctx.reply(&session, Op::SwapHands(req)).await
    }

    /// Protocolo 1.7: piloto automático do protagonista. A capacidade e o lado dependem da ação
    /// (`player.autopilot` ou `player.tasks`; o `stop` vai a todos os lados que declaram uma
    /// delas); a validação genérica fica em [`super::player_task::validate`].
    async fn task(
        &self,
        request: Request<PlayerTaskRequest>,
    ) -> Result<Response<CommandReply>, Status> {
        let req = request.into_inner();
        super::player_task::validate(&req)?;
        let session = req.session.clone();
        self.ctx.reply(&session, Op::PlayerTask(req)).await
    }
}
