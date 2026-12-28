//! Um DLSS por olho quando o jogo desenha os dois lado a lado e faz uma avaliação só.
//!
//! O jogo entrega ao Streamline a imagem dos dois olhos com a câmera do meio e uma vista (viewport). Aqui cada olho ganha a
//! vista dele, e com ela um histórico: metade dos buffers, a lente, a posição e a escala certas. O Ray Reconstruction usa as
//! matrizes para seguir os reflexos; com a câmera do meio e a lente dos dois, eles ficam fora do lugar.
//!
//! Desligado por padrão. Faltou qualquer coisa num quadro, vale a avaliação do jogo, uma vez só.
//!
//! A ideia de dividir a avaliação, e o cuidado de dar a cada olho cópias só dele, vêm do estudo de `cyberpunk-vr-port`,
//! (c) 2026 dariulone, MIT. As matrizes por olho (lente e quadro anterior) são nossas.
//!
//! Quem usa liga [`note_tags`] e [`evaluate`] aos ganchos de `slSetTag` e `slEvaluateFeature`, e chama [`set_eyes`].

mod copies;
mod math;
pub mod whole;

use std::cell::RefCell;
use std::ffi::{c_char, c_void};
use std::fmt::Write;
use std::sync::atomic::{AtomicBool, AtomicU32, AtomicU64, Ordering::*};
use std::sync::{Mutex, MutexGuard, PoisonError};
use std::time::{Duration, Instant};

use mb_loader::hooks::InlineHook;
use windows::Win32::Graphics::Direct3D12::*;
use windows::core::Interface;

use crate::library::{self, Missing, Original};
use crate::sl::*;
use copies::{Copies, Job, READ, Use, WRITE};
pub use math::Lens;

const MOST_TAGS: usize = 40;
const KEPT: usize = 8;
/// Vistas só nossas, longe das do jogo: DLSS e Ray Reconstruction de cada olho.
const OURS: [[u32; 2]; 2] = [[0x4D42_0001, 0x4D42_0002], [0x4D42_0003, 0x4D42_0004]];
/// Sem avaliar por este tempo, o histórico não vale mais.
const STALE: Duration = Duration::from_millis(250);
const FAILURES: u32 = 3;
const STEP: Duration = Duration::from_millis(20);
const OK: i32 = 0;

pub type SetTag =
    unsafe extern "system-unwind" fn(*const c_void, *const c_void, u32, *mut c_void) -> i32;
pub type Evaluate = unsafe extern "system-unwind" fn(
    u32,
    *const c_void,
    *const *const c_void,
    u32,
    *mut c_void,
) -> i32;
type SetConstants = unsafe extern "C" fn(*const Constants, *const c_void, *const c_void) -> i32;
type SetOptions = unsafe extern "C" fn(*const c_void, *const c_void) -> i32;
type GetFeatureFunction = unsafe extern "C" fn(u32, *const c_char, *mut *mut c_void) -> i32;

static ON: AtomicBool = AtomicBool::new(false);
/// Alguém já pediu alguma coisa daqui. Antes disso nada é lido.
static USED: AtomicBool = AtomicBool::new(false);
static TURN: AtomicU32 = AtomicU32::new(0);
/// Quanto vale um ponto do tremor horizontal do jogo, em pontos de um olho.
static JITTER: AtomicU32 = AtomicU32::new(0x3F80_0000);
/// Idem, na avaliação única do jogo.
static WHOLE_JITTER: AtomicU32 = AtomicU32::new(0x3F80_0000);
static EYES: Mutex<Option<[Lens; 2]>> = Mutex::new(None);
static STATE: Mutex<State> = Mutex::new(State::new());
static HOOKS: Mutex<[Option<InlineHook>; 2]> = Mutex::new([None, None]);
static SET_DLSS: Original = Original::new();
static SET_RAY: Original = Original::new();
/// Avaliações separadas, deixadas como o jogo fez, e com erro.
static COUNT: [AtomicU64; 3] = [const { AtomicU64::new(0) }; 3];
/// Vezes em que o histórico começou de novo.
static FRESH: AtomicU64 = AtomicU64::new(0);

