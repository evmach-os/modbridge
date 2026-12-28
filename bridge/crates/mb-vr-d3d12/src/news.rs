//! Há um aviso do jogo neste lugar da camada? E algo cobre a camada toda, como o celular ou uma loja? Os dois aparecem e somem
//! sozinhos, e nem todo jogo diz quando.
//!
//! De tempos em tempos, umas linhas de cada lugar são copiadas para a memória, sem esperar a placa. Um aviso é largo e tem
//! várias linhas de texto; um marcador do mundo que passa por ali é estreito.

use std::time::{Duration, Instant};

use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::core::Result;

use crate::gpu;

/// Linhas copiadas de cada lugar.
const LINES: u32 = 48;
/// Colunas em que cada linha é dividida.
const COLUMNS: usize = 16;
/// Um aviso ocupa pelo menos isto.
const WIDE: u32 = 6;
const TALL: u32 = 8;
const EVERY: Duration = Duration::from_millis(100);
/// O alfa que conta como desenhado, de 0 a 255.
const DRAWN: u8 = 90;
/// Quem cobre tudo escurece o fundo: o alfa dele, e a parte dos pontos.
const DIMMED: u8 = 50;
const COVERED: f32 = 0.9;
const PITCH: u32 = D3D12_TEXTURE_DATA_PITCH_ALIGNMENT;

/// Canto, largura e altura, de 0 a 1, na camada.
pub(crate) type Area = [f32; 4];
pub(crate) const WHOLE: Area = [0.0, 0.0, 1.0, 1.0];

/// Num lugar maior que isto, só alguns pontos de cada linha são lidos.
const POINTS: usize = 1100;

/// O que há num lugar.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub(crate) struct Found {
    pub(crate) notice: bool,
    pub(crate) covered: bool,
    /// Até onde ele tem algo, de cima para baixo, e onde isso começa, da esquerda: de 0 a 1. Vazio = 0 e 1.
    pub(crate) end: f32,
    pub(crate) start: f32,
}

struct Asked {
    at: Instant,
    buffer: ID3D12Resource,
    /// Início de cada lugar, bytes por linha e pontos por linha.
    areas: Vec<(usize, usize, usize)>,
    done: u64,
}

impl Asked {
    /// Só depois de a placa terminar.
    fn read(&self) -> Result<Vec<Found>> {
        let mut data = std::ptr::null_mut();
        // SAFETY: a placa terminou de escrever; as áreas cabem no buffer, e o ponteiro só vale até o `Unmap`.
        unsafe {
            self.buffer.Map(0, None, Some(&mut data))?;
            let size = self.buffer.GetDesc().Width as usize;
            let all = std::slice::from_raw_parts(data.cast::<u8>(), size);
            let areas = self.areas.iter();
            let seen = areas.map(|a| found(&all[a.0..], a.1, a.2)).collect();
            self.buffer.Unmap(0, Some(&D3D12_RANGE::default()));
            Ok(seen)
        }
    }
}

#[derive(Default)]
pub(crate) struct News {
    pub(crate) areas: Vec<Area>,
    asked: Option<Asked>,
    /// O buffer da última resposta, para a próxima. Criar um por pergunta custa caro no meio do jogo.
    spare: Option<ID3D12Resource>,
    /// A última resposta, na ordem de `areas`.
    seen: Option<Vec<Found>>,
    last: Option<Instant>,
}

impl News {
    /// Os lugares a olhar. Trocar joga fora o que se sabia dos outros.
    pub(crate) fn watch(&mut self, areas: Vec<Area>) {
        if self.areas != areas {
            (self.areas, self.seen, self.last) = (areas, None, None);
        }
    }

    /// Uma resposta nova, uma vez só.
    pub(crate) fn take(&mut self) -> Option<Vec<Found>> {
        self.seen.take()
    }

