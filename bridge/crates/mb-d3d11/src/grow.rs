//! O DLSS num jogo em DirectX 11, seja qual for: o jogo desenha menor, a imagem é ampliada antes do HUD, e o HUD vai direto para a
//! grande. O jogo não sabe de nada disto.

use std::sync::{Mutex, PoisonError};

use mb_dlss::{Camera, D3d11, Frame, Mode, Noise, Runtime, Setup, Upscaler};
use mb_vr_d3d12::capture::Image;
use windows::Win32::Foundation::HMODULE;
use windows::Win32::Graphics::Direct3D::D3D_DRIVER_TYPE_UNKNOWN;
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Dxgi::IDXGIDevice;
use windows::core::{Interface, Result};

use crate::feed::{loose, made, readable};
use crate::targets::{Answer, Bound};

/// Uma imagem nossa que um programa da placa escreve e outro lê.
pub(crate) struct Paper {
    pub texture: ID3D11Texture2D,
    pub read: ID3D11ShaderResourceView,
    pub write: Option<ID3D11UnorderedAccessView>,
}

fn texture(
    device: &ID3D11Device,
    size: [u32; 2],
    format: DXGI_FORMAT,
    bind: D3D11_BIND_FLAG,
) -> Result<ID3D11Texture2D> {
    let desc = D3D11_TEXTURE2D_DESC {
        Width: size[0],
        Height: size[1],
        MipLevels: 1,
        ArraySize: 1,
        Format: format,
        SampleDesc: DXGI_SAMPLE_DESC {
            Count: 1,
            Quality: 0,
        },
        BindFlags: bind.0 as u32,
        ..Default::default()
    };
    let mut texture = None;
    // SAFETY: device vivo; estrutura completa.
    unsafe { device.CreateTexture2D(&desc, None, Some(&mut texture)) }?;
    made(texture)
}

impl Paper {
    pub fn new(device: &ID3D11Device, size: [u32; 2], format: DXGI_FORMAT) -> Result<Self> {
        let bind = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_UNORDERED_ACCESS;
        let texture = texture(device, size, format, bind)?;
        let (mut read, mut write) = (None, None);
        // SAFETY: device e textura vivos.
        unsafe {
            device.CreateShaderResourceView(&texture, None, Some(&mut read))?;
            device.CreateUnorderedAccessView(&texture, None, Some(&mut write))?;
        }
        Ok(Self {
            texture,
            read: made(read)?,
            write,
        })
    }
}

/// Onde o HUD passa a ser desenhado.
struct Canvas {
    texture: ID3D11Texture2D,
    /// Cada formato em que o jogo pode pedir a dele.
    targets: Vec<(DXGI_FORMAT, ID3D11RenderTargetView)>,
    depth: ID3D11DepthStencilView,
}

impl Canvas {
    fn new(device: &ID3D11Device, size: [u32; 2], format: DXGI_FORMAT) -> Result<Self> {
        let whole = texture(device, size, loose(format), D3D11_BIND_RENDER_TARGET)?;
        let mut kinds = vec![readable(format)];
        kinds.extend(match readable(format) {
            DXGI_FORMAT_R8G8B8A8_UNORM => Some(DXGI_FORMAT_R8G8B8A8_UNORM_SRGB),
            DXGI_FORMAT_B8G8R8A8_UNORM => Some(DXGI_FORMAT_B8G8R8A8_UNORM_SRGB),
            _ => None,
        });
        let target = |format| {
            let how = D3D11_RENDER_TARGET_VIEW_DESC {
                Format: format,
                ViewDimension: D3D11_RTV_DIMENSION_TEXTURE2D,
                ..Default::default()
            };
            let mut view = None;
            // SAFETY: device e textura vivos.
            unsafe { device.CreateRenderTargetView(&whole, Some(&how), Some(&mut view)) }?;
            Ok((format, made(view)?))
        };
        let deep = texture(
            device,
            size,
            DXGI_FORMAT_D32_FLOAT_S8X24_UINT,
            D3D11_BIND_DEPTH_STENCIL,
        )?;
        let mut depth = None;
        // SAFETY: device e textura vivos.
        unsafe { device.CreateDepthStencilView(&deep, None, Some(&mut depth)) }?;
        Ok(Self {
            targets: kinds.into_iter().map(target).collect::<Result<_>>()?,
            texture: whole,
            depth: made(depth)?,
        })
    }
}

/// O DLSS aberto num device. Fica de pé até o jogo fechar.
type Opened = (usize, std::result::Result<&'static Runtime<D3d11>, String>);

struct Open(Option<Opened>);

// SAFETY: a biblioteca só é chamada com a trava da entrega de imagens, uma thread por vez.
unsafe impl Send for Open {}

static OPEN: Mutex<Open> = Mutex::new(Open(None));

/// Carrega a biblioteca num device só nosso, fora da thread do jogo: a primeira vez leva segundos.
fn warm(game: &ID3D11Device) -> std::result::Result<(), String> {
    static WARM: Mutex<Option<std::result::Result<(), String>>> = Mutex::new(None);
    let mut done = WARM.lock().unwrap_or_else(PoisonError::into_inner);
    if let Some(done) = &*done {
        return done.clone();
    }
    let own = || {
        let mut own = None;
        // SAFETY: device vivo; a saída é nossa.
        unsafe {
            let adapter = game.cast::<IDXGIDevice>()?.GetAdapter()?;
            D3D11CreateDevice(
                &adapter,
                D3D_DRIVER_TYPE_UNKNOWN,
                HMODULE::default(),
                D3D11_CREATE_DEVICE_FLAG(0),
                None,
                D3D11_SDK_VERSION,
                Some(&mut own),
                None,
                None,
            )?;
        }
        made(own)
    };
    let own = own().map_err(|e| e.to_string());
    let result = own.and_then(|own| open(&own).map(drop));
    *done = Some(result.clone());
    result
}

fn open(device: &ID3D11Device) -> std::result::Result<Runtime<D3d11>, String> {
    let folders = mb_dlss::service::folders();
    let folders: Vec<_> = folders.iter().map(|p| p.as_path()).collect();
    Runtime::open(device, &folders, &std::env::temp_dir())
}

/// Só na thread do contexto principal: a biblioteca usa o contexto, e aberta fora dela, com o jogo desenhando, trava os dois.
fn runtime(device: &ID3D11Device) -> std::result::Result<&'static Runtime<D3d11>, String> {
    let mut last = OPEN.lock().unwrap_or_else(PoisonError::into_inner);
    let id = device.as_raw() as usize;
    if let Some((_, ready)) = last.0.as_ref().filter(|(d, _)| *d == id) {
        return ready.clone();
    }
    let ready = open(device).map(|r| &*Box::leak(Box::new(r)));
    last.0 = Some((id, ready.clone()));
    ready
}

