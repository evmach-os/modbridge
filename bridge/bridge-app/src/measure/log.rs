//! O registro dos quadros lentos: recebe os quadros dos jogos e grava uma vez por minuto, em `quadros-lentos-AAAA-MM-DD.csv`.
//!
//! O que entra e como é escrito está em [`mb_measure::slow`]. Aqui ficam o arquivo, a hora e os limites do disco.

use std::io::Write;
use std::path::{Path, PathBuf};
use std::sync::Arc;
use std::time::Duration;

use mb_core::events::{PERFORMANCE_FRAMES, SESSION_CLOSED};
use mb_core::{Core, EventFilter};
use mb_measure::slow::{HEAD, Register, Who, frames_in};
use mb_proto::time::now_unix_ms;
use mb_proto::v1::Event;
use tokio::sync::oneshot;
use tokio::task::JoinHandle;
use tracing::warn;

use super::machine::Machine;
use super::{batch_of, clock};

const EVERY: Duration = Duration::from_secs(60);
/// Um arquivo mais velho que isto é apagado.
const KEPT_DAYS: i64 = 30;
const PREFIX: &str = "quadros-lentos-";
/// Com este arquivo na pasta, nada é gravado. Quem o cria e apaga é a chave da tela Desempenho.
pub const OFF: &str = "registro-desligado";

/// O registro ligado, até [`SlowLog::stop`].
pub struct SlowLog {
    stop: oneshot::Sender<()>,
    task: JoinHandle<()>,
}

impl SlowLog {
    /// Começa a escutar os jogos. `folder` só é criada quando houver o que gravar.
    pub fn start(core: &Arc<Core>, folder: PathBuf) -> Self {
        let (stop, stopped) = oneshot::channel();
        let task = tokio::spawn(listen(core.clone(), folder, stopped));
        Self { stop, task }
    }

    /// Grava o que falta.
    pub async fn stop(self) {
        _ = self.stop.send(());
        _ = self.task.await;
    }
}

async fn listen(core: Arc<Core>, folder: PathBuf, mut stopped: oneshot::Receiver<()>) {
    let mut events = core.events().subscribe(EventFilter {
        types: vec![PERFORMANCE_FRAMES.into(), SESSION_CLOSED.into()],
        ..EventFilter::default()
    });
    let mut keeper = Keeper::new(folder);
    let mut minute = tokio::time::interval(EVERY);
    minute.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Delay);
    loop {
        tokio::select! {
            _ = &mut stopped => {
                while let Some(event) = events.try_recv() {
                    keeper.hear(&core, &event);
                }
                keeper.write().await;
                return;
            }
            _ = minute.tick() => keeper.write().await,
            event = events.recv() => match event {
                Some(event) => keeper.hear(&core, &event),
                None => return keeper.write().await,
            },
        }
    }
}

struct Keeper {
    folder: PathBuf,
    register: Register,
    /// O computador, perguntado uma vez.
    machine: Option<String>,
    /// O dia do arquivo aberto e quantos quadros ele já tem.
    today: Option<(String, usize)>,
    complained: bool,
}

impl Keeper {
    fn new(folder: PathBuf) -> Self {
        Self {
            folder,
            register: Register::default(),
            machine: None,
            today: None,
            complained: false,
        }
    }

