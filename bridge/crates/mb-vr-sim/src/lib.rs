//! Headset simulado: ver o README. O runtime falso dos testes do `mb-vr` faz o OpenXR; aqui ficam a cabeça que se
//! move, o ritmo dos quadros e as imagens gravadas.
#![cfg(windows)]

#[path = "../../mb-vr/examples/vr-teste/gpu.rs"]
#[allow(dead_code)]
mod gpu;
#[path = "../../mb-vr/tests/openxr_c/runtime.rs"]
#[allow(dead_code)]
mod runtime;
mod tap;

use std::collections::{BTreeMap, VecDeque};
use std::ffi::{CStr, c_char};
use std::fmt::Write as _;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicU32, Ordering::Relaxed};
use std::sync::{Arc, Mutex, MutexGuard, OnceLock, mpsc};
use std::time::{Duration, Instant};

use mb_vr::body::{BodyInput, joint, tracker};
use mb_vr::fake::{FakeBody, quest3_fov};
use mb_vr::math::{Fov, Pose, Quat, Vec3};
use openxr::sys::{self, Handle, Result as R};
use runtime::{CABECA, MAOS, RAPIDEZ, TAMANHO, estado};
use tap::Tap;
use windows::Win32::Foundation::HMODULE;
use windows::Win32::Graphics::Direct3D12::{ID3D12CommandQueue, ID3D12Resource};
use windows::Win32::Graphics::Dxgi::{
    CreateDXGIFactory1, IDXGIAdapter1, IDXGIFactory1, IDXGIFactory4,
};
use windows::Win32::System::LibraryLoader::{
    GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS, GET_MODULE_HANDLE_EX_FLAG_PIN, GetModuleHandleExW,
};
use windows::Win32::System::Threading::{
    GetCurrentThread, SetThreadPriority, THREAD_PRIORITY_LOWEST,
};
use windows::core::Interface;
use windows::core::PCWSTR;

/// 120 Hz, como o Quest 3 do teste.
const PERIOD: Duration = Duration::from_nanos(8_333_333);
/// Quanto antes de aparecer a pose é pedida.
const AHEAD: Duration = Duration::from_millis(25);
/// Fotos cuja memória é criada antes, e quadros que o headset tem para voltar ao ritmo depois disso.
const RESERVED: u32 = 24;
/// Num filme: uns 6 GB com os dois olhos do Quest 3.
const FILM: u32 = 160;
const SETTLE: u32 = 40;
/// O que o Quest 3 pede por olho.
const EYE: (u32, u32) = (2064, 2208);
/// Lado da imagem composta de cada olho.
const SEEN: usize = 900;

struct Rgba {
    width: usize,
    height: usize,
    pixels: Vec<u8>,
}

/// O corpo de quem usa o headset simulado: em pé embaixo da cabeça, com as mãos onde elas estão.
#[derive(Clone, Copy)]
struct Person {
    /// Quanto o tronco está virado a mais que a cabeça, em radianos.
    turned: f32,
    /// Do chão aos olhos em pé, em metros.
    height: f32,
    elbows_out: f32,
    feet: [Vec3; 2],
    seen: Seen,
}

#[derive(Clone, Copy, PartialEq)]
enum Seen {
    Whole,
    /// Só o tronco e os braços, mesmo com as pernas oferecidas.
    Torso,
    Nothing,
    /// O runtime diz que vale, e os números não fazem sentido.
    Broken,
}

impl Person {
    /// `corpo inteiro|tronco|perdido|invalido`, `tronco GRAUS`, `cotovelos 0..1` e `pe e|d DIREITA CIMA FRENTE`.
    fn command(&mut self, name: &str, words: Vec<&str>) {
        let n: Vec<f32> = words.iter().filter_map(|w| w.parse().ok()).collect();
        match (name, words.first().copied(), n.as_slice()) {
            ("corpo", Some("inteiro"), _) => self.seen = Seen::Whole,
            ("corpo", Some("tronco"), _) => self.seen = Seen::Torso,
            ("corpo", Some("perdido"), _) => self.seen = Seen::Nothing,
            ("corpo", Some("invalido"), _) => self.seen = Seen::Broken,
            ("tronco", _, &[degrees]) => self.turned = degrees.to_radians(),
            ("cotovelos", _, &[out]) => self.elbows_out = out.clamp(0.0, 1.0),
            ("pe", Some(side @ ("e" | "d")), &[right, up, ahead]) => {
                self.feet[usize::from(side == "d")] = Vec3::new(right, up, ahead);
            }
            _ => {}
        }
    }

    const fn new() -> Self {
        Self {
            turned: 0.0,
            height: 1.7,
            elbows_out: 0.3,
            feet: [Vec3::ZERO; 2],
            seen: Seen::Whole,
        }
    }

    fn input(&self, head: Pose, hands: [Option<Vec3>; 2]) -> BodyInput {
        let yaw = head.rotation.heading() + self.turned;
        let down = |x| head.position + Quat::from_yaw(yaw).rotate(Vec3::new(x, -0.4, -0.35));
        let model = FakeBody {
            head,
            yaw,
            height: self.height,
            hands: [
                hands[0].unwrap_or(down(-0.2)),
                hands[1].unwrap_or(down(0.2)),
            ],
            elbows_out: self.elbows_out,
            feet: self.feet,
        };
        let mut joints = model.joints();
        match self.seen {
            Seen::Whole => {}
            Seen::Torso => joints[joint::THIGH..].fill(None),
            Seen::Nothing => joints = [None; joint::COUNT],
            Seen::Broken => {
                for (i, p) in joints.iter_mut().enumerate() {
                    let bad = [f32::NAN, 1e9, f32::INFINITY][i % 3];
                    *p = Some(Vec3::new(bad, 0.0, bad));
                }
            }
        }
        let mut trackers = [None; tracker::COUNT];
        let worn = [
            (tracker::WAIST, joint::HIPS),
            (tracker::FOOT, joint::ANKLE),
            (tracker::FOOT + 1, joint::ANKLE + 1),
        ];
        for (tracker, joint) in worn {
            trackers[tracker] = joints[joint].map(|p| Pose::new(p, Quat::from_yaw(yaw)));
        }
        BodyInput { joints, trackers }
    }
}

