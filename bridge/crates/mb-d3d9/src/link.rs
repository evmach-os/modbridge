//! A conversa entre o jogo, de 32 bits, e o programa da imagem ao lado, de 64 (`mb-image-host`).
//!
//! As imagens são texturas da placa que os dois enxergam; por aqui passam só os números delas, a vez de cada uma e a câmera.
//!
//! ```text
//!  jogo:    lugar livre ─► WRITING ─► copia, e espera a placa ─► READY ─► avisa
//!  ao lado:                                   a mais nova ─► READING ─► copia ─► FREE
//! ```
//!
//! O DirectX 9Ex não tem trava nas texturas divididas. Quem garante a ordem é a vez: ninguém mexe num lugar que não é seu.

use std::cell::UnsafeCell;
use std::sync::atomic::{AtomicU32, AtomicU64, Ordering::*};

use windows::Win32::Foundation::{
    CloseHandle, ERROR_ALREADY_EXISTS, GetLastError, HANDLE, INVALID_HANDLE_VALUE, WAIT_OBJECT_0,
};
use windows::Win32::System::Memory::{
    CreateFileMappingW, FILE_MAP_ALL_ACCESS, MEMORY_MAPPED_VIEW_ADDRESS, MapViewOfFile,
    PAGE_READWRITE, UnmapViewOfFile,
};
use windows::Win32::System::Performance::{QueryPerformanceCounter, QueryPerformanceFrequency};
use windows::Win32::System::Threading::{CreateEventW, SetEvent, WaitForSingleObject};
use windows::core::{HSTRING, Result};

/// Os dois lados têm de ser da mesma versão.
pub const VERSION: u32 = 2;
/// Uma sendo lida, uma pronta e uma para o jogo.
pub const SLOTS: usize = 3;
/// O bastante para a maior ampliação do DLSS.
pub const STEPS: usize = 72;

pub const FREE: u32 = 0;
pub const WRITING: u32 = 1;
pub const READY: u32 = 2;
pub const READING: u32 = 3;

/// As imagens de um quadro.
pub mod plane {
    /// Como o jogo a mostraria.
    pub const WHOLE: usize = 0;
    /// Antes do HUD.
    pub const CLEAN: usize = 1;
    /// A profundidade, num número por ponto.
    pub const DEPTH: usize = 2;
    pub const COUNT: usize = 3;
}

/// O que o programa ao lado usa.
pub mod want {
    /// Nada: o jogo não gasta tempo com ele.
    pub const NOTHING: u32 = 0;
    pub const IMAGE: u32 = 1;
    /// E a imagem limpa, a profundidade e a câmera.
    pub const SCENE: u32 = 2;
}

/// Quantos ossos cabem num quadro: uns quinze corpos.
pub const MOST_BONES: usize = 640;

/// Um pedaço de alguém que anda sozinho, em metros. O que está perto da linha dele se move junto com ele.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Bone {
    /// De quem é, e qual é nele: os mesmos de um quadro para o outro. Os de um corpo vêm juntos.
    pub body: u32,
    pub index: u32,
    /// Do osso para o mundo: três linhas, com o lugar dele na última coluna.
    pub world: [[f32; 4]; 3],
    /// Até onde ele vai, no mundo.
    pub end: [f32; 3],
    pub radius: f32,
    /// A altura do chão em que o corpo pisa: abaixo dela nada é dele.
    pub floor: f32,
}

/// Como o jogo fez o quadro. As contas são por linhas, com a coluna do deslocamento no fim; Y para cima e a frente em -Z.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Scene {
    /// 0 = não há cena: menu, vídeo ou carregando.
    pub valid: u32,
    /// Mudou de lugar de uma vez: não há movimento a seguir.
    pub cut: u32,
    /// Do mundo para a câmera, em metros: as linhas são a direita, o alto e as costas dela.
    pub view: [[f32; 4]; 3],
    /// Tangentes: metade da largura e da altura.
    pub lens: [f32; 2],
    /// Em metros.
    pub near: f32,
    pub far: f32,
    /// O que valeu de [`Shared::jitter`].
    pub jitter: [f32; 2],
}

