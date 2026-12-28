//! Teclado virtual: nomes de teclas → virtual keys, validação de `SendKeysRequest` e envio.

#![cfg_attr(not(windows), allow(dead_code))]

use std::time::Duration;

use mb_proto::v1::{KeyActionType, SendKeysRequest};

use super::{MAX_ACTIONS, MAX_TEXT_CHARS, tap_hold, validate_ms};
use crate::MediaError;

/// Tecla resolvida.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) struct KeySpec {
    /// Virtual-key code do Windows.
    pub vk: u16,
    /// Precisa do prefixo E0 (KEYEVENTF_EXTENDEDKEY) quando enviada por scan code.
    pub extended: bool,
    /// Enviar pelo VK (teclas de mídia/volume, que o shell trata pelo VK).
    pub vk_only: bool,
}

const fn k(vk: u16) -> KeySpec {
    KeySpec {
        vk,
        extended: false,
        vk_only: false,
    }
}
const fn ext(vk: u16) -> KeySpec {
    KeySpec {
        vk,
        extended: true,
        vk_only: false,
    }
}
const fn media(vk: u16) -> KeySpec {
    KeySpec {
        vk,
        extended: true,
        vk_only: true,
    }
}

/// Teclas nomeadas (já normalizadas: maiúsculas, sem `_`, `-` ou espaços).
const NAMED: &[(&str, KeySpec)] = &[
    ("SPACE", k(0x20)),
    ("SPACEBAR", k(0x20)),
    ("ENTER", k(0x0D)),
    ("RETURN", k(0x0D)),
    ("NUMPADENTER", ext(0x0D)),
    ("KPENTER", ext(0x0D)),
    ("ESCAPE", k(0x1B)),
    ("ESC", k(0x1B)),
    ("TAB", k(0x09)),
    ("BACKSPACE", k(0x08)),
    ("BACK", k(0x08)),
    // modificadores (genéricos = lado esquerdo)
    ("SHIFT", k(0xA0)),
    ("LSHIFT", k(0xA0)),
    ("LEFTSHIFT", k(0xA0)),
    ("RSHIFT", k(0xA1)),
    ("RIGHTSHIFT", k(0xA1)),
    ("CTRL", k(0xA2)),
    ("CONTROL", k(0xA2)),
    ("LCTRL", k(0xA2)),
    ("LCONTROL", k(0xA2)),
    ("LEFTCTRL", k(0xA2)),
    ("RCTRL", ext(0xA3)),
    ("RCONTROL", ext(0xA3)),
    ("RIGHTCTRL", ext(0xA3)),
    ("ALT", k(0xA4)),
    ("LALT", k(0xA4)),
    ("LMENU", k(0xA4)),
    ("LEFTALT", k(0xA4)),
    ("RALT", ext(0xA5)),
    ("RMENU", ext(0xA5)),
    ("RIGHTALT", ext(0xA5)),
    ("ALTGR", ext(0xA5)),
    ("WIN", ext(0x5B)),
    ("LWIN", ext(0x5B)),
    ("SUPER", ext(0x5B)),
    ("META", ext(0x5B)),
    ("RWIN", ext(0x5C)),
    ("APPS", ext(0x5D)),
    ("CONTEXTMENU", ext(0x5D)),
    // navegação
    ("UP", ext(0x26)),
    ("DOWN", ext(0x28)),
    ("LEFT", ext(0x25)),
    ("RIGHT", ext(0x27)),
    ("ARROWUP", ext(0x26)),
    ("ARROWDOWN", ext(0x28)),
    ("ARROWLEFT", ext(0x25)),
    ("ARROWRIGHT", ext(0x27)),
    ("HOME", ext(0x24)),
    ("END", ext(0x23)),
    ("PAGEUP", ext(0x21)),
    ("PGUP", ext(0x21)),
    ("PRIOR", ext(0x21)),
    ("PAGEDOWN", ext(0x22)),
    ("PGDN", ext(0x22)),
    ("NEXT", ext(0x22)),
    ("INSERT", ext(0x2D)),
    ("INS", ext(0x2D)),
    ("DELETE", ext(0x2E)),
    ("DEL", ext(0x2E)),
    // travas e sistema
    ("CAPSLOCK", k(0x14)),
    ("CAPS", k(0x14)),
    ("CAPITAL", k(0x14)),
    ("NUMLOCK", ext(0x90)),
    ("SCROLLLOCK", k(0x91)),
    ("SCROLL", k(0x91)),
    ("PAUSE", k(0x13)),
    ("BREAK", k(0x13)),
    ("PRINTSCREEN", ext(0x2C)),
    ("PRTSC", ext(0x2C)),
    ("SNAPSHOT", ext(0x2C)),
    // teclado numérico
    ("MULTIPLY", k(0x6A)),
    ("NUMPADMULTIPLY", k(0x6A)),
    ("ADD", k(0x6B)),
    ("NUMPADADD", k(0x6B)),
    ("NUMPADPLUS", k(0x6B)),
    ("SEPARATOR", k(0x6C)),
    ("SUBTRACT", k(0x6D)),
    ("NUMPADSUBTRACT", k(0x6D)),
    ("NUMPADMINUS", k(0x6D)),
    ("DECIMAL", k(0x6E)),
    ("NUMPADDECIMAL", k(0x6E)),
    ("NUMPADPERIOD", k(0x6E)),
    ("DIVIDE", ext(0x6F)),
    ("NUMPADDIVIDE", ext(0x6F)),
    ("NUMPADSLASH", ext(0x6F)),
    // pontuação (VK_OEM_*; o scan code real vem do layout atual)
    ("MINUS", k(0xBD)),
    ("EQUALS", k(0xBB)),
    ("EQUAL", k(0xBB)),
    ("PLUS", k(0xBB)),
    ("COMMA", k(0xBC)),
    ("PERIOD", k(0xBE)),
    ("DOT", k(0xBE)),
    ("SLASH", k(0xBF)),
    ("SEMICOLON", k(0xBA)),
    ("QUOTE", k(0xDE)),
    ("APOSTROPHE", k(0xDE)),
    ("LBRACKET", k(0xDB)),
    ("LEFTBRACKET", k(0xDB)),
    ("RBRACKET", k(0xDD)),
    ("RIGHTBRACKET", k(0xDD)),
    ("BACKSLASH", k(0xDC)),
    ("GRAVE", k(0xC0)),
    ("BACKQUOTE", k(0xC0)),
    ("TILDE", k(0xC0)),
    ("OEM102", k(0xE2)),
    ("ABNTC1", k(0xC1)),
    ("ABNTC2", k(0xC2)),
    // mídia (enviadas pelo VK)
    ("VOLUMEUP", media(0xAF)),
    ("VOLUMEDOWN", media(0xAE)),
    ("VOLUMEMUTE", media(0xAD)),
    ("MUTE", media(0xAD)),
    ("MEDIANEXT", media(0xB0)),
    ("MEDIAPREV", media(0xB1)),
    ("MEDIAPREVIOUS", media(0xB1)),
    ("MEDIASTOP", media(0xB2)),
    ("MEDIAPLAYPAUSE", media(0xB3)),
    ("PLAYPAUSE", media(0xB3)),
];