struct State {
    constants: [Option<(usize, u32, Constants)>; KEPT],
    next_constants: usize,
    ray: [Option<(u32, RayOptions)>; KEPT],
    next_ray: usize,
    dlss: Option<(u32, DlssOptions)>,
    copies: Copies,
    last: Option<(Instant, [Lens; 2], u32)>,
    failed: u32,
    why: &'static str,
    tags: String,
}

// SAFETY: os ponteiros guardados (`next`) são sempre nulos; as texturas do D3D12 servem em qualquer thread.
unsafe impl Send for State {}

impl State {
    const fn new() -> Self {
        Self {
            constants: [None; KEPT],
            next_constants: 0,
            ray: [None; KEPT],
            next_ray: 0,
            dlss: None,
            copies: Copies::EMPTY,
            last: None,
            failed: 0,
            why: "",
            tags: String::new(),
        }
    }
}

struct Tags {
    viewport: u32,
    commands: *mut c_void,
    all: Vec<(Tag, Resource)>,
}

thread_local! {
    static TAGS: RefCell<Option<Tags>> = const { RefCell::new(None) };
}

fn lock<T>(m: &Mutex<T>) -> MutexGuard<'_, T> {
    m.lock().unwrap_or_else(PoisonError::into_inner)
}

/// Os olhos em relação à câmera do meio, como o jogo os desenha agora. `None` = ele desenha um só.
pub fn set_eyes(eyes: Option<[Lens; 2]>) {
    *lock(&EYES) = eyes;
}

/// Quanto vale o tremor horizontal que o jogo informa, na imagem lado a lado: na avaliação dele e na de cada olho.
pub fn set_jitter(whole: f32, eye: f32) {
    USED.store(true, Release);
    WHOLE_JITTER.store(whole.to_bits(), Release);
    JITTER.store(eye.to_bits(), Release);
}

pub fn is_on() -> bool {
    ON.load(Acquire)
}

/// Só guarda o que o jogo entrega, para [`describe`].
pub fn observe() -> Result<(), String> {
    USED.store(true, Release);
    install_options()
}

/// Passa a separar. Precisa de [`crate::watch_cameras`] ligado. Repetir não faz mal.
pub fn turn_on(log: impl Fn(&str) + Send + 'static) -> Result<(), String> {
    if ON.swap(true, SeqCst) {
        return Ok(());
    }
    {
        let mut state = lock(&STATE);
        state.failed = 0;
        state.last = None;
    }
    USED.store(true, Release);
    let turn = TURN.fetch_add(1, SeqCst) + 1;
    let worker = move || {
        let mut said = String::new();
        while ON.load(Acquire) && TURN.load(Acquire) == turn {
            if let Err(e) = prepare()
                && e != said
            {
                log(&format!("DLSS por olho: {e}"));
                said = e;
            }
            std::thread::sleep(STEP);
        }
        if TURN.load(Acquire) == turn {
            lock(&STATE).copies.clear();
        }
    };
    std::thread::Builder::new()
        .name("modbridge-dlss".into())
        .spawn(worker)
        .map(drop)
        .map_err(|e| {
            ON.store(false, SeqCst);
            e.to_string()
        })
}

pub fn turn_off() {
    ON.store(false, SeqCst);
}

/// Cria o que falta e engancha as opções, fora das threads do jogo.
fn prepare() -> Result<(), String> {
    install_options()?;
    let wanted = lock(&STATE).copies.take_wanted();
    if wanted.is_empty() {
        return Ok(());
    }
    let made = wanted.make().map_err(|e| {
        ON.store(false, SeqCst);
        format!("sem memória de vídeo para as cópias; volta a ser um só: {e}")
    })?;
    lock(&STATE).copies.put(made);
    Ok(())
}

