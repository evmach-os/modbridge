//! Quem joga: se a câmera é a dele, onde está a cabeça e quanta vida tem.

use mb_loader::memory::{Memory, ProcessMemory};
use mb_re_types::db::Db;
use mb_re_types::engine::Object;
use mb_re_types::name::number;

type Get = extern "system-unwind" fn(Object, Object) -> Object;
type GetStatic = extern "system-unwind" fn(Object) -> Object;
type Is = extern "system-unwind" fn(Object, Object) -> bool;
type GetJoint = extern "system-unwind" fn(Object, Object, u32) -> Object;
type SetIs = extern "system-unwind" fn(Object, Object, bool);
type Number = extern "system-unwind" fn(Object, Object) -> i32;

pub struct Players {
    manager: GetStatic,
    player: Get,
    chooser: Get,
    is_player: Is,
    /// O número do tipo de câmera no comando (`chainsaw.CameraDefine.CameraControlType`).
    kind: Number,
    head_joint: Get,
    holding: Is,
    shoots: Vec<(&'static str, Is)>,
    /// O jogo move o corpo inteiro: um golpe, uma escada, uma porta.
    acting: Vec<Is>,
    body: Get,
    drawn: Is,
    set_drawn: SetIs,
    transform: Get,
    child: Get,
    next: Get,
    joint: GetJoint,
    mesh: u64,
    #[cfg_attr(
        not(debug_assertions),
        expect(dead_code, reason = "só o log de testes lê")
    )]
    health: Get,
    #[cfg_attr(
        not(debug_assertions),
        expect(dead_code, reason = "só o log de testes lê")
    )]
    health_now: Number,
}

/// Quem joga, neste quadro.
#[derive(Debug, Clone, Copy)]
pub struct Player {
    pub context: Object,
    /// `chainsaw.CharacterContext`.
    pub who: Object,
    /// `chainsaw.MainCameraController`: escolhe a câmera.
    pub chooser: Object,
}

#[cfg(debug_assertions)]
impl Player {
    /// Só para os testes: os objetos que uma pergunta pode citar.
    pub fn objects(&self) -> [(String, Object); 2] {
        [("jogador".into(), self.who), ("quem".into(), self.chooser)]
    }
}

fn some(object: Object) -> Option<Object> {
    (!object.is_null()).then_some(object)
}

impl Players {
    pub fn find(types: &Db) -> Result<Self, String> {
        macro_rules! function {
            ($of:literal, $name:literal, $kind:ty) => {{
                let at = types.address($of, $name, &[])? as usize;
                // SAFETY: o banco diz que ali está esta função; a assinatura é a do motor para ela.
                unsafe { std::mem::transmute::<usize, $kind>(at) }
            }};
        }
        Ok(Self {
            manager: function!("chainsaw.CharacterManager", "get_Instance", GetStatic),
            player: function!("chainsaw.CharacterManager", "getPlayerContextRef", Get),
            chooser: function!("chainsaw.CharacterContext", "get_CameraController", Get),
            is_player: function!("chainsaw.MainCameraController", "get_IsPlayerCamera", Is),
            kind: function!(
                "chainsaw.MainCameraController",
                "get_BusyCameraType",
                Number
            ),
            head_joint: function!("chainsaw.MainCameraController", "get_TargetHeadJoint", Get),
            holding: function!("chainsaw.PlayerBaseContext", "get_IsHolding", Is),
            shoots: (SHOOTS.iter())
                .map(|name| {
                    let at = types.address("chainsaw.PlayerBaseContext", name, &[])? as usize;
                    // SAFETY: o banco diz que ali está esta função; a assinatura é a do motor para ela.
                    Ok((&name[6..], unsafe { std::mem::transmute::<usize, Is>(at) }))
                })
                .collect::<Result<_, String>>()?,
            acting: (ACTING.iter())
                .map(|name| {
                    let at = types.address("chainsaw.PlayerBaseContext", name, &[])? as usize;
                    // SAFETY: o banco diz que ali está esta função; todas têm a mesma assinatura.
                    Ok(unsafe { std::mem::transmute::<usize, Is>(at) })
                })
                .collect::<Result<_, String>>()?,
            body: function!("chainsaw.CharacterContext", "get_BodyGameObject", Get),
            drawn: function!("via.render.Mesh", "get_DrawDefault", Is),
            set_drawn: function!("via.render.Mesh", "set_DrawDefault", SetIs),
            transform: function!("via.GameObject", "get_Transform", Get),
            child: function!("via.Transform", "get_Child", Get),
            next: function!("via.Transform", "get_Next", Get),
            joint: function!("via.Transform", "getJointByHash", GetJoint),
            mesh: types.record(
                types
                    .find("via.render.Mesh")
                    .ok_or("sem o tipo das malhas")?,
            ),
            health: function!("chainsaw.CharacterContext", "get_HitPoint", Get),
            health_now: function!("chainsaw.HitPoint", "get_CurrentHitPoint", Number),
        })
    }