#[repr(C)]
pub struct Slot {
    state: AtomicU32,
    /// O quadro do jogo que está aqui.
    pub number: AtomicU32,
    /// As texturas deste lugar são desta vez de [`Shared::turn`].
    pub turn: AtomicU32,
    /// Os identificadores das texturas, que valem nos dois programas. 0 = não veio.
    pub planes: [AtomicU32; plane::COUNT],
    /// Quando o jogo terminou o quadro: ver [`now`].
    pub at: AtomicU64,
    scene: UnsafeCell<Scene>,
    count: AtomicU32,
    bones: UnsafeCell<[Bone; MOST_BONES]>,
}

// SAFETY: `scene` e `bones` só são tocadas por quem tem a vez (`state`).
unsafe impl Sync for Slot {}

impl Slot {
    pub fn state(&self) -> u32 {
        self.state.load(Acquire)
    }

    /// Toma a vez. `false` = o outro lado chegou antes.
    pub fn claim(&self, from: u32, to: u32) -> bool {
        (self.state.compare_exchange(from, to, AcqRel, Relaxed)).is_ok()
    }

    /// Passa a vez.
    pub fn pass(&self, to: u32) {
        self.state.store(to, Release);
    }

    /// Só com a vez.
    pub fn set_scene(&self, scene: Scene) {
        // SAFETY: quem chama tem a vez, e o outro lado não olha.
        unsafe { *self.scene.get() = scene };
    }

    /// Só com a vez. Os que não cabem ficam de fora.
    pub fn set_bones(&self, bones: &[Bone]) {
        let bones = &bones[..bones.len().min(MOST_BONES)];
        // SAFETY: idem.
        unsafe { (&mut *self.bones.get())[..bones.len()].copy_from_slice(bones) };
        self.count.store(bones.len() as u32, Relaxed);
    }

    /// Só com a vez.
    pub fn bones(&self) -> Vec<Bone> {
        let count = (self.count.load(Relaxed) as usize).min(MOST_BONES);
        // SAFETY: idem.
        unsafe { (&*self.bones.get())[..count].to_vec() }
    }

    /// Só com a vez.
    pub fn scene(&self) -> Scene {
        // SAFETY: idem.
        unsafe { *self.scene.get() }
    }
}

/// O que os dois lados enxergam. Tudo zero no começo.
#[repr(C)]
pub struct Shared {
    pub version: AtomicU32,
    /// A janela do jogo.
    pub window: AtomicU32,
    /// A placa em que o jogo desenha.
    pub adapter: [AtomicU32; 2],
    /// Muda junto com o tamanho das imagens.
    pub turn: AtomicU32,
    pub width: AtomicU32,
    pub height: AtomicU32,
    /// Quadros que o jogo mandou, e os que não acharam lugar livre.
    pub sent: AtomicU32,
    pub lost: AtomicU32,
    /// Do programa ao lado: 1 = a saída dele está na tela.
    pub shown: AtomicU32,
    /// Do jogo: 1 = a sobreposição da Steam está aberta na imagem dele, e a saída do outro não pode cobri-la.
    pub store: AtomicU32,
    /// O que ele usa: ver [`want`].
    pub wants: AtomicU32,
    /// 1 = ele prepara a placa, o que pode levar segundos: não travou.
    pub busy: AtomicU32,
    /// 1 = [`Self::wants`] já vale.
    pub ready: AtomicU32,
    /// Quantos lugares de [`Self::jitter`] valem. 0 = a imagem fica parada.
    pub steps: AtomicU32,
    /// O tremor de que o DLSS precisa, quadro a quadro: quanto anda o ponto amostrado, em pontos, nos bits de um `f32`.
    pub jitter: [[AtomicU32; 2]; STEPS],
    pub slots: [Slot; SLOTS],
}

/// O relógio da máquina, igual nos dois programas.
pub fn now() -> u64 {
    let mut ticks = 0;
    // SAFETY: escreve em `ticks`; não falha desde o Windows XP.
    let _ = unsafe { QueryPerformanceCounter(&mut ticks) };
    ticks as u64
}

/// Milésimos de segundo entre dois instantes de [`now`].
pub fn ms(from: u64, to: u64) -> f64 {
    let mut each = 0;
    // SAFETY: escreve em `each`; não falha desde o Windows XP.
    let _ = unsafe { QueryPerformanceFrequency(&mut each) };
    to.saturating_sub(from) as f64 * 1000.0 / each.max(1) as f64
}

/// Um aviso entre os dois programas.
pub struct Bell(HANDLE);

