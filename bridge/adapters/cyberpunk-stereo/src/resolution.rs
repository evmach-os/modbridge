//! O tamanho da imagem do jogo em VR.
//!
//! Os dois olhos dividem a imagem do jogo: num monitor de 2560 x 1440 sobram 1280 x 1440 para cada um, bem menos do que o
//! headset mostra. Ao aplicar o vídeo, o jogo copia a resolução da opção para a janela e para a imagem; aqui ela é trocada
//! antes disso e devolvida depois: o jogo grava a opção, e um tamanho que não está na lista dele viraria o primeiro dela,
//! 1024 x 768. A janela passa das bordas do monitor; nada muda no Windows.

use std::sync::atomic::{AtomicU32, AtomicU64, AtomicUsize, Ordering::*};
use std::sync::{Mutex, PoisonError};

use mb_cyberpunk_rtti::memory::{ProcessMemory, module_base};
use mb_loader::hooks::InlineHook;

use crate::layer::retry;
use crate::layout::{self, Code};

/// `(opções de vídeo)`; o resto dos argumentos só passa adiante.
type Apply = extern "system-unwind" fn(*mut u8, usize, usize, usize) -> usize;

/// O começo da função, com tudo o que lê a largura e a altura.
const APPLY: Code = Code {
    name: "aplicar o vídeo",
    rva: 0x34E_1D90,
    len: 0x3D7,
    sha256: "22ae34615a4c09324221993c14f8a269de2a412ed7a75df9c2e9c38e7278dc9e",
};

/// Campos das opções de vídeo.
const WIDTH: usize = 0x8C;
const HEIGHT: usize = 0x90;
/// A resolução já aplicada. Diferente da opção, o jogo aplica o vídeo de novo.
const APPLIED: [usize; 2] = [0x18, 0x1C];
const WINDOW: usize = 0x98;
/// A tela cheia exclusiva só aceita os modos do monitor.
const EXCLUSIVE: u8 = 2;

/// Largura nos 32 bits altos, altura nos baixos. Zero = a da opção.
static WANTED: AtomicU64 = AtomicU64::new(0);
static ORIGINAL: AtomicUsize = AtomicUsize::new(0);
static CALLS: AtomicU32 = AtomicU32::new(0);
static CHANGED: AtomicU32 = AtomicU32::new(0);
static INSTALLED: Mutex<Option<InlineHook>> = Mutex::new(None);

/// Pede uma imagem de `width` x `height`. Chame antes de o jogo criar o vídeo: ele só olha ao aplicá-lo.
pub fn ask(width: u32, height: u32) -> Result<(), String> {
    let mut installed = INSTALLED.lock().unwrap_or_else(PoisonError::into_inner);
    if installed.is_none() {
        let base = module_base();
        layout::verify_code(&ProcessMemory, base, &APPLY)?;
        let at = (base + u64::from(APPLY.rva)) as usize;
        // SAFETY: o começo da função foi conferido byte a byte, e o desvio repassa os quatro registradores.
        let hook = unsafe { InlineHook::new(at, on_apply as *const () as usize) }
            .map_err(|e| format!("não preparei o gancho da resolução: {e}"))?;
        ORIGINAL.store(hook.trampoline(), SeqCst);
        let hook = installed.insert(hook);
        // SAFETY: `ORIGINAL` já aponta para o trampolim, e esta biblioteca nunca é descarregada.
        if let Err(e) = retry(|| unsafe { hook.install() }) {
            *installed = None;
            return Err(format!("não instalei o gancho da resolução: {e}"));
        }
    }
    WANTED.store(u64::from(width) << 32 | u64::from(height), SeqCst);
    Ok(())
}

/// Quantas vezes o jogo aplicou o vídeo, para o log.
pub fn summary() -> String {
    let (calls, changed) = (CALLS.load(Relaxed), CHANGED.load(Relaxed));
    format!("resolução: vídeo aplicado {calls} vezes, {changed} no tamanho do headset")
}

extern "system-unwind" fn on_apply(options: *mut u8, b: usize, c: usize, d: usize) -> usize {
    CALLS.fetch_add(1, Relaxed);
    // SAFETY: gravado antes de o gancho existir; é a função original.
    let original = unsafe { std::mem::transmute::<usize, Apply>(ORIGINAL.load(Acquire)) };
    let wanted = WANTED.load(Acquire);
    // SAFETY: as opções que o jogo passou para a própria função, que lê estes mesmos campos.
    if wanted == 0 || options.is_null() || unsafe { options.add(WINDOW).read() } == EXCLUSIVE {
        return original(options, b, c, d);
    }
    let wanted = [(wanted >> 32) as u32, wanted as u32];
    // SAFETY: idem; os campos de [`APPLIED`] são os que ela escreve.
    unsafe {
        let field = |at: usize| options.add(at).cast::<u32>();
        let chosen = [WIDTH, HEIGHT].map(|at| field(at).read_unaligned());
        let put = |at: [usize; 2], v: [u32; 2]| {
            for (at, v) in at.into_iter().zip(v) {
                field(at).write_unaligned(v);
            }
        };
        put([WIDTH, HEIGHT], wanted);
        let out = original(options, b, c, d);
        put([WIDTH, HEIGHT], chosen);
        put(APPLIED, chosen);
        CHANGED.fetch_add(1, Relaxed);
        out
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    extern "system-unwind" fn game(options: *mut u8, b: usize, c: usize, d: usize) -> usize {
        // SAFETY: o teste passa um bloco maior que os campos.
        let at = |at: usize| unsafe { options.add(at).cast::<u32>().read_unaligned() };
        assert_eq!((b, c, d), (2, 3, 4));
        // SAFETY: idem.
        unsafe {
            options
                .add(APPLIED[0])
                .cast::<u32>()
                .write_unaligned(at(WIDTH));
            options
                .add(APPLIED[1])
                .cast::<u32>()
                .write_unaligned(at(HEIGHT));
        }
        (at(WIDTH) * 10_000 + at(HEIGHT)) as usize
    }

    #[test]
    fn the_game_applies_the_size_asked_except_in_exclusive_mode() {
        ORIGINAL.store(game as *const () as usize, SeqCst);
        let apply = |window: u8| {
            let mut options = [0u8; 0x100];
            options[WIDTH..WIDTH + 4].copy_from_slice(&2560u32.to_le_bytes());
            options[HEIGHT..HEIGHT + 4].copy_from_slice(&1440u32.to_le_bytes());
            options[WINDOW] = window;
            let before = options;
            let size = on_apply(options.as_mut_ptr(), 2, 3, 4);
            // A opção continua a do jogador, e o jogo não vê diferença entre ela e o que aplicou.
            assert_eq!(options[WIDTH..], before[WIDTH..]);
            assert_eq!(
                options[APPLIED[0]..APPLIED[0] + 8],
                before[WIDTH..WIDTH + 8]
            );
            size
        };
        assert_eq!(apply(1), 2560_1440);
        WANTED.store(4128 << 32 | 2208, SeqCst);
        assert_eq!(apply(1), 4128_2208);
        assert_eq!(apply(EXCLUSIVE), 2560_1440);
        WANTED.store(0, SeqCst);
    }
}
