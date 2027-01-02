//! Junta, passo a passo, o que o jogo entrega ao FSR 2, e troca o resultado dele pelo nosso.
//!
//! O nosso roda no lugar do passo que lê o movimento e a profundidade, com as três texturas prontas para leitura. A imagem vai para uma
//! textura nossa, e no último passo é copiada para a do jogo: só ali ela pode ser escrita.

use std::collections::HashMap;
use std::sync::atomic::{AtomicU64, Ordering::*};
use std::sync::{Mutex, PoisonError, RwLock};

use mb_dlss::{keep, later};
use windows::Win32::Graphics::Direct3D12::*;
use windows::core::Interface;

use crate::lack::{self, Lack};
use crate::layout::{self, Kind};
use crate::own::Own;
use crate::passes::{Constants, Pass};
use crate::views::{self, Texture, View};
use crate::{programs, uploads};

/// O que o jogo entregou num quadro. As texturas vivem até a placa terminar.
#[derive(Debug, Clone, Copy)]
pub struct Frame<'a> {
    /// Aberta.
    pub list: &'a ID3D12GraphicsCommandList,
    /// As três em `NON_PIXEL_SHADER_RESOURCE`, e a parte usada começa no canto, com o tamanho de `constants.render`.
    pub color: &'a ID3D12Resource,
    pub depth: &'a ID3D12Resource,
    /// Em partes da imagem, para a direita e para baixo: de onde cada ponto veio.
    pub motion: &'a ID3D12Resource,
    /// Onde escrever a imagem grande, do tamanho de `constants.display`. Em `UNORDERED_ACCESS`.
    pub output: &'a ID3D12Resource,
    pub constants: Constants,
    /// As constantes da cena, no começo da lista de registros: ver [`crate::name_scene`].
    pub scene: Option<&'a Scene>,
}

/// As primeiras palavras das constantes da cena. Só o motor do jogo sabe o que há em cada uma.
pub type Scene = [u32; 132];