/// Tecla de um único caractere de pontuação/espaço.
fn punctuation(c: char) -> Option<KeySpec> {
    Some(match c {
        ' ' => k(0x20),
        '-' => k(0xBD),
        '=' => k(0xBB),
        ',' => k(0xBC),
        '.' => k(0xBE),
        '/' => k(0xBF),
        ';' => k(0xBA),
        '\'' => k(0xDE),
        '[' => k(0xDB),
        ']' => k(0xDD),
        '\\' => k(0xDC),
        '`' => k(0xC0),
        _ => return None,
    })
}

/// Resolve o nome de uma tecla (sem diferenciar maiúsculas; aceita prefixos `VK_`/`KEY_` e
/// separadores `_`, `-`, espaço). Ex.: `"W"`, `"space"`, `"LSHIFT"`, `"F3"`, `"Page_Up"`,
/// `"NUMPAD5"`, `"-"`.
pub(crate) fn lookup_key(name: &str) -> Option<KeySpec> {
    // Caractere único: letra, dígito ou pontuação, antes de qualquer normalização.
    let mut chars = name.chars();
    if let (Some(c), None) = (chars.next(), chars.next()) {
        if c.is_ascii_alphabetic() {
            return Some(k(c.to_ascii_uppercase() as u16));
        }
        if c.is_ascii_digit() {
            return Some(k(c as u16));
        }
        return punctuation(c);
    }

    let trimmed = name.trim();
    if trimmed.is_empty() {
        return None;
    }
    if trimmed.chars().count() == 1 {
        return lookup_key(trimmed);
    }
    let mut norm: String = trimmed
        .chars()
        .filter(|c| !matches!(c, '_' | '-' | ' '))
        .collect::<String>()
        .to_ascii_uppercase();
    for prefix in ["VK", "KEY"] {
        if norm.len() > prefix.len() && norm.starts_with(prefix) {
            let rest = &norm[prefix.len()..];
            // Só remove o prefixo se o resto for uma tecla válida (evita estragar "KEYPAD"...).
            if !rest.is_empty() && lookup_normalized(rest).is_some() {
                norm = rest.to_string();
                break;
            }
        }
    }
    lookup_normalized(&norm)
}

