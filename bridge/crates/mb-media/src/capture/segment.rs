//! Segmentação dos clipes de áudio (CONTRACTS §15), lógica pura sobre PCM s16 intercalado.
//!
//! * **FIXED**: clipes de exatamente `clip_ms` (o resto, ao parar, vira um clipe `stop` se tiver
//!   pelo menos `min_clip_ms`).
//! * **SILENCE**: energia RMS em janelas de 20 ms comparada com `threshold_db` (dBFS). Abre o
//!   clipe na primeira janela acima do limiar, levando junto ~100 ms anteriores (*pre-roll*, para
//!   não cortar a primeira sílaba); fecha depois de `silence_ms` abaixo do limiar (motivo
//!   `silence`, mantendo ~100 ms de silêncio no fim) ou ao atingir `clip_ms` (motivo `max`).
//!   Clipes cujo trecho com som (da primeira à última janela acima do limiar) dura menos que
//!   `min_clip_ms` são descartados.

#![cfg_attr(not(windows), allow(dead_code))]

use std::collections::VecDeque;

/// Janela de análise.
pub(crate) const WINDOW_MS: u32 = 20;
/// Áudio guardado antes do início do som.
pub(crate) const PRE_ROLL_MS: u32 = 100;
/// Silêncio mantido depois do fim do som (clipes fechados por silêncio).
pub(crate) const POST_ROLL_MS: u32 = 100;
/// Piso de nível (silêncio digital).
pub(crate) const SILENCE_FLOOR_DB: f32 = -120.0;

/// Modo de corte.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum ClipMode {
    Fixed,
    Silence,
}

/// Parâmetros já validados (veja `settings::audio_clip_settings`).
#[derive(Debug, Clone, Copy, PartialEq)]
pub(crate) struct SegmentConfig {
    pub mode: ClipMode,
    /// FIXED: duração de cada clipe; SILENCE: duração máxima.
    pub clip_ms: u32,
    pub silence_ms: u32,
    pub threshold_db: f32,
    pub min_clip_ms: u32,
}

/// Motivo do fechamento (`reason` do evento `media.audio_clip`).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum CloseReason {
    Fixed,
    Silence,
    Max,
    Stop,
}

impl CloseReason {
    pub(crate) fn as_str(self) -> &'static str {
        match self {
            CloseReason::Fixed => "fixed",
            CloseReason::Silence => "silence",
            CloseReason::Max => "max",
            CloseReason::Stop => "stop",
        }
    }
}

/// Clipe pronto para virar WAV.
#[derive(Debug, Clone, PartialEq)]
pub(crate) struct AudioClip {
    /// PCM s16 intercalado.
    pub samples: Vec<i16>,
    pub reason: CloseReason,
    /// Quadro (amostra por canal) do início do clipe desde o começo da captura.
    pub start_frame: u64,
    pub sample_rate: u32,
    pub channels: u16,
}

impl AudioClip {
    pub(crate) fn frames(&self) -> u64 {
        self.samples.len() as u64 / self.channels.max(1) as u64
    }

    pub(crate) fn duration_ms(&self) -> u64 {
        self.frames() * 1000 / self.sample_rate.max(1) as u64
    }
}

fn to_db(x: f64) -> f32 {
    if x <= 0.0 {
        SILENCE_FLOOR_DB
    } else {
        ((20.0 * x.log10()) as f32).max(SILENCE_FLOOR_DB)
    }
}

/// Nível RMS em dBFS.
pub(crate) fn rms_db(samples: &[i16]) -> f32 {
    if samples.is_empty() {
        return SILENCE_FLOOR_DB;
    }
    let sum: f64 = samples.iter().map(|&s| (s as f64) * (s as f64)).sum();
    to_db((sum / samples.len() as f64).sqrt() / 32768.0)
}

/// (RMS, pico) em dBFS.
pub(crate) fn level_db(samples: &[i16]) -> (f32, f32) {
    let peak = samples
        .iter()
        .map(|&s| (s as i32).unsigned_abs())
        .max()
        .unwrap_or(0);
    let peak_db = if samples.is_empty() {
        SILENCE_FLOOR_DB
    } else {
        to_db(peak as f64 / 32768.0)
    };
    (rms_db(samples), peak_db)
}

