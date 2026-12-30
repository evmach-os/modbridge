//! O que uma medida junta e o que ela conclui.

use std::collections::BTreeMap;

use mb_measure::{Batch, Tail, slow, tail};
use serde::Serialize;

use super::machine::Machine;
use super::usage::{Part, Sample, Use};

/// O modo ModBridge gasta no máximo isto, também num processador de 8 núcleos lógicos, contando programa, bridge e tela.
pub const MOST_PERCENT: f64 = 2.0;
pub const SMALL_CPU: f64 = 8.0;
pub const MOST_MEMORY_MB: f64 = 256.0;
/// A resposta ideal e o teto, em ms.
pub const IDEAL_MS: f32 = 5.0;
pub const CEILING_MS: f32 = 8.0;
/// Com a placa ocupada assim, é ela que segura o jogo.
const FULL_GPU: f64 = 90.0;

#[derive(Debug, Clone, Copy, Default, Serialize)]
pub struct Range {
    pub mean: f64,
    pub worst: f64,
}

#[derive(Default)]
struct Many {
    sum: f64,
    worst: f64,
    count: usize,
}

impl Many {
    fn add(&mut self, n: f64) {
        self.sum += n;
        self.worst = self.worst.max(n);
        self.count += 1;
    }

    fn range(&self) -> Option<Range> {
        (self.count > 0).then(|| Range {
            mean: round(self.sum / self.count as f64),
            worst: round(self.worst),
        })
    }
}

fn round(n: f64) -> f64 {
    (n * 1000.0).round() / 1000.0
}

/// O gasto de uma parte. `None` = não medido, e nunca zero.
#[derive(Debug, Clone, Default, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Spending {
    /// % do processador inteiro, e quantos núcleos.
    pub cpu_percent: Option<Range>,
    pub cores: Option<Range>,
    /// Memória que só esta parte usa.
    pub memory_mb: Option<Range>,
    pub gpu_percent: Option<Range>,
    pub video_memory_mb: Option<Range>,
    pub processes: usize,
}

#[derive(Default)]
struct Spent {
    cores: Many,
    memory: Many,
    gpu: Many,
    video: Many,
    processes: usize,
}

const MB: f64 = 1024.0 * 1024.0;

impl Spent {
    fn add(&mut self, one: &Use) {
        self.cores.add(one.cores);
        self.memory.add(one.private as f64 / MB);
        one.gpu.into_iter().for_each(|n| self.gpu.add(n));
        (one.video.into_iter()).for_each(|n| self.video.add(n as f64 / MB));
        self.processes = self.processes.max(one.processes);
    }

    fn told(&self, cores: usize) -> Spending {
        let percent = |r: Range| {
            let of = |n: f64| round(n * 100.0 / cores.max(1) as f64);
            Range {
                mean: of(r.mean),
                worst: of(r.worst),
            }
        };
        Spending {
            cpu_percent: self.cores.range().map(percent),
            cores: self.cores.range(),
            memory_mb: self.memory.range(),
            gpu_percent: self.gpu.range(),
            video_memory_mb: self.video.range(),
            processes: self.processes,
        }
    }
}

/// O tempo de resposta de uma etapa, em ms.
#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Answers {
    pub count: usize,
    pub p50: f32,
    pub p95: f32,
    pub p99: f32,
    pub p999: f32,
    pub worst: f32,
    pub over_ideal: usize,
    pub over_ceiling: usize,
    pub failed: usize,
}

#[derive(Default)]
struct Asked {
    ms: Vec<f32>,
    failed: usize,
}

impl Asked {
    fn told(&mut self) -> Option<Answers> {
        self.ms.sort_by(f32::total_cmp);
        let all = &self.ms;
        let count = all.len();
        let at = |part: usize| all[(count * part).div_ceil(1000).max(1) - 1];
        (count > 0).then(|| Answers {
            count,
            p50: at(500),
            p95: at(950),
            p99: at(990),
            p999: at(999),
            worst: at(1000),
            over_ideal: count - all.partition_point(|n| *n <= IDEAL_MS),
            over_ceiling: count - all.partition_point(|n| *n <= CEILING_MS),
            failed: self.failed,
        })
    }
}

