//! Repasse dos eventos das ferramentas de mídia (`media.*`, CONTRACTS §15) para o barramento de
//! eventos do core (`Events.Subscribe` os entrega como qualquer outro evento do bridge).
//!
//! Um repasse por par (`Media`, `Core`), mesmo que o roteador seja montado mais de uma vez
//! (named pipe + TCP). Termina quando o servidor encerra (token de shutdown) ou quando o `Media`
//! é descartado.

use std::sync::{Arc, Mutex, Weak};

use mb_core::Core;
use mb_media::Media;
use tokio::sync::broadcast::error::RecvError;
use tracing::{debug, warn};

use crate::context::ControlContext;

type ForwarderKey = (Weak<Media>, Weak<Core>);

/// Repasses ativos.
static ACTIVE: Mutex<Vec<ForwarderKey>> = Mutex::new(Vec::new());

fn same(key: &ForwarderKey, media: *const Media, core: *const Core) -> bool {
    std::ptr::eq(key.0.as_ptr(), media) && std::ptr::eq(key.1.as_ptr(), core)
}

/// Garante que os `MediaEvent`s do `Media` do contexto cheguem em `core.events()`.
/// Sem mídia (`--no-media`) ou fora de um runtime tokio, não faz nada.
pub(crate) fn ensure_forwarder(ctx: &ControlContext) {
    let Some(media) = ctx.media.as_ref() else {
        return;
    };
    let Ok(handle) = tokio::runtime::Handle::try_current() else {
        debug!("sem runtime tokio; repasse dos eventos de mídia não iniciado");
        return;
    };
    let media_ptr = Arc::as_ptr(media);
    let core_ptr = Arc::as_ptr(&ctx.core);
    {
        let mut active = ACTIVE.lock().unwrap_or_else(|p| p.into_inner());
        active.retain(|(m, c)| m.strong_count() > 0 && c.strong_count() > 0);
        if active.iter().any(|k| same(k, media_ptr, core_ptr)) {
            return;
        }
        active.push((Arc::downgrade(media), Arc::downgrade(&ctx.core)));
    }

    let mut rx = media.subscribe_media_events();
    let core = ctx.core.clone();
    let media_weak = Arc::downgrade(media);
    let token = ctx.shutdown_token().clone();
    handle.spawn(async move {
        loop {
            tokio::select! {
                _ = token.cancelled() => break,
                received = rx.recv() => match received {
                    Ok(ev) => core.events().publish(ev.into_event()),
                    Err(RecvError::Lagged(lost)) => {
                        warn!(lost, "eventos de mídia descartados (repasse atrasado)");
                    }
                    Err(RecvError::Closed) => break,
                },
            }
        }
        let mut active = ACTIVE.lock().unwrap_or_else(|p| p.into_inner());
        active.retain(|k| !same(k, media_weak.as_ptr(), Arc::as_ptr(&core)));
        debug!("repasse dos eventos de mídia encerrado");
    });
}
