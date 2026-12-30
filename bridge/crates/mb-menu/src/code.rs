//! O nome das teclas no `vr.toml`.

/// Uma tecla: o código virtual do Windows.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Key(pub u16);

impl Key {
    /// `A` a `Z`, `F1` a `F24`, `Home`, `End`, `Insert`, `Delete`, `PageUp` ou `PageDown`.
    pub fn parse(name: &str) -> Option<Self> {
        let name = name.trim().to_ascii_lowercase();
        let code = match name.as_str() {
            "pageup" => 0x21,
            "pagedown" => 0x22,
            "end" => 0x23,
            "home" => 0x24,
            "insert" => 0x2D,
            "delete" => 0x2E,
            l if l.len() == 1 && l.as_bytes()[0].is_ascii_lowercase() => {
                l.as_bytes()[0].to_ascii_uppercase() as u16
            }
            f => match f.strip_prefix('f')?.parse::<u16>().ok()? {
                n @ 1..=24 => 0x6F + n,
                _ => return None,
            },
        };
        Some(Self(code))
    }

    /// Como a pessoa a lê no teclado.
    pub fn name(self) -> String {
        match self.0 {
            0x21 => "Page Up".into(),
            0x22 => "Page Down".into(),
            0x23 => "End".into(),
            0x24 => "Home".into(),
            0x2D => "Insert".into(),
            0x2E => "Delete".into(),
            f @ 0x70..=0x87 => format!("F{}", f - 0x6F),
            letter => char::from(letter as u8).to_string(),
        }
    }
}
