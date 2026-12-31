//! Um jogo de mentira em D3D12: janela escondida, uma thread que desenha e apresenta, e outras enviando trabalho para
//! outras filas ao mesmo tempo. Qualquer erro do Direct3D que ele veja fica anotado: num jogo real seria uma queda.

use std::sync::atomic::{AtomicBool, AtomicU64, Ordering::*};
use std::sync::{Arc, Mutex, mpsc};
use std::thread::JoinHandle;
use std::time::{Duration, Instant};

use mb_vr_d3d12::stereo::Shot;
use windows::Win32::Foundation::{HWND, RECT};
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Dxgi::*;
use windows::Win32::UI::WindowsAndMessaging::*;
use windows::core::{Interface, Result, w};

use crate::gpu::{Gpu, transicao};

const BUFFERS: u32 = 3;
pub const PQ: DXGI_COLOR_SPACE_TYPE = DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020;

/// Cores dos quatro quadrantes, no formato da swapchain: em cima à esquerda, em cima à direita, embaixo à esquerda,
/// embaixo à direita.
pub type Cena = [[f32; 3]; 4];

pub const CORES: Cena = [
    [1.0, 0.0, 0.0],
    [0.0, 1.0, 0.0],
    [0.0, 0.0, 1.0],
    [0.5, 0.25, 0.75],
];

/// O que o jogo desenha no quadro `n`, e o que ele diz da imagem. Um teste por vez.
pub type Roteiro = Box<dyn FnMut(u64) -> (Option<Shot>, Cena) + Send>;
pub static ROTEIRO: Mutex<Option<Roteiro>> = Mutex::new(None);
/// A fila da imagem, para quem desenha por cima dela.
pub static FILA: Mutex<Option<ID3D12CommandQueue>> = Mutex::new(None);
/// De quanto em quanto tempo sai um quadro, em microssegundos. 0 = perto de 200 por segundo, sem ocupar a máquina.
pub static RITMO: AtomicU64 = AtomicU64::new(0);
/// Como foi feita a imagem que está sendo apresentada.
pub static FEITA: Mutex<Option<Shot>> = Mutex::new(None);

#[derive(Debug, Clone, Copy)]
pub struct Video {
    pub tamanho: (u32, u32),
    pub formato: DXGI_FORMAT,
    pub cor: Option<DXGI_COLOR_SPACE_TYPE>,
    pub cena: Cena,
}

impl Default for Video {
    fn default() -> Self {
        Self {
            tamanho: (640, 360),
            formato: DXGI_FORMAT_R8G8B8A8_UNORM,
            cor: None,
            cena: CORES,
        }
    }
}

pub enum Pedido {
    /// `ResizeBuffers`.
    Mudar(Video),
    /// `ResizeBuffers1`, com a lista de filas.
    Mudar1(Video),
    /// Solta a swapchain e cria outra.
    Recriar(Video),
    /// Para de apresentar, como num carregamento.
    Pausar(bool),
}

pub struct Jogo {
    pub device: ID3D12Device,
    pub quadros: Arc<AtomicU64>,
    /// Maior tempo entre dois quadros, em microssegundos.
    pub pior: Arc<AtomicU64>,
    pub erros: Arc<Mutex<Vec<String>>>,
    pedidos: mpsc::Sender<(Pedido, mpsc::Sender<()>)>,
    parar: Arc<AtomicBool>,
    threads: Vec<JoinHandle<()>>,
}

