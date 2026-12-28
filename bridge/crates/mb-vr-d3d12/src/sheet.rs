//! Desenha o painel: letras do Windows numa imagem comum, e daí para uma textura. Só quando algo muda.

use windows::Win32::Foundation::{COLORREF, RECT};
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Dxgi::DXGI_ERROR_WAIT_TIMEOUT;
use windows::Win32::Graphics::Gdi::*;
use windows::core::{Error, HSTRING, Interface, Result, w};

use crate::gpu;
use crate::panel::{self, View};

const BACK: COLORREF = rgb(0x1c, 0x1f, 0x24);
const LINE: COLORREF = rgb(0x34, 0x3a, 0x44);
const INK: COLORREF = rgb(0xee, 0xf0, 0xf3);
const SOFT: COLORREF = rgb(0xa6, 0xae, 0xba);
const PICKED: COLORREF = rgb(0x6a, 0xa5, 0xff);
const ON_PICKED: COLORREF = rgb(0x0b, 0x14, 0x20);
const SIDE: i32 = 44;
const WAIT_MS: u32 = 500;

const fn rgb(r: u8, g: u8, b: u8) -> COLORREF {
    COLORREF(r as u32 | (g as u32) << 8 | (b as u32) << 16)
}

/// Uma imagem de 32 bits do Windows com um contexto para desenhar nela.
struct Canvas {
    dc: HDC,
    bitmap: HBITMAP,
    old: HGDIOBJ,
    bits: *const u8,
    size: (u32, u32),
}

