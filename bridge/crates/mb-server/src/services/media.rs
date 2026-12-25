//! `Media`: captura de tela e áudio para memória compartilhada e ferramentas de mídia (prints,
//! clipes de áudio/vídeo, replay — CONTRACTS §15), via `mb-media`.
//!
//! Quando o pedido traz `session`, o `process_id` da sessão (`SessionInfo`) vai como
//! `target_pid` para o `mb-media` (captura da janela/áudio do jogo). Nas ferramentas, `session`
//! vazio sem outro alvo usa a única sessão aberta (se houver exatamente uma, com processo
//! conhecido) — no print e no vídeo, só se a captura de tela não estiver ativa (aí o alvo dela
//! tem prioridade). Os eventos `media.*` são repassados ao barramento do core
//! ([`super::media_events`]).

use mb_proto::v1::media_server::Media as MediaRpc;
use mb_proto::v1::{
    CaptureFrameRequest, CaptureFrameResponse, CaptureScreenshotRequest, GetMediaStatusRequest,
    GetMediaToolsStatusRequest, MediaFile, MediaStatus, MediaToolsStatus, SaveReplayRequest,
    Screenshot, StartAudioCaptureRequest, StartAudioClipsRequest, StartScreenCaptureRequest,
    StartVideoClipsRequest, StopAudioCaptureRequest, StopAudioClipsRequest,
    StopScreenCaptureRequest, StopVideoClipsRequest,
};
use tonic::{Request, Response, Status};

use super::media_events::ensure_forwarder;
use crate::context::ControlContext;
use crate::status::status_from_media;

/// Serviço `Media`.
#[derive(Debug, Clone)]
pub struct MediaService {
    ctx: ControlContext,
}

impl MediaService {
    /// Cria o serviço (e o repasse dos eventos `media.*` para o core, uma vez por mídia).
    pub fn new(ctx: ControlContext) -> Self {
        ensure_forwarder(&ctx);
        Self { ctx }
    }

    /// A única sessão aberta, se tiver processo conhecido: `(id, process_id)`.
    fn implicit_session(&self) -> Option<(String, u32)> {
        let info = self.ctx.core.session_info("").ok()?;
        (info.process_id != 0).then_some((info.id, info.process_id))
    }

    /// `target_pid` de uma ferramenta de imagem (print/vídeo). Sem alvo nenhum e sem captura de
    /// tela ativa, usa a única sessão (preenchendo `session`).
    fn image_tool_target(
        &self,
        session: &mut String,
        process_id: u32,
        window_title: &str,
        monitor_index: u32,
        screen_active: bool,
    ) -> Result<Option<u32>, Status> {
        let target_pid = self.ctx.target_pid(session)?;
        let untargeted = session.trim().is_empty()
            && process_id == 0
            && window_title.trim().is_empty()
            && monitor_index == 0;
        if untargeted && !screen_active {
            if let Some((id, pid)) = self.implicit_session() {
                *session = id;
                return Ok(Some(pid));
            }
        }
        Ok(target_pid)
    }
}

#[tonic::async_trait]
impl MediaRpc for MediaService {
    async fn start_screen_capture(
        &self,
        request: Request<StartScreenCaptureRequest>,
    ) -> Result<Response<MediaStatus>, Status> {
        let media = self.ctx.media()?;
        let req = request.into_inner();
        let target_pid = self.ctx.target_pid(&req.session)?;
        let status = media
            .start_screen_capture(req, target_pid)
            .await
            .map_err(status_from_media)?;
        Ok(Response::new(status))
    }

    async fn stop_screen_capture(
        &self,
        _request: Request<StopScreenCaptureRequest>,
    ) -> Result<Response<MediaStatus>, Status> {
        let media = self.ctx.media()?;
        let status = media
            .stop_screen_capture()
            .await
            .map_err(status_from_media)?;
        Ok(Response::new(status))
    }

    async fn capture_frame(
        &self,
        request: Request<CaptureFrameRequest>,
    ) -> Result<Response<CaptureFrameResponse>, Status> {
        let media = self.ctx.media()?;
        let frame = media
            .capture_frame(request.into_inner())
            .await
            .map_err(status_from_media)?;
        Ok(Response::new(frame))
    }

