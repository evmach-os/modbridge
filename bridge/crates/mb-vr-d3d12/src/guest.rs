//! O que outros programas desenham na imagem do jogo: o medidor, os avisos e a conversa da Steam, e quem mais entre no `Present`.
//!
//! Eles desenham depois da nossa cópia, na imagem do jogo, que a nossa saída cobre. Aqui se compara a imagem de antes com a que foi
//! mostrada, na placa, e os pontos que mudaram vão por cima de cada imagem nossa, também das geradas. Ninguém espera por ninguém: a
//! nossa saída usa a última comparação pronta, que é a do quadro anterior do jogo.
//!
//! Se quem desenha entrou depois de nós, o desenho dele já vem na nossa cópia e aqui não há diferença nenhuma.

use std::mem::ManuallyDrop;
use std::sync::{Mutex, MutexGuard, PoisonError};

use windows::Win32::Foundation::RECT;
use windows::Win32::Graphics::Direct3D::D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST;
use windows::Win32::Graphics::Direct3D12::*;
use windows::core::{Interface, Result};

use crate::capture::Image;
use crate::gpu;

static VERTEX: &[u8] = include_bytes!("../shaders/visita_vs.cso");
static FIND: &[u8] = include_bytes!("../shaders/visita_achar.cso");
static PUT: &[u8] = include_bytes!("../shaders/visita_pousar.cso");

/// Comparações ao mesmo tempo: uma na tela, uma sendo feita e uma de folga.
const ITEMS: usize = 3;
/// Quantas vezes a nossa saída pode estar desenhando ao mesmo tempo.
const DRAWS: usize = 3;
const WAIT_MS: u32 = 2000;
/// Mudou mais que esta parte da imagem: ou é um painel inteiro, que faz a nossa saída sair da frente, ou o driver já jogou fora a imagem
/// mostrada. Nada disso vai por cima.
const MOST: f32 = 0.9;

struct Item {
    before: (ID3D12CommandAllocator, ID3D12GraphicsCommandList),
    after: (ID3D12CommandAllocator, ID3D12GraphicsCommandList),
    /// Só os pontos que mudaram, em `COMMON`.
    layer: ID3D12Resource,
    /// A fila do jogo terminou com tudo daqui quando `made` chegar a este valor.
    until: u64,
    /// Tem uma comparação, pronta em `until`.
    full: bool,
    /// A nossa saída termina de ler quando `read` chegar aqui.
    read_until: u64,
}

struct Guest {
    device: ID3D12Device,
    image: Image,
    /// A imagem do jogo antes e depois dos outros. Só a fila do jogo mexe nelas.
    copies: [ID3D12Resource; 2],
    items: Vec<Item>,
    root: ID3D12RootSignature,
    find: ID3D12PipelineState,
    put: ID3D12PipelineState,
    /// As duas cópias, e depois a camada de cada um, com um lugar vazio para completar o par.
    sources: ID3D12DescriptorHeap,
    /// A camada de cada um, e depois os alvos da nossa saída.
    targets: ID3D12DescriptorHeap,
    queries: ID3D12QueryHeap,
    /// Quantos pontos mudaram em cada um.
    counts: ID3D12Resource,
    made: ID3D12Fence,
    makes: u64,
    read: ID3D12Fence,
    reads: u64,
    /// Entre a cópia de antes e a de depois: qual, a fila do jogo e a imagem que ele está mostrando.
    pending: Option<(usize, ID3D12CommandQueue, ID3D12Resource)>,
}

static GUEST: Mutex<Option<Guest>> = Mutex::new(None);

fn lock() -> MutexGuard<'static, Option<Guest>> {
    GUEST.lock().unwrap_or_else(PoisonError::into_inner)
}

/// Deixa tudo pronto para imagens como `image`. Chamado fora da thread do jogo.
pub fn prepare(device: &ID3D12Device, image: Image) -> Result<()> {
    forget();
    let new = Guest::new(device, image)?;
    *lock() = Some(new);
    Ok(())
}

/// Solta tudo, depois que a placa terminar.
pub fn forget() {
    let old = lock().take();
    if let Some(old) = old
        && !old.settled()
    {
        // Soltar o que a placa ainda usa derrubaria o jogo; vazar não.
        std::mem::forget(old);
        mb_vr::openxr::LEAKED.store(true, std::sync::atomic::Ordering::Release);
    }
}

