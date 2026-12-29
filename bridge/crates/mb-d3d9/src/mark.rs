//! A marca de mira no centro da imagem. É pintada direto na imagem pronta, sem tocar em nenhum estado de desenho do jogo.

use windows::Win32::Foundation::{POINT, RECT};
use windows::Win32::Graphics::Direct3D9::*;

/// `D3DCOLOR`, com o vermelho mais alto.
const INK: u32 = 0xFFF2_F2F2;
const EDGE: u32 = 0xFF10_1010;

/// Quatro traços em volta do centro. `gap` é a distância do centro até eles, em partes da altura da imagem.
pub fn cross(device: &IDirect3DDevice9, gap: f32) -> windows::core::Result<()> {
    // SAFETY: chamadas comuns do DirectX 9, na thread do dispositivo, com lugares locais.
    unsafe {
        let back = device.GetBackBuffer(0, 0, D3DBACKBUFFER_TYPE_MONO)?;
        let mut about = D3DSURFACE_DESC::default();
        back.GetDesc(&mut about)?;
        for (area, color) in strokes([about.Width as i32, about.Height as i32], gap) {
            device.ColorFill(&back, &area, color)?;
        }
    }
    Ok(())
}

/// As bordas escuras primeiro, os traços claros por cima. Tudo dentro da imagem.
fn strokes([width, height]: [i32; 2], gap: f32) -> Vec<(RECT, u32)> {
    let part = |share: f32| (height as f32 * share).round() as i32;
    let thick = part(0.0018).max(1);
    let long = part(0.011).max(4);
    let gap = part(gap.clamp(0.003, 0.2)).max(2);
    let center = POINT {
        x: width / 2,
        y: height / 2,
    };
    let half = thick / 2;
    let one = |x: i32, y: i32, w: i32, h: i32| RECT {
        left: center.x + x,
        top: center.y + y,
        right: center.x + x + w,
        bottom: center.y + y + h,
    };
    let lines = [
        one(gap, -half, long, thick),
        one(-gap - long, -half, long, thick),
        one(-half, gap, thick, long),
        one(-half, -gap - long, thick, long),
    ];
    let edge = lines.map(|r| RECT {
        left: r.left - 1,
        top: r.top - 1,
        right: r.right + 1,
        bottom: r.bottom + 1,
    });
    let inside = |r: &RECT| r.left >= 0 && r.top >= 0 && r.right <= width && r.bottom <= height;
    edge.into_iter()
        .map(|r| (r, EDGE))
        .chain(lines.into_iter().map(|r| (r, INK)))
        .filter(|(r, _)| inside(r))
        .collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_cross_is_even_and_never_leaves_the_image() {
        let all = strokes([1920, 1080], 0.01);
        assert_eq!(all.len(), 8);
        let (right, left) = (all[4].0, all[5].0);
        assert_eq!(right.left - 960, 960 - left.right);
        assert!(
            strokes([20, 10], 0.2)
                .iter()
                .all(|(r, _)| r.left >= 0 && r.bottom <= 10)
        );
    }
}
