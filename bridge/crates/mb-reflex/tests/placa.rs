//! Um jogo de mentira, sem janela, com a placa no limite: a espera na fila tem de cair sem perder velocidade.
//!
//! Precisa de uma placa NVIDIA: `cargo test --release -p mb-reflex -- --ignored --test-threads=1`.

#![cfg(all(windows, target_arch = "x86_64"))]

use std::sync::mpsc::channel;
use std::sync::{Mutex, PoisonError};
use std::time::{Duration, Instant};

use mb_reflex::driver::Marker;
use mb_reflex::service::{self, Place};
use mb_reflex::{Gpu, Mode};
use windows::Win32::Foundation::{HANDLE, HMODULE};
use windows::Win32::Graphics::Direct3D::*;
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Dxgi::*;
use windows::Win32::System::Threading::{CreateEventW, WaitForSingleObject};
use windows::core::{IUnknown, Interface, Result};

const SIDE: u32 = 4096;
const CPU: Duration = Duration::from_millis(3);
/// Quanto a placa deve levar em cada quadro.
const GPU_MS: f64 = 12.0;

/// O serviço é um por processo.
static ONE: Mutex<()> = Mutex::new(());

trait Game {
    fn gpu(&self) -> Gpu;
    /// Entrega `copies` cópias grandes à placa.
    fn draw(&mut self, copies: u32) -> Result<()>;
    /// A placa avisa `event` quando terminar o que já recebeu.
    fn tell(&mut self, event: HANDLE) -> Result<()>;
    fn present(&self) -> Result<()>;
}

fn swapchain(device: &IUnknown) -> Result<IDXGISwapChain1> {
    let desc = DXGI_SWAP_CHAIN_DESC1 {
        Width: 64,
        Height: 64,
        Format: DXGI_FORMAT_B8G8R8A8_UNORM,
        SampleDesc: DXGI_SAMPLE_DESC {
            Count: 1,
            Quality: 0,
        },
        BufferUsage: DXGI_USAGE_RENDER_TARGET_OUTPUT,
        BufferCount: 8,
        Scaling: DXGI_SCALING_STRETCH,
        SwapEffect: DXGI_SWAP_EFFECT_FLIP_DISCARD,
        AlphaMode: DXGI_ALPHA_MODE_IGNORE,
        ..Default::default()
    };
    // SAFETY: (todo o arquivo) objetos vivos, criados aqui, e saídas conferidas.
    unsafe {
        let factory: IDXGIFactory2 = CreateDXGIFactory2(DXGI_CREATE_FACTORY_FLAGS(0))?;
        factory.CreateSwapChainForComposition(device, &desc, None::<&IDXGIOutput>)
    }
}

struct Eleven {
    device: ID3D11Device,
    context: ID3D11DeviceContext4,
    fence: ID3D11Fence,
    value: u64,
    textures: [ID3D11Texture2D; 2],
    chain: IDXGISwapChain1,
}

impl Eleven {
    fn new(kind: D3D_DRIVER_TYPE) -> Result<Self> {
        let (mut device, mut context) = (None, None);
        unsafe {
            D3D11CreateDevice(
                None::<&IDXGIAdapter>,
                kind,
                HMODULE::default(),
                D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                Some(&[D3D_FEATURE_LEVEL_11_0]),
                D3D11_SDK_VERSION,
                Some(&mut device),
                None,
                Some(&mut context),
            )?;
            let device: ID3D11Device = device.unwrap();
            // Como num jogo que deixa a fila crescer.
            device.cast::<IDXGIDevice1>()?.SetMaximumFrameLatency(6)?;
            let mut fence: Option<ID3D11Fence> = None;
            let five: ID3D11Device5 = device.cast()?;
            five.CreateFence(0, D3D11_FENCE_FLAG_NONE, &mut fence)?;
            let desc = D3D11_TEXTURE2D_DESC {
                Width: SIDE,
                Height: SIDE,
                MipLevels: 1,
                ArraySize: 1,
                Format: DXGI_FORMAT_R16G16B16A16_FLOAT,
                SampleDesc: DXGI_SAMPLE_DESC {
                    Count: 1,
                    Quality: 0,
                },
                Usage: D3D11_USAGE_DEFAULT,
                BindFlags: D3D11_BIND_SHADER_RESOURCE.0 as u32,
                ..Default::default()
            };
            let texture = || -> Result<ID3D11Texture2D> {
                let mut t = None;
                device.CreateTexture2D(&desc, None, Some(&mut t))?;
                Ok(t.unwrap())
            };
            Ok(Self {
                context: context.unwrap().cast()?,
                fence: fence.unwrap(),
                value: 0,
                textures: [texture()?, texture()?],
                chain: swapchain(&device.cast()?)?,
                device,
            })
        }
    }
}

