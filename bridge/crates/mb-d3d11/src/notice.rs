//! Avisos de texto por cima da imagem do jogo: uma caixa escura e opaca, com letras claras, no alto da tela. A imagem é copiada, e nada do
//! que o jogo deixou ligado na placa muda.

use std::sync::{Mutex, PoisonError};
use std::time::{Duration, Instant};

use windows::Win32::Foundation::{COLORREF, RECT};
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Gdi::*;
use windows::core::{Error, HSTRING, Result, w};

const BACK: [u8; 3] = [0x14, 0x16, 0x1A];
const INK: [u8; 3] = [0xF2, 0xF3, 0xF5];
/// Quantos cabem de uma vez; um a mais tira o mais velho.
const MOST: usize = 4;
const LETTERS: usize = 400;
const SHORTEST: Duration = Duration::from_secs(4);
const PER_LETTER: Duration = Duration::from_millis(60);
// Em partes da altura da imagem.
const LETTER: f32 = 1.0 / 36.0;
const MARGIN: f32 = 1.0 / 60.0;
const TOP: f32 = 1.0 / 12.0;
/// Em partes da largura.
const WIDEST: f32 = 0.5;

static SAID: Mutex<Vec<(Instant, String)>> = Mutex::new(Vec::new());

/// Mostra `text` por alguns segundos, mais para os textos longos.
pub fn say(text: &str) {
    let text: String = text.chars().take(LETTERS).collect();
    let until = Instant::now() + SHORTEST + PER_LETTER * text.chars().count() as u32;
    let mut all = SAID.lock().unwrap_or_else(PoisonError::into_inner);
    if all.len() == MOST {
        all.remove(0);
    }
    all.push((until, text));
}

/// O que está na tela agora, uma linha por aviso.
fn showing() -> Option<String> {
    let mut all = SAID.lock().unwrap_or_else(PoisonError::into_inner);
    let now = Instant::now();
    all.retain(|(until, _)| now < *until);
    let lines: Vec<_> = all.iter().map(|(_, t)| t.as_str()).collect();
    (!lines.is_empty()).then(|| lines.join("\n"))
}

/// Como cada ponto é guardado, ou `None` se não sabemos escrever nesse formato.
fn point(format: DXGI_FORMAT) -> Option<fn([u8; 3]) -> [u8; 4]> {
    Some(match format {
        DXGI_FORMAT_R8G8B8A8_UNORM
        | DXGI_FORMAT_R8G8B8A8_UNORM_SRGB
        | DXGI_FORMAT_R8G8B8A8_TYPELESS => |[r, g, b]| [r, g, b, 255],
        DXGI_FORMAT_B8G8R8A8_UNORM
        | DXGI_FORMAT_B8G8R8A8_UNORM_SRGB
        | DXGI_FORMAT_B8G8R8A8_TYPELESS => |[r, g, b]| [b, g, r, 255],
        DXGI_FORMAT_R10G10B10A2_UNORM | DXGI_FORMAT_R10G10B10A2_TYPELESS => |c| {
            let [r, g, b] = c.map(|v| u32::from(v) * 1023 / 255);
            (r | g << 10 | b << 20 | 3 << 30).to_le_bytes()
        },
        _ => return None,
    })
}

/// A caixa pronta: tamanho e pontos, em vermelho, verde e azul.
struct Sheet {
    size: [u32; 2],
    points: Vec<[u8; 3]>,
}

const fn color([r, g, b]: [u8; 3]) -> COLORREF {
    COLORREF(r as u32 | (g as u32) << 8 | (b as u32) << 16)
}

