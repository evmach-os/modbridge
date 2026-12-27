//! Endereços do controle no jogo. Fora desta tabela, ou com um byte diferente, nada liga.

use mb_cyberpunk_rtti::memory::Memory;
use mb_cyberpunk_rtti::version::{VERSIONS, sha256_hex};

/// Trecho de código que tem de ser idêntico: início, tamanho e SHA-256 (endereços em RVA).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Code {
    pub name: &'static str,
    pub rva: u32,
    pub len: u32,
    pub sha256: &'static str,
}

/// Uma versão do jogo.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Layout {
    pub name: &'static str,
    pub timestamp: u32,
    /// Lê o controle (`XInputGetState`) e faz os eventos de botão.
    pub read_pad: Code,
    /// O controle existe? Também por `XInputGetState`.
    pub has_pad: Code,
    /// Entrega os eventos do controle, só com a janela do jogo na frente.
    pub deliver: Code,
    /// Som: o controle existe? `(índice) -> bool`.
    pub can_rumble: Code,
    /// Som: vibrar. `(saída, grave, agudo) -> resultado`, de 0 a 1.
    pub rumble: Code,
    /// Ponteiros de importação: `XInputGetState` e `GetForegroundWindow`.
    pub iat_get_state: u32,
    pub iat_foreground: u32,
    /// Para onde `GetForegroundWindow` volta em `deliver`.
    pub foreground_return: u32,
    /// Raio de um disparo. `(raio, efeito, saída) -> resultado`.
    pub shoot: Code,
    /// Procura um valor no quadro de dados do efeito: garante o formato que [`crate::aim`] lê.
    pub find_value: Code,
    /// Copia a pose animada para o esqueleto. `(grafo, contexto, pose, nível de detalhe)`.
    pub pose: Code,
    /// Tabela virtual do raio; `shoot` fica em [`SHOOT_SLOT`].
    pub vt_ray: u32,
}

/// Posição de `shoot` na tabela virtual do raio.
pub const SHOOT_SLOT: usize = 0x128;
/// O quadro de dados, no efeito.
pub const BOARD: usize = 0x48;

pub const LAYOUTS: &[Layout] = &[Layout {
    name: "2.51",
    timestamp: VERSIONS[0].timestamp,
    read_pad: Code {
        name: "ler o controle",
        rva: 0xA9_B5F0,
        len: 0x8B1,
        sha256: "7a04aa29a941a22874b1cd598687f58c65e77a3aa4fe3f22ebcce3eeddf7b3d4",
    },
    has_pad: Code {
        name: "procurar o controle",
        rva: 0xA9_C340,
        len: 0x1C,
        sha256: "5e233c72128a61bd759ac251d1f46849d34a1550fe0c22bce787b22b3cf033dc",
    },
    deliver: Code {
        name: "entregar os botões",
        rva: 0xA7_F9F0,
        len: 0x33E,
        sha256: "7fa94e70b651ee37889dc4db7f0a5f75191a2a820102703fa30cc65c123a4644",
    },
    can_rumble: Code {
        name: "procurar quem vibra",
        rva: 0x3DB_24F0,
        len: 0x1B,
        sha256: "03b5abd87531a3142e0994b32e136d2030b73625142e5b85cbb9a4eaaa616b49",
    },
    rumble: Code {
        name: "vibrar",
        rva: 0x3DB_2570,
        len: 0x65,
        sha256: "6f1a8dbc41ae50a3edd62eeed69978efa54d6378e7d59d37b33437d9760f99ea",
    },
    iat_get_state: 0x425_FF78,
    iat_foreground: 0x425_FC78,
    foreground_return: 0xA7_FB13,
    shoot: Code {
        name: "raio do disparo",
        rva: 0x1E3_3050,
        len: 0x51B,
        sha256: "e93d3f3c6b0be186af4caa3096d791e744894e669d02af56d8b88592b3be0bd4",
    },
    find_value: Code {
        name: "dados do disparo",
        rva: 0x19F_0990,
        len: 0xD5,
        sha256: "817d4630d72489f12e9332b8d993dbe74146b71dcfb8a8e7b53fd6a2fe9dc691",
    },
    pose: Code {
        name: "pose do corpo",
        rva: 0x38A_C3B0,
        len: 0x2B1,
        sha256: "999aa057cc4bc59539c30e52e1388743f6c6c2df1441097b766af46666e43389",
    },
    vt_ray: 0x475_3E68,
}];

/// A janela do jogo, no objeto que `deliver` tem em RSI.
pub const WINDOW: usize = 0x1D0;
/// O número do controle, na saída de vibração.
pub const RUMBLE_INDEX: usize = 0x18;

/// Versão do executável carregado em `base`, com o código das funções conferido byte a byte.
pub fn verify(memory: &impl Memory, base: u64) -> Result<&'static Layout, String> {
    let layout = version(memory, base)?;
    check(memory, base, layout)?;
    Ok(layout)
}

/// O mesmo, para a mira: uma parte não depende da outra.
pub fn verify_aim(memory: &impl Memory, base: u64) -> Result<&'static Layout, String> {
    let layout = version(memory, base)?;
    check_aim(memory, base, layout)?;
    Ok(layout)
}

/// O mesmo, para os braços.
pub fn verify_arm(memory: &impl Memory, base: u64) -> Result<&'static Layout, String> {
    let layout = version(memory, base)?;
    same(memory, base, &[layout.pose])?;
    Ok(layout)
}

fn version(memory: &impl Memory, base: u64) -> Result<&'static Layout, String> {
    let timestamp = memory
        .u32(base + 0x3C)
        .and_then(|pe| memory.u32(base + u64::from(pe) + 8))
        .ok_or("não consegui ler o executável")?;
    LAYOUTS
        .iter()
        .find(|l| l.timestamp == timestamp)
        .ok_or_else(|| format!("versão desconhecida do jogo (compilação {timestamp:08x})"))
}

/// Confere o código. Os ponteiros de importação estão dentro dele: se o código é o esperado, eles também são.
pub fn check(memory: &impl Memory, base: u64, l: &Layout) -> Result<(), String> {
    same(
        memory,
        base,
        &[l.read_pad, l.has_pad, l.deliver, l.can_rumble, l.rumble],
    )
}

/// Confere o raio do disparo e a tabela dele.
pub fn check_aim(memory: &impl Memory, base: u64, l: &Layout) -> Result<(), String> {
    same(memory, base, &[l.shoot, l.find_value])?;
    let slot = memory.u64(base + u64::from(l.vt_ray) + SHOOT_SLOT as u64);
    if slot != Some(base + u64::from(l.shoot.rva)) {
        return Err("a tabela do raio do disparo não é a esperada".into());
    }
    Ok(())
}

fn same(memory: &impl Memory, base: u64, all: &[Code]) -> Result<(), String> {
    for code in all {
        let found = hash(memory, base, code).ok_or(format!("não consegui ler: {}", code.name))?;
        if found != code.sha256 {
            return Err(format!(
                "o código do jogo não é o esperado em {:#x} ({}); outro programa pode ter mexido ali",
                code.rva, code.name
            ));
        }
    }
    Ok(())
}

/// SHA-256 de um trecho.
pub fn hash(memory: &impl Memory, base: u64, code: &Code) -> Option<String> {
    memory
        .block(base + u64::from(code.rva), code.len as usize)
        .map(|b| sha256_hex(&b))
}
