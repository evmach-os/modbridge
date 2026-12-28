//! Media Foundation para os clipes de vídeo: inicialização (uma vez por processo), encoders
//! H.264 e AAC conduzidos à mão (MFTs síncronos e assíncronos/hardware) e escrita de MP4 em
//! *passthrough* (tipo de entrada = tipo de saída, sem recodificar).
//!
//! Desenho: um único encode por quadro. As amostras codificadas vão para o replay buffer e para
//! a fila dos clipes contínuos; cada arquivo MP4 é escrito por um `IMFSinkWriter` em
//! passthrough a partir delas. Todos os objetos MF de um pipeline vivem numa só thread (MTA).

use std::mem::ManuallyDrop;
use std::path::Path;
use std::sync::OnceLock;

use tracing::{debug, info, warn};
use windows::Win32::Media::MediaFoundation::{
    AACMFTEncoder, CMSH264EncoderMFT, CODECAPI_AVEncCommonMeanBitRate,
    CODECAPI_AVEncCommonRateControlMode, CODECAPI_AVEncMPVDefaultBPictureCount,
    CODECAPI_AVEncMPVGOPSize, CODECAPI_AVLowLatencyMode, ICodecAPI, IMFActivate, IMFAttributes,
    IMFByteStream, IMFMediaEventGenerator, IMFMediaType, IMFSample, IMFSinkWriter, IMFTransform,
    METransformHaveOutput, METransformNeedInput, MF_E_NO_EVENTS_AVAILABLE, MF_E_NOTACCEPTING,
    MF_E_TRANSFORM_NEED_MORE_INPUT, MF_E_TRANSFORM_STREAM_CHANGE, MF_EVENT_FLAG_NO_WAIT,
    MF_MT_AAC_AUDIO_PROFILE_LEVEL_INDICATION, MF_MT_AAC_PAYLOAD_TYPE,
    MF_MT_ALL_SAMPLES_INDEPENDENT, MF_MT_AUDIO_AVG_BYTES_PER_SECOND, MF_MT_AUDIO_BITS_PER_SAMPLE,
    MF_MT_AUDIO_BLOCK_ALIGNMENT, MF_MT_AUDIO_NUM_CHANNELS, MF_MT_AUDIO_SAMPLES_PER_SECOND,
    MF_MT_AVG_BITRATE, MF_MT_DEFAULT_STRIDE, MF_MT_FRAME_RATE, MF_MT_FRAME_SIZE,
    MF_MT_INTERLACE_MODE, MF_MT_MAJOR_TYPE, MF_MT_MPEG_SEQUENCE_HEADER, MF_MT_MPEG2_PROFILE,
    MF_MT_PIXEL_ASPECT_RATIO, MF_MT_SUBTYPE, MF_MT_USER_DATA, MF_SINK_WRITER_DISABLE_THROTTLING,
    MF_TRANSCODE_CONTAINERTYPE, MF_TRANSFORM_ASYNC, MF_TRANSFORM_ASYNC_UNLOCK, MF_VERSION,
    MFAudioFormat_AAC, MFAudioFormat_PCM, MFCreateAttributes, MFCreateMediaType,
    MFCreateMemoryBuffer, MFCreateSample, MFCreateSinkWriterFromURL, MFMediaType_Audio,
    MFMediaType_Video, MFSTARTUP_NOSOCKET, MFSampleExtension_CleanPoint, MFStartup,
    MFT_CATEGORY_AUDIO_ENCODER, MFT_CATEGORY_VIDEO_ENCODER, MFT_ENUM_FLAG, MFT_ENUM_FLAG_HARDWARE,
    MFT_ENUM_FLAG_SORTANDFILTER, MFT_ENUM_FLAG_SYNCMFT, MFT_FRIENDLY_NAME_Attribute,
    MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, MFT_MESSAGE_NOTIFY_END_OF_STREAM,
    MFT_MESSAGE_NOTIFY_END_STREAMING, MFT_MESSAGE_NOTIFY_START_OF_STREAM, MFT_OUTPUT_DATA_BUFFER,
    MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES, MFT_OUTPUT_STREAM_PROVIDES_SAMPLES,
    MFT_REGISTER_TYPE_INFO, MFTEnumEx, MFTranscodeContainerType_MPEG4, MFVideoFormat_H264,
    MFVideoFormat_NV12, MFVideoInterlace_Progressive, eAVEncCommonRateControlMode_CBR,
    eAVEncH264VProfile_Base,
};
use windows::Win32::System::Com::{CLSCTX_INPROC_SERVER, CoCreateInstance, CoTaskMemFree};
use windows::Win32::System::Variant::VARIANT;
use windows::core::{GUID, IUnknown, Interface, PCWSTR, PWSTR};

use super::replay::{EncodedSample, HNS_PER_SEC, annexb_has_idr, sps_profile_idc};
use crate::MediaError;
use crate::util::{ComGuard, to_wide_os};

/// AAC a 128 kbit/s (valores aceitos pelo encoder da Microsoft: 12000, 16000, 20000, 24000).
pub(crate) const AAC_BYTES_PER_SEC: u32 = 16_000;
/// AAC LC, perfil L2 (padrão do encoder).
const AAC_PROFILE_LEVEL: u32 = 0x29;

