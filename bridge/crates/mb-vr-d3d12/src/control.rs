//! Liga e desliga o VR com o jogo aberto, pelos atalhos ou pelo `vr.toml`. Vale o último que mudou.
//!
//! Desligado, só existem esta thread, que olha a data do arquivo duas vezes por segundo, e a dos atalhos.

use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, Ordering::*};
use std::sync::mpsc::{Receiver, Sender, channel};
use std::sync::{Arc, Mutex, PoisonError};
use std::thread::JoinHandle;
use std::time::{Duration, Instant, SystemTime};

use mb_vr::Eye;
use mb_vr::hands::HANDS;
use mb_vr::head::EYES;
use mb_vr::math::Vec3;
use windows::Win32::System::Diagnostics::Debug::MessageBeep;
use windows::Win32::System::Threading::{
    GetCurrentThread, SetThreadPriority, THREAD_PRIORITY_ABOVE_NORMAL,
};
use windows::Win32::UI::WindowsAndMessaging::{
    MB_ICONASTERISK, MB_ICONEXCLAMATION, MB_ICONHAND, MB_OK, MESSAGEBOX_STYLE,
};

use crate::aim;
use crate::capture::Capture;
use crate::config::{
    ComfortConfig, Dlss, HoldWeapon, KeysConfig, Latency, Mode, MonitorConfig, Palm, Reload,
    StereoMode, VrConfig, Walk, has_main_eye, with_main_eye, with_value,
};
use crate::hotkeys::{Command, Hotkeys};
use crate::monitor::Monitor;
use crate::notice;
use crate::pace::{Choice, PACE};
use crate::panel::{self, Offer};
use crate::scope::{ImageScope, ImageSpot};
use crate::session::{self, Shared};
use crate::stereo::{ImageDepth, ImageOverlay, ImageShot, OnStereo, StereoLocked};
use crate::whole::ImageWhole;
use crate::window::Window;
use crate::{
    Active, Connect, Ground, ImageHead, ImageRead, Log, MoreFrames, OnChange, Status, hooks,
};

/// Quanto esperar a sessão fechar. O runtime pode estar travado, e o jogo não tem culpa.
const CLOSE: Duration = Duration::from_secs(6);
/// De quanto em quanto tempo ver se a janela do jogo ainda existe.
const WINDOW_POLL: Duration = Duration::from_millis(50);
/// Sem nenhuma tecla por este tempo, o teste do olho principal termina sem escolha.
const TRIAL: Duration = Duration::from_secs(90);

/// Mostra uma frase curta na tela do jogo.
pub type Notice = Arc<dyn Fn(&str) + Send + Sync>;
/// Avisa o jogo das preferências de conforto.
pub type OnComfort = Arc<dyn Fn(ComfortConfig) + Send + Sync>;
/// Avisa o jogo do que o arquivo diz.
pub type OnConfig = Arc<dyn Fn(&VrConfig) + Send + Sync>;
/// Avisa o jogo do que vale no monitor, sem VR. `None` = tudo como o jogo faz.
pub type OnMonitor = Arc<dyn Fn(Option<&MonitorConfig>) + Send + Sync>;
/// A pessoa já está dentro da partida?
pub type InWorld = Arc<dyn Fn() -> bool + Send + Sync>;

pub struct Options {
    /// O `vr.toml`. Pode não existir: VR desligado.
    pub config_path: PathBuf,
    pub log: Log,
    /// Como conectar ao runtime. Em uso normal, `OpenXrRuntime::connect`.
    pub connect: Connect,
    /// De quanto em quanto tempo olhar o arquivo.
    pub poll: Duration,
    /// Intervalo entre tentativas sem headset ou depois de uma queda.
    pub retry: Duration,
    /// Avisado quando a imagem chega ao headset, ao trocar entre tela e VR, e ao desligar. Roda na thread de controle.
    pub on_change: OnChange,
    /// Com que olhar o jogo fez a imagem que está mostrando. Roda dentro do `Present`: rápido e sem espera.
    pub image_head: ImageHead,
    /// Quando ele leu essa cabeça. Sem isto, vale a hora do `Present`.
    pub image_read: ImageRead,
    /// De que olho é a imagem que o jogo está mostrando, e com que câmera foi feita. Vale mais que `image_head`.
    pub image_shot: ImageShot,
    /// A profundidade dessa imagem, para o modo `depth`.
    pub image_depth: ImageDepth,
    /// O HUD dessa imagem, se o jogo o entrega à parte.
    pub image_overlay: ImageOverlay,
    /// As respostas acima são todas da imagem que o jogo está mostrando? `false` a segura por até meio segundo, e a anterior continua,
    /// só virando com a cabeça. Roda depois de `image_shot`, dentro do `Present`.
    pub image_whole: ImageWhole,
    /// Pede ao jogo um modo de 3D: ao entrar no VR, quando o `vr.toml` muda, e `Mono` ao sair. Vem depois de
    /// `on_change`. `Mono` não pode ser recusado.
    pub on_stereo: OnStereo,
    /// Um modo de 3D desligado por segurança: quem o pedir recebe `default_stereo` e um aviso.
    pub stereo_locked: StereoLocked,
    /// Recebe `[comfort]` quando ele muda. Roda na thread de controle.
    pub on_comfort: OnComfort,
    /// Recebe o arquivo na primeira leitura e a cada mudança. Roda na thread de controle.
    pub on_config: OnConfig,
    /// Roda na thread de controle, a cada mudança.
    pub on_monitor: OnMonitor,
    /// Para `start.menu = "monitor"`: enquanto for `false`, o VR pedido pelo arquivo espera. Roda na thread de controle.
    pub in_world: InWorld,
    /// O jogo terminou de abrir? Enquanto for `false`, o VR pedido pelo arquivo espera: um runtime de verdade aberto junto com o
    /// jogo pode derrubá-lo. Roda na thread de controle.
    pub ready: InWorld,
    /// Mostra na tela o que um atalho mudou. Roda na thread de controle: não pode esperar. Falhar não muda o atalho.
    pub notice: Notice,
    /// Onde o jogo põe a pessoa parada, para a vinheta de conforto. Roda na thread de VR: rápido e sem espera.
    pub ground: Ground,
    /// A luneta por onde a pessoa mira, com o zoom dela.
    pub image_scope: ImageScope,
    /// Onde o tiro cai, para o jogo sem cruz no meio da tela.
    pub image_spot: ImageSpot,
    /// O jogo segue [`ComfortConfig::laser`]: a escolha aparece no painel.
    pub laser: bool,
    /// O jogo segue [`ComfortConfig::body_items`]: a escolha aparece no painel, e aqui vai o padrão. `None` = não segue.
    pub body_items: Option<bool>,
    /// Preencher os quadros do headset em que o jogo não entregou imagem. Precisa de `image_shot` e `image_depth`.
    pub more_frames: MoreFrames,
    /// O jogo tem DLSS, e quem usa segue [`VrConfig::dlss`] e [`VrConfig::own_dlss`].
    pub dlss: bool,
    /// Alguém chama a baixa latência do mod a cada quadro do jogo, conforme [`VrConfig::latency`].
    pub latency: bool,
    /// O jogo tem a dele, como o Reflex da NVIDIA, e quem usa segue [`Latency::Game`].
    pub game_latency: bool,
    /// O jogo tem geração de quadros própria, e quem usa segue [`Choice::Game`].
    pub game_frames: bool,
    /// O modo de 3D de quem não escreveu `stereo.mode` no `vr.toml`.
    pub default_stereo: StereoMode,
    /// O jogo tem o modo `depth` ("Desempenho"). `false` = ele não é oferecido, e quem o pedir no `vr.toml` recebe `default_stereo`.
    pub depth_mode: bool,
    /// Escutar o teclado.
    pub hotkeys: bool,
    /// Tocar os sons do Windows ao ligar, desligar e falhar.
    pub sounds: bool,
}

