//! Detecção e instalação (com consentimento) do driver ViGEmBus — CONTRACTS §9.
//!
//! * [`detect`]: serviço `ViGEmBus` registrado (SCM, com o registro como alternativa) e em
//!   execução, versão do arquivo do driver (`ImagePath`) ≥ 1.17 e, como teste definitivo, uma
//!   conexão com `vigem-client`.
//! * [`run_setup`]: implementa `modbridge setup gamepad`: detecta; se faltar, pergunta (a menos
//!   de `assume_yes`), baixa o instalador oficial, confere SHA-256 e assinatura Authenticode
//!   ("Nefarius Software Solutions e.U."), executa com elevação (UAC) e detecta de novo.
//! * A decisão do usuário fica em `<home>/bridge.json` (`gamepad.decision`).

#![cfg_attr(not(windows), allow(dead_code))]

use std::path::{Path, PathBuf};
use std::time::SystemTime;

use serde_json::{Map, Value};

use crate::MediaError;

/// Nome do serviço do driver.
pub const SERVICE_NAME: &str = "ViGEmBus";
/// Versão mínima aceita do driver.
pub const MIN_VERSION: (u32, u32) = (1, 17);
/// Instalador oficial fixado.
pub const INSTALLER_URL: &str = "https://github.com/nefarius/ViGEmBus/releases/download/v1.22.0/ViGEmBus_1.22.0_x64_x86_arm64.exe";
/// Nome do arquivo baixado.
pub const INSTALLER_FILE: &str = "ViGEmBus_1.22.0_x64_x86_arm64.exe";
/// SHA-256 esperado do instalador.
pub const INSTALLER_SHA256: &str =
    "89220a7865076b342892f98865f3499fb7c4cfd673159e89d352c360fd014c6a";
/// Assinante Authenticode esperado.
pub const INSTALLER_SIGNER: &str = "Nefarius Software Solutions e.U.";
/// Dica mostrada quando o controle virtual fica desativado.
pub const SETUP_HINT: &str = "para instalar depois: `modbridge setup gamepad`";

/// Variável que aponta um instalador do ViGEmBus já disponível (o mesmo arquivo de [`INSTALLER_FILE`]).
pub const INSTALLER_ENV: &str = "MODBRIDGE_VIGEM_INSTALLER";

/// Onde procurar uma cópia do instalador que veio **com o ModBridge** (o `ModBridge.exe` leva o instalador oficial em
/// `drivers/`, ao lado da pasta `bridge/`), antes de baixar: a variável [`INSTALLER_ENV`], depois `drivers/` ao lado
/// do executável e na pasta acima dele. Só candidatos: quem usa confere o SHA-256 (e depois a assinatura).
pub fn bundled_installer_candidates(
    exe: Option<&Path>,
    explicit: Option<std::ffi::OsString>,
) -> Vec<std::path::PathBuf> {
    let mut out = Vec::new();
    if let Some(e) = explicit.filter(|v| !v.is_empty()) {
        out.push(std::path::PathBuf::from(e));
    }
    if let Some(dir) = exe.and_then(Path::parent) {
        out.push(dir.join("drivers").join(INSTALLER_FILE));
        if let Some(up) = dir.parent() {
            out.push(up.join("drivers").join(INSTALLER_FILE));
        }
    }
    out
}

/// Resultado da detecção do driver.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct DriverStatus {
    /// Serviço `ViGEmBus` registrado.
    pub installed: bool,
    /// Serviço em execução (ou conexão com o driver bem-sucedida).
    pub running: bool,
    /// Versão do arquivo do driver (`a.b.c.d`), se lida.
    pub version: Option<String>,
    /// Motivo de indisponibilidade; vazio quando o driver está pronto.
    pub reason: String,
}

impl DriverStatus {
    /// `true` se o controle virtual pode ser usado.
    pub fn is_ready(&self) -> bool {
        self.installed && self.running && self.reason.is_empty()
    }
}

/// Decisão do usuário sobre instalar o driver.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum GamepadDecision {
    Accepted,
    Declined,
}

impl GamepadDecision {
    fn as_str(self) -> &'static str {
        match self {
            GamepadDecision::Accepted => "accepted",
            GamepadDecision::Declined => "declined",
        }
    }
}

/// Caminho de `bridge.json` dentro do diretório de dados.
pub fn bridge_json_path(home_dir: &Path) -> PathBuf {
    home_dir.join("bridge.json")
}

/// Lê `gamepad.decision` de `<home>/bridge.json` (None se ausente ou ilegível).
pub fn read_decision(home_dir: &Path) -> Option<GamepadDecision> {
    let text = std::fs::read_to_string(bridge_json_path(home_dir)).ok()?;
    let v: Value = serde_json::from_str(&text).ok()?;
    match v.get("gamepad")?.get("decision")?.as_str()? {
        "accepted" => Some(GamepadDecision::Accepted),
        "declined" => Some(GamepadDecision::Declined),
        _ => None,
    }
}

