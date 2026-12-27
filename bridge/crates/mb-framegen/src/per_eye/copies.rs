//! As texturas de cada olho. O DLSS não escreve fora do canto da imagem, e lê mal fora dele (visto por `cyberpunk-vr-port`,
//! (c) 2026 dariulone, MIT): cada olho recebe cópias só dele.
//!
//! A GPU executa as listas na ordem, então uma textura por olho e por tipo basta. Criar é sempre fora da thread do jogo.

use std::ffi::c_void;
use std::mem::{ManuallyDrop, transmute_copy};
use std::time::Duration;

use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::core::{Error, GUID, Interface, Result};

/// Depois disto a placa já terminou tudo o que o jogo mandou. Uma lista ainda não enviada segura as cópias: ver [`hold`].
const GRACE: Duration = Duration::from_secs(3);
const MOST: usize = 96;

pub const READ: D3D12_RESOURCE_STATES = D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
pub const WRITE: D3D12_RESOURCE_STATES = D3D12_RESOURCE_STATE_UNORDERED_ACCESS;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Use {
    /// A metade de um olho (0 ou 1).
    Input(usize),
    Output,
    /// Uma profundidade só pode ser copiada inteira: passa por aqui antes.
    Whole,
}

#[derive(Clone, Copy, PartialEq, Eq)]
struct Shape {
    device: usize,
    buffer: u32,
    purpose: Use,
    format: DXGI_FORMAT,
    size: [u32; 2],
}

pub struct Copies {
    made: Vec<(Shape, ID3D12Resource)>,
    wanted: Vec<(ID3D12Device, Shape)>,
}

fn typed(f: DXGI_FORMAT) -> DXGI_FORMAT {
    match f {
        DXGI_FORMAT_R16G16B16A16_TYPELESS => DXGI_FORMAT_R16G16B16A16_FLOAT,
        DXGI_FORMAT_R32G32B32A32_TYPELESS => DXGI_FORMAT_R32G32B32A32_FLOAT,
        DXGI_FORMAT_R10G10B10A2_TYPELESS => DXGI_FORMAT_R10G10B10A2_UNORM,
        DXGI_FORMAT_R8G8B8A8_TYPELESS => DXGI_FORMAT_R8G8B8A8_UNORM,
        DXGI_FORMAT_R16G16_TYPELESS => DXGI_FORMAT_R16G16_FLOAT,
        DXGI_FORMAT_R32G32_TYPELESS => DXGI_FORMAT_R32G32_FLOAT,
        DXGI_FORMAT_R32_TYPELESS | DXGI_FORMAT_D32_FLOAT => DXGI_FORMAT_R32_FLOAT,
        DXGI_FORMAT_R16_TYPELESS | DXGI_FORMAT_D16_UNORM => DXGI_FORMAT_R16_UNORM,
        DXGI_FORMAT_R8_TYPELESS => DXGI_FORMAT_R8_UNORM,
        DXGI_FORMAT_R8G8_TYPELESS => DXGI_FORMAT_R8G8_UNORM,
        f => f,
    }
}

/// Tamanho e se é profundidade. `None` = não sabemos copiar.
pub fn describe(source: &ID3D12Resource) -> Option<([u32; 2], bool)> {
    // SAFETY: textura viva.
    let d = unsafe { source.GetDesc() };
    let simple = d.Dimension == D3D12_RESOURCE_DIMENSION_TEXTURE2D
        && d.DepthOrArraySize == 1
        && d.SampleDesc.Count == 1;
    let depth = d.Flags.contains(D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL);
    // Com estêncil são duas camadas.
    let planes = matches!(
        d.Format,
        DXGI_FORMAT_R24G8_TYPELESS
            | DXGI_FORMAT_D24_UNORM_S8_UINT
            | DXGI_FORMAT_R32G8X24_TYPELESS
            | DXGI_FORMAT_D32_FLOAT_S8X24_UINT
    );
    (simple && !planes).then_some(([d.Width as u32, d.Height], depth))
}