impl Jogo {
    /// Só volta depois do primeiro quadro.
    pub fn abrir(video: Video) -> Self {
        let device = Gpu::nova(None, false).unwrap().device.clone();
        let (quadros, pior) = (Arc::new(AtomicU64::new(0)), Arc::new(AtomicU64::new(0)));
        let (erros, parar) = (
            Arc::new(Mutex::new(Vec::new())),
            Arc::new(AtomicBool::new(false)),
        );
        let (pedidos, chegada) = mpsc::channel();
        let desenho = {
            let (device, quadros, pior) = (device.clone(), quadros.clone(), pior.clone());
            let (erros, parar) = (erros.clone(), parar.clone());
            std::thread::spawn(move || {
                let r = Desenho::novo(device, video)
                    .and_then(|mut d| d.rodar(&parar, &quadros, &pior, &chegada));
                if let Err(e) = r {
                    erros.lock().unwrap().push(e.to_string());
                }
            })
        };
        let mut threads = vec![desenho];
        for tipo in [D3D12_COMMAND_LIST_TYPE_DIRECT, D3D12_COMMAND_LIST_TYPE_COPY] {
            let (device, erros, parar) = (device.clone(), erros.clone(), parar.clone());
            threads.push(std::thread::spawn(move || {
                if let Err(e) = ocupar(&device, tipo, &parar) {
                    erros.lock().unwrap().push(format!("thread extra: {e}"));
                }
            }));
        }
        let jogo = Self {
            device,
            quadros,
            pior,
            erros,
            pedidos,
            parar,
            threads,
        };
        jogo.andar(1);
        jogo
    }

    /// Espera o pedido ser atendido.
    pub fn pedir(&self, pedido: Pedido) {
        let (pronto, espera) = mpsc::channel();
        self.pedidos.send((pedido, pronto)).unwrap();
        espera
            .recv_timeout(crate::apoio::prazo(10))
            .unwrap_or_else(|_| panic!("o jogo parou: {:?}", self.erros.lock().unwrap()));
    }

    /// Espera mais `n` quadros do jogo.
    pub fn andar(&self, n: u64) {
        let ate = self.quadros.load(SeqCst) + n;
        let prazo = Instant::now() + crate::apoio::prazo(10);
        while self.quadros.load(SeqCst) < ate {
            assert!(
                Instant::now() < prazo && self.erros.lock().unwrap().is_empty(),
                "o jogo parou: {:?}",
                self.erros.lock().unwrap()
            );
            std::thread::sleep(Duration::from_millis(1));
        }
    }

    pub fn conferir(&self) {
        assert!(
            self.erros.lock().unwrap().is_empty(),
            "{:?}",
            self.erros.lock().unwrap()
        );
        self.andar(3);
    }
}

impl Drop for Jogo {
    fn drop(&mut self) {
        self.parar.store(true, SeqCst);
        for t in self.threads.drain(..) {
            let _ = t.join();
        }
    }
}

/// Espera a fila esvaziar.
fn esvaziar(fila: &ID3D12CommandQueue, fence: &ID3D12Fence, valor: &mut u64) -> Result<()> {
    *valor += 1;
    // SAFETY: objetos vivos; com evento nulo a chamada só volta quando a GPU chega lá.
    unsafe {
        fila.Signal(fence, *valor)?;
        fence.SetEventOnCompletion(*valor, Default::default())
    }
}

/// Envia listas vazias sem parar: filas que não são a da imagem, para a busca não se confundir.
fn ocupar(device: &ID3D12Device, tipo: D3D12_COMMAND_LIST_TYPE, parar: &AtomicBool) -> Result<()> {
    // SAFETY: objetos criados e usados só aqui; a GPU termina antes de cada `Reset`.
    unsafe {
        let fila: ID3D12CommandQueue = device.CreateCommandQueue(&D3D12_COMMAND_QUEUE_DESC {
            Type: tipo,
            ..Default::default()
        })?;
        let alocador: ID3D12CommandAllocator = device.CreateCommandAllocator(tipo)?;
        let lista: ID3D12GraphicsCommandList =
            device.CreateCommandList(0, tipo, &alocador, None)?;
        lista.Close()?;
        let fence: ID3D12Fence = device.CreateFence(0, D3D12_FENCE_FLAG_NONE)?;
        let mut valor = 0;
        while !parar.load(SeqCst) {
            alocador.Reset()?;
            lista.Reset(&alocador, None)?;
            lista.Close()?;
            fila.ExecuteCommandLists(&[Some(lista.cast()?)]);
            esvaziar(&fila, &fence, &mut valor)?;
            std::thread::sleep(Duration::from_millis(1));
        }
    }
    Ok(())
}