impl Game for Eleven {
    fn gpu(&self) -> Gpu {
        Gpu::D3d11(self.device.clone())
    }
    fn draw(&mut self, copies: u32) -> Result<()> {
        let [a, b] = &self.textures;
        for i in 0..copies {
            let (to, from) = if i % 2 == 0 { (a, b) } else { (b, a) };
            unsafe { self.context.CopyResource(to, from) };
        }
        Ok(())
    }
    fn tell(&mut self, event: HANDLE) -> Result<()> {
        self.value += 1;
        unsafe {
            self.context.Signal(&self.fence, self.value)?;
            self.fence.SetEventOnCompletion(self.value, event)
        }
    }
    fn present(&self) -> Result<()> {
        unsafe { self.chain.Present(0, DXGI_PRESENT(0)) }.ok()
    }
}

struct Twelve {
    device: ID3D12Device,
    queue: ID3D12CommandQueue,
    allocators: [ID3D12CommandAllocator; 8],
    used: [u64; 8],
    list: ID3D12GraphicsCommandList,
    fence: ID3D12Fence,
    value: u64,
    frame: usize,
    textures: [ID3D12Resource; 2],
    chain: IDXGISwapChain1,
}

impl Twelve {
    fn new() -> Result<Self> {
        unsafe {
            let mut device: Option<ID3D12Device> = None;
            D3D12CreateDevice(None::<&IUnknown>, D3D_FEATURE_LEVEL_11_0, &mut device)?;
            let device = device.unwrap();
            let kind = D3D12_COMMAND_LIST_TYPE_DIRECT;
            let queue: ID3D12CommandQueue =
                device.CreateCommandQueue(&D3D12_COMMAND_QUEUE_DESC {
                    Type: kind,
                    ..Default::default()
                })?;
            let mut allocators = Vec::new();
            for _ in 0..8 {
                allocators.push(device.CreateCommandAllocator(kind)?);
            }
            let list: ID3D12GraphicsCommandList =
                device.CreateCommandList(0, kind, &allocators[0], None::<&ID3D12PipelineState>)?;
            list.Close()?;
            let texture = || -> Result<ID3D12Resource> {
                let mut t = None;
                device.CreateCommittedResource(
                    &D3D12_HEAP_PROPERTIES {
                        Type: D3D12_HEAP_TYPE_DEFAULT,
                        ..Default::default()
                    },
                    D3D12_HEAP_FLAG_NONE,
                    &D3D12_RESOURCE_DESC {
                        Dimension: D3D12_RESOURCE_DIMENSION_BUFFER,
                        Width: u64::from(SIDE) * u64::from(SIDE) * 8,
                        Height: 1,
                        DepthOrArraySize: 1,
                        MipLevels: 1,
                        SampleDesc: DXGI_SAMPLE_DESC {
                            Count: 1,
                            Quality: 0,
                        },
                        Layout: D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
                        ..Default::default()
                    },
                    D3D12_RESOURCE_STATE_COMMON,
                    None,
                    &mut t,
                )?;
                Ok(t.unwrap())
            };
            Ok(Self {
                chain: swapchain(&queue.cast()?)?,
                allocators: allocators.try_into().unwrap(),
                used: [0; 8],
                list,
                fence: device.CreateFence(0, D3D12_FENCE_FLAG_NONE)?,
                value: 0,
                frame: 0,
                textures: [texture()?, texture()?],
                queue,
                device,
            })
        }
    }
}

impl Game for Twelve {
    fn gpu(&self) -> Gpu {
        Gpu::D3d12(self.device.clone(), self.queue.clone())
    }
    fn draw(&mut self, copies: u32) -> Result<()> {
        self.frame = (self.frame + 1) % 8;
        let [a, b] = &self.textures;
        unsafe {
            // Nulo = esta thread espera.
            (self.fence).SetEventOnCompletion(self.used[self.frame], HANDLE::default())?;
            let allocator = &self.allocators[self.frame];
            allocator.Reset()?;
            self.list.Reset(allocator, None::<&ID3D12PipelineState>)?;
            for _ in 0..copies {
                // Só leitura de um e escrita do outro: os estados saem sozinhos de COMMON.
                self.list.CopyResource(a, b);
            }
            self.list.Close()?;
            self.queue.ExecuteCommandLists(&[Some(self.list.cast()?)]);
        }
        self.used[self.frame] = self.value + 1;
        Ok(())
    }
    fn tell(&mut self, event: HANDLE) -> Result<()> {
        self.value += 1;
        unsafe {
            self.queue.Signal(&self.fence, self.value)?;
            self.fence.SetEventOnCompletion(self.value, event)
        }
    }
    fn present(&self) -> Result<()> {
        unsafe { self.chain.Present(0, DXGI_PRESENT(0)) }.ok()
    }
}

#[derive(Debug)]
struct Seen {
    rate: f64,
    /// Do começo do quadro até a placa terminar, em ms.
    response: f64,
}

impl Seen {
    /// O que o quadro esperou na fila: a resposta menos o processador e a placa, que no limite leva o quadro inteiro.
    fn queued(&self) -> f64 {
        self.response - CPU.as_secs_f64() * 1e3 - 1e3 / self.rate
    }
}

fn spin(time: Duration) {
    let until = Instant::now() + time;
    while Instant::now() < until {
        std::hint::spin_loop();
    }
}

