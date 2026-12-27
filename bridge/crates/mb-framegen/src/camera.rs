//! A câmera com que cada imagem foi feita, contada pelo próprio jogo ao Streamline 2.
//!
//! O jogo chama `slSetConstants(constantes, quadro, …)` ao montar cada quadro e `slPCLSetMarker(PresentStart, quadro)`
//! logo antes de mostrá-lo. Juntando os dois pelo `quadro`, sabemos no `Present` qual câmera está na imagem, sem
//! estimar atrasos. Só lemos: as chamadas seguem como o jogo as fez.
//!
//! Estruturas descritas a partir de `sl_consts.h`, `sl_struct.h` e `sl_pcl.h` do Streamline, (c) 2022-2023 NVIDIA
//! CORPORATION, MIT.

use std::ffi::{c_char, c_void};
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering::*};
use std::sync::{Mutex, MutexGuard, PoisonError};

use mb_loader::hooks::InlineHook;

use crate::library::{self, Missing, Original};

const FEATURE_PCL: u32 = 4;
const PRESENT_START: u32 = 4;
const KIND: [u32; 4] = [0xDCD3_5AD7, 0x4BAD_4E4A, 0xC4E0_0CA9, 0xFE3A_B29E];
/// Quadros guardados: bem mais do que um jogo tem em andamento.
const KEPT: usize = 8;

/// O começo de `sl::Constants`, igual em todas as versões conhecidas.
#[repr(C)]
#[derive(Clone, Copy)]
struct Constants {
    next: *const c_void,
    kind: [u32; 4],
    version: usize,
    matrices: [[f32; 16]; 5],
    jitter_scale_pinhole: [f32; 6],
    position: [f32; 3],
    up: [f32; 3],
    right: [f32; 3],
    forward: [f32; 3],
    near: f32,
    far: f32,
    fov: f32,
    aspect: f32,
    invalid_motion: f32,
    /// Profundidade invertida, câmera incluída nos vetores, vetores 3D, ...: 0 = não, 1 = sim, 2 = não disse.
    flags: [u8; 3],
}

const _: () = {
    assert!(std::mem::offset_of!(Constants, matrices) == 0x20);
    assert!(std::mem::offset_of!(Constants, position) == 0x178);
    assert!(std::mem::offset_of!(Constants, forward) == 0x19C);
    assert!(std::mem::offset_of!(Constants, fov) == 0x1B0);
    assert!(std::mem::offset_of!(Constants, flags) == 0x1BC);
};

/// Direções no mundo do jogo, de comprimento 1, e a projeção da câmera.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct FrameCamera {
    pub forward: [f32; 3],
    pub up: [f32; 3],
    /// Onde ela está, nas unidades do jogo. `None` = ele não disse.
    pub position: Option<[f32; 3]>,
    /// `cameraViewToClip`: vetor em linha, sem o tremor do DLSS.
    pub view_to_clip: [[f32; 4]; 4],
    /// `None` = o jogo não explicou os vetores de movimento.
    pub motion: Option<MotionScale>,
}

/// Como ler os vetores de movimento do quadro.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct MotionScale {
    /// Vetor vezes isto = quanto andar até o ponto na imagem anterior, em partes da imagem, para a direita e para baixo.
    pub scale: [f32; 2],
    /// O movimento da câmera está neles.
    pub with_camera: bool,
}

type Frames = ([Option<(usize, FrameCamera)>; KEPT], usize);
type GetFeatureFunction = unsafe extern "C" fn(u32, *const c_char, *mut *mut c_void) -> i32;
type SetConstants = unsafe extern "C" fn(*const Constants, *const c_void, *const c_void) -> i32;
type SetMarker = unsafe extern "C" fn(u32, *const c_void) -> i32;

static SET_CONSTANTS: Original = Original::new();
static SET_MARKER: Original = Original::new();
static WATCHING: AtomicBool = AtomicBool::new(false);
/// O número do quadro que o jogo está mostrando.
static PRESENTING: AtomicUsize = AtomicUsize::new(0);
/// Número do quadro e câmera, com a posição da próxima escrita.
static FRAMES: Mutex<Frames> = Mutex::new(([None; KEPT], 0));
static HOOKS: Mutex<Vec<InlineHook>> = Mutex::new(Vec::new());

