//! Controle virtual Xbox 360 via ViGEmBus (`vigem-client`).
//!
//! O mapeamento `GamepadState` → relatório XInput é independente de plataforma; o envio usa um
//! [`GamepadManager`] (Windows) que conecta ao driver de forma preguiçosa e mantém até 4 alvos.

#![cfg_attr(not(windows), allow(dead_code))]

use mb_proto::v1::GamepadState;

use crate::MediaError;

/// Número máximo de controles virtuais (como no XInput).
pub(crate) const MAX_PADS: usize = 4;

/// Relatório XInput (mesmo layout de `XINPUT_GAMEPAD`).
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub(crate) struct PadReport {
    pub buttons: u16,
    pub left_trigger: u8,
    pub right_trigger: u8,
    pub thumb_lx: i16,
    pub thumb_ly: i16,
    pub thumb_rx: i16,
    pub thumb_ry: i16,
}

/// Bit XInput do botão (nomes do proto + apelidos comuns).
pub(crate) fn button_bit(name: &str) -> Option<u16> {
    let n: String = name
        .trim()
        .chars()
        .filter(|c| !matches!(c, '-' | ' '))
        .collect::<String>()
        .to_ascii_uppercase();
    Some(match n.as_str() {
        "DPAD_UP" | "DPADUP" | "UP" => 0x0001,
        "DPAD_DOWN" | "DPADDOWN" | "DOWN" => 0x0002,
        "DPAD_LEFT" | "DPADLEFT" | "LEFT" => 0x0004,
        "DPAD_RIGHT" | "DPADRIGHT" | "RIGHT" => 0x0008,
        "START" | "MENU" => 0x0010,
        "BACK" | "SELECT" | "VIEW" => 0x0020,
        "LS" | "L3" | "LEFT_THUMB" | "LTHUMB" => 0x0040,
        "RS" | "R3" | "RIGHT_THUMB" | "RTHUMB" => 0x0080,
        "LB" | "L1" | "LEFT_SHOULDER" => 0x0100,
        "RB" | "R1" | "RIGHT_SHOULDER" => 0x0200,
        "GUIDE" | "HOME" | "XBOX" => 0x0400,
        "A" => 0x1000,
        "B" => 0x2000,
        "X" => 0x4000,
        "Y" => 0x8000,
        _ => return None,
    })
}

fn axis(v: f32, field: &str) -> Result<i16, MediaError> {
    if !v.is_finite() {
        return Err(MediaError::invalid(format!(
            "{field} precisa ser um número finito"
        )));
    }
    let v = v.clamp(-1.0, 1.0);
    if v <= -1.0 {
        return Ok(i16::MIN);
    }
    Ok((v * 32_767.0).round() as i16)
}

fn trigger(v: f32, field: &str) -> Result<u8, MediaError> {
    if !v.is_finite() {
        return Err(MediaError::invalid(format!(
            "{field} precisa ser um número finito"
        )));
    }
    Ok((v.clamp(0.0, 1.0) * 255.0).round() as u8)
}

/// Converte o estado do proto (analógicos em [-1, 1], gatilhos em [0, 1]) para o relatório.
/// Valores fora do intervalo são limitados; NaN/infinito e botões desconhecidos são erro.
pub(crate) fn map_state(state: &GamepadState) -> Result<PadReport, MediaError> {
    let mut buttons = 0u16;
    for b in &state.buttons {
        let bit = button_bit(b).ok_or_else(|| {
            MediaError::invalid(format!(
                "botão de controle desconhecido: \"{b}\" (use A, B, X, Y, LB, RB, BACK, START, \
                 GUIDE, LS, RS, DPAD_UP, DPAD_DOWN, DPAD_LEFT, DPAD_RIGHT)"
            ))
        })?;
        buttons |= bit;
    }
    Ok(PadReport {
        buttons,
        left_trigger: trigger(state.left_trigger, "left_trigger")?,
        right_trigger: trigger(state.right_trigger, "right_trigger")?,
        thumb_lx: axis(state.left_x, "left_x")?,
        thumb_ly: axis(state.left_y, "left_y")?,
        thumb_rx: axis(state.right_x, "right_x")?,
        thumb_ry: axis(state.right_y, "right_y")?,
    })
}

#[cfg(windows)]
#[allow(unused_imports)]
pub(crate) use imp::{GamepadManager, PadStatus};

#[cfg(windows)]
mod imp {
    use std::sync::Arc;

    use mb_proto::v1::SendGamepadRequest;
    use parking_lot::Mutex;
    use tracing::{debug, info, warn};
    use vigem_client::{Client, TargetId, XButtons, XGamepad, Xbox360Wired};

    use super::{MAX_PADS, PadReport, map_state};
    use crate::MediaError;
    use crate::input::{DEFAULT_HOLD, validate_ms};

    /// Disponibilidade do controle virtual (para `InputStatus` e `capabilities`).
    #[derive(Debug, Clone, Default)]
    pub(crate) struct PadStatus {
        pub available: bool,
        pub reason: String,
        pub version: Option<String>,
    }

