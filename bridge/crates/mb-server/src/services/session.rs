//! `Session`: ListSessions, GetCapabilities, Ping.

use mb_proto::time::now_unix_us;
use mb_proto::v1::session_server::Session;
use mb_proto::v1::{
    GetCapabilitiesRequest, GetCapabilitiesResponse, ListSessionsRequest, ListSessionsResponse,
    PingRequest, PingResponse,
};
use tonic::{Request, Response, Status};

use crate::context::ControlContext;
use crate::status::status_from_core;

/// Serviço `Session`.
#[derive(Debug, Clone)]
pub struct SessionService {
    ctx: ControlContext,
}

impl SessionService {
    /// Cria o serviço.
    pub fn new(ctx: ControlContext) -> Self {
        Self { ctx }
    }
}

#[tonic::async_trait]
impl Session for SessionService {
    async fn list_sessions(
        &self,
        _request: Request<ListSessionsRequest>,
    ) -> Result<Response<ListSessionsResponse>, Status> {
        Ok(Response::new(ListSessionsResponse {
            sessions: self.ctx.core.list_sessions(),
        }))
    }

    /// Capacidades da sessão + do bridge. Com `session` vazio e nenhuma sessão
    /// conectada, devolve só as capacidades do bridge (input/mídia funcionam sem jogo).
    async fn get_capabilities(
        &self,
        request: Request<GetCapabilitiesRequest>,
    ) -> Result<Response<GetCapabilitiesResponse>, Status> {
        let req = request.into_inner();
        let (session, mut capabilities) =
            if req.session.trim().is_empty() && self.ctx.core.session_count() == 0 {
                (String::new(), Vec::new())
            } else {
                let info = self
                    .ctx
                    .core
                    .session_info(&req.session)
                    .map_err(status_from_core)?;
                (info.id, info.capabilities)
            };
        if let Some(media) = &self.ctx.media {
            for cap in media.capabilities() {
                if !capabilities.iter().any(|c| c.name == cap.name) {
                    capabilities.push(cap);
                }
            }
        }
        Ok(Response::new(GetCapabilitiesResponse {
            session,
            capabilities,
        }))
    }

    /// Sem `session`: responde direto (RTT host ↔ bridge). Com `session`: `LinkPing`
    /// até o jogo e devolve o RTT bridge ↔ jogo em `link_rtt_us`.
    async fn ping(&self, request: Request<PingRequest>) -> Result<Response<PingResponse>, Status> {
        let req = request.into_inner();
        if req.session.trim().is_empty() {
            return Ok(Response::new(PingResponse {
                client_time_us: req.client_time_us,
                bridge_time_us: now_unix_us(),
                link_rtt_us: 0,
                session: String::new(),
                payload: req.payload,
            }));
        }
        let (session, rtt) = self
            .ctx
            .core
            .ping(&req.session)
            .await
            .map_err(status_from_core)?;
        Ok(Response::new(PingResponse {
            client_time_us: req.client_time_us,
            bridge_time_us: now_unix_us(),
            link_rtt_us: i64::try_from(rtt.as_micros()).unwrap_or(i64::MAX).max(1),
            session,
            payload: req.payload,
        }))
    }
}
