//! Quadros gerados com o jogo no monitor, sem headset.
//!
//! ```text
//!  NVIDIA:      chega a N ─► mostra o instante entre N-1 e N ─► meio intervalo ─► mostra a N
//!  Reprojeção:  chega a N ─► mostra a N ─► meio intervalo ─► mostra a N meio intervalo adiante
//! ```
//!
//! A da NVIDIA não adivinha nada, e por isso segura a imagem nova por meio intervalo. A Reprojeção não segura nada, e o que ela
//! não tinha como ver (atrás do que se mexe) é preenchido.

use std::sync::Arc;
use std::sync::atomic::{AtomicBool, AtomicU8, AtomicU32, Ordering::*};
use std::time::{Duration, Instant};

use mb_menu::pace::Lack;
use mb_vr::View;
use mb_vr::math::Pose;
use windows::Win32::Graphics::Direct3D12::{ID3D12Device, ID3D12Resource};
use windows::Win32::Graphics::Dxgi::Common::DXGI_FORMAT;
use windows::core::Result;

use crate::Log;
use crate::ahead::Ahead;
use crate::capture::{Capture, Picture, Taken};
use crate::config::MonitorFrames;
use crate::halfway::{Halfway, toward};
use crate::over::Over;
use crate::stereo::Shot;
use crate::window::Window;

/// De quanto em quanto tempo ver se o jogo entregou uma imagem.
const TICK: Duration = Duration::from_micros(500);
/// Uma falha dos quadros gerados não pode virar uma por quadro.
const CALM_DOWN: Duration = Duration::from_secs(3);
const MAX_FAILURES: u32 = 3;
/// De quanto em quanto tempo ver se a sobreposição da Steam abriu.
const STORE: Duration = Duration::from_millis(50);
/// Imagens mais espaçadas que isto são uma tela carregando ou um engasgo: não há movimento a seguir. Um jogo a 30 por segundo passa de
/// 45 ms a toda hora, e com esse limite ficava sem metade dos quadros gerados.
const SLOWEST: Duration = Duration::from_millis(100);
/// Quanto o último intervalo pesa na média: um engasgo não muda o ritmo.
const WEIGHT: f32 = 0.15;

/// A geração da NVIDIA já falhou neste computador: vale a Reprojeção até o jogo fechar.
static NO_NVIDIA: AtomicBool = AtomicBool::new(false);
/// E a da Intel também.
static NO_INTEL: AtomicBool = AtomicBool::new(false);

/// Quem faz os quadros de verdade, para o que a pessoa pediu.
fn maker_for(asked: MonitorFrames, no_nvidia: bool, no_intel: bool) -> MonitorFrames {
    match asked {
        MonitorFrames::Nvidia if no_nvidia => MonitorFrames::Reprojection,
        MonitorFrames::Intel if no_intel => MonitorFrames::Reprojection,
        other => other,
    }
}

/// Só para testes: por que uma imagem do jogo ficou sem a gerada dela: sem a anterior, espaçadas demais, sem o que a geração precisa, e a
/// próxima do jogo chegou antes da hora dela.
#[cfg(debug_assertions)]
pub static WITHOUT: [AtomicU32; 4] = [const { AtomicU32::new(0) }; 4];

fn went_without(_why: usize) {
    #[cfg(debug_assertions)]
    WITHOUT[_why].fetch_add(1, Relaxed);
}

/// O que aconteceu com a última imagem: nada novo, saiu a gerada, ou o número de um [`Lack`] mais [`MADE`].
static LAST: AtomicU8 = AtomicU8::new(0);
const MADE: u8 = 1;

fn lacks(what: Lack) {
    LAST.store(what as u8 + MADE, Relaxed);
}

/// Geradas que não chegaram à tela: a próxima do jogo veio antes da hora delas.
static LATE: AtomicU32 = AtomicU32::new(0);

/// Quantas imagens ficaram sem a gerada, por motivo, para o registro.
#[derive(Default)]
struct Without([u32; Lack::ALL.len()]);

impl Without {
    /// `last`: ver [`LAST`].
    fn add(&mut self, last: u8) {
        if let Some(i) = Lack::ALL.iter().position(|l| *l as u8 + MADE == last) {
            self.0[i] += 1;
        }
    }

