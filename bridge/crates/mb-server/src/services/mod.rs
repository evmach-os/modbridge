//! Implementações dos serviços gRPC de `control.proto`.

mod companion;
mod coop;
mod events;
mod input;
mod listening;
mod media;
mod media_events;
mod npc;
mod perception;
mod player;
mod player_task;
mod session;
mod vr;
mod world;

pub use companion::CompanionService;
pub use coop::CoopService;
pub use events::EventsService;
pub use input::InputService;
pub use listening::ListeningService;
pub use media::MediaService;
pub use npc::NpcService;
pub use perception::PerceptionService;
pub use player::PlayerService;
pub use session::SessionService;
pub use vr::VrService;
pub use world::WorldService;

use mb_proto::v1::companion_server::CompanionServer;
use mb_proto::v1::coop_server::CoopServer;
use mb_proto::v1::events_server::EventsServer;
use mb_proto::v1::input_server::InputServer;
use mb_proto::v1::listening_server::ListeningServer;
use mb_proto::v1::media_server::MediaServer;
use mb_proto::v1::npc_server::NpcServer;
use mb_proto::v1::perception_server::PerceptionServer;
use mb_proto::v1::player_server::PlayerServer;
use mb_proto::v1::session_server::SessionServer;
use mb_proto::v1::vr_server::VrServer;
use mb_proto::v1::world_server::WorldServer;
use tonic::transport::Server;
use tonic::transport::server::Router;

use crate::context::ControlContext;

/// Monta o roteador tonic com todos os serviços do Control API.
pub fn router(ctx: &ControlContext) -> Router {
    Server::builder()
        .add_service(SessionServer::new(SessionService::new(ctx.clone())))
        .add_service(PlayerServer::new(PlayerService::new(ctx.clone())))
        .add_service(WorldServer::new(WorldService::new(ctx.clone())))
        .add_service(NpcServer::new(NpcService::new(ctx.clone())))
        .add_service(CompanionServer::new(CompanionService::new(ctx.clone())))
        .add_service(CoopServer::new(CoopService::new(ctx.clone())))
        .add_service(VrServer::new(VrService::new(ctx.clone())))
        .add_service(PerceptionServer::new(PerceptionService::new(ctx.clone())))
        .add_service(InputServer::new(InputService::new(ctx.clone())))
        .add_service(MediaServer::new(MediaService::new(ctx.clone())))
        .add_service(ListeningServer::new(ListeningService::new(ctx.clone())))
        .add_service(EventsServer::new(EventsService::new(ctx.clone())))
}