struct Desenho {
    device: ID3D12Device,
    janela: HWND,
    fila: ID3D12CommandQueue,
    /// Usada depois da outra em todo quadro: quem escolher "a última" erra.
    isca: ID3D12CommandQueue,
    swapchain: Option<IDXGISwapChain3>,
    video: Video,
    vistas: ID3D12DescriptorHeap,
    alocador: ID3D12CommandAllocator,
    lista: ID3D12GraphicsCommandList,
    fence: ID3D12Fence,
    valor: u64,
    numero: u64,
}

impl Desenho {
    fn novo(device: ID3D12Device, video: Video) -> Result<Self> {
        // SAFETY: criação comum; cada objeto é conferido.
        unsafe {
            let fila = || {
                device.CreateCommandQueue::<ID3D12CommandQueue>(&D3D12_COMMAND_QUEUE_DESC {
                    Type: D3D12_COMMAND_LIST_TYPE_DIRECT,
                    ..Default::default()
                })
            };
            let alocador: ID3D12CommandAllocator =
                device.CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT)?;
            let lista: ID3D12GraphicsCommandList =
                device.CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, &alocador, None)?;
            lista.Close()?;
            // O DXGI mostra a janela sozinho. Fora da tela, sem foco e sem botão na barra, ela não atrapalha ninguém.
            let janela = CreateWindowExW(
                WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW,
                w!("STATIC"),
                w!("jogo de mentira"),
                WS_POPUP,
                -32000,
                -32000,
                320,
                200,
                None,
                None,
                None,
                None,
            )?;
            let mut d = Self {
                fila: fila()?,
                isca: fila()?,
                janela,
                swapchain: None,
                video,
                vistas: device.CreateDescriptorHeap(&D3D12_DESCRIPTOR_HEAP_DESC {
                    Type: D3D12_DESCRIPTOR_HEAP_TYPE_RTV,
                    NumDescriptors: 1,
                    ..Default::default()
                })?,
                alocador,
                lista,
                fence: device.CreateFence(0, D3D12_FENCE_FLAG_NONE)?,
                valor: 0,
                numero: 0,
                device,
            };
            d.criar(video)?;
            Ok(d)
        }
    }

    fn criar(&mut self, video: Video) -> Result<()> {
        // SAFETY: a fila está vazia e a swapchain anterior já foi solta: o DXGI só aceita uma por janela.
        unsafe {
            let fabrica: IDXGIFactory2 = CreateDXGIFactory2(DXGI_CREATE_FACTORY_FLAGS(0))?;
            let s = fabrica.CreateSwapChainForHwnd(
                &self.fila,
                self.janela,
                &DXGI_SWAP_CHAIN_DESC1 {
                    Width: video.tamanho.0,
                    Height: video.tamanho.1,
                    Format: video.formato,
                    SampleDesc: DXGI_SAMPLE_DESC {
                        Count: 1,
                        Quality: 0,
                    },
                    BufferUsage: DXGI_USAGE_RENDER_TARGET_OUTPUT,
                    BufferCount: BUFFERS,
                    SwapEffect: DXGI_SWAP_EFFECT_FLIP_DISCARD,
                    ..Default::default()
                },
                None,
                None::<&IDXGIOutput>,
            )?;
            self.swapchain = Some(s.cast()?);
            *FILA.lock().unwrap() = Some(self.fila.clone());
        }
        self.trocar_video(video)
    }

    fn trocar_video(&mut self, video: Video) -> Result<()> {
        self.video = video;
        if let (Some(cor), Some(s)) = (video.cor, &self.swapchain) {
            // SAFETY: swapchain viva.
            unsafe { s.SetColorSpace1(cor) }?;
        }
        Ok(())
    }

    fn atender(&mut self, pedido: Pedido, pausado: &mut bool) -> Result<()> {
        esvaziar(&self.fila, &self.fence, &mut self.valor)?;
        // SAFETY: a fila está vazia, e nenhum buffer está preso por nós.
        unsafe {
            match pedido {
                Pedido::Pausar(p) => *pausado = p,
                Pedido::Mudar(v) => {
                    let s = self.swapchain.as_ref().unwrap();
                    let (w, h) = v.tamanho;
                    s.ResizeBuffers(BUFFERS, w, h, v.formato, DXGI_SWAP_CHAIN_FLAG(0))?;
                    self.trocar_video(v)?;
                }
                Pedido::Mudar1(v) => {
                    let s = self.swapchain.as_ref().unwrap();
                    let (w, h) = v.tamanho;
                    let filas = [const { None }; BUFFERS as usize]
                        .map(|_: Option<()>| Some(self.fila.cast().unwrap()));
                    s.ResizeBuffers1(
                        BUFFERS,
                        w,
                        h,
                        v.formato,
                        DXGI_SWAP_CHAIN_FLAG(0),
                        [1; BUFFERS as usize].as_ptr(),
                        filas.as_ptr(),
                    )?;
                    self.trocar_video(v)?;
                }
                Pedido::Recriar(v) => {
                    self.swapchain = None;
                    self.criar(v)?;
                }
            }
        }
        Ok(())
    }

    fn rodar(
        &mut self,
        parar: &AtomicBool,
        quadros: &AtomicU64,
        pior: &AtomicU64,
        pedidos: &mpsc::Receiver<(Pedido, mpsc::Sender<()>)>,
    ) -> Result<()> {
        let mut pausado = false;
        let mut ultimo = Instant::now();
        let mut proximo = ultimo;
        while !parar.load(SeqCst) {
            if let Ok((pedido, pronto)) = pedidos.try_recv() {
                self.atender(pedido, &mut pausado)?;
                let _ = pronto.send(());
                ultimo = Instant::now();
            }
            if !pausado {
                self.quadro()?;
                pior.fetch_max(ultimo.elapsed().as_micros() as u64, SeqCst);
                ultimo = Instant::now();
                quadros.fetch_add(1, SeqCst);
            }
            match RITMO.load(SeqCst) {
                0 => std::thread::sleep(Duration::from_millis(4)),
                cada => {
                    proximo = (proximo + Duration::from_micros(cada)).max(Instant::now());
                    while Instant::now() < proximo {
                        std::thread::yield_now();
                    }
                }
            }
        }
        esvaziar(&self.fila, &self.fence, &mut self.valor)
    }

    fn quadro(&mut self) -> Result<()> {
        // A GPU terminou o quadro anterior: um alocador basta.
        esvaziar(&self.fila, &self.fence, &mut self.valor)?;
        self.numero += 1;
        let (feita, cena) = match &mut *ROTEIRO.lock().unwrap() {
            Some(roteiro) => roteiro(self.numero),
            None => (None, self.video.cena),
        };
        *FEITA.lock().unwrap() = feita;
        let s = self.swapchain.as_ref().unwrap();
        let (w, h) = (self.video.tamanho.0 as i32, self.video.tamanho.1 as i32);
        // SAFETY: objetos deste quadro, vivos até a GPU terminar (próxima chamada).
        unsafe {
            let buffer: ID3D12Resource = s.GetBuffer(s.GetCurrentBackBufferIndex())?;
            let vista = self.vistas.GetCPUDescriptorHandleForHeapStart();
            self.device.CreateRenderTargetView(&buffer, None, vista);
            self.alocador.Reset()?;
            self.lista.Reset(&self.alocador, None)?;
            let (pronto, alvo) = (
                D3D12_RESOURCE_STATE_PRESENT,
                D3D12_RESOURCE_STATE_RENDER_TARGET,
            );
            transicao(&self.lista, &buffer, pronto, alvo);
            for (i, c) in cena.iter().enumerate() {
                let (x, y) = ((i as i32 % 2) * w / 2, (i as i32 / 2) * h / 2);
                let area = RECT {
                    left: x,
                    top: y,
                    right: x + w / 2,
                    bottom: y + h / 2,
                };
                let cor = [c[0], c[1], c[2], 0.0];
                self.lista.ClearRenderTargetView(vista, &cor, Some(&[area]));
            }
            transicao(&self.lista, &buffer, alvo, pronto);
            self.lista.Close()?;
            self.fila.ExecuteCommandLists(&[Some(self.lista.cast()?)]);
            self.isca.ExecuteCommandLists(&[]);
            s.Present(0, DXGI_PRESENT(0)).ok()
        }
    }
}

