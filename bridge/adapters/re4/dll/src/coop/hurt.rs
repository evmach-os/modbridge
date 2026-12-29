//! O inimigo que um amigo acertou sente o golpe também aqui: o jogo só faz isso com os tiros da pessoa daqui. A vida quem muda é a sala;
//! aqui só vem o susto, que os outros jogos copiam como qualquer movimento dele.

use mb_re_types::db::Db;
use mb_re_types::engine::Object;
use mb_re_types::object::{Family, function, some};
use mb_re_types::virtuals;

type Get = extern "system-unwind" fn(Object, Object) -> Object;
type Number = extern "system-unwind" fn(Object, Object) -> i32;
type Hash = extern "system-unwind" fn(Object, Object) -> u32;
type Apply = extern "system-unwind" fn(Object, Object, u32, bool) -> bool;

const HEAD: &str = "chainsaw.EnemyHeadUpdater";
const DRIVER: &str = "chainsaw.EnemyHeadActionDriver";

pub struct Calls {
    head: Get,
    heads: Family,
    driver: Get,
    drivers: Family,
    doing: Number,
    /// Agarrando alguém, já ferido ou caindo: o jogo termina isso primeiro.
    busy: Vec<i32>,
    /// O número de `getWinceActionHash` na tabela da classe: cada inimigo tem o seu susto.
    wince: i16,
    apply: Apply,
}

impl Calls {
    pub fn find(types: &Db) -> Result<Self, String> {
        let heads = types.find(HEAD).ok_or("não achei os inimigos")?;
        let all = types.methods(heads);
        let wince = all.iter().find(|m| m.name == "getWinceActionHash");
        let kinds = types.constants("chainsaw.character.ActionCategory");
        let busy = kinds.into_iter().filter(|(name, _)| stays(name));
        // SAFETY: as assinaturas são as que o banco diz, no formato do motor.
        unsafe {
            Ok(Self {
                head: function(types, "chainsaw.CharacterContext", "get_HeadUpdater", &[])?,
                heads: Family::of(types, HEAD)?,
                driver: function(types, HEAD, "get_ActionDriver", &[])?,
                drivers: Family::of(types, DRIVER)?,
                doing: function(types, DRIVER, "get_CurrentActionCategory", &[])?,
                busy: busy.map(|(_, n)| n as i32).collect(),
                wince: wince
                    .map(|m| m.slot)
                    .filter(|s| *s >= 0)
                    .ok_or("não achei o susto")?,
                apply: function(
                    types,
                    DRIVER,
                    "forceApplyAction",
                    &["System.UInt32", "System.Boolean"],
                )?,
            })
        }
    }

    /// `None` = ele não pode se assustar agora.
    pub fn wince(&self, c: Object, who: Object) -> Option<()> {
        let head = some((self.head)(c, who)).filter(|h| self.heads.has(*h))?;
        let driver = some((self.driver)(c, head)).filter(|d| self.drivers.has(*d))?;
        if self.busy.contains(&(self.doing)(c, driver)) {
            return None;
        }
        let (_, at) = virtuals::entry(head, self.wince)?;
        // SAFETY: é a função que o banco diz ter este número, na classe de que todas estas descendem.
        let wince = unsafe { std::mem::transmute::<usize, Hash>(at as usize) };
        let hash = Some(wince(c, head)).filter(|h| *h != 0)?;
        (self.apply)(c, driver, hash, true).then_some(())
    }
}

fn stays(category: &str) -> bool {
    matches!(category, "Grapple" | "Damage" | "Die")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn who_grabs_or_falls_finishes_first() {
        assert!(["Grapple", "Damage", "Die"].iter().all(|n| stays(n)));
        assert!(!["General", "Attack", "Extra"].iter().any(|n| stays(n)));
    }
}