/// O jogo vai soltar as imagens dele: a placa precisa ter terminado de lê-las.
pub fn before_resize() {
    if let Some(guest) = &mut *lock() {
        guest.pending = None;
        gpu::wait(&guest.made, guest.makes, WAIT_MS);
    }
}

/// O que há é de antes de a nossa saída sair da frente.
pub fn clear() {
    if let Some(guest) = &mut *lock() {
        guest.items.iter_mut().for_each(|i| i.full = false);
    }
}

/// Na thread do jogo, dentro do `Present`, antes de os outros desenharem. `buffer` está em `PRESENT`.
pub fn before(queue: &ID3D12CommandQueue, buffer: &ID3D12Resource, image: Image) {
    // Nunca espera: sem lugar, este quadro passa.
    if let Ok(mut all) = GUEST.try_lock()
        && let Some(guest) = all.as_mut().filter(|g| g.image == image)
    {
        let _ = guest.before(queue, buffer);
    }
}

/// Na mesma thread, depois do `Present`: a imagem mostrada ainda está inteira, e a fila é a do jogo, que só volta a escrever nela depois.
pub fn after() {
    // Espera a vez, que é curta: uma imagem do jogo esquecida aqui não o deixaria trocar de swapchain.
    if let Some(guest) = &mut *lock()
        && let Some((i, queue, buffer)) = guest.pending.take()
    {
        let _ = guest.after(i, &queue, &buffer);
    }
}

/// Alguém compara a imagem deste quadro: o que é nosso não pode ser escrito nela agora, porque já vai na nossa saída.
pub fn is_watching() -> bool {
    lock().as_ref().is_some_and(|g| g.pending.is_some())
}

/// Grava em `list` a última comparação pronta sobre `target`, em `RENDER_TARGET`. `true`: chamar [`sent`] depois de mandar a lista.
///
/// # Safety
/// Lista aberta; tudo do mesmo device e vivo até a placa terminar, e ela já terminou com o desenho anterior de número `draw`.
pub unsafe fn draw(
    list: &ID3D12GraphicsCommandList,
    draw: usize,
    target: &ID3D12Resource,
    image: Image,
) -> bool {
    let mut all = lock();
    let Some(guest) = all.as_mut().filter(|g| g.image == image) else {
        return false;
    };
    // SAFETY: contrato desta função.
    unsafe { guest.draw(list, draw, target) }
}

/// A lista de [`draw`] foi mandada a `queue`.
pub fn sent(queue: &ID3D12CommandQueue) -> Result<()> {
    if let Some(guest) = &*lock() {
        // SAFETY: fila e fence vivas.
        unsafe { queue.Signal(&guest.read, guest.reads) }?;
    }
    Ok(())
}

fn texture(image: Image, flags: D3D12_RESOURCE_FLAGS) -> D3D12_RESOURCE_DESC {
    D3D12_RESOURCE_DESC {
        Dimension: D3D12_RESOURCE_DIMENSION_TEXTURE2D,
        Width: image.width as u64,
        Height: image.height,
        DepthOrArraySize: 1,
        MipLevels: 1,
        Format: crate::over::plain(image.format),
        SampleDesc: gpu::ONE_SAMPLE,
        Flags: flags,
        ..Default::default()
    }
}

