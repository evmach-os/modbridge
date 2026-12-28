//! O modo de 3D em que o jogo desenha os dois olhos, um em cada metade da imagem: com que lentes, quando elas mudam e a partir de
//! que imagem os dois já valem. O jogo entra por [`Game`].

use std::sync::atomic::{AtomicU32, Ordering::*};
use std::sync::{Mutex, MutexGuard, PoisonError};
use std::time::Duration;

use mb_vr::View;
use mb_vr::head::{EYES, FOLLOWING};
use mb_vr::lens::{Eyes, tangents, wider};
use mb_vr::math::{Fov, Pose, Vec3};

use crate::Log;
use crate::stereo::Shot;

/// Quantos quadros prontos ainda podem ser de antes da troca.
const IN_FLIGHT: u32 = 4;
/// Quanto desenhar além da visão, em radianos por lado. Virando rápido, a imagem chega 1 ou 2 quadros atrasada, e sem
/// esta sobra a borda ficaria preta.
const MARGIN: f32 = 0.05;
const WIDEST: f32 = 1.4;
/// Quanto esperar o headset dizer onde estão os olhos.
pub(crate) const EYES_WAIT: Duration = Duration::from_secs(2);
/// Mudança na distância entre os olhos (metros) ou na lente (radianos) que vale refazer as câmeras do jogo.
const MOVED: f32 = 0.0003;
const RESHAPED: f32 = 0.005;

/// Posição dos olhos em relação à cabeça, e a lente de cada um.
pub type Lenses = [(Pose, Fov); 2];

/// O que cada jogo faz do seu jeito.
pub trait Game {
    /// Passa a desenhar os dois olhos.
    fn turn_on(&self, eyes: &Eyes, lenses: &Lenses, log: &Log) -> Result<(), String>;
    /// Outros olhos: a pessoa girou o ajuste do headset. No `Present`: sem espera.
    fn set_eyes(&self, eyes: &Eyes, lenses: &Lenses);
    fn turn_off(&self, log: &Log);
    /// Uma imagem só enquanto `true`: carregamento, menu principal, cena.
    fn pause(&self, on: bool);
    /// A tela de carregamento está na frente?
    fn loading(&self) -> bool;
    /// O jogo desenha os dois agora?
    fn drawing(&self) -> bool;
    /// A cabeça com que foi feita a imagem que o jogo está mostrando.
    fn head(&self) -> Option<Pose>;
}

pub struct TwoEyes {
    lenses: Mutex<Option<Lenses>>,
    /// `Present`s seguidos com os dois olhos.
    shown: AtomicU32,
}

impl Default for TwoEyes {
    fn default() -> Self {
        Self::new()
    }
}

impl TwoEyes {
    pub const fn new() -> Self {
        Self {
            lenses: Mutex::new(None),
            shown: AtomicU32::new(0),
        }
    }

    fn lenses(&self) -> MutexGuard<'_, Option<Lenses>> {
        self.lenses.lock().unwrap_or_else(PoisonError::into_inner)
    }

    /// Roda na thread de controle: espera o headset dizer onde estão os olhos.
    pub fn turn_on(&self, game: &impl Game, log: &Log) -> Result<(), String> {
        let eyes = game_eyes(EYES.wait(EYES_WAIT)?.views)?;
        let new = drawn(&eyes);
        game.turn_on(&eyes, &new, log)?;
        self.shown.store(0, Relaxed);
        *self.lenses() = Some(new);
        Ok(())
    }

    /// Repetir não faz mal.
    pub fn turn_off(&self, game: &impl Game, log: &Log) {
        if self.lenses().take().is_some() {
            game.turn_off(log);
        }
    }

    /// Roda no `Present`: sem espera.
    pub fn shot(&self, game: &impl Game) -> Option<Shot> {
        let mut held = self.lenses.try_lock().ok()?;
        let lenses = (*held)?;
        if let Some(eyes) = EYES.read().and_then(|e| game_eyes(e.views).ok()) {
            let new = drawn(&eyes);
            if changed(&lenses, &new) {
                game.set_eyes(&eyes, &new);
                *held = Some(new);
            }
        }
        // Sem a câmera do jogador (tela inicial, cenas) ou carregando, o jogo faz uma imagem só, que vai para a tela virtual.
        // Numa travada, por longa que seja, os dois olhos continuam: pausar e voltar custa mais alguns quadros planos.
        game.pause(FOLLOWING.stopped() || game.loading());
        if !game.drawing() {
            self.shown.store(0, Relaxed);
            return None;
        }
        if self.shown.fetch_add(1, Relaxed) < IN_FLIGHT {
            return None;
        }
        let head = game.head()?;
        Some(Shot::Both {
            views: lenses.map(|(pose, fov)| View {
                pose: head * pose,
                fov,
            }),
        })
    }
}