    fn words(&self, late: u32) -> String {
        let all = Lack::ALL.iter().zip(self.0).map(|(l, n)| (l.words(), n));
        all.chain([("A próxima imagem do jogo chegou antes", late)])
            .filter(|(_, n)| *n > 0)
            .map(|(why, n)| format!("; {n} sem: {why}"))
            .collect()
    }
}

/// O que falta em `taken` para gerar. `motion`: a geração escolhida precisa do movimento.
fn lack_of(taken: &Taken, motion: bool) -> Lack {
    match (&taken.shot, &taken.depth, &taken.before) {
        (None, ..) => Lack::Camera,
        (_, None, _) => Lack::Depth,
        (_, Some(d), _) if motion && d.motion.is_none() => Lack::Motion,
        (.., None) => Lack::Before,
        _ => Lack::Maker,
    }
}

/// Há quanto tempo não sai nenhum quadro gerado, e por quê.
#[derive(Default)]
struct Quiet {
    since: Option<Instant>,
    told: Vec<u8>,
}

/// Menos que isto é uma troca de cena, ou a geração se preparando.
const QUIET: Duration = Duration::from_secs(3);

impl Quiet {
    /// `last`: ver [`LAST`]. Devolve o que dizer agora: no menu, e se é a primeira vez no log.
    fn step(&mut self, last: u8, now: Instant) -> Option<(Option<Lack>, bool)> {
        match last {
            0 => None,
            MADE => {
                self.since = None;
                Some((None, false))
            }
            _ => {
                let since = *self.since.get_or_insert(now);
                let lack = Lack::ALL.into_iter().find(|l| *l as u8 + MADE == last)?;
                if now.saturating_duration_since(since) < QUIET {
                    return None;
                }
                let first = !self.told.contains(&last);
                if first {
                    self.told.push(last);
                }
                Some((Some(lack), first))
            }
        }
    }
}

/// Mostrados desde o começo: os do jogo e os gerados.
pub static SHOWN: [AtomicU32; 2] = [const { AtomicU32::new(0) }; 2];

/// De onde vêm as imagens do jogo, em qualquer versão do DirectX. Chamado só na thread do monitor.
pub trait Feed: Send + Sync {
    /// O device em que as imagens estão. `None` = ainda não se sabe.
    fn device(&self) -> Option<ID3D12Device>;
    fn window(&self) -> Option<Window>;
    /// Alguém usa as imagens?
    fn set_want(&self, want: bool);
    /// O que falta fazer fora da thread do jogo.
    fn prepare(&self) -> Result<()>;
    /// A imagem pronta mais nova.
    fn take(&self) -> Option<Picture>;
    /// `used`: a leitura dela foi mandada à placa.
    fn give_back(&self, picture: Picture, used: bool);
}

impl Feed for Arc<Capture> {
    fn device(&self) -> Option<ID3D12Device> {
        self.source().map(|(d, _)| d)
    }

    fn window(&self) -> Option<Window> {
        Capture::window(self)
    }

    fn set_want(&self, want: bool) {
        Capture::set_want(self, want);
    }

    fn prepare(&self) -> Result<()> {
        Capture::prepare(self)
    }

    fn take(&self) -> Option<Picture> {
        Capture::take(self)
    }

    fn give_back(&self, picture: Picture, used: bool) {
        Capture::give_back(self, picture, used);
    }
}

/// Só para testes: quando o jogo entregou a imagem, se é a própria ou uma gerada com ela, e quando foi para a tela.
#[cfg(debug_assertions)]
pub static SHOWN_AT: std::sync::Mutex<Vec<(Instant, bool, Instant)>> =
    std::sync::Mutex::new(Vec::new());

#[cfg(debug_assertions)]
fn note(at: Instant, real: bool) {
    let mut all = SHOWN_AT.lock().unwrap_or_else(|e| e.into_inner());
    if all.len() > 300 {
        all.remove(0);
    }
    all.push((at, real, Instant::now()));
}

