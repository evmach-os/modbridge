//! Escritor WAV mínimo (PCM 16 bits, little-endian) para os clipes de áudio.

#![cfg_attr(not(windows), allow(dead_code))]

/// Tamanho do cabeçalho RIFF/WAVE canônico (`fmt ` de 16 bytes + `data`).
pub(crate) const WAV_HEADER_LEN: usize = 44;

/// Cabeçalho de um WAV PCM 16 bits com `data_len` bytes de amostras.
pub(crate) fn wav_header(data_len: u32, sample_rate: u32, channels: u16) -> [u8; WAV_HEADER_LEN] {
    let block_align: u16 = channels.saturating_mul(2);
    let byte_rate: u32 = sample_rate.saturating_mul(block_align as u32);
    let mut h = [0u8; WAV_HEADER_LEN];
    h[0..4].copy_from_slice(b"RIFF");
    h[4..8].copy_from_slice(&data_len.saturating_add(36).to_le_bytes());
    h[8..12].copy_from_slice(b"WAVE");
    h[12..16].copy_from_slice(b"fmt ");
    h[16..20].copy_from_slice(&16u32.to_le_bytes());
    h[20..22].copy_from_slice(&1u16.to_le_bytes()); // WAVE_FORMAT_PCM
    h[22..24].copy_from_slice(&channels.to_le_bytes());
    h[24..28].copy_from_slice(&sample_rate.to_le_bytes());
    h[28..32].copy_from_slice(&byte_rate.to_le_bytes());
    h[32..34].copy_from_slice(&block_align.to_le_bytes());
    h[34..36].copy_from_slice(&16u16.to_le_bytes());
    h[36..40].copy_from_slice(b"data");
    h[40..44].copy_from_slice(&data_len.to_le_bytes());
    h
}

/// Arquivo WAV completo com as amostras intercaladas (`channels` por quadro).
pub(crate) fn wav_bytes(samples: &[i16], sample_rate: u32, channels: u16) -> Vec<u8> {
    let data_len = (samples.len() * 2).min(u32::MAX as usize - 36) as u32;
    let mut out = Vec::with_capacity(WAV_HEADER_LEN + data_len as usize);
    out.extend_from_slice(&wav_header(data_len, sample_rate, channels));
    for s in samples.iter().take(data_len as usize / 2) {
        out.extend_from_slice(&s.to_le_bytes());
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    fn u32_at(b: &[u8], off: usize) -> u32 {
        u32::from_le_bytes([b[off], b[off + 1], b[off + 2], b[off + 3]])
    }

    fn u16_at(b: &[u8], off: usize) -> u16 {
        u16::from_le_bytes([b[off], b[off + 1]])
    }

    #[test]
    fn header_fields_48k_stereo() {
        let h = wav_header(19_200, 48_000, 2);
        assert_eq!(&h[0..4], b"RIFF");
        assert_eq!(u32_at(&h, 4), 19_200 + 36);
        assert_eq!(&h[8..12], b"WAVE");
        assert_eq!(&h[12..16], b"fmt ");
        assert_eq!(u32_at(&h, 16), 16);
        assert_eq!(u16_at(&h, 20), 1);
        assert_eq!(u16_at(&h, 22), 2);
        assert_eq!(u32_at(&h, 24), 48_000);
        assert_eq!(u32_at(&h, 28), 192_000);
        assert_eq!(u16_at(&h, 32), 4);
        assert_eq!(u16_at(&h, 34), 16);
        assert_eq!(&h[36..40], b"data");
        assert_eq!(u32_at(&h, 40), 19_200);
    }

    #[test]
    fn bytes_hold_samples_little_endian() {
        let samples = [0i16, 1, -1, i16::MAX, i16::MIN, 0x1234];
        let w = wav_bytes(&samples, 44_100, 1);
        assert_eq!(w.len(), WAV_HEADER_LEN + samples.len() * 2);
        assert_eq!(u32_at(&w, 40), (samples.len() * 2) as u32);
        assert_eq!(u16_at(&w, 22), 1);
        assert_eq!(u32_at(&w, 28), 88_200);
        for (i, s) in samples.iter().enumerate() {
            let off = WAV_HEADER_LEN + i * 2;
            assert_eq!(i16::from_le_bytes([w[off], w[off + 1]]), *s);
        }
    }

    #[test]
    fn empty_clip_is_valid_header() {
        let w = wav_bytes(&[], 48_000, 2);
        assert_eq!(w.len(), WAV_HEADER_LEN);
        assert_eq!(u32_at(&w, 4), 36);
        assert_eq!(u32_at(&w, 40), 0);
    }
}