/// Os quadros de um jogo, em ms.
#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Frames {
    pub count: usize,
    pub mean: f32,
    pub p99: f32,
    pub p999: f32,
    pub low1: f32,
    pub low01: f32,
    pub worst: f32,
    /// De 16 ms ou mais, e de 20 ms ou mais.
    pub over16: usize,
    pub over20: usize,
    pub under20_percent: f64,
    /// As duas metas: 0,1% low abaixo de 16 ms, e 99,9% abaixo de 20 ms.
    pub quick: bool,
    pub steady: bool,
    /// Há quadros suficientes para acreditar nelas?
    pub enough: bool,
}

impl From<Tail> for Frames {
    fn from(t: Tail) -> Self {
        Self {
            count: t.count,
            mean: t.mean,
            p99: t.p99,
            p999: t.p999,
            low1: t.low1,
            low01: t.low01,
            worst: t.worst,
            over16: t.slow,
            over20: t.over,
            under20_percent: t.under_percent(),
            quick: t.is_quick(),
            steady: t.is_met(),
            enough: t.count >= tail::ENOUGH_FOR_LOW,
        }
    }
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Game {
    pub game: String,
    pub version: String,
    pub connector: String,
    /// `None` = o conector dele não informa, ou só houve menu e carregamento.
    pub frames: Option<Frames>,
    /// Quadros de menu, carregamento, cena ou em segundo plano, que não entram na conta.
    pub aside: usize,
    pub missed: u64,
    /// A parte do conector em cada quadro, em ms, e o trecho que mais gastou no pior.
    pub connector_ms: Option<Range>,
    pub worst_hook: String,
    /// Tudo o que esteve ligado durante a medida. Mais de um: não serve para comparar.
    pub scenes: Vec<String>,
}

#[derive(Default)]
struct Playing {
    version: String,
    connector: String,
    game: String,
    waits: Vec<f32>,
    aside: usize,
    missed: u64,
    ours: Many,
    hook: String,
    scenes: Vec<String>,
}

/// O resultado.
#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Report {
    pub kind: &'static str,
    /// Unix, em ms.
    pub at: i64,
    pub seconds: f64,
    pub version: &'static str,
    pub machine: Machine,
    /// `modBridge`, `ai`, `others`, `game` e `meter`.
    pub parts: BTreeMap<&'static str, Spending>,
    /// Do ModBridge, por nome de processo.
    pub processes: BTreeMap<String, Spending>,
    /// Por etapa: `bridge` (do programa ao bridge e de volta) e `game` (do bridge ao jogo e de volta).
    pub answers: BTreeMap<&'static str, Answers>,
    pub games: Vec<Game>,
    /// O que segura o jogo. Vazio = não dá para dizer.
    pub held_by: String,
    /// O ModBridge coube nos limites dele? `None` = ele não estava aberto.
    pub within_limits: Option<bool>,
    /// O gasto dele num processador de 8 núcleos lógicos, em %.
    pub small_cpu_percent: Option<f64>,
    pub sentences: Vec<String>,
}

fn name(part: Part) -> &'static str {
    match part {
        Part::ModBridge => "modBridge",
        Part::Ai => "ai",
        Part::Others => "others",
        Part::Game => "game",
        Part::Meter => "meter",
    }
}

/// O que se junta, do começo ao fim da medida.
#[derive(Default)]
pub struct Record {
    parts: BTreeMap<Part, Spent>,
    names: BTreeMap<String, Spent>,
    asked: [Asked; 2],
    games: BTreeMap<String, Playing>,
}

/// As etapas de [`Record::answer`].
pub const BRIDGE: usize = 0;
pub const GAME: usize = 1;