enum Maker {
    /// Só as do jogo, na nossa saída.
    Nobody,
    Nvidia(Box<Halfway>),
    Reprojection(Box<Ahead>),
    /// A saída dela gera e dá o ritmo. De quando é a última imagem entregue.
    Intel(Option<Instant>),
}

enum Next {
    /// A imagem do jogo que está em `held`.
    Real,
    Made(ID3D12Resource),
}

pub struct Flat {
    device: ID3D12Device,
    maker: Maker,
    held: Option<Picture>,
    next: Option<(Instant, Next)>,
    interval: Option<Duration>,
    /// Por último: as filas dos geradores esperam pela dela.
    over: Over,
}

/// O intervalo do jogo, sem os solavancos.
fn smooth(mean: Option<Duration>, now: Duration) -> Duration {
    mean.map_or(now, |m| m.mul_f32(1.0 - WEIGHT) + now.mul_f32(WEIGHT))
}

/// A imagem levou `gap` para vir, e as do jogo vêm a cada `interval`: daqui a quanto tempo mostrar a gerada, e quanto continuar o movimento,
/// que é o de `gap` inteiro.
fn between(gap: Duration, interval: Duration) -> (Duration, f32) {
    let wait = interval / 2;
    let ahead = wait.as_secs_f32() / gap.as_secs_f32().max(1e-4);
    (wait, ahead.min(1.0))
}

/// O HUD que o jogo entregou à parte. No monitor ele cobre a imagem inteira.
fn layer_of(taken: &Taken) -> Option<&ID3D12Resource> {
    taken.overlay.as_ref().map(|o| &o.texture)
}

/// A nossa saída está na tela e põe a camada por cima? Só então o jogo pode deixar de desenhá-la.
pub fn takes_layer() -> bool {
    crate::over::TAKES_LAYER.load(Acquire)
}

/// A nossa saída sabe pôr uma camada por cima de uma imagem deste formato?
pub fn paints(format: DXGI_FORMAT) -> bool {
    crate::over::paints(format)
}

#[cfg(debug_assertions)]
pub use crate::over::BORN;
pub use crate::over::{answer, covers};

/// De onde a câmera vai estar vendo daqui a `ahead` do intervalo entre as duas, se continuar como vinha.
pub(crate) fn later(old: Shot, new: Shot, ahead: f32) -> Option<Shot> {
    let ([a, _], [b, _]) = match (old, new) {
        (Shot::Same { views: a }, Shot::Same { views: b }) => (a, b),
        _ => return None,
    };
    let step = toward(Pose::IDENTITY, a.pose.inverse() * b.pose, ahead);
    let view = View {
        pose: b.pose * step,
        ..b
    };
    Some(Shot::Same { views: [view; 2] })
}

impl Flat {
    fn new(feed: &dyn Feed, taken: &Taken, frames: MonitorFrames) -> Result<Option<Self>> {
        let (Some(device), Some(window)) = (feed.device(), feed.window()) else {
            return Ok(None);
        };
        let intel = frames == MonitorFrames::Intel;
        if intel && taken.depth.as_ref().is_none_or(|d| d.motion.is_none()) {
            // Ainda não se sabe como é a profundidade do jogo: por enquanto aparece a imagem dele.
            lacks(lack_of(taken, true));
            return Ok(None);
        }
        let first = intel.then_some(taken);
        let over = Over::new(&device, window.handle(), taken.image, taken.color, first)?;
        let maker = match frames {
            MonitorFrames::Game => Maker::Nobody,
            MonitorFrames::Intel => Maker::Intel(None),
            MonitorFrames::Nvidia => Maker::Nvidia(Box::new(Halfway::new(&device, over.queue())?)),
            MonitorFrames::Reprojection => {
                Maker::Reprojection(Box::new(Ahead::new(&device, over.queue())?))
            }
        };
        Ok(Some(Self {
            device,
            maker,
            held: None,
            next: None,
            interval: None,
            over,
        }))
    }

    fn serves(&self, feed: &dyn Feed, taken: &Taken) -> bool {
        // Sem resposta, o jogo está no meio de um `Present`, e não noutra placa.
        let device = feed.device().is_none_or(|d| d == self.device);
        let window = feed.window().map(|w| w.handle());
        device && window.is_some_and(|w| self.over.fits(w, taken.image)) && self.over.suits(taken)
    }