/// Uma mão indo de uma pose a outra.
#[derive(Clone, Copy)]
struct Move {
    from: Pose,
    to: Pose,
    since: Instant,
    lasts: f32,
}

impl Move {
    /// No último quadro. Um salto na hora (`lasts` = 0) não é movimento.
    fn speed_at(&self, at: Instant) -> (Vec3, Vec3) {
        if self.lasts <= 0.0 {
            return (Vec3::ZERO, Vec3::ZERO);
        }
        speed(self.at(at - PERIOD), self.at(at), PERIOD.as_secs_f32())
    }

    fn at(&self, at: Instant) -> Pose {
        let t = at.saturating_duration_since(self.since).as_secs_f32();
        let t = if self.lasts > 0.0 {
            (t / self.lasts).min(1.0)
        } else {
            1.0
        };
        let (a, mut b) = (self.from.rotation, self.to.rotation);
        if a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w < 0.0 {
            b = Quat::new(-b.x, -b.y, -b.z, -b.w);
        }
        let mix = |a: f32, b: f32| a + (b - a) * t;
        Pose::new(
            self.from.position + (self.to.position - self.from.position) * t,
            Quat::new(mix(a.x, b.x), mix(a.y, b.y), mix(a.z, b.z), mix(a.w, b.w)).normalized(),
        )
    }
}

/// Quanto a mão anda (m/s) e gira (rad/s, em volta do eixo) entre duas poses separadas por `seconds`.
fn speed(before: Pose, after: Pose, seconds: f32) -> (Vec3, Vec3) {
    let step = after.rotation * before.rotation.conjugate();
    // O mesmo giro pelo lado mais curto.
    let side = if step.w < 0.0 { -1.0 } else { 1.0 };
    let axis = Vec3::new(step.x, step.y, step.z) * side;
    let sine = axis.length();
    let angle = 2.0 * sine.atan2(step.w * side);
    let turns = if sine > 1e-6 {
        angle / sine / seconds
    } else {
        0.0
    };
    (
        (after.position - before.position) * (1.0 / seconds),
        axis * turns,
    )
}

/// O que está apertado: `(ação, mão)` → valor, e até quando.
type Pressed = BTreeMap<(String, usize), ([f32; 2], Option<Instant>)>;
static PRESSED: Mutex<Pressed> = Mutex::new(BTreeMap::new());

fn pressed(info: &sys::ActionStateGetInfo) -> [f32; 2] {
    let key = estado().acao(info);
    let all = PRESSED.lock().unwrap_or_else(|e| e.into_inner());
    all.get(&key)
        .filter(|(_, until)| until.is_none_or(|u| Instant::now() < u))
        .map_or([0.0; 2], |(v, _)| *v)
}

/// Do salto da mão até a imagem mudar no headset. `atraso X Y Z GIRO INCL VEZES`: a mão direita alterna entre onde está e ali.
struct Delay {
    places: [Pose; 2],
    left: u32,
    /// A última imagem antes do salto, e o quanto ela muda sozinha.
    before: Vec<u8>,
    noise: f32,
    quiet: u32,
    jumped: Option<Instant>,
    /// Cópias a caminho, com a hora em que cada imagem foi entregue.
    waiting: VecDeque<(Instant, Tap)>,
    /// A última imagem, quando ela mudou, e, desde o salto, o maior intervalo entre entregas e o maior tempo com ela igual.
    last: Option<(Instant, Vec<u8>, Instant)>,
    worst: [Duration; 2],
    /// Desde o salto: quando cada imagem foi entregue, em ms, e quanto mudou.
    after: Vec<(f32, f32)>,
}

/// Por onde a mão passa, no olho direito.
const WHERE: tap::Part = [0.3, 0.4, 0.7, 0.7];
/// Quanto olhar depois de cada salto, em ms.
const WATCH: f32 = 500.0;

/// Quando a mudança passou da metade de onde ela parou, e onde parou. `None` = a mão mal aparece, ou se perde no ruído da cena.
fn arrival(after: &[(f32, f32)], noise: f32) -> (Option<f32>, f32) {
    let mut end: Vec<f32> = after.iter().rev().take(12).map(|(_, m)| *m).collect();
    end.sort_by(f32::total_cmp);
    let Some(&end) = end.get(end.len() / 2) else {
        return (None, 0.0);
    };
    let clear = end > 12.0 && end > noise * 4.0;
    let at = after.iter().find(|(_, m)| clear && *m >= end / 2.0);
    (at.map(|(ms, _)| *ms), end)
}

/// Quanto por mil dos pontos mudou de verdade.
fn changed(a: &[u8], b: &[u8]) -> f32 {
    let n = a
        .iter()
        .zip(b)
        .filter(|(a, b)| a.abs_diff(**b) > 40)
        .count();
    1000.0 * n as f32 / a.len().max(1) as f32
}

/// Uma foto cujas cópias ainda não chegaram.
struct Photo {
    n: u32,
    head: Pose,
    layer: Layer,
    /// O que está por cima do jogo; a imagem dele é a última.
    over: Option<Layer>,
    at: Duration,
    taps: Vec<Tap>,
    light: bool,
}

struct Sim {
    person: Person,
    delay: Option<Delay>,
    hands: [Option<Move>; 2],
    dir: PathBuf,
    start: Instant,
    next: Instant,
    base: Pose,
    pitch: f32,
    /// A cabeça a caminho de `base` e `pitch`: de onde saiu, quando e em quantos segundos chega.
    glide: Option<(Pose, f32, Instant, f32)>,
    swing: Option<(f32, f32, Instant)>,
    head: Pose,
    record: u32,
    every: u32,
    /// Os quadros pedidos são de um filme (`film`), e não fotos.
    light: bool,
    frame: u32,
    saved: u32,
    reported: Instant,
    checked: Instant,
    /// Quadros até as fotos começarem: criar a memória delas atrasa um pouco.
    settle: u32,
    photos: VecDeque<Photo>,
    /// Uma vez: o headset para por este tempo.
    stall: Duration,
    queue: Option<ID3D12CommandQueue>,
}

// SAFETY: os objetos do D3D12 podem ser usados de qualquer thread; o acesso é sempre com a trava.
unsafe impl Send for Sim {}

static SIM: OnceLock<Mutex<Sim>> = OnceLock::new();