/// Busca um nome já normalizado (maiúsculas, sem separadores).
fn lookup_normalized(norm: &str) -> Option<KeySpec> {
    // Letra/dígito único depois da normalização (ex.: "VK_A" → "A").
    if norm.len() == 1 {
        let c = norm.chars().next()?;
        if c.is_ascii_uppercase() || c.is_ascii_digit() {
            return Some(k(c as u16));
        }
        return punctuation(c);
    }
    // F1..F24
    if let Some(n) = norm.strip_prefix('F').and_then(|r| r.parse::<u16>().ok()) {
        if (1..=24).contains(&n) && !norm[1..].starts_with('0') {
            return Some(k(0x70 + n - 1));
        }
        return None;
    }
    // NUMPAD0..9 / NUM0..9 / KP0..9
    for prefix in ["NUMPAD", "NUM", "KP"] {
        if let Some(rest) = norm.strip_prefix(prefix) {
            if rest.len() == 1 {
                if let Some(d) = rest.chars().next().and_then(|c| c.to_digit(10)) {
                    return Some(k(0x60 + d as u16));
                }
            }
        }
    }
    NAMED
        .iter()
        .find(|(n, _)| *n == norm)
        .map(|(_, spec)| *spec)
}

/// Passo de uma sequência de teclado já validada.
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) enum KeyStep {
    Down(KeySpec),
    Up(KeySpec),
    Sleep(Duration),
    /// Texto Unicode; `Duration` = intervalo entre caracteres.
    Text(String, Duration),
}

/// Valida a requisição e produz a sequência de passos (sem efeitos colaterais).
pub(crate) fn plan(req: &SendKeysRequest) -> Result<Vec<KeyStep>, MediaError> {
    if req.actions.len() > MAX_ACTIONS {
        return Err(MediaError::invalid(format!(
            "no máximo {MAX_ACTIONS} ações por requisição (recebidas {})",
            req.actions.len()
        )));
    }
    if req.text.chars().count() > MAX_TEXT_CHARS {
        return Err(MediaError::invalid(format!(
            "texto com mais de {MAX_TEXT_CHARS} caracteres"
        )));
    }
    let interval = validate_ms(req.interval_ms, "interval_ms")?;
    let mut steps = Vec::with_capacity(req.actions.len() * 3 + 2);
    for (i, action) in req.actions.iter().enumerate() {
        let spec = lookup_key(&action.key).ok_or_else(|| {
            MediaError::invalid(format!("tecla desconhecida: \"{}\" (ação {i})", action.key))
        })?;
        let kind = KeyActionType::try_from(action.r#type).map_err(|_| {
            MediaError::invalid(format!(
                "tipo de ação de tecla inválido: {} (ação {i})",
                action.r#type
            ))
        })?;
        if i > 0 && !interval.is_zero() {
            steps.push(KeyStep::Sleep(interval));
        }
        match kind {
            KeyActionType::Tap => {
                let hold = tap_hold(action.hold_ms)?;
                steps.push(KeyStep::Down(spec));
                steps.push(KeyStep::Sleep(hold));
                steps.push(KeyStep::Up(spec));
            }
            KeyActionType::Press => {
                validate_ms(action.hold_ms, "hold_ms")?;
                steps.push(KeyStep::Down(spec));
            }
            KeyActionType::Release => {
                validate_ms(action.hold_ms, "hold_ms")?;
                steps.push(KeyStep::Up(spec));
            }
        }
    }
    if !req.text.is_empty() {
        if !req.actions.is_empty() && !interval.is_zero() {
            steps.push(KeyStep::Sleep(interval));
        }
        steps.push(KeyStep::Text(req.text.clone(), interval));
    }
    Ok(steps)
}

