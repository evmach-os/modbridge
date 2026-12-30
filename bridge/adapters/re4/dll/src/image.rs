//! A imagem do ModBridge no jogo: o DLSS no lugar do FSR 2 dele, no monitor e no headset.
//!
//! O jogo não tem DLSS, mas entrega ao FSR 2 o mesmo que o nosso precisa (`mb-fsr2`). Aqui só se diz ao motor em que tamanho desenhar.
//! Na mesma passagem ficam guardadas a câmera, a profundidade e o movimento de cada imagem, para os quadros gerados.
//! O ajuste é do motor: a opção da pessoa, que o jogo guarda, não muda, e volta a valer quando o nosso é desligado.

mod frames;
mod scene;

use std::path::Path;
use std::sync::atomic::{AtomicBool, AtomicU32, Ordering::*};
use std::sync::{Mutex, MutexGuard, OnceLock, PoisonError};
use std::time::{Duration, Instant};

use mb_dlss::seats::Seats;
use mb_dlss::service;
use mb_fsr2::Frame;
use mb_fsr2::between::Between;
use mb_latency::service::{self as latency, Place};
use mb_loader::filelog::FileLog;
use mb_re_types::db::Db;
use mb_re_types::engine::{Engine, Object};
use mb_re_types::stages::{self, Around};
use mb_vr::Eye;
use mb_vr_d3d12::config::{Dlss, Latency, MonitorConfig, MonitorFrames, VrConfig};
use mb_vr_d3d12::pace::PACE;
use mb_vr_d3d12::stereo::{Depth, Shot};

use crate::camera;
use scene::Camera;

/// O começo do quadro, antes de o jogo ler os comandos.
const STAGE: &str = "UpdateHID";
/// Quanto esperar o jogo montar as etapas do quadro. Num computador lento a abertura demora.
const PATIENCE: Duration = Duration::from_secs(180);

/// Antes de o jogo criar a placa.
pub fn watch(log: &FileLog) {
    // Para medir quanto custa só acompanhar o jogo.
    #[cfg(debug_assertions)]
    if std::env::var_os("MODBRIDGE_SEM_FSR2").is_some() {
        return;
    }
    mb_fsr2::name_scene(scene::NAME);
    match mb_fsr2::watch() {
        Ok(true) => {}
        Ok(false) => log.line("DLSS: a placa já estava em uso quando comecei a olhar"),
        Err(e) => log.line(format!("sem o DLSS do ModBridge: {e}")),
    }
}

/// O que a pessoa pediu para um lugar: o monitor ou o headset.
#[derive(Debug, Clone, Copy, PartialEq)]
struct Wish {
    /// `None` = o tamanho do menu do jogo.
    mode: Option<Dlss>,
    /// Quem amplia é o nosso.
    ours: bool,
    sharpness: f32,
    /// Quadros gerados por nós, entre os do jogo.
    frames: bool,
    latency: Latency,
}

impl Wish {
    const NOTHING: Self = Self {
        mode: None,
        ours: false,
        sharpness: 0.0,
        frames: false,
        latency: Latency::Game,
    };
}

/// No monitor e no headset.
static WISHES: Mutex<[Wish; 2]> = Mutex::new([Wish::NOTHING; 2]);
static IN_VR: AtomicBool = AtomicBool::new(false);
static GAME: OnceLock<Game> = OnceLock::new();
static STATE: Mutex<State> = Mutex::new(State {
    theirs: None,
    asked: None,
    latency: None,
});
/// Quem amplia é o nosso, para a thread do desenho.
static OURS: AtomicBool = AtomicBool::new(false);
static DRAWING: Mutex<Drawing> = Mutex::new(Drawing {
    between: None,
    failed: false,
    views: Seats::new(),
});

fn lock<T>(what: &Mutex<T>) -> MutexGuard<'_, T> {
    what.lock().unwrap_or_else(PoisonError::into_inner)
}

/// O que o arquivo pede para o VR.
pub fn configure(config: &VrConfig) {
    lock(&WISHES)[1] = Wish {
        mode: config.dlss,
        ours: config.own_dlss,
        sharpness: config.sharpness,
        frames: config.frames.is_ours(),
        latency: config.latency,
    };
}

