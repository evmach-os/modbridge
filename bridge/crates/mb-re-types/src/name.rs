//! O número com que o motor guarda um nome, como o de uma junta: Murmur3 de 32 bits sobre as letras em UTF-16.

/// Vale em tempo de compilação. Só nomes sem acento.
pub const fn number(name: &str) -> u32 {
    let name = name.as_bytes();
    let mut hash = u32::MAX;
    let mut i = 0;
    while i < name.len() {
        let mut block = name[i] as u32;
        let whole = i + 1 < name.len();
        if whole {
            block |= (name[i + 1] as u32) << 16;
        }
        block = block.wrapping_mul(0xCC9E_2D51).rotate_left(15);
        hash ^= block.wrapping_mul(0x1B87_3593);
        if whole {
            hash = hash
                .rotate_left(13)
                .wrapping_mul(5)
                .wrapping_add(0xE654_6B64);
        }
        i += 2;
    }
    hash ^= name.len() as u32 * 2;
    hash = (hash ^ (hash >> 16)).wrapping_mul(0x85EB_CA6B);
    hash = (hash ^ (hash >> 13)).wrapping_mul(0xC2B2_AE35);
    hash ^ (hash >> 16)
}

#[cfg(test)]
mod tests {
    use super::number;

    /// Conferidos com outra implementação do Murmur3; `Head` e `L_Eye` também foram achados assim no jogo.
    #[test]
    fn matches_murmur3() {
        assert_eq!(number("Head"), 0x37BF_5346);
        assert_eq!(number("Hip"), 0x5C62_B409);
        assert_eq!(number("L_Eye"), 0x0471_8C15);
        assert_eq!(number(""), 0x81F1_6F39);
    }
}