/// Grava `{"gamepad":{"decision":..,"updated_at":..}}` em `<home>/bridge.json`, preservando as
/// demais chaves. A escrita é atômica (arquivo temporário + rename).
pub fn save_decision(home_dir: &Path, decision: GamepadDecision) -> std::io::Result<()> {
    std::fs::create_dir_all(home_dir)?;
    let path = bridge_json_path(home_dir);
    let mut root: Map<String, Value> = std::fs::read_to_string(&path)
        .ok()
        .and_then(|t| serde_json::from_str::<Value>(&t).ok())
        .and_then(|v| match v {
            Value::Object(m) => Some(m),
            _ => None,
        })
        .unwrap_or_default();
    let mut gamepad = match root.remove("gamepad") {
        Some(Value::Object(m)) => m,
        _ => Map::new(),
    };
    gamepad.insert("decision".into(), Value::String(decision.as_str().into()));
    gamepad.insert(
        "updated_at".into(),
        Value::String(crate::util::rfc3339_utc(SystemTime::now())),
    );
    root.insert("gamepad".into(), Value::Object(gamepad));
    let text = serde_json::to_string_pretty(&Value::Object(root)).map_err(std::io::Error::other)?;
    let tmp = path.with_extension("json.tmp");
    std::fs::write(&tmp, text.as_bytes())?;
    std::fs::rename(&tmp, &path)
}

/// Interpreta a resposta do prompt ("s", "sim", "y", "yes" = aceitar).
pub(crate) fn parse_yes(answer: &str) -> bool {
    matches!(
        answer.trim().to_lowercase().as_str(),
        "s" | "sim" | "y" | "yes"
    )
}

/// `true` se stdin é um console interativo.
pub(crate) fn stdin_is_terminal() -> bool {
    use std::io::IsTerminal;
    std::io::stdin().is_terminal()
}

/// Pergunta no console se deve instalar. `None` = sem resposta (EOF, erro ou 5 min sem resposta).
pub(crate) async fn ask_install() -> Option<bool> {
    let read = tokio::task::spawn_blocking(|| {
        use std::io::Write;
        eprint!("Instalar o driver ViGEmBus para o controle virtual? [s/N] ");
        let _ = std::io::stderr().flush();
        let mut line = String::new();
        match std::io::stdin().read_line(&mut line) {
            Ok(0) | Err(_) => None,
            Ok(_) => Some(parse_yes(&line)),
        }
    });
    match tokio::time::timeout(std::time::Duration::from_secs(300), read).await {
        Ok(Ok(answer)) => answer,
        _ => None,
    }
}

/// Converte `a.b.c.d` em (a, b).
pub(crate) fn parse_major_minor(version: &str) -> Option<(u32, u32)> {
    let mut it = version.split('.');
    let major = it.next()?.trim().parse().ok()?;
    let minor = it.next().unwrap_or("0").trim().parse().ok()?;
    Some((major, minor))
}

/// Traduz o `ImagePath` de um serviço para um caminho Win32.
/// Trata `\SystemRoot\`, `%SystemRoot%`, `\??\` e caminhos relativos a `System32`.
pub(crate) fn resolve_image_path(raw: &str, system_root: &str) -> PathBuf {
    let mut p = raw.trim().trim_matches('"').to_string();
    let lower = p.to_ascii_lowercase();
    if lower.starts_with("\\??\\") {
        p = p[4..].to_string();
    } else if lower.starts_with("\\systemroot\\") {
        p = format!(
            "{}\\{}",
            system_root.trim_end_matches('\\'),
            &p["\\SystemRoot\\".len()..]
        );
    } else if lower.starts_with("%systemroot%") {
        p = format!(
            "{}{}",
            system_root.trim_end_matches('\\'),
            &p["%SystemRoot%".len()..]
        );
    } else if lower.starts_with("system32\\") || lower.starts_with("syswow64\\") {
        p = format!("{}\\{}", system_root.trim_end_matches('\\'), p);
    }
    PathBuf::from(p)
}

/// Monta o motivo de indisponibilidade a partir dos fatos coletados.
pub(crate) fn compute_reason(
    installed: bool,
    running: bool,
    version: Option<&str>,
    connect_error: Option<&str>,
) -> String {
    if !installed {
        return "driver ViGEmBus não instalado".to_string();
    }
    if !running {
        return "serviço ViGEmBus instalado, mas não está em execução".to_string();
    }
    if let Some(v) = version {
        if let Some(mm) = parse_major_minor(v) {
            if mm < MIN_VERSION {
                return format!(
                    "driver ViGEmBus {v} é antigo demais (mínimo {}.{})",
                    MIN_VERSION.0, MIN_VERSION.1
                );
            }
        }
    }
    if let Some(e) = connect_error {
        return format!("não foi possível conectar ao driver ViGEmBus: {e}");
    }
    String::new()
}

/// Detecta o driver ViGEmBus (operação bloqueante, rápida).
pub fn detect() -> DriverStatus {
    #[cfg(windows)]
    {
        win::detect()
    }
    #[cfg(not(windows))]
    {
        DriverStatus {
            installed: false,
            running: false,
            version: None,
            reason: "o ViGEmBus só existe no Windows".to_string(),
        }
    }
}

