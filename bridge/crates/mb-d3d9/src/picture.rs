//! A imagem do quadro, na memória.

use std::io;
use std::path::Path;

use windows::Win32::Foundation::E_POINTER;
use windows::Win32::Graphics::Direct3D9::*;
use windows::core::{Error, Result};

/// Cores em BGRA, linha por linha, de cima para baixo.
pub struct Picture {
    pub width: u32,
    pub height: u32,
    pub bgra: Vec<u8>,
}

/// O quadro que o jogo está para mostrar.
pub fn take(device: &IDirect3DDevice9) -> Result<Picture> {
    // SAFETY: objetos vivos, e a memória só é lida enquanto está aberta.
    unsafe {
        let back = device.GetBackBuffer(0, 0, D3DBACKBUFFER_TYPE_MONO)?;
        let mut desc = D3DSURFACE_DESC::default();
        back.GetDesc(&mut desc)?;
        let (width, height) = (desc.Width, desc.Height);
        // Sem as amostras a mais, que não se leem direto.
        let mut flat = None;
        device.CreateRenderTarget(
            width,
            height,
            desc.Format,
            D3DMULTISAMPLE_NONE,
            0,
            false,
            &mut flat,
            std::ptr::null_mut(),
        )?;
        let flat = flat.ok_or(Error::from(E_POINTER))?;
        device.StretchRect(
            &back,
            std::ptr::null(),
            &flat,
            std::ptr::null(),
            D3DTEXF_NONE,
        )?;
        let mut copy = None;
        device.CreateOffscreenPlainSurface(
            width,
            height,
            desc.Format,
            D3DPOOL_SYSTEMMEM,
            &mut copy,
            std::ptr::null_mut(),
        )?;
        let copy = copy.ok_or(Error::from(E_POINTER))?;
        device.GetRenderTargetData(&flat, &copy)?;
        let mut open = D3DLOCKED_RECT::default();
        copy.LockRect(&mut open, std::ptr::null(), D3DLOCK_READONLY as u32)?;
        let mut bgra = Vec::with_capacity((width * height * 4) as usize);
        for y in 0..height as usize {
            let line = open.pBits.cast::<u8>().add(y * open.Pitch as usize);
            bgra.extend_from_slice(std::slice::from_raw_parts(line, width as usize * 4));
        }
        copy.UnlockRect()?;
        Ok(Picture {
            width,
            height,
            bgra,
        })
    }
}

impl Picture {
    /// Grava como `.bmp`.
    pub fn save(&self, path: &Path) -> io::Result<()> {
        let mut out = Vec::with_capacity(54 + self.bgra.len());
        out.extend_from_slice(b"BM");
        for v in [54 + self.bgra.len() as u32, 0, 54, 40, self.width] {
            out.extend_from_slice(&v.to_le_bytes());
        }
        // Altura negativa: de cima para baixo.
        out.extend_from_slice(&(-(self.height as i32)).to_le_bytes());
        out.extend_from_slice(&[1, 0, 32, 0]);
        out.extend_from_slice(&[0; 24]);
        out.extend_from_slice(&self.bgra);
        std::fs::write(path, out)
    }
}
