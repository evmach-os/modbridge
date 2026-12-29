//! O vigia: se o jogo parar de fazer quadros, o registro diz onde cada thread dele parou. Sem isso, um travamento com a pessoa jogando não
//! deixa pista nenhuma, porque o jogo não fecha nem avisa.
//!
//! Para cada thread vai o lugar em que ela está e, da pilha, os endereços para onde ela voltaria: `módulo+distância`, do mais recente para o
//! mais antigo. Pode sobrar um endereço velho no meio; o caminho verdadeiro está sempre entre eles.

use std::collections::BTreeMap;
use std::time::{Duration, Instant};

use crate::filelog::FileLog;
use crate::memory::{Memory, ProcessMemory};
use crate::win::{self, Stopped};

/// Sem quadro novo por este tempo, travou.
const LONG: Duration = Duration::from_secs(10);
const LOOK: Duration = Duration::from_secs(1);
/// Quanto da pilha de cada thread olhar, e quantos endereços anotar.
const STACK: usize = 24 * 1024;
const PLACES: usize = 28;
/// Um jogo que para e volta muitas vezes não enche o registro.
const TIMES: u32 = 3;

/// Decide quando avisar.
struct Judge {
    last: Option<(u64, Instant)>,
    told: bool,
    left: u32,
}

#[derive(Debug, PartialEq)]
enum Say {
    Stuck(Duration),
    /// Voltou sozinho.
    Back,
}

impl Judge {
    const fn new() -> Self {
        Self {
            last: None,
            told: false,
            left: TIMES,
        }
    }

    /// `frames` é a contagem de quadros do jogo; zero = ainda não fez nenhum.
    fn step(&mut self, frames: u64, now: Instant) -> Option<Say> {
        let since = match self.last {
            Some((before, since)) if before == frames && frames > 0 => since,
            _ => {
                self.last = Some((frames, now));
                return std::mem::take(&mut self.told).then_some(Say::Back);
            }
        };
        let still = now - since;
        if self.told || still < LONG || self.left == 0 {
            return None;
        }
        self.told = true;
        self.left -= 1;
        Some(Say::Stuck(still))
    }
}

/// Vigia até o jogo fechar. `frames` diz quantos quadros o jogo já fez. Roda numa thread própria, uma vez por segundo.
pub fn watch(log: &FileLog, frames: fn() -> u64) -> std::io::Result<()> {
    let log = log.clone();
    let work = move || {
        let mut judge = Judge::new();
        loop {
            std::thread::sleep(LOOK);
            match judge.step(frames(), Instant::now()) {
                Some(Say::Stuck(still)) => tell(&log, still),
                Some(Say::Back) => log.line("vigia: o jogo voltou a fazer quadros"),
                None => {}
            }
        }
    };
    let thread = std::thread::Builder::new().name("modbridge-vigia".into());
    thread.spawn(work).map(drop)
}

fn tell(log: &FileLog, still: Duration) {
    let threads = win::stopped(STACK);
    log.line(format!(
        "vigia: o jogo parou de fazer quadros há {} s; {} threads, e onde cada uma está:",
        still.as_secs(),
        threads.len()
    ));
    for line in lines(&threads, &win::module_of, &after_a_call) {
        log.line(line);
    }
}

/// Antes deste endereço há uma chamada? É o que separa uma volta de um número qualquer da pilha.
fn after_a_call(at: usize) -> bool {
    let mut code = [0u8; 7];
    if !ProcessMemory.read(at as u64 - 7, &mut code) {
        return false;
    }
    // `call rel32`, ou `call` por registro ou memória (FF /2), com 2, 3, 6 ou 7 bytes.
    code[2] == 0xE8
        || [5, 4, 1, 0]
            .iter()
            .any(|i| code[*i] == 0xFF && code[i + 1] & 0x38 == 0x10)
}