/// Implementa `modbridge setup gamepad`: detecta, pergunta (a menos de `assume_yes`), baixa,
/// confere, instala com elevação e detecta de novo. Grava a decisão em `bridge.json`.
/// Retorna a versão do driver.
pub async fn run_setup(home_dir: &Path, assume_yes: bool) -> Result<String, MediaError> {
    #[cfg(not(windows))]
    {
        let _ = (home_dir, assume_yes);
        Err(MediaError::Unsupported(
            "o controle virtual (ViGEmBus) só existe no Windows".to_string(),
        ))
    }
    #[cfg(windows)]
    {
        let status = tokio::task::spawn_blocking(detect).await?;
        if status.is_ready() {
            if let Err(e) = save_decision(home_dir, GamepadDecision::Accepted) {
                tracing::warn!(error = %e, "não foi possível gravar bridge.json");
            }
            let v = status.version.unwrap_or_else(|| "desconhecida".to_string());
            tracing::info!(version = %v, "driver ViGEmBus já instalado e funcionando");
            return Ok(v);
        }
        tracing::info!(reason = %status.reason, "driver ViGEmBus indisponível");
        if !assume_yes {
            if !stdin_is_terminal() {
                return Err(MediaError::failed(
                    "sem console interativo para confirmar a instalação; use \
                     `modbridge setup gamepad --yes`",
                ));
            }
            match ask_install().await {
                Some(true) => {}
                Some(false) => {
                    if let Err(e) = save_decision(home_dir, GamepadDecision::Declined) {
                        tracing::warn!(error = %e, "não foi possível gravar bridge.json");
                    }
                    return Err(MediaError::failed(
                        "instalação do ViGEmBus recusada pelo usuário",
                    ));
                }
                None => return Err(MediaError::failed("sem resposta à pergunta de instalação")),
            }
        }
        if let Err(e) = save_decision(home_dir, GamepadDecision::Accepted) {
            tracing::warn!(error = %e, "não foi possível gravar bridge.json");
        }
        install(home_dir).await
    }
}

/// Baixa, confere e instala (o consentimento já foi dado). Retorna a versão instalada.
#[cfg(windows)]
pub(crate) async fn install(home_dir: &Path) -> Result<String, MediaError> {
    let dir = home_dir.join("downloads");
    let path = dir.join(INSTALLER_FILE);
    let dir2 = dir.clone();
    let path2 = path.clone();
    crate::util::run_on_thread("mb-vigem-download", move || {
        win::fetch_installer(&dir2, &path2)
    })
    .await??;

    let path3 = path.clone();
    let signer = tokio::task::spawn_blocking(move || win::verify_signature(&path3)).await??;
    tracing::info!(%signer, "assinatura do instalador do ViGEmBus conferida");

    tracing::info!("executando o instalador do ViGEmBus com elevação (UAC)");
    let path4 = path.clone();
    let exit_code =
        crate::util::run_on_thread("mb-vigem-install", move || win::run_elevated(&path4)).await??;
    match exit_code {
        0 => tracing::info!("instalador do ViGEmBus terminou com sucesso"),
        3010 | 1641 => tracing::warn!(
            exit_code,
            "instalador do ViGEmBus pediu reinicialização do Windows"
        ),
        1602 | 1223 => {
            return Err(MediaError::failed(
                "instalação do ViGEmBus cancelada pelo usuário",
            ));
        }
        other => tracing::warn!(
            exit_code = other,
            "instalador do ViGEmBus terminou com código"
        ),
    }

    // O serviço pode levar alguns segundos para subir.
    let mut last = DriverStatus::default();
    for _ in 0..15 {
        last = tokio::task::spawn_blocking(detect).await?;
        if last.is_ready() {
            let v = last
                .version
                .clone()
                .unwrap_or_else(|| "desconhecida".to_string());
            tracing::info!(version = %v, "driver ViGEmBus instalado");
            return Ok(v);
        }
        tokio::time::sleep(std::time::Duration::from_secs(1)).await;
    }
    Err(MediaError::failed(format!(
        "o instalador terminou (código {exit_code}), mas o driver continua indisponível: {}",
        last.reason
    )))
}

/// Confere o SHA-256 de um arquivo (hex minúsculo).
pub(crate) fn sha256_file(path: &Path) -> std::io::Result<String> {
    use sha2::{Digest, Sha256};
    use std::io::Read;
    let mut f = std::fs::File::open(path)?;
    let mut hasher = Sha256::new();
    let mut buf = vec![0u8; 64 * 1024];
    loop {
        let n = f.read(&mut buf)?;
        if n == 0 {
            break;
        }
        hasher.update(&buf[..n]);
    }
    let digest = hasher.finalize();
    let bytes: &[u8] = &digest;
    let mut hex = String::with_capacity(64);
    for b in bytes {
        hex.push_str(&format!("{b:02x}"));
    }
    Ok(hex)
}

#[cfg(windows)]
mod win {
    use std::path::{Path, PathBuf};