fn sim() -> MutexGuard<'static, Sim> {
    let sim = SIM.get_or_init(|| {
        let dir =
            std::env::var_os("MODBRIDGE_SIM_DIR").map_or_else(std::env::temp_dir, PathBuf::from);
        let base = Pose::new(Vec3::new(0.0, 1.7, 0.0), Quat::IDENTITY);
        let now = Instant::now();
        Mutex::new(Sim {
            person: Person::new(),
            delay: None,
            hands: [None; 2],
            dir,
            start: now,
            next: now,
            base,
            pitch: 0.0,
            glide: None,
            swing: None,
            head: base,
            record: 0,
            every: 1,
            light: false,
            frame: 0,
            saved: 0,
            reported: now,
            checked: now,
            settle: 0,
            photos: VecDeque::new(),
            stall: Duration::ZERO,
            queue: None,
        })
    });
    sim.lock().unwrap_or_else(|e| e.into_inner())
}

impl Sim {
    fn commands(&mut self) {
        if self.checked.elapsed() < Duration::from_millis(100) {
            return;
        }
        self.checked = Instant::now();
        let path = self.dir.join("comando.txt");
        let Ok(text) = std::fs::read_to_string(&path) else {
            return;
        };
        let _ = std::fs::remove_file(path);
        for line in text.lines() {
            let mut words = line.split_whitespace();
            let name = words.next().unwrap_or_default();
            if matches!(name, "corpo" | "tronco" | "cotovelos" | "pe") {
                self.person.command(name, words.collect());
                continue;
            }
            if matches!(name, "mao" | "botao" | "analogico" | "soltar") {
                self.hand_command(name, words.collect());
                continue;
            }
            let n: Vec<f32> = words.filter_map(|w| w.parse().ok()).collect();
            match (name, n.as_slice()) {
                ("cabeca", &[x, y, z, yaw, pitch, ref ms @ ..]) => {
                    let (from, tilt) = self.neck(Instant::now());
                    self.glide = (ms.first()).map(|ms| (from, tilt, Instant::now(), ms / 1e3));
                    self.base = Pose::new(Vec3::new(x, y, z), Quat::from_yaw(yaw.to_radians()));
                    self.pitch = pitch.to_radians();
                }
                ("balanco", &[degrees, hz]) => {
                    self.swing = Some((degrees.to_radians(), hz, Instant::now()));
                }
                ("parado", _) => self.swing = None,
                ("atraso", &[x, y, z, yaw, pitch, times]) => {
                    let pitch = Quat::from_axis_angle(Vec3::new(1.0, 0.0, 0.0), pitch.to_radians());
                    let to =
                        Pose::new(Vec3::new(x, y, z), Quat::from_yaw(yaw.to_radians()) * pitch);
                    self.delay = Some(Delay {
                        places: [
                            to,
                            self.hands[1].map_or(to, |m| m.at(Instant::now() + AHEAD)),
                        ],
                        left: times as u32,
                        before: Vec::new(),
                        noise: 0.0,
                        quiet: 0,
                        jumped: None,
                        waiting: VecDeque::new(),
                        last: None,
                        worst: [Duration::ZERO; 2],
                        after: Vec::new(),
                    });
                }
                ("gravar", &[n, ref rest @ ..]) => {
                    self.record = n as u32;
                    self.every = rest.first().map_or(1, |p| p.max(1.0) as u32);
                    self.light = rest.get(1).is_some_and(|l| *l > 0.0);
                    self.settle = SETTLE + 1;
                }
                ("travar", &[ms]) => {
                    self.stall = Duration::from_secs_f32(ms.clamp(0.0, 1500.0) / 1e3)
                }
                _ => {}
            }
        }
    }

    /// `mao e|d X Y Z GIRO INCLINACAO [MS]`, `mao e|d` (volta para a frente da cabeça), `botao e|d NOME VALOR [MS]`,
    /// `analogico e|d X Y [MS]` e `soltar`.
    fn hand_command(&mut self, name: &str, words: Vec<&str>) {
        let mut all = PRESSED.lock().unwrap_or_else(|e| e.into_inner());
        if name == "soltar" {
            return all.clear();
        }
        let Some(hand) = words
            .first()
            .and_then(|w| ["e", "d"].iter().position(|h| h == w))
        else {
            return;
        };
        let now = Instant::now();
        let n: Vec<f32> = words
            .iter()
            .skip(1)
            .filter_map(|w| w.parse().ok())
            .collect();
        let until = |ms: &[f32]| {
            ms.first()
                .map(|ms| now + Duration::from_secs_f32(ms.max(0.0) / 1000.0))
        };
        match (name, n.as_slice()) {
            ("mao", &[x, y, z, yaw, pitch, ref ms @ ..]) => {
                let pitch = Quat::from_axis_angle(Vec3::new(1.0, 0.0, 0.0), pitch.to_radians());
                let to = Pose::new(Vec3::new(x, y, z), Quat::from_yaw(yaw.to_radians()) * pitch);
                self.hands[hand] = Some(Move {
                    from: self.hands[hand].map_or(to, |m| m.at(now + AHEAD)),
                    to,
                    since: now + AHEAD,
                    lasts: ms.first().map_or(0.0, |ms| ms / 1000.0),
                });
            }
            ("mao", []) => self.hands[hand] = None,
            ("botao", &[value, ref ms @ ..]) if words.len() > 2 => {
                all.insert((words[1].to_string(), hand), ([value, 0.0], until(ms)));
            }
            ("analogico", &[x, y, ref ms @ ..]) => {
                all.insert(("stick".into(), hand), ([x, y], until(ms)));
            }
            _ => {}
        }
    }

    /// Onde a cabeça está e a inclinação dela, sem o balanço: começa e acaba o caminho devagar, como uma pessoa.
    fn neck(&self, at: Instant) -> (Pose, f32) {
        let Some((from, pitch, since, lasts)) = self.glide else {
            return (self.base, self.pitch);
        };
        let t = at.saturating_duration_since(since).as_secs_f32();
        let t = (t / lasts.max(1e-3)).min(1.0);
        let t = t * t * (3.0 - 2.0 * t);
        let way = Move {
            from,
            to: self.base,
            since,
            lasts: 1.0,
        };
        let pose = way.at(since + Duration::from_secs_f32(t));
        (pose, pitch + (self.pitch - pitch) * t)
    }