impl Guest {
    fn new(device: &ID3D12Device, image: Image) -> Result<Self> {
        let format = crate::over::plain(image.format);
        let code = |c: &'static [u8]| D3D12_SHADER_BYTECODE {
            pShaderBytecode: c.as_ptr().cast(),
            BytecodeLength: c.len(),
        };
        let heap = |kind, count: usize, flags| {
            // SAFETY: device vivo; estrutura completa.
            unsafe {
                device.CreateDescriptorHeap::<ID3D12DescriptorHeap>(&D3D12_DESCRIPTOR_HEAP_DESC {
                    Type: kind,
                    NumDescriptors: count as u32,
                    Flags: flags,
                    NodeMask: 0,
                })
            }
        };
        let own = |flags| {
            gpu::resource(
                device,
                D3D12_HEAP_TYPE_DEFAULT,
                &texture(image, flags),
                D3D12_RESOURCE_STATE_COMMON,
            )
        };
        let plain = || own(D3D12_RESOURCE_FLAG_NONE);
        // SAFETY: device vivo; os shaders são os do crate e contêm a assinatura; as estruturas vivem durante as chamadas.
        unsafe {
            let root: ID3D12RootSignature = device.CreateRootSignature(0, VERTEX)?;
            let pipeline = |pixel| -> Result<ID3D12PipelineState> {
                let mut desc = D3D12_GRAPHICS_PIPELINE_STATE_DESC {
                    pRootSignature: ManuallyDrop::new(Some(root.clone())),
                    VS: code(VERTEX),
                    PS: code(pixel),
                    SampleMask: u32::MAX,
                    RasterizerState: D3D12_RASTERIZER_DESC {
                        FillMode: D3D12_FILL_MODE_SOLID,
                        CullMode: D3D12_CULL_MODE_NONE,
                        ..Default::default()
                    },
                    PrimitiveTopologyType: D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE,
                    NumRenderTargets: 1,
                    SampleDesc: gpu::ONE_SAMPLE,
                    ..Default::default()
                };
                desc.RTVFormats[0] = format;
                desc.BlendState.RenderTarget[0].RenderTargetWriteMask =
                    D3D12_COLOR_WRITE_ENABLE_ALL.0 as u8;
                let made = device.CreateGraphicsPipelineState(&desc);
                ManuallyDrop::drop(&mut desc.pRootSignature);
                made
            };
            let (find, put) = (pipeline(FIND)?, pipeline(PUT)?);
            let copies = [plain()?, plain()?];
            let items = (0..ITEMS)
                .map(|_| {
                    Ok(Item {
                        before: gpu::command_list(device)?,
                        after: gpu::command_list(device)?,
                        layer: own(D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET)?,
                        until: 0,
                        full: false,
                        read_until: 0,
                    })
                })
                .collect::<Result<Vec<_>>>()?;
            let counts = gpu::resource(
                device,
                D3D12_HEAP_TYPE_READBACK,
                &D3D12_RESOURCE_DESC {
                    Dimension: D3D12_RESOURCE_DIMENSION_BUFFER,
                    Width: 8 * ITEMS as u64,
                    Height: 1,
                    DepthOrArraySize: 1,
                    MipLevels: 1,
                    SampleDesc: gpu::ONE_SAMPLE,
                    Layout: D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
                    ..Default::default()
                },
                D3D12_RESOURCE_STATE_COPY_DEST,
            )?;
            let mut queries: Option<ID3D12QueryHeap> = None;
            device.CreateQueryHeap(
                &D3D12_QUERY_HEAP_DESC {
                    Type: D3D12_QUERY_HEAP_TYPE_OCCLUSION,
                    Count: ITEMS as u32,
                    NodeMask: 0,
                },
                &mut queries,
            )?;
            let guest = Self {
                sources: heap(
                    D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV,
                    2 + 2 * ITEMS,
                    D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE,
                )?,
                targets: heap(
                    D3D12_DESCRIPTOR_HEAP_TYPE_RTV,
                    ITEMS + DRAWS,
                    D3D12_DESCRIPTOR_HEAP_FLAG_NONE,
                )?,
                queries: queries.ok_or_else(windows::core::Error::empty)?,
                counts,
                made: device.CreateFence(0, D3D12_FENCE_FLAG_NONE)?,
                makes: 0,
                read: device.CreateFence(0, D3D12_FENCE_FLAG_NONE)?,
                reads: 0,
                pending: None,
                device: device.clone(),
                image,
                copies,
                items,
                root,
                find,
                put,
            };
            let view = |resource: Option<&ID3D12Resource>, at: usize| {
                let desc = D3D12_SHADER_RESOURCE_VIEW_DESC {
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
                device.CreateShaderResourceView(resource, Some(&desc), guest.source(at).0);
            };
            view(Some(&guest.copies[0]), 0);
            view(Some(&guest.copies[1]), 1);
            for (i, item) in guest.items.iter().enumerate() {
                view(Some(&item.layer), 2 + 2 * i);
                view(None, 3 + 2 * i);
                device.CreateRenderTargetView(&item.layer, None, guest.target(i));
            }
            Ok(guest)
        }
    }

