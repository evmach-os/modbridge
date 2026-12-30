//! Do começo ao fim do jogo: lê as escolhas da pessoa e mostra as imagens conforme elas.

use std::path::{Path, PathBuf};
use std::process::ExitCode;
use std::sync::Arc;
use std::sync::atomic::Ordering::*;
use std::time::{Duration, Instant, SystemTime};

use mb_d3d9::link::{self, Link, want};
use mb_latency::service::{self as latency, Place};
use mb_loader::filelog::FileLog;
use mb_vr_d3d12::Log;
use mb_vr_d3d12::config::{self, MonitorConfig, MonitorFrames, VrConfig};
use mb_vr_d3d12::flat::{SHOWN, Show};
use windows::Win32::Foundation::{HANDLE, WAIT_TIMEOUT};
use windows::Win32::System::Threading::{OpenProcess, PROCESS_SYNCHRONIZE, WaitForSingleObject};
use windows::Win32::UI::HiDpi::{
    DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2, SetProcessDpiAwarenessContext,
};

use crate::feed::Game;

const LOOK_AGAIN: Duration = Duration::from_secs(1);
const CALM: Duration = Duration::from_millis(100);
#[cfg(debug_assertions)]
const TELL: Duration = Duration::from_secs(10);
#[cfg(debug_assertions)]
const SLOW: Duration = Duration::from_millis(150);

pub fn main() -> ExitCode {
    let mut args = std::env::args_os().skip(1);
    let game = args.next().and_then(|a| a.to_str()?.parse().ok());
    let (Some(game), Some(dir)) = (game, args.next().map(PathBuf::from)) else {
        return ExitCode::from(2);
    };
    let file = FileLog::open(&dir, "imagem");
    let log = Log::new(move |line| file.line(line));
    match follow(game, &dir, &log) {
        Ok(()) => ExitCode::SUCCESS,
        Err(e) => {
            log.line(format!("a imagem parou: {e}"));
            ExitCode::FAILURE
        }
    }
}

/// O arquivo e a última versão lida dele.
struct Choices {
    path: PathBuf,
    changed: Option<SystemTime>,
    looked: Option<Instant>,
}

impl Choices {
    /// As escolhas, se o arquivo mudou. Sem arquivo, tudo fica como o jogo faz.
    fn news(&mut self, log: &Log) -> Option<MonitorConfig> {
        let first = self.looked.is_none();
        if self.looked.is_some_and(|at| at.elapsed() < LOOK_AGAIN) {
            return None;
        }
        self.looked = Some(Instant::now());
        let changed = std::fs::metadata(&self.path)
            .and_then(|m| m.modified())
            .ok();
        if !first && changed == self.changed {
            return None;
        }
        self.changed = changed;
        let Ok(text) = std::fs::read_to_string(&self.path) else {
            return Some(MonitorConfig::default());
        };
        match VrConfig::parse(&text) {
            Ok((config, warnings)) => {
                warnings.iter().for_each(|w| log.line(w));
                Some(config.monitor)
            }
            Err(e) => {
                log.line(format!("vr.toml: {e}"));
                None
            }
        }
    }
}

/// O DLSS do mod: o jogo não tem o dele.
fn upscale(c: &MonitorConfig) -> Option<mb_dlss::Mode> {
    use mb_dlss::Mode;
    Some(match c.dlss.filter(|_| c.own_dlss)? {
        config::Dlss::Dlaa => Mode::Dlaa,
        config::Dlss::Quality => Mode::Quality,
        config::Dlss::Balanced => Mode::Balanced,
        config::Dlss::Performance => Mode::Performance,
        config::Dlss::Ultra => Mode::Ultra,
    })
}

/// O que pedir ao jogo.
fn needs(c: &MonitorConfig) -> u32 {
    if c.frames != MonitorFrames::Game || upscale(c).is_some() {
        want::SCENE
    } else {
        want::NOTHING
    }
}

/// O jogo, enquanto ele vive.
struct Alive(HANDLE);

