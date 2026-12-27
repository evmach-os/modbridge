//! A função do jogo que diz que ponto de uma tela um raio acerta: a mesma que ele usa com o olhar.

use std::ffi::c_void;

use mb_cyberpunk_call::Held;
use mb_cyberpunk_rtti::memory::{ProcessMemory, module_base};

use crate::glass::Ray;
use crate::layout::{self, Layout};

/// A resposta do jogo. Os dois primeiros campos são referências fracas: a tela e o componente.
#[repr(C)]
#[derive(Default)]
struct Answer {
    window: [u64; 2],
    component: [u64; 2],
    /// O ponto, nas medidas da tela.
    at: [f32; 2],
    rest: [f32; 4],
}
const _: () = assert!(size_of::<Answer>() == 0x38);

type F = unsafe extern "system" fn(
    *const c_void,
    *const c_void,
    *const Ray,
    *mut Answer,
    *mut bool,
) -> u8;

pub struct Picker {
    mesh: F,
    plane: F,
    /// Uma só para sempre: o jogo solta as referências da resposta anterior ao escrever a nova. A última fica: são só dois
    /// contadores, e soltá-los exigiria outra função dele.
    answer: Answer,
}

impl Picker {
    pub fn open() -> Result<(Self, &'static Layout), String> {
        let base = module_base();
        let layout = layout::verify(&ProcessMemory, base)?;
        // SAFETY: `verify` conferiu cada byte das duas, e elas têm esta assinatura.
        let [mesh, plane] = [layout.mesh, layout.plane].map(|(rva, ..)| unsafe {
            std::mem::transmute::<usize, F>(base as usize + rva as usize)
        });
        let picker = Self {
            mesh,
            plane,
            answer: Answer::default(),
        };
        Ok((picker, layout))
    }

    /// Onde o raio cai na tela. `component` é uma referência viva a um `WorldWidgetComponent`, na thread do jogo.
    pub fn pick(&mut self, component: &Held, ray: &Ray) -> Option<[f32; 2]> {
        component.object()?;
        // Cada função recusa as telas da outra.
        for f in [self.mesh, self.plane] {
            let mut mirrored = false;
            // SAFETY: o componente está vivo e foi conferido pela classe; as duas só leem dele e escrevem em `answer`.
            let hit = unsafe {
                f(
                    std::ptr::null(),
                    component.as_ptr(),
                    ray,
                    &mut self.answer,
                    &mut mirrored,
                )
            };
            if hit != 0 {
                let at = self.answer.at;
                return at.iter().all(|v| v.is_finite()).then_some(at);
            }
        }
        None
    }
}
