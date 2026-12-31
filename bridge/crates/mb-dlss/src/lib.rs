//! # mb-dlss
//!
//! O DLSS do ModBridge. Quem usa entrega a imagem pequena, a profundidade e o movimento de cada ponto, e recebe a grande. O jogo não
//! precisa ter DLSS, e o dele, se existir, não é usado. **Não conhece nenhum jogo.** Direct3D 12 ([`D3d12`]) e 11 ([`D3d11`]).
//!
//! ```text
//!  cor + profundidade + vetores + tremor ─► Upscaler ─► cor no tamanho de saída
//! ```
//!
//! - Um [`Upscaler`] guarda um histórico: em VR, um para cada olho.
//! - O **tremor** é obrigatório para a imagem ganhar detalhe: a câmera anda uma fração de ponto a cada quadro ([`jitter`]).
//! - Imagem de traçado de raios, ainda com ruído, sai limpa e ampliada de uma vez só, com o que o jogo sabe da cena ([`Guide`]).
//!   Precisa também de `nvngx_dlssd.dll`.
//! - Precisa de uma placa RTX e do arquivo `nvngx_dlss.dll`, da NVIDIA, em uma das pastas de [`Runtime::open`].
//!
//! Chamadas descritas a partir dos cabeçalhos públicos do DLSS SDK (`nvsdk_ngx.h`, `nvsdk_ngx_params.h`), (c) NVIDIA CORPORATION.

#![cfg(all(windows, target_arch = "x86_64"))]

pub mod crisp;
pub mod eyes;
pub mod keep;
pub mod later;
mod layers;
pub mod middle;
mod ngx;
pub mod seats;
pub mod service;

use std::ffi::{CStr, c_void};
use std::marker::PhantomData;
use std::path::Path;
use std::sync::atomic::{AtomicU64, Ordering::Relaxed};

use windows::Win32::Graphics::Direct3D11::{ID3D11Device, ID3D11DeviceContext, ID3D11Resource};
use windows::Win32::Graphics::Direct3D12::{
    ID3D12Device, ID3D12GraphicsCommandList, ID3D12Resource,
};
use windows::core::Interface;

use ngx::{Feature, Functions, Handle, Parameters};

/// Do mais nítido ao mais leve.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Mode {
    /// No tamanho cheio: só melhora a imagem.
    Dlaa,
    Quality,
    Balanced,
    Performance,
    Ultra,
}

impl Mode {
    /// Como o menu o chama.
    pub fn name(self) -> &'static str {
        match self {
            Self::Dlaa => "DLAA",
            Self::Quality => "Qualidade",
            Self::Balanced => "Equilibrado",
            Self::Performance => "Desempenho",
            Self::Ultra => "Ultradesempenho",
        }
    }

    fn scale(self) -> f64 {
        match self {
            Self::Dlaa => 1.0,
            Self::Quality => 2.0 / 3.0,
            Self::Balanced => 0.58,
            Self::Performance => 0.5,
            Self::Ultra => 1.0 / 3.0,
        }
    }

    /// O tamanho da imagem do jogo para uma saída de `output`.
    pub fn input(self, output: [u32; 2]) -> [u32; 2] {
        output.map(|v| ((f64::from(v) * self.scale()).round() as u32).max(1))
    }

    /// O tamanho da saída para um jogo que desenha em `input`.
    pub fn output(self, input: [u32; 2]) -> [u32; 2] {
        input.map(|v| (f64::from(v) / self.scale()).round() as u32)
    }

    fn value(self) -> i32 {
        match self {
            Self::Performance => 0,
            Self::Balanced => 1,
            Self::Quality => 2,
            Self::Ultra => 3,
            Self::Dlaa => 5,
        }
    }
}

