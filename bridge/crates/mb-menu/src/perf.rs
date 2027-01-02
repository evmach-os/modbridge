//! O painel de desempenho, por cima do jogo sem abrir o menu: F8 + S passa por desligado, poucas, média e muitas informações, e a escolha
//! fica no arquivo (`[panel] level`). Quem apresenta as imagens do jogo conta cada uma ([`frame`]); quem desenha pede a folha
//! ([`on_monitor`], [`in_headset`]). O que não se consegue medir não aparece, em vez de aparecer zerado.

use std::collections::VecDeque;
use std::sync::atomic::{AtomicU8, Ordering::*};
use std::sync::{Mutex, MutexGuard, PoisonError};
use std::time::{Duration, Instant};

use crate::Order;
use crate::pace::{Meter, Rate};
use crate::room::Room;
use crate::settings::Setting;

/// A seção do arquivo, e o nome da letra em `[keys]`.
pub(crate) const SECTION: &str = "panel";
pub(crate) const LETTER: u16 = b'S' as u16;

/// Por quanto tempo valem os quadros, para achar os mais lentos.
const KEPT: Duration = Duration::from_secs(10);
const MOST: usize = 4096;
/// Com menos que isto, 1% não é nem um quadro.
const ENOUGH: usize = 100;
/// Mais que isto entre dois quadros é o jogo parado, e não um quadro lento.
const STOPPED: Duration = Duration::from_secs(3);
const EVERY: Duration = Duration::from_secs(1);
/// Quantos quadros o gráfico mostra, e o tempo que enche a altura dele, em ms.
pub const BARS: usize = 90;
pub const TALLEST: f32 = 50.0;

#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Default)]
#[repr(u8)]
pub enum Level {
    #[default]
    Off,
    Few,
    Some,
    All,
}

impl Level {
    pub(crate) const NAMES: [(&str, &str); 4] = [
        ("off", "Desligado"),
        ("few", "Poucas informações"),
        ("some", "Média"),
        ("all", "Muitas informações"),
    ];

    fn now() -> Self {
        match LEVEL.load(Relaxed) {
            1 => Self::Few,
            2 => Self::Some,
            3 => Self::All,
            _ => Self::Off,
        }
    }
}

static LEVEL: AtomicU8 = AtomicU8::new(0);

/// A folha.
#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct Panel {
    /// Vazio em `rows` = só esta linha.
    pub head: String,
    pub rows: Vec<(String, String)>,
    /// O tempo dos últimos quadros, em ms, do mais velho ao mais novo.
    pub bars: Vec<u8>,
}

/// O que o Windows diz do computador. `None` = não disse.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub(crate) struct Machine {
    /// Em %.
    pub gpu: Option<u32>,
    pub cpu: Option<u32>,
    /// Em °C.
    pub heat: Option<u32>,
    /// Memória de vídeo que o jogo usa, em bytes.
    pub memory: Option<u64>,
}

struct Frame {
    at: Instant,
    took: Duration,
    /// Do começo dele até ir para a tela.
    answer: Duration,
}

#[derive(Default)]
struct Frames {
    last: Option<Instant>,
    all: VecDeque<Frame>,
}

impl Frames {
    fn add(&mut self, now: Instant, read: Option<Instant>) {
        let Some(last) = self.last.replace(now) else {
            return;
        };
        let took = now.saturating_duration_since(last);
        if took >= STOPPED {
            return self.all.clear();
        }
        let old = |f: &Frame| now.saturating_duration_since(f.at) > KEPT;
        while self.all.len() >= MOST || self.all.front().is_some_and(old) {
            self.all.pop_front();
        }
        self.all.push_back(Frame {
            at: now,
            took,
            answer: now.saturating_duration_since(read.unwrap_or(last)),
        });
    }

    /// Quantos por segundo, e a resposta média em ms, no último segundo.
    fn rate(&self, now: Instant) -> Option<Rate> {
        let new = self.all.iter().rev();
        let new: Vec<_> = new
            .take_while(|f| now.saturating_duration_since(f.at) < EVERY)
            .collect();
        let whole: Duration = new.iter().map(|f| f.took).sum();
        if whole.is_zero() {
            return None;
        }
        let answer: Duration = new.iter().map(|f| f.answer).sum();
        Some(Rate {
            game: (new.len() as f64 / whole.as_secs_f64()).round() as u32,
            made: 0,
            answer: Some((answer.as_secs_f64() * 1000.0 / new.len() as f64).round() as u32),
        })
    }

