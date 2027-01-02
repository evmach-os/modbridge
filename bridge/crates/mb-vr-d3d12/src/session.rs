//! A thread de VR: conecta ao runtime, mostra a última imagem pronta do jogo e segue no ritmo do headset.
//!
//! `xrWaitFrame` só bloqueia esta thread. Se o headset dorme, sai da cabeça ou o runtime trava, o jogo não sente: o
//! `Present` dele nunca espera nada daqui. Se é o jogo que para (carregamento, alt-tab), a última imagem continua no
//! lugar, na taxa do headset.

use std::collections::VecDeque;
use std::sync::atomic::{AtomicBool, Ordering::*};
use std::sync::mpsc::Sender;
use std::sync::{Arc, Mutex, PoisonError};
use std::time::{Duration, Instant};

use mb_vr::body::BODY;
use mb_vr::hands::{FULL, HANDS, PALM, RUMBLE, RumbleOut};
use mb_vr::head::{EYES, FOLLOWING, HeadTracker, SLOT};
use mb_vr::math::{Fov, Pose, Quat, Vec3};
use mb_vr::openxr::{LEAKED, OpenXrRuntime};
use mb_vr::{
    Alpha, EndReason, Eye, Hand, InputState, Layer, Phase, QuadId, QuadSpace, SessionConfig, View,
    VrError, VrSession,
};
use windows::Win32::Graphics::Direct3D12::{ID3D12CommandQueue, ID3D12Device, ID3D12Resource};
use windows::Win32::Graphics::Dxgi::Common::DXGI_FORMAT;
use windows::Win32::Graphics::Dxgi::DXGI_ERROR_WAIT_TIMEOUT;
use windows::core::Interface;

use crate::ahead::{Ahead, Maker};
use crate::aim;
use crate::beam::{self, BEAM};
use crate::cadence;
use crate::capture::{Capture, Counters, Picture};
use crate::color::{InputColor, input_color};
use crate::comfort::Motion;
use crate::config::{ScreenConfig, StereoMode, VrConfig};
use crate::halfway::Halfway;
use crate::hotkeys::Command;
use crate::news::{Found, WHOLE};
use crate::pace::{self, Choice, PACE};
use crate::painter::{self, Glow, Over, Painter};
use crate::panel::{self, Offer, Panel as Menu};
use crate::scope::{self, ImageScope, ImageSpot, Scope};
use crate::settle::Settle;
use crate::sheet;
use crate::source::Source;
use crate::stereo::{self, Eyes, Overlay, Part, Place, Seen, Shot, Stage};
use crate::wrist::{self, Dial, Glance, Look as HudLook, Notices, Poke, Wish};
use crate::{Connect, Ground, Log, MoreFrames, Status, hooks, screen};

/// Falhas seguidas, sem nenhum quadro no headset entre elas, até desistir.
const MAX_FAILURES: u32 = 5;
/// Quadros seguidos com erro até reabrir a sessão.
const MAX_BAD_FRAMES: u32 = 90;
const POLL: Duration = Duration::from_millis(10);
/// Cada pulso da vibração do painel: um pouco mais que um quadro, para emendar com o próximo.
const SHAKE: Duration = Duration::from_millis(60);
/// Sem efeito numa imagem comum; o desenho pede.
const WHITE_NITS: f32 = 200.0;
const REPORT: Duration = Duration::from_secs(60);
/// Ao trocar o modo dos quadros, o que já foi medido sai na linha do modo de antes, se durou pelo menos isto.
const WORTH: Duration = Duration::from_secs(10);
/// Mais que isto sem imagem nova é uma tela carregando, e não o andamento do jogo.
const LOADING: Duration = Duration::from_secs(1);

/// O que o controle e a thread de VR dividem.
pub struct Shared {
    pub stop: AtomicBool,
    /// Pedido do atalho; a thread de VR atende e zera.
    pub recenter: AtomicBool,
    /// Idem, mas quando a cabeça parar.
    pub settle: AtomicBool,
    /// A pessoa escolheu a tela grande.
    pub flat: AtomicBool,
    /// Os pedidos do painel.
    pub commands: Sender<Command>,
    /// A pergunta à vista, de quem a fez.
    pub offer: Arc<Mutex<Option<Offer>>>,
    pub config: Mutex<VrConfig>,
    /// O modo de 3D que vale: o do arquivo, se o jogo o tiver.
    pub stereo: Mutex<StereoMode>,
    /// O jogo está trocando o modo de 3D agora.
    pub switching: AtomicBool,
    /// A direção do alvo da mira, no teste do olho principal, a partir da posição neutra.
    pub aim: Mutex<Option<Vec3>>,
    pub ground: Ground,
    /// As barras embaixo da vista.
    pub under: Option<&'static wrist::Slate>,
    pub scope: ImageScope,
    pub spot: ImageSpot,
    pub more_frames: MoreFrames,
    pub capture: Source,
    pub log: Log,
    pub connect: Connect,
    pub retry: Duration,
    pub status: Arc<Mutex<Status>>,
}

impl Shared {
    pub fn set_aim(&self, target: Option<Vec3>) {
        *self.aim.lock().unwrap_or_else(PoisonError::into_inner) = target;
    }

    /// O alvo e a ponta do controle, no espaço da sessão, enquanto a pessoa mira.
    fn marks(&self, in_session: impl Fn(Pose) -> Pose) -> [Option<Vec3>; 2] {
        let target = *self.aim.lock().unwrap_or_else(PoisonError::into_inner);
        let Some((target, eyes)) = target.zip(EYES.read()) else {
            return [None; 2];
        };
        let place = |p: Vec3| in_session(Pose::new(p, Default::default())).position;
        let tip = HANDS.read().and_then(|i| aim::tip(&eyes, &i, target));
        [Some(place(target * aim::FAR)), tip.map(place)]
    }

    fn stopping(&self) -> bool {
        self.stop.load(Acquire)
    }

    fn config(&self) -> VrConfig {
        self.config
            .lock()
            .unwrap_or_else(PoisonError::into_inner)
            .clone()
    }

    pub fn set_stereo(&self, mode: StereoMode) {
        // Com um olho feito aqui, a espera do driver conta o nosso trabalho como se fosse do jogo: a placa ficava 22% parada, e o
        // jogo caía de 56 para 42 quadros por segundo.
        mb_latency::service::prefer_own(mode == StereoMode::Depth);
        *self.stereo.lock().unwrap_or_else(PoisonError::into_inner) = mode;
    }

    fn stereo(&self) -> StereoMode {
        *self.stereo.lock().unwrap_or_else(PoisonError::into_inner)
    }

    fn set_status(&self, status: Status) {
        *self.status.lock().unwrap_or_else(PoisonError::into_inner) = status;
    }

    fn offer(&self) -> Option<Offer> {
        self.offer
            .lock()
            .unwrap_or_else(PoisonError::into_inner)
            .clone()
    }

    /// Tira a pergunta respondida, se quem a fez ainda não pôs outra no lugar.
    fn take_offer(&self, answered: &Offer) {
        let mut offer = self.offer.lock().unwrap_or_else(PoisonError::into_inner);
        offer.take_if(|o| Arc::ptr_eq(&o.answer, &answered.answer));
    }
}

/// Por que uma sessão terminou.
enum Next {
    Stop,
    /// O usuário saiu pelo headset.
    Exit,
    /// Abrir outra já: o jogo trocou de device.
    Again,
}

/// Um vazamento só: continuar seria um por quadro.
const STUCK: &str = "a placa de vídeo demorou demais para terminar, e parte da memória dela ficou reservada até o jogo fechar";

enum Problem {
    Vr(VrError),
    /// Não adianta tentar de novo.
    Fatal(String),
}

impl From<VrError> for Problem {
    fn from(e: VrError) -> Self {
        Self::Vr(e)
    }
}

fn graphics(e: windows::core::Error) -> Problem {
    Problem::Vr(VrError::Graphics {
        call: "tela virtual",
        detail: e.to_string(),
    })
}