/// O tremor do quadro `frame`, em pontos da imagem pequena, de -0,5 a 0,5: a sequência de Halton (2, 3), com mais passos quanto
/// maior a ampliação.
pub fn jitter(frame: u64, input: [u32; 2], output: [u32; 2]) -> [f32; 2] {
    let grow = f64::from(output[0]) / f64::from(input[0].max(1));
    let steps = (8.0 * grow * grow).ceil().max(8.0) as u64;
    let i = frame % steps + 1;
    [halton(i, 2) - 0.5, halton(i, 3) - 0.5]
}

fn halton(mut i: u64, base: u64) -> f32 {
    let (mut part, mut sum) = (1.0f64, 0.0f64);
    while i > 0 {
        part /= base as f64;
        sum += part * (i % base) as f64;
        i /= base;
    }
    sum as f32
}

/// O ruído do traçado de raios na cor de entrada.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Noise {
    /// Já saiu limpa do jogo, ou nunca teve.
    #[default]
    None,
    /// Tem, e a aspereza vem à parte ([`Guide::Roughness`]).
    Separate,
    /// Tem, e a aspereza vem junto de [`Guide::Normals`].
    Packed,
}

/// O que o jogo sabe da cena e ajuda a tirar o ruído, no tamanho da imagem pequena.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Guide {
    /// A cor do material, sem luz.
    DiffuseAlbedo,
    /// A cor do reflexo do material.
    SpecularAlbedo,
    /// Para onde a superfície aponta, no mundo. Com [`Noise::Packed`], a aspereza vem no quarto canal.
    Normals,
    Roughness,
    /// A cor do que aparece no reflexo.
    ReflectedAlbedo,
    /// Quão longe está o que aparece no reflexo.
    SpecularHitDistance,
    DiffuseHitDistance,
    /// A cor antes de vidros, hologramas e fumaça.
    BeforeTransparency,
    AfterTransparency,
    BeforeParticles,
    AfterParticles,
    /// Onde a pele deixa a luz passar.
    Subsurface,
    /// Onde o passado não vale: hologramas, telas e luzes que mudam sem se mover. Serve também sem ruído.
    Changing,
}

impl Guide {
    /// Sem estes não dá para tirar o ruído. A aspereza, só com [`Noise::Separate`].
    pub const NEEDED: [Self; 3] = [Self::DiffuseAlbedo, Self::SpecularAlbedo, Self::Normals];

    const ALL: [Self; 13] = [
        Self::DiffuseAlbedo,
        Self::SpecularAlbedo,
        Self::Normals,
        Self::Roughness,
        Self::ReflectedAlbedo,
        Self::SpecularHitDistance,
        Self::DiffuseHitDistance,
        Self::BeforeTransparency,
        Self::AfterTransparency,
        Self::BeforeParticles,
        Self::AfterParticles,
        Self::Subsurface,
        Self::Changing,
    ];

