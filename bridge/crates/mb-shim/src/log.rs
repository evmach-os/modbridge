//! Log do mb-shim: `tracing` num arquivo com rotação simples (passou de 5 MB → vira `<arquivo>.1`, que substitui o
//! anterior) e, no Windows, também no depurador (`OutputDebugStringW`, visto no DebugView / Visual Studio).
//!
//! O subscriber é global e instalado uma vez por processo; o arquivo e o nível podem mudar a cada `mb_shim_create`
//! (o último vale). Dois `MbShim` no mesmo processo dividem o mesmo arquivo.
//!
//! Com o registro detalhado ligado no programa ([`mb_detail`]), o nível sobe para `debug`, também com o jogo aberto.

use std::fs::{File, OpenOptions};
use std::io::{self, Write};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicU8, Ordering};
use std::sync::{Mutex, Once};

use tracing::{Level, Metadata};
use tracing_subscriber::fmt::MakeWriter;

/// Tamanho a partir do qual o arquivo de log é rotacionado.
pub const ROTATE_BYTES: u64 = 5 * 1024 * 1024;

/// Níveis da API C (`MB_LOG_*`).
pub const LEVEL_ERROR: u8 = 1;
pub const LEVEL_WARN: u8 = 2;
pub const LEVEL_INFO: u8 = 3;
pub const LEVEL_DEBUG: u8 = 4;
pub const LEVEL_TRACE: u8 = 5;

static LEVEL: AtomicU8 = AtomicU8::new(LEVEL_INFO);
static SINK: Mutex<Option<RotatingFile>> = Mutex::new(None);
static INSTALL: Once = Once::new();

/// Converte "error" / "warn" / "info" / "debug" / "trace" (sem diferenciar maiúsculas) no nível numérico.
pub fn level_from_name(name: &str) -> Option<u8> {
    match name.trim().to_ascii_lowercase().as_str() {
        "error" => Some(LEVEL_ERROR),
        "warn" | "warning" => Some(LEVEL_WARN),
        "info" => Some(LEVEL_INFO),
        "debug" => Some(LEVEL_DEBUG),
        "trace" => Some(LEVEL_TRACE),
        _ => None,
    }
}

fn level_number(level: &Level) -> u8 {
    match *level {
        Level::ERROR => LEVEL_ERROR,
        Level::WARN => LEVEL_WARN,
        Level::INFO => LEVEL_INFO,
        Level::DEBUG => LEVEL_DEBUG,
        Level::TRACE => LEVEL_TRACE,
    }
}

/// O nível que vale agora.
fn level(detailed: bool) -> u8 {
    let chosen = LEVEL.load(Ordering::Relaxed);
    if detailed {
        chosen.max(LEVEL_DEBUG)
    } else {
        chosen
    }
}

/// Instala o subscriber (uma vez) e troca o arquivo/nível. `path = None` mantém só o depurador.
/// Falha ao abrir o arquivo não é fatal: devolve o erro e o log segue só no depurador.
pub fn configure(path: Option<&Path>, level: u8) -> io::Result<()> {
    LEVEL.store(level.clamp(LEVEL_ERROR, LEVEL_TRACE), Ordering::Relaxed);
    INSTALL.call_once(|| {
        let subscriber = tracing_subscriber::fmt()
            .with_max_level(Level::TRACE)
            .with_ansi(false)
            .with_target(true)
            .with_thread_names(true)
            .with_writer(ShimMakeWriter)
            .finish();
        // Outro subscriber global já instalado (ex.: um teste) não é erro: os eventos vão para ele.
        let _ = tracing::subscriber::set_global_default(subscriber);
        let exe = std::env::current_exe().unwrap_or_default();
        mb_detail::watch(exe.parent().unwrap_or(Path::new(".")), |on| {
            tracing::info!(
                "registro detalhado {}",
                if on { "ligado" } else { "desligado" }
            );
        });
    });
    let mut sink = SINK.lock().unwrap_or_else(|e| e.into_inner());
    match path {
        None => {
            *sink = None;
            Ok(())
        }
        Some(p) => {
            let same = sink.as_ref().is_some_and(|f| f.path == p);
            if !same {
                *sink = Some(RotatingFile::open(p.to_path_buf())?);
            }
            Ok(())
        }
    }
}

/// Arquivo com rotação por tamanho.
struct RotatingFile {
    path: PathBuf,
    file: File,
    size: u64,
}

impl RotatingFile {
    fn open(path: PathBuf) -> io::Result<Self> {
        if let Some(dir) = path.parent().filter(|d| !d.as_os_str().is_empty()) {
            std::fs::create_dir_all(dir)?;
        }
        let file = OpenOptions::new().create(true).append(true).open(&path)?;
        let size = file.metadata().map(|m| m.len()).unwrap_or(0);
        Ok(Self { path, file, size })
    }

    fn rotated_path(&self) -> PathBuf {
        let mut name = self.path.as_os_str().to_owned();
        name.push(".1");
        PathBuf::from(name)
    }

