//! Da imagem limpa, da profundidade e da câmera do jogo: o movimento de cada ponto, a imagem pelo DLSS e o HUD à parte.

use std::path::PathBuf;

use mb_d3d9::link::{Bone, MOST_BONES, Scene};
use mb_dlss::crisp::Crisp11;
use mb_dlss::{Camera, D3d11, Frame, Mode, Noise, Runtime, Setup, Upscaler};
use mb_vr::View;
use mb_vr::math::{Fov, Pose, Quat, Vec3};
use mb_vr_d3d12::stereo::Shot;
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::core::{Interface, Result};

use crate::feed::made;

const SEEN: &[u8] = include_bytes!("../shaders/visto_cs.cso");
/// O mesmo que serve aos jogos em DirectX 11.
const LAYER: &[u8] = include_bytes!("../../mb-d3d11/shaders/camada_cs.cso");
const STRETCH: &[u8] = include_bytes!("../../mb-d3d11/shaders/estica_cs.cso");
/// A câmera que andou mais que isto num quadro (metros) mudou de lugar de uma vez.
const JUMP: f32 = 1.5;

/// Os corpos que cabem na conta.
const MOST_BODIES: usize = 32;

/// Uma imagem que um programa da placa escreve e outro lê.
pub struct Paper {
    pub texture: ID3D11Texture2D,
    pub read: ID3D11ShaderResourceView,
    pub write: ID3D11UnorderedAccessView,
}

impl Paper {
    pub fn new(device: &ID3D11Device, size: [u32; 2], format: DXGI_FORMAT) -> Result<Self> {
        let desc = D3D11_TEXTURE2D_DESC {
            Width: size[0],
            Height: size[1],
            MipLevels: 1,
            ArraySize: 1,
            Format: format,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            BindFlags: (D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_UNORDERED_ACCESS).0 as u32,
            ..Default::default()
        };
        let (mut texture, mut read, mut write) = (None, None, None);
        // SAFETY: device vivo; estrutura completa.
        unsafe {
            device.CreateTexture2D(&desc, None, Some(&mut texture))?;
            let texture: ID3D11Texture2D = made(texture)?;
            device.CreateShaderResourceView(&texture, None, Some(&mut read))?;
            device.CreateUnorderedAccessView(&texture, None, Some(&mut write))?;
            Ok(Self {
                texture,
                read: made(read)?,
                write: made(write)?,
            })
        }
    }
}

/// Uma imagem do jogo aberta à leitura.
pub struct Given {
    pub texture: ID3D11Texture2D,
    pub read: ID3D11ShaderResourceView,
}

/// A câmera de um quadro, no mundo do jogo, em metros.
pub fn pose(s: &Scene) -> Pose {
    let [right, up, back] = s.view.map(|r| Vec3::new(r[0], r[1], r[2]));
    let rotation = Quat::from_axes(right, up, back);
    let away = Vec3::new(s.view[0][3], s.view[1][3], s.view[2][3]);
    let at = rotation.rotate(away);
    Pose::new(Vec3::new(-at.x, -at.y, -at.z), rotation)
}

pub fn shot(s: &Scene) -> Shot {
    let [wide, high] = s.lens.map(f32::atan);
    let view = View {
        pose: pose(s),
        fov: Fov {
            left: -wide,
            right: wide,
            up: high,
            down: -high,
        },
    };
    Shot::Same { views: [view; 2] }
}

/// A distância máxima, se houver uma que importe.
pub fn far(s: &Scene) -> Option<f32> {
    Some(s.far).filter(|f| f.is_finite() && *f > s.near)
}

/// Dá para seguir o movimento de um quadro para o outro?
pub fn follows(old: &Scene, new: &Scene) -> bool {
    let zoom = old.lens[0] / new.lens[0];
    new.cut == 0
        && pose(old).position.distance(pose(new).position) < JUMP
        && (0.8..1.25).contains(&zoom)
}

