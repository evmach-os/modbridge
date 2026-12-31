//! Prepara as texturas do jogo para o DLSS no Direct3D 12: o estado de cada uma e as camadas separadas por olho.
//!
//! O DLSS lê algumas camadas (hologramas, fumaça, vidros) uma vez pelo recorte e outra pela largura toda. Com os dois olhos na mesma
//! textura, as faixas de um apareciam espremidas no outro. Os vetores de movimento ele lê sempre do canto, e girar borrava o olho
//! direito. Por isso cada olho recebe uma cópia só com a metade dele.

use std::mem::ManuallyDrop;

use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::DXGI_SAMPLE_DESC;
use windows::core::Interface;

use crate::Guide;
use crate::eyes::Own;
use crate::later::{self, Later, Use, Uses};
use crate::seats::Seats;
use crate::service::Part;

const READ: D3D12_RESOURCE_STATES = D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;

/// Lida também sem o recorte.
pub fn is_whole(guide: Guide) -> bool {
    matches!(
        guide,
        Guide::BeforeParticles
            | Guide::AfterParticles
            | Guide::BeforeTransparency
            | Guide::AfterTransparency
            | Guide::Subsurface
            | Guide::Changing
            | Guide::ReflectedAlbedo
    )
}

/// De quem é a cópia: a camada (`None` = os vetores de movimento) e o olho.
type Whose = (Option<Guide>, usize);
/// Largura, altura e formato.
type Kind = (u32, u32, i32);
type Copies = Seats<Kind, (ID3D12Resource, Uses)>;

/// Camadas trocadas que ainda esperam a placa: 16 tamanhos, com todas, em dois olhos.
const MOST: usize = 256;

pub struct Layers {
    made: Vec<(Whose, Copies)>,
    old: Later<ID3D12Resource>,
}

impl Default for Layers {
    fn default() -> Self {
        Self {
            made: Vec::new(),
            old: Later::new(MOST),
        }
    }
}

impl Drop for Layers {
    fn drop(&mut self) {
        for (_, mut copies) in self.made.drain(..) {
            for (texture, uses) in copies.take() {
                self.old.put(texture, uses);
            }
        }
    }
}

impl Layers {
    /// Ver [`Later::is_full`].
    pub fn must_wait(&self) -> bool {
        self.old.is_full()
    }

    pub fn tidy(&mut self) {
        self.old.tidy();
    }

    #[cfg(test)]
    pub(crate) fn waiting(&self) -> usize {
        self.old.len()
    }

