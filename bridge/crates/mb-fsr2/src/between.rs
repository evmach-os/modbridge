//! O movimento de cada olho, num jogo que desenha um olho e depois o outro. Ver `shaders/entre.hlsl`.
//!
//! O motor conta o movimento desde a última imagem que desenhou, a do outro olho. Com ele, o histórico de um olho procura cada ponto no
//! lugar errado, e a imagem treme e borra. Aqui sai a câmera do outro olho e entra a deste, no quadro anterior.

use std::mem::ManuallyDrop;

use mb_dlss::keep;
use mb_dlss::later::{self, Later, Uses};
use mb_dlss::seats::Seats;
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::core::{Error, Interface, Result};

use crate::Frame;
use crate::own::{barriers, texture};

/// Do mundo para a imagem, com vetores em linha.
pub type Matrix = [[f32; 4]; 4];
type Exact = [[f64; 4]; 4];

const READ: D3D12_RESOURCE_STATES = D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
const WRITE: D3D12_RESOURCE_STATES = D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
const FORMAT: DXGI_FORMAT = DXGI_FORMAT_R16G16_FLOAT;
/// Descritores de uma vez: três para ler e dois para escrever.
const EACH: u32 = 5;
/// Mais vezes do que cabem nos quadros a caminho da placa.
const TURNS: u32 = 32;
/// Texturas trocadas que ainda esperam a placa: 16 tamanhos.
const MOST: usize = 64;

#[repr(C)]
#[derive(Clone, Copy)]
struct Numbers {
    to_engine: Matrix,
    to_before: Matrix,
    to_other: Matrix,
    size: [u32; 2],
    second: u32,
}

/// A câmera de uma imagem.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Cameras {
    pub now: Matrix,
    /// A que o motor usou como anterior ao contar o movimento.
    pub engine_before: Matrix,
}

/// O que é de uma vista do jogo.
struct Textures {
    /// O movimento novo de cada olho, e o que os objetos andaram sozinhos.
    new: [ID3D12Resource; 2],
    rest: [ID3D12Resource; 2],
    uses: Uses,
    /// A última câmera de cada olho.
    last: [Option<Matrix>; 2],
}

pub struct Between {
    device: ID3D12Device,
    signature: ID3D12RootSignature,
    pipeline: ID3D12PipelineState,
    heap: ID3D12DescriptorHeap,
    step: u32,
    turn: u32,
    /// Pelo tamanho.
    textures: Seats<[u32; 2], Textures>,
    uses: Uses,
    /// De cada grupo de descritores.
    turns: Vec<Uses>,
    old: Later<ID3D12DeviceChild>,
}