/// `sl::FrameToken`: a tabela virtual vem antes dos campos comuns.
#[repr(C)]
struct Token {
    table: *const extern "C" fn(*const c_void) -> u32,
    next: *const c_void,
    kind: [u32; 4],
    version: usize,
}

const TOKEN: [u32; 4] = [0x830A_0F35, 0x4171_DB84, 0xB259_04A8, 0x189B_4906];

/// O número de um quadro, que não se repete. O Streamline reaproveita os endereços (no Cyberpunk, só dois): por eles, um
/// quadro sem a sua parte receberia a de outro. Se o quadro não disser o número, o endereço. 0 = nenhum.
///
/// # Safety
/// `frame` é o argumento de uma chamada do Streamline em andamento.
pub unsafe fn number_of(frame: *const c_void) -> usize {
    let address = frame as usize;
    if address < 0x1_0000 || !address.is_multiple_of(8) {
        return address;
    }
    // SAFETY: contrato desta função; o tipo é conferido antes de chamar a tabela, cuja única função é esta (sl_core_types.h).
    unsafe {
        let token = &*frame.cast::<Token>();
        if token.kind != TOKEN || token.table.is_null() {
            return address;
        }
        (*token.table)(frame) as usize + 1
    }
}

fn frames() -> MutexGuard<'static, Frames> {
    FRAMES.lock().unwrap_or_else(PoisonError::into_inner)
}

/// Começa a anotar a câmera de cada quadro. Os ganchos ficam depois da primeira vez, só repassando.
pub fn watch_cameras() -> Result<(), String> {
    let mut hooks = HOOKS.lock().unwrap_or_else(PoisonError::into_inner);
    if hooks.is_empty() {
        *hooks = install().map_err(|e| match e {
            Missing::Absent => "o jogo não usa o Streamline".to_string(),
            Missing::Idle => "o Streamline ainda não começou".to_string(),
            Missing::Reason(r) | Missing::Refused(r) => r,
        })?;
    }
    PRESENTING.store(0, Release);
    *frames() = ([None; KEPT], 0);
    WATCHING.store(true, Release);
    Ok(())
}

pub fn stop_watching_cameras() {
    WATCHING.store(false, Release);
}

/// A câmera da imagem que o jogo está mostrando. Chame dentro do `Present` dele.
pub fn presenting_camera() -> Option<FrameCamera> {
    if !WATCHING.load(Acquire) {
        return None;
    }
    let frame = PRESENTING.load(Acquire);
    let (kept, next) = &*frames();
    (1..=KEPT)
        .filter_map(|back| kept[(next + KEPT - back) % KEPT])
        .find(|(f, _)| *f == frame && frame != 0)
        .map(|(_, camera)| camera)
}

/// A câmera de um quadro pelo número, se o jogo já a disse.
pub fn camera_of(frame: usize) -> Option<FrameCamera> {
    let (kept, next) = &*frames();
    (1..=KEPT)
        .filter_map(|back| kept[(next + KEPT - back) % KEPT])
        .find(|(f, _)| *f == frame)
        .map(|(_, camera)| camera)
}

/// O número ([`number_of`]) do quadro que o jogo está mostrando. Chame dentro do `Present` dele.
pub fn presenting_frame() -> Option<usize> {
    let frame = PRESENTING.load(Acquire);
    (WATCHING.load(Acquire) && frame != 0).then_some(frame)
}

