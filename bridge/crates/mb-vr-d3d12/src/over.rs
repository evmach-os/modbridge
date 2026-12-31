//! Uma saída de imagem nossa por cima da janela do jogo, no nosso ritmo. O jogo continua mostrando a dele embaixo e nunca espera por
//! nós. Só vale para jogo em janela ou sem bordas: a tela cheia exclusiva não deixa nada por cima.

use std::sync::atomic::{AtomicBool, Ordering::*};

use windows::Win32::Foundation::{DXGI_STATUS_OCCLUDED, HWND, RECT, S_OK};
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::DirectComposition::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Dxgi::*;
use windows::Win32::UI::WindowsAndMessaging::GetClientRect;
use windows::core::{Error, HRESULT, Interface, Result};

use crate::board::Board;
use crate::capture::Image;
use crate::color::Source as Color;
use crate::layer::{self, Layer};
use crate::{gpu, guest, hooks, notice};

const BUFFERS: usize = 3;
const WAIT_MS: u32 = 1000;

/// Há uma saída nossa na tela que sabe pôr a camada: quem a tira da imagem do jogo só pode fazê-lo agora.
pub static TAKES_LAYER: AtomicBool = AtomicBool::new(false);

/// Há uma saída nossa na janela do jogo.
static COVERS: AtomicBool = AtomicBool::new(false);

/// Ver [`COVERS`].
pub fn covers() -> bool {
    COVERS.load(Acquire)
}

/// O que o `Present` do jogo deve responder. Coberto pela nossa saída, o Windows diz que ele não está visível, e há jogo que então
/// para de desenhar.
pub fn answer(result: HRESULT) -> HRESULT {
    if result == DXGI_STATUS_OCCLUDED && covers() {
        return S_OK;
    }
    result
}

/// Só para testes: a fita grava a nossa saída, e não a do jogo embaixo dela.
#[cfg(debug_assertions)]
pub static LIVE: AtomicBool = AtomicBool::new(false);

/// Só para testes: quantas saídas já nasceram.
#[cfg(debug_assertions)]
pub static BORN: std::sync::atomic::AtomicUsize = std::sync::atomic::AtomicUsize::new(0);

struct Frame {
    allocator: ID3D12CommandAllocator,
    list: ID3D12GraphicsCommandList,
    done: u64,
    /// O que este quadro lê, vivo até a GPU terminar.
    source: [Option<ID3D12Resource>; 2],
}

/// A saída presa à janela.
struct Attached {
    composition: IDCompositionDevice,
    visual: IDCompositionVisual,
    /// Soltar tira a nossa imagem da janela.
    _target: IDCompositionTarget,
}

impl Attached {
    /// O `Present` do jogo que cair aqui já precisa de [`answer`].
    fn new(window: HWND, swapchain: &IDXGISwapChain3) -> Result<Self> {
        COVERS.store(true, Release);
        // SAFETY: a janela pode ter sumido: aí a chamada só falha. Os objetos vivem durante as chamadas.
        unsafe {
            let composition: IDCompositionDevice = DCompositionCreateDevice(None)?;
            let target = composition.CreateTargetForHwnd(window, true)?;
            let visual = composition.CreateVisual()?;
            visual.SetContent(swapchain)?;
            visual.SetBitmapInterpolationMode(DCOMPOSITION_BITMAP_INTERPOLATION_MODE_LINEAR)?;
            target.SetRoot(&visual)?;
            Ok(Self {
                composition,
                visual,
                _target: target,
            })
        }
    }
}

pub struct Over {
    queue: ID3D12CommandQueue,
    swapchain: IDXGISwapChain3,
    /// Só a partir da primeira imagem.
    place: Option<Attached>,
    layer: Option<Layer>,
    /// Os avisos por cima de cada imagem nossa, também das geradas.
    board: Board,
    hdr: bool,
    frames: Vec<Frame>,
    fence: ID3D12Fence,
    sent: u64,
    window: HWND,
    image: Image,
    /// Tamanho da janela para o qual a imagem já está esticada.
    fits: [i32; 2],
}

