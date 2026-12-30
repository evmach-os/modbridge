//! O runtime OpenXR de verdade, com Direct3D 12.
//!
//! O device e a fila são de quem chama (no jogo, os do próprio jogo). Ordem de uso:
//! [`OpenXrRuntime::connect`], conferir [`OpenXrRuntime::adapter_luid`] se for criar o device,
//! [`OpenXrRuntime::set_graphics`] e então [`crate::VrSession::open`].

use std::ffi::c_char;
use std::sync::atomic::{AtomicBool, Ordering::Release};

use ::openxr as xr;
use ::openxr::sys::Handle as _;
use windows::Win32::Foundation::{CloseHandle, HANDLE, WAIT_OBJECT_0};
use windows::Win32::Graphics::Direct3D::D3D_FEATURE_LEVEL;
use windows::Win32::Graphics::Direct3D12::{
    D3D12_FEATURE_DATA_FEATURE_LEVELS, D3D12_FEATURE_FEATURE_LEVELS, D3D12_FENCE_FLAG_NONE,
    ID3D12CommandQueue, ID3D12Device, ID3D12Fence, ID3D12Resource,
};
use windows::Win32::System::Threading::{CreateEventW, WaitForSingleObject};
use windows::core::Interface;

use crate::body::{BodyInput, BodySupport, joint, tracker};
use crate::error::{Result, VrError};
use crate::math::{Fov, Pose, Quat, Vec3};
use crate::origin::{BaseSpace, Origin};
use crate::runtime::*;

/// Algo ficou reservado para sempre porque a placa não terminou a tempo. Quem usa a sessão a encerra e não a reabre sozinho: um
/// vazamento por vez.
pub static LEAKED: AtomicBool = AtomicBool::new(false);

const ESTEREO: xr::ViewConfigurationType = xr::ViewConfigurationType::PRIMARY_STEREO;

/// Formatos DXGI aceitos, do preferido para o último. sRGB primeiro: o runtime mistura as
/// camadas com a cor certa.
const FORMATOS: [u32; 5] = [
    29, // R8G8B8A8_UNORM_SRGB
    91, // B8G8R8A8_UNORM_SRGB
    10, // R16G16B16A16_FLOAT
    28, // R8G8B8A8_UNORM
    87, // B8G8R8A8_UNORM
];

/// Quanto esperar o compositor soltar uma imagem.
const ESPERA_IMAGEM_NS: i64 = 1_000_000_000;

unsafe extern "system" {
    // Loader da Khronos, compilado pelo build.rs.
    fn xrGetInstanceProcAddr(
        instance: xr::sys::Instance,
        name: *const c_char,
        function: *mut Option<xr::sys::pfn::VoidFunction>,
    ) -> xr::sys::Result;
}

/// Traduz o código do OpenXR para um erro nosso.
fn falha(call: &'static str) -> impl Fn(xr::sys::Result) -> VrError {
    move |r| match r {
        xr::sys::Result::ERROR_SESSION_LOST => VrError::SessionLost,
        xr::sys::Result::ERROR_INSTANCE_LOST => VrError::InstanceLost,
        r => VrError::Runtime {
            call,
            detail: format!("{r:?}"),
        },
    }
}

/// As funções cruas devolvem o código; os positivos também são sucesso.
fn conferir(call: &'static str, r: xr::sys::Result) -> Result<xr::sys::Result> {
    if r.into_raw() >= 0 {
        Ok(r)
    } else {
        Err(falha(call)(r))
    }
}

fn falha_d3d(call: &'static str) -> impl Fn(windows::core::Error) -> VrError {
    move |e| VrError::Graphics {
        call,
        detail: e.to_string(),
    }
}

fn para_vec(v: xr::Vector3f) -> Vec3 {
    Vec3::new(v.x, v.y, v.z)
}

fn para_pose(p: xr::Posef) -> Pose {
    let q = p.orientation;
    Pose::new(
        para_vec(p.position),
        Quat::new(q.x, q.y, q.z, q.w).normalized(),
    )
}

fn para_xr(p: Pose) -> xr::Posef {
    let q = p.rotation.normalized();
    xr::Posef {
        orientation: xr::Quaternionf {
            x: q.x,
            y: q.y,
            z: q.z,
            w: q.w,
        },
        position: xr::Vector3f {
            x: p.position.x,
            y: p.position.y,
            z: p.position.z,
        },
    }
}

/// Só vale a pose com posição e rotação.
fn localizada(l: &xr::SpaceLocation) -> Option<Pose> {
    l.location_flags
        .contains(
            xr::SpaceLocationFlags::POSITION_VALID | xr::SpaceLocationFlags::ORIENTATION_VALID,
        )
        .then(|| para_pose(l.pose))
}

/// Onde cada ponto de [`joint`] está na lista de `XrFullBodyJointMETA`. Os do tronco e dos braços são os mesmos em
/// `XrBodyJointFB`.
const JUNTAS: [usize; joint::COUNT] = [
    1, 6, // quadril e pescoço
    10, 15, // ombros
    11, 16, // cotovelos
    19, 45, // pulsos
    70, 77, // coxas
    71, 78, // joelhos
    73, 80, // tornozelos
    76, 83, // ponta dos pés
];
const SO_TRONCO: usize = 70;
const CORPO_INTEIRO: usize = 84;

/// Os papéis dos rastreadores, na ordem de [`tracker`].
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

/// O que este sistema sabe fazer com o corpo, além de aceitar a extensão. Na dúvida, nada.
fn corpo_do_sistema(instancia: &xr::Instance, sistema: xr::SystemId) -> BodySupport {
    let ext = instancia.exts();
    let mut suporte = BodySupport {
        trackers: ext.htcx_vive_tracker_interaction.is_some(),
        ..Default::default()
    };
    if ext.fb_body_tracking.is_none() {
        return suporte;
    }
    let mut inteiro = xr::sys::SystemPropertiesBodyTrackingFullBodyMETA {
        ty: xr::sys::SystemPropertiesBodyTrackingFullBodyMETA::TYPE,
        next: std::ptr::null_mut(),
        supports_full_body_tracking: xr::sys::FALSE,
    };
    let mut tronco = xr::sys::SystemBodyTrackingPropertiesFB {
        ty: xr::sys::SystemBodyTrackingPropertiesFB::TYPE,
        next: if ext.meta_body_tracking_full_body.is_some() {
            (&raw mut inteiro).cast()
        } else {
            std::ptr::null_mut()
        },
        supports_body_tracking: xr::sys::FALSE,
    };
    let mut tudo = xr::sys::SystemProperties::out((&raw mut tronco).cast());
    // SAFETY: a corrente é de estruturas das extensões ligadas, vivas durante a chamada.
    let r = unsafe {
        (instancia.fp().get_system_properties)(instancia.as_raw(), sistema, tudo.as_mut_ptr())
    };
    if r.into_raw() >= 0 {
        suporte.torso = tronco.supports_body_tracking.into();
        suporte.legs = suporte.torso && inteiro.supports_full_body_tracking.into();
    }
    suporte
}

#[derive(Clone)]
struct Graficos {
    device: ID3D12Device,
    queue: ID3D12CommandQueue,
}

