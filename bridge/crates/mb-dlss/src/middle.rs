//! O quadro do meio, feito pela geração de quadros da NVIDIA (DLSS Frame Generation).
//!
//! ```text
//!  quadro de antes (guardado) ─┐
//!  quadro novo + profundidade  ├─► Generator ─► o instante entre os dois
//!  + vetores ──────────────────┘
//! ```
//!
//! Não adivinha: precisa do quadro novo já pronto, então quem usa o segura até o do meio ser mostrado. Só em Direct3D 12, com
//! uma placa RTX 40 ou mais nova e o arquivo `nvngx_dlssg.dll` em uma das pastas de [`Runtime::open`].

use windows::Win32::Graphics::Direct3D12::{ID3D12GraphicsCommandList, ID3D12Resource};
use windows::Win32::Graphics::Dxgi::Common::DXGI_FORMAT;
use windows::core::Interface;

use crate::ngx::{Feature, Handle, Parameters, SET_D3D12};
use crate::{D3d12, Runtime};

pub type Matrix = [[f32; 4]; 4];

pub const IDENTITY: Matrix = [
    [1.0, 0.0, 0.0, 0.0],
    [0.0, 1.0, 0.0, 0.0],
    [0.0, 0.0, 1.0, 0.0],
    [0.0, 0.0, 0.0, 1.0],
];

/// O que não muda de um quadro para o outro.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Shape {
    pub size: [u32; 2],
    pub format: DXGI_FORMAT,
    /// Da profundidade e dos vetores.
    pub guides: [u32; 2],
    /// Cor linear, para monitor HDR.
    pub hdr: bool,
    /// Perto = 1 e longe = 0.
    pub depth_reversed: bool,
}

/// A câmera, com matrizes de vetor em linha e sem tremor.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Lens {
    pub view_to_clip: Matrix,
    pub clip_to_view: Matrix,
    pub clip_to_before: Matrix,
    pub before_to_clip: Matrix,
    pub at: [f32; 3],
    pub up: [f32; 3],
    pub right: [f32; 3],
    pub ahead: [f32; 3],
    pub near: f32,
    pub far: f32,
    /// Vertical, em radianos.
    pub fov: f32,
    pub aspect: f32,
}

/// Um quadro novo. Entradas no estado `NON_PIXEL_SHADER_RESOURCE`, saída em `UNORDERED_ACCESS`; `*_from` é onde a parte de cada
/// uma começa.
#[derive(Debug, Clone, Copy)]
pub struct Next<'a> {
    pub color: &'a ID3D12Resource,
    pub color_from: [u32; 2],
    pub depth: &'a ID3D12Resource,
    pub depth_from: [u32; 2],
    /// Por ponto, de onde ele veio, com o movimento da câmera.
    pub motion: &'a ID3D12Resource,
    pub motion_from: [u32; 2],
    /// Vetor vezes isto = pontos da imagem de [`Shape::guides`], para a direita e para baixo.
    pub motion_scale: [f32; 2],
    /// No formato da cor e pelo menos do tamanho dela. Uma para cada [`Generator`]: fora da parte dele, ele escreve o quadro novo.
    pub output: &'a ID3D12Resource,
    pub output_from: [u32; 2],
    pub lens: &'a Lens,
    /// O quadro de antes não vale.
    pub reset: bool,
}

impl Runtime<D3d12> {
    /// Uma geração com história própria: em VR, uma para cada olho. Grava comandos em `commands`, que precisam rodar antes do
    /// primeiro [`Generator::draw`].
    pub fn generator(
        &self,
        commands: &ID3D12GraphicsCommandList,
        shape: Shape,
    ) -> Result<Generator<'_>, String> {
        // SAFETY: biblioteca iniciada em `open`; comandos do mesmo device.
        unsafe {
            let able = self.functions.capabilities()?;
            let has = |name| able.int(name);
            if has(c"FrameGeneration.Available") != Some(1)
                && has(c"FrameInterpolation.Available") != Some(1)
            {
                return Err(match has(c"FrameGeneration.NeedsUpdatedDriver") {
                    Some(1) => "o driver da placa é antigo demais para gerar quadros".into(),
                    _ => "esta placa não gera quadros, ou falta o arquivo nvngx_dlssg.dll".into(),
                });
            }
            let p = self.functions.parameters()?;
            p.set_uint(c"CreationNodeMask", 1);
            p.set_uint(c"VisibilityNodeMask", 1);
            p.set_uint(c"Width", shape.size[0]);
            p.set_uint(c"Height", shape.size[1]);
            p.set_uint(c"DLSSG.BackbufferFormat", shape.format.0 as u32);
            p.set_uint(c"DLSSG.InternalWidth", shape.guides[0]);
            p.set_uint(c"DLSSG.InternalHeight", shape.guides[1]);
            p.set_uint(c"DLSSG.DynamicResolution", 0);
            let handle = self
                .functions
                .create(commands.as_raw(), Feature::Generate, &p)?;
            Ok(Generator {
                runtime: self,
                parameters: p,
                handle,
                shape,
            })
        }
    }
}

/// Só pode ser solto depois de a placa terminar o último [`Self::draw`].
pub struct Generator<'a> {
    runtime: &'a Runtime<D3d12>,
    parameters: Parameters,
    handle: Handle,
    shape: Shape,
}

