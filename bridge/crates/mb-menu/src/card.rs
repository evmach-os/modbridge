//! O que a placa deste computador e os arquivos já baixados permitem: o que não daria certo não aparece no menu. A mesma regra está no
//! programa (`GraphicsCard`, no host).

use std::path::Path;

/// O que pode ser oferecido.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Can {
    pub dlss: bool,
    /// Os quadros gerados da NVIDIA.
    pub nvidia: bool,
    /// Os da Intel.
    pub xess: bool,
}

/// Uma placa: fabricante, número e nome.
type Card = (u32, u32, String);

/// A NVIDIA numera as placas em ordem de geração, e a RTX 40 começa aqui.
const FIRST_RTX_40: u32 = 0x2600;

fn is_rtx((vendor, _, name): &Card) -> bool {
    *vendor == 0x10DE && name.to_uppercase().contains("RTX")
}

/// Sem saber a placa, só os arquivos decidem.
fn decide(cards: &[Card], has: impl Fn(&str) -> bool) -> Can {
    let any = |ok: &dyn Fn(&Card) -> bool| cards.is_empty() || cards.iter().any(ok);
    Can {
        dlss: has("nvngx_dlss.dll") && any(&is_rtx),
        nvidia: has("nvngx_dlssg.dll") && any(&|c| is_rtx(c) && c.1 >= FIRST_RTX_40),
        xess: has("libxess_fg.dll") && has("libxell.dll"),
    }
}

/// `data`: a pasta do `vr.toml`, para onde os arquivos são baixados. Os do próprio jogo ficam ao lado dele.
pub fn here(data: &Path) -> Can {
    let game = std::env::current_exe().ok();
    let game = game.as_deref().and_then(Path::parent);
    decide(&cards(), |name| {
        data.join(name).is_file() || game.is_some_and(|g| g.join(name).is_file())
    })
}

#[cfg(not(windows))]
fn cards() -> Vec<Card> {
    Vec::new()
}

#[cfg(windows)]
fn cards() -> Vec<Card> {
    use windows::Win32::Graphics::Dxgi::{
        CreateDXGIFactory1, DXGI_ADAPTER_FLAG_SOFTWARE, IDXGIFactory1,
    };
    let mut all = Vec::new();
    // SAFETY: só leituras; cada objeto vive até o fim da volta.
    unsafe {
        let Ok(factory) = CreateDXGIFactory1::<IDXGIFactory1>() else {
            return all;
        };
        for i in 0.. {
            let Ok(adapter) = factory.EnumAdapters1(i) else {
                break;
            };
            let Ok(d) = adapter.GetDesc1() else { continue };
            if d.Flags & DXGI_ADAPTER_FLAG_SOFTWARE.0 as u32 == 0 {
                let end = d.Description.iter().position(|c| *c == 0);
                let name = &d.Description[..end.unwrap_or(d.Description.len())];
                all.push((d.VendorId, d.DeviceId, String::from_utf16_lossy(name)));
            }
        }
    }
    all
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_what_the_card_and_the_files_allow() {
        let card = |id, name: &str| vec![(0x10DE, id, name.to_string())];
        let can = |cards: &[Card], files: &[&str]| {
            let c = decide(cards, |f| files.contains(&f));
            (c.dlss, c.nvidia, c.xess)
        };
        let all = [
            "nvngx_dlss.dll",
            "nvngx_dlssg.dll",
            "libxess_fg.dll",
            "libxell.dll",
        ];
        let (old, new) = (
            card(0x2503, "NVIDIA GeForce RTX 3060"),
            card(0x2786, "NVIDIA GeForce RTX 4070"),
        );
        assert_eq!(can(&old, &all), (true, false, true));
        assert_eq!(can(&new, &all), (true, true, true));
        assert_eq!(can(&new, &[]), (false, false, false));
        let other = [(0x1002, 0x73DF, "AMD Radeon RX 6700 XT".to_string())];
        assert_eq!(can(&other, &all), (false, false, true));
        assert_eq!(can(&[], &all), (true, true, true), "placa desconhecida");
    }
}
