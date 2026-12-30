//! # mb-shim
//!
//! Cliente Game Link reaproveitável dos shims nativos (Skyrim primeiro; depois BG3, Witcher 3, Cyberpunk). O plugin
//! C/C++ linka `mb_shim.lib` (staticlib) e usa a API C de `include/mb_shim.h`; shims e testes em Rust usam
//! [`Link`](link::Link) direto ou as mesmas funções `extern "C"`.
//!
//! - Rede numa thread própria (std, sem tokio): `Hello`/`HelloAck`, heartbeat, `ResyncRequest`, `Goodbye`,
//!   `CapabilitiesUpdate` e reconexão 0,5 s → 5 s (CONTRACTS §6), no molde do `GameLinkConnection` do Minecraft.
//! - Mensagens entram e saem em JSON no mapeamento canônico do proto3 ([`json`]).
//! - Configuração: o JSON do `mb_shim_create`, o `modbridge.toml` e `MODBRIDGE_GAMELINK` ([`config`]).
//! - O que mudou, o que aconteceu e as respostas de leitura, iguais em todo jogo ([`reading`]).
//! - A conversa inteira de dentro do quadro do jogo: o jogo só diz como ler e como fazer ([`session`]).
//! - O tempo de cada quadro do jogo, para o registro dos lentos e para o `modbridge medir` ([`frames`]).
//! - Log em arquivo com rotação de 5 MB e no depurador ([`log`]).

use std::ffi::{CStr, CString, c_char, c_int};
use std::panic::{AssertUnwindSafe, catch_unwind};

use tracing::{debug, error, info, trace, warn};

pub mod config;
pub mod errand;
pub mod frames;
pub mod invite;
pub mod json;
pub mod link;
pub mod log;
pub mod menu;
pub mod reading;
pub mod session;
pub mod state_shm;
pub mod vr;
pub mod vr_rules;

/// Pacote protobuf `modbridge.v1` (mensagens prost + serde do pbjson), gerado no build a partir de
/// `proto/modbridge/v1`.
pub mod v1 {
    #![allow(clippy::all, clippy::pedantic, missing_docs, rustdoc::all)]
    include!(concat!(env!("OUT_DIR"), "/modbridge.v1.rs"));
    include!(concat!(env!("OUT_DIR"), "/modbridge.v1.serde.rs"));
}

pub use link::Link;

/// Versão do mb-shim.
pub const VERSION: &str = env!("MB_SHIM_VERSAO");
const VERSION_C: &CStr =
    match CStr::from_bytes_with_nul(concat!(env!("MB_SHIM_VERSAO"), "\0").as_bytes()) {
        Ok(s) => s,
        Err(_) => panic!("versão inválida"),
    };

/// Alça opaca da API C (`MbShim*`).
pub struct MbShim {
    link: Link,
}

// ------------------------------------------------------------------ utilitários da fronteira C

/// Roda `f` sem deixar pânico atravessar a fronteira C (atravessar aborta o jogo).
fn guard<R>(what: &str, default: R, f: impl FnOnce() -> R) -> R {
    match catch_unwind(AssertUnwindSafe(f)) {
        Ok(r) => r,
        Err(_) => {
            error!("pânico em {what}; chamada ignorada");
            default
        }
    }
}

/// `&str` de um `const char*` (NULL ou UTF-8 inválido → `None`, com aviso).
///
/// # Safety
/// `p` é NULL ou aponta para uma string terminada em zero válida durante a chamada.
unsafe fn arg<'a>(p: *const c_char, what: &str) -> Option<&'a str> {
    if p.is_null() {
        return None;
    }
    // SAFETY: garantido pelo chamador.
    match unsafe { CStr::from_ptr(p) }.to_str() {
        Ok(s) => Some(s),
        Err(_) => {
            warn!("{what}: texto não é UTF-8 válido; ignorado");
            None
        }
    }
}

fn into_c(s: String) -> *mut c_char {
    // Um zero no meio (impossível no JSON gerado) viraria erro: troca por espaço.
    let s = if s.contains('\0') {
        s.replace('\0', " ")
    } else {
        s
    };
    CString::new(s)
        .map(CString::into_raw)
        .unwrap_or(std::ptr::null_mut())
}

