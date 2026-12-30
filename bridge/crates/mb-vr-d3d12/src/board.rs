//! Põe os avisos e quem joga junto ([`notice`]) por cima de uma imagem em DirectX 12, logo antes de ela ir para a tela: copia o pedaço que
//! cada folha ocupa, mistura e devolve. Numa lista de comandos nossa, e por isso nada do que o jogo deixou ligado muda.

use std::mem::ManuallyDrop;

use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::core::{Interface, Result};

use crate::capture::Image;
use crate::gpu;
use crate::notice::{self, Mix, Now, Order, Sheet, Shown};

/// Mais do que os quadros que um jogo deixa a caminho da tela.
const FRAMES: usize = 6;
const WAIT_MS: u32 = 1000;
/// Em HDR o valor cheio é um clarão: o branco das letras fica com o brilho de um branco comum (200 nits).
const HDR_WHITE: f32 = 0.58;
static PROGRAM: &[u8] = include_bytes!("../shaders/aviso_cs12.cso");

struct Frame {
    allocator: ID3D12CommandAllocator,
    list: ID3D12GraphicsCommandList,
    done: u64,
    /// O que este quadro lê, vivo até a placa terminar.
    held: Vec<ID3D12Pageable>,
}

/// O que serve a todas as folhas. A primeira vez do programa leva dezenas de milissegundos, enquanto o driver o prepara.
struct Tools {
    frames: Vec<Frame>,
    fence: ID3D12Fence,
    root: ID3D12RootSignature,
    pipeline: ID3D12PipelineState,
}

/// Uma folha na placa.
struct Loaded {
    /// Os pontos dela, que a placa lê direto.
    points: ID3D12Resource,
    /// O pedaço da imagem que ela ocupa. Entre um quadro e outro, em `COPY_DEST`.
    piece: ID3D12Resource,
    /// Onde `piece` está na lista de descritores.
    view: D3D12_GPU_DESCRIPTOR_HANDLE,
    at: [u32; 2],
    mix: Mix,
}

/// As folhas do que está escrito, prontas para uma imagem.
struct Page {
    loaded: Vec<Loaded>,
    views: ID3D12DescriptorHeap,
    /// A imagem para que servem, e se ela é HDR.
    onto: (Image, bool),
}

/// Tudo o que demora é feito na nossa thread; até ficar pronto, nada é desenhado.
pub(crate) struct Board {
    device: ID3D12Device,
    /// Só a partir do primeiro aviso.
    tools: Option<Tools>,
    tools_order: Order<(), Tools>,
    page: Option<Page>,
    page_order: Order<(Shown, (Image, bool)), Page>,
    /// A força e as vidas de quem está em `page`.
    now: Now,
    sent: u64,
    /// Um formato que não sabemos escrever, já contado.
    refused: Option<DXGI_FORMAT>,
    broken: bool,
}

impl Board {
    pub fn new(device: &ID3D12Device) -> Self {
        Self {
            device: device.clone(),
            tools: None,
            tools_order: Order::default(),
            page: None,
            page_order: Order::default(),
            now: Now::default(),
            sent: 0,
            refused: None,
            broken: false,
        }
    }

    pub fn serves(&self, device: &ID3D12Device) -> bool {
        self.device.as_raw() == device.as_raw()
    }

    /// `buffer`: a imagem que vai para a tela, em `PRESENT`, na fila que a mostra. Nunca espera, nem pela placa. Uma falha
    /// fica em [`notice::trouble`], e a imagem segue sem os avisos.
    pub fn draw(
        &mut self,
        queue: &ID3D12CommandQueue,
        buffer: &ID3D12Resource,
        image: Image,
        hdr: bool,
    ) {
        let Some((shown, now)) = notice::showing([image.width, image.height]) else {
            self.page = None;
            self.page_order = Order::default();
            return;
        };
        if let Err(why) = self.put(queue, buffer, (image, hdr), shown, &now) {
            notice::cannot(why);
        }
    }

