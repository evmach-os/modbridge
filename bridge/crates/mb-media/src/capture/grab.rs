//! Quadros do Windows Graphics Capture para as ferramentas (print e vídeo).
//!
//! Diferente de `screen.rs` (que publica em memória compartilhada), o [`Grabber`] só entrega o
//! quadro mais recente na CPU para quem pedir. Deve ser criado, usado e fechado na mesma thread
//! (com `ComGuard::mta()` vivo).

use std::time::{Duration, Instant};

use tracing::{debug, warn};
use windows::Graphics::Capture::{
    Direct3D11CaptureFrame, Direct3D11CaptureFramePool, GraphicsCaptureItem, GraphicsCaptureSession,
};
use windows::Graphics::DirectX::Direct3D11::IDirect3DDevice;
use windows::Graphics::SizeInt32;
use windows::Win32::Graphics::Direct3D11::{
    D3D11_CPU_ACCESS_READ, D3D11_MAP_READ, D3D11_MAPPED_SUBRESOURCE, D3D11_TEXTURE2D_DESC,
    D3D11_USAGE_STAGING, ID3D11Device, ID3D11DeviceContext, ID3D11Texture2D,
};
use windows::Win32::Graphics::Dxgi::Common::DXGI_SAMPLE_DESC;
use windows::Win32::Graphics::Dxgi::IDXGIDevice;
use windows::Win32::System::WinRT::Direct3D11::{
    CreateDirect3D11DeviceFromDXGIDevice, IDirect3DDxgiInterfaceAccess,
};
use windows::Win32::System::WinRT::Graphics::Capture::IGraphicsCaptureItemInterop;
use windows::core::Interface;

use super::scale::{Scaler, fit_within};
use super::screen::{PIXEL_FORMAT, Target, create_device};
use crate::MediaError;
use crate::util::now_unix_us;
use crate::win;

/// Quadro BGRA8 contíguo (`width * 4` bytes por linha).
#[derive(Debug, Clone, Default)]
pub(crate) struct RawFrame {
    pub data: Vec<u8>,
    pub width: u32,
    pub height: u32,
    pub timestamp_us: i64,
}

/// Captura WGC que guarda só o quadro mais recente.
pub(crate) struct Grabber {
    device: ID3D11Device,
    context: ID3D11DeviceContext,
    d3d_device: IDirect3DDevice,
    _item: GraphicsCaptureItem,
    pool: Direct3D11CaptureFramePool,
    session: GraphicsCaptureSession,
    last_size: SizeInt32,
    staging: Option<(ID3D11Texture2D, u32, u32)>,
    held: Option<Direct3D11CaptureFrame>,
    window: Option<isize>,
}

impl Grabber {
    pub(crate) fn new(target: &Target) -> Result<Self, MediaError> {
        let (device, context) = create_device()?;
        let dxgi: IDXGIDevice = device.cast()?;
        // SAFETY: `dxgi` é um IDXGIDevice válido do dispositivo recém-criado.
        let inspectable = unsafe { CreateDirect3D11DeviceFromDXGIDevice(&dxgi) }?;
        let d3d_device: IDirect3DDevice = inspectable.cast()?;

        let interop = windows::core::factory::<GraphicsCaptureItem, IGraphicsCaptureItemInterop>()?;
        let (item, window) = match target {
            Target::Window { hwnd, .. } => {
                // SAFETY: HWND de janela existente (resolvida agora há pouco).
                let item = unsafe {
                    interop.CreateForWindow::<GraphicsCaptureItem>(win::hwnd_from(*hwnd))
                }
                .map_err(|e| {
                    MediaError::failed(format!(
                        "não foi possível capturar a janela (elevada ou protegida?): {e}"
                    ))
                })?;
                (item, Some(*hwnd))
            }
            Target::Monitor { handle, .. } => {
                // SAFETY: HMONITOR obtido de EnumDisplayMonitors.
                let item = unsafe {
                    interop.CreateForMonitor::<GraphicsCaptureItem>(win::hmonitor_from(*handle))
                }
                .map_err(|e| {
                    MediaError::failed(format!("não foi possível capturar o monitor: {e}"))
                })?;
                (item, None)
            }
        };
        let size = item.Size()?;
        if size.Width <= 0 || size.Height <= 0 {
            return Err(MediaError::unavailable(
                "o alvo da captura tem tamanho zero (janela minimizada?)",
            ));
        }
        let pool =
            Direct3D11CaptureFramePool::CreateFreeThreaded(&d3d_device, PIXEL_FORMAT, 2, size)?;
        let session = pool.CreateCaptureSession(&item)?;
        if let Err(e) = session.SetIsBorderRequired(false) {
            debug!(error = %e, "IsBorderRequired indisponível");
        }
        if let Err(e) = session.SetIsCursorCaptureEnabled(false) {
            debug!(error = %e, "IsCursorCaptureEnabled indisponível");
        }
        session.StartCapture()?;
        Ok(Grabber {
            device,
            context,
            d3d_device,
            _item: item,
            pool,
            session,
            last_size: size,
            staging: None,
            held: None,
            window,
        })
    }

