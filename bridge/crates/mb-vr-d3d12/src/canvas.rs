//! Desenhar com as letras e as barras do Windows numa imagem comum, para depois virar textura.

use windows::Win32::Foundation::{COLORREF, RECT, SIZE};
use windows::Win32::Graphics::Gdi::*;
use windows::core::{Error, HSTRING, Result, w};

pub(crate) const GOOD: COLORREF = rgb(0x6f, 0xe0, 0x8a);
pub(crate) const HURT: COLORREF = rgb(0xff, 0xc8, 0x4a);
pub(crate) const DYING: COLORREF = rgb(0xff, 0x5a, 0x4a);
pub(crate) const EMPTY: COLORREF = rgb(0x3a, 0x50, 0x5c);

pub(crate) const fn rgb(r: u8, g: u8, b: u8) -> COLORREF {
    COLORREF(r as u32 | (g as u32) << 8 | (b as u32) << 16)
}

/// A cor de quanto resta de vida.
pub(crate) fn level(part: f32) -> COLORREF {
    match part {
        p if p > 0.5 => GOOD,
        p if p > 0.25 => HURT,
        _ => DYING,
    }
}

/// Uma imagem de 32 bits do Windows com um contexto para desenhar nela.
pub(crate) struct Canvas {
    dc: HDC,
    bitmap: HBITMAP,
    old: HGDIOBJ,
    bits: *const u8,
    pub size: (u32, u32),
}

impl Canvas {
    pub fn new((width, height): (u32, u32)) -> Result<Self> {
        let info = BITMAPINFO {
            bmiHeader: BITMAPINFOHEADER {
                biSize: size_of::<BITMAPINFOHEADER>() as u32,
                biWidth: width as i32,
                // Negativo: a primeira linha é a de cima.
                biHeight: -(height as i32),
                biPlanes: 1,
                biBitCount: 32,
                biCompression: BI_RGB.0,
                ..Default::default()
            },
            ..Default::default()
        };
        let mut bits = std::ptr::null_mut();
        // SAFETY: a estrutura vive até o fim da chamada; tudo o que foi criado é solto no `Drop`, ou aqui no erro.
        unsafe {
            let dc = CreateCompatibleDC(None);
            if dc.is_invalid() {
                return Err(Error::from_thread());
            }
            let made = CreateDIBSection(Some(dc), &info, DIB_RGB_COLORS, &mut bits, None, 0);
            let bitmap = match made {
                Ok(b) => b,
                Err(e) => {
                    let _ = DeleteDC(dc);
                    return Err(e);
                }
            };
            let old = SelectObject(dc, bitmap.into());
            SetBkMode(dc, TRANSPARENT);
            Ok(Self {
                dc,
                bitmap,
                old,
                bits: bits.cast(),
                size: (width, height),
            })
        }
    }

    pub fn fill(&self, [left, top, right, bottom]: [i32; 4], color: COLORREF) {
        let area = RECT {
            left,
            top,
            right,
            bottom,
        };
        // SAFETY: contexto vivo; o pincel é solto aqui.
        unsafe {
            let brush = CreateSolidBrush(color);
            FillRect(self.dc, &area, brush);
            let _ = DeleteObject(brush.into());
        }
    }

    /// Uma linha de texto, no meio da altura de `area`; a sobra vira reticências.
    pub fn text(
        &self,
        text: &str,
        [left, top, right, bottom]: [i32; 4],
        (height, weight): (i32, u32),
        color: COLORREF,
        align: DRAW_TEXT_FORMAT,
    ) {
        let mut area = RECT {
            left,
            top,
            right,
            bottom,
        };
        let mut wide: Vec<u16> = HSTRING::from(text).to_vec();
        if wide.is_empty() {
            return;
        }
        // SAFETY: contexto vivo; a fonte sai do contexto antes de ser solta.
        unsafe {
            let font = letter((height, weight));
            let old = SelectObject(self.dc, font.into());
            SetTextColor(self.dc, color);
            let how = DT_SINGLELINE | DT_VCENTER | DT_NOPREFIX | DT_END_ELLIPSIS | align;
            DrawTextW(self.dc, &mut wide, &mut area, how);
            SelectObject(self.dc, old);
            let _ = DeleteObject(font.into());
        }
    }