    /// A quantos quadros por segundo vão os 1% mais lentos.
    fn slowest(&self) -> Option<u32> {
        if self.all.len() < ENOUGH {
            return None;
        }
        let mut all: Vec<_> = self.all.iter().map(|f| f.took).collect();
        all.sort_unstable_by(|a, b| b.cmp(a));
        let some = &all[..all.len() / 100];
        let mean = some.iter().sum::<Duration>().as_secs_f64() / some.len() as f64;
        Some((1.0 / mean).round() as u32)
    }

    fn bars(&self) -> Vec<u8> {
        let from = self.all.len().saturating_sub(BARS);
        let ms = |f: &Frame| (f.took.as_secs_f32() * 1000.0).round().min(255.0) as u8;
        self.all.iter().skip(from).map(ms).collect()
    }
}

/// O que vem de fora da conta dos quadros.
#[derive(Default)]
struct Around<'a> {
    machine: Machine,
    screen: Option<[u32; 2]>,
    dlss: Option<([u32; 2], &'static str)>,
    /// O gerador que a pessoa escolheu, se escolheu.
    maker: Option<&'static str>,
    room: Option<&'a Room>,
}

struct State {
    frames: Frames,
    meter: Meter,
    dlss: Option<([u32; 2], &'static str)>,
    made: Option<(Instant, Level, Panel)>,
}

static STATE: Mutex<State> = Mutex::new(State {
    frames: Frames {
        last: None,
        all: VecDeque::new(),
    },
    meter: Meter::new(),
    dlss: None,
    made: None,
});

fn lock() -> MutexGuard<'static, State> {
    STATE.lock().unwrap_or_else(PoisonError::into_inner)
}

/// O painel está ligado. Custa a leitura de um número.
pub fn on() -> bool {
    LEVEL.load(Relaxed) != 0
}

/// Ligado, e a pessoa vê o monitor.
pub fn on_screen() -> bool {
    on() && !crate::WORN.load(Acquire)
}

/// O jogo entrega mais uma imagem agora. `read`: a hora em que leu os comandos dela, se ele disser. Desligado, não faz nada.
pub fn frame(now: Instant, read: Option<Instant>) {
    if on() {
        lock().frames.add(now, read);
    }
}

/// O tamanho em que o jogo desenha e o modo, com o DLSS do ModBridge funcionando agora.
pub fn dlss(now: Option<([u32; 2], &'static str)>) {
    lock().dlss = now;
}

/// A placa em que o jogo desenha (o LUID dela).
pub fn adapter(luid: i64) {
    #[cfg(windows)]
    machine::ADAPTER.store(luid, Relaxed);
    #[cfg(not(windows))]
    let _ = luid;
}

/// Para o monitor, numa imagem deste tamanho.
pub fn on_monitor(screen: [u32; 2]) -> Option<Panel> {
    on_screen().then(|| look(Instant::now(), Some(screen)))
}

/// Para o headset, com a pessoa olhando por ele.
pub fn in_headset() -> Option<Panel> {
    (on() && crate::WORN.load(Acquire)).then(|| look(Instant::now(), None))
}

fn look(now: Instant, screen: Option<[u32; 2]>) -> Panel {
    let level = Level::now();
    if let Some((at, of, panel)) = &lock().made
        && *of == level
        && now.saturating_duration_since(*at) < EVERY
    {
        return panel.clone();
    }
    #[cfg(windows)]
    let machine = if level >= Level::Some {
        machine::now()
    } else {
        Machine::default()
    };
    #[cfg(not(windows))]
    let machine = Machine::default();
    // Antes da nossa trava: quem conta os quadros não pode esperar pela do menu.
    let (maker, room) =
        crate::with(|s| (maker(&s.menu.file, s.menu.vr), s.menu.room.clone())).unwrap_or_default();
    let mut state = lock();
    let shown = state.meter.look(now);
    let rate = (shown.and_then(|p| p.now))
        .filter(|r| r.game + r.made > 0)
        .or_else(|| state.frames.rate(now));
    let instead = shown.is_some_and(|p| p.instead);
    let around = Around {
        machine,
        screen,
        dlss: state.dlss,
        maker: maker.map(|m| if instead { "Reprojeção" } else { m }),
        room: room.as_ref(),
    };
    let panel = write(level, rate, &state.frames, &around);
    state.made = Some((now, level, panel.clone()));
    panel
}

fn maker(file: &toml::Table, vr: bool) -> Option<&'static str> {
    let (section, key) = if vr {
        ("frames", "ratio")
    } else {
        ("monitor", "frames")
    };
    match file.get(section)?.get(key)?.as_str()? {
        "game" | "off" => None,
        "nvidia" => Some("NVIDIA"),
        "xess" => Some("XeSS"),
        _ => Some("Reprojeção"),
    }
}