    /// A textura e o canto dela.
    fn names(self) -> [&'static CStr; 3] {
        match self {
            Self::DiffuseAlbedo => [
                c"DLSS.Input.DiffuseAlbedo",
                c"DLSS.Input.DiffuseAlbedo.Subrect.Base.X",
                c"DLSS.Input.DiffuseAlbedo.Subrect.Base.Y",
            ],
            Self::SpecularAlbedo => [
                c"DLSS.Input.SpecularAlbedo",
                c"DLSS.Input.SpecularAlbedo.Subrect.Base.X",
                c"DLSS.Input.SpecularAlbedo.Subrect.Base.Y",
            ],
            Self::Normals => [
                c"GBuffer.Normals",
                c"DLSS.Input.Normals.Subrect.Base.X",
                c"DLSS.Input.Normals.Subrect.Base.Y",
            ],
            Self::Roughness => [
                c"GBuffer.Roughness",
                c"DLSS.Input.Roughness.Subrect.Base.X",
                c"DLSS.Input.Roughness.Subrect.Base.Y",
            ],
            Self::ReflectedAlbedo => [
                c"DLSSD.ReflectedAlbedo",
                c"DLSSD.ReflectedAlbedo.Subrect.Base.X",
                c"DLSSD.ReflectedAlbedo.Subrect.Base.Y",
            ],
            Self::SpecularHitDistance => [
                c"DLSSD.SpecularHitDistance",
                c"DLSSD.SpecularHitDistance.Subrect.Base.X",
                c"DLSSD.SpecularHitDistance.Subrect.Base.Y",
            ],
            Self::DiffuseHitDistance => [
                c"DLSSD.DiffuseHitDistance",
                c"DLSSD.DiffuseHitDistance.Subrect.Base.X",
                c"DLSSD.DiffuseHitDistance.Subrect.Base.Y",
            ],
            Self::BeforeTransparency => [
                c"DLSSD.ColorBeforeTransparency",
                c"DLSSD.ColorBeforeTransparency.Subrect.Base.X",
                c"DLSSD.ColorBeforeTransparency.Subrect.Base.Y",
            ],
            Self::AfterTransparency => [
                c"DLSSD.ColorAfterTransparency",
                c"DLSSD.ColorAfterTransparency.Subrect.Base.X",
                c"DLSSD.ColorAfterTransparency.Subrect.Base.Y",
            ],
            Self::BeforeParticles => [
                c"DLSSD.ColorBeforeParticles",
                c"DLSSD.ColorBeforeParticles.Subrect.Base.X",
                c"DLSSD.ColorBeforeParticles.Subrect.Base.Y",
            ],
            Self::AfterParticles => [
                c"DLSSD.ColorAfterParticles",
                c"DLSSD.ColorAfterParticles.Subrect.Base.X",
                c"DLSSD.ColorAfterParticles.Subrect.Base.Y",
            ],
            Self::Subsurface => [
                c"DLSSD.ScreenSpaceSubsurfaceScatteringGuide",
                c"DLSSD.ScreenSpaceSubsurfaceScatteringGuide.Subrect.Base.X",
                c"DLSSD.ScreenSpaceSubsurfaceScatteringGuide.Subrect.Base.Y",
            ],
            Self::Changing => [
                c"DLSS.Input.Bias.Current.Color.Mask",
                c"DLSS.Input.Bias.Current.Color.Subrect.Base.X",
                c"DLSS.Input.Bias.Current.Color.Subrect.Base.Y",
            ],
        }
    }
}

/// Matrizes de vetor em linha, sem o tremor.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
#[repr(C)]
pub struct Camera {
    pub world_to_view: [[f32; 4]; 4],
    pub view_to_clip: [[f32; 4]; 4],
}

/// O que o jogo entrega, e não muda de um quadro para o outro.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Setup {
    pub mode: Mode,
    pub input: [u32; 2],
    pub output: [u32; 2],
    /// Cor linear, antes do ajuste de brilho do jogo.
    pub hdr: bool,
    /// Perto = 1 e longe = 0.
    pub depth_reversed: bool,
    pub noise: Noise,
}

static WORKING: std::sync::Mutex<Option<(std::time::Instant, Setup)>> = std::sync::Mutex::new(None);

/// O que o DLSS ampliou por último, se foi agora há pouco.
pub fn working() -> Option<Setup> {
    let last = *WORKING.lock().unwrap_or_else(|e| e.into_inner());
    last.filter(|(at, _)| at.elapsed().as_secs() < 1)
        .map(|(_, s)| s)
}

/// Um quadro. As texturas podem ser maiores: vale a parte que começa em `*_from`, do tamanho combinado no [`Setup`].
#[derive(Debug, Clone, Copy)]
pub struct Frame<'a, R> {
    pub color: &'a R,
    pub color_from: [u32; 2],
    pub depth: &'a R,
    pub depth_from: [u32; 2],
    /// Por ponto da imagem pequena, de onde ele veio.
    pub motion: &'a R,
    pub motion_from: [u32; 2],
    /// Vetor vezes isto = pontos da imagem pequena, para a direita e para baixo.
    pub motion_scale: [f32; 2],
    /// Com acesso de escrita sem ordem (UAV).
    pub output: &'a R,
    pub output_from: [u32; 2],
    /// Quanto o ponto amostrado andou neste quadro, em pontos da imagem pequena, para a direita e para baixo ([`jitter`]).
    pub jitter: [f32; 2],
    /// Só para tirar o ruído, como `guides`.
    pub camera: Camera,
    /// Cada uma com o canto em que começa.
    pub guides: &'a [(Guide, &'a R, [u32; 2])],
    /// O passado não vale: corte de cena ou quadro perdido.
    pub reset: bool,
}

