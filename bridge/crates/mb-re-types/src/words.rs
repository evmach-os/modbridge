//! Textos novos e a classe de um nome, feitos pelo próprio motor: é o que ele pede para criar um componente que não está na cena.

use crate::db::Db;
use crate::engine::Object;
use crate::list::array;
use crate::object::{function, some};

type Alone = extern "system-unwind" fn(Object) -> Object;
type Of = extern "system-unwind" fn(Object, Object) -> Object;
type With = extern "system-unwind" fn(Object, Object, Object) -> Object;
type Letter = extern "system-unwind" fn(Object, u16) -> Object;

pub struct Words {
    letter: Letter,
    join: With,
    domain: Alone,
    libraries: Of,
    named: With,
}

impl Words {
    pub fn find(types: &Db) -> Result<Self, String> {
        const TEXT: &str = "System.String";
        // SAFETY: as assinaturas são as que o banco diz, no formato do motor.
        unsafe {
            Ok(Self {
                letter: function(types, "System.Char", "ToString", &["System.Char"])?,
                join: function(types, TEXT, "Concat", &[TEXT, TEXT])?,
                domain: function(types, "System.AppDomain", "get_CurrentDomain", &[])?,
                libraries: function(types, "System.AppDomain", "GetAssemblies", &[])?,
                named: function(types, "System.Reflection.Assembly", "GetType", &[TEXT])?,
            })
        }
    }

    /// Um `System.String` novo. Só vale até o fim da etapa, se nada do jogo o guardar.
    pub fn text(&self, context: Object, text: &str) -> Option<Object> {
        let mut letters = text.encode_utf16().map(|u| (self.letter)(context, u));
        let first = letters.next().and_then(some)?;
        letters.try_fold(first, |all, one| {
            some((self.join)(context, all, some(one)?))
        })
    }

    /// O `System.Type` da classe com este nome inteiro.
    pub fn class(&self, context: Object, name: &str) -> Option<Object> {
        let name = self.text(context, name)?;
        let all = (self.libraries)(context, some((self.domain)(context))?);
        let find = |library| some((self.named)(context, library, name));
        array(some(all)?).into_iter().find_map(find)
    }
}
