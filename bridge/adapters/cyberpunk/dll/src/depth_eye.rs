//! O modo de 3D "depth": o jogo desenha uma imagem, do lugar do olho principal e com uma lente que cobre os dois olhos. O outro
//! olho sai dela e da profundidade, no `mb-vr-d3d12`.
//!
//! A câmera de cada imagem vem do que o jogo contou ao Streamline sobre aquele quadro. Por isso trocar de modo ou de olho não
//! mistura nada: a imagem que ainda estava a caminho aparece com a câmera dela.

use std::sync::atomic::{AtomicBool, AtomicU32, Ordering::*};
use std::sync::{Mutex, PoisonError};
use std::time::{Duration, Instant};

use mb_cyberpunk_camera as head_camera;
use mb_cyberpunk_hud::{self as hud, flat::Panel};
use mb_cyberpunk_stereo::{depth, eyes, wide};
use mb_vr::head::{EYES, FOLLOWING};
use mb_vr::math::{Fov, Pose, Vec3};
use mb_vr::{Eye, View};
use mb_vr_d3d12::Log;
use mb_vr_d3d12::lens_for;
use mb_vr_d3d12::stereo::{Depth, Overlay, Place, Shot};
use mb_vr_d3d12::wrist::Patch;

use crate::{buffers, hud_layer, menu, scope};

/// Quanto desenhar além da visão, em radianos por lado: a imagem chega um pouco atrasada. Para o lado do outro olho,
/// [`lens_for`] ainda abre mais. Diferente do modo "full" de propósito: pela lente sabemos de que modo é cada imagem.
const MARGIN: f32 = 0.052;
const WIDEST: f32 = 1.4;
/// Diferença, em tangentes, para ser a mesma lente.
const SAME: f32 = 2e-4;
const EYES_WAIT: Duration = Duration::from_secs(2);
const STEP: Duration = Duration::from_millis(10);

/// Só mexemos no HUD dentro da imagem enquanto as imagens são as nossas.
const OURS: Duration = Duration::from_millis(150);
/// Na troca de modo uma ou outra imagem chega sem profundidade. Por este tempo é melhor segurar a anterior, com 3D.
const GAP: Duration = Duration::from_millis(300);
static ON: AtomicBool = AtomicBool::new(false);
/// O HUD é nosso agora.
static HUD: AtomicBool = AtomicBool::new(false);
/// Ele vem numa textura à parte.
static LAYER: AtomicBool = AtomicBool::new(false);
/// As imagens que chegam agora são as deste modo.
static SHOWING: AtomicBool = AtomicBool::new(false);
/// A última imagem com a nossa lente.
static LAST_SHOT: Mutex<Option<Instant>> = Mutex::new(None);
/// A última imagem com profundidade.
static LAST_DEPTH: Mutex<Option<Instant>> = Mutex::new(None);
/// A lente pedida ao jogo e a de antes. Fica depois de desligar, para as imagens que ainda vêm.
static LENS: Mutex<Option<[Fov; 2]>> = Mutex::new(None);
/// Imagens mostradas, sem câmera conhecida, com outra lente, e sem profundidade.
static COUNT: [AtomicU32; 4] = [const { AtomicU32::new(0) }; 4];

pub fn turn_on(log: &Log) -> Result<(), String> {
    let start = Instant::now();
    let eyes = loop {
        if let Some(e) = EYES.read() {
            break e;
        }
        if start.elapsed() > EYES_WAIT {
            return Err("o headset não disse onde estão os olhos".into());
        }
        std::thread::sleep(STEP);
    };
    COUNT.iter().for_each(|c| c.store(0, Relaxed));
    let lens = lens_for(eyes.views, eyes.main, MARGIN);
    let watched = buffers::turn_on(true, log);
    // As primeiras imagens ainda vêm sem ela: também é melhor segurar a anterior.
    *LAST_DEPTH.lock().unwrap_or_else(PoisonError::into_inner) = watched.is_ok().then(Instant::now);
    if let Err(e) = watched {
        // Sem ela a imagem ainda serve, igual nos dois olhos.
        log.line(format!("sem a profundidade do jogo: {e}"));
    }
    if let Err(e) = wide::turn_on(lens) {
        buffers::turn_off();
        return Err(e);
    }
    *LENS.lock().unwrap_or_else(PoisonError::into_inner) = Some([lens; 2]);
    if let Err(e) = menu::watch() {
        log.line(format!("não sei quando há um menu aberto: {e}"));
    }
    // A câmera só vai para o olho principal em `shot`, quando os dois olhos já saíram.
    ON.store(true, SeqCst);
    Ok(())
}

