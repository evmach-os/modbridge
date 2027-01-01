//! De uma captura para os dois olhos.
//!
//! O jogo diz como fez cada imagem ([`Shot`]); a captura junta os pares; uma [`Stage`] decide o que cada olho recebe.
//! As poses e campos de visão aqui são os de `mb_vr::head::EYES`: os olhos de verdade, sem a correção do olhar.

use std::sync::Arc;

use mb_vr::math::{Fov, Pose};
use mb_vr::{Eye, View};
use windows::Win32::Graphics::Direct3D12::{
    D3D12_RESOURCE_STATES, ID3D12CommandQueue, ID3D12Device, ID3D12Resource,
};
use windows::core::Result;

use crate::capture::Picture;
use crate::config::StereoMode;
use crate::rebuild::Rebuild;
use crate::wrist::Layout;

/// Como o jogo fez a imagem que está mostrando. A imagem inteira ocupa o campo de visão informado.
#[derive(Debug, Clone, Copy, PartialEq)]
pub enum Shot {
    /// A de um olho só. As duas do par têm o mesmo `pair` e vêm uma depois da outra, em qualquer ordem.
    Half { pair: u64, eye: Eye, view: View },
    /// Só a do olho principal (`mb_vr::head::Eyes::main`), feita com a câmera `image`, de lente larga: cobre também o que
    /// o outro enxerga. `views` são os dois olhos do mesmo instante, virados para onde ela olha.
    One {
        main: Eye,
        image: View,
        views: [View; 2],
    },
    /// A mesma imagem serve aos dois.
    Same { views: [View; 2] },
    /// Os dois olhos numa imagem só: o esquerdo na metade esquerda e o direito na outra.
    Both { views: [View; 2] },
}

/// A profundidade do mesmo quadro da imagem.
#[derive(Debug, Clone)]
pub struct Depth {
    /// Textura 2D sem MSAA, no device do jogo. Vale a primeira subimagem.
    pub texture: ID3D12Resource,
    /// O estado dela neste ponto da fila do jogo. Volta a ele depois da cópia.
    pub state: D3D12_RESOURCE_STATES,
    pub near: f32,
    /// `None` = infinito.
    pub far: Option<f32>,
    /// Perto = 1 e longe = 0.
    pub reversed: bool,
    /// A parte usada: esquerda, topo, largura e altura.
    pub area: [u32; 4],
    pub hands: Option<Hands>,
    /// A câmera da imagem no mundo do jogo, em metros e com os nossos eixos. `None` = só se conhece a cabeça: andar sem ela
    /// passa despercebido.
    pub camera: Option<Pose>,
    /// Para os quadros entre os do jogo.
    pub motion: Option<Motion>,
}

/// Os vetores de movimento da mesma imagem, com o movimento da câmera incluído. Por ponto, de onde ele veio. Com uma imagem
/// por olho, desde a anterior do mesmo olho.
#[derive(Debug, Clone)]
pub struct Motion {
    /// Como em [`Depth`]: textura, estado e parte usada.
    pub texture: ID3D12Resource,
    pub state: D3D12_RESOURCE_STATES,
    pub area: [u32; 4],
    /// Vetor vezes isto = quanto andar para achar o ponto na imagem anterior, em partes da imagem inteira, para a direita e
    /// para baixo.
    pub scale: [f32; 2],
}

/// As mãos e a arma de quem joga, quando o jogo as desenha com outra projeção, espremidas perto da câmera.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Hands {
    /// São delas as profundidades maiores que esta.
    pub beyond: f32,
    /// Profundidade → 1/metros: `[0] * p + [1]`.
    pub inverse_metres: [f32; 2],
}

/// Uma imagem com alfa por cima da do jogo, como o HUD dele. Entra depois de a imagem de cada olho estar pronta.
#[derive(Debug, Clone)]
pub struct Overlay {
    /// Textura 2D RGBA de 8 bits em sRGB, sem MSAA, em `COMMON`, no device do jogo. A cor já vem multiplicada pelo alfa.
    pub texture: ID3D12Resource,
    pub place: Place,
    /// O que vai para a mão, se a pessoa quiser: ver [`crate::wrist`]. `None` = tudo fica na tela.
    pub wrist: Option<&'static Layout>,
}

/// Onde fica a [`Overlay`].
#[derive(Debug, Clone, Copy, PartialEq)]
pub enum Place {
    /// Num painel parado diante da cabeça, igual para os dois olhos. Em metros; a altura sai da proporção da textura.
    Panel { distance: f32, width: f32 },
    /// O mesmo painel, com um desenho por olho: a metade de cima da textura é a do esquerdo, e a de baixo a do direito.
    /// Serve quando uma parte está mais longe ou mais perto que o painel.
    EachPanel { distance: f32, width: f32 },
    /// Sobre a imagem do jogo, ponto a ponto: o jogo já a desenhou no lugar certo para cada olho.
    Image,
}

impl Place {
    /// O painel de sempre para o HUD inteiro de um jogo: cabe na vista, perto o bastante para ler.
    pub const AHEAD: Self = Self::Panel {
        distance: 1.6,
        width: 2.2,
    };
}