/// E para o monitor, sem VR. `None` = tudo como o jogo faz.
pub fn on_monitor(config: Option<&MonitorConfig>) {
    lock(&WISHES)[0] = config.map_or(Wish::NOTHING, |c| Wish {
        mode: c.dlss,
        ours: c.own_dlss,
        sharpness: c.sharpness.unwrap_or(0.0),
        frames: c.frames != MonitorFrames::Game,
        latency: c.latency,
    });
}

/// O que vale no motor: o algoritmo, o tamanho e se amplia, um byte cada, e 1 no quarto depois da primeira leitura.
static RUNNING: AtomicU32 = AtomicU32::new(0);

/// Quem amplia a imagem, de que tamanho, e se há quadros gerados, agora, em palavras.
pub fn told() -> [String; 3] {
    let wish = lock(&WISHES)[usize::from(is_in_vr())];
    let [upscaler, quality] = upscaler(OURS.load(Relaxed), RUNNING.load(Relaxed));
    [
        upscaler,
        quality,
        if wish.frames { "sim" } else { "não" }.into(),
    ]
}

fn upscaler(ours: bool, running: u32) -> [String; 2] {
    let [algorithm, size, on, known] = running.to_le_bytes();
    let who = match (known != 0, on != 0) {
        (false, _) => "",
        (true, false) => return ["nenhum".into(), String::new()],
        _ if ours => "DLSS do ModBridge",
        _ if u32::from(algorithm) == FSR2 => "FSR 2 do jogo",
        _ => "outro do jogo",
    };
    // Os números de tamanho só têm nome conhecido no FSR 2.
    let name = (Dlss::ALL.into_iter())
        .find(|d| known != 0 && u32::from(algorithm) == FSR2 && quality(*d) == u32::from(size));
    [who.into(), name.map_or("", Dlss::name).into()]
}

/// O VR ligou ou desligou.
pub fn is_in_vr() -> bool {
    IN_VR.load(Acquire)
}

pub fn in_vr(on: bool) {
    IN_VR.store(on, Release);
}

/// A imagem que o jogo está mostrando. Uma vez por imagem, no `Present`.
pub fn shot() -> Option<Shot> {
    frames::showing();
    let vr = camera::image_shot();
    if IN_VR.load(Acquire) {
        #[cfg(debug_assertions)]
        frames::check(vr.as_ref());
        vr
    } else {
        frames::shot()
    }
}

/// A profundidade dela, se alguém gera quadros.
pub fn depth() -> Option<Depth> {
    frames::depth()
}

pub fn more_frames() -> bool {
    frames::wanted()
}

type Get = extern "system-unwind" fn(Object) -> u32;
type Set = extern "system-unwind" fn(Object, u32);

/// `via.render.UpscalingInterface`: quem amplia, quanto, e se amplia.
struct Game {
    engine: Engine,
    functions: [(Get, Set); 3],
}

type Values = [u32; 3];
const ENABLED: usize = 2;

/// `UpscalingAlgorithm.FSR2`.
const FSR2: u32 = 4;

impl Game {
    fn find(engine: Engine, types: &Db) -> Result<Self, String> {
        const OF: &str = "via.render.UpscalingInterface";
        const ALGORITHM: &str = "via.render.UpscalingInterface.UpscalingAlgorithm";
        let find = |get: &str, set: &str, value: &str| {
            let get = types.address(OF, get, &[])? as usize;
            let set = types.address(OF, set, &[value])? as usize;
            // SAFETY: o banco diz que ali estão estas funções. Um sim ou não e um número passam pelo mesmo registrador.
            Ok::<_, String>(unsafe {
                (
                    std::mem::transmute::<usize, Get>(get),
                    std::mem::transmute::<usize, Set>(set),
                )
            })
        };
        Ok(Self {
            engine,
            functions: [
                find("getUpscalingAlgorithm", "setUpscalingAlgorithm", ALGORITHM)?,
                find(
                    "get_UpscalingQuality",
                    "set_UpscalingQuality",
                    "System.UInt32",
                )?,
                find(
                    "get_EnableUpscaling",
                    "set_EnableUpscaling",
                    "System.Boolean",
                )?,
            ],
        })
    }