fn pack(hi: u32, lo: u32) -> u64 {
    ((hi as u64) << 32) | lo as u64
}

static STARTED: OnceLock<Result<(), String>> = OnceLock::new();

/// `MFStartup` uma vez por processo (nunca chamamos `MFShutdown`: fica vivo até o fim).
pub(crate) fn ensure_started() -> Result<(), MediaError> {
    STARTED
        .get_or_init(|| {
            // SAFETY: inicialização global do Media Foundation, sem argumentos de ponteiro.
            unsafe { MFStartup(MF_VERSION, MFSTARTUP_NOSOCKET) }.map_err(|e| e.to_string())
        })
        .clone()
        .map_err(|e| MediaError::Unsupported(format!("Media Foundation indisponível: {e}")))
}

fn type_info(major: GUID, subtype: GUID) -> MFT_REGISTER_TYPE_INFO {
    MFT_REGISTER_TYPE_INFO {
        guidMajorType: major,
        guidSubtype: subtype,
    }
}

/// Lista os MFTs da categoria (já ordenados pelo MF quando `SORTANDFILTER`).
fn enum_mfts(
    category: GUID,
    flags: MFT_ENUM_FLAG,
    input: &MFT_REGISTER_TYPE_INFO,
    output: &MFT_REGISTER_TYPE_INFO,
) -> Vec<IMFActivate> {
    let mut pp: *mut Option<IMFActivate> = std::ptr::null_mut();
    let mut count = 0u32;
    // SAFETY: estruturas de tipo vivas durante a chamada; ponteiros de saída locais.
    let r = unsafe {
        MFTEnumEx(
            category,
            flags,
            Some(input as *const MFT_REGISTER_TYPE_INFO),
            Some(output as *const MFT_REGISTER_TYPE_INFO),
            &mut pp,
            &mut count,
        )
    };
    if let Err(e) = r {
        debug!(error = %e, "MFTEnumEx falhou");
        return Vec::new();
    }
    let mut out = Vec::new();
    if !pp.is_null() {
        for i in 0..count as usize {
            // SAFETY: o array devolvido tem `count` elementos; `take` assume a referência de
            // cada um (liberada quando o IMFActivate sai de escopo).
            if let Some(a) = unsafe { (*pp.add(i)).take() } {
                out.push(a);
            }
        }
        // SAFETY: array alocado pelo MF com CoTaskMemAlloc, liberado uma vez.
        unsafe { CoTaskMemFree(Some(pp as *const core::ffi::c_void)) };
    }
    out
}

fn friendly_name(act: &IMFActivate) -> String {
    let mut p = PWSTR::null();
    let mut len = 0u32;
    // SAFETY: string alocada pelo MF (CoTaskMemAlloc), copiada e liberada uma vez.
    unsafe {
        if act
            .GetAllocatedString(&MFT_FRIENDLY_NAME_Attribute, &mut p, &mut len)
            .is_ok()
            && !p.is_null()
        {
            let s = p.to_string().unwrap_or_default();
            CoTaskMemFree(Some(p.0 as *const core::ffi::c_void));
            return s;
        }
    }
    String::new()
}

fn get_blob(attrs: &IMFAttributes, key: &GUID) -> Option<Vec<u8>> {
    // SAFETY: buffer local do tamanho informado pelo próprio MF.
    unsafe {
        let size = attrs.GetBlobSize(key).ok()?;
        if size == 0 {
            return None;
        }
        let mut v = vec![0u8; size as usize];
        let mut got = 0u32;
        attrs
            .GetBlob(key, &mut v, Some(&mut got as *mut u32))
            .ok()?;
        if got > 0 && (got as usize) < v.len() {
            v.truncate(got as usize);
        }
        Some(v)
    }
}

fn set_codec_value(codec: &ICodecAPI, key: &GUID, value: VARIANT) {
    // SAFETY: VARIANT local válido durante a chamada.
    if let Err(e) = unsafe { codec.SetValue(key, &value) } {
        debug!(key = ?key, error = %e, "ICodecAPI recusou a propriedade");
    }
}

/// Amostra MF com uma cópia de `data`.
pub(crate) fn make_sample(
    data: &[u8],
    time: i64,
    duration: i64,
    keyframe: bool,
) -> Result<IMFSample, MediaError> {
    let len = u32::try_from(data.len())
        .map_err(|_| MediaError::failed("amostra grande demais para o Media Foundation"))?;
    // SAFETY: o buffer tem `len` bytes (mínimo 1); Lock/Unlock pareados; cópia dentro dos
    // limites.
    unsafe {
        let buffer = MFCreateMemoryBuffer(len.max(1))?;
        let mut ptr: *mut u8 = std::ptr::null_mut();
        buffer.Lock(&mut ptr, None, None)?;
        if !ptr.is_null() && len > 0 {
            std::ptr::copy_nonoverlapping(data.as_ptr(), ptr, data.len());
        }
        buffer.Unlock()?;
        buffer.SetCurrentLength(len)?;
        let sample = MFCreateSample()?;
        sample.AddBuffer(&buffer)?;
        sample.SetSampleTime(time)?;
        sample.SetSampleDuration(duration.max(1))?;
        if keyframe {
            sample.SetUINT32(&MFSampleExtension_CleanPoint, 1)?;
        }
        Ok(sample)
    }
}