    /// Como [`Canvas::text`], no meio e na maior letra que couber, de `most` até `least`.
    pub fn text_to_fit(
        &self,
        text: &str,
        area: [i32; 4],
        [most, least]: [i32; 2],
        color: COLORREF,
    ) {
        let (wide, tall) = (area[2] - area[0], area[3] - area[1]);
        let letters = HSTRING::from(text).to_vec();
        let fits = |size: &i32| {
            let mut found = SIZE::default();
            // SAFETY: contexto vivo; a fonte sai dele antes de ser solta.
            unsafe {
                let font = letter((*size, 600));
                let old = SelectObject(self.dc, font.into());
                let _ = GetTextExtentPoint32W(self.dc, &letters, &mut found);
                SelectObject(self.dc, old);
                let _ = DeleteObject(font.into());
            }
            found.cx <= wide && found.cy <= tall
        };
        let size = (least..=most).rev().step_by(2).find(fits).unwrap_or(least);
        self.text(text, area, (size, 600), color, DT_CENTER);
    }

    /// Azul, verde, vermelho e um byte sem uso, linha por linha.
    pub fn pixels(&self) -> &[u8] {
        // SAFETY: o Windows termina os desenhos pendentes antes; a memória é do bitmap, vivo, e uma linha de 32 bits não tem sobra.
        unsafe {
            let _ = GdiFlush();
            std::slice::from_raw_parts(self.bits, (self.size.0 * self.size.1 * 4) as usize)
        }
    }
}

impl Drop for Canvas {
    fn drop(&mut self) {
        // SAFETY: criados em `new` e usados só aqui.
        unsafe {
            SelectObject(self.dc, self.old);
            let _ = DeleteObject(self.bitmap.into());
            let _ = DeleteDC(self.dc);
        }
    }
}

impl Canvas {
    pub fn frame(&self, [left, top, right, bottom]: [i32; 4], thick: i32, color: COLORREF) {
        self.fill([left, top, right, top + thick], color);
        self.fill([left, bottom - thick, right, bottom], color);
        self.fill([left, top, left + thick, bottom], color);
        self.fill([right - thick, top, right, bottom], color);
    }

    /// Uma barra cheia até `part`.
    pub fn bar(&self, area: [i32; 4], part: f32, color: COLORREF) {
        self.frame(area, 3, EMPTY);
        let [left, top, right, bottom] = area;
        let part = part.clamp(0.0, 1.0);
        let full = ((right - left - 12) as f32 * part).round() as i32;
        // Enquanto há algo, aparece algo.
        let full = if part > 0.0 { full.max(4) } else { 0 };
        self.fill([left + 6, top + 6, left + 6 + full, bottom - 6], color);
    }

    /// Um texto de várias linhas, dentro de `area`.
    pub fn lines(&self, text: &str, area: [i32; 4], font: (i32, u32), color: COLORREF) {
        // SAFETY: contexto vivo.
        unsafe { SetTextColor(self.dc, color) };
        wrap(self.dc, text, area, font, DRAW_TEXT_FORMAT(0));
    }
}

/// Escreve ou só mede (`DT_CALCRECT`), quebrando as linhas na largura de `area`.
fn wrap(
    dc: HDC,
    text: &str,
    [left, top, right, bottom]: [i32; 4],
    font: (i32, u32),
    more: DRAW_TEXT_FORMAT,
) -> [i32; 2] {
    let mut letters = HSTRING::from(text).to_vec();
    let mut area = RECT {
        left,
        top,
        right,
        bottom,
    };
    // SAFETY: contexto vivo; a fonte sai dele antes de ser solta.
    unsafe {
        let font = letter(font);
        let old = SelectObject(dc, font.into());
        DrawTextW(
            dc,
            &mut letters,
            &mut area,
            DT_WORDBREAK | DT_NOPREFIX | more,
        );
        SelectObject(dc, old);
        let _ = DeleteObject(font.into());
    }
    [area.right - area.left, area.bottom - area.top]
}

/// O tamanho de um texto de várias linhas, com no máximo `most` de largura.
pub(crate) fn measure(text: &str, most: i32, font: (i32, u32)) -> Result<[i32; 2]> {
    // SAFETY: o contexto é criado e solto aqui.
    unsafe {
        let dc = CreateCompatibleDC(None);
        if dc.is_invalid() {
            return Err(Error::from_thread());
        }
        let size = wrap(dc, text, [0, 0, most, 0], font, DT_CALCRECT);
        let _ = DeleteDC(dc);
        Ok(size)
    }
}

fn letter((height, weight): (i32, u32)) -> HFONT {
    // SAFETY: só valores e um nome fixo; quem chama solta a fonte.
    unsafe {
        CreateFontW(
            -height,
            0,
            0,
            0,
            weight as i32,
            0,
            0,
            0,
            DEFAULT_CHARSET,
            OUT_DEFAULT_PRECIS,
            CLIP_DEFAULT_PRECIS,
            ANTIALIASED_QUALITY,
            0,
            w!("Segoe UI"),
        )
    }
}
