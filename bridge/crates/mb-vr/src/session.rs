//! A sessão de VR: estados, ciclo do quadro, imagens dos olhos, camadas e recentralizar.
//!
//! Uso, a cada quadro:
//!
//! ```no_run
//! # use mb_vr::{Eye, Layer, VrSession};
//! # fn exemplo(vr: &mut VrSession) -> mb_vr::Result<()> {
//! if let Some(quadro) = vr.begin_frame()? {
//!     let mut camadas = Vec::new();
//!     if let (true, Some(views)) = (quadro.should_render, quadro.views) {
//!         for olho in Eye::BOTH {
//!             let imagem = vr.acquire_eye(olho)?;
//!             // desenhar `imagem` com `views[olho.index()]` e enviar para a fila do D3D12
//!             vr.release_eye(olho)?;
//!         }
//!         camadas.push(Layer::Projection { views });
//!     }
//!     vr.end_frame(&camadas)?;
//! }
//! # Ok(())
//! # }
//! ```
//!
//! A espera do quadro bloqueia. Não chame com uma trava que a thread de desenho também use.

use std::sync::Mutex;
use std::time::{Duration, Instant};

use crate::body::BodyInput;
use crate::error::{Result, VrError};
use crate::gesture::VelocityTracker;
use crate::math::Pose;
use crate::origin::{Origin, Posture};
use crate::runtime::*;

#[derive(Debug, Clone, PartialEq)]
pub struct SessionConfig {
    pub posture: Posture,
    /// Altura dos olhos em pé, em metros. Só vale quando o runtime não conhece o chão.
    pub eye_height: f32,
    /// Multiplica o tamanho sugerido por olho.
    pub resolution_scale: f32,
}