/// Roda até o VR ser desligado ou não ter mais jeito. `Some` = motivo para não voltar sozinho.
pub fn run(shared: &Shared) -> Option<String> {
    // Ligar de novo é escolha de quem joga.
    LEAKED.store(false, Release);
    let mut failures = 0;
    let mut said = String::new();
    while !shared.stopping() {
        shared.set_status(Status::Starting);
        let mut shown = 0;
        let end = attempt(shared, &mut shown);
        shared.capture.set_want(false);
        // Nada nosso pode segurar o device do jogo enquanto não há sessão.
        shared.capture.clear();
        if shown > 0 {
            failures = 0;
            said.clear();
        }
        if !matches!(end, Ok(Next::Stop)) && LEAKED.load(Acquire) {
            return Some(STUCK.into());
        }
        let error = match end {
            Ok(Next::Stop) => return None,
            Ok(Next::Exit) => return Some("a sessão foi encerrada pelo headset".into()),
            Ok(Next::Again) => {
                shared.capture.rearm();
                continue;
            }
            Err(Problem::Fatal(reason)) => return Some(reason),
            Err(Problem::Vr(e)) => e,
        };
        let text = error.to_string();
        match error {
            VrError::RuntimeMissing(_)
            | VrError::Unsupported { .. }
            | VrError::WrongAdapter { .. }
            | VrError::Misuse(_) => return Some(text),
            // O headset pode ser ligado a qualquer momento: espera sem limite.
            VrError::HeadsetMissing(_) => {}
            _ => {
                failures += 1;
                if failures >= MAX_FAILURES {
                    return Some(format!("{text} ({failures} tentativas)"));
                }
            }
        }
        if said != text {
            shared.log.line(format!("{text}. Tentando de novo sozinho"));
            said.clone_from(&text);
        }
        shared.set_status(Status::Waiting(text));
        let until = Instant::now() + shared.retry;
        while Instant::now() < until && !shared.stopping() {
            std::thread::sleep(POLL);
        }
        shared.capture.rearm();
    }
    None
}

fn attempt(shared: &Shared, shown: &mut u64) -> Result<Next, Problem> {
    let mut runtime = (shared.connect)()?;
    if shared.stopping() {
        return Ok(Next::Stop);
    }
    // Só agora, com um headset de verdade do outro lado, o jogo é tocado.
    (shared.capture.follow())
        .map_err(|e| Problem::Fatal(format!("não consegui acompanhar a imagem do jogo: {e}")))?;
    let Some(device) = wait_for_game(shared)? else {
        return Ok(Next::Stop);
    };
    let pace = hooks::OwnPace::start();
    let end = show(shared, &mut runtime, &device, shown);
    drop(pace);
    if shared.capture.is_lost() {
        return Ok(Next::Again);
    }
    end
}

/// O gancho que mostra as filas em uso, só enquanto a captura procura a da swapchain.
#[derive(Default)]
pub(crate) struct QueueWatch(bool);

impl QueueWatch {
    pub(crate) fn update(&mut self, capture: &Capture) -> Result<(), String> {
        match capture.searching() {
            Some(Some(device)) if !self.0 => {
                hooks::watch_queues(capture, &device)
                    .map_err(|e| format!("não achei a fila de imagem do jogo: {e}"))?;
                self.0 = true;
            }
            Some(None) if self.0 => {
                hooks::unwatch_queues();
                self.0 = false;
            }
            _ => {}
        }
        Ok(())
    }
}

impl Drop for QueueWatch {
    fn drop(&mut self) {
        if self.0 {
            hooks::unwatch_queues();
        }
    }
}

/// Espera o primeiro `Present` do jogo. `None` = desligado no meio.
fn wait_for_game(shared: &Shared) -> Result<Option<ID3D12Device>, Problem> {
    let mut watch = QueueWatch::default();
    while !shared.stopping() {
        if let Some(reason) = shared.capture.failure() {
            return Err(Problem::Fatal(reason));
        }
        if shared.capture.is_lost() {
            shared.capture.rearm();
        }
        if let Some(device) = shared.capture.find().map_err(graphics)? {
            return Ok(Some(device));
        }
        if let Some(capture) = shared.capture.hooked() {
            watch.update(capture).map_err(Problem::Fatal)?;
        }
        std::thread::sleep(POLL);
    }
    Ok(None)
}

/// Uma superfície no headset, sempre com alguma imagem.
struct Surface {
    quad: QuadId,
    size: (u32, u32),
}

/// O que está no headset. A mesma superfície serve de tela e de imagem dos olhos: trocar de um para o outro não
/// redesenha nada, e por isso não pisca.
#[derive(Default)]
struct Canvas {
    /// A do olho esquerdo, ou a única.
    left: Option<Surface>,
    right: Option<Surface>,
    /// Com que câmera a imagem de cada olho foi feita.
    seen: Option<[Seen; 2]>,
    /// Tamanho da imagem do jogo.
    game: (u32, u32),
    /// Trocadas neste quadro. Saem só depois que ele for entregue.
    old: Vec<QuadId>,
}

/// Como desenhar uma imagem do jogo.
struct Look {
    color: InputColor,
    white_nits: f32,
    size: (u32, u32),
    /// Vinheta, e o alvo e a ponta da mira, no espaço da sessão.
    vignette: f32,
    marks: [Option<Vec3>; 2],
    scope: Option<Scope>,
    /// Onde o tiro cai.
    spot: Option<Vec3>,
    /// Sem painel = [`Place::Image`].
    overlay: Option<(ID3D12Resource, Option<Panel>)>,
    /// Os pedaços do HUD que estão no pulso, e o mostrador, quando a pessoa olha para ele.
    wrist: Vec<wrist::Patch>,
    dial: Option<Dial>,
    used: [f32; 2],
    /// Os pedaços apagados: ver `wrist::buttons`.
    dim: u32,
    /// Ver [`Over::hidden`].
    hidden: u32,
}

/// Onde a camada fica, no espaço da sessão.
#[derive(Clone, Copy)]
struct Panel {
    head: Pose,
    distance: f32,
    size: [f32; 2],
    /// Uma metade da textura por olho.
    halves: bool,
}

impl Panel {
    /// Diante da cabeça com que a imagem foi feita.
    fn new(overlay: &Overlay, picture: &Picture, seen: Option<[Seen; 2]>) -> Option<Self> {
        let (distance, width, halves) = match overlay.place {
            Place::Panel { distance, width } => (distance, width, false),
            Place::EachPanel { distance, width } => (distance, width, true),
            Place::Image => return None,
        };
        // SAFETY: textura viva.
        let desc = unsafe { overlay.texture.GetDesc() };
        let eyes = match picture.left.shot {
            Some(Shot::One { views, .. } | Shot::Same { views } | Shot::Both { views }) => {
                views.map(|v| v.pose)
            }
            _ => seen.map_or([Pose::default(); 2], |s| s.map(|s| s.pose)),
        };
        Some(Self {
            head: Pose::new(
                eyes[0].position.lerp(eyes[1].position, 0.5),
                eyes[0].rotation,
            ),
            distance,
            size: [
                width,
                width * (desc.Height >> u32::from(halves)) as f32 / desc.Width.max(1) as f32,
            ],
            halves,
        })
    }

    /// Ver [`Over::panel`]. O olho está virado para onde a cabeça está.
    fn seen_by(&self, eye: Pose) -> [f32; 4] {
        let at = self.head.inverse().transform_point(eye.position);
        let away = self.distance + at.z;
        let [w, h] = self.size;
        [0.5 + at.x / w, 0.5 - at.y / h, away / w, -away / h]
    }
}

/// Idem, para o que já está no lugar certo da imagem. `part` é o pedaço que o olho vê, com a lente `fov`.
fn on_image(part: Part, fov: Fov) -> [f32; 4] {
    let [l, t, r, b] = part.window();
    let [left, right, up, down] = [fov.left, fov.right, fov.up, fov.down].map(f32::tan);
    let (x, y) = ((r - l) / (right - left), (b - t) / (down - up));
    [l - left * x, t - up * y, x, y]
}

impl Look {
    /// O que vai por cima da imagem do olho `eye`, que mostra `part` da imagem do jogo.
    fn over(&self, eye: usize, seen: Option<Seen>, part: Part, game: (u32, u32)) -> Over {
        let mut over = self.over_whole(seen, part, game);
        if matches!(&self.overlay, Some((_, Some(p))) if p.halves) {
            over.half = (eye + 1) as f32;
            over.panel[1] = (over.panel[1] + eye as f32) / 2.0;
            over.panel[3] /= 2.0;
        }
        over
    }

