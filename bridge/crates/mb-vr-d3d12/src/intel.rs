//! Os quadros gerados da Intel (XeSS-FG) no monitor. A swapchain dela gera, põe no ritmo e mostra: aqui ficam a janela em que ela vive, as
//! entradas de cada imagem e a baixa latência que ela exige.
//!
//! ```text
//!  thread do jogo:    sleep ─► lê os comandos ─► desenha ─► Present (o número do quadro fica com a hora)
//!  thread do monitor: imagem ─► o número daquela hora ─► entradas ─► Present na swapchain da Intel ─► gerada, e depois a do jogo
//! ```

use std::collections::VecDeque;
use std::path::PathBuf;
use std::sync::atomic::{AtomicUsize, Ordering::*};
use std::sync::mpsc::channel;
use std::sync::{Arc, Mutex, MutexGuard, OnceLock, PoisonError};
use std::thread::JoinHandle;
use std::time::Instant;

use mb_latency::service::{self, Outside};
use mb_vr::View;
use mb_vr::math::{Fov, Pose, Vec3};
use mb_xess::{Constants, FILES, Frames, Input, Latency, Library, Marker};
use windows::Win32::Foundation::{HWND, LPARAM, LRESULT, WPARAM};
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::{DXGI_SWAP_CHAIN_DESC1, IDXGIFactory2, IDXGISwapChain3};
use windows::Win32::System::LibraryLoader::GetModuleHandleW;
use windows::Win32::UI::WindowsAndMessaging::*;
use windows::core::{Error, Interface, Result, w};

use crate::capture::Taken;
use crate::stereo::Shot;

/// Quadros do jogo lembrados até a imagem deles ser mostrada.
const REMEMBERED: usize = 8;

/// A nossa janela de agora: o que aparece nela não é do jogo.
static WINDOW: AtomicUsize = AtomicUsize::new(0);

pub(crate) fn is_ours(window: HWND) -> bool {
    !window.is_invalid() && window.0 as usize == WINDOW.load(Acquire)
}

fn failed(text: impl Into<String>) -> Error {
    Error::new(windows::Win32::Foundation::E_FAIL, text.into())
}

/// As bibliotecas, uma vez por processo. Se faltarem, procura de novo na próxima.
fn library() -> std::result::Result<&'static Library, String> {
    static ONE: OnceLock<Library> = OnceLock::new();
    if let Some(ready) = ONE.get() {
        return Ok(ready);
    }
    let mut folders: Vec<PathBuf> = mb_dlss::service::folders();
    let game = std::env::current_exe();
    folders.extend(game.ok().and_then(|exe| Some(exe.parent()?.to_path_buf())));
    let has = |f: &&PathBuf| FILES.iter().all(|name| f.join(name).is_file());
    let folder = (folders.iter().find(has)).ok_or("faltam os arquivos do XeSS")?;
    let ready = Library::load(folder)?;
    Ok(ONE.get_or_init(|| ready))
}

// ---- a janela ----

unsafe extern "system" fn answer(window: HWND, message: u32, a: WPARAM, b: LPARAM) -> LRESULT {
    // SAFETY: a resposta comum do Windows; o fim da janela é o fim da thread dela.
    unsafe {
        if message == WM_DESTROY {
            PostQuitMessage(0);
            return LRESULT(0);
        }
        DefWindowProcW(window, message, a, b)
    }
}

/// Uma janela filha da do jogo, do tamanho dela e desativada: o mouse e o teclado continuam com o jogo. Tem uma thread só para ela, porque
/// uma janela filha que não responde prende a do jogo.
struct Child {
    window: usize,
    thread: Option<JoinHandle<()>>,
}

impl Child {
    fn new(game: HWND, [width, height]: [i32; 2]) -> Result<Self> {
        let (tell, hear) = channel();
        let parent = game.0 as usize;
        let run = move || {
            // SAFETY: a classe é estática, e a segunda vez só falha em registrar; a janela é desta thread.
            let made = unsafe {
                GetModuleHandleW(None).and_then(|module| {
                    let class = WNDCLASSW {
                        lpfnWndProc: Some(answer),
                        hInstance: module.into(),
                        lpszClassName: w!("ModBridgeQuadros"),
                        ..Default::default()
                    };
                    RegisterClassW(&class);
                    CreateWindowExW(
                        WS_EX_NOPARENTNOTIFY,
                        class.lpszClassName,
                        w!(""),
                        WS_CHILD | WS_DISABLED,
                        0,
                        0,
                        width,
                        height,
                        Some(HWND(parent as *mut _)),
                        None,
                        Some(module.into()),
                        None,
                    )
                })
            };
            let ok = made.is_ok();
            let _ = tell.send(made.map(|w| w.0 as usize));
            let mut message = MSG::default();
            // SAFETY: as mensagens desta thread, até a janela dela acabar.
            while ok && unsafe { GetMessageW(&mut message, None, 0, 0) }.0 > 0 {
                // SAFETY: idem.
                unsafe { DispatchMessageW(&message) };
            }
        };
        let thread = std::thread::Builder::new()
            .name("modbridge-janela".into())
            .spawn(run)
            .map_err(|e| failed(e.to_string()))?;
        let window = (hear.recv()).map_err(|_| failed("a janela dos quadros não abriu"))??;
        WINDOW.store(window, Release);
        Ok(Self {
            window,
            thread: Some(thread),
        })
    }

