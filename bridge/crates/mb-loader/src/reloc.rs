//! Leitura do começo de uma função e cópia dele para outro endereço (x86-64 e x86).
//!
//! Só cálculo, sem tocar na memória do processo: dá para testar cada tipo de instrução com bytes soltos.

use std::fmt;

use iced_x86::{
    BlockEncoder, BlockEncoderOptions, Code, Decoder, DecoderOptions, FlowControl, Instruction,
    InstructionBlock, Mnemonic, OpKind,
};

/// Os bits do programa em que isto roda.
pub const BITS: u32 = usize::BITS;

/// Quanto do corpo é conferido quando o tamanho da função é desconhecido.
const MAX_BODY_SCAN: usize = 4096;

/// Por que o começo da função não pode ser copiado. Nada foi escrito.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum RelocError {
    /// Bytes que não formam uma instrução.
    InvalidInstruction { offset: usize },
    /// Instrução que não sabemos copiar com segurança.
    UnsupportedInstruction { offset: usize },
    /// A função acaba antes de caber o salto.
    TooShort { available: usize, needed: usize },
    /// Algum salto cai no meio do trecho que seria trocado.
    JumpIntoPrologue { from: usize, to: usize },
    /// A instrução lê ou aponta para o próprio trecho que seria trocado.
    ReferencesPrologue { offset: usize },
    /// O dado apontado fica longe demais do trampolim.
    OutOfReach(String),
}

impl fmt::Display for RelocError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::InvalidInstruction { offset } => write!(f, "instrução inválida em +{offset:#x}"),
            Self::UnsupportedInstruction { offset } => {
                write!(f, "instrução sem suporte em +{offset:#x}")
            }
            Self::TooShort { available, needed } => {
                write!(f, "função curta demais: {available} de {needed} bytes")
            }
            Self::JumpIntoPrologue { from, to } => {
                write!(
                    f,
                    "o salto em +{from:#x} cai em +{to:#x}, no meio do trecho a trocar"
                )
            }
            Self::ReferencesPrologue { offset } => {
                write!(
                    f,
                    "a instrução em +{offset:#x} aponta para o próprio trecho a trocar"
                )
            }
            Self::OutOfReach(m) => write!(f, "endereço fora do alcance do trampolim: {m}"),
        }
    }
}

impl std::error::Error for RelocError {}

/// Instruções do começo da função que vão para o trampolim.
#[derive(Debug, Clone)]
pub struct Prologue {
    bits: u32,
    ip: u64,
    instructions: Vec<Instruction>,
    len: usize,
}

/// Começo da função já copiado, terminando com o salto de volta.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Relocated {
    pub bytes: Vec<u8>,
    /// Início de cada instrução: `(posição original, posição na cópia)`.
    pub map: Vec<(usize, usize)>,
}

fn ends_flow(i: &Instruction) -> bool {
    matches!(
        i.flow_control(),
        FlowControl::Return
            | FlowControl::UnconditionalBranch
            | FlowControl::IndirectBranch
            | FlowControl::Interrupt
            | FlowControl::Exception
    )
}

fn near_target(i: &Instruction) -> Option<u64> {
    matches!(i.op0_kind(), OpKind::NearBranch64 | OpKind::NearBranch32)
        .then(|| i.near_branch_target())
}

fn unsupported(i: &Instruction) -> bool {
    // Desvios de 16 bits mudam de sentido entre Intel e AMD; xbegin guarda um endereço de retorno próprio.
    matches!(
        i.op0_kind(),
        OpKind::NearBranch16 | OpKind::FarBranch16 | OpKind::FarBranch32
    ) || matches!(i.code(), Code::Xbegin_rel16 | Code::Xbegin_rel32)
}

