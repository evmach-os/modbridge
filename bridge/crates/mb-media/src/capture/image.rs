//! Codificação PNG/JPEG com WIC (Windows Imaging Component). Precisa de COM na thread atual.

use tracing::debug;
use windows::Win32::Foundation::HGLOBAL;
use windows::Win32::Graphics::Imaging::{
    CLSID_WICImagingFactory, GUID_ContainerFormatJpeg, GUID_ContainerFormatPng,
    GUID_WICPixelFormat24bppBGR, IWICBitmapFrameEncode, IWICImagingFactory,
    WICBitmapEncoderNoCache,
};
use windows::Win32::System::Com::StructuredStorage::{
    CreateStreamOnHGlobal, IPropertyBag2, PROPBAG2,
};
use windows::Win32::System::Com::{
    CLSCTX_INPROC_SERVER, CoCreateInstance, IStream, STATFLAG_NONAME, STATSTG, STREAM_SEEK_SET,
};
use windows::Win32::System::Variant::VARIANT;
use windows::core::{IUnknown, PWSTR};

use super::color::bgra_to_bgr;
use super::grab::RawFrame;
use crate::MediaError;
use crate::util::to_wide;

/// Codifica o quadro (BGRA contíguo) em PNG ou JPEG (`quality` 1..=100). O alfa é descartado.
pub(crate) fn encode_image(
    frame: &RawFrame,
    jpeg: bool,
    quality: u32,
) -> Result<Vec<u8>, MediaError> {
    let (w, h) = (frame.width, frame.height);
    let mut bgr = Vec::new();
    if !bgra_to_bgr(&frame.data, w, h, w as usize * 4, &mut bgr) {
        return Err(MediaError::failed(format!(
            "quadro inválido para codificar ({w}x{h}, {} bytes)",
            frame.data.len()
        )));
    }
    // SAFETY: chamadas COM numa thread com COM inicializado; ponteiros de saída locais; os
    // buffers passados vivem durante as chamadas.
    unsafe {
        let factory: IWICImagingFactory = CoCreateInstance(
            &CLSID_WICImagingFactory,
            None::<&IUnknown>,
            CLSCTX_INPROC_SERVER,
        )?;
        let stream: IStream = CreateStreamOnHGlobal(HGLOBAL::default(), true)?;
        let container = if jpeg {
            GUID_ContainerFormatJpeg
        } else {
            GUID_ContainerFormatPng
        };
        let encoder = factory.CreateEncoder(&container, std::ptr::null())?;
        encoder.Initialize(&stream, WICBitmapEncoderNoCache)?;
        let mut frame_enc: Option<IWICBitmapFrameEncode> = None;
        let mut props: Option<IPropertyBag2> = None;
        encoder.CreateNewFrame(&mut frame_enc, &mut props)?;
        let frame_enc =
            frame_enc.ok_or_else(|| MediaError::failed("WIC não criou o quadro de saída"))?;
        if jpeg {
            if let Some(bag) = props.as_ref() {
                set_jpeg_quality(bag, quality);
            }
        }
        frame_enc.Initialize(props.as_ref())?;
        frame_enc.SetSize(w, h)?;
        let mut format = GUID_WICPixelFormat24bppBGR;
        frame_enc.SetPixelFormat(&mut format)?;
        if format != GUID_WICPixelFormat24bppBGR {
            return Err(MediaError::failed(
                "o codificador WIC não aceitou o formato BGR de 24 bits",
            ));
        }
        frame_enc.WritePixels(h, w * 3, &bgr)?;
        frame_enc.Commit()?;
        encoder.Commit()?;

        let mut stat = STATSTG::default();
        stream.Stat(&mut stat, STATFLAG_NONAME)?;
        let len = usize::try_from(stat.cbSize)
            .map_err(|_| MediaError::failed("imagem codificada grande demais"))?;
        stream.Seek(0, STREAM_SEEK_SET, None)?;
        let mut out = vec![0u8; len];
        let mut read = 0u32;
        stream
            .Read(out.as_mut_ptr().cast(), len as u32, Some(&mut read))
            .ok()?;
        out.truncate(read as usize);
        if out.is_empty() {
            return Err(MediaError::failed("WIC não produziu bytes"));
        }
        Ok(out)
    }
}

/// `ImageQuality` (0.0–1.0) nas opções do codificador JPEG. Falha só vai para o log.
fn set_jpeg_quality(bag: &IPropertyBag2, quality: u32) {
    let mut name = to_wide("ImageQuality");
    let prop = PROPBAG2 {
        pstrName: PWSTR(name.as_mut_ptr()),
        ..Default::default()
    };
    let value = VARIANT::from(quality.clamp(1, 100) as f32 / 100.0);
    // SAFETY: `prop` e `value` válidos durante a chamada; `name` vive até o fim da função.
    if let Err(e) = unsafe { bag.Write(1, &prop, &value) } {
        debug!(error = %e, "não foi possível definir a qualidade JPEG");
    }
}
