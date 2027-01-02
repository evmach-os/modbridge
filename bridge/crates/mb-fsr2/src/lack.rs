//! Por que o que o jogo entrega ao FSR 2 não chegou até nós. Só contas: custam quase nada, e ficam também na versão publicada.

use std::sync::atomic::{AtomicU64, Ordering::*};
use std::time::Duration;

use crate::passes::Pass;
use crate::{uploads, views};

/// Onde a leitura de um quadro parou.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Lack {
    Signature,
    Address,
    Memory,
    Constants,
    Color,
    Start,
    Format,
    Motion,
    Depth,
    Scene,
    Texture,
    Mistake,
}

const NAMES: [&str; 12] = [
    "a assinatura do programa",
    "o endereço das constantes",
    "a memória das constantes",
    "constantes que eu conheça",
    "a cor",
    "o começo do quadro",
    "o formato da imagem grande",
    "o movimento",
    "a profundidade",
    "a câmera",
    "a nossa textura",
    "um erro nosso",
];

static LACKS: [AtomicU64; NAMES.len()] = [const { AtomicU64::new(0) }; NAMES.len()];
/// Todos os de cálculo, os do FSR 2 e os que recebem a câmera.
static PROGRAMS: [AtomicU64; 3] = [const { AtomicU64::new(0) }; 3];
static PASSES: [AtomicU64; 6] = [const { AtomicU64::new(0) }; 6];
static DELIVERED: AtomicU64 = AtomicU64::new(0);

pub fn program(pass: bool, scene: bool) {
    for (count, yes) in PROGRAMS.iter().zip([true, pass, scene]) {
        count.fetch_add(yes.into(), Relaxed);
    }
}

pub fn ran(pass: Pass) {
    PASSES[pass as usize].fetch_add(1, Relaxed);
}

pub fn delivered() {
    DELIVERED.fetch_add(1, Relaxed);
}

/// Anota `what` se `found` não veio.
pub fn or<T>(found: Option<T>, what: Lack) -> Option<T> {
    if found.is_none() {
        LACKS[what as usize].fetch_add(1, Relaxed);
    }
    found
}

fn words(programs: [u64; 3], passes: [u64; 6], delivered: u64, lacks: &[u64]) -> String {
    let [all, ours, scene] = programs;
    let missing: Vec<_> = (NAMES.iter().zip(lacks))
        .filter(|(_, n)| **n > 0)
        .map(|(name, n)| format!("{name} ({n})"))
        .collect();
    let missing = if missing.is_empty() {
        "nada".into()
    } else {
        missing.join(", ")
    };
    format!(
        "{delivered} imagens entregues; programas de cálculo {all}, do FSR 2 {ours}, com a câmera {scene}; passos {passes:?}; faltou: {missing}"
    )
}

/// O que se viu até agora, numa linha.
pub fn told() -> String {
    let read = |a: &AtomicU64| a.load(Relaxed);
    let lacks = LACKS.each_ref().map(read);
    let seen = words(
        PROGRAMS.each_ref().map(read),
        PASSES.each_ref().map(read),
        read(&DELIVERED),
        &lacks,
    );
    format!(
        "{seen}; tabelas {}, memórias {}",
        views::heaps(),
        uploads::count()
    )
}

/// De quanto em quanto tempo olhar. Mais que uma tela carregando entre duas partes.
const EVERY: Duration = Duration::from_secs(20);
const MOST: u32 = 5;

/// Avisa quando alguém quer as imagens (`wanted`) e nenhuma chega, com o que o conector sabe (`more`). Poucas vezes, e
/// de novo só depois de elas voltarem.
pub fn tell(
    wanted: fn() -> bool,
    more: fn() -> String,
    say: impl Fn(&str) + Send + 'static,
) -> std::io::Result<()> {
    let work = move || {
        let (mut last, mut quiet, mut told) = (0, false, 0);
        loop {
            let was = wanted();
            std::thread::sleep(EVERY);
            let now = DELIVERED.load(Relaxed);
            let stopped = was && wanted() && now == last;
            let warns = stopped && !quiet && told < MOST;
            if warns {
                told += 1;
                say(&format!(
                    "o FSR 2 do jogo não entrega imagens: {}; {}",
                    self::told(),
                    more()
                ));
            }
            // No registro detalhado sai sempre, também quando tudo vai bem: é com isso que se compara.
            if !warns && mb_detail::on() {
                say(&format!("FSR 2 do jogo: {}; {}", self::told(), more()));
            }
            (last, quiet) = (now, stopped);
        }
    };
    let thread = std::thread::Builder::new().name("modbridge-fsr2".into());
    thread.spawn(work).map(drop)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_line_says_only_what_was_missing() {
        let mut lacks = [0; NAMES.len()];
        let whole = words([300, 9, 12], [1; 6], 7, &lacks);
        assert!(whole.ends_with("faltou: nada"), "{whole}");
        lacks[Lack::Memory as usize] = 4;
        lacks[Lack::Scene as usize] = 2;
        let text = words([300, 9, 12], [1; 6], 0, &lacks);
        assert!(
            text.ends_with("faltou: a memória das constantes (4), a câmera (2)"),
            "{text}"
        );
        assert_eq!(or(Some(1), Lack::Color), Some(1));
    }
}