fn new_output_sample(size: u32) -> Result<IMFSample, MediaError> {
    // SAFETY: criação simples de objetos MF.
    unsafe {
        let buffer = MFCreateMemoryBuffer(size.max(1))?;
        let sample = MFCreateSample()?;
        sample.AddBuffer(&buffer)?;
        Ok(sample)
    }
}

/// Copia uma amostra de saída do encoder. `None` se vier vazia.
fn read_sample(s: &IMFSample) -> Result<Option<EncodedSample>, MediaError> {
    // SAFETY: amostra válida devolvida pelo MFT; Lock/Unlock pareados; leitura de `len` bytes.
    unsafe {
        let time = s.GetSampleTime().unwrap_or(0);
        let duration = s.GetSampleDuration().unwrap_or(0);
        let keyframe = s
            .GetUINT32(&MFSampleExtension_CleanPoint)
            .map(|v| v != 0)
            .unwrap_or(false);
        let buffer = s.ConvertToContiguousBuffer()?;
        let mut ptr: *mut u8 = std::ptr::null_mut();
        let mut len = 0u32;
        buffer.Lock(&mut ptr, None, Some(&mut len as *mut u32))?;
        let data: Vec<u8> = if ptr.is_null() || len == 0 {
            Vec::new()
        } else {
            std::slice::from_raw_parts(ptr, len as usize).to_vec()
        };
        let _ = buffer.Unlock();
        if data.is_empty() {
            return Ok(None);
        }
        Ok(Some(EncodedSample {
            time,
            duration,
            keyframe,
            data: data.into(),
        }))
    }
}

/// Um MFT (encoder) conduzido à mão, síncrono ou assíncrono (hardware).
struct Mft {
    transform: IMFTransform,
    activate: Option<IMFActivate>,
    /// `Some` = MFT assíncrono (eventos METransformNeedInput/HaveOutput).
    events: Option<IMFMediaEventGenerator>,
    need_input: u32,
    provides_samples: bool,
    out_size: u32,
    min_out_size: u32,
    started: bool,
    name: String,
}

impl Mft {
    fn from_activate(act: IMFActivate) -> Result<Self, MediaError> {
        let name = friendly_name(&act);
        // SAFETY: ativação de um MFT enumerado pelo MF.
        let transform: IMFTransform = unsafe { act.ActivateObject() }?;
        let mut mft = Mft::wrap(transform, Some(act), name);
        mft.unlock_async()?;
        Ok(mft)
    }

    fn from_clsid(clsid: &GUID, name: &str) -> Result<Self, MediaError> {
        // SAFETY: criação COM em processo numa thread com COM inicializado.
        let transform: IMFTransform =
            unsafe { CoCreateInstance(clsid, None::<&IUnknown>, CLSCTX_INPROC_SERVER) }?;
        let mut mft = Mft::wrap(transform, None, name.to_string());
        mft.unlock_async()?;
        Ok(mft)
    }

    fn wrap(transform: IMFTransform, activate: Option<IMFActivate>, name: String) -> Self {
        Mft {
            transform,
            activate,
            events: None,
            need_input: 0,
            provides_samples: false,
            out_size: 0,
            min_out_size: 0,
            started: false,
            name,
        }
    }

    /// MFTs assíncronos (hardware) precisam ser destravados antes de qualquer outra chamada.
    fn unlock_async(&mut self) -> Result<(), MediaError> {
        // SAFETY: atributos do próprio MFT.
        let attrs = match unsafe { self.transform.GetAttributes() } {
            Ok(a) => a,
            Err(_) => return Ok(()),
        };
        // SAFETY: idem.
        let is_async = unsafe { attrs.GetUINT32(&MF_TRANSFORM_ASYNC) }
            .map(|v| v != 0)
            .unwrap_or(false);
        if is_async {
            // SAFETY: idem.
            unsafe { attrs.SetUINT32(&MF_TRANSFORM_ASYNC_UNLOCK, 1) }?;
            self.events = Some(self.transform.cast::<IMFMediaEventGenerator>()?);
        }
        Ok(())
    }

    fn refresh_stream_info(&mut self) -> Result<(), MediaError> {
        // SAFETY: consulta simples do MFT.
        let info = unsafe { self.transform.GetOutputStreamInfo(0) }?;
        let provides = MFT_OUTPUT_STREAM_PROVIDES_SAMPLES.0 as u32
            | MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES.0 as u32;
        self.provides_samples = info.dwFlags & provides != 0;
        self.out_size = info.cbSize.max(self.min_out_size);
        Ok(())
    }