    /// Grava a cópia, se é hora. `half`: ver `painter::Over::half`. `done`: o valor que `fence` terá quando a lista terminar.
    ///
    /// # Safety
    /// `list` está gravando; `layer` está em `COMMON` ou só sendo lida, e vive até a placa terminar.
    pub(crate) unsafe fn ask(
        &mut self,
        device: &ID3D12Device,
        list: &ID3D12GraphicsCommandList,
        layer: &ID3D12Resource,
        half: f32,
        done: u64,
    ) -> Result<()> {
        let now = Instant::now();
        let early = self.last.is_some_and(|at| now - at < EVERY);
        // A outra metade é a do outro olho, com os mesmos avisos.
        if self.areas.is_empty() || self.asked.is_some() || early || half > 1.0 {
            return Ok(());
        }
        // SAFETY: textura viva.
        let desc = unsafe { layer.GetDesc() };
        let (width, height) = (desc.Width as u32, desc.Height >> u32::from(half > 0.0));
        let boxes: Vec<_> = self
            .areas
            .iter()
            .map(|a| pixels(*a, width, height))
            .collect();
        let mut size = 0;
        let areas: Vec<_> = boxes
            .iter()
            .map(|b| {
                let row = (b[2] * 4).next_multiple_of(PITCH);
                let start = size;
                size =
                    (start + row * LINES).next_multiple_of(D3D12_TEXTURE_DATA_PLACEMENT_ALIGNMENT);
                (start as usize, row as usize, b[2] as usize)
            })
            .collect();
        let size = u64::from(size);
        // SAFETY: buffer vivo.
        let fits = |b: &ID3D12Resource| unsafe { b.GetDesc() }.Width >= size;
        let buffer = match self.spare.take().filter(fits) {
            Some(buffer) => buffer,
            None => readback(device, size)?,
        };
        for ([x, y, w, h], (start, row, _)) in boxes.iter().zip(&areas) {
            let to = D3D12_TEXTURE_COPY_LOCATION {
                Type: D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT,
                Anonymous: D3D12_TEXTURE_COPY_LOCATION_0 {
                    PlacedFootprint: D3D12_PLACED_SUBRESOURCE_FOOTPRINT {
                        Offset: *start as u64,
                        Footprint: D3D12_SUBRESOURCE_FOOTPRINT {
                            Format: DXGI_FORMAT_R8G8B8A8_UNORM,
                            Width: *w,
                            Height: LINES,
                            Depth: 1,
                            RowPitch: *row as u32,
                        },
                    },
                },
                ..gpu::first_subresource(&buffer)
            };
            let from = gpu::first_subresource(layer);
            for line in 0..LINES {
                let top = y + (h - 1) * line / (LINES - 1);
                let cut = D3D12_BOX {
                    left: *x,
                    top,
                    front: 0,
                    right: x + w,
                    bottom: top + 1,
                    back: 1,
                };
                // SAFETY: garantido por quem chama; o recorte cabe na camada, e a linha, no buffer.
                unsafe { list.CopyTextureRegion(&to, 0, line, 0, &from, Some(&cut)) };
            }
        }
        self.last = Some(now);
        self.asked = Some(Asked {
            at: now,
            buffer,
            areas,
            done,
        });
        Ok(())
    }

    /// Lê o que já chegou, sem esperar.
    pub(crate) fn hear(&mut self, fence: &ID3D12Fence) -> Result<()> {
        // SAFETY: fence viva.
        let reached = unsafe { fence.GetCompletedValue() };
        let Some(asked) = self.asked.take_if(|a| reached >= a.done) else {
            return Ok(());
        };
        // Senão, o pedido era de outros lugares.
        if self.last == Some(asked.at) {
            self.seen = Some(asked.read()?);
        }
        self.spare = Some(asked.buffer);
        Ok(())
    }

    /// A placa não terminou: ela ainda pode escrever ali.
    pub(crate) fn leak(&self) {
        if let Some(asked) = &self.asked {
            gpu::leak(&asked.buffer);
        }
    }
}

/// O lugar em pontos: canto, largura e altura, dentro da camada.
fn pixels([x, y, w, h]: Area, width: u32, height: u32) -> [u32; 4] {
    let cut = |at: f32, long: f32, all: u32| {
        let start = ((at.clamp(0.0, 1.0) * all as f32) as u32).min(all.saturating_sub(1));
        let long = ((long.max(0.0) * all as f32) as u32).clamp(1, (all - start).max(1));
        (start, long)
    };
    let ((x, w), (y, h)) = (cut(x, w, width), cut(y, h, height));
    [x, y, w, h]
}