/// Uma versão do Direct3D.
pub trait Api: sealed::Sealed {
    type Device: Interface;
    /// Onde os comandos são gravados.
    type Commands: Interface;
    type Resource: Interface;
    #[doc(hidden)]
    const NAME: &'static str;
    #[doc(hidden)]
    const RESOURCE_SLOT: usize;
    /// `None` = o driver segura sozinho o que a placa ainda usa.
    #[doc(hidden)]
    fn used(_commands: &Self::Commands) -> Option<later::Use> {
        None
    }
}

mod sealed {
    pub trait Sealed {}
    impl Sealed for super::D3d11 {}
    impl Sealed for super::D3d12 {}
}

/// Cor, profundidade e vetores no estado `NON_PIXEL_SHADER_RESOURCE`; a saída em `UNORDERED_ACCESS`. A lista de comandos volta com
/// outros descritores e outro programa: num jogo, use [`keep::around`].
pub enum D3d12 {}

/// O contexto imediato. O que estava ligado nele pode mudar.
pub enum D3d11 {}

impl Api for D3d12 {
    type Device = ID3D12Device;
    type Commands = ID3D12GraphicsCommandList;
    type Resource = ID3D12Resource;
    const NAME: &'static str = "D3D12";
    const RESOURCE_SLOT: usize = ngx::SET_D3D12;

    fn used(commands: &Self::Commands) -> Option<later::Use> {
        Some(later::used(commands))
    }
}

impl Api for D3d11 {
    type Device = ID3D11Device;
    type Commands = ID3D11DeviceContext;
    type Resource = ID3D11Resource;
    const NAME: &'static str = "D3D11";
    const RESOURCE_SLOT: usize = ngx::SET_D3D11;
}

/// O DLSS pronto num device. A biblioteca fica de pé até o processo fechar, e segura o device: soltá-lo antes dela derruba o
/// processo na saída, e o jogo pode ter o DLSS dele no mesmo device.
pub struct Runtime<A: Api> {
    functions: Functions,
    _api: PhantomData<fn() -> A>,
}

impl<A: Api> Runtime<A> {
    /// `folders`: onde procurar `nvngx_dlss.dll`, em ordem. `data`: uma pasta em que se possa escrever. Leva um tempo: fora da thread
    /// do jogo.
    pub fn open(device: &A::Device, folders: &[&Path], data: &Path) -> Result<Self, String> {
        let ready = Self::start(device, folders, data)?;
        // SAFETY: a biblioteca acabou de ser iniciada.
        let answer = unsafe { ready.functions.capabilities() }?;
        // SAFETY: parâmetros vivos, e a saída é um inteiro.
        let available = unsafe { answer.int(c"SuperSampling.Available") };
        if available != Some(1) {
            // SAFETY: idem.
            let old = unsafe { answer.int(c"SuperSampling.NeedsUpdatedDriver") };
            return Err(match old {
                Some(1) => "o driver da placa é antigo demais para o DLSS".into(),
                _ => "esta placa não tem DLSS, ou falta o arquivo nvngx_dlss.dll".into(),
            });
        }
        Ok(ready)
    }

    /// O mesmo, sem conferir se há DLSS: para quem só vai gerar quadros ([`middle`]).
    pub fn start(device: &A::Device, folders: &[&Path], data: &Path) -> Result<Self, String> {
        let functions = Functions::load(A::NAME)?;
        // SAFETY: device vivo, da mesma versão das funções.
        unsafe { functions.init(device.as_raw(), folders, data) }?;
        std::mem::forget(device.clone());
        Ok(Self {
            functions,
            _api: PhantomData,
        })
    }