fn install() -> Result<Vec<InlineHook>, Missing> {
    let streamline = library::loaded("sl.interposer.dll")?;
    let constants = streamline.function(c"slSetConstants")?;
    let get = streamline.function(c"slGetFeatureFunction")?;
    // SAFETY: função exportada pelo Streamline 2 com esta assinatura; é segura entre threads (sl_core_api.h).
    let marker = unsafe {
        let get = std::mem::transmute::<usize, GetFeatureFunction>(get);
        let mut function = std::ptr::null_mut();
        match get(FEATURE_PCL, c"slPCLSetMarker".as_ptr(), &mut function) {
            0 if !function.is_null() => function as usize,
            code => {
                return Err(Missing::Reason(format!(
                    "o Streamline não marca os quadros (código {code})"
                )));
            }
        }
    };
    // SAFETY: funções do Streamline, com as assinaturas dos desvios. Ele só solta os plugins quando o jogo fecha.
    // Se a segunda falhar, soltar a primeira remove o gancho dela.
    unsafe {
        let first = library::install(
            constants,
            set_constants as *const () as usize,
            &SET_CONSTANTS,
        )?;
        let second = library::install(marker, set_marker as *const () as usize, &SET_MARKER)?;
        Ok(vec![first, second])
    }
}

#[cfg(test)]
pub(crate) static FAKE: std::sync::OnceLock<usize> = std::sync::OnceLock::new();

/// `slSetConstants` sem o desvio, se ele está instalado.
pub(crate) fn original_set_constants() -> Option<usize> {
    #[cfg(test)]
    if let Some(f) = FAKE.get() {
        return Some(*f);
    }
    let hooked = !HOOKS
        .try_lock()
        .map_or_else(|_| false, |h| h.is_empty());
    // SAFETY: preenchida antes de o gancho existir.
    hooked.then(|| unsafe { SET_CONSTANTS.get::<usize>() })
}

fn unit(v: [f32; 3]) -> bool {
    (v.iter().map(|c| c * c).sum::<f32>() - 1.0).abs() < 0.01
}

/// # Safety
/// `values` é nulo ou aponta para o argumento de um `slSetConstants`.
unsafe fn read(values: *const Constants) -> Option<FrameCamera> {
    // SAFETY: garantido por quem chama; o tipo é conferido antes do resto.
    unsafe {
        if values.is_null() || (*values).kind != KIND {
            return None;
        }
        let camera = FrameCamera {
            forward: (*values).forward,
            up: (*values).up,
            position: Some((*values).position)
                .filter(|p| p.iter().all(|v| v.is_finite()) && *p != [0.0; 3]),
            view_to_clip: std::array::from_fn(|r| {
                std::array::from_fn(|c| (*values).matrices[0][4 * r + c])
            }),
            motion: {
                let [_, _, x, y, ..] = (*values).jitter_scale_pinhole;
                let [_, with_camera, three_d] = (*values).flags;
                let known = [x, y].iter().all(|s| s.is_finite() && *s != 0.0) && three_d != 1;
                known.then_some(MotionScale {
                    scale: [x, y],
                    with_camera: with_camera == 1,
                })
            },
        };
        (unit(camera.forward) && unit(camera.up)).then_some(camera)
    }
}

unsafe extern "C" fn set_constants(
    values: *const Constants,
    frame: *const c_void,
    viewport: *const c_void,
) -> i32 {
    if WATCHING.load(Acquire)
        // SAFETY: argumento do jogo para esta função.
        && let Some(camera) = unsafe { read(values) }
    {
        // SAFETY: argumento do jogo para esta função.
        let number = unsafe { number_of(frame) };
        let (kept, next) = &mut *frames();
        kept[*next] = Some((number, camera));
        *next = (*next + 1) % KEPT;
    }
    // SAFETY: argumentos do jogo para esta função.
    let changed = unsafe { crate::per_eye::on_constants(values.cast(), frame, viewport) };
    let values = changed.as_ref().map_or(values, |c| (&raw const *c).cast());
    // SAFETY: o desvio só roda depois de `install`; argumentos do jogo, ou uma cópia completa deles.
    unsafe { SET_CONSTANTS.get::<SetConstants>()(values, frame, viewport) }
}