    fn start(&mut self, min_out_size: u32) -> Result<(), MediaError> {
        self.min_out_size = min_out_size;
        self.refresh_stream_info()?;
        // SAFETY: mensagens de início de streaming, sem parâmetros.
        unsafe {
            self.transform
                .ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0)?;
            self.transform
                .ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0)?;
        }
        self.started = true;
        Ok(())
    }

    /// Entrega uma amostra e recolhe o que sair. `Ok(false)`: o MFT assíncrono ainda não pediu
    /// entrada e a amostra foi descartada.
    fn feed(
        &mut self,
        sample: &IMFSample,
        out: &mut Vec<EncodedSample>,
    ) -> Result<bool, MediaError> {
        if self.events.is_some() {
            self.pump(out)?;
            if self.need_input == 0 {
                return Ok(false);
            }
            // SAFETY: o MFT pediu entrada (METransformNeedInput).
            unsafe { self.transform.ProcessInput(0, sample, 0) }?;
            self.need_input -= 1;
            self.pump(out)?;
            return Ok(true);
        }
        // SAFETY: amostra válida; stream 0.
        match unsafe { self.transform.ProcessInput(0, sample, 0) } {
            Ok(()) => {}
            Err(e) if e.code() == MF_E_NOTACCEPTING => {
                self.collect_sync(out)?;
                // SAFETY: idem.
                unsafe { self.transform.ProcessInput(0, sample, 0) }?;
            }
            Err(e) => return Err(e.into()),
        }
        self.collect_sync(out)?;
        Ok(true)
    }

    /// Processa os eventos pendentes (assíncrono) ou recolhe a saída (síncrono).
    fn pump(&mut self, out: &mut Vec<EncodedSample>) -> Result<(), MediaError> {
        let Some(generator) = self.events.clone() else {
            return self.collect_sync(out);
        };
        for _ in 0..256 {
            // SAFETY: consulta sem espera da fila de eventos do MFT.
            let ev = match unsafe { generator.GetEvent(MF_EVENT_FLAG_NO_WAIT) } {
                Ok(ev) => ev,
                Err(e) if e.code() == MF_E_NO_EVENTS_AVAILABLE => break,
                Err(e) => return Err(e.into()),
            };
            // SAFETY: evento válido.
            let ty = unsafe { ev.GetType() }?;
            if ty == METransformNeedInput.0 as u32 {
                self.need_input += 1;
            } else if ty == METransformHaveOutput.0 as u32 {
                if let Some(s) = self.output_once()? {
                    out.push(s);
                }
            }
        }
        Ok(())
    }

    fn collect_sync(&mut self, out: &mut Vec<EncodedSample>) -> Result<(), MediaError> {
        for _ in 0..1024 {
            match self.output_once()? {
                Some(s) => out.push(s),
                None => break,
            }
        }
        Ok(())
    }

    /// Um `ProcessOutput`. `None` = sem saída agora.
    fn output_once(&mut self) -> Result<Option<EncodedSample>, MediaError> {
        for _ in 0..4 {
            let provided = if self.provides_samples {
                None
            } else {
                Some(new_output_sample(self.out_size)?)
            };
            let mut buffers = [MFT_OUTPUT_DATA_BUFFER {
                dwStreamID: 0,
                pSample: ManuallyDrop::new(provided),
                dwStatus: 0,
                pEvents: ManuallyDrop::new(None),
            }];
            let mut status = 0u32;
            // SAFETY: um buffer de saída para o stream 0; o MFT preenche ou usa a amostra dada.
            let r = unsafe { self.transform.ProcessOutput(0, &mut buffers, &mut status) };
            // SAFETY: retoma a posse da amostra e dos eventos (uma vez cada).
            let sample = unsafe { ManuallyDrop::take(&mut buffers[0].pSample) };
            // SAFETY: idem.
            drop(unsafe { ManuallyDrop::take(&mut buffers[0].pEvents) });
            match r {
                Ok(()) => {
                    return match sample {
                        Some(s) => read_sample(&s),
                        None => Ok(None),
                    };
                }
                Err(e) if e.code() == MF_E_TRANSFORM_NEED_MORE_INPUT => return Ok(None),
                Err(e) if e.code() == MF_E_TRANSFORM_STREAM_CHANGE => {
                    debug!(mft = %self.name, "o encoder mudou o tipo de saída");
                    self.renegotiate_output()?;
                }
                Err(e) => return Err(e.into()),
            }
        }
        Ok(None)
    }

    fn renegotiate_output(&mut self) -> Result<(), MediaError> {
        // SAFETY: tipo oferecido pelo próprio MFT.
        unsafe {
            let t = self.transform.GetOutputAvailableType(0, 0)?;
            self.transform.SetOutputType(0, &t, 0)?;
        }
        self.refresh_stream_info()
    }
}

impl Drop for Mft {
    fn drop(&mut self) {
        // SAFETY: encerramento do streaming e do objeto ativado (erros ignorados).
        unsafe {
            if self.started {
                let _ = self
                    .transform
                    .ProcessMessage(MFT_MESSAGE_NOTIFY_END_OF_STREAM, 0);
                let _ = self
                    .transform
                    .ProcessMessage(MFT_MESSAGE_NOTIFY_END_STREAMING, 0);
            }
            if let Some(a) = self.activate.take() {
                let _ = a.ShutdownObject();
            }
        }
    }
}

/// Formato do H.264 produzido (para montar o tipo do MP4 em passthrough).
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct VideoFormat {
    pub width: u32,
    pub height: u32,
    pub fps: u32,
    pub bitrate: u32,
    /// SPS + PPS em Annex B (`MF_MT_MPEG_SEQUENCE_HEADER`).
    pub seq_header: Vec<u8>,
}

