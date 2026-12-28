//! Da abertura do jogo até o mundo, sem teclado: com o headset mostrando o menu, o último save abre sozinho depois de uns
//! segundos (A entra na hora, B fica no menu), e a vista centraliza quando o mundo aparece. Os vídeos de abertura e o "aperte para
//! continuar" do carregamento passam sozinhos: o jogo pede uma tecla, e o teclado está longe.
//!
//! Só na primeira entrada desta abertura do jogo. Voltar ao menu depois é escolha da pessoa. O jogo entra por [`Game`].

use std::sync::Arc;
use std::sync::atomic::{AtomicBool, AtomicU8, Ordering::*};
use std::time::{Duration, Instant};

use crate::config::VrConfig;
use crate::{Command, Log, Offer, Status, Vr};

/// Tempo para escolher outro save.
const WAIT: Duration = Duration::from_secs(5);
/// De quanto em quanto tempo perguntar ao jogo.
const EVERY: Duration = Duration::from_millis(250);
/// Entre um toque e outro nas telas que esperam um botão.
const PASS: Duration = Duration::from_secs(1);
/// O mundo precisa ficar este tempo sem a tela de carregamento.
const SURE: Duration = Duration::from_millis(500);
/// O menu precisa ficar este tempo na tela antes de o VR abrir.
const SETTLED: Duration = Duration::from_secs(2);

/// O jogo terminou de abrir: chegou ao menu, ou a uma partida.
static READY: AtomicBool = AtomicBool::new(false);
/// A pessoa já esteve dentro da partida nesta abertura do jogo.
static IN_WORLD: AtomicBool = AtomicBool::new(false);
/// A resposta à pergunta: 0 = nenhuma, 1 = entrar, 2 = ficar no menu.
static ANSWER: AtomicU8 = AtomicU8::new(0);
/// Abrir o último save sozinho.
static CONTINUE: AtomicBool = AtomicBool::new(false);

pub fn in_world() -> bool {
    IN_WORLD.load(Acquire)
}

/// Já dá para abrir o VR? Com o headset conectado, abri-lo no primeiro instante do jogo o derrubava (Virtual Desktop).
pub fn ready() -> bool {
    READY.load(Acquire)
}

/// O `vr.toml` mudou.
pub fn configure(config: &VrConfig) {
    let on = config.enabled && config.start.continue_last && !config.start.only_world;
    CONTINUE.store(on, Release);
}

/// Por que o save ainda não abre.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum No {
    /// Perguntar de novo daqui a pouco.
    Yet(&'static str),
    /// Não adianta insistir.
    Never(String),
}

impl From<String> for No {
    fn from(e: String) -> Self {
        Self::Never(e)
    }
}

impl From<&str> for No {
    fn from(e: &str) -> Self {
        Self::Never(e.into())
    }
}

/// O que se pergunta ao jogo, algumas vezes por segundo.
pub trait Game {
    /// O menu principal está aberto, sem nenhuma partida por trás? `None` = o jogo não respondeu.
    fn at_main_menu(&mut self) -> Option<bool>;
    /// Há um jogador num mundo, sem tela de carregamento na frente?
    fn has_world(&mut self) -> bool;
    /// Um vídeo de abertura ou a tela de carregamento está na frente?
    fn loading(&mut self) -> bool;
    /// Aperta o botão que o jogo espera nessas telas.
    fn pass_screen(&mut self);
    /// O nome do save que o CONTINUAR abriria.
    fn last_save(&mut self) -> Result<String, No>;
    fn open_last(&mut self) -> Result<(), String>;
}

/// O que se pede ao headset.
pub trait Headset {
    fn showing(&self) -> bool;
    fn offer(&self, offer: Option<Offer>);
    fn settle(&self);
}