    fn handle(&self) -> HWND {
        HWND(self.window as *mut _)
    }
}

impl Drop for Child {
    fn drop(&mut self) {
        let _ = WINDOW.compare_exchange(self.window, 0, AcqRel, Relaxed);
        // SAFETY: a janela pode já ter acabado com a do jogo: aí as chamadas só falham.
        let asked = unsafe { PostMessageW(Some(self.handle()), WM_CLOSE, WPARAM(0), LPARAM(0)) };
        if let Some(t) = self.thread.take().filter(|_| asked.is_ok()) {
            let _ = t.join();
        }
    }
}

// ---- a baixa latência ----

/// Um quadro do jogo: o número dele e quando foi entregue.
type Begun = (u32, Option<Instant>);

#[derive(Default)]
struct Count {
    last: u32,
    shown: u32,
    begun: VecDeque<Begun>,
}

impl Count {
    fn begin(&mut self) -> u32 {
        self.last += 1;
        if self.begun.len() == REMEMBERED {
            self.begun.pop_front();
        }
        self.begun.push_back((self.last, None));
        self.last
    }

    /// `first` roda com o número, na primeira entrega dele, antes de alguém poder mostrá-lo.
    fn deliver(&mut self, at: Instant, first: impl FnOnce(u32)) {
        if let Some((number, when)) = self.begun.back_mut()
            && when.is_none()
        {
            first(*number);
            *when = Some(at);
        }
    }

    /// O quadro entregue mais perto de `at`, entre os que ainda não foram mostrados. Cada número vale uma vez, e eles só crescem.
    fn of(&mut self, at: Instant) -> Option<u32> {
        let far = |t: Instant| t.max(at).duration_since(t.min(at));
        let all = self.begun.iter().filter(|(n, _)| *n > self.shown);
        let (number, _) = all
            .filter_map(|(n, t)| Some((*n, far((*t)?))))
            .min_by_key(|(_, far)| *far)?;
        self.shown = number;
        self.begun.retain(|(n, _)| *n > number);
        Some(number)
    }
}

/// O XeLL no lugar da nossa baixa latência e da da NVIDIA, enquanto os quadros são da Intel.
struct Beat {
    latency: Arc<Latency>,
    count: Mutex<Count>,
}

impl Beat {
    fn count(&self) -> MutexGuard<'_, Count> {
        self.count.lock().unwrap_or_else(PoisonError::into_inner)
    }
}

impl Outside for Beat {
    fn begin(&self) {
        let number = self.count().begin();
        // Fora da trava: a espera é longa.
        let _ = self.latency.sleep(number);
        let _ = self.latency.mark(number, Marker::SimulationStart);
    }

    fn before_present(&self) {
        // Com a trava: a thread do monitor marca o fim do envio, e a Intel recusa um fim que chega antes do começo.
        self.count().deliver(Instant::now(), |n| {
            let _ = self.latency.mark(n, Marker::SimulationEnd);
            let _ = self.latency.mark(n, Marker::SubmitStart);
        });
    }
}

// ---- as entradas ----

/// Dos nossos eixos (a frente é −Z) para os do Direct3D (a frente é +Z).
fn flip(v: Vec3) -> [f32; 3] {
    [v.x, v.y, -v.z]
}

/// A câmera, por linhas, com o ponto à esquerda da matriz.
fn camera(View { pose, fov }: View, [a, b]: [f32; 2]) -> ([f32; 16], [f32; 16]) {
    let Fov {
        left,
        right,
        up,
        down,
    } = fov;
    let [l, r, u, d] = [left, right, up, down].map(f32::tan);
    #[rustfmt::skip]
    let projection = [
        2.0 / (r - l), 0.0, 0.0, 0.0,
        0.0, 2.0 / (u - d), 0.0, 0.0,
        -(r + l) / (r - l), -(u + d) / (u - d), -b / a, 1.0,
        0.0, 0.0, 1.0 / a, 0.0,
    ];
    let back: Pose = pose.inverse();
    let [x, y, z] = [Vec3::RIGHT, Vec3::UP, Vec3::FORWARD].map(|v| flip(back.rotation.rotate(v)));
    let at = flip(back.position);
    #[rustfmt::skip]
    let view = [
        x[0], x[1], x[2], 0.0,
        y[0], y[1], y[2], 0.0,
        z[0], z[1], z[2], 0.0,
        at[0], at[1], at[2], 1.0,
    ];
    (view, projection)
}

