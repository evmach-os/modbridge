//! O modo de 3D "full": o jogo desenha os dois olhos (`mb-cyberpunk-stereo`), e cada um vai para o seu lado.

use std::path::Path;
use std::sync::atomic::{AtomicU32, Ordering::*};
use std::sync::{Mutex, PoisonError};
use std::time::{Duration, Instant};

use mb_cyberpunk_hud as hud;
use mb_cyberpunk_stereo as stereo;
use mb_loader::filelog::FileLog;
use mb_vr::View;
use mb_vr::head::{EYES, FOLLOWING};
use mb_vr::math::{Fov, Pose};
use mb_vr_d3d12::Log;
use mb_vr_d3d12::config::{StereoMode, VrConfig};
use mb_vr_d3d12::stereo::Shot;

use crate::eye_history;

/// Quantos quadros prontos ainda podem ser de antes da troca.
const IN_FLIGHT: u32 = 4;
/// Quanto desenhar além da visão, em radianos por lado. Virando rápido, a imagem chega 1 ou 2 quadros atrasada, e sem
/// esta sobra a borda ficaria preta.
const MARGIN: f32 = 0.05;
/// Quanto esperar o headset dizer onde estão os olhos.
const EYES_WAIT: Duration = Duration::from_secs(2);

/// A imagem de cada olho: a tela do Quest 3. O jogo cria o vídeo antes de haver headset para perguntar.
const EYE: [u32; 2] = [2064, 2208];

pub type Lenses = [(Pose, Fov); 2];

/// Mudança na distância entre os olhos (metros) ou na lente (radianos) que vale refazer as câmeras do jogo.
const MOVED: f32 = 0.0003;
const RESHAPED: f32 = 0.005;

/// Posição dos olhos em relação à cabeça, e a lente de cada um.
static LENSES: Mutex<Option<Lenses>> = Mutex::new(None);
/// `Present`s seguidos com os dois olhos.
static SHOWN: AtomicU32 = AtomicU32::new(0);

/// Deixa os dois olhos prontos para F8 + V. Só vale na abertura do jogo, então roda mesmo com o VR desligado; quem não
/// quer escreve `mode = "mono"` no `vr.toml`.
pub fn prepare(log: &FileLog, config: &Path) {
    let text = std::fs::read_to_string(config).unwrap_or_default();
    if !refused(&text) {
        if sharp(&text) {
            let [width, height] = EYE;
            log.line(match stereo::resolution::ask(width * 2, height) {
                Ok(()) => format!("imagem: {width} x {height} por olho"),
                Err(e) => format!("imagem do tamanho do monitor: {e}"),
            });
        }
        let start = Instant::now();
        log.line(match stereo::prepare() {
            Ok(()) => format!(
                "dois olhos: preparado em {} ms",
                start.elapsed().as_millis()
            ),
            Err(e) => format!(
                "dois olhos indisponíveis ({} ms): {e}",
                start.elapsed().as_millis()
            ),
        });
    }
}

/// O jogo vai abrir em VR, desenhando os dois olhos, na resolução do headset? No monitor a janela fica do tamanho dele.
fn sharp(text: &str) -> bool {
    VrConfig::parse(text).is_ok_and(|(c, _)| {
        let full = matches!(c.stereo.mode, None | Some(StereoMode::Full));
        c.enabled && c.stereo.sharp && full
    })
}

fn refused(text: &str) -> bool {
    VrConfig::parse(text).is_ok_and(|(c, _)| c.stereo.mode == Some(StereoMode::Mono))
}

/// Liga ou desliga no jogo. Roda na thread de controle.
pub fn switch(mode: StereoMode, log: &Log) -> bool {
    match mode {
        StereoMode::Full => match turn_on(log) {
            Ok(()) => true,
            Err(e) => {
                log.line(format!("dois olhos: {e}"));
                false
            }
        },
        StereoMode::Mono => {
            if lenses().take().is_some() {
                eye_history::set(None);
                log.line(hud::summary());
                if let Err(e) = hud::turn_off() {
                    log.line(e);
                }
                log.line(stereo::resolution::summary());
                log.line(stereo::summary());
                if let Err(e) = stereo::turn_off() {
                    log.line(format!("dois olhos: {e}"));
                }
            }
            true
        }
        StereoMode::Depth => false,
    }
}

fn lenses() -> std::sync::MutexGuard<'static, Option<Lenses>> {
    LENSES.lock().unwrap_or_else(PoisonError::into_inner)
}