    /// Com a camada inteira.
    fn over_whole(&self, seen: Option<Seen>, part: Part, game: (u32, u32)) -> Over {
        let Some((seen, fov)) = seen.zip(FOLLOWING.read()) else {
            // Na tela parada, a camada cobre a imagem inteira.
            let [l, t, r, b] = match &self.overlay {
                Some((_, None)) => part.window(),
                _ => Part::Whole.window(),
            };
            let whole = Over {
                lens: [0.0, 0.0, 1.0 / self.size.0 as f32, 1.0 / self.size.1 as f32],
                panel: [l, t, r - l, b - t],
                ..Default::default()
            };
            return self.overlay.as_ref().map_or_else(Over::default, |_| whole);
        };
        let fov = seen.fov.unwrap_or_else(|| screen::camera_fov(fov, game));
        let [target, tip] = self.marks.map(|m| {
            m.and_then(|m| aim::seen_from(seen.pose, m))
                .map_or([0.0; 3], |[x, y]| [x, y, 1.0])
        });
        let scope = self.scope.and_then(|s| s.seen_by(seen.pose));
        let scope = scope.or_else(|| scope::spot(seen.pose, self.spot?));
        Over {
            lens: aim::tangents(fov, self.size),
            target,
            vignette: self.vignette,
            tip,
            half: 0.0,
            panel: match &self.overlay {
                None => [0.0; 4],
                Some((_, Some(panel))) => panel.seen_by(seen.pose),
                Some((_, None)) => on_image(part, fov),
            },
            dial: self.dial_seen(seen.pose),
            patches: wrist::packed(&self.wrist),
            used: self.used,
            hidden: self.hidden,
            root: self.dial.map_or([0.0; 2], |d| d.root()),
            ..scope.unwrap_or_default()
        }
    }

    fn dial_seen(&self, eye: Pose) -> [[f32; 4]; 3] {
        if self.wrist.is_empty() {
            return Default::default();
        }
        let mut rows = self.dial.map(|d| d.seen_by(eye)).unwrap_or_default();
        rows[1][3] = 1.0;
        rows[2][3] = wrist::flush(&self.wrist) + (16 * self.dim) as f32;
        rows
    }
}

impl Canvas {
    /// Desenha as imagens. `both`: o olho direito vai aparecer. `used` diz se a GPU vai ler alguma coisa, mesmo com erro.
    fn paint(
        &mut self,
        vr: &mut VrSession,
        painter: &mut Painter,
        eyes: &Eyes,
        both: bool,
        look: &Look,
        used: &mut bool,
    ) -> Result<(), Problem> {
        let overs = [0, 1].map(|i| look.over(i, eyes.seen.map(|s| s[i]), eyes.part[i], self.game));
        let mut draw = |surface: &mut Option<Surface>, texture: &ID3D12Resource, eye: usize| {
            let (part, over) = (eyes.part[eye], &overs[eye]);
            paint(vr, surface, &mut self.old, look.size, |target, size| {
                painter.draw(
                    (texture, part, look.overlay.as_ref().map(|(t, _)| t)),
                    over,
                    look.color,
                    look.white_nits,
                    target,
                    size,
                )?;
                *used = true;
                Ok(())
            })
        };
        draw(&mut self.left, &eyes.left, 0)?;
        // Cada pose só muda junto com a imagem dela: um erro no meio não deixa nenhum olho fora do lugar.
        let new = eyes.seen;
        let before = self.seen;
        let right = eyes.right.as_ref().filter(|_| both);
        self.seen = new.map(|n| match (&eyes.right, right) {
            // O direito ainda não foi desenhado: fica o que ele mostrava, ou a imagem do esquerdo.
            (Some(_), Some(_)) if self.right.is_some() => [n[0], before.map_or(n[0], |b| b[1])],
            (Some(_), _) => [n[0]; 2],
            (None, _) => n,
        });
        match right {
            Some(texture) => {
                draw(&mut self.right, texture, 1)?;
                self.seen = new;
            }
            None => self.old.extend(self.right.take().map(|s| s.quad)),
        }
        Ok(())
    }

    /// Com `fov` (a câmera do jogo gira com a cabeça), cada olho no lugar exato da imagem dele. Sem, a tela parada.
    /// A tela parada fica na frente de `from`.
    fn layer(
        &self,
        fov: Option<f32>,
        screen: &ScreenConfig,
        curved: bool,
        from: Pose,
    ) -> Option<Layer> {
        let left = self.left.as_ref()?.quad;
        Some(match fov.zip(self.seen) {
            Some((fov, seen)) => Layer::Eyes {
                views: seen.map(|s| View {
                    pose: s.pose,
                    fov: s.fov.unwrap_or_else(|| screen::camera_fov(fov, self.game)),
                }),
                images: [left, self.right.as_ref().map_or(left, |r| r.quad)],
            },
            None => screen::layer(left, screen, self.game, curved, from),
        })
    }
}

/// A mão que não atira: 0 = esquerda.
fn other_hand(shared: &Shared) -> usize {
    usize::from(shared.config().comfort.weapon_hand == Eye::Left)
}

/// A dica do botão de menu já foi dita, nesta abertura do jogo.
static HINTED: AtomicBool = AtomicBool::new(false);

/// O painel do ModBridge e a folha dele no headset.
#[derive(Default)]
struct Board {
    menu: Menu,
    surface: Option<Surface>,
    /// O que a folha mostra agora.
    drawn: Option<panel::View>,
    /// Esta placa não o desenha: já foi para o log.
    failed: bool,
}

impl Board {
    /// Lê os controles e cumpre o que a pessoa pediu.
    fn step(&mut self, shared: &Shared, input: &mut InputState, head: Option<Pose>, seen: bool) {
        let offer = shared.offer();
        let other = other_hand(shared);
        self.menu.hint = !HINTED.load(Relaxed);
        let out = self
            .menu
            .step(Instant::now(), input, head, other, offer.as_ref(), seen);
        if !self.menu.hint {
            HINTED.store(true, Relaxed);
        }
        if out.rumble > 0.0 {
            for hand in Hand::BOTH {
                RUMBLE.pulse(hand, out.rumble, SHAKE);
            }
        }
        if let (Some(yes), Some(offer)) = (out.answer, offer) {
            shared.take_offer(&offer);
            (offer.answer)(yes);
        }
        if let Some(command) = out.command {
            let _ = shared.commands.send(command);
        }
    }

    /// A camada, se há o que mostrar. Só desenha quando algo mudou.
    fn layer(
        &mut self,
        shared: &Shared,
        vr: &mut VrSession,
        (device, queue): (&ID3D12Device, &ID3D12CommandQueue),
        painter: &mut Painter,
        old: &mut Vec<QuadId>,
    ) -> Option<Layer> {
        let offer = shared.offer();
        let seen = (self.menu).view(Instant::now(), other_hand(shared), offer.as_ref());
        let Some((view, pose)) = seen.filter(|_| !self.failed) else {
            old.extend(self.surface.take().map(|s| s.quad));
            self.drawn = None;
            return None;
        };
        if self.drawn.as_ref() != Some(&view) {
            let drawn = sheet::texture(device, queue, &view)
                .map_err(graphics)
                .and_then(|texture| {
                    paint(vr, &mut self.surface, old, view.size(), |target, size| {
                        painter.draw(
                            (&texture, Part::Whole, None),
                            &Over::default(),
                            InputColor::Linear,
                            WHITE_NITS,
                            target,
                            size,
                        )
                    })
                });
            if let Err(e) = drawn {
                let text = match e {
                    Problem::Vr(e) => e.to_string(),
                    Problem::Fatal(e) => e,
                };
                shared
                    .log
                    .line(format!("sem o painel nesta sessão: {text}"));
                self.failed = true;
                return None;
            }
            self.drawn = Some(view.clone());
        }
        Some(Layer::Quad {
            quad: self.surface.as_ref()?.quad,
            pose,
            size: view.meters(),
            space: QuadSpace::World,
            alpha: Alpha::Opaque,
        })
    }
}

