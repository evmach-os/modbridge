//! O menu do ModBridge por cima da imagem, copiado direto na imagem pronta, sem tocar em nenhum estado de desenho do jogo.

use std::sync::{Mutex, PoisonError};

use mb_menu::View;
use mb_menu::draw;
use windows::Win32::Foundation::{E_POINTER, RECT};
use windows::Win32::Graphics::Direct3D9::*;
use windows::core::{Error, Interface, Result};

/// A folha na placa, e para o que ela serve.
struct Loaded {
    view: View,
    screen: [u32; 2],
    device: usize,
    sheet: IDirect3DSurface9,
}

// SAFETY: a superfície só é usada na thread do vídeo; o cadeado guarda o resto.
unsafe impl Send for Loaded {}

static LOADED: Mutex<Option<Loaded>> = Mutex::new(None);

/// Põe o menu, ou o recado dele, na imagem que o jogo está para mostrar. Fechado, custa a leitura de um número.
pub fn draw(device: &IDirect3DDevice9) -> Result<()> {
    if !mb_menu::any() {
        if let Ok(mut loaded) = LOADED.try_lock() {
            *loaded = None;
        }
        return Ok(());
    }
    // SAFETY: chamadas comuns do DirectX 9, na thread do dispositivo, com lugares locais.
    unsafe {
        let back = device.GetBackBuffer(0, 0, D3DBACKBUFFER_TYPE_MONO)?;
        let mut about = D3DSURFACE_DESC::default();
        back.GetDesc(&mut about)?;
        let screen = [about.Width, about.Height];
        let Some(view) = mb_menu::on_monitor(screen) else {
            return Ok(());
        };
        let [left, top, wide, tall] = draw::place(&view, screen);
        let of = device.as_raw() as usize;
        let mut loaded = LOADED.lock().unwrap_or_else(PoisonError::into_inner);
        let same = |l: &&mut Loaded| l.view == view && l.screen == screen && l.device == of;
        if loaded.as_mut().filter(same).is_none() {
            *loaded = None;
            let sheet = load(device, &draw::on_screen(&view, screen)?)?;
            *loaded = Some(Loaded {
                view,
                screen,
                device: of,
                sheet,
            });
        }
        let Some(l) = &*loaded else { return Ok(()) };
        let to = RECT {
            left: left as i32,
            top: top as i32,
            right: (left + wide) as i32,
            bottom: (top + tall) as i32,
        };
        device.StretchRect(&l.sheet, std::ptr::null(), &back, &to, D3DTEXF_NONE)
    }
}

/// O vídeo vai se refazer: nada nosso pode estar na placa.
pub(crate) fn forget() {
    *LOADED.lock().unwrap_or_else(PoisonError::into_inner) = None;
}

/// # Safety
/// Na thread do dispositivo, que está vivo.
unsafe fn load(
    device: &IDirect3DDevice9,
    canvas: &mb_menu::canvas::Canvas,
) -> Result<IDirect3DSurface9> {
    let (wide, tall) = canvas.size;
    // SAFETY: contrato; a memória só é escrita enquanto está aberta, e cada linha tem `Pitch` bytes.
    unsafe {
        let surface = |pool| {
            let mut made = None;
            let format = D3DFMT_X8R8G8B8;
            let none = std::ptr::null_mut();
            device.CreateOffscreenPlainSurface(wide, tall, format, pool, &mut made, none)?;
            made.ok_or(Error::from(E_POINTER))
        };
        let (from, to) = (surface(D3DPOOL_SYSTEMMEM)?, surface(D3DPOOL_DEFAULT)?);
        let mut open = D3DLOCKED_RECT::default();
        from.LockRect(&mut open, std::ptr::null(), 0)?;
        let line = wide as usize * 4;
        for (y, pixels) in canvas.pixels().chunks_exact(line).enumerate() {
            let at = open.pBits.cast::<u8>().add(y * open.Pitch as usize);
            std::ptr::copy_nonoverlapping(pixels.as_ptr(), at, line);
        }
        from.UnlockRect()?;
        device.UpdateSurface(&from, std::ptr::null(), &to, std::ptr::null())?;
        Ok(to)
    }
}