    /// Se desenhou.
    fn put(
        &mut self,
        queue: &ID3D12CommandQueue,
        buffer: &ID3D12Resource,
        onto: (Image, bool),
        shown: Shown,
        now: &Now,
    ) -> std::result::Result<bool, String> {
        let format = onto.0.format;
        if self.broken || self.refused == Some(format) {
            return Ok(false);
        }
        if notice::blend(format).is_none() {
            self.refused = Some(format);
            return Err(format!(
                "não sei escrever numa imagem de formato {}",
                format.0
            ));
        }
        let device = &self.device;
        let tools = || {
            let device = device.clone();
            move || Tools::new(&device)
        };
        if let Some(made) = self.tools_order.turn(&(), tools) {
            self.tools = Some(made?);
        }
        let key = (shown, onto);
        let page = || {
            let ((shown, onto), device) = (key.clone(), device.clone());
            move || Page::new(&device, &shown, onto)
        };
        if let Some(made) = self.page_order.turn(&key, page) {
            self.page = None;
            self.page = Some(made?);
        }
        // Enquanto a folha nova é feita, a velha fica, com as vidas de quem está nela.
        if self.page_order.has(&key) {
            self.now = *now;
        }
        self.paint(queue, buffer, onto).map_err(|e| {
            self.broken = true;
            e.message()
        })
    }

    fn paint(
        &mut self,
        queue: &ID3D12CommandQueue,
        buffer: &ID3D12Resource,
        onto: (Image, bool),
    ) -> Result<bool> {
        let page = self.page.as_ref().filter(|p| p.onto == onto);
        let (Some(tools), Some(page)) = (&mut self.tools, page) else {
            return Ok(false);
        };
        let frame = &mut tools.frames[self.sent as usize % FRAMES];
        // SAFETY: objetos deste device; a lista só é reusada depois que a placa terminou com ela.
        unsafe {
            if page.loaded.is_empty() || tools.fence.GetCompletedValue() < frame.done {
                return Ok(false);
            }
            frame.allocator.Reset()?;
            let list = &frame.list;
            list.Reset(&frame.allocator, None)?;
            let (rest, from, to, write) = (
                D3D12_RESOURCE_STATE_PRESENT,
                D3D12_RESOURCE_STATE_COPY_SOURCE,
                D3D12_RESOURCE_STATE_COPY_DEST,
                D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
            );
            let whole = gpu::first_subresource(buffer);
            gpu::transition(list, buffer, rest, from);
            for l in &page.loaded {
                let ([x, y], [width, height]) = (l.at, l.mix.size);
                let part = D3D12_BOX {
                    left: x,
                    top: y,
                    front: 0,
                    right: x + width,
                    bottom: y + height,
                    back: 1,
                };
                let piece = gpu::first_subresource(&l.piece);
                list.CopyTextureRegion(&piece, 0, 0, 0, &whole, Some(&part));
                gpu::transition(list, &l.piece, to, write);
            }
            gpu::transition(list, buffer, from, to);
            list.SetDescriptorHeaps(&[Some(page.views.clone())]);
            list.SetComputeRootSignature(&tools.root);
            list.SetPipelineState(&tools.pipeline);
            for l in &page.loaded {
                let mix = l.mix.with(&self.now);
                let count = size_of::<Mix>() as u32 / 4;
                list.SetComputeRoot32BitConstants(0, count, (&raw const mix).cast(), 0);
                list.SetComputeRootShaderResourceView(1, l.points.GetGPUVirtualAddress());
                list.SetComputeRootDescriptorTable(2, l.view);
                let [x, y] = mix.groups();
                list.Dispatch(x, y, 1);
            }
            for l in &page.loaded {
                gpu::transition(list, &l.piece, write, from);
                let piece = gpu::first_subresource(&l.piece);
                list.CopyTextureRegion(&whole, l.at[0], l.at[1], 0, &piece, None);
                gpu::transition(list, &l.piece, from, to);
            }
            gpu::transition(list, buffer, to, rest);
            list.Close()?;
            queue.ExecuteCommandLists(&[Some(list.cast()?)]);
            self.sent += 1;
            frame.done = self.sent;
            frame.held.clear();
            let used = page.loaded.iter().flat_map(|l| [&l.points, &l.piece]);
            for r in used {
                frame.held.push(r.cast()?);
            }
            frame.held.push(page.views.cast()?);
            queue.Signal(&tools.fence, self.sent)?;
        }
        Ok(true)
    }
}

impl Page {
    fn new(device: &ID3D12Device, shown: &Shown, onto: (Image, bool)) -> Result<Self> {
        let (image, hdr) = onto;
        let sheets = notice::sheets(shown, [image.width, image.height])?;
        let (order, format) = notice::blend(image.format).unwrap_or_default();
        // SAFETY: device vivo; estrutura completa.
        let views: ID3D12DescriptorHeap = unsafe {
            device.CreateDescriptorHeap(&D3D12_DESCRIPTOR_HEAP_DESC {
                Type: D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV,
                NumDescriptors: sheets.len().max(1) as u32,
                Flags: D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE,
                NodeMask: 0,
            })
        }?;
        let white = if hdr { HDR_WHITE } else { 0.0 };
        let loaded = (sheets.iter().enumerate())
            .map(|(i, s)| Loaded::new(device, s, format, s.mix(order, white), &views, i))
            .collect::<Result<_>>()?;
        Ok(Self {
            loaded,
            views,
            onto,
        })
    }
}