impl Options {
    pub fn new(app_name: &str, config_path: PathBuf, log: Log) -> Self {
        let name = app_name.to_string();
        Self {
            config_path,
            log,
            connect: Arc::new(move || mb_vr::openxr::OpenXrRuntime::connect(&name)),
            poll: Duration::from_millis(500),
            retry: Duration::from_secs(10),
            on_change: Arc::new(|_| {}),
            image_head: Arc::new(|| None),
            image_read: Arc::new(|| None),
            image_shot: Arc::new(|| None),
            image_depth: Arc::new(|| None),
            image_overlay: Arc::new(|| None),
            image_whole: Arc::new(|| true),
            on_stereo: Arc::new(|mode| mode == StereoMode::Mono),
            stereo_locked: Arc::new(|_| false),
            on_comfort: Arc::new(|_| {}),
            on_config: Arc::new(|_| {}),
            on_monitor: Arc::new(|_| {}),
            in_world: Arc::new(|| true),
            ready: Arc::new(|| true),
            notice: Arc::new(|_| {}),
            ground: Arc::new(|| None),
            image_scope: Arc::new(|_| None),
            image_spot: Arc::new(|_| None),
            laser: false,
            body_items: None,
            more_frames: Arc::new(|| false),
            dlss: false,
            latency: false,
            game_latency: false,
            game_frames: false,
            default_stereo: StereoMode::Mono,
            depth_mode: true,
            hotkeys: true,
            sounds: true,
        }
    }
}

/// O modo pedido, ou o do jogo se ninguém pediu ou se ele não tem o que pediram.
fn offered(wish: Option<StereoMode>, default: StereoMode, depth: bool) -> StereoMode {
    wish.filter(|w| depth || *w != StereoMode::Depth)
        .unwrap_or(default)
}

/// Para qual modo o atalho e o painel passam. `None` = o jogo não tem outro.
fn other(now: StereoMode, depth: bool) -> Option<StereoMode> {
    match now {
        StereoMode::Full => depth.then_some(StereoMode::Depth),
        _ => Some(StereoMode::Full),
    }
}

/// O VR do processo. Soltar desliga e restaura tudo.
pub struct Vr {
    stop: Arc<AtomicBool>,
    status: Arc<Mutex<Status>>,
    thread: Option<JoinHandle<()>>,
    commands: Sender<Command>,
    offer: Arc<Mutex<Option<Offer>>>,
    hotkeys: Option<Hotkeys>,
}

/// Começa a seguir o arquivo de configuração. Uma vez por processo; nunca no `DllMain`.
pub fn start(options: Options) -> std::io::Result<Vr> {
    let stop = Arc::new(AtomicBool::new(false));
    let status = Arc::new(Mutex::new(Status::Off));
    let (commands, inbox) = channel();
    let keys = Arc::new(Mutex::new(KeysConfig::default()));
    let offer = Arc::new(Mutex::new(None));
    let hotkeys = options.hotkeys;
    let thread = {
        let (stop, status, keys) = (stop.clone(), status.clone(), keys.clone());
        let panel = (commands.clone(), offer.clone());
        std::thread::Builder::new()
            .name("modbridge-vr-controle".into())
            .spawn(move || Control::new(options, status, inbox, keys, panel).run(&stop))?
    };
    let hotkeys = if hotkeys {
        let (commands, control) = (commands.clone(), thread.thread().clone());
        let send = move |c| {
            let _ = commands.send(c);
            control.unpark();
        };
        // Sem os atalhos, o arquivo ainda funciona.
        Hotkeys::start(keys, send).ok()
    } else {
        None
    };
    Ok(Vr {
        stop,
        status,
        thread: Some(thread),
        commands,
        offer,
        hotkeys,
    })
}

