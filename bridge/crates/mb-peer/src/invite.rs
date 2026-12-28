//! O convite: endereço, porta, segredo da sala e a identidade (SHA-256 do certificado) do host. Quem tem o convite sabe
//! com quem está falando, sem servidor no meio.

use crate::PeerError;

const PREFIX: &str = "MB1-";
const ALPHABET: &[u8; 32] = b"0123456789ABCDEFGHJKMNPQRSTVWXYZ";

/// Convite de uma sala.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Invite {
    /// IP ou nome.
    pub address: String,
    /// Porta UDP.
    pub port: u16,
    /// Segredo da sala.
    pub secret: [u8; 16],
    /// SHA-256 do certificado do host.
    pub fingerprint: [u8; 32],
}

impl Invite {
    /// Texto para copiar e colar.
    pub fn encode(&self) -> String {
        let mut raw = Vec::with_capacity(51 + self.address.len());
        raw.extend_from_slice(&self.port.to_be_bytes());
        raw.extend_from_slice(&self.secret);
        raw.extend_from_slice(&self.fingerprint);
        raw.extend_from_slice(self.address.as_bytes());
        raw.push(checksum(&raw));
        format!("{PREFIX}{}", to_base32(&raw))
    }

    /// Lê o texto colado (aceita espaços, quebras de linha e minúsculas).
    pub fn decode(text: &str) -> Result<Self, PeerError> {
        let clean: String = text
            .chars()
            .filter(|c| !c.is_whitespace())
            .collect::<String>()
            .to_ascii_uppercase();
        let body = clean.strip_prefix(PREFIX).ok_or(PeerError::BadInvite)?;
        if body.len() > 600 {
            return Err(PeerError::BadInvite);
        }
        let raw = from_base32(body).ok_or(PeerError::BadInvite)?;
        let (sum, raw) = raw.split_last().ok_or(PeerError::BadInvite)?;
        if raw.len() < 51 || checksum(raw) != *sum {
            return Err(PeerError::BadInvite);
        }
        let mut secret = [0u8; 16];
        let mut fingerprint = [0u8; 32];
        secret.copy_from_slice(&raw[2..18]);
        fingerprint.copy_from_slice(&raw[18..50]);
        let address = std::str::from_utf8(&raw[50..])
            .map_err(|_| PeerError::BadInvite)?
            .to_string();
        Ok(Self {
            address,
            port: u16::from_be_bytes([raw[0], raw[1]]),
            secret,
            fingerprint,
        })
    }
}

fn checksum(raw: &[u8]) -> u8 {
    raw.iter().fold(0x5Au8, |a, b| a.rotate_left(3) ^ b)
}

fn to_base32(raw: &[u8]) -> String {
    let mut out = String::new();
    let (mut acc, mut bits) = (0u32, 0u32);
    for b in raw {
        acc = (acc << 8) | u32::from(*b);
        bits += 8;
        while bits >= 5 {
            bits -= 5;
            out.push(ALPHABET[((acc >> bits) & 31) as usize] as char);
        }
        acc &= (1 << bits) - 1;
    }
    if bits > 0 {
        out.push(ALPHABET[((acc << (5 - bits)) & 31) as usize] as char);
    }
    out
}

fn from_base32(text: &str) -> Option<Vec<u8>> {
    let mut out = Vec::new();
    let (mut acc, mut bits) = (0u32, 0u32);
    for c in text.bytes() {
        let c = match c {
            b'O' => b'0',
            b'I' | b'L' => b'1',
            c => c,
        };
        let v = ALPHABET.iter().position(|a| *a == c)? as u32;
        acc = (acc << 5) | v;
        bits += 5;
        if bits >= 8 {
            bits -= 8;
            out.push((acc >> bits) as u8);
        }
        acc &= (1 << bits) - 1;
    }
    Some(out)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn round_trip_and_typos() {
        let i = Invite {
            address: "26.10.20.30".into(),
            port: 47810,
            secret: [7; 16],
            fingerprint: [200; 32],
        };
        let text = i.encode();
        assert_eq!(Invite::decode(&text).unwrap(), i);
        assert_eq!(
            Invite::decode(&format!("  {}\n", text.to_lowercase())).unwrap(),
            i
        );
        assert!(Invite::decode("").is_err());
        assert!(Invite::decode(&text[..text.len() - 3]).is_err());
        assert!(Invite::decode("MB1-@@@@").is_err());
    }
}