/// A lente sai de uma conta e treme na última casa. A que não mudou de verdade segue igual à de antes, como a geração de quadros pede.
fn settled(old: Option<&Scene>, new: &Scene) -> Scene {
    const SAME: f32 = 2e-3;
    let numbers = |s: &Scene| [s.lens[0], s.lens[1], s.near, s.far];
    let mut scene = *new;
    if let Some(old) = old {
        let close = |(a, b): (f32, f32)| (a - b).abs() <= SAME * b.abs();
        // O plano de longe é o mais sensível, e o que menos importa.
        if numbers(old)
            .into_iter()
            .zip(numbers(new))
            .take(3)
            .all(close)
        {
            (scene.lens, scene.near, scene.far) = (old.lens, old.near, old.far);
        }
    }
    scene
}

type Rows = [[f32; 4]; 3];

/// O `Osso` do shader.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
struct Limb {
    from: [f32; 4],
    to: [f32; 4],
    before: Rows,
}

/// O `Corpo` do shader.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
struct Group {
    middle: [f32; 4],
    floor: f32,
    first: u32,
    count: u32,
    _spare: u32,
}

/// O `Quadro` do shader.
#[repr(C)]
#[derive(Clone, Copy, Default)]
struct Constants {
    lens: [f32; 2],
    metres: [f32; 2],
    before: Rows,
    up: [f32; 4],
    size: [u32; 2],
    bodies: u32,
    _spare: u32,
    body: [Group; MOST_BODIES],
}

/// `a` depois de `b`.
fn after(a: &Rows, b: &Rows) -> Rows {
    a.map(|r| {
        let part = |c: usize| r[0] * b[0][c] + r[1] * b[1][c] + r[2] * b[2][c];
        [part(0), part(1), part(2), part(3) + r[3]]
    })
}

fn at(m: &Rows, p: [f32; 3]) -> [f32; 3] {
    m.map(|r| r[0] * p[0] + r[1] * p[1] + r[2] * p[2] + r[3])
}

