//! O controle que o jogo lê pelo Windows (XInput). O gancho é um só ([`hook`]): o jogo recebe o que o conector responder em [`Game`].
//! [`Presses`] são os apertos por um tempo, e [`script`], nas provas, os que vêm de um arquivo.

#[cfg(all(windows, any(target_arch = "x86_64", target_arch = "x86")))]
pub mod hook;
pub mod script;

use std::sync::{Mutex, MutexGuard, PoisonError};
use std::time::{Duration, Instant};

/// `XINPUT_GAMEPAD`.
#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct Gamepad {
    pub buttons: u16,
    pub left_trigger: u8,
    pub right_trigger: u8,
    pub left: [i16; 2],
    pub right: [i16; 2],
}

/// `XINPUT_STATE`.
#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct State {
    pub packet: u32,
    pub pad: Gamepad,
}

const _: () = assert!(size_of::<State>() == 16);

pub mod button {
    pub const UP: u16 = 0x0001;
    pub const DOWN: u16 = 0x0002;
    pub const LEFT: u16 = 0x0004;
    pub const RIGHT: u16 = 0x0008;
    pub const START: u16 = 0x0010;
    pub const BACK: u16 = 0x0020;
    pub const L3: u16 = 0x0040;
    pub const R3: u16 = 0x0080;
    pub const LB: u16 = 0x0100;
    pub const RB: u16 = 0x0200;
    pub const A: u16 = 0x1000;
    pub const B: u16 = 0x2000;
    pub const X: u16 = 0x4000;
    pub const Y: u16 = 0x8000;
}

/// O que o jogo recebe do controle 1. Os outros passam como vieram.
pub trait Game: Sync {
    /// `real` é o controle de verdade, se houver um. Sem resposta, vale ele.
    fn pad(&self, real: Option<Gamepad>) -> Option<Gamepad>;

    /// O headset faz as vezes do controle agora? Então o jogo acha que há um, e que a janela dele está na frente.
    fn worn(&self) -> bool {
        false
    }

    /// A vibração que o jogo pediu com o headset no lugar do controle: o motor grave e o agudo, de 0 a 1.
    fn shake(&self, _: [f32; 2]) {}
}

/// Junta dois controles: os botões dos dois, e o eixo que estiver mais longe do centro.
pub fn merge(real: Gamepad, ours: Gamepad) -> Gamepad {
    let far = |s: [i16; 2]| s.map(|v| i64::from(v).pow(2)).iter().sum::<i64>();
    let stick = |a, b| if far(b) > far(a) { b } else { a };
    Gamepad {
        buttons: real.buttons | ours.buttons,
        left_trigger: real.left_trigger.max(ours.left_trigger),
        right_trigger: real.right_trigger.max(ours.right_trigger),
        left: stick(real.left, ours.left),
        right: stick(real.right, ours.right),
    }
}

/// De -1 a 1 para o que o Windows usa.
pub fn stick(v: [f32; 2]) -> [i16; 2] {
    v.map(|v| (v.clamp(-1.0, 1.0) * 32767.0) as i16)
}

/// Ninguém precisa segurar mais que isto.
const LONGEST: Duration = Duration::from_secs(60);

#[derive(Debug, Clone, Copy)]
struct Press {
    until: Instant,
    buttons: u16,
    /// Analógico esquerdo e direito, de -1 a 1.
    sticks: Option<[f32; 4]>,
}

/// O que está apertado por um tempo, por cima do controle de verdade.
#[derive(Debug, Default)]
pub struct Presses(Mutex<Vec<Press>>);

impl Presses {
    pub const fn new() -> Self {
        Self(Mutex::new(Vec::new()))
    }

    fn all(&self) -> MutexGuard<'_, Vec<Press>> {
        self.0.lock().unwrap_or_else(PoisonError::into_inner)
    }

    /// Mexer nos analógicos de novo troca o movimento anterior.
    pub fn press(&self, now: Instant, buttons: u16, sticks: Option<[f32; 4]>, time: Duration) {
        let mut all = self.all();
        if sticks.is_some() {
            all.retain(|p| p.sticks.is_none());
        }
        all.push(Press {
            until: now + time.min(LONGEST),
            buttons,
            sticks,
        });
    }

    pub fn release(&self) {
        self.all().clear();
    }

    /// Põe em `pad` o que está apertado. Falso = nada está.
    pub fn over(&self, now: Instant, pad: &mut Gamepad) -> bool {
        let mut all = self.all();
        all.retain(|p| now < p.until);
        for p in all.iter() {
            pad.buttons |= p.buttons;
            if let Some([a, b, c, d]) = p.sticks {
                (pad.left, pad.right) = (stick([a, b]), stick([c, d]));
            }
        }
        !all.is_empty()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn two_controllers_become_one() {
        let real = Gamepad {
            buttons: button::A,
            left_trigger: 200,
            left: [i16::MIN, 0],
            ..Default::default()
        };
        assert_eq!(merge(real, Gamepad::default()), real);
        let ours = Gamepad {
            buttons: button::B,
            left_trigger: 10,
            right_trigger: 90,
            left: [100, 100],
            right: [5, 5],
        };
        let both = merge(real, ours);
        assert_eq!(both.buttons, button::A | button::B);
        assert_eq!((both.left_trigger, both.right_trigger), (200, 90));
        assert_eq!((both.left, both.right), (real.left, ours.right));
    }

    #[test]
    fn a_press_lasts_its_time_over_the_real_controller() {
        let real = Gamepad {
            buttons: button::UP,
            left: [5; 2],
            right: [5; 2],
            ..Gamepad::default()
        };
        let (begin, ms) = (Instant::now(), Duration::from_millis);
        let seen = |all: &Presses, at| {
            let mut pad = real;
            all.over(begin + ms(at), &mut pad).then_some(pad)
        };
        let all = Presses::new();
        assert_eq!(seen(&all, 0), None);
        all.press(begin, button::RB, None, ms(100));
        let tap = seen(&all, 50).unwrap();
        assert_eq!((tap.buttons, tap.left), (button::RB | button::UP, [5; 2]));
        assert_eq!(seen(&all, 100), None);
        // Um movimento novo troca o anterior, e o botão continua.
        all.press(begin, button::A, None, ms(100));
        all.press(begin, 0, Some([1.0; 4]), ms(100));
        all.press(begin, 0, Some([0.0, 2.0, 0.0, -1.0]), ms(100));
        let walk = seen(&all, 10).unwrap();
        assert_eq!((walk.left, walk.right), ([0, 32767], [0, -32767]));
        assert_eq!(walk.buttons, button::A | button::UP);
        all.release();
        assert_eq!(seen(&all, 10), None);
    }
}