/// Conexão com o runtime OpenXR ativo no Windows.
pub struct OpenXrRuntime {
    graficos: Option<Graficos>,
    instancia: xr::Instance,
    sistema: xr::SystemId,
    exigido: xr::d3d::Requirements,
    mistura: xr::EnvironmentBlendMode,
    info: RuntimeInfo,
}

impl OpenXrRuntime {
    /// Conecta ao runtime ativo e procura o headset. Não abre janela nem programa.
    pub fn connect(app_name: &str) -> Result<Self> {
        // SAFETY: a função é a do loader da Khronos ligado a esta DLL, que segue a
        // especificação para qualquer nome de função.
        unsafe { Self::connect_with(app_name, xrGetInstanceProcAddr) }
    }

    /// Conecta por outra `xrGetInstanceProcAddr`, sem passar pelo loader.
    ///
    /// # Safety
    /// A função precisa seguir a especificação do OpenXR enquanto a conexão e as sessões dela
    /// existirem.
    pub unsafe fn connect_with(
        app_name: &str,
        get_proc: xr::sys::pfn::GetInstanceProcAddr,
    ) -> Result<Self> {
        let ausente = |r: xr::sys::Result| VrError::RuntimeMissing(format!("{r:?}"));
        // SAFETY: garantido por quem chama.
        let entrada =
            unsafe { xr::Entry::from_get_instance_proc_addr(get_proc, &()) }.map_err(ausente)?;
        let disponiveis = entrada.enumerate_extensions().map_err(ausente)?;
        if !disponiveis.khr_d3d12_enable {
            return Err(VrError::Unsupported {
                runtime: "OpenXR ativo".into(),
                feature: "Direct3D 12 (XR_KHR_D3D12_enable)".into(),
            });
        }
        let mut extensoes = xr::ExtensionSet::default();
        extensoes.khr_d3d12_enable = true;
        extensoes.khr_composition_layer_cylinder = disponiveis.khr_composition_layer_cylinder;
        let nome = cortar(app_name, xr::sys::MAX_APPLICATION_NAME_SIZE - 1);
        let mut com_corpo = extensoes.clone();
        com_corpo.htcx_vive_tracker_interaction = disponiveis.htcx_vive_tracker_interaction;
        if disponiveis.fb_body_tracking {
            com_corpo.fb_body_tracking = true;
            com_corpo.meta_body_tracking_full_body = disponiveis.meta_body_tracking_full_body;
            com_corpo.meta_body_tracking_fidelity = disponiveis.meta_body_tracking_fidelity;
            com_corpo.meta_body_tracking_calibration = disponiveis.meta_body_tracking_calibration;
        }
        let criar = |extensoes: &xr::ExtensionSet| {
            entrada.create_instance(
                &xr::ApplicationInfo {
                    application_name: nome,
                    application_version: 1,
                    engine_name: "ModBridge",
                    engine_version: 1,
                    api_version: xr::Version::new(1, 0, 0),
                },
                extensoes,
                &[],
                &(),
            )
        };
        let instancia = criar(&com_corpo)
            .or_else(|r| {
                if com_corpo == extensoes || r == xr::sys::Result::ERROR_RUNTIME_UNAVAILABLE {
                    return Err(r);
                }
                tracing::warn!("o runtime recusou o rastreio do corpo ({r:?}); segue sem ele");
                criar(&extensoes)
            })
            .map_err(|r| match r {
                xr::sys::Result::ERROR_RUNTIME_UNAVAILABLE => ausente(r),
                r => falha("xrCreateInstance")(r),
            })?;
        let runtime = instancia
            .properties()
            .map(|p| format!("{} {}", p.runtime_name, p.runtime_version))
            .map_err(falha("xrGetInstanceProperties"))?;
        let sistema = instancia
            .system(xr::FormFactor::HEAD_MOUNTED_DISPLAY)
            .map_err(|r| match r {
                xr::sys::Result::ERROR_FORM_FACTOR_UNAVAILABLE
                | xr::sys::Result::ERROR_FORM_FACTOR_UNSUPPORTED => {
                    VrError::HeadsetMissing(runtime.clone())
                }
                r => falha("xrGetSystem")(r),
            })?;
        let headset = instancia
            .system_properties(sistema)
            .map_err(falha("xrGetSystemProperties"))?
            .system_name;
        let sem = |feature: &str| VrError::Unsupported {
            runtime: runtime.clone(),
            feature: feature.into(),
        };
        let vistas = instancia
            .enumerate_view_configurations(sistema)
            .map_err(falha("xrEnumerateViewConfigurations"))?;
        if !vistas.contains(&ESTEREO) {
            return Err(sem("imagem para dois olhos"));
        }
        let olhos = instancia
            .enumerate_view_configuration_views(sistema, ESTEREO)
            .map_err(falha("xrEnumerateViewConfigurationViews"))?;
        // Os dois olhos usam o mesmo tamanho: o maior dos dois.
        let maior = |f: fn(&xr::ViewConfigurationView) -> u32| olhos.iter().map(f).max();
        let (Some(rw), Some(rh), Some(mw), Some(mh)) = (
            maior(|o| o.recommended_image_rect_width),
            maior(|o| o.recommended_image_rect_height),
            maior(|o| o.max_image_rect_width),
            maior(|o| o.max_image_rect_height),
        ) else {
            return Err(sem("tamanho de imagem dos olhos"));
        };
        let misturas = instancia
            .enumerate_environment_blend_modes(sistema, ESTEREO)
            .map_err(falha("xrEnumerateEnvironmentBlendModes"))?;
        let mistura = if misturas.contains(&xr::EnvironmentBlendMode::OPAQUE) {
            xr::EnvironmentBlendMode::OPAQUE
        } else {
            *misturas.first().ok_or_else(|| sem("modo de exibição"))?
        };
        // O OpenXR exige esta consulta antes de abrir a sessão.
        let exigido = instancia
            .graphics_requirements::<xr::D3D12>(sistema)
            .map_err(falha("xrGetD3D12GraphicsRequirementsKHR"))?;
        let body = corpo_do_sistema(&instancia, sistema);
        Ok(Self {
            graficos: None,
            instancia,
            sistema,
            exigido,
            mistura,
            info: RuntimeInfo {
                runtime,
                headset,
                recommended_size: (rw, rh),
                max_size: (mw, mh),
                curved_layers: extensoes.khr_composition_layer_cylinder,
                body,
                ..Default::default()
            },
        })
    }

    /// Nome do runtime e do headset e tamanhos. O formato e o chão só são conhecidos com a
    /// sessão aberta.
    pub fn info(&self) -> &RuntimeInfo {
        &self.info
    }

    /// Placa de vídeo do headset: `(LowPart, HighPart)` do LUID. O device precisa ser dela.
    pub fn adapter_luid(&self) -> (u32, i32) {
        let l = self.exigido.adapter_luid;
        (l.LowPart, l.HighPart)
    }

    /// O device e a fila (do tipo `DIRECT`) onde os olhos vão ser desenhados.
    pub fn set_graphics(&mut self, device: &ID3D12Device, queue: &ID3D12CommandQueue) {
        self.graficos = Some(Graficos {
            device: device.clone(),
            queue: queue.clone(),
        });
    }