impl Alive {
    fn open(process: u32) -> Result<Self, String> {
        // SAFETY: aceita qualquer número.
        let handle = unsafe { OpenProcess(PROCESS_SYNCHRONIZE, false, process) };
        handle.map(Self).map_err(|e| format!("o jogo: {e}"))
    }

    fn yes(&self) -> bool {
        // SAFETY: identificador vivo até o programa acabar.
        unsafe { WaitForSingleObject(self.0, 0) == WAIT_TIMEOUT }
    }
}

fn follow(game: u32, dir: &Path, log: &Log) -> Result<(), String> {
    // SAFETY: antes de qualquer janela.
    let _ = unsafe { SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2) };
    let alive = Alive::open(game)?;
    let link = Arc::new(Link::open(game).map_err(|e| e.to_string())?);
    let shared = link.shared();
    if shared.version.load(Acquire) != link::VERSION {
        return Err("o jogo e este programa são de versões diferentes".into());
    }
    // Os arquivos da NVIDIA: ao lado deste programa ou na pasta de dados do jogo.
    let beside = std::env::current_exe().ok();
    let beside = beside.and_then(|e| Some(e.parent()?.to_path_buf()));
    let folders: Vec<_> = beside.into_iter().chain([dir.to_path_buf()]).collect();
    mb_dlss::service::configure(folders.clone(), {
        let log = log.clone();
        move |text| log.line(text)
    });
    let feed = Game::new(link.clone(), folders);
    #[cfg(debug_assertions)]
    film(log);
    let mut choices = Choices {
        path: dir.join("vr.toml"),
        changed: None,
        looked: None,
    };
    let (mut now, mut show) = (MonitorConfig::default(), Show::default());
    let mut hidden_at = 0;
    #[cfg(debug_assertions)]
    let mut told = Instant::now();
    while alive.yes() {
        if let Some(new) = choices.news(log) {
            log.line(format!(
                "DLSS: {:?}; quadros gerados: {:?}",
                upscale(&new),
                new.frames
            ));
            feed.upscale(upscale(&new));
            feed.generates(new.frames == MonitorFrames::Nvidia);
            latency::choose(new.latency.ours().map(|m| (m, Place::Game)));
            mb_dlss::service::sharpen(new.sharpness.unwrap_or(mb_dlss::crisp::USUAL));
            if new.frames != now.frames || upscale(&new) != upscale(&now) {
                show.stop(&feed);
            }
            now = new;
        }
        if let Some(why) = feed.refused() {
            log.line(format!("sem o DLSS: {why}"));
        }
        #[cfg(debug_assertions)]
        if told.elapsed() > TELL {
            told = Instant::now();
            tell(&feed, shared, log);
        }
        let needs = needs(&now);
        #[cfg(debug_assertions)]
        let needs = match &feed.proof {
            // `MODBRIDGE_PROVA=cena` pede a cena mesmo sem nada ligado.
            Some(p) if p.scene => want::SCENE,
            Some(_) => needs.max(want::IMAGE),
            None => needs,
        };
        if shared.wants.swap(needs, Relaxed) != needs && needs == want::NOTHING {
            show.stop(&feed);
        }
        // Até a primeira imagem, há janela, placa e bibliotecas por abrir.
        if shared.ready.load(Relaxed) == 0 {
            shared.busy.store(1, Relaxed);
        }
        shared.ready.store(1, Release);
        #[cfg(debug_assertions)]
        let began = Instant::now();
        let before = SHOWN[0].load(Relaxed);
        // Com a sobreposição da Steam aberta no jogo, a nossa saída a cobriria.
        let store = shared.store.load(Relaxed) == 1;
        if store {
            show.step_aside(&feed);
        }
        let shows = needs != want::NOTHING && !store && show.turn(&feed, now.frames, log);
        // Só depois da primeira imagem na tela o jogo pode deixar de mostrar a dele.
        let covers = shows && SHOWN[0].load(Relaxed) > hidden_at;
        if !shows {
            hidden_at = SHOWN[0].load(Relaxed);
        }
        // A preparação acaba quando uma imagem sai.
        if SHOWN[0].load(Relaxed) > before {
            shared.busy.store(0, Relaxed);
            // O quadro saiu: o próximo daqui começa quando o driver deixar.
            latency::begin();
        }
        #[cfg(debug_assertions)]
        if shows && began.elapsed() > SLOW {
            log.line(format!("um passo levou {:?}", began.elapsed()));
        }
        shared.shown.store(covers.into(), Relaxed);
        if !shows {
            // `turn` já esperou se falhou.
            std::thread::sleep(CALM);
        }
    }
    show.stop(&feed);
    Ok(())
}

