//! Input virtual: teclado e mouse via `SendInput`, controle Xbox 360 via ViGEmBus.
//!
//! As partes de validação/mapeamento (nomes de teclas, estado do controle) são independentes de
//! plataforma e testáveis em qualquer sistema; o envio real fica atrás de `#[cfg(windows)]`.

#![cfg_attr(not(windows), allow(dead_code))]

pub(crate) mod gamepad;
pub(crate) mod keyboard;
pub(crate) mod mouse;
#[cfg(windows)]
pub(crate) mod sendinput;

use std::time::Duration;

use crate::MediaError;

/// Tempo padrão de uma tecla/botão em TAP quando `hold_ms = 0`.
pub(crate) const DEFAULT_HOLD: Duration = Duration::from_millis(30);
/// Limite de `hold_ms` e `interval_ms` (1 minuto).
pub(crate) const MAX_DELAY_MS: i64 = 60_000;
/// Limite de ações por requisição.
pub(crate) const MAX_ACTIONS: usize = 1_000;
/// Limite de caracteres do texto digitado.
pub(crate) const MAX_TEXT_CHARS: usize = 10_000;

/// Valida um tempo em ms vindo da requisição (`0..=MAX_DELAY_MS`).
pub(crate) fn validate_ms(value: i64, field: &str) -> Result<Duration, MediaError> {
    if !(0..=MAX_DELAY_MS).contains(&value) {
        return Err(MediaError::invalid(format!(
            "{field} deve estar entre 0 e {MAX_DELAY_MS} ms (recebido {value})"
        )));
    }
    Ok(Duration::from_millis(value as u64))
}

/// Tempo de TAP: `hold_ms` validado, ou o padrão (30 ms) quando zero.
pub(crate) fn tap_hold(value: i64) -> Result<Duration, MediaError> {
    let d = validate_ms(value, "hold_ms")?;
    Ok(if d.is_zero() { DEFAULT_HOLD } else { d })
}

/// Foca a janela pedida (se houver) numa thread de bloqueio.
#[cfg(windows)]
pub(crate) async fn focus_if_requested(title: &str) -> Result<(), MediaError> {
    focus_window(title, false).await
}

/// Foca a janela pedida; com `center_cursor`, também põe o cursor no centro dela (cliques e roda
/// do mouse vão para a janela sob o cursor).
pub(crate) async fn focus_window(title: &str, center_cursor: bool) -> Result<(), MediaError> {
    let title = title.trim().to_string();
    if title.is_empty() {
        return Ok(());
    }
    tokio::task::spawn_blocking(move || -> Result<(), MediaError> {
        let info = crate::win::focus_window_by_title(&title)?;
        if center_cursor {
            crate::win::center_cursor_in(info.hwnd)?;
        }
        Ok(())
    })
    .await??;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn delays_are_validated() {
        assert_eq!(validate_ms(0, "x").unwrap(), Duration::ZERO);
        assert_eq!(validate_ms(250, "x").unwrap(), Duration::from_millis(250));
        assert!(validate_ms(-1, "x").is_err());
        assert!(validate_ms(MAX_DELAY_MS + 1, "x").is_err());
        assert_eq!(tap_hold(0).unwrap(), DEFAULT_HOLD);
        assert_eq!(tap_hold(80).unwrap(), Duration::from_millis(80));
    }
}
