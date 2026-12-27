//! Runtime falso: simula o headset em memória e confere se a sessão chama tudo na ordem que o
//! OpenXR exige. Serve para os testes deste crate e dos adaptadores.

use std::collections::{HashMap, VecDeque};
use std::sync::{Arc, Mutex, MutexGuard};

use crate::error::{Result, VrError};
use crate::math::{Fov, Pose, Vec3};
use crate::origin::{BaseSpace, Origin};
use crate::runtime::*;

const PERIODO_NS: i64 = 8_333_333;

/// O que o teste vê e muda.
#[derive(Debug)]
pub struct FakeState {
    /// A cabeça nas duas bases, como se vistas da mesma origem. `None` = sem rastreamento.
    pub head: Option<Pose>,
    /// Controles na base; a sessão recebe já no espaço do jogo.
    pub input: InputState,
    pub should_render: bool,
    pub ipd: f32,
    pub has_stage: bool,
    pub curved_layers: bool,
    /// Se preenchido, abrir a sessão falha com este erro.
    pub open_error: Option<VrError>,
    /// Falha na próxima chamada com este nome (`"wait_frame"`, `"end_frame"`...).
    pub fail_next: Option<(&'static str, VrError)>,

    pub open_sessions: u32,
    pub live_swapchains: u32,
    pub frames: u32,
    pub last_layers: Vec<BackendLayer>,
    pub vibrations: Vec<(Hand, Vibration)>,
    pub origin: Option<Origin>,
    /// Chamadas fora de ordem. Precisa terminar vazio.
    pub violations: Vec<String>,

    eventos: VecDeque<RuntimeEvent>,
    agora_ns: i64,
}

/// Cópias apontam para o mesmo headset falso.
#[derive(Debug, Clone)]
pub struct FakeRuntime(Arc<Mutex<FakeState>>);

impl Default for FakeRuntime {
    fn default() -> Self {
        Self(Arc::new(Mutex::new(FakeState {
            head: Some(Pose::new(Vec3::new(0.0, 1.7, 0.0), Default::default())),
            input: InputState::default(),
            should_render: true,
            ipd: 0.063,
            has_stage: true,
            curved_layers: false,
            open_error: None,
            fail_next: None,
            open_sessions: 0,
            live_swapchains: 0,
            frames: 0,
            last_layers: Vec::new(),
            vibrations: Vec::new(),
            origin: None,
            violations: Vec::new(),
            eventos: VecDeque::new(),
            agora_ns: 1_000_000_000,
        })))
    }
}

impl FakeRuntime {
    /// Não guarde o resultado enquanto usa a sessão: ela precisa da mesma trava.
    pub fn state(&self) -> MutexGuard<'_, FakeState> {
        // Um teste que falhou com a trava na mão não pode esconder a falha dos outros.
        self.0.lock().unwrap_or_else(|e| e.into_inner())
    }

    /// Enfileira um aviso, como o runtime faria.
    pub fn push(&self, evento: RuntimeEvent) {
        self.state().eventos.push_back(evento);
    }

    pub fn push_state(&self, estado: SessionState) {
        self.push(RuntimeEvent::State(estado));
    }

    /// Instante previsto do último quadro.
    pub fn now_ns(&self) -> i64 {
        self.state().agora_ns
    }
}

impl Runtime for FakeRuntime {
    fn open(&mut self) -> Result<Box<dyn Backend>> {
        let mut e = self.state();
        if let Some(erro) = e.open_error.clone() {
            return Err(erro);
        }
        e.open_sessions += 1;
        if e.open_sessions > 1 {
            e.violations.push("duas sessões abertas".into());
        }
        e.eventos = [SessionState::Idle, SessionState::Ready]
            .map(RuntimeEvent::State)
            .into();
        let info = RuntimeInfo {
            runtime: "Runtime falso".into(),
            headset: "Headset falso".into(),
            recommended_size: (1024, 1024),
            max_size: (4096, 4096),
            format: 29,
            has_stage: e.has_stage,
            curved_layers: e.curved_layers,
        };
        Ok(Box::new(Sessao {
            estado: self.clone(),
            info,
            rodando: false,
            saindo: false,
            esperou: false,
            no_quadro: false,
            cadeias: HashMap::new(),
            proxima: 0,
        }))
    }
}

