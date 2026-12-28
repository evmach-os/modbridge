//! Mouse virtual: validação de `SendMouseRequest` e envio via `SendInput`.

#![cfg_attr(not(windows), allow(dead_code))]

use std::time::Duration;

use mb_proto::v1::{MouseActionType, SendMouseRequest};

use super::{MAX_ACTIONS, tap_hold, validate_ms};
use crate::MediaError;

/// Botão do mouse.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Button {
    Left,
    Right,
    Middle,
    X1,
    X2,
}

impl Button {
    /// Nome do botão (vazio = esquerdo).
    pub(crate) fn parse(name: &str) -> Option<Button> {
        let n = name.trim().to_ascii_lowercase();
        Some(match n.as_str() {
            "" | "left" | "l" | "esquerdo" => Button::Left,
            "right" | "r" | "direito" => Button::Right,
            "middle" | "m" | "meio" | "wheel" => Button::Middle,
            "x1" | "back" | "xbutton1" => Button::X1,
            "x2" | "forward" | "xbutton2" => Button::X2,
            _ => return None,
        })
    }

    /// (flag de pressionar, flag de soltar, mouseData).
    pub(crate) fn flags(self) -> (u32, u32, u32) {
        const LEFTDOWN: u32 = 0x0002;
        const LEFTUP: u32 = 0x0004;
        const RIGHTDOWN: u32 = 0x0008;
        const RIGHTUP: u32 = 0x0010;
        const MIDDLEDOWN: u32 = 0x0020;
        const MIDDLEUP: u32 = 0x0040;
        const XDOWN: u32 = 0x0080;
        const XUP: u32 = 0x0100;
        match self {
            Button::Left => (LEFTDOWN, LEFTUP, 0),
            Button::Right => (RIGHTDOWN, RIGHTUP, 0),
            Button::Middle => (MIDDLEDOWN, MIDDLEUP, 0),
            Button::X1 => (XDOWN, XUP, 1), // XBUTTON1
            Button::X2 => (XDOWN, XUP, 2), // XBUTTON2
        }
    }
}

/// Passo de uma sequência de mouse já validada.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum MouseStep {
    MoveRelative(i32, i32),
    /// Coordenadas de tela (área de trabalho virtual), convertidas na hora do envio.
    MoveAbsolute(i32, i32),
    Down(Button),
    Up(Button),
    /// Cliques de roda (positivo = para cima).
    Wheel(i32),
    Sleep(Duration),
}

/// Limite de cliques de roda por ação.
const MAX_WHEEL: i32 = 1_000;
/// Limite de deslocamento relativo por ação (pixels).
const MAX_REL: i32 = 100_000;

/// Valida a requisição e produz a sequência de passos (sem efeitos colaterais).
pub(crate) fn plan(req: &SendMouseRequest) -> Result<Vec<MouseStep>, MediaError> {
    if req.actions.len() > MAX_ACTIONS {
        return Err(MediaError::invalid(format!(
            "no máximo {MAX_ACTIONS} ações por requisição (recebidas {})",
            req.actions.len()
        )));
    }
    let interval = validate_ms(req.interval_ms, "interval_ms")?;
    let mut steps = Vec::with_capacity(req.actions.len() * 3);
    for (i, a) in req.actions.iter().enumerate() {
        let kind = MouseActionType::try_from(a.r#type).map_err(|_| {
            MediaError::invalid(format!(
                "tipo de ação de mouse inválido: {} (ação {i})",
                a.r#type
            ))
        })?;
        if i > 0 && !interval.is_zero() {
            steps.push(MouseStep::Sleep(interval));
        }
        let button = || {
            Button::parse(&a.button).ok_or_else(|| {
                MediaError::invalid(format!(
                    "botão desconhecido: \"{}\" (use left, right, middle, x1 ou x2; ação {i})",
                    a.button
                ))
            })
        };
        match kind {
            MouseActionType::MoveRelative => {
                if a.x.abs() > MAX_REL || a.y.abs() > MAX_REL {
                    return Err(MediaError::invalid(format!(
                        "deslocamento relativo grande demais ({}, {}) (ação {i})",
                        a.x, a.y
                    )));
                }
                steps.push(MouseStep::MoveRelative(a.x, a.y));
            }
            MouseActionType::MoveAbsolute => steps.push(MouseStep::MoveAbsolute(a.x, a.y)),
            MouseActionType::ButtonTap => {
                let b = button()?;
                let hold = tap_hold(a.hold_ms)?;
                steps.push(MouseStep::Down(b));
                steps.push(MouseStep::Sleep(hold));
                steps.push(MouseStep::Up(b));
            }
            MouseActionType::ButtonPress => steps.push(MouseStep::Down(button()?)),
            MouseActionType::ButtonRelease => steps.push(MouseStep::Up(button()?)),
            MouseActionType::Wheel => {
                if a.wheel.abs() > MAX_WHEEL {
                    return Err(MediaError::invalid(format!(
                        "wheel deve estar entre -{MAX_WHEEL} e {MAX_WHEEL} (ação {i})"
                    )));
                }
                if a.wheel != 0 {
                    steps.push(MouseStep::Wheel(a.wheel));
                }
            }
        }
    }
    Ok(steps)
}