/// Envia a requisição (Windows): foca a janela, executa os passos numa tarefa independente.
#[cfg(windows)]
pub(crate) async fn send_keys(req: SendKeysRequest) -> Result<(), MediaError> {
    let steps = plan(&req)?;
    super::focus_if_requested(&req.focus_window).await?;
    if steps.is_empty() {
        return Ok(());
    }
    crate::util::run_detached(async move { execute(steps).await }).await
}

#[cfg(windows)]
async fn execute(steps: Vec<KeyStep>) -> Result<(), MediaError> {
    use super::sendinput::{key_event, send, unicode_event};

    // Teclas pressionadas por esta sequência e ainda não soltas: soltas se algo falhar no meio.
    let mut held: Vec<KeySpec> = Vec::new();
    let result: Result<(), MediaError> = async {
        for step in steps {
            match step {
                KeyStep::Down(spec) => {
                    send(&[key_event(spec, false)])?;
                    held.push(spec);
                }
                KeyStep::Up(spec) => {
                    send(&[key_event(spec, true)])?;
                    held.retain(|h| *h != spec);
                }
                KeyStep::Sleep(d) => tokio::time::sleep(d).await,
                KeyStep::Text(text, interval) => {
                    for c in text.chars() {
                        let events = match c {
                            '\r' => continue,
                            '\n' => {
                                let spec = k(0x0D);
                                vec![key_event(spec, false), key_event(spec, true)]
                            }
                            '\t' => {
                                let spec = k(0x09);
                                vec![key_event(spec, false), key_event(spec, true)]
                            }
                            _ => {
                                let mut buf = [0u16; 2];
                                let units = c.encode_utf16(&mut buf);
                                let mut ev = Vec::with_capacity(4);
                                for u in units.iter() {
                                    ev.push(unicode_event(*u, false));
                                }
                                for u in units.iter() {
                                    ev.push(unicode_event(*u, true));
                                }
                                ev
                            }
                        };
                        send(&events)?;
                        if !interval.is_zero() {
                            tokio::time::sleep(interval).await;
                        }
                    }
                }
            }
        }
        Ok::<(), MediaError>(())
    }
    .await;
    if result.is_err() {
        for spec in held.drain(..) {
            let _ = send(&[key_event(spec, true)]);
        }
    }
    result
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_proto::v1::KeyAction;

    #[test]
    fn letters_digits_and_case() {
        assert_eq!(lookup_key("w"), Some(k(0x57)));
        assert_eq!(lookup_key("W"), Some(k(0x57)));
        assert_eq!(lookup_key("0"), Some(k(0x30)));
        assert_eq!(lookup_key("9"), Some(k(0x39)));
        assert_eq!(lookup_key("VK_A"), Some(k(0x41)));
        assert_eq!(lookup_key("key_z"), Some(k(0x5A)));
    }

    #[test]
    fn named_keys() {
        assert_eq!(lookup_key("SPACE").unwrap().vk, 0x20);
        assert_eq!(lookup_key("enter").unwrap().vk, 0x0D);
        assert_eq!(lookup_key("Escape").unwrap().vk, 0x1B);
        assert_eq!(lookup_key("LSHIFT").unwrap().vk, 0xA0);
        assert_eq!(lookup_key("shift").unwrap().vk, 0xA0);
        assert_eq!(lookup_key("RCTRL"), Some(ext(0xA3)));
        assert_eq!(lookup_key("page_up"), Some(ext(0x21)));
        assert_eq!(lookup_key("PageDown"), Some(ext(0x22)));
        assert_eq!(lookup_key("up"), Some(ext(0x26)));
        assert_eq!(lookup_key("Delete"), Some(ext(0x2E)));
        assert_eq!(lookup_key("CAPSLOCK").unwrap().vk, 0x14);
        assert_eq!(lookup_key("BACKSLASH").unwrap().vk, 0xDC);
        assert_eq!(lookup_key("grave").unwrap().vk, 0xC0);
        assert!(lookup_key("VOLUMEUP").unwrap().vk_only);
    }

    #[test]
    fn function_and_numpad_keys() {
        assert_eq!(lookup_key("F1").unwrap().vk, 0x70);
        assert_eq!(lookup_key("f3").unwrap().vk, 0x72);
        assert_eq!(lookup_key("F24").unwrap().vk, 0x87);
        assert_eq!(lookup_key("F25"), None);
        assert_eq!(lookup_key("F0"), None);
        assert_eq!(lookup_key("F01"), None);
        assert_eq!(lookup_key("NUMPAD0").unwrap().vk, 0x60);
        assert_eq!(lookup_key("numpad_7").unwrap().vk, 0x67);
        assert_eq!(lookup_key("NUMPADENTER"), Some(ext(0x0D)));
        assert_eq!(lookup_key("NUMPADDIVIDE"), Some(ext(0x6F)));
    }

    #[test]
    fn punctuation_chars() {
        assert_eq!(lookup_key("-").unwrap().vk, 0xBD);
        assert_eq!(lookup_key("=").unwrap().vk, 0xBB);
        assert_eq!(lookup_key(",").unwrap().vk, 0xBC);
        assert_eq!(lookup_key(".").unwrap().vk, 0xBE);
        assert_eq!(lookup_key("/").unwrap().vk, 0xBF);
        assert_eq!(lookup_key(";").unwrap().vk, 0xBA);
        assert_eq!(lookup_key("'").unwrap().vk, 0xDE);
        assert_eq!(lookup_key("[").unwrap().vk, 0xDB);
        assert_eq!(lookup_key("]").unwrap().vk, 0xDD);
        assert_eq!(lookup_key("\\").unwrap().vk, 0xDC);
        assert_eq!(lookup_key("`").unwrap().vk, 0xC0);
        assert_eq!(lookup_key(" ").unwrap().vk, 0x20);
    }

    #[test]
    fn unknown_keys() {
        assert_eq!(lookup_key(""), None);
        assert_eq!(lookup_key("   "), None);
        assert_eq!(lookup_key("NOPE"), None);
        assert_eq!(lookup_key("é"), None);
    }

    fn action(key: &str, t: KeyActionType, hold: i64) -> KeyAction {
        KeyAction {
            key: key.to_string(),
            r#type: t as i32,
            hold_ms: hold,
            ..Default::default()
        }
    }

    #[test]
    fn plan_tap_press_release_and_text() {
        let req = SendKeysRequest {
            actions: vec![
                action("W", KeyActionType::Tap, 0),
                action("LSHIFT", KeyActionType::Press, 0),
                action("LSHIFT", KeyActionType::Release, 0),
            ],
            text: "oi".to_string(),
            interval_ms: 10,
            ..Default::default()
        };
        let steps = plan(&req).unwrap();
        let w = lookup_key("W").unwrap();
        let s = lookup_key("LSHIFT").unwrap();
        let iv = Duration::from_millis(10);
        assert_eq!(
            steps,
            vec![
                KeyStep::Down(w),
                KeyStep::Sleep(Duration::from_millis(30)),
                KeyStep::Up(w),
                KeyStep::Sleep(iv),
                KeyStep::Down(s),
                KeyStep::Sleep(iv),
                KeyStep::Up(s),
                KeyStep::Sleep(iv),
                KeyStep::Text("oi".to_string(), iv),
            ]
        );
    }

    #[test]
    fn plan_rejects_bad_input() {
        let bad_key = SendKeysRequest {
            actions: vec![action("NOPE", KeyActionType::Tap, 0)],
            ..Default::default()
        };
        assert!(matches!(
            plan(&bad_key),
            Err(MediaError::InvalidArgument(_))
        ));

        let mut bad_type = action("W", KeyActionType::Tap, 0);
        bad_type.r#type = 99;
        let req = SendKeysRequest {
            actions: vec![bad_type],
            ..Default::default()
        };
        assert!(matches!(plan(&req), Err(MediaError::InvalidArgument(_))));

        let req = SendKeysRequest {
            actions: vec![action("W", KeyActionType::Tap, -5)],
            ..Default::default()
        };
        assert!(matches!(plan(&req), Err(MediaError::InvalidArgument(_))));

        let req = SendKeysRequest {
            interval_ms: -1,
            ..Default::default()
        };
        assert!(matches!(plan(&req), Err(MediaError::InvalidArgument(_))));
    }
}
