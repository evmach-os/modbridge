//! Pasta de mídia das ferramentas (CONTRACTS §15): raiz, nomes com data/hora e retenção.
//!
//! * Raiz: `MODBRIDGE_MEDIA_DIR`, senão `<home>\media` (`home` = `MODBRIDGE_HOME` ou
//!   `%LOCALAPPDATA%\ModBridge`).
//! * Arquivos: `<raiz>\<sessão ou "sistema">\{screenshots,audio,video,replay}\<data-hora>.<ext>`
//!   (`2026-12-19_15-04-05.123.png`, hora local).
//! * Retenção: `bridge.json` → `media` (`max_disk_mb`, padrão 2048; `max_age_hours`, padrão 24;
//!   0 = sem limite). Criada com os padrões se faltar. Limpeza ao iniciar, a cada 5 min (thread
//!   própria) e quando um arquivo novo passa do limite de disco — sempre os mais antigos primeiro.

#![cfg_attr(not(windows), allow(dead_code))]

use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Once, Weak};
use std::time::{Duration, SystemTime};

use parking_lot::Mutex;
use serde_json::{Map, Value};
use tracing::{debug, info, warn};

/// Padrão de `media.max_disk_mb`.
pub(crate) const DEFAULT_MAX_DISK_MB: u64 = 2048;
/// Padrão de `media.max_age_hours`.
pub(crate) const DEFAULT_MAX_AGE_HOURS: u64 = 24;
/// Intervalo da limpeza periódica.
pub(crate) const CLEANUP_INTERVAL: Duration = Duration::from_secs(300);
/// Variável que troca a raiz da pasta de mídia.
pub(crate) const MEDIA_DIR_ENV: &str = "MODBRIDGE_MEDIA_DIR";
/// Pasta usada quando não há sessão.
pub(crate) const SYSTEM_FOLDER: &str = "sistema";
/// Extensões consideradas pela retenção (o resto da pasta não é tocado).
const MEDIA_EXTENSIONS: [&str; 5] = ["png", "jpg", "jpeg", "wav", "mp4"];

/// Tipo de arquivo → subpasta.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum MediaKind {
    Screenshot,
    Audio,
    Video,
    Replay,
}

impl MediaKind {
    pub(crate) fn folder(self) -> &'static str {
        match self {
            MediaKind::Screenshot => "screenshots",
            MediaKind::Audio => "audio",
            MediaKind::Video => "video",
            MediaKind::Replay => "replay",
        }
    }
}

/// Limites de retenção (`bridge.json` → `media`).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) struct RetentionConfig {
    /// 0 = sem limite de disco.
    pub max_disk_mb: u64,
    /// 0 = sem limite de idade.
    pub max_age_hours: u64,
}

impl Default for RetentionConfig {
    fn default() -> Self {
        RetentionConfig {
            max_disk_mb: DEFAULT_MAX_DISK_MB,
            max_age_hours: DEFAULT_MAX_AGE_HOURS,
        }
    }
}

impl RetentionConfig {
    pub(crate) fn max_bytes(&self) -> Option<u64> {
        (self.max_disk_mb > 0).then(|| self.max_disk_mb.saturating_mul(1024 * 1024))
    }

    pub(crate) fn max_age(&self) -> Option<Duration> {
        (self.max_age_hours > 0)
            .then(|| Duration::from_secs(self.max_age_hours.saturating_mul(3600)))
    }

    /// Lê a chave `media` de um `bridge.json` já interpretado. `None` se a chave não existe.
    /// Campos ausentes ou inválidos ficam com o padrão.
    pub(crate) fn from_bridge_json(root: &Value) -> Option<Self> {
        let media = root.get("media")?.as_object()?;
        let d = RetentionConfig::default();
        Some(RetentionConfig {
            max_disk_mb: media
                .get("max_disk_mb")
                .and_then(Value::as_u64)
                .unwrap_or(d.max_disk_mb),
            max_age_hours: media
                .get("max_age_hours")
                .and_then(Value::as_u64)
                .unwrap_or(d.max_age_hours),
        })
    }
}

