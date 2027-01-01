//! A geração da Intel numa janela nossa, filha da de um "jogo" que já tem a saída dele. Precisa de uma placa de verdade e dos arquivos da
//! Intel: `MB_XESS` é a pasta deles.
#![cfg(windows)]

use std::sync::Arc;
use std::sync::mpsc::channel;
use std::time::{Duration, Instant};

use mb_xess::{Constants, Frames, Input, Latency, Library, Marker, said};
use windows::Win32::Foundation::*;
use windows::Win32::Graphics::Direct3D::D3D_FEATURE_LEVEL_12_0;
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Dxgi::*;
use windows::Win32::Graphics::Gdi::*;
use windows::Win32::Storage::Xps::{PRINT_WINDOW_FLAGS, PrintWindow};
use windows::Win32::System::LibraryLoader::GetModuleHandleW;
use windows::Win32::UI::WindowsAndMessaging::*;
use windows::core::{Interface, w};

const SIZE: (u32, u32) = (640, 360);
/// Quanto o quadrado anda por imagem do jogo, e o lado dele.
const STEP: i32 = 24;
const SIDE: i32 = 80;
const LAST: u32 = 86;
const RGBA: DXGI_FORMAT = DXGI_FORMAT_R8G8B8A8_UNORM;

unsafe extern "system" fn proc(w: HWND, m: u32, a: WPARAM, b: LPARAM) -> LRESULT {
    // SAFETY: a resposta de sempre.
    unsafe { DefWindowProcW(w, m, a, b) }
}

fn pump() {
    let mut m = MSG::default();
    // SAFETY: só as mensagens desta thread.
    unsafe {
        while PeekMessageW(&mut m, None, 0, 0, PM_REMOVE).as_bool() {
            DispatchMessageW(&m);
        }
    }
}

/// `inside`: a janela do jogo, de quem esta é filha.
fn window(inside: Option<HWND>) -> HWND {
    // SAFETY: classe estática; a segunda vez só falha em registrar.
    unsafe {
        let module = GetModuleHandleW(None).unwrap();
        let class = WNDCLASSW {
            lpfnWndProc: Some(proc),
            hInstance: module.into(),
            lpszClassName: w!("mb-xess"),
            ..Default::default()
        };
        RegisterClassW(&class);
        let (style, more) = match inside {
            // Desativada, os comandos vão para a do jogo.
            Some(_) => (WS_CHILD | WS_VISIBLE | WS_DISABLED, WS_EX_NOPARENTNOTIFY),
            None => (
                WS_POPUP,
                WS_EX_TOPMOST | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW,
            ),
        };
        let at = if inside.is_some() { 0 } else { 40 };
        let (w, h) = (SIZE.0 as i32, SIZE.1 as i32);
        let made = CreateWindowExW(
            more,
            w!("mb-xess"),
            w!("mb-xess"),
            style,
            at,
            at,
            w,
            h,
            inside,
            None,
            Some(module.into()),
            None,
        )
        .unwrap();
        let _ = ShowWindow(made, SW_SHOWNOACTIVATE);
        made
    }
}

fn desc() -> DXGI_SWAP_CHAIN_DESC1 {
    DXGI_SWAP_CHAIN_DESC1 {
        Width: SIZE.0,
        Height: SIZE.1,
        Format: RGBA,
        SampleDesc: DXGI_SAMPLE_DESC {
            Count: 1,
            Quality: 0,
        },
        BufferUsage: DXGI_USAGE_RENDER_TARGET_OUTPUT,
        BufferCount: 3,
        SwapEffect: DXGI_SWAP_EFFECT_FLIP_DISCARD,
        ..Default::default()
    }
}

/// Uma placa, uma fila e uma lista por vez.
struct Gpu {
    device: ID3D12Device,
    queue: ID3D12CommandQueue,
    allocator: ID3D12CommandAllocator,
    list: ID3D12GraphicsCommandList,
    fence: ID3D12Fence,
    sent: u64,
    heap: ID3D12DescriptorHeap,
}

