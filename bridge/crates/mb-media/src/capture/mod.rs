//! Captura de tela (Windows Graphics Capture) e de áudio (WASAPI loopback) para memória
//! compartilhada (CONTRACTS §8) e as ferramentas de mídia (CONTRACTS §15): prints, clipes de
//! áudio e de vídeo e replay buffer.

#[cfg(windows)]
pub(crate) mod audio;
#[cfg(windows)]
pub(crate) mod clips_audio;
pub(crate) mod color;
#[cfg(windows)]
pub(crate) mod grab;
#[cfg(windows)]
pub(crate) mod image;
#[cfg(windows)]
pub(crate) mod mf;
#[cfg(windows)]
pub(crate) mod pcm;
pub(crate) mod replay;
pub(crate) mod scale;
#[cfg(windows)]
pub(crate) mod screen;
pub(crate) mod segment;
pub(crate) mod settings;
#[cfg(windows)]
pub(crate) mod video;
pub(crate) mod wav;