/// # Safety
/// `shim` é NULL ou um ponteiro devolvido por [`mb_shim_create`] ainda não destruído.
unsafe fn shim_ref<'a>(shim: *const MbShim) -> Option<&'a MbShim> {
    // SAFETY: garantido pelo chamador.
    unsafe { shim.as_ref() }
}

fn create_from_json(text: &str) -> Result<MbShim, String> {
    let cfg: config::CreateConfig = json::from_json(text, "config_json")?;
    if cfg.game.trim().is_empty() {
        return Err("config_json: \"game\" é obrigatório".into());
    }
    let resolved = config::resolve(&cfg, std::env::var(config::ENV_ADDRESS).ok());
    let log_result = log::configure(resolved.log_path.as_deref(), resolved.log_level);
    if let Err(e) = log_result {
        warn!(
            "não foi possível abrir o log em {}: {e}",
            resolved
                .log_path
                .as_deref()
                .map(|p| p.display().to_string())
                .unwrap_or_default()
        );
    }
    for w in &resolved.warnings {
        warn!("{w}");
    }
    let instance_id = if cfg.instance_id.trim().is_empty() {
        let generated = generated_instance_id();
        warn!("config_json sem instanceId; usando {generated}");
        generated
    } else {
        cfg.instance_id.clone()
    };
    info!(
        "mb-shim {VERSION} (protocolo {}.{}): {} {} shim {}, Game Link {} (de {})",
        link::PROTOCOL_MAJOR,
        link::PROTOCOL_MINOR,
        cfg.game,
        cfg.game_version,
        cfg.shim_version,
        resolved.address,
        resolved.address_source
    );
    let id = link::Identity {
        game: cfg.game.clone(),
        game_version: cfg.game_version.clone(),
        shim_version: cfg.shim_version.clone(),
        instance_id,
        side: cfg.side.unwrap_or(v1::Side::Both),
        process_id: std::process::id(),
    };
    Ok(MbShim {
        link: Link::start(
            id,
            resolved.address,
            resolved.enabled,
            cfg.capabilities,
            cfg.hello_extra,
        ),
    })
}

/// Id de instância quando o shim não manda um: pid + relógio, no formato de GUID.
fn generated_instance_id() -> String {
    let nanos = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|d| d.as_nanos())
        .unwrap_or(0);
    let pid = u128::from(std::process::id());
    let v = nanos ^ (pid << 96) ^ 0x6d62_7368_696d_0000_0000_0000_0000_0000;
    let h = format!("{v:032x}");
    format!(
        "{}-{}-{}-{}-{}",
        &h[0..8],
        &h[8..12],
        &h[12..16],
        &h[16..20],
        &h[20..32]
    )
}

/// Quando o JSON nem chega a ser lido, tenta achar o `logPath` para registrar o motivo.
fn log_create_failure(text: Option<&str>, reason: &str) {
    let log_path = text
        .and_then(|t| serde_json::from_str::<serde_json::Value>(t).ok())
        .and_then(|v| {
            v.get("logPath")
                .and_then(|p| p.as_str())
                .map(std::path::PathBuf::from)
        });
    if let Some(p) = log_path {
        let _ = log::configure(Some(&p), log::LEVEL_INFO);
    }
    error!("mb_shim_create falhou: {reason}");
}

// ------------------------------------------------------------------ API C (include/mb_shim.h)

/// Cria o cliente e começa a conectar. NULL só se o JSON for inválido.
///
/// # Safety
/// `config_json` é NULL ou uma string UTF-8 terminada em zero.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_shim_create(config_json: *const c_char) -> *mut MbShim {
    guard("mb_shim_create", std::ptr::null_mut(), || {
        // SAFETY: contrato da função.
        let text = unsafe { arg(config_json, "mb_shim_create") };
        let Some(text) = text else {
            log_create_failure(None, "config_json NULL ou não UTF-8");
            return std::ptr::null_mut();
        };
        match create_from_json(text) {
            Ok(shim) => Box::into_raw(Box::new(shim)),
            Err(reason) => {
                log_create_failure(Some(text), &reason);
                std::ptr::null_mut()
            }
        }
    })
}

