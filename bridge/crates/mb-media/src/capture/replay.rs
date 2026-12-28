//! Replay buffer e regras dos clipes de vídeo (lógica pura, sem Media Foundation).
//!
//! O anel guarda amostras **já codificadas** (H.264 com flag de keyframe + AAC), com tempos em
//! unidades de 100 ns relativos ao início da sessão de vídeo. Ele sempre começa num keyframe e
//! descarta GOPs inteiros do começo enquanto o resto ainda cobre `max_seconds` (ou enquanto
//! passar do limite de bytes). `select(n)` escolhe o keyframe mais próximo do corte
//! (`fim - n s`): o último keyframe com tempo ≤ corte, para o arquivo ter pelo menos `n` s; se o
//! anel for mais curto que isso, tudo que houver.

#![cfg_attr(not(windows), allow(dead_code))]

use std::collections::VecDeque;
use std::sync::Arc;

/// Unidades de 100 ns por segundo (tempo de Media Foundation).
pub(crate) const HNS_PER_SEC: i64 = 10_000_000;

/// Amostra codificada (vídeo ou áudio).
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct EncodedSample {
    /// Tempo de apresentação (100 ns) desde o início da sessão.
    pub time: i64,
    /// Duração (100 ns).
    pub duration: i64,
    /// Keyframe (IDR). Sempre `true` para áudio.
    pub keyframe: bool,
    pub data: Arc<[u8]>,
}

impl EncodedSample {
    #[cfg(test)]
    pub(crate) fn new(time: i64, duration: i64, keyframe: bool, data: &[u8]) -> Self {
        EncodedSample {
            time,
            duration,
            keyframe,
            data: Arc::from(data),
        }
    }

    pub(crate) fn end(&self) -> i64 {
        self.time + self.duration.max(0)
    }
}

/// Trecho escolhido para salvar.
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct Selection {
    /// Começa num keyframe.
    pub video: Vec<EncodedSample>,
    /// Amostras de áudio com tempo em `[start, end)`.
    pub audio: Vec<EncodedSample>,
    pub start: i64,
    pub end: i64,
}

impl Selection {
    #[cfg(test)]
    pub(crate) fn duration_hns(&self) -> i64 {
        (self.end - self.start).max(0)
    }
}

/// Anel dos últimos N segundos.
#[derive(Debug)]
pub(crate) struct ReplayRing {
    max_hns: i64,
    max_bytes: usize,
    video: VecDeque<EncodedSample>,
    audio: VecDeque<EncodedSample>,
    bytes: usize,
}

impl ReplayRing {
    pub(crate) fn new(max_seconds: u32, max_bytes: usize) -> Self {
        ReplayRing {
            max_hns: max_seconds.max(1) as i64 * HNS_PER_SEC,
            max_bytes: max_bytes.max(1),
            video: VecDeque::new(),
            audio: VecDeque::new(),
            bytes: 0,
        }
    }

    pub(crate) fn clear(&mut self) {
        self.video.clear();
        self.audio.clear();
        self.bytes = 0;
    }

    #[cfg(test)]
    pub(crate) fn is_empty(&self) -> bool {
        self.video.is_empty()
    }

    #[cfg(test)]
    pub(crate) fn bytes(&self) -> usize {
        self.bytes
    }

    #[cfg(test)]
    pub(crate) fn video_len(&self) -> usize {
        self.video.len()
    }

    /// Duração coberta pelo vídeo do anel (100 ns).
    pub(crate) fn buffered_hns(&self) -> i64 {
        match (self.video.front(), self.video.back()) {
            (Some(f), Some(b)) => (b.end() - f.time).max(0),
            _ => 0,
        }
    }

    /// Acrescenta uma amostra de vídeo. O anel só começa num keyframe.
    pub(crate) fn push_video(&mut self, s: EncodedSample) {
        if self.video.is_empty() && !s.keyframe {
            return;
        }
        if let Some(last) = self.video.back() {
            if s.time < last.time {
                // Tempo voltando (reinício do encoder sem `clear`): recomeça.
                self.clear();
                if !s.keyframe {
                    return;
                }
            }
        }
        self.bytes += s.data.len();
        self.video.push_back(s);
        self.trim();
    }