    /// Um DLSS com histórico próprio. Grava comandos em `commands`, que precisam rodar antes do primeiro [`Upscaler::draw`].
    pub fn upscaler(
        &self,
        commands: &A::Commands,
        setup: Setup,
    ) -> Result<Upscaler<'_, A>, String> {
        const MOTION_SMALL: i32 = 1 << 1;
        let flags = i32::from(setup.hdr)
            | MOTION_SMALL
            | i32::from(setup.depth_reversed) << 3
            // Sem o brilho do jogo, o DLSS acha o dele.
            | i32::from(setup.hdr && setup.noise == Noise::None) << 6;
        let feature = match setup.noise {
            Noise::None => Feature::Upscale,
            _ => Feature::Denoise,
        };
        // SAFETY: biblioteca iniciada em `open`; comandos do mesmo device.
        unsafe {
            let p = self.functions.parameters()?;
            p.set_uint(c"CreationNodeMask", 1);
            p.set_uint(c"VisibilityNodeMask", 1);
            p.set_uint(c"Width", setup.input[0]);
            p.set_uint(c"Height", setup.input[1]);
            p.set_uint(c"OutWidth", setup.output[0]);
            p.set_uint(c"OutHeight", setup.output[1]);
            p.set_int(c"PerfQualityValue", setup.mode.value());
            p.set_int(c"DLSS.Feature.Create.Flags", flags);
            p.set_int(c"DLSS.Enable.Output.Subrects", 1);
            if feature == Feature::Denoise {
                p.set_int(c"DLSS.Denoise.Mode", 1);
                p.set_uint(
                    c"DLSS.Roughness.Mode",
                    (setup.noise == Noise::Packed).into(),
                );
                // A profundidade é a da placa, e não em metros.
                p.set_uint(c"DLSS.Use.HW.Depth", 1);
            }
            let handle = self.functions.create(commands.as_raw(), feature, &p)?;
            MADE.fetch_add(1, Relaxed);
            Ok(Upscaler {
                runtime: self,
                parameters: p,
                handle,
                setup,
                _api: PhantomData,
            })
        }
    }
}

/// Quantos já foram criados. Cada criação custa caro: o número só pode subir quando o tamanho ou o modo muda.
pub static MADE: AtomicU64 = AtomicU64::new(0);

/// Um DLSS com o seu histórico. No Direct3D 12, só pode ser solto depois de a placa terminar o último [`Self::draw`].
pub struct Upscaler<'a, A: Api> {
    runtime: &'a Runtime<A>,
    parameters: Parameters,
    handle: Handle,
    setup: Setup,
    _api: PhantomData<fn() -> A>,
}

