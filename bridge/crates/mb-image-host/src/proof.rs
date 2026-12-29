//! Só para provas, com `MODBRIDGE_PROVA`: o número que o jogo pintou em cada imagem tem de ser o que ele disse, e só pode crescer.

use std::path::PathBuf;
use std::sync::{Mutex, PoisonError};

use mb_d3d9::link::Scene;
use mb_d3d9::send::{self, SQUARE};
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::core::Result;

use crate::feed::made;

#[derive(Default)]
struct Seen {
    good: u32,
    /// O número pintado não é o que veio junto.
    wrong: u32,
    /// Menor ou igual ao anterior.
    back: u32,
    /// Números que não apareceram.
    skipped: u32,
    last: u32,
    copy: Option<ID3D11Texture2D>,
}

// SAFETY: a textura é livre entre threads.
unsafe impl Send for Seen {}

pub struct Proof {
    seen: Mutex<Seen>,
    pub scene: bool,
    /// Onde guardar as imagens de alguns quadros seguidos, sem cabeçalho.
    dir: Option<PathBuf>,
}

/// De quantos em quantos quadros guardar, e quantos seguidos.
const EVERY: u32 = 120;
const RUN: u32 = 2;

impl Proof {
    pub fn wanted() -> Option<Self> {
        std::env::var_os("MODBRIDGE_PROVA").map(|what| Self {
            seen: Mutex::default(),
            scene: what == "cena",
            dir: std::env::var_os("MODBRIDGE_CENAS").map(PathBuf::from),
        })
    }

    pub fn check(
        &self,
        device: &ID3D11Device,
        context: &ID3D11DeviceContext,
        image: &ID3D11Texture2D,
        number: u32,
    ) {
        let mut seen = self.seen.lock().unwrap_or_else(PoisonError::into_inner);
        let painted = look(&mut seen.copy, device, context, image).ok().flatten();
        if painted == Some(number & 0xFFFF) {
            seen.good += 1;
        } else {
            seen.wrong += 1;
        }
        if number <= seen.last {
            seen.back += 1;
        } else if seen.last > 0 {
            seen.skipped += number - seen.last - 1;
        }
        seen.last = number;
    }

    /// Guarda a cor, a profundidade, o movimento, o HUD e a cor como o jogo a fez, e a cena em texto.
    pub fn photo(
        &self,
        device: &ID3D11Device,
        context: &ID3D11DeviceContext,
        number: u32,
        scene: Option<&Scene>,
        images: [&ID3D11Texture2D; 5],
    ) {
        let (Some(dir), Some(scene)) = (&self.dir, scene) else {
            return;
        };
        if number % EVERY >= RUN {
            return;
        }
        let _ = std::fs::write(dir.join(format!("{number}.txt")), format!("{scene:?}"));
        let names = ["cor", "fundo", "movimento", "hud", "entrada"];
        for (name, image) in names.iter().zip(images) {
            if let Ok((bytes, width, height)) = whole(device, context, image) {
                let file = format!("{number}-{name}-{width}x{height}.raw");
                let _ = std::fs::write(dir.join(file), bytes);
            }
        }
    }

    /// Desde o começo.
    pub fn summary(&self) -> String {
        let s = self.seen.lock().unwrap_or_else(PoisonError::into_inner);
        format!(
            "certas {}, trocadas {}, fora de ordem {}, puladas {}",
            s.good, s.wrong, s.back, s.skipped
        )
    }
}

fn look(
    copy: &mut Option<ID3D11Texture2D>,
    device: &ID3D11Device,
    context: &ID3D11DeviceContext,
    image: &ID3D11Texture2D,
) -> Result<Option<u32>> {
    let (width, height) = (16 * SQUARE as u32, SQUARE as u32);
    let mut desc = D3D11_TEXTURE2D_DESC::default();
    // SAFETY: objetos do mesmo device, com a trava do contexto; a memória só é lida enquanto está aberta.
    unsafe {
        image.GetDesc(&mut desc);
        // A imagem inteira e a camada do HUD têm formatos diferentes.
        let other = copy.as_ref().is_some_and(|c| {
            let mut old = D3D11_TEXTURE2D_DESC::default();
            c.GetDesc(&mut old);
            old.Format != desc.Format
        });
        if other || copy.is_none() {
            device.CreateTexture2D(
                &D3D11_TEXTURE2D_DESC {
                    Width: width,
                    Height: height,
                    MipLevels: 1,
                    ArraySize: 1,
                    Format: desc.Format,
                    SampleDesc: DXGI_SAMPLE_DESC {
                        Count: 1,
                        Quality: 0,
                    },
                    Usage: D3D11_USAGE_STAGING,
                    CPUAccessFlags: D3D11_CPU_ACCESS_READ.0 as u32,
                    ..Default::default()
                },
                None,
                Some(copy),
            )?;
        }
        let copy = made(copy.clone())?;
        let part = D3D11_BOX {
            right: width,
            bottom: height,
            back: 1,
            ..Default::default()
        };
        context.CopySubresourceRegion(&copy, 0, 0, 0, 0, image, 0, Some(&part));
        let mut open = D3D11_MAPPED_SUBRESOURCE::default();
        context.Map(&copy, 0, D3D11_MAP_READ, 0, Some(&mut open))?;
        let pitch = open.RowPitch as usize;
        let bytes = std::slice::from_raw_parts(open.pData.cast::<u8>(), pitch * (SQUARE - 1));
        let number = send::read(bytes, pitch);
        context.Unmap(&copy, 0);
        Ok(number)
    }
}

/// Quatro bytes por ponto, sem folga entre as linhas.
fn whole(
    device: &ID3D11Device,
    context: &ID3D11DeviceContext,
    image: &ID3D11Texture2D,
) -> Result<(Vec<u8>, u32, u32)> {
    let mut desc = D3D11_TEXTURE2D_DESC::default();
    // SAFETY: como em `look`.
    unsafe {
        image.GetDesc(&mut desc);
        desc.Usage = D3D11_USAGE_STAGING;
        desc.BindFlags = 0;
        desc.MiscFlags = 0;
        desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ.0 as u32;
        let mut copy = None;
        device.CreateTexture2D(&desc, None, Some(&mut copy))?;
        let copy: ID3D11Texture2D = made(copy)?;
        context.CopyResource(&copy, image);
        let mut open = D3D11_MAPPED_SUBRESOURCE::default();
        context.Map(&copy, 0, D3D11_MAP_READ, 0, Some(&mut open))?;
        let line = desc.Width as usize * 4;
        let mut bytes = Vec::with_capacity(line * desc.Height as usize);
        for y in 0..desc.Height as usize {
            let from = open.pData.cast::<u8>().add(y * open.RowPitch as usize);
            bytes.extend_from_slice(std::slice::from_raw_parts(from, line));
        }
        context.Unmap(&copy, 0);
        Ok((bytes, desc.Width, desc.Height))
    }
}