    /// `None` = ninguém em jogo: menu, carregamento.
    ///
    /// `context` é o da thread ([`mb_re_types::camera::Camera::context`]): só dentro de uma etapa do motor.
    pub fn now(&self, context: Object) -> Option<Player> {
        let manager = some((self.manager)(context))?;
        let who = some((self.player)(context, manager))?;
        let chooser = some((self.chooser)(context, who))?;
        Some(Player {
            context,
            who,
            chooser,
        })
    }

    /// A câmera na tela é a que fica atrás dele?
    pub fn has_camera(&self, player: &Player) -> bool {
        (self.is_player)(player.context, player.chooser)
    }

    #[cfg_attr(
        not(debug_assertions),
        expect(dead_code, reason = "só o log de testes lê")
    )]
    pub fn camera_kind(&self, player: &Player) -> i32 {
        (self.kind)(player.context, player.chooser)
    }

    /// Uma cena, ou um golpe visto por outra câmera: o mundo continua em volta, a partir dela. As outras são telas (maleta, foto,
    /// fim de jogo).
    pub fn in_scene(&self, player: &Player) -> bool {
        SCENES.contains(&(self.kind)(player.context, player.chooser))
    }

    /// A câmera de um golpe: agarrão, chute, golpe final. As das cenas da história são outras.
    pub fn in_blow(&self, player: &Player) -> bool {
        (self.kind)(player.context, player.chooser) == SCENES[0]
    }

    /// Está com a arma erguida?
    pub fn holding(&self, player: &Player) -> bool {
        (self.holding)(player.context, player.who)
    }

    /// O que o jogo exige para atirar, e o que ele diz agora.
    pub fn shoots(&self, player: &Player) -> String {
        let say = |(name, is): &(&str, Is)| {
            let on = is(player.context, player.who);
            format!("{name} {}", if on { "sim" } else { "não" })
        };
        self.shoots.iter().map(say).collect::<Vec<_>>().join(", ")
    }

    /// O jogo move o corpo inteiro agora? Os braços são da animação, para o golpe, a escada e a porta se verem inteiros.
    pub fn acting(&self, player: &Player) -> bool {
        let which = (self.acting.iter()).position(|is| is(player.context, player.who));
        #[cfg(debug_assertions)]
        {
            use std::sync::atomic::{AtomicUsize, Ordering::Relaxed};
            static LAST: AtomicUsize = AtomicUsize::new(usize::MAX);
            let now = which.unwrap_or(usize::MAX);
            if LAST.swap(now, Relaxed) != now {
                crate::carry::note(format!(
                    "o jogo move o corpo: {:?}",
                    which.map(|i| ACTING[i])
                ));
            }
        }
        which.is_some()
    }

    /// Alguém o agarrou?
    pub fn gripped(&self, player: &Player) -> bool {
        let is = ACTING.iter().position(|name| *name == GRIPPED);
        is.is_some_and(|i| (self.acting[i])(player.context, player.who))
    }

    /// A junta da cabeça (`via.Joint`).
    pub fn head_joint(&self, player: &Player) -> Option<Object> {
        some((self.head_joint)(player.context, player.chooser))
    }

    #[cfg_attr(
        not(debug_assertions),
        expect(dead_code, reason = "só o log de testes lê")
    )]
    pub fn health(&self, player: &Player) -> Option<i32> {
        let health = some((self.health)(player.context, player.who))?;
        Some((self.health_now)(player.context, health))
    }

    /// A cabeça de quem joga. `None` = o corpo ainda não foi montado.
    ///
    /// Rosto, cabelo, chapéu e óculos são objetos presos no corpo que têm a junta da cabeça e não têm a do quadril.
    pub fn face(&self, player: &Player) -> Option<Face> {
        let context = player.context;
        let body = some((self.body)(context, player.who))?;
        let mut face = Face::default();
        let mut all = vec![(self.child)(
            context,
            some((self.transform)(context, body))?,
        )];
        // Um corpo tem umas 25 partes.
        for _ in 0..256 {
            let Some(at) = all.pop() else { break };
            let Some(at) = some(at) else { continue };
            all.push((self.next)(context, at));
            all.push((self.child)(context, at));
            let joint = |name| some((self.joint)(context, at, name));
            if joint(HEAD).is_none() || joint(HIP).is_some() {
                continue;
            }
            face.meshes.extend(part(at, self.mesh));
            if let (Some(left), Some(right)) = (joint(EYES[0]), joint(EYES[1])) {
                face.eyes = Some([left, right]);
            }
        }
        Some(face)
    }

    /// A parte desta classe num objeto do jogo.
    #[cfg(debug_assertions)]
    pub fn part_of(&self, types: &Db, context: Object, object: Object, of: &str) -> Option<Object> {
        let first = some((self.transform)(context, object))?;
        part(first, types.record(types.find(of)?))
    }

    /// Mostra a cabeça, ou a tira da frente da câmera.
    pub fn show(&self, player: &Player, face: &Face, on: bool) {
        for mesh in &face.meshes {
            if (self.drawn)(player.context, *mesh) != on {
                (self.set_drawn)(player.context, *mesh, on);
            }
        }
    }
}

