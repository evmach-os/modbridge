//! Reconhece cada passo do FSR 2 pelos nomes que o programa dele traz, e não pelo jogo nem pela versão dele.
//!
//! Nomes, registros e constantes: AMD FidelityFX Super Resolution 2.0 (`ffx_fsr2_callbacks_hlsl.h`), licença MIT.

/// Os passos que interessam, na ordem em que rodam. Os outros ficam entre [`Self::Prepare`] e o último.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Pass {
    /// Mede o brilho da cor. O primeiro.
    Luminance,
    /// Prepara a cor.
    Prepare,
    /// O primeiro a ler o movimento e a profundidade.
    Rebuild,
    /// Do meio, só para ele mesmo.
    Inner,
    /// O último sem nitidez: escreve a imagem grande.
    Last,
    /// O último com a nitidez dele.
    Sharpen,
}

impl Pass {
    pub fn of(code: &[u8]) -> Option<Self> {
        let has = |name: &str| contains(code, name.as_bytes());
        if !has("cbFSR2") {
            return None;
        }
        Some(if has("cbSPD") {
            Self::Luminance
        } else if has("cbRCAS") {
            Self::Sharpen
        } else if has("rw_upscaled_output") {
            Self::Last
        } else if has("r_input_color_jittered") {
            Self::Prepare
        } else if has("r_motion_vectors") {
            Self::Rebuild
        } else if has("r_prepared_input_color") || has("r_dilatedDepth") {
            Self::Inner
        } else {
            // O que o motor acrescentou para preparar a entrada: continua a rodar.
            return None;
        })
    }

    /// O registro da imagem grande.
    pub fn output(self) -> Option<u32> {
        match self {
            Self::Last => Some(2),
            Self::Sharpen => Some(0),
            _ => None,
        }
    }
}

/// O programa guarda os nomes num fluxo de bits: cada um pode começar no meio de um byte.
pub fn contains(code: &[u8], name: &[u8]) -> bool {
    (0..8).any(|shift| {
        let byte = |i: usize| {
            let next = code.get(i + 1).copied().unwrap_or(0);
            (u16::from_le_bytes([code[i], next]) >> shift) as u8
        };
        let last = code.len().saturating_sub(name.len());
        (0..last).any(|i| byte(i) == name[0] && (1..name.len()).all(|k| byte(i + k) == name[k]))
    })
}

/// As constantes de um quadro.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Constants {
    /// O tamanho em que o jogo desenha, e o da imagem grande.
    pub render: [u32; 2],
    pub display: [u32; 2],
    pub frame: u32,
    /// Quanto a imagem andou, em pontos da pequena, para a direita e para baixo.
    pub jitter: [f32; 2],
}

impl Constants {
    pub const WORDS: usize = 36;

    /// `None` = não são as do FSR 2.
    pub fn read(words: &[u32; Self::WORDS]) -> Option<Self> {
        let float = |i: usize| f32::from_bits(words[i]);
        let c = Self {
            render: [words[0], words[1]],
            display: [words[2], words[3]],
            frame: words[7],
            jitter: [float(10), float(11)],
        };
        let size = |v: u32| (16..=16384).contains(&v);
        let near = |a: f32, b: u32| (a * b as f32 - 1.0).abs() < 0.01;
        let good = c.render.into_iter().chain(c.display).all(size)
            && near(float(8), c.display[0])
            && near(float(9), c.display[1])
            && c.jitter.iter().all(|j| j.abs() <= 1.0);
        good.then_some(c)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Os nomes, começando em qualquer bit.
    fn program(names: &[&str], shift: usize) -> Vec<u8> {
        let text = names.join("\0").into_bytes();
        let mut out = vec![0u8; text.len() + 40];
        for (i, b) in text.iter().enumerate() {
            let [low, high] = (u16::from(*b) << shift).to_le_bytes();
            out[i + 9] |= low;
            out[i + 10] |= high;
        }
        out
    }

    #[test]
    fn each_pass_is_known_by_its_names() {
        for shift in 0..8 {
            let of = |names: &[&str]| Pass::of(&program(names, shift));
            assert_eq!(
                of(&["cbFSR2", "cbSPD", "r_input_color_jittered"]),
                Some(Pass::Luminance)
            );
            assert_eq!(
                of(&["cbFSR2", "r_input_color_jittered"]),
                Some(Pass::Prepare)
            );
            assert_eq!(
                of(&["cbFSR2", "r_motion_vectors", "r_prepared_input_color"]),
                Some(Pass::Rebuild)
            );
            assert_eq!(
                of(&["cbFSR2", "r_prepared_input_color", "rw_upscaled_output"]),
                Some(Pass::Last)
            );
            assert_eq!(
                of(&["cbFSR2", "cbRCAS", "rw_upscaled_output"]),
                Some(Pass::Sharpen)
            );
            assert_eq!(of(&["cbFSR2", "inputVelocity"]), None);
            assert_eq!(of(&["outro", "r_motion_vectors"]), None);
        }
        assert_eq!(Pass::of(&[]), None);
    }

    #[test]
    fn the_constants_are_checked() {
        let mut words = [0u32; Constants::WORDS];
        assert_eq!(Constants::read(&words), None);
        words[..8].copy_from_slice(&[1280, 720, 2560, 1440, 40, 22, 4, 1236]);
        words[8] = (1.0f32 / 2560.0).to_bits();
        words[9] = (1.0f32 / 1440.0).to_bits();
        words[10] = 0.25f32.to_bits();
        words[11] = (-0.39f32).to_bits();
        let c = Constants::read(&words).unwrap();
        assert_eq!(
            (c.render, c.display, c.frame),
            ([1280, 720], [2560, 1440], 1236)
        );
        assert_eq!(c.jitter, [0.25, -0.39]);
        words[8] = 1.0f32.to_bits();
        assert_eq!(Constants::read(&words), None);
    }
}