/// Segmentador incremental: alimente com [`Segmenter::push`] e, ao parar, chame
/// [`Segmenter::finish`].
pub(crate) struct Segmenter {
    cfg: SegmentConfig,
    sample_rate: u32,
    channels: usize,
    /// Amostras (todas as faixas) por janela de 20 ms.
    window_len: usize,
    /// Amostras máximas por clipe.
    clip_len: usize,
    post_roll_len: usize,
    preroll_windows: usize,
    /// Amostras já consumidas (janelas completas no SILENCE; tudo no FIXED).
    samples_seen: u64,
    /// SILENCE: resto que ainda não completa uma janela.
    pending: Vec<i16>,
    current: Vec<i16>,
    current_start: u64,
    active: bool,
    preroll: VecDeque<Vec<i16>>,
    silent_ms: u32,
    first_loud: usize,
    last_loud_end: usize,
}

impl Segmenter {
    pub(crate) fn new(cfg: SegmentConfig, sample_rate: u32, channels: u16) -> Self {
        let ch = channels.max(1) as usize;
        let rate = sample_rate.max(1) as u64;
        let frames_for = |ms: u32| ((rate * ms as u64) / 1000).max(1) as usize;
        Segmenter {
            cfg,
            sample_rate: sample_rate.max(1),
            channels: ch,
            window_len: frames_for(WINDOW_MS) * ch,
            clip_len: frames_for(cfg.clip_ms) * ch,
            post_roll_len: frames_for(POST_ROLL_MS) * ch,
            preroll_windows: (PRE_ROLL_MS / WINDOW_MS) as usize,
            samples_seen: 0,
            pending: Vec::new(),
            current: Vec::new(),
            current_start: 0,
            active: false,
            preroll: VecDeque::new(),
            silent_ms: 0,
            first_loud: 0,
            last_loud_end: 0,
        }
    }

    /// Acrescenta PCM (quadros completos) e devolve os clipes que fecharam.
    pub(crate) fn push(&mut self, samples: &[i16]) -> Vec<AudioClip> {
        let mut out = Vec::new();
        match self.cfg.mode {
            ClipMode::Fixed => {
                let mut rest = samples;
                while !rest.is_empty() {
                    if self.current.is_empty() {
                        self.current_start = self.samples_seen / self.channels as u64;
                    }
                    let room = self.clip_len.saturating_sub(self.current.len()).max(1);
                    let take = room.min(rest.len());
                    self.current.extend_from_slice(&rest[..take]);
                    self.samples_seen += take as u64;
                    rest = &rest[take..];
                    if self.current.len() >= self.clip_len {
                        let samples = std::mem::take(&mut self.current);
                        out.push(self.make_clip(samples, CloseReason::Fixed));
                    }
                }
            }
            ClipMode::Silence => {
                self.pending.extend_from_slice(samples);
                let mut offset = 0;
                while self.pending.len() - offset >= self.window_len {
                    let window = self.pending[offset..offset + self.window_len].to_vec();
                    offset += self.window_len;
                    if let Some(clip) = self.process_window(window) {
                        out.push(clip);
                    }
                }
                self.pending.drain(..offset);
            }
        }
        out
    }

    /// Fecha o clipe em andamento (motivo `stop`), se houver um que valha a pena.
    pub(crate) fn finish(&mut self) -> Option<AudioClip> {
        match self.cfg.mode {
            ClipMode::Fixed => {
                let samples = std::mem::take(&mut self.current);
                if samples.is_empty() {
                    return None;
                }
                let clip = self.make_clip(samples, CloseReason::Stop);
                (clip.duration_ms() >= self.cfg.min_clip_ms as u64).then_some(clip)
            }
            ClipMode::Silence => {
                let rest = std::mem::take(&mut self.pending);
                if !self.active {
                    self.preroll.clear();
                    return None;
                }
                self.current.extend_from_slice(&rest);
                self.close(CloseReason::Stop)
            }
        }
    }

    fn make_clip(&self, samples: Vec<i16>, reason: CloseReason) -> AudioClip {
        AudioClip {
            samples,
            reason,
            start_frame: self.current_start,
            sample_rate: self.sample_rate,
            channels: self.channels as u16,
        }
    }