    /// Tamanho atual do alvo (pode mudar com o redimensionamento da janela).
    pub(crate) fn size(&self) -> (u32, u32) {
        (
            self.last_size.Width.max(1) as u32,
            self.last_size.Height.max(1) as u32,
        )
    }

    /// A janela capturada ainda existe? (monitores: sempre `true`)
    pub(crate) fn window_alive(&self) -> bool {
        self.window.is_none_or(win::is_window_alive)
    }

    pub(crate) fn has_frame(&self) -> bool {
        self.held.is_some()
    }

    /// Descarta o quadro guardado (devolve o buffer ao frame pool).
    pub(crate) fn release_frame(&mut self) {
        if let Some(f) = self.held.take() {
            let _ = f.Close();
        }
    }

    /// Consome os quadros novos do pool e guarda só o mais recente. `true` se chegou algum.
    pub(crate) fn poll(&mut self) -> bool {
        let mut got = false;
        loop {
            match self.pool.TryGetNextFrame() {
                Ok(frame) => {
                    if let Some(old) = self.held.replace(frame) {
                        let _ = old.Close();
                    }
                    got = true;
                }
                Err(e) => {
                    // Sem quadro disponível = erro "vazio" (HRESULT 0).
                    if e.code().is_err() {
                        debug!(error = %e, "TryGetNextFrame falhou");
                    }
                    break;
                }
            }
        }
        // Alvo redimensionado → recria o pool com o novo tamanho.
        if let Some(frame) = self.held.as_ref() {
            if let Ok(size) = frame.ContentSize() {
                if size.Width > 0
                    && size.Height > 0
                    && (size.Width != self.last_size.Width || size.Height != self.last_size.Height)
                {
                    debug!(w = size.Width, h = size.Height, "alvo redimensionado");
                    match self.pool.Recreate(&self.d3d_device, PIXEL_FORMAT, 2, size) {
                        Ok(()) => self.last_size = size,
                        Err(e) => warn!(error = %e, "falha ao recriar o frame pool"),
                    }
                }
            }
        }
        got
    }

    fn ensure_staging(
        &mut self,
        desc: &D3D11_TEXTURE2D_DESC,
    ) -> Result<ID3D11Texture2D, MediaError> {
        if let Some((tex, w, h)) = &self.staging {
            if *w == desc.Width && *h == desc.Height {
                return Ok(tex.clone());
            }
        }
        let sdesc = D3D11_TEXTURE2D_DESC {
            Width: desc.Width,
            Height: desc.Height,
            MipLevels: 1,
            ArraySize: 1,
            Format: desc.Format,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            Usage: D3D11_USAGE_STAGING,
            BindFlags: 0,
            CPUAccessFlags: D3D11_CPU_ACCESS_READ.0 as u32,
            MiscFlags: 0,
        };
        let mut tex: Option<ID3D11Texture2D> = None;
        // SAFETY: descrição válida; ponteiro de saída para Option local.
        unsafe {
            self.device
                .CreateTexture2D(&sdesc, None, Some(&mut tex as *mut _))
        }?;
        let tex =
            tex.ok_or_else(|| MediaError::failed("CreateTexture2D não devolveu a textura"))?;
        self.staging = Some((tex.clone(), desc.Width, desc.Height));
        Ok(tex)
    }

