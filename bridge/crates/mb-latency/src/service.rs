//! A baixa latência do processo: quem escolhe, quem começa os quadros e quem apresenta ficam em threads e módulos diferentes.
//!
//! ```text
//!  choose(modo) ─┐
//!  gpu(device) ──┴─► begin, a cada quadro ─► before_present / after_present
//! ```

use std::sync::atomic::{AtomicBool, AtomicU32, AtomicU64, Ordering::*};
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::time::{Duration, Instant};

use crate::driver::{Driver, Marker, Times};
use crate::own::Own;
use crate::{Gpu, Mode};

/// Sem quadros por este tempo, outro pode ter mudado o driver: o modo é pedido de novo.
const AGAIN: Duration = Duration::from_millis(250);

/// Depois deste tanto de quadros pedindo, o driver que ainda diz "desligado" não vai ligar.
const ENOUGH: u32 = 90;

/// Onde o quadro começa.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Place {
    /// O jogo tem um lugar conhecido, e dele alguém chama [`begin`].
    Game,
    /// Não se conhece: vale a volta do `Present`. Num jogo que lê os comandos em outra thread, ajuda menos.
    AfterPresent,
}

/// Uma baixa latência de fora, que vem com quem gera os quadros. Enquanto ela vale, a nossa e a do driver ficam paradas.
pub trait Outside: Send + Sync {
    /// Segura o começo do quadro.
    fn begin(&self);
    /// O jogo vai entregar o quadro.
    fn before_present(&self);
}

enum Kind {
    Driver(Driver),
    Own(Own),
}

struct Ready {
    kind: Kind,
    /// O último modo pedido ao driver, e quando foi o último quadro.
    applied: Mutex<(Option<Mode>, Option<Instant>)>,
    /// Quadros desde que ele foi ligado, até [`ENOUGH`].
    tried: AtomicU32,
}

#[derive(Default)]
struct State {
    choice: Option<(Mode, Place)>,
    gpu: Option<Gpu>,
    /// A espera própria mesmo com o Reflex do driver.
    own: bool,
    ready: Option<Arc<Ready>>,
    outside: Option<Arc<dyn Outside>>,
    /// Por que não há nenhum para esta placa.
    failed: Option<String>,
    /// Por que não é o do driver.
    not_driver: Option<String>,
}

// SAFETY: devices e filas são livres entre threads.
unsafe impl Send for State {}

static STATE: Mutex<State> = Mutex::new(State {
    choice: None,
    gpu: None,
    own: false,
    ready: None,
    outside: None,
    failed: None,
    not_driver: None,
});
/// Alguém chama [`begin`]: é ali que o quadro começa, também para quem vem de fora.
static GAME_BEGINS: AtomicBool = AtomicBool::new(false);
static FRAME: AtomicU64 = AtomicU64::new(0);
static WAITS: AtomicU64 = AtomicU64::new(0);
static WAITED_US: AtomicU64 = AtomicU64::new(0);

fn state() -> MutexGuard<'static, State> {
    STATE.lock().unwrap_or_else(PoisonError::into_inner)
}

impl Ready {
    fn applied(&self) -> MutexGuard<'_, (Option<Mode>, Option<Instant>)> {
        self.applied.lock().unwrap_or_else(PoisonError::into_inner)
    }

    fn open(gpu: &Gpu, allow_driver: bool) -> (Result<Self, String>, Option<String>) {
        let driver = if allow_driver {
            (gpu.device().map_err(|e| e.to_string())).and_then(Driver::new)
        } else {
            Err("não pedido".into())
        };
        let (kind, why) = match driver {
            Ok(d) => (Ok(Kind::Driver(d)), None),
            Err(e) => (Own::new(gpu).map(Kind::Own), Some(e)),
        };
        let ready = kind.map(|kind| Self {
            kind,
            applied: Mutex::default(),
            tried: AtomicU32::new(0),
        });
        (ready, why)
    }

    /// `false` = o driver aceitou o pedido e não o cumpre.
    fn begin(&self, mode: Mode) -> bool {
        match &self.kind {
            Kind::Own(own) => own.begin(mode != Mode::Off),
            Kind::Driver(driver) => {
                let now = Instant::now();
                let mut applied = self.applied();
                let quiet = applied.1.replace(now).is_none_or(|t| now - t > AGAIN);
                if (quiet || applied.0 != Some(mode)) && driver.set(mode, false).is_ok() {
                    applied.0 = Some(mode);
                }
                drop(applied);
                let _ = driver.sleep();
                return mode == Mode::Off || self.keeps_word(|| driver.is_on().unwrap_or(true));
            }
        }
        true
    }

    /// Pergunta uma vez só, depois de [`ENOUGH`] quadros: logo no começo ele ainda pode estar ligando.
    fn keeps_word(&self, is_on: impl FnOnce() -> bool) -> bool {
        if self.tried.load(Relaxed) >= ENOUGH {
            return true;
        }
        self.tried.fetch_add(1, Relaxed) + 1 < ENOUGH || is_on()
    }

    /// Deixa o driver desligado, como num jogo sem Reflex. A espera própria volta a contar do zero.
    fn leave(&self) {
        match &self.kind {
            Kind::Own(own) => own.leave(),
            Kind::Driver(driver) => {
                if self.applied().0.take().is_some() {
                    let _ = driver.set(Mode::Off, false);
                }
            }
        }
    }
}

