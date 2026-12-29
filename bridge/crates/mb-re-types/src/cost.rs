//! Quanto tempo cada etapa do quadro leva, para saber o que pesa: o jogo, o desenho do primeiro olho ou o do segundo. Só entra quando se
//! pede ([`start`]); sem isso, nada muda no jogo.

use std::cell::Cell;
use std::sync::OnceLock;
use std::sync::atomic::{AtomicU64, Ordering::*};
use std::time::Instant;

use mb_loader::memory::{Memory, ProcessMemory};

use crate::engine::Engine;
use crate::stages::{self, FUNCTION, Run};

struct Stage {
    original: Run,
    name: String,
    /// Nanossegundos e vezes: na passada do jogo e na do segundo olho.
    spent: [AtomicU64; 2],
    times: [AtomicU64; 2],
}

/// Uma por função de [`RUN`].
static ALL: OnceLock<Vec<Stage>> = OnceLock::new();

thread_local! {
    static AGAIN: Cell<bool> = const { Cell::new(false) };
    /// Quanto gastaram as etapas que rodaram dentro da atual.
    static INSIDE: Cell<u64> = const { Cell::new(0) };
}

/// O que roda em `what` é o desenho do segundo olho.
pub(crate) fn again(what: impl FnOnce()) {
    let before = AGAIN.replace(true);
    what();
    AGAIN.set(before);
}

extern "system-unwind" fn timed<const N: usize>(a: usize, b: usize, c: usize, d: usize) -> usize {
    // Não falta: esta função só entra na lista do motor depois de gravada a etapa dela.
    let Some(stage) = ALL.get().and_then(|all| all.get(N)) else {
        return 0;
    };
    let pass = usize::from(AGAIN.get());
    // O que as etapas de dentro gastarem sai da conta desta.
    let outside = INSIDE.replace(0);
    let begun = Instant::now();
    let result = (stage.original)(a, b, c, d);
    let took = begun.elapsed().as_nanos() as u64;
    let own = took.saturating_sub(INSIDE.get());
    INSIDE.set(outside + took);
    stage.spent[pass].fetch_add(own, Relaxed);
    stage.times[pass].fetch_add(1, Relaxed);
    result
}

macro_rules! row {
    ($($r:literal)*) => {
        [$([
            timed::<{ $r * 8 }>, timed::<{ $r * 8 + 1 }>, timed::<{ $r * 8 + 2 }>, timed::<{ $r * 8 + 3 }>,
            timed::<{ $r * 8 + 4 }>, timed::<{ $r * 8 + 5 }>, timed::<{ $r * 8 + 6 }>, timed::<{ $r * 8 + 7 }>,
        ]),*]
    };
}

/// O motor chama todas com os mesmos parâmetros: cada etapa precisa de uma função só dela para se saber qual é.
static RUN: [[Run; 8]; 48] = row!(
    0 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16 17 18 19 20 21 22 23
    24 25 26 27 28 29 30 31 32 33 34 35 36 37 38 39 40 41 42 43 44 45 46 47
);

/// Passa a medir todas as etapas, até o jogo fechar. Devolve quantas.
///
/// # Safety
/// Esta biblioteca não pode ser descarregada depois.
pub unsafe fn start(engine: &Engine) -> Result<usize, String> {
    let mut all = Vec::new();
    let mut places = Vec::new();
    for (at, name) in stages::list(engine)
        .into_iter()
        .take(RUN.as_flattened().len())
    {
        let function = ProcessMemory.u64(at + FUNCTION).filter(|f| *f != 0);
        let Some(function) = function else { continue };
        // SAFETY: a lista é do motor, e é assim que ele chama cada etapa.
        let original = unsafe { std::mem::transmute::<usize, Run>(function as usize) };
        all.push(Stage {
            original,
            name,
            spent: Default::default(),
            times: Default::default(),
        });
        places.push(at);
    }
    let count = all.len();
    ALL.set(all).map_err(|_| "já está medindo")?;
    for (at, run) in places.into_iter().zip(RUN.as_flattened()) {
        stages::replace(at, *run);
    }
    Ok(count)
}

/// Uma linha por etapa, da mais cara para a mais barata, em milésimos por quadro: a do jogo e a do segundo olho. E começa a contar de novo.
pub fn report(frames: u64) -> String {
    let all = ALL.get().map_or(&[][..], Vec::as_slice);
    let rows = all.iter().map(|s| {
        let [first, second] = s.spent.each_ref().map(|t| t.swap(0, Relaxed));
        s.times.iter().for_each(|t| t.store(0, Relaxed));
        (s.name.as_str(), first, second)
    });
    table(rows.collect(), frames)
}

fn table(mut rows: Vec<(&str, u64, u64)>, frames: u64) -> String {
    let each = |ns: u64| ns as f64 / 1e6 / frames.max(1) as f64;
    rows.sort_by_key(|(_, a, b)| std::cmp::Reverse(a + b));
    let sum = |f: fn(&(&str, u64, u64)) -> u64| each(rows.iter().map(f).sum());
    let mut out = format!(
        "{frames} quadros; por quadro: {:.2} ms na passada do jogo, {:.2} ms no segundo olho\n",
        sum(|r| r.1),
        sum(|r| r.2)
    );
    for (name, a, b) in rows.iter().filter(|r| each(r.1 + r.2) >= 0.01) {
        out += &format!("{name} {:.3} {:.3}\n", each(*a), each(*b));
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_dearest_comes_first_and_the_eyes_are_apart() {
        let rows = vec![
            ("UpdateHID", 1_000, 0),
            ("UpdateMotion", 8_000_000, 0),
            ("BeginRendering", 6_000_000, 6_000_000),
        ];
        let said = table(rows, 2);
        let lines: Vec<&str> = said.lines().collect();
        assert_eq!(
            lines,
            [
                "2 quadros; por quadro: 7.00 ms na passada do jogo, 3.00 ms no segundo olho",
                "BeginRendering 3.000 3.000",
                "UpdateMotion 4.000 0.000",
            ]
        );
    }

    #[test]
    fn the_second_eye_ends_with_its_run() {
        again(|| assert!(AGAIN.get()));
        assert!(!AGAIN.get());
    }
}