    fn read(&self, context: Object) -> Values {
        let mut now = self.functions.map(|(get, _)| get(context));
        now[ENABLED] &= 0xFF;
        now
    }

    /// Só o que mudou: alguns ajustes refazem as texturas do jogo.
    fn write(&self, context: Object, wanted: Values) {
        let now = self.read(context);
        for (i, (_, set)) in self.functions.iter().enumerate() {
            if now[i] != wanted[i] {
                set(context, wanted[i]);
            }
        }
    }
}

/// Só a thread do motor usa.
struct State {
    /// Os ajustes do jogo, enquanto os nossos valem.
    theirs: Option<Values>,
    /// O que pedimos por último.
    asked: Option<Values>,
    latency: Option<Latency>,
}

/// O número do motor para cada tamanho.
fn quality(mode: Dlss) -> u32 {
    match mode {
        Dlss::Dlaa => 0,
        Dlss::Quality => 1,
        Dlss::Balanced => 2,
        Dlss::Performance => 3,
        Dlss::Ultra => 4,
    }
}

/// Os ajustes do motor para um pedido, com os do jogo em `theirs`. `None` = os do jogo.
fn values(wish: Wish, theirs: Values) -> Option<Values> {
    let running = theirs[0] == FSR2 && theirs[ENABLED] != 0;
    // É pelo FSR 2 que a imagem, a profundidade e o movimento chegam: sem ele, liga no tamanho inteiro.
    let needed = (wish.ours || wish.frames) && !running;
    let mode = wish.mode.or(needed.then_some(Dlss::Dlaa))?;
    Some([FSR2, quality(mode), 1])
}

/// Só nas DLLs de prova: com `MODBRIDGE_SEM_UPSCALER`, ninguém amplia a imagem. É assim que a meta de desempenho é medida.
#[cfg(feature = "trava-conquistas")]
fn without_upscaler(theirs: Values) -> Option<Values> {
    static ASKED: OnceLock<bool> = OnceLock::new();
    ASKED
        .get_or_init(|| std::env::var_os("MODBRIDGE_SEM_UPSCALER").is_some())
        .then_some([theirs[0], theirs[1], 0])
}

/// A cada quadro, antes do desenho.
fn frame() {
    let Some(game) = GAME.get() else { return };
    // SAFETY: só roda dentro de uma etapa do motor.
    let Some(context) = (unsafe { game.engine.context() }) else {
        return;
    };
    let wish = lock(&WISHES)[usize::from(IN_VR.load(Acquire))];
    let mut state = lock(&STATE);
    if state.latency != Some(wish.latency) {
        state.latency = Some(wish.latency);
        latency::choose(wish.latency.ours().map(|mode| (mode, Place::Game)));
    }
    // Em VR um quadro do motor são as duas imagens de um par.
    PACE.wait();
    latency::begin();
    OURS.store(wish.ours, Release);
    frames::want(wish.frames);
    service::sharpen(wish.sharpness);
    let now = game.read(context);
    RUNNING.store(
        u32::from_le_bytes([now[0] as u8, now[1] as u8, now[ENABLED] as u8, 1]),
        Relaxed,
    );
    // A pessoa mexeu no menu: é para isto que vai voltar.
    if state.asked.is_some_and(|asked| asked != now) {
        state.theirs = Some(now);
    }
    let theirs = state.theirs.unwrap_or(now);
    let wanted = values(wish, theirs);
    #[cfg(feature = "trava-conquistas")]
    let wanted = wanted.or(without_upscaler(theirs));
    match wanted {
        Some(wanted) => {
            state.theirs.get_or_insert(now);
            game.write(context, wanted);
            state.asked = Some(game.read(context));
        }
        None => {
            state.asked = None;
            if let Some(theirs) = state.theirs.take() {
                game.write(context, theirs);
            }
        }
    }
}

/// Só a thread do desenho usa.
struct Drawing {
    between: Option<Between>,
    failed: bool,
    /// Uma para cada tamanho: a cena e um item girando na maleta saem no mesmo quadro.
    views: Seats<[u32; 2], View>,
}

#[derive(Default)]
struct View {
    /// A última câmera.
    last: Option<Camera>,
    /// O último quadro de cada olho.
    seen: [Option<u32>; 2],
}

