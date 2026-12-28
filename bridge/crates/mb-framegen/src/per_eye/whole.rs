//! O quadro que o jogo ia dar ao DLSS dele, para outro ampliar no lugar.

use std::sync::atomic::{AtomicUsize, Ordering::*};

use mb_dlss::eyes::View;
use mb_dlss::service::{Given, Part};
use mb_dlss::{Camera, Guide, Noise};
use windows::Win32::Graphics::Direct3D12::*;
use windows::core::Interface;

use super::{
    Buffer, EYES, INPUT_COLOR, JITTER, Lens, OUTPUT_COLOR, RAY_RECONSTRUCTION, State, Tags, USED,
    describe_tags, lock, math, side_by_side, value,
};
use crate::sl::{Constants, Matrix, RESET};

const DEPTH: u32 = 0;
const MOTION: u32 = 1;
/// `sl::DLSSDNormalRoughnessMode::ePacked`.
const PACKED: u32 = 1;
const NORMALS_WITH_ROUGHNESS: u32 = 14;
const CHANGING: u32 = 29;
/// `sl::kBufferType…`.
const GUIDES: [(u32, Guide); 13] = [
    (5, Guide::Normals),
    (6, Guide::Roughness),
    (7, Guide::DiffuseAlbedo),
    (8, Guide::SpecularAlbedo),
    (38, Guide::ReflectedAlbedo),
    (39, Guide::BeforeParticles),
    (40, Guide::BeforeTransparency),
    (42, Guide::SpecularHitDistance),
    (45, Guide::DiffuseHitDistance),
    (55, Guide::AfterParticles),
    (56, Guide::AfterTransparency),
    (58, Guide::Subsurface),
    (CHANGING, Guide::Changing),
];