pub fn turn_off(log: &Log) {
    if LAYER.swap(false, SeqCst) {
        hud_layer::turn_off(log);
        log.line(menu::summary());
        scope::stop();
        log.line(scope::summary());
    }
    if !ON.swap(false, SeqCst) {
        menu::stop();
        return;
    }
    head_camera::set_aside(0.0);
    buffers::turn_off();
    menu::stop();
    let [shown, unknown, other, flat] = [0, 1, 2, 3].map(|i| COUNT[i].load(Relaxed));
    log.line(format!(
        "um olho e profundidade: {shown} imagens, {unknown} sem câmera, {other} de outra lente, {flat} sem profundidade; {}; {}",
        wide::summary(),
        depth::summary()
    ));
    if let Err(e) = wide::turn_off() {
        log.line(format!("um olho e profundidade: {e}"));
    }
}

/// Tira o HUD da imagem, para ele ir por cima dos dois olhos já prontos. Se não der, ele fica na imagem, na parte que os
/// olhos veem. Só depois de o do modo "full" sair.
pub fn hud_on(log: &Log) {
    match hud::turn_on_single() {
        Ok(()) => HUD.store(true, SeqCst),
        Err(e) => return log.line(e),
    }
    match hud_layer::turn_on(false) {
        Ok(()) => LAYER.store(true, SeqCst),
        Err(e) => log.line(format!("o HUD fica na imagem: {e}")),
    }
}

/// Idem no modo "full": um HUD inteiro por olho, em vez de um em cada metade da imagem. As letras ficam nítidas, e ele não
/// entra nos quadros intermediários. [`turn_off`] desfaz.
pub fn both_hud_on(log: &Log) {
    if let Err(e) = menu::watch() {
        log.line(format!("não sei quando há um menu aberto: {e}"));
    }
    if let Err(e) = scope::watch() {
        log.line(format!("a luneta não amplia: {e}"));
    }
    match hud_layer::turn_on(true) {
        Ok(()) => LAYER.store(true, SeqCst),
        Err(e) => log.line(format!("o HUD fica na imagem: {e}")),
    }
}

/// Devolve os marcadores do mundo. A textura do HUD só sai em [`turn_off`]: até chegar a primeira imagem do outro modo, ainda
/// mostramos as deste.
pub fn hud_off(log: &Log) {
    if HUD.swap(false, SeqCst) {
        hud::set_single(None);
        hud::set_markers(None);
        log.line(hud::summary());
        if let Err(e) = hud::turn_off() {
            log.line(e);
        }
    }
}

/// A tela do HUD num painel parado diante da cabeça, visto de `x` metros ao lado do meio dela com a lente `f`.
fn hud_map(f: Fov, x: f32, aspect: f32) -> hud::flat::Map {
    let panel = Panel::new(aspect);
    let [l, r, u, d] = [f.left, f.right, f.up, f.down].map(f32::tan);
    let per_tangent = [2.0 / (r - l), 2.0 / (u - d)];
    let reach = panel.reach();
    hud::flat::Map {
        scale: [reach[0] * per_tangent[0], reach[1] * per_tangent[1]],
        offset: [
            -x / panel.distance * per_tangent[0] - (r + l) / (r - l),
            -(u + d) / (u - d),
        ],
    }
}

/// Do painel para onde o jogo projeta os marcadores do mundo: ele usa a lente que pediu, e não a larga.
fn marker_map([fov, wide]: [f32; 2], aspect: f32) -> hud::flat::Map {
    let up = (fov.to_radians() / 2.0).tan();
    let [x, y] = Panel::new(aspect).reach();
    hud::flat::Map {
        scale: [x / (up * wide), y / up],
        offset: [0.0; 2],
    }
}

/// A imagem que o jogo está mostrando é deste modo?
pub fn showing() -> bool {
    SHOWING.load(Acquire)
}

/// O jogo já mostra imagens do outro modo.
pub fn other_mode() {
    SHOWING.store(false, Release);
    let playing = !FOLLOWING.stopped() && !menu::open();
    hud_layer::take(playing && LAYER.load(Acquire));
}

/// Num menu e fora da câmera do jogador (carregamento, cena), a interface fica como o jogo a fez.
fn place_hud(lens: Fov, x: f32) {
    let playing = !FOLLOWING.stopped() && !menu::open();
    let layer = LAYER.load(Acquire);
    SHOWING.store(true, Release);
    hud_layer::take(layer && playing);
    if !HUD.load(Acquire) {
        return;
    }
    let screen = buffers::screen();
    let ours = LAST_SHOT
        .try_lock()
        .is_ok_and(|at| at.is_some_and(|at| at.elapsed() < OURS));
    let ours = ours && playing && screen[1] > 0;
    let aspect = screen[0] as f32 / screen[1] as f32;
    if layer {
        let map = ours.then(wide::wanted).flatten();
        hud::set_markers(map.map(|wanted| marker_map(wanted, aspect)));
    } else {
        hud::set_single(ours.then(|| (hud_map(lens, x, aspect), screen)));
    }
}

