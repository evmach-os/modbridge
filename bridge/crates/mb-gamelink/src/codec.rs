//! Codec de frames protobuf com prefixo de tamanho varint (compatível com
//! `writeDelimitedTo`/`parseDelimitedFrom` do Java e `encode_length_delimited` do
//! prost).

use std::fmt;
use std::io;
use std::marker::PhantomData;

use bytes::{Buf, BytesMut};
use mb_proto::v1::{BridgeMessage, ShimMessage};
use prost::Message;
use tokio_util::codec::{Decoder, Encoder};

/// Tamanho máximo padrão de um frame (16 MiB).
pub const DEFAULT_MAX_FRAME: usize = 16 * 1024 * 1024;

/// Um varint de 64 bits ocupa no máximo 10 bytes.
const MAX_VARINT_LEN: usize = 10;

/// Codec genérico: decodifica `In`, codifica `Out`.
pub struct DelimitedCodec<In, Out> {
    max_frame: usize,
    _marker: PhantomData<fn() -> (In, Out)>,
}

/// Codec do lado do bridge: lê `ShimMessage`, escreve `BridgeMessage`.
pub type BridgeCodec = DelimitedCodec<ShimMessage, BridgeMessage>;

/// Codec do lado do shim (testes e shims em Rust): lê `BridgeMessage`, escreve
/// `ShimMessage`.
pub type ShimCodec = DelimitedCodec<BridgeMessage, ShimMessage>;

impl<In, Out> DelimitedCodec<In, Out> {
    /// Codec com limite de frame.
    pub fn new(max_frame: usize) -> Self {
        Self {
            max_frame,
            _marker: PhantomData,
        }
    }

    /// Limite de frame em bytes.
    pub fn max_frame(&self) -> usize {
        self.max_frame
    }
}

impl<In, Out> Default for DelimitedCodec<In, Out> {
    fn default() -> Self {
        Self::new(DEFAULT_MAX_FRAME)
    }
}

impl<In, Out> Clone for DelimitedCodec<In, Out> {
    fn clone(&self) -> Self {
        Self::new(self.max_frame)
    }
}

impl<In, Out> fmt::Debug for DelimitedCodec<In, Out> {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("DelimitedCodec")
            .field("max_frame", &self.max_frame)
            .finish()
    }
}

fn invalid(msg: impl Into<String>) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidData, msg.into())
}

/// Lê um varint do início de `buf` sem consumir.
///
/// - `Ok(Some((valor, bytes_usados)))`: varint completo;
/// - `Ok(None)`: faltam bytes;
/// - `Err`: varint inválido (mais de 10 bytes ou maior que 64 bits).
pub fn peek_varint(buf: &[u8]) -> io::Result<Option<(u64, usize)>> {
    let mut value: u64 = 0;
    for (i, &byte) in buf.iter().enumerate().take(MAX_VARINT_LEN) {
        if i == MAX_VARINT_LEN - 1 && byte > 1 {
            return Err(invalid("varint maior que 64 bits"));
        }
        value |= u64::from(byte & 0x7f) << (7 * i);
        if byte & 0x80 == 0 {
            return Ok(Some((value, i + 1)));
        }
    }
    if buf.len() >= MAX_VARINT_LEN {
        Err(invalid("varint com mais de 10 bytes"))
    } else {
        Ok(None)
    }
}

impl<In, Out> Decoder for DelimitedCodec<In, Out>
where
    In: Message + Default,
{
    type Item = In;
    type Error = io::Error;

    fn decode(&mut self, src: &mut BytesMut) -> Result<Option<In>, io::Error> {
        let Some((len, header)) = peek_varint(&src[..])? else {
            return Ok(None);
        };
        let len =
            usize::try_from(len).map_err(|_| invalid("tamanho de frame fora do intervalo"))?;
        if len > self.max_frame {
            return Err(invalid(format!(
                "frame de {len} bytes excede o limite de {} bytes",
                self.max_frame
            )));
        }
        let total = header + len;
        if src.len() < total {
            src.reserve(total - src.len());
            return Ok(None);
        }
        src.advance(header);
        let frame = src.split_to(len).freeze();
        In::decode(frame)
            .map(Some)
            .map_err(|e| invalid(format!("protobuf inválido: {e}")))
    }
}

