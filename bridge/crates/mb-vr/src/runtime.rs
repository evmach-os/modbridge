//! O que a sessão espera de um runtime de VR. O de verdade é o [`crate::openxr`]; o dos testes,
//! o [`crate::fake`].

use crate::body::{BodyInput, BodySupport};
use crate::error::Result;
use crate::math::{Fov, Pose, Vec3};
use crate::origin::{BaseSpace, Origin};

/// Textura de uma swapchain. O runtime falso não tem nenhuma.
#[cfg(windows)]
pub type Texture = windows::Win32::Graphics::Direct3D12::ID3D12Resource;
#[cfg(not(windows))]
pub type Texture = ();

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum Eye {
    Left,
    Right,
}

impl Eye {
    pub const BOTH: [Self; 2] = [Self::Left, Self::Right];

    pub fn index(self) -> usize {
        self as usize
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum Hand {
    Left,
    Right,
}

impl Hand {
    pub const BOTH: [Self; 2] = [Self::Left, Self::Right];

    pub fn index(self) -> usize {
        self as usize
    }
}

/// Dados que não mudam durante a sessão.
#[derive(Debug, Clone, PartialEq, Default)]
pub struct RuntimeInfo {
    pub runtime: String,
    pub headset: String,
    /// Tamanho por olho sugerido pelo runtime, em pixels.
    pub recommended_size: (u32, u32),
    pub max_size: (u32, u32),
    /// Formato DXGI das swapchains.
    pub format: u32,
    /// Existe um espaço com o chão conhecido.
    pub has_stage: bool,
    /// Aceita [`BackendLayer::Cylinder`] (`XR_KHR_composition_layer_cylinder`).
    pub curved_layers: bool,
    /// O que ele diz do corpo da pessoa.
    pub body: BodySupport,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum SessionState {
    Idle,
    Ready,
    Synchronized,
    Visible,
    Focused,
    Stopping,
    Exiting,
    LossPending,
}

#[derive(Debug, Clone, PartialEq)]
pub enum RuntimeEvent {
    State(SessionState),
    InstanceLost,
    /// O usuário recentralizou pelo headset. Vale a partir deste instante.
    RecenterPending {
        at_ns: i64,
    },
    /// Controles em uso: um caminho de perfil OpenXR por mão, vazio se não há controle.
    ControllersChanged([String; 2]),
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct FrameTiming {
    /// Quando o quadro vai aparecer no headset, no relógio do OpenXR.
    pub display_time_ns: i64,
    pub period_ns: i64,
    /// Falso com o headset fora da cabeça: não vale a pena desenhar.
    pub should_render: bool,
}

/// Câmera de um olho.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct View {
    pub pose: Pose,
    pub fov: Fov,
}

/// Punho: onde a mão segura.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Grip {
    pub pose: Pose,
    /// m/s, no espaço do jogo. A sessão calcula quando o runtime não informa.
    pub velocity: Option<Vec3>,
    /// rad/s, no espaço do jogo.
    pub angular_velocity: Option<Vec3>,
}

/// Dedo encostado, sem apertar.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct Touches {
    pub trigger: bool,
    pub stick: bool,
    pub thumbrest: bool,
    pub primary: bool,
    pub secondary: bool,
}

/// Uma mão neste quadro. Sem foco ou sem controle, fica tudo zerado e sem pose.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct HandInput {
    pub grip: Option<Grip>,
    /// Raio para apontar: a frente é -Z.
    pub aim: Option<Pose>,
    /// Indicador, de 0 a 1.
    pub trigger: f32,
    /// Lateral (dedo médio), de 0 a 1.
    pub squeeze: f32,
    /// Direita e cima positivos, de -1 a 1.
    pub stick: [f32; 2],
    pub stick_click: bool,
    /// X na esquerda, A na direita.
    pub primary: bool,
    /// Y na esquerda, B na direita.
    pub secondary: bool,
    /// Só existe na mão esquerda do Touch.
    pub menu: bool,
    /// O aperto do menu, ou o último, já serviu ao ModBridge: soltar não é um toque para o jogo. Vale até o próximo aperto, para quem
    /// lê de vez em quando não o perder.
    pub menu_taken: bool,
    pub touch: Touches,
}

#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct InputState {
    pub hands: [HandInput; 2],
}