    async fn start_audio_capture(
        &self,
        request: Request<StartAudioCaptureRequest>,
    ) -> Result<Response<MediaStatus>, Status> {
        let media = self.ctx.media()?;
        let req = request.into_inner();
        let target_pid = self.ctx.target_pid(&req.session)?;
        let status = media
            .start_audio_capture(req, target_pid)
            .await
            .map_err(status_from_media)?;
        Ok(Response::new(status))
    }

    async fn stop_audio_capture(
        &self,
        _request: Request<StopAudioCaptureRequest>,
    ) -> Result<Response<MediaStatus>, Status> {
        let media = self.ctx.media()?;
        let status = media
            .stop_audio_capture()
            .await
            .map_err(status_from_media)?;
        Ok(Response::new(status))
    }

    async fn get_media_status(
        &self,
        _request: Request<GetMediaStatusRequest>,
    ) -> Result<Response<MediaStatus>, Status> {
        let media = self.ctx.media()?;
        Ok(Response::new(media.media_status()))
    }

    async fn capture_screenshot(
        &self,
        request: Request<CaptureScreenshotRequest>,
    ) -> Result<Response<Screenshot>, Status> {
        let media = self.ctx.media()?;
        let mut req = request.into_inner();
        let screen_active = media.media_status().screen_active;
        let (process_id, monitor_index) = (req.process_id, req.monitor_index);
        let window_title = req.window_title.clone();
        let target_pid = self.image_tool_target(
            &mut req.session,
            process_id,
            &window_title,
            monitor_index,
            screen_active,
        )?;
        let shot = media
            .capture_screenshot(req, target_pid)
            .await
            .map_err(status_from_media)?;
        Ok(Response::new(shot))
    }

    async fn start_audio_clips(
        &self,
        request: Request<StartAudioClipsRequest>,
    ) -> Result<Response<MediaToolsStatus>, Status> {
        let media = self.ctx.media()?;
        let mut req = request.into_inner();
        let mut target_pid = self.ctx.target_pid(&req.session)?;
        if req.session.trim().is_empty() && req.process_id == 0 && !req.system_audio {
            if let Some((id, pid)) = self.implicit_session() {
                req.session = id;
                target_pid = Some(pid);
            }
        }
        let status = media
            .start_audio_clips(req, target_pid)
            .await
            .map_err(status_from_media)?;
        Ok(Response::new(status))
    }

    async fn stop_audio_clips(
        &self,
        _request: Request<StopAudioClipsRequest>,
    ) -> Result<Response<MediaToolsStatus>, Status> {
        let media = self.ctx.media()?;
        let status = media.stop_audio_clips().await.map_err(status_from_media)?;
        Ok(Response::new(status))
    }

    async fn start_video_clips(
        &self,
        request: Request<StartVideoClipsRequest>,
    ) -> Result<Response<MediaToolsStatus>, Status> {
        let media = self.ctx.media()?;
        let mut req = request.into_inner();
        let screen_active = media.media_status().screen_active;
        let (process_id, monitor_index) = (req.process_id, req.monitor_index);
        let window_title = req.window_title.clone();
        let target_pid = self.image_tool_target(
            &mut req.session,
            process_id,
            &window_title,
            monitor_index,
            screen_active,
        )?;
        let status = media
            .start_video_clips(req, target_pid)
            .await
            .map_err(status_from_media)?;
        Ok(Response::new(status))
    }

    async fn stop_video_clips(
        &self,
        _request: Request<StopVideoClipsRequest>,
    ) -> Result<Response<MediaToolsStatus>, Status> {
        let media = self.ctx.media()?;
        let status = media.stop_video_clips().await.map_err(status_from_media)?;
        Ok(Response::new(status))
    }

    async fn save_replay(
        &self,
        request: Request<SaveReplayRequest>,
    ) -> Result<Response<MediaFile>, Status> {
        let media = self.ctx.media()?;
        let file = media
            .save_replay(request.into_inner())
            .await
            .map_err(status_from_media)?;
        Ok(Response::new(file))
    }

    async fn get_media_tools_status(
        &self,
        _request: Request<GetMediaToolsStatusRequest>,
    ) -> Result<Response<MediaToolsStatus>, Status> {
        let media = self.ctx.media()?;
        Ok(Response::new(media.media_tools_status()))
    }
}
