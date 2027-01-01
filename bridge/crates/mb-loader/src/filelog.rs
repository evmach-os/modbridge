//! Log simples em arquivo, para as DLLs que rodam dentro do jogo.
//!
//! A proxy e a DLL do jogo escrevem no mesmo `modbridge.log`; cada linha é uma única escrita no fim do arquivo.
//! Se a pasta do jogo não aceitar escrita, o arquivo vai para `%LOCALAPPDATA%\ModBridge`. Falha de log nunca vira erro.
//!
//! Uma linha pode esperar o disco: medido no jogo, um quadro ficou 230 ms parado nela. Quem escreve de dentro do quadro abre o log com
//! [`FileLog::in_background`]: outra thread grava, e quem chama espera por ela só [`PATIENCE`]. Com o disco andando, a linha já está no
//! Windows quando a chamada volta, e nenhuma queda a perde. Com o disco parado, o jogo segue, e o que falta sai quando ele volta, quando o
//! jogo fecha ou em [`FileLog::last_line`].
//!
//! Com o registro detalhado ligado no programa ([`mb_detail`]), saem também as linhas de [`FileLog::detail`], as falhas de memória do jogo
//! ([`crate::fault`]), e o arquivo pode crescer mais.

use std::collections::VecDeque;
use std::fs::{File, OpenOptions};
use std::io::Write;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering::SeqCst};
use std::sync::{Arc, Condvar, Mutex, MutexGuard, PoisonError};
use std::time::{Duration, Instant};

use windows_sys::Win32::Foundation::SYSTEMTIME;
use windows_sys::Win32::System::Diagnostics::Debug::OutputDebugStringW;
use windows_sys::Win32::System::SystemInformation::GetLocalTime;

/// Nome do arquivo.
pub const FILE_NAME: &str = "modbridge.log";
/// Acima disto, o arquivo recomeça vazio na próxima abertura do jogo.
const MAX_SIZE: u64 = 1024 * 1024;
/// O mesmo, com o registro detalhado.
const MAX_DETAILED: u64 = 20 * 1024 * 1024;

type Line = (PathBuf, String);

/// Quanto quem escreve espera a outra thread. Medido: gravar leva 30 µs, e 0,3 ms em um caso de cada mil.
const PATIENCE: Duration = Duration::from_micros(if cfg!(test) { 2_000_000 } else { 300 });
/// Com o disco parado, o que espera não passa disto; saem as mais velhas, porque numa queda valem as últimas.
const MOST_BYTES: usize = 1024 * 1024;

/// O que espera a thread que grava. Ela só existe depois do primeiro pedido.
#[derive(Default)]
struct Queue {
    all: VecDeque<Line>,
    bytes: usize,
    /// Quantas já entraram, e quantas saíram sem ser gravadas desde a última vez.
    came: u64,
    lost: u32,
}

impl Queue {
    fn push(&mut self, line: Line) -> u64 {
        self.bytes += line.1.len();
        self.all.push_back(line);
        while self.bytes > MOST_BYTES && self.all.len() > 1 {
            let old = self.all.pop_front();
            self.bytes -= old.map_or(0, |(_, text)| text.len());
            self.lost += 1;
        }
        self.came += 1;
        self.came
    }

    fn take(&mut self) -> Vec<Line> {
        self.bytes = 0;
        let mut all: Vec<_> = self.all.drain(..).collect();
        let lost = std::mem::take(&mut self.lost);
        if let Some((path, _)) = all.first().filter(|_| lost > 0) {
            let said = format!("[registro] o disco parou: {lost} linhas perdidas aqui\r\n");
            all.insert(0, (path.clone(), said));
        }
        all
    }
}

static WAITING: Mutex<Queue> = Mutex::new(Queue {
    all: VecDeque::new(),
    bytes: 0,
    came: 0,
    lost: 0,
});
static CAME: Condvar = Condvar::new();
/// O que a thread tem na mão, até acabar de gravar.
static WRITING: Mutex<Option<Arc<Vec<Line>>>> = Mutex::new(None);
/// Até que linha já foi.
static WRITTEN: AtomicU64 = AtomicU64::new(0);
/// A thread já roda. Antes disso cada linha é gravada na hora: criada dentro do `DllMain`, ela só começa quando ele acaba.
static RUNS: AtomicBool = AtomicBool::new(false);
/// Nos testes: o disco parou.
#[cfg(test)]
static STUCK: AtomicBool = AtomicBool::new(false);

fn lock<T>(what: &Mutex<T>) -> MutexGuard<'_, T> {
    what.lock().unwrap_or_else(PoisonError::into_inner)
}