/// Escreve o texto numa imagem comum do Windows, do tamanho que ele precisa numa tela de `screen`.
fn write(text: &str, screen: [u32; 2]) -> Result<Sheet> {
    let [wide, tall] = screen.map(|v| v as f32);
    let margin = (tall * MARGIN).ceil() as i32;
    let most = (wide * WIDEST) as i32 - 2 * margin;
    let how = DT_WORDBREAK | DT_NOPREFIX;
    let mut letters = HSTRING::from(text).to_vec();
    // SAFETY: (todo o bloco) os objetos são criados, usados e soltos aqui; os pontos são lidos antes de a imagem ser solta.
    unsafe {
        let dc = CreateCompatibleDC(None);
        if dc.is_invalid() {
            return Err(Error::from_thread());
        }
        let font = CreateFontW(
            -((tall * LETTER).round().max(12.0) as i32),
            0,
            0,
            0,
            500,
            0,
            0,
            0,
            DEFAULT_CHARSET,
            OUT_DEFAULT_PRECIS,
            CLIP_DEFAULT_PRECIS,
            ANTIALIASED_QUALITY,
            0,
            w!("Segoe UI"),
        );
        let old_font = SelectObject(dc, font.into());
        let mut area = RECT {
            right: most.max(1),
            ..RECT::default()
        };
        DrawTextW(dc, &mut letters, &mut area, how | DT_CALCRECT);
        let limit = (tall / 2.0) as i32;
        let size = [area.right + 2 * margin, area.bottom.min(limit) + 2 * margin];
        let info = BITMAPINFO {
            bmiHeader: BITMAPINFOHEADER {
                biSize: size_of::<BITMAPINFOHEADER>() as u32,
                biWidth: size[0],
                // Negativo: a primeira linha é a de cima.
                biHeight: -size[1],
                biPlanes: 1,
                biBitCount: 32,
                biCompression: BI_RGB.0,
                ..Default::default()
            },
            ..Default::default()
        };
        let mut bits = std::ptr::null_mut();
        let made = CreateDIBSection(Some(dc), &info, DIB_RGB_COLORS, &mut bits, None, 0);
        let sheet = made.map(|bitmap| {
            let old = SelectObject(dc, bitmap.into());
            let brush = CreateSolidBrush(color(BACK));
            let all = RECT {
                left: 0,
                top: 0,
                right: size[0],
                bottom: size[1],
            };
            FillRect(dc, &all, brush);
            let _ = DeleteObject(brush.into());
            SetBkMode(dc, TRANSPARENT);
            SetTextColor(dc, color(INK));
            let mut inside = RECT {
                left: margin,
                top: margin,
                right: size[0] - margin,
                bottom: size[1] - margin,
            };
            DrawTextW(dc, &mut letters, &mut inside, how);
            let _ = GdiFlush();
            let count = (size[0] * size[1]) as usize;
            let points = std::slice::from_raw_parts(bits.cast::<[u8; 4]>(), count);
            let points = points.iter().map(|[b, g, r, _]| [*r, *g, *b]).collect();
            SelectObject(dc, old);
            let _ = DeleteObject(bitmap.into());
            Sheet {
                size: size.map(|v| v as u32),
                points,
            }
        });
        SelectObject(dc, old_font);
        let _ = DeleteObject(font.into());
        let _ = DeleteDC(dc);
        sheet
    }
}

/// Os avisos numa imagem de um tamanho. Só refaz quando o texto ou a imagem mudam.
#[derive(Default)]
pub(crate) struct Board {
    text: String,
    image: Option<([u32; 2], DXGI_FORMAT)>,
    made: Option<(ID3D11Texture2D, [u32; 2])>,
}