/// Manda Goodbye (se conectado), para a thread e libera. Seguro com NULL.
///
/// # Safety
/// `shim` é NULL ou um ponteiro de [`mb_shim_create`] ainda não destruído; não pode ser usado depois.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_shim_destroy(shim: *mut MbShim) {
    if shim.is_null() {
        return;
    }
    // SAFETY: contrato da função (ponteiro de Box::into_raw, destruído uma vez só).
    let mut boxed = unsafe { Box::from_raw(shim) };
    guard("mb_shim_destroy", (), move || {
        boxed.link.shutdown("shim encerrado (mb_shim_destroy)");
        drop(boxed);
    });
}

/// `MB_STATE_*`.
///
/// # Safety
/// Ver [`mb_shim_destroy`].
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_shim_state(shim: *const MbShim) -> c_int {
    // SAFETY: contrato da função.
    let Some(s) = (unsafe { shim_ref(shim) }) else {
        return link::STATE_DISCONNECTED;
    };
    guard("mb_shim_state", link::STATE_DISCONNECTED, || s.link.state())
}

/// Id de sessão do HelloAck ("" se não conectado). Liberar com [`mb_shim_free`].
///
/// # Safety
/// Ver [`mb_shim_destroy`].
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_shim_session_id(shim: *const MbShim) -> *mut c_char {
    // SAFETY: contrato da função.
    let Some(s) = (unsafe { shim_ref(shim) }) else {
        return into_c(String::new());
    };
    guard("mb_shim_session_id", std::ptr::null_mut(), || {
        into_c(s.link.session_id())
    })
}

/// Troca as capacidades (próximo Hello; se conectado, `CapabilitiesUpdate` com `reason`).
///
/// # Safety
/// Ver [`mb_shim_destroy`]; strings NULL ou UTF-8 terminadas em zero.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_shim_set_capabilities(
    shim: *mut MbShim,
    capabilities_json_array: *const c_char,
    reason: *const c_char,
) {
    // SAFETY: contrato da função.
    let (Some(s), Some(text)) = (unsafe { shim_ref(shim) }, unsafe {
        arg(capabilities_json_array, "mb_shim_set_capabilities")
    }) else {
        return;
    };
    // SAFETY: contrato da função.
    let reason = unsafe { arg(reason, "mb_shim_set_capabilities (reason)") }.unwrap_or("");
    guard("mb_shim_set_capabilities", (), || {
        match json::from_json::<Vec<v1::Capability>>(text, "lista de Capability") {
            Ok(caps) => {
                info!("capacidades trocadas ({} itens): {reason}", caps.len());
                s.link.set_capabilities(caps, reason);
            }
            Err(e) => warn!("mb_shim_set_capabilities: {e}"),
        }
    })
}

/// Troca o `Hello.extra` (vale a partir do próximo Hello).
///
/// # Safety
/// Ver [`mb_shim_set_capabilities`].
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_shim_set_hello_extra(
    shim: *mut MbShim,
    extra_json_object: *const c_char,
) {
    // SAFETY: contrato da função.
    let (Some(s), Some(text)) = (unsafe { shim_ref(shim) }, unsafe {
        arg(extra_json_object, "mb_shim_set_hello_extra")
    }) else {
        return;
    };
    guard("mb_shim_set_hello_extra", (), || {
        match json::from_json::<std::collections::HashMap<String, v1::Value>>(text, "Hello.extra") {
            Ok(extra) => s.link.set_hello_extra(extra),
            Err(e) => warn!("mb_shim_set_hello_extra: {e}"),
        }
    })
}

/// Próximo Command (JSON), ou NULL se a fila estiver vazia. Liberar com [`mb_shim_free`].
///
/// # Safety
/// Ver [`mb_shim_destroy`].
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_shim_poll_command(shim: *mut MbShim) -> *mut c_char {
    // SAFETY: contrato da função.
    let Some(s) = (unsafe { shim_ref(shim) }) else {
        return std::ptr::null_mut();
    };
    guard("mb_shim_poll_command", std::ptr::null_mut(), || {
        match s.link.poll_command() {
            Some(c) => {
                trace!(request_id = c.request_id, "comando entregue ao jogo");
                into_c(json::to_json(&c))
            }
            None => std::ptr::null_mut(),
        }
    })
}

/// Envia um CommandResult (JSON). Ignorado se desconectado.
///
/// # Safety
/// Ver [`mb_shim_set_capabilities`].
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_shim_send_result(shim: *mut MbShim, result_json: *const c_char) {
    // SAFETY: contrato da função.
    let (Some(s), Some(text)) = (unsafe { shim_ref(shim) }, unsafe {
        arg(result_json, "mb_shim_send_result")
    }) else {
        return;
    };
    guard("mb_shim_send_result", (), || {
        match json::from_json::<v1::CommandResult>(text, "CommandResult") {
            Ok(r) => s.link.send_result(r),
            Err(e) => warn!("mb_shim_send_result: {e}"),
        }
    })
}

