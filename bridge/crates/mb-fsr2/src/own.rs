//! A textura em que a imagem grande nasce, e a cópia dela para a do jogo.

use std::mem::ManuallyDrop;

use mb_dlss::later::{self, Later, Uses};
use mb_dlss::seats::Seats;
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::{DXGI_FORMAT, DXGI_SAMPLE_DESC};
use windows::core::{Error, Interface, Result};

/// Imagens trocadas que ainda esperam a placa.
const MOST: usize = 16;

type Kind = (usize, [u32; 2], u16);

pub struct Own {
    /// Uma por vista do jogo.
    made: Seats<Kind, (ID3D12Resource, Uses)>,
    old: Later<ID3D12Resource>,
}

impl Default for Own {
    fn default() -> Self {
        Self {
            made: Seats::new(),
            old: Later::new(MOST),
        }
    }
}

impl Drop for Own {
    fn drop(&mut self) {
        for (old, uses) in self.made.take() {
            self.old.put(old, uses);
        }
    }
}

impl Own {
    #[cfg(test)]
    pub fn waiting(&self) -> usize {
        self.old.len()
    }

    /// Em `UNORDERED_ACCESS`, para usar em `list`. `like`: uma textura do mesmo device. Depois do último uso, [`later::seal`].
    pub fn texture(
        &mut self,
        list: &ID3D12GraphicsCommandList,
        like: &ID3D12Resource,
        size: [u32; 2],
        format: u16,
    ) -> Option<ID3D12Resource> {
        let now = Some(later::used(list));
        self.old.tidy();
        let mut device: Option<ID3D12Device> = None;
        // SAFETY: textura viva.
        unsafe { like.GetDevice(&mut device) }.ok()?;
        let device = device?;
        let kind = (device.as_raw() as usize, size, format);
        for (old, uses) in self.made.forgotten() {
            self.old.put(old, uses);
        }
        if let Some(((texture, uses), _)) = self.made.find(&kind) {
            uses.add(now);
            return Some(texture.clone());
        }
        if self.old.is_full() {
            return None;
        }
        let format = DXGI_FORMAT(format.into());
        let made = texture(&device, size, format, D3D12_RESOURCE_STATE_UNORDERED_ACCESS).ok()?;
        if let Some((old, uses)) = self.made.room() {
            self.old.put(old, uses);
        }
        let mut uses = Uses::default();
        uses.add(now);
        self.made.put(kind, (made.clone(), uses));
        Some(made)
    }

    /// Copia `ours` para `output`. As duas entram e saem em `UNORDERED_ACCESS`.
    ///
    /// # Safety
    /// Lista aberta, texturas vivas até a placa terminar, com formatos da mesma família e pelo menos deste tamanho. Depois,
    /// [`later::seal`].
    pub unsafe fn give(
        &mut self,
        list: &ID3D12GraphicsCommandList,
        ours: &ID3D12Resource,
        output: &ID3D12Resource,
        [right, bottom]: [u32; 2],
    ) {
        let now = Some(later::used(list));
        if let Some((_, uses)) = self.made.iter_mut().find(|(t, _)| t == ours) {
            uses.add(now);
        } else {
            // Foi trocada depois de feita, e antes desta última leitura.
            let mut uses = Uses::default();
            uses.add(now);
            self.old.put(ours.clone(), uses);
        }
        let write = D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
        let turns = [
            (ours, D3D12_RESOURCE_STATE_COPY_SOURCE),
            (output, D3D12_RESOURCE_STATE_COPY_DEST),
        ];
        let area = D3D12_BOX {
            right,
            bottom,
            back: 1,
            ..Default::default()
        };
        // SAFETY: contrato desta função; cada referência é solta uma vez.
        unsafe {
            barriers(list, turns.map(|(t, to)| (t, write, to)));
            let (mut to, mut from) = (place(output), place(ours));
            list.CopyTextureRegion(&to, 0, 0, 0, &from, Some(&area));
            ManuallyDrop::drop(&mut to.pResource);
            ManuallyDrop::drop(&mut from.pResource);
            barriers(list, turns.map(|(t, to)| (t, to, write)));
        }
    }
}

/// Uma textura em que os nossos programas podem escrever.
pub(crate) fn texture(
    device: &ID3D12Device,
    size: [u32; 2],
    format: DXGI_FORMAT,
    state: D3D12_RESOURCE_STATES,
) -> Result<ID3D12Resource> {
    let desc = D3D12_RESOURCE_DESC {
        Dimension: D3D12_RESOURCE_DIMENSION_TEXTURE2D,
        Width: size[0].into(),
        Height: size[1],
        DepthOrArraySize: 1,
        MipLevels: 1,
        Format: format,
        SampleDesc: DXGI_SAMPLE_DESC {
            Count: 1,
            Quality: 0,
        },
        Flags: D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS,
        ..Default::default()
    };
    let heap = D3D12_HEAP_PROPERTIES {
        Type: D3D12_HEAP_TYPE_DEFAULT,
        ..Default::default()
    };
    let mut made = None;
    let none = D3D12_HEAP_FLAG_NONE;
    // SAFETY: as descrições vivem até o fim da chamada.
    unsafe { device.CreateCommittedResource(&heap, none, &desc, state, None, &mut made) }?;
    made.ok_or_else(Error::empty)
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

type Turn<'a> = (
    &'a ID3D12Resource,
    D3D12_RESOURCE_STATES,
    D3D12_RESOURCE_STATES,
);

/// # Safety
/// Lista aberta; os estados de antes são os de verdade.
pub(crate) unsafe fn barriers<const N: usize>(
    list: &ID3D12GraphicsCommandList,
    all: [Turn<'_>; N],
) {
    let mut all = all.map(|(t, from, to)| D3D12_RESOURCE_BARRIER {
        Type: D3D12_RESOURCE_BARRIER_TYPE_TRANSITION,
        Flags: D3D12_RESOURCE_BARRIER_FLAG_NONE,
        Anonymous: D3D12_RESOURCE_BARRIER_0 {
            Transition: ManuallyDrop::new(D3D12_RESOURCE_TRANSITION_BARRIER {
                pResource: ManuallyDrop::new(Some(t.clone())),
                Subresource: D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES,
                StateBefore: from,
                StateAfter: to,
            }),
        },
    });
    // SAFETY: contrato desta função; cada referência é solta uma vez.
    unsafe {
        list.ResourceBarrier(&all);
        for b in &mut all {
            let turn = &mut *b.Anonymous.Transition;
            ManuallyDrop::drop(&mut turn.pResource);
        }
    }
}