    use windows::Win32::Foundation::{
        CloseHandle, ERROR_CANCELLED, ERROR_SERVICE_DOES_NOT_EXIST, HANDLE, HWND,
    };
    use windows::Win32::Security::Cryptography::{
        CERT_NAME_SIMPLE_DISPLAY_TYPE, CertGetNameStringW,
    };
    use windows::Win32::Security::WinTrust::{
        WINTRUST_ACTION_GENERIC_VERIFY_V2, WINTRUST_DATA, WINTRUST_DATA_0, WINTRUST_FILE_INFO,
        WTD_CHOICE_FILE, WTD_REVOKE_NONE, WTD_STATEACTION_CLOSE, WTD_STATEACTION_VERIFY,
        WTD_UI_NONE, WTHelperGetProvCertFromChain, WTHelperGetProvSignerFromChain,
        WTHelperProvDataFromStateData, WinVerifyTrust,
    };
    use windows::Win32::Storage::FileSystem::{
        GetFileVersionInfoSizeW, GetFileVersionInfoW, VS_FIXEDFILEINFO, VerQueryValueW,
    };
    use windows::Win32::System::Com::IBindStatusCallback;
    use windows::Win32::System::Com::Urlmon::URLDownloadToFileW;
    use windows::Win32::System::Registry::{
        HKEY, HKEY_LOCAL_MACHINE, KEY_READ, REG_ROUTINE_FLAGS, RRF_NOEXPAND, RRF_RT_REG_EXPAND_SZ,
        RRF_RT_REG_SZ, RegCloseKey, RegGetValueW, RegOpenKeyExW,
    };
    use windows::Win32::System::Services::{
        CloseServiceHandle, OpenSCManagerW, OpenServiceW, QueryServiceStatus, SC_MANAGER_CONNECT,
        SERVICE_QUERY_STATUS, SERVICE_RUNNING, SERVICE_STATUS,
    };
    use windows::Win32::System::Threading::{GetExitCodeProcess, WaitForSingleObject};
    use windows::Win32::UI::Shell::{
        SEE_MASK_NOASYNC, SEE_MASK_NOCLOSEPROCESS, SHELLEXECUTEINFOW, ShellExecuteExW,
    };
    use windows::Win32::UI::WindowsAndMessaging::SW_SHOWNORMAL;
    use windows::core::{IUnknown, PCWSTR};

    use super::{
        DriverStatus, INSTALLER_SHA256, INSTALLER_SIGNER, INSTALLER_URL, SERVICE_NAME,
        compute_reason, resolve_image_path, sha256_file,
    };
    use crate::MediaError;
    use crate::util::{ComGuard, from_wide, to_wide, to_wide_os};

    const SERVICE_KEY: &str = "SYSTEM\\CurrentControlSet\\Services\\ViGEmBus";

    /// Consulta o SCM: Ok(Some(rodando)) se o serviço existe, Ok(None) se não existe.
    fn scm_query() -> Result<Option<bool>, String> {
        // SAFETY: chamadas SCM com strings UTF-16 terminadas em zero vivas durante as chamadas;
        // todos os handles abertos são fechados antes de retornar.
        unsafe {
            let scm = OpenSCManagerW(PCWSTR::null(), PCWSTR::null(), SC_MANAGER_CONNECT)
                .map_err(|e| format!("OpenSCManagerW: {e}"))?;
            let name = to_wide(SERVICE_NAME);
            let result = match OpenServiceW(scm, PCWSTR(name.as_ptr()), SERVICE_QUERY_STATUS) {
                Ok(svc) => {
                    let mut st = SERVICE_STATUS::default();
                    let r = QueryServiceStatus(svc, &mut st);
                    let _ = CloseServiceHandle(svc);
                    match r {
                        Ok(()) => Ok(Some(st.dwCurrentState == SERVICE_RUNNING)),
                        Err(e) => Err(format!("QueryServiceStatus: {e}")),
                    }
                }
                Err(e) if e.code() == ERROR_SERVICE_DOES_NOT_EXIST.to_hresult() => Ok(None),
                Err(e) => Err(format!("OpenServiceW: {e}")),
            };
            let _ = CloseServiceHandle(scm);
            result
        }
    }

    fn registry_key_exists() -> bool {
        let key = to_wide(SERVICE_KEY);
        let mut hkey = HKEY::default();
        // SAFETY: string válida; HKEY de saída local, fechado se aberto.
        unsafe {
            let r = RegOpenKeyExW(
                HKEY_LOCAL_MACHINE,
                PCWSTR(key.as_ptr()),
                None,
                KEY_READ,
                &mut hkey,
            );
            if r.0 == 0 {
                let _ = RegCloseKey(hkey);
                true
            } else {
                false
            }
        }
    }

