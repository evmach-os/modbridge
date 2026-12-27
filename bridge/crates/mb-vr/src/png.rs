//! Grava uma imagem em PNG, para conferir os olhos sem headset.

use std::fs::File;
use std::io::{self, BufWriter, Write};
use std::path::Path;

/// `rgba`: 8 bits por canal, já em sRGB, linha de cima primeiro. O alfa é descartado.
pub fn write_rgb(path: &Path, width: u32, height: u32, rgba: &[u8]) -> io::Result<()> {
    if rgba.len() != width as usize * height as usize * 4 {
        return Err(io::Error::new(
            io::ErrorKind::InvalidInput,
            "o tamanho dos dados não bate com o da imagem",
        ));
    }
    let rgb: Vec<u8> = rgba
        .as_chunks::<4>()
        .0
        .iter()
        .flat_map(|p| [p[0], p[1], p[2]])
        .collect();
    let mut arquivo = BufWriter::new(File::create(path)?);
    let mut png = ::png::Encoder::new(&mut arquivo, width, height);
    png.set_color(::png::ColorType::Rgb);
    png.set_depth(::png::BitDepth::Eight);
    png.set_source_srgb(::png::SrgbRenderingIntent::Perceptual);
    let mut escritor = png.write_header().map_err(io::Error::other)?;
    escritor.write_image_data(&rgb).map_err(io::Error::other)?;
    escritor.finish().map_err(io::Error::other)?;
    arquivo.flush()
}

#[cfg(test)]
mod tests {
    #[test]
    fn tamanho_errado_e_recusado() {
        let destino = std::env::temp_dir().join("mb-vr-nunca-criado.png");
        assert!(super::write_rgb(&destino, 2, 2, &[0; 15]).is_err());
        assert!(!destino.exists());
    }
}
