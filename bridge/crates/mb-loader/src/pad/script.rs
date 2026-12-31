//! Só para as provas: o controle apertado por um arquivo, com um formato só para todo jogo.
//!
//! Cada linha: `ms botões gatilho-e gatilho-d lx ly rx ry ...`. Os botões vão em hexadecimal, os gatilhos de 0 a 255 e os analógicos de -1 a 1,
//! ou, acima disso, no número do Windows (até 32767). O que vier depois é do jogo ([`Step::more`]). `#` começa um comentário, e as linhas depois
//! de uma que só diz `repete` se repetem.

use std::path::PathBuf;
use std::sync::{Mutex, OnceLock, PoisonError};
use std::time::{Duration, Instant};

use super::{Gamepad, stick};

/// A variável com o nome do arquivo.
pub const FILE: &str = "MODBRIDGE_CONTROLE";

#[derive(Debug, Clone, PartialEq)]
pub struct Step {
    /// Desde o começo do roteiro.
    pub at: Duration,
    pub pad: Gamepad,
    pub more: Vec<i32>,
}

#[derive(Debug, Clone, Default, PartialEq)]
pub struct Script {
    pub steps: Vec<Step>,
    pub end: Duration,
    /// De onde as linhas se repetem.
    pub again: Option<Duration>,
}

fn axis(v: f32) -> i16 {
    if v.abs() <= 1.0 {
        stick([v; 2])[0]
    } else {
        v as i16
    }
}

impl Script {
    pub fn read(text: &str) -> Self {
        let mut all = Self::default();
        for line in text.lines() {
            let line = line.split('#').next().unwrap_or_default().trim();
            if line == "repete" {
                all.again = Some(all.end);
            }
            let mut words = line.split_whitespace();
            let Some(ms) = words.next().and_then(|w| w.parse().ok()) else {
                continue;
            };
            let buttons = words.next().and_then(|w| u16::from_str_radix(w, 16).ok());
            let numbers: Vec<f32> = words.filter_map(|w| w.parse().ok()).collect();
            let n = |i: usize| numbers.get(i).copied().unwrap_or(0.0);
            all.steps.push(Step {
                at: all.end,
                pad: Gamepad {
                    buttons: buttons.unwrap_or(0),
                    left_trigger: n(0) as u8,
                    right_trigger: n(1) as u8,
                    left: [axis(n(2)), axis(n(3))],
                    right: [axis(n(4)), axis(n(5))],
                },
                more: numbers.iter().skip(6).map(|v| *v as i32).collect(),
            });
            all.end += Duration::from_millis(ms);
        }
        all
    }

    /// Já está na parte que se repete?
    pub fn repeats(&self, since: Duration) -> bool {
        self.again
            .is_some_and(|from| since >= from && self.end > from)
    }

    /// A linha da vez. Sem repetição, a última vale até alguém parar.
    pub fn at(&self, mut since: Duration) -> Option<&Step> {
        if let Some(from) = self.again.filter(|_| self.repeats(since)) {
            let round = (self.end - from).as_millis() as u64;
            since = from + Duration::from_millis((since - from).as_millis() as u64 % round);
        }
        self.steps.iter().rev().find(|s| s.at <= since)
    }
}

static LIVE: OnceLock<PathBuf> = OnceLock::new();
static NOW: Mutex<Option<(Instant, Script)>> = Mutex::new(None);

/// O arquivo de [`FILE`] é lido e apagado cada vez que aparece: dá para mandar outro com o jogo aberto.
pub fn start() {
    let Some(file) = std::env::var_os(FILE) else {
        return;
    };
    let file = LIVE.get_or_init(|| file.into());
    std::thread::spawn(move || {
        loop {
            std::thread::sleep(Duration::from_millis(50));
            let Ok(text) = std::fs::read_to_string(file) else {
                continue;
            };
            let _ = std::fs::remove_file(file);
            let now = Some((Instant::now(), Script::read(&text)));
            *NOW.lock().unwrap_or_else(PoisonError::into_inner) = now;
        }
    });
}

pub fn on() -> bool {
    LIVE.get().is_some()
}

/// O que o arquivo aperta agora. No fim dele, nada.
pub fn pad() -> Gamepad {
    let now = NOW.lock().unwrap_or_else(PoisonError::into_inner);
    let step = now.as_ref().and_then(|(begun, script)| {
        let since = begun.elapsed();
        let runs = since < script.end || script.repeats(since);
        script.at(since).filter(|_| runs)
    });
    step.map_or(Gamepad::default(), |s| s.pad)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_script_is_read_in_the_two_ways_of_writing_a_stick() {
        let text = "# anda\n100 1000 0 255 0 32767 -32768 0\n\n200 0 0 0 0 1 -0.5 0 7 -8 1 30 # e o mouse\n50 zz\n";
        let all = Script::read(text);
        let ms = Duration::from_millis;
        assert_eq!((all.steps.len(), all.end, all.again), (3, ms(350), None));
        let first = &all.steps[0];
        assert_eq!(first.pad.buttons, 0x1000);
        assert_eq!((first.pad.left_trigger, first.pad.right_trigger), (0, 255));
        assert_eq!((first.pad.left, first.pad.right), ([0, 32767], [-32768, 0]));
        assert!(first.more.is_empty());
        let second = all.at(ms(299)).unwrap();
        assert_eq!(second.at, ms(100));
        assert_eq!(
            (second.pad.left, second.pad.right),
            ([0, 32767], [-16383, 0])
        );
        assert_eq!(second.more, [7, -8, 1, 30]);
        assert_eq!(all.at(ms(9000)).unwrap().pad, Gamepad::default());
        assert_eq!(Script::read("nada").at(ms(0)), None);
    }

    #[test]
    fn the_end_of_a_script_can_repeat() {
        let all = Script::read("100 1\nrepete\n50 2\n50 4\n");
        let ms = Duration::from_millis;
        let at = |t| all.at(ms(t)).unwrap().pad.buttons;
        assert_eq!([at(0), at(100), at(150), at(200), at(260)], [1, 2, 4, 2, 4]);
        assert!(!all.repeats(ms(99)) && all.repeats(ms(100)));
        // Nada depois do `repete`: não há o que repetir.
        assert!(!Script::read("100 1\nrepete").repeats(ms(500)));
    }
}
