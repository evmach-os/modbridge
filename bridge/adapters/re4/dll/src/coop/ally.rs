//! A Ashley, no co-op ([`mb_coop::Ally`]): como ela está e a ordem de perto ou longe. O lugar e os movimentos dela seguem o caminho dos
//! inimigos ([`super::foes`]).

use mb_coop::{Ally, AllyOrder, AllyState, captor};
use mb_re_types::db::Db;
use mb_re_types::engine::Object;
use mb_re_types::object::{Family, function, some};

use crate::link::{Being, Is, Remake};

type Get = extern "system-unwind" fn(Object, Object) -> Object;
type Ask = extern "system-unwind" fn(Object, Object) -> bool;
type Number = extern "system-unwind" fn(Object, Object) -> i32;
type Order = extern "system-unwind" fn(Object, Object, i32);
type Check = extern "system-unwind" fn(Object, Object, u64) -> bool;
type Switch = extern "system-unwind" fn(Object, Object, bool);

const WHO: &str = "chainsaw.PartnerBaseContext";
const HEAD: &str = "chainsaw.PartnerHeadUpdater";
const PLACES: &str = "chainsaw.Npc.PositioningType";
const STATES: &str = "chainsaw.Npc.State";

pub struct Calls {
    whos: Family,
    carried: Ask,
    hidden: Ask,
    follows: Ask,
    is: Check,
    /// `chainsaw.Npc.State.Down`.
    down: u64,
    /// O jogo deixa que a levem agora?
    may_carry: Ask,
    let_carry: Switch,
    place: Number,
    head: Get,
    heads: Family,
    order: Order,
    close: i32,
    open: i32,
}

impl Calls {
    pub fn find(types: &Db) -> Result<Self, String> {
        let value = |of: &str, name: &str| {
            let all = types.constants(of).into_iter();
            let found = all.into_iter().find(|(n, _)| n == name);
            let found = found.map(|(_, v)| v);
            found.ok_or_else(|| format!("não achei {of}.{name}"))
        };
        let down = value(STATES, "Down")?;
        if down <= 0 {
            return Err(format!("{STATES}.Down não é o que se esperava: {down}"));
        }
        // SAFETY: as assinaturas são as que o banco diz, no formato do motor.
        unsafe {
            Ok(Self {
                whos: Family::of(types, WHO)?,
                carried: function(types, WHO, "get_IsKidnapped", &[])?,
                hidden: function(types, WHO, "get_IsUseHidingGimmick", &[])?,
                follows: function(types, WHO, "get_IsFollow", &[])?,
                is: function(types, WHO, "checkPartnerState", &[STATES])?,
                down: down as u64,
                may_carry: function(types, WHO, "get_IsPermitKidnapped", &[])?,
                let_carry: function(types, WHO, "set_IsPermitKidnapped", &[])?,
                place: function(types, WHO, "get_CurrentPositioningType", &[])?,
                head: function(types, "chainsaw.CharacterContext", "get_HeadUpdater", &[])?,
                heads: Family::of(types, HEAD)?,
                order: function(types, HEAD, "setPositioningType", &[PLACES])?,
                close: value(PLACES, "Close")? as i32,
                open: value(PLACES, "Open")? as i32,
            })
        }
    }

    pub fn state(&self, c: Object, who: Object) -> AllyState {
        if !self.whos.has(who) {
            return AllyState::Following;
        }
        // O pior primeiro: levada, ela também não segue ninguém.
        if (self.carried)(c, who) {
            AllyState::Carried
        } else if (self.is)(c, who, self.down) {
            AllyState::Down
        } else if (self.hidden)(c, who) {
            AllyState::Hidden
        } else if (self.follows)(c, who) {
            AllyState::Following
        } else {
            AllyState::Waiting
        }
    }

    /// Quem acompanha a pessoa agora. O jogo tem um de cada vez.
    pub fn read(&self, game: &Remake, all: &[Being]) -> Option<Ally> {
        let c = game.context();
        let b = all.iter().find(|b| b.is == Is::Partner)?;
        if !self.whos.has(b.who) {
            return None;
        }
        let state = self.state(c, b.who);
        let place = (self.place)(c, b.who);
        let order = [(self.close, AllyOrder::Near), (self.open, AllyOrder::Away)];
        let captor = (state == AllyState::Carried).then(|| {
            let foes = all.iter().filter(|f| f.is == Is::Foe);
            let foes = foes.filter(|f| game.life(f).is_some_and(|l| l[0] > 0));
            let foes: Vec<_> = foes.map(|f| (f.code, game.place(f).0)).collect();
            captor(game.place(b).0, &foes)
        });
        Some(Ally {
            id: b.code,
            state,
            order: order.iter().find(|(n, _)| *n == place).map(|(_, o)| *o),
            captor: captor.flatten(),
        })
    }

    /// No jogo de um convidado ninguém a leva: isso só acontece no de quem hospeda. Verdadeiro = o jogo deixava, e é preciso devolver.
    pub fn keep(&self, c: Object, who: Object) -> bool {
        let may = self.whos.has(who) && (self.may_carry)(c, who);
        if may {
            (self.let_carry)(c, who, false);
        }
        may
    }

    pub fn give_back(&self, c: Object, who: Object) {
        if self.whos.has(who) {
            (self.let_carry)(c, who, true);
        }
    }

    /// A ordem, do jeito que o jogo a guarda: sem botão, vale com controle, teclado ou headset.
    pub fn order(&self, c: Object, who: Object, order: AllyOrder) -> Option<()> {
        let head = some((self.head)(c, who)).filter(|h| self.heads.has(*h))?;
        let place = match order {
            AllyOrder::Near => self.close,
            AllyOrder::Away => self.open,
        };
        (self.order)(c, head, place);
        Some(())
    }
}