fn install_options() -> Result<(), String> {
    let mut hooks = lock(&HOOKS);
    if hooks.iter().all(Option::is_some) {
        return Ok(());
    }
    let reason = |m| match m {
        Missing::Absent => "o jogo não usa o Streamline".to_string(),
        Missing::Idle => "ainda não começou".to_string(),
        Missing::Reason(r) | Missing::Refused(r) => r,
    };
    let get = library::loaded("sl.interposer.dll")
        .and_then(|m| m.function(c"slGetFeatureFunction"))
        .map_err(reason)?;
    // SAFETY: função exportada pelo Streamline 2 com esta assinatura; é segura entre threads (sl_core_api.h).
    let get = unsafe { std::mem::transmute::<usize, GetFeatureFunction>(get) };
    let all = [
        (
            DLSS,
            c"slDLSSSetOptions",
            on_dlss as *const () as usize,
            &SET_DLSS,
        ),
        (
            RAY_RECONSTRUCTION,
            c"slDLSSDSetOptions",
            on_ray as *const () as usize,
            &SET_RAY,
        ),
    ];
    for (hook, (feature, name, detour, original)) in hooks.iter_mut().zip(all) {
        if hook.is_some() {
            continue;
        }
        let mut function = std::ptr::null_mut();
        // SAFETY: nome terminado em zero e saída válida. Sem o recurso carregado ela responde com erro.
        let found = unsafe { get(feature, name.as_ptr(), &mut function) };
        if found == OK && !function.is_null() {
            // SAFETY: função do Streamline, com a assinatura do desvio. O plugin fica até o jogo fechar.
            *hook = Some(
                unsafe { library::install(function as usize, detour, original) }.map_err(reason)?,
            );
        }
    }
    Ok(())
}

fn ours(viewport: u32) -> bool {
    OURS.iter().flatten().any(|v| *v == viewport)
}

/// # Safety
/// `viewport` é nulo ou aponta para um `sl::ViewportHandle`.
unsafe fn value(viewport: *const c_void) -> Option<u32> {
    // SAFETY: contrato desta função.
    unsafe { viewport.cast::<Viewport>().as_ref() }.map(|v| v.value)
}

unsafe extern "C" fn on_dlss(viewport: *const c_void, options: *const c_void) -> i32 {
    // SAFETY: argumentos do jogo para `slDLSSSetOptions`.
    unsafe {
        if let (Some(v), Some(o)) = (value(viewport), options.cast::<DlssOptions>().as_ref())
            && !ours(v)
        {
            let mut o = *o;
            o.base.next = std::ptr::null();
            lock(&STATE).dlss = Some((v, o));
        }
        SET_DLSS.get::<SetOptions>()(viewport, options)
    }
}

unsafe extern "C" fn on_ray(viewport: *const c_void, options: *const c_void) -> i32 {
    // SAFETY: argumentos do jogo para `slDLSSDSetOptions`.
    unsafe {
        if let (Some(v), Some(o)) = (value(viewport), options.cast::<RayOptions>().as_ref())
            && !ours(v)
        {
            let mut o = *o;
            o.base.next = std::ptr::null();
            let state = &mut *lock(&STATE);
            state.ray[state.next_ray] = Some((v, o));
            state.next_ray = (state.next_ray + 1) % KEPT;
        }
        SET_RAY.get::<SetOptions>()(viewport, options)
    }
}

/// O jogo desenha os dois olhos neste quadro? A escala dele conta com a largura dos dois.
fn side_by_side(c: &Constants) -> bool {
    let [x, y] = c.motion_scale;
    y != 0.0 && (2.0 * x - y).abs() < 1e-3 * y.abs()
}