fn write(level: Level, rate: Option<Rate>, frames: &Frames, around: &Around) -> Panel {
    let Some(rate) = rate else {
        return Panel {
            head: "Medindo".into(),
            ..Panel::default()
        };
    };
    let fps = match rate.made {
        0 => format!("{} fps", rate.game),
        made => format!("{} / {} fps", rate.game, rate.game + made),
    };
    let answer = rate.answer.map(|ms| format!("{ms} ms"));
    if level <= Level::Few {
        let head = answer.map_or(fps.clone(), |a| format!("{fps}   {a}"));
        return Panel {
            head,
            ..Panel::default()
        };
    }
    let mut rows = Vec::new();
    let mut row = |label: &str, value: Option<String>| {
        rows.extend(value.map(|v| (label.to_string(), v)));
    };
    let m = around.machine;
    let percent = |v: u32| format!("{v}%");
    let each = (rate.game > 0).then(|| 1000.0 / f64::from(rate.game));
    row("Frame", each.map(|ms| comma(ms) + " ms"));
    row("1%", frames.slowest().map(|v| format!("{v} fps")));
    row("Latência", answer);
    row("CPU", m.cpu.map(percent));
    row("GPU", m.gpu.map(percent));
    let mut bars = Vec::new();
    if level == Level::All {
        row("Temp. GPU", m.heat.map(|c| format!("{c} °C")));
        row("VRAM", m.memory.map(|b| format!("{} MB", b >> 20)));
        let size = |[w, h]: [u32; 2]| format!("{w}x{h}");
        row("Imagem", around.screen.map(size));
        row(
            "DLSS",
            around
                .dlss
                .map(|(from, mode)| format!("{mode}, {}", size(from))),
        );
        row(
            "FG",
            around.maker.map(|m| match rate.made {
                0 => "Nenhum".into(),
                _ => m.to_string(),
            }),
        );
        let people = around.room.filter(|r| r.open).into_iter();
        for p in people.flat_map(|r| &r.people).filter(|p| !p.me) {
            let lost = p.loss.map(|l| format!(", perde {}%", comma(l * 100.0)));
            let ping = p
                .ping
                .map(|ms| format!("{ms} ms{}", lost.unwrap_or_default()));
            row(&p.name, ping);
        }
        bars = frames.bars();
    }
    Panel {
        head: fps,
        rows,
        bars,
    }
}

fn comma(v: f64) -> String {
    format!("{v:.1}").replace('.', ",")
}

/// A escolha no menu.
pub(crate) fn setting() -> Setting {
    Setting::one(
        SECTION,
        "level",
        "Painel de desempenho",
        "Quadros por segundo e latência sempre à vista. Também com F8 + S",
        &Level::NAMES,
    )
}

/// O arquivo mudou.
pub(crate) fn reread(file: &toml::Table, all: &[Setting]) {
    let here = all.iter().find(|s| s.section == SECTION);
    let level = here.map_or(0, |s| s.now(file)) as u8;
    LEVEL.store(level, Relaxed);
}

/// F8 + S: o próximo.
pub(crate) fn next() {
    let order = crate::with(|s| {
        let here = (s.menu.catalog.monitor.iter()).find(|s| s.section == SECTION)?;
        let next = (here.now(&s.menu.file) + 1) % here.choices.len();
        Some(Order::Set(
            SECTION.into(),
            here.choices[next].writes.clone(),
        ))
    });
    if let Some(order) = order.flatten() {
        crate::carry(order);
    }
}

#[cfg(windows)]
mod machine {
    //! O computador, uma vez por segundo, numa thread que só existe com o painel ligado.