/// O modo do nosso. `None` = não toca em mais nada: vale o do jogo, se ele tiver.
pub fn choose(choice: Option<(Mode, Place)>) {
    let mut s = state();
    s.choice = choice;
    if choice.is_none()
        && let Some(ready) = &s.ready
    {
        ready.leave();
    }
}

/// Troca a nossa pela de fora, com qualquer escolha, ou volta à escolha (`None`).
pub fn outside(theirs: Option<Arc<dyn Outside>>) {
    let mut s = state();
    if theirs.is_some()
        && let Some(ready) = &s.ready
    {
        ready.leave();
    }
    s.outside = theirs;
}

/// A de fora, se o quadro começa em `place`.
fn theirs(place: Option<Place>) -> Option<Arc<dyn Outside>> {
    let s = state();
    let usual = if GAME_BEGINS.load(Relaxed) {
        Place::Game
    } else {
        Place::AfterPresent
    };
    let at = s.choice.map_or(usual, |(_, at)| at);
    s.outside.clone().filter(|_| place.is_none_or(|p| p == at))
}

/// Por onde o jogo desenha. Repetir não faz mal; `None` solta o device.
pub fn gpu(gpu: Option<Gpu>) {
    let mut s = state();
    if s.gpu != gpu {
        // O driver guarda o modo enquanto o device viver.
        if let Some(ready) = s.ready.take() {
            ready.leave();
        }
        (s.failed, s.not_driver) = (None, None);
        s.gpu = gpu;
    }
}

/// A espera própria no lugar da do driver. Ele conta tudo o que o processo põe na placa, em qualquer fila: com outro trabalho
/// além do jogo, segura demais, e ela fica parada. A nossa só olha os quadros do jogo.
pub fn prefer_own(yes: bool) {
    let mut s = state();
    if s.own != yes {
        s.own = yes;
        if let Some(ready) = s.ready.take() {
            ready.leave();
        }
        (s.failed, s.not_driver) = (None, None);
    }
}

fn current(place: Option<Place>) -> Option<(Arc<Ready>, Mode)> {
    let mut s = state();
    let (mode, at) = s.choice?;
    if s.outside.is_some() {
        return None;
    }
    if place.is_some_and(|p| p != at) || s.failed.is_some() {
        return None;
    }
    if s.ready.is_none() {
        let (ready, why) = Ready::open(s.gpu.as_ref()?, !s.own);
        s.not_driver = why;
        match ready {
            Ok(r) => s.ready = Some(Arc::new(r)),
            Err(e) => s.failed = Some(e),
        }
    }
    Some((s.ready.clone()?, mode))
}

/// Troca o driver que não cumpre pela espera própria.
fn use_own_instead(refused: &Arc<Ready>) {
    let mut s = state();
    if !s.ready.as_ref().is_some_and(|r| Arc::ptr_eq(r, refused)) {
        return;
    }
    refused.leave();
    let Some(gpu) = &s.gpu else { return };
    let (ready, _) = Ready::open(gpu, false);
    s.not_driver = Some("ele aceita o pedido e continua desligado".into());
    match ready {
        Ok(r) => s.ready = Some(Arc::new(r)),
        Err(e) => (s.ready, s.failed) = (None, Some(e)),
    }
}

fn start(place: Place) -> u64 {
    let frame = FRAME.fetch_add(1, AcqRel) + 1;
    if let Some(theirs) = theirs(Some(place)) {
        theirs.begin();
        return frame;
    }
    // Fora da trava: a espera é longa, e o `Present` anda em outra thread.
    if let Some((ready, mode)) = current(Some(place)) {
        let from = Instant::now();
        if !ready.begin(mode) {
            use_own_instead(&ready);
        }
        WAITED_US.fetch_add(from.elapsed().as_micros() as u64, Relaxed);
        WAITS.fetch_add(1, Relaxed);
    }
    frame
}

/// Uma vez por quadro, na thread do jogo, antes de ele ler os comandos. Devolve o número do quadro, para [`mark`].
pub fn begin() -> u64 {
    GAME_BEGINS.store(true, Relaxed);
    start(Place::Game)
}

/// Um ponto do quadro, para os relatórios de latência. Só para jogos que não marcam os deles.
pub fn mark(frame: u64, marker: Marker) {
    if let Some((ready, _)) = current(None)
        && let Kind::Driver(driver) = &ready.kind
    {
        let _ = driver.mark(frame, marker);
    }
}

/// Antes de cada `Present` do jogo, na thread dele.
pub fn before_present() {
    if let Some(theirs) = theirs(None) {
        return theirs.before_present();
    }
    if let Some((ready, _)) = current(None)
        && let Kind::Own(own) = &ready.kind
    {
        own.before_present();
    }
}