impl Vr {
    /// O mesmo que apertar o atalho.
    pub fn command(&self, command: Command) {
        let _ = self.commands.send(command);
        if let Some(t) = &self.thread {
            t.thread().unpark();
        }
    }

    /// Mostra uma pergunta no headset, no lugar da que houver. `None` tira. Sem ninguém vendo, ela espera.
    pub fn offer(&self, offer: Option<Offer>) {
        *self.offer.lock().unwrap_or_else(PoisonError::into_inner) = offer;
    }

    pub fn status(&self) -> Status {
        self.status
            .lock()
            .unwrap_or_else(PoisonError::into_inner)
            .clone()
    }
}

impl Drop for Vr {
    fn drop(&mut self) {
        self.hotkeys = None;
        self.stop.store(true, Release);
        if let Some(t) = self.thread.take() {
            t.thread().unpark();
            let _ = t.join();
        }
    }
}

struct Session {
    shared: Arc<Shared>,
    thread: JoinHandle<Option<String>>,
}

/// O teste do olho principal: a mesma cena com a imagem do jogo em um olho e depois no outro, sem dizer qual.
///
/// Antes, com um controle à vista, a mira (ver [`aim`]): ela só sugere, e a escolha daqui vale mais.
#[derive(Debug, Clone, Copy)]
struct Trial {
    /// Ainda na mira: a direção do alvo.
    aim: Option<Vec3>,
    /// O olho da primeira opção, sorteado.
    first: Eye,
    now: Eye,
    touched: Instant,
}

struct Control {
    options: Options,
    status: Arc<Mutex<Status>>,
    config: VrConfig,
    inbox: Receiver<Command>,
    keys: Arc<Mutex<KeysConfig>>,
    /// O que deve estar ligado.
    wanted: Active,
    /// O último aviso dado.
    told: Active,
    /// Um atalho pediu a mudança: dizer na tela quando ela acontecer.
    announce: bool,
    /// Uma proporção acabou de ser escolhida: dizer se o jogo não a alcança.
    unproven: Option<Choice>,
    /// O último modo de 3D pedido, e o que vale.
    asked: StereoMode,
    stereo: StereoMode,
    /// Data e tamanho do arquivo na última leitura.
    seen: Option<(SystemTime, u64)>,
    session: Option<Session>,
    /// O que vale no monitor agora, e quem acompanha a imagem dele.
    flat: Option<MonitorConfig>,
    /// Há avisos para pôr por cima da imagem.
    notices: bool,
    monitor: Option<Monitor>,
    /// Terminou por um motivo que não se resolve sozinho: espera o usuário desligar e ligar.
    blocked: bool,
    /// A janela do jogo sumiu com o VR ligado: ele só volta com uma nova.
    gone: Option<Window>,
    /// Sessão que não fechou a tempo. Enquanto existir, outra não abre.
    stuck: Option<JoinHandle<Option<String>>>,
    warned_stuck: bool,
    trial: Option<Trial>,
    /// O último olho principal que foi para o log.
    told_eye: Eye,
    /// O modo de 3D escolhido pelo atalho. Vale até o arquivo pedir outro.
    chosen: Option<StereoMode>,
    /// Já avisou que o modo pedido está desligado por segurança.
    warned_lock: bool,
    /// O que o painel do headset usa: por onde pede, e a pergunta à vista.
    panel: (Sender<Command>, Arc<Mutex<Option<Offer>>>),
    /// A pessoa já entrou na partida, ou pediu o VR sem esperar por ela.
    entered: bool,
    /// O aviso de que espera o jogo abrir já foi para o log.
    said_wait: bool,
    /// O arquivo já foi lido uma vez.
    read: bool,
}

/// O nome que quem joga vê.
fn in_menu(mode: StereoMode) -> &'static str {
    match mode {
        StereoMode::Mono => "sem 3D",
        StereoMode::Full => "Qualidade",
        StereoMode::Depth => "Desempenho",
    }
}

impl Control {
    fn new(
        options: Options,
        status: Arc<Mutex<Status>>,
        inbox: Receiver<Command>,
        keys: Arc<Mutex<KeysConfig>>,
        panel: (Sender<Command>, Arc<Mutex<Option<Offer>>>),
    ) -> Self {
        Self {
            options,
            status,
            told_eye: VrConfig::default().stereo.main_eye,
            config: VrConfig::default(),
            inbox,
            keys,
            wanted: Active::Off,
            told: Active::Off,
            announce: false,
            unproven: None,
            asked: StereoMode::Mono,
            stereo: StereoMode::Mono,
            seen: None,
            session: None,
            flat: None,
            notices: false,
            monitor: None,
            blocked: false,
            gone: None,
            stuck: None,
            warned_stuck: false,
            trial: None,
            chosen: None,
            warned_lock: false,
            panel,
            entered: false,
            said_wait: false,
            read: false,
        }
    }

    fn set_status(&self, status: Status) {
        *self.status.lock().unwrap_or_else(PoisonError::into_inner) = status;
    }

    fn run(mut self, stop: &AtomicBool) {
        self.options.log.line(format!(
            "desligado; F8 + T liga a tela, F8 + V liga o VR e F8 + D troca o modo de 3D (configuração: {})",
            self.options.config_path.display()
        ));
        while !stop.load(Acquire) {
            self.step();
            // Com a sessão aberta olha mais vezes: entre a janela sumir e o processo acabar há pouco tempo.
            let wait = match self.session {
                Some(_) => self.options.poll.min(WINDOW_POLL),
                None => self.options.poll,
            };
            std::thread::park_timeout(wait);
        }
        self.turn_off();
        self.tell();
        self.follow_monitor(false);
    }

