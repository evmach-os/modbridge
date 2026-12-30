//! As juntas de um corpo: ler a pose que a animação deixou, a pose de repouso, e mudar o que for preciso antes do desenho. São
//! funções do motor (`via.Transform`, `via.Joint`), iguais em todos os jogos dele.

use mb_loader::memory::is_user_address;

use crate::db::Db;
use crate::engine::Object;
use crate::name::number;

/// Os vetores do motor ocupam 16 bytes, com um número de sobra.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
#[repr(C, align(16))]
pub struct Four(pub [f32; 4]);

type ByName = extern "system-unwind" fn(Object, Object, u32) -> Object;
type Get = extern "system-unwind" fn(Object, Object) -> Object;
type GetFour = extern "system-unwind" fn(*mut Four, Object, Object) -> *mut Four;
type SetFour = extern "system-unwind" fn(Object, Object, *const Four);

/// Um lugar e um giro (x, y, z, w).
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Place {
    pub position: [f32; 3],
    pub rotation: [f32; 4],
}

/// As funções do motor, já achadas.
pub struct Joints {
    by_name: ByName,
    parent: Get,
    /// No mundo, a partir da junta de cima, e a partir dela no repouso: lugar e giro.
    world: [GetFour; 2],
    local: [GetFour; 2],
    rest: [GetFour; 2],
    set_local: [SetFour; 2],
    /// Um objeto inteiro no mundo.
    whole: [GetFour; 2],
    set_whole: [SetFour; 2],
    /// Ele a partir de onde está preso.
    within: [GetFour; 2],
    set_within: [SetFour; 2],
}

impl Joints {
    pub fn find(types: &Db) -> Result<Self, String> {
        let at = |of, name| types.address(of, name, &[]).map(|a| a as usize);
        // SAFETY: o banco diz que ali estão estas funções; as assinaturas são as do motor para elas.
        let get = |of, a, b| unsafe {
            Ok::<_, String>([
                std::mem::transmute::<usize, GetFour>(at(of, a)?),
                std::mem::transmute::<usize, GetFour>(at(of, b)?),
            ])
        };
        const JOINT: &str = "via.Joint";
        Ok(Self {
            // SAFETY: idem.
            by_name: unsafe {
                std::mem::transmute::<usize, ByName>(at("via.Transform", "getJointByHash")?)
            },
            // SAFETY: idem.
            parent: unsafe { std::mem::transmute::<usize, Get>(at(JOINT, "get_Parent")?) },
            world: get(JOINT, "get_Position", "get_Rotation")?,
            local: get(JOINT, "get_LocalPosition", "get_LocalRotation")?,
            rest: get(JOINT, "get_BaseLocalPosition", "get_BaseLocalRotation")?,
            // SAFETY: idem.
            set_local: unsafe {
                [
                    std::mem::transmute::<usize, SetFour>(at(JOINT, "set_LocalPosition")?),
                    std::mem::transmute::<usize, SetFour>(at(JOINT, "set_LocalRotation")?),
                ]
            },
            within: get("via.Transform", "get_LocalPosition", "get_LocalRotation")?,
            // SAFETY: idem.
            set_within: unsafe {
                let place = at("via.Transform", "set_LocalPosition")?;
                let turn = at("via.Transform", "set_LocalRotation")?;
                [place, turn].map(|f| std::mem::transmute::<usize, SetFour>(f))
            },
            whole: get("via.Transform", "get_Position", "get_Rotation")?,
            // SAFETY: idem.
            set_whole: unsafe {
                [
                    std::mem::transmute::<usize, SetFour>(at("via.Transform", "set_Position")?),
                    std::mem::transmute::<usize, SetFour>(at("via.Transform", "set_Rotation")?),
                ]
            },
        })
    }

    /// As juntas de um corpo (`via.Transform`) com estes nomes, na ordem. `None` = falta alguma.
    ///
    /// Como tudo aqui: `context` é o da thread, só dentro de uma etapa do motor, e o que volta só vale nela.
    pub fn of(&self, context: Object, body: Object, names: &[u32]) -> Option<Vec<Object>> {
        let all = names.iter().map(|n| (self.by_name)(context, body, *n));
        all.map(|j| is_user_address(j.addr() as u64).then_some(j))
            .collect()
    }

    /// A junta de cima. `None` = esta é a primeira.
    pub fn parent(&self, context: Object, joint: Object) -> Option<Object> {
        let up = (self.parent)(context, joint);
        is_user_address(up.addr() as u64).then_some(up)
    }

    pub fn world(&self, context: Object, joint: Object) -> Place {
        read(&self.world, context, joint)
    }

    /// A partir da junta de cima.
    pub fn local(&self, context: Object, joint: Object) -> Place {
        read(&self.local, context, joint)
    }

    /// A partir da junta de cima, no repouso: braços abertos, dedos esticados.
    pub fn rest(&self, context: Object, joint: Object) -> Place {
        read(&self.rest, context, joint)
    }

    /// Um objeto (`via.Transform`) no mundo.
    pub fn whole(&self, context: Object, transform: Object) -> Place {
        read(&self.whole, context, transform)
    }

    pub fn set_whole(&self, context: Object, transform: Object, to: &Place) {
        write(&self.set_whole, context, transform, to);
    }

    /// Um objeto (`via.Transform`) a partir de onde está preso.
    pub fn within(&self, context: Object, transform: Object) -> Place {
        read(&self.within, context, transform)
    }

    pub fn set_within(&self, context: Object, transform: Object, to: &Place) {
        write(&self.set_within, context, transform, to);
    }

    /// Vale até a animação do próximo quadro.
    pub fn set_local(&self, context: Object, joint: Object, to: &Place) {
        write(&self.set_local, context, joint, to);
    }
}

fn write([position, rotation]: &[SetFour; 2], context: Object, of: Object, to: &Place) {
    let [x, y, z] = to.position;
    position(context, of, &Four([x, y, z, 0.0]));
    rotation(context, of, &Four(to.rotation));
}

fn read([position, rotation]: &[GetFour; 2], context: Object, of: Object) -> Place {
    let get = |f: &GetFour| {
        let mut out = Four::default();
        f(&mut out, context, of);
        out.0
    };
    let [x, y, z, _] = get(position);
    Place {
        position: [x, y, z],
        rotation: get(rotation),
    }
}

/// Os números dos nomes, para [`Joints::of`].
pub fn numbers(names: &[&str]) -> Vec<u32> {
    names.iter().map(|n| number(n)).collect()
}