/// Uma imagem do jogo chegou ao FSR 2. `false` = ele a amplia.
fn on_image(f: &Frame<'_>) -> bool {
    let ours = OURS.load(Acquire);
    let camera = f.scene.and_then(|s| Camera::read(s, &f.constants));
    let mut d = lock(&DRAWING);
    let d = &mut *d;
    let size = f.constants.display;
    if !d.views.has(&size) {
        drop((d.views.forgotten(), d.views.room()));
        d.views.put(size, View::default());
    }
    let Some((view, _)) = d.views.find(&size) else {
        return false;
    };
    let camera = camera.map(|c| c.steady(view.last.as_ref()));
    let number = f.constants.frame;
    let vr = IN_VR.load(Acquire);
    let before = std::mem::replace(&mut view.last, camera);
    let eye = match &camera {
        // Sem 3D é sempre a mesma vista: andar de lado não faz dela o outro olho.
        Some(c) if vr && camera::both() => c.eye(before.as_ref()),
        _ => Eye::Left,
    } as usize;
    // Num corte, ou depois de um tempo sem este olho, o passado não vale.
    let gap = view.seen[eye]
        .replace(number)
        .map(|n| number.wrapping_sub(n));
    let mut reset = !gap.is_some_and(|gap| (1..=2).contains(&gap));
    let mut motion = None;
    if let Some(c) = camera.filter(|_| vr && (ours || frames::wanted())) {
        if d.between.is_none() && !d.failed {
            d.between = Between::new(f.motion).ok();
            d.failed = d.between.is_none();
        }
        if let Some(between) = &mut d.between {
            // SAFETY: as texturas são as do quadro, como `Frame` promete.
            motion = unsafe { between.draw(f, eye, &c.cameras) }.ok().flatten();
        }
        reset |= motion.is_none();
    }
    let f = Frame {
        motion: motion.as_ref().unwrap_or(f.motion),
        ..*f
    };
    #[cfg(debug_assertions)]
    if let Some(motion) = &motion {
        mb_fsr2::note(f.list, "novo", motion);
    }
    if let Some(camera) = &camera {
        frames::keep(&f, f.motion, camera);
    }
    ours && mb_fsr2::dlss::draw_in(eye, &f, reset)
}

/// Acha o motor e entra no quadro, numa thread própria. `game` e `data`: onde podem estar os arquivos da NVIDIA.
pub fn start(game: &Path, data: &Path, log: &FileLog) -> Result<(), String> {
    let to = log.clone();
    service::configure(vec![game.into(), data.into()], move |text| to.line(text));
    frames::start(log)?;
    mb_fsr2::hand_to(Some(Box::new(on_image)));
    let log = log.clone();
    let work = move || match join() {
        Ok(()) => {
            #[cfg(debug_assertions)]
            tell(&log);
        }
        Err(e) => log.line(format!("sem o DLSS do ModBridge: {e}")),
    };
    let thread = std::thread::Builder::new().name("modbridge-imagem".into());
    thread.spawn(work).map(drop).map_err(|e| e.to_string())
}

fn join() -> Result<(), String> {
    let begun = Instant::now();
    let engine = loop {
        // O jogo desembrulha partes de si ao abrir: no começo pode faltar algo.
        match Engine::find() {
            Ok(engine) if stages::names(&engine).iter().any(|n| n == STAGE) => break engine,
            Err(e) if begun.elapsed() > PATIENCE => return Err(e),
            _ if begun.elapsed() > PATIENCE => return Err("o quadro não foi montado".into()),
            _ => std::thread::sleep(Duration::from_secs(1)),
        }
    };
    _ = GAME.set(Game::find(engine, &engine.types()?)?);
    let around = Around {
        before: frame,
        after: || (),
    };
    // SAFETY: `frame` só troca ajustes de imagem do motor, o que ele aceita antes do desenho; a DLL nunca é descarregada.
    unsafe { stages::surround(&engine, STAGE, around) }
}

