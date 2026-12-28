//! Quadros gerados com o jogo no monitor, sem headset.
//!
//! ```text
//!  NVIDIA:      chega a N ─► mostra o instante entre N-1 e N ─► meio intervalo ─► mostra a N
//!  Reprojeção:  chega a N ─► mostra a N ─► meio intervalo ─► mostra a N meio intervalo adiante
//! ```
//!
//! A da NVIDIA não adivinha nada, e por isso segura a imagem nova por meio intervalo. A Reprojeção não segura nada, e o que ela
//! não tinha como ver (atrás do que se mexe) é preenchido.

use std::sync::Arc;
use std::sync::atomic::{AtomicU32, Ordering::*};
use std::time::{Duration, Instant};

use mb_vr::View;
use mb_vr::math::Pose;
use windows::Win32::Foundation::E_FAIL;
use windows::Win32::Graphics::Direct3D12::{ID3D12Device, ID3D12Resource};
use windows::core::{Error, Result};

use crate::ahead::Ahead;
use crate::capture::{Capture, Picture, Taken};
use crate::config::MonitorFrames;
use crate::halfway::{Halfway, half};
use crate::hooks;
use crate::over::Over;
use crate::stereo::Shot;

/// Imagens mais espaçadas que isto (22 por segundo) não têm um meio que valha a pena.
const SLOWEST: Duration = Duration::from_millis(45);
/// Quanto o último intervalo pesa na média: um engasgo não muda o ritmo.
const WEIGHT: f32 = 0.15;

/// Mostrados desde o começo: os do jogo e os gerados.
pub static SHOWN: [AtomicU32; 2] = [const { AtomicU32::new(0) }; 2];

enum Maker {
    Nvidia(Box<Halfway>),
    Reprojection(Box<Ahead>),
}

enum Next {
    /// A imagem do jogo que está em `held`.
    Real,
    Made(ID3D12Resource),
}

pub struct Flat {
    device: ID3D12Device,
    maker: Maker,
    held: Option<Picture>,
    next: Option<(Instant, Next)>,
    interval: Option<Duration>,
    /// Por último: as filas dos geradores esperam pela dela.
    over: Over,
}

/// O intervalo do jogo, sem os solavancos.
fn smooth(mean: Option<Duration>, now: Duration) -> Duration {
    mean.map_or(now, |m| m.mul_f32(1.0 - WEIGHT) + now.mul_f32(WEIGHT))
}

/// O HUD que o jogo entregou à parte. No monitor ele cobre a imagem inteira.
fn layer_of(taken: &Taken) -> Option<&ID3D12Resource> {
    taken.overlay.as_ref().map(|o| &o.texture)
}

/// A nossa saída está na tela e põe a camada por cima? Só então o jogo pode deixar de desenhá-la.
pub fn takes_layer() -> bool {
    crate::over::TAKES_LAYER.load(Acquire)
}

/// De onde a câmera vai estar vendo daqui a meio intervalo, se continuar como vinha.
fn later(old: Shot, new: Shot) -> Option<Shot> {
    let ([a, _], [b, _]) = match (old, new) {
        (Shot::Same { views: a }, Shot::Same { views: b }) => (a, b),
        _ => return None,
    };
    let step = half(Pose::IDENTITY, a.pose.inverse() * b.pose);
    let view = View {
        pose: b.pose * step,
        ..b
    };
    Some(Shot::Same { views: [view; 2] })
}

impl Flat {
    fn new(capture: &Arc<Capture>, taken: &Taken, frames: MonitorFrames) -> Result<Option<Self>> {
        let (Some((device, _)), Some(window)) = (capture.source(), capture.window()) else {
            return Ok(None);
        };
        let over = hooks::untouched(capture, || {
            Over::new(&device, window.handle(), taken.image, taken.color)
        })
        .map_err(|e| Error::new(E_FAIL, e))??;
        let maker = match frames {
            MonitorFrames::Game => return Ok(None),
            MonitorFrames::Nvidia => Maker::Nvidia(Box::new(Halfway::new(&device, over.queue())?)),
            MonitorFrames::Reprojection => {
                Maker::Reprojection(Box::new(Ahead::new(&device, over.queue())?))
            }
        };
        Ok(Some(Self {
            device,
            maker,
            held: None,
            next: None,
            interval: None,
            over,
        }))
    }

    fn serves(&self, capture: &Capture, taken: &Taken) -> bool {
        let device = capture.source().is_some_and(|(d, _)| d == self.device);
        let window = capture.window().map(|w| w.handle());
        device && window.is_some_and(|w| self.over.fits(w, taken.image))
    }

    fn real(&mut self) -> Result<()> {
        if let Some(p) = &self.held {
            self.over.show(&p.left.texture, layer_of(&p.left))?;
            SHOWN[0].fetch_add(1, Relaxed);
        }
        Ok(())
    }