    fn real(&mut self) -> Result<()> {
        if let Some(p) = &self.held {
            self.over.show(&p.left.texture, layer_of(&p.left))?;
            SHOWN[0].fetch_add(1, Relaxed);
            mb_menu::pace::shown(false);
            mb_menu::pace::answered(p.left.at, p.left.before.map(|b| b.1), Instant::now());
            #[cfg(debug_assertions)]
            note(p.left.at, true);
        }
        Ok(())
    }

    fn made(&mut self, texture: &ID3D12Resource) -> Result<()> {
        SHOWN[1].fetch_add(1, Relaxed);
        let layer = self.held.as_ref().and_then(|p| layer_of(&p.left));
        #[cfg(debug_assertions)]
        crate::tape::MADE.store(true, Relaxed);
        let shown = self.over.show(texture, layer);
        #[cfg(debug_assertions)]
        crate::tape::MADE.store(false, Relaxed);
        shown?;
        mb_menu::pace::shown(true);
        LAST.store(MADE, Relaxed);
        #[cfg(debug_assertions)]
        if let Some(p) = &self.held {
            note(p.left.at, false);
        }
        Ok(())
    }

    /// Entrega à Intel a imagem que está em `held`.
    fn hand_over(&mut self) -> Result<()> {
        let (Maker::Intel(last), Some(p)) = (&mut self.maker, &self.held) else {
            return Ok(());
        };
        let taken = &p.left;
        let before = taken.before.map(|(_, at)| at);
        let gap = before.map(|at| taken.at.saturating_duration_since(at));
        let near = gap.is_some_and(|g| g < SLOWEST);
        let follows = near && before == *last;
        let shown = (self.over).show_with_made(taken, layer_of(taken), follows)?;
        if shown > 1 {
            LAST.store(MADE, Relaxed);
        } else {
            lacks(match lack_of(taken, true) {
                Lack::Maker if !near => Lack::Slow,
                other => other,
            });
        }
        if shown == 0 {
            went_without(2);
            return Ok(());
        }
        *last = Some(taken.at);
        let now = Instant::now();
        // A gerada vai primeiro, e a do jogo espera meio intervalo.
        let wait = gap.filter(|_| shown > 1).unwrap_or_default() / 2;
        SHOWN[0].fetch_add(1, Relaxed);
        SHOWN[1].fetch_add(shown - 1, Relaxed);
        (1..shown).for_each(|_| mb_menu::pace::shown(true));
        mb_menu::pace::shown(false);
        mb_menu::pace::answered(taken.at, before, now + wait);
        #[cfg(debug_assertions)]
        note(taken.at, true);
        Ok(())
    }

    /// Uma imagem nova do jogo.
    fn arrive(&mut self, feed: &dyn Feed, picture: Picture) -> Result<()> {
        // Atrasada: a nova vale mais.
        if matches!(self.next.take(), Some((_, Next::Made(_)))) {
            went_without(3);
            LATE.fetch_add(1, Relaxed);
        }
        self.give_back(feed)?;
        if matches!(self.maker, Maker::Intel(_)) {
            self.held = Some(picture);
            return self.hand_over();
        }
        let taken = &self.held.insert(picture).left;
        let now = Instant::now();
        let gap = (taken.before).map(|(_, at)| taken.at.saturating_duration_since(at));
        let Some(gap) = gap.filter(|gap| *gap < SLOWEST) else {
            went_without(usize::from(gap.is_some()));
            self.interval = None;
            if !matches!(self.maker, Maker::Nobody) {
                lacks(match lack_of(taken, false) {
                    Lack::Maker => Lack::Slow,
                    other => other,
                });
            }
            return self.real();
        };
        let interval = smooth(self.interval, gap);
        self.interval = Some(interval);
        let (wait, ahead) = between(gap, interval);
        let at = now + wait;
        let made = match &mut self.maker {
            Maker::Nobody | Maker::Intel(_) => None,
            Maker::Nvidia(m) => m.between(taken)?,
            Maker::Reprojection(m) => {
                let to = (taken.before).and_then(|(old, _)| later(old, taken.shot?, ahead));
                match to {
                    Some(to) => m.seen_from(taken, to, ahead)?.map(|t| t.texture),
                    None => None,
                }
            }
        };
        if made.is_none() {
            went_without(2);
            if !matches!(self.maker, Maker::Nobody) {
                lacks(lack_of(taken, matches!(self.maker, Maker::Nvidia(_))));
            }
        }
        match (made, &self.maker) {
            (None, _) | (_, Maker::Nobody | Maker::Intel(_)) => self.real(),
            (Some(texture), Maker::Nvidia(_)) => {
                self.next = Some((at, Next::Real));
                self.made(&texture)
            }
            (Some(texture), Maker::Reprojection(_)) => {
                self.next = Some((at, Next::Made(texture)));
                self.real()
            }
        }
    }