    /// Copia o quadro guardado para a CPU e chama `f(bgra, largura, altura, pitch)` com o
    /// conteúdo (o quadro continua guardado). `Ok(None)` se não há quadro.
    pub(crate) fn with_frame<R>(
        &mut self,
        f: impl FnOnce(&[u8], u32, u32, usize) -> R,
    ) -> Result<Option<R>, MediaError> {
        let Some(frame) = self.held.clone() else {
            return Ok(None);
        };
        let surface = frame.Surface()?;
        let access: IDirect3DDxgiInterfaceAccess = surface.cast()?;
        // SAFETY: a superfície de um quadro WGC é uma textura D3D11 do nosso dispositivo.
        let texture: ID3D11Texture2D = unsafe { access.GetInterface() }?;
        let mut desc = D3D11_TEXTURE2D_DESC::default();
        // SAFETY: ponteiro para estrutura local.
        unsafe { texture.GetDesc(&mut desc) };
        if desc.Width == 0 || desc.Height == 0 {
            return Err(MediaError::failed("quadro com textura vazia"));
        }
        let content = frame.ContentSize()?;
        let cw = (content.Width.max(1) as u32).min(desc.Width);
        let ch = (content.Height.max(1) as u32).min(desc.Height);

        let staging = self.ensure_staging(&desc)?;
        let mut mapped = D3D11_MAPPED_SUBRESOURCE::default();
        // SAFETY: recursos do mesmo dispositivo, mesmas dimensões e formato; Map/Unmap pareados.
        unsafe {
            self.context.CopyResource(&staging, &texture);
            self.context
                .Map(&staging, 0, D3D11_MAP_READ, 0, Some(&mut mapped as *mut _))?;
        }
        let pitch = mapped.RowPitch as usize;
        let result = if mapped.pData.is_null() || pitch < cw as usize * 4 {
            None
        } else {
            let len = pitch * (ch as usize - 1) + cw as usize * 4;
            // SAFETY: após Map, pData é legível por RowPitch * Height bytes até o Unmap; `len`
            // não passa disso porque ch <= Height e cw * 4 <= RowPitch.
            let src = unsafe { std::slice::from_raw_parts(mapped.pData as *const u8, len) };
            Some(f(src, cw, ch, pitch))
        };
        // SAFETY: par do Map acima.
        unsafe { self.context.Unmap(&staging, 0) };
        match result {
            Some(r) => Ok(Some(r)),
            None => Err(MediaError::failed(
                "não foi possível ler o quadro capturado",
            )),
        }
    }

    pub(crate) fn close(mut self) {
        self.release_frame();
        let _ = self.session.Close();
        let _ = self.pool.Close();
    }
}

/// Converte limites "0 = sem limite" para `fit_within`.
fn limit(v: u32) -> u32 {
    if v == 0 { u32::MAX } else { v }
}

/// Reduz um quadro BGRA contíguo para caber em `max_w` x `max_h` (0 = sem limite).
pub(crate) fn downscale(frame: RawFrame, max_w: u32, max_h: u32) -> Result<RawFrame, MediaError> {
    let (tw, th) = fit_within(frame.width, frame.height, limit(max_w), limit(max_h));
    if (tw, th) == (frame.width, frame.height) {
        return Ok(frame);
    }
    let mut out = Vec::new();
    let ok = Scaler::default().scale(
        &frame.data,
        frame.width,
        frame.height,
        frame.width as usize * 4,
        tw,
        th,
        &mut out,
    );
    if !ok {
        return Err(MediaError::failed(format!(
            "não foi possível reduzir o quadro {}x{} para {tw}x{th}",
            frame.width, frame.height
        )));
    }
    Ok(RawFrame {
        data: out,
        width: tw,
        height: th,
        timestamp_us: frame.timestamp_us,
    })
}

/// Um quadro avulso do alvo (cria a captura, espera o primeiro quadro, fecha). Precisa de COM
/// (MTA) na thread atual.
pub(crate) fn grab_once(
    target: &Target,
    max_w: u32,
    max_h: u32,
    timeout: Duration,
) -> Result<RawFrame, MediaError> {
    let mut g = Grabber::new(target)?;
    let deadline = Instant::now() + timeout;
    loop {
        if g.poll() {
            break;
        }
        if Instant::now() >= deadline {
            g.close();
            return Err(MediaError::unavailable(format!(
                "nenhum quadro capturado em {} ms (janela minimizada ou protegida?)",
                timeout.as_millis()
            )));
        }
        std::thread::sleep(Duration::from_millis(5));
    }
    let timestamp_us = now_unix_us();
    let mut scaler = Scaler::default();
    let mut out = Vec::new();
    let (mw, mh) = (limit(max_w), limit(max_h));
    let result = g.with_frame(|src, cw, ch, pitch| {
        let (tw, th) = fit_within(cw, ch, mw, mh);
        let ok = scaler.scale(src, cw, ch, pitch, tw, th, &mut out);
        (ok, tw, th)
    });
    g.close();
    match result? {
        Some((true, w, h)) => Ok(RawFrame {
            data: out,
            width: w,
            height: h,
            timestamp_us,
        }),
        _ => Err(MediaError::failed(
            "não foi possível copiar o quadro capturado",
        )),
    }
}