fn apart(a: [f32; 3], b: [f32; 3]) -> f32 {
    let [x, y, z] = [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
    (x * x + y * y + z * z).sqrt()
}

/// O caminho de volta. Um osso pode ter tamanho próprio, além do giro. `None` = achatado.
fn undone(m: &Rows) -> Option<Rows> {
    let c = |i: usize, j: usize| {
        let (a, b, x, y) = ((i + 1) % 3, (i + 2) % 3, (j + 1) % 3, (j + 2) % 3);
        m[a][x] * m[b][y] - m[a][y] * m[b][x]
    };
    let size = m[0][0] * c(0, 0) + m[0][1] * c(0, 1) + m[0][2] * c(0, 2);
    if !size.is_finite() || size.abs() < 1e-12 {
        return None;
    }
    let turn = [0, 1, 2].map(|i| [0, 1, 2].map(|j| c(j, i) / size));
    let away = [m[0][3], m[1][3], m[2][3]];
    Some(turn.map(|r| {
        let back = r[0] * away[0] + r[1] * away[1] + r[2] * away[2];
        [r[0], r[1], r[2], -back]
    }))
}

fn rows(p: Pose) -> [[f32; 4]; 3] {
    let [a, b, c] = [Vec3::RIGHT, Vec3::UP, Vec3::new(0.0, 0.0, 1.0)].map(|v| p.rotation.rotate(v));
    let at = p.position;
    [
        [a.x, b.x, c.x, at.x],
        [a.y, b.y, c.y, at.y],
        [a.z, b.z, c.z, at.z],
    ]
}

impl Constants {
    fn new(old: &Scene, new: &Scene, size: [u32; 2]) -> Self {
        let (now, back) = (pose(new), pose(old).inverse());
        let up = now.rotation.conjugate().rotate(Vec3::UP);
        let (near, far) = (1.0 / new.near, far(new).map_or(0.0, |f| 1.0 / f));
        Self {
            lens: new.lens,
            metres: [far - near, near],
            before: zoomed(rows(back * now), old, new),
            up: [up.x, up.y, up.z, 0.0],
            size,
            ..Self::default()
        }
    }

    /// Os ossos que se moveram junto com alguém desde `old`. Quem acabou de aparecer fica como o cenário.
    fn follow(&mut self, old: (&Scene, &[Bone]), new: (&Scene, &[Bone])) -> Vec<Limb> {
        let (here, height) = (rows(pose(new.0)), pose(new.0).position.y);
        let mut limbs = Vec::with_capacity(new.1.len());
        for body in new.1.chunk_by(|a, b| a.body == b.body) {
            if self.bodies as usize == MOST_BODIES {
                break;
            }
            let was = old.1.chunk_by(|a, b| a.body == b.body);
            let Some(was) = was.into_iter().find(|w| w[0].body == body[0].body) else {
                continue;
            };
            let first = limbs.len();
            // Costumam vir na mesma ordem.
            let pairs = body.iter().enumerate().filter_map(|(i, b)| {
                let same = |o: &&Bone| o.index == b.index;
                let o = was.get(i).filter(same).or_else(|| was.iter().find(same))?;
                Some((b, o))
            });
            for (b, o) in pairs {
                let Some(undo) = undone(&b.world) else {
                    continue;
                };
                let moved = after(&o.world, &undo);
                let place = b.world.map(|r| r[3]);
                if apart(at(&moved, place), place) > JUMP {
                    continue;
                }
                let [from, to] = [place, b.end].map(|p| at(&new.0.view, p));
                limbs.push(Limb {
                    from: [from[0], from[1], from[2], b.radius],
                    to: [to[0], to[1], to[2], 0.0],
                    before: zoomed(after(&old.0.view, &after(&moved, &here)), old.0, new.0),
                });
            }
            let mine = &limbs[first..];
            if mine.is_empty() {
                continue;
            }
            let sum = mine.iter().fold([0.0; 3], |s, l| {
                [0, 1, 2].map(|i| s[i] + (l.from[i] + l.to[i]) / 2.0)
            });
            let middle = sum.map(|v| v / mine.len() as f32);
            let reach = mine.iter().fold(0.0_f32, |m, l| {
                let end = |p: [f32; 4]| apart([p[0], p[1], p[2]], middle) + l.from[3];
                m.max(end(l.from)).max(end(l.to))
            });
            self.body[self.bodies as usize] = Group {
                middle: [middle[0], middle[1], middle[2], reach],
                floor: body[0].floor - height,
                first: first as u32,
                count: mine.len() as u32,
                _spare: 0,
            };
            self.bodies += 1;
        }
        limbs
    }
}

/// Com zoom entre os dois, a lente de antes era outra: a diferença entra na conta.
fn zoomed(m: Rows, old: &Scene, new: &Scene) -> Rows {
    let [x, y, z] = m;
    let [wide, high] = [0, 1].map(|i| new.lens[i] / old.lens[i]);
    [x.map(|v| v * wide), y.map(|v| v * high), z]
}

/// O DLSS de um device.
struct Grow {
    upscaler: Upscaler<'static, D3d11>,
    soft: Paper,
    crisp: Crisp11,
}

/// O que depende do tamanho da imagem do jogo.
pub struct See {
    from: [u32; 2],
    to: [u32; 2],
    shaders: [ID3D11ComputeShader; 3],
    constants: ID3D11Buffer,
    limbs: (ID3D11Buffer, ID3D11ShaderResourceView),
    pub depth: Paper,
    pub motion: Paper,
    /// Sem o HUD, no tamanho em que é mostrada.
    pub clean: Paper,
    pub layer: Paper,
    /// A última imagem limpa como o jogo a fez, para as provas.
    #[cfg(debug_assertions)]
    pub given: Paper,
    grow: Option<Grow>,
    last: Option<(Scene, Vec<Bone>)>,
}

fn open(
    device: &ID3D11Device,
    folders: &[PathBuf],
) -> std::result::Result<&'static Runtime<D3d11>, String> {
    let folders: Vec<_> = folders.iter().map(PathBuf::as_path).collect();
    let runtime = Runtime::open(device, &folders, &std::env::temp_dir())?;
    // Uma por device, até o programa fechar: ver `Runtime`.
    Ok(Box::leak(Box::new(runtime)))
}