impl Copies {
    pub const EMPTY: Self = Self {
        made: Vec::new(),
        wanted: Vec::new(),
    };

    /// A textura pronta, ou o pedido para [`Self::missing`].
    pub fn get(
        &mut self,
        source: &ID3D12Resource,
        buffer: u32,
        purpose: Use,
        size: [u32; 2],
    ) -> Option<ID3D12Resource> {
        let mut device: Option<ID3D12Device> = None;
        // SAFETY: textura viva; destino válido.
        unsafe { source.GetDevice(&mut device) }.ok()?;
        let device = device?;
        // SAFETY: textura viva.
        let format = typed(unsafe { source.GetDesc() }.Format);
        let shape = Shape {
            device: device.as_raw() as usize,
            buffer,
            purpose,
            format,
            size,
        };
        if let Some((_, t)) = self.made.iter().find(|(s, _)| *s == shape) {
            return Some(t.clone());
        }
        if !self.wanted.iter().any(|(_, s)| *s == shape) && self.wanted.len() < MOST {
            self.wanted.push((device, shape));
        }
        None
    }

    pub fn take_wanted(&mut self) -> Wanted {
        Wanted(std::mem::take(&mut self.wanted))
    }

    /// Guarda as novas; as que elas substituem saem depois.
    pub fn put(&mut self, new: Made) {
        for (shape, texture) in new.0 {
            let same = |s: &Shape| (s.buffer, s.purpose) == (shape.buffer, shape.purpose);
            let (old, kept) = std::mem::take(&mut self.made)
                .into_iter()
                .partition(|(s, _)| same(s));
            self.made = kept;
            retire(old);
            self.made.push((shape, texture));
        }
    }

    pub fn clear(&mut self) {
        self.wanted.clear();
        retire(std::mem::take(&mut self.made));
    }

    pub fn count(&self) -> usize {
        self.made.len()
    }
}

pub struct Wanted(Vec<(ID3D12Device, Shape)>);
pub struct Made(Vec<(Shape, ID3D12Resource)>);

impl Wanted {
    pub fn is_empty(&self) -> bool {
        self.0.is_empty()
    }

    /// Demora: fora da thread do jogo e sem travar nada.
    pub fn make(self) -> Result<Made> {
        self.0
            .into_iter()
            .map(|(device, shape)| Ok((shape, create(&device, &shape)?)))
            .collect::<Result<_>>()
            .map(Made)
    }
}

fn create(device: &ID3D12Device, shape: &Shape) -> Result<ID3D12Resource> {
    let (state, flags) = match shape.purpose {
        Use::Input(_) => (READ, D3D12_RESOURCE_FLAG_NONE),
        Use::Output => (WRITE, D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS),
        Use::Whole => (D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_FLAG_NONE),
    };
    let desc = D3D12_RESOURCE_DESC {
        Dimension: D3D12_RESOURCE_DIMENSION_TEXTURE2D,
        Width: shape.size[0].into(),
        Height: shape.size[1],
        DepthOrArraySize: 1,
        MipLevels: 1,
        Format: shape.format,
        SampleDesc: DXGI_SAMPLE_DESC {
            Count: 1,
            Quality: 0,
        },
        Flags: flags,
        ..Default::default()
    };
    let heap = D3D12_HEAP_PROPERTIES {
        Type: D3D12_HEAP_TYPE_DEFAULT,
        ..Default::default()
    };
    let mut made = None;
    // SAFETY: device vivo; estruturas completas.
    unsafe {
        device.CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc, state, None, &mut made)
    }?;
    made.ok_or_else(Error::empty)
}

/// Faz a lista segurar as cópias até ser gravada de novo, ou acabar.
///
/// # Safety
/// `list` viva.
pub unsafe fn hold<'a>(
    list: &ID3D12GraphicsCommandList,
    copies: impl Iterator<Item = &'a ID3D12Resource>,
) {
    for (i, copy) in copies.enumerate() {
        let id = GUID::from_u128(0x6d6f_6462_7269_6467_6f6c_686f_0000_0000 | i as u128);
        // SAFETY: contrato; a lista soma a referência dela. Sem isso, vale só o prazo.
        let _ = unsafe { list.SetPrivateDataInterface(&id, copy) };
    }
}