impl<In, Out> Encoder<Out> for DelimitedCodec<In, Out>
where
    Out: Message,
{
    type Error = io::Error;

    fn encode(&mut self, item: Out, dst: &mut BytesMut) -> Result<(), io::Error> {
        let len = item.encoded_len();
        if len > self.max_frame {
            return Err(invalid(format!(
                "mensagem de {len} bytes excede o limite de {} bytes",
                self.max_frame
            )));
        }
        dst.reserve(len + MAX_VARINT_LEN);
        item.encode_length_delimited(dst).map_err(io::Error::other)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_proto::v1::shim_message::Msg as ShimMsg;
    use mb_proto::v1::{Hello, LinkPing};
    use mb_proto::{protocol_version, shim_message};

    fn hello() -> ShimMessage {
        shim_message(ShimMsg::Hello(Hello {
            protocol_version: Some(protocol_version()),
            game: "mock".into(),
            instance_id: "abc".into(),
            ..Default::default()
        }))
    }

    #[test]
    fn varint_peek() {
        assert_eq!(peek_varint(&[]).unwrap(), None);
        assert_eq!(peek_varint(&[0x05]).unwrap(), Some((5, 1)));
        assert_eq!(peek_varint(&[0xAC, 0x02]).unwrap(), Some((300, 2)));
        assert_eq!(peek_varint(&[0xAC]).unwrap(), None, "incompleto");
        assert!(peek_varint(&[0xFF; 11]).is_err());
        let mut max = vec![0xFF; 9];
        max.push(0x01);
        assert_eq!(peek_varint(&max).unwrap(), Some((u64::MAX, 10)));
        let mut too_big = vec![0xFF; 9];
        too_big.push(0x02);
        assert!(peek_varint(&too_big).is_err());
    }

    #[test]
    fn roundtrip_matches_prost_length_delimited() {
        let msg = hello();
        let mut enc: ShimCodec = DelimitedCodec::default();
        let mut buf = BytesMut::new();
        enc.encode(msg.clone(), &mut buf).unwrap();
        assert_eq!(&buf[..], &msg.encode_length_delimited_to_vec()[..]);

        let mut dec: BridgeCodec = DelimitedCodec::default();
        let got = dec.decode(&mut buf).unwrap();
        assert_eq!(got, Some(msg));
        assert!(buf.is_empty());
    }

    #[test]
    fn partial_frames_wait_for_more_bytes() {
        let bytes = hello().encode_length_delimited_to_vec();
        let mut dec: BridgeCodec = DelimitedCodec::default();
        let mut buf = BytesMut::new();
        for (i, b) in bytes.iter().enumerate() {
            buf.extend_from_slice(&[*b]);
            let r = dec.decode(&mut buf).unwrap();
            if i + 1 < bytes.len() {
                assert!(r.is_none(), "frame incompleto no byte {i}");
            } else {
                assert_eq!(r, Some(hello()));
            }
        }
    }

    #[test]
    fn two_frames_in_one_buffer() {
        let ping = shim_message(ShimMsg::Ping(LinkPing {
            nonce: 9,
            sent_us: 1,
        }));
        let mut buf = BytesMut::new();
        buf.extend_from_slice(&hello().encode_length_delimited_to_vec());
        buf.extend_from_slice(&ping.encode_length_delimited_to_vec());
        let mut dec: BridgeCodec = DelimitedCodec::default();
        assert_eq!(dec.decode(&mut buf).unwrap(), Some(hello()));
        assert_eq!(dec.decode(&mut buf).unwrap(), Some(ping));
        assert_eq!(dec.decode(&mut buf).unwrap(), None);
    }

    #[test]
    fn empty_message_is_a_valid_frame() {
        let mut buf = BytesMut::from(&[0x00u8][..]);
        let mut dec: BridgeCodec = DelimitedCodec::default();
        assert_eq!(dec.decode(&mut buf).unwrap(), Some(ShimMessage::default()));
    }

    #[test]
    fn oversized_frames_are_rejected() {
        let mut dec: BridgeCodec = DelimitedCodec::new(8);
        let mut buf = BytesMut::new();
        buf.extend_from_slice(&hello().encode_length_delimited_to_vec());
        assert!(dec.decode(&mut buf).is_err());

        let mut enc: ShimCodec = DelimitedCodec::new(8);
        let mut out = BytesMut::new();
        assert!(enc.encode(hello(), &mut out).is_err());
    }

    #[test]
    fn garbage_is_invalid_data() {
        let mut dec: BridgeCodec = DelimitedCodec::default();
        // Tamanho 3, conteúdo com tag de campo inválida (0).
        let mut buf = BytesMut::from(&[0x03u8, 0x00, 0x00, 0x00][..]);
        let err = dec.decode(&mut buf).unwrap_err();
        assert_eq!(err.kind(), io::ErrorKind::InvalidData);
    }
}
