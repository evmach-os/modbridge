//! Runtime OpenXR falso, na interface C. Só o que o `mb-vr` usa, conferindo cada chamada.

use std::collections::{BTreeMap, VecDeque};
use std::ffi::{CStr, c_char};
use std::sync::{Mutex, MutexGuard};

use mb_vr::View;
use mb_vr::body::{BodyInput, joint, tracker};
use mb_vr::fake::quest3_fov;
use mb_vr::math::{Fov, Pose, Quat, Vec3};
use openxr::sys::{self, Handle, Result as R};
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::core::Interface;

#[derive(Debug, Clone, Copy, PartialEq)]
pub enum Objeto {
    Instancia,
    Sessao,
    Swapchain,
    Espaco,
    Conjunto,
    Acao,
    Corpo,
}

struct Cadeia {
    imagens: Vec<ID3D12Resource>,
    pegas: usize,
    /// Pega, e já esperada?
    na_mao: Option<bool>,
    soltas: usize,
    tamanho: (u32, u32),
}

#[derive(Clone, Copy)]
enum Espaco {
    /// Local e palco têm a mesma origem aqui.
    Fixo(Pose),
    Cabeca,
    Mao(usize),
    Rastreador(usize),
}

#[derive(Default)]
pub struct Estado {
    pub sem_headset: bool,
    pub perder_sessao: bool,
    pub espera_estoura: bool,
    /// Oferece a camada curva.
    pub cilindro: bool,
    /// Oferece o corpo pelo headset: só o tronco, ou com as pernas (`true`).
    pub corpo: Option<bool>,
    /// Aceita a extensão do corpo, mas este headset não o vê.
    pub corpo_sem_suporte: bool,
    /// Oferece os rastreadores do SteamVR.
    pub rastreadores: bool,
    /// Oferece o corpo e recusa a conexão que o pede.
    pub recusa_o_corpo: bool,
    /// Qualidade pedida para o corpo.
    pub fidelidade: Option<sys::BodyTrackingFidelityMETA>,
    juntas: u32,
    /// Headset fora da cabeça: `should_render` falso.
    pub sem_render: bool,
    /// `xrWaitFrame` não volta enquanto estiver ligado.
    pub espera_presa: bool,
    /// A sessão está parada ali agora: tudo o que ela ia enviar para a GPU já foi.
    pub parada: bool,
    /// A fila que a sessão deu ao runtime.
    pub fila: Option<ID3D12CommandQueue>,
    /// Duração do `xrWaitFrame`. Zero = na hora.
    pub periodo: std::time::Duration,
    pub violacoes: Vec<String>,
    pub vivos: BTreeMap<u64, Objeto>,
    pub camadas: u32,
    /// Largura, altura e modo do último quad.
    pub quad: Option<(f32, f32, sys::CompositionLayerFlags)>,
    /// Raio, ângulo e proporção do último cilindro.
    pub curva: Option<(f32, f32, f32)>,
    /// Centro do último quad ou cilindro, já fora do espaço do jogo.
    pub pose_da_camada: Option<Pose>,
    /// Os dois olhos, se o último quadro com imagem tinha uma projeção. Poses já fora do espaço do jogo.
    pub olhos: Option<[View; 2]>,
    pub quadros: u32,
    /// Nenhum botão apertado. Sem isto, todos os da esquerda estão.
    pub soltos: bool,
    /// Um quad por cima da primeira camada: tamanho em metros e o centro, já fora do espaço do jogo.
    pub por_cima: Option<(f32, f32, Pose)>,
    imagem_por_cima: Option<u64>,
    ultima: Option<u64>,
    imagens_dos_olhos: Option<[u64; 2]>,
    pub quadros_com_camada: u32,
    pub vibracoes: Vec<(String, i64, f32)>,

    luid: (u32, i32),
    proximo: u64,
    device: Option<ID3D12Device>,
    cadeias: BTreeMap<u64, Cadeia>,
    espacos: BTreeMap<u64, Espaco>,
    acoes: BTreeMap<u64, String>,
    caminhos: Vec<String>,
    eventos: VecDeque<(u64, sys::SessionState)>,
    ligacoes: BTreeMap<String, usize>,
    anexado: bool,
    rodando: bool,
    saindo: bool,
    esperou: bool,
    no_quadro: bool,
    sincronizou: bool,
    pub tempo: i64,
}

static ESTADO: Mutex<Option<Estado>> = Mutex::new(None);

pub struct Guarda(MutexGuard<'static, Option<Estado>>);

impl std::ops::Deref for Guarda {
    type Target = Estado;
    fn deref(&self) -> &Estado {
        self.0.as_ref().unwrap()
    }
}

impl std::ops::DerefMut for Guarda {
    fn deref_mut(&mut self) -> &mut Estado {
        self.0.get_or_insert_with(Estado::default)
    }
}

pub fn estado() -> Guarda {
    let mut g = ESTADO.lock().unwrap_or_else(|e| e.into_inner());
    g.get_or_insert_with(Estado::default);
    Guarda(g)
}

/// Espera a GPU terminar o que a sessão já enviou, como um runtime faz antes de usar a imagem.
pub fn esperar_a_fila() -> windows::core::Result<()> {
    let (device, fila) = {
        let e = estado();
        (e.device.clone(), e.fila.clone())
    };
    let Some((device, fila)) = device.zip(fila) else {
        return Ok(());
    };
    // SAFETY: device e fila vivos; sem evento, a espera bloqueia até o valor chegar.
    unsafe {
        let fence: ID3D12Fence = device.CreateFence(0, D3D12_FENCE_FLAG_NONE)?;
        fila.Signal(&fence, 1)?;
        // Com limite: a GPU por software às vezes para de vez com a máquina cheia.
        for _ in 0..20_000 {
            if fence.GetCompletedValue() >= 1 {
                return Ok(());
            }
            std::thread::sleep(std::time::Duration::from_millis(1));
        }
    }
    Err(windows::core::Error::new(
        windows::Win32::Foundation::E_FAIL,
        "a GPU parou",
    ))
}

pub fn zerar(luid: (u32, i32)) {
    *estado() = Estado {
        luid,
        proximo: 100,
        tempo: 1_000_000_000,
        ..Default::default()
    };
}

/// A imagem da última camada quad ou cilindro, como o compositor a pegaria.
pub fn ultima_imagem() -> Option<(ID3D12Resource, (u32, u32))> {
    let e = estado();
    let c = e.cadeias.get(&e.ultima?)?;
    Some((c.imagens[(c.pegas - 1) % 3].clone(), c.tamanho))
}

/// A imagem do que está por cima do jogo.
pub fn imagem_por_cima() -> Option<(ID3D12Resource, (u32, u32))> {
    let e = estado();
    e.por_cima?;
    let c = e.cadeias.get(&e.imagem_por_cima?)?;
    Some((c.imagens[(c.pegas - 1) % 3].clone(), c.tamanho))
}

/// A imagem de um olho (0 = esquerdo) na última projeção.
pub fn imagem_do_olho(olho: usize) -> Option<(ID3D12Resource, (u32, u32))> {
    let e = estado();
    let c = e.cadeias.get(&e.imagens_dos_olhos?[olho])?;
    Some((c.imagens[(c.pegas - 1) % 3].clone(), c.tamanho))
}

/// Enfileira um estado para a sessão aberta, como o runtime faria.
pub fn avisar(estado_novo: sys::SessionState) {
    let mut e = estado();
    let sessao = e
        .vivos
        .iter()
        .find(|(_, o)| **o == Objeto::Sessao)
        .map(|(id, _)| *id);
    if let Some(id) = sessao {
        e.eventos.push_back((id, estado_novo));
    }
}

/// Onde está cada mão. `None` = à frente da cabeça.
pub static MAOS: Mutex<[Option<Pose>; 2]> = Mutex::new([None; 2]);

/// O corpo que o headset e os rastreadores veem, no espaço de [`CABECA`].
pub static CORPO: Mutex<Corpo> = Mutex::new(Corpo {
    pontos: BodyInput {
        joints: [None; joint::COUNT],
        trackers: [None; tracker::COUNT],
    },
    ativo: true,
    confianca: 1.0,
    medida: 1,
});

#[derive(Clone, Copy)]
pub struct Corpo {
    pub pontos: BodyInput,
    pub ativo: bool,
    pub confianca: f32,
    /// `XrBodyTrackingCalibrationStateMETA`: 1 = vale, 2 = medindo, 3 = não vale.
    pub medida: i32,
}

pub fn corpo() -> MutexGuard<'static, Corpo> {
    CORPO.lock().unwrap_or_else(|e| e.into_inner())
}