fn start() {
    unsafe extern "C" {
        /// Numa DLL, roda quando ela sai do processo.
        fn atexit(then: extern "C" fn()) -> i32;
    }
    extern "C" fn leaving() {
        // As outras threads já acabaram: ninguém mais vai gravar.
        rest(&mut Vec::new());
    }
    static ONCE: std::sync::Once = std::sync::Once::new();
    ONCE.call_once(|| {
        // SAFETY: função desta DLL, que vive até ela sair.
        unsafe { atexit(leaving) };
        let name = std::thread::Builder::new().name("modbridge log".into());
        _ = name.spawn(|| {
            RUNS.store(true, SeqCst);
            let mut files = Vec::new();
            loop {
                let ready = CAME.wait_while(lock(&WAITING), |q| q.all.is_empty());
                let mut queue = ready.unwrap_or_else(PoisonError::into_inner);
                let (all, last) = (Arc::new(queue.take()), queue.came);
                *lock(&WRITING) = Some(all.clone());
                drop(queue);
                #[cfg(test)]
                while STUCK.load(SeqCst) {
                    std::thread::sleep(Duration::from_millis(5));
                }
                write(&all, &mut files);
                *lock(&WRITING) = None;
                WRITTEN.store(last, SeqCst);
            }
        });
    });
}

/// Grava o que a thread tem na mão e o que espera. O que ela gravava neste instante pode sair duas vezes; perder seria pior.
fn rest(files: &mut Vec<(PathBuf, File)>) {
    // Quem caiu, ou a thread que já não existe, pode ter ficado com a chave.
    let held = WRITING.try_lock().ok().and_then(|mut w| w.take());
    held.inspect(|all| write(all, files));
    if let Ok(mut queue) = WAITING.try_lock() {
        write(&queue.take(), files);
    }
}

/// Na ordem; o que é seguido e do mesmo arquivo vai de uma vez. Os arquivos ficam abertos em `files`.
fn write(all: &[Line], files: &mut Vec<(PathBuf, File)>) {
    for same in all.chunk_by(|a, b| a.0 == b.0) {
        let path = &same[0].0;
        let text: String = same.iter().map(|(_, line)| line.as_str()).collect();
        if !files.iter().any(|(p, _)| p == path) {
            let open = OpenOptions::new().append(true).create(true).open(path);
            files.extend(open.ok().map(|file| (path.clone(), file)));
        }
        if let Some((_, file)) = files.iter_mut().find(|(p, _)| p == path) {
            let _ = file.write_all(text.as_bytes());
        }
    }
}

/// Junta o texto ao fim do arquivo, sem parar quem chama.
pub fn append_later(path: PathBuf, text: String) {
    start();
    if !RUNS.load(SeqCst) {
        return write(&[(path, text)], &mut Vec::new());
    }
    let mine = lock(&WAITING).push((path, text));
    CAME.notify_one();
    // Já havia outra esperando: o disco parou, e não adianta esperar por esta também.
    if WRITTEN.load(SeqCst) + 1 == mine {
        wait(mine, PATIENCE);
    }
}

fn wait(line: u64, most: Duration) -> bool {
    let since = Instant::now();
    while WRITTEN.load(SeqCst) < line {
        if since.elapsed() >= most {
            return false;
        }
        std::thread::yield_now();
    }
    true
}

/// Log aberto por uma das DLLs.
#[derive(Debug, Clone)]
pub struct FileLog {
    path: Option<PathBuf>,
    who: &'static str,
    later: bool,
    beside: PathBuf,
}

impl FileLog {
    /// Usa `modbridge.log` em `dir`. `who` identifica a DLL em cada linha.
    pub fn open(dir: &Path, who: &'static str) -> Self {
        let fallback = std::env::var_os("LOCALAPPDATA").map(|d| PathBuf::from(d).join("ModBridge"));
        let path = [Some(dir.to_path_buf()), fallback]
            .into_iter()
            .flatten()
            .find_map(|d| {
                let _ = std::fs::create_dir_all(&d);
                let path = d.join(FILE_NAME);
                OpenOptions::new()
                    .create(true)
                    .append(true)
                    .open(&path)
                    .ok()
                    .map(|_| path)
            });
        Self {
            path,
            who,
            later: false,
            beside: dir.to_path_buf(),
        }
    }

    /// Outra thread grava as linhas. Para uma DLL dentro do jogo; um programa que acaba logo perderia as últimas.
    ///
    /// Daqui em diante a DLL segue o registro detalhado.
    pub fn in_background(mut self) -> Self {
        self.later = true;
        if !cfg!(test) {
            let log = self.clone();
            mb_detail::watch(&self.beside, move |on| {
                #[cfg(any(target_arch = "x86_64", target_arch = "x86"))]
                if on {
                    crate::fault::watch(&log);
                }
                let how = if on { "ligado" } else { "desligado" };
                log.line(format!("registro detalhado {how}"));
            });
        }
        self
    }

    /// Uma linha só do registro detalhado. Desligado, o texto nem é feito.
    pub fn detail<T: AsRef<str>>(&self, message: impl FnOnce() -> T) {
        if mb_detail::on() {
            self.line(message());
        }
    }