    fn step(&mut self) {
        self.read_config();
        while let Ok(command) = self.inbox.try_recv() {
            self.obey(command);
        }
        if self
            .session
            .as_ref()
            .is_some_and(|s| s.thread.is_finished())
        {
            self.ended();
        }
        // Um runtime ainda aberto quando o processo acaba pode derrubar o jogo na saída (visto no Virtual Desktop).
        let closed = |s: &Session| s.shared.capture.closed_window();
        if let Some(window) = self.session.as_ref().and_then(closed) {
            self.options
                .log
                .line("a janela do jogo fechou: encerrando o VR");
            self.gone = Some(window);
            self.turn_off();
        }
        if self.gone.as_ref().is_some_and(Window::is_back) {
            self.gone = None;
        }
        if self.wanted != Active::Off {
            // Os ganchos são um só jogo: o monitor solta antes de o VR começar.
            self.follow_monitor(false);
        }
        if self.wanted == Active::Off {
            self.blocked = false;
            self.turn_off();
        } else if self.session.is_none() && !self.blocked && self.gone.is_none() && self.may_start()
        {
            self.turn_on();
        }
        self.tell();
        self.tell_missing();
        if self.wanted == Active::Off {
            self.follow_monitor(true);
        }
    }

    /// Sem VR, o que a pessoa escolheu para o monitor.
    fn follow_monitor(&mut self, may: bool) {
        let free = may && self.session.is_none() && self.stuck.is_none();
        let free = free && (self.options.ready)();
        let wish = Some(self.config.monitor).filter(|m| free && m.any());
        let notices = free && notice::wanted();
        let news = wish != self.flat;
        if !news && notices == self.notices {
            return;
        }
        self.notices = notices;
        let frames = |m: Option<MonitorConfig>| m.map(|m| m.frames).unwrap_or_default();
        let same = frames(wish) == frames(self.flat);
        self.flat = wish;
        let follows = notices || wish.is_some_and(|m| m.follows_image());
        if !follows || !same {
            self.monitor = None;
        }
        if follows && self.monitor.is_none() {
            let log = self.options.log.clone();
            match Monitor::start(self.capture(), frames(wish), log.clone()) {
                Ok(m) => self.monitor = Some(m),
                Err(e) => log.line(format!("sem VR: não criei a thread: {e}")),
            }
        }
        if news {
            (self.options.on_monitor)(wish.as_ref());
        }
    }

    fn capture(&self) -> Capture {
        let o = &self.options;
        Capture::new(
            o.log.clone(),
            o.image_head.clone(),
            o.image_read.clone(),
            o.image_shot.clone(),
            o.image_depth.clone(),
            o.image_overlay.clone(),
            o.image_whole.clone(),
        )
    }

    /// O headset espera o jogo abrir e, com `start.menu = "monitor"`, a pessoa entrar na partida.
    fn may_start(&mut self) -> bool {
        if !self.entered && (self.options.ready)() {
            self.entered = !self.config.start.only_world || (self.options.in_world)();
        } else if !self.entered && !std::mem::replace(&mut self.said_wait, true) {
            self.options
                .log
                .line("esperando o jogo abrir para procurar o headset");
        }
        self.entered
    }

    /// Um atalho, ou uma linha do painel. O mesmo de novo desliga; depois de uma falha, tenta outra vez.
    fn obey(&mut self, command: Command) {
        let target = match command {
            Command::Recenter => {
                if let Some(s) = &self.session {
                    s.shared.recenter.store(true, Release);
                }
                return;
            }
            Command::Settle => {
                if let Some(s) = &self.session {
                    s.shared.settle.store(true, Release);
                }
                return;
            }
            Command::TurnStep
            | Command::Walk
            | Command::Reload
            | Command::Body
            | Command::Hud
            | Command::Palm
            | Command::Hold
            | Command::Vignette
            | Command::Posture
            | Command::Laser
            | Command::BodyItems => {
                return self.other_comfort(command);
            }
            Command::Enter | Command::Leave => {
                let to = if command == Command::Enter {
                    Active::Vr
                } else {
                    Active::Off
                };
                self.blocked = false;
                if self.wanted == to {
                    return;
                }
                // Daqui em diante é o caminho do atalho.
                if to == Active::Off {
                    self.wanted = Active::Vr;
                }
                Active::Vr
            }
            Command::Stereo => return self.other_stereo(),
            Command::Frames => return self.other_frames(),
            Command::Dlss => return self.other_dlss(),
            Command::DlssFrom => return self.whose_dlss(),
            Command::Sharpness => return self.other_sharpness(),
            Command::Latency => return self.other_latency(),
            Command::Eye => return self.compare(),
            Command::PickEye => return self.pick(),
            Command::Screen => Active::Screen,
            Command::Vr => Active::Vr,
        };
        self.announce = true;
        self.entered = true;
        let retry = std::mem::take(&mut self.blocked);
        self.wanted = if self.wanted == target && !retry {
            Active::Off
        } else {
            target
        };
        // Ao entrar no VR, a frente é para onde a pessoa olha agora.
        if self.wanted == Active::Vr
            && let Some(s) = &self.session
        {
            s.shared.recenter.store(true, Release);
        }
        self.options.log.line(match self.wanted {
            Active::Off => "atalho: desligar",
            Active::Screen => "atalho: ligar a tela",
            Active::Vr => "atalho: ligar o VR",
        });
        // Sem o headset na cabeça, o som é a única resposta ao atalho.
        self.sound(MB_OK);
    }