    fn process_window(&mut self, w: Vec<i16>) -> Option<AudioClip> {
        let start = self.samples_seen;
        self.samples_seen += w.len() as u64;
        let loud = rms_db(&w) >= self.cfg.threshold_db;
        if !self.active {
            if loud {
                self.active = true;
                let pre: usize = self.preroll.iter().map(Vec::len).sum();
                self.current_start = start.saturating_sub(pre as u64) / self.channels as u64;
                self.current.clear();
                for p in self.preroll.drain(..) {
                    self.current.extend_from_slice(&p);
                }
                self.first_loud = self.current.len();
                self.current.extend_from_slice(&w);
                self.last_loud_end = self.current.len();
                self.silent_ms = 0;
                if self.current.len() >= self.clip_len {
                    return self.close(CloseReason::Max);
                }
            } else {
                self.preroll.push_back(w);
                while self.preroll.len() > self.preroll_windows {
                    self.preroll.pop_front();
                }
            }
            return None;
        }
        self.current.extend_from_slice(&w);
        if loud {
            self.silent_ms = 0;
            self.last_loud_end = self.current.len();
        } else {
            self.silent_ms += WINDOW_MS;
        }
        if self.silent_ms >= self.cfg.silence_ms {
            return self.close(CloseReason::Silence);
        }
        if self.current.len() >= self.clip_len {
            return self.close(CloseReason::Max);
        }
        None
    }

