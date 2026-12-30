//! A nitidez da imagem do DLSS, que não faz mais isso sozinho. Um programa de cálculo depois dele e antes do HUD, em Direct3D 11
//! ([`Crisp11`]) e 12 ([`Crisp12`]).

use std::mem::ManuallyDrop;

use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::core::{Error, Interface, Result};

use crate::later::{self, Later, Use, Uses};
use crate::layers::{barriers, place, turn};
use crate::seats::Seats;

/// O que cai bem na maioria dos jogos.
pub const USUAL: f32 = 0.3;

/// O `Ajuste` do shader.
#[repr(C)]
#[derive(Clone, Copy)]
struct Numbers {
    from: [u32; 2],
    to: [u32; 2],
    size: [u32; 2],
    strength: f32,
    hdr: u32,
}

fn made<T>(value: Option<T>) -> Result<T> {
    value.ok_or_else(Error::empty)
}

pub struct Crisp11 {
    shader: ID3D11ComputeShader,
    numbers: ID3D11Buffer,
}

impl Crisp11 {
    pub fn new(device: &ID3D11Device) -> Result<Self> {
        let desc = D3D11_BUFFER_DESC {
            ByteWidth: size_of::<Numbers>() as u32,
            Usage: D3D11_USAGE_DEFAULT,
            BindFlags: D3D11_BIND_CONSTANT_BUFFER.0 as u32,
            ..Default::default()
        };
        let (mut shader, mut numbers) = (None, None);
        // SAFETY: device vivo; o programa é o deste crate.
        unsafe {
            let code = include_bytes!("../shaders/nitida_11.cso");
            device.CreateComputeShader(code, None, Some(&mut shader))?;
            device.CreateBuffer(&desc, None, Some(&mut numbers))?;
        }
        Ok(Self {
            shader: made(shader)?,
            numbers: made(numbers)?,
        })
    }

    /// Uma imagem comum (não HDR) inteira, de `from` para `to`.
    ///
    /// # Safety
    /// As vistas são deste device, de texturas diferentes com pelo menos `size`. O contexto fica com outras coisas ligadas.
    pub unsafe fn draw(
        &self,
        c: &ID3D11DeviceContext,
        from: &ID3D11ShaderResourceView,
        to: &ID3D11UnorderedAccessView,
        size: [u32; 2],
        strength: f32,
    ) {
        let numbers = Numbers {
            from: [0; 2],
            to: [0; 2],
            size,
            strength,
            hdr: 0,
        };
        // SAFETY: contrato desta função.
        unsafe {
            c.UpdateSubresource(&self.numbers, 0, None, (&raw const numbers).cast(), 0, 0);
            c.CSSetShader(&self.shader, None);
            c.CSSetConstantBuffers(0, Some(&[Some(self.numbers.clone())]));
            c.CSSetShaderResources(0, Some(&[Some(from.clone())]));
            c.CSSetUnorderedAccessViews(0, 1, Some(&Some(to.clone())), None);
            c.Dispatch(size[0].div_ceil(8), size[1].div_ceil(8), 1);
            c.CSSetUnorderedAccessViews(0, 1, Some(&None), None);
            c.CSSetShaderResources(0, Some(&[None]));
        }
    }
}

const READ: D3D12_RESOURCE_STATES = D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
const WRITE: D3D12_RESOURCE_STATES = D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
/// Pares de vistas em rodízio: a placa ainda lê os dos últimos quadros.
const PAIRS: u32 = 64;
/// Imagens trocadas que ainda esperam a placa.
const MOST: usize = 16;

/// A imagem que o DLSS fez, em `UNORDERED_ACCESS`.
pub struct Whole<'a> {
    pub texture: &'a ID3D12Resource,
    /// Esquerda, topo, largura e altura.
    pub area: [u32; 4],
    /// Imagens lado a lado.
    pub views: u32,
    /// Luz linear.
    pub hdr: bool,
}

pub struct Crisp12 {
    device: ID3D12Device,
    signature: ID3D12RootSignature,
    pipeline: ID3D12PipelineState,
    heap: ID3D12DescriptorHeap,
    step: u32,
    turn: u32,
    /// A imagem de antes, em [`READ`] entre um quadro e outro, por tamanho e formato, com os usos só dela.
    copies: Seats<([u32; 2], DXGI_FORMAT), (ID3D12Resource, Uses)>,
    uses: Uses,
    /// De cada par de vistas.
    pairs: Vec<Uses>,
    old: Later<ID3D12DeviceChild>,
}