impl Board {
    /// Põe os avisos em cima de `onto`. Na thread do jogo, com o contexto principal.
    pub fn draw(
        &mut self,
        device: &ID3D11Device,
        context: &ID3D11DeviceContext,
        onto: &ID3D11Texture2D,
    ) -> Result<()> {
        let Some(text) = showing() else {
            *self = Self::default();
            return Ok(());
        };
        let mut desc = D3D11_TEXTURE2D_DESC::default();
        // SAFETY: textura viva; escreve em `desc`.
        unsafe { onto.GetDesc(&mut desc) };
        let screen = [desc.Width, desc.Height];
        let image = Some((screen, desc.Format));
        if self.text != text || self.image != image {
            *self = Self {
                made: make(device, &desc, &text)?,
                text,
                image,
            };
        }
        if let Some((texture, size)) = &self.made {
            let left = (screen[0] - size[0]) / 2;
            let top = (screen[1] as f32 * TOP) as u32;
            // SAFETY: as duas texturas são deste device e do mesmo formato, e a caixa cabe na imagem.
            unsafe { context.CopySubresourceRegion(onto, 0, left, top, 0, texture, 0, None) };
        }
        Ok(())
    }
}

fn make(
    device: &ID3D11Device,
    desc: &D3D11_TEXTURE2D_DESC,
    text: &str,
) -> Result<Option<(ID3D11Texture2D, [u32; 2])>> {
    let Some(point) = point(desc.Format).filter(|_| desc.SampleDesc.Count == 1) else {
        return Ok(None);
    };
    let sheet = write(text, [desc.Width, desc.Height])?;
    let [width, height] = sheet.size;
    if width > desc.Width || height as f32 > desc.Height as f32 * (1.0 - TOP) {
        return Ok(None);
    }
    let points: Vec<u8> = sheet.points.iter().flat_map(|p| point(*p)).collect();
    let from = D3D11_SUBRESOURCE_DATA {
        pSysMem: points.as_ptr().cast(),
        SysMemPitch: width * 4,
        SysMemSlicePitch: 0,
    };
    let desc = D3D11_TEXTURE2D_DESC {
        Width: width,
        Height: height,
        MipLevels: 1,
        ArraySize: 1,
        Usage: D3D11_USAGE_IMMUTABLE,
        BindFlags: D3D11_BIND_SHADER_RESOURCE.0 as u32,
        CPUAccessFlags: 0,
        MiscFlags: 0,
        ..*desc
    };
    let mut made = None;
    // SAFETY: os pontos vivem até o fim da chamada, com o tamanho descrito.
    unsafe { device.CreateTexture2D(&desc, Some(&from), Some(&mut made))? };
    Ok(made.map(|t| (t, sheet.size)))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_box_grows_with_the_text_and_stays_readable() {
        let screen = [1920, 1080];
        let short = write("Oi", screen).unwrap();
        let long = write(&"Uma frase comprida. ".repeat(12), screen).unwrap();
        assert!(short.size[0] < long.size[0] && short.size[1] < long.size[1]);
        assert!(long.size[0] <= 960 && long.size[1] < 540);
        // A borda é o fundo, inteiro; dentro há letras claras.
        assert_eq!(short.points[0], BACK);
        assert!(short.points.iter().any(|p| p[0] > 0xE0));
        assert_eq!(short.points.len() as u32, short.size[0] * short.size[1]);
    }

    #[test]
    fn colors_fit_the_format_of_the_image() {
        let red = [255, 0, 0];
        let of = |f| point(f).unwrap()(red);
        assert_eq!(of(DXGI_FORMAT_R8G8B8A8_UNORM_SRGB), [255, 0, 0, 255]);
        assert_eq!(of(DXGI_FORMAT_B8G8R8A8_UNORM), [0, 0, 255, 255]);
        let ten = u32::from_le_bytes(of(DXGI_FORMAT_R10G10B10A2_UNORM));
        assert_eq!((ten & 1023, ten >> 30), (1023, 3));
        assert!(point(DXGI_FORMAT_R16G16B16A16_FLOAT).is_none());
    }

    #[test]
    fn old_notices_leave_when_there_are_too_many() {
        for i in 0..6 {
            say(&format!("aviso {i}"));
        }
        assert_eq!(showing().unwrap(), "aviso 2\naviso 3\naviso 4\naviso 5");
    }
}
