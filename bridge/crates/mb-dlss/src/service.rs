//! O DLSS do mod ligado a um jogo: abre a biblioteca fora da thread de desenho, amplia cada quadro entregue e, se algo falha, deixa o
//! do jogo valer. Quem conhece o jogo só monta o [`Given`].

use std::path::PathBuf;
use std::sync::atomic::{AtomicU32, AtomicU64, Ordering::*};
use std::sync::{Mutex, PoisonError};
use std::time::{Duration, Instant};

use windows::Win32::Graphics::Direct3D12::{
    D3D12_RESOURCE_STATES, ID3D12Device, ID3D12GraphicsCommandList, ID3D12Resource,
};

use crate::crisp::{Crisp12, Whole};
use crate::eyes::{Eyes, View};
use crate::keep;
use crate::later;
use crate::layers::{self, Layers};
use crate::{Camera, D3d12, Frame, Guide, Mode, Noise, Runtime, Setup};

/// Uma textura do jogo, no estado em que está, e a parte usada: esquerda, topo, largura e altura.
pub struct Part<'a> {
    pub texture: &'a ID3D12Resource,
    pub state: D3D12_RESOURCE_STATES,
    pub area: [u32; 4],
}

impl Part<'_> {
    fn from(&self) -> [u32; 2] {
        [self.area[0], self.area[1]]
    }

    fn size(&self) -> [u32; 2] {
        [self.area[2], self.area[3]]
    }
}

/// Um quadro do jogo, antes de ser ampliado. Com dois olhos, eles vêm lado a lado.
pub struct Given<'a> {
    /// Aberta.
    pub list: &'a ID3D12GraphicsCommandList,
    /// Todas voltam no mesmo estado.
    pub color: Part<'a>,
    pub depth: Part<'a>,
    /// Por ponto, de onde ele veio.
    pub motion: Part<'a>,
    pub output: Part<'a>,
    /// Uma por imagem, da esquerda para a direita.
    pub views: &'a [View],
    /// Cor linear, antes do ajuste de brilho do jogo.
    pub hdr: bool,
    /// Perto = 1 e longe = 0.
    pub depth_reversed: bool,
    pub reset: bool,
    pub noise: Noise,
    /// Com ruído, pelo menos [`Guide::NEEDED`].
    pub guides: &'a [(Guide, Part<'a>)],
}

/// Quantas imagens seguidas podem ter cada uma o seu passado: ver [`draw_in`].
pub const HISTORIES: usize = 2;

/// As listas de comandos abertas antes da anotação já foram embora.
const SETTLE: Duration = Duration::from_millis(500);

type Say = Box<dyn Fn(&str) + Send>;

enum Ready {
    No,
    Opening,
    Yes(Box<([Eyes<D3d12>; HISTORIES], Layers, Finish)>),
    /// Não insiste: a razão já foi dita.
    Never(String),
}

/// A nitidez, aberta só quando alguém a pede.
#[derive(Default)]
enum Finish {
    #[default]
    No,
    Yes(Box<Crisp12>),
    /// Falhou: a imagem continua, sem ela.
    Never,
}

impl Finish {
    /// # Safety
    /// Ver [`Crisp12::draw`].
    unsafe fn draw(&mut self, g: &Given<'_>, strength: f32) -> windows::core::Result<()> {
        if matches!(self, Self::No) {
            let mut device: Option<ID3D12Device> = None;
            // SAFETY: textura viva.
            unsafe { g.output.texture.GetDevice(&mut device) }?;
            let device = device.ok_or_else(windows::core::Error::empty)?;
            *self = Self::Yes(Box::new(Crisp12::new(&device)?));
        }
        let Self::Yes(crisp) = self else {
            return Ok(());
        };
        let whole = Whole {
            texture: g.output.texture,
            area: g.output.area,
            views: g.views.len() as u32,
            hdr: g.hdr,
        };
        // SAFETY: contrato desta função.
        unsafe { crisp.draw(g.list, &whole, strength) }
    }
}