    fn conferir_placa(&self, device: &ID3D12Device) -> Result<()> {
        // SAFETY: device válido; só lê o identificador.
        let jogo = unsafe { device.GetAdapterLuid() };
        let (baixo, alto) = self.adapter_luid();
        if (jogo.LowPart, jogo.HighPart) != (baixo, alto) {
            return Err(VrError::WrongAdapter {
                game: format!("{:08x}:{:08x}", jogo.HighPart, jogo.LowPart),
                runtime: format!("{alto:08x}:{baixo:08x}"),
            });
        }
        let pedido = [D3D_FEATURE_LEVEL(self.exigido.min_feature_level)];
        let mut niveis = D3D12_FEATURE_DATA_FEATURE_LEVELS {
            NumFeatureLevels: 1,
            pFeatureLevelsRequested: pedido.as_ptr(),
            ..Default::default()
        };
        // SAFETY: a estrutura é a deste recurso, com o tamanho dela; `pedido` vive até o fim.
        let r = unsafe {
            device.CheckFeatureSupport(
                D3D12_FEATURE_FEATURE_LEVELS,
                (&raw mut niveis).cast(),
                size_of_val(&niveis) as u32,
            )
        };
        if r.is_err() || niveis.MaxSupportedFeatureLevel.0 < pedido[0].0 {
            return Err(VrError::Graphics {
                call: "CheckFeatureSupport",
                detail: format!("a placa não chega ao nível {:#x} do Direct3D", pedido[0].0),
            });
        }
        Ok(())
    }
}

/// Corta sem partir uma letra ao meio.
fn cortar(s: &str, max: usize) -> &str {
    let mut fim = s.len().min(max);
    while !s.is_char_boundary(fim) {
        fim -= 1;
    }
    &s[..fim]
}

impl Runtime for OpenXrRuntime {
    fn open(&mut self) -> Result<Box<dyn Backend>> {
        let graficos = self.graficos.clone().ok_or(VrError::Misuse(
            "chame set_graphics antes de abrir a sessão",
        ))?;
        self.conferir_placa(&graficos.device)?;
        let espera = EsperaGpu::nova(&graficos)?;
        // SAFETY: device e fila válidos. `espera` e `graficos` ficam na `SessaoXr`, que só os
        // solta depois da sessão.
        let (sessao, relogio, quadros) = unsafe {
            self.instancia.create_session::<xr::D3D12>(
                self.sistema,
                &xr::d3d::SessionCreateInfoD3D12 {
                    device: graficos.device.as_raw(),
                    queue: graficos.queue.as_raw(),
                },
            )
        }
        .map_err(|r| match r {
            xr::sys::Result::ERROR_FORM_FACTOR_UNAVAILABLE
            | xr::sys::Result::ERROR_SYSTEM_INVALID => {
                VrError::HeadsetMissing(self.info.runtime.clone())
            }
            r => falha("xrCreateSession")(r),
        })?;
        let oferecidos = sessao
            .enumerate_swapchain_formats()
            .map_err(falha("xrEnumerateSwapchainFormats"))?;
        let formato = FORMATOS
            .into_iter()
            .find(|f| oferecidos.contains(f))
            .ok_or_else(|| VrError::Unsupported {
                runtime: self.info.runtime.clone(),
                feature: "nenhum formato de cor conhecido".into(),
            })?;
        let espacos = sessao
            .enumerate_reference_spaces()
            .map_err(falha("xrEnumerateReferenceSpaces"))?;
        let espaco = |tipo, pose| {
            sessao
                .create_reference_space(tipo, pose)
                .map_err(falha("xrCreateReferenceSpace"))
        };
        let id = xr::Posef::IDENTITY;
        let palco = if espacos.contains(&xr::ReferenceSpaceType::STAGE) {
            Some(espaco(xr::ReferenceSpaceType::STAGE, id)?)
        } else {
            None
        };
        let acoes = Acoes::criar(&self.instancia, &sessao)?;
        let corpo = Corpo::criar(&self.instancia, &sessao, self.info.body);
        let info = RuntimeInfo {
            format: formato,
            has_stage: palco.is_some(),
            body: BodySupport {
                torso: corpo.is_some(),
                legs: corpo.as_ref().is_some_and(|c| c.quantas == CORPO_INTEIRO),
                trackers: acoes.rastreadores.is_some(),
            },
            ..self.info.clone()
        };
        let backend = SessaoXr {
            cadeias: Vec::new(),
            jogo: espaco(xr::ReferenceSpaceType::LOCAL, id)?,
            local: espaco(xr::ReferenceSpaceType::LOCAL, id)?,
            cabeca: espaco(xr::ReferenceSpaceType::VIEW, id)?,
            palco,
            corpo,
            acoes,
            relogio,
            quadros,
            sessao,
            espera,
            instancia: self.instancia.clone(),
            mistura: self.mistura,
            info,
            _graficos: graficos,
        };
        Ok(Box::new(backend))
    }
}

/// Espera a fila do D3D12 esvaziar, com limite de tempo.
struct EsperaGpu {
    queue: ID3D12CommandQueue,
    fence: ID3D12Fence,
    evento: HANDLE,
    valor: u64,
}

// SAFETY: o evento é um identificador do Windows, válido em qualquer thread; os objetos do
// D3D12 já podem mudar de thread.
unsafe impl Send for EsperaGpu {}

impl EsperaGpu {
    fn nova(g: &Graficos) -> Result<Self> {
        // SAFETY: device válido.
        let fence = unsafe { g.device.CreateFence(0, D3D12_FENCE_FLAG_NONE) }
            .map_err(falha_d3d("CreateFence"))?;
        // SAFETY: evento sem nome, com a segurança padrão.
        let evento =
            unsafe { CreateEventW(None, false, false, None) }.map_err(falha_d3d("CreateEvent"))?;
        Ok(Self {
            queue: g.queue.clone(),
            fence,
            evento,
            valor: 0,
        })
    }

    /// `false` = a placa não terminou: o que ela usa não pode ser solto.
    fn esperar(&mut self) -> bool {
        self.valor += 1;
        // SAFETY: fila, fence e evento são deste objeto e continuam vivos.
        let pronto = unsafe {
            self.queue.Signal(&self.fence, self.valor).is_ok()
                && self
                    .fence
                    .SetEventOnCompletion(self.valor, self.evento)
                    .is_ok()
                && WaitForSingleObject(self.evento, 2000) == WAIT_OBJECT_0
                // O sinal pode ser o de uma espera anterior que estourou o prazo.
                && (self.fence.GetCompletedValue() >= self.valor
                    || WaitForSingleObject(self.evento, 2000) == WAIT_OBJECT_0
                        && self.fence.GetCompletedValue() >= self.valor)
        };
        if !pronto {
            tracing::warn!("a GPU não terminou a tempo de soltar as imagens de VR");
        }
        pronto
    }
}

impl Drop for EsperaGpu {
    fn drop(&mut self) {
        // SAFETY: o evento foi criado aqui e só é fechado uma vez.
        let _ = unsafe { CloseHandle(self.evento) };
    }
}