impl Gpu {
    fn new(factory: &IDXGIFactory6) -> Self {
        // SAFETY: chamadas comuns de preparo.
        unsafe {
            let card: IDXGIAdapter1 = factory
                .EnumAdapterByGpuPreference(0, DXGI_GPU_PREFERENCE_HIGH_PERFORMANCE)
                .unwrap();
            let mut device: Option<ID3D12Device> = None;
            D3D12CreateDevice(&card, D3D_FEATURE_LEVEL_12_0, &mut device).unwrap();
            let device = device.unwrap();
            let kind = D3D12_COMMAND_LIST_TYPE_DIRECT;
            let allocator: ID3D12CommandAllocator = device.CreateCommandAllocator(kind).unwrap();
            let list: ID3D12GraphicsCommandList =
                device.CreateCommandList(0, kind, &allocator, None).unwrap();
            list.Close().unwrap();
            Self {
                queue: device
                    .CreateCommandQueue(&D3D12_COMMAND_QUEUE_DESC::default())
                    .unwrap(),
                fence: device.CreateFence(0, D3D12_FENCE_FLAG_NONE).unwrap(),
                heap: device
                    .CreateDescriptorHeap(&D3D12_DESCRIPTOR_HEAP_DESC {
                        Type: D3D12_DESCRIPTOR_HEAP_TYPE_RTV,
                        NumDescriptors: 1,
                        ..Default::default()
                    })
                    .unwrap(),
                allocator,
                list,
                sent: 0,
                device,
            }
        }
    }

    fn texture(&self, format: DXGI_FORMAT) -> ID3D12Resource {
        let heap = D3D12_HEAP_PROPERTIES {
            Type: D3D12_HEAP_TYPE_DEFAULT,
            ..Default::default()
        };
        let desc = D3D12_RESOURCE_DESC {
            Dimension: D3D12_RESOURCE_DIMENSION_TEXTURE2D,
            Width: SIZE.0.into(),
            Height: SIZE.1,
            DepthOrArraySize: 1,
            MipLevels: 1,
            Format: format,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            Flags: D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET,
            ..Default::default()
        };
        let mut made = None;
        // SAFETY: estruturas completas.
        unsafe {
            self.device
                .CreateCommittedResource(
                    &heap,
                    D3D12_HEAP_FLAG_NONE,
                    &desc,
                    D3D12_RESOURCE_STATE_RENDER_TARGET,
                    None,
                    &mut made,
                )
                .unwrap();
        }
        made.unwrap()
    }

    fn begin(&self) {
        // SAFETY: a lista anterior já acabou (ver `end`).
        unsafe {
            self.allocator.Reset().unwrap();
            self.list.Reset(&self.allocator, None).unwrap();
        }
    }

    /// Uma cor no fundo e outra no quadrado.
    fn paint(&self, to: &ID3D12Resource, back: [f32; 4], square: [f32; 4], x: i32) {
        let y = (SIZE.1 as i32 - SIDE) / 2;
        let area = RECT {
            left: x,
            top: y,
            right: x + SIDE,
            bottom: y + SIDE,
        };
        // SAFETY: a limpeza usa o descritor como ele está na hora da chamada.
        unsafe {
            let at = self.heap.GetCPUDescriptorHandleForHeapStart();
            self.device.CreateRenderTargetView(to, None, at);
            self.list.ClearRenderTargetView(at, &back, None);
            self.list.ClearRenderTargetView(at, &square, Some(&[area]));
        }
    }

    fn change(&self, of: &ID3D12Resource, from: D3D12_RESOURCE_STATES, to: D3D12_RESOURCE_STATES) {
        let barrier = D3D12_RESOURCE_BARRIER {
            Type: D3D12_RESOURCE_BARRIER_TYPE_TRANSITION,
            Anonymous: D3D12_RESOURCE_BARRIER_0 {
                Transition: std::mem::ManuallyDrop::new(D3D12_RESOURCE_TRANSITION_BARRIER {
                    // SAFETY: a textura vive mais que a lista; sem contar outra referência.
                    pResource: unsafe { std::mem::transmute_copy(of) },
                    Subresource: D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES,
                    StateBefore: from,
                    StateAfter: to,
                }),
            },
            ..Default::default()
        };
        // SAFETY: lista aberta.
        unsafe { self.list.ResourceBarrier(&[barrier]) };
    }

    fn end(&mut self) {
        // SAFETY: lista aberta; espera a placa acabar.
        unsafe {
            self.list.Close().unwrap();
            self.queue
                .ExecuteCommandLists(&[Some(self.list.cast().unwrap())]);
        }
        self.rest();
    }