    /// O modo pedido e, se ele está desligado por segurança, o que vale no lugar.
    fn wished_stereo(&self) -> (StereoMode, bool) {
        let default = self.options.default_stereo;
        let wish = self.chosen.or(self.config.stereo.mode);
        let wish = offered(wish, default, self.options.depth_mode);
        let locked = |mode| (self.options.stereo_locked)(mode);
        match (locked(wish), locked(default)) {
            (false, _) => (wish, false),
            (true, false) => (default, true),
            (true, true) => (StereoMode::Mono, true),
        }
    }

    fn tell_locked(&mut self, mode: StereoMode) {
        self.warned_lock = true;
        let text = format!("Modo {} desligado por segurança", in_menu(mode));
        self.options.log.line(format!(
            "{text}; usando \"{}\"",
            self.wished_stereo().0.name()
        ));
        (self.options.notice)(&text);
    }

    /// Qualidade ou desempenho, com o VR ligado.
    fn other_stereo(&mut self) {
        if self.told != Active::Vr {
            self.options
                .log
                .line("o atalho do modo de 3D só vale com o VR ligado");
            return self.sound(MB_ICONHAND);
        }
        let now = self.wished_stereo().0;
        let Some(next) = other(now, self.options.depth_mode) else {
            (self.options.notice)("Este jogo só tem este modo de 3D");
            return self.sound(MB_ICONHAND);
        };
        if (self.options.stereo_locked)(next) {
            self.tell_locked(next);
            return self.sound(MB_ICONHAND);
        }
        self.chosen = Some(next);
        self.tell_stereo();
        let name = in_menu(self.asked);
        let worked = self.stereo == self.asked;
        (self.options.notice)(&if worked {
            format!("Modo {name}")
        } else {
            format!("Modo {name} indisponível agora")
        });
        self.sound(if worked { MB_OK } else { MB_ICONHAND });
    }

    /// A próxima proporção de quadros gerados.
    fn other_frames(&mut self) {
        let mut next = self.config.frames.next();
        if next == Choice::Game && !self.options.game_frames {
            next = next.next();
        }
        self.config.frames = next;
        self.keep("frames", "ratio", next.name());
        (self.options.notice)(&in_words(next));
        self.unproven = next.is_fixed().then_some(next);
        self.sound(MB_OK);
    }

    fn other_dlss(&mut self) {
        if !self.options.dlss {
            return self.sound(MB_ICONHAND);
        }
        self.config.dlss = Dlss::next(self.config.dlss);
        let name = self.config.dlss.map_or("game", Dlss::name);
        self.keep("dlss", "mode", name);
        self.sound(MB_OK);
    }

    fn whose_dlss(&mut self) {
        if !self.options.dlss {
            return self.sound(MB_ICONHAND);
        }
        self.config.own_dlss = !self.config.own_dlss;
        let name = if self.config.own_dlss { "mod" } else { "game" };
        self.keep("dlss", "from", name);
        self.sound(MB_OK);
    }

    fn other_sharpness(&mut self) {
        if !self.options.dlss || !self.config.own_dlss {
            return self.sound(MB_ICONHAND);
        }
        self.config.sharpness = panel::next(&panel::SHARPNESS, self.config.sharpness);
        self.keep_value("dlss", "sharpness", &format!("{:?}", self.config.sharpness));
        self.sound(MB_OK);
    }

    fn other_latency(&mut self) {
        if !self.options.latency {
            return self.sound(MB_ICONHAND);
        }
        let mut next = self.config.latency.next();
        if next == Latency::Game && !self.options.game_latency {
            next = next.next();
        }
        self.config.latency = next;
        self.keep("latency", "mode", next.name());
        self.sound(MB_OK);
    }

    /// Faz valer o que já está em `config`, e o grava.
    fn keep(&mut self, section: &str, key: &str, name: &str) {
        self.keep_value(section, key, &format!("\"{name}\""));
    }

    /// `value`: como fica no arquivo.
    fn keep_value(&mut self, section: &str, key: &str, value: &str) {
        self.share_config();
        (self.options.on_config)(&self.config);
        let saved = self.rewrite(|text| with_value(text, section, key, value));
        self.options.log.line(match saved {
            Ok(()) => format!("{section}: {value}"),
            Err(e) => format!("{section}: {value}, mas não gravei no vr.toml: {e}"),
        });
    }

    /// Uns segundos depois da escolha já se sabe se o jogo dá conta.
    fn tell_missing(&mut self) {
        let Some(choice) = self.unproven else { return };
        let Some((rate, wanted)) = PACE.reached(choice) else {
            return;
        };
        self.unproven = None;
        let missing = (wanted - rate).round();
        if missing >= 1.0 {
            let text = format!(
                "{}: o jogo está em {rate:.0}, faltam {missing:.0}",
                in_words(choice)
            );
            (self.options.notice)(&text);
            self.options.log.line(text);
        }
    }