    /// Grava as cópias e devolve as de cada olho. As texturas voltam ao estado em que estavam; as cópias ficam legíveis.
    ///
    /// # Safety
    /// Lista aberta; as texturas estão no estado dito e vivem até a placa terminar. Depois do último uso das cópias, [`later::seal`].
    pub unsafe fn split(
        &mut self,
        list: &ID3D12GraphicsCommandList,
        motion: &Part<'_>,
        guides: &[(Guide, Part<'_>)],
        eyes: usize,
    ) -> Result<Vec<Own<ID3D12Resource>>, String> {
        let now = Some(later::used(list));
        self.old.tidy();
        let mut out: Vec<Own<_>> = (0..eyes).map(|_| Own::default()).collect();
        let whole = guides.iter().filter(|(g, _)| is_whole(*g));
        let all = whole.map(|(g, part)| (Some(*g), part));
        for (guide, part) in all.chain([(None, motion)]) {
            let [left, top, width, height] = part.area;
            let width = width / eyes as u32;
            // SAFETY: textura viva.
            let format = unsafe { part.texture.GetDesc() }.Format;
            let mut to = Vec::with_capacity(eyes);
            for eye in 0..eyes {
                to.push(self.copy(part.texture, (guide, eye), (width, height, format.0), now)?);
            }
            // SAFETY: contrato desta função; as cópias são nossas e estão legíveis entre um quadro e outro.
            unsafe {
                let mut before = vec![turn(
                    part.texture,
                    part.state,
                    D3D12_RESOURCE_STATE_COPY_SOURCE,
                )];
                before.extend(
                    to.iter()
                        .map(|t| turn(t, READ, D3D12_RESOURCE_STATE_COPY_DEST)),
                );
                barriers(list, before);
                for (eye, t) in to.iter().enumerate() {
                    let left = left + eye as u32 * width;
                    let area = D3D12_BOX {
                        left,
                        top,
                        front: 0,
                        right: left + width,
                        bottom: top + height,
                        back: 1,
                    };
                    let (mut target, mut source) = (place(t), place(part.texture));
                    list.CopyTextureRegion(&target, 0, 0, 0, &source, Some(&area));
                    ManuallyDrop::drop(&mut target.pResource);
                    ManuallyDrop::drop(&mut source.pResource);
                }
                let mut after = vec![turn(
                    part.texture,
                    D3D12_RESOURCE_STATE_COPY_SOURCE,
                    part.state,
                )];
                after.extend(
                    to.iter()
                        .map(|t| turn(t, D3D12_RESOURCE_STATE_COPY_DEST, READ)),
                );
                barriers(list, after);
            }
            for (eye, t) in to.into_iter().enumerate() {
                match guide {
                    Some(guide) => out[eye].guides.push((guide, t)),
                    None => out[eye].motion = Some(t),
                }
            }
        }
        Ok(out)
    }

    fn copy(
        &mut self,
        like: &ID3D12Resource,
        whose: Whose,
        kind: Kind,
        now: Option<Use>,
    ) -> Result<ID3D12Resource, String> {
        let at = (self.made.iter()).position(|(w, _)| *w == whose);
        let at = at.unwrap_or_else(|| {
            self.made.push((whose, Seats::new()));
            self.made.len() - 1
        });
        let copies = &mut self.made[at].1;
        for (texture, uses) in copies.forgotten() {
            self.old.put(texture, uses);
        }
        if let Some(((texture, uses), _)) = copies.find(&kind) {
            uses.add(now);
            return Ok(texture.clone());
        }
        if let Some((texture, uses)) = copies.room() {
            self.old.put(texture, uses);
        }
        // SAFETY: textura viva; as descrições vivem até o fim da chamada.
        let texture = unsafe {
            let desc = D3D12_RESOURCE_DESC {
                Alignment: 0,
                Width: kind.0.into(),
                Height: kind.1,
                DepthOrArraySize: 1,
                MipLevels: 1,
                SampleDesc: DXGI_SAMPLE_DESC {
                    Count: 1,
                    Quality: 0,
                },
                Flags: D3D12_RESOURCE_FLAG_NONE,
                ..like.GetDesc()
            };
            let heap = D3D12_HEAP_PROPERTIES {
                Type: D3D12_HEAP_TYPE_DEFAULT,
                ..Default::default()
            };
            let mut device: Option<ID3D12Device> = None;
            let mut made: Option<ID3D12Resource> = None;
            (like.GetDevice(&mut device))
                .and_then(|()| {
                    let device = device.ok_or_else(windows::core::Error::empty)?;
                    let none = D3D12_HEAP_FLAG_NONE;
                    device.CreateCommittedResource(&heap, none, &desc, READ, None, &mut made)
                })
                .map_err(|e| format!("sem memória de vídeo para as camadas: {e}"))?;
            made.ok_or("sem as camadas")?
        };
        let mut uses = Uses::default();
        uses.add(now);
        copies.put(kind, (texture.clone(), uses));
        Ok(texture)
    }
}

/// Põe cada textura do jogo no estado que o DLSS pede, ou, com `back`, no de antes.
///
/// # Safety
/// Ver [`Layers::split`].
pub unsafe fn ready(
    list: &ID3D12GraphicsCommandList,
    inputs: &[&Part<'_>],
    output: &Part<'_>,
    back: bool,
) {
    let mut all: Vec<(
        &ID3D12Resource,
        D3D12_RESOURCE_STATES,
        D3D12_RESOURCE_STATES,
    )> = Vec::new();
    for p in inputs {
        let seen = all.iter().any(|(t, ..)| t.as_raw() == p.texture.as_raw());
        if !p.state.contains(READ) && !seen {
            all.push((p.texture, p.state, READ));
        }
    }
    if output.state != D3D12_RESOURCE_STATE_UNORDERED_ACCESS {
        all.push((
            output.texture,
            output.state,
            D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
        ));
    }
    let turns = all.into_iter().map(|(t, from, to)| {
        if back {
            turn(t, to, from)
        } else {
            turn(t, from, to)
        }
    });
    // SAFETY: contrato desta função.
    unsafe { barriers(list, turns.collect()) };
}

pub(crate) fn place(texture: &ID3D12Resource) -> D3D12_TEXTURE_COPY_LOCATION {
    D3D12_TEXTURE_COPY_LOCATION {
        pResource: ManuallyDrop::new(Some(texture.clone())),
        Type: D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX,
        Anonymous: D3D12_TEXTURE_COPY_LOCATION_0 {
            SubresourceIndex: 0,
        },
    }
}

pub(crate) fn turn(
    texture: &ID3D12Resource,
    from: D3D12_RESOURCE_STATES,
    to: D3D12_RESOURCE_STATES,
) -> D3D12_RESOURCE_BARRIER {
    D3D12_RESOURCE_BARRIER {
        Type: D3D12_RESOURCE_BARRIER_TYPE_TRANSITION,
        Flags: D3D12_RESOURCE_BARRIER_FLAG_NONE,
        Anonymous: D3D12_RESOURCE_BARRIER_0 {
            Transition: ManuallyDrop::new(D3D12_RESOURCE_TRANSITION_BARRIER {
                pResource: ManuallyDrop::new(Some(texture.clone())),
                Subresource: D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES,
                StateBefore: from,
                StateAfter: to,
            }),
        },
    }
}

/// # Safety
/// Todas são de transição, e os estados de antes são os de verdade.
pub(crate) unsafe fn barriers(
    list: &ID3D12GraphicsCommandList,
    mut all: Vec<D3D12_RESOURCE_BARRIER>,
) {
    if all.is_empty() {
        return;
    }
    // SAFETY: contrato desta função; cada referência é solta uma vez.
    unsafe {
        list.ResourceBarrier(&all);
        for b in &mut all {
            let t = &mut *b.Anonymous.Transition;
            ManuallyDrop::drop(&mut t.pResource);
        }
    }
}

#[cfg(test)]
pub(crate) mod tests {
    use std::sync::{Mutex, MutexGuard, PoisonError};

    use windows::Win32::Foundation::HANDLE;
    use windows::Win32::Graphics::Direct3D::D3D_FEATURE_LEVEL_11_0;
    use windows::Win32::Graphics::Dxgi::Common::*;
    use windows::Win32::Graphics::Dxgi::{CreateDXGIFactory1, IDXGIAdapter, IDXGIFactory4};

    use super::*;

    const EYE: u32 = 256;
    const LINES: u32 = 4;

    /// Um teste de cada vez: o Direct3D por software do Windows (`d3d10warp.dll`) às vezes derruba o processo quando vários fios
    /// preparam e rodam programas nele. Numa placa de verdade isso não acontece.
    pub(crate) fn alone() -> MutexGuard<'static, ()> {
        static ONE: Mutex<()> = Mutex::new(());
        ONE.lock().unwrap_or_else(PoisonError::into_inner)
    }

    /// No Direct3D por software: serve em qualquer máquina.
    fn device() -> ID3D12Device {
        // SAFETY: criação comum; a saída é conferida.
        unsafe {
            let factory: IDXGIFactory4 = CreateDXGIFactory1().unwrap();
            let adapter: IDXGIAdapter = factory.EnumWarpAdapter().unwrap();
            let mut device = None;
            D3D12CreateDevice(&adapter, D3D_FEATURE_LEVEL_11_0, &mut device).unwrap();
            device.unwrap()
        }
    }

    fn resource(
        device: &ID3D12Device,
        heap: D3D12_HEAP_TYPE,
        (dimension, width, height, format, layout): (
            D3D12_RESOURCE_DIMENSION,
            u32,
            u32,
            DXGI_FORMAT,
            D3D12_TEXTURE_LAYOUT,
        ),
        state: D3D12_RESOURCE_STATES,
    ) -> ID3D12Resource {
        let desc = D3D12_RESOURCE_DESC {
            Dimension: dimension,
            Width: width.into(),
            Height: height,
            DepthOrArraySize: 1,
            MipLevels: 1,
            Format: format,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            Layout: layout,
            ..Default::default()
        };
        let heap = D3D12_HEAP_PROPERTIES {
            Type: heap,
            ..Default::default()
        };
        let mut out = None;
        // SAFETY: descrição completa e saída válida.
        unsafe {
            let none = D3D12_HEAP_FLAG_NONE;
            (device.CreateCommittedResource(&heap, none, &desc, state, None, &mut out)).unwrap();
        }
        out.unwrap()
    }

    fn lines(buffer: &ID3D12Resource, width: u32) -> D3D12_TEXTURE_COPY_LOCATION {
        D3D12_TEXTURE_COPY_LOCATION {
            pResource: ManuallyDrop::new(Some(buffer.clone())),
            Type: D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT,
            Anonymous: D3D12_TEXTURE_COPY_LOCATION_0 {
                PlacedFootprint: D3D12_PLACED_SUBRESOURCE_FOOTPRINT {
                    Offset: 0,
                    Footprint: D3D12_SUBRESOURCE_FOOTPRINT {
                        Format: DXGI_FORMAT_R8_UNORM,
                        Width: width,
                        Height: LINES,
                        Depth: 1,
                        RowPitch: width,
                    },
                },
            },
        }
    }

    #[test]
    fn each_eye_gets_only_its_half_and_the_copies_are_kept() {
        let _alone = alone();
        let device = device();
        let bytes = |heap, size, state| {
            let kind = (
                D3D12_RESOURCE_DIMENSION_BUFFER,
                size,
                1,
                DXGI_FORMAT_UNKNOWN,
                D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
            );
            resource(&device, heap, kind, state)
        };
        let up = bytes(
            D3D12_HEAP_TYPE_UPLOAD,
            2 * EYE * LINES,
            D3D12_RESOURCE_STATE_GENERIC_READ,
        );
        let down = [(); 2].map(|()| {
            bytes(
                D3D12_HEAP_TYPE_READBACK,
                EYE * LINES,
                D3D12_RESOURCE_STATE_COPY_DEST,
            )
        });
        let both = resource(
            &device,
            D3D12_HEAP_TYPE_DEFAULT,
            (
                D3D12_RESOURCE_DIMENSION_TEXTURE2D,
                2 * EYE,
                LINES,
                DXGI_FORMAT_R8_UNORM,
                D3D12_TEXTURE_LAYOUT_UNKNOWN,
            ),
            D3D12_RESOURCE_STATE_COPY_DEST,
        );
        let mut layers = Layers::default();
        // SAFETY: tudo vive até a placa terminar, e as leituras ficam dentro de cada memória.
        unsafe {
            let mut map = std::ptr::null_mut();
            up.Map(0, None, Some(&mut map)).unwrap();
            for i in 0..2 * EYE * LINES {
                *map.cast::<u8>().add(i as usize) = 1 + (i / EYE % 2) as u8;
            }
            up.Unmap(0, None);

            let kind = D3D12_COMMAND_LIST_TYPE_DIRECT;
            let allocator: ID3D12CommandAllocator = device.CreateCommandAllocator(kind).unwrap();
            let list: ID3D12GraphicsCommandList =
                device.CreateCommandList(0, kind, &allocator, None).unwrap();
            list.CopyTextureRegion(&place(&both), 0, 0, 0, &lines(&up, 2 * EYE), None);
            let part = || Part {
                texture: &both,
                state: D3D12_RESOURCE_STATE_COPY_DEST,
                area: [0, 0, 2 * EYE, LINES],
            };
            let guides = [(Guide::BeforeParticles, part()), (Guide::Normals, part())];
            let first = layers.split(&list, &part(), &guides, 2).unwrap();
            let again = layers.split(&list, &part(), &guides, 2).unwrap();
            for eye in 0..2 {
                // As normais o DLSS lê só pelo recorte: ficam na textura do jogo.
                assert_eq!(first[eye].guides.len(), 1);
                assert_eq!(
                    first[eye].guides[0].1.as_raw(),
                    again[eye].guides[0].1.as_raw()
                );
                assert!(again[eye].motion.is_some());
                let copy = &again[eye].guides[0].1;
                barriers(
                    &list,
                    vec![turn(copy, READ, D3D12_RESOURCE_STATE_COPY_SOURCE)],
                );
                list.CopyTextureRegion(&lines(&down[eye], EYE), 0, 0, 0, &place(copy), None);
            }
            list.Close().unwrap();
            let queue: ID3D12CommandQueue =
                (device.CreateCommandQueue(&D3D12_COMMAND_QUEUE_DESC {
                    Type: kind,
                    ..Default::default()
                }))
                .unwrap();
            let fence: ID3D12Fence = device.CreateFence(0, D3D12_FENCE_FLAG_NONE).unwrap();
            queue.ExecuteCommandLists(&[Some(list.cast().unwrap())]);
            queue.Signal(&fence, 1).unwrap();
            fence.SetEventOnCompletion(1, HANDLE::default()).unwrap();
            for (eye, buffer) in down.iter().enumerate() {
                let mut map = std::ptr::null_mut();
                buffer.Map(0, None, Some(&mut map)).unwrap();
                let seen = std::slice::from_raw_parts(map.cast::<u8>(), (EYE * LINES) as usize);
                assert!(seen.iter().all(|v| *v == 1 + eye as u8), "olho {eye}");
            }
        }
    }
}