    struct Backend {
        client: Option<Arc<Client>>,
        pads: [Option<Xbox360Wired<Arc<Client>>>; MAX_PADS],
    }

    impl Backend {
        fn client(&mut self) -> Result<Arc<Client>, MediaError> {
            if let Some(c) = &self.client {
                return Ok(c.clone());
            }
            let c = Arc::new(Client::connect().map_err(map_vigem)?);
            self.client = Some(c.clone());
            Ok(c)
        }

        fn reset(&mut self) {
            for p in self.pads.iter_mut() {
                *p = None;
            }
            self.client = None;
        }

        fn update_once(&mut self, index: usize, report: &XGamepad) -> Result<(), MediaError> {
            if self.pads[index].is_none() {
                let client = self.client()?;
                let mut target = Xbox360Wired::new(client, TargetId::XBOX360_WIRED);
                target.plugin().map_err(map_vigem)?;
                target.wait_ready().map_err(map_vigem)?;
                info!(pad = index, "controle virtual Xbox 360 conectado");
                self.pads[index] = Some(target);
            }
            let Some(target) = self.pads[index].as_mut() else {
                return Err(MediaError::failed("alvo do controle virtual ausente"));
            };
            // Logo depois de plugin + wait_ready, o driver ainda pode recusar o primeiro relatório
            // (TargetNotReady ou win error 259) por alguns milissegundos. Isso é transitório:
            // repetir aqui, em vez de recriar o alvo (que plugaria outro controle e cairia na
            // mesma corrida).
            let deadline = std::time::Instant::now() + std::time::Duration::from_millis(1000);
            loop {
                match target.update(report) {
                    Ok(()) => return Ok(()),
                    Err(e) if is_transient(&e) && std::time::Instant::now() < deadline => {
                        std::thread::sleep(std::time::Duration::from_millis(15));
                    }
                    Err(e) => return Err(map_vigem(e)),
                }
            }
        }

        /// Atualiza o controle `index`; em erro, recria o alvo (e a conexão) uma vez.
        fn update(&mut self, index: usize, report: &XGamepad) -> Result<(), MediaError> {
            match self.update_once(index, report) {
                Ok(()) => Ok(()),
                Err(MediaError::Unavailable(r)) => Err(MediaError::Unavailable(r)),
                Err(first) => {
                    debug!(pad = index, error = %first, "falha no controle virtual; recriando");
                    self.pads[index] = None;
                    if matches!(first, MediaError::Failed(_)) {
                        self.client = None;
                    }
                    self.update_once(index, report)
                }
            }
        }
    }

    /// Erros do driver que só significam "o controle recém-plugado ainda não está pronto".
    fn is_transient(e: &vigem_client::Error) -> bool {
        /// STATUS_PENDING devolvido pelo ViGEmBus enquanto o dispositivo é exposto ao XInput.
        const PENDING: u32 = 259;
        matches!(
            e,
            vigem_client::Error::TargetNotReady | vigem_client::Error::WinError(PENDING)
        )
    }

    fn to_xgamepad(r: &PadReport) -> XGamepad {
        XGamepad {
            buttons: XButtons { raw: r.buttons },
            left_trigger: r.left_trigger,
            right_trigger: r.right_trigger,
            thumb_lx: r.thumb_lx,
            thumb_ly: r.thumb_ly,
            thumb_rx: r.thumb_rx,
            thumb_ry: r.thumb_ry,
        }
    }

    pub(crate) fn map_vigem(e: vigem_client::Error) -> MediaError {
        match e {
            vigem_client::Error::BusNotFound => MediaError::unavailable(
                "driver ViGEmBus não encontrado; instale com `modbridge setup gamepad`",
            ),
            vigem_client::Error::BusVersionMismatch => MediaError::unavailable(
                "versão do driver ViGEmBus incompatível; atualize com `modbridge setup gamepad`",
            ),
            vigem_client::Error::BusAccessFailed(code) => MediaError::unavailable(format!(
                "acesso ao driver ViGEmBus falhou (erro Win32 {code})"
            )),
            vigem_client::Error::NoFreeSlot => {
                MediaError::failed("o ViGEmBus não tem slots livres para novos controles")
            }
            other => MediaError::failed(format!("ViGEmBus: {other}")),
        }
    }

    /// Dono dos controles virtuais.
    pub(crate) struct GamepadManager {
        backend: Arc<Mutex<Backend>>,
        status: Arc<Mutex<PadStatus>>,
    }

    impl GamepadManager {
        pub(crate) fn new() -> Self {
            GamepadManager {
                backend: Arc::new(Mutex::new(Backend {
                    client: None,
                    pads: [None, None, None, None],
                })),
                status: Arc::new(Mutex::new(PadStatus {
                    available: false,
                    reason: "detecção do ViGEmBus ainda não executada".to_string(),
                    version: None,
                })),
            }
        }

