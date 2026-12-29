//! Passa a imagem do jogo para a imagem do headset, numa fila só nossa.
//!
//! Fila própria, no device do jogo: o runtime de VR e o nosso desenho nunca disputam a fila do jogo.

use std::mem::ManuallyDrop;

use windows::Win32::Foundation::RECT;
use windows::Win32::Graphics::Direct3D::D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST;
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::core::Result;

use crate::capture::Taken;
use crate::color::InputColor;
use crate::gpu;
use crate::news::News;
use crate::stereo::Part;
use crate::wrist::PATCHES;

static VERTEX: &[u8] = include_bytes!("../shaders/tela_vs.cso");
static PIXEL: &[u8] = include_bytes!("../shaders/tela_ps.cso");

/// Desenhos que podem estar na GPU ao mesmo tempo: três quadros de dois olhos.
const IN_FLIGHT: usize = 6;
const WAIT_MS: u32 = 1000;
/// Texturas que um desenho lê.
const READ: usize = 3;

struct Frame {
    allocator: ID3D12CommandAllocator,
    list: ID3D12GraphicsCommandList,
    done: u64,
    /// A imagem, a camada e a folha lidas por este desenho, vivas até a GPU terminar, mesmo que a captura as solte antes.
    source: [Option<ID3D12Resource>; 3],
}

/// O que vai por cima da imagem de um olho.
#[derive(Debug, Clone, Copy, Default)]
#[repr(C)]
pub struct Over {
    /// De um ponto da imagem para a direção vista, em tangentes: ver `aim::tangents`.
    pub lens: [f32; 4],
    /// O alvo e a ponta do controle, no teste do olho principal: x, y e 1, ou zeros.
    pub target: [f32; 3],
    /// Vinheta de conforto, de 0 a 1.
    pub vignette: f32,
    pub tip: [f32; 3],
    /// A parte da camada que vale: 0 = toda, 1 = a metade de cima, 2 = a de baixo.
    pub half: f32,
    /// Da direção vista para um ponto da camada, de 0 a 1: canto, e quanto anda por tangente. Zeros = sem camada.
    pub panel: [f32; 4],
    /// O vidro da luneta: x, y e metade da largura, em tangentes, e o zoom. Zoom 0 = sem luneta.
    pub glass: [f32; 4],
    /// O ponto que fica parado na ampliação, e quanto ela aparece, de 0 a 1.
    pub aimed: [f32; 3],
    /// A altura do vidro pela largura.
    pub flat: f32,
    /// Quanto os lados do vidro descem: ver [`crate::scope::Scope`].
    pub bend: f32,
    /// Quanto a marca do tiro aparece, de 0 a 1.
    pub dot: f32,
    /// Onde o pulso fica no mostrador: ver `wrist::Dial`.
    pub root: [f32; 2],
    /// O mostrador do pulso: ver `wrist::Dial::seen_by`. O quarto valor da segunda linha: 1 = os pedaços saem da tela.
    pub dial: [[f32; 4]; 3],
    /// Os pedaços do mostrador: ver `wrist::packed`.
    pub patches: [[u32; 2]; PATCHES],
    /// Até onde o mostrador tem algo, e quanto o pedaço da esquerda anda: ver `wrist::used`.
    pub used: [f32; 2],
    /// O que some da camada, como em `wrist::packed`: ver [`crate::wrist::Layout::hidden`]. 0 = nada.
    pub hidden: u32,
}

/// O que muda no mostrador e é igual para os dois olhos.
#[derive(Debug, Clone, Copy, Default)]
#[repr(C)]
pub struct Glow {
    /// 0 = relógio. Holograma: 1 mais a hora, de 0 a 1, para as linhas dele andarem.
    pub hologram: f32,
    /// Onde o dedo está: ver `wrist::spot`.
    pub finger: u32,
}

pub struct Painter {
    device: ID3D12Device,
    queue: ID3D12CommandQueue,
    root: ID3D12RootSignature,
    pipeline: ID3D12PipelineState,
    format: DXGI_FORMAT,
    /// [`READ`] descritores por [`Frame`]: a imagem, a camada e a folha do mostrador.
    sources: ID3D12DescriptorHeap,
    targets: ID3D12DescriptorHeap,
    frames: Vec<Frame>,
    fence: ID3D12Fence,
    sent: u64,
    /// Vale para os próximos desenhos.
    pub glow: Glow,
    /// Idem: a folha nossa do mostrador, em `COMMON`. Ver [`crate::wrist::Layout::strip`].
    pub strip: Option<ID3D12Resource>,
    pub(crate) news: News,
}

/// A fila de VR. Prioridade alta: é pouco trabalho, e o quadro do headset não pode esperar o do jogo terminar.
pub fn create_queue(device: &ID3D12Device) -> Result<ID3D12CommandQueue> {
    let create = |priority: D3D12_COMMAND_QUEUE_PRIORITY| {
        let desc = D3D12_COMMAND_QUEUE_DESC {
            Type: D3D12_COMMAND_LIST_TYPE_DIRECT,
            Priority: priority.0,
            ..Default::default()
        };
        // SAFETY: device vivo; estrutura completa.
        unsafe { device.CreateCommandQueue(&desc) }
    };
    create(D3D12_COMMAND_QUEUE_PRIORITY_HIGH)
        .or_else(|_| create(D3D12_COMMAND_QUEUE_PRIORITY_NORMAL))
}