/// Formato do AAC produzido.
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct AudioFormat {
    pub sample_rate: u32,
    pub channels: u32,
    pub avg_bytes_per_sec: u32,
    /// `MF_MT_USER_DATA` do encoder (HEAACWAVEINFO sem o WAVEFORMATEX + AudioSpecificConfig).
    pub user_data: Vec<u8>,
}

fn h264_type(fmt: &VideoFormat) -> Result<IMFMediaType, MediaError> {
    // SAFETY: tipo novo, só atributos simples.
    unsafe {
        let t = MFCreateMediaType()?;
        t.SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Video)?;
        t.SetGUID(&MF_MT_SUBTYPE, &MFVideoFormat_H264)?;
        t.SetUINT64(&MF_MT_FRAME_SIZE, pack(fmt.width, fmt.height))?;
        t.SetUINT64(&MF_MT_FRAME_RATE, pack(fmt.fps.max(1), 1))?;
        t.SetUINT64(&MF_MT_PIXEL_ASPECT_RATIO, pack(1, 1))?;
        t.SetUINT32(&MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive.0 as u32)?;
        t.SetUINT32(&MF_MT_AVG_BITRATE, fmt.bitrate)?;
        if let Some(p) = sps_profile_idc(&fmt.seq_header) {
            t.SetUINT32(&MF_MT_MPEG2_PROFILE, p as u32)?;
        }
        if !fmt.seq_header.is_empty() {
            t.SetBlob(&MF_MT_MPEG_SEQUENCE_HEADER, &fmt.seq_header)?;
        }
        Ok(t)
    }
}

fn aac_type(fmt: &AudioFormat) -> Result<IMFMediaType, MediaError> {
    // SAFETY: tipo novo, só atributos simples.
    unsafe {
        let t = MFCreateMediaType()?;
        t.SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Audio)?;
        t.SetGUID(&MF_MT_SUBTYPE, &MFAudioFormat_AAC)?;
        t.SetUINT32(&MF_MT_AUDIO_BITS_PER_SAMPLE, 16)?;
        t.SetUINT32(&MF_MT_AUDIO_SAMPLES_PER_SECOND, fmt.sample_rate)?;
        t.SetUINT32(&MF_MT_AUDIO_NUM_CHANNELS, fmt.channels)?;
        t.SetUINT32(&MF_MT_AUDIO_AVG_BYTES_PER_SECOND, fmt.avg_bytes_per_sec)?;
        t.SetUINT32(&MF_MT_AUDIO_BLOCK_ALIGNMENT, 1)?;
        t.SetUINT32(&MF_MT_AAC_PAYLOAD_TYPE, 0)?;
        t.SetUINT32(&MF_MT_AAC_AUDIO_PROFILE_LEVEL_INDICATION, AAC_PROFILE_LEVEL)?;
        if !fmt.user_data.is_empty() {
            t.SetBlob(&MF_MT_USER_DATA, &fmt.user_data)?;
        }
        Ok(t)
    }
}

/// Encoder H.264 (NV12 → Annex B), hardware quando houver.
pub(crate) struct H264Encoder {
    mft: Mft,
    pub hardware: bool,
    frame_hns: i64,
}

impl H264Encoder {
    /// Tenta os encoders de hardware (se `allow_hardware`), depois os de software e, por
    /// último, o da Microsoft pelo CLSID.
    pub(crate) fn new(
        width: u32,
        height: u32,
        fps: u32,
        bitrate: u32,
        allow_hardware: bool,
    ) -> Result<Self, MediaError> {
        let input = type_info(MFMediaType_Video, MFVideoFormat_NV12);
        let output = type_info(MFMediaType_Video, MFVideoFormat_H264);
        let mut last_err: Option<MediaError> = None;
        if allow_hardware {
            let flags = MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_SORTANDFILTER;
            for act in enum_mfts(MFT_CATEGORY_VIDEO_ENCODER, flags, &input, &output) {
                match Mft::from_activate(act)
                    .and_then(|m| Self::configure(m, width, height, fps, bitrate, true))
                {
                    Ok(enc) => return Ok(enc),
                    Err(e) => {
                        debug!(error = %e, "encoder H.264 de hardware recusou a configuração");
                        last_err = Some(e);
                    }
                }
            }
        }
        let flags = MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG_SORTANDFILTER;
        for act in enum_mfts(MFT_CATEGORY_VIDEO_ENCODER, flags, &input, &output) {
            match Mft::from_activate(act)
                .and_then(|m| Self::configure(m, width, height, fps, bitrate, false))
            {
                Ok(enc) => return Ok(enc),
                Err(e) => {
                    debug!(error = %e, "encoder H.264 de software recusou a configuração");
                    last_err = Some(e);
                }
            }
        }
        match Mft::from_clsid(&CMSH264EncoderMFT, "Microsoft H.264 Video Encoder MFT")
            .and_then(|m| Self::configure(m, width, height, fps, bitrate, false))
        {
            Ok(enc) => Ok(enc),
            Err(e) => Err(last_err.unwrap_or(e)),
        }
    }