/// Lê `media` de `<home>\bridge.json`; se faltar, grava os padrões (preservando as outras
/// chaves, escrita atômica como em `gamepad_setup::save_decision`).
pub(crate) fn load_or_create_config(home_dir: &Path) -> RetentionConfig {
    let path = crate::gamepad_setup::bridge_json_path(home_dir);
    let root: Option<Value> = std::fs::read_to_string(&path)
        .ok()
        .and_then(|t| serde_json::from_str::<Value>(&t).ok());
    if let Some(cfg) = root.as_ref().and_then(RetentionConfig::from_bridge_json) {
        return cfg;
    }
    // Arquivo existente mas ilegível: não sobrescreve (pode ter sido editado à mão).
    if path.exists() && root.is_none() {
        warn!(path = %path.display(), "bridge.json ilegível; usando a retenção padrão da pasta de mídia");
        return RetentionConfig::default();
    }
    let cfg = RetentionConfig::default();
    if let Err(e) = write_default_config(home_dir, root, &cfg) {
        warn!(error = %e, "não foi possível gravar a configuração de mídia em bridge.json");
    }
    cfg
}

fn write_default_config(
    home_dir: &Path,
    root: Option<Value>,
    cfg: &RetentionConfig,
) -> std::io::Result<()> {
    std::fs::create_dir_all(home_dir)?;
    let path = crate::gamepad_setup::bridge_json_path(home_dir);
    let mut map: Map<String, Value> = match root {
        Some(Value::Object(m)) => m,
        _ => Map::new(),
    };
    let mut media = Map::new();
    media.insert("max_disk_mb".into(), Value::from(cfg.max_disk_mb));
    media.insert("max_age_hours".into(), Value::from(cfg.max_age_hours));
    map.insert("media".into(), Value::Object(media));
    let text = serde_json::to_string_pretty(&Value::Object(map)).map_err(std::io::Error::other)?;
    let tmp = path.with_extension("json.media.tmp");
    std::fs::write(&tmp, text.as_bytes())?;
    std::fs::rename(&tmp, &path)
}

/// Raiz da pasta de mídia: `MODBRIDGE_MEDIA_DIR` ou `<home>\media`.
pub(crate) fn media_root(home_dir: &Path) -> PathBuf {
    match std::env::var_os(MEDIA_DIR_ENV).filter(|v| !v.is_empty()) {
        Some(dir) => PathBuf::from(dir),
        None => home_dir.join("media"),
    }
}

/// Troca o que não for `[A-Za-z0-9._-]` por `_` (nome seguro para arquivo/pasta).
pub(crate) fn sanitize_component(s: &str) -> String {
    let out: String = s
        .trim()
        .chars()
        .map(|c| {
            if c.is_ascii_alphanumeric() || c == '.' || c == '_' || c == '-' {
                c
            } else {
                '_'
            }
        })
        .collect();
    // ".", ".." e nomes só com pontos não são nomes de pasta válidos.
    if out.chars().all(|c| c == '.') {
        String::new()
    } else {
        out.chars().take(64).collect()
    }
}

/// Pasta da sessão (`sistema` quando não há sessão).
pub(crate) fn session_folder(session: Option<&str>) -> String {
    let s = session.map(sanitize_component).unwrap_or_default();
    if s.is_empty() {
        SYSTEM_FOLDER.to_string()
    } else {
        s
    }
}

/// Data/hora local com milissegundos.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) struct LocalStamp {
    pub year: u32,
    pub month: u32,
    pub day: u32,
    pub hour: u32,
    pub minute: u32,
    pub second: u32,
    pub millis: u32,
}