impl Drop for Between {
    fn drop(&mut self) {
        for old in self.textures.take() {
            self.retire(old);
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

impl Between {
    /// `like`: uma textura do device do jogo.
    pub fn new(like: &ID3D12Resource) -> Result<Self> {
        let code = include_bytes!("../shaders/entre.cso");
        let mut device: Option<ID3D12Device> = None;
        // SAFETY: textura viva; o programa e as descrições vivem até o fim das chamadas.
        unsafe {
            like.GetDevice(&mut device)?;
            let device = device.ok_or_else(Error::empty)?;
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
                NumDescriptors: EACH * TURNS,
                Flags: D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE,
                NodeMask: 0,
            })?;
            let step = device.GetDescriptorHandleIncrementSize(kind);
            Ok(Self {
                device,
                signature,
                pipeline: pipeline?,
                heap,
                step,
                turn: 0,
                textures: Seats::new(),
                uses: Uses::default(),
                turns: vec![Uses::default(); TURNS as usize],
                old: Later::new(MOST),
            })
        }
    }

    fn retire(&mut self, old: Textures) {
        for one in old.new.into_iter().chain(old.rest) {
            self.old.put(one.into(), old.uses.clone());
        }
    }

    fn ready(&mut self, size: [u32; 2]) -> Result<()> {
        for old in self.textures.forgotten() {
            self.retire(old);
        }
        if !self.textures.has(&size) {
            let make = || texture(&self.device, size, FORMAT, READ);
            let new = Textures {
                new: [make()?, make()?],
                rest: [make()?, make()?],
                uses: Uses::default(),
                last: [None; 2],
            };
            if let Some(old) = self.textures.room() {
                self.retire(old);
            }
            self.textures.put(size, new);
        }
        Ok(())
    }

    /// O movimento da imagem do olho `eye` (0 é o que o jogo desenha primeiro), legível até a próxima dele. `None` = não há uma anterior
    /// deste olho: o passado não vale.
    ///
    /// # Safety
    /// Ver [`Frame`]. Depois do último uso do que volta daqui, a lista precisa de [`later::seal`]: na função de [`crate::hand_to`] isso já
    /// é feito.
    pub unsafe fn draw(
        &mut self,
        f: &Frame<'_>,
        eye: usize,
        cameras: &Cameras,
    ) -> Result<Option<ID3D12Resource>> {
        let size = f.constants.render;
        let now = Some(later::used(f.list));
        self.old.tidy();
        if !self.textures.has(&size) && self.old.is_full() {
            return Ok(None);
        }
        self.ready(size)?;
        let Some((t, away)) = self.textures.find(&size) else {
            return Ok(None);
        };
        if away {
            t.last = [None; 2];
        }
        let before = t.last[eye].replace(cameras.now);
        let other = t.last[1 - eye];
        let (Some(before), Some(back)) = (before, inverse(&cameras.now)) else {
            return Ok(None);
        };
        let next = (self.turn + 1) % TURNS;
        // A placa ainda lê estes descritores.
        if self.turns[next as usize].is_held() {
            return Ok(None);
        }
        self.turns[next as usize].add(now);
        t.uses.add(now);
        self.uses.add(now);
        self.turn = next;
        let to = |there: &Matrix| through(&back, there);
        let numbers = Numbers {
            to_engine: to(&cameras.engine_before),
            to_before: to(&before),
            to_other: to(&other.unwrap_or(cameras.now)),
            size,
            second: u32::from(eye == 1 && other.is_some()),
        };
        let offset = self.turn * EACH * self.step;
        let (new, rest, theirs) = (&t.new[eye], &t.rest[eye], &t.rest[1 - eye]);
        // SAFETY: contrato desta função; o que é nosso fica guardado até a placa terminar.
        unsafe {
            let mut cpu = self.heap.GetCPUDescriptorHandleForHeapStart();
            cpu.ptr += offset as usize;
            for texture in [f.motion, f.depth, theirs] {
                let view = D3D12_SHADER_RESOURCE_VIEW_DESC {
                    Format: readable(texture.GetDesc().Format),
                    ViewDimension: D3D12_SRV_DIMENSION_TEXTURE2D,
                    Shader4ComponentMapping: D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING,
                    Anonymous: D3D12_SHADER_RESOURCE_VIEW_DESC_0 {
                        Texture2D: D3D12_TEX2D_SRV {
                            MipLevels: 1,
                            ..Default::default()
                        },
                    },
                };
                (self.device).CreateShaderResourceView(texture, Some(&view), cpu);
                cpu.ptr += self.step as usize;
            }
            for texture in [new, rest] {
                let view = D3D12_UNORDERED_ACCESS_VIEW_DESC {
                    Format: FORMAT,
                    ViewDimension: D3D12_UAV_DIMENSION_TEXTURE2D,
                    ..Default::default()
                };
                (self.device).CreateUnorderedAccessView(texture, None, Some(&view), cpu);
                cpu.ptr += self.step as usize;
            }
            let done = keep::around(f.list, || {
                barriers(f.list, [(new, READ, WRITE), (rest, READ, WRITE)]);
                f.list.SetDescriptorHeaps(&[Some(self.heap.clone())]);
                f.list.SetComputeRootSignature(&self.signature);
                f.list.SetPipelineState(&self.pipeline);
                let words = size_of::<Numbers>() as u32 / 4;
                let from = (&raw const numbers).cast();
                f.list.SetComputeRoot32BitConstants(0, words, from, 0);
                let mut gpu = self.heap.GetGPUDescriptorHandleForHeapStart();
                gpu.ptr += u64::from(offset);
                f.list.SetComputeRootDescriptorTable(1, gpu);
                f.list.Dispatch(size[0].div_ceil(8), size[1].div_ceil(8), 1);
                barriers(f.list, [(new, WRITE, READ), (rest, WRITE, READ)]);
            });
            Ok(done.map(|()| new.clone()))
        }
    }

    /// O passado dos dois olhos deixa de valer.
    pub fn forget(&mut self) {
        self.textures.iter_mut().for_each(|t| t.last = [None; 2]);
    }
}

fn readable(format: DXGI_FORMAT) -> DXGI_FORMAT {
    match format {
        DXGI_FORMAT_R16G16_TYPELESS => DXGI_FORMAT_R16G16_FLOAT,
        DXGI_FORMAT_R32_TYPELESS | DXGI_FORMAT_D32_FLOAT => DXGI_FORMAT_R32_FLOAT,
        DXGI_FORMAT_R32G8X24_TYPELESS | DXGI_FORMAT_D32_FLOAT_S8X24_UINT => {
            DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS
        }
        DXGI_FORMAT_R24G8_TYPELESS | DXGI_FORMAT_D24_UNORM_S8_UINT => {
            DXGI_FORMAT_R24_UNORM_X8_TYPELESS
        }
        other => other,
    }
}

/// As coordenadas do mundo são grandes, e a diferença entre duas câmeras pequena: a conta é feita com o dobro da precisão.
fn through(back: &Exact, there: &Matrix) -> Matrix {
    std::array::from_fn(|i| {
        std::array::from_fn(|j| {
            let sum: f64 = (0..4).map(|k| back[i][k] * f64::from(there[k][j])).sum();
            sum as f32
        })
    })
}

/// Eliminação de Gauss, com troca de linhas.
fn inverse(m: &Matrix) -> Option<Exact> {
    let mut a: Exact = m.map(|row| row.map(f64::from));
    let mut b: Exact = std::array::from_fn(|i| std::array::from_fn(|j| f64::from(i == j)));
    for i in 0..4 {
        let best = (i..4).max_by(|x, y| a[*x][i].abs().total_cmp(&a[*y][i].abs()))?;
        a.swap(i, best);
        b.swap(i, best);
        let scale = a[i][i];
        if scale.abs() < 1e-12 || !scale.is_finite() {
            return None;
        }
        for j in 0..4 {
            a[i][j] /= scale;
            b[i][j] /= scale;
        }
        for k in (0..4).filter(|k| *k != i) {
            let part = a[k][i];
            for j in 0..4 {
                a[k][j] -= part * a[i][j];
                b[k][j] -= part * b[i][j];
            }
        }
    }
    Some(b)
}

#[cfg(test)]
mod tests {
    use windows::Win32::Foundation::HANDLE;
    use windows::Win32::Graphics::Direct3D::D3D_FEATURE_LEVEL_11_0;
    use windows::Win32::Graphics::Dxgi::{CreateDXGIFactory1, IDXGIAdapter, IDXGIFactory4};