/// Depois de cada `Present` do jogo, na thread dele.
pub fn after_present() {
    let chosen = state()
        .choice
        .is_some_and(|(_, p)| p == Place::AfterPresent);
    if chosen || theirs(Some(Place::AfterPresent)).is_some() {
        start(Place::AfterPresent);
    }
}

/// Dos últimos quadros marcados. `None` = sem o driver, ou ainda sem quadros.
pub fn times() -> Option<Times> {
    match &current(None)?.0.kind {
        Kind::Driver(driver) => driver.times().ok()?,
        Kind::Own(_) => None,
    }
}

/// O que vale, e a espera média desde a última pergunta.
pub fn summary() -> String {
    let (n, us) = (WAITS.swap(0, Relaxed), WAITED_US.swap(0, Relaxed));
    let s = state();
    if s.outside.is_some() {
        return "baixa latência: a de quem gera os quadros".into();
    }
    let Some((mode, _)) = s.choice else {
        return "baixa latência do mod: fora de uso".into();
    };
    let kind = match (&s.ready, &s.failed) {
        (_, Some(e)) => format!("não dá: {e}"),
        (None, _) => "ainda sem quadros".into(),
        (Some(r), _) => match &r.kind {
            Kind::Driver(d) => match d.is_on() {
                Ok(true) => "do driver, ligado".into(),
                Ok(false) => "do driver, desligado".into(),
                Err(e) => format!("do driver: {e}"),
            },
            Kind::Own(_) => format!(
                "espera própria ({})",
                s.not_driver.as_deref().unwrap_or("?")
            ),
        },
    };
    format!(
        "baixa latência do mod: {mode:?}, {kind}; {n} esperas de {:.2} ms em média",
        us as f64 / 1e3 / n.max(1) as f64
    )
}

#[cfg(test)]
mod tests {
    use windows::Win32::Foundation::HMODULE;
    use windows::Win32::Graphics::Direct3D::D3D_DRIVER_TYPE_WARP;
    use windows::Win32::Graphics::Direct3D11::*;

    use super::*;

    /// A placa simulada pelo Windows: não é da NVIDIA.
    fn simulated() -> Gpu {
        let mut device = None;
        // SAFETY: saída viva durante a chamada.
        unsafe {
            D3D11CreateDevice(
                None,
                D3D_DRIVER_TYPE_WARP,
                HMODULE::default(),
                D3D11_CREATE_DEVICE_FLAG(0),
                None,
                D3D11_SDK_VERSION,
                Some(&mut device),
                None,
                None,
            )
        }
        .unwrap();
        Gpu::D3d11(device.unwrap())
    }

    /// O estado é do processo: um teste por vez.
    static ONE: Mutex<()> = Mutex::new(());

    #[derive(Default)]
    struct Counts([AtomicU32; 2]);

    impl Outside for Counts {
        fn begin(&self) {
            self.0[0].fetch_add(1, Relaxed);
        }

        fn before_present(&self) {
            self.0[1].fetch_add(1, Relaxed);
        }
    }

    #[test]
    fn the_one_from_outside_is_the_only_one_while_it_is_there() {
        let _one = ONE.lock().unwrap_or_else(PoisonError::into_inner);
        choose(Some((Mode::On, Place::AfterPresent)));
        gpu(Some(simulated()));
        assert!(current(None).is_some());
        let theirs = Arc::new(Counts::default());
        outside(Some(theirs.clone()));
        assert!(current(None).is_none());
        before_present();
        after_present();
        // Não é aqui que este jogo começa o quadro.
        begin();
        assert_eq!(theirs.0.each_ref().map(|n| n.load(Relaxed)), [1, 1]);
        outside(None);
        assert!(current(None).is_some());
        // Sem escolha nenhuma da pessoa, ela vale do mesmo jeito.
        choose(None);
        outside(Some(theirs.clone()));
        begin();
        assert_eq!(theirs.0[0].load(Relaxed), 2);
        outside(None);
        gpu(None);
    }

    #[test]
    fn the_driver_is_asked_once_after_enough_frames() {
        let ready = Ready::open(&simulated(), false).0.unwrap();
        for _ in 1..ENOUGH {
            assert!(ready.keeps_word(|| panic!("cedo demais")));
        }
        assert!(!ready.keeps_word(|| false));
        assert!(ready.keeps_word(|| panic!("já perguntou")));
    }

    #[test]
    fn a_driver_that_does_not_keep_its_word_gives_place_to_our_wait() {
        let _one = ONE.lock().unwrap_or_else(PoisonError::into_inner);
        choose(Some((Mode::On, Place::Game)));
        gpu(Some(simulated()));
        let (first, _) = current(None).unwrap();
        use_own_instead(&first);
        let (second, _) = current(None).unwrap();
        assert!(!Arc::ptr_eq(&first, &second));
        assert!(matches!(second.kind, Kind::Own(_)));
        assert!(state().not_driver.is_some());
        // Um aviso atrasado, do que já saiu, não troca de novo.
        use_own_instead(&first);
        assert!(Arc::ptr_eq(&second, &current(None).unwrap().0));
        choose(None);
        gpu(None);
    }
}