    fn head_at(&self, at: Instant) -> Pose {
        let (base, tilt) = self.neck(at);
        let yaw = self.swing.map_or(0.0, |(size, hz, since)| {
            let t = at.saturating_duration_since(since).as_secs_f32();
            size * (std::f32::consts::TAU * hz * t).sin()
        });
        let pitch = Quat::from_axis_angle(Vec3::new(1.0, 0.0, 0.0), tilt);
        let turned = Pose::new(base.position, Quat::from_yaw(yaw)).rotation;
        Pose::new(
            base.position,
            (Pose::new(Vec3::ZERO, base.rotation)
                * Pose::new(Vec3::ZERO, turned)
                * Pose::new(Vec3::ZERO, pitch))
            .rotation,
        )
    }

    fn report(&mut self) {
        if self.reported != self.start && self.reported.elapsed() < Duration::from_secs(1) {
            return;
        }
        self.reported = Instant::now();
        let e = estado();
        let mut text = format!(
            "segundos {:.1}\nquadros {}\ncom imagem {}\ngravados {}\nfalta gravar {}\ncabeca {:?}\n",
            self.start.elapsed().as_secs_f32(),
            e.quadros,
            e.quadros_com_camada,
            self.saved,
            self.record + self.photos.len() as u32 + WAITING.load(Relaxed),
            self.head
        );
        let kind = match (&e.olhos, e.quad, e.curva) {
            (Some(_), ..) => "projeção",
            (_, Some(_), _) => "quad",
            (_, _, Some(_)) => "cilindro",
            _ => "nenhuma",
        };
        let _ = writeln!(text, "camada {kind}");
        let _ = writeln!(text, "vibrações {}", e.vibracoes.len());
        for (hand, ns, strength) in e.vibracoes.iter().rev().take(4) {
            let _ = writeln!(
                text,
                "vibrou {hand} {:.0} ms força {strength:.2}",
                *ns as f32 / 1e6
            );
        }
        for v in e.violacoes.iter().take(20) {
            let _ = writeln!(text, "ERRO {v}");
        }
        let _ = std::fs::write(self.dir.join("estado.txt"), text);
    }

    fn measure_delay(&mut self) -> Option<()> {
        let queue = self.queue.as_ref()?;
        let d = self.delay.as_mut()?;
        let tap = Tap::take_part(queue, &runtime::imagem_do_olho(1)?.0, WHERE).ok()?;
        d.waiting.push_back((Instant::now(), tap));
        let mut over = false;
        while !over && let Some((shown, tap)) = d.waiting.pop_front_if(|(_, t)| t.is_ready()) {
            over = d.saw(shown, tap.sparse()?, &self.dir, &mut self.hands[1]);
        }
        if over {
            self.delay = None;
        }
        Some(())
    }

    fn save(&mut self) -> Option<()> {
        self.develop();
        self.frame += 1;
        if self.record == 0 {
            return None;
        }
        let queue = self.queue.as_ref()?;
        let (views, quad, curve, center) = {
            let e = estado();
            (e.olhos, e.quad, e.curva, e.pose_da_camada)
        };
        let mut images: Vec<ID3D12Resource> = match views {
            Some(_) => vec![runtime::imagem_do_olho(0)?.0, runtime::imagem_do_olho(1)?.0],
            None => vec![runtime::ultima_imagem()?.0],
        };
        if self.settle > 0 {
            if self.settle > SETTLE {
                // Um filme cria tudo antes de começar: memória criada no meio dele o faria engasgar.
                let most = if self.light { FILM } else { RESERVED };
                let count = (self.record.min(most) as usize) * images.len();
                Tap::reserve(queue, &images[0], count).ok()?;
            }
            self.settle -= 1;
            return None;
        }
        if !self.frame.is_multiple_of(self.every) {
            return None;
        }
        let layer = match (views, center) {
            (Some(v), _) => Layer::Eyes(v.map(|v| (v.pose, v.fov))),
            (None, Some(pose)) => match (quad, curve) {
                (Some((w, h, _)), _) => Layer::Quad(pose, w, h),
                (None, Some((radius, angle, ratio))) => {
                    Layer::Quad(pose, radius * angle, radius * angle / ratio)
                }
                _ => return None,
            },
            _ => return None,
        };
        let over = estado().por_cima;
        let over = over.zip(runtime::imagem_por_cima());
        let over = over.map(|((w, h, pose), (image, _))| {
            images.push(image);
            Layer::Quad(pose, w, h)
        });
        let taps = images.iter().map(|i| Tap::take(queue, i));
        let taps: Vec<Tap> = taps.collect::<windows::core::Result<_>>().ok()?;
        self.photos.push_back(Photo {
            n: self.saved,
            head: self.head,
            layer,
            over,
            at: self.start.elapsed(),
            taps,
            light: self.light,
        });
        self.record -= 1;
        self.saved += 1;
        Some(())
    }

    /// Passa ao disco as fotos que já chegaram.
    fn develop(&mut self) {
        while let Some(p) = self
            .photos
            .pop_front_if(|p| p.taps.iter().all(Tap::is_ready))
        {
            let dir = self.dir.clone();
            write_later(move || {
                let images: Vec<Rgba> = p.taps.into_iter().filter_map(Tap::image).collect();
                if p.light {
                    return film(&dir, p.n, &images, p.at);
                }
                compose(
                    &dir,
                    p.n,
                    p.head,
                    (&p.layer, p.over.as_ref()),
                    &images,
                    p.at,
                );
            });
        }
    }
}