    /// Só a imagem do jogo aparece, até chegar outra.
    fn step_aside(&mut self, feed: &dyn Feed) -> Result<()> {
        (self.next, self.interval) = (None, None);
        if let Maker::Intel(last) = &mut self.maker {
            *last = None;
        }
        self.over.step_aside();
        self.give_back(feed)
    }

    fn give_back(&mut self, feed: &dyn Feed) -> Result<()> {
        let Some(old) = self.held.take() else {
            return Ok(());
        };
        let done = old.images().try_for_each(|t| {
            // SAFETY: fila e fence vivas; tudo o que lê a imagem já foi mandado.
            unsafe { self.over.queue().Signal(&t.read, t.value) }
        });
        feed.give_back(old, done.is_ok());
        done
    }

    /// Mostra o que já está na hora, e diz quando é a próxima.
    fn due(&mut self) -> Result<Option<Instant>> {
        let Some((at, _)) = &self.next else {
            return Ok(None);
        };
        if *at > Instant::now() {
            return Ok(Some(*at));
        }
        match self.next.take() {
            Some((_, Next::Made(texture))) => self.made(&texture)?,
            Some((_, Next::Real)) => self.real()?,
            None => {}
        }
        Ok(None)
    }
}

/// Um passo da thread do monitor. Devolve quando há o que mostrar.
fn step(
    flat: &mut Option<Flat>,
    feed: &dyn Feed,
    frames: MonitorFrames,
) -> Result<Option<Instant>> {
    feed.set_want(true);
    feed.prepare()?;
    if let Some(picture) = feed.take() {
        if !(flat.as_ref()).is_some_and(|f| f.serves(feed, &picture.left)) {
            stop(flat, feed);
            match Flat::new(feed, &picture.left, frames) {
                Ok(new) => *flat = new,
                Err(e) => {
                    feed.give_back(picture, false);
                    return Err(e);
                }
            }
        }
        match flat {
            Some(f) => f.arrive(feed, picture)?,
            None => feed.give_back(picture, false),
        }
    }
    flat.as_mut().map_or(Ok(None), Flat::due)
}

fn stop(flat: &mut Option<Flat>, feed: &dyn Feed) {
    if let Some(mut f) = flat.take() {
        // Falhou ao avisar a placa: soltar a saída espera por ela.
        let _ = f.give_back(feed);
    }
}

/// Os quadros gerados na thread do monitor, com as falhas contadas.
#[derive(Default)]
pub struct Show {
    flat: Option<Flat>,
    failures: u32,
    /// Quando a sobreposição da Steam foi vista pela última vez, e se estava aberta.
    store: Option<(Instant, bool)>,
    quiet: Quiet,
    without: Without,
    /// Só para o registro detalhado: desde quando, e quantos já tinham sido mostrados.
    counted: Option<(Instant, [u32; 2])>,
}

/// De quanto em quanto tempo o registro detalhado conta os quadros.
const COUNT: Duration = Duration::from_secs(20);