impl Loaded {
    fn new(
        device: &ID3D12Device,
        sheet: &Sheet,
        format: DXGI_FORMAT,
        mix: Mix,
        views: &ID3D12DescriptorHeap,
        i: usize,
    ) -> Result<Self> {
        let bytes = size_of_val(sheet.points.as_slice());
        let desc = D3D12_RESOURCE_DESC {
            Dimension: D3D12_RESOURCE_DIMENSION_BUFFER,
            Width: bytes as u64,
            Height: 1,
            DepthOrArraySize: 1,
            MipLevels: 1,
            SampleDesc: gpu::ONE_SAMPLE,
            Layout: D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
            ..Default::default()
        };
        let state = D3D12_RESOURCE_STATE_GENERIC_READ;
        let points = gpu::resource(device, D3D12_HEAP_TYPE_UPLOAD, &desc, state)?;
        let desc = D3D12_RESOURCE_DESC {
            Dimension: D3D12_RESOURCE_DIMENSION_TEXTURE2D,
            Width: u64::from(sheet.size[0]),
            Height: sheet.size[1],
            Format: format,
            Layout: D3D12_TEXTURE_LAYOUT_UNKNOWN,
            Flags: D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS,
            ..desc
        };
        let state = D3D12_RESOURCE_STATE_COPY_DEST;
        let piece = gpu::resource(device, D3D12_HEAP_TYPE_DEFAULT, &desc, state)?;
        // SAFETY: a memória tem `bytes` bytes, e a lista de descritores, mais do que `i` lugares.
        unsafe {
            let mut to = std::ptr::null_mut();
            points.Map(0, Some(&D3D12_RANGE::default()), Some(&mut to))?;
            std::ptr::copy_nonoverlapping(sheet.points.as_ptr().cast(), to.cast::<u8>(), bytes);
            points.Unmap(0, None);
            let kind = D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV;
            let skip = device.GetDescriptorHandleIncrementSize(kind) as usize * i;
            let mut place = views.GetCPUDescriptorHandleForHeapStart();
            place.ptr += skip;
            let mut view = views.GetGPUDescriptorHandleForHeapStart();
            view.ptr += skip as u64;
            let how = D3D12_UNORDERED_ACCESS_VIEW_DESC {
                Format: DXGI_FORMAT_R32_UINT,
                ViewDimension: D3D12_UAV_DIMENSION_TEXTURE2D,
                ..Default::default()
            };
            device.CreateUnorderedAccessView(&piece, None, Some(&how), place);
            Ok(Self {
                points,
                piece,
                view,
                at: sheet.at,
                mix,
            })
        }
    }
}

impl Tools {
    fn new(device: &ID3D12Device) -> Result<Self> {
        let frame = |_| {
            gpu::command_list(device).map(|(allocator, list)| Frame {
                allocator,
                list,
                done: 0,
                held: Vec::new(),
            })
        };
        // SAFETY: device vivo; o programa é o do crate e contém a assinatura.
        unsafe {
            let root: ID3D12RootSignature = device.CreateRootSignature(0, PROGRAM)?;
            let mut desc = D3D12_COMPUTE_PIPELINE_STATE_DESC {
                pRootSignature: ManuallyDrop::new(Some(root.clone())),
                CS: D3D12_SHADER_BYTECODE {
                    pShaderBytecode: PROGRAM.as_ptr().cast(),
                    BytecodeLength: PROGRAM.len(),
                },
                ..Default::default()
            };
            let pipeline = device.CreateComputePipelineState(&desc);
            ManuallyDrop::drop(&mut desc.pRootSignature);
            Ok(Self {
                frames: (0..FRAMES).map(frame).collect::<Result<_>>()?,
                fence: device.CreateFence(0, D3D12_FENCE_FLAG_NONE)?,
                root,
                pipeline: pipeline?,
            })
        }
    }
}