impl Delay {
    /// A imagem entregue em `shown` chegou. `true` = acabou.
    fn saw(&mut self, shown: Instant, now: Vec<u8>, dir: &Path, hand: &mut Option<Move>) -> bool {
        if self.before.is_empty() {
            self.before.clone_from(&now);
        }
        let moved = changed(&self.before, &now);
        let ms = |d: Duration| d.as_secs_f32() * 1e3;
        let differs = match &self.last {
            Some((at, old, since)) => {
                let gap = shown.saturating_duration_since(*at);
                let same = *old == now;
                self.worst[0] = self.worst[0].max(gap);
                self.worst[1] = self.worst[1].max(shown.saturating_duration_since(*since));
                if same { *since } else { shown }
            }
            None => shown,
        };
        self.last = Some((shown, now.clone(), differs));
        if let Some(at) = self.jumped {
            // Ainda são as de antes do salto.
            let Some(took) = shown.checked_duration_since(at) else {
                return false;
            };
            self.after.push((ms(took), moved));
            if ms(took) > WATCH {
                let (seen, end) = arrival(&std::mem::take(&mut self.after), self.noise);
                use std::io::Write as _;
                let line = format!(
                    "{};{:.1};{end:.1};{:.1};{:.1};{:.1}\n",
                    if seen.is_some() { "viu" } else { "não viu" },
                    seen.unwrap_or(0.0),
                    self.noise,
                    ms(self.worst[0]),
                    ms(self.worst[1]),
                );
                if let Ok(mut f) = (std::fs::OpenOptions::new().create(true).append(true))
                    .open(dir.join("atraso.csv"))
                {
                    let _ = f.write_all(line.as_bytes());
                }
                (self.jumped, self.quiet, self.noise) = (None, 0, 0.0);
                self.before.clear();
                return self.left == 0;
            }
            return false;
        }
        self.quiet += 1;
        // O braço leva um tempo para assentar; depois, o ruído da cena por alguns quadros.
        if self.quiet > 40 {
            self.noise = self.noise.max(moved);
        }
        self.before = now;
        // Um número de quadros que varia, para o salto cair em qualquer ponto do ritmo do jogo.
        if self.quiet > 52 + (self.left * 7) % 11 {
            self.left -= 1;
            let to = self.places[self.left as usize % 2];
            let at = Instant::now();
            (self.jumped, self.worst) = (Some(at), [Duration::ZERO; 2]);
            *hand = Some(Move {
                from: to,
                to,
                since: at,
                lasts: 0.0,
            });
        }
        false
    }
}

/// Fotos tiradas e ainda não gravadas.
static WAITING: AtomicU32 = AtomicU32::new(0);

/// Monta e grava a foto depois, em poucas threads de prioridade baixa. Estamos dentro do jogo: uma thread por foto tomava
/// todos os núcleos, e ele parava por segundos.
fn write_later(job: impl FnOnce() + Send + 'static) {
    type Job = Box<dyn FnOnce() + Send>;
    static QUEUE: OnceLock<mpsc::Sender<Job>> = OnceLock::new();
    let queue = QUEUE.get_or_init(|| {
        let (to, from) = mpsc::channel::<Job>();
        let from = Arc::new(Mutex::new(from));
        for _ in 0..4 {
            let from = from.clone();
            std::thread::spawn(move || {
                // SAFETY: a própria thread. Sem isso, só fica mais pesado.
                let _ = unsafe { SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_LOWEST) };
                loop {
                    let job = from.lock().unwrap_or_else(|e| e.into_inner()).recv();
                    let Ok(job) = job else { return };
                    job();
                    WAITING.fetch_sub(1, Relaxed);
                }
            });
        }
        to
    });
    WAITING.fetch_add(1, Relaxed);
    if queue.send(Box::new(job)).is_err() {
        WAITING.fetch_sub(1, Relaxed);
    }
}

enum Layer {
    Eyes([(Pose, Fov); 2]),
    Quad(Pose, f32, f32),
}

/// Um quadro de filme: cada olho pela metade do tamanho e sem comprimir, para muitos seguidos chegarem ao disco a tempo.
fn film(dir: &Path, n: u32, images: &[Rgba], at: Duration) {
    for (image, name) in images.iter().zip(["e", "d"]) {
        let (pixels, w, h) = halved(image);
        let path = dir.join(format!("{n:04}-filme-{name}-{w}x{h}.rgb"));
        let _ = std::fs::write(path, pixels);
    }
    if let Ok(mut f) =
        (std::fs::OpenOptions::new().create(true).append(true)).open(dir.join("filme.csv"))
    {
        use std::io::Write as _;
        let _ = f.write_all(format!("{n};{:.4}\n", at.as_secs_f64()).as_bytes());
    }
}

/// A média de cada quatro pontos, só com as três cores.
fn halved(image: &Rgba) -> (Vec<u8>, usize, usize) {
    let (w, h) = (image.width / 2, image.height / 2);
    let mut out = Vec::with_capacity(w * h * 3);
    for y in 0..h {
        for x in 0..w {
            let at = (y * 2 * image.width + x * 2) * 4;
            for c in 0..3 {
                let four = [at, at + 4, at + image.width * 4, at + image.width * 4 + 4];
                let sum: u32 = four.iter().map(|i| u32::from(image.pixels[i + c])).sum();
                out.push((sum / 4) as u8);
            }
        }
    }
    (out, w, h)
}

/// O tamanho da foto inteira de um olho. O da tela parada é o da tela, e não o do olho: a foto sairia achatada.
fn whole_eye(layer: &Layer, image: (usize, usize)) -> (usize, usize) {
    match layer {
        Layer::Eyes(_) => image,
        Layer::Quad(..) => (EYE.0 as usize, EYE.1 as usize),
    }
}