impl Show {
    /// No registro detalhado, quantos quadros foram para a tela.
    fn count(&mut self, frames: MonitorFrames, log: &Log) {
        if !mb_detail::on() {
            self.counted = None;
            self.without = Without::default();
            LATE.store(0, Relaxed);
            return;
        }
        let now = SHOWN.each_ref().map(|n| n.load(Relaxed));
        let (since, before) = *self.counted.get_or_insert((Instant::now(), now));
        if since.elapsed() < COUNT {
            return;
        }
        let [game, made] = [0, 1].map(|i| now[i].wrapping_sub(before[i]));
        let seconds = since.elapsed().as_secs();
        let why = std::mem::take(&mut self.without).words(LATE.swap(0, Relaxed));
        log.line(format!(
            "quadros gerados ({frames:?}): em {seconds} s, {game} do jogo e {made} gerados{why}"
        ));
        self.counted = Some((Instant::now(), now));
    }

    /// Um passo, e a espera até o próximo. `false` = só aparece a imagem do jogo: falhou demais, ou a sobreposição da Steam, que
    /// desenha nela, está aberta.
    pub fn turn(&mut self, feed: &dyn Feed, frames: MonitorFrames, log: &Log) -> bool {
        if self.failures >= MAX_FAILURES {
            std::thread::park_timeout(CALM_DOWN);
            return false;
        }
        if self.gives_way() {
            self.step_aside(feed);
            std::thread::sleep(STORE);
            return false;
        }
        let frames = maker_for(frames, NO_NVIDIA.load(Relaxed), NO_INTEL.load(Relaxed));
        self.count(frames, log);
        match step(&mut self.flat, feed, frames) {
            Ok(next) => {
                let last = LAST.swap(0, Relaxed);
                self.without.add(last);
                if let Some((lack, first)) = self.quiet.step(last, Instant::now()) {
                    mb_menu::pace::lacks(lack);
                    if let Some(lack) = lack.filter(|_| first) {
                        let why = lack.words();
                        log.line(format!("nenhum quadro gerado ({frames:?}): {why}"));
                    }
                }
                let rest = next.map_or(TICK, |at| at.saturating_duration_since(Instant::now()));
                std::thread::sleep(rest.min(TICK));
            }
            // Se o problema for outro, a Reprojeção falha também, e as falhas dela são contadas.
            Err(e) if frames == MonitorFrames::Nvidia => {
                NO_NVIDIA.store(true, Relaxed);
                mb_menu::pace::instead();
                log.line(format!(
                    "sem a geração da NVIDIA ({}): a Reprojeção faz os quadros",
                    e.message()
                ));
                stop(&mut self.flat, feed);
            }
            Err(e) if frames == MonitorFrames::Intel => {
                NO_INTEL.store(true, Relaxed);
                mb_menu::pace::instead();
                log.line(format!(
                    "sem a geração da Intel ({}): a Reprojeção faz os quadros",
                    e.message()
                ));
                for said in mb_xess::said() {
                    log.line(format!("a Intel avisou: {said}"));
                }
                stop(&mut self.flat, feed);
            }
            Err(e) => {
                self.failures += 1;
                log.line(format!("sem VR: os quadros gerados pararam: {e}"));
                // SAFETY: device vivo.
                let lost = feed.device().map(|d| unsafe { d.GetDeviceRemovedReason() });
                if let Some(Err(e)) = lost {
                    log.line(format!("a placa soltou o jogo: {e}"));
                }
                stop(&mut self.flat, feed);
                feed.set_want(false);
                std::thread::park_timeout(CALM_DOWN);
            }
        }
        true
    }

    /// Aparece só a imagem do jogo por enquanto, sem desmontar a saída.
    pub fn step_aside(&mut self, feed: &dyn Feed) {
        let aside = self.flat.as_mut().map_or(Ok(()), |f| f.step_aside(feed));
        if aside.is_err() {
            stop(&mut self.flat, feed);
        }
        feed.set_want(false);
    }

    /// A nossa saída cobre a imagem do jogo, e com ela a sobreposição.
    fn gives_way(&mut self) -> bool {
        match self.store {
            Some((at, open)) if at.elapsed() < STORE => open,
            _ => {
                let open = mb_menu::store::open();
                self.store = Some((Instant::now(), open));
                open
            }
        }
    }

    /// Volta a aparecer só a imagem do jogo.
    pub fn stop(&mut self, feed: &dyn Feed) {
        stop(&mut self.flat, feed);
        feed.set_want(false);
        self.failures = 0;
    }
}

