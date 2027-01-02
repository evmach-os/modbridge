//! A aparência do HUD que o ModBridge desenha. Há um padrão, e cada jogo pode ter a dele ([`crate::wrist::Slate::styled`]): cores, letra,
//! fundo e moldura. Nenhuma imagem do jogo é usada.

/// Vermelho, verde e azul.
pub type Color = [u8; 3];

/// O fundo de uma placa. Sem ele, as letras flutuam no vidro ou no holograma do pintor.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Plate {
    /// Não pode ser preto puro: o preto é o que não aparece.
    pub back: Color,
    /// O metal da moldura, e quanto ele está gasto: 0 = liso, 100 = todo riscado.
    pub metal: Color,
    pub worn: u8,
    /// A largura da moldura, em pontos de uma folha de 1020.
    pub thick: u8,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Style {
    /// O nome de uma letra que o Windows traz.
    pub letter: &'static str,
    /// O que se lê primeiro, e o resto.
    pub ink: Color,
    pub soft: Color,
    /// A beira do que se toca, a do que está na mão, e a de um lugar vazio ou do resto de uma barra.
    pub edge: Color,
    pub picked: Color,
    pub empty: Color,
    /// Onde uma arma está no corpo.
    pub place: Color,
    /// A vida: bem, ferido e quase morto.
    pub life: [Color; 3],
    pub plate: Option<Plate>,
}

impl Style {
    pub const DEFAULT: Self = Self {
        letter: "Segoe UI",
        ink: [0xee, 0xf0, 0xf3],
        soft: [0xa6, 0xae, 0xba],
        edge: [0xb8, 0xd4, 0xe8],
        picked: [0x6a, 0xa5, 0xff],
        empty: [0x3a, 0x50, 0x5c],
        place: [0xa8, 0xd0, 0xff],
        life: [[0x6f, 0xe0, 0x8a], [0xff, 0xc8, 0x4a], [0xff, 0x5a, 0x4a]],
        plate: None,
    };
}

impl Default for Style {
    fn default() -> Self {
        Self::DEFAULT
    }
}