    fn configure(
        mut mft: Mft,
        width: u32,
        height: u32,
        fps: u32,
        bitrate: u32,
        hardware: bool,
    ) -> Result<Self, MediaError> {
        let codec = mft.transform.cast::<ICodecAPI>().ok();
        if let Some(c) = codec.as_ref() {
            set_codec_value(
                c,
                &CODECAPI_AVEncCommonRateControlMode,
                VARIANT::from(eAVEncCommonRateControlMode_CBR.0 as u32),
            );
            set_codec_value(c, &CODECAPI_AVEncCommonMeanBitRate, VARIANT::from(bitrate));
            // Keyframe a cada 1 s (GOP = fps quadros, com quadros a taxa constante).
            set_codec_value(c, &CODECAPI_AVEncMPVGOPSize, VARIANT::from(fps));
            set_codec_value(
                c,
                &CODECAPI_AVEncMPVDefaultBPictureCount,
                VARIANT::from(0u32),
            );
            set_codec_value(c, &CODECAPI_AVLowLatencyMode, VARIANT::from(true));
        }
        // SAFETY: tipos novos; o tipo de saída vem antes do de entrada (exigência do H.264).
        unsafe {
            let out = MFCreateMediaType()?;
            out.SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Video)?;
            out.SetGUID(&MF_MT_SUBTYPE, &MFVideoFormat_H264)?;
            out.SetUINT32(&MF_MT_AVG_BITRATE, bitrate)?;
            out.SetUINT64(&MF_MT_FRAME_SIZE, pack(width, height))?;
            out.SetUINT64(&MF_MT_FRAME_RATE, pack(fps, 1))?;
            out.SetUINT64(&MF_MT_PIXEL_ASPECT_RATIO, pack(1, 1))?;
            out.SetUINT32(&MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive.0 as u32)?;
            // Baseline: sem quadros B, então a ordem de saída é a de apresentação.
            out.SetUINT32(&MF_MT_MPEG2_PROFILE, eAVEncH264VProfile_Base.0 as u32)?;
            mft.transform.SetOutputType(0, &out, 0)?;

            let inp = MFCreateMediaType()?;
            inp.SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Video)?;
            inp.SetGUID(&MF_MT_SUBTYPE, &MFVideoFormat_NV12)?;
            inp.SetUINT64(&MF_MT_FRAME_SIZE, pack(width, height))?;
            inp.SetUINT64(&MF_MT_FRAME_RATE, pack(fps, 1))?;
            inp.SetUINT64(&MF_MT_PIXEL_ASPECT_RATIO, pack(1, 1))?;
            inp.SetUINT32(&MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive.0 as u32)?;
            inp.SetUINT32(&MF_MT_DEFAULT_STRIDE, width)?;
            inp.SetUINT32(&MF_MT_ALL_SAMPLES_INDEPENDENT, 1)?;
            mft.transform.SetInputType(0, &inp, 0)?;
        }
        if let Some(c) = codec.as_ref() {
            // Alguns encoders de hardware só aceitam o GOP depois dos tipos.
            set_codec_value(c, &CODECAPI_AVEncMPVGOPSize, VARIANT::from(fps));
        }
        mft.start(width * height * 3 / 2 + 4096)?;
        info!(
            encoder = %mft.name,
            hardware,
            width,
            height,
            fps,
            bitrate,
            "encoder H.264 pronto"
        );
        Ok(H264Encoder {
            mft,
            hardware,
            frame_hns: HNS_PER_SEC / fps.max(1) as i64,
        })
    }

    pub(crate) fn name(&self) -> &str {
        &self.mft.name
    }

    fn mark_keyframes(out: &mut [EncodedSample]) {
        for s in out.iter_mut() {
            if !s.keyframe && annexb_has_idr(&s.data) {
                s.keyframe = true;
            }
        }
    }

    /// Codifica um quadro NV12 no tempo `time` (100 ns). `Ok(false)` = quadro descartado pelo
    /// encoder assíncrono (ainda não pediu entrada).
    pub(crate) fn encode(
        &mut self,
        nv12: &[u8],
        time: i64,
        out: &mut Vec<EncodedSample>,
    ) -> Result<bool, MediaError> {
        let sample = make_sample(nv12, time, self.frame_hns, false)?;
        let start = out.len();
        let accepted = self.mft.feed(&sample, out)?;
        Self::mark_keyframes(&mut out[start..]);
        Ok(accepted)
    }

    /// Recolhe saídas pendentes sem entregar quadro (encoders assíncronos).
    pub(crate) fn poll(&mut self, out: &mut Vec<EncodedSample>) -> Result<(), MediaError> {
        if self.mft.events.is_none() {
            return Ok(());
        }
        let start = out.len();
        self.mft.pump(out)?;
        Self::mark_keyframes(&mut out[start..]);
        Ok(())
    }

    /// SPS/PPS do tipo de saída atual, se o encoder publicar.
    pub(crate) fn sequence_header(&self) -> Option<Vec<u8>> {
        // SAFETY: consulta do tipo atual do MFT.
        let t = unsafe { self.mft.transform.GetOutputCurrentType(0) }.ok()?;
        get_blob(&t, &MF_MT_MPEG_SEQUENCE_HEADER)
    }
}

/// Encoder AAC-LC (PCM s16 → AAC cru), 128 kbit/s.
pub(crate) struct AacEncoder {
    mft: Mft,
    pub format: AudioFormat,
}