/// O formato da saída: a composição não aceita os sRGB, que têm os mesmos bits.
pub(crate) fn plain(format: DXGI_FORMAT) -> DXGI_FORMAT {
    match format {
        DXGI_FORMAT_R8G8B8A8_UNORM_SRGB => DXGI_FORMAT_R8G8B8A8_UNORM,
        DXGI_FORMAT_B8G8R8A8_UNORM_SRGB => DXGI_FORMAT_B8G8R8A8_UNORM,
        other => other,
    }
}

/// Ver [`crate::flat::paints`].
pub(crate) fn paints(format: DXGI_FORMAT) -> bool {
    layer::blended(plain(format)).is_some()
}

impl Over {
    pub fn new(device: &ID3D12Device, window: HWND, image: Image, color: Color) -> Result<Self> {
        // SAFETY: device vivo; estruturas completas, vivas durante as chamadas.
        unsafe {
            let queue: ID3D12CommandQueue =
                device.CreateCommandQueue(&D3D12_COMMAND_QUEUE_DESC {
                    Type: D3D12_COMMAND_LIST_TYPE_DIRECT,
                    Priority: D3D12_COMMAND_QUEUE_PRIORITY_HIGH.0,
                    ..Default::default()
                })?;
            let desc = DXGI_SWAP_CHAIN_DESC1 {
                Width: image.width,
                Height: image.height,
                Format: plain(image.format),
                SampleDesc: gpu::ONE_SAMPLE,
                BufferUsage: DXGI_USAGE_RENDER_TARGET_OUTPUT,
                BufferCount: BUFFERS as u32,
                Scaling: DXGI_SCALING_STRETCH,
                SwapEffect: DXGI_SWAP_EFFECT_FLIP_DISCARD,
                AlphaMode: DXGI_ALPHA_MODE_IGNORE,
                ..Default::default()
            };
            let factory =
                hooks::factory().map_err(|e| Error::new(windows::Win32::Foundation::E_FAIL, e))?;
            let swapchain: IDXGISwapChain3 =
                hooks::quietly(|| factory.CreateSwapChainForComposition(&queue, &desc, None))?
                    .cast()?;
            // A primeira vez é aqui, vazia: uma sobreposição pode demorar nela. Só a partir de `show` ela fica na janela.
            hooks::quietly(|| swapchain.Present(0, DXGI_PRESENT(0))).ok()?;
            if let Some(space) = color.declared {
                hooks::quietly(|| swapchain.SetColorSpace1(space))?;
            }
            #[cfg(debug_assertions)]
            BORN.fetch_add(1, Relaxed);
            let frames = (0..BUFFERS)
                .map(|_| {
                    gpu::command_list(device).map(|(allocator, list)| Frame {
                        allocator,
                        list,
                        done: 0,
                        source: [None, None],
                    })
                })
                .collect::<Result<_>>()?;
            guest::prepare(device, image)?;
            Ok(Self {
                fence: device.CreateFence(0, D3D12_FENCE_FLAG_NONE)?,
                queue,
                swapchain,
                place: None,
                layer: layer::blended(plain(image.format))
                    .map(|format| Layer::new(device, format, BUFFERS))
                    .transpose()?,
                board: Board::new(device),
                hdr: color.declared == Some(DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020),
                frames,
                sent: 0,
                window,
                image,
                fits: [0; 2],
            })
        }
    }

    /// A fila em que as imagens são lidas.
    pub fn queue(&self) -> &ID3D12CommandQueue {
        &self.queue
    }

    pub fn fits(&self, window: HWND, image: Image) -> bool {
        self.window == window && self.image == image
    }