    pub(crate) fn push_audio(&mut self, s: EncodedSample) {
        self.bytes += s.data.len();
        self.audio.push_back(s);
        self.trim_audio();
    }

    fn trim(&mut self) {
        loop {
            if self.video.len() < 2 {
                break;
            }
            let latest = match self.video.back() {
                Some(b) => b.end(),
                None => break,
            };
            // Começo do próximo GOP.
            let Some(k2) = self
                .video
                .iter()
                .skip(1)
                .position(|s| s.keyframe)
                .map(|p| p + 1)
            else {
                break;
            };
            let covered_without_first_gop = latest - self.video[k2].time;
            let too_old = covered_without_first_gop >= self.max_hns;
            let too_big = self.bytes > self.max_bytes;
            if !(too_old || too_big) {
                break;
            }
            for _ in 0..k2 {
                if let Some(s) = self.video.pop_front() {
                    self.bytes = self.bytes.saturating_sub(s.data.len());
                }
            }
        }
        self.trim_audio();
    }

    fn trim_audio(&mut self) {
        let floor = match self.video.front() {
            Some(v) => v.time,
            // Sem vídeo ainda: guarda só a janela de tempo pedida.
            None => match self.audio.back() {
                Some(a) => a.end() - self.max_hns,
                None => return,
            },
        };
        while let Some(a) = self.audio.front() {
            if a.end() <= floor || (self.video.is_empty() && self.bytes > self.max_bytes) {
                let len = a.data.len();
                self.audio.pop_front();
                self.bytes = self.bytes.saturating_sub(len);
            } else {
                break;
            }
        }
    }

    /// Os últimos `seconds` (0 = tudo), começando no keyframe mais próximo do corte.
    pub(crate) fn select(&self, seconds: u32) -> Option<Selection> {
        let end = self.video.back()?.end();
        let wanted = if seconds == 0 {
            0
        } else {
            let cutoff = end - seconds as i64 * HNS_PER_SEC;
            self.video
                .iter()
                .enumerate()
                .filter(|(_, s)| s.keyframe && s.time <= cutoff)
                .map(|(i, _)| i)
                .last()
                .unwrap_or(0)
        };
        let start_idx = (wanted..self.video.len()).find(|&i| self.video[i].keyframe)?;
        let start = self.video[start_idx].time;
        let video: Vec<EncodedSample> = self.video.iter().skip(start_idx).cloned().collect();
        let audio: Vec<EncodedSample> = self
            .audio
            .iter()
            .filter(|a| a.time >= start && a.time < end)
            .cloned()
            .collect();
        Some(Selection {
            video,
            audio,
            start,
            end,
        })
    }
}

/// Rotação dos clipes contínuos: só num keyframe e depois de `clip_hns` desde o início do
/// clipe atual.
pub(crate) fn should_rotate(clip_start: i64, sample: &EncodedSample, clip_hns: i64) -> bool {
    sample.keyframe && sample.time - clip_start >= clip_hns
}

/// Unidades NAL de um fluxo H.264 Annex B (sem os start codes e sem zeros finais).
pub(crate) fn annexb_nals(data: &[u8]) -> Vec<&[u8]> {
    let mut starts = Vec::new();
    let mut i = 0;
    while i + 3 <= data.len() {
        if data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1 {
            starts.push(i + 3);
            i += 3;
        } else {
            i += 1;
        }
    }
    let mut out = Vec::with_capacity(starts.len());
    for (n, &s) in starts.iter().enumerate() {
        let mut e = if n + 1 < starts.len() {
            starts[n + 1] - 3
        } else {
            data.len()
        };
        while e > s && data[e - 1] == 0 {
            e -= 1;
        }
        if e > s {
            out.push(&data[s..e]);
        }
    }
    out
}