/// Onde cada ponto fica na lista do OpenXR.
fn junta(ponto: usize) -> usize {
    use sys::FullBodyJointMETA as J;
    let j = [
        J::HIPS,
        J::NECK,
        J::LEFT_ARM_UPPER,
        J::RIGHT_ARM_UPPER,
        J::LEFT_ARM_LOWER,
        J::RIGHT_ARM_LOWER,
        J::LEFT_HAND_WRIST,
        J::RIGHT_HAND_WRIST,
        J::LEFT_UPPER_LEG,
        J::RIGHT_UPPER_LEG,
        J::LEFT_LOWER_LEG,
        J::RIGHT_LOWER_LEG,
        J::LEFT_FOOT_ANKLE,
        J::RIGHT_FOOT_ANKLE,
        J::LEFT_FOOT_BALL,
        J::RIGHT_FOOT_BALL,
    ];
    j[ponto].into_raw() as usize
}

const PAPEIS: [&str; tracker::COUNT] = [
    "waist",
    "chest",
    "left_elbow",
    "right_elbow",
    "left_knee",
    "right_knee",
    "left_foot",
    "right_foot",
];

/// Quanto cada mão anda (m/s) e gira (rad/s, em volta do eixo). `None` = (1, 2, 3) e sem giro.
pub static RAPIDEZ: Mutex<[Option<(Vec3, Vec3)>; 2]> = Mutex::new([None; 2]);

/// Troca a pose da cabeça e o tamanho recomendado de cada olho. Só o headset simulado usa.
pub static CABECA: Mutex<Option<Pose>> = Mutex::new(None);
pub static TAMANHO: Mutex<(u32, u32)> = Mutex::new((320, 352));

fn cabeca() -> Pose {
    let trocada = *CABECA.lock().unwrap_or_else(|e| e.into_inner());
    trocada.unwrap_or(Pose::new(Vec3::new(1.0, 1.5, 2.0), Quat::from_yaw(0.8)))
}

impl Estado {
    fn exigir(&mut self, ok: bool, o_que: &str) {
        if !ok {
            self.violacoes.push(o_que.into());
        }
    }

    fn criar(&mut self, o: Objeto) -> u64 {
        self.proximo += 1;
        self.vivos.insert(self.proximo, o);
        self.proximo
    }

    fn destruir(&mut self, id: u64, o: Objeto) {
        let certo = self.vivos.remove(&id) == Some(o);
        self.exigir(certo, &format!("destruiu {o:?} que não existe"));
        let filhos: &[Objeto] = match o {
            Objeto::Instancia => &[Objeto::Sessao, Objeto::Conjunto, Objeto::Acao],
            Objeto::Sessao => &[Objeto::Swapchain, Objeto::Espaco, Objeto::Corpo],
            Objeto::Conjunto => &[Objeto::Acao],
            _ => &[],
        };
        let sobrou = self.vivos.values().any(|v| filhos.contains(v));
        self.exigir(
            !sobrou,
            &format!("destruiu {o:?} antes do que depende dele"),
        );
    }

    fn caminho(&mut self, p: sys::Path) -> String {
        let i = p.into_raw() as usize;
        let achou = self.caminhos.get(i.wrapping_sub(1)).cloned();
        self.exigir(achou.is_some(), "caminho inválido");
        achou.unwrap_or_default()
    }

    /// Os nomes das extensões, na ordem em que o runtime os diz.
    fn extensoes(&self) -> Vec<&'static str> {
        let mut nomes = vec!["XR_KHR_D3D12_enable"];
        if self.cilindro {
            nomes.push("XR_KHR_composition_layer_cylinder");
        }
        if let Some(pernas) = self.corpo {
            nomes.push("XR_FB_body_tracking");
            if pernas {
                nomes.extend([
                    "XR_META_body_tracking_full_body",
                    "XR_META_body_tracking_fidelity",
                    "XR_META_body_tracking_calibration",
                ]);
            }
        }
        if self.rastreadores {
            nomes.push("XR_HTCX_vive_tracker_interaction");
        }
        nomes
    }

    fn mao(&mut self, p: sys::Path) -> usize {
        match self.caminho(p).as_str() {
            "/user/hand/left" => 0,
            "/user/hand/right" => 1,
            outro => {
                let m = format!("não é mão: {outro}");
                self.exigir(false, &m);
                0
            }
        }
    }

    fn pose(&self, e: Espaco) -> Pose {
        match e {
            Espaco::Fixo(p) => p,
            Espaco::Cabeca => cabeca(),
            Espaco::Mao(i) => {
                if let Some(p) = MAOS.lock().unwrap_or_else(|e| e.into_inner())[i] {
                    return p;
                }
                let x = [-0.2, 0.2][i];
                cabeca() * Pose::new(Vec3::new(x, 0.0, -0.4), Quat::IDENTITY)
            }
            Espaco::Rastreador(i) => corpo().pontos.trackers[i].unwrap_or(Pose::IDENTITY),
        }
    }

    fn espaco(&mut self, s: sys::Space) -> Espaco {
        let e = self.espacos.get(&s.into_raw()).copied();
        self.exigir(e.is_some(), "espaço que não existe");
        e.unwrap_or(Espaco::Fixo(Pose::IDENTITY))
    }
}

