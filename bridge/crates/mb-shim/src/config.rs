//! Configuração do `mb_shim_create`: o JSON do shim, o `modbridge.toml` opcional e a variável `MODBRIDGE_GAMELINK`.
//!
//! Endereço do Game Link, do mais forte ao mais fraco: `address` do JSON → `MODBRIDGE_GAMELINK` →
//! `[link] address` do `modbridge.toml` → `127.0.0.1:47800`. A variável vem antes do arquivo para que um teste
//! ou uma instalação de desenvolvimento aponte outro bridge sem editar o arquivo instalado na pasta do jogo
//! (mesma ideia do `-Dmodbridge.gamelink` do Minecraft).

use std::collections::HashMap;
use std::path::{Path, PathBuf};

use serde::Deserialize;

use crate::log;
use crate::v1::{Capability, Side, Value};

/// Endereço padrão do Game Link (CONTRACTS §3).
pub const DEFAULT_ADDRESS: &str = "127.0.0.1:47800";
/// Variável de ambiente que troca o endereço (CONTRACTS §3).
pub const ENV_ADDRESS: &str = "MODBRIDGE_GAMELINK";

const DEFAULT_HOST: &str = "127.0.0.1";
const DEFAULT_PORT: u16 = 47800;

/// O JSON de `mb_shim_create` (ver `include/mb_shim.h`).
#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct CreateConfig {
    pub game: String,
    #[serde(default)]
    pub game_version: String,
    #[serde(default)]
    pub shim_version: String,
    #[serde(default)]
    pub instance_id: String,
    /// Padrão: `SIDE_BOTH` (um processo de jogo nativo é cliente e servidor ao mesmo tempo).
    #[serde(default)]
    pub side: Option<Side>,
    #[serde(default)]
    pub address: Option<String>,
    #[serde(default)]
    pub config_path: Option<String>,
    #[serde(default)]
    pub log_path: Option<String>,
    #[serde(default)]
    pub capabilities: Vec<Capability>,
    #[serde(default)]
    pub hello_extra: HashMap<String, Value>,
}

/// O `modbridge.toml` (todas as chaves opcionais).
#[derive(Debug, Default, Deserialize)]
#[serde(default)]
pub struct FileConfig {
    pub link: LinkSection,
    pub log: LogSection,
}

#[derive(Debug, Default, Deserialize)]
#[serde(default)]
pub struct LinkSection {
    pub address: Option<String>,
    pub enabled: Option<bool>,
}

#[derive(Debug, Default, Deserialize)]
#[serde(default)]
pub struct LogSection {
    pub level: Option<String>,
    pub path: Option<String>,
}

/// Configuração final, já resolvida.
#[derive(Debug, Clone)]
pub struct Resolved {
    /// `host:porta` (IPv6 entre colchetes).
    pub address: String,
    /// De onde veio o endereço (para o log).
    pub address_source: &'static str,
    pub enabled: bool,
    pub log_path: Option<PathBuf>,
    pub log_level: u8,
    /// Avisos para registrar depois que o log estiver de pé.
    pub warnings: Vec<String>,
}

/// Lê o `modbridge.toml`. Arquivo ausente → padrão; inválido → padrão + aviso.
pub fn read_file_config(path: &Path, warnings: &mut Vec<String>) -> FileConfig {
    match std::fs::read_to_string(path) {
        Ok(text) => match toml::from_str::<FileConfig>(&text) {
            Ok(cfg) => cfg,
            Err(e) => {
                warnings.push(format!(
                    "{} inválido ({e}); usando os padrões",
                    path.display()
                ));
                FileConfig::default()
            }
        },
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => FileConfig::default(),
        Err(e) => {
            warnings.push(format!(
                "não foi possível ler {} ({e}); usando os padrões",
                path.display()
            ));
            FileConfig::default()
        }
    }
}

