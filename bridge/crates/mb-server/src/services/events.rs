//! `Events.Subscribe`: stream de eventos filtrado.

use mb_core::EventFilter;
use mb_proto::v1::events_server::Events;
use mb_proto::v1::{Event, SubscribeRequest};
use tokio::sync::mpsc;
use tokio_stream::wrappers::ReceiverStream;
use tonic::{Request, Response, Status};
use tracing::debug;

use crate::context::ControlContext;

/// Eventos em trânsito por assinante antes de aplicar contrapressão.
const STREAM_BUFFER: usize = 1024;

/// Serviço `Events`.
#[derive(Debug, Clone)]
pub struct EventsService {
    ctx: ControlContext,
}

impl EventsService {
    /// Cria o serviço.
    pub fn new(ctx: ControlContext) -> Self {
        Self { ctx }
    }
}

#[tonic::async_trait]
impl Events for EventsService {
    type SubscribeStream = ReceiverStream<Result<Event, Status>>;

    async fn subscribe(
        &self,
        request: Request<SubscribeRequest>,
    ) -> Result<Response<Self::SubscribeStream>, Status> {
        let req = request.into_inner();
        let filter = EventFilter::from_request(&req);
        debug!(?filter, "nova assinatura de eventos");
        let mut subscription = self.ctx.core.events().subscribe(filter);
        let shutdown = self.ctx.shutdown_token().clone();
        let (tx, rx) = mpsc::channel(STREAM_BUFFER);
        tokio::spawn(async move {
            loop {
                tokio::select! {
                    _ = shutdown.cancelled() => break,
                    _ = tx.closed() => break,
                    ev = subscription.recv() => match ev {
                        Some(ev) => {
                            if tx.send(Ok(ev)).await.is_err() {
                                break;
                            }
                        }
                        None => break,
                    },
                }
            }
            debug!("assinatura de eventos encerrada");
        });
        Ok(Response::new(ReceiverStream::new(rx)))
    }
}