/// `over`: o que está por cima do jogo; a imagem dele é a última.
fn compose(
    dir: &Path,
    n: u32,
    head: Pose,
    (layer, over): (&Layer, Option<&Layer>),
    images: &[Rgba],
    at: Duration,
) {
    let (images, top) = images.split_at(images.len() - usize::from(over.is_some()));
    let over = over.zip(top.first());
    // Para ler um texto na imagem, cada olho inteiro.
    let whole = std::env::var_os("MODBRIDGE_SIM_INTEIRO").and(images.first());
    let (wide, tall) = whole.map_or((SEEN, SEEN), |i| whole_eye(layer, (i.width, i.height)));
    let mut out = vec![0u8; wide * 2 * tall * 4];
    for eye in 0..2 {
        let left = eye == 0;
        let fov = quest3_fov(left);
        let side = if left { -0.032 } else { 0.032 };
        let me = head * Pose::new(Vec3::new(side, 0.0, 0.0), Quat::IDENTITY);
        let image = images.get(eye).or(images.first());
        let Some(image) = image else { return };
        let (l, r, u, d) = (
            fov.left.tan(),
            fov.right.tan(),
            fov.up.tan(),
            fov.down.tan(),
        );
        for y in 0..tall {
            let v = u + (d - u) * (y as f32 + 0.5) / tall as f32;
            for x in 0..wide {
                let h = l + (r - l) * (x as f32 + 0.5) / wide as f32;
                let ray = me.rotation.rotate(Vec3::new(h, v, -1.0));
                let inside = |layer| {
                    hit(layer, eye, me.position, ray)
                        .filter(|(s, t)| (0.0..1.0).contains(s) && (0.0..1.0).contains(t))
                };
                let top = over.and_then(|(layer, image)| Some((inside(layer)?, image)));
                let Some(((s, t), image)) = top.or_else(|| Some((inside(layer)?, image))) else {
                    continue;
                };
                let from = ((t * image.height as f32) as usize * image.width
                    + (s * image.width as f32) as usize)
                    * 4;
                let to = (y * wide * 2 + eye * wide + x) * 4;
                out[to..to + 4].copy_from_slice(&image.pixels[from..from + 4]);
            }
        }
    }
    let png = |name: String, w: usize, h: usize, pixels: &[u8]| {
        let _ = mb_vr::png::write_rgb(&dir.join(name), w as u32, h as u32, pixels);
    };
    png(format!("{n:04}-olhos.png"), wide * 2, tall, &out);
    for (image, name) in images.iter().zip(["e", "d"]) {
        png(
            format!("{n:04}-imagem-{name}.png"),
            image.width,
            image.height,
            &image.pixels,
        );
    }
    // Número; segundos; cabeça; e, por olho, a rotação e o campo de visão (graus) com que a imagem foi feita.
    let turn = |p: Pose| {
        let q = p.rotation;
        format!("{:.6};{:.6};{:.6};{:.6}", q.x, q.y, q.z, q.w)
    };
    let mut line = format!("{n};{:.4};{}", at.as_secs_f64(), turn(head));
    match layer {
        Layer::Eyes(eyes) => {
            for (pose, f) in eyes {
                let [l, r, u, d] = [f.left, f.right, f.up, f.down].map(f32::to_degrees);
                let _ = write!(line, ";{};{l:.3};{r:.3};{u:.3};{d:.3}", turn(*pose));
            }
        }
        Layer::Quad(pose, ..) => {
            let _ = write!(line, ";{}", turn(*pose));
        }
    }
    line.push('\n');
    use std::io::Write as _;
    if let Ok(mut f) = std::fs::OpenOptions::new()
        .create(true)
        .append(true)
        .open(dir.join("quadros.csv"))
    {
        let _ = f.write_all(line.as_bytes());
    }
}

/// Onde o raio do olho cai na imagem: 0 a 1, a partir do canto de cima à esquerda.
fn hit(layer: &Layer, eye: usize, from: Vec3, ray: Vec3) -> Option<(f32, f32)> {
    match layer {
        Layer::Eyes(eyes) => {
            // Como o compositor sem profundidade: só a rotação conta.
            let (pose, fov) = eyes[eye];
            let r = pose.rotation.conjugate().rotate(ray);
            let (h, v) = (r.z < 0.0).then(|| (r.x / -r.z, r.y / -r.z))?;
            let (l, right, u, d) = (
                fov.left.tan(),
                fov.right.tan(),
                fov.up.tan(),
                fov.down.tan(),
            );
            Some(((h - l) / (right - l), (v - u) / (d - u)))
        }
        Layer::Quad(pose, w, h) => {
            let back = pose.inverse();
            let o = back.transform_point(from);
            let r = back.rotation.rotate(ray);
            let t = -o.z / r.z;
            (t > 0.0).then_some(((o.x + r.x * t) / w + 0.5, 0.5 - (o.y + r.y * t) / h))
        }
    }
}

type Void = Option<sys::pfn::VoidFunction>;

fn inner<F: Copy>(name: &CStr) -> F {
    const { assert!(size_of::<F>() == size_of::<usize>()) };
    let mut f: Void = None;
    // SAFETY: o runtime falso devolve sempre uma função; quem chama dá o tipo certo para o nome.
    unsafe {
        runtime::get_proc(sys::Instance::NULL, name.as_ptr(), &mut f);
        std::mem::transmute_copy(&f.expect("função do runtime falso"))
    }
}

unsafe extern "system" fn wait_frame(
    session: sys::Session,
    info: *const sys::FrameWaitInfo,
    out: *mut sys::FrameState,
) -> R {
    let next = {
        let mut s = sim();
        s.commands();
        s.report();
        std::thread::sleep(std::mem::take(&mut s.stall));
        let now = Instant::now();
        s.next = (s.next + PERIOD).max(now);
        s.next
    };
    while Instant::now() < next {
        let left = next - Instant::now().min(next);
        if left > Duration::from_millis(2) {
            std::thread::sleep(Duration::from_millis(1));
        } else {
            std::thread::yield_now();
        }
    }
    let mut s = sim();
    s.head = s.head_at(next + AHEAD);
    *CABECA.lock().unwrap_or_else(|e| e.into_inner()) = Some(s.head);
    let shown = next + AHEAD;
    *MAOS.lock().unwrap_or_else(|e| e.into_inner()) = s.hands.map(|m| Some(m?.at(shown)));
    *RAPIDEZ.lock().unwrap_or_else(|e| e.into_inner()) = s.hands.map(|m| Some(m?.speed_at(shown)));
    let hands = s.hands.map(|m| Some(m?.at(shown).position));
    runtime::corpo().pontos = s.person.input(s.head, hands);
    drop(s);
    // SAFETY: os argumentos são os da chamada original.
    let result = unsafe { inner::<sys::pfn::WaitFrame>(c"xrWaitFrame")(session, info, out) };
    // O runtime falso conta a 90 Hz fixos: aqui valem a hora e a taxa de verdade.
    let shows = (next + AHEAD).duration_since(sim().start).as_nanos() as i64 + 2_000_000_000;
    estado().tempo = shows;
    // SAFETY: a chamada acima já escreveu ali.
    unsafe {
        (*out).predicted_display_time = sys::Time::from_nanos(shows);
        (*out).predicted_display_period = sys::Duration::from_nanos(PERIOD.as_nanos() as i64);
    }
    result
}