/// O quadro tem uma NAL IDR (tipo 5)?
pub(crate) fn annexb_has_idr(data: &[u8]) -> bool {
    annexb_nals(data).iter().any(|n| n[0] & 0x1F == 5)
}

/// SPS (7) + PPS (8) do quadro, cada um com start code de 4 bytes (formato de
/// `MF_MT_MPEG_SEQUENCE_HEADER` para H.264).
pub(crate) fn annexb_sequence_header(data: &[u8]) -> Option<Vec<u8>> {
    let nals = annexb_nals(data);
    let sps = nals.iter().find(|n| n[0] & 0x1F == 7)?;
    let pps = nals.iter().find(|n| n[0] & 0x1F == 8)?;
    let mut out = Vec::with_capacity(sps.len() + pps.len() + 8);
    out.extend_from_slice(&[0, 0, 0, 1]);
    out.extend_from_slice(sps);
    out.extend_from_slice(&[0, 0, 0, 1]);
    out.extend_from_slice(pps);
    Some(out)
}

/// `profile_idc` do SPS de um cabeçalho de sequência (66 = Baseline, 77 = Main, 100 = High).
pub(crate) fn sps_profile_idc(seq_header: &[u8]) -> Option<u8> {
    annexb_nals(seq_header)
        .into_iter()
        .find(|n| n[0] & 0x1F == 7 && n.len() > 1)
        .map(|n| n[1])
}

#[cfg(test)]
mod tests {
    use super::*;

    /// 10 fps (100 ms por quadro), keyframe a cada 10 quadros (1 s).
    const FRAME: i64 = HNS_PER_SEC / 10;

    fn video(i: i64) -> EncodedSample {
        EncodedSample::new(i * FRAME, FRAME, i % 10 == 0, &[i as u8; 100])
    }

    fn audio_at(t: i64) -> EncodedSample {
        EncodedSample::new(t, 213_333, true, &[1u8; 10])
    }

    #[test]
    fn ring_keeps_window_starting_at_keyframe() {
        let mut ring = ReplayRing::new(5, usize::MAX);
        for i in 0..100 {
            ring.push_video(video(i));
        }
        let front = ring.video.front().unwrap();
        assert!(front.keyframe);
        let buffered = ring.buffered_hns();
        assert!(
            buffered >= 5 * HNS_PER_SEC,
            "cobre pelo menos 5 s: {buffered}"
        );
        assert!(
            buffered < 6 * HNS_PER_SEC,
            "descarta GOPs inteiros: {buffered}"
        );
        assert_eq!(ring.bytes(), ring.video_len() * 100);
    }

    #[test]
    fn ring_ignores_leading_non_keyframes() {
        let mut ring = ReplayRing::new(5, usize::MAX);
        ring.push_video(EncodedSample::new(0, FRAME, false, &[0; 10]));
        assert!(ring.is_empty());
        ring.push_video(video(10));
        assert_eq!(ring.video_len(), 1);
    }

    #[test]
    fn select_starts_at_keyframe_before_cutoff() {
        let mut ring = ReplayRing::new(30, usize::MAX);
        for i in 0..100 {
            ring.push_video(video(i));
        }
        for k in 0..470 {
            ring.push_audio(audio_at(k * 213_333));
        }
        // fim = 100 quadros = 10 s; corte de 3 s = 7 s → keyframe do quadro 70.
        let sel = ring.select(3).unwrap();
        assert_eq!(sel.start, 70 * FRAME);
        assert_eq!(sel.end, 100 * FRAME);
        assert_eq!(sel.video.len(), 30);
        assert!(sel.video[0].keyframe);
        assert!(
            sel.audio
                .iter()
                .all(|a| a.time >= sel.start && a.time < sel.end)
        );
        assert!(!sel.audio.is_empty());
        assert_eq!(sel.duration_hns(), 3 * HNS_PER_SEC);

        // corte exatamente num keyframe (2 s → 8 s).
        let mut ring2 = ReplayRing::new(30, usize::MAX);
        for i in 0..100 {
            ring2.push_video(video(i));
        }
        let sel = ring2.select(2).unwrap();
        assert_eq!(sel.start, 80 * FRAME);
        let mut ring3 = ReplayRing::new(30, usize::MAX);
        for i in 0..95 {
            ring3.push_video(video(i));
        }
        // fim 9,5 s; corte de 2 s → 7,5 s, entre keyframes → o anterior (7 s): pelo menos o pedido.
        let sel = ring3.select(2).unwrap();
        assert_eq!(sel.start, 70 * FRAME);
    }