    use super::*;
    use crate::own::{Own, place};
    use mb_dlss::seats::SEATS;

    /// Uma câmera em `x`, longe da origem, olhando para -Z.
    fn camera(x: f32) -> Matrix {
        let (near, x) = (0.1, 200.0 + x);
        [
            [1.0, 0.0, 0.0, 0.0],
            [0.0, 1.0, 0.0, 0.0],
            [0.0, 0.0, 0.0, -1.0],
            [-x, 0.0, near, 0.0],
        ]
    }

    #[test]
    fn a_point_goes_to_the_other_camera() {
        let (now, other) = (camera(0.0), camera(0.5));
        let to = through(&inverse(&now).unwrap(), &other);
        // A 2 m, no meio da imagem: na outra câmera fica meio metro para a esquerda, 0,25 da meia imagem.
        let p = [0.0, 0.0, 0.05, 1.0f32];
        let q: [f32; 4] = std::array::from_fn(|j| (0..4).map(|k| p[k] * to[k][j]).sum());
        assert!((q[0] / q[3] + 0.25).abs() < 1e-4, "{q:?}");
        assert!((q[2] / q[3] - 0.05).abs() < 1e-5, "{q:?}");
    }

    #[test]
    fn a_flat_matrix_has_no_way_back() {
        assert!(inverse(&[[0.0; 4]; 4]).is_none());
        assert!(inverse(&[[1.0; 4]; 4]).is_none());
    }

