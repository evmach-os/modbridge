//! O motor com o jogo aberto: onde ele está e o que é preciso para chamar as funções dele.

use std::ffi::c_void;

use mb_loader::memory::{Memory, ProcessMemory, module_base};

use crate::db::Db;
use crate::find::{Places, places};

/// Um objeto do jogo.
pub type Object = *mut c_void;

#[derive(Debug, Clone, Copy)]
pub struct Engine {
    base: u64,
    places: Places,
}

const PIECE: usize = 1 << 20;

/// Cópia do executável como está na memória. O que não puder ser lido fica zerado.
fn image(base: u64) -> Option<Vec<u8>> {
    let memory = &ProcessMemory;
    let pe = base + u64::from(memory.u32(base + 0x3C)?);
    let size = memory.u32(pe + 24 + 56)? as usize;
    if size > 1 << 30 {
        return None;
    }
    let mut bytes = vec![0; size];
    for (i, piece) in bytes.chunks_mut(PIECE).enumerate() {
        let at = base + (i * PIECE) as u64;
        if !memory.read(at, piece) {
            for (n, page) in piece.chunks_mut(0x1000).enumerate() {
                memory.read(at + (n * 0x1000) as u64, page);
            }
        }
    }
    Some(bytes)
}

impl Engine {
    /// Procura o motor no processo. Leva alguns segundos: nunca na thread do jogo.
    pub fn find() -> Result<Self, String> {
        let base = module_base();
        let bytes = image(base).ok_or("não consegui ler o executável")?;
        let places = places(&bytes)?;
        Ok(Self { base, places })
    }

    pub fn places(&self) -> &Places {
        &self.places
    }

    /// O banco de tipos. Uns 50 MB: pegue o que precisa e solte.
    pub fn types(&self) -> Result<Db, String> {
        Db::load(
            &ProcessMemory,
            self.base + self.places.types,
            self.base + self.places.code,
        )
    }

    /// O ambiente desta thread, o primeiro argumento de toda função do jogo. `None` = o motor ainda não o criou.
    ///
    /// # Safety
    /// Só numa thread do próprio motor, como dentro de uma etapa ([`crate::stages`]).
    pub unsafe fn context(&self) -> Option<Object> {
        let global = ProcessMemory.ptr(self.base + self.places.context)?;
        let at = (self.base + self.places.thread) as usize;
        // SAFETY: `places` achou esta função pelo código que a chama, sempre com estes dois argumentos.
        let get =
            unsafe { std::mem::transmute::<usize, extern "system" fn(u64, i32) -> Object>(at) };
        let context = get(global, -1);
        (!context.is_null()).then_some(context)
    }

    /// Entra nas funções do jogo até o valor devolvido ser solto. Sem isto, uma função do jogo que passe pelo motor e volte ao jogo
    /// solta, na volta, os objetos de quem a chamou: o jogo fecha.
    ///
    /// # Safety
    /// `context` é o desta thread, de [`Self::context`], e o valor devolvido é solto nela, antes de a etapa acabar. Os objetos criados
    /// lá dentro não valem depois disso.
    #[must_use]
    pub unsafe fn inside(&self, context: Object) -> Inside {
        let leave = self.places.leave;
        let at = |place: u64| (self.base + place) as usize;
        let inside = Inside {
            context,
            leave: [leave.error, leave.objects, leave.end].map(at),
        };
        // SAFETY: é o que o próprio motor faz ao entrar.
        unsafe {
            if inside.count().read() == 0 {
                run(at(self.places.enter), context);
            }
            *inside.count() += 1;
            *inside.calls() += 1;
        }
        inside
    }

    /// A lista de etapas: onde começa e quantas são. `None` = o programa ainda não foi criado.
    pub(crate) fn stages(&self) -> Option<(u64, usize)> {
        let application = ProcessMemory.ptr(self.base + self.places.application)?;
        let count = ProcessMemory.u32(application + self.places.stage_count)? as usize;
        Some((application + self.places.stages, count))
    }
}
/// Dentro das funções do jogo ([`Engine::inside`]).
pub struct Inside {
    context: Object,
    leave: [usize; 3],
}

impl Inside {
    /// Quantos estão lá dentro.
    fn count(&self) -> *mut i32 {
        self.context.wrapping_byte_add(0x78).cast()
    }

    /// Quantas chamadas do motor a uma função do jogo. É outra conta, e quando ela volta a zero os objetos também são soltos.
    fn calls(&self) -> *mut i32 {
        self.context.wrapping_byte_add(0x7c).cast()
    }
}

impl Drop for Inside {
    fn drop(&mut self) {
        let [error, objects, end] = self.leave;
        // SAFETY: é o que o próprio motor faz ao sair, com o ambiente que `inside` recebeu.
        unsafe {
            *self.calls() -= 1;
            *self.count() -= 1;
            if self.count().read() != 0 {
                return;
            }
            let state: *const Object = self.context.byte_add(0x50).cast::<*const Object>().read();
            if !state.add(3).read().is_null() {
                run(error, self.context);
            }
            run(objects, self.context);
            run(end, self.context);
        }
    }
}

/// # Safety
/// `at` é uma função do motor que só recebe o ambiente.
unsafe fn run(at: usize, context: Object) {
    // SAFETY: de quem chama.
    let run = unsafe { std::mem::transmute::<usize, extern "system-unwind" fn(Object)>(at) };
    run(context);
}