/// Um aviso é largo e tem várias linhas.
fn found(data: &[u8], row: usize, width: usize) -> Found {
    let step = width.div_ceil(POINTS);
    let (mut columns, mut lines, mut dimmed, mut read) = (0u32, 0, 0, 0);
    let (mut first, mut end) = (width, 0);
    for (y, line) in data.chunks(row).take(LINES as usize).enumerate() {
        let points = line[..width * 4].as_chunks::<4>().0;
        let mut here = 0u32;
        for (x, p) in points.iter().enumerate().step_by(step) {
            read += 1;
            dimmed += usize::from(p[3] > DIMMED);
            if p[3] > DRAWN {
                here |= 1 << (x * COLUMNS / width);
                first = first.min(x);
                end = y + 1;
            }
        }
        columns |= here;
        lines += u32::from(here.count_ones() > 1);
    }
    Found {
        notice: columns.count_ones() >= WIDE && lines >= TALL,
        covered: dimmed as f32 > COVERED * read as f32,
        end: end as f32 / LINES as f32,
        start: first as f32 / width as f32,
    }
}

fn readback(device: &ID3D12Device, size: u64) -> Result<ID3D12Resource> {
    let mut made = None;
    // SAFETY: device vivo; estruturas completas e destino válido.
    unsafe {
        device.CreateCommittedResource(
            &D3D12_HEAP_PROPERTIES {
                Type: D3D12_HEAP_TYPE_READBACK,
                ..Default::default()
            },
            D3D12_HEAP_FLAG_NONE,
            &D3D12_RESOURCE_DESC {
                Dimension: D3D12_RESOURCE_DIMENSION_BUFFER,
                Width: size,
                Height: 1,
                DepthOrArraySize: 1,
                MipLevels: 1,
                SampleDesc: DXGI_SAMPLE_DESC {
                    Count: 1,
                    Quality: 0,
                },
                Layout: D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
                ..Default::default()
            },
            D3D12_RESOURCE_STATE_COPY_DEST,
            None,
            &mut made,
        )?;
    }
    made.ok_or_else(|| windows::Win32::Foundation::E_FAIL.into())
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Uma área de 160 pontos por linha, com o que `drawn` desenha.
    fn seen(drawn: impl Fn(usize, usize) -> bool) -> bool {
        look(20, drawn).notice
    }

    /// `back`: o alfa do fundo.
    fn look(back: u8, drawn: impl Fn(usize, usize) -> bool) -> Found {
        let row = 768;
        let mut data = vec![0; row * LINES as usize];
        for (y, line) in data.chunks_mut(row).enumerate() {
            for x in 0..160 {
                line[x * 4 + 3] = if drawn(x, y) { 255 } else { back };
            }
        }
        found(&data, row, 160)
    }

    #[test]
    fn a_dimmed_background_covers_everything() {
        let text = |x: usize, y: usize| y % 5 < 2 && x.is_multiple_of(3);
        assert!(look(80, |_, _| false).covered && look(80, text).covered);
        assert!(!look(0, text).covered && !look(0, |x, _| x < 120).covered);
    }

    #[test]
    fn a_notice_is_wide_and_a_marker_is_not() {
        assert!(!seen(|_, _| false));
        assert!(seen(|x, y| y % 5 < 2 && x % 3 == 0 && x < 110), "texto");
        assert!(!seen(|x, y| x.abs_diff(70) < 14 && y > 5), "marcador");
        assert!(!seen(|_, y| y == 7), "um risco");
    }

    #[test]
    fn it_says_where_the_drawing_starts_and_ends() {
        let part = look(0, |x, y| x >= 40 && y < 12);
        assert_eq!((part.start, part.end), (0.25, 0.25));
        let empty = look(0, |_, _| false);
        assert_eq!((empty.start, empty.end), (1.0, 0.0));
    }

    #[test]
    fn the_cut_always_fits_the_layer() {
        assert_eq!(
            pixels([0.5, 0.25, 0.25, 0.5], 400, 200),
            [200, 50, 100, 100]
        );
        for area in [
            [0.9, 0.9, 0.5, 0.5],
            [1.0, 1.0, 0.0, 0.0],
            [-1.0, 2.0, 3.0, 3.0],
        ] {
            let [x, y, w, h] = pixels(area, 400, 200);
            assert!(w > 0 && h > 0 && x + w <= 400 && y + h <= 200, "{area:?}");
        }
    }
}
