//! O modo de 3D em que o jogo desenha uma imagem só, do lugar do olho principal e com uma lente que cobre os dois. O outro olho
//! sai dela e da profundidade ([`crate::rebuild`]). O jogo entra por [`Switch`] e
//! [`Images`].
//!
//! Cada imagem diz com que câmera foi feita. Por isso trocar de modo ou de olho não mistura nada: a que ainda estava a caminho
//! aparece com a câmera dela.

use std::sync::atomic::{AtomicBool, AtomicU32, Ordering::*};
use std::sync::{Mutex, PoisonError};
use std::time::{Duration, Instant};

use mb_vr::head::{EYES, Eyes};
use mb_vr::lens::{same, wider};
use mb_vr::math::{Fov, Pose, Vec3};
use mb_vr::{Eye, View};

use crate::rebuild::lens_for;
use crate::stereo::Shot;
use crate::two_eyes::EYES_WAIT;

/// Quanto desenhar além da visão, em radianos por lado: a imagem chega um pouco atrasada. Para o lado do outro olho,
/// [`lens_for`] ainda abre mais. Diferente do modo de dois olhos de propósito: pela lente sabemos de que modo é cada imagem.
const MARGIN: f32 = 0.052;
const WIDEST: f32 = 1.4;
/// As imagens são as nossas enquanto a última tem menos que isto.
const OURS: Duration = Duration::from_millis(150);
/// Na troca de modo uma ou outra imagem chega sem profundidade. Por este tempo é melhor segurar a anterior, com 3D.
const GAP: Duration = Duration::from_millis(300);

/// A câmera da imagem que o jogo está mostrando.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Made {
    pub head: Pose,
    /// Quanto ela estava ao lado do meio da cabeça, em metros.
    pub aside: f32,
    pub lens: Fov,
}

/// Ligar e desligar no jogo. Roda na thread de controle.
pub trait Switch {
    /// Passa a guardar a profundidade de cada imagem. `false` = não deu: a imagem ainda serve, igual nos dois olhos.
    fn keep_depth(&self) -> bool;
    fn drop_depth(&self);
    /// Dá esta lente à vista do jogador.
    fn turn_on(&self, lens: Fov) -> Result<(), String>;
    /// A câmera volta para o meio da cabeça.
    fn centre(&self);
}

/// O que se pergunta e se pede ao jogo em cada imagem. Roda no `Present`: sem espera.
pub trait Images {
    fn set_lens(&self, lens: Fov);
    /// Leva a câmera para o lado do meio da cabeça, em metros.
    fn set_aside(&self, metres: f32);
    /// A lente e o lado de agora, e se as imagens que chegam já são as deste modo: para pôr o HUD no lugar.
    fn placed(&self, lens: Fov, aside: f32, ours: bool);
    fn made(&self) -> Option<Made>;
    /// A imagem que o jogo está mostrando tem profundidade guardada?
    fn has_depth(&self) -> bool;
}

/// O que aconteceu com cada imagem.
enum Count {
    Shown,
    Unknown,
    Other,
    Flat,
}

pub struct OneEye {
    /// Ver [`Self::on_screen`].
    screen: Option<f32>,
    on: AtomicBool,
    /// A lente pedida ao jogo e a de antes. Fica depois de desligar, para as imagens que ainda vêm.
    lens: Mutex<Option<[Fov; 2]>>,
    /// A última imagem com a nossa lente, e a última com profundidade.
    last_shot: Mutex<Option<Instant>>,
    last_depth: Mutex<Option<Instant>>,
    count: [AtomicU32; 4],
}

impl Default for OneEye {
    fn default() -> Self {
        Self::new()
    }
}

impl OneEye {
    pub const fn new() -> Self {
        Self::made_for(None)
    }

    /// Para o jogo que só desenha na proporção da tela (`aspect`, largura por altura): os dois lados iguais, e em cima igual a embaixo. Ela
    /// cobre a que os olhos pedem. Um jogo destes pode aceitar outra proporção na câmera dele e não a usar: a imagem chega achatada de lado, e o
    /// mundo escorrega quando a cabeça vira.
    pub const fn on_screen(aspect: f32) -> Self {
        Self::made_for(Some(aspect))
    }

    const fn made_for(screen: Option<f32>) -> Self {
        Self {
            screen,
            on: AtomicBool::new(false),
            lens: Mutex::new(None),
            last_shot: Mutex::new(None),
            last_depth: Mutex::new(None),
            count: [const { AtomicU32::new(0) }; 4],
        }
    }

    fn lens_of(&self, eyes: &Eyes) -> Fov {
        let lens = lens_for(eyes.views, eyes.main, MARGIN);
        self.screen.map_or(lens, |aspect| on_screen(lens, aspect))
    }

    /// Roda na thread de controle: espera o headset dizer onde estão os olhos. A câmera só vai para o olho principal em
    /// [`Self::shot`], quando o modo anterior já saiu.
    pub fn turn_on(&self, game: &impl Switch) -> Result<(), String> {
        let eyes = EYES.wait(EYES_WAIT)?;
        self.count.iter().for_each(|c| c.store(0, Relaxed));
        let lens = self.lens_of(&eyes);
        // As primeiras imagens ainda vêm sem ela: também é melhor segurar a anterior.
        let depth = game.keep_depth().then(Instant::now);
        *self
            .last_depth
            .lock()
            .unwrap_or_else(PoisonError::into_inner) = depth;
        if let Err(e) = game.turn_on(lens) {
            game.drop_depth();
            return Err(e);
        }
        *self.lens.lock().unwrap_or_else(PoisonError::into_inner) = Some([lens; 2]);
        self.on.store(true, SeqCst);
        Ok(())
    }