/// Junta JSON, arquivo e ambiente. `env_address` é o valor de `MODBRIDGE_GAMELINK` (separado para os testes).
pub fn resolve(cfg: &CreateConfig, env_address: Option<String>) -> Resolved {
    let mut warnings = Vec::new();
    let config_path = cfg
        .config_path
        .as_deref()
        .filter(|s| !s.trim().is_empty())
        .map(PathBuf::from);
    let file = config_path
        .as_deref()
        .map(|p| read_file_config(p, &mut warnings))
        .unwrap_or_default();

    let candidates: [(&'static str, Option<String>); 3] = [
        ("config_json.address", cfg.address.clone()),
        (ENV_ADDRESS, env_address),
        ("modbridge.toml [link] address", file.link.address.clone()),
    ];
    let mut address = None;
    for (source, raw) in candidates {
        let Some(raw) = raw.filter(|s| !s.trim().is_empty()) else {
            continue;
        };
        match parse_address(&raw) {
            Some(a) => {
                address = Some((a, source));
                break;
            }
            None => warnings.push(format!(
                "endereço do Game Link inválido em {source}: '{raw}'; ignorado"
            )),
        }
    }
    let (address, address_source) =
        address.unwrap_or_else(|| (DEFAULT_ADDRESS.to_string(), "padrão"));

    let log_path = cfg
        .log_path
        .as_deref()
        .filter(|s| !s.trim().is_empty())
        .map(PathBuf::from)
        .or_else(|| {
            let p = PathBuf::from(file.log.path.as_deref().filter(|s| !s.trim().is_empty())?);
            // Caminho relativo no arquivo é relativo à pasta do próprio modbridge.toml.
            if p.is_relative()
                && let Some(dir) = config_path.as_deref().and_then(Path::parent)
            {
                return Some(dir.join(p));
            }
            Some(p)
        });

    let log_level = match file.log.level.as_deref() {
        None => log::LEVEL_INFO,
        Some(name) => log::level_from_name(name).unwrap_or_else(|| {
            warnings.push(format!("[log] level desconhecido: '{name}'; usando info"));
            log::LEVEL_INFO
        }),
    };

    Resolved {
        address,
        address_source,
        enabled: file.link.enabled.unwrap_or(true),
        log_path,
        log_level,
        warnings,
    }
}

/// Interpreta `host:porta`, `tcp://host:porta`, `[::1]:porta`, `:porta` ou só `porta` (como o `LinkAddress` do
/// Minecraft). Devolve `host:porta` normalizado, ou `None` se inválido.
pub fn parse_address(text: &str) -> Option<String> {
    let mut s = text.trim();
    if let Some(i) = s.find("://") {
        s = &s[i + 3..];
    }
    let s = s.trim_end_matches('/');
    if s.is_empty() {
        return None;
    }
    let (host, port_text): (&str, &str) = if let Some(rest) = s.strip_prefix('[') {
        let close = rest.find(']')?;
        let host = &rest[..close];
        let after = &rest[close + 1..];
        let port = match after.strip_prefix(':') {
            Some(p) => p,
            None if after.is_empty() => "",
            None => return None,
        };
        (host, port)
    } else if let Some(colon) = s.rfind(':') {
        (&s[..colon], &s[colon + 1..])
    } else if s.bytes().all(|b| b.is_ascii_digit()) {
        ("", s)
    } else {
        (s, "")
    };
    let host = if host.is_empty() { DEFAULT_HOST } else { host };
    let port = if port_text.is_empty() {
        DEFAULT_PORT
    } else {
        port_text.parse::<u16>().ok().filter(|p| *p != 0)?
    };
    Some(if host.contains(':') {
        format!("[{host}]:{port}")
    } else {
        format!("{host}:{port}")
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    fn cfg(json: &str) -> CreateConfig {
        serde_json::from_str(json).unwrap()
    }

    #[test]
    fn addresses() {
        assert_eq!(
            parse_address("127.0.0.1:47800").as_deref(),
            Some("127.0.0.1:47800")
        );
        assert_eq!(
            parse_address("tcp://localhost:9/").as_deref(),
            Some("localhost:9")
        );
        assert_eq!(parse_address(":1234").as_deref(), Some("127.0.0.1:1234"));
        assert_eq!(parse_address("1234").as_deref(), Some("127.0.0.1:1234"));
        assert_eq!(parse_address("host").as_deref(), Some("host:47800"));
        assert_eq!(parse_address("[::1]:5").as_deref(), Some("[::1]:5"));
        assert_eq!(parse_address("[::1]").as_deref(), Some("[::1]:47800"));
        assert_eq!(parse_address("a:0"), None);
        assert_eq!(parse_address("a:70000"), None);
        assert_eq!(parse_address("a:x"), None);
        assert_eq!(parse_address(""), None);
    }

    #[test]
    fn create_config_parses_side_and_capabilities() {
        let c = cfg(
            r#"{"game":"skyrim","side":"SIDE_BOTH","capabilities":[{"name":"companion.control","version":1}],
            "helloExtra":{"world":{"stringValue":"Tamriel"}}}"#,
        );
        assert_eq!(c.game, "skyrim");
        assert_eq!(c.side, Some(Side::Both));
        assert_eq!(c.capabilities.len(), 1);
        assert_eq!(c.capabilities[0].name, "companion.control");
        assert!(c.hello_extra.contains_key("world"));
        assert!(serde_json::from_str::<CreateConfig>(r#"{"game":"x","bogus":1}"#).is_err());
    }

    #[test]
    fn precedence_json_env_file_default() {
        let dir = std::env::temp_dir().join(format!("mb-shim-cfg-{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        let toml_path = dir.join("modbridge.toml");
        std::fs::write(
            &toml_path,
            "[link]\naddress = \"127.0.0.1:1111\"\nenabled = false\n[log]\nlevel = \"debug\"\npath = \"logs/mb.log\"\n",
        )
        .unwrap();
        let path_json = serde_json::to_string(&toml_path.display().to_string()).unwrap();

        let r = resolve(
            &cfg(&format!(r#"{{"game":"g","configPath":{path_json}}}"#)),
            None,
        );
        assert_eq!(r.address, "127.0.0.1:1111");
        assert!(!r.enabled);
        assert_eq!(r.log_level, log::LEVEL_DEBUG);
        assert_eq!(
            r.log_path.as_deref(),
            Some(dir.join("logs/mb.log").as_path())
        );

        let r = resolve(
            &cfg(&format!(r#"{{"game":"g","configPath":{path_json}}}"#)),
            Some("2222".into()),
        );
        assert_eq!(r.address, "127.0.0.1:2222");

        let r = resolve(
            &cfg(&format!(
                r#"{{"game":"g","configPath":{path_json},"address":"127.0.0.1:3333"}}"#
            )),
            Some("2222".into()),
        );
        assert_eq!(r.address, "127.0.0.1:3333");

        let r = resolve(
            &cfg(r#"{"game":"g","configPath":"Z:/nao/existe/modbridge.toml"}"#),
            Some("lixo:x".into()),
        );
        assert_eq!(r.address, DEFAULT_ADDRESS);
        assert!(r.enabled);
        assert_eq!(r.warnings.len(), 1, "{:?}", r.warnings);

        std::fs::write(&toml_path, "isto não é toml = = =").unwrap();
        let r = resolve(
            &cfg(&format!(r#"{{"game":"g","configPath":{path_json}}}"#)),
            None,
        );
        assert_eq!(r.address, DEFAULT_ADDRESS);
        assert_eq!(r.warnings.len(), 1);
        let _ = std::fs::remove_dir_all(&dir);
    }
}
