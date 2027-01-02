//! As mesmas imagens do jogo, para o headset. O monitor e o headset não as dividem: quando o headset as pede, a nossa saída no monitor
//! sai primeiro, e só volta um pouco depois de ele parar de pedir. Assim, o headset que dorme por um instante não desmonta nada.

use std::sync::{Mutex, MutexGuard, OnceLock, PoisonError};
use std::time::{Duration, Instant};

use mb_vr_d3d12::capture::Picture;
use mb_vr_d3d12::flat::Feed;
use mb_vr_d3d12::window::Window;
use mb_vr_d3d12::wrist::Layout;
use windows::Win32::Graphics::Direct3D12::ID3D12Device;
use windows::core::Result;

use crate::feed::Game;

/// Sem pedido por este tempo, a vez volta ao monitor.
const KEEPS: Duration = Duration::from_secs(3);

/// O que a thread do monitor faz agora.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum Turn {
    /// A vez é dela.
    Monitor,
    /// O headset espera: soltar tudo e chamar [`give`].
    Leave,
    /// A vez é do headset.
    Headset,
    /// O headset parou de pedir: as imagens já não são de ninguém, e a vez volta.
    Back,
}

struct Share {
    asked: Option<Instant>,
    given: bool,
}

impl Share {
    fn turn(&mut self, now: Instant) -> Turn {
        let asks = (self.asked).is_some_and(|at| now.saturating_duration_since(at) < KEEPS);
        match (asks, self.given) {
            (true, false) => Turn::Leave,
            (true, true) => Turn::Headset,
            (false, true) => {
                self.given = false;
                Turn::Back
            }
            (false, false) => Turn::Monitor,
        }
    }
}

static SHARE: Mutex<Share> = Mutex::new(Share {
    asked: None,
    given: false,
});

fn share() -> MutexGuard<'static, Share> {
    SHARE.lock().unwrap_or_else(PoisonError::into_inner)
}

pub(crate) fn turn() -> Turn {
    share().turn(Instant::now())
}

/// O monitor já soltou as imagens.
pub(crate) fn give() {
    share().given = true;
}

pub(crate) fn is_ours() -> bool {
    share().given
}

type Wrist = fn() -> Option<&'static Layout>;

static WRIST: OnceLock<Wrist> = OnceLock::new();

/// O HUD da mão do jogo. Perguntado a cada imagem: `None` = agora ele fica todo no painel, como com um menu aberto.
pub fn on_wrist(layout: Wrist) {
    let _ = WRIST.set(layout);
}

pub(crate) fn wrist() -> Option<&'static Layout> {
    WRIST.get().and_then(|layout| layout())
}

/// Para [`mb_vr_d3d12::Options::feed`].
pub struct Headset;

impl Feed for Headset {
    fn device(&self) -> Option<ID3D12Device> {
        Game.device().filter(|_| is_ours())
    }

    fn window(&self) -> Option<Window> {
        Game.window()
    }

    fn set_want(&self, want: bool) {
        // Quem solta as imagens é a thread do monitor, quando o prazo vence.
        if want {
            share().asked = Some(Instant::now());
            if is_ours() {
                Game.set_want(true);
            }
        }
    }

    fn prepare(&self) -> Result<()> {
        if is_ours() { Game.prepare() } else { Ok(()) }
    }

    fn take(&self) -> Option<Picture> {
        is_ours().then(|| Game.take()).flatten()
    }

    fn give_back(&self, picture: Picture, used: bool) {
        Game.give_back(picture, used);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_monitor_leaves_first_and_a_nap_does_not_bring_it_back() {
        let begin = Instant::now();
        let at = |s: f32| begin + Duration::from_secs_f32(s);
        let mut share = Share {
            asked: None,
            given: false,
        };
        assert_eq!(share.turn(at(0.0)), Turn::Monitor);
        share.asked = Some(at(1.0));
        // Até o monitor soltar, o headset espera.
        assert_eq!(share.turn(at(1.1)), Turn::Leave);
        assert_eq!(share.turn(at(1.2)), Turn::Leave);
        share.given = true;
        assert_eq!(share.turn(at(1.3)), Turn::Headset);
        // Uma soneca de 2 segundos.
        assert_eq!(share.turn(at(3.0)), Turn::Headset);
        share.asked = Some(at(3.1));
        assert_eq!(share.turn(at(5.0)), Turn::Headset);
        // O VR desligou: a vez volta, uma vez só.
        assert_eq!(share.turn(at(6.2)), Turn::Back);
        assert_eq!(share.turn(at(6.3)), Turn::Monitor);
    }
}