impl Canvas {
    fn new((width, height): (u32, u32)) -> Result<Self> {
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

    fn fill(&self, [left, top, right, bottom]: [i32; 4], color: COLORREF) {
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
    fn text(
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
            let font = CreateFontW(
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
            );
            let old = SelectObject(self.dc, font.into());
            SetTextColor(self.dc, color);
            let how = DT_SINGLELINE | DT_VCENTER | DT_NOPREFIX | DT_END_ELLIPSIS | align;
            DrawTextW(self.dc, &mut wide, &mut area, how);
            SelectObject(self.dc, old);
            let _ = DeleteObject(font.into());
        }
    }

    /// Azul, verde, vermelho e um byte sem uso, linha por linha.
    fn pixels(&self) -> &[u8] {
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

fn draw(view: &View) -> Result<Canvas> {
    let size = view.size();
    let canvas = Canvas::new(size)?;
    let (w, h) = (size.0 as i32, size.1 as i32);
    let (head, foot) = (panel::HEAD as i32, h - panel::FOOT as i32);
    canvas.fill([0, 0, w, h], LINE);
    canvas.fill([3, 3, w - 3, h - 3], BACK);
    let inner = |top, bottom| [SIDE, top, w - SIDE, bottom];
    let open;
    let hint = match view {
        View::Rows {
            title,
            rows,
            selected,
        } => {
            canvas.text(title, inner(0, head), (46, 600), INK, DT_LEFT);
            for (i, row) in rows.iter().enumerate() {
                let top = head + i as i32 * panel::ROW as i32;
                let bottom = top + panel::ROW as i32;
                let on = i == *selected;
                if on {
                    canvas.fill([20, top + 5, w - 20, bottom - 5], PICKED);
                }
                let ink = |other| if on { ON_PICKED } else { other };
                let [left, right] = [
                    [SIDE, top, w * 45 / 100, bottom],
                    [w * 45 / 100, top, w - SIDE, bottom],
                ];
                canvas.text(row.label, left, (40, 600), ink(INK), DT_LEFT);
                canvas.text(&row.value, right, (32, 400), ink(SOFT), DT_RIGHT);
            }
            "Analógico escolhe     A confirma     B volta"
        }
        View::Ask {
            title,
            text,
            seconds,
            stick,
        } => {
            canvas.text(title, inner(0, head), (46, 600), INK, DT_LEFT);
            canvas.fill([SIDE, head + 14, SIDE + 150, foot - 14], PICKED);
            let number = [SIDE, head + 14, SIDE + 150, foot - 14];
            canvas.text(
                &seconds.to_string(),
                number,
                (96, 600),
                ON_PICKED,
                DT_CENTER,
            );
            let beside = [SIDE + 190, head, w - SIDE, foot];
            canvas.text(text, beside, (38, 400), INK, DT_LEFT);
            open = format!("Menu + apertar o analógico {stick} abre o painel");
            &open
        }
    };
    canvas.fill([SIDE, foot, w - SIDE, foot + 2], LINE);
    canvas.text(hint, inner(foot, h), (28, 400), SOFT, DT_LEFT);
    Ok(canvas)
}

/// A textura do painel, em `COMMON`, pronta para o `Painter`. Espera a placa copiar: são poucos milissegundos, e só quando
/// algo muda.
pub fn texture(
    device: &ID3D12Device,
    queue: &ID3D12CommandQueue,
    view: &View,
) -> Result<ID3D12Resource> {
    let canvas = draw(view)?;
    let (width, height) = canvas.size;
    let texture = gpu::target(device, canvas.size, DXGI_FORMAT_B8G8R8X8_UNORM_SRGB)?;
    let row = (width * 4).next_multiple_of(D3D12_TEXTURE_DATA_PITCH_ALIGNMENT);
    let desc = D3D12_RESOURCE_DESC {
        Dimension: D3D12_RESOURCE_DIMENSION_BUFFER,
        Width: u64::from(row * height),
        Height: 1,
        DepthOrArraySize: 1,
        MipLevels: 1,
        SampleDesc: gpu::ONE_SAMPLE,
        Layout: D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
        ..Default::default()
    };
    let state = D3D12_RESOURCE_STATE_GENERIC_READ;
    let upload = gpu::resource(device, D3D12_HEAP_TYPE_UPLOAD, &desc, state)?;
    let (allocator, list) = gpu::command_list(device)?;
    // SAFETY: os objetos são nossos e vivem até a placa terminar: esperamos por ela, ou eles nunca são soltos.
    unsafe {
        let mut to = std::ptr::null_mut();
        upload.Map(0, Some(&D3D12_RANGE::default()), Some(&mut to))?;
        let line = (width * 4) as usize;
        for (y, from) in canvas.pixels().chunks_exact(line).enumerate() {
            let to = to.cast::<u8>().add(y * row as usize);
            std::ptr::copy_nonoverlapping(from.as_ptr(), to, line);
        }
        upload.Unmap(0, None);
        list.Reset(&allocator, None)?;
        let mut from = gpu::first_subresource(&upload);
        from.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
        from.Anonymous = D3D12_TEXTURE_COPY_LOCATION_0 {
            PlacedFootprint: D3D12_PLACED_SUBRESOURCE_FOOTPRINT {
                Offset: 0,
                Footprint: D3D12_SUBRESOURCE_FOOTPRINT {
                    Format: DXGI_FORMAT_B8G8R8X8_UNORM_SRGB,
                    Width: width,
                    Height: height,
                    Depth: 1,
                    RowPitch: row,
                },
            },
        };
        // De `COMMON` a placa passa sozinha a destino de cópia; a volta é nossa.
        list.CopyTextureRegion(&gpu::first_subresource(&texture), 0, 0, 0, &from, None);
        let (copied, rest) = (D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_COMMON);
        gpu::transition(&list, &texture, copied, rest);
        list.Close()?;
        let fence: ID3D12Fence = device.CreateFence(0, D3D12_FENCE_FLAG_NONE)?;
        queue.ExecuteCommandLists(&[Some(list.cast()?)]);
        queue.Signal(&fence, 1)?;
        if !gpu::wait(&fence, 1, WAIT_MS) {
            for object in [&upload, &texture] {
                gpu::leak(object);
            }
            gpu::leak(&allocator);
            gpu::leak(&list);
            gpu::leak(&fence);
            return Err(Error::new(
                DXGI_ERROR_WAIT_TIMEOUT,
                "a placa não terminou o painel",
            ));
        }
    }
    Ok(texture)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::panel::Row;

    /// Com `MB_VR_PNG`, grava a folha para olhar.
    #[test]
    fn desenha_as_linhas_e_a_escolhida() {
        let row = |label, value: &str| Row {
            label,
            value: value.into(),
        };
        let view = View::Rows {
            title: "ModBridge",
            rows: vec![
                row("Centralizar", "usa para onde você olha"),
                row("Imagem", "Qualidade"),
                row("Tela grande", "fica no headset, sem 3D"),
                row("Conforto", "giro, bordas, posição"),
                row("Sair do VR", "o jogo segue no monitor"),
            ],
            selected: 1,
        };
        let canvas = draw(&view).unwrap();
        let (w, h) = canvas.size;
        assert_eq!((w, h), view.size());
        let pixels = canvas.pixels();
        let color = |x: u32, y: u32| {
            let at = ((y * w + x) * 4) as usize;
            rgb(pixels[at + 2], pixels[at + 1], pixels[at])
        };
        let middle = |row: u32| panel::HEAD + row * panel::ROW + panel::ROW / 2;
        assert_eq!(color(30, middle(0)), BACK);
        assert_eq!(color(30, middle(1)), PICKED);
        // Há letras no nome e no valor de cada linha.
        for row in 0..5 {
            let ground = if row == 1 { PICKED } else { BACK };
            let ink = |from: u32, to: u32| (from..to).any(|x| color(x, middle(row)) != ground);
            assert!(ink(44, 400) && ink(500, w - 44), "linha {row}");
        }
        if let Some(dir) = std::env::var_os("MB_VR_PNG") {
            let rgba: Vec<u8> = pixels
                .as_chunks::<4>()
                .0
                .iter()
                .flat_map(|p| [p[2], p[1], p[0], 255])
                .collect();
            let path = std::path::Path::new(&dir).join("painel.png");
            mb_vr::png::write_rgb(&path, w, h, &rgba).unwrap();
        }
    }
}