struct CadeiaXr {
    imagens: Vec<ID3D12Resource>,
    cadeia: xr::Swapchain<xr::D3D12>,
    width: u32,
    height: u32,
    /// Imagem pega cujo compositor ainda não soltou (a espera estourou o tempo).
    pendente: Option<u32>,
}

/// A ordem dos campos é a de destruição: imagens, espaços e ações antes da sessão; device e
/// fila no fim.
struct SessaoXr {
    cadeias: Vec<Option<CadeiaXr>>,
    /// O espaço do jogo: a base mais o deslocamento de [`Origin`].
    jogo: xr::Space,
    local: xr::Space,
    palco: Option<xr::Space>,
    cabeca: xr::Space,
    corpo: Option<Corpo>,
    acoes: Acoes,
    relogio: xr::FrameWaiter,
    quadros: xr::FrameStream<xr::D3D12>,
    sessao: xr::Session<xr::D3D12>,
    espera: EsperaGpu,
    instancia: xr::Instance,
    mistura: xr::EnvironmentBlendMode,
    info: RuntimeInfo,
    _graficos: Graficos,
}

impl SessaoXr {
    fn cadeia(&mut self, id: SwapchainId) -> Result<&mut CadeiaXr> {
        self.cadeias
            .get_mut(id.0 as usize)
            .and_then(Option::as_mut)
            .ok_or(VrError::Misuse("swapchain que não existe"))
    }

    /// A imagem inteira de uma swapchain.
    fn recorte(&self, id: SwapchainId) -> Option<xr::SwapchainSubImage<'_, xr::D3D12>> {
        let c = self.cadeias.get(id.0 as usize)?.as_ref()?;
        Some(
            xr::SwapchainSubImage::new()
                .swapchain(&c.cadeia)
                .image_array_index(0)
                .image_rect(xr::Rect2Di {
                    offset: xr::Offset2Di { x: 0, y: 0 },
                    extent: xr::Extent2Di {
                        width: c.width as i32,
                        height: c.height as i32,
                    },
                }),
        )
    }

    fn controles(&self) -> [String; 2] {
        self.acoes.maos.map(|mao| {
            self.sessao
                .current_interaction_profile(mao)
                .ok()
                .filter(|p| *p != xr::Path::NULL)
                .and_then(|p| self.instancia.path_to_string(p).ok())
                .unwrap_or_default()
        })
    }
}

impl Drop for SessaoXr {
    fn drop(&mut self) {
        // As imagens não podem sumir com a GPU ainda desenhando nelas.
        if !self.espera.esperar() {
            for c in self.cadeias.drain(..).flatten() {
                c.imagens.into_iter().for_each(std::mem::forget);
            }
            LEAKED.store(true, Release);
        }
    }
}

impl Backend for SessaoXr {
    fn info(&self) -> &RuntimeInfo {
        &self.info
    }

    fn poll_event(&mut self) -> Result<Option<RuntimeEvent>> {
        let mut memoria = xr::EventDataBuffer::new();
        loop {
            let aviso = self
                .instancia
                .poll_event(&mut memoria)
                .map_err(falha("xrPollEvent"))?;
            use xr::Event::*;
            let evento = match aviso {
                None => return Ok(None),
                Some(SessionStateChanged(e)) if e.session() == self.sessao.as_raw() => {
                    let estado = match e.state() {
                        xr::SessionState::IDLE => SessionState::Idle,
                        xr::SessionState::READY => SessionState::Ready,
                        xr::SessionState::SYNCHRONIZED => SessionState::Synchronized,
                        xr::SessionState::VISIBLE => SessionState::Visible,
                        xr::SessionState::FOCUSED => SessionState::Focused,
                        xr::SessionState::STOPPING => SessionState::Stopping,
                        xr::SessionState::EXITING => SessionState::Exiting,
                        xr::SessionState::LOSS_PENDING => SessionState::LossPending,
                        _ => continue,
                    };
                    RuntimeEvent::State(estado)
                }
                Some(InstanceLossPending(_)) => RuntimeEvent::InstanceLost,
                Some(ReferenceSpaceChangePending(e)) => RuntimeEvent::RecenterPending {
                    at_ns: e.change_time().as_nanos(),
                },
                Some(InteractionProfileChanged(_)) => {
                    RuntimeEvent::ControllersChanged(self.controles())
                }
                Some(EventsLost(e)) => {
                    tracing::warn!(quantos = e.lost_event_count(), "o runtime descartou avisos");
                    continue;
                }
                Some(_) => continue,
            };
            return Ok(Some(evento));
        }
    }

    fn begin_session(&mut self) -> Result<()> {
        self.sessao
            .begin(ESTEREO)
            .map(drop)
            .map_err(falha("xrBeginSession"))
    }

    fn end_session(&mut self) -> Result<()> {
        self.sessao.end().map(drop).map_err(falha("xrEndSession"))
    }

    fn request_exit(&mut self) -> Result<()> {
        self.sessao
            .request_exit()
            .map_err(falha("xrRequestExitSession"))
    }

    fn create_swapchain(&mut self, width: u32, height: u32) -> Result<SwapchainId> {
        let cadeia = self
            .sessao
            .create_swapchain(&xr::SwapchainCreateInfo {
                create_flags: xr::SwapchainCreateFlags::EMPTY,
                // Cópia de destino: o jogo pode desenhar numa textura dele e copiar.
                usage_flags: xr::SwapchainUsageFlags::COLOR_ATTACHMENT
                    | xr::SwapchainUsageFlags::TRANSFER_DST
                    | xr::SwapchainUsageFlags::TRANSFER_SRC
                    | xr::SwapchainUsageFlags::SAMPLED,
                format: self.info.format,
                sample_count: 1,
                width,
                height,
                face_count: 1,
                array_size: 1,
                mip_count: 1,
            })
            .map_err(falha("xrCreateSwapchain"))?;
        let cruas = cadeia
            .enumerate_images()
            .map_err(falha("xrEnumerateSwapchainImages"))?;
        // SAFETY: o runtime devolve `ID3D12Resource` vivos enquanto a swapchain existir;
        // `cloned` soma uma referência nossa.
        let imagens: Vec<ID3D12Resource> = cruas
            .iter()
            .filter_map(|p| unsafe { ID3D12Resource::from_raw_borrowed(p) }.cloned())
            .collect();
        if imagens.is_empty() || imagens.len() != cruas.len() {
            return Err(VrError::Runtime {
                call: "xrEnumerateSwapchainImages",
                detail: "o runtime devolveu imagens inválidas".into(),
            });
        }
        self.cadeias.push(Some(CadeiaXr {
            imagens,
            cadeia,
            width,
            height,
            pendente: None,
        }));
        Ok(SwapchainId(self.cadeias.len() as u32 - 1))
    }

    fn destroy_swapchain(&mut self, id: SwapchainId) {
        let pronto = self.espera.esperar();
        if let Some(c) = self.cadeias.get_mut(id.0 as usize) {
            let velha = c.take();
            if !pronto {
                // Vazar não derruba nada.
                std::mem::forget(velha);
                LEAKED.store(true, Release);
            }
        }
    }

    fn images(&self, id: SwapchainId) -> &[Texture] {
        match self.cadeias.get(id.0 as usize) {
            Some(Some(c)) => &c.imagens,
            _ => &[],
        }
    }