unsafe extern "system" fn end_frame(session: sys::Session, info: *const sys::FrameEndInfo) -> R {
    // SAFETY: os argumentos são os da chamada original.
    let result = unsafe { inner::<sys::pfn::EndFrame>(c"xrEndFrame")(session, info) };
    // SAFETY: ponteiro da especificação, vivo durante a chamada.
    if unsafe { (*info).layer_count } > 0 {
        let mut s = sim();
        s.save();
        s.measure_delay();
    }
    result
}

unsafe extern "system" fn create_session(
    instance: sys::Instance,
    info: *const sys::SessionCreateInfo,
    out: *mut sys::Session,
) -> R {
    // SAFETY: a sessão é sempre de D3D12, a única extensão oferecida.
    unsafe {
        let binding = (*info).next.cast::<sys::GraphicsBindingD3D12KHR>();
        sim().queue = ID3D12CommandQueue::from_raw_borrowed(&(*binding).queue).cloned();
        inner::<sys::pfn::CreateSession>(c"xrCreateSession")(instance, info, out)
    }
}

unsafe extern "system" fn destroy_session(session: sys::Session) -> R {
    let mut s = sim();
    // As que a placa ainda usa continuam vivas em `tap`.
    (s.queue, s.delay) = (None, None);
    s.photos.clear();
    tap::clear();
    s.reported = s.start;
    s.report();
    drop(s);
    // SAFETY: os argumentos são os da chamada original.
    unsafe { inner::<sys::pfn::DestroySession>(c"xrDestroySession")(session) }
}

unsafe extern "system" fn button(
    _: sys::Session,
    info: *const sys::ActionStateGetInfo,
    out: *mut sys::ActionStateBoolean,
) -> R {
    // SAFETY: ponteiro da especificação.
    unsafe {
        ((*out).current_state, (*out).is_active) = ((pressed(&*info)[0] > 0.5).into(), true.into())
    };
    R::SUCCESS
}

unsafe extern "system" fn value(
    _: sys::Session,
    info: *const sys::ActionStateGetInfo,
    out: *mut sys::ActionStateFloat,
) -> R {
    // SAFETY: ponteiro da especificação.
    unsafe { ((*out).current_state, (*out).is_active) = (pressed(&*info)[0], true.into()) };
    R::SUCCESS
}

unsafe extern "system" fn stick(
    _: sys::Session,
    info: *const sys::ActionStateGetInfo,
    out: *mut sys::ActionStateVector2f,
) -> R {
    // SAFETY: ponteiro da especificação.
    unsafe {
        let [x, y] = pressed(&*info);
        (*out).current_state = sys::Vector2f { x, y };
        (*out).is_active = true.into();
    }
    R::SUCCESS
}

unsafe extern "system" fn get_proc(
    instance: sys::Instance,
    name: *const c_char,
    out: *mut Void,
) -> R {
    // SAFETY: ponteiros da especificação; cada função vai com o nome do tipo dela.
    unsafe {
        let mine = match CStr::from_ptr(name).to_bytes() {
            b"xrWaitFrame" => wait_frame as *const (),
            b"xrEndFrame" => end_frame as *const (),
            b"xrCreateSession" => create_session as *const (),
            b"xrDestroySession" => destroy_session as *const (),
            // Só o que os comandos apertam: o runtime falso devolveria tudo apertado.
            b"xrGetActionStateBoolean" => button as *const (),
            b"xrGetActionStateFloat" => value as *const (),
            b"xrGetActionStateVector2f" => stick as *const (),
            b"xrGetInstanceProcAddr" => get_proc as *const (),
            _ => return runtime::get_proc(instance, name, out),
        };
        *out = Some(std::mem::transmute::<*const (), sys::pfn::VoidFunction>(
            mine,
        ));
    }
    R::SUCCESS
}

/// O que este headset diz saber do corpo. Vale antes de o jogo se conectar.
fn offer_body(what: &str) {
    let mut e = estado();
    e.corpo = match what {
        "tronco" => Some(false),
        "inteiro" | "tudo" => Some(true),
        _ => None,
    };
    e.rastreadores = matches!(what, "rastreadores" | "tudo");
}

#[repr(C)]
pub struct LoaderInfo {
    _private: [u8; 0],
}

/// `XrNegotiateRuntimeRequest`, de `openxr_loader_negotiation.h`.
#[repr(C)]
pub struct RuntimeRequest {
    kind: u32,
    version: u32,
    size: usize,
    interface_version: u32,
    api_version: u64,
    get_proc: Option<sys::pfn::GetInstanceProcAddr>,
}