fn game_eyes(views: [View; 2]) -> Result<Eyes, String> {
    Eyes::new(views.map(|v| (v.pose, wider(v.fov, MARGIN, WIDEST))))
}

/// Com que olhos o jogo desenha.
fn drawn(eyes: &Eyes) -> Lenses {
    let half = eyes.separation / 2.0;
    let [left, right] = eyes.rendered();
    let side = |x: f32| Pose::new(Vec3::new(x, 0.0, 0.0), Default::default());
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

/// Para quem guarda um histórico por olho: quanto cada um está ao lado do meio (metros) e a lente em tangentes.
pub fn sides(lenses: &Lenses) -> [(f32, [f32; 4]); 2] {
    lenses.map(|(pose, fov)| (pose.position.x, tangents(fov)))
}

#[cfg(test)]
mod tests {
    use std::cell::Cell;

    use super::*;

    #[derive(Default)]
    struct Fake {
        drawing: Cell<bool>,
        off: Cell<u32>,
    }

    impl Game for Fake {
        fn turn_on(&self, _: &Eyes, _: &Lenses, _: &Log) -> Result<(), String> {
            Ok(())
        }
        fn set_eyes(&self, _: &Eyes, _: &Lenses) {}
        fn turn_off(&self, _: &Log) {
            self.off.set(self.off.get() + 1);
        }
        fn pause(&self, _: bool) {}
        fn loading(&self) -> bool {
            false
        }
        fn drawing(&self) -> bool {
            self.drawing.get()
        }
        fn head(&self) -> Option<Pose> {
            Some(Pose::new(Vec3::new(0.0, 1.7, 0.0), Default::default()))
        }
    }

    fn at(half: f32, fov: Fov) -> Lenses {
        [-half, half].map(|x| (Pose::new(Vec3::new(x, 0.0, 0.0), Default::default()), fov))
    }

    #[test]
    fn as_imagens_a_caminho_na_troca_nao_contam() {
        let (two, game) = (TwoEyes::new(), Fake::default());
        assert!(two.shot(&game).is_none(), "desligado");
        *two.lenses() = Some(at(0.0315, mb_vr::fake::quest3_fov(true)));
        assert!(two.shot(&game).is_none());
        game.drawing.set(true);
        for _ in 0..IN_FLIGHT {
            assert!(two.shot(&game).is_none());
        }
        let Some(Shot::Both { views }) = two.shot(&game) else {
            panic!("os dois olhos já valem");
        };
        assert_eq!(views[1].pose.position, Vec3::new(0.0315, 1.7, 0.0));
        // Uma imagem única no meio: recomeça a contar.
        game.drawing.set(false);
        assert!(two.shot(&game).is_none());
        game.drawing.set(true);
        assert!(two.shot(&game).is_none());
        let log = Log::new(|_| {});
        two.turn_off(&game, &log);
        two.turn_off(&game, &log);
        assert_eq!(game.off.get(), 1);
    }

    #[test]
    fn so_uma_mudanca_de_verdade_refaz_as_cameras() {
        let fov = Fov {
            left: -0.9,
            right: 0.7,
            up: 0.8,
            down: -0.9,
        };
        let now = at(0.0315, fov);
        assert!(!changed(&now, &at(0.03155, fov)));
        assert!(changed(&now, &at(0.0325, fov)));
        assert!(changed(&now, &at(0.0315, Fov { left: -0.92, ..fov })));
    }
}