    // As funções seguras da crate `openxr` escondem a espera esgotada e entram em pânico se a
    // ordem falhar; aqui vale o código que o runtime devolve.
    fn acquire(&mut self, id: SwapchainId) -> Result<usize> {
        let fp = *self.instancia.fp();
        let c = self.cadeia(id)?;
        let cru = c.cadeia.as_raw();
        let indice = match c.pendente {
            Some(i) => i,
            None => {
                let mut i = 0;
                // SAFETY: swapchain viva; o ponteiro nulo é permitido pela especificação.
                let r = unsafe { (fp.acquire_swapchain_image)(cru, std::ptr::null(), &mut i) };
                conferir("xrAcquireSwapchainImage", r)?;
                c.pendente = Some(i);
                i
            }
        };
        let espera = xr::sys::SwapchainImageWaitInfo {
            ty: xr::sys::SwapchainImageWaitInfo::TYPE,
            next: std::ptr::null(),
            timeout: xr::Duration::from_nanos(ESPERA_IMAGEM_NS),
        };
        // SAFETY: há uma imagem pega e ainda não esperada nesta swapchain.
        let r = unsafe { (fp.wait_swapchain_image)(cru, &espera) };
        if conferir("xrWaitSwapchainImage", r)? == xr::sys::Result::TIMEOUT_EXPIRED {
            return Err(VrError::Runtime {
                call: "xrWaitSwapchainImage",
                detail: "o headset não liberou a imagem em 1 s".into(),
            });
        }
        c.pendente = None;
        if indice as usize >= c.imagens.len() {
            return Err(VrError::Runtime {
                call: "xrAcquireSwapchainImage",
                detail: format!("índice {indice} fora da lista"),
            });
        }
        Ok(indice as usize)
    }

    fn release(&mut self, id: SwapchainId) -> Result<()> {
        let fp = *self.instancia.fp();
        let cru = self.cadeia(id)?.cadeia.as_raw();
        // SAFETY: swapchain viva; a sessão só devolve o que `acquire` entregou.
        let r = unsafe { (fp.release_swapchain_image)(cru, std::ptr::null()) };
        conferir("xrReleaseSwapchainImage", r).map(drop)
    }

    fn set_origin(&mut self, origin: Origin) -> Result<()> {
        let tipo = match origin.base {
            BaseSpace::Local => xr::ReferenceSpaceType::LOCAL,
            BaseSpace::Stage => xr::ReferenceSpaceType::STAGE,
        };
        self.jogo = self
            .sessao
            .create_reference_space(tipo, para_xr(origin.offset))
            .map_err(falha("xrCreateReferenceSpace"))?;
        Ok(())
    }

    fn locate_head(&mut self, base: BaseSpace, time_ns: i64) -> Result<Option<Pose>> {
        let base = match (base, &self.palco) {
            (BaseSpace::Stage, Some(p)) => p,
            _ => &self.local,
        };
        let l = self
            .cabeca
            .locate(base, xr::Time::from_nanos(time_ns))
            .map_err(falha("xrLocateSpace"))?;
        Ok(localizada(&l))
    }

    fn locate_views(&mut self, time_ns: i64) -> Result<Option<[View; 2]>> {
        let (validas, olhos) = self
            .sessao
            .locate_views(ESTEREO, xr::Time::from_nanos(time_ns), &self.jogo)
            .map_err(falha("xrLocateViews"))?;
        let completas = validas
            .contains(xr::ViewStateFlags::POSITION_VALID | xr::ViewStateFlags::ORIENTATION_VALID);
        let [e, d] = &olhos[..] else { return Ok(None) };
        let vista = |v: &xr::View| View {
            pose: para_pose(v.pose),
            fov: Fov {
                left: v.fov.angle_left,
                right: v.fov.angle_right,
                up: v.fov.angle_up,
                down: v.fov.angle_down,
            },
        };
        Ok(completas.then(|| [vista(e), vista(d)]))
    }

    fn read_input(&mut self, time_ns: i64) -> Result<InputState> {
        self.acoes
            .ler(&self.sessao, &self.jogo, xr::Time::from_nanos(time_ns))
    }

    fn read_body(&mut self, time_ns: i64) -> Result<BodyInput> {
        let tempo = xr::Time::from_nanos(time_ns);
        let mut corpo = BodyInput::default();
        if let Some(c) = &self.corpo {
            corpo.joints = c.ler(&self.jogo, tempo)?;
        }
        if let Some(r) = &self.acoes.rastreadores {
            for (saida, espaco) in corpo.trackers.iter_mut().zip(r) {
                let l = espaco
                    .locate(&self.jogo, tempo)
                    .map_err(falha("xrLocateSpace"))?;
                // Um rastreador escondido continua com a última pose; só vale o que está à vista.
                let visto = l.location_flags.contains(
                    xr::SpaceLocationFlags::POSITION_TRACKED
                        | xr::SpaceLocationFlags::ORIENTATION_TRACKED,
                );
                *saida = localizada(&l).filter(|_| visto);
            }
        }
        Ok(corpo)
    }

    fn wait_frame(&mut self) -> Result<FrameTiming> {
        let e = self.relogio.wait().map_err(falha("xrWaitFrame"))?;
        Ok(FrameTiming {
            display_time_ns: e.predicted_display_time.as_nanos(),
            period_ns: e.predicted_display_period.as_nanos(),
            should_render: e.should_render,
        })
    }

    fn begin_frame(&mut self) -> Result<()> {
        self.quadros.begin().map_err(falha("xrBeginFrame"))
    }