    fn rest(&mut self) {
        self.sent += 1;
        // SAFETY: idem.
        unsafe {
            self.queue.Signal(&self.fence, self.sent).unwrap();
            self.fence
                .SetEventOnCompletion(self.sent, HANDLE::default())
                .unwrap();
        }
    }
}

/// O que a janela mostra, em BGRA, mesmo com o computador bloqueado. Com `MB_XESS_FOTO`, guarda a foto nessa pasta.
fn photo(window: HWND, name: &str) -> Vec<u8> {
    let (w, h) = (SIZE.0 as i32, SIZE.1 as i32);
    let size = (w * h * 4) as usize;
    let info = BITMAPINFO {
        bmiHeader: BITMAPINFOHEADER {
            biSize: size_of::<BITMAPINFOHEADER>() as u32,
            biWidth: w,
            biHeight: -h,
            biPlanes: 1,
            biBitCount: 32,
            ..Default::default()
        },
        ..Default::default()
    };
    // SAFETY: a memória da imagem é do Windows e vive até `DeleteObject`; é copiada antes.
    let all = unsafe {
        let memory = CreateCompatibleDC(None);
        let mut bits = std::ptr::null_mut();
        let bitmap =
            CreateDIBSection(Some(memory), &info, DIB_RGB_COLORS, &mut bits, None, 0).unwrap();
        let old = SelectObject(memory, bitmap.into());
        // 2 = também o que a placa desenhou.
        let done = PrintWindow(window, memory, PRINT_WINDOW_FLAGS(2)).as_bool();
        let all = std::slice::from_raw_parts(bits.cast::<u8>(), size).to_vec();
        println!("foto de {name}: {done}");
        SelectObject(memory, old);
        let _ = DeleteObject(bitmap.into());
        let _ = DeleteDC(memory);
        all
    };
    if let Some(dir) = std::env::var_os("MB_XESS_FOTO") {
        std::fs::write(
            std::path::Path::new(&dir).join(format!("{name}.bgra")),
            &all,
        )
        .unwrap();
    }
    all
}

/// Onde o quadrado aparece, na linha do meio.
fn seen(photo: &[u8]) -> Option<(i32, i32)> {
    let row = (SIZE.1 / 2 * SIZE.0) as usize;
    let red = |x: &i32| {
        let c = &photo[(row + *x as usize) * 4..];
        c[2] > 180 && c[1] < 90
    };
    let all: Vec<i32> = (0..SIZE.0 as i32).filter(red).collect();
    Some((*all.first()?, *all.last()?))
}