/// Amplia no lugar do FSR 2. `false` = não foi desta vez.
pub type Upscale = Box<dyn Fn(&Frame<'_>) -> bool + Send + Sync>;

static UPSCALE: RwLock<Option<Upscale>> = RwLock::new(None);
static STATE: Mutex<Option<State>> = Mutex::new(None);
static SEEN: AtomicU64 = AtomicU64::new(0);
static OURS: AtomicU64 = AtomicU64::new(0);

#[derive(Default)]
struct State {
    /// O quadro em andamento em cada lista.
    going: HashMap<usize, Going>,
    own: Own,
    /// As constantes da cena vistas por último, por lista.
    scenes: HashMap<usize, Box<Scene>>,
    /// O formato em que o jogo quer a imagem grande, visto no último passo.
    format: u16,
    /// O nosso deu certo no quadro anterior: neste, os passos dele antes do nosso não fazem falta.
    sure: bool,
}

struct Going {
    constants: Constants,
    color: usize,
    /// A nossa imagem está pronta nesta textura.
    done: Option<ID3D12Resource>,
}

/// `None` = o FSR 2 do jogo faz tudo.
pub fn hand_to(upscale: Option<Upscale>) {
    *UPSCALE.write().unwrap_or_else(PoisonError::into_inner) = upscale;
    let mut state = STATE.lock().unwrap_or_else(PoisonError::into_inner);
    if let Some(state) = &mut *state {
        state.sure = false;
    }
}

/// Quantos quadros o jogo entregou ao FSR 2, e quantos foram nossos.
pub fn count() -> [u64; 2] {
    [SEEN.load(Relaxed), OURS.load(Relaxed)]
}

/// O que está ligado nos registros do programa.
struct Slots {
    layout: layout::Layout,
    bound: keep::Bound,
}

impl Slots {
    fn of(bound: keep::Bound) -> Option<Self> {
        let layout = lack::or(layout::of(bound.signature), Lack::Signature)?;
        Some(Self { layout, bound })
    }

    fn seen(&self, kind: Kind, register: u32) -> Option<View> {
        self.layout.iter().find_map(|r| {
            let inside = r.kind == kind
                && r.space == 0
                && (r.register..r.register.saturating_add(r.count)).contains(&register);
            let start = r.offset.filter(|_| inside)?;
            let (_, table) = self.bound.tables.iter().find(|(i, _)| *i == r.parameter)?;
            views::seen(*table, (start + register - r.register) as usize)
        })
    }

    fn texture(&self, kind: Kind, register: u32) -> Option<Texture> {
        match self.seen(kind, register)? {
            View::Texture { texture, write } if write == (kind == Kind::Write) => Some(texture),
            _ => None,
        }
    }

    /// As que estão em `b0`.
    fn first_constants<const N: usize>(&self) -> Option<[u32; N]> {
        let direct = self.layout.iter().find_map(|r| {
            let first = r.kind == Kind::Constants && r.register == 0 && r.space == 0;
            (first && r.offset.is_none()).then_some(())?;
            let of = |(i, at): &(u32, u64)| (*i == r.parameter).then_some(*at);
            self.bound.constants.iter().find_map(of)
        });
        let at = direct.or_else(|| match self.seen(Kind::Constants, 0)? {
            View::Constants { at, .. } => Some(at),
            View::Texture { .. } => None,
        });
        let at = lack::or(at, Lack::Address)?;
        let mut words = [0; N];
        // SAFETY: o jogo acabou de ligar esta memória.
        lack::or(
            unsafe { uploads::read(at, &mut words) }.then_some(words),
            Lack::Memory,
        )
    }

    fn constants(&self) -> Option<Constants> {
        lack::or(Constants::read(&self.first_constants()?), Lack::Constants)
    }
}

fn big_enough(t: &Texture, size: [u32; 2]) -> bool {
    u32::from(t.width) >= size[0] && u32::from(t.height) >= size[1]
}

/// O jogo mandou rodar um programa. `true` = não rode.
///
/// # Safety
/// `list` está aberta, e o que o jogo ligou nela está vivo.
pub unsafe fn dispatch(list: &ID3D12GraphicsCommandList, groups: [u32; 3]) -> bool {
    #[cfg(debug_assertions)]
    crate::proof::dispatch(list, groups);
    #[cfg(not(debug_assertions))]
    let _ = groups;
    // Quase todos os programas param aqui.
    let Some(program) = programs::of(keep::pipeline(list.as_raw())) else {
        return false;
    };
    if !program.scene && program.pass.is_none() {
        return false;
    }
    let mut state = STATE.lock().unwrap_or_else(PoisonError::into_inner);
    if program.scene {
        let slots = keep::bound(list.as_raw()).and_then(Slots::of);
        if let Some(scene) = slots.and_then(|s| s.first_constants()) {
            let key = list.as_raw() as usize;
            let scenes = &mut state.get_or_insert_default().scenes;
            // As listas voltam a ser usadas: são sempre as mesmas poucas.
            if scenes.len() > 64 {
                scenes.clear();
            }
            scenes.insert(key, Box::new(scene));
        }
    }
    let Some(pass) = program.pass else {
        return false;
    };
    lack::ran(pass);
    // SAFETY: contrato desta função.
    unsafe { state.get_or_insert_default().step(list, pass) }.unwrap_or(false)
}

impl State {
    /// # Safety
    /// Ver [`dispatch`].
    unsafe fn step(&mut self, list: &ID3D12GraphicsCommandList, pass: Pass) -> Option<bool> {
        let key = list.as_raw() as usize;
        let slots = || Slots::of(keep::bound(list.as_raw())?);
        match pass {
            Pass::Luminance | Pass::Prepare => {
                let slots = slots()?;
                let constants = slots.constants()?;
                let color = lack::or(slots.texture(Kind::Read, 0), Lack::Color)?;
                if !big_enough(&color, constants.render) {
                    return None;
                }
                let going = Going {
                    constants,
                    color: color.resource,
                    done: None,
                };
                self.going.insert(key, going);
                Some(self.sure)
            }
            Pass::Rebuild => {
                // SAFETY: contrato desta função.
                let done = unsafe { self.upscale(list, &slots()?) };
                // SAFETY: idem; o jogo ia rodar um cálculo aqui, então a lista está fora de um passo de desenho.
                unsafe { later::seal(list) };
                self.sure = done.is_some();
                self.going.get_mut(&key)?.done = done;
                Some(self.sure)
            }
            Pass::Inner => Some(self.going.get(&key)?.done.is_some()),
            Pass::Last | Pass::Sharpen => {
                SEEN.fetch_add(1, Relaxed);
                let going = self.going.remove(&key);
                let output = slots()?.texture(Kind::Write, pass.output()?)?;
                self.format = output.format;
                #[cfg(debug_assertions)]
                crate::proof::output(output.resource);
                let going = going?;
                let ours = going.done?;
                if !big_enough(&output, going.constants.display) {
                    return None;
                }
                let at = std::ptr::with_exposed_provenance_mut(output.resource);
                // SAFETY: o jogo vai escrever nesta textura agora; ela está em `UNORDERED_ACCESS`.
                unsafe {
                    let output = ID3D12Resource::from_raw_borrowed(&at)?;
                    self.own.give(list, &ours, output, going.constants.display);
                    later::seal(list);
                }
                OURS.fetch_add(1, Relaxed);
                Some(true)
            }
        }
    }

    /// # Safety
    /// Ver [`dispatch`].
    unsafe fn upscale(
        &mut self,
        list: &ID3D12GraphicsCommandList,
        slots: &Slots,
    ) -> Option<ID3D12Resource> {
        let going = lack::or(self.going.get(&(list.as_raw() as usize)), Lack::Start)?;
        let constants = slots.constants()?;
        // O começo foi de outro quadro?
        lack::or(
            (constants.frame == going.constants.frame).then_some(()),
            Lack::Start,
        )?;
        lack::or((self.format != 0).then_some(()), Lack::Format)?;
        let [motion, depth] = [0, 1].map(|r| slots.texture(Kind::Read, r));
        let motion = lack::or(motion, Lack::Motion)?;
        let depth = lack::or(depth, Lack::Depth)?;
        let fits = [&motion, &depth]
            .iter()
            .all(|t| big_enough(t, constants.render));
        fits.then_some(())?;
        let [color, motion, depth] = [going.color, motion.resource, depth.resource]
            .map(std::ptr::with_exposed_provenance_mut);
        // SAFETY: o jogo ligou estas texturas para este passo e os anteriores.
        let (color, motion, depth) = unsafe {
            (
                ID3D12Resource::from_raw_borrowed(&color)?,
                ID3D12Resource::from_raw_borrowed(&motion)?,
                ID3D12Resource::from_raw_borrowed(&depth)?,
            )
        };
        let scene = self.scenes.get(&(list.as_raw() as usize)).map(|s| &**s);
        let scene = lack::or(scene, Lack::Scene);
        #[cfg(debug_assertions)]
        crate::proof::frame(
            list,
            &[("cor", color), ("fundo", depth), ("movimento", motion)],
            format!("{constants:?}\n{:?}", scene.map(|s| s.map(f32::from_bits))),
        );
        let work = UPSCALE.read().unwrap_or_else(PoisonError::into_inner);
        let work = work.as_ref()?;
        let output = (self.own).texture(list, color, constants.display, self.format);
        let output = lack::or(output, Lack::Texture)?;
        let frame = Frame {
            list,
            color,
            depth,
            motion,
            output: &output,
            constants,
            scene,
        };
        lack::delivered();
        work(&frame).then_some(output)
    }
}