fn wider(f: Fov) -> Fov {
    Fov {
        left: (f.left - MARGIN).max(-WIDEST),
        right: (f.right + MARGIN).min(WIDEST),
        up: (f.up + MARGIN).min(WIDEST),
        down: (f.down - MARGIN).max(-WIDEST),
    }
}

fn half(views: [View; 2]) -> f32 {
    views[0].pose.position.distance(views[1].pose.position) / 2.0
}

fn aside(views: [View; 2], eye: Eye) -> f32 {
    half(views) * [-1.0, 1.0][eye.index()]
}

fn same(a: Fov, b: Fov) -> bool {
    let sides = |f: Fov| [f.left, f.right, f.up, f.down].map(f32::tan);
    sides(a)
        .iter()
        .zip(sides(b))
        .all(|(a, b)| (a - b).abs() < SAME * (1.0 + b * b))
}

/// Roda no `Present`: sem espera.
pub fn shot() -> Option<Shot> {
    let mut held = LENS.try_lock().ok()?;
    // Na troca do olho principal, as imagens a caminho ainda têm a lente do outro.
    let [lens, before] = (*held)?;
    let on = ON.load(Acquire);
    let eyes = EYES.read()?;
    if on {
        head_camera::set_aside(aside(eyes.views, eyes.main));
        let new = lens_for(eyes.views, eyes.main, MARGIN);
        if !same(lens, new) {
            wide::set_lens(new);
            *held = Some([new, lens]);
        }
        place_hud(new, aside(eyes.views, eyes.main));
    }
    let count = |i: usize| COUNT[i].fetch_add(1, Relaxed);
    let Some(camera) = mb_framegen::presenting_camera() else {
        count(1);
        return None;
    };
    let made = head_camera::made_with(camera.forward, camera.up);
    let Some(((head, x), fov)) = made.zip(eyes::fov_of(&camera.view_to_clip)) else {
        count(1);
        return None;
    };
    if !same(fov, lens) && !same(fov, before) {
        count(2);
        return None;
    }
    if let Ok(mut at) = LAST_SHOT.try_lock() {
        *at = Some(Instant::now());
    }
    let deep = buffers::presenting();
    if let Ok(mut last) = LAST_DEPTH.try_lock() {
        if deep {
            *last = Some(Instant::now());
        } else if last.is_some_and(|at| at.elapsed() < GAP) {
            count(3);
            return None;
        }
    }
    count(0);
    Some(describe(head, x, fov, eyes))
}

fn describe(head: Pose, x: f32, fov: Fov, eyes: mb_vr::head::Eyes) -> Shot {
    let at = |x: f32| head * Pose::new(Vec3::new(x, 0.0, 0.0), Default::default());
    let main = match x {
        x if x < 0.0 => Eye::Left,
        x if x > 0.0 => Eye::Right,
        // Feita antes de a câmera ir para o olho.
        _ => eyes.main,
    };
    let half = half(eyes.views);
    let side = |i: usize, x: f32| View {
        pose: at(x),
        fov: wider(eyes.views[i].fov),
    };
    Shot::One {
        main,
        image: View { pose: at(x), fov },
        views: [side(0, -half), side(1, half)],
    }
}

/// A profundidade da imagem que o jogo está mostrando.
///
/// TODO(fase-11, cyberpunk): partes translúcidas não estão na profundidade, e deixam um contorno no olho reconstruído (cabo de uma
/// pistola). O jogo também marca a cor antes das partículas (0x27) e uma máscara de mudança (0x1D), que podem dizer **onde** elas
/// estão, mas não a que distância: usar a do sólido mais perto acertaria a arma e entortaria a vista por uma janela. Falta
/// ver no jogo o que cada marca contém.
pub fn image_depth() -> Option<Depth> {
    let found = buffers::image_depth();
    COUNT[3].fetch_add(found.is_none().into(), Relaxed);
    found
}