impl Estado {
    /// Nome da ação e mão de uma leitura.
    pub fn acao(&mut self, info: &sys::ActionStateGetInfo) -> (String, usize) {
        let nome = self.acoes.get(&info.action.into_raw()).cloned();
        self.exigir(nome.is_some(), "ação que não existe");
        (nome.unwrap_or_default(), self.mao(info.subaction_path))
    }
}

fn de_xr(p: sys::Posef) -> Pose {
    let (o, v) = (p.orientation, p.position);
    Pose::new(Vec3::new(v.x, v.y, v.z), Quat::new(o.x, o.y, o.z, o.w))
}

fn para_xr(p: Pose) -> sys::Posef {
    let (o, v) = (p.rotation, p.position);
    sys::Posef {
        orientation: sys::Quaternionf {
            x: o.x,
            y: o.y,
            z: o.z,
            w: o.w,
        },
        position: sys::Vector3f {
            x: v.x,
            y: v.y,
            z: v.z,
        },
    }
}

/// Lista no estilo do OpenXR: primeiro o tamanho, depois os itens.
///
/// # Safety
/// `quantos` e `saida` seguem a regra das funções de lista do OpenXR.
unsafe fn listar<T>(itens: Vec<T>, cabem: u32, quantos: *mut u32, saida: *mut T) -> R {
    // SAFETY: `quantos` é obrigatório; `saida` tem `cabem` lugares.
    unsafe {
        *quantos = itens.len() as u32;
        if cabem == 0 {
            return R::SUCCESS;
        }
        if (cabem as usize) < itens.len() {
            return R::ERROR_SIZE_INSUFFICIENT;
        }
        for (i, item) in itens.into_iter().enumerate() {
            saida.add(i).write(item);
        }
    }
    R::SUCCESS
}

/// # Safety
/// `s` é um texto C.
unsafe fn texto(s: *const c_char) -> String {
    // SAFETY: garantido por quem chama.
    unsafe { CStr::from_ptr(s) }.to_string_lossy().into_owned()
}

fn copiar(destino: &mut [c_char], origem: &str) {
    for (d, o) in destino.iter_mut().zip(origem.bytes().chain([0])) {
        *d = o as c_char;
    }
}

// Botões que a especificação aceita em cada perfil (sem a mão).
const TOUCH: &[&str] = &[
    "input/squeeze/value",
    "input/trigger/value",
    "input/trigger/touch",
    "input/thumbstick",
    "input/thumbstick/click",
    "input/thumbstick/touch",
    "input/thumbrest/touch",
    "input/grip/pose",
    "input/aim/pose",
    "output/haptic",
];
const TOUCH_ESQUERDA: &[&str] = &[
    "input/x/click",
    "input/x/touch",
    "input/y/click",
    "input/y/touch",
    "input/menu/click",
];
const TOUCH_DIREITA: &[&str] = &[
    "input/a/click",
    "input/a/touch",
    "input/b/click",
    "input/b/touch",
];
const SIMPLES: &[&str] = &[
    "input/select/click",
    "input/menu/click",
    "input/grip/pose",
    "input/aim/pose",
    "output/haptic",
];

/// Declara as funções C e a tabela que o `xrGetInstanceProcAddr` consulta. Todas têm os mesmos
/// requisitos: ponteiros válidos, como a especificação do OpenXR pede.
macro_rules! funcoes {
    ($($nome:literal $f:ident ($($a:ident : $t:ty),*) $corpo:block)*) => {
        $(
            // SAFETY: (de toda função deste bloco) os ponteiros vêm do `mb-vr`, vivos durante
            // a chamada e com o tipo que o OpenXR define.
            #[allow(unused_unsafe)]
            unsafe extern "system" fn $f($($a: $t),*) -> R { unsafe { $corpo } }
        )*
        fn procurar(nome: &str) -> Option<sys::pfn::VoidFunction> {
            match nome {
                $(
                    // SAFETY: quem chama converte de volta para o tipo da função com este nome.
                    $nome => Some(unsafe {
                        std::mem::transmute::<*const (), sys::pfn::VoidFunction>($f as *const ())
                    }),
                )*
                _ => None,
            }
        }
    };
}

unsafe extern "system" fn sem_suporte() -> R {
    estado()
        .violacoes
        .push("função que o runtime falso não tem".into());
    R::ERROR_FUNCTION_UNSUPPORTED
}

pub unsafe extern "system" fn get_proc(
    _: sys::Instance,
    nome: *const c_char,
    saida: *mut Option<sys::pfn::VoidFunction>,
) -> R {
    // SAFETY: ponteiros da especificação. A função sem suporte não lê os argumentos, e no x64
    // quem chama é que limpa a pilha.
    unsafe {
        let nada =
            std::mem::transmute::<*const (), sys::pfn::VoidFunction>(sem_suporte as *const ());
        *saida = Some(procurar(&texto(nome)).unwrap_or(nada));
    }
    R::SUCCESS
}