impl Drop for Board {
    fn drop(&mut self) {
        let Some(t) = &self.tools else { return };
        if gpu::wait(&t.fence, self.sent, WAIT_MS) {
            return;
        }
        gpu::leak(&t.fence);
        gpu::leak(&t.root);
        gpu::leak(&t.pipeline);
        for f in &t.frames {
            gpu::leak(&f.allocator);
            gpu::leak(&f.list);
            f.held.iter().for_each(gpu::leak);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::gpu_de_teste::{Gpu, transicao};
    use crate::notice::{Mate, expected, picture};

    const TARGET: D3D12_RESOURCE_STATES = D3D12_RESOURCE_STATE_RENDER_TARGET;

    fn shown(text: &str, lives: &[f32], force: f32) -> (Shown, Now) {
        let names = ["Ana", "Bia", "Caio Henrique", "Duda"];
        let one = |(name, life): (&&str, &f32)| {
            let mate = Mate {
                name: name.to_string(),
                life: *life,
            };
            // Negativa: como no jogo, só quem está bem fica apagado.
            let well = if *life < 1.0 { 1.0 } else { 0.45 };
            (mate, if force < 0.0 { well } else { force })
        };
        let all: Vec<_> = names.iter().zip(lives).map(one).collect();
        picture(text, &all)
    }

    /// Uma imagem com estes pontos, em `PRESENT`.
    fn image(gpu: &mut Gpu, size: [u32; 2], format: DXGI_FORMAT, points: &[u32]) -> ID3D12Resource {
        let flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        let to = D3D12_RESOURCE_STATE_COPY_DEST;
        let made = gpu
            .textura((size[0], size[1]), format, flags, to, None)
            .unwrap();
        let row = (size[0] * 4).next_multiple_of(256);
        let desc = D3D12_RESOURCE_DESC {
            Dimension: D3D12_RESOURCE_DIMENSION_BUFFER,
            Width: u64::from(row * size[1]),
            Height: 1,
            DepthOrArraySize: 1,
            MipLevels: 1,
            SampleDesc: gpu::ONE_SAMPLE,
            Layout: D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
            ..Default::default()
        };
        let state = D3D12_RESOURCE_STATE_GENERIC_READ;
        let from = gpu::resource(&gpu.device, D3D12_HEAP_TYPE_UPLOAD, &desc, state).unwrap();
        // SAFETY: tudo vivo até `esperar`; a memória tem todas as linhas.
        unsafe {
            let mut at = std::ptr::null_mut();
            from.Map(0, None, Some(&mut at)).unwrap();
            for (y, line) in points.chunks_exact(size[0] as usize).enumerate() {
                let at = at.cast::<u8>().add(y * row as usize).cast::<u32>();
                std::ptr::copy_nonoverlapping(line.as_ptr(), at, line.len());
            }
            from.Unmap(0, None);
            let mut place = gpu::first_subresource(&from);
            place.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
            place.Anonymous.PlacedFootprint = D3D12_PLACED_SUBRESOURCE_FOOTPRINT {
                Offset: 0,
                Footprint: D3D12_SUBRESOURCE_FOOTPRINT {
                    Format: format,
                    Width: size[0],
                    Height: size[1],
                    Depth: 1,
                    RowPitch: row,
                },
            };
            gpu.enviar(|l| {
                l.CopyTextureRegion(&gpu::first_subresource(&made), 0, 0, 0, &place, None);
                transicao(l, &made, to, D3D12_RESOURCE_STATE_PRESENT);
            })
            .unwrap();
        }
        gpu.esperar().unwrap();
        made
    }

    fn read(gpu: &mut Gpu, image: &ID3D12Resource) -> Vec<u32> {
        gpu.enviar(|l| transicao(l, image, D3D12_RESOURCE_STATE_PRESENT, TARGET))
            .unwrap();
        let bytes = gpu.ler(image, false).unwrap();
        gpu.enviar(|l| transicao(l, image, TARGET, D3D12_RESOURCE_STATE_PRESENT))
            .unwrap();
        gpu.esperar().unwrap();
        let points = bytes.as_chunks::<4>().0.iter();
        points.map(|p| u32::from_le_bytes(*p)).collect()
    }

    fn shape(size: [u32; 2], format: DXGI_FORMAT) -> Image {
        Image {
            width: size[0],
            height: size[1],
            format,
        }
    }

    #[test]
    fn every_format_gets_the_right_color_and_the_rest_stays() {
        let _vez = crate::um_por_vez();
        let mut gpu = Gpu::nova(None, std::env::var_os("MB_VR_DEPURAR").is_some()).unwrap();
        let size = [1280, 720];
        let eight = |shift| (shift, 255u32);
        let kinds = [
            (DXGI_FORMAT_R8G8B8A8_UNORM, [0, 8, 16].map(eight), false),
            (
                DXGI_FORMAT_R8G8B8A8_UNORM_SRGB,
                [0, 8, 16].map(eight),
                false,
            ),
            (DXGI_FORMAT_R8G8B8A8_TYPELESS, [0, 8, 16].map(eight), false),
            (DXGI_FORMAT_B8G8R8A8_UNORM, [16, 8, 0].map(eight), false),
            (
                DXGI_FORMAT_B8G8R8A8_UNORM_SRGB,
                [16, 8, 0].map(eight),
                false,
            ),
            (
                DXGI_FORMAT_R10G10B10A2_UNORM,
                [0, 10, 20].map(|s| (s, 1023)),
                false,
            ),
            (
                DXGI_FORMAT_R10G10B10A2_UNORM,
                [0, 10, 20].map(|s| (s, 1023)),
                true,
            ),
        ];
        let of = |strength| shown("Bia abriu uma porta.", &[1.0, 0.3, 0.0], strength);
        let sheets = notice::sheets(&of(1.0).0, size).unwrap();
        // Um cinza-azulado com pouco no canal de transparência, que tem de continuar.
        // E um quase branco, em que o nome apagado ganha contorno.
        let colors = [[0.2f32, 0.45, 0.8], [0.85, 0.9, 0.95]];
        for (color, (format, place, hdr)) in colors.iter().flat_map(|c| kinds.map(|k| (*c, k))) {
            let pack = |c: [f32; 3]| {
                let one = |(v, (shift, most)): (f32, (u32, u32))| {
                    ((v * most as f32).round() as u32) << shift
                };
                c.into_iter().zip(place).map(one).sum::<u32>()
            };
            let alpha = 1 << 30;
            let start = pack(color) | alpha;
            let plain = vec![start; (size[0] * size[1]) as usize];
            let onto = image(&mut gpu, size, format, &plain);
            let mut board = Board::new(&gpu.device);
            for strength in [0.0, 0.45, 1.0] {
                let onto = if strength == 0.0 {
                    onto.clone()
                } else {
                    image(&mut gpu, size, format, &plain)
                };
                let (shown, now) = of(strength);
                let queue = gpu.queue.clone();
                let what = (shape(size, format), hdr);
                while !board.put(&queue, &onto, what, shown.clone(), &now).unwrap() {
                    std::thread::sleep(std::time::Duration::from_millis(1));
                }
                let after = read(&mut gpu, &onto);
                let mut covered = vec![false; plain.len()];
                for s in &sheets {
                    for i in 0..s.points.len() {
                        let [x, y] = [i as u32 % s.size[0], i as u32 / s.size[0]];
                        let at = ((y + s.at[1]) * size[0] + x + s.at[0]) as usize;
                        let was =
                            place.map(|(shift, most)| (start >> shift & most) as f32 / most as f32);
                        let white = if hdr { HDR_WHITE } else { 0.0 };
                        let Some(want) = expected(s, i, &now, white, was) else {
                            continue;
                        };
                        covered[at] = true;
                        assert_eq!(after[at] >> 30, 1, "o canal de transparência mudou");
                        for ((shift, most), want) in place.into_iter().zip(want) {
                            let got = (after[at] >> shift & most) as f32;
                            let want = want * most as f32;
                            // Em 10 bits as contas do HDR se afastam um pouco mais entre a placa e o processador.
                            let close = if hdr { 3.0 } else { 1.0 };
                            assert!(
                                (got - want).abs() <= close,
                                "{format:?} {hdr} {strength}: {got} {want}"
                            );
                        }
                    }
                }
                let kept = after.iter().zip(&covered).filter(|(_, c)| !**c);
                assert!(kept.clone().all(|(p, _)| *p == start), "{format:?}");
                assert!(kept.count() < plain.len());
            }
            drop(board);
        }
        assert_eq!(gpu.avisos(), Vec::<String>::new());
    }

    #[test]
    fn a_strange_format_is_told_and_leaves_the_image_alone() {
        let _vez = crate::um_por_vez();
        let mut gpu = Gpu::nova(None, std::env::var_os("MB_VR_DEPURAR").is_some()).unwrap();
        let (size, format) = ([64, 64], DXGI_FORMAT_R32_UINT);
        let made = image(&mut gpu, size, format, &[7; 64 * 64]);
        let mut board = Board::new(&gpu.device);
        let (shown, now) = shown("", &[1.0], 1.0);
        let queue = gpu.queue.clone();
        let mut put = |format| {
            let onto = (shape(size, format), false);
            board.put(&queue, &made, onto, shown.clone(), &now)
        };
        assert!(put(format).unwrap_err().contains("formato"));
        // Só uma vez; e um formato conhecido, depois, volta a valer.
        assert_eq!(put(format), Ok(false));
        assert_eq!(put(DXGI_FORMAT_R8G8B8A8_UNORM), Ok(false));
        assert!(!board.broken);
    }

    /// `MB_AVISOS` = pasta com `raw/NOME-LxA.bin` (BGRA); as fotos saem em `out`. Com `cargo test -- --ignored --nocapture`.
    #[test]
    #[ignore = "gera fotos e mede"]
    fn photos_and_cost() {
        let folder = std::path::PathBuf::from(std::env::var("MB_AVISOS").unwrap());
        let _vez = crate::um_por_vez();
        let mut gpu = Gpu::nova(None, false).unwrap();
        println!("DX12: {}", gpu.nome);
        let format = DXGI_FORMAT_B8G8R8A8_UNORM;
        let cases = [
            ("1-cheio-forte", "", vec![1.0], 1.0f32),
            ("1-cheio-apagado", "", vec![1.0], 0.45),
            (
                "1-ferido",
                "Bia abriu uma porta. Está aberta no seu mundo também.",
                vec![0.3],
                1.0,
            ),
            ("4-misto", "", vec![1.0, 0.3, 0.0, 1.0], -1.0),
            ("4-cheio-apagado", "", vec![1.0; 4], 0.45),
        ];
        for size in [[1280, 720], [2560, 1440]] {
            for photo in ["re4-clara", "re4-escura"] {
                let name = format!("{photo}-{}x{}", size[0], size[1]);
                let raw = std::fs::read(folder.join(format!("raw/{name}.bin"))).unwrap();
                let points: Vec<u32> = (raw.as_chunks::<4>().0.iter())
                    .map(|p| u32::from_le_bytes(*p))
                    .collect();
                for (case, text, lives, strength) in &cases {
                    let onto = image(&mut gpu, size, format, &points);
                    let mut board = Board::new(&gpu.device);
                    let (what, now) = shown(text, lives, *strength);
                    let queue = gpu.queue.clone();
                    let mut put = |onto: &ID3D12Resource| {
                        let image = (shape(size, format), false);
                        board.put(&queue, onto, image, what.clone(), &now).unwrap()
                    };
                    let start = std::time::Instant::now();
                    let mut drawn = put(&onto);
                    let first = start.elapsed();
                    let mut worst = first;
                    while !drawn {
                        std::thread::sleep(std::time::Duration::from_millis(1));
                        let start = std::time::Instant::now();
                        drawn = put(&onto);
                        worst = worst.max(start.elapsed());
                    }
                    let ready = start.elapsed();
                    let after = read(&mut gpu, &onto);
                    let bytes: Vec<u8> = after.iter().flat_map(|p| p.to_le_bytes()).collect();
                    let to = format!("out/{photo}-{case}-{}x{}.bin", size[0], size[1]);
                    std::fs::write(folder.join(to), bytes).unwrap();
                    let mut clock = gpu::Clock::new(&gpu.device, &gpu.queue, 1).unwrap();
                    let mut cpu = std::time::Duration::ZERO;
                    let mut on_card = Vec::new();
                    for _ in 0..200 {
                        // SAFETY: a placa terminou com o lugar 0 no `esperar` da volta anterior.
                        gpu.enviar(|l| unsafe { clock.start(l, 0) }).unwrap();
                        let start = std::time::Instant::now();
                        put(&onto);
                        cpu += start.elapsed();
                        gpu.enviar(|l| unsafe { clock.end(l, 0) }).unwrap();
                        gpu.esperar().unwrap();
                        clock.read(0);
                        on_card.extend(clock.mean());
                    }
                    on_card.sort_by(f64::total_cmp);
                    println!(
                        "{name} {case}: placa {:.4} ms, processador {:.4} ms, pedir {:.3} ms, pior até aparecer {:.3} ms, aparece em {:.1} ms",
                        on_card[on_card.len() / 2],
                        cpu.as_secs_f64() * 1000.0 / 200.0,
                        first.as_secs_f64() * 1000.0,
                        worst.as_secs_f64() * 1000.0,
                        ready.as_secs_f64() * 1000.0
                    );
                }
            }
        }
    }
}
