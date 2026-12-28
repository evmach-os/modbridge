//! Os quadros gerados e a baixa latência num jogo em DirectX 11, conforme a parte `[monitor]` do `vr.toml`. O arquivo pode mudar com
//! o jogo aberto.

use std::path::{Path, PathBuf};
use std::time::{Duration, Instant, SystemTime};

use mb_latency::service::{self as latency, Place};
use mb_vr_d3d12::Log;
use mb_vr_d3d12::config::{MonitorConfig, MonitorFrames, VrConfig};
use mb_vr_d3d12::flat::Show;

use crate::feed::{self, Options};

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

/// Liga. `dir`: a pasta do `vr.toml`. Não chame da thread de desenho do jogo.
pub fn start(dir: &Path, options: Options, log: Log) -> Result<(), String> {
    let game = feed::start(options)?;
    let mut wish = Wish {
        path: dir.join("vr.toml"),
        changed: None,
        looked: None,
    };
    let run = move || {
        let mut now = MonitorConfig::default();
        let mut show = Show::default();
        loop {
            if let Some(new) = wish.news(&log).filter(|n| *n != now) {
                log.line(format!(
                    "quadros gerados: {:?}; baixa latência: {}",
                    new.frames,
                    new.latency.name()
                ));
                latency::choose(new.latency.ours().map(|m| (m, Place::AfterPresent)));
                if new.frames != now.frames {
                    show.stop(&game);
                }
                now = new;
            }
            if now.frames == MonitorFrames::Game {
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