/// `2026-12-19_15-04-05.123`
pub(crate) fn timestamp_name(t: &LocalStamp) -> String {
    format!(
        "{:04}-{:02}-{:02}_{:02}-{:02}-{:02}.{:03}",
        t.year, t.month, t.day, t.hour, t.minute, t.second, t.millis
    )
}

/// Agora, na hora local (Windows); fora do Windows, UTC.
pub(crate) fn local_now() -> LocalStamp {
    #[cfg(windows)]
    {
        // SAFETY: GetLocalTime só preenche a estrutura devolvida.
        let st = unsafe { windows::Win32::System::SystemInformation::GetLocalTime() };
        LocalStamp {
            year: st.wYear as u32,
            month: st.wMonth as u32,
            day: st.wDay as u32,
            hour: st.wHour as u32,
            minute: st.wMinute as u32,
            second: st.wSecond as u32,
            millis: st.wMilliseconds as u32,
        }
    }
    #[cfg(not(windows))]
    {
        let d = SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .unwrap_or_default();
        let secs = d.as_secs() as i64;
        let (y, m, day) = crate::util::civil_from_days(secs.div_euclid(86_400));
        let rem = secs.rem_euclid(86_400);
        LocalStamp {
            year: y as u32,
            month: m,
            day,
            hour: (rem / 3600) as u32,
            minute: ((rem % 3600) / 60) as u32,
            second: (rem % 60) as u32,
            millis: d.subsec_millis(),
        }
    }
}

/// Arquivo de mídia encontrado na varredura.
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct FileEntry {
    pub path: PathBuf,
    pub size: u64,
    pub modified: SystemTime,
}

/// Escolhe o que apagar (índices em `files`, mais antigos primeiro): tudo acima de
/// `max_age`, depois os mais antigos até o total caber em `max_bytes`.
pub(crate) fn select_for_deletion(
    files: &[FileEntry],
    now: SystemTime,
    cfg: &RetentionConfig,
) -> Vec<usize> {
    let mut order: Vec<usize> = (0..files.len()).collect();
    order.sort_by(|&a, &b| {
        files[a]
            .modified
            .cmp(&files[b].modified)
            .then_with(|| files[a].path.cmp(&files[b].path))
    });
    let mut delete = vec![false; files.len()];
    if let Some(max_age) = cfg.max_age() {
        for &i in &order {
            let too_old = now
                .duration_since(files[i].modified)
                .map(|age| age > max_age)
                .unwrap_or(false);
            if too_old {
                delete[i] = true;
            }
        }
    }
    if let Some(max_bytes) = cfg.max_bytes() {
        let mut total: u64 = order
            .iter()
            .filter(|&&i| !delete[i])
            .map(|&i| files[i].size)
            .sum();
        for &i in &order {
            if total <= max_bytes {
                break;
            }
            if !delete[i] {
                delete[i] = true;
                total = total.saturating_sub(files[i].size);
            }
        }
    }
    order.into_iter().filter(|&i| delete[i]).collect()
}

fn is_media_file(path: &Path) -> bool {
    path.extension()
        .and_then(|e| e.to_str())
        .map(|e| {
            let e = e.to_ascii_lowercase();
            MEDIA_EXTENSIONS.contains(&e.as_str())
        })
        .unwrap_or(false)
}

/// Varre `root` recursivamente (só arquivos de mídia; não segue links simbólicos).
pub(crate) fn scan(root: &Path) -> Vec<FileEntry> {
    let mut out = Vec::new();
    let mut stack = vec![root.to_path_buf()];
    while let Some(dir) = stack.pop() {
        let Ok(rd) = std::fs::read_dir(&dir) else {
            continue;
        };
        for entry in rd.flatten() {
            let Ok(ft) = entry.file_type() else { continue };
            let path = entry.path();
            if ft.is_dir() {
                stack.push(path);
            } else if ft.is_file() && is_media_file(&path) {
                if let Ok(md) = entry.metadata() {
                    out.push(FileEntry {
                        path,
                        size: md.len(),
                        modified: md.modified().unwrap_or(SystemTime::UNIX_EPOCH),
                    });
                }
            }
        }
    }
    out
}