    /// `false` = já estava desligado. A lente é o jogo que devolve.
    pub fn turn_off(&self, game: &impl Switch) -> bool {
        if !self.on.swap(false, SeqCst) {
            return false;
        }
        game.centre();
        game.drop_depth();
        true
    }

    pub fn summary(&self) -> String {
        let [shown, unknown, other, flat] = self.count.each_ref().map(|c| c.load(Relaxed));
        format!(
            "um olho e profundidade: {shown} imagens, {unknown} sem câmera, {other} de outra lente, {flat} sem profundidade"
        )
    }

    fn count(&self, what: Count) {
        self.count[what as usize].fetch_add(1, Relaxed);
    }

    /// Uma imagem foi para o headset sem a profundidade dela.
    pub fn flat(&self) {
        self.count(Count::Flat);
    }

    /// Roda no `Present`: sem espera.
    pub fn shot(&self, game: &impl Images) -> Option<Shot> {
        let mut held = self.lens.try_lock().ok()?;
        // Na troca do olho principal, as imagens a caminho ainda têm a lente do outro.
        let [lens, before] = (*held)?;
        let eyes = EYES.read()?;
        if self.on.load(Acquire) {
            let aside = aside(eyes.views, eyes.main);
            game.set_aside(aside);
            let new = self.lens_of(&eyes);
            if !same(lens, new) {
                game.set_lens(new);
                *held = Some([new, lens]);
            }
            let ours = self
                .last_shot
                .try_lock()
                .is_ok_and(|at| at.is_some_and(|at| at.elapsed() < OURS));
            game.placed(new, aside, ours);
        }
        let Some(made) = game.made() else {
            self.count(Count::Unknown);
            return None;
        };
        if !same(made.lens, lens) && !same(made.lens, before) {
            self.count(Count::Other);
            return None;
        }
        if let Ok(mut at) = self.last_shot.try_lock() {
            *at = Some(Instant::now());
        }
        let deep = game.has_depth();
        if let Ok(mut last) = self.last_depth.try_lock() {
            if deep {
                *last = Some(Instant::now());
            } else if last.is_some_and(|at| at.elapsed() < GAP) {
                self.count(Count::Flat);
                return None;
            }
        }
        self.count(Count::Shown);
        Some(describe(made, eyes))
    }
}

fn on_screen(lens: Fov, aspect: f32) -> Fov {
    let side = lens.right.max(-lens.left).tan();
    let tall = lens.up.max(-lens.down).tan().max(side / aspect);
    let (side, tall) = ((tall * aspect).atan(), tall.atan());
    Fov {
        left: -side,
        right: side,
        up: tall,
        down: -tall,
    }
}

fn half(views: [View; 2]) -> f32 {
    views[0].pose.position.distance(views[1].pose.position) / 2.0
}

fn aside(views: [View; 2], eye: Eye) -> f32 {
    half(views) * [-1.0, 1.0][eye.index()]
}

fn describe(made: Made, eyes: Eyes) -> Shot {
    let at = |x: f32| made.head * Pose::new(Vec3::new(x, 0.0, 0.0), Default::default());
    let main = match made.aside {
        x if x < 0.0 => Eye::Left,
        x if x > 0.0 => Eye::Right,
        // Feita antes de a câmera ir para o olho.
        _ => eyes.main,
    };
    let half = half(eyes.views);
    let side = |i: usize, x: f32| View {
        pose: at(x),
        fov: wider(eyes.views[i].fov, MARGIN, WIDEST),
    };
    Shot::One {
        main,
        image: View {
            pose: at(made.aside),
            fov: made.lens,
        },
        views: [side(0, -half), side(1, half)],
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_imagem_diz_de_que_olho_ela_e() {
        let view = |i: usize| View {
            pose: Pose::new(Vec3::new([-0.032, 0.032][i], 0.0, 0.0), Default::default()),
            fov: mb_vr::fake::quest3_fov(i == 0),
        };
        let eyes = Eyes {
            views: [view(0), view(1)],
            main: Eye::Right,
        };
        let lens = lens_for(eyes.views, Eye::Right, MARGIN);
        assert!(lens.left < -0.9 && lens.left + lens.right < -0.1);
        // A câmera era a do esquerdo, mas o direito acabou de ser escolhido: vale como a imagem foi feita.
        let made = Made {
            head: Pose::new(Vec3::new(0.0, 1.0, 0.0), Default::default()),
            aside: -0.032,
            lens,
        };
        let Shot::One { main, image, views } = describe(made, eyes) else {
            panic!();
        };
        assert_eq!(main, Eye::Left);
        assert_eq!(image.pose, views[0].pose);
        assert!((views[1].pose.position.x - 0.032).abs() < 1e-6);
        assert!(same(lens, image.fov));
        assert!(!same(lens, views[0].fov));
        assert_eq!(aside(eyes.views, Eye::Left), -0.032);
        let even = OneEye::on_screen(16.0 / 9.0).lens_of(&eyes);
        assert_eq!((even.left, even.down), (-even.right, -even.up));
        assert!(even.left <= lens.left && even.right >= lens.right);
        assert!(even.up >= lens.up && even.down <= lens.down);
    }
}