/// Onde os ossos de um quadro ficam na placa.
fn shelf(device: &ID3D11Device) -> Result<(ID3D11Buffer, ID3D11ShaderResourceView)> {
    let each = size_of::<Limb>() as u32;
    let desc = D3D11_BUFFER_DESC {
        ByteWidth: each * MOST_BONES as u32,
        Usage: D3D11_USAGE_DEFAULT,
        BindFlags: D3D11_BIND_SHADER_RESOURCE.0 as u32,
        MiscFlags: D3D11_RESOURCE_MISC_BUFFER_STRUCTURED.0 as u32,
        StructureByteStride: each,
        ..Default::default()
    };
    let (mut buffer, mut read) = (None, None);
    // SAFETY: device vivo; estrutura completa.
    unsafe {
        device.CreateBuffer(&desc, None, Some(&mut buffer))?;
        let buffer: ID3D11Buffer = made(buffer)?;
        device.CreateShaderResourceView(&buffer, None, Some(&mut read))?;
        Ok((buffer, made(read)?))
    }
}

/// Até onde ampliar: o que o modo faz, sem passar da janela, que jogaria fora o excesso. Se já não há o que ampliar, é o DLAA.
pub fn grown(mode: Mode, from: [u32; 2], window: Option<[u32; 2]>) -> (Mode, [u32; 2]) {
    let full = mode.output(from);
    let fits = window.map_or(1.0, |w| {
        let each = [0, 1].map(|i| f64::from(w[i]) / f64::from(full[i]));
        each[0].min(each[1]).min(1.0)
    });
    let to = full.map(|v| (f64::from(v) * fits).round() as u32);
    if to[0] <= from[0] || to[1] <= from[1] {
        (Mode::Dlaa, from)
    } else {
        (mode, to)
    }
}