impl Record {
    pub fn sample(&mut self, sample: &Sample) {
        for (part, one) in &sample.parts {
            self.parts.entry(*part).or_default().add(one);
        }
        for (name, one) in &sample.names {
            self.names.entry(name.clone()).or_default().add(one);
        }
    }

    /// Uma resposta, em ms. `None` = não veio.
    pub fn answer(&mut self, stage: usize, ms: Option<f32>) {
        match ms {
            Some(ms) => self.asked[stage].ms.push(ms),
            None => self.asked[stage].failed += 1,
        }
    }

    /// O jogo desta sessão.
    pub fn meet(&mut self, session: &str, game: &str, version: &str) {
        let one = self.games.entry(session.into()).or_default();
        (one.game, one.version) = (game.into(), version.into());
    }

    pub fn frames(&mut self, session: &str, batch: &Batch) {
        let one = self.games.entry(session.into()).or_default();
        one.connector.clone_from(&batch.connector);
        one.missed += batch.missed;
        let before = one.waits.len();
        for frame in slow::in_play(batch) {
            one.waits.push(frame.seconds());
            if let Some(us) = frame.ours_us {
                let ms = f64::from(us) / 1e3;
                if ms > one.ours.worst {
                    one.hook = batch.hook(frame).into();
                }
                one.ours.add(ms);
            }
        }
        let played = one.waits.len() - before;
        one.aside += batch.frames.len() - played;
        let scene = scene(batch);
        if played > 0 && !one.scenes.contains(&scene) {
            one.scenes.push(scene);
        }
    }

    pub fn report(mut self, at: i64, seconds: f64, machine: Machine) -> Report {
        let cores = machine.cores;
        let told = |s: &Spent| s.told(cores);
        let parts: BTreeMap<_, _> = (self.parts.iter().map(|(p, s)| (name(*p), told(s)))).collect();
        let processes = self.names.iter().map(|(n, s)| (n.clone(), told(s)));
        let processes: BTreeMap<_, _> = processes.collect();
        let mut answers = BTreeMap::new();
        for (stage, name) in [(BRIDGE, "bridge"), (GAME, "game")] {
            if let Some(told) = self.asked[stage].told() {
                answers.insert(name, told);
            }
        }
        let games: Vec<_> = (self.games.into_values())
            .map(|mut one| Game {
                frames: Tail::of(&mut one.waits).map(Frames::from),
                game: one.game,
                version: one.version,
                connector: one.connector,
                aside: one.aside,
                missed: one.missed,
                connector_ms: one.ours.range(),
                worst_hook: one.hook,
                scenes: one.scenes,
            })
            .collect();
        let ours = parts.get("modBridge");
        let small = ours.and_then(|o| Some(round(o.cores?.mean * 100.0 / SMALL_CPU)));
        let memory = ours.and_then(|o| Some(o.memory_mb?.worst));
        let percent = ours.and_then(|o| Some(o.cpu_percent?.mean));
        let within_limits = (small.zip(memory).zip(percent)).map(|((small, mb), here)| {
            small <= MOST_PERCENT && here <= MOST_PERCENT && mb < MOST_MEMORY_MB
        });
        let gpu = parts.get("game").and_then(|g| g.gpu_percent);
        let held_by = match gpu {
            Some(gpu) if games.iter().any(|g| g.frames.is_some()) => match gpu.mean >= FULL_GPU {
                true => "a placa de vídeo",
                false => "o processador ou um limite de quadros",
            },
            _ => "",
        };
        let mut report = Report {
            kind: "result",
            at,
            seconds: round(seconds),
            version: mb_proto::BRIDGE_VERSION,
            machine,
            parts,
            processes,
            answers,
            games,
            held_by: held_by.into(),
            within_limits,
            small_cpu_percent: small,
            sentences: Vec::new(),
        };
        report.sentences = sentences(&report);
        report
    }
}