impl Headset for Vr {
    fn showing(&self) -> bool {
        self.status() == Status::Showing
    }
    fn offer(&self, offer: Option<Offer>) {
        Vr::offer(self, offer);
    }
    fn settle(&self) {
        self.command(Command::Settle);
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum At {
    /// Esperando o menu, o headset e os dados do save.
    Menu,
    /// A pergunta está no headset.
    Asked,
    /// O save foi pedido, ou a pessoa escolhe pelo menu: falta o mundo.
    Loading,
    Done,
}

pub struct Begin {
    log: Log,
    at: At,
    asked: Option<Instant>,
    /// Desde quando o menu está na tela.
    opened: Option<Instant>,
    world: Option<Instant>,
    passed: Option<Instant>,
    said: &'static str,
}

impl Begin {
    pub fn new(log: Log) -> Self {
        Self {
            log,
            at: At::Menu,
            asked: None,
            opened: None,
            world: None,
            passed: None,
            said: "",
        }
    }

    /// Chame a cada quadro do jogo. `vr`: `None` enquanto ele não começou.
    pub fn frame(&mut self, now: Instant, game: &mut impl Game, vr: Option<&impl Headset>) {
        if self.at == At::Done || self.asked.is_some_and(|t| now - t < EVERY) {
            return;
        }
        self.asked = Some(now);
        if self.entered(now, game) {
            self.at = At::Done;
            READY.store(true, Release);
            IN_WORLD.store(true, Release);
            if let Some(vr) = vr {
                vr.offer(None);
                vr.settle();
            }
            self.log.line("a pessoa entrou na partida");
            return;
        }
        if !ready() && game.at_main_menu().unwrap_or(false) {
            let ready = now - *self.opened.get_or_insert(now) >= SETTLED;
            READY.store(ready, Release);
        }
        let showing = vr.filter(|vr| vr.showing());
        if showing.is_some() {
            self.pass(now, game);
        }
        match self.at {
            At::Menu => {
                if let Some(vr) = showing {
                    self.menu(game, vr);
                }
            }
            At::Asked => self.answered(game, vr),
            At::Loading | At::Done => {}
        }
    }

    /// Há um jogador num mundo, sem o menu principal nem a tela de carregamento, há algum tempo.
    fn entered(&mut self, now: Instant, game: &mut impl Game) -> bool {
        if !game.has_world() || game.at_main_menu().unwrap_or(true) {
            self.world = None;
            return false;
        }
        now - *self.world.get_or_insert(now) >= SURE
    }

    /// Aperta A de vez em quando nos vídeos de abertura e no carregamento. No menu, nunca: lá a escolha é da pessoa.
    fn pass(&mut self, now: Instant, game: &mut impl Game) {
        if self.at == At::Asked || self.passed.is_some_and(|t| now - t < PASS) {
            return;
        }
        if game.loading() {
            self.passed = Some(now);
            game.pass_screen();
        }
    }

    fn menu(&mut self, game: &mut impl Game, vr: &impl Headset) {
        if !CONTINUE.load(Acquire) || !game.at_main_menu().unwrap_or(false) {
            return;
        }
        match game.last_save() {
            Ok(name) => {
                self.log.line(format!("continuando de {name} em {WAIT:?}"));
                ANSWER.store(0, Release);
                vr.offer(Some(Offer {
                    title: "Continuando do último save".into(),
                    text: "A entra agora. B escolhe outro.".into(),
                    wait: WAIT,
                    answer: Arc::new(|yes| ANSWER.store(if yes { 1 } else { 2 }, Release)),
                }));
                self.at = At::Asked;
            }
            Err(No::Yet(why)) => {
                if std::mem::replace(&mut self.said, why) != why {
                    self.log.line(format!("último save: {why}"));
                }
            }
            Err(No::Never(why)) => {
                self.log
                    .line(format!("o último save não abre sozinho: {why}"));
                self.at = At::Loading;
            }
        }
    }

    fn answered(&mut self, game: &mut impl Game, vr: Option<&impl Headset>) {
        // Escolheu no menu pelo teclado, sem responder.
        if !game.at_main_menu().unwrap_or(false) {
            if let Some(vr) = vr {
                vr.offer(None);
            }
            self.at = At::Loading;
            return;
        }
        let answer = ANSWER.load(Acquire);
        if answer == 0 {
            return;
        }
        self.at = At::Loading;
        if answer == 2 {
            return self.log.line("a pessoa escolhe o save pelo menu");
        }
        if let Err(e) = game.open_last() {
            self.log.line(format!("não abri o último save: {e}"));
        }
    }
}

#[cfg(test)]
mod tests {
    use std::cell::RefCell;

    use super::*;

    #[derive(Default)]
    struct Fake {
        menu: bool,
        world: bool,
        loading: bool,
        presses: u32,
        opened: u32,
    }

    impl Game for Fake {
        fn at_main_menu(&mut self) -> Option<bool> {
            Some(self.menu)
        }
        fn has_world(&mut self) -> bool {
            self.world
        }
        fn loading(&mut self) -> bool {
            self.loading
        }
        fn pass_screen(&mut self) {
            self.presses += 1;
        }
        fn last_save(&mut self) -> Result<String, No> {
            Ok("Save-1".into())
        }
        fn open_last(&mut self) -> Result<(), String> {
            self.opened += 1;
            Ok(())
        }
    }

    #[derive(Default)]
    struct Glasses {
        offer: RefCell<Option<Offer>>,
        settled: RefCell<u32>,
    }

    impl Headset for Glasses {
        fn showing(&self) -> bool {
            true
        }
        fn offer(&self, offer: Option<Offer>) {
            *self.offer.borrow_mut() = offer;
        }
        fn settle(&self) {
            *self.settled.borrow_mut() += 1;
        }
    }

    /// Um teste só: o começo guarda o estado do processo.
    #[test]
    fn do_video_ao_mundo_sem_teclado() {
        let config = |text: &str| configure(&VrConfig::parse(text).unwrap().0);
        config("enabled = true\n");
        let (mut game, vr) = (Fake::default(), Glasses::default());
        let mut begin = Begin::new(Log::new(|_| {}));
        let start = Instant::now();
        let mut ms = 0;
        let mut run = |begin: &mut Begin, game: &mut Fake, for_ms: u64| {
            for _ in 0..for_ms / 10 {
                ms += 10;
                begin.frame(start + Duration::from_millis(ms), game, Some(&vr));
            }
        };
        // O vídeo: um toque por segundo, e o VR ainda não abre.
        game.loading = true;
        run(&mut begin, &mut game, 3000);
        assert!((2..=3).contains(&game.presses) && !ready());
        // O menu: pergunta uma vez, e ele precisa assentar.
        (game.loading, game.menu) = (false, true);
        run(&mut begin, &mut game, 1000);
        assert!(!ready() && vr.offer.borrow().is_some());
        run(&mut begin, &mut game, 2000);
        assert!(ready() && !in_world());
        assert_eq!(game.opened, 0, "espera a resposta");
        (vr.offer.borrow().as_ref().unwrap().answer)(true);
        run(&mut begin, &mut game, 1000);
        assert_eq!(game.opened, 1);
        // Um mundo que ainda pisca não conta.
        game.menu = false;
        game.world = true;
        run(&mut begin, &mut game, 300);
        game.world = false;
        run(&mut begin, &mut game, 300);
        assert!(!in_world());
        game.world = true;
        run(&mut begin, &mut game, 3000);
        assert!(in_world() && vr.offer.borrow().is_none());
        assert_eq!((*vr.settled.borrow(), game.opened), (1, 1));
        config("enabled = true\n[start]\nmenu = \"monitor\"\n");
        assert!(!CONTINUE.load(Acquire));
    }
}