#[test]
#[ignore = "precisa da placa e dos arquivos da Intel (MB_XESS)"]
fn a_window_of_ours_over_the_game_shows_the_frame_in_the_middle() {
    let folder = std::env::var_os("MB_XESS").expect("MB_XESS");
    let library: &'static Library = Box::leak(Box::new(Library::load(folder.as_ref()).unwrap()));
    // SAFETY: sem opções.
    let factory: IDXGIFactory6 =
        unsafe { CreateDXGIFactory2(DXGI_CREATE_FACTORY_FLAGS(0)) }.unwrap();
    let mut gpu = Gpu::new(&factory);

    // O jogo, na thread dele e com a saída dele.
    let (tell, told) = channel();
    let (stop, stopped) = channel::<()>();
    let (queue, maker) = (gpu.queue.clone(), factory.clone());
    let game = std::thread::spawn(move || {
        let window = window(None);
        // SAFETY: janela viva até o fim desta thread.
        let own =
            unsafe { maker.CreateSwapChainForHwnd(&queue, window, &desc(), None, None) }.unwrap();
        tell.send(window.0 as usize).unwrap();
        while stopped.try_recv().is_err() {
            pump();
            // SAFETY: saída viva.
            let _ = unsafe { own.Present(0, DXGI_PRESENT(0)) };
            std::thread::sleep(Duration::from_millis(16));
        }
        drop(own);
        // SAFETY: desta thread.
        unsafe { DestroyWindow(window) }.unwrap();
    });
    let theirs = HWND(told.recv().unwrap() as *mut _);
    let ours = window(Some(theirs));

    let began = Instant::now();
    let latency = Arc::new(Latency::new(library, &gpu.device).unwrap());
    latency.set(true).unwrap();
    let frames = Frames::new(
        latency.clone(),
        &gpu.device,
        &gpu.queue,
        &factory.cast().unwrap(),
        ours,
        &desc(),
        true,
    )
    .unwrap();
    println!("pronto em {:?}", began.elapsed());
    frames.enable(true).unwrap();
    frames.show_only_made(true).unwrap();

    let (depth, motion) = (
        gpu.texture(DXGI_FORMAT_R32_FLOAT),
        gpu.texture(DXGI_FORMAT_R16G16_FLOAT),
    );
    let (paint, copy) = (
        D3D12_RESOURCE_STATE_RENDER_TARGET,
        D3D12_RESOURCE_STATE_COPY_SOURCE,
    );
    let present = D3D12_RESOURCE_STATE_PRESENT;
    let whole = [0, 0, SIZE.0, SIZE.1];
    let one = std::array::from_fn(|i| if i % 5 == 0 { 1.0 } else { 0.0 });
    let (mut both, mut x, mut step, mut times) = (0, 0, STEP, Vec::new());
    for n in 1..=LAST {
        pump();
        latency.sleep(n).unwrap();
        let mark = |m| latency.mark(n, m).unwrap();
        mark(Marker::SimulationStart);
        // Vai e volta, e acaba no meio de uma volta.
        step = if (n / 15) % 2 == 1 { -STEP } else { STEP };
        x = if n == 1 { 20 } else { x + step };
        mark(Marker::SimulationEnd);
        mark(Marker::SubmitStart);
        gpu.begin();
        // SAFETY: saída viva.
        let buffer: ID3D12Resource = unsafe {
            let chain = frames.swapchain();
            chain.GetBuffer(chain.GetCurrentBackBufferIndex()).unwrap()
        };
        gpu.change(&buffer, present, paint);
        gpu.paint(&buffer, [0.1, 0.2, 0.3, 1.0], [0.9, 0.1, 0.1, 1.0], x);
        gpu.change(&buffer, paint, present);
        gpu.paint(&depth, [0.01; 4], [0.1; 4], x);
        gpu.paint(&motion, [0.0; 4], [-step as f32, 0.0, 0.0, 0.0], x);
        for (input, of) in [(Input::Depth, &depth), (Input::Motion, &motion)] {
            gpu.change(of, paint, copy);
            frames.tag(&gpu.list, n, input, of, copy, whole).unwrap();
            gpu.change(of, copy, paint);
        }
        drop(buffer);
        gpu.end();
        let camera = Constants {
            view: one,
            projection: one,
            motion_scale: [1.0; 2],
            ..Default::default()
        };
        frames.constants(n, &camera).unwrap();
        mark(Marker::SubmitEnd);
        mark(Marker::PresentStart);
        frames.present_id(n).unwrap();
        let from = Instant::now();
        // SAFETY: saída viva.
        unsafe { frames.swapchain().Present(0, DXGI_PRESENT(0)) }
            .ok()
            .unwrap();
        times.push(from.elapsed());
        mark(Marker::PresentEnd);
        let status = frames.status().unwrap();
        both += u32::from(status.result == 0 && status.enabled != 0);
        if n < 4 || n == LAST {
            println!("{n}: {status:?}");
        }
        std::thread::sleep(Duration::from_millis(16));
    }
    std::thread::sleep(Duration::from_millis(200));
    // A do jogo, com a nossa por cima: é o que a pessoa vê.
    let found = seen(&photo(theirs, "jogo"));
    println!("só a nossa: {:?}", seen(&photo(ours, "nossa")));
    times.sort();
    println!(
        "geradas em {both} de {LAST}; `Present` {:?}; na tela {found:?}, a do jogo em {x}",
        times[45]
    );
    println!("avisos: {:?}", said());
    gpu.rest();
    drop((frames, latency));
    // SAFETY: desta thread.
    unsafe { DestroyWindow(ours) }.unwrap();
    stop.send(()).unwrap();
    game.join().unwrap();
    assert!(both > 80);
    let (left, _) = found.expect("nada na tela");
    assert!(
        (left - (x - step / 2)).abs() <= 4,
        "em {left}, e não no meio do passo"
    );
}