    const SIZE: [u32; 2] = [64, 8];
    /// A profundidade de tudo na cena: 2 m.
    const DEEP: f32 = 0.05;

    /// Quanto um ponto da câmera `from` anda, em partes da imagem, visto da câmera `to`.
    fn step(from: f32, to: f32) -> f32 {
        (from - to) / 2.0 / 2.0
    }

    struct Gpu {
        device: ID3D12Device,
        queue: ID3D12CommandQueue,
        allocator: ID3D12CommandAllocator,
        list: ID3D12GraphicsCommandList,
        fence: ID3D12Fence,
        sent: u64,
    }

    impl Gpu {
        /// A placa simulada pelo Windows.
        fn new() -> Self {
            // SAFETY: descrições vivas durante as chamadas.
            unsafe {
                let factory: IDXGIFactory4 = CreateDXGIFactory1().unwrap();
                let adapter: IDXGIAdapter = factory.EnumWarpAdapter().unwrap();
                let mut device: Option<ID3D12Device> = None;
                D3D12CreateDevice(&adapter, D3D_FEATURE_LEVEL_11_0, &mut device).unwrap();
                let device = device.unwrap();
                let kind = D3D12_COMMAND_LIST_TYPE_DIRECT;
                let allocator: ID3D12CommandAllocator =
                    device.CreateCommandAllocator(kind).unwrap();
                let list: ID3D12GraphicsCommandList =
                    device.CreateCommandList(0, kind, &allocator, None).unwrap();
                // Só uma lista começada depois disto é anotada.
                keep::watch(&list).unwrap();
                list.Close().unwrap();
                list.Reset(&allocator, None).unwrap();
                let queue = D3D12_COMMAND_QUEUE_DESC {
                    Type: kind,
                    ..Default::default()
                };
                Self {
                    queue: device.CreateCommandQueue(&queue).unwrap(),
                    fence: device.CreateFence(0, D3D12_FENCE_FLAG_NONE).unwrap(),
                    device,
                    allocator,
                    list,
                    sent: 0,
                }
            }
        }