/// Resultado de uma limpeza.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub(crate) struct CleanupReport {
    pub deleted: usize,
    pub freed_bytes: u64,
    pub used_bytes: u64,
}

struct StoreInner {
    home: PathBuf,
    root: PathBuf,
    config: Mutex<RetentionConfig>,
    used: AtomicU64,
    ready: Once,
    janitor_started: AtomicBool,
    cleanup_lock: Mutex<()>,
}

/// Pasta de mídia + retenção. Barato de clonar.
#[derive(Clone)]
pub(crate) struct MediaStore {
    inner: Arc<StoreInner>,
}

impl std::fmt::Debug for MediaStore {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("MediaStore")
            .field("root", &self.inner.root)
            .finish()
    }
}

impl MediaStore {
    /// Não faz IO; veja [`MediaStore::ensure_ready`].
    pub(crate) fn new(home_dir: &Path) -> Self {
        MediaStore {
            inner: Arc::new(StoreInner {
                home: home_dir.to_path_buf(),
                root: media_root(home_dir),
                config: Mutex::new(RetentionConfig::default()),
                used: AtomicU64::new(0),
                ready: Once::new(),
                janitor_started: AtomicBool::new(false),
                cleanup_lock: Mutex::new(()),
            }),
        }
    }

    pub(crate) fn root(&self) -> &Path {
        &self.inner.root
    }

    /// Carrega/cria a configuração, faz a primeira limpeza e inicia a limpeza periódica
    /// (idempotente; bloqueia — chame fora das threads do runtime).
    pub(crate) fn ensure_ready(&self) {
        self.inner.ready.call_once(|| {
            let cfg = load_or_create_config(&self.inner.home);
            *self.inner.config.lock() = cfg;
            let r = self.cleanup_with(cfg);
            info!(
                root = %self.inner.root.display(),
                max_disk_mb = cfg.max_disk_mb,
                max_age_hours = cfg.max_age_hours,
                used_bytes = r.used_bytes,
                deleted = r.deleted,
                "pasta de mídia pronta"
            );
        });
        self.start_janitor();
    }

    /// Limite de disco em bytes (0 = sem limite).
    pub(crate) fn limit_bytes(&self) -> u64 {
        self.inner.config.lock().max_bytes().unwrap_or(0)
    }

    /// Bytes ocupados pela mídia (última varredura + arquivos novos desde então).
    pub(crate) fn used_bytes(&self) -> u64 {
        self.inner.used.load(Ordering::Relaxed)
    }

    /// Reserva um caminho novo (cria as pastas e um arquivo vazio com `create_new`, para dois
    /// arquivos no mesmo milissegundo não colidirem). Em caso de falha posterior, apague-o.
    pub(crate) fn new_file_path(
        &self,
        session: Option<&str>,
        kind: MediaKind,
        ext: &str,
        label: Option<&str>,
    ) -> std::io::Result<PathBuf> {
        self.ensure_ready();
        let dir = self
            .inner
            .root
            .join(session_folder(session))
            .join(kind.folder());
        std::fs::create_dir_all(&dir)?;
        let mut base = timestamp_name(&local_now());
        if let Some(l) = label.map(sanitize_component).filter(|l| !l.is_empty()) {
            base.push('_');
            base.push_str(&l);
        }
        for n in 0..1000u32 {
            let name = if n == 0 {
                format!("{base}.{ext}")
            } else {
                format!("{base}-{n}.{ext}")
            };
            let path = dir.join(name);
            match std::fs::OpenOptions::new()
                .write(true)
                .create_new(true)
                .open(&path)
            {
                Ok(_) => return Ok(path),
                Err(e) if e.kind() == std::io::ErrorKind::AlreadyExists => continue,
                Err(e) => return Err(e),
            }
        }
        Err(std::io::Error::other(
            "não foi possível escolher um nome de arquivo livre",
        ))
    }

