//! Só para testes: quanto tempo passa do comando até a imagem que o obedece, medido no próprio jogo.

use std::fmt::Write as _;
use std::sync::atomic::{AtomicU32, Ordering::*};
use std::sync::mpsc::channel;
use std::sync::{Mutex, Once, PoisonError};
use std::time::{Duration, Instant};

use mb_vr_d3d12::flat::SHOWN_AT;
use windows::Win32::Foundation::{CloseHandle, WAIT_OBJECT_0};
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Dxgi::IDXGISwapChain;
use windows::Win32::System::Threading::{CreateEventW, WaitForSingleObject};
use windows::core::{Interface, Result};

use crate::present;

/// Um quadro do jogo: o que se via, quando foi entregue e quando a placa terminou.
#[derive(Clone, Copy)]
struct Frame {
    seen: [f32; 3],
    given: Instant,
    done: Option<Instant>,
}

/// O jogo a medir.
#[derive(Clone, Copy)]
pub struct Game {
    /// Para onde a câmera olha.
    pub look: fn() -> Option<[f32; 3]>,
    /// Vira a câmera para um lado ou para o outro.
    pub turn: fn(bool, Duration),
}

/// Quantas cópias de uma imagem grande a placa faz a mais por quadro.
pub static LOAD: AtomicU32 = AtomicU32::new(0);
static BIG: Mutex<Option<[ID3D11Texture2D; 2]>> = Mutex::new(None);

/// Deixa a placa ocupada, como num jogo pesado.
fn load(swapchain: &IDXGISwapChain) -> Result<()> {
    let copies = LOAD.load(Relaxed);
    if copies == 0 {
        return Ok(());
    }
    // SAFETY: objetos do jogo, na thread dele.
    unsafe {
        let device: ID3D11Device = swapchain.GetDevice()?;
        let mut big = BIG.lock().unwrap_or_else(PoisonError::into_inner);
        if big.is_none() {
            let desc = D3D11_TEXTURE2D_DESC {
                Width: 4096,
                Height: 4096,
                MipLevels: 1,
                ArraySize: 1,
                Format: DXGI_FORMAT_R8G8B8A8_UNORM,
                SampleDesc: DXGI_SAMPLE_DESC {
                    Count: 1,
                    Quality: 0,
                },
                BindFlags: D3D11_BIND_SHADER_RESOURCE.0 as u32,
                ..Default::default()
            };
            let one = || {
                let mut t = None;
                device.CreateTexture2D(&desc, None, Some(&mut t))?;
                t.ok_or_else(windows::core::Error::empty)
            };
            *big = Some([one()?, one()?]);
        }
        let context = device.GetImmediateContext()?;
        if let Some([a, b]) = &*big {
            for _ in 0..copies {
                context.CopyResource(a, b);
            }
        }
    }
    Ok(())
}

static FRAMES: Mutex<Vec<Frame>> = Mutex::new(Vec::new());
static WATCH: Once = Once::new();
const PRESS: Duration = Duration::from_millis(120);
const PATIENCE: Duration = Duration::from_millis(400);

fn frames() -> std::sync::MutexGuard<'static, Vec<Frame>> {
    FRAMES.lock().unwrap_or_else(PoisonError::into_inner)
}

/// Avisa quando a placa terminar tudo o que já recebeu.
fn when_done(
    swapchain: &IDXGISwapChain,
    tell: impl FnOnce(Instant) + Send + 'static,
) -> Result<()> {
    // SAFETY: a swapchain e o contexto são do jogo, na thread dele; o evento é fechado por quem espera.
    unsafe {
        let device: ID3D11Device5 = swapchain.GetDevice()?;
        let context: ID3D11DeviceContext4 = device.GetImmediateContext()?.cast()?;
        let mut fence: Option<ID3D11Fence> = None;
        device.CreateFence(0, D3D11_FENCE_FLAG_NONE, &mut fence)?;
        let fence = fence.ok_or_else(windows::core::Error::empty)?;
        context.Signal(&fence, 1)?;
        let event = CreateEventW(None, false, false, None)?;
        fence.SetEventOnCompletion(1, event)?;
        let event = event.0 as usize;
        std::thread::spawn(move || {
            let event = windows::Win32::Foundation::HANDLE(event as *mut _);
            if WaitForSingleObject(event, 1000) == WAIT_OBJECT_0 {
                tell(Instant::now());
            }
            let _ = CloseHandle(event);
        });
    }
    Ok(())
}

