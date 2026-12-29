//! STUN (RFC 5389), só o que a sala usa: perguntar "de que endereço você me vê?" e ler a resposta.

use std::net::{IpAddr, Ipv4Addr, Ipv6Addr, SocketAddr};

const MAGIC: [u8; 4] = 0x2112_A442u32.to_be_bytes();
const XOR_MAPPED: u16 = 0x0020;
const MAPPED: u16 = 0x0001;

/// O número da pergunta: só a resposta com ele vale.
pub type Id = [u8; 12];

pub fn ask(id: &Id) -> Vec<u8> {
    let mut out = vec![0x00, 0x01, 0x00, 0x00];
    out.extend_from_slice(&MAGIC);
    out.extend_from_slice(id);
    out
}

/// O número e o endereço de uma resposta boa.
pub fn read(raw: &[u8]) -> Option<(Id, SocketAddr)> {
    if raw.len() < 20 || raw[..2] != [0x01, 0x01] || raw[4..8] != MAGIC {
        return None;
    }
    let id: Id = raw[8..20].try_into().ok()?;
    let mut rest = raw[20..].get(..usize::from(u16::from_be_bytes([raw[2], raw[3]])))?;
    let mut plain = None;
    while rest.len() >= 4 {
        let kind = u16::from_be_bytes([rest[0], rest[1]]);
        let len = usize::from(u16::from_be_bytes([rest[2], rest[3]]));
        let value = rest.get(4..4 + len)?;
        match kind {
            XOR_MAPPED => return Some((id, address(value, Some(&id))?)),
            MAPPED => plain = address(value, None),
            _ => {}
        }
        rest = rest.get(4 + len.next_multiple_of(4)..).unwrap_or(&[]);
    }
    plain.map(|a| (id, a))
}

fn address(value: &[u8], xor: Option<&Id>) -> Option<SocketAddr> {
    let mut mask = [0u8; 16];
    if let Some(id) = xor {
        mask[..4].copy_from_slice(&MAGIC);
        mask[4..].copy_from_slice(id);
    }
    let port = u16::from_be_bytes([value.get(2)? ^ mask[0], value.get(3)? ^ mask[1]]);
    let ip: Vec<u8> = value[4..].iter().zip(mask).map(|(b, m)| b ^ m).collect();
    let ip = match value[1] {
        1 => IpAddr::V4(Ipv4Addr::from(<[u8; 4]>::try_from(ip).ok()?)),
        2 => IpAddr::V6(Ipv6Addr::from(<[u8; 16]>::try_from(ip).ok()?)),
        _ => return None,
    };
    Some(SocketAddr::new(ip, port))
}

/// O servidor, para os testes.
#[cfg(test)]
pub fn answer(raw: &[u8], from: SocketAddr) -> Option<Vec<u8>> {
    if raw.len() != 20 || raw[..2] != [0x00, 0x01] {
        return None;
    }
    let mask = &raw[4..20];
    let (family, ip) = match from.ip() {
        IpAddr::V4(ip) => (1, ip.octets().to_vec()),
        IpAddr::V6(ip) => (2, ip.octets().to_vec()),
    };
    let mut value = vec![0, family];
    value.extend(
        from.port()
            .to_be_bytes()
            .iter()
            .zip(mask)
            .map(|(b, m)| b ^ m),
    );
    value.extend(ip.iter().zip(mask).map(|(b, m)| b ^ m));
    let mut out = vec![0x01, 0x01, 0x00, value.len() as u8 + 4];
    out.extend_from_slice(mask);
    out.extend_from_slice(&[0x00, 0x20, 0x00, value.len() as u8]);
    out.extend_from_slice(&value);
    Some(out)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_address_comes_back_in_both_families() {
        for place in ["203.0.113.9:40000", "[2001:db8::7]:5"] {
            let place: SocketAddr = place.parse().unwrap();
            let id = [7; 12];
            assert_eq!(read(&answer(&ask(&id), place).unwrap()), Some((id, place)));
        }
    }

    #[test]
    fn the_rfc_5769_example_is_read() {
        let raw = [
            0x01, 0x01, 0x00, 0x0c, 0x21, 0x12, 0xa4, 0x42, 0xb7, 0xe7, 0xa7, 0x01, 0xbc, 0x34,
            0xd6, 0x86, 0xfa, 0x87, 0xdf, 0xae, 0x00, 0x20, 0x00, 0x08, 0x00, 0x01, 0xa1, 0x47,
            0xe1, 0x12, 0xa6, 0x43,
        ];
        assert_eq!(read(&raw).unwrap().1, "192.0.2.1:32853".parse().unwrap());
    }

    #[test]
    fn junk_is_not_an_answer() {
        let good = answer(&ask(&[1; 12]), "203.0.113.9:1".parse().unwrap()).unwrap();
        for cut in 0..good.len() {
            assert_eq!(read(&good[..cut]), None, "{cut}");
        }
        assert_eq!(read(&ask(&[1; 12])), None);
    }
}
