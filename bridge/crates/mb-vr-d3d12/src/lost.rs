//! Por que o jogo perdeu a placa de vídeo, para o log.

use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::*;
use windows::core::HRESULT;
#[cfg(debug_assertions)]
use windows::core::Interface;

fn name(code: HRESULT) -> &'static str {
    match code {
        DXGI_ERROR_DEVICE_HUNG => "um comando inválido, ou memória já solta",
        DXGI_ERROR_DEVICE_REMOVED => "a placa saiu, ou o driver foi trocado",
        DXGI_ERROR_DEVICE_RESET => "um comando malfeito",
        DXGI_ERROR_DRIVER_INTERNAL_ERROR => "erro dentro do driver",
        _ => "motivo desconhecido",
    }
}

pub fn why(device: &ID3D12Device) -> String {
    // SAFETY: device vivo; um device perdido ainda responde a isto.
    let Err(e) = (unsafe { device.GetDeviceRemovedReason() }) else {
        return "a placa ainda responde".into();
    };
    let text = format!("{} ({:#010x})", name(e.code()), e.code().0);
    #[cfg(debug_assertions)]
    let text = text + &details(device).unwrap_or_default();
    text
}

/// Só para testes: guarda os últimos comandos e a memória solta. Só vale para um device criado depois.
#[cfg(debug_assertions)]
pub fn keep_details() -> windows::core::Result<()> {
    let mut settings: Option<ID3D12DeviceRemovedExtendedDataSettings> = None;
    // SAFETY: chamada comum, sem device.
    unsafe {
        D3D12GetDebugInterface(&mut settings)?;
        if let Some(s) = settings {
            s.SetAutoBreadcrumbsEnablement(D3D12_DRED_ENABLEMENT_FORCED_ON);
            s.SetPageFaultEnablement(D3D12_DRED_ENABLEMENT_FORCED_ON);
        }
    }
    Ok(())
}

/// Só para testes: diz por que a placa se perdeu assim que acontece, mesmo se o jogo parar ali e não chegar ao próximo quadro.
#[cfg(debug_assertions)]
pub(crate) fn watch(device: &ID3D12Device, log: &crate::Log) {
    static ONCE: std::sync::Once = std::sync::Once::new();
    let (device, log) = (device.clone(), log.clone());
    let work = move || {
        let every = std::time::Duration::from_millis(100);
        // SAFETY: device vivo: esta thread segura uma referência.
        while unsafe { device.GetDeviceRemovedReason() }.is_ok() {
            std::thread::sleep(every);
        }
        log.line(format!("vigia da placa: {}", why(&device)));
    };
    ONCE.call_once(|| {
        let _ = std::thread::Builder::new()
            .name("modbridge-vigia".into())
            .spawn(work);
    });
}

#[cfg(debug_assertions)]
fn details(device: &ID3D12Device) -> Option<String> {
    const MANY: usize = 12;
    let data: ID3D12DeviceRemovedExtendedData = device.cast().ok()?;
    let mut text = String::new();
    // SAFETY: as listas são do device, que está vivo, e ninguém mais as muda depois da perda.
    unsafe {
        if let Ok(fault) = data.GetPageFaultAllocationOutput() {
            text += &format!("; endereço {:#x}", fault.PageFaultVA);
            let lists = [
                ("vivas", fault.pHeadExistingAllocationNode),
                ("soltas há pouco", fault.pHeadRecentFreedAllocationNode),
            ];
            for (what, head) in lists {
                let nodes = std::iter::successors(head.as_ref(), |n| n.pNext.as_ref());
                let names: Vec<_> = (nodes.take(MANY))
                    .map(|n| {
                        let name = n.ObjectNameW;
                        let name = (!name.is_null()).then(|| name.to_string().unwrap_or_default());
                        format!("{} {:?}", n.AllocationType.0, name.unwrap_or_default())
                    })
                    .collect();
                text += &format!("; {what}: [{}]", names.join(", "));
            }
        }
        if let Ok(crumbs) = data.GetAutoBreadcrumbsOutput() {
            let head = crumbs.pHeadAutoBreadcrumbNode;
            let nodes = std::iter::successors(head.as_ref(), |n| n.pNext.as_ref());
            for n in nodes {
                let done = n.pLastBreadcrumbValue.as_ref().copied().unwrap_or(0);
                // Nem começou, ou terminou.
                if done == 0 || done >= n.BreadcrumbCount || n.pCommandHistory.is_null() {
                    continue;
                }
                let from = done.saturating_sub(6);
                let last = (from..(done + 3).min(n.BreadcrumbCount))
                    .map(|i| {
                        let op = n.pCommandHistory.add(i as usize).read().0;
                        format!("{}{op}", if i == done { ">" } else { "" })
                    })
                    .collect::<Vec<_>>()
                    .join(" ");
                text += &format!("; lista parada em {done}/{}: {last}", n.BreadcrumbCount);
            }
        }
    }
    Some(text)
}