/// Para provas: com `MODBRIDGE_FITA`, guarda nessa pasta 12 imagens seguidas (ou `MODBRIDGE_FITA_QUANTAS`) do que vai para a tela, em cada um dos segundos de
/// `MODBRIDGE_FITA_EM`, desde que este programa abriu.
#[cfg(debug_assertions)]
fn film(log: &Log) {
    let Some(dir) = std::env::var_os("MODBRIDGE_FITA").map(std::path::PathBuf::from) else {
        return;
    };
    let begun = Instant::now();
    let at = std::env::var("MODBRIDGE_FITA_EM").unwrap_or("40".into());
    let at: Vec<u64> = at.split(',').filter_map(|s| s.parse().ok()).collect();
    let many = std::env::var("MODBRIDGE_FITA_QUANTAS").ok();
    let many = many.and_then(|n| n.parse().ok()).unwrap_or(12);
    let log = log.clone();
    std::thread::spawn(move || {
        for second in at {
            std::thread::sleep(Duration::from_secs(second).saturating_sub(begun.elapsed()));
            let to = dir.join(second.to_string());
            let _ = std::fs::create_dir_all(&to);
            let done = mb_vr_d3d12::tape::record(to, many, 1, Duration::from_secs(5));
            log.line(format!("fita aos {second} s: {done:?}"));
        }
    });
}

/// Para provas: quantos quadros chegaram à tela, em que ordem e com que atraso.
#[cfg(debug_assertions)]
fn tell(feed: &Game, shared: &link::Shared, log: &Log) {
    use mb_vr_d3d12::flat::SHOWN_AT;
    let seen = std::mem::take(&mut *SHOWN_AT.lock().unwrap_or_else(|e| e.into_inner()));
    let real: Vec<_> = seen.iter().filter(|(_, real, _)| *real).collect();
    let back = real.windows(2).filter(|w| w[1].0 <= w[0].0).count();
    let ms = |d: Duration| d.as_secs_f32() * 1000.0;
    let mut late: Vec<_> = real.iter().map(|(at, _, shown)| ms(*shown - *at)).collect();
    late.sort_by(f32::total_cmp);
    let mut gaps: Vec<_> = (seen.windows(2)).map(|w| ms(w[1].2 - w[0].2)).collect();
    gaps.sort_by(f32::total_cmp);
    let at = |v: &[f32], part: f32| {
        let last = v.len().saturating_sub(1);
        v.get((last as f32 * part) as usize).copied().unwrap_or(0.0)
    };
    log.line(latency::summary());
    log.line(format!(
        "na tela: {} do jogo e {} gerados desde o começo; nos últimos {}: fora de ordem {back}, do jogo à tela {:.2} ms (pior {:.2}), \
         entre dois {:.2} ms (1% piores {:.2}); jogo mandou {}, sem lugar {}{}",
        SHOWN[0].load(Relaxed),
        SHOWN[1].load(Relaxed),
        seen.len(),
        at(&late, 0.5),
        at(&late, 1.0),
        at(&gaps, 0.5),
        at(&gaps, 0.99),
        shared.sent.load(Relaxed),
        shared.lost.load(Relaxed),
        (feed.proof.as_ref()).map_or(String::new(), |p| format!("; {}", p.summary())),
    ));
}
