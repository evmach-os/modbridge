//! O limite de quadros do jogo. No mundo em 3D cada quadro dele é de um olho só: com o limite de 60 que ele traz, seriam 30 imagens por
//! segundo em cada olho. Ali o limite sobe; no resto vale o da pessoa. A opção salva do jogo não muda.

use crate::db::Db;
use crate::engine::Object;
use crate::object::function;

/// Dois quadros para cada imagem de um headset de 120 Hz.
const FREE: f32 = 240.0;

type Get = extern "system-unwind" fn(Object) -> f32;
type Set = extern "system-unwind" fn(Object, f32);

/// O que pôr no jogo agora, se algo tem de mudar. `kept` é o limite da pessoa, guardado enquanto vale o nosso.
fn change(kept: &mut Option<f32>, now: f32, world: bool) -> Option<f32> {
    if !world {
        return kept.take().filter(|_| now == FREE);
    }
    // Sem limite, ou com um maior, não há o que subir. E se o jogo pôs outro no meio do caminho, é esse o da pessoa.
    if now <= 0.0 || now >= FREE {
        return None;
    }
    *kept = Some(now);
    Some(FREE)
}

pub struct Rate {
    get: Get,
    set: Set,
}

impl Rate {
    pub fn find(types: &Db) -> Result<Self, String> {
        const APP: &str = "via.Application";
        // SAFETY: as assinaturas são as que o banco diz, e as duas são estáticas.
        unsafe {
            Ok(Self {
                get: function(types, APP, "get_MaxFps", &[])?,
                set: function(types, APP, "set_MaxFps", &[])?,
            })
        }
    }

    /// Uma vez por quadro. Devolve o que mudou, para o registro.
    pub fn step(&self, context: Object, kept: &mut Option<f32>, world: bool) -> Option<f32> {
        if !world && kept.is_none() {
            return None;
        }
        let new = change(kept, (self.get)(context), world)?;
        (self.set)(context, new);
        Some(new)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_limit_of_the_person_comes_back() {
        let mut kept = None;
        assert_eq!(change(&mut kept, 60.0, true), Some(FREE));
        assert_eq!(change(&mut kept, FREE, true), None);
        // As opções do jogo, abertas no meio: agora a pessoa quer 30.
        assert_eq!(change(&mut kept, 30.0, true), Some(FREE));
        assert_eq!(change(&mut kept, FREE, false), Some(30.0));
        assert_eq!(change(&mut kept, 30.0, false), None);
        assert_eq!(change(&mut kept, 0.0, true), None, "já não tem limite");
        assert_eq!(kept, None);
    }
}