/// O painel de desempenho, no canto da vista.
#[derive(Default)]
struct Meter {
    surface: Option<Surface>,
    drawn: Option<mb_menu::perf::Panel>,
    failed: bool,
}

/// O canto de cima à direita da folha, em metros da cabeça, a distância, e o tamanho de cada ponto.
const PERF_AT: [f32; 3] = [0.42, 0.32, -1.0];
const PERF_DOT: f32 = 0.0006;

impl Meter {
    fn layer(
        &mut self,
        shared: &Shared,
        vr: &mut VrSession,
        (device, queue): (&ID3D12Device, &ID3D12CommandQueue),
        painter: &mut Painter,
        old: &mut Vec<QuadId>,
    ) -> Option<Layer> {
        let Some(panel) = mb_menu::perf::in_headset().filter(|_| !self.failed) else {
            old.extend(self.surface.take().map(|s| s.quad));
            self.drawn = None;
            return None;
        };
        if self.drawn.as_ref() != Some(&panel) {
            crate::notice::tell_dlss();
            let drawn = sheet::perf(device, queue, &panel)
                .map_err(graphics)
                .and_then(|(texture, size)| {
                    paint(vr, &mut self.surface, old, size, |target, size| {
                        painter.draw(
                            (&texture, Part::Whole, None),
                            &Over::default(),
                            InputColor::Linear,
                            WHITE_NITS,
                            target,
                            size,
                        )
                    })
                });
            if drawn.is_err() {
                shared.log.line("sem o painel de desempenho nesta sessão");
                self.failed = true;
                return None;
            }
            self.drawn = Some(panel);
        }
        let surface = self.surface.as_ref()?;
        let size = [surface.size.0, surface.size.1].map(|v| v as f32 * PERF_DOT);
        let [right, top, away] = PERF_AT;
        Some(Layer::Quad {
            quad: surface.quad,
            pose: Pose {
                position: Vec3::new(right - size[0] / 2.0, top - size[1] / 2.0, away),
                ..Pose::IDENTITY
            },
            size: (size[0], size[1]),
            space: QuadSpace::Head,
            alpha: Alpha::Opaque,
        })
    }
}

/// As barras embaixo da vista: ver [`crate::bars::Heed`].
#[derive(Default)]
struct Under {
    surface: Option<Surface>,
    drawn: Option<ID3D12Resource>,
    failed: bool,
}

/// Quantos graus abaixo do meio da vista, a que distância, e o tamanho de cada ponto, em metros.
const UNDER_AT: f32 = 21.0;
const UNDER_FAR: f32 = 1.2;
const UNDER_DOT: f32 = 0.0006;

impl Under {
    fn layer(
        &mut self,
        shared: &Shared,
        vr: &mut VrSession,
        device: &ID3D12Device,
        painter: &mut Painter,
        old: &mut Vec<QuadId>,
    ) -> Option<Layer> {
        let slate = shared.under.filter(|_| !self.failed)?;
        // Ocupada neste instante: vale a de antes.
        let wanted = (slate.sheet(device)).unwrap_or_else(|()| self.drawn.clone());
        let Some(texture) = wanted else {
            old.extend(self.surface.take().map(|s| s.quad));
            self.drawn = None;
            return None;
        };
        if self.drawn.as_ref() != Some(&texture) {
            // SAFETY: a textura está viva.
            let desc = unsafe { texture.GetDesc() };
            let size = (desc.Width as u32, desc.Height);
            let drawn = paint(vr, &mut self.surface, old, size, |target, size| {
                painter.draw(
                    (&texture, Part::Whole, None),
                    &Over::default(),
                    InputColor::Linear,
                    WHITE_NITS,
                    target,
                    size,
                )
            });
            if drawn.is_err() {
                shared
                    .log
                    .line("sem as barras embaixo da vista nesta sessão");
                self.failed = true;
                return None;
            }
            self.drawn = Some(texture);
        }
        let surface = self.surface.as_ref()?;
        let size = [surface.size.0, surface.size.1].map(|v| v as f32 * UNDER_DOT);
        let (down, away) = UNDER_AT.to_radians().sin_cos();
        Some(Layer::Quad {
            quad: surface.quad,
            pose: Pose {
                position: Vec3::new(0.0, -down, -away) * UNDER_FAR,
                // De frente para os olhos.
                rotation: Quat::from_axis_angle(Vec3::RIGHT, -UNDER_AT.to_radians()),
            },
            size: (size[0], size[1]),
            space: QuadSpace::Head,
            alpha: Alpha::Opaque,
        })
    }
}

/// O laser dos menus.
#[derive(Default)]
struct Line {
    surface: Option<Surface>,
    failed: bool,
}

/// Azul, verde e vermelho.
const LINE: [u8; 4] = [235, 190, 90, 255];

impl Line {
    /// `screen` = a tela parada, se é ela que a pessoa vê.
    fn layer(
        &mut self,
        shared: &Shared,
        vr: &mut VrSession,
        (device, queue): (&ID3D12Device, &ID3D12CommandQueue),
        painter: &mut Painter,
        old: &mut Vec<QuadId>,
        (screen, input, head): (Option<&Layer>, &InputState, Option<Pose>),
    ) -> Option<Layer> {
        let line = BEAM.step(screen, input)?;
        if self.failed {
            return None;
        }
        if self.surface.is_none() {
            let drawn = sheet::plain(device, queue, LINE)
                .map_err(graphics)
                .and_then(|texture| {
                    paint(vr, &mut self.surface, old, (4, 4), |target, size| {
                        painter.draw(
                            (&texture, Part::Whole, None),
                            &Over::default(),
                            InputColor::Linear,
                            WHITE_NITS,
                            target,
                            size,
                        )
                    })
                });
            if drawn.is_err() {
                shared.log.line("sem o laser dos menus nesta sessão");
                self.failed = true;
                return None;
            }
        }
        let (pose, size) = beam::strip(line, head?.position)?;
        Some(Layer::Quad {
            quad: self.surface.as_ref()?.quad,
            pose,
            size,
            space: QuadSpace::World,
            alpha: Alpha::Opaque,
        })
    }
}

/// A última imagem do jogo, emprestada enquanto outra não chega.
struct Held {
    picture: Picture,
    gaze: Option<[Pose; 2]>,
    /// A GPU leu, ou vai ler, alguma coisa dela.
    used: bool,
}

impl Held {
    fn give_back(self, shared: &Shared, painter: &Painter) -> Result<(), Problem> {
        if self.used {
            for taken in self.picture.images() {
                painter.finished(taken).map_err(graphics)?;
            }
        }
        shared.capture.give_back(self.picture, self.used);
        Ok(())
    }
}

/// Sem sessão, o jogo volta ao ritmo dele.
struct Paced;

impl Drop for Paced {
    fn drop(&mut self) {
        PACE.set(None, Duration::ZERO);
    }
}

type Making = Option<Option<[Box<dyn Maker>; 2]>>;

/// Quantas vezes seguidas a placa pode se atrasar antes de ficarmos sem os quadros intermediários.
const LATE: u32 = 3;

/// Um engasgo da placa pula um quadro, e não desliga os quadros intermediários. Qualquer outro erro desliga.
#[derive(Default)]
struct Patience(u32);

impl Patience {
    fn forgives(&mut self, e: &windows::core::Error) -> bool {
        self.0 += 1;
        e.code() == DXGI_ERROR_WAIT_TIMEOUT && self.0 < LATE
    }

    fn on_time(&mut self) {
        self.0 = 0;
    }
}

/// Os quadros entre os do jogo.
#[derive(Default)]
struct Between {
    /// Uma para cada modo de `makers`.
    patience: [Patience; 2],
    /// A nossa conta e a geração da NVIDIA. `Some(None)` = esta placa não consegue.
    /// Uma de cada para cada imagem do par: só a primeira trabalha quando a imagem serve aos dois olhos.
    makers: [Making; 2],
    /// Quadros do headset com uma imagem diferente da anterior.
    distinct: u64,
}