fn middle(mut all: Vec<f64>) -> String {
    all.sort_by(f64::total_cmp);
    match (all.first(), all.last()) {
        (Some(a), Some(b)) => {
            let mean = all.iter().sum::<f64>() / all.len() as f64;
            format!("{mean:.1} ms (de {a:.1} a {b:.1}, {} vezes)", all.len())
        }
        _ => "sem medida".into(),
    }
}

/// Vira a câmera `times` vezes e diz os atrasos médios. Uns 0,7 s por vez.
pub fn run(game: Game, times: u32) -> std::result::Result<String, String> {
    type Look = fn() -> Option<[f32; 3]>;
    static LOOK: Mutex<Option<Look>> = Mutex::new(None);
    *LOOK.lock().unwrap_or_else(PoisonError::into_inner) = Some(game.look);
    let mut failed = None;
    WATCH.call_once(|| {
        let told = present::watch(Box::new(|s| {
            let _ = load(s);
            let look = *LOOK.lock().unwrap_or_else(PoisonError::into_inner);
            let Some(seen) = look.and_then(|l| l()) else {
                return;
            };
            let given = Instant::now();
            let mut all = frames();
            if all.len() > 200 {
                all.remove(0);
            }
            all.push(Frame {
                seen,
                given,
                done: None,
            });
            drop(all);
            let _ = when_done(s, move |at| {
                if let Some(f) = frames().iter_mut().find(|f| f.given == given) {
                    f.done = Some(at);
                }
            });
        }));
        failed = told.err();
    });
    if let Some(e) = failed {
        return Err(e);
    }
    let (send, all) = channel();
    for i in 0..times {
        std::thread::sleep(Duration::from_micros(
            500_000 + u64::from(i * 7_300 % 16_667),
        ));
        let Some(still) = frames().last().map(|f| f.seen) else {
            continue;
        };
        let from = Instant::now();
        (game.turn)(i % 2 == 0, PRESS);
        std::thread::sleep(PATIENCE);
        let moved = |f: &&Frame| {
            f.given > from && f.seen.iter().zip(still).any(|(a, b)| (a - b).abs() > 1e-4)
        };
        let Some(first) = frames().iter().find(moved).copied() else {
            continue;
        };
        let ms = |at: Instant| (at - from).as_secs_f64() * 1e3;
        // O quadro entregue à geração é o do mesmo `Present`.
        let near =
            |at: Instant| at.max(first.given) - at.min(first.given) < Duration::from_millis(2);
        let shown = SHOWN_AT.lock().unwrap_or_else(PoisonError::into_inner);
        let at = |real: bool| {
            let mine = shown.iter().filter(|s| near(s.0) && (s.1 || !real));
            mine.map(|s| s.2).min().map(ms)
        };
        let _ = send.send([
            Some(ms(first.given)),
            first.done.map(ms),
            at(false),
            at(true),
        ]);
    }
    drop(send);
    let all: Vec<[Option<f64>; 4]> = all.iter().collect();
    let names = [
        "entregue pelo jogo",
        "pronta na placa",
        "primeira imagem nossa com o movimento",
        "imagem real na nossa saída",
    ];
    let mut text = String::new();
    for (i, name) in names.iter().enumerate() {
        let one = all.iter().filter_map(|t| t[i]).collect();
        let _ = writeln!(text, "{name}: {}", middle(one));
    }
    Ok(text)
}