    fn source(&self, at: usize) -> (D3D12_CPU_DESCRIPTOR_HANDLE, D3D12_GPU_DESCRIPTOR_HANDLE) {
        // SAFETY: lista viva; `at` cabe nela.
        unsafe {
            let kind = D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV;
            let skip = self.device.GetDescriptorHandleIncrementSize(kind) as usize * at;
            let mut cpu = self.sources.GetCPUDescriptorHandleForHeapStart();
            let mut gpu = self.sources.GetGPUDescriptorHandleForHeapStart();
            (cpu.ptr, gpu.ptr) = (cpu.ptr + skip, gpu.ptr + skip as u64);
            (cpu, gpu)
        }
    }

    fn target(&self, at: usize) -> D3D12_CPU_DESCRIPTOR_HANDLE {
        // SAFETY: como em `source`.
        unsafe {
            let kind = D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
            let skip = self.device.GetDescriptorHandleIncrementSize(kind) as usize * at;
            let mut cpu = self.targets.GetCPUDescriptorHandleForHeapStart();
            cpu.ptr += skip;
            cpu
        }
    }

    fn settled(&self) -> bool {
        gpu::wait(&self.made, self.makes, WAIT_MS) && gpu::wait(&self.read, self.reads, WAIT_MS)
    }

    /// Manda a lista à fila do jogo.
    fn send(
        &mut self,
        i: usize,
        queue: &ID3D12CommandQueue,
        list: &ID3D12GraphicsCommandList,
    ) -> Result<()> {
        // SAFETY: lista recém-gravada, do mesmo device.
        unsafe {
            list.Close()?;
            queue.ExecuteCommandLists(&[Some(list.cast()?)]);
            self.makes += 1;
            self.items[i].until = self.makes;
            queue.Signal(&self.made, self.makes)
        }
    }

    /// Copia a imagem do jogo, em `PRESENT`, para uma das nossas, que fica em `COMMON`.
    ///
    /// # Safety
    /// Lista aberta; `buffer` vive até a placa terminar.
    unsafe fn copy(&self, list: &ID3D12GraphicsCommandList, buffer: &ID3D12Resource, to: usize) {
        let to = &self.copies[to];
        let (from, dest, rest) = (
            D3D12_RESOURCE_STATE_COPY_SOURCE,
            D3D12_RESOURCE_STATE_COPY_DEST,
            D3D12_RESOURCE_STATE_COMMON,
        );
        // SAFETY: contrato desta função.
        unsafe {
            gpu::transition(list, buffer, D3D12_RESOURCE_STATE_PRESENT, from);
            gpu::transition(list, to, rest, dest);
            let [a, b] = [to, buffer].map(gpu::first_subresource);
            list.CopyTextureRegion(&a, 0, 0, 0, &b, None);
            gpu::transition(list, to, dest, rest);
            gpu::transition(list, buffer, from, D3D12_RESOURCE_STATE_PRESENT);
        }
    }

    fn before(&mut self, queue: &ID3D12CommandQueue, buffer: &ID3D12Resource) -> Result<()> {
        self.pending = None;
        // SAFETY: fences vivas.
        let (made, read) =
            unsafe { (self.made.GetCompletedValue(), self.read.GetCompletedValue()) };
        // A mais velha primeiro: a mais nova é a que a nossa saída usa.
        let free = (self.items.iter().enumerate())
            .filter(|(_, s)| s.until <= made && s.read_until <= read)
            .min_by_key(|(_, s)| s.until)
            .map(|(i, _)| i);
        let Some(i) = free else { return Ok(()) };
        self.items[i].full = false;
        let (allocator, list) = self.items[i].before.clone();
        // SAFETY: a placa terminou com este lugar; o jogo só solta a imagem depois de `before_resize`.
        unsafe {
            allocator.Reset()?;
            list.Reset(&allocator, None)?;
            self.copy(&list, buffer, 0);
        }
        self.send(i, queue, &list)?;
        self.pending = Some((i, queue.clone(), buffer.clone()));
        Ok(())
    }