/// Uma linha por caminho; threads paradas no mesmo lugar ficam juntas.
fn lines(
    threads: &[Stopped],
    module: &dyn Fn(usize) -> Option<(String, usize)>,
    returns: &dyn Fn(usize) -> bool,
) -> Vec<String> {
    let mut same: BTreeMap<String, Vec<String>> = BTreeMap::new();
    for t in threads {
        let name = |at: usize| module(at).map(|(m, off)| format!("{m}+{off:x}"));
        let here = name(t.place).unwrap_or_else(|| format!("{:x}", t.place));
        let back = t.stack.iter().copied().filter(|at| *at > 0x10000);
        let back = back.filter_map(|at| name(at).filter(|_| returns(at)));
        let path: Vec<String> = std::iter::once(here).chain(back.take(PLACES)).collect();
        let who = match t.name.as_str() {
            "" => t.id.to_string(),
            name => format!("{} \"{name}\"", t.id),
        };
        same.entry(path.join(" < ")).or_default().push(who);
    }
    let mut all: Vec<_> = same.into_iter().collect();
    // As que estão sozinhas dizem mais que as dezenas à espera de trabalho.
    all.sort_by_key(|(_, who)| who.len());
    let said = all.into_iter().map(|(path, who)| {
        let count = who.len();
        let who = who.into_iter().take(4).collect::<Vec<_>>().join(", ");
        let more = if count > 4 {
            format!(" e mais {}", count - 4)
        } else {
            String::new()
        };
        format!("vigia:   {who}{more}: {path}")
    });
    said.collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn it_speaks_once_and_only_after_the_first_frame() {
        let mut judge = Judge::new();
        let t0 = Instant::now();
        let at = |s: u64| t0 + Duration::from_secs(s);
        assert_eq!(judge.step(0, at(0)), None);
        assert_eq!(judge.step(0, at(60)), None, "ainda abrindo");
        assert_eq!(judge.step(5, at(61)), None);
        assert_eq!(judge.step(5, at(70)), None);
        assert_eq!(judge.step(5, at(71)), Some(Say::Stuck(LONG)));
        assert_eq!(judge.step(5, at(90)), None, "uma vez só");
        assert_eq!(judge.step(6, at(91)), Some(Say::Back));
        for n in 1..=10u64 {
            judge.step(6 + n, at(100 * n));
            let said = judge.step(6 + n, at(100 * n + 50)).is_some();
            assert_eq!(said, n < u64::from(TIMES), "{n}");
        }
    }

    #[test]
    fn threads_in_the_same_place_share_a_line() {
        let thread = |id, name: &str, place, stack: &[usize]| Stopped {
            id,
            name: name.into(),
            place,
            stack: stack.to_vec(),
        };
        let all = [
            thread(1, "", 0x20010, &[0x20020, 7, 0x30000]),
            thread(2, "", 0x20010, &[0x20020]),
            thread(3, "MainThread", 0x20050, &[0x20060, 0x20071]),
        ];
        let module = |at: usize| (at < 0x30000).then(|| ("re4.exe".to_string(), at - 0x20000));
        let said = lines(&all, &module, &|at| at != 0x20071);
        assert_eq!(
            said,
            [
                "vigia:   3 \"MainThread\": re4.exe+50 < re4.exe+60",
                "vigia:   1, 2: re4.exe+10 < re4.exe+20",
            ]
        );
    }

    #[test]
    fn a_stuck_thread_of_ours_is_seen_with_its_name() {
        let (free, wait) = std::sync::mpsc::channel::<()>();
        let stuck = std::thread::Builder::new().name("parada".into());
        let stuck = stuck.spawn(move || wait.recv()).unwrap();
        std::thread::sleep(Duration::from_millis(200));
        let all = win::stopped(STACK);
        let said = lines(&all, &win::module_of, &after_a_call);
        let line = said.iter().find(|l| l.contains("\"parada\"")).unwrap();
        assert!(line.matches(" < ").count() >= 3, "{line}");
        assert!(line.contains("mb_loader"), "{line}");
        free.send(()).unwrap();
        stuck.join().unwrap().unwrap();
    }
}
