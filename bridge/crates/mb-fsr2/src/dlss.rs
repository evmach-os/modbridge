//! O DLSS do ModBridge com o que o jogo entrega ao FSR 2.

use mb_dlss::Noise;
use mb_dlss::eyes::View;
use mb_dlss::service::{self, Given, Part};
use windows::Win32::Graphics::Direct3D12::*;

use crate::Frame;

/// Amplia, ou só melhora, quando os dois tamanhos são iguais. Antes, [`service::configure`].
pub fn draw(f: &Frame<'_>) -> bool {
    draw_in(0, f, false)
}

/// O mesmo, com o passado de número `history`, um para cada olho. `reset`: ele não vale mais.
pub fn draw_in(history: usize, f: &Frame<'_>, reset: bool) -> bool {
    let c = &f.constants;
    let part = |texture, state, [w, h]: [u32; 2]| Part {
        texture,
        state,
        area: [0, 0, w, h],
    };
    let read = |texture| {
        part(
            texture,
            D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE,
            c.render,
        )
    };
    let view = View {
        motion_scale: c.render.map(|v| v as f32),
        // A imagem anda para um lado, e o ponto amostrado para o outro.
        jitter: c.jitter.map(|j| -j),
        ..View::default()
    };
    let given = Given {
        list: f.list,
        color: read(f.color),
        depth: read(f.depth),
        motion: read(f.motion),
        output: part(f.output, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, c.display),
        views: &[view],
        hdr: true,
        depth_reversed: true,
        reset,
        noise: Noise::None,
        guides: &[],
    };
    // SAFETY: as texturas estão nos estados que [`Frame`] promete.
    unsafe { service::draw_in(history, &given) }
}
