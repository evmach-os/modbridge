//! Qual conversão a imagem do jogo precisa.

use windows::Win32::Graphics::Dxgi::Common::*;

use crate::config::HdrMode;

/// O `modo` do shader (`shaders/tela.hlsl`).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u32)]
pub enum InputColor {
    /// Já é sRGB linear (o formato decodifica).
    Linear = 0,
    Srgb = 1,
    /// HDR10: PQ com cores BT.2020.
    Pq = 2,
    /// HDR em ponto flutuante: 1,0 = 80 nits.
    ScRgb = 3,
}

/// O que se sabe da imagem do jogo.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Source {
    pub format: DXGI_FORMAT,
    /// O que o jogo declarou em `SetColorSpace1`. `None` se não vimos.
    pub declared: Option<DXGI_COLOR_SPACE_TYPE>,
    /// O monitor da janela está em HDR.
    pub hdr_output: bool,
}

/// `None` = formato que não sabemos ler.
pub fn input_color(source: Source, mode: HdrMode) -> Option<InputColor> {
    let srgb_view = matches!(
        source.format,
        DXGI_FORMAT_R8G8B8A8_UNORM_SRGB
            | DXGI_FORMAT_B8G8R8A8_UNORM_SRGB
            | DXGI_FORMAT_B8G8R8X8_UNORM_SRGB
    );
    if srgb_view {
        return Some(InputColor::Linear);
    }
    let wide = match source.format {
        DXGI_FORMAT_R8G8B8A8_UNORM | DXGI_FORMAT_B8G8R8A8_UNORM | DXGI_FORMAT_B8G8R8X8_UNORM => {
            return Some(InputColor::Srgb);
        }
        DXGI_FORMAT_R10G10B10A2_UNORM => false,
        DXGI_FORMAT_R16G16B16A16_FLOAT => true,
        _ => return None,
    };
    Some(match (mode, source.declared) {
        (HdrMode::Hdr10, _) => InputColor::Pq,
        (HdrMode::ScRgb, _) => InputColor::ScRgb,
        (HdrMode::Sdr, _) if wide => InputColor::Linear,
        (HdrMode::Sdr, _) => InputColor::Srgb,
        (_, Some(DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020)) => InputColor::Pq,
        // O DXGI só aceita ponto flutuante como scRGB ou HDR10, e esse é o padrão dele.
        (HdrMode::Auto, _) if wide => InputColor::ScRgb,
        (HdrMode::Auto, Some(_)) => InputColor::Srgb,
        // 10 bits serve para SDR e HDR10. Só faz sentido em HDR se o monitor estiver em HDR.
        (HdrMode::Auto, None) if source.hdr_output => InputColor::Pq,
        (HdrMode::Auto, None) => InputColor::Srgb,
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn escolhe_pela_declaracao_depois_pelo_monitor() {
        let s = |format, declared, hdr_output| Source {
            format,
            declared,
            hdr_output,
        };
        let auto = |x| input_color(x, HdrMode::Auto);
        let (r8, r10, r16) = (
            DXGI_FORMAT_R8G8B8A8_UNORM,
            DXGI_FORMAT_R10G10B10A2_UNORM,
            DXGI_FORMAT_R16G16B16A16_FLOAT,
        );
        let pq = Some(DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020);
        let sdr = Some(DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709);
        assert_eq!(auto(s(r8, None, true)), Some(InputColor::Srgb));
        assert_eq!(auto(s(r10, None, false)), Some(InputColor::Srgb));
        assert_eq!(auto(s(r10, None, true)), Some(InputColor::Pq));
        assert_eq!(auto(s(r10, sdr, true)), Some(InputColor::Srgb));
        assert_eq!(auto(s(r10, pq, false)), Some(InputColor::Pq));
        assert_eq!(auto(s(r16, None, false)), Some(InputColor::ScRgb));
        assert_eq!(
            auto(s(DXGI_FORMAT_R8G8B8A8_UNORM_SRGB, None, false)),
            Some(InputColor::Linear)
        );
        assert_eq!(auto(s(DXGI_FORMAT_R32_FLOAT, None, false)), None);
        assert_eq!(
            input_color(s(r10, pq, true), HdrMode::Sdr),
            Some(InputColor::Srgb)
        );
        assert_eq!(
            input_color(s(r10, sdr, false), HdrMode::Hdr10),
            Some(InputColor::Pq)
        );
        // O usuário não consegue estragar um jogo em 8 bits.
        assert_eq!(
            input_color(s(r8, None, false), HdrMode::Hdr10),
            Some(InputColor::Srgb)
        );
    }
}
