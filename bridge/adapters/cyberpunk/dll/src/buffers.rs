//! A profundidade e os vetores de movimento de cada imagem, como o jogo os entrega ao DLSS. Servem ao modo "depth" e aos
//! quadros entre os do jogo.

use std::sync::atomic::{AtomicBool, AtomicU32, Ordering::*};
use std::time::{Duration, Instant};

use mb_cyberpunk_stereo::{depth, wide};
use mb_vr::math::{Pose, Quat, Vec3};
use mb_vr_d3d12::Log;
use mb_vr_d3d12::keep::DepthCopies;
use mb_vr_d3d12::stereo::{Depth, Hands, Motion};

use crate::{hud_layer, wish};

/// Depois de desligar ainda chegam imagens feitas antes.
const LINGER: Duration = Duration::from_millis(500);
const STEP: Duration = Duration::from_millis(10);

static ON: AtomicBool = AtomicBool::new(false);
/// A profundidade serve mesmo sem quadros intermediários.
static ALWAYS: AtomicBool = AtomicBool::new(false);
/// Quantas vezes ligou: a thread das cópias sai quando há outra.
static TURN: AtomicU32 = AtomicU32::new(0);
/// A tela em que o jogo desenha o HUD, em pontos.
static SCREEN: [AtomicU32; 2] = [const { AtomicU32::new(0) }; 2];
static DEPTHS: DepthCopies = DepthCopies::new();
static MOTIONS: DepthCopies = DepthCopies::of_motion();

/// Quer quadros entre os do jogo quem os ligou no menu dele.
pub fn more_frames() -> bool {
    ON.load(Acquire) && wish::more_frames()
}

/// Só recebe os avisos: a fita precisa deles também com a imagem única.
#[cfg(debug_assertions)]
pub fn listen() -> Result<(), String> {
    depth::watch(keep)
}

/// Repetir não faz mal. `always`: ver [`ALWAYS`].
pub fn turn_on(always: bool, log: &Log) -> Result<(), String> {
    ALWAYS.store(always, SeqCst);
    depth::watch(keep)?;
    if ON.swap(true, SeqCst) {
        return Ok(());
    }
    if let Err(e) = wish::watch() {
        log.line(format!("não li a geração de quadros do menu: {e}"));
    }
    // Criar textura demora: nunca na thread de desenho do jogo.
    let log = log.clone();
    let turn = TURN.fetch_add(1, SeqCst) + 1;
    let worker = move || {
        let mut off = None;
        loop {
            if TURN.load(Acquire) != turn {
                return;
            }
            if ON.load(Acquire) {
                off = None;
            } else if off.get_or_insert_with(Instant::now).elapsed() > LINGER {
                break;
            }
            for (what, copies) in [("a profundidade", &DEPTHS), ("o movimento", &MOTIONS)] {
                if let Err(e) = copies.prepare() {
                    log.line(format!("não guardei {what}: {e}"));
                }
            }
            if let Err(e) = hud_layer::prepare() {
                log.line(format!("não guardei o HUD: {e}"));
            }
            std::thread::sleep(STEP);
        }
        DEPTHS.clear();
        MOTIONS.clear();
    };
    std::thread::Builder::new()
        .name("modbridge-olho".into())
        .spawn(worker)
        .map(drop)
        .map_err(|e| {
            ON.store(false, SeqCst);
            depth::stop();
            e.to_string()
        })
}

pub fn turn_off() {
    ON.store(false, SeqCst);
    wish::stop();
    depth::stop();
}

pub fn screen() -> [u32; 2] {
    [0, 1].map(|i| SCREEN[i].load(Relaxed))
}

/// No meio do desenho do jogo, logo depois do DLSS.
fn keep(frame: &depth::Frame) {
    #[cfg(debug_assertions)]
    crate::pairing::stall("desenho");
    // SAFETY: o argumento da avaliação em andamento.
    let name = unsafe { mb_framegen::number_of(frame.frame) };
    hud_layer::named(name);
    for (to, v) in SCREEN.iter().zip(frame.output.into_iter().flatten()) {
        to.store(v, Relaxed);
    }
    #[cfg(debug_assertions)]
    if mb_vr_d3d12::tape::is_armed() {
        let jitter = mb_framegen::per_eye::jitter_of(name);
        let text = mb_framegen::camera_of(name).map_or(String::new(), |c| {
            format!("{c:?} tremor {jitter:?} maos {:?}", wide::hands_depth())
        });
        for (what, b) in [("fundo", Some(frame.depth)), ("vetores", frame.motion)] {
            let Some(b) = b else { continue };
            let text = format!("{:?} {text}", b.extent);
            // SAFETY: como em `copy`, abaixo.
            unsafe {
                mb_vr_d3d12::tape::input(what, frame.commands, b.resource, b.state, name, text);
            }
        }
    }
    let more = more_frames();
    if !more && !ALWAYS.load(Acquire) {
        return;
    }
    let copy = |copies: &DepthCopies, b: &depth::Buffer| {
        let [top, left, width, height] = b.extent;
        let area = [left, top, width, height];
        // SAFETY: a lista aberta e a textura que o jogo acabou de passar ao Streamline, no estado que ele informou.
        unsafe { copies.copy(frame.commands, b.resource, b.state, area, name) }
    };
    copy(&DEPTHS, &frame.depth);
    if let Some(motion) = frame.motion.filter(|_| more) {
        copy(&MOTIONS, &motion);
    }
}