impl AacEncoder {
    pub(crate) fn new(sample_rate: u32, channels: u32) -> Result<Self, MediaError> {
        let input = type_info(MFMediaType_Audio, MFAudioFormat_PCM);
        let output = type_info(MFMediaType_Audio, MFAudioFormat_AAC);
        let mut last_err: Option<MediaError> = None;
        let flags = MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG_SORTANDFILTER;
        for act in enum_mfts(MFT_CATEGORY_AUDIO_ENCODER, flags, &input, &output) {
            match Mft::from_activate(act).and_then(|m| Self::configure(m, sample_rate, channels)) {
                Ok(enc) => return Ok(enc),
                Err(e) => {
                    debug!(error = %e, "encoder AAC recusou a configuração");
                    last_err = Some(e);
                }
            }
        }
        match Mft::from_clsid(&AACMFTEncoder, "Microsoft AAC Audio Encoder MFT")
            .and_then(|m| Self::configure(m, sample_rate, channels))
        {
            Ok(enc) => Ok(enc),
            Err(e) => Err(last_err.unwrap_or(e)),
        }
    }

    fn configure(mut mft: Mft, sample_rate: u32, channels: u32) -> Result<Self, MediaError> {
        // SAFETY: tipos novos; o encoder AAC aceita qualquer ordem (entrada primeiro aqui).
        let (user_data, avg) = unsafe {
            let inp = MFCreateMediaType()?;
            inp.SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Audio)?;
            inp.SetGUID(&MF_MT_SUBTYPE, &MFAudioFormat_PCM)?;
            inp.SetUINT32(&MF_MT_AUDIO_BITS_PER_SAMPLE, 16)?;
            inp.SetUINT32(&MF_MT_AUDIO_SAMPLES_PER_SECOND, sample_rate)?;
            inp.SetUINT32(&MF_MT_AUDIO_NUM_CHANNELS, channels)?;
            inp.SetUINT32(&MF_MT_AUDIO_BLOCK_ALIGNMENT, channels * 2)?;
            inp.SetUINT32(
                &MF_MT_AUDIO_AVG_BYTES_PER_SECOND,
                sample_rate * channels * 2,
            )?;
            mft.transform.SetInputType(0, &inp, 0)?;

            let out = MFCreateMediaType()?;
            out.SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Audio)?;
            out.SetGUID(&MF_MT_SUBTYPE, &MFAudioFormat_AAC)?;
            out.SetUINT32(&MF_MT_AUDIO_BITS_PER_SAMPLE, 16)?;
            out.SetUINT32(&MF_MT_AUDIO_SAMPLES_PER_SECOND, sample_rate)?;
            out.SetUINT32(&MF_MT_AUDIO_NUM_CHANNELS, channels)?;
            out.SetUINT32(&MF_MT_AUDIO_AVG_BYTES_PER_SECOND, AAC_BYTES_PER_SEC)?;
            out.SetUINT32(&MF_MT_AAC_PAYLOAD_TYPE, 0)?;
            out.SetUINT32(&MF_MT_AAC_AUDIO_PROFILE_LEVEL_INDICATION, AAC_PROFILE_LEVEL)?;
            mft.transform.SetOutputType(0, &out, 0)?;

            let cur = mft.transform.GetOutputCurrentType(0)?;
            let user_data = get_blob(&cur, &MF_MT_USER_DATA).unwrap_or_default();
            let avg = cur
                .GetUINT32(&MF_MT_AUDIO_AVG_BYTES_PER_SECOND)
                .unwrap_or(AAC_BYTES_PER_SEC);
            (user_data, avg)
        };
        mft.start(8192)?;
        info!(encoder = %mft.name, sample_rate, channels, "encoder AAC pronto");
        Ok(AacEncoder {
            mft,
            format: AudioFormat {
                sample_rate,
                channels,
                avg_bytes_per_sec: avg,
                user_data,
            },
        })
    }

    /// Codifica PCM s16 intercalado começando em `time` (100 ns).
    pub(crate) fn encode(
        &mut self,
        pcm: &[i16],
        time: i64,
        out: &mut Vec<EncodedSample>,
    ) -> Result<(), MediaError> {
        let channels = self.format.channels.max(1) as usize;
        let frames = pcm.len() / channels;
        if frames == 0 {
            return Ok(());
        }
        let duration = frames as i64 * HNS_PER_SEC / self.format.sample_rate.max(1) as i64;
        let mut bytes = Vec::with_capacity(frames * channels * 2);
        for s in &pcm[..frames * channels] {
            bytes.extend_from_slice(&s.to_le_bytes());
        }
        let sample = make_sample(&bytes, time, duration, false)?;
        let start = out.len();
        self.mft.feed(&sample, out)?;
        for s in out[start..].iter_mut() {
            s.keyframe = true;
        }
        Ok(())
    }
}

/// Escritor MP4 em passthrough (H.264 + AAC opcional). Tempos relativos a `base`.
pub(crate) struct Mp4Writer {
    writer: IMFSinkWriter,
    video: u32,
    audio: Option<u32>,
    base: i64,
    end: i64,
    video_samples: u64,
}