    /// Esvazia o arquivo se ele tiver crescido demais. Só a proxy chama, antes de carregar o resto.
    pub fn trim(&self) {
        let most = if mb_detail::read(&self.beside) {
            MAX_DETAILED
        } else {
            MAX_SIZE
        };
        if let Some(path) = &self.path
            && std::fs::metadata(path).is_ok_and(|m| m.len() > most)
        {
            let _ = std::fs::write(path, "");
        }
    }

    /// Escreve uma linha.
    pub fn line(&self, message: impl AsRef<str>) {
        let line = self.dated(message.as_ref());
        match &self.path {
            Some(path) if self.later => append_later(path.clone(), line),
            Some(path) => write(&[(path.clone(), line)], &mut Vec::new()),
            None => {}
        }
    }

    /// Escreve já o que falta e esta linha: o jogo está caindo, e a outra thread pode não voltar a rodar.
    pub fn last_line(&self, message: impl AsRef<str>) {
        let mut files = Vec::new();
        let last = WAITING.try_lock().map_or(u64::MAX, |q| q.came);
        if RUNS.load(SeqCst) && !wait(last, Duration::from_millis(500)) {
            rest(&mut files);
        }
        if let Some(path) = &self.path {
            write(&[(path.clone(), self.dated(message.as_ref()))], &mut files);
        }
    }

    fn dated(&self, message: &str) -> String {
        let mut t = SYSTEMTIME::default();
        // SAFETY: preenche a estrutura passada.
        unsafe { GetLocalTime(&mut t) };
        let line = format!(
            "{:04}-{:02}-{:02} {:02}:{:02}:{:02}.{:03} [{}] {message}\r\n",
            t.wYear, t.wMonth, t.wDay, t.wHour, t.wMinute, t.wSecond, t.wMilliseconds, self.who,
        );
        let wide: Vec<u16> = line.encode_utf16().chain([0]).collect();
        // SAFETY: texto UTF-16 terminado em zero.
        unsafe { OutputDebugStringW(wide.as_ptr()) };
        line
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    unsafe extern "C" {
        fn exit(code: i32) -> !;
        fn abort() -> !;
    }

    const CHILD: &str = "MODBRIDGE_LOG_FILHO";

    /// O processo que acaba de cada jeito, logo depois da última linha.
    #[test]
    fn child() {
        let Ok(how) = std::env::var(CHILD) else {
            return;
        };
        let (how, dir) = how.split_once('|').unwrap();
        let log = FileLog::open(Path::new(dir), "filho").in_background();
        start();
        while !RUNS.load(SeqCst) {
            std::thread::yield_now();
        }
        STUCK.store(how.contains("parado"), SeqCst);
        (0..200).for_each(|i| log.line(format!("n{i}")));
        // SAFETY: é para acabar aqui mesmo.
        unsafe {
            match how {
                "fecha" | "fecha, disco parado" => exit(0),
                "aborta" => abort(),
                "cai" => std::ptr::null_mut::<u32>().write_volatile(1),
                _ => {
                    log.last_line("fim");
                    abort()
                }
            }
        }
    }

    #[test]
    fn every_line_is_there_in_order_however_the_game_ends() {
        for how in [
            "fecha",
            "fecha, disco parado",
            "aborta",
            "cai",
            "gancho",
            "gancho, disco parado",
        ] {
            let name = format!(
                "mb-log-{}-{}",
                std::process::id(),
                how.replace([',', ' '], "")
            );
            let dir = std::env::temp_dir().join(name);
            let me = std::env::current_exe().unwrap();
            let done = std::process::Command::new(me)
                .args(["--exact", "filelog::tests::child", "--test-threads=1"])
                .env(CHILD, format!("{how}|{}", dir.display()))
                .output();
            done.unwrap();
            let text = std::fs::read_to_string(dir.join(FILE_NAME)).unwrap();
            let numbers = text
                .lines()
                .filter_map(|l| l.split_once("[filho] n")?.1.parse::<u32>().ok());
            assert!(numbers.eq(0..200), "{how}: {text}");
            assert_eq!(
                text.ends_with("[filho] fim\r\n"),
                how.contains("gancho"),
                "{how}"
            );
            _ = std::fs::remove_dir_all(&dir);
        }
    }

    #[test]
    fn with_the_disk_stuck_it_keeps_the_last_ones_and_says_how_many_it_lost() {
        let mut queue = Queue::default();
        let line = |i: u32| (PathBuf::from("x"), format!("{i:08}{}", "-".repeat(1016)));
        (0..3_000).for_each(|i| _ = queue.push(line(i)));
        assert!(queue.bytes <= MOST_BYTES);
        let all = queue.take();
        assert_eq!(all.len(), 1 + 1024);
        assert!(all[0].1.contains("1976 linhas perdidas"));
        assert!(all[1].1.starts_with("00001976") && all[1024].1.starts_with("00002999"));
        assert!(queue.take().is_empty() && queue.bytes == 0);
    }
}
