//! O corpo que cada pessoa criou no jogo dela: rosto, corpo e roupa. O jogo o descreve num texto que só ele entende; aqui se confere o
//! tamanho e as letras, se conta quando muda, e se guarda para o boneco nascer com ele. Uma aparência feita por fora (skin) é outro texto
//! destes.

/// Quanto cabe num corpo.
pub const BODY_MAX: usize = 4096;
/// De quanto em quanto tempo olhar se a pessoa trocou de roupa.
const LOOK_MS: i64 = 1_000;

/// Letras, algarismos e `+ / = - _ . : ,`. Vazio = o corpo do costume.
pub fn body_is_fine(text: &str) -> bool {
    let fine = |b: u8| b.is_ascii_alphanumeric() || b"+/=-_.:,".contains(&b);
    text.len() <= BODY_MAX && text.bytes().all(fine)
}

/// O corpo de quem joga aqui, como já foi contado.
#[derive(Default)]
pub struct Own {
    told: Option<String>,
    looked_ms: Option<i64>,
}

impl Own {
    /// O corpo, se mudou desde a última vez. `read` só roda de vez em quando.
    pub fn news(&mut self, now: i64, read: impl FnOnce() -> Option<String>) -> Option<String> {
        if self.looked_ms.is_some_and(|at| now - at < LOOK_MS) {
            return None;
        }
        self.looked_ms = Some(now);
        let body = read().filter(|b| body_is_fine(b))?;
        if self.told.as_ref() == Some(&body) {
            return None;
        }
        self.told = Some(body.clone());
        Some(body)
    }

    /// Outra sala, ou alguém novo: conta de novo.
    pub fn again(&mut self) {
        *self = Self::default();
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_body_is_told_once_and_again_when_it_changes() {
        let mut own = Own::default();
        let say = |t: &str| Some(t.to_string());
        assert_eq!(own.news(1, || None), None, "no menu");
        assert_eq!(own.news(1_001, || say("a")), say("a"));
        assert_eq!(own.news(1_002, || panic!("cedo demais")), None);
        assert_eq!(own.news(2_001, || say("a")), None);
        assert_eq!(own.news(3_001, || say("b")), say("b"));
        assert_eq!(own.news(4_001, || say("<b>")), None, "não é um corpo");
        own.again();
        assert_eq!(own.news(4_002, || say("b")), say("b"));
        assert!(!body_is_fine(&"a".repeat(BODY_MAX + 1)) && body_is_fine(""));
    }
}