fn retire(old: Vec<(Shape, ID3D12Resource)>) {
    if !old.is_empty() {
        std::thread::spawn(move || {
            std::thread::sleep(GRACE);
            drop(old);
        });
    }
}

/// Uma cópia de `from` para `to`.
pub struct Job {
    pub from: ID3D12Resource,
    pub from_state: D3D12_RESOURCE_STATES,
    pub to: ID3D12Resource,
    pub to_state: D3D12_RESOURCE_STATES,
    /// Esquerda, topo, largura e altura. `None` = inteira.
    pub area: Option<[u32; 4]>,
    pub at: [u32; 2],
}

fn borrowed(r: &ID3D12Resource) -> ManuallyDrop<Option<ID3D12Resource>> {
    // SAFETY: mesma representação; o `ManuallyDrop` não solta a referência.
    unsafe { transmute_copy(r) }
}

fn change(
    changes: &mut Vec<D3D12_RESOURCE_BARRIER>,
    resource: &ID3D12Resource,
    before: D3D12_RESOURCE_STATES,
    after: D3D12_RESOURCE_STATES,
) {
    // Um estado de leitura que já inclui o outro não precisa mudar.
    if before.contains(after) {
        return;
    }
    changes.push(D3D12_RESOURCE_BARRIER {
        Type: D3D12_RESOURCE_BARRIER_TYPE_TRANSITION,
        Flags: D3D12_RESOURCE_BARRIER_FLAG_NONE,
        Anonymous: D3D12_RESOURCE_BARRIER_0 {
            Transition: ManuallyDrop::new(D3D12_RESOURCE_TRANSITION_BARRIER {
                pResource: borrowed(resource),
                Subresource: D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES,
                StateBefore: before,
                StateAfter: after,
            }),
        },
    });
}

/// Grava as cópias e devolve cada textura ao estado dela.
///
/// # Safety
/// `list` está gravando; as texturas estão nos estados ditos e vivem até a GPU terminar.
pub unsafe fn run(list: &ID3D12GraphicsCommandList, jobs: &[Job]) {
    let (source, target) = (
        D3D12_RESOURCE_STATE_COPY_SOURCE,
        D3D12_RESOURCE_STATE_COPY_DEST,
    );
    let (mut before, mut after) = (Vec::new(), Vec::new());
    let mut seen: Vec<*mut c_void> = Vec::new();
    for job in jobs {
        for (r, state, needed) in [
            (&job.from, job.from_state, source),
            (&job.to, job.to_state, target),
        ] {
            // A mesma textura pode ter duas etiquetas.
            if !seen.contains(&r.as_raw()) {
                seen.push(r.as_raw());
                change(&mut before, r, state, needed);
                if !state.contains(needed) {
                    change(&mut after, r, needed, state);
                }
            }
        }
    }
    let place = |r: &ID3D12Resource| D3D12_TEXTURE_COPY_LOCATION {
        pResource: borrowed(r),
        Type: D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX,
        Anonymous: D3D12_TEXTURE_COPY_LOCATION_0 {
            SubresourceIndex: 0,
        },
    };
    // SAFETY: contrato desta função.
    unsafe {
        if !before.is_empty() {
            list.ResourceBarrier(&before);
        }
        for job in jobs {
            let area = job.area.map(|[left, top, width, height]| D3D12_BOX {
                left,
                top,
                front: 0,
                right: left + width,
                bottom: top + height,
                back: 1,
            });
            list.CopyTextureRegion(
                &place(&job.to),
                job.at[0],
                job.at[1],
                0,
                &place(&job.from),
                area.as_ref().map(std::ptr::from_ref),
            );
        }
        if !after.is_empty() {
            list.ResourceBarrier(&after);
        }
    }
}