#[derive(Default)]
struct Cadeia {
    quantas: usize,
    na_mao: bool,
}

struct Sessao {
    estado: FakeRuntime,
    info: RuntimeInfo,
    rodando: bool,
    saindo: bool,
    esperou: bool,
    no_quadro: bool,
    cadeias: HashMap<SwapchainId, Cadeia>,
    proxima: u32,
}

impl Sessao {
    /// Confere a ordem e solta a falha pedida pelo teste.
    fn chamada(&self, nome: &'static str, ordem_ok: bool) -> Result<MutexGuard<'_, FakeState>> {
        let mut e = self.estado.state();
        if !ordem_ok {
            e.violations.push(format!("{nome} fora de ordem"));
        }
        if e.fail_next.as_ref().is_some_and(|f| f.0 == nome)
            && let Some((_, erro)) = e.fail_next.take()
        {
            return Err(erro);
        }
        Ok(e)
    }

    fn para_o_jogo(e: &FakeState, pose: Pose) -> Pose {
        e.origin.map_or(pose, |o| o.from_base(pose))
    }
}

impl Backend for Sessao {
    fn info(&self) -> &RuntimeInfo {
        &self.info
    }

    fn poll_event(&mut self) -> Result<Option<RuntimeEvent>> {
        Ok(self.chamada("poll_event", true)?.eventos.pop_front())
    }

    fn begin_session(&mut self) -> Result<()> {
        let mut e = self.chamada("begin_session", !self.rodando)?;
        e.eventos.extend(
            [
                SessionState::Synchronized,
                SessionState::Visible,
                SessionState::Focused,
            ]
            .map(RuntimeEvent::State),
        );
        drop(e);
        self.rodando = true;
        Ok(())
    }

    fn end_session(&mut self) -> Result<()> {
        let mut e = self.chamada("end_session", self.rodando && !self.no_quadro)?;
        e.eventos.push_back(RuntimeEvent::State(SessionState::Idle));
        if self.saindo {
            e.eventos
                .push_back(RuntimeEvent::State(SessionState::Exiting));
        }
        drop(e);
        self.rodando = false;
        Ok(())
    }

    fn request_exit(&mut self) -> Result<()> {
        let mut e = self.chamada("request_exit", self.rodando)?;
        // O runtime real desce um degrau por vez.
        e.eventos.extend(
            [
                SessionState::Visible,
                SessionState::Synchronized,
                SessionState::Stopping,
            ]
            .map(RuntimeEvent::State),
        );
        drop(e);
        self.saindo = true;
        Ok(())
    }

    fn create_swapchain(&mut self, _: u32, _: u32) -> Result<SwapchainId> {
        self.chamada("create_swapchain", true)?.live_swapchains += 1;
        let id = SwapchainId(self.proxima);
        self.proxima += 1;
        self.cadeias.insert(id, Cadeia::default());
        Ok(id)
    }

    fn destroy_swapchain(&mut self, id: SwapchainId) {
        if self.cadeias.remove(&id).is_some() {
            self.estado.state().live_swapchains -= 1;
        }
    }

    fn images(&self, _: SwapchainId) -> &[Texture] {
        &[]
    }

    fn acquire(&mut self, id: SwapchainId) -> Result<usize> {
        let ok = self.cadeias.get(&id).is_some_and(|c| !c.na_mao);
        drop(self.chamada("acquire", ok)?);
        let c = self.cadeias.entry(id).or_default();
        c.na_mao = true;
        c.quantas += 1;
        Ok((c.quantas - 1) % 3)
    }

    fn release(&mut self, id: SwapchainId) -> Result<()> {
        let ok = self.cadeias.get(&id).is_some_and(|c| c.na_mao);
        drop(self.chamada("release", ok)?);
        self.cadeias.entry(id).or_default().na_mao = false;
        Ok(())
    }

