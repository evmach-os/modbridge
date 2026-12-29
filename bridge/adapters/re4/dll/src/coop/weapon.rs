//! A arma na mão do amigo: só a aparência dela, um objeto nosso com o modelo do jogo, preso na mão como a de quem joga.

use mb_loader::memory::{Memory, ProcessMemory};
use mb_re_types::db::Db;
use mb_re_types::engine::Object;
use mb_re_types::object::{Family, Four, Slot, function, some, text};
use mb_re_types::words::Words;

type GetStatic = extern "system-unwind" fn(Object) -> Object;
type Get = extern "system-unwind" fn(Object, Object) -> Object;
type By = extern "system-unwind" fn(Object, Object, i32) -> Object;
type ByTwo = extern "system-unwind" fn(Object, Object, i32, i32) -> Object;
type Create = extern "system-unwind" fn(Object, Object, Object) -> Object;
type Hand = extern "system-unwind" fn(Object, Object, Object);
type End = extern "system-unwind" fn(Object, Object);
type Place = extern "system-unwind" fn(Object, Object, *const Four);
type Where = extern "system-unwind" fn(*mut Four, Object, Object) -> *mut Four;
type Do = extern "system-unwind" fn(Object, Object);
/// O som, o lugar, de quem é, e o que não usamos: a espera, o tipo de aviso e os quatro avisos.
type Sound = extern "system-unwind" fn(
    Object,
    Object,
    u32,
    *const Four,
    Object,
    u32,
    i32,
    Object,
    Object,
    Object,
    Object,
);

const NAME: &str = "ModBridgeArma";
/// O clarão de uma arma, e o som dela.
const FLASH: &str = "chainsaw.EPVExpertMuzzleFlashCustom";
const GUN_SOUND: &str = "chainsaw.SoundGunContainer";
/// O personagem de quem se copia o lugar da arma na mão: Leon (`ch0_a0z0`).
const HERO: &str = "ch0_a0z0";
/// Quando quem joga aqui não tem a mesma: a pistola e a faca com que todos começam.
const PISTOL: i32 = 4000;
const KNIFE: i32 = 5000;
/// Filhos de um corpo que se olham.
const CHILDREN: usize = 64;

/// `wp4000` → 4000. Vazio ou outra coisa = de mãos vazias.
pub fn number(hand: &str) -> Option<i32> {
    let n: i32 = hand.strip_prefix("wp")?.parse().ok()?;
    (1000..10_000).contains(&n).then_some(n)
}

/// As que servem no lugar desta, da melhor para a pior.
fn instead(id: i32) -> [i32; 2] {
    // As de cinco mil são as de corte e de arremesso.
    [id, if id >= KNIFE { KNIFE } else { PISTOL }]
}

pub struct Calls {
    head: Get,
    equipment: Get,
    arms: By,
    mesh_of: Get,
    mesh: Get,
    set_mesh: Hand,
    material: Get,
    set_material: Hand,
    manager: GetStatic,
    held: ByTwo,
    joint: Slot,
    spot: [Slot; 2],
    hero: i32,
    create: Create,
    add: Create,
    end: End,
    folder: Get,
    name: Get,
    owner: Get,
    transform: Get,
    child: Get,
    next: Get,
    parent: Hand,
    parent_joint: Hand,
    place: Place,
    turn: Place,
    at: Where,
    words: Words,
    shot: Shot,
}

/// O tiro, visto e ouvido.
struct Shot {
    guns: Family,
    sound: Get,
    sounds: Family,
    /// O número do som do tiro desta arma.
    which: Slot,
    trigger: Sound,
    part: Create,
    ready: Slot,
    setup: Do,
    /// De quem é o clarão: é na arma dele que ele sai.
    owner: Slot,
    play: Do,
}

impl Shot {
    fn find(types: &Db) -> Result<Self, String> {
        const SOUND: [&str; 9] = [
            "System.UInt32",
            "via.vec3",
            "via.GameObject",
            "System.UInt32",
            "via.simplewwise.CallbackType",
            "System.Action`1",
            "System.Action`1",
            "System.Action`1",
            "System.Action`1",
        ];
        // SAFETY: as assinaturas são as que o banco diz, no formato do motor.
        unsafe {
            Ok(Self {
                guns: Family::of(types, "chainsaw.Gun")?,
                sound: function(types, "chainsaw.Gun", "get_WwiseContainer", &[])?,
                sounds: Family::of(types, GUN_SOUND)?,
                which: Slot::of(types, GUN_SOUND, "_TriggerShot")?,
                trigger: function(types, "soundlib.SoundContainer", "trigger", &SOUND)?,
                part: function(types, "via.GameObject", "getComponent", &["System.Type"])?,
                ready: Slot::of(types, FLASH, "_Setuped")?,
                setup: function(types, FLASH, "setup", &[])?,
                owner: Slot::of(types, FLASH, "Owner")?,
                play: function(types, FLASH, "play", &[])?,
            })
        }
    }
}