/// Só preenchimento entre funções (`int3` ou `nop`) de `from` até `to`?
fn is_padding(bits: u32, code: &[u8], from: usize, to: usize) -> bool {
    if to > code.len() {
        return false;
    }
    let mut decoder = Decoder::new(bits, &code[from..], DecoderOptions::NONE);
    while from + decoder.position() < to {
        if !matches!(decoder.decode().mnemonic(), Mnemonic::Nop | Mnemonic::Int3) {
            return false;
        }
    }
    true
}

impl Prologue {
    /// Separa as instruções inteiras que cobrem `needed` bytes no começo de `code` e confere se dá para trocá-las.
    ///
    /// `ip` é o endereço de `code[0]`. `function_len` é o tamanho da função, quando conhecido (tabela `.pdata`);
    /// sem ele, o corpo é seguido até o primeiro fim que nenhum salto ultrapassa.
    pub fn analyze(
        code: &[u8],
        ip: u64,
        needed: usize,
        function_len: Option<usize>,
    ) -> Result<Self, RelocError> {
        Self::analyze_for(BITS, code, ip, needed, function_len)
    }

    /// Como [`Prologue::analyze`], para um programa de `bits` (32 ou 64).
    pub fn analyze_for(
        bits: u32,
        code: &[u8],
        ip: u64,
        needed: usize,
        function_len: Option<usize>,
    ) -> Result<Self, RelocError> {
        let mut decoder = Decoder::with_ip(bits, code, ip, DecoderOptions::NONE);
        let mut instructions = Vec::new();
        let mut len = 0usize;
        while len < needed {
            let ended = instructions.last().is_some_and(ends_flow)
                || function_len.is_some_and(|f| len >= f && len > 0);
            if ended {
                // A função acabou. O salto ainda cabe se o resto for só preenchimento.
                if is_padding(bits, code, len, needed) {
                    break;
                }
                return Err(RelocError::TooShort {
                    available: len,
                    needed,
                });
            }
            if !decoder.can_decode() {
                return Err(RelocError::TooShort {
                    available: len,
                    needed,
                });
            }
            let i = decoder.decode();
            if i.is_invalid() {
                return Err(RelocError::InvalidInstruction { offset: len });
            }
            if unsupported(&i) {
                return Err(RelocError::UnsupportedInstruction { offset: len });
            }
            len += i.len();
            instructions.push(i);
        }
        let this = Self {
            bits,
            ip,
            instructions,
            len,
        };
        this.check_references()?;
        this.check_body(code, len.max(needed), function_len)?;
        Ok(this)
    }

    /// Bytes originais cobertos por instruções inteiras.
    #[allow(clippy::len_without_is_empty)]
    pub fn len(&self) -> usize {
        self.len
    }

    fn offset_of(&self, i: &Instruction) -> usize {
        (i.ip() - self.ip) as usize
    }

    /// Referências das instruções copiadas ao próprio trecho.
    fn check_references(&self) -> Result<(), RelocError> {
        let end = self.ip + self.len as u64;
        for i in &self.instructions {
            let from = self.offset_of(i);
            if let Some(t) = near_target(i)
                && t > self.ip
                && t < end
                && !self.instructions.iter().any(|o| o.ip() == t)
            {
                return Err(RelocError::JumpIntoPrologue {
                    from,
                    to: (t - self.ip) as usize,
                });
            }
            // Em 32 bits, chamar a instrução seguinte é o jeito de um código saber onde está: na cópia a resposta mudaria.
            if i.flow_control() == FlowControl::Call
                && near_target(i).is_some_and(|t| t > self.ip && t <= end)
            {
                return Err(RelocError::ReferencesPrologue { offset: from });
            }
            if i.is_ip_rel_memory_operand() && (self.ip..end).contains(&i.ip_rel_memory_address()) {
                return Err(RelocError::ReferencesPrologue { offset: from });
            }
        }
        Ok(())
    }

