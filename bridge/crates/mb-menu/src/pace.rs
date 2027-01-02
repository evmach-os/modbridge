//! Quantas imagens por segundo chegam à tela de quem joga: as do jogo e as geradas. O medidor da Steam só vê as do jogo; aqui a pessoa
//! confere se os quadros gerados funcionam. Conta quem põe a imagem na tela ([`shown`]), depois de ela ter ido.

use std::sync::atomic::{AtomicBool, AtomicU8, AtomicU32, Ordering::*};
use std::time::{Duration, Instant};

static SHOWN: [AtomicU32; 2] = [const { AtomicU32::new(0) }; 2];
/// Quantas respostas foram medidas, e a soma delas em décimos de milissegundo.
static ANSWERS: [AtomicU32; 2] = [const { AtomicU32::new(0) }; 2];
/// O jogo diz quando leu os comandos de cada imagem.
static EXACT: AtomicBool = AtomicBool::new(false);
static COUNTS: AtomicBool = AtomicBool::new(false);
static INSTEAD: AtomicBool = AtomicBool::new(false);
/// O número de [`Lack`], ou zero.
static LACK: AtomicU8 = AtomicU8::new(0);

/// O que falta para haver quadros gerados.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Lack {
    Camera = 1,
    Depth,
    Motion,
    Before,
    Slow,
    Maker,
}

impl Lack {
    pub const ALL: [Self; 6] = [
        Self::Camera,
        Self::Depth,
        Self::Motion,
        Self::Before,
        Self::Slow,
        Self::Maker,
    ];

    pub fn words(self) -> &'static str {
        match self {
            Self::Camera => "Não achei a câmera do jogo nesta imagem",
            Self::Depth => "Não achei a profundidade da imagem do jogo",
            Self::Motion => "Não achei o movimento da imagem do jogo",
            Self::Before => "As imagens do jogo não chegam em sequência",
            Self::Slow => "O jogo está lento demais para gerar quadros",
            Self::Maker => "A geração recebeu tudo e não fez o quadro",
        }
    }
}

/// Há um tempo não sai nenhum quadro gerado, por isto. `None` = voltou a sair.
pub fn lacks(what: Option<Lack>) {
    LACK.store(what.map_or(0, |w| w as u8), Relaxed);
}

/// De quanto em quanto tempo o número muda.
const EVERY: Duration = Duration::from_secs(1);
/// Sem ninguém olhando por isto, a conta recomeça.
const STALE: Duration = Duration::from_secs(3);

/// Este processo põe as imagens na tela e as conta. Sem isto, o menu não diz nada.
pub fn counts() {
    COUNTS.store(true, Relaxed);
}

/// Uma imagem foi para a tela. `made`: gerada, e não do jogo.
pub fn shown(made: bool) {
    SHOWN[usize::from(made)].fetch_add(1, Relaxed);
}

/// O jogo diz a hora em que leu os comandos de cada imagem, e não só a hora em que a mostrou.
pub fn exact(yes: bool) {
    EXACT.store(yes, Relaxed);
}

/// Uma imagem do jogo chega à tela em `seen`. `at`: a hora dela; `before`: a da imagem anterior. Quando a hora é a de ter ficado pronta, o
/// quadro começou, no mais tardar, quando a anterior ficou. O que o motor adianta antes disso, o mouse e o monitor não entram na conta.
pub fn answered(at: Instant, before: Option<Instant>, seen: Instant) {
    let from = if EXACT.load(Relaxed) {
        Some(at)
    } else {
        before
    };
    let took = from.map(|f| seen.saturating_duration_since(f));
    if let Some(took) = took.filter(|t| *t < STALE) {
        ANSWERS[1].fetch_add((took.as_micros() / 100) as u32, Relaxed);
        ANSWERS[0].fetch_add(1, Relaxed);
    }
}

/// A geração da NVIDIA não funcionou aqui, e a Reprojeção ficou no lugar.
pub fn instead() {
    INSTEAD.store(true, Relaxed);
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) struct Rate {
    pub game: u32,
    pub made: u32,
    /// Do começo do quadro no jogo até a tela, em ms.
    pub answer: Option<u32>,
}

/// O que se sabe agora. `now`: `None` = ainda medindo.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) struct Pace {
    pub now: Option<Rate>,
    pub instead: bool,
    /// Por que não sai nenhum gerado.
    pub lack: Option<Lack>,
}

#[derive(Default)]
pub(crate) struct Meter {
    since: Option<(Instant, [u32; 4])>,
    rate: Option<Rate>,
}

impl Meter {
    pub const fn new() -> Self {
        Self {
            since: None,
            rate: None,
        }
    }

    /// `None` = ninguém conta neste processo.
    pub fn look(&mut self, now: Instant) -> Option<Pace> {
        COUNTS.load(Relaxed).then(|| Pace {
            now: self.step(
                now,
                [&SHOWN[0], &SHOWN[1], &ANSWERS[0], &ANSWERS[1]].map(|s| s.load(Relaxed)),
            ),
            instead: INSTEAD.load(Relaxed),
            lack: (Lack::ALL.into_iter()).find(|l| *l as u8 == LACK.load(Relaxed)),
        })
    }

