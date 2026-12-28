//! A imagem do jogo na memória do processador. Espera a placa terminar o quadro: é para uma foto, não para todo quadro.

use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Dxgi::IDXGISwapChain;
use windows::core::{Error, Result};

pub struct Picture {
    pub width: u32,
    pub height: u32,
    /// Vermelho, verde, azul e alfa, 8 bits cada, linha a linha.
    pub rgba: Vec<u8>,
}

/// Copia a imagem que o jogo vai mostrar. Só na thread do `Present`.
pub fn take(swapchain: &IDXGISwapChain) -> Result<Picture> {
    // SAFETY: (toda a função) objetos vivos, na thread que usa o contexto do jogo; ele fica como estava, porque copiar não muda
    // nada do que está ligado.
    unsafe {
        let device: ID3D11Device = swapchain.GetDevice()?;
        let context = device.GetImmediateContext()?;
        let buffer: ID3D11Texture2D = swapchain.GetBuffer(0)?;
        let mut desc = D3D11_TEXTURE2D_DESC::default();
        buffer.GetDesc(&mut desc);
        let (order, format) = match desc.Format {
            DXGI_FORMAT_R8G8B8A8_UNORM
            | DXGI_FORMAT_R8G8B8A8_UNORM_SRGB
            | DXGI_FORMAT_R8G8B8A8_TYPELESS => ([0, 1, 2], desc.Format),
            DXGI_FORMAT_B8G8R8A8_UNORM
            | DXGI_FORMAT_B8G8R8A8_UNORM_SRGB
            | DXGI_FORMAT_B8G8R8A8_TYPELESS => ([2, 1, 0], desc.Format),
            _ => {
                let what = format!("formato {} sem suporte na foto", desc.Format.0);
                return Err(Error::new(windows::Win32::Foundation::E_NOTIMPL, what));
            }
        };
        let texture = |samples, usage, access: D3D11_CPU_ACCESS_FLAG| -> Result<ID3D11Texture2D> {
            let mut made = None;
            device.CreateTexture2D(
                &D3D11_TEXTURE2D_DESC {
                    MipLevels: 1,
                    ArraySize: 1,
                    SampleDesc: DXGI_SAMPLE_DESC {
                        Count: samples,
                        Quality: 0,
                    },
                    Usage: usage,
                    BindFlags: 0,
                    CPUAccessFlags: access.0 as u32,
                    MiscFlags: 0,
                    ..desc
                },
                None,
                Some(&mut made),
            )?;
            made.ok_or_else(Error::empty)
        };
        let readable = texture(1, D3D11_USAGE_STAGING, D3D11_CPU_ACCESS_READ)?;
        if desc.SampleDesc.Count > 1 {
            let single = texture(1, D3D11_USAGE_DEFAULT, D3D11_CPU_ACCESS_FLAG(0))?;
            context.ResolveSubresource(&single, 0, &buffer, 0, format);
            context.CopyResource(&readable, &single);
        } else {
            context.CopyResource(&readable, &buffer);
        }
        let mut mapped = D3D11_MAPPED_SUBRESOURCE::default();
        context.Map(&readable, 0, D3D11_MAP_READ, 0, Some(&mut mapped))?;
        let (width, height) = (desc.Width as usize, desc.Height as usize);
        let mut rgba = Vec::with_capacity(width * height * 4);
        for y in 0..height {
            let line = mapped.pData.cast::<u8>().add(y * mapped.RowPitch as usize);
            for p in std::slice::from_raw_parts(line, width * 4)
                .as_chunks::<4>()
                .0
            {
                rgba.extend([p[order[0]], p[order[1]], p[order[2]], 255]);
            }
        }
        context.Unmap(&readable, 0);
        Ok(Picture {
            width: desc.Width,
            height: desc.Height,
            rgba,
        })
    }
}