fn play(game: &mut dyn Game, copies: u32, frames: usize, at: Place) -> Seen {
    let (send, inbox) = channel::<(usize, Instant)>();
    let watch = std::thread::spawn(move || {
        let mut all = Vec::new();
        for (event, began) in inbox {
            unsafe { WaitForSingleObject(HANDLE(event as *mut _), 5000) };
            all.push((began, Instant::now()));
        }
        all
    });
    let events: Vec<HANDLE> = (0..16)
        .map(|_| unsafe { CreateEventW(None, false, false, None) }.unwrap())
        .collect();
    for i in 0..frames {
        let frame = match at {
            Place::Game => service::begin(),
            Place::AfterPresent => 0,
        };
        let began = Instant::now();
        let mark = |m| {
            if frame > 0 {
                service::mark(frame, m);
            }
        };
        mark(Marker::GameStart);
        spin(CPU);
        mark(Marker::GameEnd);
        mark(Marker::DrawStart);
        game.draw(copies).unwrap();
        let event = events[i % events.len()];
        game.tell(event).unwrap();
        mark(Marker::DrawEnd);
        send.send((event.0 as usize, began)).unwrap();
        service::before_present();
        mark(Marker::PresentStart);
        game.present().unwrap();
        mark(Marker::PresentEnd);
        service::after_present();
    }
    drop(send);
    let all = watch.join().unwrap();
    let all = &all[frames / 3..];
    let whole = all[all.len() - 1].1 - all[0].1;
    let response: f64 = all.iter().map(|(a, b)| (*b - *a).as_secs_f64() * 1e3).sum();
    Seen {
        rate: (all.len() - 1) as f64 / whole.as_secs_f64(),
        response: response / all.len() as f64,
    }
}

fn compare(name: &str, game: &mut dyn Game) {
    let _one = ONE.lock().unwrap_or_else(PoisonError::into_inner);
    service::choose(None);
    service::gpu(Some(game.gpu()));
    let probe = play(game, 40, 90, Place::Game);
    let copies = (40.0 * GPU_MS * probe.rate / 1e3).round().max(1.0) as u32;
    let mut free = Vec::new();
    let mut held = Vec::new();
    for round in 0..2 {
        service::choose(None);
        free.push(play(game, copies, 150, Place::Game));
        for (what, own, at) in [
            ("driver", false, Place::Game),
            ("própria", true, Place::Game),
            ("própria, depois do Present", true, Place::AfterPresent),
        ] {
            service::gpu(None);
            service::gpu(Some(game.gpu()));
            service::choose(Some((Mode::On, at)));
            if own {
                service::without_driver();
            }
            let seen = play(game, copies, 150, at);
            println!("{name} {round} {what}: {seen:?} | {}", service::summary());
            if !own {
                println!("   {:?}", service::times());
                assert!(service::times().is_some(), "sem relatório do driver");
            }
            held.push((what, seen));
        }
        println!("{name} {round} sem: {:?}, {copies} cópias", free[round]);
    }
    service::choose(None);
    service::gpu(None);
    let mean = |f: &dyn Fn(&Seen) -> f64| free.iter().map(f).sum::<f64>() / free.len() as f64;
    let (rate, queued) = (mean(&|s| s.rate), mean(&|s| s.queued()));
    // Uma rodada só oscila; a velocidade vale pela média. O próprio driver custa de 6 a 8% neste jogo de mentira em D3D11.
    for (what, _) in &held[..held.len() / 2] {
        let same: Vec<f64> = (held.iter().filter(|(w, _)| w == what))
            .map(|(_, s)| s.rate)
            .collect();
        let part = same.iter().sum::<f64>() / same.len() as f64 / rate;
        assert!(part > 0.90, "{name} {what}: {part:.3} da velocidade");
    }
    for (what, s) in held {
        assert!(
            s.queued() < queued * 0.6,
            "{name} {what}: {s:?}, {:.2} de {queued:.2} ms na fila",
            s.queued()
        );
    }
}

#[test]
#[ignore = "precisa de uma placa NVIDIA"]
fn direct3d_11_responde_mais_cedo() {
    compare("D3D11", &mut Eleven::new(D3D_DRIVER_TYPE_HARDWARE).unwrap());
}

#[test]
#[ignore = "precisa de uma placa NVIDIA"]
fn direct3d_12_responde_mais_cedo() {
    compare("D3D12", &mut Twelve::new().unwrap());
}

#[test]
fn sem_placa_nvidia_vale_a_espera_propria_e_fora_de_uso_ninguem_espera() {
    let _one = ONE.lock().unwrap_or_else(PoisonError::into_inner);
    let mut game = Eleven::new(D3D_DRIVER_TYPE_WARP).unwrap();
    service::choose(None);
    service::gpu(Some(game.gpu()));
    service::begin();
    assert_eq!(service::summary(), "Reflex do mod: fora de uso");
    service::choose(Some((Mode::On, Place::Game)));
    play(&mut game, 1, 20, Place::Game);
    let text = service::summary();
    assert!(text.contains("espera própria"), "{text}");
    assert!(text.contains("20 esperas"), "{text}");
    service::choose(None);
    service::gpu(None);
}