/// Só para os testes: o que foi feito, de tempos em tempos.
#[cfg(debug_assertions)]
fn tell(log: &FileLog) {
    use mb_vr_d3d12::flat::{SHOWN, SHOWN_AT};
    let mut last = String::new();
    loop {
        for _ in 0..50 {
            std::thread::sleep(Duration::from_millis(100));
            film(log);
        }
        let screen = std::mem::take(&mut *lock(&SHOWN_AT));
        if screen.len() > 2 {
            let ms = |d: Duration| d.as_secs_f32() * 1000.0;
            let mut late: Vec<_> = (screen.iter().filter(|s| s.1))
                .map(|(at, _, shown)| ms(*shown - *at))
                .collect();
            let mut gaps: Vec<_> = screen.windows(2).map(|w| ms(w[1].2 - w[0].2)).collect();
            late.sort_by(f32::total_cmp);
            gaps.sort_by(f32::total_cmp);
            let part = |v: &[f32], part| v.get(v.len() * part / 100).copied().unwrap_or(0.0);
            log.line(format!(
                "na tela: {} do jogo e {} gerados; do jogo à tela {:.2} ms; entre dois {:.2} ms (1% piores {:.2})",
                SHOWN[0].load(Relaxed),
                SHOWN[1].load(Relaxed),
                part(&late, 50),
                part(&gaps, 50),
                part(&gaps, 99),
            ));
        }
        let [seen, ours] = mb_fsr2::count();
        let steps = frames::STEPS.each_ref().map(|s| s.load(Relaxed));
        let now = format!(
            "{seen} quadros do FSR 2, {ours} nossos; {}; {}; por imagem mostrada {steps:?}; outro olho {}; headset: {} imagens diferentes, {} do meio e {} do jogo na da NVIDIA",
            service::summary(),
            latency::summary(),
            frames::WRONG.load(Relaxed),
            mb_vr_d3d12::pace::IMAGES.load(Relaxed),
            mb_vr_d3d12::SHOWN[0].load(Relaxed),
            mb_vr_d3d12::SHOWN[1].load(Relaxed),
        );
        if now != last {
            log.line(&now);
            last = now;
        }
    }
}

/// Um arquivo `fita` na pasta das provas pede as próximas imagens que vão para a tela, com as geradas.
#[cfg(debug_assertions)]
fn film(log: &FileLog) {
    let Some(to) = std::env::var_os("MODBRIDGE_FSR2").map(std::path::PathBuf::from) else {
        return;
    };
    if std::fs::remove_file(to.join("fita")).is_ok() {
        let made = mb_vr_d3d12::tape::record(to.join("filme"), 12, 1, Duration::from_secs(5));
        log.line(format!("fita: {made:?}"));
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_game_is_only_touched_when_asked() {
        let (on, off) = ([FSR2, 3, 1], [0, 3, 0]);
        assert_eq!(values(Wish::NOTHING, on), None);
        assert_eq!(values(Wish::NOTHING, off), None);
        let ours = Wish {
            ours: true,
            ..Wish::NOTHING
        };
        // O tamanho do menu do jogo continua valendo.
        assert_eq!(values(ours, on), None);
        assert_eq!(values(ours, off), Some([FSR2, 0, 1]));
        let frames = Wish {
            frames: true,
            ..Wish::NOTHING
        };
        assert_eq!(values(frames, off), Some([FSR2, 0, 1]));
        let quality = Wish {
            mode: Some(Dlss::Quality),
            ..ours
        };
        assert_eq!(values(quality, on), Some([FSR2, 1, 1]));
    }

    #[test]
    fn the_register_says_who_enlarges_and_how_much() {
        let of = |ours, values: [u8; 3]| {
            let [a, size, on] = values;
            upscaler(ours, u32::from_le_bytes([a, size, on, 1]))
        };
        let fsr2 = FSR2 as u8;
        assert_eq!(upscaler(false, 0), ["", ""], "o motor ainda não disse");
        assert_eq!(of(false, [fsr2, 1, 0]), ["nenhum", ""]);
        assert_eq!(of(false, [fsr2, 1, 1]), ["FSR 2 do jogo", "quality"]);
        assert_eq!(of(true, [fsr2, 0, 1]), ["DLSS do ModBridge", "dlaa"]);
        assert_eq!(of(false, [fsr2 + 1, 1, 1]), ["outro do jogo", ""]);
    }
}
