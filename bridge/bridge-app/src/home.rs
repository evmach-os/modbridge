//! Pasta de configuração/estado do bridge (`bridge.json`, downloads).

use std::path::PathBuf;

/// `MODBRIDGE_HOME`; no Windows, `%ProgramData%\Evmach\ModBridge` se o Studio a criou, ou `%LOCALAPPDATA%\ModBridge` (fora dele,
/// `$XDG_DATA_HOME/modbridge` ou `~/.local/share/modbridge`).
pub fn home_dir() -> PathBuf {
    match std::env::var_os("MODBRIDGE_HOME").filter(|v| !v.is_empty()) {
        Some(home) => PathBuf::from(home),
        None => default_home(),
    }
}

#[cfg(windows)]
fn default_home() -> PathBuf {
    if let Some(shared) = mb_media::shared_home_dir() {
        return shared;
    }
    match std::env::var_os("LOCALAPPDATA").filter(|v| !v.is_empty()) {
        Some(local) => PathBuf::from(local).join("ModBridge"),
        None => std::env::temp_dir().join("ModBridge"),
    }
}

#[cfg(not(windows))]
fn default_home() -> PathBuf {
    if let Some(xdg) = std::env::var_os("XDG_DATA_HOME").filter(|v| !v.is_empty()) {
        return PathBuf::from(xdg).join("modbridge");
    }
    if let Some(home) = std::env::var_os("HOME").filter(|v| !v.is_empty()) {
        return PathBuf::from(home)
            .join(".local")
            .join("share")
            .join("modbridge");
    }
    std::env::temp_dir().join("modbridge")
}