    fn set_origin(&mut self, origin: Origin) -> Result<()> {
        let ok = origin.base == BaseSpace::Local || self.info.has_stage;
        self.chamada("set_origin", ok)?.origin = Some(origin);
        Ok(())
    }

    fn locate_head(&mut self, _: BaseSpace, _: i64) -> Result<Option<Pose>> {
        Ok(self.chamada("locate_head", self.no_quadro)?.head)
    }

    fn locate_views(&mut self, _: i64) -> Result<Option<[View; 2]>> {
        let e = self.chamada("locate_views", self.no_quadro)?;
        let Some(head) = e.head else { return Ok(None) };
        let head = Self::para_o_jogo(&e, head);
        Ok(Some([-1.0f32, 1.0].map(|lado| View {
            pose: head * Pose::new(Vec3::new(lado * e.ipd / 2.0, 0.0, 0.0), Default::default()),
            fov: quest3_fov(lado < 0.0),
        })))
    }

    fn read_input(&mut self, _: i64) -> Result<InputState> {
        let e = self.chamada("read_input", self.no_quadro)?;
        let mut i = e.input;
        for m in &mut i.hands {
            if let Some(g) = &mut m.grip {
                g.pose = Self::para_o_jogo(&e, g.pose);
            }
            m.aim = m.aim.map(|p| Self::para_o_jogo(&e, p));
        }
        Ok(i)
    }

    fn wait_frame(&mut self) -> Result<FrameTiming> {
        let ok = self.rodando && !self.esperou && !self.no_quadro;
        let mut e = self.chamada("wait_frame", ok)?;
        e.agora_ns += PERIODO_NS;
        let t = FrameTiming {
            display_time_ns: e.agora_ns,
            period_ns: PERIODO_NS,
            should_render: e.should_render,
        };
        drop(e);
        self.esperou = true;
        Ok(t)
    }

    fn begin_frame(&mut self) -> Result<()> {
        drop(self.chamada("begin_frame", self.esperou)?);
        self.esperou = false;
        self.no_quadro = true;
        Ok(())
    }

    fn end_frame(&mut self, time: i64, layers: &[BackendLayer]) -> Result<()> {
        let livre = |id: &SwapchainId| {
            self.cadeias
                .get(id)
                .is_some_and(|c| !c.na_mao && c.quantas > 0)
        };
        let imagens_ok = layers.iter().all(|l| match l {
            BackendLayer::Projection { images, .. } => images.iter().all(livre),
            BackendLayer::Quad { image, .. } => livre(image),
            BackendLayer::Cylinder { image, .. } => self.info.curved_layers && livre(image),
        });
        let mut e = self.chamada("end_frame", self.no_quadro && imagens_ok)?;
        if time != e.agora_ns {
            e.violations
                .push("end_frame com o tempo de outro quadro".into());
        }
        e.frames += 1;
        e.last_layers = layers.to_vec();
        drop(e);
        self.no_quadro = false;
        Ok(())
    }

    fn vibrate(&mut self, hand: Hand, vibration: Vibration) -> Result<()> {
        self.chamada("vibrate", self.rodando)?
            .vibrations
            .push((hand, vibration));
        Ok(())
    }

    fn stop_vibration(&mut self, _: Hand) -> Result<()> {
        drop(self.chamada("stop_vibration", self.rodando)?);
        Ok(())
    }
}

impl Drop for Sessao {
    fn drop(&mut self) {
        let mut e = self.estado.state();
        e.open_sessions -= 1;
        e.live_swapchains -= self.cadeias.len() as u32;
        e.eventos.clear();
    }
}

/// Campo de visão parecido com o do Quest 3, só para testes: mais largo para fora do que para
/// o nariz, e mais para baixo do que para cima.
pub fn quest3_fov(left_eye: bool) -> Fov {
    let (fora, dentro) = (54f32.to_radians(), 40f32.to_radians());
    let (left, right) = if left_eye {
        (-fora, dentro)
    } else {
        (-dentro, fora)
    };
    Fov {
        left,
        right,
        up: 44f32.to_radians(),
        down: -55f32.to_radians(),
    }
}
