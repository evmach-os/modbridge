//! Para o jogo que não conta como a sala: números de 64 bits, ou a altura no terceiro eixo. A sala fala por números de 32 bits e com a altura
//! no Y; o conector passa por aqui o que entra e o que sai, e na rede tudo continua como o jogo conta.

use std::collections::HashMap;

use mb_shim::link::string_value;
use mb_shim::v1::{CommandResult, CoopPoseFrame, CoopRequest, Event, command_result::Payload};
use mb_shim::v1::{coop_request::Action, value::Kind};

/// Do jogo com a altura no Z (e o giro do contrato: 0 = +Y, 90 = +X) para a sala, e de volta: a conta é a mesma nos dois sentidos.
pub fn swap([x, y, z]: [f32; 3]) -> [f32; 3] {
    [-x, z, y]
}

/// As poses de um quadro, nos dois sentidos.
pub fn swap_frame(frame: &mut CoopPoseFrame) {
    for p in &mut frame.poses {
        [p.x, p.y, p.z] = swap([p.x, p.y, p.z]);
        [p.vx, p.vy, p.vz] = swap([p.vx, p.vy, p.vz]);
    }
}

/// Os números curtos de quem tem número comprido. Cada um tem o seu enquanto o jogo estiver aberto.
#[derive(Default)]
pub struct Words {
    short: HashMap<u64, u32>,
    long: Vec<u64>,
}

fn text(id: u64) -> String {
    format!("0x{id:016x}")
}

fn parse(id: &str) -> Option<u64> {
    u64::from_str_radix(id.strip_prefix("0x")?, 16).ok()
}

impl Words {
    pub fn short(&mut self, id: u64) -> u32 {
        let next = self.long.len() as u32 + 1;
        *self.short.entry(id).or_insert_with(|| {
            self.long.push(id);
            next
        })
    }

    /// O mesmo que [`Words::short`], sem dar um número a quem não tem; zero = a sala não o conhece.
    pub fn known(&self, id: u64) -> u32 {
        self.short.get(&id).copied().unwrap_or(0)
    }

    /// Zero = a sala não o conhece.
    pub fn long(&self, id: u32) -> u64 {
        let at = (id as usize).checked_sub(1);
        at.and_then(|at| self.long.get(at)).copied().unwrap_or(0)
    }

    /// Um texto que não é um número vira um que ninguém tem: vazio seria a própria pessoa.
    fn inward(&mut self, id: &mut String) {
        if !id.is_empty() {
            let known = parse(id).filter(|id| *id != 0);
            *id = crate::entity_id(known.map_or(0, |id| self.short(id)));
        }
    }

    fn outward(&self, id: &mut String) {
        if let Some(long) = parse(id).and_then(|id| u32::try_from(id).ok()) {
            *id = text(self.long(long));
        }
    }

    /// Um pedido da sala, com os números dela no lugar dos do jogo.
    pub fn request(&mut self, request: &mut CoopRequest) {
        let Some(action) = &mut request.action else {
            return;
        };
        let id = match action {
            Action::Share(a) => &mut a.entity_id,
            Action::PuppetBind(a) => &mut a.entity_id,
            Action::Life(a) => &mut a.entity_id,
            Action::Guard(a) => &mut a.entity_id,
            Action::LootRead(a) => &mut a.entity_id,
            Action::LootTake(a) => &mut a.entity_id,
            Action::LootRemove(a) => &mut a.entity_id,
            Action::LootLock(a) => &mut a.entity_id,
            Action::Experience(a) => &mut a.entity_id,
            Action::Door(a) => &mut a.entity_id,
            Action::Summon(a) => &mut a.entity_id,
            _ => return,
        };
        self.inward(id);
    }

    pub fn event(&self, event: &mut Event) {
        for who in [&mut event.source, &mut event.target].into_iter().flatten() {
            self.outward(&mut who.id);
        }
    }

    pub fn result(&self, result: &mut CommandResult) {
        if let Some(Payload::Reply(reply)) = &mut result.payload
            && let Some(value) = reply.data.get_mut("entity_id")
            && let Some(Kind::StringValue(id)) = &value.kind
        {
            let mut id = id.clone();
            self.outward(&mut id);
            *value = string_value(&id);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_shim::v1::{CoopLife, EntityRef};

    #[test]
    fn the_height_changes_place_and_comes_back() {
        assert_eq!(swap([1.0, 2.0, 3.0]), [-1.0, 3.0, 2.0]);
        assert_eq!(swap(swap([1.0, 2.0, 3.0])), [1.0, 2.0, 3.0]);
        // A frente de quem está virado para 0 e para 90 graus é a mesma nos dois modos de contar.
        let ahead = |yaw: f32| [-yaw.to_radians().sin(), 0.0, yaw.to_radians().cos()];
        for (yaw, here) in [(0.0, [0.0, 1.0, 0.0]), (90.0, [1.0, 0.0, 0.0])] {
            let (a, b) = (swap(here), ahead(yaw));
            assert!((0..3).all(|i| (a[i] - b[i]).abs() < 1e-6), "{yaw}");
        }
    }

    #[test]
    fn a_long_number_crosses_the_room() {
        let mut words = Words::default();
        let long = 0xdead_beef_0000_0001;
        let mut life = CoopRequest {
            action: Some(Action::Life(CoopLife {
                entity_id: text(long),
                ..CoopLife::default()
            })),
            ..CoopRequest::default()
        };
        words.request(&mut life);
        let Some(Action::Life(l)) = &life.action else {
            panic!()
        };
        assert_eq!(l.entity_id, crate::entity_id(words.short(long)));
        let mut event = Event {
            source: Some(EntityRef {
                id: l.entity_id.clone(),
                ..EntityRef::default()
            }),
            ..Event::default()
        };
        words.event(&mut event);
        assert_eq!(event.source.unwrap().id, text(long));
        assert_eq!((words.long(0), words.long(99)), (0, 0));
        let mut bad = "Skyrim.esm|0x0F".to_string();
        words.inward(&mut bad);
        assert_eq!(bad, crate::entity_id(0), "e não vazio, que seria a pessoa");
    }
}