/// Em toda chamada do jogo a `slSetConstants`. `Some` = o que entregar no lugar.
///
/// # Safety
/// Argumentos de uma chamada válida.
pub(crate) unsafe fn on_constants(
    values: *const c_void,
    frame: *const c_void,
    viewport: *const c_void,
) -> Option<Constants> {
    if !USED.load(Acquire) {
        return None;
    }
    // SAFETY: contrato desta função; o tipo é conferido antes do resto.
    let (mut c, v) = unsafe {
        let base = values.cast::<Base>().as_ref()?;
        if base.kind != CONSTANTS || !(1..=2).contains(&base.version) {
            return None;
        }
        (*values.cast::<Constants>(), value(viewport)?)
    };
    let next = std::mem::replace(&mut c.base.next, std::ptr::null());
    {
        let state = &mut *lock(&STATE);
        // SAFETY: contrato desta função.
        let number = unsafe { crate::number_of(frame) };
        state.constants[state.next_constants] = Some((number, v, c));
        state.next_constants = (state.next_constants + 1) % KEPT;
    }
    let scale = f32::from_bits(WHOLE_JITTER.load(Acquire));
    (scale != 1.0 && side_by_side(&c)).then(|| {
        c.jitter[0] *= scale;
        c.base.next = next;
        c
    })
}

/// Em toda chamada do jogo a `slSetTag`, na thread que depois avalia.
///
/// # Safety
/// Argumentos de uma chamada válida.
pub unsafe fn note_tags(
    viewport: *const c_void,
    tags: *const c_void,
    count: u32,
    commands: *mut c_void,
) {
    if !(ON.load(Acquire) || whole::wanted()) || tags.is_null() || count > 64 {
        return;
    }
    // SAFETY: contrato desta função.
    let (Some(viewport), tags) = (unsafe {
        (
            value(viewport),
            std::slice::from_raw_parts(tags.cast::<Tag>(), count as usize),
        )
    }) else {
        return;
    };
    TAGS.with_borrow_mut(|held| {
        let same =
            |t: &Tags| t.viewport == viewport && (t.commands == commands || commands.is_null());
        if !held.as_ref().is_some_and(same) {
            let all = held.take().map_or_else(Vec::new, |mut t| {
                t.all.clear();
                t.all
            });
            *held = Some(Tags {
                viewport,
                commands,
                all,
            });
        }
        let Some(held) = held else { return };
        for tag in tags {
            held.all.retain(|(t, _)| t.buffer != tag.buffer);
            // SAFETY: nulo ou a descrição, viva durante a chamada.
            let resource = unsafe { tag.resource.as_ref() }.filter(|r| !r.native.is_null());
            if let Some(r) = resource
                && held.all.len() < MOST_TAGS
            {
                let (mut tag, mut r) = (*tag, *r);
                (tag.base.next, r.base.next) = (std::ptr::null(), std::ptr::null());
                held.all.push((tag, r));
            }
        }
    });
}

/// Cada textura de uma chamada a `slSetTag`: tipo, `ID3D12Resource`, estado e área (topo, esquerda, largura, altura).
///
/// # Safety
/// Argumentos de uma chamada válida.
pub unsafe fn each_tag(
    tags: *const c_void,
    count: u32,
    mut each: impl FnMut(u32, *mut c_void, u32, [u32; 4]),
) {
    if tags.is_null() || count > 64 {
        return;
    }
    // SAFETY: contrato desta função.
    unsafe {
        for tag in std::slice::from_raw_parts(tags.cast::<Tag>(), count as usize) {
            if let Some(r) = tag.resource.as_ref().filter(|r| !r.native.is_null()) {
                each(tag.buffer, r.native, r.state, tag.extent);
            }
        }
    }
}

/// Uma etiqueta do jogo, a textura e a parte usada: esquerda, topo, largura e altura.
struct Buffer {
    tag: Tag,
    resource: Resource,
    texture: ID3D12Resource,
    area: [u32; 4],
    depth: bool,
}

impl Buffer {
    /// # Safety
    /// A etiqueta é de uma textura viva.
    unsafe fn new((tag, resource): (Tag, Resource)) -> Option<Self> {
        // SAFETY: contrato desta função.
        let texture = unsafe { ID3D12Resource::from_raw_borrowed(&resource.native) }?.clone();
        let (size, depth) = copies::describe(&texture)?;
        let area = match tag.extent {
            [_, _, 0, _] | [_, _, _, 0] => [0, 0, size[0], size[1]],
            [top, left, width, height] => [left, top, width, height],
        };
        Some(Self {
            tag,
            resource,
            texture,
            area,
            depth,
        })
    }

