//! Os programas de cálculo do jogo.

use std::collections::HashMap;
use std::sync::{OnceLock, PoisonError, RwLock};

use windows::Win32::Graphics::Direct3D12::D3D12_PIPELINE_STATE_SUBOBJECT_TYPE_CS;

use crate::lack;
use crate::passes::{Pass, contains};

static ALL: RwLock<Option<HashMap<usize, Program>>> = RwLock::new(None);

#[derive(Debug, Clone, Copy)]
pub struct Program {
    /// Muda com o conteúdo.
    #[cfg_attr(not(debug_assertions), expect(dead_code, reason = "só para as provas"))]
    pub number: u64,
    pub pass: Option<Pass>,
    /// Recebe as constantes da cena ([`name_scene`]).
    pub scene: bool,
}

static SCENE: OnceLock<&str> = OnceLock::new();

/// O nome das constantes em que o motor guarda a câmera. Antes de ele criar os programas.
pub fn name_scene(name: &'static str) {
    _ = SCENE.set(name);
}

/// Um número que só depende do conteúdo (FNV-1a).
fn number(code: &[u8]) -> u64 {
    code.iter().fold(0xCBF2_9CE4_8422_2325, |h, b| {
        (h ^ u64::from(*b)).wrapping_mul(0x100_0000_01B3)
    })
}

/// O jogo criou um.
pub fn made(pipeline: usize, code: &[u8]) {
    let new = Program {
        number: number(code),
        pass: Pass::of(code),
        scene: SCENE.get().is_some_and(|n| contains(code, n.as_bytes())),
    };
    #[cfg(debug_assertions)]
    crate::proof::program(new.number, code);
    lack::program(new.pass.is_some(), new.scene);
    let mut all = ALL.write().unwrap_or_else(PoisonError::into_inner);
    all.get_or_insert_default().insert(pipeline, new);
}

pub fn of(pipeline: usize) -> Option<Program> {
    let all = ALL.read().unwrap_or_else(PoisonError::into_inner);
    all.as_ref()?.get(&pipeline).copied()
}

/// O programa de cálculo dentro de uma descrição em partes: endereço e tamanho.
pub fn compute_in(all: &[u8]) -> Option<(usize, usize)> {
    let word = |at: usize| Some(usize::from_ne_bytes(all.get(at..at + 8)?.try_into().ok()?));
    // Cada parte começa alinhada em 8. As outras não interessam: num programa de cálculo ele vem logo no começo.
    (0..all.len() / 8).map(|i| i * 8).find_map(|at| {
        let kind = u32::from_ne_bytes(all.get(at..at + 4)?.try_into().ok()?);
        let (code, size) = (word(at + 8)?, word(at + 16)?);
        let good = kind == D3D12_PIPELINE_STATE_SUBOBJECT_TYPE_CS.0 as u32
            && code != 0
            && (32..1 << 24).contains(&size);
        good.then_some((code, size))
    })
}