    /// `total`: do jogo, geradas, respostas e a soma delas.
    fn step(&mut self, now: Instant, total: [u32; 4]) -> Option<Rate> {
        let gone = self.since.map(|(at, _)| now.saturating_duration_since(at));
        match (gone, self.since) {
            (Some(gone), Some((_, was))) if gone < STALE => {
                if gone >= EVERY {
                    let more = |i: usize| f64::from(total[i].wrapping_sub(was[i]));
                    let rate = |i: usize| (more(i) / gone.as_secs_f64()).round() as u32;
                    self.rate = Some(Rate {
                        game: rate(0),
                        made: rate(1),
                        answer: (more(2) > 0.0).then(|| (more(3) / more(2) / 10.0).round() as u32),
                    });
                    self.since = Some((now, total));
                }
            }
            _ => (self.since, self.rate) = (Some((now, total)), None),
        }
        self.rate
    }
}

impl Pace {
    /// O valor da linha e a explicação dela. `nvidia`: foi a que a pessoa escolheu.
    pub fn words(&self, nvidia: bool, vr: bool) -> (String, String) {
        let Some(Rate { game, made, answer }) = self.now else {
            return ("Medindo".into(), "Leva um segundo".into());
        };
        let fps = format!("{game} / {} fps", game + made);
        let value = match (made, answer) {
            (0, _) => format!("{fps}, nenhum gerado"),
            (_, Some(ms)) => format!("{fps}, {ms} ms"),
            (_, None) => fps,
        };
        let hint = match made {
            0 if vr => "O jogo já acompanha o headset, ou a geração está parada",
            0 if self.lack.is_some() => self.lack.map_or("", Lack::words),
            0 => "Os quadros gerados não estão funcionando agora",
            _ if nvidia && self.instead => {
                "A da NVIDIA não funcionou neste PC: a Reprojeção assumiu"
            }
            _ => "Do jogo / com os gerados, e o tempo de resposta",
        };
        (value, hint.into())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn rate(game: u32, made: u32, answer: Option<u32>) -> Option<Rate> {
        Some(Rate { game, made, answer })
    }

    #[test]
    fn each_second_has_its_own_number_and_a_closed_menu_starts_over() {
        let (mut m, zero) = (Meter::default(), Instant::now());
        let at = |ms| zero + Duration::from_millis(ms);
        let first = m.step(at(0), [500, 500, 500, 9000]);
        assert_eq!(first, None, "o que veio antes não conta");
        assert_eq!(m.step(at(900), [554, 554, 554, 0]), None);
        let one = rate(60, 60, Some(14));
        assert_eq!(m.step(at(1000), [560, 560, 560, 9000 + 60 * 141]), one);
        assert_eq!(m.step(at(1500), [590, 560, 590, 20_000]), one);
        // A geração parou: em um segundo a pessoa vê.
        let still = m.step(at(2000), [620, 560, 560, 9000 + 60 * 141]);
        assert_eq!(still, rate(60, 0, None));
        assert_eq!(m.step(at(9000), [900, 900, 900, 0]), None);
        // O contador deu a volta.
        let mut m = Meter::default();
        m.step(at(0), [u32::MAX, 0, 0, u32::MAX]);
        assert_eq!(m.step(at(2000), [119, 0, 10, 999]), rate(60, 0, Some(10)));
    }

    #[test]
    fn the_answer_counts_from_the_start_of_the_frame() {
        let zero = Instant::now();
        let at = |ms| zero + Duration::from_millis(ms);
        let sum = || ANSWERS.each_ref().map(|a| a.load(Relaxed));
        answered(at(16), None, at(20));
        assert_eq!(sum(), [0, 0], "sem saber o começo, não se inventa");
        answered(at(16), Some(at(0)), at(20));
        assert_eq!(sum(), [1, 200]);
        exact(true);
        answered(at(16), Some(at(0)), at(20));
        exact(false);
        assert_eq!(sum(), [2, 240]);
        answered(at(16), Some(at(0)), at(9000));
        assert_eq!(sum(), [2, 240], "o jogo estava parado");
    }

    #[test]
    fn the_words_say_if_it_works() {
        let say = |now, instead, nvidia, vr| {
            let lack = None;
            Pace { now, instead, lack }.words(nvidia, vr)
        };
        assert_eq!(say(None, false, true, false).0, "Medindo");
        let on = rate(60, 60, Some(14));
        assert_eq!(say(on, false, true, false).0, "60 / 120 fps, 14 ms");
        assert_eq!(
            say(rate(60, 59, None), false, true, false).0,
            "60 / 119 fps"
        );
        assert!(say(on, true, true, false).1.contains("Reprojeção"));
        assert!(!say(on, true, false, false).1.contains("NVIDIA"));
        let (value, hint) = say(rate(60, 0, Some(14)), false, true, false);
        assert_eq!(value, "60 / 60 fps, nenhum gerado");
        assert!(hint.contains("não estão funcionando"));
        let why = Pace {
            now: rate(60, 0, None),
            instead: false,
            lack: Some(Lack::Camera),
        };
        assert!(why.words(true, false).1.contains("câmera"));
        assert!(
            say(rate(90, 0, None), false, true, true)
                .1
                .contains("headset")
        );
    }
}