    /// Procura no resto da função saltos que voltem para o meio do trecho trocado.
    ///
    /// Saltos vindos de outra função para o meio desta não são detectados (compiladores não geram isso).
    fn check_body(
        &self,
        code: &[u8],
        patched: usize,
        function_len: Option<usize>,
    ) -> Result<(), RelocError> {
        let limit = function_len.unwrap_or(MAX_BODY_SCAN).min(code.len());
        let patched_end = self.ip + patched as u64;
        // Alvo mais distante já visto: sem o tamanho da função, é o que diz se o código continua depois de um `ret`.
        let mut furthest = self
            .instructions
            .iter()
            .filter_map(jump_target)
            .max()
            .unwrap_or(0);
        let over = |i: &Instruction, furthest: u64| {
            function_len.is_none() && ends_flow(i) && furthest < i.next_ip()
        };

        if self.len >= limit || self.instructions.last().is_some_and(|i| over(i, furthest)) {
            return Ok(());
        }
        let start = self.ip + self.len as u64;
        let mut decoder = Decoder::with_ip(
            self.bits,
            &code[self.len..limit],
            start,
            DecoderOptions::NONE,
        );
        while decoder.can_decode() {
            let i = decoder.decode();
            if i.is_invalid() {
                // Com o tamanho conhecido pode ser uma tabela no meio do código: segue adiante.
                if function_len.is_none() {
                    break;
                }
                continue;
            }
            if let Some(t) = near_target(&i)
                && t > self.ip
                && t < patched_end
            {
                return Err(RelocError::JumpIntoPrologue {
                    from: self.offset_of(&i),
                    to: (t - self.ip) as usize,
                });
            }
            furthest = furthest.max(jump_target(&i).unwrap_or(0));
            if over(&i, furthest) {
                break;
            }
        }
        Ok(())
    }

    /// Posições de retorno de chamadas que ficam no meio do trecho de `patched` bytes: uma thread dentro da função
    /// chamada voltaria para bytes trocados.
    pub fn inner_return_offsets(&self, patched: usize) -> Vec<usize> {
        self.instructions
            .iter()
            .filter(|i| {
                matches!(
                    i.flow_control(),
                    FlowControl::Call | FlowControl::IndirectCall
                )
            })
            .map(|i| (i.next_ip() - self.ip) as usize)
            .filter(|&o| o < patched)
            .collect()
    }

    /// Copia as instruções para `new_ip`, corrigindo endereços relativos, e acrescenta o salto de volta.
    pub fn relocate(&self, new_ip: u64) -> Result<Relocated, RelocError> {
        let mut block = self.instructions.clone();
        // O salto de volta leva IP 0 de propósito: com o IP real, o alvo dele seria ele mesmo (laço infinito).
        let jump = if self.bits == 64 {
            Code::Jmp_rel32_64
        } else {
            Code::Jmp_rel32_32
        };
        let mut back = Instruction::with_branch(jump, self.ip + self.len as u64)
            .map_err(|e| RelocError::OutOfReach(e.to_string()))?;
        back.set_ip(0);
        block.push(back);

        let out = BlockEncoder::encode(
            self.bits,
            InstructionBlock::new(&block, new_ip),
            BlockEncoderOptions::RETURN_NEW_INSTRUCTION_OFFSETS,
        )
        .map_err(|e| RelocError::OutOfReach(e.to_string()))?;

        // O codificador não informa a posição das instruções que virou em outras: conta pelas geradas.
        let mut map = Vec::with_capacity(self.instructions.len());
        let mut decoder =
            Decoder::with_ip(self.bits, &out.code_buffer, new_ip, DecoderOptions::NONE);
        for (i, &known) in self.instructions.iter().zip(&out.new_instruction_offsets) {
            let at = decoder.position();
            let generated = if known == u32::MAX {
                match i.flow_control() {
                    FlowControl::ConditionalBranch
                        if i.is_loop() || i.is_loopcc() || i.is_jcx_short() =>
                    {
                        3
                    }
                    FlowControl::ConditionalBranch => 2,
                    _ => 1,
                }
            } else {
                if known as usize != at {
                    return Err(RelocError::UnsupportedInstruction {
                        offset: self.offset_of(i),
                    });
                }
                1
            };
            map.push((self.offset_of(i), at));
            for _ in 0..generated {
                let _ = decoder.decode();
            }
        }
        Ok(Relocated {
            bytes: out.code_buffer,
            map,
        })
    }
}

