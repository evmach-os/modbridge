//! A câmera que o jogo está mostrando: onde está, para onde aponta e com que lente. São funções do motor (`via.*`), iguais em
//! todos os jogos dele.
//!
//! Eixos: +X direita, +Y cima, −Z frente, em metros: os mesmos do OpenXR.

use mb_loader::memory::{Memory, ProcessMemory};

use crate::db::Db;
use crate::engine::{Engine, Object};

/// Os vetores do motor ocupam 16 bytes, com um número de sobra.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
#[repr(C, align(16))]
struct Four([f32; 4]);

type Get = extern "system-unwind" fn(Object, Object) -> Object;
type GetStatic = extern "system-unwind" fn(Object) -> Object;
type GetFour = extern "system-unwind" fn(*mut Four, Object, Object) -> *mut Four;
type SetFour = extern "system-unwind" fn(Object, Object, *const Four);
type GetNumber = extern "system-unwind" fn(Object, Object) -> f32;
type SetNumber = extern "system-unwind" fn(Object, Object, f32);
type Is = extern "system-unwind" fn(Object, Object) -> bool;
type SetIs = extern "system-unwind" fn(Object, Object, bool);

/// Uma câmera num instante. O lugar é o que o motor usa para desenhar.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Shot {
    pub position: [f32; 3],
    /// x, y, z, w.
    pub rotation: [f32; 4],
    pub lens: Lens,
}

/// A lente, como o motor a guarda.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Lens {
    /// Em graus, na vertical ou na horizontal.
    pub fov: f32,
    pub vertical: bool,
    /// Largura sobre altura.
    pub aspect: f32,
}

impl Lens {
    /// Metade da abertura para o lado e para cima, em radianos.
    pub fn half(&self) -> [f32; 2] {
        let tan = (self.fov.to_radians() / 2.0).tan();
        let [side, up] = if self.vertical {
            [tan * self.aspect, tan]
        } else {
            [tan, tan / self.aspect]
        };
        [side.atan(), up.atan()]
    }

    /// A lente com essas metades.
    pub fn from_half([side, up]: [f32; 2]) -> Self {
        Self {
            fov: (up * 2.0).to_degrees(),
            vertical: true,
            aspect: side.tan() / up.tan(),
        }
    }
}

/// A câmera de agora. Só vale dentro da mesma etapa do quadro.
#[derive(Debug, Clone, Copy)]
pub struct Camera {
    /// O ambiente da thread, para chamar outras funções do jogo na mesma etapa.
    pub context: Object,
    /// O objeto da câmera: muda quando o jogo troca de câmera.
    pub camera: Object,
    joint: Object,
}

/// As funções do motor, já achadas.
pub struct Cameras {
    engine: Engine,
    view: GetStatic,
    camera: Get,
    owner: Get,
    transform: Get,
    joints: Get,
    position: GetFour,
    rotation: GetFour,
    set_position: SetFour,
    set_rotation: SetFour,
    fov: GetNumber,
    set_fov: SetNumber,
    vertical: Is,
    set_vertical: SetIs,
    aspect: GetNumber,
    set_aspect: SetNumber,
}

impl Cameras {
    pub fn find(engine: Engine, types: &Db) -> Result<Self, String> {
        macro_rules! function {
            ($of:literal, $name:literal, $kind:ty) => {{
                let at = types.address($of, $name, &[])? as usize;
                // SAFETY: o banco diz que ali está esta função; a assinatura é a do motor para ela.
                unsafe { std::mem::transmute::<usize, $kind>(at) }
            }};
        }
        Ok(Self {
            engine,
            view: function!("via.SceneManager", "get_MainView", GetStatic),
            camera: function!("via.SceneView", "get_PrimaryCamera", Get),
            owner: function!("via.Component", "get_GameObject", Get),
            transform: function!("via.GameObject", "get_Transform", Get),
            joints: function!("via.Transform", "get_Joints", Get),
            position: function!("via.Joint", "get_Position", GetFour),
            rotation: function!("via.Joint", "get_Rotation", GetFour),
            set_position: function!("via.Joint", "set_Position", SetFour),
            set_rotation: function!("via.Joint", "set_Rotation", SetFour),
            fov: function!("via.Camera", "get_FOV", GetNumber),
            set_fov: function!("via.Camera", "set_FOV", SetNumber),
            vertical: function!("via.Camera", "get_VerticalEnable", Is),
            set_vertical: function!("via.Camera", "set_VerticalEnable", SetIs),
            aspect: function!("via.Camera", "get_AspectRatio", GetNumber),
            set_aspect: function!("via.Camera", "set_AspectRatio", SetNumber),
        })
    }

    /// A câmera na tela. `None` = nenhuma, como durante um carregamento.
    ///
    /// # Safety
    /// Só dentro de uma etapa do motor ([`crate::stages`]).
    pub unsafe fn now(&self) -> Option<Camera> {
        let some = |o: Object| (!o.is_null()).then_some(o);
        // SAFETY: contrato desta função.
        let context = unsafe { self.engine.context() }?;
        let view = some((self.view)(context))?;
        let camera = some((self.camera)(context, view))?;
        let owner = some((self.owner)(context, camera))?;
        let transform = some((self.transform)(context, owner))?;
        let joints = some((self.joints)(context, transform))?;
        let joint = some(first(joints)?)?;
        Some(Camera {
            context,
            camera,
            joint,
        })
    }

    /// Onde está uma junta (`via.Joint`) de qualquer objeto do jogo.
    pub fn place_of(&self, at: &Camera, joint: Object) -> [f32; 3] {
        let mut four = Four::default();
        (self.position)(&mut four, at.context, joint);
        [four.0[0], four.0[1], four.0[2]]
    }

    pub fn read(&self, at: &Camera) -> Shot {
        let mut four = [Four::default(); 2];
        (self.position)(&mut four[0], at.context, at.joint);
        (self.rotation)(&mut four[1], at.context, at.joint);
        let [x, y, z, _] = four[0].0;
        Shot {
            position: [x, y, z],
            rotation: four[1].0,
            lens: Lens {
                fov: (self.fov)(at.context, at.camera),
                vertical: (self.vertical)(at.context, at.camera),
                aspect: (self.aspect)(at.context, at.camera),
            },
        }
    }

    /// Move a câmera. Quem chama a devolve depois do desenho: o jogo faz contas com ela.
    pub fn place(&self, at: &Camera, shot: &Shot) {
        let [x, y, z] = shot.position;
        (self.set_position)(at.context, at.joint, &Four([x, y, z, 1.0]));
        (self.set_rotation)(at.context, at.joint, &Four(shot.rotation));
        (self.set_vertical)(at.context, at.camera, shot.lens.vertical);
        (self.set_aspect)(at.context, at.camera, shot.lens.aspect);
        (self.set_fov)(at.context, at.camera, shot.lens.fov);
    }
}

/// O primeiro de uma lista do jogo.
fn first(list: Object) -> Option<Object> {
    let list = list.addr() as u64;
    let count = ProcessMemory.u32(list + 0x1C).filter(|n| *n > 0)?;
    let first = ProcessMemory.ptr(list + 0x20)?;
    (count < 4096).then(|| std::ptr::with_exposed_provenance_mut(first as usize))
}