    /// Registra um arquivo novo; se o total passar do limite de disco, limpa já.
    pub(crate) fn file_added(&self, size: u64) {
        let used = self.inner.used.fetch_add(size, Ordering::Relaxed) + size;
        let limit = self.limit_bytes();
        if limit > 0 && used > limit {
            let r = self.cleanup();
            debug!(
                deleted = r.deleted,
                freed = r.freed_bytes,
                "limpeza por limite de disco"
            );
        }
    }

    /// Relê a configuração e aplica a retenção agora.
    pub(crate) fn cleanup(&self) -> CleanupReport {
        let cfg = load_or_create_config(&self.inner.home);
        *self.inner.config.lock() = cfg;
        self.cleanup_with(cfg)
    }

    fn cleanup_with(&self, cfg: RetentionConfig) -> CleanupReport {
        let _guard = self.inner.cleanup_lock.lock();
        let files = scan(&self.inner.root);
        let total: u64 = files.iter().map(|f| f.size).sum();
        let mut report = CleanupReport::default();
        for i in select_for_deletion(&files, SystemTime::now(), &cfg) {
            let f = &files[i];
            match std::fs::remove_file(&f.path) {
                Ok(()) => {
                    report.deleted += 1;
                    report.freed_bytes += f.size;
                }
                // Arquivo ainda aberto (clipe sendo gravado) ou já removido: tenta na próxima.
                Err(e) => debug!(path = %f.path.display(), error = %e, "não foi possível apagar"),
            }
        }
        report.used_bytes = total.saturating_sub(report.freed_bytes);
        self.inner.used.store(report.used_bytes, Ordering::Relaxed);
        if report.deleted > 0 {
            info!(
                deleted = report.deleted,
                freed_bytes = report.freed_bytes,
                used_bytes = report.used_bytes,
                "retenção da pasta de mídia aplicada"
            );
        }
        report
    }