impl Between {
    /// A imagem no instante `now`, com os olhos em `eyes`.
    fn step(
        &mut self,
        (device, queue, log): (&ID3D12Device, &ID3D12CommandQueue, &Log),
        nvidia: bool,
        picture: &Picture,
        eyes: [Vec3; 2],
        now: Instant,
    ) -> Option<Picture> {
        // Sem a da NVIDIA, vale a nossa.
        for which in (0..=usize::from(nvidia)).rev() {
            let failed = |e: windows::core::Error| {
                log.line(match which {
                    0 => format!("sem quadros intermediários nesta placa: {e}"),
                    _ => {
                        mb_menu::pace::instead();
                        format!("sem a geração da NVIDIA, vale a Reprojeção: {e}")
                    }
                });
            };
            let maker = self.makers[which].get_or_insert_with(|| {
                let one = || -> windows::core::Result<Box<dyn Maker>> {
                    Ok(match which {
                        0 => Box::new(Ahead::new(device, queue)?),
                        _ => Box::new(Halfway::new(device, queue)?),
                    })
                };
                let both = one().and_then(|a| Ok([a, one()?]));
                both.map_err(failed).ok()
            });
            let Some([first, second]) = maker else {
                continue;
            };
            let made = first.step(&picture.left, eyes, now).and_then(|left| {
                let right = (picture.right.as_ref()).map(|r| second.step(r, eyes, now));
                Ok((left, right.transpose()?))
            });
            if made.is_ok() {
                self.patience[which].on_time();
            }
            match made {
                Ok((Some(left), None)) => return Some(Picture { left, right: None }),
                Ok((Some(left), Some(Some(right)))) => {
                    return Some(Picture {
                        left,
                        right: Some(right),
                    });
                }
                Ok(_) => return None,
                Err(e) if self.patience[which].forgives(&e) => return None,
                Err(e) => {
                    failed(e);
                    *maker = None;
                }
            }
        }
        None
    }

    fn spent(&mut self) -> Option<f64> {
        let makers = self.makers.iter_mut().flatten().flatten().flatten();
        makers.filter_map(|m| m.spent()).reduce(|a, b| a + b)
    }
}

/// Quanto o jogo sabe da câmera de uma imagem. Uma isolada que saiba menos que as outras daria um salto.
#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord)]
enum Known {
    Nothing,
    Gaze,
    Exact,
}

impl Known {
    fn of(picture: &Picture) -> Self {
        match (picture.left.shot, picture.left.head) {
            (Some(_), _) => Self::Exact,
            (None, Some(_)) => Self::Gaze,
            (None, None) => Self::Nothing,
        }
    }
}