impl Drop for Crisp12 {
    fn drop(&mut self) {
        for copy in self.copies.take() {
            self.retire(copy);
        }
        let all = [
            self.signature.cast(),
            self.pipeline.cast(),
            self.heap.cast(),
        ];
        for one in all.into_iter().flatten() {
            self.old.put(one, self.uses.clone());
        }
    }
}

/// O formato com que um programa lê e escreve.
fn typed(format: DXGI_FORMAT) -> DXGI_FORMAT {
    match format {
        DXGI_FORMAT_R16G16B16A16_TYPELESS => DXGI_FORMAT_R16G16B16A16_FLOAT,
        DXGI_FORMAT_R32G32B32A32_TYPELESS => DXGI_FORMAT_R32G32B32A32_FLOAT,
        DXGI_FORMAT_R10G10B10A2_TYPELESS => DXGI_FORMAT_R10G10B10A2_UNORM,
        DXGI_FORMAT_R8G8B8A8_TYPELESS => DXGI_FORMAT_R8G8B8A8_UNORM,
        DXGI_FORMAT_B8G8R8A8_TYPELESS => DXGI_FORMAT_B8G8R8A8_UNORM,
        other => other,
    }
}

impl Crisp12 {
    pub fn new(device: &ID3D12Device) -> Result<Self> {
        let code = include_bytes!("../shaders/nitida_12.cso");
        // SAFETY: device vivo; o programa é o deste crate, com a assinatura dentro.
        unsafe {
            let signature: ID3D12RootSignature = device.CreateRootSignature(0, code)?;
            let mut desc = D3D12_COMPUTE_PIPELINE_STATE_DESC {
                pRootSignature: ManuallyDrop::new(Some(signature.clone())),
                CS: D3D12_SHADER_BYTECODE {
                    pShaderBytecode: code.as_ptr().cast(),
                    BytecodeLength: code.len(),
                },
                ..Default::default()
            };
            let pipeline = device.CreateComputePipelineState(&desc);
            ManuallyDrop::drop(&mut desc.pRootSignature);
            let kind = D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV;
            let heap = device.CreateDescriptorHeap(&D3D12_DESCRIPTOR_HEAP_DESC {
                Type: kind,
                NumDescriptors: 2 * PAIRS,
                Flags: D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE,
                NodeMask: 0,
            })?;
            Ok(Self {
                device: device.clone(),
                signature,
                pipeline: pipeline?,
                heap,
                step: device.GetDescriptorHandleIncrementSize(kind),
                turn: 0,
                copies: Seats::new(),
                uses: Uses::default(),
                pairs: vec![Uses::default(); PAIRS as usize],
                old: Later::new(MOST),
            })
        }
    }

    #[cfg(test)]
    pub(crate) fn waiting(&self) -> usize {
        self.old.len()
    }

    fn retire(&mut self, (texture, uses): (ID3D12Resource, Uses)) {
        if let Ok(texture) = texture.cast() {
            self.old.put(texture, uses);
        }
    }