unsafe extern "C" fn set_marker(marker: u32, frame: *const c_void) -> i32 {
    if marker == PRESENT_START {
        // SAFETY: argumento do jogo para esta função.
        PRESENTING.store(unsafe { number_of(frame) }, Release);
    }
    // SAFETY: como acima.
    unsafe { SET_MARKER.get::<SetMarker>()(marker, frame) }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn constants(forward: [f32; 3]) -> Constants {
        // SAFETY: só números e um ponteiro: tudo zero é válido.
        let mut c: Constants = unsafe { std::mem::zeroed() };
        (c.kind, c.version) = (KIND, 2);
        (c.forward, c.up) = (forward, [0.0, 0.0, 1.0]);
        c
    }

    #[test]
    fn tipo_escrito_como_no_cabecalho() {
        // {0xdcd35ad7, 0x4e4a, 0x4bad, {0xa9, 0x0c, 0xe0, 0xc4, 0x9e, 0xb2, 0x3a, 0xfe}}
        let bytes = KIND.map(u32::to_le_bytes).concat();
        assert_eq!(bytes[..4], 0xDCD3_5AD7u32.to_le_bytes());
        assert_eq!(bytes[4..6], 0x4E4Au16.to_le_bytes());
        assert_eq!(bytes[6..8], 0x4BADu16.to_le_bytes());
        assert_eq!(bytes[8..], [0xA9, 0x0C, 0xE0, 0xC4, 0x9E, 0xB2, 0x3A, 0xFE]);
    }

    #[test]
    fn le_so_o_que_faz_sentido() {
        // SAFETY: estruturas válidas ou nulo.
        unsafe {
            assert_eq!(read(std::ptr::null()), None);
            assert_eq!(
                read(&constants([0.0, 1.0, 0.0])).unwrap().forward,
                [0.0, 1.0, 0.0]
            );
            assert_eq!(read(&constants([0.0, 1.0, 0.0])).unwrap().position, None);
            let mut placed = constants([0.0, 1.0, 0.0]);
            placed.position = [1.0, -2.0, 3.0];
            assert_eq!(read(&placed).unwrap().position, Some([1.0, -2.0, 3.0]));
            assert_eq!(read(&constants([0.0, 0.0, 0.0])), None);
            assert_eq!(read(&constants([f32::NAN, 1.0, 0.0])), None);
            let mut other = constants([0.0, 1.0, 0.0]);
            other.kind[0] = 1;
            assert_eq!(read(&other), None);
        }
    }

    #[test]
    fn le_a_escala_dos_vetores() {
        let mut c = constants([0.0, 1.0, 0.0]);
        // SAFETY: estrutura válida.
        let motion = |c: &Constants| unsafe { read(c) }.unwrap().motion;
        assert_eq!(motion(&c), None);
        c.jitter_scale_pinhole = [9.0, 9.0, 0.5, -0.5, 9.0, 9.0];
        c.flags = [1, 1, 0];
        let scale = [0.5, -0.5];
        let with_camera = true;
        assert_eq!(motion(&c), Some(MotionScale { scale, with_camera }));
        c.flags[2] = 1;
        assert_eq!(motion(&c), None);
    }

    #[test]
    fn acha_a_camera_do_quadro_mostrado_e_nao_a_mais_nova() {
        WATCHING.store(true, Release);
        let camera = |x: f32| FrameCamera {
            forward: [x, 0.0, 0.0],
            up: [0.0, 0.0, 1.0],
            position: None,
            view_to_clip: [[x; 4]; 4],
            motion: None,
        };
        let put = |frame, x| {
            let (kept, next) = &mut *frames();
            kept[*next] = Some((frame, camera(x)));
            *next = (*next + 1) % KEPT;
        };
        (0..20).for_each(|i| put(100 + i % 4, i as f32));
        PRESENTING.store(102, Release);
        // O endereço 102 foi usado em 2, 6, 10, 14 e 18: vale o último uso.
        assert_eq!(presenting_camera(), Some(camera(18.0)));
        assert_eq!(presenting_frame(), Some(102));
        PRESENTING.store(0, Release);
        assert_eq!(presenting_camera(), None);
        stop_watching_cameras();
        PRESENTING.store(102, Release);
        assert_eq!(presenting_camera(), None);
    }
}
