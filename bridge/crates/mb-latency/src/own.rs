//! A espera própria, para qualquer placa: a conta de [`Queue`] com os tempos de verdade.

use std::sync::atomic::{AtomicBool, Ordering::*};
use std::sync::mpsc::{Sender, channel};
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::time::{Duration, Instant};

use windows::Win32::Foundation::{CloseHandle, HANDLE, WAIT_OBJECT_0};
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Direct3D12::{
    D3D12_FENCE_FLAG_NONE, ID3D12CommandQueue, ID3D12Fence,
};
use windows::Win32::System::Threading::{CreateEventW, WaitForSingleObject};
use windows::core::{Interface, Result};

use crate::Gpu;
use crate::queue::Queue;

/// Até aqui dorme; o resto espera acordado, para acertar a hora.
const SPIN: Duration = Duration::from_micros(700);
const PATIENCE_MS: u32 = 1000;

#[derive(Clone)]
enum Fence {
    D3d11(ID3D11DeviceContext4, ID3D11Fence),
    D3d12(ID3D12CommandQueue, ID3D12Fence),
}

// SAFETY: a outra thread só usa a cerca, que é livre entre threads; o contexto do D3D11 fica com a thread do `Present`.
unsafe impl Send for Fence {}
// SAFETY: idem.
unsafe impl Sync for Fence {}

impl Fence {
    fn new(gpu: &Gpu) -> Result<Self> {
        // SAFETY: device vivo; saídas conferidas pelo `Result`.
        unsafe {
            Ok(match gpu {
                Gpu::D3d11(device) => {
                    let device: ID3D11Device5 = device.cast()?;
                    let mut fence: Option<ID3D11Fence> = None;
                    device.CreateFence(0, D3D11_FENCE_FLAG_NONE, &mut fence)?;
                    let fence = fence.ok_or(windows::Win32::Foundation::E_FAIL)?;
                    Self::D3d11(device.GetImmediateContext()?.cast()?, fence)
                }
                Gpu::D3d12(device, queue) => {
                    Self::D3d12(queue.clone(), device.CreateFence(0, D3D12_FENCE_FLAG_NONE)?)
                }
            })
        }
    }

    /// A placa chega a `n` depois do que já recebeu. No D3D11, na thread do `Present`.
    fn signal(&self, n: u64) -> Result<()> {
        // SAFETY: objetos vivos do mesmo device.
        unsafe {
            match self {
                Self::D3d11(context, fence) => context.Signal(fence, n),
                Self::D3d12(queue, fence) => queue.Signal(fence, n),
            }
        }
    }

    fn tell(&self, n: u64, event: HANDLE) -> Result<()> {
        // SAFETY: evento vivo até o fim da thread que espera.
        unsafe {
            match self {
                Self::D3d11(_, fence) => fence.SetEventOnCompletion(n, event),
                Self::D3d12(_, fence) => fence.SetEventOnCompletion(n, event),
            }
        }
    }
}

pub struct Own {
    queue: Arc<Mutex<Queue>>,
    fence: Fence,
    /// Os quadros a esperar. Soltar termina a thread.
    given: Mutex<Sender<u64>>,
    /// Viu começar todos os quadros a caminho.
    counted: AtomicBool,
}

fn lock<T>(m: &Mutex<T>) -> MutexGuard<'_, T> {
    m.lock().unwrap_or_else(PoisonError::into_inner)
}

impl Own {
    pub fn new(gpu: &Gpu) -> std::result::Result<Self, String> {
        let failed = |e: windows::core::Error| format!("sem como medir a placa: {e}");
        let fence = Fence::new(gpu).map_err(failed)?;
        let queue = Arc::new(Mutex::new(Queue::default()));
        let (given, inbox) = channel::<u64>();
        // SAFETY: evento sem nome, automático e só daqui.
        let event = unsafe { CreateEventW(None, false, false, None) }.map_err(failed)?;
        let event = event.0 as usize;
        let (theirs, watched) = (queue.clone(), fence.clone());
        std::thread::Builder::new()
            .name("mb-latency".into())
            .spawn(move || {
                let event = HANDLE(event as *mut _);
                for n in inbox {
                    // SAFETY: evento desta thread.
                    let done = watched.tell(n, event).is_ok()
                        && unsafe { WaitForSingleObject(event, PATIENCE_MS) } == WAIT_OBJECT_0;
                    if done {
                        lock(&theirs).finished(n, Instant::now());
                    }
                }
                // SAFETY: ninguém mais o usa.
                let _ = unsafe { CloseHandle(event) };
            })
            .map_err(|e| format!("sem a thread que mede a placa: {e}"))?;
        Ok(Self {
            queue,
            fence,
            given: Mutex::new(given),
            counted: AtomicBool::new(false),
        })
    }

    /// Uma vez por quadro, antes de ler os comandos. Com `hold` falso, só mede.
    pub fn begin(&self, hold: bool) {
        if hold && !self.counted.load(Acquire) {
            let from = Instant::now();
            while !lock(&self.queue).drained(from, Instant::now()) {
                std::thread::sleep(Duration::from_millis(2));
            }
            self.counted.store(true, Release);
        }
        let until = lock(&self.queue).start(Instant::now(), hold);
        loop {
            let left = until.saturating_duration_since(Instant::now());
            if left.is_zero() {
                break;
            } else if left > SPIN {
                std::thread::sleep(left - SPIN);
            } else {
                std::hint::spin_loop();
            }
        }
    }

    /// Os próximos quadros começam sem ele ver.
    pub fn leave(&self) {
        self.counted.store(false, Release);
    }

    /// Antes do `Present`, na thread dele.
    pub fn before_present(&self) {
        let n = lock(&self.queue).present(Instant::now());
        if self.fence.signal(n).is_ok() {
            let _ = lock(&self.given).send(n);
        }
    }
}
