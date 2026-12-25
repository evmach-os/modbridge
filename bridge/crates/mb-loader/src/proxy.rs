//! Proxy DLL própria.
//!
//! O jogo carrega DLLs do sistema procurando primeiro na pasta do executável. Uma DLL
//! nossa com o mesmo nome (ex.: `version.dll`) é carregada no lugar; ela:
//!
//! 1. carrega a DLL verdadeira de `%SystemRoot%\System32` com `LoadLibraryW`;
//! 2. repassa cada exportação para a original (`GetProcAddress` na primeira chamada,
//!    ou exportações encaminhadas no `.def`);
//! 3. no `DllMain(DLL_PROCESS_ATTACH)`, só agenda a inicialização (nada pesado sob o
//!    loader lock): uma thread própria carrega a DLL do ModBridge (shim + adaptador do
//!    jogo), que faz o pattern scan, instala os hooks e conecta ao bridge.
//!
//! Este módulo tem só os tipos e os dados (Rust puro, multiplataforma).
//!
//! TODO(fase-8, comum): crate `cdylib` da proxy com as exportações repassadas
//! (gerar o `.def` a partir de [`ProxyTarget::exports`]) e a thread de inicialização.
//! TODO(fase-8, comum): verificar assinatura/hash da DLL do ModBridge antes de carregar.

use std::path::{Path, PathBuf};

/// DLL do sistema imitada pela proxy.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum ProxyTarget {
    /// `version.dll` — poucas exportações, carregada por quase todo jogo.
    Version,
    /// `dxgi.dll` — carregada por jogos DirectX 11/12.
    Dxgi,
    /// `winmm.dll` — multimídia/timers.
    Winmm,
}

/// Exportações de `version.dll` (conjunto completo).
const VERSION_EXPORTS: &[&str] = &[
    "GetFileVersionInfoA",
    "GetFileVersionInfoByHandle",
    "GetFileVersionInfoExA",
    "GetFileVersionInfoExW",
    "GetFileVersionInfoSizeA",
    "GetFileVersionInfoSizeExA",
    "GetFileVersionInfoSizeExW",
    "GetFileVersionInfoSizeW",
    "GetFileVersionInfoW",
    "VerFindFileA",
    "VerFindFileW",
    "VerInstallFileA",
    "VerInstallFileW",
    "VerLanguageNameA",
    "VerLanguageNameW",
    "VerQueryValueA",
    "VerQueryValueW",
];

/// Exportações principais de `dxgi.dll`.
///
/// TODO(fase-8, comum): completar com as exportações internas usadas pelo runtime do
/// Direct3D (conferir com `dumpbin /exports` na versão alvo do Windows).
const DXGI_EXPORTS: &[&str] = &[
    "CreateDXGIFactory",
    "CreateDXGIFactory1",
    "CreateDXGIFactory2",
    "DXGIDeclareAdapterRemovalSupport",
    "DXGIGetDebugInterface1",
];

/// Exportações mais usadas de `winmm.dll`.
///
/// TODO(fase-8, comum): completar a lista (winmm tem ~180 exportações).
const WINMM_EXPORTS: &[&str] = &[
    "timeBeginPeriod",
    "timeEndPeriod",
    "timeGetDevCaps",
    "timeGetTime",
    "PlaySoundW",
    "waveOutGetNumDevs",
];

impl ProxyTarget {
    /// Todas as opções.
    pub const ALL: [ProxyTarget; 3] = [ProxyTarget::Version, ProxyTarget::Dxgi, ProxyTarget::Winmm];

    /// Nome do arquivo da DLL.
    pub fn dll_name(self) -> &'static str {
        match self {
            ProxyTarget::Version => "version.dll",
            ProxyTarget::Dxgi => "dxgi.dll",
            ProxyTarget::Winmm => "winmm.dll",
        }
    }

    /// Exportações que a proxy precisa repassar.
    pub fn exports(self) -> &'static [&'static str] {
        match self {
            ProxyTarget::Version => VERSION_EXPORTS,
            ProxyTarget::Dxgi => DXGI_EXPORTS,
            ProxyTarget::Winmm => WINMM_EXPORTS,
        }
    }

    /// Identifica pelo nome do arquivo (sem diferenciar maiúsculas).
    pub fn from_dll_name(name: &str) -> Option<Self> {
        Self::ALL
            .into_iter()
            .find(|t| t.dll_name().eq_ignore_ascii_case(name))
    }

    /// Caminho da DLL original em `System32` (`system_root` = `%SystemRoot%`).
    pub fn system_path(self, system_root: &Path) -> PathBuf {
        system_root.join("System32").join(self.dll_name())
    }

    /// Conteúdo de um `.def` com exportações encaminhadas para a DLL original
    /// (`Nome=C:\Windows\System32\version.Nome`). Usado ao gerar a proxy.
    pub fn forwarding_def(self, library_name: &str, system_root: &Path) -> String {
        let original = self.system_path(system_root);
        let stem = original.with_extension("");
        let mut def = format!("LIBRARY {library_name}\nEXPORTS\n");
        for export in self.exports() {
            def.push_str(&format!("    {export}={}.{export}\n", stem.display()));
        }
        def
    }
}

/// Plano de carregamento para um jogo.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ProxyPlan {
    /// DLL imitada.
    pub target: ProxyTarget,
    /// Nome da DLL do ModBridge carregada pela proxy (ex.: `modbridge_bg3.dll`).
    pub payload_dll: String,
    /// Pasta do executável do jogo, onde a proxy é copiada.
    pub game_dir: PathBuf,
}

impl ProxyPlan {
    /// Caminho onde a proxy deve ser instalada.
    pub fn install_path(&self) -> PathBuf {
        self.game_dir.join(self.target.dll_name())
    }

    /// Caminho da DLL do ModBridge ao lado da proxy.
    pub fn payload_path(&self) -> PathBuf {
        self.game_dir.join(&self.payload_dll)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn names_and_lookup() {
        assert_eq!(ProxyTarget::from_dll_name("VERSION.DLL"), Some(ProxyTarget::Version));
        assert_eq!(ProxyTarget::from_dll_name("d3d11.dll"), None);
        assert_eq!(ProxyTarget::Version.exports().len(), 17);
        for t in ProxyTarget::ALL {
            assert!(!t.exports().is_empty());
        }
    }

    #[test]
    fn def_forwards_every_export() {
        let def = ProxyTarget::Version.forwarding_def("version", Path::new("C:/Windows"));
        assert!(def.starts_with("LIBRARY version\nEXPORTS\n"));
        assert_eq!(def.lines().count(), 2 + 17);
        assert!(def.contains("VerQueryValueW="));
    }

    #[test]
    fn plan_paths() {
        let plan = ProxyPlan {
            target: ProxyTarget::Dxgi,
            payload_dll: "modbridge_cyberpunk.dll".into(),
            game_dir: PathBuf::from("game"),
        };
        assert!(plan.install_path().ends_with("dxgi.dll"));
        assert!(plan.payload_path().ends_with("modbridge_cyberpunk.dll"));
    }
}