impl Drop for Desenho {
    fn drop(&mut self) {
        // Como um jogo de verdade: a placa termina antes de a fila acabar.
        for fila in [&self.fila, &self.isca] {
            let _ = esvaziar(fila, &self.fence, &mut self.valor);
        }
        *FILA.lock().unwrap() = None;
        self.swapchain = None;
        // SAFETY: janela criada por esta mesma thread.
        let _ = unsafe { DestroyWindow(self.janela) };
    }
}

/// Vetores de quem está parado, em `COMMON`.
pub fn vetores(device: &ID3D12Device, tamanho: (u32, u32)) -> ID3D12Resource {
    pintada(device, tamanho, DXGI_FORMAT_R16G16_FLOAT, [[0.0; 4]; 2])
}

/// Uma profundidade igual em todos os pontos, em `COMMON`.
pub fn profundidade(device: &ID3D12Device, tamanho: (u32, u32), valor: f32) -> ID3D12Resource {
    pintada(device, tamanho, DXGI_FORMAT_R32_FLOAT, [[valor; 4]; 2])
}

/// Um HUD: a metade esquerda e a direita, com alfa.
pub fn camada(device: &ID3D12Device, cores: [[f32; 4]; 2]) -> ID3D12Resource {
    pintada(device, (400, 200), DXGI_FORMAT_R8G8B8A8_UNORM_SRGB, cores)
}