    fn after(
        &mut self,
        i: usize,
        queue: &ID3D12CommandQueue,
        buffer: &ID3D12Resource,
    ) -> Result<()> {
        let (allocator, list) = self.items[i].after.clone();
        let layer = self.items[i].layer.clone();
        let (rest, reads, paints) = (
            D3D12_RESOURCE_STATE_COMMON,
            D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
            D3D12_RESOURCE_STATE_RENDER_TARGET,
        );
        // SAFETY: como em `before`; este alocador é outro, e a placa terminou com ele na mesma hora.
        unsafe {
            allocator.Reset()?;
            list.Reset(&allocator, None)?;
            self.copy(&list, buffer, 1);
            for copy in &self.copies {
                gpu::transition(&list, copy, rest, reads);
            }
            gpu::transition(&list, &layer, rest, paints);
            let target = self.target(i);
            list.ClearRenderTargetView(target, &[0.0; 4], None);
            list.BeginQuery(&self.queries, D3D12_QUERY_TYPE_OCCLUSION, i as u32);
            self.fill(&list, &self.find, 0, target);
            list.EndQuery(&self.queries, D3D12_QUERY_TYPE_OCCLUSION, i as u32);
            list.ResolveQueryData(
                &self.queries,
                D3D12_QUERY_TYPE_OCCLUSION,
                i as u32,
                1,
                &self.counts,
                8 * i as u64,
            );
            gpu::transition(&list, &layer, paints, rest);
            for copy in &self.copies {
                gpu::transition(&list, copy, reads, rest);
            }
        }
        self.send(i, queue, &list)?;
        self.items[i].full = true;
        Ok(())
    }

    /// Um triângulo que cobre o alvo inteiro, com as imagens a partir de `source`.
    ///
    /// # Safety
    /// Lista aberta, com tudo nos estados certos.
    unsafe fn fill(
        &self,
        list: &ID3D12GraphicsCommandList,
        pipeline: &ID3D12PipelineState,
        source: usize,
        target: D3D12_CPU_DESCRIPTOR_HANDLE,
    ) {
        let Image { width, height, .. } = self.image;
        // SAFETY: contrato desta função.
        unsafe {
            list.SetPipelineState(pipeline);
            list.SetGraphicsRootSignature(&self.root);
            list.SetDescriptorHeaps(&[Some(self.sources.clone())]);
            list.SetGraphicsRootDescriptorTable(0, self.source(source).1);
            list.RSSetViewports(&[D3D12_VIEWPORT {
                Width: width as f32,
                Height: height as f32,
                MaxDepth: 1.0,
                ..Default::default()
            }]);
            list.RSSetScissorRects(&[RECT {
                right: width as i32,
                bottom: height as i32,
                ..Default::default()
            }]);
            list.OMSetRenderTargets(1, Some(&target), false, None);
            list.IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            list.DrawInstanced(3, 1, 0, 0);
        }
    }

    /// Quantos pontos mudaram, numa comparação que a placa já terminou.
    fn count(&self, i: usize) -> u64 {
        let mut at = std::ptr::null_mut();
        let range = D3D12_RANGE {
            Begin: 8 * i,
            End: 8 * i + 8,
        };
        // SAFETY: memória de leitura viva; só o número deste lugar é lido, e a placa já o escreveu.
        unsafe {
            if self.counts.Map(0, Some(&range), Some(&mut at)).is_err() {
                return 0;
            }
            let n = at.cast::<u64>().add(i).read();
            self.counts.Unmap(0, Some(&D3D12_RANGE::default()));
            n
        }
    }

    /// Ver [`draw`].
    unsafe fn draw(
        &mut self,
        list: &ID3D12GraphicsCommandList,
        draw: usize,
        target: &ID3D12Resource,
    ) -> bool {
        // SAFETY: fence viva.
        let made = unsafe { self.made.GetCompletedValue() };
        let last = (self.items.iter().enumerate())
            .filter(|(_, s)| s.full && s.until <= made)
            .max_by_key(|(_, s)| s.until)
            .map(|(i, _)| i);
        let Some(i) = last else { return false };
        let all = self.image.width as f32 * self.image.height as f32;
        let count = self.count(i);
        if count == 0 || count as f32 > all * MOST {
            return false;
        }
        self.reads += 1;
        self.items[i].read_until = self.reads;
        let layer = &self.items[i].layer;
        let (rest, reads) = (
            D3D12_RESOURCE_STATE_COMMON,
            D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
        );
        let output = self.target(ITEMS + draw % DRAWS);
        // SAFETY: contrato desta função.
        unsafe {
            self.device.CreateRenderTargetView(target, None, output);
            gpu::transition(list, layer, rest, reads);
            self.fill(list, &self.put, 2 + 2 * i, output);
            gpu::transition(list, layer, reads, rest);
        }
        true
    }
}

#[cfg(test)]
mod tests {
    use windows::Win32::Graphics::Dxgi::Common::*;

    use super::*;
    use crate::gpu_de_teste::{Gpu, transicao};