impl Default for SessionConfig {
    fn default() -> Self {
        Self {
            posture: Posture::default(),
            eye_height: 1.6,
            resolution_scale: 1.0,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum EndReason {
    /// O usuário saiu ou o runtime pediu para fechar. Não reabrir sozinho.
    Exit,
    /// Dá para abrir outra sessão no mesmo runtime.
    SessionLost,
    /// É preciso conectar ao runtime de novo.
    InstanceLost,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Phase {
    /// Aberta, mas o headset não está em uso. [`VrSession::begin_frame`] devolve `None`.
    Idle,
    /// Rodando, sem aparecer ainda.
    Synchronized,
    /// Aparece, mas os controles são do menu do headset.
    Visible,
    /// Aparece e recebe os controles.
    Focused,
    /// Acabou: descarte a sessão.
    Ended(EndReason),
}

/// Tudo o que é preciso para desenhar e simular um quadro. Poses no espaço do jogo
/// (ver [`crate::origin`]), previstas para o instante em que a imagem aparece.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Frame {
    pub display_time_ns: i64,
    pub period_ns: i64,
    pub should_render: bool,
    /// Um por olho, na ordem de [`Eye`]. `None` sem rastreamento da cabeça.
    pub views: Option<[View; 2]>,
    pub head: Option<Pose>,
    pub input: InputState,
    /// Vazio se o runtime não vê o corpo ou se os controles são do menu do headset.
    pub body: BodyInput,
}

/// Imagem para desenhar. Entregue em estado `RENDER_TARGET`, e devolvida no mesmo.
#[derive(Debug, Clone)]
pub struct TargetImage {
    /// Posição em [`VrSession::eye_images`] ou [`VrSession::quad_images`].
    pub index: usize,
    pub width: u32,
    pub height: u32,
    /// `None` só no runtime falso. O recurso pode ser `TYPELESS`: crie a vista com
    /// [`RuntimeInfo::format`].
    pub texture: Option<Texture>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub struct QuadId(u32);

#[derive(Debug, Clone, Copy, PartialEq)]
pub enum Layer {
    /// O mundo nos dois olhos. `views` são as câmeras com que a imagem foi desenhada.
    Projection { views: [View; 2] },
    /// O mundo nos dois olhos, com superfícies de [`VrSession::create_quad`]: do tamanho que quiser, e podem ser a
    /// mesma. A imagem inteira ocupa o `fov`; em volta fica preto.
    Eyes {
        views: [View; 2],
        images: [QuadId; 2],
    },
    /// Retângulo plano: HUD ou tela virtual.
    Quad {
        quad: QuadId,
        /// O centro; a face visível aponta para +Z da pose.
        pose: Pose,
        /// Largura e altura em metros.
        size: (f32, f32),
        space: QuadSpace,
        alpha: Alpha,
    },
    /// Retângulo curvado, visto de dentro. Só com [`RuntimeInfo::curved_layers`].
    Cylinder {
        quad: QuadId,
        /// O centro do cilindro; o meio da imagem fica em -Z da pose.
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

struct Cadeia {
    id: SwapchainId,
    width: u32,
    height: u32,
    na_mao: bool,
    /// Já recebeu uma imagem inteira: pode ir numa camada.
    pronta: bool,
}

/// O que a sessão aberta neste processo diz de si.
#[derive(Debug, Clone, PartialEq)]
pub struct Current {
    pub runtime: String,
    pub headset: String,
    pub posture: Posture,
    pub period_ns: i64,
}

/// A última sessão que entregou um quadro, para quem está fora da thread de VR. Não diz se ela ainda está aberta.
pub static CURRENT: Mutex<Option<Current>> = Mutex::new(None);

pub struct VrSession {
    backend: Box<dyn Backend>,
    config: SessionConfig,
    fase: Phase,
    /// Entre `begin_session` e `end_session`.
    rodando: bool,
    quadro: Option<FrameTiming>,
    olhos: [Cadeia; 2],
    quads: Vec<Option<Cadeia>>,
    origem: Origin,
    /// Recentralizar no primeiro quadro com cabeça a partir deste instante.
    recentrar_em: Option<i64>,
    velocidade: [VelocityTracker; 2],
    /// A leitura do corpo falhou: não tenta de novo nesta sessão.
    sem_corpo: bool,
}

impl VrSession {
    /// Abre a sessão e cria as imagens dos olhos. O headset pode ainda não estar na cabeça.
    pub fn open(runtime: &mut dyn Runtime, config: SessionConfig) -> Result<Self> {
        let mut backend = runtime.open()?;
        let info = backend.info().clone();
        let (width, height) = tamanho(&info, config.resolution_scale);
        let mut olho = || -> Result<Cadeia> {
            Ok(Cadeia {
                id: backend.create_swapchain(width, height)?,
                width,
                height,
                na_mao: false,
                pronta: false,
            })
        };
        let olhos = [olho()?, olho()?];
        let origem = Origin::initial(config.posture, info.has_stage, config.eye_height);
        backend.set_origin(origem)?;
        tracing::info!(runtime = %info.runtime, headset = %info.headset, width, height,
            chao = info.has_stage, "sessão de VR aberta");
        Ok(Self {
            backend,
            config,
            fase: Phase::Idle,
            rodando: false,
            quadro: None,
            olhos,
            quads: Vec::new(),
            origem,
            recentrar_em: Some(i64::MIN),
            velocidade: Default::default(),
            sem_corpo: !info.body.any(),
        })
    }

    pub fn phase(&self) -> Phase {
        self.fase
    }

    pub fn info(&self) -> &RuntimeInfo {
        self.backend.info()
    }

    pub fn eye_size(&self) -> (u32, u32) {
        (self.olhos[0].width, self.olhos[0].height)
    }

    /// Todas as imagens de um olho, para criar as vistas de antemão.
    pub fn eye_images(&self, eye: Eye) -> &[Texture] {
        self.backend.images(self.olhos[eye.index()].id)
    }

    pub fn posture(&self) -> Posture {
        self.config.posture
    }

    pub fn origin(&self) -> Origin {
        self.origem
    }

    /// Põe a frente do jogo para onde o usuário olha, no próximo quadro com rastreamento.
    pub fn recenter(&mut self) {
        self.recentrar_em = Some(i64::MIN);
    }

    /// Troca a postura e recentraliza.
    pub fn set_posture(&mut self, posture: Posture) -> Result<()> {
        if posture == self.config.posture {
            return Ok(());
        }
        self.config.posture = posture;
        let o = Origin::initial(posture, self.info().has_stage, self.config.eye_height);
        self.mudar_origem(o)?;
        self.recenter();
        Ok(())
    }

    fn mudar_origem(&mut self, origem: Origin) -> Result<()> {
        let r = self.backend.set_origin(origem);
        self.notar(r)?;
        self.origem = origem;
        // As posições antigas são de outro espaço.
        self.velocidade.iter_mut().for_each(VelocityTracker::reset);
        Ok(())
    }

    /// Guarda a perda da sessão, venha de onde vier.
    fn notar<T>(&mut self, r: Result<T>) -> Result<T> {
        match &r {
            Err(VrError::SessionLost) => self.terminar(EndReason::SessionLost),
            Err(VrError::InstanceLost) => self.terminar(EndReason::InstanceLost),
            _ => {}
        }
        r
    }

    fn terminar(&mut self, motivo: EndReason) {
        if !matches!(self.fase, Phase::Ended(_)) {
            tracing::info!(?motivo, "sessão de VR terminou");
            self.fase = Phase::Ended(motivo);
        }
        self.rodando = false;
        self.quadro = None;
    }

    /// Lê os avisos do runtime. [`Self::begin_frame`] já faz isto; chame à parte só se for
    /// ficar sem desenhar.
    pub fn poll(&mut self) -> Result<Phase> {
        while !matches!(self.fase, Phase::Ended(_)) {
            let r = self.backend.poll_event();
            let Some(evento) = self.notar(r)? else { break };
            match evento {
                RuntimeEvent::State(s) => self.mudar_estado(s)?,
                RuntimeEvent::InstanceLost => self.terminar(EndReason::InstanceLost),
                RuntimeEvent::RecenterPending { at_ns } => self.recentrar_em = Some(at_ns),
                RuntimeEvent::ControllersChanged([esquerda, direita]) => {
                    tracing::info!(%esquerda, %direita, "controles de VR")
                }
            }
        }
        Ok(self.fase)
    }

    fn mudar_estado(&mut self, estado: SessionState) -> Result<()> {
        tracing::debug!(?estado, "estado da sessão de VR");
        match estado {
            SessionState::Idle => self.fase = Phase::Idle,
            SessionState::Ready => {
                if !self.rodando {
                    let r = self.backend.begin_session();
                    self.notar(r)?;
                    self.rodando = true;
                }
            }
            SessionState::Synchronized => self.fase = Phase::Synchronized,
            SessionState::Visible => self.fase = Phase::Visible,
            SessionState::Focused => self.fase = Phase::Focused,
            SessionState::Stopping => {
                self.fase = Phase::Idle;
                if std::mem::take(&mut self.rodando) {
                    let r = self.backend.end_session();
                    self.notar(r)?;
                }
            }
            SessionState::Exiting => self.terminar(EndReason::Exit),
            SessionState::LossPending => self.terminar(EndReason::SessionLost),
        }
        Ok(())
    }

    /// Espera a hora do próximo quadro e devolve as poses previstas. `None` quando não há o
    /// que desenhar: veja [`Self::phase`] e, se não acabou, tente de novo em alguns
    /// milissegundos (nesse caso não há espera).
    pub fn begin_frame(&mut self) -> Result<Option<Frame>> {
        if self.quadro.is_some() {
            tracing::warn!("quadro de VR anterior não foi terminado; saiu vazio");
            self.end_frame(&[])?;
        }
        match self.comecar() {
            // Quem chama vê a perda pela fase; não é erro do quadro.
            Err(e) if e.is_lost() => Ok(None),
            r => r,
        }
    }

    fn comecar(&mut self) -> Result<Option<Frame>> {
        self.poll()?;
        if !self.rodando {
            return Ok(None);
        }
        let r = self.backend.wait_frame();
        let tempo = self.notar(r)?;
        let r = self.backend.begin_frame();
        self.notar(r)?;
        self.quadro = Some(tempo);
        match self.ler_quadro(tempo) {
            Ok(q) => {
                self.apresentar(q.period_ns);
                Ok(Some(q))
            }
            Err(e) => {
                // O runtime exige o fim de todo quadro começado.
                let _ = self.end_frame(&[]);
                self.notar(Err(e))
            }
        }
    }

    fn apresentar(&self, period_ns: i64) {
        let Ok(mut current) = CURRENT.try_lock() else {
            return;
        };
        let (info, posture) = (self.info(), self.config.posture);
        let same = current.as_ref().is_some_and(|c| {
            c.period_ns == period_ns
                && c.posture == posture
                && c.runtime == info.runtime
                && c.headset == info.headset
        });
        if !same {
            *current = Some(Current {
                runtime: info.runtime.clone(),
                headset: info.headset.clone(),
                posture,
                period_ns,
            });
        }
    }

    fn ler_quadro(&mut self, tempo: FrameTiming) -> Result<Frame> {
        let t = tempo.display_time_ns;
        let cabeca = self.backend.locate_head(self.origem.base, t)?;
        if let (Some(desde), Some(c)) = (self.recentrar_em, cabeca)
            && t >= desde
        {
            let o = Origin::recentered(
                self.config.posture,
                self.info().has_stage,
                self.config.eye_height,
                c,
            );
            // A base é a mesma: só `set_posture` troca, e já deixou a origem nela.
            self.mudar_origem(o)?;
            self.recentrar_em = None;
        }
        let head = cabeca.map(|c| self.origem.from_base(c));
        let views = self.backend.locate_views(t)?;
        let mut input = match self.fase {
            Phase::Focused => self.backend.read_input(t)?,
            _ => InputState::default(),
        };
        let body = self.ler_corpo(t)?;
        for (mao, medidor) in input.hands.iter_mut().zip(&mut self.velocidade) {
            match &mut mao.grip {
                Some(g) => {
                    medidor.push(t, g.pose.position);
                    g.velocity.get_or_insert_with(|| medidor.velocity());
                }
                None => medidor.reset(),
            }
        }
        Ok(Frame {
            display_time_ns: t,
            period_ns: tempo.period_ns,
            should_render: tempo.should_render,
            views,
            head,
            input,
            body,
        })
    }

    /// O corpo é um extra: uma falha dele não acaba com o quadro.
    fn ler_corpo(&mut self, t: i64) -> Result<BodyInput> {
        if self.sem_corpo || self.fase != Phase::Focused {
            return Ok(BodyInput::default());
        }
        match self.backend.read_body(t) {
            Err(e) if !e.is_lost() => {
                tracing::warn!("o corpo da pessoa deixou de ser lido: {e}");
                self.sem_corpo = true;
                Ok(BodyInput::default())
            }
            r => r,
        }
    }

    /// Pega a imagem do olho para desenhar. Uma vez por quadro.
    pub fn acquire_eye(&mut self, eye: Eye) -> Result<TargetImage> {
        self.exigir_quadro()?;
        let r = pegar(&mut *self.backend, &mut self.olhos[eye.index()]);
        self.notar(r)
    }

    /// Devolve a imagem do olho, depois de enviar os comandos dela para a fila do D3D12.
    pub fn release_eye(&mut self, eye: Eye) -> Result<()> {
        let r = soltar(&mut *self.backend, &mut self.olhos[eye.index()]);
        self.notar(r)
    }

    /// Cria uma superfície plana, em pixels.
    pub fn create_quad(&mut self, width: u32, height: u32) -> Result<QuadId> {
        let r = self.backend.create_swapchain(width, height);
        let id = self.notar(r)?;
        let quad = QuadId(self.quads.len() as u32);
        self.quads.push(Some(Cadeia {
            id,
            width,
            height,
            na_mao: false,
            pronta: false,
        }));
        Ok(quad)
    }

    /// Espera a GPU antes de destruir.
    pub fn destroy_quad(&mut self, quad: QuadId) {
        if let Some(c) = self.quads.get_mut(quad.0 as usize).and_then(Option::take) {
            self.backend.destroy_swapchain(c.id);
        }
    }

    pub fn quad_images(&self, quad: QuadId) -> &[Texture] {
        match self.quads.get(quad.0 as usize) {
            Some(Some(c)) => self.backend.images(c.id),
            _ => &[],
        }
    }

    /// Um quad que não mudou não precisa ser desenhado de novo: a última imagem continua.
    pub fn acquire_quad(&mut self, quad: QuadId) -> Result<TargetImage> {
        self.exigir_quadro()?;
        let c = achar(&mut self.quads, quad)?;
        let r = pegar(&mut *self.backend, c);
        self.notar(r)
    }

    pub fn release_quad(&mut self, quad: QuadId) -> Result<()> {
        let c = achar(&mut self.quads, quad)?;
        let r = soltar(&mut *self.backend, c);
        self.notar(r)
    }

    fn exigir_quadro(&self) -> Result<()> {
        match (self.fase, self.quadro) {
            (Phase::Ended(EndReason::InstanceLost), _) => Err(VrError::InstanceLost),
            (Phase::Ended(_), _) => Err(VrError::SessionLost),
            (_, None) => Err(VrError::Misuse(
                "chame begin_frame antes de pegar uma imagem",
            )),
            _ => Ok(()),
        }
    }

    /// Entrega o quadro. As camadas são compostas na ordem: a primeira fica atrás. Vazio
    /// mostra preto. Todo `begin_frame` que devolveu um quadro precisa disto.
    pub fn end_frame(&mut self, layers: &[Layer]) -> Result<()> {
        let Some(tempo) = self.quadro.take() else {
            return Err(match self.fase {
                Phase::Ended(EndReason::InstanceLost) => VrError::InstanceLost,
                Phase::Ended(_) => VrError::SessionLost,
                _ => VrError::Misuse("end_frame sem begin_frame"),
            });
        };
        // Imagem esquecida na mão travaria o próximo quadro.
        let mut falha = None;
        for c in self.olhos.iter_mut().chain(self.quads.iter_mut().flatten()) {
            if c.na_mao {
                tracing::warn!("imagem de VR não foi devolvida; devolvida agora");
                falha = falha.or(soltar(&mut *self.backend, c).err());
            }
        }
        let mut camadas = Vec::with_capacity(layers.len());
        if tempo.should_render {
            for l in layers {
                match self.preparar(l) {
                    Some(c) => camadas.push(c),
                    None => tracing::warn!("camada de VR sem imagem desenhada; ignorada"),
                }
            }
        }
        let r = self.backend.end_frame(tempo.display_time_ns, &camadas);
        self.notar(r)?;
        falha.map_or(Ok(()), |e| self.notar(Err(e)))
    }

    fn preparar(&self, layer: &Layer) -> Option<BackendLayer> {
        match *layer {
            Layer::Projection { views } => {
                self.olhos
                    .iter()
                    .all(|o| o.pronta)
                    .then(|| BackendLayer::Projection {
                        views,
                        images: [self.olhos[0].id, self.olhos[1].id],
                    })
            }
            Layer::Eyes { views, images } => {
                let id = |q: QuadId| {
                    let c = self.quads.get(q.0 as usize)?.as_ref()?;
                    c.pronta.then_some(c.id)
                };
                Some(BackendLayer::Projection {
                    views,
                    images: [id(images[0])?, id(images[1])?],
                })
            }
            Layer::Quad {
                quad,
                pose,
                size,
                space,
                alpha,
            } => {
                let c = self.quads.get(quad.0 as usize)?.as_ref()?;
                c.pronta.then_some(BackendLayer::Quad {
                    image: c.id,
                    pose,
                    size,
                    space,
                    alpha,
                })
            }
            Layer::Cylinder {
                quad,
                pose,
                radius,
                angle,
                aspect,
                space,
                alpha,
            } => {
                let c = self.quads.get(quad.0 as usize)?.as_ref()?;
                (c.pronta && self.info().curved_layers).then_some(BackendLayer::Cylinder {
                    image: c.id,
                    pose,
                    radius,
                    angle,
                    aspect,
                    space,
                    alpha,
                })
            }
        }
    }

    /// Sem foco não faz nada.
    pub fn vibrate(&mut self, hand: Hand, vibration: Vibration) -> Result<()> {
        if self.fase != Phase::Focused {
            return Ok(());
        }
        let v = Vibration {
            strength: vibration.strength.clamp(0.0, 1.0),
            ..vibration
        };
        let r = self.backend.vibrate(hand, v);
        self.notar(r)
    }

    pub fn stop_vibration(&mut self, hand: Hand) -> Result<()> {
        if self.fase != Phase::Focused {
            return Ok(());
        }
        let r = self.backend.stop_vibration(hand);
        self.notar(r)
    }

    /// Encerra como o OpenXR pede: avisa, continua entregando quadros vazios até o runtime
    /// parar e só então destrói. Sem isto (só descartar), a sessão também é destruída, mas o
    /// headset pode mostrar um corte brusco.
    pub fn close(mut self) -> Result<()> {
        if self.quadro.is_some() {
            let _ = self.end_frame(&[]);
        }
        if !self.rodando {
            return Ok(());
        }
        match self.backend.request_exit() {
            Err(e) if e.is_lost() => return Ok(()),
            r => r?,
        }
        let prazo = Instant::now() + Duration::from_secs(3);
        while Instant::now() < prazo {
            if self.begin_frame()?.is_some() {
                self.end_frame(&[])
                    .or_else(|e| if e.is_lost() { Ok(()) } else { Err(e) })?;
            } else if matches!(self.fase, Phase::Ended(_)) {
                return Ok(());
            } else {
                std::thread::sleep(Duration::from_millis(2));
            }
        }
        Err(VrError::CloseTimeout)
    }
}

fn achar(quads: &mut [Option<Cadeia>], quad: QuadId) -> Result<&mut Cadeia> {
    quads
        .get_mut(quad.0 as usize)
        .and_then(Option::as_mut)
        .ok_or(VrError::Misuse("este quad não existe mais"))
}

fn pegar(backend: &mut dyn Backend, c: &mut Cadeia) -> Result<TargetImage> {
    if c.na_mao {
        return Err(VrError::Misuse("a imagem já foi pega e não foi devolvida"));
    }
    let index = backend.acquire(c.id)?;
    c.na_mao = true;
    Ok(TargetImage {
        index,
        width: c.width,
        height: c.height,
        texture: backend.images(c.id).get(index).cloned(),
    })
}

fn soltar(backend: &mut dyn Backend, c: &mut Cadeia) -> Result<()> {
    if !std::mem::take(&mut c.na_mao) {
        return Err(VrError::Misuse("a imagem não foi pega"));
    }
    backend.release(c.id)?;
    c.pronta = true;
    Ok(())
}

/// Tamanho por olho: o sugerido vezes a escala, dentro do máximo e múltiplo de 8.
fn tamanho(info: &RuntimeInfo, escala: f32) -> (u32, u32) {
    let escala = if escala.is_finite() {
        escala.clamp(0.1, 4.0)
    } else {
        1.0
    };
    let lado = |sugerido: u32, maximo: u32| {
        let v = (sugerido as f32 * escala).round() as u32;
        (v.min(maximo.max(sugerido)) / 8 * 8).max(8)
    };
    (
        lado(info.recommended_size.0, info.max_size.0),
        lado(info.recommended_size.1, info.max_size.1),
    )
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn tamanho_respeita_escala_e_maximo() {
        let info = RuntimeInfo {
            recommended_size: (2000, 2205),
            max_size: (4000, 3000),
            ..Default::default()
        };
        assert_eq!(tamanho(&info, 1.0), (2000, 2200));
        assert_eq!(tamanho(&info, 0.5), (1000, 1096));
        assert_eq!(tamanho(&info, 3.0), (4000, 3000));
        assert_eq!(tamanho(&info, f32::NAN), (2000, 2200));
    }
}