    fn made(&mut self, texture: &ID3D12Resource) -> Result<()> {
        SHOWN[1].fetch_add(1, Relaxed);
        let layer = self.held.as_ref().and_then(|p| layer_of(&p.left));
        self.over.show(texture, layer)
    }

    /// Uma imagem nova do jogo.
    fn arrive(&mut self, capture: &Capture, picture: Picture) -> Result<()> {
        // Atrasada: a nova vale mais.
        self.next = None;
        self.give_back(capture)?;
        let taken = &self.held.insert(picture).left;
        let now = Instant::now();
        let gap = (taken.before)
            .map(|(_, at)| taken.at.saturating_duration_since(at))
            .filter(|gap| *gap < SLOWEST);
        let Some(gap) = gap else {
            self.interval = None;
            return self.real();
        };
        let interval = smooth(self.interval, gap);
        self.interval = Some(interval);
        let at = now + interval / 2;
        let made = match &mut self.maker {
            Maker::Nvidia(m) => m.between(taken)?,
            Maker::Reprojection(m) => {
                let to = (taken.before).and_then(|(old, _)| later(old, taken.shot?));
                match to {
                    Some(to) => m.seen_from(taken, to, 0.5)?.map(|t| t.texture),
                    None => None,
                }
            }
        };
        match (made, &self.maker) {
            (None, _) => self.real(),
            (Some(texture), Maker::Nvidia(_)) => {
                self.next = Some((at, Next::Real));
                self.made(&texture)
            }
            (Some(texture), Maker::Reprojection(_)) => {
                self.next = Some((at, Next::Made(texture)));
                self.real()
            }
        }
    }

    fn give_back(&mut self, capture: &Capture) -> Result<()> {
        let Some(old) = self.held.take() else {
            return Ok(());
        };
        let done = old.images().try_for_each(|t| {
            // SAFETY: fila e fence vivas; tudo o que lê a imagem já foi mandado.
            unsafe { self.over.queue().Signal(&t.read, t.value) }
        });
        capture.give_back(old, done.is_ok());
        done
    }

    /// Mostra o que já está na hora, e diz quando é a próxima.
    fn due(&mut self) -> Result<Option<Instant>> {
        let Some((at, _)) = &self.next else {
            return Ok(None);
        };
        if *at > Instant::now() {
            return Ok(Some(*at));
        }
        match self.next.take() {
            Some((_, Next::Made(texture))) => self.made(&texture)?,
            Some((_, Next::Real)) => self.real()?,
            None => {}
        }
        Ok(None)
    }
}

/// Um passo da thread do monitor. Devolve quando há o que mostrar.
pub fn step(
    flat: &mut Option<Flat>,
    capture: &Arc<Capture>,
    frames: MonitorFrames,
) -> Result<Option<Instant>> {
    capture.set_want(true);
    capture.prepare()?;
    if let Some(picture) = capture.take() {
        if !(flat.as_ref()).is_some_and(|f| f.serves(capture, &picture.left)) {
            stop(flat, capture);
            match Flat::new(capture, &picture.left, frames) {
                Ok(new) => *flat = new,
                Err(e) => {
                    capture.give_back(picture, false);
                    return Err(e);
                }
            }
        }
        match flat {
            Some(f) => f.arrive(capture, picture)?,
            None => capture.give_back(picture, false),
        }
    }
    flat.as_mut().map_or(Ok(None), Flat::due)
}

pub fn stop(flat: &mut Option<Flat>, capture: &Capture) {
    if let Some(mut f) = flat.take() {
        // Falhou ao avisar a placa: soltar a saída espera por ela.
        let _ = f.give_back(capture);
    }
}

#[cfg(test)]
mod tests {
    use mb_vr::math::{Fov, Quat, Vec3};

    use super::*;

    fn shot(x: f32, yaw: f32) -> Shot {
        let fov = Fov {
            left: -0.8,
            right: 0.8,
            up: 0.5,
            down: -0.5,
        };
        let pose = Pose::new(Vec3::new(x, 0.0, 0.0), Quat::from_yaw(yaw));
        Shot::Same {
            views: [View { pose, fov }; 2],
        }
    }

    #[test]
    fn the_camera_goes_on_as_it_was_going() {
        let Some(Shot::Same { views }) = later(shot(1.0, 0.0), shot(1.2, 0.0)) else {
            panic!()
        };
        assert!((views[0].pose.position.x - 1.3).abs() < 1e-5);
        let Some(Shot::Same { views }) = later(shot(0.0, 0.1), shot(0.0, 0.2)) else {
            panic!()
        };
        let turn = views[0].pose.rotation.heading() - Quat::from_yaw(0.25).heading();
        assert!(turn.abs() < 1e-4, "{turn}");
    }

    #[test]
    fn a_hiccup_does_not_change_the_rhythm() {
        let ms = Duration::from_millis;
        assert_eq!(smooth(None, ms(16)), ms(16));
        let after = smooth(Some(ms(16)), ms(40));
        assert!(after > ms(16) && after < ms(20), "{after:?}");
    }
}