impl Calls {
    pub fn find(types: &Db) -> Result<Self, String> {
        const OBJECT: &str = "via.GameObject";
        const SPOT: &str = "via.Transform";
        const MESH: &str = "via.render.Mesh";
        const GUNS: &str = "chainsaw.EquipmentManager";
        const PARAM: &str = "chainsaw.WeaponEquipParam";
        let kinds = types.constants("chainsaw.CharacterKindID").into_iter();
        let hero = kinds.into_iter().find(|(name, _)| name == HERO);
        // SAFETY: as assinaturas são as que o banco diz, no formato do motor.
        unsafe {
            Ok(Self {
                head: function(types, "chainsaw.CharacterContext", "get_HeadUpdater", &[])?,
                equipment: function(types, "chainsaw.PlayerHeadUpdater", "get_Equipment", &[])?,
                arms: function(types, "chainsaw.Equipment", "getWeapon", &[])?,
                mesh_of: function(types, "chainsaw.Arms", "get_Mesh", &[])?,
                mesh: function(types, MESH, "getMesh", &[])?,
                set_mesh: function(types, MESH, "setMesh", &[])?,
                material: function(types, MESH, "get_Material", &[])?,
                set_material: function(types, MESH, "set_Material", &[])?,
                manager: function(types, GUNS, "get_Instance", &[])?,
                held: function(types, GUNS, "getWeaponEquipParam", &[])?,
                joint: Slot::of(types, PARAM, "ParentJointName")?,
                spot: [
                    Slot::of(types, PARAM, "LocalPosition")?,
                    Slot::of(types, PARAM, "LocalRotation")?,
                ],
                hero: hero.ok_or("sem o tipo do Leon")?.1 as i32,
                create: function(types, OBJECT, "create", &["System.String", "via.Folder"])?,
                add: function(types, OBJECT, "createComponent", &["System.Type"])?,
                end: function(types, OBJECT, "destroy", &[])?,
                folder: function(types, OBJECT, "get_Folder", &[])?,
                name: function(types, OBJECT, "get_Name", &[])?,
                owner: function(types, "via.Component", "get_GameObject", &[])?,
                transform: function(types, OBJECT, "get_Transform", &[])?,
                child: function(types, SPOT, "get_Child", &[])?,
                next: function(types, SPOT, "get_Next", &[])?,
                parent: function(types, SPOT, "set_Parent", &[])?,
                parent_joint: function(types, SPOT, "set_ParentJoint", &[])?,
                place: function(types, SPOT, "set_LocalPosition", &[])?,
                turn: function(types, SPOT, "set_LocalRotation", &[])?,
                at: function(types, SPOT, "get_Position", &[])?,
                shot: Shot::find(types)?,
                words: Words::find(types)?,
            })
        }
    }

    /// O nosso objeto, achado de novo a cada vez: o jogo pode tê-lo levado embora com o corpo.
    fn ours(&self, c: Object, body: Object) -> Option<Object> {
        let spot = some((self.transform)(c, body))?;
        let first = some((self.child)(c, spot));
        let mut all = std::iter::successors(first, |s| some((self.next)(c, *s))).take(CHILDREN);
        all.find_map(|s| {
            let object = some((self.owner)(c, s))?;
            let name = text((self.name)(c, object))?;
            (name == NAME).then_some(object)
        })
    }

    pub fn drop(&self, c: Object, body: Object) {
        if let Some(old) = self.ours(c, body) {
            (self.end)(c, old);
        }
    }

    /// A arma que empresta a aparência da `id`, entre as de quem joga aqui.
    fn lent(&self, c: Object, me: Object, id: i32) -> Option<(i32, Object)> {
        let mine = some((self.equipment)(c, some((self.head)(c, me))?))?;
        let mut all = instead(id).into_iter();
        all.find_map(|id| Some((id, some((self.arms)(c, mine, id))?)))
    }