// SAFETY: um evento do Windows serve a qualquer thread.
unsafe impl Send for Bell {}
// SAFETY: idem.
unsafe impl Sync for Bell {}

impl Bell {
    fn open(name: &str) -> Result<Self> {
        // SAFETY: o nome vive durante a chamada.
        unsafe { CreateEventW(None, false, false, &HSTRING::from(name)) }.map(Self)
    }

    pub fn ring(&self) {
        // SAFETY: evento vivo.
        let _ = unsafe { SetEvent(self.0) };
    }

    /// `false` = ninguém avisou a tempo.
    pub fn wait(&self, ms: u32) -> bool {
        // SAFETY: evento vivo.
        unsafe { WaitForSingleObject(self.0, ms) == WAIT_OBJECT_0 }
    }
}

impl Drop for Bell {
    fn drop(&mut self) {
        // SAFETY: nosso, fechado uma vez.
        let _ = unsafe { CloseHandle(self.0) };
    }
}

/// A conversa de um jogo, aberta por qualquer um dos lados.
pub struct Link {
    map: HANDLE,
    view: MEMORY_MAPPED_VIEW_ADDRESS,
    /// Há um quadro novo.
    pub fresh: Bell,
    /// Quem abriu primeiro.
    pub first: bool,
}

// SAFETY: a memória é toda de atômicos e de lugares com vez.
unsafe impl Send for Link {}
// SAFETY: idem.
unsafe impl Sync for Link {}

impl Link {
    /// `game`: o processo do jogo.
    pub fn open(game: u32) -> Result<Self> {
        let name = |what: &str| format!("Local\\ModBridge-imagem-{game}-{what}");
        let size = size_of::<Shared>();
        // SAFETY: o nome vive durante as chamadas; a memória nova vem zerada, que é um `Shared` válido.
        unsafe {
            let map = CreateFileMappingW(
                INVALID_HANDLE_VALUE,
                None,
                PAGE_READWRITE,
                0,
                size as u32,
                &HSTRING::from(name("memoria")),
            )?;
            let first = GetLastError() != ERROR_ALREADY_EXISTS;
            let view = MapViewOfFile(map, FILE_MAP_ALL_ACCESS, 0, 0, size);
            if view.Value.is_null() {
                let e = windows::core::Error::from_thread();
                let _ = CloseHandle(map);
                return Err(e);
            }
            Ok(Self {
                map,
                view,
                fresh: Bell::open(&name("novo"))?,
                first,
            })
        }
    }

    pub fn shared(&self) -> &Shared {
        // SAFETY: a memória tem o tamanho de `Shared` e vive com `self`.
        unsafe { &*self.view.Value.cast::<Shared>() }
    }
}

impl Drop for Link {
    fn drop(&mut self) {
        // SAFETY: nossos, soltos uma vez.
        unsafe {
            let _ = UnmapViewOfFile(self.view);
            let _ = CloseHandle(self.map);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn both_sides_see_the_same_and_take_turns() {
        // O tamanho não pode depender de 32 ou 64 bits.
        assert_eq!(size_of::<Scene>(), 80);
        assert_eq!(size_of::<Bone>(), 76);
        assert_eq!(size_of::<Slot>(), 24 + 8 + 80 + 4 + MOST_BONES * 76 + 4);
        assert_eq!(
            size_of::<Shared>(),
            64 + 8 * STEPS + SLOTS * size_of::<Slot>()
        );
        let id = std::process::id();
        let (game, host) = (Link::open(id).unwrap(), Link::open(id).unwrap());
        assert!(game.first && !host.first);
        let [mine, theirs] = [&game, &host].map(|l| &l.shared().slots[1]);
        assert!(mine.claim(FREE, WRITING));
        assert!(!theirs.claim(READY, READING));
        mine.set_scene(Scene {
            valid: 1,
            near: 0.5,
            ..Scene::default()
        });
        mine.pass(READY);
        game.fresh.ring();
        assert!(host.fresh.wait(0) && !host.fresh.wait(0));
        assert!(theirs.claim(READY, READING));
        assert_eq!(theirs.scene().near, 0.5);
        assert!(!mine.claim(FREE, WRITING));
    }

    #[test]
    fn the_clock_counts_milliseconds() {
        let from = now();
        std::thread::sleep(std::time::Duration::from_millis(20));
        let passed = ms(from, now());
        assert!((19.0..200.0).contains(&passed), "{passed}");
    }
}