/// O DLSS aberto num device, ou por que não abriu.
#[derive(Default)]
pub struct Library(Option<std::result::Result<&'static Runtime<D3d11>, String>>);

impl See {
    /// Junto vem por que o DLSS pedido não abriu.
    pub fn new(
        device: &ID3D11Device,
        c: &ID3D11DeviceContext,
        library: &mut Library,
        folders: &[PathBuf],
        from: [u32; 2],
        window: Option<[u32; 2]>,
        mode: Option<Mode>,
    ) -> Result<(Self, Option<String>)> {
        let color = DXGI_FORMAT_B8G8R8A8_UNORM;
        // Leva um tempo, e por isso é aqui, e não no primeiro quadro.
        let upscaler = mode.map(|mode| {
            let (mode, output) = grown(mode, from, window);
            let opened = library.0.get_or_insert_with(|| open(device, folders));
            opened.clone()?.upscaler(
                c,
                Setup {
                    mode,
                    input: from,
                    output,
                    hdr: false,
                    depth_reversed: false,
                    noise: Noise::None,
                },
            )
        });
        let (upscaler, refused) = match upscaler.transpose() {
            Ok(u) => (u, None),
            Err(e) => (None, Some(e)),
        };
        let to = (upscaler.as_ref()).map_or(from, |u| u.setup().output);
        let grow = match upscaler {
            Some(upscaler) => Some(Grow {
                upscaler,
                soft: Paper::new(device, to, color)?,
                crisp: Crisp11::new(device)?,
            }),
            None => None,
        };
        let shader = |code: &[u8]| {
            let mut shader = None;
            // SAFETY: device vivo; os programas são os do ModBridge.
            unsafe { device.CreateComputeShader(code, None, Some(&mut shader)) }?;
            made(shader)
        };
        let mut constants = None;
        let desc = D3D11_BUFFER_DESC {
            ByteWidth: size_of::<Constants>() as u32,
            Usage: D3D11_USAGE_DEFAULT,
            BindFlags: D3D11_BIND_CONSTANT_BUFFER.0 as u32,
            ..Default::default()
        };
        // SAFETY: device vivo; estrutura completa.
        unsafe { device.CreateBuffer(&desc, None, Some(&mut constants)) }?;
        let see = Self {
            from,
            to,
            shaders: [shader(SEEN)?, shader(LAYER)?, shader(STRETCH)?],
            constants: made(constants)?,
            limbs: shelf(device)?,
            depth: Paper::new(device, from, DXGI_FORMAT_R32_FLOAT)?,
            motion: Paper::new(device, from, DXGI_FORMAT_R16G16_FLOAT)?,
            clean: Paper::new(device, to, color)?,
            #[cfg(debug_assertions)]
            given: Paper::new(device, from, color)?,
            layer: Paper::new(device, to, DXGI_FORMAT_R8G8B8A8_UNORM)?,
            grow,
            last: None,
        };
        Ok((see, refused))
    }

    pub fn size(&self) -> [u32; 2] {
        self.to
    }

    /// O tremor de que o DLSS precisa, quadro a quadro. Vazio sem ele.
    pub fn jitter(&self, most: usize) -> Vec<[f32; 2]> {
        if self.grow.is_none() {
            return Vec::new();
        }
        let first = mb_dlss::jitter(0, self.from, self.to);
        let all = (1..=most as u64).map(|i| mb_dlss::jitter(i, self.from, self.to));
        let steps = all.take_while(|j| *j != first).count() + 1;
        (0..steps.min(most) as u64)
            .map(|i| mb_dlss::jitter(i, self.from, self.to))
            .collect()
    }

    /// Um quadro com cena. Devolve-a como foi usada, e a do anterior, se dá para seguir o movimento desde ele.
    pub fn draw(
        &mut self,
        c: &ID3D11DeviceContext,
        [whole, clean, depth]: [&Given; 3],
        scene: &Scene,
        bones: Vec<Bone>,
    ) -> std::result::Result<(Scene, Option<Scene>), String> {
        let last = self.last.take();
        let scene = &settled(last.as_ref().map(|(s, _)| s), scene);
        let old = last.filter(|(s, _)| follows(s, scene));
        let before = old.as_ref().map_or(scene, |(s, _)| s);
        let mut numbers = Constants::new(before, scene, self.from);
        let limbs =
            (old.as_ref()).map_or(Vec::new(), |(s, b)| numbers.follow((s, b), (scene, &bones)));
        self.last = Some((*scene, bones));
        let old = old.map(|(s, _)| s);
        // SAFETY: objetos deste device, na thread do contexto.
        unsafe {
            c.UpdateSubresource(&self.constants, 0, None, (&raw const numbers).cast(), 0, 0);
            if !limbs.is_empty() {
                let part = D3D11_BOX {
                    right: size_of_val(limbs.as_slice()) as u32,
                    bottom: 1,
                    back: 1,
                    ..Default::default()
                };
                let from = limbs.as_ptr().cast();
                c.UpdateSubresource(&self.limbs.0, 0, Some(&part), from, 0, 0);
            }
            let inputs = [
                Some(depth.read.clone()),
                Some(self.limbs.1.clone()),
                None,
                None,
            ];
            let outputs = [&self.depth, &self.motion].map(|p| Some(p.write.clone()));
            self.run(
                c,
                0,
                inputs,
                [outputs[0].clone(), outputs[1].clone(), None],
                self.from,
            );
        }
        let reset = old.is_none();
        self.improve(c, clean, scene, reset)?;
        let inputs = [
            None,
            None,
            Some(whole.read.clone()),
            Some(clean.read.clone()),
        ];
        // SAFETY: idem.
        unsafe {
            self.run(
                c,
                1,
                inputs,
                [None, None, Some(self.layer.write.clone())],
                self.to,
            )
        };
        Ok((*scene, old))
    }

    /// A imagem limpa em `self.clean`: pelo DLSS, ou como veio.
    fn improve(
        &mut self,
        c: &ID3D11DeviceContext,
        clean: &Given,
        scene: &Scene,
        reset: bool,
    ) -> std::result::Result<(), String> {
        let resource = |t: &ID3D11Texture2D| t.cast::<ID3D11Resource>().map_err(|e| e.to_string());
        let from = resource(&clean.texture)?;
        let Some(g) = &mut self.grow else {
            // SAFETY: do mesmo device, tamanho e formato.
            unsafe { c.CopyResource(&self.clean.texture, &from) };
            return Ok(());
        };
        let (depth, motion) = (
            resource(&self.depth.texture)?,
            resource(&self.motion.texture)?,
        );
        let output = resource(&g.soft.texture)?;
        let frame = Frame {
            color: &from,
            color_from: [0; 2],
            depth: &depth,
            depth_from: [0; 2],
            motion: &motion,
            motion_from: [0; 2],
            motion_scale: self.from.map(|v| v as f32),
            output: &output,
            output_from: [0; 2],
            jitter: scene.jitter,
            camera: Camera::default(),
            guides: &[],
            reset,
        };
        let strength = mb_dlss::service::sharpness();
        // SAFETY: texturas deste device, vivas enquanto ele viver; na thread do contexto.
        unsafe {
            g.upscaler.draw(c, &frame)?;
            if strength > 0.0 {
                (g.crisp).draw(c, &g.soft.read, &self.clean.write, self.to, strength);
            } else {
                c.CopyResource(&self.clean.texture, &g.soft.texture);
            }
        }
        Ok(())
    }

    /// Uma imagem sem cena, no tamanho em que é mostrada, em `self.clean`.
    pub fn stretch(&self, c: &ID3D11DeviceContext, whole: &Given) {
        let inputs = [None, None, Some(whole.read.clone()), None];
        // SAFETY: objetos deste device, na thread do contexto.
        unsafe {
            self.run(
                c,
                2,
                inputs,
                [None, None, Some(self.clean.write.clone())],
                self.to,
            )
        };
    }

    /// O próximo quadro com cena não segue este.
    pub fn forget(&mut self) {
        self.last = None;
    }

    /// # Safety
    /// As vistas são deste device, na thread do contexto.
    unsafe fn run(
        &self,
        c: &ID3D11DeviceContext,
        shader: usize,
        inputs: [Option<ID3D11ShaderResourceView>; 4],
        outputs: [Option<ID3D11UnorderedAccessView>; 3],
        size: [u32; 2],
    ) {
        // SAFETY: contrato desta função.
        unsafe {
            c.CSSetShader(&self.shaders[shader], None);
            c.CSSetConstantBuffers(0, Some(&[Some(self.constants.clone())]));
            c.CSSetShaderResources(0, Some(&inputs));
            c.CSSetUnorderedAccessViews(0, 3, Some(outputs.as_ptr()), None);
            c.Dispatch(size[0].div_ceil(8), size[1].div_ceil(8), 1);
            c.CSSetUnorderedAccessViews(0, 3, Some([None, None, None].as_ptr()), None);
            c.CSSetShaderResources(0, Some(&[None, None, None, None]));
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Uma câmera em `at`, virada `yaw` para a esquerda.
    fn scene(at: [f32; 3], yaw: f32) -> Scene {
        let turn = Quat::from_yaw(yaw);
        let axes = [Vec3::RIGHT, Vec3::UP, Vec3::new(0.0, 0.0, 1.0)].map(|v| turn.rotate(v));
        let at = Vec3::new(at[0], at[1], at[2]);
        Scene {
            valid: 1,
            view: axes.map(|a| [a.x, a.y, a.z, -a.dot(at)]),
            lens: [0.6, 0.35],
            near: 0.1,
            far: 1000.0,
            ..Scene::default()
        }
    }

    /// Onde um ponto visto agora estava nos eixos da câmera de antes.
    fn before(rows: &[[f32; 4]; 3], p: Vec3) -> Vec3 {
        let [x, y, z] = rows.map(|r| r[0] * p.x + r[1] * p.y + r[2] * p.z + r[3]);
        Vec3::new(x, y, z)
    }

    #[test]
    fn the_camera_is_read_back() {
        let p = pose(&scene([1.0, 2.0, 3.0], 0.4));
        assert!(p.position.distance(Vec3::new(1.0, 2.0, 3.0)) < 1e-5);
        assert!((p.rotation.heading() - Quat::from_yaw(0.4).heading()).abs() < 1e-5);
    }

    #[test]
    fn still_things_follow_the_camera_and_people_their_own_way() {
        let (old, new) = (scene([0.0; 3], 0.0), scene([0.2, 0.0, 0.0], 0.1));
        // Um osso que anda, gira e tem outro tamanho.
        let bone = |x: f32, yaw: f32| {
            let mut world = rows(Pose::new(Vec3::new(x, 0.0, -4.0), Quat::from_yaw(yaw)));
            world
                .iter_mut()
                .for_each(|r| r[..3].iter_mut().for_each(|v| *v *= 0.9));
            Bone {
                body: 7,
                index: 1,
                world,
                end: [x, 0.5, -4.0],
                radius: 0.3,
                floor: -1.0,
            }
        };
        let mut c = Constants::new(&old, &new, [16, 9]);
        let world = Vec3::new(0.5, 0.2, -6.0);
        let here = pose(&new).inverse().transform_point(world);
        assert!(before(&c.before, here).distance(world) < 1e-4);
        let (was, is) = (bone(0.0, 0.0), bone(0.3, 0.2));
        let other = Bone { body: 9, ..is };
        let limbs = c.follow((&old, &[was]), (&new, &[other, is]));
        assert_eq!(
            (c.bodies, limbs.len()),
            (1, 1),
            "quem acabou de chegar não conta"
        );
        let hand = [0.1, 0.4, 0.2];
        let [x, y, z] = at(&is.world, hand);
        let here = pose(&new).inverse().transform_point(Vec3::new(x, y, z));
        let [x, y, z] = at(&was.world, hand);
        assert!(before(&limbs[0].before, here).distance(Vec3::new(x, y, z)) < 1e-4);
        assert!((c.body[0].floor + 1.0).abs() < 1e-6);
    }

    #[test]
    fn a_trembling_lens_stays_and_a_zoom_counts() {
        let old = scene([0.0; 3], 0.0);
        let mut new = old;
        new.lens[0] *= 1.000_01;
        assert_eq!(settled(Some(&old), &new).lens, old.lens);
        new.lens = old.lens.map(|v| v * 0.9);
        assert_eq!(settled(Some(&old), &new).lens, new.lens);
        // O mesmo ponto, visto agora com a lente mais fechada: na imagem de antes ele estava mais perto do meio.
        let c = Constants::new(&old, &new, [16, 9]);
        let p = before(&c.before, Vec3::new(1.0, 0.0, -4.0));
        assert!((p.x / -p.z / new.lens[0] - 0.25 / old.lens[0]).abs() < 1e-5);
    }

    #[test]
    fn it_grows_up_to_the_window() {
        let window = Some([2560, 1440]);
        let q = Mode::Quality;
        assert_eq!(grown(q, [1280, 720], window), (q, [1920, 1080]));
        assert_eq!(grown(q, [1920, 1080], window), (q, [2560, 1440]));
        assert_eq!(grown(q, [2560, 1440], window), (Mode::Dlaa, [2560, 1440]));
        assert_eq!(grown(q, [1280, 960], window), (q, [1920, 1440]));
        assert_eq!(grown(q, [1280, 720], None), (q, [1920, 1080]));
    }

    #[test]
    fn a_jump_or_a_zoom_starts_over() {
        let old = scene([0.0; 3], 0.0);
        assert!(follows(&old, &scene([0.3, 0.0, 0.0], 0.2)));
        assert!(!follows(&old, &scene([9.0, 0.0, 0.0], 0.0)));
        let mut scoped = old;
        scoped.lens = [0.1, 0.06];
        assert!(!follows(&old, &scoped));
    }
}