        pub(crate) fn status(&self) -> PadStatus {
            self.status.lock().clone()
        }

        pub(crate) fn set_available(&self, version: Option<String>) {
            let mut s = self.status.lock();
            s.available = true;
            s.reason.clear();
            if version.is_some() {
                s.version = version;
            }
        }

        pub(crate) fn set_unavailable(&self, reason: String, version: Option<String>) {
            let mut s = self.status.lock();
            s.available = false;
            s.reason = reason;
            if version.is_some() {
                s.version = version;
            }
        }

        /// Implementa `Input.SendGamepad`.
        pub(crate) async fn send(&self, req: SendGamepadRequest) -> Result<(), MediaError> {
            let index = req.pad_index as usize;
            if index >= MAX_PADS {
                return Err(MediaError::invalid(format!(
                    "pad_index deve estar entre 0 e {} (recebido {})",
                    MAX_PADS - 1,
                    req.pad_index
                )));
            }
            let hold = validate_ms(req.hold_ms, "hold_ms")?;
            let report = map_state(&req.state.clone().unwrap_or_default())?;
            let release_after = req.release_after;
            let backend = self.backend.clone();
            let status = self.status.clone();

            crate::util::run_detached(async move {
                apply(&backend, &status, index, report).await?;
                if release_after {
                    let d = if hold.is_zero() { DEFAULT_HOLD } else { hold };
                    tokio::time::sleep(d).await;
                    apply(&backend, &status, index, PadReport::default()).await?;
                } else if !hold.is_zero() {
                    tokio::time::sleep(hold).await;
                }
                Ok(())
            })
            .await
        }

        /// Desconecta todos os controles virtuais.
        pub(crate) fn shutdown(&self) {
            self.backend.lock().reset();
        }
    }

    async fn apply(
        backend: &Arc<Mutex<Backend>>,
        status: &Arc<Mutex<PadStatus>>,
        index: usize,
        report: PadReport,
    ) -> Result<(), MediaError> {
        let b = backend.clone();
        let result = tokio::task::spawn_blocking(move || {
            let x = to_xgamepad(&report);
            b.lock().update(index, &x)
        })
        .await?;
        match &result {
            Ok(()) => {
                let mut s = status.lock();
                if !s.available {
                    s.available = true;
                    s.reason.clear();
                }
            }
            Err(MediaError::Unavailable(reason)) => {
                warn!(%reason, "controle virtual indisponível");
                let mut s = status.lock();
                s.available = false;
                s.reason = reason.clone();
            }
            Err(_) => {}
        }
        result
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn buttons_map_to_xinput_bits() {
        assert_eq!(button_bit("A"), Some(0x1000));
        assert_eq!(button_bit("y"), Some(0x8000));
        assert_eq!(button_bit("LB"), Some(0x0100));
        assert_eq!(button_bit("RB"), Some(0x0200));
        assert_eq!(button_bit("BACK"), Some(0x0020));
        assert_eq!(button_bit("START"), Some(0x0010));
        assert_eq!(button_bit("GUIDE"), Some(0x0400));
        assert_eq!(button_bit("LS"), Some(0x0040));
        assert_eq!(button_bit("RS"), Some(0x0080));
        assert_eq!(button_bit("DPAD_UP"), Some(0x0001));
        assert_eq!(button_bit("dpad_down"), Some(0x0002));
        assert_eq!(button_bit("DPAD_LEFT"), Some(0x0004));
        assert_eq!(button_bit("DPAD_RIGHT"), Some(0x0008));
        assert_eq!(button_bit("LT"), None);
        assert_eq!(button_bit("Z"), None);
    }

    #[test]
    fn state_maps_axes_and_triggers() {
        let st = GamepadState {
            buttons: vec!["A".into(), "X".into()],
            left_x: 1.0,
            left_y: -1.0,
            right_x: 0.5,
            right_y: 2.0, // limitado a 1
            left_trigger: 1.0,
            right_trigger: 0.5,
            ..Default::default()
        };
        let r = map_state(&st).unwrap();
        assert_eq!(r.buttons, 0x5000);
        assert_eq!(r.thumb_lx, 32_767);
        assert_eq!(r.thumb_ly, i16::MIN);
        assert_eq!(r.thumb_rx, 16_384);
        assert_eq!(r.thumb_ry, 32_767);
        assert_eq!(r.left_trigger, 255);
        assert_eq!(r.right_trigger, 128);
        assert_eq!(
            map_state(&GamepadState::default()).unwrap(),
            PadReport::default()
        );
    }

    #[test]
    fn state_rejects_bad_values() {
        let st = GamepadState {
            left_x: f32::NAN,
            ..Default::default()
        };
        assert!(matches!(
            map_state(&st),
            Err(MediaError::InvalidArgument(_))
        ));
        let st = GamepadState {
            buttons: vec!["TURBO".into()],
            ..Default::default()
        };
        assert!(matches!(
            map_state(&st),
            Err(MediaError::InvalidArgument(_))
        ));
    }
}