    const FORMATS: [DXGI_FORMAT; 3] = [
        DXGI_FORMAT_R8G8B8A8_UNORM,
        DXGI_FORMAT_R10G10B10A2_UNORM,
        DXGI_FORMAT_R16G16B16A16_FLOAT,
    ];

    /// Uma imagem de uma cor só, com outra num canto, em `COMMON`.
    fn painted(
        gpu: &mut Gpu,
        image: Image,
        color: [f32; 4],
        corner: Option<([f32; 4], RECT)>,
    ) -> ID3D12Resource {
        let target = D3D12_RESOURCE_STATE_RENDER_TARGET;
        let flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        let size = (image.width, image.height);
        let made = (gpu.textura(size, image.format, flags, target, None)).unwrap();
        let views = gpu.descritores(D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1).unwrap();
        // SAFETY: objetos vivos até `esperar`.
        unsafe {
            let view = views.GetCPUDescriptorHandleForHeapStart();
            gpu.device.CreateRenderTargetView(&made, None, view);
            gpu.enviar(|l| {
                l.ClearRenderTargetView(view, &color, None);
                if let Some((color, area)) = corner {
                    l.ClearRenderTargetView(view, &color, Some(&[area]));
                }
                transicao(l, &made, target, D3D12_RESOURCE_STATE_COMMON);
            })
            .unwrap();
        }
        gpu.esperar().unwrap();
        made
    }

    /// Compara e pousa numa imagem azul. Devolve se havia o que pousar, e a imagem.
    fn over(
        gpu: &mut Gpu,
        image: Image,
        corner: Option<([f32; 4], RECT)>,
    ) -> (bool, ID3D12Resource) {
        let game = [0.25, 0.5, 0.75, 0.0];
        let [a, b] = [None, corner].map(|c| painted(gpu, image, game, c));
        let onto = painted(gpu, image, [0.0, 0.0, 1.0, 0.0], None);
        let mut guest = Guest::new(&gpu.device, image).unwrap();
        // SAFETY: device vivo.
        let queue: ID3D12CommandQueue =
            unsafe { (gpu.device).CreateCommandQueue(&D3D12_COMMAND_QUEUE_DESC::default()) }
                .unwrap();
        guest.before(&queue, &a).unwrap();
        let (i, queue, _) = guest.pending.take().unwrap();
        guest.after(i, &queue, &b).unwrap();
        assert!(gpu::wait(&guest.made, guest.makes, WAIT_MS));
        let mut drew = false;
        let (rest, paints) = (
            D3D12_RESOURCE_STATE_COMMON,
            D3D12_RESOURCE_STATE_RENDER_TARGET,
        );
        gpu.enviar(|l| {
            // SAFETY: tudo vivo até `esperar`.
            unsafe {
                transicao(l, &onto, rest, paints);
                drew = guest.draw(l, 0, &onto);
            }
        })
        .unwrap();
        gpu.esperar().unwrap();
        (drew, onto)
    }

    #[test]
    fn only_what_changed_goes_on_top() {
        let _one = crate::um_por_vez();
        let mut gpu = Gpu::nova(None, false).unwrap();
        let area = RECT {
            left: 4,
            top: 4,
            right: 20,
            bottom: 12,
        };
        for format in FORMATS {
            let image = Image {
                width: 64,
                height: 64,
                format,
            };
            let (drew, _) = over(&mut gpu, image, None);
            assert!(!drew, "nada mudou");
            let whole = RECT {
                right: 64,
                bottom: 64,
                ..Default::default()
            };
            let (drew, _) = over(&mut gpu, image, Some(([1.0; 4], whole)));
            assert!(!drew, "a imagem inteira não é de um medidor");
            let (drew, onto) = over(&mut gpu, image, Some(([1.0, 0.0, 0.0, 0.0], area)));
            assert!(drew);
            if format == DXGI_FORMAT_R8G8B8A8_UNORM {
                let all = gpu.ler(&onto, false).unwrap();
                for (x, y) in [(3, 4), (4, 4), (19, 11), (20, 11), (40, 40)] {
                    let inside = (4..20).contains(&x) && (4..12).contains(&y);
                    let right = if inside { [255, 0, 0] } else { [0, 0, 255] };
                    assert_eq!(all[(y * 64 + x) * 4..][..3], right, "{x} {y}");
                }
            }
        }
    }
}