    /// Lê um valor REG_SZ/REG_EXPAND_SZ (sem expandir) de HKLM.
    fn read_reg_string(subkey: &str, value: &str) -> Option<String> {
        let k = to_wide(subkey);
        let v = to_wide(value);
        let flags = REG_ROUTINE_FLAGS(RRF_RT_REG_SZ.0 | RRF_RT_REG_EXPAND_SZ.0 | RRF_NOEXPAND.0);
        let mut size: u32 = 0;
        // SAFETY: primeira chamada só mede (sem buffer); strings válidas.
        let r = unsafe {
            RegGetValueW(
                HKEY_LOCAL_MACHINE,
                PCWSTR(k.as_ptr()),
                PCWSTR(v.as_ptr()),
                flags,
                None,
                None,
                Some(&mut size as *mut u32),
            )
        };
        if r.0 != 0 || size == 0 {
            return None;
        }
        let mut buf = vec![0u16; (size as usize).div_ceil(2) + 1];
        let mut size2 = (buf.len() * 2) as u32;
        // SAFETY: buffer de `size2` bytes.
        let r = unsafe {
            RegGetValueW(
                HKEY_LOCAL_MACHINE,
                PCWSTR(k.as_ptr()),
                PCWSTR(v.as_ptr()),
                flags,
                None,
                Some(buf.as_mut_ptr().cast::<core::ffi::c_void>()),
                Some(&mut size2 as *mut u32),
            )
        };
        if r.0 != 0 {
            return None;
        }
        Some(from_wide(&buf))
    }

    fn system_root() -> String {
        std::env::var("SystemRoot")
            .or_else(|_| std::env::var("windir"))
            .unwrap_or_else(|_| "C:\\Windows".to_string())
    }

    fn driver_path() -> PathBuf {
        let root = system_root();
        match read_reg_string(SERVICE_KEY, "ImagePath") {
            Some(raw) if !raw.trim().is_empty() => resolve_image_path(&raw, &root),
            _ => PathBuf::from(format!("{root}\\System32\\drivers\\ViGEmBus.sys")),
        }
    }

    /// Versão (`a.b.c.d`) do arquivo, via VS_FIXEDFILEINFO.
    pub(super) fn file_version(path: &Path) -> Option<String> {
        let w = to_wide_os(path.as_os_str());
        // SAFETY: caminho UTF-16 válido; o buffer recebe exatamente `size` bytes; o ponteiro
        // devolvido por VerQueryValueW aponta para dentro de `buf`, que vive até o fim.
        unsafe {
            let size = GetFileVersionInfoSizeW(PCWSTR(w.as_ptr()), None);
            if size == 0 {
                return None;
            }
            let mut buf = vec![0u8; size as usize];
            GetFileVersionInfoW(
                PCWSTR(w.as_ptr()),
                None,
                size,
                buf.as_mut_ptr().cast::<core::ffi::c_void>(),
            )
            .ok()?;
            let root = to_wide("\\");
            let mut ptr: *mut core::ffi::c_void = std::ptr::null_mut();
            let mut len: u32 = 0;
            let ok = VerQueryValueW(
                buf.as_ptr().cast::<core::ffi::c_void>(),
                PCWSTR(root.as_ptr()),
                &mut ptr,
                &mut len,
            );
            if !ok.as_bool()
                || ptr.is_null()
                || (len as usize) < std::mem::size_of::<VS_FIXEDFILEINFO>()
            {
                return None;
            }
            let info = std::ptr::read_unaligned(ptr.cast::<VS_FIXEDFILEINFO>());
            let ms = info.dwFileVersionMS;
            let ls = info.dwFileVersionLS;
            Some(format!(
                "{}.{}.{}.{}",
                ms >> 16,
                ms & 0xFFFF,
                ls >> 16,
                ls & 0xFFFF
            ))
        }
    }

    pub(super) fn detect() -> DriverStatus {
        let mut st = DriverStatus::default();
        match scm_query() {
            Ok(Some(running)) => {
                st.installed = true;
                st.running = running;
            }
            Ok(None) => {}
            Err(e) => {
                tracing::debug!(error = %e, "consulta ao SCM falhou; usando o registro");
                st.installed = registry_key_exists();
            }
        }
        if st.installed {
            st.version = file_version(&driver_path());
        }
        // Teste definitivo.
        let connect_error = match vigem_client::Client::connect() {
            Ok(_client) => {
                st.installed = true;
                st.running = true;
                None
            }
            Err(e) => Some(e.to_string()),
        };
        st.reason = compute_reason(
            st.installed,
            st.running,
            st.version.as_deref(),
            connect_error.as_deref(),
        );
        tracing::debug!(?st, "detecção do ViGEmBus");
        st
    }

