//! A textura em que a imagem grande nasce, e a cópia dela para a do jogo.

use std::mem::ManuallyDrop;
use std::time::{Duration, Instant};

use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::{DXGI_FORMAT, DXGI_SAMPLE_DESC};
use windows::core::{Error, Interface, Result};

/// Depois disto a placa já não usa o que foi trocado.
const LINGER: Duration = Duration::from_secs(2);

type Kind = (usize, [u32; 2], u16);

#[derive(Default)]
pub struct Own {
    made: Option<(Kind, ID3D12Resource)>,
    old: Vec<(Instant, ID3D12Resource)>,
}

impl Own {
    /// Em `UNORDERED_ACCESS`. `like`: uma textura do mesmo device.
    pub fn texture(
        &mut self,
        like: &ID3D12Resource,
        size: [u32; 2],
        format: u16,
    ) -> Option<ID3D12Resource> {
        self.old.retain(|(at, _)| at.elapsed() < LINGER);
        let mut device: Option<ID3D12Device> = None;
        // SAFETY: textura viva.
        unsafe { like.GetDevice(&mut device) }.ok()?;
        let device = device?;
        let kind = (device.as_raw() as usize, size, format);
        if let Some((made, texture)) = &self.made
            && *made == kind
        {
            return Some(texture.clone());
        }
        let format = DXGI_FORMAT(format.into());
        let made = texture(&device, size, format, D3D12_RESOURCE_STATE_UNORDERED_ACCESS).ok()?;
        if let Some((_, old)) = self.made.replace((kind, made.clone())) {
            self.old.push((Instant::now(), old));
        }
        Some(made)
    }

    /// Copia `ours` para `output`. As duas entram e saem em `UNORDERED_ACCESS`.
    ///
    /// # Safety
    /// Lista aberta, texturas vivas até a placa terminar, com formatos da mesma família e pelo menos deste tamanho.
    pub unsafe fn give(
        &self,
        list: &ID3D12GraphicsCommandList,
        ours: &ID3D12Resource,
        output: &ID3D12Resource,
        [right, bottom]: [u32; 2],
    ) {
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