/// De 0 a 1, nos bits de um `f32`.
static SHARPNESS: AtomicU32 = AtomicU32::new(0);

/// A nitidez posta depois do DLSS, de 0 a 1, em qualquer versão do Direct3D. Vale no próximo quadro.
pub fn sharpen(strength: f32) {
    SHARPNESS.store(strength.clamp(0.0, 1.0).to_bits(), Relaxed);
}

/// O que [`sharpen`] pediu.
pub fn sharpness() -> f32 {
    f32::from_bits(SHARPNESS.load(Relaxed))
}

static READY: Mutex<Ready> = Mutex::new(Ready::No);
static SAY: Mutex<Option<Say>> = Mutex::new(None);
static FOLDERS: Mutex<Vec<PathBuf>> = Mutex::new(Vec::new());
static FRAMES: AtomicU64 = AtomicU64::new(0);
static LEFT: AtomicU64 = AtomicU64::new(0);

fn lock<T>(m: &Mutex<T>) -> std::sync::MutexGuard<'_, T> {
    m.lock().unwrap_or_else(PoisonError::into_inner)
}

/// `folders`: onde procurar `nvngx_dlss.dll`, em ordem. `say` recebe o que vale a pena ir para o log.
pub fn configure(folders: Vec<PathBuf>, say: impl Fn(&str) + Send + 'static) {
    *lock(&FOLDERS) = folders;
    *lock(&SAY) = Some(Box::new(say));
}

/// As pastas de [`configure`].
pub fn folders() -> Vec<PathBuf> {
    lock(&FOLDERS).clone()
}

pub(crate) fn say(text: &str) {
    if let Some(say) = &*lock(&SAY) {
        say(text);
    }
}

pub fn summary() -> String {
    let ready = match &*lock(&READY) {
        Ready::No => "não pedido".into(),
        Ready::Opening => "abrindo".into(),
        Ready::Yes(_) => "pronto".into(),
        Ready::Never(why) => format!("parado: {why}"),
    };
    let (ours, left) = (FRAMES.load(Relaxed), LEFT.load(Relaxed));
    let made = crate::MADE.load(Relaxed);
    format!(
        "DLSS do mod: {ready}, criado {made} vezes, {ours} quadros nossos, {left} deixados para o do jogo"
    )
}

fn open(device: ID3D12Device) -> Result<(), String> {
    let folders = lock(&FOLDERS).clone();
    let work = move || {
        let start = Instant::now();
        crate::later::prepare(&device);
        let folders: Vec<_> = folders.iter().map(PathBuf::as_path).collect();
        let opened = Runtime::<D3d12>::open(&device, &folders, &std::env::temp_dir());
        let (ready, text) = match opened {
            Ok(r) => (
                Ready::Yes(Box::new((
                    Eyes::several(r),
                    Layers::default(),
                    Finish::default(),
                ))),
                "DLSS do mod pronto".into(),
            ),
            Err(e) => (Ready::Never(e.clone()), format!("sem o DLSS do mod: {e}")),
        };
        std::thread::sleep(SETTLE.saturating_sub(start.elapsed()));
        *lock(&READY) = ready;
        say(&text);
    };
    std::thread::Builder::new()
        .name("modbridge-dlss".into())
        .spawn(work)
        .map(drop)
        .map_err(|e| e.to_string())
}

/// Amplia o quadro. `false` = não foi desta vez: vale o que o jogo faria. Na thread de desenho, sem esperar por ninguém.
///
/// # Safety
/// A lista e as texturas são do mesmo device, no estado descrito em [`Given`], e vivem até a placa terminar.
pub unsafe fn draw(g: &Given<'_>) -> bool {
    // SAFETY: contrato desta função.
    unsafe { draw_in(0, g) }
}