    fn state(&self) -> D3D12_RESOURCE_STATES {
        D3D12_RESOURCE_STATES(self.resource.state as i32)
    }

    fn half(&self, eye: usize) -> [u32; 4] {
        let [left, top, width, height] = self.area;
        [left + eye as u32 * (width / 2), top, width / 2, height]
    }
}

/// O lugar de `slEvaluateFeature`. `None` = não mexemos: chame a original.
///
/// # Safety
/// Argumentos do jogo para `slEvaluateFeature`; `original` e `set_tag` são as funções sem desvio.
pub unsafe fn evaluate(
    feature: u32,
    frame: *const c_void,
    inputs: *const *const c_void,
    count: u32,
    commands: *mut c_void,
    (original, set_tag): (Evaluate, SetTag),
) -> Option<i32> {
    let other = whole::wanted();
    if !(ON.load(Acquire) || other) || !matches!(feature, DLSS | RAY_RECONSTRUCTION) {
        return None;
    }
    let tags = TAGS.with_borrow_mut(Option::take);
    let mut state = lock(&STATE);
    let state = &mut *state;
    let call = Call {
        feature,
        frame,
        commands,
        original,
        set_tag,
    };
    // SAFETY: contrato desta função.
    let done = unsafe {
        let inputs = if inputs.is_null() || count > 16 {
            &[]
        } else {
            std::slice::from_raw_parts(inputs, count as usize)
        };
        match (inputs.first(), &tags) {
            (Some(v), Some(t)) if other => whole::give(state, feature, frame, *v, commands, t),
            _ if other => Err("sem os buffers do quadro"),
            _ => split(state, &call, inputs, tags.as_ref()),
        }
    };
    // O vetor volta, para não alocar a cada quadro.
    TAGS.with_borrow_mut(|held| {
        if let Some(mut t) = tags {
            t.all.clear();
            t.commands = std::ptr::null_mut();
            *held = Some(t);
        }
    });
    match done {
        Ok(()) => {
            COUNT[0].fetch_add(1, Relaxed);
            state.failed = 0;
            if other {
                return Some(OK);
            }
            state.last = Some((Instant::now(), lock(&EYES).unwrap_or_default(), feature));
            Some(OK)
        }
        Err(why) => {
            COUNT[1].fetch_add(1, Relaxed);
            state.why = why;
            None
        }
    }
}

struct Call {
    feature: u32,
    frame: *const c_void,
    commands: *mut c_void,
    original: Evaluate,
    set_tag: SetTag,
}