#[cfg(test)]
mod tests {
    use mb_vr::math::{Fov, Quat, Vec3};

    use super::*;

    fn shot(x: f32, yaw: f32) -> Shot {
        let fov = Fov {
            left: -0.8,
            right: 0.8,
            up: 0.5,
            down: -0.5,
        };
        let pose = Pose::new(Vec3::new(x, 0.0, 0.0), Quat::from_yaw(yaw));
        Shot::Same {
            views: [View { pose, fov }; 2],
        }
    }

    #[test]
    fn the_camera_goes_on_as_it_was_going() {
        let Some(Shot::Same { views }) = later(shot(1.0, 0.0), shot(1.2, 0.0), 0.5) else {
            panic!()
        };
        assert!((views[0].pose.position.x - 1.3).abs() < 1e-5);
        let Some(Shot::Same { views }) = later(shot(0.0, 0.1), shot(0.0, 0.2), 0.5) else {
            panic!()
        };
        let turn = views[0].pose.rotation.heading() - Quat::from_yaw(0.25).heading();
        assert!(turn.abs() < 1e-4, "{turn}");
    }

    #[test]
    fn the_reason_is_told_once_and_forgotten_when_frames_come() {
        let (mut q, zero) = (Quiet::default(), Instant::now());
        let at = |ms| zero + Duration::from_millis(ms);
        let camera = Lack::Camera as u8 + MADE;
        assert_eq!(q.step(camera, at(0)), None);
        assert_eq!(q.step(0, at(2000)), None);
        assert_eq!(q.step(camera, at(3000)), Some((Some(Lack::Camera), true)));
        assert_eq!(q.step(camera, at(3010)), Some((Some(Lack::Camera), false)));
        assert_eq!(q.step(MADE, at(3020)), Some((None, false)));
        assert_eq!(q.step(camera, at(3030)), None, "recomeça a contar");
        assert_eq!(q.step(camera, at(7000)), Some((Some(Lack::Camera), false)));
    }

    #[test]
    fn the_record_says_how_many_went_without_and_why() {
        let mut w = Without::default();
        for last in [0, MADE, Lack::Maker as u8 + MADE, Lack::Maker as u8 + MADE] {
            w.add(last);
        }
        assert_eq!(w.words(0), format!("; 2 sem: {}", Lack::Maker.words()));
        assert_eq!(Without::default().words(0), "");
        assert!(Without::default().words(3).starts_with("; 3 sem: "));
    }

    #[test]
    fn without_nvidia_the_reprojection_takes_over() {
        use MonitorFrames::*;
        assert_eq!(maker_for(Nvidia, false, true), Nvidia);
        assert_eq!(maker_for(Nvidia, true, false), Reprojection);
        assert_eq!(maker_for(Intel, true, false), Intel);
        assert_eq!(maker_for(Intel, false, true), Reprojection);
        assert_eq!(maker_for(Game, true, true), Game);
    }

    #[test]
    fn at_thirty_frames_almost_every_image_gets_its_made_one() {
        let ms = Duration::from_millis;
        // Uns 27 por segundo, com os solavancos de um jogo de verdade.
        let gaps = [33, 50, 28, 47, 34, 52, 30, 46, 36, 49, 31, 33].map(ms);
        let mut mean = None;
        for gap in gaps {
            assert!(gap < SLOWEST);
            let interval = smooth(mean, gap);
            mean = Some(interval);
            let (wait, ahead) = between(gap, interval);
            // O movimento continua só pelo tempo que falta, e não por meia imagem de um engasgo.
            assert!((ahead * gap.as_secs_f32() - wait.as_secs_f32()).abs() < 1e-4);
            assert!(wait > ms(12) && wait < ms(26));
        }
    }

    #[test]
    fn a_hiccup_does_not_change_the_rhythm() {
        let ms = Duration::from_millis;
        assert_eq!(smooth(None, ms(16)), ms(16));
        let after = smooth(Some(ms(16)), ms(40));
        assert!(after > ms(16) && after < ms(20), "{after:?}");
    }
}