        fn buffer(&self, kind: D3D12_HEAP_TYPE) -> ID3D12Resource {
            let desc = D3D12_RESOURCE_DESC {
                Dimension: D3D12_RESOURCE_DIMENSION_BUFFER,
                Width: u64::from(256 * SIZE[1]),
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
            let (none, mut out) = (D3D12_HEAP_FLAG_NONE, None);
            // SAFETY: descrições vivas durante a chamada.
            unsafe {
                self.device
                    .CreateCommittedResource(&heap, none, &desc, state, None, &mut out)
            }
            .unwrap();
            out.unwrap()
        }

        fn lines(buffer: &ID3D12Resource, format: DXGI_FORMAT) -> D3D12_TEXTURE_COPY_LOCATION {
            let mut at = place(buffer);
            at.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
            at.Anonymous.PlacedFootprint = D3D12_PLACED_SUBRESOURCE_FOOTPRINT {
                Offset: 0,
                Footprint: D3D12_SUBRESOURCE_FOOTPRINT {
                    Format: format,
                    Width: SIZE[0],
                    Height: SIZE[1],
                    Depth: 1,
                    RowPitch: 256,
                },
            };
            at
        }

        /// Todas as linhas iguais, com 4 bytes por ponto.
        fn filled(&mut self, format: DXGI_FORMAT, at: impl Fn(u32) -> u32) -> ID3D12Resource {
            let to = D3D12_RESOURCE_STATE_COPY_DEST;
            let texture = texture(&self.device, SIZE, format, to).unwrap();
            let up = self.buffer(D3D12_HEAP_TYPE_UPLOAD);
            // SAFETY: a memória cabe em `SIZE`; tudo vive até a placa terminar.
            unsafe {
                let mut map = std::ptr::null_mut();
                up.Map(0, None, Some(&mut map)).unwrap();
                for (x, y) in (0..SIZE[1]).flat_map(|y| (0..SIZE[0]).map(move |x| (x, y))) {
                    (map.cast::<u32>()).add((y * 64 + x) as usize).write(at(x));
                }
                up.Unmap(0, None);
                let from = Self::lines(&up, format);
                (self.list).CopyTextureRegion(&place(&texture), 0, 0, 0, &from, None);
                barriers(&self.list, [(&texture, to, READ)]);
            }
            self.run();
            texture
        }

        fn run(&mut self) {
            self.sent += 1;
            // SAFETY: objetos deste device; a espera é sem prazo.
            unsafe {
                self.list.Close().unwrap();
                self.queue
                    .ExecuteCommandLists(&[Some(self.list.cast().unwrap())]);
                self.queue.Signal(&self.fence, self.sent).unwrap();
                (self.fence)
                    .SetEventOnCompletion(self.sent, HANDLE::default())
                    .unwrap();
                self.allocator.Reset().unwrap();
                self.list.Reset(&self.allocator, None).unwrap();
            }
        }

        /// O movimento para o lado na primeira linha, em partes da imagem.
        fn read(&mut self, texture: &ID3D12Resource) -> Vec<f32> {
            let down = self.buffer(D3D12_HEAP_TYPE_READBACK);
            let from = D3D12_RESOURCE_STATE_COPY_SOURCE;
            // SAFETY: como em `filled`.
            unsafe {
                barriers(&self.list, [(texture, READ, from)]);
                let to = Self::lines(&down, FORMAT);
                (self.list).CopyTextureRegion(&to, 0, 0, 0, &place(texture), None);
                barriers(&self.list, [(texture, from, READ)]);
                self.run();
                let mut map = std::ptr::null_mut();
                down.Map(0, None, Some(&mut map)).unwrap();
                let row = std::slice::from_raw_parts(map.cast::<[u16; 2]>(), SIZE[0] as usize);
                row.iter().map(|p| from_half(p[0])).collect()
            }
        }
    }

    /// Só os números normais, que bastam aqui.
    fn from_half(h: u16) -> f32 {
        let (sign, e, m) = (h >> 15, (h >> 10) & 31, f32::from(h & 1023));
        let size = match e {
            0 => m / 1024.0 * 2f32.powi(-14),
            e => (1.0 + m / 1024.0) * 2f32.powi(i32::from(e) - 15),
        };
        if sign == 1 { -size } else { size }
    }

    fn to_half(v: f32) -> u32 {
        if v.abs() < 2f32.powi(-14) {
            return 0;
        }
        let e = v.abs().log2().floor() as i32;
        let m = ((v.abs() / 2f32.powi(e) - 1.0) * 1024.0).round() as u32;
        (u32::from(v < 0.0) << 15) | ((((e + 15) as u32) << 10) + m)
    }

