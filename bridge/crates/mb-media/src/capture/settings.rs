//! Validação e padrões dos pedidos das ferramentas de mídia (CONTRACTS §15).

#![cfg_attr(not(windows), allow(dead_code))]

use mb_proto::v1::{
    AudioClipMode, CaptureScreenshotRequest, ImageFormat, StartAudioClipsRequest,
    StartVideoClipsRequest,
};

use super::segment::{ClipMode, SegmentConfig};
use crate::MediaError;

/// Qualidade JPEG padrão.
pub(crate) const DEFAULT_JPEG_QUALITY: u32 = 85;
/// FIXED: duração padrão dos clipes.
pub(crate) const DEFAULT_FIXED_CLIP_MS: u32 = 3_000;
/// SILENCE: duração máxima padrão.
pub(crate) const DEFAULT_SILENCE_MAX_MS: u32 = 15_000;
pub(crate) const DEFAULT_SILENCE_MS: u32 = 300;
pub(crate) const DEFAULT_THRESHOLD_DB: f32 = -45.0;
pub(crate) const DEFAULT_MIN_CLIP_MS: u32 = 250;
const MIN_CLIP_MS: u32 = 250;
const MAX_CLIP_MS: u32 = 600_000;

/// Vídeo: HD por padrão e no máximo.
pub(crate) const VIDEO_MAX_W: u32 = 1280;
pub(crate) const VIDEO_MAX_H: u32 = 720;
pub(crate) const VIDEO_MIN_DIM: u32 = 64;
pub(crate) const VIDEO_DEFAULT_FPS: u32 = 15;
pub(crate) const VIDEO_MAX_FPS: u32 = 15;
pub(crate) const VIDEO_DEFAULT_KBPS: u32 = 4_000;
const VIDEO_MIN_KBPS: u32 = 250;
const VIDEO_MAX_KBPS: u32 = 20_000;
const MAX_CLIP_SECONDS: u32 = 3_600;
const MIN_CLIP_SECONDS: u32 = 2;
pub(crate) const MAX_REPLAY_SECONDS: u32 = 600;

/// Print validado.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) struct ScreenshotSettings {
    pub jpeg: bool,
    pub quality: u32,
    /// 0 = sem limite nesse lado.
    pub max_w: u32,
    pub max_h: u32,
    pub include_data: bool,
    pub save_file: bool,
}

impl ScreenshotSettings {
    pub(crate) fn format_name(&self) -> &'static str {
        if self.jpeg { "jpeg" } else { "png" }
    }

    pub(crate) fn extension(&self) -> &'static str {
        if self.jpeg { "jpg" } else { "png" }
    }
}

/// `include_data = false` e `save_file = false` ao mesmo tempo não teria resultado útil: nesse
/// caso os bytes voltam na resposta.
pub(crate) fn screenshot_settings(
    req: &CaptureScreenshotRequest,
) -> Result<ScreenshotSettings, MediaError> {
    let jpeg = if req.format == ImageFormat::Png as i32 {
        false
    } else if req.format == ImageFormat::Jpeg as i32 {
        true
    } else {
        return Err(MediaError::invalid(format!(
            "format desconhecido ({}); use PNG ou JPEG",
            req.format
        )));
    };
    let quality = match req.jpeg_quality {
        0 => DEFAULT_JPEG_QUALITY,
        q @ 1..=100 => q,
        q => {
            return Err(MediaError::invalid(format!(
                "jpeg_quality deve estar entre 1 e 100 (recebido {q})"
            )));
        }
    };
    for (v, name) in [(req.max_width, "max_width"), (req.max_height, "max_height")] {
        if v != 0 && !(16..=16_384).contains(&v) {
            return Err(MediaError::invalid(format!(
                "{name} deve ser 0 (nativo) ou estar entre 16 e 16384 (recebido {v})"
            )));
        }
    }
    let include_data = req.include_data || !req.save_file;
    Ok(ScreenshotSettings {
        jpeg,
        quality,
        max_w: req.max_width,
        max_h: req.max_height,
        include_data,
        save_file: req.save_file,
    })
}

/// Fonte dos clipes de áudio.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum AudioSource {
    /// Process loopback do jogo (padrão).
    Process(u32),
    /// Loopback do dispositivo de saída padrão (só com `system_audio = true`).
    System,
}

/// Clipes de áudio validados.
#[derive(Debug, Clone, Copy, PartialEq)]
pub(crate) struct AudioClipSettings {
    pub segment: SegmentConfig,
    pub include_data: bool,
    pub source: AudioSource,
}