/// # Safety
/// Como em [`evaluate`].
unsafe fn split(
    state: &mut State,
    call: &Call,
    inputs: &[*const c_void],
    tags: Option<&Tags>,
) -> Result<(), &'static str> {
    let ray = call.feature == RAY_RECONSTRUCTION;
    let eyes = (*lock(&EYES)).ok_or("o jogo não desenha os dois olhos")?;
    let first = inputs.first().ok_or("sem a vista")?;
    // SAFETY: a primeira entrada é a vista (conferido no jogo e pelo tipo, abaixo).
    let whole = unsafe { first.cast::<Viewport>().as_ref() }.ok_or("sem a vista")?;
    let tags = tags
        .filter(|t| t.commands == call.commands && t.viewport == whole.value)
        .ok_or("sem os buffers do quadro")?;
    // SAFETY: argumento do jogo para a avaliação em andamento.
    let number = unsafe { crate::number_of(call.frame) };
    let constants = (state.constants.iter().flatten())
        .filter(|(f, v, _)| (*f, *v) == (number, whole.value))
        .map(|(_, _, c)| *c)
        .next_back()
        .ok_or("sem as constantes do quadro")?;
    if !side_by_side(&constants) {
        return Err("o quadro tem uma imagem só");
    }
    let set_constants = crate::camera::original_set_constants().ok_or("sem slSetConstants")?;
    // As do quadro certo são as que estão no lugar da câmera dele.
    let ray_options = ray
        .then(|| {
            (state.ray.iter().flatten())
                .find(|(v, o)| *v == whole.value && math::matches(o, &constants))
                .map(|(_, o)| *o)
                .ok_or("sem as opções do Ray Reconstruction")
        })
        .transpose()?;
    let dlss_options = (!ray)
        .then(|| {
            (state.dlss.filter(|(v, _)| *v == whole.value))
                .map(|(_, o)| o)
                .ok_or("sem as opções do DLSS")
        })
        .transpose()?;

    let mut buffers = Vec::with_capacity(tags.all.len());
    let mut others = Vec::new();
    for t in &tags.all {
        // SAFETY: as etiquetas são deste quadro, na mesma lista.
        match unsafe { Buffer::new(*t) } {
            Some(b) => buffers.push(b),
            None => others.push(*t),
        }
    }
    let size_of = |kind| {
        let b = buffers.iter().find(|b| b.tag.buffer == kind)?;
        Some([b.area[2], b.area[3]])
    };
    let input = size_of(INPUT_COLOR).ok_or("sem a cor de entrada")?;
    let output = size_of(OUTPUT_COLOR).ok_or("sem a saída")?;
    if [input[0], output[0]].iter().any(|w| *w < 64 || w % 2 != 0) {
        return Err("largura ímpar");
    }

    // Tudo pronto antes de gravar qualquer coisa. Pede todas as que faltam de uma vez.
    let mut missing = false;
    let mut plan = Vec::with_capacity(2 * buffers.len());
    let mut depths = Vec::new();
    let mut result = None;
    for b in &buffers {
        let kind = b.tag.buffer;
        let size = [b.area[2], b.area[3]];
        if kind == OUTPUT_COLOR {
            // O esquerdo já está no canto: escreve direto.
            let half = b.half(1);
            result = state
                .copies
                .get(&b.texture, kind, Use::Output, [half[2], half[3]]);
            missing |= result.is_none();
            continue;
        }
        if size != input {
            continue;
        }
        let mut from = (b.texture.clone(), b.state());
        if b.depth {
            let whole = copies::describe(&b.texture).map_or(size, |(s, _)| s);
            match state.copies.get(&b.texture, kind, Use::Whole, whole) {
                Some(copy) => {
                    depths.push(Job {
                        from: b.texture.clone(),
                        from_state: b.state(),
                        to: copy.clone(),
                        to_state: D3D12_RESOURCE_STATE_COPY_DEST,
                        area: None,
                        at: [0, 0],
                    });
                    from = (copy, D3D12_RESOURCE_STATE_COPY_DEST);
                }
                None => missing = true,
            }
        }
        for eye in 0..2 {
            let half = b.half(eye);
            let size = [half[2], half[3]];
            match state.copies.get(&b.texture, kind, Use::Input(eye), size) {
                Some(to) => plan.push((
                    kind,
                    eye,
                    Job {
                        from: from.0.clone(),
                        from_state: from.1,
                        to,
                        to_state: READ,
                        area: Some(half),
                        at: [0, 0],
                    },
                )),
                None => missing = true,
            }
        }
    }
    let Some(result) = result.filter(|_| !missing) else {
        return Err("as cópias ainda não estão prontas");
    };
    let jitter = f32::from_bits(JITTER.load(Acquire));
    let views = eyes.map(|e| math::constants(&constants, e, jitter));
    let [Some(left), Some(right)] = views else {
        return Err("a câmera do quadro não faz sentido");
    };
    // SAFETY: a lista aberta do jogo.
    let list = unsafe { ID3D12GraphicsCommandList::from_raw_borrowed(&call.commands) }
        .ok_or("sem a lista de comandos")?;

    let fresh = state
        .last
        .is_none_or(|(at, e, f)| at.elapsed() > STALE || e != eyes || f != call.feature);
    FRESH.fetch_add(u64::from(fresh), Relaxed);
    if state.tags.is_empty() {
        state.tags = describe_tags(&buffers, &others);
    }
    let jobs: Vec<Job> = plan.iter().map(|(_, _, j)| copy_of(j)).collect();
    // SAFETY: lista aberta; estados ditos pelo jogo e pelas nossas texturas.
    unsafe {
        let ours = depths.iter().chain(&jobs).map(|j| &j.to);
        copies::hold(list, ours.chain([&result]));
        if !depths.is_empty() {
            copies::run(list, &depths);
        }
        copies::run(list, &jobs);
    }
    for (eye, mut values) in [left, right].into_iter().enumerate() {
        if fresh {
            values.flags[RESET] = 1;
        }
        let mut handle = *whole;
        handle.base.next = std::ptr::null();
        handle.value = OURS[usize::from(ray)][eye];
        let handle = (&raw const handle).cast::<c_void>();
        let size = [output[0] / 2, output[1]];
        // SAFETY: funções do Streamline, com estruturas completas que vivem até o fim da chamada, na thread e na lista em que o
        // jogo ia avaliar.
        let codes = unsafe {
            let options = if let Some(o) = &ray_options {
                let mut o = math::ray(o, eyes[eye]);
                o.output = size;
                SET_RAY.get::<SetOptions>()(handle, (&raw const o).cast())
            } else if let Some(mut o) = dlss_options {
                o.output = size;
                SET_DLSS.get::<SetOptions>()(handle, (&raw const o).cast())
            } else {
                OK
            };
            let set = std::mem::transmute::<usize, SetConstants>(set_constants);
            let constants = set(&values, call.frame, handle);
            // As descrições têm de ficar no lugar até a avaliação.
            let mut resources: Vec<Resource> = Vec::with_capacity(MOST_TAGS);
            let mut list_tags: Vec<Tag> = Vec::with_capacity(MOST_TAGS);
            for b in &buffers {
                let kind = b.tag.buffer;
                let (mut tag, mut resource) = (b.tag, b.resource);
                let own = plan.iter().find(|(k, e, _)| (*k, *e) == (kind, eye));
                let replaced = match own {
                    Some((_, _, job)) => {
                        Some((&job.to, READ, [job.area.unwrap_or_default()[2], b.area[3]]))
                    }
                    None if kind == OUTPUT_COLOR && eye == 1 => Some((&result, WRITE, size)),
                    None => None,
                };
                if let Some((texture, state, [w, h])) = replaced {
                    resource.native = texture.as_raw();
                    resource.state = state.0 as u32;
                    resource.rest = [0; 11];
                    tag.extent = [0, 0, w, h];
                    tag.lifecycle = VALID_UNTIL_PRESENT;
                } else if kind == OUTPUT_COLOR {
                    let [left, top, w, h] = b.half(0);
                    tag.extent = [top, left, w, h];
                }
                resources.push(resource);
                list_tags.push(tag);
            }
            for (tag, resource) in &others {
                resources.push(*resource);
                list_tags.push(*tag);
            }
            for (tag, resource) in list_tags.iter_mut().zip(&resources) {
                tag.resource = resource;
            }
            let tagged = (call.set_tag)(
                handle,
                list_tags.as_ptr().cast(),
                list_tags.len() as u32,
                call.commands,
            );
            let mut given: Vec<*const c_void> = inputs.to_vec();
            given[0] = handle;
            let done = (call.original)(
                call.feature,
                call.frame,
                given.as_ptr(),
                given.len() as u32,
                call.commands,
            );
            [options, constants, tagged, done]
        };
        if codes.iter().any(|c| *c != OK) {
            COUNT[2].fetch_add(1, Relaxed);
            state.failed += 1;
            state.last = None;
            state.tags =
                format!("olho {eye}: respostas {codes:?} (opções, constantes, buffers, avaliação)");
            if state.failed >= FAILURES {
                ON.store(false, SeqCst);
            }
            return Err("o Streamline recusou");
        }
    }
    let Some(target) = buffers.iter().find(|b| b.tag.buffer == OUTPUT_COLOR) else {
        return Err("sem a saída");
    };
    let half = target.half(1);
    // SAFETY: como acima; a avaliação devolve a saída ao estado da etiqueta.
    unsafe {
        copies::run(
            list,
            &[Job {
                from: result,
                from_state: WRITE,
                to: target.texture.clone(),
                to_state: target.state(),
                area: Some([0, 0, half[2], half[3]]),
                at: [half[0], half[1]],
            }],
        );
    }
    Ok(())
}