    fn end_frame(&mut self, display_time_ns: i64, layers: &[BackendLayer]) -> Result<()> {
        enum Pronta<'a> {
            Mundo(xr::CompositionLayerProjection<'a, xr::D3D12>),
            Quad(xr::CompositionLayerQuad<'a, xr::D3D12>),
            Curva(xr::CompositionLayerCylinderKHR<'a, xr::D3D12>),
        }
        let sumiu = VrError::Misuse("camada com uma swapchain que não existe");
        // Primeiro as vistas, que as camadas de projeção apontam.
        let mut vistas = Vec::with_capacity(layers.len());
        for l in layers {
            let BackendLayer::Projection { views, images } = l else {
                continue;
            };
            let [e, d] = [0, 1].map(|i| {
                let v = &views[i];
                self.recorte(images[i]).map(|r| {
                    xr::CompositionLayerProjectionView::new()
                        .pose(para_xr(v.pose))
                        .fov(xr::Fovf {
                            angle_left: v.fov.left,
                            angle_right: v.fov.right,
                            angle_up: v.fov.up,
                            angle_down: v.fov.down,
                        })
                        .sub_image(r)
                })
            });
            match (e, d) {
                (Some(e), Some(d)) => vistas.push([e, d]),
                _ => return Err(sumiu),
            }
        }
        use xr::CompositionLayerFlags as F;
        let modo = |alpha: &Alpha| match alpha {
            Alpha::Opaque => F::EMPTY,
            Alpha::Premultiplied => F::BLEND_TEXTURE_SOURCE_ALPHA,
            Alpha::Straight => F::BLEND_TEXTURE_SOURCE_ALPHA | F::UNPREMULTIPLIED_ALPHA,
        };
        let mut proximas = vistas.iter();
        let mut prontas = Vec::with_capacity(layers.len());
        for l in layers {
            match l {
                BackendLayer::Projection { .. } => {
                    let v = proximas.next().ok_or_else(|| sumiu.clone())?;
                    prontas.push(Pronta::Mundo(
                        xr::CompositionLayerProjection::new()
                            .space(&self.jogo)
                            .views(v),
                    ));
                }
                BackendLayer::Quad {
                    image,
                    pose,
                    size,
                    space,
                    alpha,
                } => {
                    let recorte = self.recorte(*image).ok_or_else(|| sumiu.clone())?;
                    prontas.push(Pronta::Quad(
                        xr::CompositionLayerQuad::new()
                            .layer_flags(modo(alpha))
                            .space(match space {
                                QuadSpace::World => &self.jogo,
                                QuadSpace::Head => &self.cabeca,
                            })
                            .eye_visibility(xr::EyeVisibility::BOTH)
                            .sub_image(recorte)
                            .pose(para_xr(*pose))
                            .size(xr::Extent2Df {
                                width: size.0,
                                height: size.1,
                            }),
                    ));
                }
                BackendLayer::Cylinder {
                    image,
                    pose,
                    radius,
                    angle,
                    aspect,
                    space,
                    alpha,
                } => {
                    let recorte = self.recorte(*image).ok_or_else(|| sumiu.clone())?;
                    prontas.push(Pronta::Curva(
                        xr::CompositionLayerCylinderKHR::new()
                            .layer_flags(modo(alpha))
                            .space(match space {
                                QuadSpace::World => &self.jogo,
                                QuadSpace::Head => &self.cabeca,
                            })
                            .eye_visibility(xr::EyeVisibility::BOTH)
                            .sub_image(recorte)
                            .pose(para_xr(*pose))
                            .radius(*radius)
                            .central_angle(*angle)
                            .aspect_ratio(*aspect),
                    ));
                }
            }
        }
        let camadas: Vec<&xr::CompositionLayerBase<'_, xr::D3D12>> = prontas
            .iter()
            .map(|p| match p {
                Pronta::Mundo(m) => &**m,
                Pronta::Quad(q) => &**q,
                Pronta::Curva(c) => &**c,
            })
            .collect();
        // Emprestar `self.quadros` junto com as camadas não dá: a chamada crua equivale.
        let fim = xr::sys::FrameEndInfo {
            ty: xr::sys::FrameEndInfo::TYPE,
            next: std::ptr::null(),
            display_time: xr::Time::from_nanos(display_time_ns),
            environment_blend_mode: self.mistura,
            layer_count: camadas.len() as u32,
            layers: camadas.as_ptr().cast(),
        };
        // SAFETY: cada referência aponta para uma camada completa, viva até o fim da função, e
        // `&CompositionLayerBase` tem a forma do ponteiro que o OpenXR espera.
        let r = unsafe { (self.instancia.fp().end_frame)(self.sessao.as_raw(), &fim) };
        conferir("xrEndFrame", r).map(drop)
    }

    fn vibrate(&mut self, hand: Hand, v: Vibration) -> Result<()> {
        let duracao = v.duration_ns.map_or(xr::Duration::MIN_HAPTIC, |ns| {
            xr::Duration::from_nanos(ns.max(1))
        });
        let evento = xr::HapticVibration::new()
            .duration(duracao)
            .frequency(v.frequency.unwrap_or(xr::FREQUENCY_UNSPECIFIED))
            .amplitude(v.strength);
        self.acoes
            .vibrar
            .apply_feedback(&self.sessao, self.acoes.maos[hand.index()], &evento)
            .map_err(falha("xrApplyHapticFeedback"))
    }

    fn stop_vibration(&mut self, hand: Hand) -> Result<()> {
        self.acoes
            .vibrar
            .stop_feedback(&self.sessao, self.acoes.maos[hand.index()])
            .map_err(falha("xrStopHapticFeedback"))
    }
}

/// O corpo visto pelo headset, por `XR_FB_body_tracking`.
struct Corpo {
    rastreio: xr::sys::BodyTrackerFB,
    funcoes: xr::raw::BodyTrackingFB,
    quantas: usize,
    /// Lê se a medida da pessoa vale.
    com_medida: bool,
}

impl Corpo {
    /// `None` = o headset não vê o corpo. Um corpo é um extra: a sessão abre sem ele.
    fn criar(
        instancia: &xr::Instance,
        sessao: &xr::Session<xr::D3D12>,
        suporte: BodySupport,
    ) -> Option<Self> {
        let funcoes = instancia
            .exts()
            .fb_body_tracking
            .filter(|_| suporte.torso)?;
        let abrir = |conjunto| {
            let info = xr::sys::BodyTrackerCreateInfoFB {
                ty: xr::sys::BodyTrackerCreateInfoFB::TYPE,
                next: std::ptr::null(),
                body_joint_set: conjunto,
            };
            let mut rastreio = xr::sys::BodyTrackerFB::from_raw(0);
            // SAFETY: sessão viva e estrutura completa.
            let r = unsafe { (funcoes.create_body_tracker)(sessao.as_raw(), &info, &mut rastreio) };
            conferir("xrCreateBodyTrackerFB", r).map(|_| rastreio)
        };
        let inteiro = suporte.legs.then(|| abrir(xr::BodyJointSetFB::FULL_BODY_M));
        let (rastreio, quantas) = match inteiro {
            Some(Ok(r)) => (r, CORPO_INTEIRO),
            _ => match abrir(xr::BodyJointSetFB::DEFAULT) {
                Ok(r) => (r, SO_TRONCO),
                Err(e) => {
                    tracing::warn!("o headset não entrega o corpo: {e}");
                    return None;
                }
            },
        };
        if let Some(f) = &instancia.exts().meta_body_tracking_fidelity {
            let alta = xr::BodyTrackingFidelityMETA::HIGH;
            // SAFETY: rastreio recém-criado.
            let r = unsafe { (f.request_body_tracking_fidelity)(rastreio, alta) };
            if let Err(e) = conferir("xrRequestBodyTrackingFidelityMETA", r) {
                tracing::debug!("corpo na qualidade comum: {e}");
            }
        }
        Some(Self {
            rastreio,
            funcoes,
            quantas,
            com_medida: instancia.exts().meta_body_tracking_calibration.is_some(),
        })
    }

    fn ler(&self, jogo: &xr::Space, tempo: xr::Time) -> Result<[Option<Vec3>; joint::COUNT]> {
        let nada = [None; joint::COUNT];
        let mut lugares = [xr::sys::BodyJointLocationFB::default(); CORPO_INTEIRO];
        let mut medida = xr::sys::BodyTrackingCalibrationStatusMETA {
            ty: xr::sys::BodyTrackingCalibrationStatusMETA::TYPE,
            next: std::ptr::null_mut(),
            status: xr::BodyTrackingCalibrationStateMETA::VALID,
        };
        let info = xr::sys::BodyJointsLocateInfoFB {
            ty: xr::sys::BodyJointsLocateInfoFB::TYPE,
            next: std::ptr::null(),
            base_space: jogo.as_raw(),
            time: tempo,
        };
        let mut saida = xr::sys::BodyJointLocationsFB {
            ty: xr::sys::BodyJointLocationsFB::TYPE,
            next: if self.com_medida {
                (&raw mut medida).cast()
            } else {
                std::ptr::null_mut()
            },
            is_active: xr::sys::FALSE,
            confidence: 0.0,
            joint_count: self.quantas as u32,
            joint_locations: lugares.as_mut_ptr(),
            skeleton_changed_count: 0,
            time: tempo,
        };
        // SAFETY: `lugares` tem pelo menos `joint_count` lugares, e tudo vive até o fim da chamada.
        let r = unsafe { (self.funcoes.locate_body_joints)(self.rastreio, &info, &mut saida) };
        conferir("xrLocateBodyJointsFB", r)?;
        let ativo: bool = saida.is_active.into();
        let vale = ativo
            && saida.confidence > 0.0
            && medida.status != xr::BodyTrackingCalibrationStateMETA::INVALID;
        if !vale {
            return Ok(nada);
        }
        Ok(JUNTAS.map(|i| {
            let l = lugares[..self.quantas].get(i)?;
            l.location_flags
                .contains(xr::SpaceLocationFlags::POSITION_VALID)
                .then(|| para_vec(l.pose.position))
        }))
    }
}

impl Drop for Corpo {
    fn drop(&mut self) {
        // SAFETY: criado por este objeto, e a sessão ainda existe (ver a ordem em `SessaoXr`).
        let _ = unsafe { (self.funcoes.destroy_body_tracker)(self.rastreio) };
    }
}

/// Os controles. Perfil principal: Touch (Quest 3). Reserva: o perfil simples da Khronos, que
/// todo runtime aceita, com gatilho, menu, poses e vibração.
struct Acoes {
    /// Os presos ao corpo, na ordem de [`tracker`]. `None` = o runtime não os aceita.
    rastreadores: Option<[xr::Space; tracker::COUNT]>,
    punho: [xr::Space; 2],
    mira: [xr::Space; 2],
    gatilho: xr::Action<f32>,
    lateral: xr::Action<f32>,
    analogico: xr::Action<xr::Vector2f>,
    analogico_clique: xr::Action<bool>,
    principal: xr::Action<bool>,
    secundario: xr::Action<bool>,
    menu: xr::Action<bool>,
    toque_gatilho: xr::Action<bool>,
    toque_analogico: xr::Action<bool>,
    toque_apoio: xr::Action<bool>,
    toque_principal: xr::Action<bool>,
    toque_secundario: xr::Action<bool>,
    vibrar: xr::Action<xr::Haptic>,
    maos: [xr::Path; 2],
    conjunto: xr::ActionSet,
}

impl Acoes {
    fn criar(instancia: &xr::Instance, sessao: &xr::Session<xr::D3D12>) -> Result<Self> {
        let caminho = |s: &str| instancia.string_to_path(s).map_err(falha("xrStringToPath"));
        let maos = [caminho("/user/hand/left")?, caminho("/user/hand/right")?];
        let conjunto = instancia
            .create_action_set("modbridge", "ModBridge", 0)
            .map_err(falha("xrCreateActionSet"))?;
        fn acao<T: xr::ActionTy>(
            conjunto: &xr::ActionSet,
            maos: &[xr::Path],
            nome: &str,
            titulo: &str,
        ) -> Result<xr::Action<T>> {
            conjunto
                .create_action(nome, titulo, maos)
                .map_err(falha("xrCreateAction"))
        }
        let c = &conjunto;
        let punho: xr::Action<xr::Posef> = acao(c, &maos, "grip_pose", "Punho")?;
        let mira: xr::Action<xr::Posef> = acao(c, &maos, "aim_pose", "Mira")?;
        let gatilho: xr::Action<f32> = acao(c, &maos, "trigger", "Gatilho")?;
        let lateral: xr::Action<f32> = acao(c, &maos, "squeeze", "Lateral")?;
        let analogico: xr::Action<xr::Vector2f> = acao(c, &maos, "stick", "Analógico")?;
        let analogico_clique = acao(c, &maos, "stick_click", "Apertar o analógico")?;
        let principal = acao(c, &maos, "primary", "Botão A ou X")?;
        let secundario = acao(c, &maos, "secondary", "Botão B ou Y")?;
        let menu = acao(c, &maos, "menu", "Menu")?;
        let toque_gatilho = acao(c, &maos, "trigger_touch", "Dedo no gatilho")?;
        let toque_analogico = acao(c, &maos, "stick_touch", "Dedo no analógico")?;
        let toque_apoio = acao(c, &maos, "thumbrest_touch", "Dedo no apoio")?;
        let toque_principal = acao(c, &maos, "primary_touch", "Dedo no A ou X")?;
        let toque_secundario = acao(c, &maos, "secondary_touch", "Dedo no B ou Y")?;
        let vibrar: xr::Action<xr::Haptic> = acao(c, &maos, "haptic", "Vibração")?;

        let mut touch = Vec::new();
        let mut simples = Vec::new();
        for (mao, principal_nome, secundario_nome) in [("left", "x", "y"), ("right", "a", "b")] {
            let p = |fim: &str| caminho(&format!("/user/hand/{mao}/{fim}"));
            let tecla = |t: &str, tipo: &str| p(&format!("input/{t}/{tipo}"));
            touch.extend([
                xr::Binding::new(&punho, p("input/grip/pose")?),
                xr::Binding::new(&mira, p("input/aim/pose")?),
                xr::Binding::new(&gatilho, p("input/trigger/value")?),
                xr::Binding::new(&lateral, p("input/squeeze/value")?),
                xr::Binding::new(&analogico, p("input/thumbstick")?),
                xr::Binding::new(&analogico_clique, p("input/thumbstick/click")?),
                xr::Binding::new(&principal, tecla(principal_nome, "click")?),
                xr::Binding::new(&secundario, tecla(secundario_nome, "click")?),
                xr::Binding::new(&toque_gatilho, p("input/trigger/touch")?),
                xr::Binding::new(&toque_analogico, p("input/thumbstick/touch")?),
                xr::Binding::new(&toque_apoio, p("input/thumbrest/touch")?),
                xr::Binding::new(&toque_principal, tecla(principal_nome, "touch")?),
                xr::Binding::new(&toque_secundario, tecla(secundario_nome, "touch")?),
                xr::Binding::new(&vibrar, p("output/haptic")?),
            ]);
            if mao == "left" {
                // Na direita o botão é do sistema.
                touch.push(xr::Binding::new(&menu, p("input/menu/click")?));
            }
            simples.extend([
                xr::Binding::new(&punho, p("input/grip/pose")?),
                xr::Binding::new(&mira, p("input/aim/pose")?),
                xr::Binding::new(&gatilho, p("input/select/click")?),
                xr::Binding::new(&menu, p("input/menu/click")?),
                xr::Binding::new(&vibrar, p("output/haptic")?),
            ]);
        }
        let sugerir = |perfil: &str, ligacoes: &[xr::Binding<'_>]| {
            instancia
                .suggest_interaction_profile_bindings(caminho(perfil)?, ligacoes)
                .map_err(falha("xrSuggestInteractionProfileBindings"))
        };
        let com_touch = sugerir("/interaction_profiles/oculus/touch_controller", &touch);
        if let Err(e) = &com_touch {
            tracing::warn!("o runtime recusou o perfil Touch: {e}");
        }
        // Um dos dois basta.
        sugerir("/interaction_profiles/khr/simple_controller", &simples).or(com_touch)?;
        let presos = instancia
            .exts()
            .htcx_vive_tracker_interaction
            .and_then(|_| {
                Self::rastreadores(instancia, &conjunto)
                    .inspect_err(|e| tracing::warn!("sem rastreadores no corpo: {e}"))
                    .ok()
            });
        sessao
            .attach_action_sets(&[&conjunto])
            .map_err(falha("xrAttachSessionActionSets"))?;
        let espacos = |a: &xr::Action<xr::Posef>| -> Result<[xr::Space; 2]> {
            let criar = |mao| {
                a.create_space(sessao, mao, xr::Posef::IDENTITY)
                    .map_err(falha("xrCreateActionSpace"))
            };
            Ok([criar(maos[0])?, criar(maos[1])?])
        };
        let rastreadores = presos.and_then(|(acao, papeis)| {
            let mut criados = Vec::with_capacity(tracker::COUNT);
            for papel in papeis {
                match acao.create_space(sessao, papel, xr::Posef::IDENTITY) {
                    Ok(e) => criados.push(e),
                    Err(e) => {
                        tracing::warn!("sem rastreadores no corpo: {e:?}");
                        return None;
                    }
                }
            }
            criados.try_into().ok()
        });
        Ok(Self {
            rastreadores,
            punho: espacos(&punho)?,
            mira: espacos(&mira)?,
            gatilho,
            lateral,
            analogico,
            analogico_clique,
            principal,
            secundario,
            menu,
            toque_gatilho,
            toque_analogico,
            toque_apoio,
            toque_principal,
            toque_secundario,
            vibrar,
            maos,
            conjunto,
        })
    }

    /// A ação dos rastreadores e o papel de cada um.
    fn rastreadores(
        instancia: &xr::Instance,
        conjunto: &xr::ActionSet,
    ) -> Result<(xr::Action<xr::Posef>, [xr::Path; tracker::COUNT])> {
        let caminho = |s: &str| instancia.string_to_path(s).map_err(falha("xrStringToPath"));
        let mut papeis = [xr::Path::NULL; tracker::COUNT];
        let mut poses = papeis;
        for (i, papel) in PAPEIS.iter().enumerate() {
            let papel = format!("/user/vive_tracker_htcx/role/{papel}");
            papeis[i] = caminho(&papel)?;
            poses[i] = caminho(&format!("{papel}/input/grip/pose"))?;
        }
        let acao: xr::Action<xr::Posef> = conjunto
            .create_action("body_tracker", "Rastreador no corpo", &papeis)
            .map_err(falha("xrCreateAction"))?;
        let ligacoes = poses.map(|p| xr::Binding::new(&acao, p));
        instancia
            .suggest_interaction_profile_bindings(
                caminho("/interaction_profiles/htc/vive_tracker_htcx")?,
                &ligacoes,
            )
            .map_err(falha("xrSuggestInteractionProfileBindings"))?;
        Ok((acao, papeis))
    }

    fn ler(
        &self,
        sessao: &xr::Session<xr::D3D12>,
        jogo: &xr::Space,
        tempo: xr::Time,
    ) -> Result<InputState> {
        sessao
            .sync_actions(&[xr::ActiveActionSet::new(&self.conjunto)])
            .map_err(falha("xrSyncActions"))?;
        let mut estado = InputState::default();
        for (i, saida) in estado.hands.iter_mut().enumerate() {
            let mao = self.maos[i];
            let eixo = |a: &xr::Action<f32>| {
                a.state(sessao, mao)
                    .map(|s| {
                        if s.is_active {
                            s.current_state.clamp(0.0, 1.0)
                        } else {
                            0.0
                        }
                    })
                    .map_err(falha("xrGetActionStateFloat"))
            };
            let botao = |a: &xr::Action<bool>| {
                a.state(sessao, mao)
                    .map(|s| s.is_active && s.current_state)
                    .map_err(falha("xrGetActionStateBoolean"))
            };
            let analogico = self
                .analogico
                .state(sessao, mao)
                .map_err(falha("xrGetActionStateVector2f"))?;
            let (onde, rapidez) = self.punho[i]
                .relate(jogo, tempo)
                .map_err(falha("xrLocateSpace"))?;
            let mira = self.mira[i]
                .locate(jogo, tempo)
                .map_err(falha("xrLocateSpace"))?;
            let tem = |f| rapidez.velocity_flags.contains(f);
            *saida = HandInput {
                grip: localizada(&onde).map(|pose| Grip {
                    pose,
                    velocity: tem(xr::SpaceVelocityFlags::LINEAR_VALID)
                        .then(|| para_vec(rapidez.linear_velocity)),
                    angular_velocity: tem(xr::SpaceVelocityFlags::ANGULAR_VALID)
                        .then(|| para_vec(rapidez.angular_velocity)),
                }),
                aim: localizada(&mira),
                trigger: eixo(&self.gatilho)?,
                squeeze: eixo(&self.lateral)?,
                stick: if analogico.is_active {
                    [analogico.current_state.x, analogico.current_state.y]
                } else {
                    [0.0; 2]
                },
                stick_click: botao(&self.analogico_clique)?,
                primary: botao(&self.principal)?,
                secondary: botao(&self.secundario)?,
                menu: botao(&self.menu)?,
                menu_taken: false,
                touch: Touches {
                    trigger: botao(&self.toque_gatilho)?,
                    stick: botao(&self.toque_analogico)?,
                    thumbrest: botao(&self.toque_apoio)?,
                    primary: botao(&self.toque_principal)?,
                    secondary: botao(&self.toque_secundario)?,
                },
            };
        }
        Ok(estado)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn nome_longo_e_cortado_sem_quebrar_letra() {
        assert_eq!(cortar("ação", 3), "aç");
        assert_eq!(cortar("ação", 2), "a");
        assert_eq!(cortar("jogo", 100), "jogo");
    }

    #[test]
    fn perdas_viram_os_erros_certos() {
        assert_eq!(
            falha("x")(xr::sys::Result::ERROR_SESSION_LOST),
            VrError::SessionLost
        );
        assert_eq!(
            falha("x")(xr::sys::Result::ERROR_INSTANCE_LOST),
            VrError::InstanceLost
        );
        assert!(
            falha("x")(xr::sys::Result::ERROR_RUNTIME_FAILURE)
                .to_string()
                .contains("RUNTIME_FAILURE")
        );
    }

    #[test]
    fn pose_vai_e_volta() {
        let p = Pose::new(Vec3::new(1.0, 2.0, 3.0), Quat::from_yaw(0.4));
        assert!(para_pose(para_xr(p)).position.distance(p.position) < 1e-6);
        // O OpenXR recusa rotação não unitária.
        let q = para_xr(Pose::new(Vec3::ZERO, Quat::new(0.0, 0.0, 0.0, 9.0))).orientation;
        assert_eq!(q.w, 1.0);
    }
}