/// O que vai para o pulso. O resto (mira, marcadores, legendas, avisos e dicas de botões) continua na tela.
static WRIST: [Patch; 5] = [
    // Vida e reflexos.
    Patch {
        from: [0.063, 0.080, 0.225, 0.075],
        to: [0.08, 0.04, 0.84, 0.16],
    },
    // Minimapa.
    Patch {
        from: [0.810, 0.085, 0.125, 0.225],
        to: [0.04, 0.22, 0.46, 0.48],
    },
    // Arma e munição.
    Patch {
        from: [0.785, 0.845, 0.150, 0.060],
        to: [0.52, 0.22, 0.45, 0.10],
    },
    // Telefone, veículo, itens rápidos.
    Patch {
        from: [0.063, 0.735, 0.112, 0.170],
        to: [0.55, 0.34, 0.39, 0.34],
    },
    // Missão.
    Patch {
        from: [0.700, 0.325, 0.235, 0.130],
        to: [0.08, 0.72, 0.84, 0.25],
    },
];

/// O HUD da imagem que o jogo está mostrando, se ele não está nela.
pub fn image_overlay() -> Option<Overlay> {
    if !LAYER.load(Acquire) {
        return None;
    }
    if !showing() {
        if !mb_cyberpunk_stereo::drawing_both() {
            return None;
        }
        return Some(Overlay {
            texture: hud_layer::halves_of(mb_framegen::presenting_frame()?)?,
            place: Place::EachPanel {
                distance: Panel::DISTANCE,
                width: Panel::WIDTH,
            },
            wrist: &WRIST,
        });
    }
    // A altura do painel sai da textura.
    let panel = Panel::new(1.0);
    Some(Overlay {
        texture: hud_layer::hud_of(mb_framegen::presenting_frame()?)?,
        place: Place::Panel {
            distance: panel.distance,
            width: panel.width,
        },
        wrist: &WRIST,
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    fn eyes(main: Eye) -> mb_vr::head::Eyes {
        let view = |i: usize| View {
            pose: Pose::new(Vec3::new([-0.032, 0.032][i], 0.0, 0.0), Default::default()),
            fov: mb_vr::fake::quest3_fov(i == 0),
        };
        mb_vr::head::Eyes {
            views: [view(0), view(1)],
            main,
        }
    }

    #[test]
    fn a_imagem_diz_de_que_olho_ela_e() {
        let lens = lens_for(eyes(Eye::Right).views, Eye::Right, MARGIN);
        assert!(lens.left < -0.9 && lens.left + lens.right < -0.1);
        let head = Pose::new(Vec3::new(0.0, 1.0, 0.0), Default::default());
        // A câmera era a do esquerdo, mas o direito acabou de ser escolhido: vale como a imagem foi feita.
        let Shot::One { main, image, views } = describe(head, -0.032, lens, eyes(Eye::Right))
        else {
            panic!();
        };
        assert_eq!(main, Eye::Left);
        assert_eq!(image.pose, views[0].pose);
        assert!((views[1].pose.position.x - 0.032).abs() < 1e-6);
        assert!(same(lens, image.fov));
        assert!(!same(lens, views[0].fov));
    }

    #[test]
    fn o_marcador_cai_na_direcao_do_ponto() {
        // Sem mira e com ela.
        for fov in [59.2f32, 35.0] {
            let up = (fov / 2.0).to_radians().tan();
            let map = marker_map([fov, 1.778], 16.0 / 9.0);
            let reach = Panel::new(16.0 / 9.0).reach();
            for degrees in [-12.0f32, 0.0, 12.0] {
                let certa = [degrees.to_radians().tan(), 0.2];
                let game = [certa[0] / (up * 1.778), certa[1] / up];
                let panel = map.undo(game);
                for i in 0..2 {
                    assert!((panel[i] * reach[i] - certa[i]).abs() < 1e-5);
                }
            }
        }
    }

    #[test]
    fn o_hud_fica_a_dois_metros_e_dentro_da_vista() {
        let e = eyes(Eye::Right);
        let lens = lens_for(e.views, e.main, MARGIN);
        let map = hud_map(lens, 0.032, 16.0 / 9.0);
        // O meio da tela, na vista do olho direito: 32 mm para a esquerda a 2 m.
        let at = |v: f32, a: f32, b: f32| a.tan() + (v + 1.0) / 2.0 * (b.tan() - a.tan());
        let x = |v: f32| at(map.apply([v, 0.0])[0], lens.left, lens.right);
        assert!((x(0.0) + 0.016).abs() < 1e-5);
        assert!(at(map.apply([0.0, 0.0])[1], lens.down, lens.up).abs() < 1e-5);
        // As bordas cabem no que os dois olhos veem.
        let [left, right] = e.views.map(|v| v.fov);
        assert!(x(-1.0) > right.left.tan() && x(1.0) < left.right.tan());
    }
}