    fn write_line(&mut self, line: &[u8]) {
        if self.size > 0 && self.size + line.len() as u64 > ROTATE_BYTES {
            let old = self.rotated_path();
            let _ = std::fs::remove_file(&old);
            // O std abre arquivos com FILE_SHARE_DELETE, então dá para renomear o arquivo aberto. Se outro
            // programa o segurar sem esse compartilhamento, o rename falha e o próprio arquivo é truncado.
            let _ = std::fs::rename(&self.path, &old);
            let reopened = OpenOptions::new()
                .create(true)
                .write(true)
                .truncate(true)
                .open(&self.path);
            match reopened {
                Ok(f) => {
                    self.file = f;
                    self.size = 0;
                }
                Err(_) => return,
            }
        }
        if self.file.write_all(line).is_ok() {
            self.size += line.len() as u64;
            let _ = self.file.flush();
        }
    }
}

/// `MakeWriter` que descarta eventos acima do nível configurado e entrega cada evento inteiro (uma linha) ao
/// arquivo e ao depurador quando o writer é solto.
struct ShimMakeWriter;

impl<'a> MakeWriter<'a> for ShimMakeWriter {
    type Writer = LineWriter;

    fn make_writer(&'a self) -> Self::Writer {
        LineWriter {
            enabled: true,
            buf: Vec::new(),
        }
    }

    fn make_writer_for(&'a self, meta: &Metadata<'_>) -> Self::Writer {
        LineWriter {
            enabled: level_number(meta.level()) <= level(mb_detail::on()),
            buf: Vec::new(),
        }
    }
}

struct LineWriter {
    enabled: bool,
    buf: Vec<u8>,
}

impl Write for LineWriter {
    fn write(&mut self, data: &[u8]) -> io::Result<usize> {
        if self.enabled {
            self.buf.extend_from_slice(data);
        }
        Ok(data.len())
    }

    fn flush(&mut self) -> io::Result<()> {
        Ok(())
    }
}

impl Drop for LineWriter {
    fn drop(&mut self) {
        if !self.enabled || self.buf.is_empty() {
            return;
        }
        {
            let mut sink = SINK.lock().unwrap_or_else(|e| e.into_inner());
            if let Some(file) = sink.as_mut() {
                file.write_line(&self.buf);
            }
        }
        debugger::output(&self.buf);
    }
}

#[cfg(windows)]
mod debugger {
    unsafe extern "system" {
        fn OutputDebugStringW(text: *const u16);
        fn IsDebuggerPresent() -> i32;
    }

    /// Manda a linha ao depurador (só se houver um anexado: `OutputDebugStringW` sem depurador ainda custa).
    pub fn output(line: &[u8]) {
        // SAFETY: função do kernel32 sem pré-condições.
        if unsafe { IsDebuggerPresent() } == 0 {
            return;
        }
        let text = String::from_utf8_lossy(line);
        let mut wide: Vec<u16> = "[mb-shim] "
            .encode_utf16()
            .chain(text.encode_utf16())
            .collect();
        wide.push(0);
        // SAFETY: `wide` termina em zero e vive até o fim da chamada.
        unsafe { OutputDebugStringW(wide.as_ptr()) };
    }
}

#[cfg(not(windows))]
mod debugger {
    pub fn output(_line: &[u8]) {}
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn level_names() {
        assert_eq!(level_from_name("INFO"), Some(LEVEL_INFO));
        assert_eq!(level_from_name(" trace "), Some(LEVEL_TRACE));
        assert_eq!(level_from_name("warning"), Some(LEVEL_WARN));
        assert_eq!(level_from_name("x"), None);
    }

    #[test]
    fn detailed_raises_the_level_and_never_lowers_it() {
        LEVEL.store(LEVEL_INFO, Ordering::Relaxed);
        assert_eq!((level(false), level(true)), (LEVEL_INFO, LEVEL_DEBUG));
        LEVEL.store(LEVEL_TRACE, Ordering::Relaxed);
        assert_eq!(level(true), LEVEL_TRACE);
        LEVEL.store(LEVEL_INFO, Ordering::Relaxed);
    }

    #[test]
    fn rotates_at_limit() {
        let dir = std::env::temp_dir().join(format!("mb-shim-log-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        let path = dir.join("rot.log");
        let mut f = RotatingFile::open(path.clone()).unwrap();
        let line = vec![b'x'; 1024 * 1024];
        for _ in 0..6 {
            f.write_line(&line);
        }
        let rotated = f.rotated_path();
        assert!(rotated.exists(), "deveria ter criado {}", rotated.display());
        assert_eq!(std::fs::metadata(&rotated).unwrap().len(), 5 * 1024 * 1024);
        assert_eq!(std::fs::metadata(&path).unwrap().len(), 1024 * 1024);
        drop(f);
        let _ = std::fs::remove_dir_all(&dir);
    }
}