    /// O próximo valor de uma escolha de conforto, que fica no `vr.toml`.
    fn other_comfort(&mut self, command: Command) {
        let c = &mut self.config.comfort;
        let (name, value) = match command {
            Command::TurnStep => {
                c.turn_step = panel::next(&panel::TURNS, c.turn_step);
                ("turn_step", c.turn_step.to_string())
            }
            Command::Walk => {
                c.walk = match c.walk {
                    Walk::Head => Walk::Hand,
                    Walk::Hand => Walk::Head,
                };
                ("walk", format!("\"{}\"", c.walk.name()))
            }
            Command::Reload => {
                c.reload = match c.reload {
                    Reload::Manual => Reload::Simple,
                    Reload::Simple => Reload::Manual,
                };
                ("reload", format!("\"{}\"", c.reload.name()))
            }
            Command::Body => {
                c.body_tracking = !c.body_tracking;
                ("body_tracking", c.body_tracking.to_string())
            }
            Command::Hud => {
                c.hud = c.hud.next();
                ("hud", format!("\"{}\"", c.hud.name()))
            }
            Command::Palm => {
                c.palm = match c.palm {
                    Palm::Button => Palm::Look,
                    Palm::Look => Palm::Button,
                };
                ("palm", format!("\"{}\"", c.palm.name()))
            }
            Command::Hold => {
                c.hold_weapon = match c.hold_weapon {
                    HoldWeapon::Grip => HoldWeapon::Keep,
                    HoldWeapon::Keep => HoldWeapon::Grip,
                };
                ("hold_weapon", format!("\"{}\"", c.hold_weapon.name()))
            }
            Command::Vignette => {
                c.vignette = panel::next(&panel::VIGNETTES, c.vignette);
                ("vignette", format!("{:.1}", c.vignette))
            }
            Command::Laser => {
                c.laser = !c.laser;
                ("laser", c.laser.to_string())
            }
            Command::BodyItems => {
                let on = !c.body_items.unwrap_or_default();
                c.body_items = Some(on);
                ("body_items", on.to_string())
            }
            _ => {
                c.seated = !c.seated;
                let name = if c.seated { "seated" } else { "standing" };
                ("posture", format!("\"{name}\""))
            }
        };
        (self.options.on_comfort)(self.config.comfort);
        self.share_config();
        let saved = self.rewrite(|text| with_value(text, "comfort", name, &value));
        self.options.log.line(match saved {
            Ok(()) => format!("conforto: {name} = {value}"),
            Err(e) => format!("conforto: {name} = {value}, mas não gravei no vr.toml: {e}"),
        });
    }

    /// Começa o teste do olho principal, ou mostra a outra opção. Um som para a primeira e outro para a segunda.
    fn compare(&mut self) {
        if self.stereo != StereoMode::Depth {
            self.options
                .log
                .line("o teste do olho principal é do modo de 3D \"depth\", com o VR ligado");
            return self.sound(MB_ICONHAND);
        }
        let trial = match self.trial {
            None if let Some(target) = Self::aim_target() => {
                self.options.log.line(
                    "teste do olho principal: de olhos abertos, cubra o anel com a ponta do controle e aperte F8 + O; F8 + P pula",
                );
                self.trial = Some(Trial {
                    aim: Some(target),
                    first: self.config.stereo.main_eye,
                    now: self.config.stereo.main_eye,
                    touched: Instant::now(),
                });
                self.share_config();
                return self.sound(MB_OK);
            }
            Some(Trial {
                aim: Some(target), ..
            }) => {
                self.aimed(target);
                Self::first_option(&self.options.log)
            }
            Some(t) => Trial {
                now: Eye::BOTH[1 - t.now.index()],
                touched: Instant::now(),
                ..t
            },
            None => Self::first_option(&self.options.log),
        };
        self.show_option(trial);
    }

    fn show_option(&mut self, trial: Trial) {
        self.trial = Some(trial);
        self.share_config();
        self.sound(if trial.now == trial.first {
            MB_ICONASTERISK
        } else {
            MB_ICONEXCLAMATION
        });
    }

    /// O começo da comparação, com a ordem sorteada.
    fn first_option(log: &Log) -> Trial {
        let seed = SystemTime::now()
            .duration_since(SystemTime::UNIX_EPOCH)
            .map_or(0, |d| d.subsec_nanos() / 100);
        let first = Eye::BOTH[(seed % 2) as usize];
        log.line(
            "teste do olho principal: F8 + O alterna entre as duas opções; F8 + P fica com a que está aparecendo",
        );
        Trial {
            aim: None,
            first,
            now: first,
            touched: Instant::now(),
        }
    }

    /// Para onde mirar, se há um controle à vista.
    fn aim_target() -> Option<Vec3> {
        let seen = HANDS.read()?.hands;
        let any = seen.iter().any(|h| h.aim.is_some() || h.grip.is_some());
        aim::target(&EYES.read()?).filter(|_| any)
    }

    /// O fim da mira: o olho achado vira a sugestão.
    fn aimed(&mut self, target: Vec3) {
        let found = EYES
            .read()
            .zip(HANDS.read())
            .and_then(|(eyes, input)| aim::eye(&eyes, aim::tip(&eyes, &input, target)?, target));
        let Some(eye) = found else {
            return self.options.log.line("mira: não deu para dizer o olho");
        };
        let path = &self.options.config_path;
        // Uma escolha já gravada vale mais.
        let chosen = std::fs::read_to_string(path).is_ok_and(|t| has_main_eye(&t));
        self.options.log.line(format!(
            "mira: {eye:?}{}",
            if chosen {
                ", e fica o que já estava escolhido"
            } else {
                ""
            }
        ));
        if !chosen {
            self.config.stereo.main_eye = eye;
            if let Err(e) = self.save_main_eye(eye) {
                self.options.log.line(format!("não gravei no vr.toml: {e}"));
            }
        }
    }

    fn save_main_eye(&self, eye: Eye) -> std::io::Result<()> {
        self.rewrite(|text| with_main_eye(text, eye))
    }

    fn rewrite(&self, change: impl FnOnce(&str) -> String) -> std::io::Result<()> {
        let path = &self.options.config_path;
        match std::fs::read_to_string(path) {
            Err(e) if e.kind() != std::io::ErrorKind::NotFound => Err(e),
            text => {
                // Arquivo novo e troca de nome: ninguém lê pela metade.
                let new = path.with_extension("novo");
                std::fs::write(&new, change(&text.unwrap_or_default()))
                    .and_then(|()| std::fs::rename(&new, path))
            }
        }
    }