    fn close(&mut self, reason: CloseReason) -> Option<AudioClip> {
        let mut samples = std::mem::take(&mut self.current);
        self.active = false;
        self.silent_ms = 0;
        self.preroll.clear();
        if reason == CloseReason::Silence {
            let keep = (self.last_loud_end + self.post_roll_len).min(samples.len());
            samples.truncate(keep);
        }
        let voiced = self.last_loud_end.saturating_sub(self.first_loud) / self.channels;
        let voiced_ms = voiced as u64 * 1000 / self.sample_rate as u64;
        if voiced_ms < self.cfg.min_clip_ms as u64 {
            return None;
        }
        Some(self.make_clip(samples, reason))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const RATE: u32 = 48_000;

    fn tone(ms: u32, channels: u16) -> Vec<i16> {
        let frames = (RATE as u64 * ms as u64 / 1000) as usize;
        let mut v = Vec::with_capacity(frames * channels as usize);
        for i in 0..frames {
            let t = i as f64 / RATE as f64;
            let s = (16_000.0 * (2.0 * std::f64::consts::PI * 440.0 * t).sin()) as i16;
            for _ in 0..channels {
                v.push(s);
            }
        }
        v
    }

    fn silence(ms: u32, channels: u16) -> Vec<i16> {
        vec![0; (RATE as u64 * ms as u64 / 1000) as usize * channels as usize]
    }

    fn silence_cfg() -> SegmentConfig {
        SegmentConfig {
            mode: ClipMode::Silence,
            clip_ms: 15_000,
            silence_ms: 300,
            threshold_db: -45.0,
            min_clip_ms: 250,
        }
    }

    /// Empurra em pedaços de tamanho estranho (múltiplos do número de canais).
    fn feed(seg: &mut Segmenter, pcm: &[i16], chunk: usize) -> Vec<AudioClip> {
        let mut out = Vec::new();
        for c in pcm.chunks(chunk) {
            out.extend(seg.push(c));
        }
        out
    }

    #[test]
    fn levels() {
        let square: Vec<i16> = (0..960)
            .map(|i| if i % 2 == 0 { 32767 } else { -32767 })
            .collect();
        let (rms, peak) = level_db(&square);
        assert!(rms > -0.01 && rms <= 0.0, "rms {rms}");
        assert!(peak > -0.01 && peak <= 0.0, "peak {peak}");
        assert_eq!(level_db(&[0; 100]), (SILENCE_FLOOR_DB, SILENCE_FLOOR_DB));
        assert_eq!(level_db(&[]), (SILENCE_FLOOR_DB, SILENCE_FLOOR_DB));
        let t = rms_db(&tone(100, 1));
        assert!((t + 9.2).abs() < 0.3, "tom a -9,2 dBFS, medido {t}");
    }

    #[test]
    fn tone_then_silence_makes_one_clip_with_post_roll() {
        let mut pcm = tone(500, 1);
        pcm.extend(silence(1000, 1));
        let mut seg = Segmenter::new(silence_cfg(), RATE, 1);
        let clips = feed(&mut seg, &pcm, 777);
        assert_eq!(clips.len(), 1);
        let c = &clips[0];
        assert_eq!(c.reason, CloseReason::Silence);
        assert_eq!(c.start_frame, 0);
        assert_eq!(c.duration_ms(), 600); // 500 ms de som + 100 ms de pós-silêncio
        assert!(seg.finish().is_none());
    }

    #[test]
    fn two_utterances_keep_pre_roll() {
        let mut pcm = silence(300, 1);
        pcm.extend(tone(400, 1));
        pcm.extend(silence(500, 1));
        pcm.extend(tone(400, 1));
        pcm.extend(silence(500, 1));
        let mut seg = Segmenter::new(silence_cfg(), RATE, 1);
        let clips = feed(&mut seg, &pcm, 1000);
        assert_eq!(clips.len(), 2);
        // 100 ms antes + 400 ms de som + 100 ms depois
        assert_eq!(clips[0].duration_ms(), 600);
        assert_eq!(clips[1].duration_ms(), 600);
        // começa 100 ms antes do som (300 ms - 100 ms)
        assert_eq!(clips[0].start_frame, 200 * 48);
        // segundo som em 300 + 400 + 500 = 1200 ms; menos 100 ms de pre-roll
        assert_eq!(clips[1].start_frame, 1100 * 48);
        // o começo do clipe é o pre-roll em silêncio
        assert!(clips[0].samples[..4800].iter().all(|&s| s == 0));
        assert!(clips.iter().all(|c| c.reason == CloseReason::Silence));
    }

    #[test]
    fn short_blip_is_dropped() {
        let mut pcm = silence(200, 1);
        pcm.extend(tone(100, 1));
        pcm.extend(silence(600, 1));
        let mut seg = Segmenter::new(silence_cfg(), RATE, 1);
        assert!(feed(&mut seg, &pcm, 4096).is_empty());
        assert!(seg.finish().is_none());
    }

    #[test]
    fn continuous_sound_splits_at_max_and_stop_flushes() {
        let cfg = SegmentConfig {
            clip_ms: 1000,
            ..silence_cfg()
        };
        let pcm = tone(2500, 1);
        let mut seg = Segmenter::new(cfg, RATE, 1);
        let clips = feed(&mut seg, &pcm, 777);
        assert_eq!(clips.len(), 2);
        assert!(clips.iter().all(|c| c.reason == CloseReason::Max));
        assert_eq!(clips[0].duration_ms(), 1000);
        assert_eq!(clips[1].duration_ms(), 1000);
        assert_eq!(clips[1].start_frame, 48_000);
        let last = seg.finish().expect("resto ao parar");
        assert_eq!(last.reason, CloseReason::Stop);
        assert_eq!(last.duration_ms(), 500);
        assert_eq!(last.start_frame, 96_000);
    }

    #[test]
    fn stereo_silence_mode() {
        let mut pcm = tone(500, 2);
        pcm.extend(silence(1000, 2));
        let mut seg = Segmenter::new(silence_cfg(), RATE, 2);
        let clips = feed(&mut seg, &pcm, 2 * 333);
        assert_eq!(clips.len(), 1);
        assert_eq!(clips[0].channels, 2);
        assert_eq!(clips[0].samples.len(), 600 * 48 * 2);
        assert_eq!(clips[0].duration_ms(), 600);
    }

    #[test]
    fn fixed_mode_exact_clips_and_remainder() {
        let cfg = SegmentConfig {
            mode: ClipMode::Fixed,
            clip_ms: 3000,
            ..silence_cfg()
        };
        let mut pcm = tone(3500, 1);
        pcm.extend(silence(3500, 1));
        let mut seg = Segmenter::new(cfg, RATE, 1);
        let clips = feed(&mut seg, &pcm, 1234);
        assert_eq!(clips.len(), 2);
        assert!(clips.iter().all(|c| c.reason == CloseReason::Fixed));
        assert!(clips.iter().all(|c| c.samples.len() == 144_000));
        assert_eq!(clips[0].start_frame, 0);
        assert_eq!(clips[1].start_frame, 144_000);
        let rest = seg.finish().expect("1 s restante");
        assert_eq!(rest.reason, CloseReason::Stop);
        assert_eq!(rest.duration_ms(), 1000);
        assert_eq!(rest.start_frame, 288_000);
    }

    #[test]
    fn fixed_mode_drops_tiny_remainder() {
        let cfg = SegmentConfig {
            mode: ClipMode::Fixed,
            clip_ms: 3000,
            ..silence_cfg()
        };
        let mut seg = Segmenter::new(cfg, RATE, 1);
        assert!(seg.push(&tone(100, 1)).is_empty());
        assert!(seg.finish().is_none());
    }

    #[test]
    fn reasons_as_str() {
        assert_eq!(CloseReason::Fixed.as_str(), "fixed");
        assert_eq!(CloseReason::Silence.as_str(), "silence");
        assert_eq!(CloseReason::Max.as_str(), "max");
        assert_eq!(CloseReason::Stop.as_str(), "stop");
    }
}
