//! Log simples em arquivo, para as DLLs que rodam dentro do jogo.
//!
//! A proxy e a DLL do jogo escrevem no mesmo `modbridge.log`; cada linha é uma única escrita no fim do arquivo.
//! Se a pasta do jogo não aceitar escrita, o arquivo vai para `%LOCALAPPDATA%\ModBridge`. Falha de log nunca vira erro.

use std::fs::OpenOptions;
use std::io::Write;
use std::path::{Path, PathBuf};

use windows_sys::Win32::Foundation::SYSTEMTIME;
use windows_sys::Win32::System::Diagnostics::Debug::OutputDebugStringW;
use windows_sys::Win32::System::SystemInformation::GetLocalTime;

/// Nome do arquivo.
pub const FILE_NAME: &str = "modbridge.log";
/// Acima disto, o arquivo recomeça vazio na próxima abertura do jogo.
const MAX_SIZE: u64 = 1024 * 1024;

/// Log aberto por uma das DLLs.
#[derive(Debug, Clone)]
pub struct FileLog {
    path: Option<PathBuf>,
    who: &'static str,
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
        Self { path, who }
    }

    /// Esvazia o arquivo se ele tiver crescido demais. Só a proxy chama, antes de carregar o resto.
    pub fn trim(&self) {
        if let Some(path) = &self.path
            && std::fs::metadata(path).is_ok_and(|m| m.len() > MAX_SIZE)
        {
            let _ = std::fs::write(path, "");
        }
    }

    /// Escreve uma linha.
    pub fn line(&self, message: impl AsRef<str>) {
        let mut t = SYSTEMTIME::default();
        // SAFETY: preenche a estrutura passada.
        unsafe { GetLocalTime(&mut t) };
        let line = format!(
            "{:04}-{:02}-{:02} {:02}:{:02}:{:02}.{:03} [{}] {}\r\n",
            t.wYear,
            t.wMonth,
            t.wDay,
            t.wHour,
            t.wMinute,
            t.wSecond,
            t.wMilliseconds,
            self.who,
            message.as_ref()
        );
        if let Some(path) = &self.path
            && let Ok(mut file) = OpenOptions::new().append(true).open(path)
        {
            let _ = file.write_all(line.as_bytes());
        }
        let wide: Vec<u16> = line.encode_utf16().chain([0]).collect();
        // SAFETY: texto UTF-16 terminado em zero.
        unsafe { OutputDebugStringW(wide.as_ptr()) };
    }
}