    fn hear(&mut self, core: &Core, event: &Event) {
        if event.r#type == SESSION_CLOSED {
            return self.register.close(&event.session);
        }
        let Some(batch) = batch_of(event) else { return };
        if !self.register.is_open(&event.session) {
            let info = core.session_info(&event.session).ok();
            let machine = self.machine.get_or_insert_with(|| Machine::read().told());
            let (game, version) = info.map_or_else(Default::default, |i| (i.game, i.game_version));
            let detail = format!(
                "jogo {version}, conector {}, ModBridge {}, {machine}",
                batch.connector,
                mb_proto::BRIDGE_VERSION
            );
            self.register.open(&event.session, Who { game, detail });
        }
        self.register
            .add(&event.session, event.timestamp_ms, &batch);
    }

    async fn write(&mut self) {
        if self.register.is_empty() {
            return;
        }
        let (now, offset) = (now_unix_ms(), clock::offset_ms());
        let day = clock::day(now, offset);
        let folder = self.folder.clone();
        let known = self.today.take().filter(|(d, _)| *d == day);
        let first = known.is_none();
        let written = known.map(|(_, n)| n);
        let written = written.unwrap_or_else(|| frames_in(&read(&file(&folder, &day))));
        let lines = (self.register).minute(now, &day, written, |ms| clock::moment(ms, offset));
        let count = written + lines.frames;
        let done = tokio::task::spawn_blocking({
            let day = day.clone();
            move || {
                if first {
                    forget_old(&folder, &day);
                }
                if lines.text.is_empty() || folder.join(OFF).exists() {
                    return Ok(false);
                }
                append(&folder, &day, &lines.text).map(|()| true)
            }
        });
        let done = done.await.unwrap_or(Ok(false));
        self.today = Some((
            day,
            if matches!(done, Ok(true)) {
                count
            } else {
                written
            },
        ));
        if let Err(e) = done
            && !std::mem::replace(&mut self.complained, true)
        {
            warn!(error = %e, "não gravei o registro dos quadros lentos");
        }
    }
}

fn file(folder: &Path, day: &str) -> PathBuf {
    folder.join(format!("{PREFIX}{day}.csv"))
}

fn read(path: &Path) -> String {
    std::fs::read_to_string(path).unwrap_or_default()
}

fn append(folder: &Path, day: &str, text: &str) -> std::io::Result<()> {
    std::fs::create_dir_all(folder)?;
    let mut to = std::fs::OpenOptions::new()
        .create(true)
        .append(true)
        .open(file(folder, day))?;
    let head = if to.metadata()?.len() == 0 { HEAD } else { "" };
    to.write_all((head.to_string() + text).as_bytes())
}

/// Só os nossos, pelo nome e pela data que ele traz.
fn forget_old(folder: &Path, today: &str) {
    let all = std::fs::read_dir(folder).into_iter().flatten().flatten();
    for entry in all {
        let name = entry.file_name();
        let day = (name.to_str())
            .and_then(|n| n.strip_prefix(PREFIX)?.strip_suffix(".csv"))
            .and_then(|day| clock::days_between(day, today));
        if day.is_some_and(|age| age > KEPT_DAYS) {
            _ = std::fs::remove_file(entry.path());
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_measure::{Batch, Frame};

    fn batch(ms: &[u32]) -> Batch {
        let one = |ms: &u32| Frame {
            wait_us: ms * 1000,
            ..Frame::default()
        };
        Batch {
            frames: ms.iter().map(one).collect(),
            ..Batch::default()
        }
    }

    #[tokio::test]
    async fn one_file_a_day_that_a_restart_continues() {
        let folder = std::env::temp_dir().join(format!("modbridge-lentos-{}", std::process::id()));
        _ = std::fs::remove_dir_all(&folder);
        std::fs::create_dir_all(&folder).unwrap();
        let old = folder.join("quadros-lentos-2001-01-01.csv");
        let theirs = folder.join("minhas-notas-2001-01-01.csv");
        for file in [&old, &theirs] {
            std::fs::write(file, "x").unwrap();
        }
        let day = clock::day(now_unix_ms(), clock::offset_ms());
        for turn in 1..=2 {
            // Um bridge novo a cada volta.
            let mut keeper = Keeper::new(folder.clone());
            keeper.register.open("s", Who::default());
            keeper
                .register
                .add("s", now_unix_ms(), &batch(&[10, 25, 40]));
            keeper.write().await;
            assert_eq!(keeper.today, Some((day.clone(), 2 * turn)));
            let text = read(&file(&folder, &day));
            assert_eq!(text.matches("linha;hora").count(), 1);
            assert_eq!(frames_in(&text), 2 * turn);
        }
        assert!(!old.exists() && theirs.exists());
        // Desligado, nada entra.
        std::fs::write(folder.join(OFF), "").unwrap();
        let before = read(&file(&folder, &day));
        let mut keeper = Keeper::new(folder.clone());
        keeper.register.open("s", Who::default());
        keeper.register.add("s", now_unix_ms(), &batch(&[90]));
        keeper.write().await;
        assert_eq!(read(&file(&folder, &day)), before);
        std::fs::remove_dir_all(&folder).unwrap();
    }
}