    /// Guarda no `vr.toml` o olho que está valendo no teste. Na mira, só passa para a comparação.
    fn pick(&mut self) {
        let Some(trial) = self.trial.take() else {
            return;
        };
        if trial.aim.is_some() {
            return self.show_option(Self::first_option(&self.options.log));
        }
        let saved = self.save_main_eye(trial.now);
        self.config.stereo.main_eye = trial.now;
        self.share_config();
        self.options.log.line(match saved {
            Ok(()) => format!("olho principal escolhido: {:?}", trial.now),
            Err(e) => format!("olho principal escolhido, mas não gravei no vr.toml: {e}"),
        });
        self.sound(MB_OK);
    }

    /// Passa a configuração à sessão, com o olho do teste no lugar do escolhido.
    fn share_config(&mut self) {
        let config = self.current_config();
        let eye = config.stereo.main_eye;
        if std::mem::replace(&mut self.told_eye, eye) != eye {
            self.options.log.line(format!("olho principal: {eye:?}"));
        }
        if let Some(s) = &self.session {
            s.shared.set_aim(self.trial.and_then(|t| t.aim));
            *s.shared
                .config
                .lock()
                .unwrap_or_else(PoisonError::into_inner) = config;
        }
    }

    fn current_config(&self) -> VrConfig {
        let mut config = self.config.clone();
        if let Some(t) = self.trial {
            config.stereo.main_eye = t.now;
        }
        config
    }

    /// Avisa quem usa quando o que está de fato no headset muda.
    fn tell(&mut self) {
        let live = self.session.is_some()
            && matches!(
                *self.status.lock().unwrap_or_else(PoisonError::into_inner),
                Status::Showing | Status::Asleep
            );
        let now = if live { self.wanted } else { Active::Off };
        if let Some(s) = &self.session {
            s.shared.flat.store(self.wanted == Active::Screen, Release);
        }
        if now != self.told {
            self.told = now;
            (self.options.on_change)(now);
            if now == self.wanted && std::mem::take(&mut self.announce) {
                (self.options.notice)(match now {
                    Active::Off => "VR desligado",
                    Active::Screen => "Tela virtual ligada",
                    Active::Vr => "VR ligado",
                });
            }
        }
        self.tell_stereo();
    }

    fn tell_stereo(&mut self) {
        let (wish, locked) = match self.told {
            Active::Vr => self.wished_stereo(),
            _ => (StereoMode::Mono, false),
        };
        if locked && !self.warned_lock {
            let asked = self.chosen.or(self.config.stereo.mode);
            self.tell_locked(asked.unwrap_or(self.options.default_stereo));
        }
        self.warned_lock &= locked;
        if wish != self.asked {
            self.asked = wish;
            let busy = |on| {
                if let Some(s) = &self.session {
                    s.shared.switching.store(on, Release);
                }
            };
            busy(true);
            let ok = wish == StereoMode::Mono || (self.options.on_stereo)(wish);
            let now = if ok { wish } else { StereoMode::Mono };
            if !ok {
                self.options.log.line(format!(
                    "o modo de 3D \"{}\" não está disponível agora neste jogo; usando \"mono\", a mesma imagem nos dois olhos",
                    wish.name()
                ));
            } else if self.told == Active::Vr {
                self.options
                    .log
                    .line(format!("modo de 3D: \"{}\"", wish.name()));
            }
            if now == StereoMode::Mono && self.stereo != StereoMode::Mono {
                (self.options.on_stereo)(StereoMode::Mono);
            }
            busy(false);
            self.stereo = now;
        }
        if let Some(s) = &self.session {
            s.shared.set_stereo(self.stereo);
        }
        let over = |t: &Trial| self.stereo != StereoMode::Depth || t.touched.elapsed() > TRIAL;
        if self.trial.as_ref().is_some_and(over) {
            self.trial = None;
            self.share_config();
            self.options
                .log
                .line("teste do olho principal: terminou sem escolha");
        }
    }

    fn sound(&self, kind: MESSAGEBOX_STYLE) {
        if self.options.sounds {
            // SAFETY: sem ponteiros; o som toca em segundo plano.
            let _ = unsafe { MessageBeep(kind) };
        }
    }

    fn read_config(&mut self) {
        let path = &self.options.config_path;
        let now = std::fs::metadata(path)
            .and_then(|m| Ok((m.modified()?, m.len())))
            .ok();
        if now == self.seen && self.read {
            return;
        }
        let mut config = if now.is_none() {
            VrConfig::default()
        } else {
            // Arquivo preso por quem está gravando: a data não é anotada, e a próxima volta tenta de novo.
            let Ok(text) = std::fs::read_to_string(path) else {
                return;
            };
            match VrConfig::parse(&text) {
                Ok((config, warnings)) => {
                    for w in warnings {
                        self.options.log.line(format!("vr.toml: {w}"));
                    }
                    config
                }
                Err(e) => {
                    self.options
                        .log
                        .line(format!("vr.toml ignorado, não consegui ler: {e}"));
                    self.config.clone()
                }
            }
        };
        self.seen = now;
        let first = !std::mem::replace(&mut self.read, true);
        // Pedido de voltar, com o jogo aberto: não espera a partida, porque a pessoa está pedindo agora.
        let again = !first && config.enabled && config.start.enter != self.config.start.enter;
        if again {
            (self.blocked, self.entered) = (false, true);
        }
        // O atalho vale até o arquivo pedir outra coisa.
        if again || (config.enabled, config.mode) != (self.config.enabled, self.config.mode) {
            self.wanted = match (config.enabled, config.mode) {
                (false, _) => Active::Off,
                (true, Mode::Screen) => Active::Screen,
                (true, Mode::Vr) => Active::Vr,
            };
        }
        *self.keys.lock().unwrap_or_else(PoisonError::into_inner) = config.keys.clone();
        if config.stereo.mode != self.config.stereo.mode {
            self.chosen = None;
        }
        let shown = config.comfort.body_items.or(self.options.body_items);
        config.comfort.body_items = shown;
        if config.comfort != self.config.comfort {
            (self.options.on_comfort)(config.comfort);
        }
        let changed = first || config != self.config;
        self.config = config;
        self.share_config();
        if changed {
            (self.options.on_config)(&self.config);
        }
    }