    /// Baixa o instalador (se ainda não houver uma cópia íntegra) e confere o SHA-256.
    pub(super) fn fetch_installer(dir: &Path, path: &Path) -> Result<(), MediaError> {
        std::fs::create_dir_all(dir).map_err(|e| {
            MediaError::failed(format!("não foi possível criar {}: {e}", dir.display()))
        })?;
        if path.exists() {
            if let Ok(h) = sha256_file(path) {
                if h == INSTALLER_SHA256 {
                    tracing::info!(path = %path.display(), "instalador do ViGEmBus já baixado");
                    return Ok(());
                }
            }
            let _ = std::fs::remove_file(path);
        }

        // Cópia que veio com o ModBridge (instala sem internet): mesma conferência de SHA-256 do download.
        let exe = std::env::current_exe().ok();
        for candidate in super::bundled_installer_candidates(
            exe.as_deref(),
            std::env::var_os(super::INSTALLER_ENV),
        ) {
            if !candidate.is_file() {
                continue;
            }
            match sha256_file(&candidate) {
                Ok(h) if h == INSTALLER_SHA256 => {
                    std::fs::copy(&candidate, path).map_err(|e| {
                        MediaError::failed(format!(
                            "não foi possível copiar o instalador de {}: {e}",
                            candidate.display()
                        ))
                    })?;
                    tracing::info!(from = %candidate.display(), "instalador do ViGEmBus do pacote do ModBridge (sem download)");
                    return Ok(());
                }
                Ok(h) => tracing::warn!(
                    path = %candidate.display(),
                    got = %h,
                    "instalador do ViGEmBus do pacote com SHA-256 diferente; ignorado"
                ),
                Err(e) => {
                    tracing::warn!(path = %candidate.display(), error = %e, "não deu para ler o instalador do pacote")
                }
            }
        }

        let part = path.with_extension("exe.part");
        let _ = std::fs::remove_file(&part);
        tracing::info!(url = INSTALLER_URL, "baixando o instalador do ViGEmBus");
        download(INSTALLER_URL, &part)?;
        let hash = sha256_file(&part)
            .map_err(|e| MediaError::failed(format!("não foi possível ler o download: {e}")))?;
        if hash != INSTALLER_SHA256 {
            let _ = std::fs::remove_file(&part);
            return Err(MediaError::failed(format!(
                "SHA-256 do instalador não confere (esperado {INSTALLER_SHA256}, obtido {hash})"
            )));
        }
        std::fs::rename(&part, path).map_err(|e| {
            MediaError::failed(format!("não foi possível mover o instalador baixado: {e}"))
        })?;
        Ok(())
    }

    /// Download via URLMon (WinINet: HTTPS, redirecionamentos e proxy do sistema); se falhar,
    /// tenta o `curl.exe` que acompanha o Windows 10+.
    fn download(url: &str, dest: &Path) -> Result<(), MediaError> {
        let urlmon_err = {
            let _com = ComGuard::sta();
            let wurl = to_wide(url);
            let wdest = to_wide_os(dest.as_os_str());
            // SAFETY: strings UTF-16 terminadas em zero vivas durante a chamada síncrona.
            match unsafe {
                URLDownloadToFileW(
                    None::<&IUnknown>,
                    PCWSTR(wurl.as_ptr()),
                    PCWSTR(wdest.as_ptr()),
                    0,
                    None::<&IBindStatusCallback>,
                )
            } {
                Ok(()) => return Ok(()),
                Err(e) => e.to_string(),
            }
        };
        tracing::warn!(error = %urlmon_err, "URLDownloadToFileW falhou; tentando curl.exe");
        let curl = PathBuf::from(system_root())
            .join("System32")
            .join("curl.exe");
        let out = std::process::Command::new(curl)
            .args(["-L", "--fail", "-sS", "--retry", "2", "-o"])
            .arg(dest)
            .arg(url)
            .output()
            .map_err(|e| {
                MediaError::failed(format!(
                    "download falhou (URLMon: {urlmon_err}; curl indisponível: {e})"
                ))
            })?;
        if out.status.success() && dest.exists() {
            Ok(())
        } else {
            Err(MediaError::failed(format!(
                "download falhou (URLMon: {urlmon_err}; curl: {})",
                String::from_utf8_lossy(&out.stderr).trim()
            )))
        }
    }

    /// Nome simples (CN) do primeiro assinante, a partir do estado do WinVerifyTrust.
    ///
    /// # Safety
    /// `state` precisa ser o `hWVTStateData` de um WinVerifyTrust com
    /// `WTD_STATEACTION_VERIFY` ainda não fechado.
    unsafe fn signer_name(state: HANDLE) -> Option<String> {
        // SAFETY: garantido pelo chamador; cada ponteiro é conferido antes do uso e todos
        // pertencem ao estado do WinVerifyTrust, válido até o WTD_STATEACTION_CLOSE.
        unsafe {
            let prov = WTHelperProvDataFromStateData(state);
            if prov.is_null() {
                return None;
            }
            let sgnr = WTHelperGetProvSignerFromChain(prov, 0, false, 0);
            if sgnr.is_null() {
                return None;
            }
            let cert = WTHelperGetProvCertFromChain(sgnr, 0);
            if cert.is_null() || (*cert).pCert.is_null() {
                return None;
            }
            let ctx = (*cert).pCert;
            let len = CertGetNameStringW(ctx, CERT_NAME_SIMPLE_DISPLAY_TYPE, 0, None, None);
            if len <= 1 {
                return None;
            }
            let mut buf = vec![0u16; len as usize];
            CertGetNameStringW(ctx, CERT_NAME_SIMPLE_DISPLAY_TYPE, 0, None, Some(&mut buf));
            Some(from_wide(&buf))
        }
    }