/// Normaliza coordenadas de tela para 0..=65535 sobre a área de trabalho virtual.
/// `desk` = (x, y, largura, altura). `None` se o ponto estiver fora.
pub(crate) fn normalize_absolute(x: i32, y: i32, desk: (i32, i32, i32, i32)) -> Option<(i32, i32)> {
    let (vx, vy, vw, vh) = desk;
    if x < vx || y < vy || x >= vx + vw || y >= vy + vh {
        return None;
    }
    let span_x = (vw - 1).max(1) as i64;
    let span_y = (vh - 1).max(1) as i64;
    let nx = ((x - vx) as i64 * 65_535 + span_x / 2) / span_x;
    let ny = ((y - vy) as i64 * 65_535 + span_y / 2) / span_y;
    Some((nx.clamp(0, 65_535) as i32, ny.clamp(0, 65_535) as i32))
}

/// Envia a requisição (Windows).
#[cfg(windows)]
pub(crate) async fn send_mouse(req: SendMouseRequest) -> Result<(), MediaError> {
    let steps = plan(&req)?;
    // Coordenadas absolutas são validadas antes de qualquer envio.
    let desk = crate::win::virtual_desktop();
    for s in &steps {
        if let MouseStep::MoveAbsolute(x, y) = *s {
            if normalize_absolute(x, y, desk).is_none() {
                return Err(MediaError::invalid(format!(
                    "ponto ({x}, {y}) fora da área de trabalho virtual {}x{} em ({}, {})",
                    desk.2, desk.3, desk.0, desk.1
                )));
            }
        }
    }
    // Cliques e roda vão para a janela sob o cursor: centraliza o cursor na janela focada, a
    // menos que o próprio pedido posicione o cursor em coordenadas absolutas.
    let clicks = steps.iter().any(|s| {
        matches!(
            s,
            MouseStep::Down(_) | MouseStep::Up(_) | MouseStep::Wheel(_)
        )
    });
    let positions = steps
        .iter()
        .any(|s| matches!(s, MouseStep::MoveAbsolute(..)));
    super::focus_window(&req.focus_window, clicks && !positions).await?;
    if steps.is_empty() {
        return Ok(());
    }
    crate::util::run_detached(async move { execute(steps).await }).await
}