    use std::sync::atomic::{AtomicBool, AtomicI64};

    use windows::Wdk::Graphics::Direct3D::*;
    use windows::Win32::Foundation::{ERROR_SUCCESS, LUID};
    use windows::Win32::Graphics::Dxgi::*;
    use windows::Win32::System::Performance::*;
    use windows::core::{PCWSTR, w};

    use super::*;

    pub static ADAPTER: AtomicI64 = AtomicI64::new(0);
    static RUNS: AtomicBool = AtomicBool::new(false);
    static NOW: Mutex<Option<Machine>> = Mutex::new(None);

    fn told() -> MutexGuard<'static, Option<Machine>> {
        NOW.lock().unwrap_or_else(PoisonError::into_inner)
    }

    pub fn now() -> Machine {
        if !RUNS.swap(true, AcqRel) {
            let name = "modbridge-painel".to_string();
            let made = std::thread::Builder::new().name(name).spawn(|| {
                let mut watch = Watch::open();
                while Level::now() >= Level::Some {
                    let new = watch.look(ADAPTER.load(Relaxed));
                    *told() = Some(new);
                    std::thread::sleep(EVERY);
                }
                *told() = None;
                RUNS.store(false, Release);
            });
            if made.is_err() {
                RUNS.store(false, Release);
            }
        }
        told().unwrap_or_default()
    }

    pub struct Watch {
        query: PDH_HQUERY,
        cpu: Option<PDH_HCOUNTER>,
        gpu: Option<PDH_HCOUNTER>,
        card: Option<(i64, IDXGIAdapter3)>,
    }

    impl Watch {
        pub fn open() -> Self {
            let mut query = PDH_HQUERY::default();
            // SAFETY: `query` recebe o resultado, e é fechada no `Drop`.
            let open = unsafe { PdhOpenQueryW(PCWSTR::null(), 0, &mut query) } == ERROR_SUCCESS.0;
            let add = |path: PCWSTR| {
                let mut counter = PDH_HCOUNTER::default();
                // SAFETY: consulta aberta e texto fixo.
                let made = open
                    && unsafe { PdhAddEnglishCounterW(query, path, 0, &mut counter) }
                        == ERROR_SUCCESS.0;
                made.then_some(counter)
            };
            Self {
                cpu: add(w!(r"\Processor(_Total)\% Processor Time")),
                gpu: add(w!(r"\GPU Engine(*)\Utilization Percentage")),
                query,
                card: None,
            }
        }

        pub fn look(&mut self, luid: i64) -> Machine {
            // SAFETY: a consulta é nossa. A primeira leitura não tem com o que comparar, e os números dela não valem.
            unsafe { PdhCollectQueryData(self.query) };
            Machine {
                cpu: self.cpu.and_then(one),
                gpu: (self.gpu).and_then(|c| busiest(&several(c), luid)),
                heat: heat(luid),
                memory: self.memory(luid),
            }
        }

        fn memory(&mut self, luid: i64) -> Option<u64> {
            if luid != 0 && self.card.as_ref().is_none_or(|(of, _)| *of != luid) {
                // SAFETY: só leituras do Windows.
                let card = unsafe {
                    CreateDXGIFactory1::<IDXGIFactory4>()
                        .and_then(|f| f.EnumAdapterByLuid::<IDXGIAdapter3>(parts(luid)))
                };
                self.card = card.ok().map(|c| (luid, c));
            }
            let (_, card) = self.card.as_ref().filter(|(of, _)| *of == luid)?;
            let mut info = DXGI_QUERY_VIDEO_MEMORY_INFO::default();
            // SAFETY: `info` vive durante a chamada.
            unsafe { card.QueryVideoMemoryInfo(0, DXGI_MEMORY_SEGMENT_GROUP_LOCAL, &mut info) }
                .ok()?;
            (info.Budget > 0).then_some(info.CurrentUsage)
        }
    }

    impl Drop for Watch {
        fn drop(&mut self) {
            // SAFETY: aberta em `open`; fechar uma que não abriu só devolve um erro.
            unsafe { PdhCloseQuery(self.query) };
        }
    }

    fn parts(luid: i64) -> LUID {
        LUID {
            LowPart: luid as u32,
            HighPart: (luid >> 32) as i32,
        }
    }

    fn one(counter: PDH_HCOUNTER) -> Option<u32> {
        let mut value = PDH_FMT_COUNTERVALUE::default();
        // SAFETY: contador da nossa consulta; com `PDH_FMT_DOUBLE`, o número é o `doubleValue`.
        unsafe {
            let done = PdhGetFormattedCounterValue(counter, PDH_FMT_DOUBLE, None, &mut value);
            (done == ERROR_SUCCESS.0 && value.CStatus == 0)
                .then(|| value.Anonymous.doubleValue.round().clamp(0.0, 100.0) as u32)
        }
    }

    /// O nome e o valor de cada parte de cada placa, por programa.
    fn several(counter: PDH_HCOUNTER) -> Vec<(String, f64)> {
        let (mut bytes, mut count) = (0, 0);
        // SAFETY: a primeira chamada só diz o tamanho; a segunda escreve nele, com os textos no fim do mesmo espaço.
        unsafe {
            PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, &mut bytes, &mut count, None);
            let each = size_of::<PDH_FMT_COUNTERVALUE_ITEM_W>();
            let mut room = vec![
                PDH_FMT_COUNTERVALUE_ITEM_W::default();
                (bytes as usize).div_ceil(each).max(1)
            ];
            let to = Some(room.as_mut_ptr());
            let done =
                PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, &mut bytes, &mut count, to);
            if done != ERROR_SUCCESS.0 {
                return Vec::new();
            }
            (room.iter().take(count as usize))
                .filter(|i| i.FmtValue.CStatus == 0)
                .map(|i| {
                    let name = i.szName.to_string().unwrap_or_default();
                    (name, i.FmtValue.Anonymous.doubleValue)
                })
                .collect()
        }
    }

    /// O uso da parte mais ocupada da placa `luid`, com todos os programas: a conta do Gerenciador de Tarefas.
    pub fn busiest(all: &[(String, f64)], luid: i64) -> Option<u32> {
        let LUID { LowPart, HighPart } = parts(luid);
        let card = format!("luid_0x{HighPart:08x}_0x{LowPart:08x}_");
        let mut engines = std::collections::HashMap::<&str, f64>::new();
        let all: Vec<_> = (all.iter())
            .map(|(name, v)| (name.to_ascii_lowercase(), v))
            .collect();
        for (name, value) in &all {
            if let Some((_, engine)) = name.split_once(&card) {
                *engines.entry(engine).or_default() += **value;
            }
        }
        let most = engines.into_values().reduce(f64::max)?;
        Some(most.round().clamp(0.0, 100.0) as u32)
    }

    fn heat(luid: i64) -> Option<u32> {
        let mut open = D3DKMT_OPENADAPTERFROMLUID {
            AdapterLuid: parts(luid),
            ..Default::default()
        };
        let mut data = D3DKMT_ADAPTER_PERFDATA::default();
        // SAFETY: as estruturas vivem durante as chamadas, com o tamanho dito; o que se abre é fechado aqui.
        let known = unsafe {
            if luid == 0 || D3DKMTOpenAdapterFromLuid(&mut open).is_err() {
                return None;
            }
            let mut ask = D3DKMT_QUERYADAPTERINFO {
                hAdapter: open.hAdapter,
                Type: KMTQAITYPE_ADAPTERPERFDATA,
                pPrivateDriverData: (&raw mut data).cast(),
                PrivateDriverDataSize: size_of_val(&data) as u32,
            };
            let known = D3DKMTQueryAdapterInfo(&mut ask).is_ok();
            let close = D3DKMT_CLOSEADAPTER {
                hAdapter: open.hAdapter,
            };
            let _ = D3DKMTCloseAdapter(&close);
            known
        };
        // Em décimos de grau; zero = o driver não diz.
        (known && data.Temperature > 0).then(|| (data.Temperature + 5) / 10)
    }

    #[cfg(test)]
    mod tests {
        use super::*;

        use windows::core::Interface;

        #[test]
        fn the_use_is_of_the_busiest_part_of_the_right_card() {
            let of = |pid, luid: &str, engine| {
                format!("pid_{pid}_luid_0x00000000_0x{luid}_phys_0_eng_{engine}_engtype_3D")
            };
            let all = [
                (of(1, "0000D3B1", 0), 60.4),
                (of(2, "0000D3B1", 0), 20.0),
                (of(1, "0000D3B1", 5), 30.0),
                (of(1, "0000FFFF", 0), 99.0),
            ];
            assert_eq!(busiest(&all, 0xD3B1), Some(80));
            assert_eq!(busiest(&all, 0x1), None);
        }

        /// Num computador sem placa, o que não há fica sem número, e nada quebra.
        #[test]
        fn this_computer_says_what_it_can() {
            // SAFETY: só leituras do Windows.
            let luid = unsafe {
                CreateDXGIFactory1::<IDXGIFactory4>()
                    .and_then(|f| f.EnumAdapters1(0))
                    .and_then(|a| a.cast::<IDXGIAdapter3>()?.GetDesc1())
            };
            let luid = luid.map_or(0, |d| {
                i64::from(d.AdapterLuid.HighPart) << 32 | i64::from(d.AdapterLuid.LowPart)
            });
            let mut watch = Watch::open();
            watch.look(luid);
            std::thread::sleep(EVERY);
            let now = watch.look(luid);
            println!("{now:?}");
            assert!(now.cpu.is_some_and(|v| v <= 100));
            assert!(now.heat.is_none_or(|c| (10..=120).contains(&c)), "{now:?}");
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::room::Person;

    fn frames(each: &[u64]) -> (Frames, Instant) {
        let (mut f, mut at) = (Frames::default(), Instant::now());
        f.add(at, None);
        for ms in each {
            at += Duration::from_millis(*ms);
            f.add(at, None);
        }
        (f, at)
    }

    #[test]
    fn the_slowest_frames_show_what_the_mean_hides() {
        let mut each = vec![10; 198];
        each.extend([100, 100]);
        let (f, _) = frames(&each);
        assert_eq!(f.slowest(), Some(10));
        assert_eq!(f.bars().len(), BARS);
        assert_eq!(f.bars().last(), Some(&100));
        let (f, _) = frames(&[10; 50]);
        assert_eq!(f.slowest(), None, "poucos quadros não dizem 1%");
        let (f, now) = frames(&[20; 100]);
        let rate = f.rate(now).unwrap();
        assert_eq!((rate.game, rate.answer), (50, Some(20)));
        // O jogo ficou parado: recomeça.
        let (f, _) = frames(&[10, 10, 5000]);
        assert!(f.all.is_empty());
        let (f, _) = frames(&[10; 2000]);
        assert!(f.all.len() <= 1001, "{}", f.all.len());
    }

    #[test]
    fn each_level_says_more_and_nothing_unknown() {
        let (f, _) = frames(&[16; 200]);
        let rate = Some(Rate {
            game: 60,
            made: 60,
            answer: Some(24),
        });
        let person = |name: &str, me| Person {
            name: name.into(),
            ping: Some(75),
            loss: Some(0.005),
            me,
        };
        let room = Room {
            open: true,
            people: vec![person("Eu", true), person("Ana", false)],
            ..Room::default()
        };
        let known = Around {
            machine: Machine {
                gpu: Some(97),
                cpu: Some(35),
                heat: Some(71),
                memory: Some(7 << 30),
            },
            screen: Some([2560, 1440]),
            dlss: Some(([1707, 960], "Qualidade")),
            maker: Some("NVIDIA"),
            room: Some(&room),
        };
        assert_eq!(write(Level::Few, None, &f, &known).head, "Medindo");
        let few = write(Level::Few, rate, &f, &known);
        assert_eq!(few.head, "60 / 120 fps   24 ms");
        assert!(few.rows.is_empty() && few.bars.is_empty());
        let some = write(Level::Some, rate, &f, &known);
        assert_eq!((some.rows.len(), some.bars.len()), (5, 0));
        let all = write(Level::All, rate, &f, &known);
        let has = |label: &str| {
            let row = all.rows.iter().find(|(l, _)| l == label);
            row.map(|(_, v)| v.as_str())
        };
        assert_eq!(has("VRAM"), Some("7168 MB"));
        assert_eq!(has("DLSS"), Some("Qualidade, 1707x960"));
        assert_eq!(has("FG"), Some("NVIDIA"));
        assert_eq!(has("Ana"), Some("75 ms, perde 0,5%"));
        assert_eq!(has("Eu"), None);
        let bare = write(Level::All, rate, &f, &Around::default());
        assert_eq!(bare.rows.len(), 3, "{:?}", bare.rows);
    }
}