/// Solte na thread do contexto principal, como [`Self::draw`].
pub(crate) struct Grow {
    device: ID3D11Device,
    upscaler: Option<Upscaler<'static, D3d11>>,
    mode: Mode,
    from: [u32; 2],
    to: [u32; 2],
    /// O que o DLSS fez, sem o HUD.
    pub clean: Paper,
    canvas: Canvas,
}

/// O que o DLSS precisa de um quadro, no tamanho em que o jogo desenha.
pub(crate) struct Small<'a> {
    pub color: &'a ID3D11Texture2D,
    pub depth: &'a ID3D11Texture2D,
    pub motion: &'a ID3D11Texture2D,
    pub reversed: bool,
    pub jitter: [f32; 2],
    pub reset: bool,
}

impl Grow {
    pub fn new(
        device: &ID3D11Device,
        image: Image,
        mode: Mode,
    ) -> std::result::Result<Self, String> {
        warm(device)?;
        let from = [image.width, image.height];
        let to = mode.output(from);
        let make = || {
            Ok::<_, windows::core::Error>(Self {
                device: device.clone(),
                upscaler: None,
                mode,
                from,
                to,
                clean: Paper::new(device, to, readable(image.format))?,
                canvas: Canvas::new(device, to, image.format)?,
            })
        };
        make().map_err(|e| e.to_string())
    }

    pub fn size(&self) -> [u32; 2] {
        self.to
    }

    /// A imagem com o HUD.
    pub fn canvas(&self) -> &ID3D11Texture2D {
        &self.canvas.texture
    }

    /// Quanto deslocar o ponto amostrado do quadro `frame`.
    pub fn jitter(&self, frame: u64) -> [f32; 2] {
        mb_dlss::jitter(frame, self.from, self.to)
    }

    /// Amplia, e deixa a grande pronta para o HUD. O contexto fica com outras coisas ligadas.
    pub fn draw(
        &mut self,
        context: &ID3D11DeviceContext,
        small: &Small,
    ) -> std::result::Result<(), String> {
        let setup = Setup {
            mode: self.mode,
            input: self.from,
            output: self.to,
            hdr: false,
            depth_reversed: small.reversed,
            noise: Noise::None,
        };
        let fresh = !self.upscaler.as_ref().is_some_and(|u| u.setup() == setup);
        if fresh {
            self.upscaler = None;
            self.upscaler = Some(runtime(&self.device)?.upscaler(context, setup)?);
        }
        let Some(upscaler) = &mut self.upscaler else {
            return Ok(());
        };
        let resource = |t: &ID3D11Texture2D| t.cast::<ID3D11Resource>().map_err(|e| e.to_string());
        let (color, depth) = (resource(small.color)?, resource(small.depth)?);
        let (motion, output) = (resource(small.motion)?, resource(&self.clean.texture)?);
        let frame = Frame {
            color: &color,
            color_from: [0; 2],
            depth: &depth,
            depth_from: [0; 2],
            motion: &motion,
            motion_from: [0; 2],
            motion_scale: self.from.map(|v| v as f32),
            output: &output,
            output_from: [0; 2],
            jitter: small.jitter,
            camera: Camera::default(),
            guides: &[],
            reset: small.reset || fresh,
        };
        // SAFETY: texturas deste device, vivas enquanto ele viver; na thread do contexto principal.
        unsafe {
            upscaler.draw(context, &frame)?;
            context.CopySubresourceRegion(&self.canvas.texture, 0, 0, 0, 0, &output, 0, None);
            let both = (D3D11_CLEAR_DEPTH | D3D11_CLEAR_STENCIL).0;
            context.ClearDepthStencilView(&self.canvas.depth, both, 1.0, 0);
        }
        Ok(())
    }

    pub fn target(&self, format: DXGI_FORMAT) -> Option<&ID3D11RenderTargetView> {
        let mut all = self.canvas.targets.iter();
        all.find(|(f, _)| *f == format).map(|(_, target)| target)
    }

    /// O jogo pediu a imagem do HUD: a nossa, no lugar.
    pub fn instead(&self, bound: &Bound) -> Option<Answer> {
        let format = bound.format(0)?;
        let target = self.target(format)?;
        Some(Answer::Instead {
            target: target.clone(),
            depth: Some(self.canvas.depth.clone()),
            times: [0, 1].map(|i| self.to[i] as f32 / self.from[i] as f32),
        })
    }
}