fn wider(f: Fov) -> Fov {
    let most = 1.4;
    Fov {
        left: (f.left - MARGIN).max(-most),
        right: (f.right + MARGIN).min(most),
        up: (f.up + MARGIN).min(most),
        down: (f.down - MARGIN).max(-most),
    }
}

fn turn_on(log: &Log) -> Result<(), String> {
    let start = Instant::now();
    let views = loop {
        if let Some(e) = EYES.read() {
            break e.views;
        }
        if start.elapsed() > EYES_WAIT {
            return Err("o headset não disse onde estão os olhos".into());
        }
        std::thread::sleep(Duration::from_millis(10));
    };
    let eyes = game_eyes(views)?;
    stereo::turn_on(&eyes)?;
    // Sem isto a imagem continua certa, só o HUD fica duplicado.
    if let Err(e) = hud::turn_on(&eyes) {
        log.line(e);
    }
    SHOWN.store(0, Relaxed);
    let new = drawn(&eyes);
    eye_history::set(Some(&new));
    *lenses() = Some(new);
    Ok(())
}

fn game_eyes(views: [View; 2]) -> Result<stereo::Eyes, String> {
    stereo::Eyes::new(views.map(|v| (v.pose, wider(v.fov))))
}

/// Com que olhos o jogo desenha.
fn drawn(eyes: &stereo::Eyes) -> Lenses {
    let half = eyes.separation / 2.0;
    let [left, right] = eyes.rendered();
    let side = |x: f32| Pose::new(mb_vr::math::Vec3::new(x, 0.0, 0.0), Default::default());
    [(side(-half), left), (side(half), right)]
}

/// A pessoa girou o ajuste do headset?
fn changed(old: &Lenses, new: &Lenses) -> bool {
    let apart = |l: &Lenses| l[0].0.position.distance(l[1].0.position);
    let sides = |f: Fov| [f.left, f.right, f.up, f.down];
    (apart(old) - apart(new)).abs() > MOVED
        || old.iter().zip(new).any(|((_, a), (_, b))| {
            sides(*a)
                .iter()
                .zip(sides(*b))
                .any(|(a, b)| (a - b).abs() > RESHAPED)
        })
}

/// Roda no `Present`: sem espera.
pub fn shot() -> Option<Shot> {
    let mut held = LENSES.try_lock().ok()?;
    let lenses = (*held)?;
    if let Some(eyes) = EYES.read().and_then(|e| game_eyes(e.views).ok()) {
        let new = drawn(&eyes);
        if changed(&lenses, &new) {
            stereo::set_eyes(&eyes);
            hud::set_eyes(&eyes);
            eye_history::set(Some(&new));
            *held = Some(new);
        }
    }
    // Sem a câmera do jogador (tela inicial, cenas) ou carregando, o jogo faz uma imagem só, que vai para a tela virtual.
    // Numa travada, por longa que seja, os dois olhos continuam: pausar e voltar custa mais alguns quadros planos.
    stereo::pause(FOLLOWING.stopped() || crate::menu::on_loading_screen());
    if !stereo::drawing_both() {
        SHOWN.store(0, Relaxed);
        return None;
    }
    if SHOWN.fetch_add(1, Relaxed) < IN_FLIGHT {
        return None;
    }
    let head = crate::image_head()?;
    Some(Shot::Both {
        views: lenses.map(|(pose, fov)| View {
            pose: head * pose,
            fov,
        }),
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn so_mono_escrito_recusa_os_dois_olhos() {
        assert!(!refused(""));
        assert!(!refused("enabled = true\n"));
        assert!(!refused("[stereo]\nmode = \"full\"\n"));
        assert!(!refused("[stereo]\n# mode = \"mono\"\n"));
        assert!(refused("[stereo]\nmode = \"mono\"\n"));
    }

    #[test]
    fn so_uma_mudanca_de_verdade_refaz_as_cameras() {
        let fov = Fov {
            left: -0.9,
            right: 0.7,
            up: 0.8,
            down: -0.9,
        };
        let at = |half: f32, fov: Fov| {
            [-half, half].map(|x| {
                let pose = Pose::new(mb_vr::math::Vec3::new(x, 0.0, 0.0), Default::default());
                (pose, fov)
            })
        };
        let now = at(0.0315, fov);
        assert!(!changed(&now, &at(0.03155, fov)));
        assert!(changed(&now, &at(0.0325, fov)));
        assert!(changed(&now, &at(0.0315, Fov { left: -0.92, ..fov })));
    }
}