funcoes! {
"xrEnumerateInstanceExtensionProperties" extensoes(
    _camada: *const c_char, cabem: u32, quantos: *mut u32, saida: *mut sys::ExtensionProperties
) {
    let nomes = estado().extensoes();
    *quantos = nomes.len() as u32;
    if cabem as usize >= nomes.len() {
        for (i, nome) in nomes.iter().enumerate() {
            copiar(&mut (*saida.add(i)).extension_name, nome);
            (*saida.add(i)).extension_version = 1;
        }
    }
    R::SUCCESS
}
"xrCreateInstance" criar_instancia(i: *const sys::InstanceCreateInfo, saida: *mut sys::Instance) {
    let mut e = estado();
    let nomes = std::slice::from_raw_parts((*i).enabled_extension_names, (*i).enabled_extension_count as usize);
    let nomes: Vec<String> = nomes.iter().map(|n| texto(*n)).collect();
    let corpo = nomes.iter().any(|n| n.contains("body_tracking") || n.contains("tracker"));
    if e.recusa_o_corpo && corpo {
        return R::ERROR_RUNTIME_FAILURE;
    }
    let mut pede = e.extensoes();
    if e.recusa_o_corpo {
        pede.retain(|n| n.contains("KHR"));
    }
    let ok = nomes.len() == pede.len() && pede.iter().all(|p| nomes.iter().any(|n| n == p));
    e.exigir(ok, "extensões pedidas");
    *saida = sys::Instance::from_raw(e.criar(Objeto::Instancia));
    R::SUCCESS
}
"xrDestroyInstance" destruir_instancia(i: sys::Instance) {
    estado().destruir(i.into_raw(), Objeto::Instancia);
    R::SUCCESS
}
"xrGetInstanceProperties" propriedades(_i: sys::Instance, p: *mut sys::InstanceProperties) {
    copiar(&mut (*p).runtime_name, "Runtime C");
    (*p).runtime_version = sys::Version::new(1, 2, 3);
    R::SUCCESS
}
"xrGetSystem" sistema(_i: sys::Instance, _g: *const sys::SystemGetInfo, saida: *mut sys::SystemId) {
    if estado().sem_headset {
        return R::ERROR_FORM_FACTOR_UNAVAILABLE;
    }
    *saida = sys::SystemId::from_raw(1);
    R::SUCCESS
}
"xrGetSystemProperties" do_sistema(_i: sys::Instance, _s: sys::SystemId, p: *mut sys::SystemProperties) {
    copiar(&mut (*p).system_name, "Headset C");
    let mut e = estado();
    let sim = !e.corpo_sem_suporte;
    let mut n = (*p).next.cast::<sys::BaseOutStructure>();
    while !n.is_null() {
        match (*n).ty {
            sys::SystemBodyTrackingPropertiesFB::TYPE => {
                let ok = e.corpo.is_some();
                e.exigir(ok, "corpo sem a extensão");
                (*n.cast::<sys::SystemBodyTrackingPropertiesFB>()).supports_body_tracking = sim.into();
            }
            sys::SystemPropertiesBodyTrackingFullBodyMETA::TYPE => {
                let ok = e.corpo == Some(true);
                e.exigir(ok, "pernas sem a extensão");
                (*n.cast::<sys::SystemPropertiesBodyTrackingFullBodyMETA>()).supports_full_body_tracking = sim.into();
            }
            _ => e.exigir(false, "propriedade desconhecida"),
        }
        n = (*n).next.cast();
    }
    R::SUCCESS
}
"xrEnumerateViewConfigurations" configuracoes(
    _i: sys::Instance, _s: sys::SystemId, cabem: u32, quantos: *mut u32, saida: *mut sys::ViewConfigurationType
) {
    listar(vec![sys::ViewConfigurationType::PRIMARY_STEREO], cabem, quantos, saida)
}
"xrEnumerateViewConfigurationViews" tamanhos(
    _i: sys::Instance, _s: sys::SystemId, _t: sys::ViewConfigurationType,
    cabem: u32, quantos: *mut u32, saida: *mut sys::ViewConfigurationView
) {
    let (largura, altura) = *TAMANHO.lock().unwrap_or_else(|e| e.into_inner());
    let v = sys::ViewConfigurationView {
        ty: sys::ViewConfigurationView::TYPE,
        next: std::ptr::null_mut(),
        recommended_image_rect_width: largura,
        max_image_rect_width: 4096,
        recommended_image_rect_height: altura,
        max_image_rect_height: 4096,
        recommended_swapchain_sample_count: 1,
        max_swapchain_sample_count: 1,
    };
    listar(vec![v, v], cabem, quantos, saida)
}
"xrEnumerateEnvironmentBlendModes" misturas(
    _i: sys::Instance, _s: sys::SystemId, _t: sys::ViewConfigurationType,
    cabem: u32, quantos: *mut u32, saida: *mut sys::EnvironmentBlendMode
) {
    listar(vec![sys::EnvironmentBlendMode::OPAQUE], cabem, quantos, saida)
}
"xrGetD3D12GraphicsRequirementsKHR" requisitos(
    _i: sys::Instance, _s: sys::SystemId, r: *mut sys::GraphicsRequirementsD3D12KHR
) {
    let (baixo, alto) = estado().luid;
    (*r).adapter_luid.LowPart = baixo;
    (*r).adapter_luid.HighPart = alto;
    (*r).min_feature_level = 0xb000;
    R::SUCCESS
}
"xrStringToPath" para_caminho(_i: sys::Instance, s: *const c_char, saida: *mut sys::Path) {
    let mut e = estado();
    let s = texto(s);
    let i = e.caminhos.iter().position(|c| *c == s).unwrap_or_else(|| {
        e.caminhos.push(s);
        e.caminhos.len() - 1
    });
    *saida = sys::Path::from_raw(i as u64 + 1);
    R::SUCCESS
}
"xrPathToString" de_caminho(
    _i: sys::Instance, p: sys::Path, cabem: u32, quantos: *mut u32, saida: *mut c_char
) {
    let s = estado().caminho(p);
    listar(s.bytes().chain([0]).map(|b| b as c_char).collect(), cabem, quantos, saida)
}
"xrCreateSession" criar_sessao(_i: sys::Instance, c: *const sys::SessionCreateInfo, saida: *mut sys::Session) {
    let mut e = estado();
    let b = (*c).next.cast::<sys::GraphicsBindingD3D12KHR>();
    e.exigir((*b).ty == sys::GraphicsBindingD3D12KHR::TYPE, "ligação do D3D12");
    e.exigir(!(*b).queue.is_null(), "fila do D3D12");
    e.device = ID3D12Device::from_raw_borrowed(&(*b).device).cloned();
    e.fila = ID3D12CommandQueue::from_raw_borrowed(&(*b).queue).cloned();
    let id = e.criar(Objeto::Sessao);
    e.anexado = false;
    e.saindo = false;
    e.rodando = false;
    e.esperou = false;
    e.no_quadro = false;
    e.eventos.push_back((id, sys::SessionState::IDLE));
    e.eventos.push_back((id, sys::SessionState::READY));
    *saida = sys::Session::from_raw(id);
    R::SUCCESS
}
"xrDestroySession" destruir_sessao(s: sys::Session) {
    let mut e = estado();
    e.destruir(s.into_raw(), Objeto::Sessao);
    e.eventos.clear();
    e.fila = None;
    e.device = None;
    R::SUCCESS
}
"xrPollEvent" evento(_i: sys::Instance, b: *mut sys::EventDataBuffer) {
    let Some((id, state)) = estado().eventos.pop_front() else {
        return R::EVENT_UNAVAILABLE;
    };
    b.cast::<sys::EventDataSessionStateChanged>().write(sys::EventDataSessionStateChanged {
        ty: sys::EventDataSessionStateChanged::TYPE,
        next: std::ptr::null(),
        session: sys::Session::from_raw(id),
        state,
        time: sys::Time::from_nanos(0),
    });
    R::SUCCESS
}
"xrBeginSession" comecar(s: sys::Session, _b: *const sys::SessionBeginInfo) {
    let mut e = estado();
    let ok = !e.rodando;
    e.exigir(ok, "xrBeginSession repetido");
    e.rodando = true;
    for x in [sys::SessionState::SYNCHRONIZED, sys::SessionState::VISIBLE, sys::SessionState::FOCUSED] {
        e.eventos.push_back((s.into_raw(), x));
    }
    R::SUCCESS
}
"xrRequestExitSession" pedir_saida(s: sys::Session) {
    let mut e = estado();
    e.saindo = true;
    e.eventos.push_back((s.into_raw(), sys::SessionState::STOPPING));
    R::SUCCESS
}
"xrEndSession" terminar(s: sys::Session) {
    let mut e = estado();
    let ok = e.rodando && !e.no_quadro;
    e.exigir(ok, "xrEndSession fora de hora");
    e.rodando = false;
    e.eventos.push_back((s.into_raw(), sys::SessionState::IDLE));
    if e.saindo {
        e.eventos.push_back((s.into_raw(), sys::SessionState::EXITING));
    }
    R::SUCCESS
}
"xrEnumerateReferenceSpaces" bases(
    _s: sys::Session, cabem: u32, quantos: *mut u32, saida: *mut sys::ReferenceSpaceType
) {
    use sys::ReferenceSpaceType as T;
    listar(vec![T::VIEW, T::LOCAL, T::STAGE], cabem, quantos, saida)
}
"xrCreateReferenceSpace" criar_base(
    _s: sys::Session, c: *const sys::ReferenceSpaceCreateInfo, saida: *mut sys::Space
) {
    let mut e = estado();
    let p = de_xr((*c).pose_in_reference_space);
    let q = p.rotation;
    let norma = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
    e.exigir((norma - 1.0).abs() < 0.01, "rotação não unitária");
    let id = e.criar(Objeto::Espaco);
    let espaco = if (*c).reference_space_type == sys::ReferenceSpaceType::VIEW {
        Espaco::Cabeca
    } else {
        Espaco::Fixo(p)
    };
    e.espacos.insert(id, espaco);
    *saida = sys::Space::from_raw(id);
    R::SUCCESS
}
"xrCreateActionSpace" criar_espaco_da_mao(
    _s: sys::Session, c: *const sys::ActionSpaceCreateInfo, saida: *mut sys::Space
) {
    let mut e = estado();
    let nome = e.acoes.get(&(*c).action.into_raw()).cloned();
    let espaco = if nome.as_deref() == Some("body_tracker") {
        let papel = e.caminho((*c).subaction_path);
        let papel = papel.strip_prefix("/user/vive_tracker_htcx/role/").unwrap_or_default();
        let i = PAPEIS.iter().position(|p| *p == papel);
        e.exigir(i.is_some(), "papel do rastreador");
        Espaco::Rastreador(i.unwrap_or_default())
    } else {
        Espaco::Mao(e.mao((*c).subaction_path))
    };
    let id = e.criar(Objeto::Espaco);
    e.espacos.insert(id, espaco);
    *saida = sys::Space::from_raw(id);
    R::SUCCESS
}
"xrDestroySpace" destruir_espaco(s: sys::Space) {
    let mut e = estado();
    e.destruir(s.into_raw(), Objeto::Espaco);
    e.espacos.remove(&s.into_raw());
    R::SUCCESS
}
"xrLocateSpace" localizar(s: sys::Space, base: sys::Space, t: sys::Time, l: *mut sys::SpaceLocation) {
    let mut e = estado();
    let ok = t.as_nanos() == e.tempo;
    e.exigir(ok, "tempo de outro quadro");
    let (s, base) = (e.espaco(s), e.espaco(base));
    let volta = e.pose(base).inverse();
    (*l).pose = para_xr(volta * e.pose(s));
    (*l).location_flags =
        sys::SpaceLocationFlags::POSITION_VALID | sys::SpaceLocationFlags::ORIENTATION_VALID;
    // Um rastreador escondido fica com a última pose, sem o aviso de que está à vista.
    if !matches!(s, Espaco::Rastreador(i) if corpo().pontos.trackers[i].is_none()) {
        (*l).location_flags |=
            sys::SpaceLocationFlags::POSITION_TRACKED | sys::SpaceLocationFlags::ORIENTATION_TRACKED;
    }
    let v = (*l).next.cast::<sys::SpaceVelocity>();
    if !v.is_null() {
        e.exigir((*v).ty == sys::SpaceVelocity::TYPE, "estrutura de velocidade");
        (*v).velocity_flags = sys::SpaceVelocityFlags::LINEAR_VALID;
        (*v).linear_velocity = sys::Vector3f { x: 1.0, y: 2.0, z: 3.0 };
        if let Espaco::Mao(i) = s
            && let Some(anda_e_gira) = RAPIDEZ.lock().unwrap_or_else(|e| e.into_inner())[i]
        {
            let xr = |v: Vec3| {
                let v = volta.rotation.rotate(v);
                sys::Vector3f { x: v.x, y: v.y, z: v.z }
            };
            (*v).velocity_flags |= sys::SpaceVelocityFlags::ANGULAR_VALID;
            (*v).linear_velocity = xr(anda_e_gira.0);
            (*v).angular_velocity = xr(anda_e_gira.1);
        }
    }
    R::SUCCESS
}
"xrLocateViews" olhos(
    _s: sys::Session, i: *const sys::ViewLocateInfo, st: *mut sys::ViewState,
    cabem: u32, quantos: *mut u32, saida: *mut sys::View
) {
    let mut e = estado();
    let ok = (*i).display_time.as_nanos() == e.tempo;
    e.exigir(ok, "tempo de outro quadro nos olhos");
    let base = e.espaco((*i).space);
    let base = e.pose(base).inverse();
    (*st).view_state_flags =
        sys::ViewStateFlags::POSITION_VALID | sys::ViewStateFlags::ORIENTATION_VALID;
    let olho = |lado: f32| {
        let f = quest3_fov(lado < 0.0);
        let p = base * cabeca() * Pose::new(Vec3::new(lado * 0.032, 0.0, 0.0), Quat::IDENTITY);
        sys::View {
            ty: sys::View::TYPE,
            next: std::ptr::null_mut(),
            pose: para_xr(p),
            fov: sys::Fovf {
                angle_left: f.left,
                angle_right: f.right,
                angle_up: f.up,
                angle_down: f.down,
            },
        }
    };
    listar(vec![olho(-1.0), olho(1.0)], cabem, quantos, saida)
}
"xrEnumerateSwapchainFormats" formatos(_s: sys::Session, cabem: u32, quantos: *mut u32, saida: *mut i64) {
    // Fora da ordem preferida, e com um de profundidade no meio.
    listar(vec![28, 40, 91, 29], cabem, quantos, saida)
}
"xrCreateSwapchain" criar_cadeia(_s: sys::Session, c: *const sys::SwapchainCreateInfo, saida: *mut sys::Swapchain) {
    let mut e = estado();
    let c = &*c;
    e.exigir(c.format == 29, "formato preferido");
    e.exigir(
        (c.sample_count, c.face_count, c.array_size, c.mip_count) == (1, 1, 1, 1),
        "campos da swapchain",
    );
    let desc = D3D12_RESOURCE_DESC {
        Dimension: D3D12_RESOURCE_DIMENSION_TEXTURE2D,
        Width: c.width as u64,
        Height: c.height,
        DepthOrArraySize: 1,
        MipLevels: 1,
        // Como fazem os runtimes de verdade.
        Format: DXGI_FORMAT_R8G8B8A8_TYPELESS,
        SampleDesc: DXGI_SAMPLE_DESC { Count: 1, Quality: 0 },
        Flags: D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET,
        ..Default::default()
    };
    let memoria = D3D12_HEAP_PROPERTIES { Type: D3D12_HEAP_TYPE_DEFAULT, ..Default::default() };
    let device = e.device.clone().unwrap();
    let imagens = (0..3)
        .map(|_| {
            let mut t = None;
            device
                .CreateCommittedResource(
                    &memoria, D3D12_HEAP_FLAG_NONE, &desc, D3D12_RESOURCE_STATE_RENDER_TARGET, None, &mut t,
                )
                .unwrap();
            t.unwrap()
        })
        .collect();
    let id = e.criar(Objeto::Swapchain);
    let tamanho = (c.width, c.height);
    e.cadeias.insert(id, Cadeia { imagens, pegas: 0, na_mao: None, soltas: 0, tamanho });
    *saida = sys::Swapchain::from_raw(id);
    R::SUCCESS
}
"xrDestroySwapchain" destruir_cadeia(s: sys::Swapchain) {
    let mut e = estado();
    e.destruir(s.into_raw(), Objeto::Swapchain);
    e.cadeias.remove(&s.into_raw());
    R::SUCCESS
}
"xrEnumerateSwapchainImages" imagens(
    s: sys::Swapchain, cabem: u32, quantos: *mut u32, saida: *mut sys::SwapchainImageBaseHeader
) {
    let mut e = estado();
    let lista = e.cadeias[&s.into_raw()].imagens.iter().map(|t| t.as_raw()).collect::<Vec<_>>();
    *quantos = lista.len() as u32;
    if cabem > 0 {
        let saida = saida.cast::<sys::SwapchainImageD3D12KHR>();
        for (i, t) in lista.into_iter().enumerate() {
            let item = &mut *saida.add(i);
            e.exigir(item.ty == sys::SwapchainImageD3D12KHR::TYPE, "tipo da imagem");
            item.texture = t;
        }
    }
    R::SUCCESS
}
"xrAcquireSwapchainImage" pegar(s: sys::Swapchain, _i: *const sys::SwapchainImageAcquireInfo, saida: *mut u32) {
    let mut e = estado();
    let ok = e.no_quadro;
    e.exigir(ok, "imagem pega fora do quadro");
    let c = e.cadeias.get_mut(&s.into_raw()).unwrap();
    let livre = c.na_mao.is_none();
    *saida = (c.pegas % 3) as u32;
    c.pegas += 1;
    c.na_mao = Some(false);
    e.exigir(livre, "imagem pega duas vezes");
    R::SUCCESS
}
"xrWaitSwapchainImage" esperar(s: sys::Swapchain, i: *const sys::SwapchainImageWaitInfo) {
    let mut e = estado();
    e.exigir((*i).ty == sys::SwapchainImageWaitInfo::TYPE && (*i).timeout.as_nanos() > 0, "espera");
    if e.espera_estoura {
        return R::TIMEOUT_EXPIRED;
    }
    let c = e.cadeias.get_mut(&s.into_raw()).unwrap();
    let ok = c.na_mao == Some(false);
    c.na_mao = Some(true);
    e.exigir(ok, "espera sem imagem pega");
    R::SUCCESS
}
"xrReleaseSwapchainImage" soltar(s: sys::Swapchain, _i: *const sys::SwapchainImageReleaseInfo) {
    let mut e = estado();
    let c = e.cadeias.get_mut(&s.into_raw()).unwrap();
    let ok = c.na_mao.take() == Some(true);
    c.soltas += 1;
    e.exigir(ok, "imagem solta sem esperar");
    R::SUCCESS
}
"xrWaitFrame" esperar_quadro(_s: sys::Session, _i: *const sys::FrameWaitInfo, saida: *mut sys::FrameState) {
    // Sem a trava: o resto do runtime continua respondendo.
    let periodo = estado().periodo;
    std::thread::sleep(periodo);
    loop {
        let mut e = estado();
        e.parada = e.espera_presa;
        if !e.parada {
            break;
        }
        drop(e);
        std::thread::sleep(std::time::Duration::from_millis(5));
    }
    let mut e = estado();
    if e.perder_sessao {
        return R::ERROR_SESSION_LOST;
    }
    let ok = e.rodando && !e.esperou && !e.no_quadro;
    e.exigir(ok, "xrWaitFrame fora de ordem");
    e.esperou = true;
    e.sincronizou = false;
    e.tempo += 11_111_111;
    (*saida).predicted_display_time = sys::Time::from_nanos(e.tempo);
    (*saida).predicted_display_period = sys::Duration::from_nanos(11_111_111);
    (*saida).should_render = (!e.sem_render).into();
    R::SUCCESS
}
"xrBeginFrame" comecar_quadro(_s: sys::Session, _i: *const sys::FrameBeginInfo) {
    let mut e = estado();
    let ok = std::mem::take(&mut e.esperou);
    e.exigir(ok, "xrBeginFrame sem xrWaitFrame");
    e.no_quadro = true;
    R::SUCCESS
}
"xrEndFrame" terminar_quadro(_s: sys::Session, i: *const sys::FrameEndInfo) {
    let mut e = estado();
    let i = &*i;
    let ok = std::mem::take(&mut e.no_quadro) && i.display_time.as_nanos() == e.tempo;
    e.exigir(ok, "xrEndFrame fora de ordem");
    e.exigir(i.environment_blend_mode == sys::EnvironmentBlendMode::OPAQUE, "modo de exibição");
    e.camadas = i.layer_count;
    e.quadros += 1;
    e.quadros_com_camada += (i.layer_count > 0) as u32;
    let recorte = |e: &mut Estado, r: &sys::SwapchainSubImage| {
        let ok = e.cadeias.get(&r.swapchain.into_raw()).is_some_and(|c| {
            let t = r.image_rect.extent;
            c.soltas > 0 && c.na_mao.is_none() && (t.width as u32, t.height as u32) == c.tamanho
        });
        e.exigir(ok, "imagem da camada");
        e.exigir(r.image_array_index == 0, "índice da camada");
    };
    if i.layer_count > 0 {
        (e.olhos, e.imagens_dos_olhos) = (None, None);
        e.por_cima = None;
    }
    for n in 0..i.layer_count as usize {
        let camada = *i.layers.add(n);
        match (*camada).ty {
            sys::CompositionLayerProjection::TYPE => {
                let p = &*camada.cast::<sys::CompositionLayerProjection>();
                let base = e.espaco(p.space);
                let base = e.pose(base);
                e.exigir(p.view_count == 2, "projeção com dois olhos");
                let vistas = &*p.views.cast::<[sys::CompositionLayerProjectionView; 2]>();
                e.olhos = Some([0, 1].map(|i| {
                    let (f, pose) = (vistas[i].fov, vistas[i].pose);
                    View {
                        pose: base * de_xr(pose),
                        fov: Fov { left: f.angle_left, right: f.angle_right, up: f.angle_up, down: f.angle_down },
                    }
                }));
                e.imagens_dos_olhos = Some([0, 1].map(|i| vistas[i].sub_image.swapchain.into_raw()));
                for v in vistas {
                    e.exigir(v.ty == sys::CompositionLayerProjectionView::TYPE, "tipo da vista");
                    e.exigir(v.fov.angle_left < v.fov.angle_right, "campo de visão");
                    recorte(&mut e, &v.sub_image);
                }
            }
            sys::CompositionLayerQuad::TYPE => {
                let q = &*camada.cast::<sys::CompositionLayerQuad>();
                e.espaco(q.space);
                e.exigir(q.eye_visibility == sys::EyeVisibility::BOTH, "quad nos dois olhos");
                let base = e.espaco(q.space);
                let pose = e.pose(base) * de_xr(q.pose);
                if n > 0 {
                    e.por_cima = Some((q.size.width, q.size.height, pose));
                    e.imagem_por_cima = Some(q.sub_image.swapchain.into_raw());
                }
                if n == 0 || e.olhos.is_some() {
                    e.quad = Some((q.size.width, q.size.height, q.layer_flags));
                    e.pose_da_camada = Some(pose);
                    e.ultima = Some(q.sub_image.swapchain.into_raw());
                }
                recorte(&mut e, &q.sub_image);
            }
            sys::CompositionLayerCylinderKHR::TYPE => {
                let c = &*camada.cast::<sys::CompositionLayerCylinderKHR>();
                let ok = e.cilindro && c.radius > 0.0 && c.central_angle > 0.0 && c.aspect_ratio > 0.0;
                e.exigir(ok, "cilindro");
                e.exigir(c.eye_visibility == sys::EyeVisibility::BOTH, "cilindro nos dois olhos");
                e.curva = Some((c.radius, c.central_angle, c.aspect_ratio));
                let base = e.espaco(c.space);
                e.pose_da_camada = Some(e.pose(base) * de_xr(c.pose));
                e.ultima = Some(c.sub_image.swapchain.into_raw());
                recorte(&mut e, &c.sub_image);
            }
            _ => e.exigir(false, "camada desconhecida"),
        }
    }
    R::SUCCESS
}
"xrCreateActionSet" criar_conjunto(_i: sys::Instance, _c: *const sys::ActionSetCreateInfo, saida: *mut sys::ActionSet) {
    *saida = sys::ActionSet::from_raw(estado().criar(Objeto::Conjunto));
    R::SUCCESS
}
"xrDestroyActionSet" destruir_conjunto(s: sys::ActionSet) {
    estado().destruir(s.into_raw(), Objeto::Conjunto);
    R::SUCCESS
}
"xrCreateAction" criar_acao(_c: sys::ActionSet, c: *const sys::ActionCreateInfo, saida: *mut sys::Action) {
    let mut e = estado();
    let nome = texto((*c).action_name.as_ptr());
    let valido = nome.bytes().all(|b| b.is_ascii_lowercase() || b.is_ascii_digit() || b"-_.".contains(&b));
    let repetido = e.acoes.values().any(|n| *n == nome);
    e.exigir(valido && !repetido, "nome da ação");
    let papeis = if nome == "body_tracker" { PAPEIS.len() } else { 2 };
    e.exigir((*c).count_subaction_paths == papeis as u32, "ação sem as duas mãos");
    let id = e.criar(Objeto::Acao);
    e.acoes.insert(id, nome);
    *saida = sys::Action::from_raw(id);
    R::SUCCESS
}
"xrDestroyAction" destruir_acao(a: sys::Action) {
    let mut e = estado();
    e.destruir(a.into_raw(), Objeto::Acao);
    e.acoes.remove(&a.into_raw());
    R::SUCCESS
}
"xrSuggestInteractionProfileBindings" sugerir(_i: sys::Instance, s: *const sys::InteractionProfileSuggestedBinding) {
    let mut e = estado();
    if e.anexado {
        return R::ERROR_ACTIONSETS_ALREADY_ATTACHED;
    }
    let perfil = e.caminho((*s).interaction_profile);
    let itens = std::slice::from_raw_parts((*s).suggested_bindings, (*s).count_suggested_bindings as usize);
    for b in itens {
        let caminho = e.caminho(b.binding);
        let (esquerda, fim) = match (
            caminho.strip_prefix("/user/hand/left/"),
            caminho.strip_prefix("/user/hand/right/"),
        ) {
            (Some(f), _) => (true, f),
            (_, Some(f)) => (false, f),
            _ => (true, ""),
        };
        let lista = if esquerda { TOUCH_ESQUERDA } else { TOUCH_DIREITA };
        let ok = match perfil.as_str() {
            "/interaction_profiles/oculus/touch_controller" => TOUCH.contains(&fim) || lista.contains(&fim),
            "/interaction_profiles/khr/simple_controller" => SIMPLES.contains(&fim),
            "/interaction_profiles/htc/vive_tracker_htcx" => {
                let papel = caminho
                    .strip_prefix("/user/vive_tracker_htcx/role/")
                    .and_then(|c| c.strip_suffix("/input/grip/pose"));
                e.rastreadores && papel.is_some_and(|p| PAPEIS.contains(&p))
            }
            _ => false,
        };
        e.exigir(ok, &format!("{perfil} não tem {caminho}"));
    }
    e.ligacoes.insert(perfil, itens.len());
    R::SUCCESS
}
"xrAttachSessionActionSets" anexar(_s: sys::Session, _a: *const sys::SessionActionSetsAttachInfo) {
    let mut e = estado();
    let perfis = if e.rastreadores && !e.recusa_o_corpo { 3 } else { 2 };
    let ok = !e.anexado && e.ligacoes.len() == perfis;
    e.exigir(ok, "ações anexadas sem os dois perfis");
    e.anexado = true;
    R::SUCCESS
}
"xrSyncActions" sincronizar(_s: sys::Session, a: *const sys::ActionsSyncInfo) {
    let mut e = estado();
    let ok = e.anexado && (*a).count_active_action_sets == 1;
    e.exigir(ok, "xrSyncActions");
    e.sincronizou = true;
    R::SUCCESS
}
"xrGetActionStateFloat" ler_eixo(_s: sys::Session, g: *const sys::ActionStateGetInfo, r: *mut sys::ActionStateFloat) {
    let mut e = estado();
    let ok = e.sincronizou;
    e.exigir(ok, "leitura sem xrSyncActions no quadro");
    (*r).current_state = [0.25, 0.75][e.mao((*g).subaction_path)];
    (*r).is_active = true.into();
    R::SUCCESS
}
"xrGetActionStateVector2f" ler_analogico(_s: sys::Session, _g: *const sys::ActionStateGetInfo, r: *mut sys::ActionStateVector2f) {
    (*r).current_state = sys::Vector2f { x: 0.5, y: -0.5 };
    (*r).is_active = true.into();
    R::SUCCESS
}
"xrGetActionStateBoolean" ler_botao(_s: sys::Session, g: *const sys::ActionStateGetInfo, r: *mut sys::ActionStateBoolean) {
    // Na direita, apertado mas sem ligação: não pode contar.
    let mut e = estado();
    let esquerda = e.mao((*g).subaction_path) == 0;
    (*r).current_state = (!e.soltos).into();
    (*r).is_active = esquerda.into();
    R::SUCCESS
}
"xrApplyHapticFeedback" vibrar(_s: sys::Session, i: *const sys::HapticActionInfo, v: *const sys::HapticBaseHeader) {
    let mut e = estado();
    let v = &*v.cast::<sys::HapticVibration>();
    e.exigir(v.ty == sys::HapticVibration::TYPE, "tipo da vibração");
    let mao = e.caminho((*i).subaction_path);
    e.vibracoes.push((mao, v.duration.as_nanos(), v.amplitude));
    R::SUCCESS
}
"xrStopHapticFeedback" parar_vibracao(_s: sys::Session, _i: *const sys::HapticActionInfo) {
    R::SUCCESS
}
"xrCreateBodyTrackerFB" criar_corpo(
    _s: sys::Session, c: *const sys::BodyTrackerCreateInfoFB, saida: *mut sys::BodyTrackerFB
) {
    let mut e = estado();
    e.exigir((*c).ty == sys::BodyTrackerCreateInfoFB::TYPE, "tipo do corpo");
    let inteiro = (*c).body_joint_set == sys::BodyJointSetFB::FULL_BODY_M;
    let ok = e.corpo.is_some_and(|pernas| pernas || !inteiro);
    e.exigir(ok, "conjunto de juntas");
    e.juntas = if inteiro { 84 } else { 70 };
    *saida = sys::BodyTrackerFB::from_raw(e.criar(Objeto::Corpo));
    R::SUCCESS
}
"xrDestroyBodyTrackerFB" destruir_corpo(c: sys::BodyTrackerFB) {
    estado().destruir(c.into_raw(), Objeto::Corpo);
    R::SUCCESS
}
"xrRequestBodyTrackingFidelityMETA" pedir_fidelidade(
    _c: sys::BodyTrackerFB, f: sys::BodyTrackingFidelityMETA
) {
    estado().fidelidade = Some(f);
    R::SUCCESS
}
"xrLocateBodyJointsFB" ler_corpo(
    c: sys::BodyTrackerFB, i: *const sys::BodyJointsLocateInfoFB, l: *mut sys::BodyJointLocationsFB
) {
    let mut e = estado();
    let vivo = e.vivos.get(&c.into_raw()) == Some(&Objeto::Corpo);
    e.exigir(vivo, "corpo que não existe");
    let tempo = (*i).time.as_nanos() == e.tempo;
    e.exigir(tempo, "tempo de outro quadro no corpo");
    let cabem = (*l).joint_count == e.juntas;
    e.exigir(cabem, "quantas juntas");
    if !cabem {
        return R::ERROR_VALIDATION_FAILURE;
    }
    let base = e.espaco((*i).base_space);
    let volta = e.pose(base).inverse();
    let corpo = *corpo();
    (*l).is_active = corpo.ativo.into();
    (*l).confidence = corpo.confianca;
    let medida = (*l).next.cast::<sys::BodyTrackingCalibrationStatusMETA>();
    if !medida.is_null() {
        let ok = e.corpo == Some(true) && (*medida).ty == sys::BodyTrackingCalibrationStatusMETA::TYPE;
        e.exigir(ok, "medida da pessoa");
        (*medida).status = sys::BodyTrackingCalibrationStateMETA::from_raw(corpo.medida);
    }
    // Lixo nas que não valem: ninguém pode ler sem olhar o aviso.
    let lixo = Pose::new(Vec3::new(f32::NAN, 1e9, 0.0), Quat::new(0.0, 0.0, 0.0, 0.0));
    for n in 0..(*l).joint_count as usize {
        (*l).joint_locations.add(n).write(sys::BodyJointLocationFB {
            location_flags: sys::SpaceLocationFlags::EMPTY,
            pose: para_xr(lixo),
        });
    }
    for (ponto, onde) in corpo.pontos.joints.iter().enumerate() {
        let n = junta(ponto);
        if let Some(onde) = onde && n < e.juntas as usize {
            (*l).joint_locations.add(n).write(sys::BodyJointLocationFB {
                location_flags: sys::SpaceLocationFlags::POSITION_VALID
                    | sys::SpaceLocationFlags::ORIENTATION_VALID,
                pose: para_xr(volta * Pose::new(*onde, Quat::IDENTITY)),
            });
        }
    }
    R::SUCCESS
}
}