/// `target_pid`: processo da sessão (preenchido pelo mb-server).
/// Sem `system_audio`, exige um processo: nunca cai para o áudio do sistema sozinho.
pub(crate) fn audio_clip_settings(
    req: &StartAudioClipsRequest,
    target_pid: Option<u32>,
) -> Result<AudioClipSettings, MediaError> {
    let mode = if req.mode == AudioClipMode::Fixed as i32 {
        ClipMode::Fixed
    } else if req.mode == AudioClipMode::Silence as i32 {
        ClipMode::Silence
    } else {
        return Err(MediaError::invalid(format!(
            "mode desconhecido ({}); use FIXED ou SILENCE",
            req.mode
        )));
    };
    let clip_ms = match (req.clip_ms, mode) {
        (0, ClipMode::Fixed) => DEFAULT_FIXED_CLIP_MS,
        (0, ClipMode::Silence) => DEFAULT_SILENCE_MAX_MS,
        (v, _) => v,
    };
    if !(MIN_CLIP_MS..=MAX_CLIP_MS).contains(&clip_ms) {
        return Err(MediaError::invalid(format!(
            "clip_ms deve estar entre {MIN_CLIP_MS} e {MAX_CLIP_MS} (recebido {clip_ms})"
        )));
    }
    let silence_ms = if req.silence_ms == 0 {
        DEFAULT_SILENCE_MS
    } else {
        req.silence_ms
    };
    if !(20..=60_000).contains(&silence_ms) {
        return Err(MediaError::invalid(format!(
            "silence_ms deve estar entre 20 e 60000 (recebido {silence_ms})"
        )));
    }
    let threshold_db = if req.silence_threshold_db == 0.0 {
        DEFAULT_THRESHOLD_DB
    } else {
        req.silence_threshold_db
    };
    if !threshold_db.is_finite() || !(-120.0..0.0).contains(&threshold_db) {
        return Err(MediaError::invalid(format!(
            "silence_threshold_db deve estar entre -120 e 0 dBFS (recebido {threshold_db})"
        )));
    }
    let min_clip_ms = if req.min_clip_ms == 0 {
        DEFAULT_MIN_CLIP_MS
    } else {
        req.min_clip_ms
    };
    if min_clip_ms > clip_ms {
        return Err(MediaError::invalid(format!(
            "min_clip_ms ({min_clip_ms}) não pode passar de clip_ms ({clip_ms})"
        )));
    }
    let source = if req.system_audio {
        AudioSource::System
    } else {
        let pid = if req.process_id > 0 {
            req.process_id
        } else {
            target_pid.unwrap_or(0)
        };
        if pid == 0 {
            return Err(MediaError::invalid(
                "sem processo do jogo para o áudio: informe session (com processo conhecido) ou \
                 process_id; o áudio do sistema todo só com system_audio = true",
            ));
        }
        AudioSource::Process(pid)
    };
    Ok(AudioClipSettings {
        segment: SegmentConfig {
            mode,
            clip_ms,
            silence_ms,
            threshold_db,
            min_clip_ms,
        },
        include_data: req.include_data,
        source,
    })
}

/// Clipes de vídeo validados.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) struct VideoSettings {
    pub max_w: u32,
    pub max_h: u32,
    pub fps: u32,
    pub clip_seconds: u32,
    pub replay_seconds: u32,
    pub include_audio: bool,
    pub bitrate_kbps: u32,
}