/// Uma textura com uma cor em cada metade, em `COMMON`.
fn pintada(
    device: &ID3D12Device,
    tamanho: (u32, u32),
    formato: DXGI_FORMAT,
    cores: [[f32; 4]; 2],
) -> ID3D12Resource {
    let mut gpu = Gpu::nova(None, false).unwrap();
    assert_eq!(gpu.device.as_raw(), device.as_raw(), "um device por placa");
    let alvo = D3D12_RESOURCE_STATE_RENDER_TARGET;
    let marcas = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
    let textura = gpu.textura(tamanho, formato, marcas, alvo, None).unwrap();
    let vistas = gpu.descritores(D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1).unwrap();
    let metade = windows::Win32::Foundation::RECT {
        left: 0,
        top: 0,
        right: tamanho.0 as i32 / 2,
        bottom: tamanho.1 as i32,
    };
    // SAFETY: objetos vivos até `esperar`.
    unsafe {
        let vista = vistas.GetCPUDescriptorHandleForHeapStart();
        gpu.device.CreateRenderTargetView(&textura, None, vista);
        gpu.enviar(|l| {
            l.ClearRenderTargetView(vista, &cores[1], None);
            l.ClearRenderTargetView(vista, &cores[0], Some(&[metade]));
            transicao(l, &textura, alvo, D3D12_RESOURCE_STATE_COMMON);
        })
        .unwrap();
    }
    gpu.esperar().unwrap();
    textura
}
