//! Redução de quadros BGRA8 na CPU (média 2x2 nas bordas de cada "caixa" de origem).

#![cfg_attr(not(windows), allow(dead_code))]

/// Maior tamanho que cabe em `max_w` x `max_h` mantendo a proporção (nunca amplia).
pub(crate) fn fit_within(w: u32, h: u32, max_w: u32, max_h: u32) -> (u32, u32) {
    if w == 0 || h == 0 {
        return (0, 0);
    }
    let max_w = max_w.max(1);
    let max_h = max_h.max(1);
    if w <= max_w && h <= max_h {
        return (w, h);
    }
    let s = (max_w as f64 / w as f64).min(max_h as f64 / h as f64);
    // epsilon: 1000 * (720 / 2000) não pode virar 359 por arredondamento binário
    let nw = ((w as f64 * s + 1e-6).floor() as u32).clamp(1, max_w);
    let nh = ((h as f64 * s + 1e-6).floor() as u32).clamp(1, max_h);
    (nw, nh)
}

/// Reduz (w, h) mantendo a proporção até `w * h * 4 <= max_bytes`.
pub(crate) fn fit_bytes(w: u32, h: u32, max_bytes: usize) -> (u32, u32) {
    let bytes = |w: u32, h: u32| w as usize * h as usize * 4;
    if w == 0 || h == 0 || bytes(w, h) <= max_bytes {
        return (w, h);
    }
    let s = (max_bytes as f64 / bytes(w, h) as f64).sqrt();
    let mut nw = ((w as f64 * s).floor() as u32).max(1);
    let mut nh = ((h as f64 * s).floor() as u32).max(1);
    while bytes(nw, nh) > max_bytes && (nw > 1 || nh > 1) {
        if nw >= nh && nw > 1 {
            nw -= 1;
        } else if nh > 1 {
            nh -= 1;
        } else {
            nw -= 1;
        }
    }
    (nw, nh)
}

/// Redimensionador com tabelas de amostragem em cache.
#[derive(Default)]
pub(crate) struct Scaler {
    key: (u32, u32, u32, u32),
    xs: Vec<(usize, usize)>,
    ys: Vec<(usize, usize)>,
}

fn table(src: u32, dst: u32) -> Vec<(usize, usize)> {
    let (src, dst) = (src as u64, dst as u64);
    (0..dst)
        .map(|i| {
            let a = (i * src / dst).min(src - 1);
            let b = (((i + 1) * src / dst).saturating_sub(1)).clamp(a, src - 1);
            (a as usize, b as usize)
        })
        .collect()
}

impl Scaler {
    /// Copia/reduz `src` (`sw` x `sh`, `stride` bytes por linha) para `out` com `dw` x `dh`
    /// pixels contíguos (stride `dw * 4`). Retorna `false` se as dimensões forem inválidas.
    pub(crate) fn scale(
        &mut self,
        src: &[u8],
        sw: u32,
        sh: u32,
        stride: usize,
        dw: u32,
        dh: u32,
        out: &mut Vec<u8>,
    ) -> bool {
        if sw == 0 || sh == 0 || dw == 0 || dh == 0 || dw > sw || dh > sh {
            return false;
        }
        let row_bytes = sw as usize * 4;
        if stride < row_bytes || src.len() < (sh as usize - 1) * stride + row_bytes {
            return false;
        }
        let dst_row = dw as usize * 4;
        out.clear();
        out.resize(dst_row * dh as usize, 0);

        if sw == dw && sh == dh {
            for y in 0..sh as usize {
                out[y * dst_row..(y + 1) * dst_row]
                    .copy_from_slice(&src[y * stride..y * stride + row_bytes]);
            }
            return true;
        }

        if self.key != (sw, sh, dw, dh) {
            self.xs = table(sw, dw);
            self.ys = table(sh, dh);
            self.key = (sw, sh, dw, dh);
        }
        for (y, &(y0, y1)) in self.ys.iter().enumerate() {
            let r0 = &src[y0 * stride..y0 * stride + row_bytes];
            let r1 = &src[y1 * stride..y1 * stride + row_bytes];
            let o = &mut out[y * dst_row..(y + 1) * dst_row];
            for (x, &(x0, x1)) in self.xs.iter().enumerate() {
                let a = x0 * 4;
                let b = x1 * 4;
                let d = x * 4;
                for c in 0..4 {
                    let s =
                        r0[a + c] as u32 + r0[b + c] as u32 + r1[a + c] as u32 + r1[b + c] as u32;
                    o[d + c] = ((s + 2) / 4) as u8;
                }
            }
        }
        true
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn fit_keeps_aspect_and_never_upscales() {
        assert_eq!(fit_within(1920, 1080, 1280, 720), (1280, 720));
        assert_eq!(fit_within(2560, 1080, 1280, 720), (1280, 540));
        assert_eq!(fit_within(800, 600, 1280, 720), (800, 600));
        assert_eq!(fit_within(1000, 2000, 1280, 720), (360, 720));
        assert_eq!(fit_within(0, 10, 100, 100), (0, 0));
    }

    #[test]
    fn fit_bytes_limits_size() {
        assert_eq!(fit_bytes(100, 100, 100 * 100 * 4), (100, 100));
        let (w, h) = fit_bytes(1920, 1080, 1280 * 720 * 4);
        assert!(w as usize * h as usize * 4 <= 1280 * 720 * 4);
        assert!(w >= 1270 && h >= 710, "{w}x{h}");
    }

    #[test]
    fn identity_copy_respects_stride() {
        let (w, h, stride) = (3u32, 2u32, 16usize);
        let mut src = vec![0u8; stride * 2];
        for y in 0..2 {
            for x in 0..12 {
                src[y * stride + x] = (y * 100 + x) as u8;
            }
        }
        let mut out = Vec::new();
        let mut s = Scaler::default();
        assert!(s.scale(&src, w, h, stride, w, h, &mut out));
        assert_eq!(out.len(), 24);
        assert_eq!(&out[..12], &src[..12]);
        assert_eq!(&out[12..], &src[16..28]);
    }

    #[test]
    fn half_size_averages_blocks() {
        // 4x2 → 2x1: cada pixel destino é a média de um bloco 2x2
        let mut src = Vec::new();
        for y in 0..2u8 {
            for x in 0..4u8 {
                let v = if x < 2 { 10 + y * 10 } else { 200 + y * 10 };
                src.extend_from_slice(&[v, v, v, 255]);
            }
        }
        let mut out = Vec::new();
        let mut s = Scaler::default();
        assert!(s.scale(&src, 4, 2, 16, 2, 1, &mut out));
        assert_eq!(out, vec![15, 15, 15, 255, 205, 205, 205, 255]);
    }

    #[test]
    fn rejects_bad_dimensions() {
        let mut out = Vec::new();
        let mut s = Scaler::default();
        assert!(!s.scale(&[0u8; 16], 2, 2, 8, 4, 4, &mut out));
        assert!(!s.scale(&[0u8; 8], 2, 2, 8, 1, 1, &mut out));
    }
}
