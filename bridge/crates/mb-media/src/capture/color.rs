//! Conversões de cor na CPU: BGRA8 → BGR24 (WIC) e BGRA8 → NV12 BT.709 faixa limitada (H.264).

#![cfg_attr(not(windows), allow(dead_code))]

use super::scale::fit_within;

/// Arredonda para baixo até um número par (mínimo 2).
pub(crate) fn even_floor(v: u32) -> u32 {
    (v & !1).max(2)
}

/// Tamanho do vídeo para um alvo `cw` x `ch`: cabe em `max_w` x `max_h` mantendo a proporção,
/// nunca amplia, lados pares.
pub(crate) fn video_size(cw: u32, ch: u32, max_w: u32, max_h: u32) -> (u32, u32) {
    let (w, h) = fit_within(cw.max(2), ch.max(2), max_w.max(2), max_h.max(2));
    (even_floor(w), even_floor(h))
}

/// BGRA (`stride` bytes por linha) → BGR compacto (`w * 3` bytes por linha). Descarta o alfa
/// (quadros WGC de janelas podem vir com alfa 0).
pub(crate) fn bgra_to_bgr(src: &[u8], w: u32, h: u32, stride: usize, out: &mut Vec<u8>) -> bool {
    let (w, h) = (w as usize, h as usize);
    if w == 0 || h == 0 || stride < w * 4 || src.len() < (h - 1) * stride + w * 4 {
        return false;
    }
    out.clear();
    out.reserve(w * h * 3);
    for y in 0..h {
        let row = &src[y * stride..y * stride + w * 4];
        for px in row.chunks_exact(4) {
            out.extend_from_slice(&px[..3]);
        }
    }
    true
}

#[inline]
fn luma(r: i32, g: i32, b: i32) -> u8 {
    (16 + ((47 * r + 157 * g + 16 * b + 128) >> 8)).clamp(16, 235) as u8
}

/// BGRA (`stride` bytes por linha) → NV12 (`w * h` de Y + `w * h / 2` de UV intercalado),
/// BT.709, faixa limitada (16–235 / 16–240). `w` e `h` precisam ser pares.
pub(crate) fn bgra_to_nv12(src: &[u8], w: u32, h: u32, stride: usize, out: &mut Vec<u8>) -> bool {
    let (w, h) = (w as usize, h as usize);
    if w < 2 || h < 2 || w % 2 != 0 || h % 2 != 0 {
        return false;
    }
    if stride < w * 4 || src.len() < (h - 1) * stride + w * 4 {
        return false;
    }
    out.clear();
    out.resize(w * h + w * h / 2, 0);
    let (y_plane, uv_plane) = out.split_at_mut(w * h);

    for y in 0..h {
        let row = &src[y * stride..y * stride + w * 4];
        let dst = &mut y_plane[y * w..(y + 1) * w];
        for (x, px) in row.chunks_exact(4).enumerate() {
            dst[x] = luma(px[2] as i32, px[1] as i32, px[0] as i32);
        }
    }

    for cy in 0..h / 2 {
        let r0 = &src[(2 * cy) * stride..(2 * cy) * stride + w * 4];
        let r1 = &src[(2 * cy + 1) * stride..(2 * cy + 1) * stride + w * 4];
        let dst = &mut uv_plane[cy * w..(cy + 1) * w];
        for cx in 0..w / 2 {
            let a = cx * 8;
            let b = a + 4;
            let sum = |c: usize| {
                r0[a + c] as i32 + r0[b + c] as i32 + r1[a + c] as i32 + r1[b + c] as i32
            };
            let (bb, gg, rr) = ((sum(0) + 2) >> 2, (sum(1) + 2) >> 2, (sum(2) + 2) >> 2);
            let u = 128 + ((-26 * rr - 87 * gg + 113 * bb + 128) >> 8);
            let v = 128 + ((112 * rr - 102 * gg - 10 * bb + 128) >> 8);
            dst[cx * 2] = u.clamp(16, 240) as u8;
            dst[cx * 2 + 1] = v.clamp(16, 240) as u8;
        }
    }
    true
}

#[cfg(test)]
mod tests {
    use super::*;

    fn solid(w: u32, h: u32, bgra: [u8; 4]) -> Vec<u8> {
        bgra.iter()
            .copied()
            .cycle()
            .take((w * h * 4) as usize)
            .collect()
    }

    #[test]
    fn nv12_reference_colors() {
        let mut out = Vec::new();
        for (bgra, y, u, v) in [
            ([255u8, 255, 255, 255], 235u8, 128u8, 128u8), // branco
            ([0, 0, 0, 255], 16, 128, 128),                // preto
            ([0, 0, 255, 255], 63, 102, 240),              // vermelho
        ] {
            let src = solid(4, 2, bgra);
            assert!(bgra_to_nv12(&src, 4, 2, 16, &mut out));
            assert_eq!(out.len(), 4 * 2 + 4);
            assert!(
                out[..8].iter().all(|&p| p == y),
                "Y de {bgra:?}: {:?}",
                &out[..8]
            );
            assert_eq!(&out[8..], &[u, v, u, v], "UV de {bgra:?}");
        }
    }

    #[test]
    fn nv12_respects_stride_and_rejects_odd_sizes() {
        // linha com 8 bytes de sobra (stride 24 para 4 pixels)
        let mut src = vec![0u8; 24 * 2];
        for y in 0..2 {
            for x in 0..4 {
                src[y * 24 + x * 4..y * 24 + x * 4 + 4].copy_from_slice(&[255, 255, 255, 255]);
            }
        }
        let mut out = Vec::new();
        assert!(bgra_to_nv12(&src, 4, 2, 24, &mut out));
        assert!(out[..8].iter().all(|&p| p == 235));
        assert!(!bgra_to_nv12(&src, 3, 2, 24, &mut out));
        assert!(!bgra_to_nv12(&src, 4, 2, 8, &mut out));
    }

    #[test]
    fn bgr_drops_alpha() {
        let src = [
            1u8, 2, 3, 0, 4, 5, 6, 0, 9, 9, 9, 9, 7, 8, 9, 0, 10, 11, 12, 0, 9, 9, 9, 9,
        ];
        let mut out = Vec::new();
        assert!(bgra_to_bgr(&src, 2, 2, 12, &mut out));
        assert_eq!(out, vec![1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]);
    }

    #[test]
    fn sizes_are_even_and_fit() {
        assert_eq!(video_size(1920, 1080, 1280, 720), (1280, 720));
        // 1281x721 → 1279x720 (proporção) → lados pares
        assert_eq!(video_size(1281, 721, 1280, 720), (1278, 720));
        assert_eq!(video_size(800, 600, 1280, 720), (800, 600));
        assert_eq!(video_size(801, 601, 1280, 720), (800, 600));
        assert_eq!(video_size(3440, 1440, 1280, 720), (1280, 534));
        assert_eq!(even_floor(1), 2);
        assert_eq!(even_floor(7), 6);
    }
}