    /// Mostra já. `texture`: do tamanho e formato da imagem do jogo, em `COMMON`. `layer`: ver [`Layer::draw`].
    pub fn show(&mut self, texture: &ID3D12Resource, layer: Option<&ID3D12Resource>) -> Result<()> {
        // SAFETY: objetos deste device; cada lista só é reusada depois que a placa terminou com ela.
        unsafe {
            let i = self.swapchain.GetCurrentBackBufferIndex() as usize;
            if !gpu::wait(&self.fence, self.frames[i].done, WAIT_MS) {
                return Err(Error::new(
                    DXGI_ERROR_WAIT_TIMEOUT,
                    "a placa não terminou o quadro anterior da nossa saída",
                ));
            }
            let buffer: ID3D12Resource = self.swapchain.GetBuffer(i as u32)?;
            let frame = &mut self.frames[i];
            let list = &frame.list;
            frame.allocator.Reset()?;
            list.Reset(&frame.allocator, None)?;
            let rest = D3D12_RESOURCE_STATE_COMMON;
            let (from, to) = (
                D3D12_RESOURCE_STATE_COPY_SOURCE,
                D3D12_RESOURCE_STATE_COPY_DEST,
            );
            gpu::transition(list, texture, rest, from);
            gpu::transition(list, &buffer, rest, to);
            let [a, b] = [&buffer, texture].map(gpu::first_subresource);
            list.CopyTextureRegion(&a, 0, 0, 0, &b, None);
            let target = D3D12_RESOURCE_STATE_RENDER_TARGET;
            gpu::transition(list, &buffer, to, target);
            if let Some((paint, layer)) = self.layer.as_ref().zip(layer) {
                let size = (self.image.width, self.image.height);
                paint.draw(list, i, layer, &buffer, size);
            }
            let guests = guest::draw(list, i, &buffer, self.image);
            gpu::transition(list, &buffer, target, rest);
            gpu::transition(list, texture, from, rest);
            list.Close()?;
            self.queue.ExecuteCommandLists(&[Some(frame.list.cast()?)]);
            if guests {
                guest::sent(&self.queue)?;
            }
            if notice::any() {
                self.board.draw(&self.queue, &buffer, self.image, self.hdr);
            }
            #[cfg(debug_assertions)]
            {
                LIVE.store(true, Relaxed);
                if crate::tape::is_armed() {
                    crate::tape::shown(&self.queue, &buffer);
                }
            }
            hooks::quietly(|| self.swapchain.Present(0, DXGI_PRESENT(0))).ok()?;
            self.sent += 1;
            self.queue.Signal(&self.fence, self.sent)?;
            frame.done = self.sent;
            frame.source = [Some(texture.clone()), layer.cloned()];
        }
        TAKES_LAYER.store(self.layer.is_some(), Release);
        self.follow_window()
    }

    /// Sai da janela, e volta na próxima imagem. A saída continua viva: quando nascia e morria, a sobreposição da Steam piscava.
    pub fn step_aside(&mut self) {
        (self.place, self.fits) = (None, [0; 2]);
        TAKES_LAYER.store(false, Release);
        COVERS.store(false, Release);
        guest::clear();
        #[cfg(debug_assertions)]
        LIVE.store(false, Relaxed);
    }

    /// A imagem ocupa a janela inteira, como a do jogo.
    fn follow_window(&mut self) -> Result<()> {
        let mut r = RECT::default();
        // SAFETY: a janela pode ter sumido: aí a chamada só falha.
        unsafe { GetClientRect(self.window, &mut r) }?;
        let now = [r.right - r.left, r.bottom - r.top];
        if now == self.fits || now.contains(&0) {
            return Ok(());
        }
        let image = [self.image.width, self.image.height];
        let [x, y] = [0, 1].map(|i| now[i] as f32 / image[i] as f32);
        let place = match &self.place {
            Some(p) => p,
            None => self
                .place
                .insert(Attached::new(self.window, &self.swapchain)?),
        };
        // SAFETY: objetos vivos.
        unsafe {
            place.visual.SetTransform2(&windows_numerics::Matrix3x2 {
                m11: x,
                m22: y,
                ..Default::default()
            })?;
            place.composition.Commit()?;
        }
        self.fits = now;
        Ok(())
    }
}

impl Drop for Over {
    fn drop(&mut self) {
        TAKES_LAYER.store(false, Release);
        COVERS.store(false, Release);
        #[cfg(debug_assertions)]
        LIVE.store(false, Relaxed);
        guest::forget();
        if gpu::wait(&self.fence, self.sent, 2 * WAIT_MS) {
            return;
        }
        gpu::leak(&self.queue);
        gpu::leak(&self.swapchain);
        gpu::leak(&self.fence);
        for f in &self.frames {
            gpu::leak(&f.allocator);
            gpu::leak(&f.list);
            f.source.iter().flatten().for_each(gpu::leak);
        }
    }
}
