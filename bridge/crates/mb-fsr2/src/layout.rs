//! O que cada posição de uma assinatura entrega ao programa.

use std::collections::HashMap;
use std::sync::{Arc, PoisonError, RwLock};

use windows::Win32::Graphics::Direct3D12::*;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Kind {
    Read,
    Write,
    Constants,
    Sampler,
}

/// Uma faixa de lugares seguidos.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Range {
    /// A posição na assinatura.
    pub parameter: u32,
    pub kind: Kind,
    /// O primeiro registro no programa, e o grupo dele.
    pub register: u32,
    pub space: u32,
    pub count: u32,
    /// Onde começa na tabela. `None` = o endereço vem direto, sem tabela.
    pub offset: Option<u32>,
}

pub type Layout = Arc<[Range]>;

static ALL: RwLock<Option<HashMap<usize, Layout>>> = RwLock::new(None);

pub fn made(signature: usize, blob: &[u8]) {
    let Some(layout) = parse(blob) else { return };
    let mut all = ALL.write().unwrap_or_else(PoisonError::into_inner);
    all.get_or_insert_default().insert(signature, layout.into());
}

pub fn of(signature: usize) -> Option<Layout> {
    let all = ALL.read().unwrap_or_else(PoisonError::into_inner);
    all.as_ref()?.get(&signature).cloned()
}

fn parse(blob: &[u8]) -> Option<Vec<Range>> {
    let mut out = Vec::new();
    // SAFETY: a biblioteca confere o conteúdo; a descrição vive enquanto `reader` viver.
    unsafe {
        let mut reader: Option<ID3D12VersionedRootSignatureDeserializer> = None;
        D3D12CreateVersionedRootSignatureDeserializer(
            blob.as_ptr().cast(),
            blob.len(),
            &<ID3D12VersionedRootSignatureDeserializer as windows::core::Interface>::IID,
            (&raw mut reader).cast(),
        )
        .ok()?;
        let reader = reader?;
        let desc = reader
            .GetRootSignatureDescAtVersion(D3D_ROOT_SIGNATURE_VERSION_1_1)
            .ok()?;
        let desc = (*desc).Anonymous.Desc_1_1;
        for i in 0..desc.NumParameters {
            let p = &*desc.pParameters.add(i as usize);
            let direct = |kind| Range {
                parameter: i,
                kind,
                register: p.Anonymous.Descriptor.ShaderRegister,
                space: p.Anonymous.Descriptor.RegisterSpace,
                count: 1,
                offset: None,
            };
            match p.ParameterType {
                D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE => {
                    let table = p.Anonymous.DescriptorTable;
                    let mut next = 0;
                    for k in 0..table.NumDescriptorRanges {
                        let r = &*table.pDescriptorRanges.add(k as usize);
                        let offset = match r.OffsetInDescriptorsFromTableStart {
                            u32::MAX => next,
                            fixed => fixed,
                        };
                        next = offset.saturating_add(r.NumDescriptors);
                        out.push(Range {
                            parameter: i,
                            kind: match r.RangeType {
                                D3D12_DESCRIPTOR_RANGE_TYPE_SRV => Kind::Read,
                                D3D12_DESCRIPTOR_RANGE_TYPE_UAV => Kind::Write,
                                D3D12_DESCRIPTOR_RANGE_TYPE_CBV => Kind::Constants,
                                _ => Kind::Sampler,
                            },
                            register: r.BaseShaderRegister,
                            space: r.RegisterSpace,
                            count: r.NumDescriptors,
                            offset: Some(offset),
                        });
                    }
                }
                D3D12_ROOT_PARAMETER_TYPE_CBV => out.push(direct(Kind::Constants)),
                D3D12_ROOT_PARAMETER_TYPE_SRV => out.push(direct(Kind::Read)),
                D3D12_ROOT_PARAMETER_TYPE_UAV => out.push(direct(Kind::Write)),
                _ => {}
            }
        }
    }
    Some(out)
}