/// O que a Intel precisa saber de uma imagem. `None` = sem profundidade, vetores ou câmera: a imagem aparece sem a gerada.
fn constants(taken: &Taken, follows: bool) -> Option<Constants> {
    let depth = taken.depth.as_ref()?;
    let motion = depth.motion.as_ref()?;
    let Shot::Same { views } = taken.shot? else {
        return None;
    };
    if depth.area[2..] != motion.area[2..] {
        return None;
    }
    let (view, projection) = camera(views[0], depth.inverse_metres());
    Some(Constants {
        view,
        projection,
        motion_scale: [
            motion.scale[0] * motion.area[2] as f32,
            motion.scale[1] * motion.area[3] as f32,
        ],
        reset: u32::from(!follows),
        ..Default::default()
    })
}

/// A geração da Intel numa janela sobre a do jogo.
pub(crate) struct Intel {
    /// Antes do resto: a saída dela não pode viver mais que a janela, e a baixa latência acaba depois dos quadros.
    frames: Frames,
    beat: Arc<Beat>,
    child: Child,
    /// A profundidade vale 1 perto.
    reversed: bool,
    registered: bool,
}

impl Intel {
    /// `taken`: uma imagem com profundidade, para saber como ela é.
    pub fn new(
        device: &ID3D12Device,
        queue: &ID3D12CommandQueue,
        factory: &IDXGIFactory2,
        game: HWND,
        desc: &DXGI_SWAP_CHAIN_DESC1,
        taken: &Taken,
    ) -> Result<Self> {
        let library = library().map_err(failed)?;
        let reversed = taken.depth.as_ref().is_none_or(|d| d.reversed);
        let latency = Arc::new(Latency::new(library, device).map_err(failed)?);
        latency.set(true).map_err(failed)?;
        let child = Child::new(game, [desc.Width as i32, desc.Height as i32])?;
        let window = child.handle();
        let lat = latency.clone();
        let frames = Frames::new(lat, device, queue, factory, window, desc, reversed);
        let frames = frames.map_err(failed)?;
        frames.enable(true).map_err(failed)?;
        Ok(Self {
            frames,
            beat: Arc::new(Beat {
                latency,
                count: Mutex::default(),
            }),
            child,
            reversed,
            registered: false,
        })
    }

    #[cfg(test)]
    pub fn status(&self) -> mb_xess::Status {
        self.frames.status().unwrap()
    }

    /// Para provas: a nossa janela, em que daqui em diante só as geradas aparecem ou aparece tudo.
    #[cfg(test)]
    pub fn only_made(&self, on: bool) -> HWND {
        self.frames.show_only_made(on).unwrap();
        self.child.handle()
    }

    pub fn swapchain(&self) -> Result<IDXGISwapChain3> {
        self.frames.swapchain().cast()
    }

    pub fn fits(&self, taken: &Taken) -> bool {
        (taken.depth.as_ref()).is_none_or(|d| d.reversed == self.reversed)
    }

    /// A baixa latência da Intel vale de agora em diante, e o quadro desta imagem. `None` = o jogo ainda não começou nenhum com ela.
    pub fn frame_of(&mut self, taken: &Taken) -> Option<u32> {
        if !self.registered {
            self.registered = true;
            service::outside(Some(self.beat.clone()));
        }
        self.beat.count().of(taken.at)
    }

    /// As entradas do quadro `number`, copiadas já. `false` = esta imagem aparece sem a gerada.
    ///
    /// # Safety
    /// Lista aberta, da fila dada em [`Self::new`]; as texturas de `taken` em `COMMON` e vivas até a placa terminar.
    pub unsafe fn tag(
        &self,
        list: &ID3D12GraphicsCommandList,
        number: u32,
        taken: &Taken,
        follows: bool,
    ) -> Result<bool> {
        let Some(c) = constants(taken, follows) else {
            return Ok(false);
        };
        self.frames.constants(number, &c).map_err(failed)?;
        let depth = taken.depth.as_ref().map(|d| (&d.texture, d.area));
        let motion = (taken.depth.as_ref())
            .and_then(|d| d.motion.as_ref())
            .map(|m| (&m.texture, m.area));
        let image = [0, 0, taken.image.width, taken.image.height];
        // Sem tipo igual ao da saída, a Intel não aceita a imagem sem o HUD.
        // SAFETY: textura viva.
        let same =
            unsafe { taken.texture.GetDesc().Format } == crate::over::plain(taken.image.format);
        let clean = same.then_some((&taken.texture, image));
        for (input, source) in [
            (Input::Depth, depth),
            (Input::Motion, motion),
            (Input::Hudless, clean),
        ] {
            if let Some((texture, area)) = source {
                // Em `COMMON`, ela muda sozinha para ser copiada.
                let rest = D3D12_RESOURCE_STATE_COMMON;
                (self.frames)
                    .tag(list, number, input, texture, rest, area)
                    .map_err(failed)?;
            }
        }
        Ok(true)
    }