/// De `chainsaw.CameraDefine.CameraControlType`: Action, Vehicle, GimmickFix, GimmickMotion, GimmickOperate, Event e ItemSearch.
const SCENES: [i32; 7] = [1, 2, 3, 4, 5, 10, 12];

const GRIPPED: &str = "get_IsInGrappleDamage";

/// O que pesa num tiro recusado.
const SHOOTS: [&str; 8] = [
    "get_IsHoldStart",
    "get_IsHolding",
    "get_IsShootEnable",
    "get_IsRestrictionHoldGun",
    "get_IsReloading",
    "get_IsPullTrigger",
    "get_IsShooting",
    "get_IsShootDryFire",
];

/// `get_IsWheel` não entra: é o giro no lugar, que acontece a cada vez que a arma se ergue.
const ACTING: [&str; 11] = [
    "get_IsTerrainAction",
    "get_IsFatalKick",
    "get_IsFatalRoundKick",
    "get_IsFatalKill",
    "get_IsDoorPass",
    "get_IsLadder",
    "get_IsHookShot",
    "get_IsBigParry",
    GRIPPED,
    "get_IsLiftActing",
    "get_IsHoldHanding",
];

const HEAD: u32 = number("Head");
const HIP: u32 = number("Hip");
const EYES: [u32; 2] = [number("L_Eye"), number("R_Eye")];

/// Só vale dentro da mesma etapa do quadro.
#[derive(Debug, Default)]
pub struct Face {
    meshes: Vec<Object>,
    /// As juntas (`via.Joint`) dos olhos.
    pub eyes: Option<[Object; 2]>,
}

/// Outra parte do mesmo objeto do jogo, pela linha do tipo dela ([`Db::record`]). As partes formam um círculo.
pub fn part(first: Object, record: u64) -> Option<Object> {
    let first = first.addr() as u64;
    let mut at = first;
    for _ in 0..64 {
        if ProcessMemory.ptr(ProcessMemory.ptr(at)?)? == record {
            return Some(std::ptr::with_exposed_provenance_mut(at as usize));
        }
        at = ProcessMemory.ptr(at + 0x18).filter(|next| *next != first)?;
    }
    None
}