    fn turn_on(&mut self) {
        if let Some(old) = self.stuck.take_if(|t| t.is_finished()) {
            let _ = old.join();
            self.warned_stuck = false;
        }
        if self.stuck.is_some() {
            if !std::mem::replace(&mut self.warned_stuck, true) {
                self.options.log.line(
                    "a sessão de VR anterior ainda não encerrou; feche e abra o jogo se demorar",
                );
            }
            return;
        }
        self.options.log.line("VR ligado: procurando o headset");
        let shared = Arc::new(Shared {
            stop: AtomicBool::new(false),
            recenter: AtomicBool::new(false),
            settle: AtomicBool::new(false),
            flat: AtomicBool::new(self.wanted == Active::Screen),
            commands: self.panel.0.clone(),
            offer: self.panel.1.clone(),
            config: Mutex::new(self.current_config()),
            stereo: Mutex::new(self.stereo),
            switching: AtomicBool::new(false),
            aim: Mutex::new(None),
            ground: self.options.ground.clone(),
            scope: self.options.image_scope.clone(),
            spot: self.options.image_spot.clone(),
            more_frames: self.options.more_frames.clone(),
            dlss: self.options.dlss,
            latency: self.options.latency,
            laser: self.options.laser,
            body_items: self.options.body_items.is_some(),
            depth_mode: self.options.depth_mode,
            capture: Arc::new(self.capture()),
            log: self.options.log.clone(),
            connect: self.options.connect.clone(),
            retry: self.options.retry,
            status: self.status.clone(),
        });
        let theirs = shared.clone();
        let thread = std::thread::Builder::new()
            .name("modbridge-vr".into())
            .spawn(move || {
                // O jogo pode ocupar todos os núcleos, e o headset não espera.
                // SAFETY: vale só para esta thread.
                let _ =
                    unsafe { SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_ABOVE_NORMAL) };
                let run = std::panic::AssertUnwindSafe(|| session::run(&theirs));
                std::panic::catch_unwind(run)
                    .unwrap_or_else(|_| Some("erro interno na sessão de VR".into()))
            });
        match thread {
            Ok(thread) => self.session = Some(Session { shared, thread }),
            Err(e) => {
                self.options
                    .log
                    .line(format!("VR desligado: não criei a thread: {e}"));
                self.blocked = true;
            }
        }
    }

    /// Tira os ganchos e solta tudo o que é do jogo. Não depende da thread de VR, que pode estar presa no runtime.
    fn release_game(&self, capture: &Capture) {
        capture.stop();
        let stuck = hooks::remove();
        if stuck > 0 {
            self.options.log.line(format!(
                "{stuck} desvios ficaram porque outro programa enganchou depois; eles só repassam a chamada"
            ));
        }
    }

    /// A sessão acabou sozinha.
    fn ended(&mut self) {
        let Some(s) = self.session.take() else { return };
        self.release_game(&s.shared.capture);
        let reason = s
            .thread
            .join()
            .ok()
            .flatten()
            .unwrap_or_else(|| "a sessão terminou".into());
        self.options.log.line(format!(
            "VR desligado: {reason}. O jogo segue na tela normal; para tentar de novo, use o atalho"
        ));
        if mb_vr::openxr::LEAKED.load(Acquire) {
            (self.options.notice)("VR desligado: a placa de vídeo demorou demais");
        }
        self.set_status(Status::Failed(reason));
        self.blocked = true;
        self.sound(MB_ICONHAND);
    }

    fn turn_off(&mut self) {
        let Some(s) = self.session.take() else {
            // Só troca o aviso de falha depois que o usuário desliga.
            self.set_status(Status::Off);
            return;
        };
        s.shared.stop.store(true, Release);
        // O headset mostra a despedida enquanto a thread fecha a sessão; as cópias já pararam.
        self.release_game(&s.shared.capture);
        let until = Instant::now() + CLOSE;
        while !s.thread.is_finished() && Instant::now() < until {
            std::thread::sleep(Duration::from_millis(5));
        }
        if s.thread.is_finished() {
            let _ = s.thread.join();
            self.options
                .log
                .line("VR desligado: o jogo está como antes");
        } else {
            self.stuck = Some(s.thread);
            self.options
                .log
                .line("VR desligado, mas o runtime não respondeu ao pedido de fechar a sessão");
        }
        self.set_status(Status::Off);
    }
}

/// "1 gerado para cada 2 reais".
fn in_words(choice: Choice) -> String {
    let ratio = match choice {
        Choice::Off => return "Reprojeção: desligada".into(),
        Choice::Auto => return "Reprojeção: automática".into(),
        Choice::Nvidia => return "Quadros gerados: NVIDIA, 1 para cada 1 do jogo".into(),
        Choice::Game => return "Reprojeção: os quadros do jogo".into(),
        Choice::Fixed(ratio) => ratio,
    };
    let (made, real) = ratio.counts();
    let s = |n, one, more| if n == 1 { one } else { more };
    format!(
        "{made} {} para cada {real} {}",
        s(made, "gerado", "gerados"),
        s(real, "real", "reais")
    )
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_mode_the_game_lacks_is_never_used() {
        use StereoMode::*;
        assert_eq!(offered(Some(Depth), Full, false), Full);
        assert_eq!(offered(Some(Depth), Full, true), Depth);
        assert_eq!(offered(Some(Mono), Full, false), Mono);
        assert_eq!(offered(None, Full, false), Full);
        assert_eq!(other(Full, false), None);
        assert_eq!(other(Full, true), Some(Depth));
        assert_eq!(other(Mono, false), Some(Full));
    }
}