    /// A arma na mão de `body` dispara: o som e o clarão, sem bala. Diz qual dos dois saiu.
    pub fn fire(&self, c: Object, me: Object, body: Object, id: i32) -> Option<[bool; 2]> {
        let ours = self.ours(c, body)?;
        let (_, arms) = self.lent(c, me, id)?;
        let arms = Some(arms).filter(|a| self.shot.guns.has(*a))?;
        Some([
            self.sound(c, arms, ours).is_some(),
            self.flash(c, arms, ours).is_some(),
        ])
    }

    fn sound(&self, c: Object, arms: Object, ours: Object) -> Option<()> {
        let shot = &self.shot;
        let from = some((shot.sound)(c, arms)).filter(|s| shot.sounds.has(*s))?;
        let which = ProcessMemory
            .u32(shot.which.at(from)?)
            .filter(|n| *n != 0)?;
        let mut at = Four([0.0; 4]);
        (self.at)(&mut at, c, some((self.transform)(c, ours))?);
        let none = std::ptr::null_mut();
        (shot.trigger)(c, from, which, &at, ours, 0, 0, none, none, none, none);
        Some(())
    }

    /// O clarão é da arma de quem joga aqui: por um instante, o dono dela é a do amigo.
    fn flash(&self, c: Object, arms: Object, ours: Object) -> Option<()> {
        let shot = &self.shot;
        let class = self.words.class(c, FLASH)?;
        let flash = some((shot.part)(c, some((self.owner)(c, arms))?, class))?;
        if ProcessMemory.u8(shot.ready.at(flash)?)? == 0 {
            (shot.setup)(c, flash);
        }
        let at = shot.owner.at(flash).filter(|at| at.is_multiple_of(8))?;
        let mine = ProcessMemory.ptr(at)?;
        let owner: *mut u64 = std::ptr::with_exposed_provenance_mut(at as usize);
        // SAFETY: é o campo do dono, que acabou de ser lido. Ele volta ao que era antes de o jogo seguir, e assim ninguém ganha nem perde
        // um dono.
        unsafe { owner.write(ours.expose_provenance() as u64) };
        (shot.play)(c, flash);
        // SAFETY: o mesmo campo, com o que estava nele.
        unsafe { owner.write(mine) };
        Some(())
    }

    /// Põe na mão de `body` a arma `id`, com o modelo da de quem joga aqui (`me`). `None` = o jogo ainda não a tem carregada.
    pub fn give(&self, c: Object, me: Object, body: Object, id: i32) -> Option<()> {
        self.drop(c, body);
        let (id, arms) = self.lent(c, me, id)?;
        let from = some((self.mesh_of)(c, arms))?;
        let (mesh, material) = (some((self.mesh)(c, from))?, some((self.material)(c, from))?);
        let param = some((self.held)(c, some((self.manager)(c))?, id, self.hero))?;
        let joint = self.joint.get(param)?;
        let four = |slot: &Slot| {
            let bytes = ProcessMemory.array::<16>(slot.at(param)?)?;
            let part = |i: usize| f32::from_le_bytes([0, 1, 2, 3].map(|n| bytes[i * 4 + n]));
            Some(Four([0, 1, 2, 3].map(part)))
        };
        let [at, turn] = [four(&self.spot[0])?, four(&self.spot[1])?];

        let name = self.words.text(c, NAME)?;
        let class = self.words.class(c, "via.render.Mesh")?;
        let made = some((self.create)(c, name, (self.folder)(c, body)))?;
        let look = some((self.add)(c, made, class))?;
        (self.set_mesh)(c, look, mesh);
        (self.set_material)(c, look, material);
        let spot = some((self.transform)(c, made))?;
        (self.parent)(c, spot, some((self.transform)(c, body))?);
        (self.parent_joint)(c, spot, joint);
        (self.place)(c, spot, &at);
        (self.turn)(c, spot, &turn);
        Some(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_hand_names_its_weapon() {
        assert_eq!(number("wp4000"), Some(4000));
        for empty in ["", "wp-1", "wp", "sm1_100", "wp99999"] {
            assert_eq!(number(empty), None, "{empty}");
        }
    }

    #[test]
    fn a_weapon_i_do_not_have_becomes_the_common_one() {
        assert_eq!(instead(4400), [4400, PISTOL]);
        assert_eq!(instead(5001), [5001, KNIFE]);
    }
}