impl Mp4Writer {
    pub(crate) fn create(
        path: &Path,
        video: &VideoFormat,
        audio: Option<&AudioFormat>,
        base: i64,
    ) -> Result<Self, MediaError> {
        let wide = to_wide_os(path.as_os_str());
        // SAFETY: caminho UTF-16 terminado em zero vivo durante a chamada; tipos e atributos
        // criados aqui.
        unsafe {
            let mut attrs: Option<IMFAttributes> = None;
            MFCreateAttributes(&mut attrs, 2)?;
            let attrs = attrs
                .ok_or_else(|| MediaError::failed("MFCreateAttributes não devolveu atributos"))?;
            attrs.SetUINT32(&MF_SINK_WRITER_DISABLE_THROTTLING, 1)?;
            attrs.SetGUID(&MF_TRANSCODE_CONTAINERTYPE, &MFTranscodeContainerType_MPEG4)?;
            let writer =
                MFCreateSinkWriterFromURL(PCWSTR(wide.as_ptr()), None::<&IMFByteStream>, &attrs)?;
            let vt = h264_type(video)?;
            let v = writer.AddStream(&vt)?;
            writer.SetInputMediaType(v, &vt, None::<&IMFAttributes>)?;
            let a = match audio {
                Some(af) => {
                    let at = aac_type(af)?;
                    let i = writer.AddStream(&at)?;
                    writer.SetInputMediaType(i, &at, None::<&IMFAttributes>)?;
                    Some(i)
                }
                None => None,
            };
            writer.BeginWriting()?;
            Ok(Mp4Writer {
                writer,
                video: v,
                audio: a,
                base,
                end: 0,
                video_samples: 0,
            })
        }
    }

    pub(crate) fn has_audio(&self) -> bool {
        self.audio.is_some()
    }

    pub(crate) fn video_samples(&self) -> u64 {
        self.video_samples
    }

    pub(crate) fn write_video(&mut self, s: &EncodedSample) -> Result<(), MediaError> {
        let t = s.time - self.base;
        if t < 0 {
            return Ok(());
        }
        let sample = make_sample(&s.data, t, s.duration, s.keyframe)?;
        // SAFETY: amostra válida para o stream de vídeo criado em `create`.
        unsafe { self.writer.WriteSample(self.video, &sample) }?;
        self.end = self.end.max(t + s.duration.max(0));
        self.video_samples += 1;
        Ok(())
    }

    pub(crate) fn write_audio(&mut self, s: &EncodedSample) -> Result<(), MediaError> {
        let Some(a) = self.audio else {
            return Ok(());
        };
        let t = s.time - self.base;
        if t < 0 {
            return Ok(());
        }
        let sample = make_sample(&s.data, t, s.duration, true)?;
        // SAFETY: amostra válida para o stream de áudio criado em `create`.
        unsafe { self.writer.WriteSample(a, &sample) }?;
        Ok(())
    }

    /// Fecha o arquivo; devolve a duração do vídeo (100 ns).
    pub(crate) fn finish(self) -> Result<i64, MediaError> {
        // SAFETY: finaliza o arquivo (bloqueia até gravar o índice).
        unsafe { self.writer.Finalize() }?;
        Ok(self.end)
    }
}

/// Grava um MP4 com as amostras dadas, intercaladas por tempo, a partir de `base`.
pub(crate) fn write_mp4(
    path: &Path,
    video_fmt: &VideoFormat,
    audio_fmt: Option<&AudioFormat>,
    video: &[EncodedSample],
    audio: &[EncodedSample],
    base: i64,
) -> Result<i64, MediaError> {
    let mut w = Mp4Writer::create(path, video_fmt, audio_fmt, base)?;
    let (mut i, mut j) = (0usize, 0usize);
    while i < video.len() || j < audio.len() {
        let take_video = j >= audio.len() || (i < video.len() && video[i].time <= audio[j].time);
        if take_video {
            w.write_video(&video[i])?;
            i += 1;
        } else {
            w.write_audio(&audio[j])?;
            j += 1;
        }
    }
    w.finish()
}

/// Há encoder H.264 do Media Foundation? (roda numa thread própria; MF fica iniciado)
pub(crate) fn probe_clips_support() -> bool {
    let probe = std::thread::Builder::new()
        .name("mb-media-mf-probe".into())
        .spawn(|| {
            let _com = ComGuard::mta();
            if let Err(e) = ensure_started() {
                warn!(error = %e, "capacidade media.clips desativada");
                return false;
            }
            let input = type_info(MFMediaType_Video, MFVideoFormat_NV12);
            let output = type_info(MFMediaType_Video, MFVideoFormat_H264);
            let hw = enum_mfts(
                MFT_CATEGORY_VIDEO_ENCODER,
                MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_SORTANDFILTER,
                &input,
                &output,
            );
            let sw = enum_mfts(
                MFT_CATEGORY_VIDEO_ENCODER,
                MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG_SORTANDFILTER,
                &input,
                &output,
            );
            let hw_names: Vec<String> = hw.iter().map(friendly_name).collect();
            let sw_names: Vec<String> = sw.iter().map(friendly_name).collect();
            info!(
                hardware = ?hw_names,
                software = ?sw_names,
                "encoders H.264 do Media Foundation"
            );
            if hw.is_empty() && sw.is_empty() {
                warn!(
                    "nenhum encoder H.264 do Media Foundation; capacidade media.clips desativada"
                );
                return false;
            }
            true
        });
    match probe {
        Ok(h) => h.join().unwrap_or(false),
        Err(_) => false,
    }
}