    /// Em volta do `Present`. Devolve quantas imagens foram para a tela.
    pub fn present(&self, number: u32, show: impl FnOnce() -> Result<()>) -> Result<u32> {
        // As marcas só servem para medir o tempo: uma recusada não é motivo para ficar sem os quadros.
        let mark = |m| drop(self.beat.latency.mark(number, m));
        mark(Marker::SubmitEnd);
        mark(Marker::PresentStart);
        self.frames.present_id(number).map_err(failed)?;
        show()?;
        mark(Marker::PresentEnd);
        Ok(self.frames.status().map_err(failed)?.presented)
    }

    /// Ocupa a janela do jogo inteira.
    pub fn place(&self, [width, height]: [i32; 2]) -> Result<()> {
        let flags = SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS | SWP_SHOWWINDOW;
        // SAFETY: janela nossa; se acabou com a do jogo, a chamada só falha.
        unsafe {
            SetWindowPos(
                self.child.handle(),
                Some(HWND_TOP),
                0,
                0,
                width,
                height,
                flags,
            )
        }
    }

    /// Só a imagem do jogo, com a baixa latência de sempre.
    pub fn step_aside(&mut self) {
        // SAFETY: janela nossa.
        let _ = unsafe { ShowWindowAsync(self.child.handle(), SW_HIDE) };
        self.leave();
    }

    fn leave(&mut self) {
        if std::mem::take(&mut self.registered) {
            service::outside(None);
        }
    }
}

impl Drop for Intel {
    fn drop(&mut self) {
        self.leave();
    }
}

#[cfg(test)]
mod tests {
    use std::time::Duration;

    use super::*;

    #[test]
    fn each_image_gets_the_number_of_its_own_frame() {
        let (start, ms) = (Instant::now(), Duration::from_millis);
        let mut c = Count::default();
        assert_eq!(c.of(start), None);
        for n in 1..=3 {
            assert_eq!(c.begin(), n);
            let mut told = Vec::new();
            c.deliver(start + ms(16) * n, |n| told.push(n));
            // Um segundo `Present` do mesmo quadro não conta.
            c.deliver(start + ms(16) * n + ms(1), |n| told.push(n));
            assert_eq!(told, [n]);
        }
        // O jogo já está no quatro, e a imagem que chega é a do dois.
        c.begin();
        assert_eq!(c.of(start + ms(31)), Some(2));
        assert_eq!(c.of(start + ms(49)), Some(3));
        // O quatro ainda não foi entregue, e nenhum número se repete.
        assert_eq!(c.of(start + ms(49)), None);
    }

    #[test]
    fn a_point_ahead_falls_in_the_middle_with_its_depth() {
        let half = 0.5f32.atan();
        let fov = Fov {
            left: -half,
            right: half,
            up: half,
            down: -half,
        };
        let pose = Pose::new(Vec3::new(1.0, 2.0, 3.0), mb_vr::math::Quat::from_yaw(0.4));
        // Profundidade ao contrário, com o plano de perto em 0,1 m.
        let (view, projection) = camera(View { pose, fov }, [10.0, 0.0]);
        let times = |p: [f32; 4], m: &[f32; 16]| -> [f32; 4] {
            std::array::from_fn(|j| (0..4).map(|i| p[i] * m[i * 4 + j]).sum())
        };
        let at = |p: Vec3| {
            let [x, y, z] = flip(pose.transform_point(p));
            let c = times(times([x, y, z, 1.0], &view), &projection);
            [c[0] / c[3], c[1] / c[3], c[2] / c[3]]
        };
        let close = |a: [f32; 3], b: [f32; 3]| (0..3).all(|i| (a[i] - b[i]).abs() < 1e-4);
        assert!(close(at(Vec3::new(0.0, 0.0, -4.0)), [0.0, 0.0, 0.025]));
        assert!(close(at(Vec3::new(1.0, -1.0, -2.0)), [1.0, -1.0, 0.05]));
    }
}