/// Envia um TickSnapshot (JSON), com os eventos pendentes.
///
/// # Safety
/// Ver [`mb_shim_set_capabilities`].
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_shim_send_snapshot(shim: *mut MbShim, snapshot_json: *const c_char) {
    // SAFETY: contrato da função.
    let (Some(s), Some(text)) = (unsafe { shim_ref(shim) }, unsafe {
        arg(snapshot_json, "mb_shim_send_snapshot")
    }) else {
        return;
    };
    guard("mb_shim_send_snapshot", (), || {
        match json::from_json::<v1::TickSnapshot>(text, "TickSnapshot") {
            Ok(snap) => s.link.send_snapshot(snap),
            Err(e) => warn!("mb_shim_send_snapshot: {e}"),
        }
    })
}

/// Protocolo 1.12: o jogo conferiu o estado em `captured_us` (Unix epoch, µs; 0 = agora) e nada mudou.
///
/// # Safety
/// Ver [`mb_shim_destroy`].
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_shim_state_unchanged(shim: *mut MbShim, captured_us: i64) {
    // SAFETY: contrato da função.
    if let Some(s) = unsafe { shim_ref(shim) } {
        guard("mb_shim_state_unchanged", (), || {
            s.link.state_unchanged(captured_us)
        });
    }
}

/// Protocolo 1.11: próximo CoopPoseFrame recebido (JSON), ou NULL. Liberar com [`mb_shim_free`].
///
/// # Safety
/// Ver [`mb_shim_destroy`].
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_shim_poll_coop_poses(shim: *mut MbShim) -> *mut c_char {
    // SAFETY: contrato da função.
    let Some(s) = (unsafe { shim_ref(shim) }) else {
        return std::ptr::null_mut();
    };
    guard(
        "mb_shim_poll_coop_poses",
        std::ptr::null_mut(),
        || match s.link.poll_coop_poses() {
            Some(f) => into_c(json::to_json(&f)),
            None => std::ptr::null_mut(),
        },
    )
}

/// Protocolo 1.11: envia um CoopPoseFrame (JSON), sem resposta.
///
/// # Safety
/// Ver [`mb_shim_set_capabilities`].
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_shim_send_coop_poses(shim: *mut MbShim, frame_json: *const c_char) {
    // SAFETY: contrato da função.
    let (Some(s), Some(text)) = (unsafe { shim_ref(shim) }, unsafe {
        arg(frame_json, "mb_shim_send_coop_poses")
    }) else {
        return;
    };
    guard("mb_shim_send_coop_poses", (), || {
        match json::from_json::<v1::CoopPoseFrame>(text, "CoopPoseFrame") {
            Ok(f) => s.link.send_coop_poses(f),
            Err(e) => warn!("mb_shim_send_coop_poses: {e}"),
        }
    })
}

/// Protocolo 1.13: envia um VrFrame (JSON), sem resposta.
///
/// # Safety
/// Ver [`mb_shim_set_capabilities`].
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_shim_send_vr_frame(shim: *mut MbShim, frame_json: *const c_char) {
    // SAFETY: contrato da função.
    let (Some(s), Some(text)) = (unsafe { shim_ref(shim) }, unsafe {
        arg(frame_json, "mb_shim_send_vr_frame")
    }) else {
        return;
    };
    guard("mb_shim_send_vr_frame", (), || {
        match json::from_json::<v1::VrFrame>(text, "VrFrame") {
            Ok(f) => s.link.send_vr_frame(f),
            Err(e) => warn!("mb_shim_send_vr_frame: {e}"),
        }
    })
}

/// Protocolo 1.13: liga o reconhecedor de gestos para este jogador; NULL desliga.
///
/// # Safety
/// Ver [`mb_shim_set_capabilities`].
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_shim_set_vr_gestures(shim: *mut MbShim, player_id: *const c_char) {
    // SAFETY: contrato da função.
    let (Some(s), player) = (unsafe { shim_ref(shim) }, unsafe {
        arg(player_id, "mb_shim_set_vr_gestures")
    }) else {
        return;
    };
    guard("mb_shim_set_vr_gestures", (), || {
        s.link.recognize_vr_gestures(player)
    });
}