/// Perguntada em todo `Present` copiado, na thread do jogo: rápida e sem espera. `None` = o jogo não sabe.
pub type ImageShot = Arc<dyn Fn() -> Option<Shot> + Send + Sync>;
/// Idem, para a profundidade. Responda só quando ela for usada: cada cópia custa memória e tempo de GPU.
pub type ImageDepth = Arc<dyn Fn() -> Option<Depth> + Send + Sync>;
/// Idem, para a camada do mesmo quadro. `None` = a imagem do jogo já tem tudo.
pub type ImageOverlay = Arc<dyn Fn() -> Option<Overlay> + Send + Sync>;
/// O modo de 3D pedido. `false` = o jogo não tem esse modo. Roda na thread de controle.
pub type OnStereo = Arc<dyn Fn(StereoMode) -> bool + Send + Sync>;
/// Este modo está desligado por segurança? Roda na thread de controle.
pub type StereoLocked = OnStereo;

/// A câmera de uma imagem, no espaço da sessão.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Seen {
    pub pose: Pose,
    /// `None` = o da câmera do jogo (`mb_vr::head::FOLLOWING`).
    pub fov: Option<Fov>,
}

impl From<View> for Seen {
    fn from(v: View) -> Self {
        Self {
            pose: v.pose,
            fov: Some(v.fov),
        }
    }
}

/// O que cada olho recebe.
pub struct Eyes {
    pub left: ID3D12Resource,
    /// `None` = a mesma do esquerdo.
    pub right: Option<ID3D12Resource>,
    /// `None` = pose desconhecida: a imagem só serve para a tela parada.
    pub seen: Option<[Seen; 2]>,
    /// A parte da textura que cada olho usa.
    pub part: [Part; 2],
}

/// Que parte de uma textura vale.
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub enum Part {
    #[default]
    Whole,
    LeftHalf,
    RightHalf,
    /// Esquerda, topo, direita e baixo, de 0 a 1.
    Window([f32; 4]),
}

impl Part {
    pub(crate) fn window(self) -> [f32; 4] {
        match self {
            Self::Whole => [0.0, 0.0, 1.0, 1.0],
            Self::LeftHalf => [0.0, 0.0, 0.5, 1.0],
            Self::RightHalf => [0.5, 0.0, 1.0, 1.0],
            Self::Window(w) => w,
        }
    }

    /// Quantos pontos ela tem numa textura de `size`.
    pub(crate) fn size(self, size: (u32, u32)) -> (u32, u32) {
        let [l, t, r, b] = self.window();
        let side = |all: u32, part: f32| ((all as f32 * part) as u32).max(1);
        (side(size.0, r - l), side(size.1, b - t))
    }
}

/// Transforma uma captura nas imagens dos olhos. Roda na thread de VR.
///
/// As texturas devolvidas têm a cor no formato da captura e ficam em `COMMON`. Quem desenhar uma nova usa a fila de VR,
/// para ela estar pronta antes de ser lida, e só a reaproveita depois que a GPU terminar.
pub trait Stage {
    /// `gaze`: para uma imagem sem [`Shot`], onde estavam os olhos e para onde a câmera olhava.
    fn eyes(&mut self, picture: &Picture, gaze: Option<[Pose; 2]>) -> Result<Eyes>;

    /// O que houve desde a última pergunta, para o log.
    fn report(&mut self) -> Option<String> {
        None
    }
}

/// `queue`: a fila de VR.
pub fn stage(
    mode: StereoMode,
    device: &ID3D12Device,
    queue: &ID3D12CommandQueue,
) -> Result<Box<dyn Stage>> {
    Ok(match mode {
        StereoMode::Mono => Box::new(SameImage),
        StereoMode::Full => Box::new(EachEye),
        StereoMode::Depth => Box::new(Rebuild::new(device, queue)?),
    })
}

/// A mesma imagem nos dois olhos.
pub struct SameImage;

impl Stage for SameImage {
    fn eyes(&mut self, picture: &Picture, gaze: Option<[Pose; 2]>) -> Result<Eyes> {
        let seen = match picture.left.shot {
            Some(Shot::Half { view, .. }) => Some([view.into(); 2]),
            Some(Shot::One { image, .. }) => Some([image.into(); 2]),
            Some(Shot::Same { views }) => Some(views.map(Seen::from)),
            Some(Shot::Both { views }) => {
                // Sem um olho por imagem, vale o esquerdo para os dois.
                return Ok(Eyes {
                    left: picture.left.texture.clone(),
                    right: None,
                    seen: Some([views[0].into(); 2]),
                    part: [Part::LeftHalf; 2],
                });
            }
            None => gaze.map(|g| g.map(|pose| Seen { pose, fov: None })),
        };
        Ok(Eyes {
            left: picture.left.texture.clone(),
            right: None,
            seen,
            part: Default::default(),
        })
    }
}

/// Cada olho com a imagem que o jogo fez para ele. Enquanto o jogo só manda uma, vale para os dois.
struct EachEye;

impl Stage for EachEye {
    fn eyes(&mut self, picture: &Picture, gaze: Option<[Pose; 2]>) -> Result<Eyes> {
        if let Some(Shot::Both { views }) = picture.left.shot {
            return Ok(Eyes {
                left: picture.left.texture.clone(),
                right: Some(picture.left.texture.clone()),
                seen: Some(views.map(Seen::from)),
                part: [Part::LeftHalf, Part::RightHalf],
            });
        }
        let mut eyes = SameImage.eyes(picture, gaze)?;
        if let Some(right) = &picture.right
            && let (Some(Shot::Half { view, .. }), Some(seen)) = (right.shot, &mut eyes.seen)
        {
            eyes.right = Some(right.texture.clone());
            seen[1] = view.into();
        }
        Ok(eyes)
    }
}
