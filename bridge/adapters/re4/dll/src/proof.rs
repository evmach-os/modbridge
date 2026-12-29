//! Só para as provas: o controle do jogo, apertado por um arquivo. Com `MODBRIDGE_CONTROLE` na abertura, o arquivo desse nome é
//! lido e apagado a cada vez que aparece. Cada linha: `ms botões gatilho-e gatilho-d lx ly rx ry`, com os botões em hexadecimal, os
//! gatilhos de 0 a 255 e os analógicos de -32768 a 32767.

use std::path::PathBuf;
use std::sync::{Mutex, OnceLock, PoisonError};
use std::time::{Duration, Instant};

use mb_vr_hands::pad::Gamepad;

static FILE: OnceLock<PathBuf> = OnceLock::new();
static STEPS: Mutex<Vec<(Instant, Gamepad)>> = Mutex::new(Vec::new());

pub fn start() {
    let Some(file) = std::env::var_os("MODBRIDGE_CONTROLE") else {
        return;
    };
    let file = FILE.get_or_init(|| file.into());
    std::thread::spawn(move || {
        loop {
            std::thread::sleep(Duration::from_millis(50));
            let Ok(text) = std::fs::read_to_string(file) else {
                continue;
            };
            let _ = std::fs::remove_file(file);
            *STEPS.lock().unwrap_or_else(PoisonError::into_inner) = read(&text, Instant::now());
        }
    });
}

pub fn on() -> bool {
    FILE.get().is_some()
}

/// Os passos e, no fim, tudo solto.
fn read(text: &str, mut at: Instant) -> Vec<(Instant, Gamepad)> {
    let mut all = Vec::new();
    for line in text.lines() {
        let mut words = line.split_whitespace();
        let Some(ms) = words.next().and_then(|w| w.parse().ok()) else {
            continue;
        };
        let buttons = words.next().and_then(|w| u16::from_str_radix(w, 16).ok());
        let numbers: Vec<i32> = words.filter_map(|w| w.parse().ok()).collect();
        let n = |i: usize| numbers.get(i).copied().unwrap_or(0);
        let axis = |i: usize| n(i).clamp(-32768, 32767) as i16;
        let pad = Gamepad {
            buttons: buttons.unwrap_or(0),
            left_trigger: n(0) as u8,
            right_trigger: n(1) as u8,
            left: [axis(2), axis(3)],
            right: [axis(4), axis(5)],
        };
        all.push((at, pad));
        at += Duration::from_millis(ms);
    }
    all.push((at, Gamepad::default()));
    all
}

pub fn pad() -> Gamepad {
    let steps = STEPS.lock().unwrap_or_else(PoisonError::into_inner);
    let now = Instant::now();
    let current = steps.iter().rev().find(|(at, _)| *at <= now);
    current.map_or(Gamepad::default(), |(_, pad)| *pad)
}