    /// Thread de limpeza periódica (uma por store; termina quando o store é descartado).
    fn start_janitor(&self) {
        if self.inner.janitor_started.swap(true, Ordering::AcqRel) {
            return;
        }
        let weak: Weak<StoreInner> = Arc::downgrade(&self.inner);
        let spawned = std::thread::Builder::new()
            .name("mb-media-retention".into())
            .spawn(move || {
                let tick = Duration::from_secs(1);
                let mut elapsed = Duration::ZERO;
                loop {
                    std::thread::sleep(tick);
                    elapsed += tick;
                    let Some(inner) = weak.upgrade() else { break };
                    if elapsed >= CLEANUP_INTERVAL {
                        elapsed = Duration::ZERO;
                        MediaStore { inner }.cleanup();
                    }
                }
            });
        if let Err(e) = spawned {
            warn!(error = %e, "não foi possível iniciar a limpeza periódica da pasta de mídia");
            self.inner.janitor_started.store(false, Ordering::Release);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const MB: u64 = 1024 * 1024;

    fn entry(name: &str, size: u64, age_secs: u64, now: SystemTime) -> FileEntry {
        FileEntry {
            path: PathBuf::from(name),
            size,
            modified: now - Duration::from_secs(age_secs),
        }
    }

    fn names(files: &[FileEntry], idx: &[usize]) -> Vec<String> {
        idx.iter()
            .map(|&i| files[i].path.to_string_lossy().into_owned())
            .collect()
    }

    #[test]
    fn deletes_by_age_first() {
        let now = SystemTime::now();
        let files = vec![
            entry("novo.png", MB, 60, now),
            entry("velho.png", MB, 25 * 3600, now),
            entry("muito_velho.wav", MB, 48 * 3600, now),
        ];
        let cfg = RetentionConfig {
            max_disk_mb: 2048,
            max_age_hours: 24,
        };
        let del = select_for_deletion(&files, now, &cfg);
        assert_eq!(names(&files, &del), vec!["muito_velho.wav", "velho.png"]);
    }

    #[test]
    fn deletes_oldest_until_under_limit() {
        let now = SystemTime::now();
        let files = vec![
            entry("c.mp4", 4 * MB, 10, now),
            entry("a.mp4", 4 * MB, 30, now),
            entry("b.mp4", 4 * MB, 20, now),
        ];
        // 12 MB no total, limite 5 MB: apaga a (mais antigo) e b; sobra c.
        let cfg = RetentionConfig {
            max_disk_mb: 5,
            max_age_hours: 0,
        };
        let del = select_for_deletion(&files, now, &cfg);
        assert_eq!(names(&files, &del), vec!["a.mp4", "b.mp4"]);
    }

    #[test]
    fn age_and_size_combined_and_unlimited() {
        let now = SystemTime::now();
        let files = vec![
            entry("antigo.png", MB, 100 * 3600, now),
            entry("x.png", 3 * MB, 5, now),
            entry("y.png", 3 * MB, 4, now),
        ];
        let cfg = RetentionConfig {
            max_disk_mb: 4,
            max_age_hours: 24,
        };
        let del = select_for_deletion(&files, now, &cfg);
        assert_eq!(names(&files, &del), vec!["antigo.png", "x.png"]);

        let unlimited = RetentionConfig {
            max_disk_mb: 0,
            max_age_hours: 0,
        };
        assert!(select_for_deletion(&files, now, &unlimited).is_empty());
    }

    #[test]
    fn config_from_json() {
        let v: Value = serde_json::from_str(r#"{"gamepad":{"decision":"declined"}}"#).unwrap();
        assert_eq!(RetentionConfig::from_bridge_json(&v), None);
        let v: Value = serde_json::from_str(r#"{"media":{"max_disk_mb":100}}"#).unwrap();
        assert_eq!(
            RetentionConfig::from_bridge_json(&v),
            Some(RetentionConfig {
                max_disk_mb: 100,
                max_age_hours: DEFAULT_MAX_AGE_HOURS
            })
        );
    }

    #[test]
    fn creates_defaults_preserving_other_keys() {
        let home = std::env::temp_dir().join(format!(
            "mb-media-store-test-{}-{}",
            std::process::id(),
            crate::util::now_unix_us()
        ));
        std::fs::create_dir_all(&home).unwrap();
        std::fs::write(
            home.join("bridge.json"),
            r#"{"gamepad":{"decision":"accepted"}}"#,
        )
        .unwrap();
        let cfg = load_or_create_config(&home);
        assert_eq!(cfg, RetentionConfig::default());
        let text = std::fs::read_to_string(home.join("bridge.json")).unwrap();
        let v: Value = serde_json::from_str(&text).unwrap();
        assert_eq!(v["gamepad"]["decision"], "accepted");
        assert_eq!(v["media"]["max_disk_mb"], DEFAULT_MAX_DISK_MB);
        assert_eq!(v["media"]["max_age_hours"], DEFAULT_MAX_AGE_HOURS);
        let _ = std::fs::remove_dir_all(&home);
    }

    #[test]
    fn names_and_folders() {
        let t = LocalStamp {
            year: 2026,
            month: 12,
            day: 19,
            hour: 15,
            minute: 4,
            second: 5,
            millis: 123,
        };
        assert_eq!(timestamp_name(&t), "2026-12-19_15-04-05.123");
        assert_eq!(session_folder(None), "sistema");
        assert_eq!(session_folder(Some("")), "sistema");
        assert_eq!(session_folder(Some("mock-1")), "mock-1");
        assert_eq!(session_folder(Some("a/b:c")), "a_b_c");
        assert_eq!(session_folder(Some("..")), "sistema");
        assert!(is_media_file(Path::new("x/y.PNG")));
        assert!(!is_media_file(Path::new("x/y.txt")));
    }
}