impl InputState {
    pub fn hand(&self, hand: Hand) -> &HandInput {
        &self.hands[hand.index()]
    }
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Vibration {
    /// De 0 a 1.
    pub strength: f32,
    /// `None` = o pulso mais curto que o controle aceita.
    pub duration_ns: Option<i64>,
    /// Hz. `None` = o runtime escolhe.
    pub frequency: Option<f32>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub struct SwapchainId(pub u32);

/// Onde uma camada quad fica presa.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum QuadSpace {
    /// No espaço do jogo: a tela virtual fica parada no mundo.
    #[default]
    World,
    /// Na cabeça. Cansa a vista se usada para muita coisa.
    Head,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Alpha {
    #[default]
    Opaque,
    /// Cor já multiplicada pelo alfa.
    Premultiplied,
    Straight,
}

/// Camada entregue ao runtime, já conferida pela sessão.
#[derive(Debug, Clone, Copy, PartialEq)]
pub enum BackendLayer {
    Projection {
        views: [View; 2],
        images: [SwapchainId; 2],
    },
    Quad {
        image: SwapchainId,
        /// O centro do quad; a frente visível aponta para +Z da pose.
        pose: Pose,
        /// Largura e altura em metros.
        size: (f32, f32),
        space: QuadSpace,
        alpha: Alpha,
    },
    /// Retângulo curvado. Só com [`RuntimeInfo::curved_layers`].
    Cylinder {
        image: SwapchainId,
        /// O centro do cilindro; o meio da imagem fica em -Z da pose, visto de dentro.
        pose: Pose,
        /// Em metros.
        radius: f32,
        /// Quanto a imagem ocupa do cilindro, em radianos.
        angle: f32,
        /// Largura (ao longo da curva) dividida pela altura.
        aspect: f32,
        space: QuadSpace,
        alpha: Alpha,
    },
}

/// Conexão com um runtime: abre sessões.
pub trait Runtime {
    fn open(&mut self) -> Result<Box<dyn Backend>>;
}

/// Uma sessão aberta. Quem garante a ordem das chamadas é o [`crate::VrSession`]. Ao ser
/// descartada, espera a GPU e libera tudo.
pub trait Backend: Send {
    fn info(&self) -> &RuntimeInfo;
    fn poll_event(&mut self) -> Result<Option<RuntimeEvent>>;
    fn begin_session(&mut self) -> Result<()>;
    fn end_session(&mut self) -> Result<()>;
    fn request_exit(&mut self) -> Result<()>;

    fn create_swapchain(&mut self, width: u32, height: u32) -> Result<SwapchainId>;
    /// Espera a GPU antes de destruir.
    fn destroy_swapchain(&mut self, id: SwapchainId);
    fn images(&self, id: SwapchainId) -> &[Texture];
    /// Pega a próxima imagem e espera o compositor soltá-la.
    fn acquire(&mut self, id: SwapchainId) -> Result<usize>;
    fn release(&mut self, id: SwapchainId) -> Result<()>;

    fn set_origin(&mut self, origin: Origin) -> Result<()>;
    /// A cabeça vista de uma base do runtime, sem o nosso deslocamento.
    fn locate_head(&mut self, base: BaseSpace, time_ns: i64) -> Result<Option<Pose>>;
    /// Os olhos no espaço do jogo. `None` sem rastreamento.
    fn locate_views(&mut self, time_ns: i64) -> Result<Option<[View; 2]>>;
    fn read_input(&mut self, time_ns: i64) -> Result<InputState>;
    /// O corpo da pessoa, no espaço do jogo. Sempre depois de [`Self::read_input`], que atualiza os rastreadores.
    fn read_body(&mut self, _time_ns: i64) -> Result<BodyInput> {
        Ok(BodyInput::default())
    }

    /// Bloqueia até a hora de começar o quadro.
    fn wait_frame(&mut self) -> Result<FrameTiming>;
    fn begin_frame(&mut self) -> Result<()>;
    fn end_frame(&mut self, display_time_ns: i64, layers: &[BackendLayer]) -> Result<()>;

    fn vibrate(&mut self, hand: Hand, vibration: Vibration) -> Result<()>;
    fn stop_vibration(&mut self, hand: Hand) -> Result<()>;
}