impl<A: Api> Upscaler<'_, A> {
    pub fn setup(&self) -> Setup {
        self.setup
    }

    /// Grava em `commands` a ampliação de um quadro.
    ///
    /// # Safety
    /// As texturas são do mesmo device, estão no estado que [`D3d12`] pede e vivem até a placa terminar.
    pub unsafe fn draw(
        &mut self,
        commands: &A::Commands,
        frame: &Frame<'_, A::Resource>,
    ) -> Result<(), String> {
        let p = &self.parameters;
        // SAFETY: contrato desta função; os parâmetros são deste objeto.
        unsafe {
            for (name, r) in [
                (c"Color", frame.color),
                (c"Depth", frame.depth),
                (c"MotionVectors", frame.motion),
                (c"Output", frame.output),
            ] {
                p.set_resource(A::RESOURCE_SLOT, name, r.as_raw().cast::<c_void>());
            }
            for (x, y, from) in [
                (
                    c"DLSS.Input.Color.Subrect.Base.X",
                    c"DLSS.Input.Color.Subrect.Base.Y",
                    frame.color_from,
                ),
                (
                    c"DLSS.Input.Depth.Subrect.Base.X",
                    c"DLSS.Input.Depth.Subrect.Base.Y",
                    frame.depth_from,
                ),
                (
                    c"DLSS.Input.MV.Subrect.Base.X",
                    c"DLSS.Input.MV.Subrect.Base.Y",
                    frame.motion_from,
                ),
                (
                    c"DLSS.Output.Subrect.Base.X",
                    c"DLSS.Output.Subrect.Base.Y",
                    frame.output_from,
                ),
                (
                    c"DLSS.Render.Subrect.Dimensions.Width",
                    c"DLSS.Render.Subrect.Dimensions.Height",
                    self.setup.input,
                ),
            ] {
                p.set_uint(x, from[0]);
                p.set_uint(y, from[1]);
            }
            for guide in Guide::ALL {
                let [name, x, y] = guide.names();
                // O que não veio neste quadro sai: os parâmetros guardam o do anterior.
                let given = frame.guides.iter().find(|(g, ..)| *g == guide);
                let texture = given.map_or(std::ptr::null_mut(), |(_, t, _)| t.as_raw());
                let from = given.map_or([0; 2], |(.., from)| *from);
                p.set_resource(A::RESOURCE_SLOT, name, texture.cast());
                p.set_uint(x, from[0]);
                p.set_uint(y, from[1]);
            }
            let camera = &raw const frame.camera;
            p.set_pointer(
                c"WorldToViewMatrix",
                (&raw const (*camera).world_to_view).cast(),
            );
            p.set_pointer(
                c"ViewToClipMatrix",
                (&raw const (*camera).view_to_clip).cast(),
            );
            // O DLSS pergunta quanto a imagem andou: o contrário do ponto amostrado.
            p.set_float(c"Jitter.Offset.X", -frame.jitter[0]);
            p.set_float(c"Jitter.Offset.Y", -frame.jitter[1]);
            p.set_float(c"MV.Scale.X", frame.motion_scale[0]);
            p.set_float(c"MV.Scale.Y", frame.motion_scale[1]);
            p.set_float(c"Sharpness", 0.0);
            p.set_float(c"DLSS.Pre.Exposure", 1.0);
            p.set_float(c"DLSS.Exposure.Scale", 1.0);
            p.set_int(c"Reset", i32::from(frame.reset));
            let functions = &self.runtime.functions;
            functions.evaluate(commands.as_raw(), &self.handle, p)?;
        }
        let now = Some((std::time::Instant::now(), self.setup));
        *WORKING.lock().unwrap_or_else(|e| e.into_inner()) = now;
        Ok(())
    }
}

impl<A: Api> Drop for Upscaler<'_, A> {
    fn drop(&mut self) {
        // SAFETY: criado por estas funções, e ninguém mais o usa.
        unsafe {
            (self.runtime.functions).release(&self.handle, &self.parameters);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn each_mode_asks_for_its_size() {
        let input = |m: Mode| m.input([4128, 2208]);
        assert_eq!(input(Mode::Dlaa), [4128, 2208]);
        assert_eq!(input(Mode::Quality), [2752, 1472]);
        assert_eq!(input(Mode::Balanced), [2394, 1281]);
        assert_eq!(input(Mode::Performance), [2064, 1104]);
        assert_eq!(input(Mode::Ultra), [1376, 736]);
    }

    #[test]
    fn the_jitter_covers_the_pixel_and_comes_back_to_the_middle() {
        let all: Vec<_> = (0..32)
            .map(|i| jitter(i, [640, 360], [1280, 720]))
            .collect();
        assert!(all.iter().flatten().all(|v| v.abs() <= 0.5));
        for axis in 0..2 {
            let sum: f32 = all.iter().map(|j| j[axis]).sum();
            assert!((sum / 32.0).abs() < 0.03, "{sum}");
        }
        assert_eq!(jitter(32, [640, 360], [1280, 720]), all[0]);
    }
}