/// A imagem que o jogo está mostrando tem profundidade guardada?
pub fn presenting() -> bool {
    mb_framegen::presenting_frame().is_some_and(|f| DEPTHS.of(f).is_some())
}

/// A profundidade e os vetores do quadro `number` estão guardados, ou não fazem falta?
pub fn has(number: usize) -> [bool; 2] {
    let more = more_frames();
    let depth = more || ON.load(Acquire) && ALWAYS.load(Acquire);
    [
        !depth || DEPTHS.of(number).is_some(),
        !more || MOTIONS.of(number).is_some(),
    ]
}

/// Roda no `Present`: sem espera.
pub fn image_depth() -> Option<Depth> {
    let camera = mb_framegen::presenting_camera()?;
    let frame = mb_framegen::presenting_frame()?;
    let (texture, area) = DEPTHS.of(frame)?;
    // `p = a + b / z`, com o perto em 1.
    let (a, b) = (camera.view_to_clip[2][2], camera.view_to_clip[3][2]);
    if !(b > 0.0 && a.abs() < 0.5) {
        return None;
    }
    // Vetores sem o movimento da câmera pediriam outra conta.
    let motion = (camera.motion)
        .filter(|m| m.with_camera)
        .and_then(|m| Some((m, MOTIONS.of(frame)?)));
    Some(Depth {
        texture,
        state: Default::default(),
        near: b / (1.0 - a),
        far: (a < 0.0).then(|| -b / a),
        reversed: true,
        area,
        hands: wide::hands_depth().map(hands),
        camera: camera
            .position
            .and_then(|at| place(at, camera.forward, camera.up)),
        motion: motion.map(|(m, (texture, area))| Motion {
            texture,
            state: Default::default(),
            area,
            scale: m.scale,
        }),
    })
}

/// A câmera do jogo (direita +X, frente +Y, cima +Z, em metros) nos nossos eixos.
fn place(at: [f32; 3], forward: [f32; 3], up: [f32; 3]) -> Option<Pose> {
    let ours = |[x, y, z]: [f32; 3]| Vec3::new(x, z, -y);
    let (forward, up) = (ours(forward).normalized()?, ours(up).normalized()?);
    // Primeiro vira para a frente certa, depois acerta a inclinação.
    let axis = Vec3::FORWARD.cross(forward);
    let first = if axis.length() < 1e-4 && forward.dot(Vec3::FORWARD) < 0.0 {
        Quat::from_yaw(std::f32::consts::PI)
    } else {
        let turn = axis.length().atan2(forward.dot(Vec3::FORWARD));
        Quat::from_axis_angle(axis, turn)
    };
    let now = first.rotate(Vec3::UP);
    let roll = now.cross(up).dot(forward).atan2(now.dot(up));
    let rotation = (Quat::from_axis_angle(forward, roll) * first).normalized();
    Some(Pose::new(ours(at), rotation))
}

/// `p' = escala * (perto / z) + soma`, ao contrário.
fn hands(h: wide::HandsDepth) -> Hands {
    let slope = 1.0 / (h.scale * h.near);
    Hands {
        beyond: h.offset,
        inverse_metres: [slope, -h.offset * slope],
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_camera_do_jogo_vira_a_nossa() {
        for (forward, up) in [
            ([0.0, 1.0, 0.0], [0.0, 0.0, 1.0]),
            ([0.0, -1.0, 0.0], [0.0, 0.0, 1.0]),
            ([1.0, 0.0, 0.0], [0.0, 0.6, 0.8]),
            ([0.0, 0.6, -0.8], [0.0, 0.8, 0.6]),
        ] {
            let pose = place([1.0, 2.0, 3.0], forward, up).unwrap();
            assert_eq!(pose.position, Vec3::new(1.0, 3.0, -2.0));
            let ours = |[x, y, z]: [f32; 3]| Vec3::new(x, z, -y);
            assert!(pose.rotation.rotate(Vec3::FORWARD).distance(ours(forward)) < 1e-3);
            assert!(pose.rotation.rotate(Vec3::UP).distance(ours(up)) < 1e-3);
        }
    }

    #[test]
    fn a_conta_das_maos_desfaz_a_do_jogo() {
        let h = wide::HandsDepth {
            scale: 0.1,
            offset: 0.9,
            near: 0.01,
        };
        let p = h.scale * h.near / 0.4 + h.offset;
        let [a, b] = hands(h).inverse_metres;
        assert!((1.0 / (a * p + b) - 0.4).abs() < 1e-3);
    }
}