#[cfg(windows)]
async fn execute(steps: Vec<MouseStep>) -> Result<(), MediaError> {
    use super::sendinput::{mouse_event, send};

    const MOVE: u32 = 0x0001;
    const ABSOLUTE: u32 = 0x8000;
    const VIRTUALDESK: u32 = 0x4000;
    const WHEEL: u32 = 0x0800;
    const WHEEL_DELTA: i32 = 120;

    let mut held: Vec<Button> = Vec::new();
    let result: Result<(), MediaError> = async {
        for step in steps {
            match step {
                MouseStep::MoveRelative(dx, dy) => send(&[mouse_event(dx, dy, 0, MOVE)])?,
                MouseStep::MoveAbsolute(x, y) => {
                    let desk = crate::win::virtual_desktop();
                    let (nx, ny) = normalize_absolute(x, y, desk).ok_or_else(|| {
                        MediaError::invalid(format!("ponto ({x}, {y}) fora da área de trabalho"))
                    })?;
                    send(&[mouse_event(nx, ny, 0, MOVE | ABSOLUTE | VIRTUALDESK)])?;
                }
                MouseStep::Down(b) => {
                    let (down, _, data) = b.flags();
                    send(&[mouse_event(0, 0, data, down)])?;
                    held.push(b);
                }
                MouseStep::Up(b) => {
                    let (_, up, data) = b.flags();
                    send(&[mouse_event(0, 0, data, up)])?;
                    held.retain(|h| *h != b);
                }
                MouseStep::Wheel(clicks) => {
                    let delta = clicks.saturating_mul(WHEEL_DELTA);
                    send(&[mouse_event(0, 0, delta as u32, WHEEL)])?;
                }
                MouseStep::Sleep(d) => tokio::time::sleep(d).await,
            }
        }
        Ok::<(), MediaError>(())
    }
    .await;
    if result.is_err() {
        for b in held.drain(..) {
            let (_, up, data) = b.flags();
            let _ = send(&[mouse_event(0, 0, data, up)]);
        }
    }
    result
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_proto::v1::MouseAction;

    fn act(t: MouseActionType) -> MouseAction {
        MouseAction {
            r#type: t as i32,
            ..Default::default()
        }
    }

    #[test]
    fn buttons_parse() {
        assert_eq!(Button::parse(""), Some(Button::Left));
        assert_eq!(Button::parse("LEFT"), Some(Button::Left));
        assert_eq!(Button::parse("right"), Some(Button::Right));
        assert_eq!(Button::parse("Middle"), Some(Button::Middle));
        assert_eq!(Button::parse("x1"), Some(Button::X1));
        assert_eq!(Button::parse("X2"), Some(Button::X2));
        assert_eq!(Button::parse("foo"), None);
        assert_eq!(Button::X2.flags(), (0x80, 0x100, 2));
    }

    #[test]
    fn plan_builds_steps() {
        let mut tap = act(MouseActionType::ButtonTap);
        tap.button = "right".into();
        tap.hold_ms = 50;
        let mut mv = act(MouseActionType::MoveRelative);
        mv.x = 10;
        mv.y = -5;
        let mut wheel = act(MouseActionType::Wheel);
        wheel.wheel = -3;
        let req = SendMouseRequest {
            actions: vec![mv, tap, wheel],
            ..Default::default()
        };
        let steps = plan(&req).unwrap();
        assert_eq!(
            steps,
            vec![
                MouseStep::MoveRelative(10, -5),
                MouseStep::Down(Button::Right),
                MouseStep::Sleep(Duration::from_millis(50)),
                MouseStep::Up(Button::Right),
                MouseStep::Wheel(-3),
            ]
        );
    }

    #[test]
    fn plan_rejects_bad_input() {
        let mut b = act(MouseActionType::ButtonPress);
        b.button = "banana".into();
        let req = SendMouseRequest {
            actions: vec![b],
            ..Default::default()
        };
        assert!(matches!(plan(&req), Err(MediaError::InvalidArgument(_))));

        let mut t = act(MouseActionType::Wheel);
        t.r#type = 42;
        let req = SendMouseRequest {
            actions: vec![t],
            ..Default::default()
        };
        assert!(matches!(plan(&req), Err(MediaError::InvalidArgument(_))));

        let mut w = act(MouseActionType::Wheel);
        w.wheel = 5000;
        let req = SendMouseRequest {
            actions: vec![w],
            ..Default::default()
        };
        assert!(plan(&req).is_err());
    }

    #[test]
    fn absolute_normalization() {
        let desk = (0, 0, 1920, 1080);
        assert_eq!(normalize_absolute(0, 0, desk), Some((0, 0)));
        assert_eq!(normalize_absolute(1919, 1079, desk), Some((65_535, 65_535)));
        let (nx, ny) = normalize_absolute(960, 540, desk).unwrap();
        assert!((nx - 32_785).abs() < 40, "{nx}");
        assert!((ny - 32_798).abs() < 60, "{ny}");
        assert_eq!(normalize_absolute(1920, 0, desk), None);
        assert_eq!(normalize_absolute(-1, 0, desk), None);
        // monitor à esquerda do primário
        let desk2 = (-1280, 0, 3200, 1080);
        assert_eq!(normalize_absolute(-1280, 0, desk2), Some((0, 0)));
        assert!(normalize_absolute(-10, 10, desk2).is_some());
    }
}
