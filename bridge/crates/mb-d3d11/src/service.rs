//! O DLSS, os quadros gerados, a baixa latência e a janela sem bordas num jogo em DirectX 11, conforme a parte `[monitor]` do `vr.toml`. O arquivo pode mudar com
//! o jogo aberto.

use std::path::{Path, PathBuf};
use std::time::{Duration, Instant, SystemTime};

use mb_dlss::Mode as Dlss;
use mb_latency::Mode;
use mb_latency::service::{self as latency, Place};
use mb_vr_d3d12::Log;
use mb_vr_d3d12::config::{self, MonitorConfig, MonitorFrames, VrConfig};
use mb_vr_d3d12::flat::Show;

use crate::feed::{self, Options};
use crate::full::{self, Full};

const LOOK_AGAIN: Duration = Duration::from_secs(1);
const CALM: Duration = Duration::from_millis(250);

/// O arquivo e a última versão lida dele.
struct Wish {
    path: PathBuf,
    changed: Option<SystemTime>,
    looked: Option<Instant>,
}

impl Wish {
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

/// As escolhas de agora, para quem precisa delas antes de o jogo abrir a janela.
pub fn chosen(dir: &Path) -> MonitorConfig {
    std::fs::read_to_string(dir.join("vr.toml"))
        .ok()
        .and_then(|text| VrConfig::parse(&text).ok())
        .map_or_else(MonitorConfig::default, |(config, _)| config.monitor)
}

/// O DLSS do mod. O jogo em DirectX 11 raramente tem o dele, mas a escolha é a mesma.
pub fn upscale(c: &MonitorConfig) -> Option<Dlss> {
    Some(match c.dlss.filter(|_| c.own_dlss)? {
        config::Dlss::Dlaa => Dlss::Dlaa,
        config::Dlss::Quality => Dlss::Quality,
        config::Dlss::Balanced => Dlss::Balanced,
        config::Dlss::Performance => Dlss::Performance,
        config::Dlss::Ultra => Dlss::Ultra,
    })
}

/// Com quadros gerados a placa trabalha mais, e uma fila cheia atrasa os dois: sem escolha da pessoa, a espera liga junto.
fn waits(c: &MonitorConfig) -> Option<Mode> {
    let ours = c.latency.ours();
    ours.or((c.frames != MonitorFrames::Game).then_some(Mode::On))
}

/// Liga. `dir`: a pasta do `vr.toml`. Não chame da thread de desenho do jogo.
pub fn start(dir: &Path, options: Options, log: Log) -> Result<(), String> {
    let game = feed::start(options)?;
    full::start()?;
    let mut wish = Wish {
        path: dir.join("vr.toml"),
        changed: None,
        looked: None,
    };
    let run = move || {
        let mut now = MonitorConfig::default();
        let mut show = Show::default();
        let mut window = Full::default();
        loop {
            if let Some(new) = wish.news(&log).filter(|n| *n != now) {
                log.line(format!(
                    "DLSS do mod: {:?}; quadros gerados: {:?}; baixa latência: {}",
                    upscale(&new),
                    new.frames,
                    new.latency.name()
                ));
                latency::choose(waits(&new).map(|m| (m, Place::AfterPresent)));
                feed::upscale(upscale(&new));
                mb_dlss::service::sharpen(new.sharpness.unwrap_or(mb_dlss::crisp::USUAL));
                if new.frames != now.frames || upscale(&new) != upscale(&now) {
                    show.stop(&game);
                }
                now = new;
            }
            window.turn(now.fill, &log);
            if let Some(why) = feed::refused() {
                log.line(format!("sem o DLSS do mod: {why}"));
            }
            if now.frames == MonitorFrames::Game && upscale(&now).is_none() {
                std::thread::sleep(CALM);
            } else {
                show.turn(&game, now.frames, &log);
            }
        }
    };
    std::thread::Builder::new()
        .name("modbridge-monitor".into())
        .spawn(run)
        .map(drop)
        .map_err(|e| e.to_string())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn made_frames_bring_the_wait_unless_refused() {
        let with = |text: &str| waits(&VrConfig::parse(text).unwrap().0.monitor);
        assert_eq!(with(""), None);
        assert_eq!(with("[monitor]\nframes = \"nvidia\"\n"), Some(Mode::On));
        let refused = "[monitor]\nframes = \"nvidia\"\nlatency = \"off\"\n";
        assert_eq!(with(refused), Some(Mode::Off));
    }

    #[test]
    fn the_file_is_read_again_only_when_it_changes() {
        let log = Log::new(|_| {});
        let path = std::env::temp_dir().join(format!("mb-d3d11-{}.toml", std::process::id()));
        std::fs::write(&path, "[monitor]\nframes = \"reprojection\"\n").unwrap();
        let mut wish = Wish {
            path: path.clone(),
            changed: None,
            looked: None,
        };
        let first = wish.news(&log).unwrap();
        assert_eq!(first.frames, MonitorFrames::Reprojection);
        wish.looked = Some(Instant::now() - 2 * LOOK_AGAIN);
        assert_eq!(wish.news(&log), None);
        std::fs::remove_file(&path).unwrap();
        wish.looked = Some(Instant::now() - 2 * LOOK_AGAIN);
        assert_eq!(wish.news(&log), Some(MonitorConfig::default()));
    }
}