/// O mesmo, com o passado de número `history`: para um jogo que desenha um olho e depois o outro, cada um numa imagem inteira.
///
/// # Safety
/// Ver [`draw`].
pub unsafe fn draw_in(history: usize, g: &Given<'_>) -> bool {
    // SAFETY: contrato desta função.
    let done = unsafe { attempt(history.min(HISTORIES - 1), g) };
    let count = if done { &FRAMES } else { &LEFT };
    count.fetch_add(1, Relaxed);
    done
}

/// # Safety
/// Ver [`draw`].
unsafe fn attempt(history: usize, g: &Given<'_>) -> bool {
    let Ok(mut ready) = READY.try_lock() else {
        return false;
    };
    let eyes = match &mut *ready {
        Ready::Yes(eyes) => eyes,
        Ready::No => {
            let mut device: Option<ID3D12Device> = None;
            // SAFETY: textura viva durante a chamada.
            let got = unsafe { g.color.texture.GetDevice(&mut device) };
            *ready = match (got, device) {
                (Ok(()), Some(d)) => match keep::watch(g.list).and_then(|()| open(d)) {
                    Ok(()) => Ready::Opening,
                    Err(e) => Ready::Never(e),
                },
                _ => Ready::Never("sem o device do jogo".into()),
            };
            return false;
        }
        _ => return false,
    };
    let (input, output) = (g.color.size(), g.output.size());
    let setup = Setup {
        mode: Mode::of(input, output),
        input,
        output,
        hdr: g.hdr,
        depth_reversed: g.depth_reversed,
        noise: g.noise,
    };
    let (eyes, split, finish) = &mut **eyes;
    let count = g.views.len();
    if eyes[history].must_wait(setup, count) || split.must_wait() {
        eyes[history].tidy();
        split.tidy();
        return false;
    }
    let guides: Vec<_> = (g.guides.iter())
        .filter(|(guide, _)| !layers::is_whole(*guide))
        .map(|(guide, p)| (*guide, p.texture, p.from()))
        .collect();
    let frame = Frame {
        color: g.color.texture,
        color_from: g.color.from(),
        depth: g.depth.texture,
        depth_from: g.depth.from(),
        motion: g.motion.texture,
        motion_from: g.motion.from(),
        motion_scale: [0.0; 2],
        output: g.output.texture,
        output_from: g.output.from(),
        jitter: [0.0; 2],
        camera: Camera::default(),
        guides: &guides,
        reset: g.reset,
    };
    // SAFETY: contrato desta função.
    let done = unsafe {
        keep::around(g.list, || {
            let own = split.split(g.list, &g.motion, g.guides, g.views.len())?;
            let inputs: Vec<_> = [&g.color, &g.depth, &g.motion]
                .into_iter()
                .chain(g.guides.iter().map(|(_, p)| p))
                .collect();
            layers::ready(g.list, &inputs, &g.output, false);
            let done = eyes[history].draw(g.list, setup, g.views, &own, &frame);
            let strength = sharpness();
            if done.is_ok()
                && strength > 0.0
                && let Err(e) = finish.draw(g, strength)
            {
                say(&format!("sem a nitidez: {e}"));
                *finish = Finish::Never;
            }
            layers::ready(g.list, &inputs, &g.output, true);
            done
        })
    };
    // SAFETY: a lista continua aberta; a ampliação fica fora de passos de desenho, que não aceitam cálculo.
    unsafe { later::seal(g.list) };
    let Some(done) = done else {
        return false;
    };
    match done {
        Ok(true) => {
            let mode = setup.mode;
            say(&format!(
                "DLSS do mod: {mode:?}, {} imagem(ns), {input:?} para {output:?}, ruído {:?}",
                g.views.len(),
                g.noise
            ));
            true
        }
        Ok(false) => true,
        Err(e) => {
            say(&format!("o DLSS do mod parou: {e}"));
            *ready = Ready::Never(e);
            false
        }
    }
}