fn copy_of(j: &Job) -> Job {
    Job {
        from: j.from.clone(),
        to: j.to.clone(),
        ..*j
    }
}

fn describe_tags(buffers: &[Buffer], others: &[(Tag, Resource)]) -> String {
    let mut out = String::new();
    for b in buffers {
        // SAFETY: textura viva.
        let format = unsafe { b.texture.GetDesc() }.Format.0;
        let _ = write!(
            out,
            "\n  buffer {}: {:?}, formato {format}, estado {:#x}, validade {}",
            b.tag.buffer, b.area, b.resource.state, b.tag.lifecycle
        );
    }
    let _ = write!(
        out,
        "\n  outros: {:?}",
        others.iter().map(|(t, _)| t.buffer).collect::<Vec<_>>()
    );
    out
}

/// O tremor que o jogo disse para o quadro `frame`.
pub fn jitter_of(frame: usize) -> Option<[f32; 2]> {
    let state = lock(&STATE);
    (1..=KEPT)
        .filter_map(|i| state.constants[(state.next_constants + KEPT - i) % KEPT])
        .find(|(f, ..)| *f == frame)
        .map(|(.., c)| c.jitter)
}

/// Quantas foram separadas, para o log.
pub fn summary() -> String {
    let [split, left, failed] = [0, 1, 2].map(|i| COUNT[i].load(Relaxed));
    let state = lock(&STATE);
    format!(
        "DLSS por olho: {split} quadros separados, {left} como o jogo fez, {failed} com erro, {} recomeços, {} texturas; {}",
        FRESH.load(Relaxed),
        state.copies.count(),
        if state.why.is_empty() {
            "sem recusa"
        } else {
            state.why
        }
    )
}