/// O que estava ligado, numa linha.
pub fn scene(batch: &Batch) -> String {
    let s = &batch.scene;
    let mut all = Vec::new();
    if s.width > 0 {
        all.push(format!("{} x {}", s.width, s.height));
    }
    let named = [
        ("VR", &s.vr),
        ("upscaler", &s.upscaler),
        ("quadros gerados", &s.generated),
        ("qualidade", &s.quality),
    ];
    let known = named.into_iter().filter(|(_, value)| !value.is_empty());
    all.extend(known.map(|(name, value)| format!("{name}: {value}")));
    all.join(", ")
}

/// Com vírgula, como se escreve em português.
fn number(n: f64, places: usize) -> String {
    format!("{n:.places$}").replace('.', ",")
}

fn sentences(r: &Report) -> Vec<String> {
    let mut all = Vec::new();
    match r.parts.get("modBridge") {
        Some(o) => {
            let [cpu, cores, memory] =
                [o.cpu_percent, o.cores, o.memory_mb].map(Option::unwrap_or_default);
            all.push(format!(
                "O ModBridge usou {}% do processador ({} de um núcleo) e {} MB, no pior momento {} MB.",
                number(cpu.mean, 2),
                number(cores.mean, 3),
                number(memory.mean, 0),
                number(memory.worst, 0),
            ));
            let small = r.small_cpu_percent.unwrap_or_default();
            all.push(match r.within_limits {
                Some(true) => format!("Coube nos limites: num processador de 8 núcleos seriam {}% (até 2%), com menos de 256 MB.", number(small, 2)),
                _ => {
                    let slow = small > MOST_PERCENT || cpu.mean > MOST_PERCENT;
                    let big = memory.worst >= MOST_MEMORY_MB;
                    let what = match (slow, big) {
                        (true, true) => "do limite de processador e do de memória",
                        (true, false) => "do limite de processador",
                        _ => "do limite de memória",
                    };
                    format!("Passou {what}. Num processador de 8 núcleos seriam {}% (até 2%), e a memória precisa ficar abaixo de 256 MB.", number(small, 2))
                }
            });
        }
        None => all.push("O ModBridge não estava aberto.".into()),
    }
    for (stage, what) in [
        ("bridge", "Resposta do bridge"),
        ("game", "Resposta do jogo"),
    ] {
        all.push(match r.answers.get(stage) {
            Some(a) => format!(
                "{what}: normalmente {} ms, e 99,9% em até {} ms. Passou de 8 ms {} vezes em {}.",
                number(a.p50.into(), 2),
                number(a.p999.into(), 2),
                a.over_ceiling,
                a.count
            ),
            None => format!("{what}: não medida."),
        });
    }
    for g in &r.games {
        let Some(f) = &g.frames else {
            all.push(format!("{}: sem o tempo dos quadros. O conector não o informa, ou só houve menu, carregamento e cena.", g.game));
            continue;
        };
        let met = |yes: bool| {
            if yes {
                "meta cumprida"
            } else {
                "abaixo da meta"
            }
        };
        let few = if f.enough {
            ""
        } else {
            " Poucos quadros para ter certeza: jogue uns 5 minutos."
        };
        all.push(format!(
            "{}: {} quadros. 0,1% low em {} ms, com meta de menos de 16 ({}). {}% abaixo de 20 ms, com meta de 99,9% ({}). O pior levou {} ms.{few}",
            g.game,
            f.count,
            number(f.low01.into(), 1),
            met(f.quick),
            number(f.under20_percent, 2),
            met(f.steady),
            number(f.worst.into(), 1),
        ));
        if let Some(ours) = g.connector_ms {
            all.push(format!(
                "A parte do ModBridge em cada quadro: {} ms, no pior {} ms ({}).",
                number(ours.mean, 3),
                number(ours.worst, 2),
                g.worst_hook
            ));
        }
        if g.scenes.len() > 1 {
            all.push("As opções ou o tamanho da imagem mudaram durante a medida: não a compare com outra.".into());
        }
    }
    if !r.held_by.is_empty() {
        all.push(format!("O que segura o jogo: {}.", r.held_by));
    }
    all
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_measure::{Frame, Scene};

    fn machine(cores: usize) -> Machine {
        Machine {
            cores,
            ..Machine::default()
        }
    }

    fn sample(cores: f64, mb: u64) -> Sample {
        let one = Use {
            cores,
            private: mb << 20,
            processes: 1,
            ..Use::default()
        };
        Sample {
            parts: [(Part::ModBridge, one)].into(),
            names: [("modbridge-bridge.exe".to_string(), one)].into(),
        }
    }

    #[test]
    fn the_limits_are_those_of_a_small_processor() {
        // Meio núcleo em 24 é 2%, mas num de 8 seriam mais de 6%.
        for (cores, mb, within) in [(0.1, 100, true), (0.48, 100, false), (0.1, 256, false)] {
            let mut r = Record::default();
            r.sample(&sample(cores, 50));
            r.sample(&sample(cores, mb));
            let told = r.report(0, 2.0, machine(24));
            assert_eq!(told.within_limits, Some(within), "{cores} {mb}");
            let passed =
                |what| told.sentences[1].starts_with(&format!("Passou do limite de {what}."));
            assert_eq!(
                (passed("processador"), passed("memória")),
                (cores > 0.4, mb > 200)
            );
        }
        let none = Record::default().report(0, 1.0, machine(8));
        assert_eq!(none.within_limits, None);
        assert!(none.sentences[0].contains("não estava aberto"));
        assert!(none.sentences[1].contains("não medida"));
    }

    #[test]
    fn answers_say_how_many_passed_the_ceiling() {
        let mut r = Record::default();
        for _ in 0..998 {
            r.answer(BRIDGE, Some(0.5));
        }
        r.answer(BRIDGE, Some(6.0));
        r.answer(BRIDGE, Some(13.4));
        r.answer(GAME, None);
        let told = r.report(0, 1.0, machine(8));
        let a = &told.answers["bridge"];
        assert_eq!((a.count, a.over_ideal, a.over_ceiling), (1000, 2, 1));
        assert_eq!((a.p50, a.p99, a.p999, a.worst), (0.5, 0.5, 6.0, 13.4));
        assert!(
            !told.answers.contains_key("game"),
            "nenhuma resposta não é zero"
        );
    }

    #[test]
    fn a_game_is_measured_without_its_menus() {
        let frame = |ms: u32, aside| Frame {
            wait_us: ms * 1000,
            ours_us: Some(200),
            hook: Some(0),
            aside,
        };
        let batch = Batch {
            scene: Scene {
                width: 2064,
                height: 2208,
                vr: "um olho".into(),
                ..Scene::default()
            },
            hooks: vec!["câmera".into()],
            frames: [
                vec![frame(12, false); 9_995],
                vec![frame(18, false); 5],
                vec![frame(300, true); 7],
            ]
            .concat(),
            ..Batch::default()
        };
        let mut r = Record::default();
        r.meet("s", "teste", "1.0");
        r.frames("s", &batch);
        let told = r.report(0, 60.0, machine(8));
        let game = &told.games[0];
        let frames = game.frames.as_ref().unwrap();
        assert_eq!(
            (frames.count, frames.over16, frames.over20, game.aside),
            (10_000, 5, 0, 7)
        );
        assert!(frames.quick && frames.steady && frames.enough);
        assert_eq!(frames.low01, 15.0);
        assert_eq!(game.scenes, ["2064 x 2208, VR: um olho"]);
        assert_eq!(game.connector_ms.unwrap().mean, 0.2);
        let said = told.sentences.join(" ");
        assert!(said.contains("0,1% low em 15,0 ms"), "{said}");
        let json = serde_json::to_string(&told).unwrap();
        assert!(json.contains("\"under20Percent\":100.0"), "{json}");
    }
}