    #[test]
    fn each_eye_gets_the_motion_since_its_own_last_image() {
        let mut gpu = Gpu::new();
        let depth = gpu.filled(DXGI_FORMAT_R32_FLOAT, |_| DEEP.to_bits());
        let mut between = Between::new(&depth).unwrap();
        // Dois quadros, andando 10 cm; uma caixa que, sozinha, andou 3 pontos.
        let (eyes, walked, alone) = (0.064, 0.1, 3.0 / 64.0);
        let boxed = |x: u32| (20..30).contains(&x);
        let mut seen = Vec::new();
        let images = [
            (0.0, -1.0),
            (eyes, 0.0),
            (walked, eyes),
            (walked + eyes, walked),
        ];
        for (i, (at, engine)) in images.into_iter().enumerate() {
            let extra = |x| if i == 2 && boxed(x) { alone } else { 0.0 };
            let motion = gpu.filled(FORMAT, |x| to_half(step(at, engine) + extra(x)));
            let list = gpu.list.clone();
            let frame = Frame {
                list: &list,
                color: &depth,
                depth: &depth,
                motion: &motion,
                output: &depth,
                constants: crate::Constants {
                    render: SIZE,
                    display: SIZE,
                    frame: i as u32,
                    jitter: [0.0; 2],
                },
                scene: None,
            };
            let cameras = Cameras {
                now: camera(at),
                engine_before: camera(engine),
            };
            // SAFETY: tudo vivo, e as texturas legíveis.
            let new = unsafe { between.draw(&frame, i % 2, &cameras) }.unwrap();
            gpu.run();
            seen.push(new.map(|t| gpu.read(&t)));
        }
        assert!(seen[0].is_none() && seen[1].is_none(), "ainda sem passado");
        let still = step(walked, 0.0);
        let (left, right) = (seen[2].as_ref().unwrap(), seen[3].as_ref().unwrap());
        // No direito, a caixa aparece deslocada pela distância entre os olhos: um ponto.
        for (row, from) in [(left, 20), (right, 19)] {
            for (x, v) in row.iter().enumerate() {
                let moving = (from..from + 10).contains(&x);
                let want = still + if moving { alone } else { 0.0 };
                assert!((v - want).abs() < 0.002, "{x}: {v} em vez de {want}");
            }
        }
    }

    /// A cena e um modelo de menu no mesmo quadro: nada é trocado, e cada uma mantém a sua imagem anterior.
    #[test]
    fn two_views_in_turns_keep_what_is_theirs() {
        let mut gpu = Gpu::new();
        let depth = gpu.filled(DXGI_FORMAT_R32_FLOAT, |_| DEEP.to_bits());
        let motion = gpu.filled(FORMAT, |_| 0);
        let output = texture(&gpu.device, SIZE, FORMAT, WRITE).unwrap();
        let mut between = Between::new(&depth).unwrap();
        let mut own = Own::default();
        let mut seen = [const { Vec::new() }; 2];
        for frame in 0..40 {
            let view = frame as usize % 2;
            let size = [[64, 8], [16, 8]][view];
            let list = &gpu.list.clone();
            let f = Frame {
                list,
                color: &depth,
                depth: &depth,
                motion: &motion,
                output: &output,
                constants: crate::Constants {
                    render: size,
                    display: size,
                    frame,
                    jitter: [0.0; 2],
                },
                scene: None,
            };
            let cameras = Cameras {
                now: camera(0.0),
                engine_before: camera(0.0),
            };
            // SAFETY: tudo vive até a placa terminar, e `gpu.run` espera por ela.
            unsafe {
                let made = between.draw(&f, 0, &cameras).unwrap();
                assert_eq!(made.is_some(), frame >= 2, "{frame}");
                let ours = own.texture(list, &depth, size, FORMAT.0 as u16).unwrap();
                own.give(list, &ours, &output, size);
                later::seal(list);
                seen[view].push(ours);
            }
            gpu.run();
            assert_eq!((between.old.len(), own.waiting()), (0, 0));
        }
        for one in &seen {
            assert!(one.iter().all(|t| *t == one[0]), "a mesma do começo ao fim");
        }
    }