/// Enfileira um Event (JSON).
///
/// # Safety
/// Ver [`mb_shim_set_capabilities`].
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_shim_emit_event(shim: *mut MbShim, event_json: *const c_char) {
    // SAFETY: contrato da função.
    let (Some(s), Some(text)) = (unsafe { shim_ref(shim) }, unsafe {
        arg(event_json, "mb_shim_emit_event")
    }) else {
        return;
    };
    guard("mb_shim_emit_event", (), || {
        match json::from_json::<v1::Event>(text, "Event") {
            Ok(ev) => s.link.emit_event(ev),
            Err(e) => warn!("mb_shim_emit_event: {e}"),
        }
    })
}

/// 1 se o bridge pediu resync (ou acabou de conectar) desde a última chamada.
///
/// # Safety
/// Ver [`mb_shim_destroy`].
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_shim_take_resync(shim: *mut MbShim) -> c_int {
    // SAFETY: contrato da função.
    let Some(s) = (unsafe { shim_ref(shim) }) else {
        return 0;
    };
    guard("mb_shim_take_resync", 0, || {
        c_int::from(s.link.take_resync())
    })
}

/// Log pelo mb-shim (arquivo + depurador). Funciona também com `shim` NULL.
///
/// # Safety
/// `message` é NULL ou uma string UTF-8 terminada em zero.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_shim_log(_shim: *mut MbShim, level: c_int, message: *const c_char) {
    if message.is_null() {
        return;
    }
    // SAFETY: contrato da função.
    let text = unsafe { CStr::from_ptr(message) }.to_string_lossy();
    guard("mb_shim_log", (), || match level {
        ..=1 => error!(target: "jogo", "{text}"),
        2 => warn!(target: "jogo", "{text}"),
        3 => info!(target: "jogo", "{text}"),
        4 => debug!(target: "jogo", "{text}"),
        _ => trace!(target: "jogo", "{text}"),
    })
}

/// Libera strings devolvidas pelo mb-shim. Seguro com NULL.
///
/// # Safety
/// `s` é NULL ou um ponteiro devolvido por uma função do mb-shim, ainda não liberado.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn mb_shim_free(s: *mut c_char) {
    if !s.is_null() {
        // SAFETY: contrato da função (veio de CString::into_raw).
        drop(unsafe { CString::from_raw(s) });
    }
}

/// Versão do mb-shim. String estática: não liberar.
#[unsafe(no_mangle)]
pub extern "C" fn mb_shim_version() -> *const c_char {
    VERSION_C.as_ptr()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn version_matches_cargo() {
        // SAFETY: string estática terminada em zero.
        let v = unsafe { CStr::from_ptr(mb_shim_version()) }
            .to_str()
            .unwrap();
        assert_eq!(v, VERSION);
    }

    #[test]
    fn generated_instance_id_looks_like_guid() {
        let id = generated_instance_id();
        assert_eq!(id.len(), 36);
        assert_eq!(id.matches('-').count(), 4);
    }

    #[test]
    fn null_and_invalid_inputs_are_safe() {
        // SAFETY: NULL é aceito por todas as funções.
        unsafe {
            assert!(mb_shim_create(std::ptr::null()).is_null());
            let bad = CString::new("{nao é json").unwrap();
            assert!(mb_shim_create(bad.as_ptr()).is_null());
            let no_game = CString::new(r#"{"game":""}"#).unwrap();
            assert!(mb_shim_create(no_game.as_ptr()).is_null());
            mb_shim_destroy(std::ptr::null_mut());
            mb_shim_free(std::ptr::null_mut());
            assert_eq!(mb_shim_state(std::ptr::null()), link::STATE_DISCONNECTED);
            assert!(mb_shim_poll_command(std::ptr::null_mut()).is_null());
            assert_eq!(mb_shim_take_resync(std::ptr::null_mut()), 0);
            let sid = mb_shim_session_id(std::ptr::null());
            assert_eq!(CStr::from_ptr(sid).to_str().unwrap(), "");
            mb_shim_free(sid);
            let msg = CString::new("olá do teste").unwrap();
            mb_shim_log(std::ptr::null_mut(), 3, msg.as_ptr());
        }
    }
}