/// # Safety
/// Só o loader do OpenXR chama, com a estrutura dele.
#[unsafe(no_mangle)]
pub unsafe extern "system" fn xrNegotiateLoaderRuntimeInterface(
    _info: *const LoaderInfo,
    request: *mut RuntimeRequest,
) -> R {
    // SAFETY: garantido por quem chama.
    let Some(request) = (unsafe { request.as_mut() }) else {
        return R::ERROR_INITIALIZATION_FAILED;
    };
    if request.kind != 3 || request.size != size_of::<RuntimeRequest>() {
        return R::ERROR_INITIALIZATION_FAILED;
    }
    // As fotos são gravadas em threads soltas: a DLL não pode sair da memória antes delas.
    let mut me = HMODULE::default();
    // SAFETY: o endereço é de uma função desta DLL.
    let pinned = unsafe {
        GetModuleHandleExW(
            GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
            PCWSTR(get_proc as *const u16),
            &mut me,
        )
    };
    if pinned.is_err() {
        return R::ERROR_INITIALIZATION_FAILED;
    }
    // SAFETY: só lê a primeira placa, a do jogo; com `MB_VR_WARP`, a por software do Windows, nos testes.
    let luid = unsafe {
        CreateDXGIFactory1::<IDXGIFactory1>()
            .and_then(|f| {
                if std::env::var_os("MB_VR_WARP").is_some() {
                    return f
                        .cast::<IDXGIFactory4>()?
                        .EnumWarpAdapter::<IDXGIAdapter1>();
                }
                f.EnumAdapters1(0)
            })
            .and_then(|a| a.GetDesc1())
            .map(|d| d.AdapterLuid)
            .unwrap_or_default()
    };
    runtime::zerar((luid.LowPart, luid.HighPart));
    offer_body(&std::env::var("MODBRIDGE_SIM_CORPO").unwrap_or_default());
    *TAMANHO.lock().unwrap_or_else(|e| e.into_inner()) = EYE;
    request.interface_version = 1;
    request.api_version = sys::Version::new(1, 0, 0).into_raw();
    request.get_proc = Some(get_proc);
    R::SUCCESS
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn meio_quadro_e_a_media_de_quatro_pontos() {
        let pixels = [
            [0, 10, 200, 255],
            [4, 10, 100, 255],
            [8, 10, 100, 255],
            [4, 14, 0, 255],
        ];
        let image = Rgba {
            width: 2,
            height: 2,
            pixels: pixels.concat(),
        };
        assert_eq!(halved(&image), (vec![4, 11, 100], 1, 1));
    }

    /// Uma tela de 16 por 9 na frente tem de sair com 16 por 9 pontos na foto inteira.
    #[test]
    fn a_tela_parada_sai_na_proporcao_dela() {
        let quad = Layer::Quad(
            Pose::new(Vec3::new(0.0, 0.0, -2.4), Quat::IDENTITY),
            3.2,
            1.8,
        );
        let (w, h) = whole_eye(&quad, (1904, 1041));
        let f = quest3_fov(true);
        let dot = [
            (f.right.tan() - f.left.tan()) / w as f32,
            (f.up.tan() - f.down.tan()) / h as f32,
        ];
        let seen = (3.2 / dot[0]) / (1.8 / dot[1]);
        assert!((seen / (16.0 / 9.0) - 1.0).abs() < 0.03, "{seen}");
        assert_eq!(whole_eye(&quad, (1904, 1041)), (2064, 2208));
    }

    fn close(a: Vec3, b: Vec3) {
        assert!(a.distance(b) < 0.02, "{a:?}, esperado {b:?}");
    }

    /// Os comandos do corpo, do texto até o que o ModBridge entrega ao jogo.
    #[test]
    fn os_comandos_do_corpo_chegam_ao_jogo() {
        use mb_vr::body::{Body, BodyFilter};
        let head = Pose::new(Vec3::new(0.3, 1.7, -0.2), Quat::from_yaw(0.5));
        let run = |person: &Person, filter: &mut BodyFilter| -> Option<Body> {
            let input = person.input(head, [None; 2]);
            let mut last = None;
            for _ in 0..180 {
                last = filter.step(&input, Some(head), 1.7, [None; 2], 1.0 / 120.0);
            }
            last
        };
        let (mut person, mut filter) = (Person::new(), BodyFilter::default());
        let all = |b: &Body| b.feet.iter().all(|f| f.weight == 1.0);
        assert!(all(&run(&person, &mut filter).unwrap()));
        person.command("tronco", vec!["40"]);
        person.command("pe", vec!["d", "0", "0.2", "0.3"]);
        let b = run(&person, &mut filter).unwrap();
        assert!((b.yaw().unwrap().0 - 0.5 - 40f32.to_radians()).abs() < 0.01);
        assert!((b.feet[1].value.y - 0.2).abs() < 0.03, "{:?}", b.feet[1]);
        person.command("corpo", vec!["perdido"]);
        assert_eq!(run(&person, &mut filter), None);
        person.command("corpo", vec!["invalido"]);
        assert_eq!(run(&person, &mut filter), None);
    }

    /// A última medida acaba com cópias ainda a caminho.
    #[test]
    fn a_mao_chega_no_meio_da_mudanca_e_o_ruido_nao_conta() {
        let run = |start: f32, end: f32| -> Vec<(f32, f32)> {
            (0..60)
                .map(|i| i as f32 * 8.3)
                .map(|ms| (ms, if ms < start { 5.0 } else { end }))
                .collect()
        };
        let (at, end) = arrival(&run(100.0, 44.0), 2.0);
        assert!((100.0..109.0).contains(&at.unwrap()), "{at:?}");
        assert_eq!(end, 44.0);
        assert_eq!(arrival(&run(100.0, 6.0), 0.4).0, None, "a mão não aparece");
        assert_eq!(
            arrival(&run(100.0, 44.0), 20.0).0,
            None,
            "a cena muda tanto quanto"
        );
        assert_eq!(arrival(&[], 0.0).0, None);
    }

    #[test]
    fn o_fim_do_atraso_nao_solta_copias_a_caminho() {
        tap::tests::a_placa_termina_antes(|copia| {
            drop(Delay {
                places: [Pose::IDENTITY; 2],
                left: 0,
                before: Vec::new(),
                noise: 0.0,
                quiet: 0,
                jumped: None,
                waiting: [(Instant::now(), copia)].into(),
                last: None,
                worst: [Duration::ZERO; 2],
                after: Vec::new(),
            });
        });
    }

    #[test]
    fn a_velocidade_da_mao_sai_das_poses() {
        let from = Pose::new(Vec3::new(0.2, 1.0, -0.3), Quat::from_yaw(0.4));
        let since = Instant::now();
        let going = |to, lasts| Move {
            from,
            to,
            since,
            lasts,
        };
        let middle = since + Duration::from_millis(250);

        let (walks, turns) = going(from, 0.5).speed_at(middle);
        close(walks, Vec3::ZERO);
        close(turns, Vec3::ZERO);

        // 1 m para a frente e 30 graus para a esquerda em meio segundo.
        let angle = 30f32.to_radians();
        let to = Pose::new(Vec3::new(0.2, 1.0, -1.3), Quat::from_yaw(0.4 + angle));
        let (walks, turns) = going(to, 0.5).speed_at(middle);
        close(walks, Vec3::new(0.0, 0.0, -2.0));
        close(turns, Vec3::new(0.0, 2.0 * angle, 0.0));

        // Em volta de outro eixo, partindo de uma mão já virada: o eixo é o do mundo, não o da mão.
        let nod = Quat::from_axis_angle(Vec3::new(1.0, 0.0, 0.0), -angle);
        let (_, turns) = going(Pose::new(from.position, nod * from.rotation), 0.5).speed_at(middle);
        close(turns, Vec3::new(-2.0 * angle, 0.0, 0.0));

        // Chegou: parada. Um salto na hora também não conta.
        let (walks, turns) = going(to, 0.5).speed_at(since + Duration::from_secs(1));
        close(walks, Vec3::ZERO);
        close(turns, Vec3::ZERO);
        close(going(to, 0.0).speed_at(since + PERIOD).0, Vec3::ZERO);
    }
}