    #[test]
    fn with_a_late_queue_what_was_replaced_waits_for_the_gpu() {
        const LISTS: usize = 6;
        let mut gpu = Gpu::new();
        let depth = gpu.filled(DXGI_FORMAT_R32_FLOAT, |_| DEEP.to_bits());
        let motion = gpu.filled(FORMAT, |_| 0);
        let output = texture(&gpu.device, SIZE, FORMAT, WRITE).unwrap();
        let mut between = Between::new(&depth).unwrap();
        let mut own = Own::default();
        let kind = D3D12_COMMAND_LIST_TYPE_DIRECT;
        // SAFETY: device vivo.
        let lists: Vec<_> = (0..LISTS)
            .map(|_| unsafe {
                let allocator: ID3D12CommandAllocator =
                    gpu.device.CreateCommandAllocator(kind).unwrap();
                let list: ID3D12GraphicsCommandList =
                    (gpu.device.CreateCommandList(0, kind, &allocator, None)).unwrap();
                list.Close().unwrap();
                (allocator, list)
            })
            .collect();
        // SAFETY: device vivo.
        let gate: ID3D12Fence =
            unsafe { gpu.device.CreateFence(0, D3D12_FENCE_FLAG_NONE) }.unwrap();
        let mut waiting = Vec::new();
        for frame in 0..4 * LISTS as u32 {
            let (allocator, list) = &lists[frame as usize % LISTS];
            // Na primeira volta a fila está parada, e o tamanho muda sempre.
            let first = frame < LISTS as u32;
            let size = [if first { 16 + 8 * frame } else { 64 }, 8];
            // SAFETY: a placa terminou com a lista; tudo vive até ela terminar de novo.
            unsafe {
                allocator.Reset().unwrap();
                list.Reset(allocator, None).unwrap();
                let f = Frame {
                    list,
                    color: &depth,
                    depth: &depth,
                    motion: &motion,
                    output: &output,
                    constants: crate::Constants {
                        render: size,
                        display: size,
                        frame,
                        jitter: [0.0; 2],
                    },
                    scene: None,
                };
                let cameras = Cameras {
                    now: camera(0.0),
                    engine_before: camera(0.0),
                };
                // Duas vezes: na segunda há uma imagem anterior deste olho.
                between.draw(&f, 0, &cameras).unwrap();
                assert!(between.draw(&f, 0, &cameras).unwrap().is_some());
                let ours = own.texture(list, &depth, size, FORMAT.0 as u16).unwrap();
                own.give(list, &ours, &output, size);
                later::seal(list);
                list.Close().unwrap();
                gpu.queue.Wait(&gate, 1).unwrap();
                (gpu.queue).ExecuteCommandLists(&[Some(list.cast().unwrap())]);
                gpu.sent += 1;
                gpu.queue.Signal(&gpu.fence, gpu.sent).unwrap();
                waiting.push((between.old.len(), own.waiting()));
                if frame + 1 >= LISTS as u32 {
                    gate.Signal(1).unwrap();
                    (gpu.fence)
                        .SetEventOnCompletion(gpu.sent, HANDLE::default())
                        .unwrap();
                }
            }
        }
        // Quatro texturas do movimento e uma da imagem por tamanho: com a fila parada, nenhuma sai.
        // As últimas ainda têm a vaga delas.
        let out = |i: usize| (i + 1).saturating_sub(SEATS);
        let stuck: Vec<_> = (0..LISTS).map(|i| (4 * out(i), out(i))).collect();
        assert_eq!(waiting[..LISTS], stuck);
        assert_eq!(waiting.last(), Some(&(0, 0)));
    }
}