    #[test]
    fn select_zero_or_longer_than_buffer_returns_everything() {
        let mut ring = ReplayRing::new(30, usize::MAX);
        for i in 0..45 {
            ring.push_video(video(i));
        }
        let all = ring.select(0).unwrap();
        assert_eq!(all.start, 0);
        assert_eq!(all.video.len(), 45);
        let more = ring.select(100).unwrap();
        assert_eq!(more.start, 0);
        assert_eq!(more.video.len(), 45);
        assert!(ReplayRing::new(5, usize::MAX).select(5).is_none());
    }

    #[test]
    fn byte_cap_drops_whole_gops() {
        // 10 quadros por GOP x 100 bytes = 1000 bytes por GOP; limite 2500 → no máximo ~3 GOPs.
        let mut ring = ReplayRing::new(600, 2_500);
        for i in 0..100 {
            ring.push_video(video(i));
        }
        assert!(ring.bytes() <= 2_500 + 1_000);
        assert!(ring.video.front().unwrap().keyframe);
        assert_eq!(ring.video.back().unwrap().time, 99 * FRAME);
    }

    #[test]
    fn audio_is_trimmed_with_video() {
        let mut ring = ReplayRing::new(2, usize::MAX);
        for k in 0..100 {
            ring.push_audio(audio_at(k * 213_333));
        }
        for i in 0..100 {
            ring.push_video(video(i));
        }
        let front = ring.video.front().unwrap().time;
        assert!(ring.audio.iter().all(|a| a.end() > front));
    }

    #[test]
    fn time_going_back_restarts_ring() {
        let mut ring = ReplayRing::new(30, usize::MAX);
        for i in 0..20 {
            ring.push_video(video(i));
        }
        ring.push_video(video(0));
        assert_eq!(ring.video_len(), 1);
    }

    #[test]
    fn rotation_only_on_keyframes_after_duration() {
        let clip = 2 * HNS_PER_SEC;
        assert!(!should_rotate(0, &video(10), clip));
        assert!(!should_rotate(0, &video(21), clip));
        assert!(should_rotate(0, &video(20), clip));
        assert!(should_rotate(0, &video(30), clip));
    }

    #[test]
    fn annexb_parsing() {
        let sps = [0x67, 0x42, 0xC0, 0x1F, 0xDA];
        let pps = [0x68, 0xCE, 0x3C, 0x80];
        let idr = [0x65, 0x88, 0x84, 0x00, 0x33];
        let mut key = vec![0, 0, 0, 1];
        key.extend_from_slice(&sps);
        key.extend_from_slice(&[0, 0, 0, 1]);
        key.extend_from_slice(&pps);
        key.extend_from_slice(&[0, 0, 1]);
        key.extend_from_slice(&idr);
        assert_eq!(annexb_nals(&key).len(), 3);
        assert!(annexb_has_idr(&key));
        let hdr = annexb_sequence_header(&key).unwrap();
        let mut expected = vec![0, 0, 0, 1];
        expected.extend_from_slice(&sps);
        expected.extend_from_slice(&[0, 0, 0, 1]);
        expected.extend_from_slice(&pps);
        assert_eq!(hdr, expected);
        assert_eq!(sps_profile_idc(&hdr), Some(0x42));

        let p_frame = [0, 0, 0, 1, 0x41, 0x9A, 0x00, 0x10];
        assert!(!annexb_has_idr(&p_frame));
        assert!(annexb_sequence_header(&p_frame).is_none());
        assert!(annexb_nals(&[1, 2, 3]).is_empty());
    }
}