    /// Verifica a assinatura Authenticode (cadeia confiável) e o assinante esperado.
    pub(super) fn verify_signature(path: &Path) -> Result<String, MediaError> {
        let wpath = to_wide_os(path.as_os_str());
        let mut file_info = WINTRUST_FILE_INFO {
            cbStruct: std::mem::size_of::<WINTRUST_FILE_INFO>() as u32,
            pcwszFilePath: PCWSTR(wpath.as_ptr()),
            hFile: HANDLE::default(),
            pgKnownSubject: std::ptr::null_mut(),
        };
        let mut data = WINTRUST_DATA {
            cbStruct: std::mem::size_of::<WINTRUST_DATA>() as u32,
            dwUIChoice: WTD_UI_NONE,
            fdwRevocationChecks: WTD_REVOKE_NONE,
            dwUnionChoice: WTD_CHOICE_FILE,
            Anonymous: WINTRUST_DATA_0 {
                pFile: &mut file_info as *mut WINTRUST_FILE_INFO,
            },
            dwStateAction: WTD_STATEACTION_VERIFY,
            ..Default::default()
        };
        let mut action = WINTRUST_ACTION_GENERIC_VERIFY_V2;
        // SAFETY: estruturas inicializadas conforme a documentação e vivas durante as chamadas;
        // o estado aberto por VERIFY é sempre fechado com CLOSE.
        let (status, signer) = unsafe {
            let status = WinVerifyTrust(
                HWND::default(),
                &mut action,
                (&mut data as *mut WINTRUST_DATA).cast::<core::ffi::c_void>(),
            );
            let signer = if status == 0 {
                signer_name(data.hWVTStateData)
            } else {
                None
            };
            data.dwStateAction = WTD_STATEACTION_CLOSE;
            let _ = WinVerifyTrust(
                HWND::default(),
                &mut action,
                (&mut data as *mut WINTRUST_DATA).cast::<core::ffi::c_void>(),
            );
            (status, signer)
        };
        if status != 0 {
            return Err(MediaError::failed(format!(
                "assinatura Authenticode do instalador inválida (WinVerifyTrust 0x{:08X})",
                status as u32
            )));
        }
        match signer {
            Some(name) if name.contains(INSTALLER_SIGNER) => Ok(name),
            Some(name) => Err(MediaError::failed(format!(
                "instalador assinado por \"{name}\", esperado \"{INSTALLER_SIGNER}\""
            ))),
            None => Err(MediaError::failed(
                "não foi possível ler o assinante do instalador",
            )),
        }
    }

    /// Executa o instalador com o verbo `runas` (UAC), espera terminar e devolve o código de saída.
    pub(super) fn run_elevated(path: &Path) -> Result<u32, MediaError> {
        let _com = ComGuard::sta();
        let file = to_wide_os(path.as_os_str());
        let verb = to_wide("runas");
        let dir = path.parent().map(|p| to_wide_os(p.as_os_str()));
        let mut info = SHELLEXECUTEINFOW {
            cbSize: std::mem::size_of::<SHELLEXECUTEINFOW>() as u32,
            fMask: SEE_MASK_NOCLOSEPROCESS | SEE_MASK_NOASYNC,
            lpVerb: PCWSTR(verb.as_ptr()),
            lpFile: PCWSTR(file.as_ptr()),
            lpDirectory: dir.as_ref().map_or(PCWSTR::null(), |d| PCWSTR(d.as_ptr())),
            nShow: SW_SHOWNORMAL.0,
            ..Default::default()
        };
        // SAFETY: estrutura inicializada com cbSize; strings vivas durante a chamada.
        if let Err(e) = unsafe { ShellExecuteExW(&mut info) } {
            if e.code() == ERROR_CANCELLED.to_hresult() {
                return Err(MediaError::failed(
                    "usuário cancelou a elevação (UAC); o driver ViGEmBus não foi instalado",
                ));
            }
            return Err(MediaError::failed(format!(
                "não foi possível executar o instalador: {e}"
            )));
        }
        if info.hProcess.is_invalid() {
            return Err(MediaError::failed(
                "o instalador foi iniciado sem handle de processo; confira a instalação manualmente",
            ));
        }
        let mut code: u32 = 0;
        // SAFETY: hProcess válido (SEE_MASK_NOCLOSEPROCESS), fechado ao final.
        unsafe {
            let _ = WaitForSingleObject(info.hProcess, u32::MAX);
            let r = GetExitCodeProcess(info.hProcess, &mut code);
            let _ = CloseHandle(info.hProcess);
            r.map_err(|e| MediaError::failed(format!("GetExitCodeProcess: {e}")))?;
        }
        Ok(code)
    }
}