impl Generator<'_> {
    pub fn shape(&self) -> Shape {
        self.shape
    }

    /// Grava em `commands` o quadro entre o anterior e este. No primeiro, ou com `reset`, a saída é o próprio quadro.
    ///
    /// # Safety
    /// As texturas são do mesmo device, estão no estado que [`Next`] pede e vivem até a placa terminar.
    pub unsafe fn draw(
        &mut self,
        commands: &ID3D12GraphicsCommandList,
        next: &Next<'_>,
    ) -> Result<(), String> {
        let p = &self.parameters;
        let lens = next.lens;
        // SAFETY: contrato desta função; os parâmetros são deste objeto, e as matrizes vivem até o fim da chamada.
        unsafe {
            for (name, r) in [
                (c"DLSSG.Backbuffer", next.color),
                (c"DLSSG.MVecs", next.motion),
                (c"DLSSG.Depth", next.depth),
                (c"DLSSG.OutputInterpolated", next.output),
            ] {
                p.set_resource(SET_D3D12, name, r.as_raw());
            }
            for (name, m) in [
                (c"DLSSG.CameraViewToClip", &lens.view_to_clip),
                (c"DLSSG.ClipToCameraView", &lens.clip_to_view),
                (c"DLSSG.ClipToLensClip", &IDENTITY),
                (c"DLSSG.ClipToPrevClip", &lens.clip_to_before),
                (c"DLSSG.PrevClipToClip", &lens.before_to_clip),
            ] {
                p.set_pointer(name, std::ptr::from_ref(m).cast());
            }
            for ([x, y, z], v) in [
                (
                    [
                        c"DLSSG.CameraPosX",
                        c"DLSSG.CameraPosY",
                        c"DLSSG.CameraPosZ",
                    ],
                    lens.at,
                ),
                (
                    [c"DLSSG.CameraUpX", c"DLSSG.CameraUpY", c"DLSSG.CameraUpZ"],
                    lens.up,
                ),
                (
                    [
                        c"DLSSG.CameraRightX",
                        c"DLSSG.CameraRightY",
                        c"DLSSG.CameraRightZ",
                    ],
                    lens.right,
                ),
                (
                    [
                        c"DLSSG.CameraFwdX",
                        c"DLSSG.CameraFwdY",
                        c"DLSSG.CameraFwdZ",
                    ],
                    lens.ahead,
                ),
            ] {
                p.set_float(x, v[0]);
                p.set_float(y, v[1]);
                p.set_float(z, v[2]);
            }
            for (name, v) in [
                (c"DLSSG.JitterOffsetX", 0.0),
                (c"DLSSG.JitterOffsetY", 0.0),
                (c"DLSSG.MvecScaleX", next.motion_scale[0]),
                (c"DLSSG.MvecScaleY", next.motion_scale[1]),
                (c"DLSSG.CameraPinholeOffsetX", 0.0),
                (c"DLSSG.CameraPinholeOffsetY", 0.0),
                (c"DLSSG.CameraNear", lens.near),
                (c"DLSSG.CameraFar", lens.far),
                (c"DLSSG.CameraFOV", lens.fov),
                (c"DLSSG.CameraAspectRatio", lens.aspect),
            ] {
                p.set_float(name, v);
            }
            for (name, v) in [
                (c"DLSSG.MultiFrameCount", 1),
                (c"DLSSG.MultiFrameIndex", 1),
                (c"DLSSG.ColorBuffersHDR", self.shape.hdr.into()),
                (c"DLSSG.DepthInverted", self.shape.depth_reversed.into()),
                (c"DLSSG.CameraMotionIncluded", 1),
                (c"DLSSG.Reset", next.reset.into()),
                (c"DLSSG.NotRenderingGameFrames", 0),
                (c"DLSSG.OrthoProjection", 0),
                (c"DLSSG.MvecDilated", 0),
                (c"DLSSG.MvecJittered", 0),
                (c"DLSSG.MenuDetectionEnabled", 0),
            ] {
                p.set_uint(name, v);
            }
            let (size, guides) = (self.shape.size, self.shape.guides);
            for ([x, y, w, h], from, size) in [
                (
                    [
                        c"DLSSG.InputBackbufferSubrectBaseX",
                        c"DLSSG.InputBackbufferSubrectBaseY",
                        c"DLSSG.InputBackbufferSubrectWidth",
                        c"DLSSG.InputBackbufferSubrectHeight",
                    ],
                    next.color_from,
                    size,
                ),
                (
                    [
                        c"DLSSG.OutputInterpolatedSubrectBaseX",
                        c"DLSSG.OutputInterpolatedSubrectBaseY",
                        c"DLSSG.OutputInterpolatedSubrectWidth",
                        c"DLSSG.OutputInterpolatedSubrectHeight",
                    ],
                    next.output_from,
                    size,
                ),
                (
                    [
                        c"DLSSG.MVecsSubrectBaseX",
                        c"DLSSG.MVecsSubrectBaseY",
                        c"DLSSG.MVecsSubrectWidth",
                        c"DLSSG.MVecsSubrectHeight",
                    ],
                    next.motion_from,
                    guides,
                ),
                (
                    [
                        c"DLSSG.DepthSubrectBaseX",
                        c"DLSSG.DepthSubrectBaseY",
                        c"DLSSG.DepthSubrectWidth",
                        c"DLSSG.DepthSubrectHeight",
                    ],
                    next.depth_from,
                    guides,
                ),
            ] {
                p.set_uint(x, from[0]);
                p.set_uint(y, from[1]);
                p.set_uint(w, size[0]);
                p.set_uint(h, size[1]);
            }
            (self.runtime.functions).evaluate(commands.as_raw(), &self.handle, p)
        }
    }
}

impl Drop for Generator<'_> {
    fn drop(&mut self) {
        // SAFETY: criado por estas funções, e ninguém mais o usa.
        unsafe {
            (self.runtime.functions).release(&self.handle, &self.parameters);
        }
    }
}