impl Painter {
    /// `format`: o das imagens do headset.
    pub fn new(
        device: &ID3D12Device,
        queue: &ID3D12CommandQueue,
        format: DXGI_FORMAT,
    ) -> Result<Self> {
        let heap = |kind, flags| {
            // SAFETY: device vivo; estrutura completa.
            unsafe {
                device.CreateDescriptorHeap(&D3D12_DESCRIPTOR_HEAP_DESC {
                    Type: kind,
                    NumDescriptors: (IN_FLIGHT * READ) as u32,
                    Flags: flags,
                    NodeMask: 0,
                })
            }
        };
        let frames = (0..IN_FLIGHT)
            .map(|_| {
                gpu::command_list(device).map(|(allocator, list)| Frame {
                    allocator,
                    list,
                    done: 0,
                    source: [None, None, None],
                })
            })
            .collect::<Result<Vec<_>>>()?;
        // SAFETY: device vivo; os shaders são os do crate e contêm a assinatura.
        unsafe {
            let root: ID3D12RootSignature = device.CreateRootSignature(0, VERTEX)?;
            let code = |c: &'static [u8]| D3D12_SHADER_BYTECODE {
                pShaderBytecode: c.as_ptr().cast(),
                BytecodeLength: c.len(),
            };
            let mut desc = D3D12_GRAPHICS_PIPELINE_STATE_DESC {
                pRootSignature: ManuallyDrop::new(Some(root.clone())),
                VS: code(VERTEX),
                PS: code(PIXEL),
                SampleMask: u32::MAX,
                RasterizerState: D3D12_RASTERIZER_DESC {
                    FillMode: D3D12_FILL_MODE_SOLID,
                    CullMode: D3D12_CULL_MODE_NONE,
                    ..Default::default()
                },
                PrimitiveTopologyType: D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE,
                NumRenderTargets: 1,
                SampleDesc: DXGI_SAMPLE_DESC {
                    Count: 1,
                    Quality: 0,
                },
                ..Default::default()
            };
            desc.RTVFormats[0] = format;
            desc.BlendState.RenderTarget[0].RenderTargetWriteMask =
                D3D12_COLOR_WRITE_ENABLE_ALL.0 as u8;
            let pipeline = device.CreateGraphicsPipelineState(&desc);
            ManuallyDrop::drop(&mut desc.pRootSignature);
            Ok(Self {
                root,
                pipeline: pipeline?,
                format,
                sources: heap(
                    D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV,
                    D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE,
                )?,
                targets: heap(
                    D3D12_DESCRIPTOR_HEAP_TYPE_RTV,
                    D3D12_DESCRIPTOR_HEAP_FLAG_NONE,
                )?,
                frames,
                fence: device.CreateFence(0, D3D12_FENCE_FLAG_NONE)?,
                sent: 0,
                glow: Glow::default(),
                strip: None,
                news: News::default(),
                device: device.clone(),
                queue: queue.clone(),
            })
        }
    }

    /// Desenha a parte `part` de `game`, com `overlay` por cima, em `target` inteiro, que está em `RENDER_TARGET` e continua assim. Depois do último desenho que lê
    /// uma captura, chame [`Painter::finished`].
    pub fn draw(
        &mut self,
        (game, part, overlay): (&ID3D12Resource, Part, Option<&ID3D12Resource>),
        over: &Over,
        color: InputColor,
        white_nits: f32,
        target: &ID3D12Resource,
        (width, height): (u32, u32),
    ) -> Result<()> {
        let i = self.sent as usize % IN_FLIGHT;
        if !gpu::wait(&self.fence, self.frames[i].done, WAIT_MS) {
            return Err(windows::core::Error::new(
                windows::Win32::Graphics::Dxgi::DXGI_ERROR_WAIT_TIMEOUT,
                "a GPU não terminou o desenho anterior",
            ));
        }
        let Frame {
            allocator, list, ..
        } = &self.frames[i];
        // SAFETY: a GPU terminou com este alocador e estes descritores. A textura do jogo está em `COMMON`, de onde a
        // leitura pelo shader não precisa de barreira, e volta a `COMMON` sozinha no fim. O jogo e o headset só mexem
        // nas duas depois da fence `read` e da devolução da imagem.
        unsafe {
            let step = |kind| self.device.GetDescriptorHandleIncrementSize(kind) as usize * i;
            let source_step = READ * step(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
            let mut source = self.sources.GetCPUDescriptorHandleForHeapStart();
            source.ptr += source_step;
            let mut source_gpu = self.sources.GetGPUDescriptorHandleForHeapStart();
            source_gpu.ptr += source_step as u64;
            let mut output = self.targets.GetCPUDescriptorHandleForHeapStart();
            output.ptr += step(D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
            self.device.CreateShaderResourceView(game, None, source);
            let next = self
                .device
                .GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
            source.ptr += next as usize;
            // Sem textura, a vista é vazia e o shader não a lê.
            let view = D3D12_SHADER_RESOURCE_VIEW_DESC {
                Format: DXGI_FORMAT_R8G8B8A8_UNORM_SRGB,
                ViewDimension: D3D12_SRV_DIMENSION_TEXTURE2D,
                Shader4ComponentMapping: D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING,
                Anonymous: D3D12_SHADER_RESOURCE_VIEW_DESC_0 {
                    Texture2D: D3D12_TEX2D_SRV {
                        MipLevels: 1,
                        ..Default::default()
                    },
                },
            };
            self.device
                .CreateShaderResourceView(overlay, Some(&view), source);
            source.ptr += next as usize;
            self.device
                .CreateShaderResourceView(self.strip.as_ref(), Some(&view), source);
            self.device.CreateRenderTargetView(
                target,
                Some(&D3D12_RENDER_TARGET_VIEW_DESC {
                    Format: self.format,
                    ViewDimension: D3D12_RTV_DIMENSION_TEXTURE2D,
                    ..Default::default()
                }),
                output,
            );
            allocator.Reset()?;
            list.Reset(allocator, &self.pipeline)?;
            list.SetGraphicsRootSignature(&self.root);
            list.SetDescriptorHeaps(&[Some(self.sources.clone())]);
            list.SetGraphicsRootDescriptorTable(0, source_gpu);
            list.SetGraphicsRoot32BitConstant(1, color as u32, 0);
            list.SetGraphicsRoot32BitConstant(1, white_nits.to_bits(), 1);
            list.SetGraphicsRoot32BitConstants(1, 2, std::ptr::from_ref(&self.glow).cast(), 2);
            // Começa num múltiplo de 16 bytes.
            let count = (size_of::<Over>() / 4) as u32;
            list.SetGraphicsRoot32BitConstants(1, count, std::ptr::from_ref(over).cast(), 4);
            // Um pedaço: a imagem inteira fica maior que o alvo, e o resto dela cai fora.
            let [l, t, r, b] = part.window();
            let (all_width, all_height) = (width as f32 / (r - l), height as f32 / (b - t));
            list.RSSetViewports(&[D3D12_VIEWPORT {
                TopLeftX: -l * all_width,
                TopLeftY: -t * all_height,
                Width: all_width,
                Height: all_height,
                MinDepth: 0.0,
                MaxDepth: 1.0,
            }]);
            list.RSSetScissorRects(&[RECT {
                left: 0,
                top: 0,
                right: width as i32,
                bottom: height as i32,
            }]);
            list.OMSetRenderTargets(1, Some(&output), false, None);
            list.IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            list.DrawInstanced(3, 1, 0, 0);
            self.news.hear(&self.fence)?;
            if let Some(layer) = overlay {
                let done = self.sent + 1;
                self.news.ask(&self.device, list, layer, over.half, done)?;
            }
            list.Close()?;
            self.queue
                .ExecuteCommandLists(&[Some(windows::core::Interface::cast(list)?)]);
            self.sent += 1;
            self.queue.Signal(&self.fence, self.sent)?;
        }
        self.frames[i].done = self.sent;
        self.frames[i].source = [Some(game.clone()), overlay.cloned(), self.strip.clone()];
        Ok(())
    }

    /// Avisa a captura que a GPU já leu esta imagem, quando chegar aqui.
    pub fn finished(&self, game: &Taken) -> Result<()> {
        // SAFETY: fila e fence vivas.
        unsafe { self.queue.Signal(&game.read, game.value) }
    }
}

impl Drop for Painter {
    fn drop(&mut self) {
        // As listas e os descritores não podem sumir com a GPU ainda usando.
        if gpu::wait(&self.fence, self.sent, 2 * WAIT_MS) {
            return;
        }
        self.news.leak();
        for f in &self.frames {
            gpu::leak(&f.allocator);
            gpu::leak(&f.list);
            f.source.iter().flatten().for_each(gpu::leak);
        }
        for heap in [&self.sources, &self.targets] {
            gpu::leak(heap);
        }
        gpu::leak(&self.root);
        gpu::leak(&self.fence);
        gpu::leak(&self.pipeline);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::gpu_de_teste::{Gpu, transicao};

    const ALVO: D3D12_RESOURCE_STATES = D3D12_RESOURCE_STATE_RENDER_TARGET;
    /// Defeito do WARP (`d3d10warp.dll` 10.0.26100.10248), e não nosso: dois desenhos enviados ao mesmo tempo, com um shader
    /// mais longo, derrubam uma thread interna dele. Acontece sem nada deste crate (49 de 300; um por vez, 0 de 300). Na placa,
    /// nunca.
    static UM_POR_VEZ: std::sync::Mutex<()> = std::sync::Mutex::new(());

    /// Uma textura em `COMMON`, com uma cor em cima e outra embaixo.
    fn faixas(gpu: &mut Gpu, (w, h): (u32, u32), cores: [[f32; 4]; 2]) -> ID3D12Resource {
        recorte(gpu, (w, h), cores, [0, 0, w, h / 2])
    }

    /// Idem, com a primeira cor só no retângulo: esquerda, cima, direita e baixo.
    fn recorte(
        gpu: &mut Gpu,
        (w, h): (u32, u32),
        cores: [[f32; 4]; 2],
        onde: [u32; 4],
    ) -> ID3D12Resource {
        let marcas = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        let textura = gpu
            .textura((w, h), DXGI_FORMAT_R8G8B8A8_UNORM_SRGB, marcas, ALVO, None)
            .unwrap();
        let vistas = gpu.descritores(D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1).unwrap();
        let [left, top, right, bottom] = onde.map(|v| v as i32);
        let cima = RECT {
            left,
            top,
            right,
            bottom,
        };
        // SAFETY: objetos vivos até `esperar`.
        unsafe {
            let vista = vistas.GetCPUDescriptorHandleForHeapStart();
            gpu.device.CreateRenderTargetView(&textura, None, vista);
            gpu.enviar(|l| {
                l.ClearRenderTargetView(vista, &cores[1], None);
                l.ClearRenderTargetView(vista, &cores[0], Some(&[cima]));
                transicao(l, &textura, ALVO, D3D12_RESOURCE_STATE_COMMON);
            })
            .unwrap();
        }
        gpu.esperar().unwrap();
        textura
    }

    fn alvo(gpu: &Gpu, tamanho: (u32, u32)) -> ID3D12Resource {
        let marcas = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        gpu.textura(tamanho, DXGI_FORMAT_R8G8B8A8_UNORM_SRGB, marcas, ALVO, None)
            .unwrap()
    }

    /// A camada num painel do tamanho da vista, menos uma borda.
    fn over(tamanho: (u32, u32), half: f32) -> Over {
        let (altura, canto) = if half == 0.0 {
            (1.0, 0.0)
        } else {
            (0.5, (half - 1.0) / 2.0)
        };
        Over {
            lens: [-1.0, 1.0, 2.0 / tamanho.0 as f32, -2.0 / tamanho.1 as f32],
            panel: [0.5, canto + altura / 2.0, 0.6, -0.6 * altura],
            half,
            ..Default::default()
        }
    }

    #[test]
    fn cada_olho_le_a_sua_metade_da_camada() {
        let _vez = UM_POR_VEZ.lock().unwrap_or_else(|e| e.into_inner());
        let mut gpu = Gpu::nova(None, std::env::var_os("MB_VR_DEPURAR").is_some()).unwrap();
        println!("placa: {}", gpu.nome.trim_end_matches('\0'));
        let fundo = faixas(&mut gpu, (64, 64), [[0.0, 0.0, 1.0, 1.0]; 2]);
        let (vermelho, verde) = ([1.0, 0.0, 0.0, 1.0], [0.0, 1.0, 0.0, 1.0]);
        let camada = faixas(&mut gpu, (64, 128), [vermelho, verde]);
        let tamanho = (200, 200);
        let formato = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
        let mut painter = Painter::new(&gpu.device, &gpu.queue, formato).unwrap();
        for (half, certa) in [(1.0, [255, 0, 0]), (2.0, [0, 255, 0])] {
            let alvo = alvo(&gpu, tamanho);
            painter
                .draw(
                    (&fundo, Part::Whole, Some(&camada)),
                    &over(tamanho, half),
                    InputColor::Linear,
                    200.0,
                    &alvo,
                    tamanho,
                )
                .unwrap();
            let rgba = gpu.ler(&alvo, false).unwrap();
            // O painel vai de 17 a 183: até a beira, nada da outra metade.
            for y in 0..200usize {
                let i = (y * 200 + 100) * 4;
                let ponto = &rgba[i..i + 3];
                match y {
                    20..180 => assert_eq!(ponto, certa, "metade {half}, linha {y}"),
                    // Um fundo que chega à beira continua fora do painel.
                    0..12 | 188.. => assert_eq!(ponto, certa, "metade {half}, linha {y}"),
                    _ => {
                        let outra = if half == 1.0 { ponto[1] } else { ponto[0] };
                        assert_eq!(outra, 0, "metade {half}, linha {y}");
                    }
                }
            }
        }
        drop(painter);
        gpu.esperar().unwrap();
        assert!(gpu.avisos().is_empty(), "{:#?}", gpu.avisos());
    }

    /// Sem isto, "sem avisos" não prova nada: três erros de propósito têm de aparecer. Com `MB_VR_DEPURAR=2`.
    #[test]
    #[ignore = "precisa das Ferramentas de Gráficos do Windows"]
    fn a_camada_de_depuracao_ve_os_erros() {
        let _vez = UM_POR_VEZ.lock().unwrap_or_else(|e| e.into_inner());
        let mut gpu = Gpu::nova(None, true).unwrap();
        let formato = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
        let fonte = faixas(&mut gpu, (64, 64), [[0.0, 0.0, 1.0, 1.0]; 2]);
        let destino = alvo(&gpu, (64, 64));
        let antes = gpu.avisos();
        assert!(antes.is_empty(), "{antes:#?}");
        // Copiar as linhas de um aviso logo depois de o shader ler a camada é permitido.
        avisos_vistos(&mut gpu);
        let copia = gpu.avisos();
        assert!(copia.is_empty(), "{copia:#?}");
        // O estado de antes não é o que a transição diz.
        gpu.enviar(|l| transicao(l, &destino, D3D12_RESOURCE_STATE_COPY_DEST, ALVO))
            .unwrap();
        gpu.esperar().unwrap();
        let estado = gpu.avisos();
        println!("estado: {estado:#?}");
        // O shader lê uma imagem que está como destino de desenho: só a validação na placa vê.
        gpu.enviar(|l| transicao(l, &fonte, D3D12_RESOURCE_STATE_COMMON, ALVO))
            .unwrap();
        let mut painter = Painter::new(&gpu.device, &gpu.queue, formato).unwrap();
        let desenho = (&fonte, Part::Whole, None);
        let vista = over((64, 64), 0.0);
        painter
            .draw(
                desenho,
                &vista,
                InputColor::Linear,
                200.0,
                &destino,
                (64, 64),
            )
            .unwrap();
        drop(painter);
        gpu.esperar().unwrap();
        let shader = gpu.avisos();
        println!("shader: {shader:#?}");
        // Uma textura solta com a placa ainda por usar.
        // SAFETY: device e fila vivos.
        let porta: ID3D12Fence = unsafe {
            let porta = gpu.device.CreateFence(0, D3D12_FENCE_FLAG_NONE).unwrap();
            gpu.queue.Wait(&porta, 1).unwrap();
            porta
        };
        let solta = alvo(&gpu, (64, 64));
        gpu.enviar(|l| transicao(l, &solta, ALVO, D3D12_RESOURCE_STATE_COPY_SOURCE))
            .unwrap();
        drop(solta);
        // SAFETY: cerca viva.
        unsafe { porta.Signal(1) }.unwrap();
        gpu.esperar().unwrap();
        let vida = gpu.avisos();
        println!("vida: {vida:#?}");
        assert!(!estado.is_empty() && !shader.is_empty() && !vida.is_empty());
    }

    #[test]
    fn um_marcador_na_beira_nao_vira_risco() {
        let _vez = UM_POR_VEZ.lock().unwrap_or_else(|e| e.into_inner());
        let mut gpu = Gpu::nova(None, false).unwrap();
        let azul = faixas(&mut gpu, (64, 64), [[0.0, 0.0, 1.0, 1.0]; 2]);
        // 8 de 256 pontos, encostado no alto do painel.
        let vermelho = [1.0, 0.0, 0.0, 1.0];
        let camada = recorte(
            &mut gpu,
            (256, 256),
            [vermelho, [0.0; 4]],
            [124, 0, 132, 20],
        );
        let tamanho = (200, 200);
        let formato = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
        let mut painter = Painter::new(&gpu.device, &gpu.queue, formato).unwrap();
        let alvo = alvo(&gpu, tamanho);
        let desenho = (&azul, Part::Whole, Some(&camada));
        let vista = over(tamanho, 0.0);
        painter
            .draw(desenho, &vista, InputColor::Linear, 200.0, &alvo, tamanho)
            .unwrap();
        let rgba = gpu.ler(&alvo, false).unwrap();
        let ponto = |x: usize, y: usize| &rgba[(y * 200 + x) * 4..][..3];
        assert_eq!(ponto(100, 22), [255, 0, 0]);
        for y in 0..12 {
            for x in 0..200 {
                assert_eq!(ponto(x, y), [0, 0, 255], "({x}, {y})");
            }
        }
        drop(painter);
    }

    #[test]
    fn a_janela_do_pulso_vai_ate_o_fim_do_que_mostra() {
        let _vez = UM_POR_VEZ.lock().unwrap_or_else(|e| e.into_inner());
        let mut gpu = Gpu::nova(None, false).unwrap();
        let fundo = faixas(&mut gpu, (64, 64), [[1.0; 4]; 2]);
        let (vermelho, nada) = ([1.0, 0.0, 0.0, 1.0], [0.0; 4]);
        let tamanho = (200, 200);
        let mut painter =
            Painter::new(&gpu.device, &gpu.queue, DXGI_FORMAT_R8G8B8A8_UNORM_SRGB).unwrap();
        let vista = Over {
            panel: [0.0; 4],
            // O mostrador do tamanho da vista.
            dial: [
                [0.5, 0.0, 0.5, 1.0],
                [0.0, -0.5, 0.5, 1.0],
                [0.0, 0.0, 1.0, 1.0],
            ],
            patches: crate::wrist::packed(&[crate::wrist::Patch {
                name: "tudo",
                taps: &[],
                from: [0.0, 0.0, 1.0, 1.0],
                to: [0.1, 0.1, 0.8, 0.8],
                flush: true,
                over: &[],
            }]),
            ..over(tamanho, 0.0)
        };
        // Até onde a camada tem algo, e a última linha escurecida pela janela.
        for (ate, fim, certa) in [(200, 0.9, 186), (100, 0.5, 106), (0, 0.0, 0)] {
            let camada = recorte(&mut gpu, (200, 200), [vermelho, nada], [120, 0, 200, ate]);
            let alvo = alvo(&gpu, tamanho);
            let vista = Over {
                used: [fim, 0.6],
                ..vista
            };
            painter
                .draw(
                    (&fundo, Part::Whole, Some(&camada)),
                    &vista,
                    InputColor::Linear,
                    200.0,
                    &alvo,
                    tamanho,
                )
                .unwrap();
            let rgba = gpu.ler(&alvo, false).unwrap();
            let escuras = (0..200).filter(|y| rgba[(y * 200 + 10) * 4] < 240).count();
            let fim = (0..200).rev().find(|y| rgba[(y * 200 + 10) * 4] < 240);
            assert!(
                fim.unwrap_or(0).abs_diff(certa) <= 4,
                "{ate}: {fim:?}, {escuras}"
            );
            // O que o jogo pôs na direita começa na esquerda do lugar, em 20.
            let cheios = |x: usize| rgba[(30 * 200 + x) * 4 + 1] < 20;
            assert_eq!((cheios(28), cheios(120)), (ate > 0, false), "{ate}");
        }
        drop(painter);
    }

    /// A folha nossa só aparece no lugar dela, e não depende do que há na camada do jogo.
    #[test]
    fn a_folha_nossa_aparece_no_lugar_dela_do_mostrador() {
        let _vez = UM_POR_VEZ.lock().unwrap_or_else(|e| e.into_inner());
        let mut gpu = Gpu::nova(None, false).unwrap();
        let fundo = faixas(&mut gpu, (64, 64), [[0.0, 0.0, 0.0, 1.0]; 2]);
        let camada = faixas(&mut gpu, (64, 64), [[0.0; 4]; 2]);
        let folha = faixas(&mut gpu, (64, 64), [[1.0, 0.0, 0.0, 1.0]; 2]);
        let tamanho = (200, 200);
        let mut painter =
            Painter::new(&gpu.device, &gpu.queue, DXGI_FORMAT_R8G8B8A8_UNORM_SRGB).unwrap();
        // Também com os dois olhos na mesma camada, um em cima do outro.
        for half in [0.0, 1.0, 2.0] {
            let vista = Over {
                panel: [0.0; 4],
                dial: [
                    [0.5, 0.0, 0.5, 1.0],
                    [0.0, -0.5, 0.5, 1.0],
                    [0.0, 0.0, 1.0, 0.0],
                ],
                patches: crate::wrist::packed(&[crate::wrist::Patch {
                    name: "nosso",
                    taps: &[],
                    from: [0.0; 4],
                    to: [0.2, 0.6, 0.6, 0.2],
                    flush: false,
                    over: &[],
                }]),
                used: [0.8, 0.0],
                ..over(tamanho, half)
            };
            for tem in [true, false] {
                painter.strip = tem.then(|| folha.clone());
                let alvo = alvo(&gpu, tamanho);
                painter
                    .draw(
                        (&fundo, Part::Whole, Some(&camada)),
                        &vista,
                        InputColor::Linear,
                        200.0,
                        &alvo,
                        tamanho,
                    )
                    .unwrap();
                let rgba = gpu.ler(&alvo, false).unwrap();
                let vermelho = |x: usize, y: usize| rgba[(y * 200 + x) * 4] > 200;
                assert_eq!(vermelho(100, 140), tem, "{half}");
                assert_eq!(vermelho(50, 125) && vermelho(150, 155), tem, "{half}");
                assert!(!vermelho(100, 100) && !vermelho(20, 140) && !vermelho(180, 140));
            }
        }
        drop(painter);
    }

    /// As letras do holograma aparecem de dia e de noite. Com `MB_VR_PNG`, grava as duas vistas.
    #[test]
    fn as_armas_do_holograma_se_leem_no_claro_e_no_escuro() {
        let _vez = UM_POR_VEZ.lock().unwrap_or_else(|e| e.into_inner());
        let mut gpu = Gpu::nova(None, false).unwrap();
        let arma = |name: &str, mark| {
            Some(crate::wrist::Slot {
                name: name.into(),
                mark,
                ..Default::default()
            })
        };
        let armas = [
            arma("Arma branca", "quadril E"),
            arma("Pistola", "quadril D"),
            arma("Arma longa", "ombro D"),
        ];
        let folha = crate::sheet::sheet_of(&gpu.device, &gpu.queue, &armas);
        let camada = faixas(&mut gpu, (64, 64), [[0.0; 4]; 2]);
        let tamanho = (800, 800);
        let mut painter =
            Painter::new(&gpu.device, &gpu.queue, DXGI_FORMAT_R8G8B8A8_UNORM_SRGB).unwrap();
        painter.strip = Some(folha);
        painter.glow.hologram = 1.5;
        for (nome, luz) in [("claro", 0.8), ("escuro", 0.002)] {
            let fundo = faixas(&mut gpu, (64, 64), [[luz, luz, luz, 1.0]; 2]);
            let vista = Over {
                panel: [0.0; 4],
                dial: [
                    [0.5, 0.0, 0.5, 1.0],
                    [0.0, -0.5, 0.5, 1.0],
                    [0.0, 0.0, 1.0, 0.0],
                ],
                patches: crate::wrist::packed(&[crate::wrist::Patch {
                    name: "nosso",
                    taps: &[],
                    from: [0.0; 4],
                    to: [0.037, 0.4, 0.925, 0.1],
                    flush: false,
                    over: &[],
                }]),
                used: [0.9, 0.0],
                ..over(tamanho, 0.0)
            };
            let alvo = alvo(&gpu, tamanho);
            painter
                .draw(
                    (&fundo, Part::Whole, Some(&camada)),
                    &vista,
                    InputColor::Linear,
                    200.0,
                    &alvo,
                    tamanho,
                )
                .unwrap();
            let rgba = gpu.ler(&alvo, false).unwrap();
            if let Some(dir) = std::env::var_os("MB_VR_PNG") {
                let onde = std::path::Path::new(&dir).join(format!("holograma-{nome}.png"));
                mb_vr::png::write_rgb(&onde, tamanho.0, tamanho.1, &rgba).unwrap();
            }
            let brilho = |x: usize, y: usize| {
                let ponto = &rgba[(y * 800 + x) * 4..][..3];
                let linear = |v: u8| (f32::from(v) / 255.0).powf(2.2);
                0.21 * linear(ponto[0]) + 0.72 * linear(ponto[1]) + 0.07 * linear(ponto[2])
            };
            // O nome e o lugar da arma do meio, por dentro da moldura dela.
            for linhas in [326..356, 364..394] {
                let mut tudo: Vec<f32> = linhas
                    .flat_map(|y| (290..510).map(move |x| (x, y)))
                    .map(|(x, y)| brilho(x, y))
                    .collect();
                tudo.sort_by(f32::total_cmp);
                let (atras, letra) = (tudo[tudo.len() / 4], tudo[tudo.len() * 99 / 100]);
                let contraste = (letra + 0.05) / (atras + 0.05);
                println!("{nome}: contraste {contraste:.1}");
                assert!(contraste > 4.5, "{nome}: {contraste}");
            }
        }
        drop(painter);
    }

    #[test]
    fn um_aviso_na_camada_e_visto_no_lugar_dele() {
        let _vez = UM_POR_VEZ.lock().unwrap_or_else(|e| e.into_inner());
        avisos_vistos(&mut Gpu::nova(None, false).unwrap());
    }

    /// Desenha com um aviso num dos dois lugares olhados, até a resposta chegar.
    fn avisos_vistos(gpu: &mut Gpu) {
        let fundo = faixas(gpu, (64, 64), [[1.0; 4]; 2]);
        let (cheio, nada) = ([1.0, 0.0, 0.0, 1.0], [0.0; 4]);
        let camada = recorte(gpu, (400, 200), [cheio, nada], [20, 20, 180, 90]);
        let mut painter =
            Painter::new(&gpu.device, &gpu.queue, DXGI_FORMAT_R8G8B8A8_UNORM_SRGB).unwrap();
        painter
            .news
            .watch(vec![[0.0, 0.0, 0.5, 0.5], [0.5, 0.5, 0.5, 0.5]]);
        let alvo = alvo(gpu, (64, 64));
        let mut visto = None;
        for _ in 0..20 {
            painter
                .draw(
                    (&fundo, Part::Whole, Some(&camada)),
                    &over((64, 64), 0.0),
                    InputColor::Linear,
                    200.0,
                    &alvo,
                    (64, 64),
                )
                .unwrap();
            assert!(gpu::wait(&painter.fence, painter.sent, WAIT_MS));
            visto = painter.news.take();
            if visto.is_some() {
                break;
            }
        }
        let visto: Option<Vec<_>> = visto.map(|v| v.iter().map(|f| f.notice).collect());
        assert_eq!(visto, Some(vec![true, false]));
        drop(painter);
    }

    #[test]
    fn a_luneta_amplia_so_dentro_do_vidro_e_o_ponto_mirado_fica_parado() {
        let _vez = UM_POR_VEZ.lock().unwrap_or_else(|e| e.into_inner());
        let mut gpu = Gpu::nova(None, false).unwrap();
        let (vermelho, azul) = ([1.0, 0.0, 0.0, 1.0], [0.0, 0.0, 1.0, 1.0]);
        // Um quadrado de 20 pontos no ponto mirado, um pouco ao lado do meio do vidro.
        let fundo = recorte(&mut gpu, (200, 200), [vermelho, azul], [100, 90, 120, 110]);
        let tamanho = (200, 200);
        let formato = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
        let mut painter = Painter::new(&gpu.device, &gpu.queue, formato).unwrap();
        let mut largura = |zoom: f32, clear: f32| {
            let alvo = alvo(&gpu, tamanho);
            let vista = Over {
                panel: [0.0; 4],
                glass: [0.0, 0.0, 0.5, zoom],
                aimed: [0.1, 0.0, clear],
                flat: 1.0,
                ..over(tamanho, 0.0)
            };
            let desenho = (&fundo, Part::Whole, None);
            painter
                .draw(desenho, &vista, InputColor::Linear, 200.0, &alvo, tamanho)
                .unwrap();
            let rgba = gpu.ler(&alvo, false).unwrap();
            let ponto = |x: usize, y: usize| &rgba[(y * 200 + x) * 4..][..3];
            assert_eq!(ponto(110, 100), [255, 0, 0], "o ponto mirado");
            assert_eq!(ponto(20, 100), [0, 0, 255], "fora do vidro");
            let linha: Vec<usize> = (0..200).filter(|&x| ponto(x, 100)[0] > 128).collect();
            (linha[0], linha.len())
        };
        assert_eq!(largura(0.0, 0.0), (100, 20));
        assert_eq!(largura(2.0, 0.0), (100, 20));
        let (de, pontos) = largura(2.0, 1.0);
        assert!(
            (89..=91).contains(&de) && (39..=41).contains(&pontos),
            "{de} {pontos}"
        );
        let (de, pontos) = largura(3.0, 1.0);
        assert!(
            (78..=81).contains(&de) && (59..=63).contains(&pontos),
            "{de} {pontos}"
        );
        drop(painter);
    }

    #[test]
    fn o_ponto_da_mira_aparece_sem_luneta() {
        let _vez = UM_POR_VEZ.lock().unwrap_or_else(|e| e.into_inner());
        let mut gpu = Gpu::nova(None, false).unwrap();
        let azul = [0.0, 0.0, 1.0, 1.0];
        let tamanho = (200, 200);
        let fundo = faixas(&mut gpu, tamanho, [azul; 2]);
        let formato = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
        let mut painter = Painter::new(&gpu.device, &gpu.queue, formato).unwrap();
        let alvo = alvo(&gpu, tamanho);
        let vista = Over {
            panel: [0.0; 4],
            glass: [0.0, 0.0, 0.05, 0.0],
            aimed: [0.1, 0.0, 0.0],
            dot: 1.0,
            ..over(tamanho, 0.0)
        };
        let desenho = (&fundo, Part::Whole, None);
        painter
            .draw(desenho, &vista, InputColor::Linear, 200.0, &alvo, tamanho)
            .unwrap();
        let rgba = gpu.ler(&alvo, false).unwrap();
        let ponto = |x: usize, y: usize| &rgba[(y * 200 + x) * 4..][..3];
        assert!(ponto(110, 100)[0] > 200 && ponto(110, 100)[2] < 80);
        assert_eq!(ponto(90, 100), [0, 0, 255], "fora do ponto");
        assert_eq!(ponto(130, 100), [0, 0, 255], "fora do ponto");
        drop(painter);
    }

    /// `cargo test --release -p mb-vr-d3d12 --lib -- --ignored --nocapture custo`, com o jogo fechado.
    #[test]
    #[ignore = "mede a placa"]
    fn custo_da_camada_no_tamanho_do_headset() {
        let _vez = UM_POR_VEZ.lock().unwrap_or_else(|e| e.into_inner());
        let mut gpu = Gpu::nova(None, false).unwrap();
        let fundo = faixas(&mut gpu, (2560, 1440), [[0.2, 0.3, 0.4, 1.0]; 2]);
        let camada = faixas(&mut gpu, (2560, 2880), [[0.1, 0.1, 0.1, 0.3]; 2]);
        let formato = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
        let inteiro = (2064, 2208);
        // Camada; pedaços fora da tela; mostrador à vista; avisos olhados.
        for (nome, tamanho, half, pedacos, visto, avisos) in [
            (
                "sem camada, tamanho do jogo",
                (1280, 1440),
                None,
                false,
                false,
                false,
            ),
            (
                "sem camada, tamanho do headset",
                inteiro,
                None,
                false,
                false,
                false,
            ),
            ("camada por olho", inteiro, Some(()), false, false, false),
            (
                "e os pedaços fora da tela",
                inteiro,
                Some(()),
                true,
                false,
                false,
            ),
            ("e os avisos olhados", inteiro, Some(()), true, false, true),
            (
                "e o holograma à vista",
                inteiro,
                Some(()),
                true,
                true,
                false,
            ),
        ] {
            let alvo = alvo(&gpu, tamanho);
            let mut painter = Painter::new(&gpu.device, &gpu.queue, formato).unwrap();
            if avisos {
                painter
                    .news
                    .watch(vec![[0.0, 0.0, 1.0, 1.0], [0.0, 0.1, 0.25, 0.2]]);
            }
            painter.glow.hologram = f32::from(u8::from(visto)) * 1.5;
            let quadros = 400;
            let inicio = std::time::Instant::now();
            for i in 0..quadros * 2 {
                let mut o = over(tamanho, (i % 2 + 1) as f32);
                if half.is_none() {
                    o.panel = [0.0; 4];
                }
                if pedacos {
                    let pedaco = |i: usize| crate::wrist::Patch {
                        name: "um",
                        taps: &[],
                        from: [0.2 * i as f32, 0.1, 0.19, 0.2],
                        to: [0.0, 0.2 * i as f32, 1.0, 0.19],
                        flush: i == 4,
                        over: &[],
                    };
                    o.patches = crate::wrist::packed(&[0, 1, 2, 3, 4].map(pedaco));
                    // Um quinto da vista.
                    o.dial = [
                        [2.5, 0.0, 0.5, f32::from(u8::from(visto))],
                        [0.0, -2.5, 0.5, 1.0],
                        [0.0, 0.0, 1.0, 5.0],
                    ];
                    o.used = [1.0, 0.0];
                }
                painter
                    .draw(
                        (
                            &fundo,
                            [Part::LeftHalf, Part::RightHalf][i % 2],
                            half.map(|()| &camada),
                        ),
                        &o,
                        InputColor::Linear,
                        200.0,
                        &alvo,
                        tamanho,
                    )
                    .unwrap();
            }
            drop(painter);
            println!(
                "{nome}: {:.3} ms por quadro (dois olhos)",
                inicio.elapsed().as_secs_f64() * 1e3 / quadros as f64
            );
        }
    }
}