#[cfg(test)]
mod tests {
    #[test]
    fn bundled_installer_candidates_cover_env_and_drivers_folders() {
        let exe = std::path::Path::new("C:/pacote/bridge/modbridge-bridge.exe");
        let c = super::bundled_installer_candidates(Some(exe), Some("D:/x/vigem.exe".into()));
        assert_eq!(c[0], std::path::PathBuf::from("D:/x/vigem.exe"));
        assert_eq!(
            c[1],
            std::path::Path::new("C:/pacote/bridge")
                .join("drivers")
                .join(super::INSTALLER_FILE)
        );
        assert_eq!(
            c[2],
            std::path::Path::new("C:/pacote")
                .join("drivers")
                .join(super::INSTALLER_FILE)
        );
        let none = super::bundled_installer_candidates(None, Some("".into()));
        assert!(none.is_empty());
    }

    use super::*;

    fn temp_home(tag: &str) -> PathBuf {
        let dir = std::env::temp_dir().join(format!(
            "mb-media-test-{tag}-{}-{}",
            std::process::id(),
            crate::util::now_unix_us()
        ));
        let _ = std::fs::remove_dir_all(&dir);
        dir
    }

    #[test]
    fn decision_roundtrip_preserves_other_keys() {
        let home = temp_home("decision");
        assert_eq!(read_decision(&home), None);
        std::fs::create_dir_all(&home).unwrap();
        std::fs::write(
            bridge_json_path(&home),
            r#"{"outra":{"x":1},"gamepad":{"extra":true}}"#,
        )
        .unwrap();
        save_decision(&home, GamepadDecision::Declined).unwrap();
        assert_eq!(read_decision(&home), Some(GamepadDecision::Declined));
        save_decision(&home, GamepadDecision::Accepted).unwrap();
        assert_eq!(read_decision(&home), Some(GamepadDecision::Accepted));
        let v: Value =
            serde_json::from_str(&std::fs::read_to_string(bridge_json_path(&home)).unwrap())
                .unwrap();
        assert_eq!(v["outra"]["x"], 1);
        assert_eq!(v["gamepad"]["extra"], true);
        assert_eq!(v["gamepad"]["decision"], "accepted");
        assert!(v["gamepad"]["updated_at"].as_str().unwrap().ends_with('Z'));
        let _ = std::fs::remove_dir_all(&home);
    }

    #[test]
    fn decision_survives_garbage_file() {
        let home = temp_home("garbage");
        std::fs::create_dir_all(&home).unwrap();
        std::fs::write(bridge_json_path(&home), "não é json").unwrap();
        assert_eq!(read_decision(&home), None);
        save_decision(&home, GamepadDecision::Accepted).unwrap();
        assert_eq!(read_decision(&home), Some(GamepadDecision::Accepted));
        let _ = std::fs::remove_dir_all(&home);
    }

    #[test]
    fn yes_answers() {
        assert!(parse_yes("s\n"));
        assert!(parse_yes(" SIM "));
        assert!(parse_yes("y"));
        assert!(parse_yes("Yes"));
        assert!(!parse_yes(""));
        assert!(!parse_yes("n"));
        assert!(!parse_yes("não"));
    }

    #[test]
    fn versions_and_reasons() {
        assert_eq!(parse_major_minor("1.22.0.0"), Some((1, 22)));
        assert_eq!(parse_major_minor("1.17"), Some((1, 17)));
        assert_eq!(parse_major_minor("x"), None);
        assert!(compute_reason(true, true, Some("1.22.0.0"), None).is_empty());
        assert!(compute_reason(true, true, None, None).is_empty());
        assert!(compute_reason(true, true, Some("1.16.116.0"), None).contains("antigo"));
        assert!(compute_reason(false, false, None, None).contains("não instalado"));
        assert!(compute_reason(true, false, None, None).contains("não está em execução"));
        assert!(
            compute_reason(true, true, Some("1.22.0.0"), Some("bus not found"))
                .contains("conectar")
        );
    }

    #[test]
    fn image_paths() {
        let root = "C:\\Windows";
        assert_eq!(
            resolve_image_path("\\SystemRoot\\System32\\drivers\\ViGEmBus.sys", root),
            PathBuf::from("C:\\Windows\\System32\\drivers\\ViGEmBus.sys")
        );
        assert_eq!(
            resolve_image_path("\\??\\C:\\Windows\\System32\\drivers\\ViGEmBus.sys", root),
            PathBuf::from("C:\\Windows\\System32\\drivers\\ViGEmBus.sys")
        );
        assert_eq!(
            resolve_image_path("System32\\drivers\\ViGEmBus.sys", root),
            PathBuf::from("C:\\Windows\\System32\\drivers\\ViGEmBus.sys")
        );
        assert_eq!(
            resolve_image_path("%SystemRoot%\\System32\\drivers\\ViGEmBus.sys", root),
            PathBuf::from("C:\\Windows\\System32\\drivers\\ViGEmBus.sys")
        );
    }

    #[test]
    fn sha256_of_known_content() {
        let home = temp_home("sha");
        std::fs::create_dir_all(&home).unwrap();
        let f = home.join("abc.txt");
        std::fs::write(&f, b"abc").unwrap();
        assert_eq!(
            sha256_file(&f).unwrap(),
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"
        );
        let _ = std::fs::remove_dir_all(&home);
    }
}