/// `true` = ampliou, e o DLSS do jogo não roda neste quadro. Na thread de desenho do jogo.
///
/// # Safety
/// O quadro só vale durante a chamada.
pub type Take = unsafe fn(&Given<'_>) -> bool;

static TAKE: AtomicUsize = AtomicUsize::new(0);

/// Entrega cada quadro a `take` antes do DLSS do jogo. `None` = como antes. Precisa de [`crate::watch_cameras`] ligado e dos
/// ganchos que chamam [`super::note_tags`] e [`super::evaluate`].
pub fn hand_to(take: Option<Take>) {
    USED.store(true, Release);
    TAKE.store(take.map_or(0, |f| f as usize), Release);
}

pub(super) fn wanted() -> bool {
    TAKE.load(Acquire) != 0
}

/// # Safety
/// Argumentos do jogo para a avaliação em andamento, com as etiquetas dela.
pub(super) unsafe fn give(
    state: &mut State,
    feature: u32,
    frame: *const std::ffi::c_void,
    viewport: *const std::ffi::c_void,
    commands: *mut std::ffi::c_void,
    tags: &Tags,
) -> Result<(), &'static str> {
    let take = TAKE.load(Acquire);
    if take == 0 {
        return Err("ninguém amplia no lugar");
    }
    // SAFETY: só `hand_to` grava, e com este tipo.
    let take = unsafe { std::mem::transmute::<usize, Take>(take) };
    // SAFETY: contrato desta função.
    let (viewport, number) = unsafe { (value(viewport), crate::number_of(frame)) };
    let viewport = viewport.ok_or("sem a vista")?;
    if tags.commands != commands || tags.viewport != viewport {
        return Err("sem os buffers do quadro");
    }
    let constants = (state.constants.iter().flatten())
        .filter(|(f, v, _)| (*f, *v) == (number, viewport))
        .map(|(_, _, c)| *c)
        .next_back()
        .ok_or("sem as constantes do quadro")?;
    // SAFETY: as etiquetas são deste quadro, na mesma lista.
    let buffers: Vec<_> = (tags.all.iter())
        .filter_map(|t| unsafe { Buffer::new(*t) })
        .collect();
    if state.tags.is_empty() {
        state.tags = describe_tags(&buffers, &[]);
    }
    let find = |kind: u32| buffers.iter().find(|b| b.tag.buffer == kind);
    let color = find(INPUT_COLOR).ok_or("sem a cor de entrada")?;
    let depth = find(DEPTH).ok_or("sem a profundidade")?;
    let motion = find(MOTION).ok_or("sem o movimento")?;
    let output = find(OUTPUT_COLOR).ok_or("sem a saída")?;
    let ray = (feature == RAY_RECONSTRUCTION)
        .then(|| {
            (state.ray.iter().flatten())
                .find(|(v, o)| *v == viewport && math::matches(o, &constants))
                .map(|(_, o)| *o)
                .ok_or("sem as opções do Ray Reconstruction")
        })
        .transpose()?;
    let noise = match &ray {
        None => Noise::None,
        Some(o) if o.middle[4] == PACKED => Noise::Packed,
        Some(_) => Noise::Separate,
    };
    let size = [color.area[2], color.area[3]];
    let mut guides = Vec::new();
    for (kind, guide) in GUIDES {
        if ray.is_none() && kind != CHANGING {
            continue;
        }
        let kind = match (guide, noise) {
            (Guide::Normals, Noise::Packed) => NORMALS_WITH_ROUGHNESS,
            _ => kind,
        };
        if let Some(b) = find(kind).filter(|b| b.area[2..] == size) {
            guides.push((guide, part(b)));
        }
    }
    if ray.is_some() {
        let has = |g: Guide| guides.iter().any(|(k, _)| *k == g);
        if !Guide::NEEDED.into_iter().all(has) || noise == Noise::Separate && !has(Guide::Roughness)
        {
            return Err("sem os materiais do quadro");
        }
    }
    let view = |c: &Constants, world_to_view: Matrix, width: u32| View {
        motion_scale: [
            c.motion_scale[0] * width as f32,
            c.motion_scale[1] * size[1] as f32,
        ],
        // O Streamline diz quanto a imagem andou: o contrário do ponto amostrado.
        jitter: c.jitter.map(|v| -v),
        camera: Camera {
            world_to_view,
            view_to_clip: c.view_to_clip,
        },
    };
    let mut views = Vec::with_capacity(2);
    if side_by_side(&constants) {
        let eyes: [Lens; 2] = (*lock(&EYES)).ok_or("o jogo não desenha os dois olhos")?;
        let jitter = f32::from_bits(JITTER.load(Acquire));
        for eye in eyes {
            let c = math::constants(&constants, eye, jitter)
                .ok_or("a câmera do quadro não faz sentido")?;
            let world = ray.as_ref().map(|o| math::ray(o, eye).world_to_view);
            views.push(view(&c, world.unwrap_or_default(), size[0] / 2));
        }
    } else {
        let world = ray.as_ref().map(|o| o.world_to_view);
        views.push(view(&constants, world.unwrap_or_default(), size[0]));
    }
    fn part(b: &Buffer) -> Part<'_> {
        Part {
            texture: &b.texture,
            state: b.state(),
            area: b.area,
        }
    }
    // SAFETY: a lista aberta do jogo.
    let list = unsafe { ID3D12GraphicsCommandList::from_raw_borrowed(&commands) }
        .ok_or("sem a lista de comandos")?;
    let whole = Given {
        list,
        color: part(color),
        depth: part(depth),
        motion: part(motion),
        output: part(output),
        views: &views,
        hdr: true,
        depth_reversed: constants.flags[0] == 1,
        reset: constants.flags[RESET] == 1,
        noise,
        guides: &guides,
    };
    // SAFETY: tudo acima vive até o fim da chamada.
    if unsafe { take(&whole) } {
        Ok(())
    } else {
        Err("quem amplia no lugar não estava pronto")
    }
}