/// O que o jogo entregou por último, para conferir com ele aberto.
pub fn describe() -> String {
    let state = lock(&STATE);
    let mut out = String::new();
    for i in 1..=4 {
        if let Some((frame, v, c)) = state.constants[(state.next_constants + KEPT - i) % KEPT] {
            let _ = writeln!(
                out,
                "quadro {frame:#x} vista {v}: tremor {:?}, escala {:?}, pinhole {:?}, fov {}, aspecto {}, marcas {:?}",
                c.jitter, c.motion_scale, c.pinhole, c.fov, c.aspect, c.flags
            );
        }
    }
    if let Some((_, _, c)) = state.constants[(state.next_constants + KEPT - 1) % KEPT] {
        let _ = writeln!(
            out,
            "posição {:?} direita {:?}\nlente {:?}\nquadro anterior {:?}",
            c.position, c.right, c.view_to_clip, c.clip_to_previous
        );
    }
    match state.ray[(state.next_ray + KEPT - 1) % KEPT] {
        Some((v, o)) => {
            let _ = writeln!(
                out,
                "Ray Reconstruction, vista {v}, versão {}: modo {}, saída {:?}, ajustes {:x?} {:x?}\n  mundo->vista {:?}\n  vista->mundo {:?}",
                o.base.version,
                o.mode,
                o.output,
                o.middle,
                o.rest,
                o.world_to_view,
                o.view_to_world
            );
        }
        None => out.push_str("sem opções do Ray Reconstruction\n"),
    }
    if let Some((v, o)) = state.dlss {
        let _ = writeln!(
            out,
            "DLSS, vista {v}, versão {}: modo {}, saída {:?}",
            o.base.version, o.mode, o.output
        );
    }
    let _ = writeln!(out, "buffers:{}", state.tags);
    out
}

#[cfg(test)]
mod tests;