/// Alvo de salto (chamadas não contam).
fn jump_target(i: &Instruction) -> Option<u64> {
    if i.flow_control() == FlowControl::Call {
        None
    } else {
        near_target(i)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const IP: u64 = 0x1_4000_1000;
    const NEAR: u64 = 0x1_3FFF_0010;
    const FAR: u64 = 0x7FF0_0000_0010;

    /// Completa com `ret` e preenchimento, como uma função de verdade.
    fn function(start: &[u8]) -> Vec<u8> {
        let mut code = start.to_vec();
        code.push(0xC3);
        code.resize(code.len() + 32, 0xCC);
        code
    }

    fn analyze(start: &[u8], needed: usize) -> Result<Prologue, RelocError> {
        Prologue::analyze_for(64, &function(start), IP, needed, None)
    }

    fn decode(copy: &Relocated, ip: u64) -> Vec<Instruction> {
        let mut decoder = Decoder::with_ip(64, &copy.bytes, ip, DecoderOptions::NONE);
        let mut all = Vec::new();
        while decoder.can_decode() {
            all.push(decoder.decode());
        }
        all
    }

    /// Endereço final de um salto ou chamada na cópia, direto ou pelo ponteiro guardado no fim dela.
    fn destination(copy: &Relocated, ip: u64, i: &Instruction) -> u64 {
        if let Some(t) = near_target(i) {
            return t;
        }
        assert!(
            i.is_ip_rel_memory_operand(),
            "salto inesperado: {:?}",
            i.code()
        );
        let at = (i.ip_rel_memory_address() - ip) as usize;
        u64::from_le_bytes(copy.bytes[at..at + 8].try_into().unwrap())
    }

    #[test]
    fn plain_instructions_are_copied_as_they_are() {
        // mov [rsp+8], rbx ; push rdi ; sub rsp, 20h
        let code = [0x48, 0x89, 0x5C, 0x24, 0x08, 0x57, 0x48, 0x83, 0xEC, 0x20];
        let p = analyze(&code, 5).unwrap();
        assert_eq!(p.len(), 5);
        let copy = p.relocate(NEAR).unwrap();
        assert_eq!(copy.bytes[..5], code[..5]);
        assert_eq!(copy.map, [(0, 0)]);
        // Termina voltando para a instrução seguinte.
        assert_eq!(destination(&copy, NEAR, &decode(&copy, NEAR)[1]), IP + 5);

        let p = analyze(&code, 6).unwrap();
        assert_eq!(p.relocate(NEAR).unwrap().map, [(0, 0), (5, 5)]);
    }

    #[test]
    fn far_copy_returns_with_an_absolute_jump() {
        let code = [
            0x48, 0x89, 0x5C, 0x24, 0x08, 0x57, 0x48, 0x83, 0xEC, 0x20, 0x48, 0x8B, 0xD9, 0x48,
            0x8B, 0xFA,
        ];
        let p = analyze(&code, 14).unwrap();
        assert_eq!(p.len(), 16);
        let copy = p.relocate(FAR).unwrap();
        let back = decode(&copy, FAR)[p.instructions.len()];
        assert_eq!(destination(&copy, FAR, &back), IP + 16);
    }

    #[test]
    fn rip_relative_memory_keeps_its_address() {
        let cases: [(&[u8], u64); 4] = [
            (&[0x48, 0x8B, 0x05, 0x00, 0x01, 0x00, 0x00], 7), // mov rax, [rip+100h]
            (&[0x48, 0x8D, 0x0D, 0x00, 0x01, 0x00, 0x00], 7), // lea rcx, [rip+100h]
            (&[0x83, 0x3D, 0x00, 0x01, 0x00, 0x00, 0x05], 7), // cmp dword [rip+100h], 5
            (&[0xF3, 0x0F, 0x10, 0x05, 0x00, 0x01, 0x00, 0x00], 8), // movss xmm0, [rip+100h]
        ];
        for (code, len) in cases {
            let copy = analyze(code, 5).unwrap().relocate(NEAR).unwrap();
            let first = decode(&copy, NEAR)[0];
            assert_eq!(first.len() as u64, len);
            assert_eq!(
                first.ip_rel_memory_address(),
                IP + len + 0x100,
                "{code:02X?}"
            );
        }
    }

    #[test]
    fn rip_relative_memory_out_of_reach_is_refused() {
        let p = analyze(&[0x48, 0x8B, 0x05, 0x00, 0x01, 0x00, 0x00], 5).unwrap();
        assert!(matches!(p.relocate(FAR), Err(RelocError::OutOfReach(_))));
    }

    #[test]
    fn jumps_and_calls_keep_their_target() {
        // (bytes, posição do salto, alvo a partir de IP, salto condicional)
        let cases: [(&[u8], usize, i64, bool); 7] = [
            (&[0x85, 0xC9, 0x74, 0x40, 0x90], 1, 0x44, true), // jz curto
            (&[0x0F, 0x85, 0x00, 0x10, 0x00, 0x00], 0, 0x1006, true), // jnz longo
            (&[0xEB, 0x40], 0, 0x42, false),                  // jmp curto
            (&[0xE9, 0x00, 0x10, 0x00, 0x00], 0, 0x1005, false), // jmp longo
            (&[0xE8, 0xFB, 0xEF, 0xFF, 0xFF], 0, -0x1000, false), // call para trás
            (&[0xE3, 0x40, 0x90, 0x90, 0x90], 0, 0x42, true), // jrcxz
            (&[0xE2, 0x40, 0x90, 0x90, 0x90], 0, 0x42, true), // loop
        ];
        for (code, index, target, conditional) in cases {
            let mut code = code.to_vec();
            if code == [0xEB, 0x40] {
                // Depois de um salto sem volta, só preenchimento.
                code.extend([0xCC; 70]);
            }
            let p = analyze(&code, 5).unwrap_or_else(|e| panic!("{code:02X?}: {e}"));
            for ip in [NEAR, FAR] {
                let copy = p.relocate(ip).unwrap();
                let start = copy.map[index].1;
                let next = copy.map.get(index + 1).map_or(copy.bytes.len(), |m| m.1);
                let expected = IP.wrapping_add_signed(target);
                let reaches = decode(&copy, ip)
                    .iter()
                    .filter(|i| {
                        ((i.ip() - ip) as usize) >= start && ((i.ip() - ip) as usize) < next
                    })
                    .filter(|i| i.flow_control() != FlowControl::Next)
                    .filter(|i| near_target(i).is_some() || i.is_ip_rel_memory_operand())
                    .any(|i| destination(&copy, ip, i) == expected);
                assert!(
                    reaches,
                    "{code:02X?} para {ip:#x} (condicional: {conditional})"
                );
            }
        }
    }

    #[test]
    fn rewritten_instructions_keep_the_map_right() {
        // jrcxz +40h ; mov eax, ecx ; push rbx: a primeira vira três instruções.
        let p = analyze(&[0xE3, 0x40, 0x89, 0xC8, 0x53], 5).unwrap();
        for ip in [NEAR, FAR] {
            let copy = p.relocate(ip).unwrap();
            for (old, new) in &copy.map[1..] {
                let original = function(&[0xE3, 0x40, 0x89, 0xC8, 0x53]);
                assert_eq!(copy.bytes[*new], original[*old]);
            }
        }
        // jz longo ; mov eax, ecx ; push rbx: longe, vira duas.
        let code = [
            0x0F, 0x84, 0x00, 0x10, 0x00, 0x00, 0x89, 0xC8, 0x53, 0x90, 0x90, 0x90, 0x90, 0x90,
        ];
        let copy = analyze(&code, 14).unwrap().relocate(FAR).unwrap();
        let (_, at) = copy.map[1];
        assert_eq!(copy.bytes[at..at + 3], [0x89, 0xC8, 0x53]);
    }

    #[test]
    fn jump_between_copied_instructions_stays_in_the_copy() {
        // test ecx, ecx ; jz +2 ; mov eax, ecx ; push rbx
        let p = analyze(&[0x85, 0xC9, 0x74, 0x02, 0x89, 0xC8, 0x53], 7).unwrap();
        let copy = p.relocate(NEAR).unwrap();
        let jump = decode(&copy, NEAR)[1];
        assert_eq!(near_target(&jump), Some(NEAR + copy.map[3].1 as u64));
    }

    #[test]
    fn jump_to_the_next_instruction_after_the_copy_leaves_it() {
        // test ecx, ecx ; jz +1 ; push rbx (o alvo é justamente onde a função continua)
        let p = analyze(&[0x85, 0xC9, 0x74, 0x01, 0x53], 5).unwrap();
        let copy = p.relocate(NEAR).unwrap();
        assert_eq!(near_target(&decode(&copy, NEAR)[1]), Some(IP + 5));
    }

    #[test]
    fn short_functions_need_padding() {
        // ret seguido de int3: cabe.
        assert_eq!(analyze(&[], 5).unwrap().len(), 1);
        // xor eax, eax ; ret ; outra função logo depois.
        let code = [0x33, 0xC0, 0xC3, 0x48, 0x89, 0x5C, 0x24, 0x08];
        assert_eq!(
            Prologue::analyze_for(64, &code, IP, 5, None).unwrap_err(),
            RelocError::TooShort {
                available: 3,
                needed: 5
            }
        );
        // Idem com o tamanho vindo da .pdata, sem `ret` no fim.
        let code = [0x33, 0xC0, 0x53, 0x48, 0x89, 0x5C, 0x24, 0x08];
        assert!(matches!(
            Prologue::analyze_for(64, &code, IP, 5, Some(3)),
            Err(RelocError::TooShort { .. })
        ));
        // Memória acaba antes.
        assert!(matches!(
            Prologue::analyze_for(64, &[0x90; 3], IP, 5, None),
            Err(RelocError::TooShort { .. })
        ));
    }

    #[test]
    fn jumps_into_the_replaced_bytes_are_refused() {
        // push rbx ; push rdi ; mov ecx, eax ; push rsi ; dec ecx ; jnz para o +2 (laço que volta ao começo)
        let code = [0x53, 0x57, 0x89, 0xC1, 0x56, 0xFF, 0xC9, 0x75, 0xF9];
        assert_eq!(
            analyze(&code, 5).unwrap_err(),
            RelocError::JumpIntoPrologue { from: 7, to: 2 }
        );
        // Voltar para o início exato pode.
        let code = [0x53, 0x57, 0x89, 0xC1, 0x56, 0xFF, 0xC9, 0x75, 0xF7];
        assert!(analyze(&code, 5).is_ok());
        // Salto do próprio começo para o meio de uma instrução.
        let code = [0x74, 0x01, 0xB8, 0x90, 0x90, 0x90, 0x90];
        assert!(matches!(
            analyze(&code, 5),
            Err(RelocError::JumpIntoPrologue { from: 0, to: 3 })
        ));
        // Depois de um `ret` no meio, o corpo continua se algum salto passa por cima dele.
        // jz +6 ; push x3 ; nop ; ret ; (alvo) ; jmp para o +3
        let code = [0x74, 0x05, 0x53, 0x57, 0x56, 0x90, 0xC3, 0xEB, 0xFA];
        assert!(matches!(
            analyze(&code, 5),
            Err(RelocError::JumpIntoPrologue { from: 7, to: 3 })
        ));
    }

    #[test]
    fn unsafe_instructions_are_refused() {
        // Byte inválido em 64 bits.
        assert_eq!(
            analyze(&[0x06], 5).unwrap_err(),
            RelocError::InvalidInstruction { offset: 0 }
        );
        // xbegin
        assert!(matches!(
            analyze(&[0xC7, 0xF8, 0, 0, 0, 0], 5),
            Err(RelocError::UnsupportedInstruction { offset: 0 })
        ));
        // lea rax, [rip-7]: aponta para a própria função.
        assert_eq!(
            analyze(&[0x48, 0x8D, 0x05, 0xF9, 0xFF, 0xFF, 0xFF], 5).unwrap_err(),
            RelocError::ReferencesPrologue { offset: 0 }
        );
    }

    const IP32: u64 = 0x0040_1000;
    /// Do outro lado do limite de 2 GB: em 32 bits todo endereço está ao alcance.
    const COPY32: u64 = 0xF000_0010;

    fn analyze32(start: &[u8]) -> Result<Prologue, RelocError> {
        Prologue::analyze_for(32, &function(start), IP32, 5, None)
    }

    #[test]
    fn code_of_32_bits_is_copied_with_its_targets() {
        // push ebp ; mov ebp, esp ; mov eax, [00C06F3Ch]: endereços absolutos não mudam.
        let code = [0x55, 0x8B, 0xEC, 0xA1, 0x3C, 0x6F, 0xC0, 0x00];
        let p = analyze32(&code).unwrap();
        assert_eq!(p.len(), 8);
        let copy = p.relocate(COPY32).unwrap();
        assert_eq!(copy.bytes[..8], code);
        assert_eq!(copy.map, [(0, 0), (1, 1), (3, 3)]);
        // (bytes, alvo): jmp de um atalho, call, jz curto, jecxz.
        let cases: [(&[u8], u64); 4] = [
            (&[0xE9, 0x00, 0x10, 0x00, 0x00], IP32 + 0x1005),
            (&[0xE8, 0x00, 0x10, 0x00, 0x00], IP32 + 0x1005),
            (&[0x74, 0x40, 0x90, 0x90, 0x90], IP32 + 0x42),
            (&[0xE3, 0x40, 0x90, 0x90, 0x90], IP32 + 0x42),
        ];
        for (code, target) in cases {
            let p = analyze32(code).unwrap_or_else(|e| panic!("{code:02X?}: {e}"));
            let copy = p.relocate(COPY32).unwrap();
            let mut decoder = Decoder::with_ip(32, &copy.bytes, COPY32, DecoderOptions::NONE);
            let targets: Vec<u64> = (decoder.iter())
                .filter_map(|i| near_target(&i).map(|t| t & 0xFFFF_FFFF))
                .collect();
            assert!(targets.contains(&target), "{code:02X?}: {targets:X?}");
            assert_eq!(targets.last(), Some(&(IP32 + p.len() as u64)));
        }
    }

    #[test]
    fn code_that_asks_where_it_is_stays_in_place() {
        // call +0 ; pop eax
        assert_eq!(
            analyze32(&[0xE8, 0, 0, 0, 0, 0x58]).unwrap_err(),
            RelocError::ReferencesPrologue { offset: 0 }
        );
    }

    #[test]
    fn return_addresses_inside_the_replaced_bytes_are_known() {
        // call rax ; push x3: quem estiver na chamada volta para o +2.
        let p = analyze(&[0xFF, 0xD0, 0x53, 0x57, 0x56], 5).unwrap();
        assert_eq!(p.inner_return_offsets(5), [2]);
        // Chamada no fim do trecho: a volta cai depois da troca.
        let p = analyze(&[0xE8, 0, 1, 0, 0], 5).unwrap();
        assert!(p.inner_return_offsets(5).is_empty());
    }
}