fn show(
    shared: &Shared,
    runtime: &mut OpenXrRuntime,
    device: &ID3D12Device,
    shown: &mut u64,
) -> Result<Next, Problem> {
    let queue = painter::create_queue(device).map_err(graphics)?;
    runtime.set_graphics(device, &queue);
    // As imagens dos olhos que a sessão cria não são usadas: as nossas só existem quando há o que mostrar, e do
    // tamanho certo. Estas ficam do menor tamanho.
    let config = SessionConfig {
        resolution_scale: 0.1,
        ..Default::default()
    };
    let mut vr = VrSession::open(runtime, config)?;
    let info = vr.info().clone();
    screen::asked(info.recommended_size, info.max_size);
    shared.log.line(format!(
        "sessão aberta: {}, {}; tela curva: {}; corpo da pessoa: {}",
        info.runtime,
        info.headset,
        if info.curved_layers { "aceita" } else { "não" },
        info.body
    ));
    let mut painter =
        Painter::new(device, &queue, DXGI_FORMAT(info.format as i32)).map_err(graphics)?;
    let mut canvas = Canvas::default();
    let mut mode = StereoMode::Mono;
    let mut stage: Option<Box<dyn Stage>> = None;
    let mut said_pairs = false;
    // A mesma imagem serve aos dois olhos, e cobre a visão deles.
    let mut covers = false;
    // Com uma camada mais nítida que a imagem do jogo, vale desenhar o olho no tamanho que o headset pede.
    let mut fine = false;
    let mut held: Option<Held> = None;
    let mut between = Between::default();
    let mut recenter = shared.config().screen.recenter;
    let mut bad_frames = 0;
    let mut warned_curve = false;
    let mut watch = QueueWatch::default();
    let mut report = Report::new(shared.capture.counters());

    // A pose da cabeça para quem move a câmera do jogo. Sair daqui avisa que ela acabou.
    let mut head = HeadTracker::new(&SLOT)
        .with_eyes(&EYES)
        .with_hands(&HANDS)
        .with_body(&BODY);
    let mut rumble = RumbleOut::new(&RUMBLE);
    let mut poses = Poses::default();
    let mut motion = Motion::default();
    let mut board = Board::default();
    let mut laser = Line::default();
    let mut meter = Meter::default();
    let mut under = Under::default();
    let _lent = sheet::Lent::new(device);
    let (mut glance, mut poke) = (Glance::default(), Poke::default());
    // O que o jogo disse do HUD na última imagem.
    let mut hud: Option<&'static wrist::Layout> = None;
    let mut notices = Notices::default();
    let mut strip = None;
    // O celular ou uma loja por cima de tudo: o HUD inteiro fica na tela, para eles não saírem aos pedaços.
    let mut covered = false;
    // O que a camada tem em cada pedaço.
    let mut found: Vec<(&'static str, Found)> = Vec::new();
    let opened_at = Instant::now();
    let mut settle: Option<Settle> = None;
    let mut clock = pace::Clock::default();
    let _pace = Paced;
    // O que o jogo sabia da última imagem mostrada, e quando.
    let mut last_known: Option<Known> = None;
    // Desde quando só chegam imagens de que se sabe menos.
    let mut less_since: Option<Instant> = None;
    // A última imagem ficou em volta da cabeça? E desde quando ela está na tela parada, depois de ter estado.
    let mut around = false;
    // De onde a tela parada é vista: a cabeça, na hora em que ela abriu.
    let mut opened = Pose::IDENTITY;
    let mut flat_since: Option<Instant> = None;
    let mut flat_frames = 0u32;
    let mut last_switch: Option<Instant> = None;
    let next = loop {
        if shared.stopping() {
            break Next::Stop;
        }
        if let Some(reason) = shared.capture.failure() {
            return Err(Problem::Fatal(reason));
        }
        if LEAKED.load(Acquire) {
            return Err(Problem::Fatal(STUCK.into()));
        }
        if shared.capture.is_lost() {
            break Next::Again;
        }
        // Sem fonte por um instante (swapchain recriada), a última imagem continua na tela.
        if let Some(current) = shared.capture.device()
            && current.as_raw() != device.as_raw()
        {
            shared
                .log
                .line("o jogo trocou de device; reabrindo a sessão");
            break Next::Again;
        }
        if let Some(capture) = shared.capture.hooked() {
            watch.update(capture).map_err(Problem::Fatal)?;
        }
        shared.capture.prepare().map_err(graphics)?;

        let config = shared.config();
        if recenter != config.screen.recenter || shared.recenter.swap(false, AcqRel) {
            recenter = config.screen.recenter;
            vr.recenter();
            opened = Pose::IDENTITY;
        }
        if config.screen.curvature > 0.0 && !info.curved_layers && !warned_curve {
            warned_curve = true;
            shared
                .log
                .line("este runtime não aceita tela curva; usando a plana");
        }

        let Some(mut frame) = vr.begin_frame()? else {
            head.lost();
            shared.capture.set_want(false);
            if let Some(old) = held.take() {
                old.give_back(shared, &painter)?;
            }
            match vr.phase() {
                Phase::Ended(EndReason::Exit) => break Next::Exit,
                Phase::Ended(EndReason::SessionLost) => return Err(VrError::SessionLost.into()),
                Phase::Ended(EndReason::InstanceLost) => return Err(VrError::InstanceLost.into()),
                _ => {}
            }
            shared.set_status(Status::Asleep);
            std::thread::sleep(POLL);
            continue;
        };
        head.main_eye = config.stereo.main_eye;
        // Com uma imagem por olho ela cobre a visão toda: o horizonte tem de ficar onde está de verdade.
        // Uma só, com a câmera dita pelo jogo, também cobre. A imagem diz onde fica: trocar não move o mundo.
        head.real_axis = shared.stereo() != StereoMode::Mono || covers;
        if shared.settle.swap(false, AcqRel) {
            settle = Some(Settle::new(Instant::now()));
        }
        if let (Some(s), Some(at)) = (&mut settle, frame.head)
            && s.step(Instant::now(), at)
        {
            settle = None;
            // Vale no próximo quadro.
            shared.recenter.store(true, Release);
        }
        let hands = frame.input;
        // Antes de o jogo ver os botões.
        let seen = frame.should_render && *shown > 0;
        board.step(shared, &mut frame.input, frame.head, seen);
        // O pulso é o da mão que não segura a arma.
        let (wrist_side, wrist_owner) = match config.comfort.weapon_hand {
            Eye::Left => (Eye::Right, Hand::Right),
            Eye::Right => (Eye::Left, Hand::Left),
        };
        let look = hud.and_then(|h| config.comfort.hud.look(h.look));
        let wish = Wish {
            hand: wrist_side,
            look,
            scale: config.hud_scale,
            open: config.comfort.palm.unwrap_or_default(),
            busy: FULL.has(wrist_owner),
        };
        // Sem o HUD do jogo na mão, não há o que mostrar nem tocar. Também antes de o jogo ver os botões.
        let glimpse = glance.step(Instant::now(), frame.head, &frame.input, wish);
        PALM.store(glimpse.takes_button, Release);
        if glimpse.takes_button {
            frame.input.hands[wrist_owner.index()].secondary = false;
        }
        if glimpse.opened {
            RUMBLE.pulse(wrist_owner, 0.5, Duration::from_millis(40));
        }
        let dial = glimpse.dial;
        head.follow_body = config.comfort.body_tracking;
        let gaze = head.update(&vr, &frame);
        if let Some(source) = head.body_changed() {
            shared.log.line(format!("corpo da pessoa: {source}"));
        }
        rumble.update(&mut vr);
        poses.push(Instant::now(), gaze);
        let regular = clock.tick(Instant::now(), frame.display_time_ns);
        shared.capture.set_want(frame.should_render);
        let wrist_hand = hands.hands[wrist_owner.index()];
        let (finger, at) = wrist::other(wrist_side);
        let ahead = config.comfort.finger_ahead;
        // Só a mão vazia toca, e só um instante depois de ficar vazia: guardar a arma não acerta um botão.
        let full = FULL.has(finger);
        let poked = poke.step(
            dial.as_ref().filter(|_| glimpse.on),
            &hands.hands[at],
            ahead,
            full,
        );
        // Sem a mão à vista, o HUD fica todo na tela.
        let on_wrist = look.is_some() && wrist_hand.grip.is_some();
        let pieces = hud.filter(|_| on_wrist).map_or(Vec::new(), |h| {
            // A folha pode estar ocupada neste instante: vale a de antes.
            let before = strip.take();
            strip = (h.strip).and_then(|s| s.sheet(device).unwrap_or(before));
            let mut all = wrist::arranged(h.patches, &config.hud_places);
            all.retain(|p| !wrist::ours(p) || strip.is_some());
            all
        });
        painter.strip.clone_from(&strip);
        let read = |p: &&wrist::Patch| !wrist::ours(p);
        let whole = pieces.first().map(|_| WHOLE);
        painter.news.watch(
            whole
                .into_iter()
                .chain(pieces.iter().filter(read).map(|p| p.from))
                .collect(),
        );
        let seen = painter.news.take().and_then(|seen| {
            covered = seen.first().is_some_and(|all| all.covered);
            found = pieces
                .iter()
                .filter(read)
                .map(|p| p.name)
                .zip(seen.into_iter().skip(1))
                .collect();
            let there = pieces.iter().filter(read).zip(&found);
            let there = there.filter(|(p, (_, f))| !p.over.is_empty() && f.notice);
            (!covered).then(|| there.map(|(p, _)| p.name).collect::<Vec<_>>())
        });
        if notices.step(Instant::now(), seen.as_deref()) {
            RUMBLE.pulse(wrist_owner, 0.8, Duration::from_millis(90));
        }
        let patches = match covered && on_wrist {
            true => Vec::new(),
            false => notices.applied(pieces),
        };
        if let (Some(at), Some(hud)) = (poked.press, hud)
            && let Some(does) = wrist::tapped(&patches, at)
        {
            RUMBLE.pulse(finger, 0.7, Duration::from_millis(40));
            (hud.tapped)(does);
        }
        #[cfg(debug_assertions)]
        wrist::note(dial.as_ref(), &patches);
        #[cfg(debug_assertions)]
        if let Ok(mut why) = wrist::WHY.try_lock() {
            let hand = &frame.input.hands[wrist_owner.index()];
            *why = format!(
                "{wish:?}\nmostrador {dial:?}\nfolha {} pedaços {} coberto {covered}\ncabeça {:?}\nmão {:?} {:?}",
                strip.is_some(),
                patches.len(),
                frame.head,
                hand.grip,
                hand.aim
            );
        }
        let plated = hud.and_then(|h| h.strip).is_some_and(|s| s.has_plate());
        painter.glow = Glow {
            hologram: match look {
                // A folha traz o próprio fundo.
                Some(_) if plated => 3.0,
                Some(HudLook::Hologram) => 1.0 + opened_at.elapsed().as_secs_f32().fract(),
                _ => 0.0,
            },
            finger: wrist::spot(poked.at),
        };
        let moving = motion.step(Instant::now(), (shared.ground)());
        let mut layers: Vec<Layer> = Vec::new();
        if frame.should_render {
            let now = Instant::now();
            let following = FOLLOWING.read().is_some();
            let picture = shared.capture.take().and_then(|picture| {
                let known = Known::of(&picture);
                if shared.switching.load(Acquire) {
                    last_switch = Some(now);
                }
                let switching = last_switch.is_some_and(|at| now - at < SWITCH_LASTS);
                let less = last_known.is_some_and(|k| known < k);
                let since = less.then(|| *less_since.get_or_insert(now));
                let jump = since.is_some_and(|at| switching || now - at < KNOWN_LASTS);
                if following && jump {
                    // Melhor segurar a anterior.
                    shared.capture.give_back(picture, false);
                    return None;
                }
                (last_known, less_since) = (Some(known), None);
                Some(picture)
            });
            let fresh = picture.is_some();
            if let Some(mut picture) = picture {
                covers = matches!(picture.left.shot, Some(Shot::Same { .. }));
                picture.move_views(|p| head.in_session(p));
                // O jogo sabe com que cabeça fez a imagem; sem isso, é uma estimativa.
                let gaze = match picture.left.head {
                    Some(known) => Some(head.in_session(known)),
                    None => poses.before(now, IMAGE_AGE),
                };
                let gaze = gaze.map(|g| head.eyes_at(g, &frame));
                let new = Held {
                    picture,
                    gaze,
                    used: false,
                };
                if let Some(old) = held.replace(new) {
                    old.give_back(shared, &painter)?;
                }
            }
            let more = following && config.frames.is_ours() && (shared.more_frames)();
            let period = Duration::from_nanos(frame.period_ns.max(0) as u64);
            PACE.set(more.then_some(config.frames), period);
            if fresh && let Some(h) = &held {
                let left = &h.picture.left;
                PACE.shown(regular.saturating_duration_since(left.at));
                mb_menu::pace::answered(left.at, left.before.map(|b| b.1), regular);
            }
            let made = match (&held, frame.views) {
                (Some(h), Some(views)) if more && !shared.capture.refusing() => {
                    let eyes = views.map(|v| v.pose.position);
                    let tools = (device, &queue, &shared.log);
                    let at = clock.target(regular, h.picture.left.at);
                    let nvidia = config.frames == Choice::Nvidia;
                    between.step(tools, nvidia, &h.picture, eyes, at)
                }
                _ => None,
            };
            if let Some(h) = &mut held
                && (fresh || made.is_some())
            {
                between.distinct += 1;
                crate::pace::IMAGES.fetch_add(1, Relaxed);
                let (picture, gaze) = (made.as_ref().unwrap_or(&h.picture), h.gaze);
                // Durante a troca ainda chegam imagens do modo antigo: cada uma é tratada pelo que é.
                let wanted = match (shared.stereo(), picture.left.shot) {
                    (StereoMode::Mono, _) => StereoMode::Mono,
                    (_, Some(Shot::One { .. })) => StereoMode::Depth,
                    (_, Some(Shot::Both { .. } | Shot::Half { .. })) => StereoMode::Full,
                    (mode, _) => mode,
                };
                if wanted != mode {
                    (mode, stage, fine) = (wanted, None, false);
                }
                let game = (picture.left.image.width, picture.left.image.height);
                let mut used = false;
                let drawn = match input_color(picture.left.color, config.image.hdr) {
                    None => Err(Problem::Fatal(format!(
                        "o jogo usa um formato de imagem que não conheço ({})",
                        picture.left.image.format.0
                    ))),
                    Some(color) => stage
                        .get_or_insert_with(|| {
                            stereo::stage(mode, device, &queue).unwrap_or_else(|e| {
                                shared.log.line(format!(
                                    "o modo \"{}\" não funciona nesta placa: {e}",
                                    mode.name()
                                ));
                                Box::new(stereo::SameImage)
                            })
                        })
                        .eyes(picture, gaze)
                        .map_err(graphics)
                        .and_then(|eyes| {
                            let game = eyes.part[0].size(game);
                            let overlay = picture.images().find_map(|i| i.overlay.as_ref());
                            fine |= overlay.is_some_and(|o| o.place != Place::Image);
                            let size = if eyes.right.is_some() {
                                screen::eye_size(
                                    if fine { info.recommended_size } else { game },
                                    info.recommended_size,
                                    config.stereo.scale,
                                    info.max_size,
                                )
                            } else {
                                let width = config.image.max_width.min(info.max_size.0);
                                screen::image_size(game, (width, info.max_size.1))
                            };
                            if eyes.right.is_some() && !std::mem::replace(&mut said_pairs, true) {
                                shared.log.line(format!(
                                    "uma imagem por olho: {}x{} do jogo, {}x{} no headset",
                                    game.0, game.1, size.0, size.1
                                ));
                            }
                            hud = overlay
                                .filter(|o| o.place != Place::Image)
                                .and_then(|o| o.wrist);
                            let look = Look {
                                wrist: hud.map_or(Vec::new(), |_| patches.clone()),
                                used: wrist::used(&patches, &found),
                                dim: if full { wrist::buttons(&patches) } else { 0 },
                                // Uma tela cheia do jogo aparece inteira.
                                hidden: hud
                                    .filter(|_| !covered)
                                    .and_then(|h| (h.hidden)())
                                    .map_or(0, wrist::pack),
                                dial,
                                color,
                                white_nits: config.image.white_nits,
                                size,
                                vignette: moving * config.comfort.vignette,
                                marks: shared.marks(|p| head.in_session(p)),
                                scope: (shared.scope)(picture.left.at)
                                    .map(|s| s.moved(|p| head.in_session(p))),
                                spot: (shared.spot)(picture.left.at).map(|p| {
                                    head.in_session(Pose::new(p, Default::default())).position
                                }),
                                overlay: overlay.map(|o| {
                                    (o.texture.clone(), Panel::new(o, picture, eyes.seen))
                                }),
                            };
                            canvas.game = game;
                            canvas.paint(&mut vr, &mut painter, &eyes, following, &look, &mut used)
                        }),
                };
                // Mesmo com erro no meio, algum passo pode já ter mandado a placa ler: a captura só reusa o lugar depois da fila de VR.
                h.used = true;
                match drawn {
                    Ok(()) => {
                        bad_frames = 0;
                        mb_menu::pace::shown(made.is_some());
                    }
                    Err(Problem::Vr(e)) if !e.is_lost() && bad_frames < MAX_BAD_FRAMES => {
                        // Um quadro perdido não é o fim: a imagem anterior continua valendo.
                        tracing::warn!("quadro de VR perdido: {e}");
                        bad_frames += 1;
                    }
                    Err(e) => {
                        let _ = vr.end_frame(&[]);
                        return Err(e);
                    }
                }
            }
            if !more && let Some(old) = held.take() {
                old.give_back(shared, &painter)?;
            }
            let fov = FOLLOWING.read();
            let flat = fov.is_none() || canvas.seen.is_none();
            if flat
                && around
                && let Some(head) = frame.head
            {
                opened = screen::in_front(head);
            }
            let layer = canvas.layer(fov, &config.screen, info.curved_layers, opened);
            if let Some(l) = &layer {
                let is_flat = !matches!(l, Layer::Eyes { .. });
                flat_frames += u32::from(is_flat);
                match (is_flat, flat_since) {
                    (true, None) if around => {
                        flat_since = Some(Instant::now());
                        flat_frames = 1;
                        let why = if fov.is_some() {
                            "imagem sem a pose da cabeça".into()
                        } else {
                            FOLLOWING.why()
                        };
                        shared
                            .log
                            .line(format!("a imagem foi para a tela parada: {why}"));
                    }
                    (false, Some(at)) => {
                        flat_since = None;
                        let ms = at.elapsed().as_millis();
                        shared.log.line(format!(
                            "em volta da cabeça de novo, depois de {ms} ms ({flat_frames} quadros)"
                        ));
                    }
                    _ => {}
                }
                around = !is_flat;
            }
            let still = layer.filter(|l| !matches!(l, Layer::Eyes { .. }));
            layers.extend(layer);
            // Por cima do jogo, e nunca sozinho: sem a imagem dele a pessoa não sabe onde está.
            if !layers.is_empty() {
                let tools = (device, &queue);
                // Só com a vista nos olhos: numa tela, o HUD do jogo está inteiro nela.
                if still.is_none() {
                    let old = &mut canvas.old;
                    layers.extend(under.layer(shared, &mut vr, device, &mut painter, old));
                }
                layers.extend(meter.layer(shared, &mut vr, tools, &mut painter, &mut canvas.old));
                layers.extend(board.layer(shared, &mut vr, tools, &mut painter, &mut canvas.old));
                // Com o painel do ModBridge aberto, a mão é dele.
                let screen = still.filter(|_| board.drawn.is_none());
                let at = (screen.as_ref(), &hands, frame.head);
                layers.extend(laser.layer(
                    shared,
                    &mut vr,
                    tools,
                    &mut painter,
                    &mut canvas.old,
                    at,
                ));
            }
        }
        vr.end_frame(&layers)?;
        for old in canvas.old.drain(..) {
            vr.destroy_quad(old);
        }
        if !layers.is_empty() {
            if *shown == 0 {
                shared.log.line("a imagem do jogo está no headset");
            }
            *shown += 1;
            shared.set_status(Status::Showing);
        } else if !frame.should_render {
            shared.set_status(Status::Asleep);
        }
        let mode = config.frames;
        let before = report.mode;
        let told = report.tick(shared.capture.counters(), *shown, mode);
        if told.is_some() || before != mode {
            // O que se mediu num modo não entra na conta do outro.
            let measured = shared.capture.measured();
            let theirs = before == Choice::Game;
            let line = cadence::line(measured, before.name(), theirs);
            if let Some(line) = line.filter(|_| told.is_some()) {
                shared.log.line(line);
            }
        }
        if let Some((mut line, seconds)) = told {
            if let Some(ms) = between.spent() {
                let rate = between.distinct as f64 / seconds;
                line += &format!(
                    ", {rate:.0} imagens diferentes por segundo, quadros intermediários em {ms:.2} ms de GPU"
                );
                line += &pace_line();
            }
            between.distinct = 0;
            if let Some(more) = stage.as_mut().and_then(|s| s.report()) {
                line = format!("{line}, {more}");
            }
            shared.log.line(line);
        }
    };
    shared.capture.set_want(false);
    if matches!(next, Next::Stop) {
        drop(painter);
        if let Err(e) = vr.close() {
            shared.log.line(format!("ao fechar a sessão: {e}"));
        }
    }
    Ok(next)
}

/// Desenha um quadro na superfície, criando outra se o tamanho mudou. A antiga vai para `old`, para sair só depois
/// que este quadro for entregue: assim a imagem não pisca.
fn paint(
    vr: &mut VrSession,
    surface: &mut Option<Surface>,
    old: &mut Vec<QuadId>,
    size: (u32, u32),
    draw: impl FnOnce(&mb_vr::Texture, (u32, u32)) -> windows::core::Result<()>,
) -> Result<(), Problem> {
    let mut new = None;
    let quad = match surface {
        Some(s) if s.size == size => s.quad,
        _ => {
            let quad = vr.create_quad(size.0, size.1)?;
            new = Some(quad);
            quad
        }
    };
    let result = (|| {
        let target = vr.acquire_quad(quad)?;
        let drawn = match &target.texture {
            Some(texture) => draw(texture, size).map_err(graphics),
            None => Ok(()),
        };
        // Sempre devolver, mesmo com erro.
        vr.release_quad(quad)?;
        drawn
    })();
    match (new, &result) {
        (Some(quad), Ok(())) => {
            old.extend(surface.replace(Surface { quad, size }).map(|s| s.quad));
        }
        (Some(quad), Err(_)) => vr.destroy_quad(quad),
        (None, _) => {}
    }
    result
}

/// Do instante em que o jogo lê a cabeça até a imagem ficar pronta: perto de dois quadros dele.
/// Só para quando o jogo não diz a pose exata.
const IMAGE_AGE: Duration = Duration::from_millis(25);

/// Depois deste tempo recebendo só imagens sem a pose, a estimativa volta a valer. Conta da primeira delas: depois de uma
/// travada as primeiras costumam vir sem.
const KNOWN_LASTS: Duration = Duration::from_millis(400);

/// Trocado o modo de 3D, o tempo para a primeira imagem do modo novo chegar. Até lá fica a última do antigo.
const SWITCH_LASTS: Duration = Duration::from_millis(400);

/// As últimas poses da cabeça, da mais velha para a mais nova.
#[derive(Default)]
struct Poses(VecDeque<(Instant, Pose)>);

impl Poses {
    /// Sem rastreamento, as antigas não valem mais.
    fn push(&mut self, at: Instant, pose: Option<Pose>) {
        let Some(pose) = pose else {
            return self.0.clear();
        };
        if self.0.len() == 32 {
            self.0.pop_front();
        }
        self.0.push_back((at, pose));
    }

    /// A que valia `age` antes de `now`, ou a mais velha que houver.
    fn before(&self, now: Instant, age: Duration) -> Option<Pose> {
        let old = |p: &&(Instant, Pose)| now.saturating_duration_since(p.0) >= age;
        self.0
            .iter()
            .rev()
            .find(old)
            .or(self.0.front())
            .map(|p| p.1)
    }
}

/// Como o jogo seguiu a proporção escolhida.
fn pace_line() -> String {
    let (ratio, s) = (PACE.ratio(), PACE.take_seen());
    let Some(ratio) = ratio.filter(|_| s.frames > 0) else {
        return ", jogo sem ritmo fixo".into();
    };
    let late = 100 * s.late / s.frames;
    format!(
        ", {} gerados por reais: um do jogo a cada {:.1} ms (±{:.1}), {late}% atrasados{}, imagem com {:.0} ms ao aparecer",
        ratio.name(),
        s.interval,
        s.spread,
        if late > 20 { " (abaixo do alvo)" } else { "" },
        s.age,
    )
}

/// Quantas imagens novas do jogo cada olho recebe por segundo: a média, e o ritmo no 1% de esperas mais longas.
fn per_eye(waits: &mut [f32]) -> Option<(f32, f32)> {
    waits.sort_by(|a, b| b.total_cmp(a));
    let rate = |all: &[f32]| all.len() as f32 / all.iter().sum::<f32>().max(1e-6);
    let worst = waits.len().div_ceil(100);
    (!waits.is_empty()).then(|| (rate(waits), rate(&waits[..worst])))
}

/// Uma linha por minuto no log, para medir sem ferramenta nenhuma.
struct Report {
    since: Instant,
    counters: Counters,
    shown: u64,
    mode: Choice,
    /// A última imagem nova do mundo, e a espera por cada uma, em segundos.
    last: Option<(u64, Instant)>,
    waits: Vec<f32>,
}

impl Report {
    fn new(counters: Counters) -> Self {
        Self {
            since: Instant::now(),
            counters,
            shown: 0,
            mode: Choice::Off,
            last: None,
            waits: Vec::new(),
        }
    }

    /// A linha, e quantos segundos ela cobre.
    fn tick(&mut self, now: Counters, shown: u64, mode: Choice) -> Option<(String, f64)> {
        let elapsed = self.since.elapsed();
        if self.last.is_none_or(|(images, _)| images != now.images) {
            let wait = self.last.map(|(_, at)| at.elapsed());
            let wait = wait.filter(|w| *w < LOADING);
            self.waits.extend(wait.map(|w| w.as_secs_f32()));
            self.last = Some((now.images, Instant::now()));
        }
        let changed = mode != self.mode;
        if elapsed < if changed { WORTH } else { REPORT } {
            if changed {
                *self = Self {
                    shown,
                    mode,
                    ..Self::new(now)
                };
            }
            return None;
        }
        let rate = |a: u64, b: u64| (a - b) as f64 / elapsed.as_secs_f64();
        let mut line = format!(
            "{}: jogo {:.0} fps, headset {:.0} fps, {} quadros do jogo pulados",
            match elapsed < REPORT {
                true => format!("últimos {} s", elapsed.as_secs()),
                false => "último minuto".into(),
            },
            rate(now.presents, self.counters.presents),
            rate(shown, self.shown),
            now.skipped - self.counters.skipped,
        );
        let pairs = now.pairs - self.counters.pairs;
        let broken = now.broken - self.counters.broken;
        if pairs + broken > 0 {
            line += &format!(", {pairs} pares de olhos, {broken} incompletos");
        }
        if let Some((mean, worst)) =
            per_eye(&mut self.waits).filter(|_| now.images > self.counters.images)
        {
            line += &format!(
                ", {mean:.1} imagens novas por olho por segundo ({worst:.1} no pior 1%), quadros gerados: {}",
                self.mode.name()
            );
        }
        let refused = now.refused - self.counters.refused;
        if refused > 0 {
            line += &format!(", {refused} recusados com partes de outro quadro");
        }
        *self = Self {
            shown,
            mode,
            ..Self::new(now)
        };
        Some((line, elapsed.as_secs_f64()))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use mb_vr::math::{Quat, Vec3};

    #[test]
    fn um_engasgo_da_placa_pula_o_quadro_e_nao_desliga() {
        let late = windows::core::Error::from(DXGI_ERROR_WAIT_TIMEOUT);
        let mut patience = Patience::default();
        for _ in 0..5 {
            assert!(patience.forgives(&late) && patience.forgives(&late));
            patience.on_time();
        }
        // Três seguidos: a placa não dá conta.
        assert!(patience.forgives(&late) && patience.forgives(&late));
        assert!(!patience.forgives(&late));
        assert!(!Patience::default().forgives(&windows::core::Error::empty()));
    }

    #[test]
    fn o_pior_um_por_cento_e_o_das_esperas_mais_longas() {
        assert!(per_eye(&mut []).is_none());
        let mut waits = vec![0.02; 198];
        waits.extend([0.05, 0.05]);
        let (mean, worst) = per_eye(&mut waits).unwrap();
        assert!((mean - 200.0 / 4.06).abs() < 0.01, "{mean}");
        assert!((worst - 20.0).abs() < 0.01, "{worst}");
    }

    #[test]
    fn escolhe_a_pose_de_quando_a_imagem_foi_feita() {
        let start = Instant::now();
        let at = |ms| start + Duration::from_millis(ms);
        let pose = |x| Pose::new(Vec3::new(x, 0.0, 0.0), Quat::IDENTITY);
        let mut p = Poses::default();
        assert!(p.before(at(0), IMAGE_AGE).is_none());
        for i in 0..100 {
            p.push(at(i * 8), Some(pose(i as f32)));
        }
        let x = |now| p.before(at(now), IMAGE_AGE).unwrap().position.x;
        assert_eq!(x(99 * 8), 95.0, "a primeira com 25 ms ou mais");
        assert_eq!(x(0), 68.0, "na falta, a mais velha");
        p.push(at(800), None);
        assert!(p.before(at(900), IMAGE_AGE).is_none());
    }
}