    fn copy(
        &mut self,
        like: &ID3D12Resource,
        size: [u32; 2],
        now: Option<Use>,
    ) -> Result<ID3D12Resource> {
        // SAFETY: textura viva.
        let format = unsafe { like.GetDesc() }.Format;
        for old in self.copies.forgotten() {
            self.retire(old);
        }
        if let Some(((copy, uses), _)) = self.copies.find(&(size, format)) {
            uses.add(now);
            return Ok(copy.clone());
        }
        if let Some(old) = self.copies.room() {
            self.retire(old);
        }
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
            ..Default::default()
        };
        let heap = D3D12_HEAP_PROPERTIES {
            Type: D3D12_HEAP_TYPE_DEFAULT,
            ..Default::default()
        };
        let mut texture = None;
        // SAFETY: descrição completa e saída válida.
        unsafe {
            let none = D3D12_HEAP_FLAG_NONE;
            (self.device).CreateCommittedResource(&heap, none, &desc, READ, None, &mut texture)?;
        }
        let texture: ID3D12Resource = made(texture)?;
        let mut uses = Uses::default();
        uses.add(now);
        self.copies.put((size, format), (texture.clone(), uses));
        Ok(texture)
    }

    /// Dá nitidez no próprio lugar; `strength` de 0 a 1. A imagem volta em `UNORDERED_ACCESS`. Com a placa muito atrasada, fica como está.
    ///
    /// # Safety
    /// Lista aberta, do mesmo device; a textura vive até a placa terminar. A lista fica com outras coisas ligadas. Depois, [`later::seal`].
    pub unsafe fn draw(
        &mut self,
        list: &ID3D12GraphicsCommandList,
        whole: &Whole<'_>,
        strength: f32,
    ) -> Result<()> {
        let [left, top, width, height] = whole.area;
        let views = whole.views.max(1);
        let size = [width / views, height];
        let now = Some(later::used(list));
        self.old.tidy();
        let next = (self.turn + 1) % PAIRS;
        // A placa ainda lê estas vistas.
        if self.pairs[next as usize].is_held() {
            return Ok(());
        }
        // SAFETY: textura viva.
        let kind = ([width, height], unsafe { whole.texture.GetDesc() }.Format);
        if !self.copies.has(&kind) && self.old.is_full() {
            return Ok(());
        }
        let copy = self.copy(whole.texture, [width, height], now)?;
        self.uses.add(now);
        self.pairs[next as usize].add(now);
        self.turn = next;
        let offset = 2 * self.turn * self.step;
        // SAFETY: contrato desta função; os estados são os de verdade, e a placa já largou este par de vistas.
        unsafe {
            let from = D3D12_RESOURCE_STATE_COPY_SOURCE;
            let to = D3D12_RESOURCE_STATE_COPY_DEST;
            let there = vec![turn(whole.texture, WRITE, from), turn(&copy, READ, to)];
            barriers(list, there);
            let area = D3D12_BOX {
                left,
                top,
                front: 0,
                right: left + width,
                bottom: top + height,
                back: 1,
            };
            let (mut target, mut source) = (place(&copy), place(whole.texture));
            list.CopyTextureRegion(&target, 0, 0, 0, &source, Some(&area));
            ManuallyDrop::drop(&mut target.pResource);
            ManuallyDrop::drop(&mut source.pResource);
            let back = vec![turn(whole.texture, from, WRITE), turn(&copy, to, READ)];
            barriers(list, back);

            let format = typed(whole.texture.GetDesc().Format);
            let mut cpu = self.heap.GetCPUDescriptorHandleForHeapStart();
            cpu.ptr += offset as usize;
            let read = D3D12_SHADER_RESOURCE_VIEW_DESC {
                Format: format,
                ViewDimension: D3D12_SRV_DIMENSION_TEXTURE2D,
                Shader4ComponentMapping: D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING,
                Anonymous: D3D12_SHADER_RESOURCE_VIEW_DESC_0 {
                    Texture2D: D3D12_TEX2D_SRV {
                        MipLevels: 1,
                        ..Default::default()
                    },
                },
            };
            (self.device).CreateShaderResourceView(&copy, Some(&read), cpu);
            cpu.ptr += self.step as usize;
            let write = D3D12_UNORDERED_ACCESS_VIEW_DESC {
                Format: format,
                ViewDimension: D3D12_UAV_DIMENSION_TEXTURE2D,
                ..Default::default()
            };
            (self.device).CreateUnorderedAccessView(whole.texture, None, Some(&write), cpu);

            list.SetDescriptorHeaps(&[Some(self.heap.clone())]);
            list.SetComputeRootSignature(&self.signature);
            list.SetPipelineState(&self.pipeline);
            let mut gpu = self.heap.GetGPUDescriptorHandleForHeapStart();
            gpu.ptr += u64::from(offset);
            list.SetComputeRootDescriptorTable(1, gpu);
            for view in 0..views {
                let aside = view * size[0];
                let numbers = Numbers {
                    from: [aside, 0],
                    to: [left + aside, top],
                    size,
                    strength,
                    hdr: whole.hdr.into(),
                };
                let words = size_of::<Numbers>() as u32 / 4;
                list.SetComputeRoot32BitConstants(0, words, (&raw const numbers).cast(), 0);
                list.Dispatch(size[0].div_ceil(8), size[1].div_ceil(8), 1);
            }
            // Quem vier depois lê o que escrevemos, mesmo se o estado continuar o mesmo.
            let mut done = D3D12_RESOURCE_BARRIER {
                Type: D3D12_RESOURCE_BARRIER_TYPE_UAV,
                Anonymous: D3D12_RESOURCE_BARRIER_0 {
                    UAV: ManuallyDrop::new(D3D12_RESOURCE_UAV_BARRIER {
                        pResource: ManuallyDrop::new(Some(whole.texture.clone())),
                    }),
                },
                ..Default::default()
            };
            list.ResourceBarrier(std::slice::from_ref(&done));
            ManuallyDrop::drop(&mut (*done.Anonymous.UAV).pResource);
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use windows::Win32::Foundation::HANDLE;
    use windows::Win32::Graphics::Direct3D::D3D_FEATURE_LEVEL_11_0;
    use windows::Win32::Graphics::Dxgi::{CreateDXGIFactory1, IDXGIAdapter, IDXGIFactory4};

    use super::*;
    use crate::layers::tests::alone;

    const SIZE: [u32; 2] = [64, 16];

    fn buffer(device: &ID3D12Device, kind: D3D12_HEAP_TYPE, size: u32) -> ID3D12Resource {
        let desc = D3D12_RESOURCE_DESC {
            Dimension: D3D12_RESOURCE_DIMENSION_BUFFER,
            Width: size.into(),
            Height: 1,
            DepthOrArraySize: 1,
            MipLevels: 1,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            Layout: D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
            ..Default::default()
        };
        let heap = D3D12_HEAP_PROPERTIES {
            Type: kind,
            ..Default::default()
        };
        let state = match kind {
            D3D12_HEAP_TYPE_UPLOAD => D3D12_RESOURCE_STATE_GENERIC_READ,
            _ => D3D12_RESOURCE_STATE_COPY_DEST,
        };
        let mut out = None;
        // SAFETY: descrição completa e saída válida.
        unsafe {
            let none = D3D12_HEAP_FLAG_NONE;
            (device.CreateCommittedResource(&heap, none, &desc, state, None, &mut out)).unwrap();
        }
        out.unwrap()
    }

    fn lines(buffer: &ID3D12Resource) -> D3D12_TEXTURE_COPY_LOCATION {
        D3D12_TEXTURE_COPY_LOCATION {
            pResource: ManuallyDrop::new(Some(buffer.clone())),
            Type: D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT,
            Anonymous: D3D12_TEXTURE_COPY_LOCATION_0 {
                PlacedFootprint: D3D12_PLACED_SUBRESOURCE_FOOTPRINT {
                    Offset: 0,
                    Footprint: D3D12_SUBRESOURCE_FOOTPRINT {
                        Format: DXGI_FORMAT_R32G32B32A32_FLOAT,
                        Width: SIZE[0],
                        Height: SIZE[1],
                        Depth: 1,
                        RowPitch: SIZE[0] * 16,
                    },
                },
            },
        }
    }

    /// Uma linha do meio, depois da nitidez, no Direct3D por software. `at` dá o brilho de cada coluna.
    fn row(at: impl Fn(u32) -> f32, views: u32, hdr: bool, strength: f32) -> Vec<f32> {
        let _alone = alone();
        // SAFETY: tudo vive até a placa terminar, e as leituras ficam dentro de cada memória.
        unsafe {
            let factory: IDXGIFactory4 = CreateDXGIFactory1().unwrap();
            let adapter: IDXGIAdapter = factory.EnumWarpAdapter().unwrap();
            let mut device: Option<ID3D12Device> = None;
            D3D12CreateDevice(&adapter, D3D_FEATURE_LEVEL_11_0, &mut device).unwrap();
            let device = device.unwrap();
            let bytes = SIZE[0] * SIZE[1] * 16;
            let up = buffer(&device, D3D12_HEAP_TYPE_UPLOAD, bytes);
            let down = buffer(&device, D3D12_HEAP_TYPE_READBACK, bytes);
            let mut map = std::ptr::null_mut();
            up.Map(0, None, Some(&mut map)).unwrap();
            for i in 0..SIZE[0] * SIZE[1] {
                let v = at(i % SIZE[0]);
                map.cast::<[f32; 4]>().add(i as usize).write([v, v, v, 0.5]);
            }
            up.Unmap(0, None);
            let desc = D3D12_RESOURCE_DESC {
                Dimension: D3D12_RESOURCE_DIMENSION_TEXTURE2D,
                Width: SIZE[0].into(),
                Height: SIZE[1],
                DepthOrArraySize: 1,
                MipLevels: 1,
                Format: DXGI_FORMAT_R32G32B32A32_FLOAT,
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
            let mut image: Option<ID3D12Resource> = None;
            let first = D3D12_RESOURCE_STATE_COPY_DEST;
            let none = D3D12_HEAP_FLAG_NONE;
            (device.CreateCommittedResource(&heap, none, &desc, first, None, &mut image)).unwrap();
            let image = image.unwrap();
            let kind = D3D12_COMMAND_LIST_TYPE_DIRECT;
            let allocator: ID3D12CommandAllocator = device.CreateCommandAllocator(kind).unwrap();
            let list: ID3D12GraphicsCommandList =
                device.CreateCommandList(0, kind, &allocator, None).unwrap();
            list.CopyTextureRegion(&place(&image), 0, 0, 0, &lines(&up), None);
            barriers(&list, vec![turn(&image, first, WRITE)]);
            let whole = Whole {
                texture: &image,
                area: [0, 0, SIZE[0], SIZE[1]],
                views,
                hdr,
            };
            let mut crisp = Crisp12::new(&device).unwrap();
            crisp.draw(&list, &whole, strength).unwrap();
            let last = D3D12_RESOURCE_STATE_COPY_SOURCE;
            barriers(&list, vec![turn(&image, WRITE, last)]);
            list.CopyTextureRegion(&lines(&down), 0, 0, 0, &place(&image), None);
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
            let mut map = std::ptr::null_mut();
            down.Map(0, None, Some(&mut map)).unwrap();
            let start = (SIZE[0] * SIZE[1] / 2) as usize;
            let seen = std::slice::from_raw_parts(map.cast::<[f32; 4]>().add(start), 64);
            assert!(seen.iter().all(|p| p[3] == 0.5), "a transparência mudou");
            seen.iter().map(|p| p[0]).collect()
        }
    }

    /// Uma borda borrada, no meio de cada olho.
    fn edge(x: u32) -> f32 {
        [0.2, 0.3, 0.5, 0.6][((x % 32).clamp(14, 17) - 14) as usize]
    }

    #[test]
    fn an_edge_gets_sharper_as_asked() {
        let steep = |r: &[f32]| r[16] - r[15];
        let same = row(edge, 1, false, 0.0);
        assert!((steep(&same) - 0.2).abs() < 1e-4);
        let (some, full) = (row(edge, 1, false, USUAL), row(edge, 1, false, 1.0));
        assert!(steep(&some) > 0.205 && steep(&full) > steep(&some) + 0.01);
        // Longe da borda, nada muda.
        assert!((full[4] - 0.2).abs() < 1e-4 && (full[28] - 0.6).abs() < 1e-4);
    }

    #[test]
    fn in_hdr_the_light_of_the_scene_does_not_matter() {
        let dark = row(|x| edge(x) * 0.01, 1, true, 1.0);
        let bright = row(|x| edge(x) * 100.0, 1, true, 1.0);
        for (d, b) in dark.iter().zip(&bright) {
            assert!((d * 100.0 - b / 100.0).abs() < 1e-3, "{d} {b}");
        }
        assert!(bright[16] - bright[15] > 21.0);
        assert_eq!(row(|_| 0.0, 1, true, 1.0), vec![0.0; 64]);
    }

    #[test]
    fn one_eye_does_not_leak_into_the_other() {
        // Um olho escuro e um claro: a divisa entre eles não é uma borda.
        let half = |x: u32| if x < 32 { 0.2 } else { 0.8 };
        let two = row(half, 2, false, 1.0);
        assert!((0..64).all(|x| (two[x as usize] - half(x)).abs() < 1e-4));
        let one = row(half, 1, false, 1.0);
        assert!(one[31] < 0.19 && one[32] > 0.81);
    }
}