pub(crate) fn video_settings(req: &StartVideoClipsRequest) -> Result<VideoSettings, MediaError> {
    let (max_w, max_h) = match (req.max_width, req.max_height) {
        (0, 0) => (VIDEO_MAX_W, VIDEO_MAX_H),
        (0, h) => (VIDEO_MAX_W, h),
        (w, 0) => (w, VIDEO_MAX_H),
        (w, h) => (w, h),
    };
    if max_w > VIDEO_MAX_W || max_h > VIDEO_MAX_H {
        return Err(MediaError::invalid(format!(
            "o vídeo é no máximo {VIDEO_MAX_W}x{VIDEO_MAX_H} (pedido {max_w}x{max_h})"
        )));
    }
    if max_w < VIDEO_MIN_DIM || max_h < VIDEO_MIN_DIM {
        return Err(MediaError::invalid(format!(
            "o vídeo precisa de pelo menos {VIDEO_MIN_DIM}x{VIDEO_MIN_DIM} (pedido {max_w}x{max_h})"
        )));
    }
    let fps = if req.fps == 0 {
        VIDEO_DEFAULT_FPS
    } else {
        req.fps
    };
    if fps > VIDEO_MAX_FPS {
        return Err(MediaError::invalid(format!(
            "fps deve estar entre 1 e {VIDEO_MAX_FPS} (recebido {fps})"
        )));
    }
    if req.clip_seconds == 0 && req.replay_seconds == 0 {
        return Err(MediaError::invalid(
            "informe clip_seconds (clipes contínuos) e/ou replay_seconds (replay buffer)",
        ));
    }
    if req.clip_seconds != 0 && !(MIN_CLIP_SECONDS..=MAX_CLIP_SECONDS).contains(&req.clip_seconds) {
        return Err(MediaError::invalid(format!(
            "clip_seconds deve estar entre {MIN_CLIP_SECONDS} e {MAX_CLIP_SECONDS} (recebido {})",
            req.clip_seconds
        )));
    }
    if req.replay_seconds > MAX_REPLAY_SECONDS {
        return Err(MediaError::invalid(format!(
            "replay_seconds deve ser no máximo {MAX_REPLAY_SECONDS} (recebido {})",
            req.replay_seconds
        )));
    }
    let bitrate_kbps = if req.bitrate_kbps == 0 {
        VIDEO_DEFAULT_KBPS
    } else {
        req.bitrate_kbps
    };
    if !(VIDEO_MIN_KBPS..=VIDEO_MAX_KBPS).contains(&bitrate_kbps) {
        return Err(MediaError::invalid(format!(
            "bitrate_kbps deve estar entre {VIDEO_MIN_KBPS} e {VIDEO_MAX_KBPS} (recebido {bitrate_kbps})"
        )));
    }
    Ok(VideoSettings {
        max_w,
        max_h,
        fps,
        clip_seconds: req.clip_seconds,
        replay_seconds: req.replay_seconds,
        include_audio: req.include_audio,
        bitrate_kbps,
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn screenshot_defaults() {
        let s = screenshot_settings(&CaptureScreenshotRequest::default()).unwrap();
        assert!(!s.jpeg);
        assert_eq!(s.quality, DEFAULT_JPEG_QUALITY);
        assert_eq!((s.max_w, s.max_h), (0, 0));
        // nem arquivo nem bytes pedidos → bytes na resposta
        assert!(s.include_data);
        assert!(!s.save_file);
        assert_eq!(s.extension(), "png");

        let req = CaptureScreenshotRequest {
            format: ImageFormat::Jpeg as i32,
            jpeg_quality: 101,
            ..Default::default()
        };
        assert!(screenshot_settings(&req).is_err());
        let req = CaptureScreenshotRequest {
            format: ImageFormat::Jpeg as i32,
            save_file: true,
            ..Default::default()
        };
        let s = screenshot_settings(&req).unwrap();
        assert!(s.jpeg && s.save_file && !s.include_data);
        assert_eq!(s.format_name(), "jpeg");
        let req = CaptureScreenshotRequest {
            format: 7,
            ..Default::default()
        };
        assert!(screenshot_settings(&req).is_err());
    }

    #[test]
    fn audio_defaults_and_privacy() {
        // sem processo e sem system_audio → erro (nunca cai para o sistema sozinho)
        assert!(audio_clip_settings(&StartAudioClipsRequest::default(), None).is_err());
        let s = audio_clip_settings(&StartAudioClipsRequest::default(), Some(42)).unwrap();
        assert_eq!(s.source, AudioSource::Process(42));
        assert_eq!(s.segment.mode, ClipMode::Fixed);
        assert_eq!(s.segment.clip_ms, DEFAULT_FIXED_CLIP_MS);
        let req = StartAudioClipsRequest {
            process_id: 7,
            mode: AudioClipMode::Silence as i32,
            ..Default::default()
        };
        let s = audio_clip_settings(&req, Some(42)).unwrap();
        assert_eq!(s.source, AudioSource::Process(7));
        assert_eq!(s.segment.mode, ClipMode::Silence);
        assert_eq!(s.segment.clip_ms, DEFAULT_SILENCE_MAX_MS);
        assert_eq!(s.segment.silence_ms, DEFAULT_SILENCE_MS);
        assert_eq!(s.segment.threshold_db, DEFAULT_THRESHOLD_DB);
        assert_eq!(s.segment.min_clip_ms, DEFAULT_MIN_CLIP_MS);
        let req = StartAudioClipsRequest {
            system_audio: true,
            ..Default::default()
        };
        assert_eq!(
            audio_clip_settings(&req, None).unwrap().source,
            AudioSource::System
        );
        let req = StartAudioClipsRequest {
            system_audio: true,
            silence_threshold_db: 3.0,
            ..Default::default()
        };
        assert!(audio_clip_settings(&req, None).is_err());
        let req = StartAudioClipsRequest {
            system_audio: true,
            clip_ms: 100,
            ..Default::default()
        };
        assert!(audio_clip_settings(&req, None).is_err());
    }

    #[test]
    fn video_defaults_and_limits() {
        let req = StartVideoClipsRequest {
            replay_seconds: 30,
            ..Default::default()
        };
        let s = video_settings(&req).unwrap();
        assert_eq!((s.max_w, s.max_h), (1280, 720));
        assert_eq!(s.fps, 15);
        assert_eq!(s.bitrate_kbps, 4000);
        assert!(video_settings(&StartVideoClipsRequest::default()).is_err());
        for bad in [
            StartVideoClipsRequest {
                clip_seconds: 10,
                fps: 30,
                ..Default::default()
            },
            StartVideoClipsRequest {
                clip_seconds: 10,
                max_width: 1920,
                ..Default::default()
            },
            StartVideoClipsRequest {
                clip_seconds: 1,
                ..Default::default()
            },
            StartVideoClipsRequest {
                replay_seconds: 601,
                ..Default::default()
            },
        ] {
            assert!(video_settings(&bad).is_err(), "{bad:?}");
        }
        let req = StartVideoClipsRequest {
            clip_seconds: 10,
            max_width: 640,
            ..Default::default()
        };
        assert_eq!(video_settings(&req).unwrap().max_h, 720);
    }
}
