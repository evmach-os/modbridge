//! Da abertura do jogo até o mundo, sem teclado: com o headset mostrando o menu, o último save abre sozinho depois de uns
//! segundos (A entra na hora, B fica no menu), e a vista centraliza quando o mundo aparece. Os vídeos de abertura e o "aperte para
//! continuar" do carregamento passam sozinhos: o jogo pede uma tecla, e o teclado está longe.
//!
//! Só na primeira entrada desta abertura do jogo. Voltar ao menu depois é escolha da pessoa.

use std::cell::RefCell;
use std::mem::ManuallyDrop;
use std::sync::Arc;
use std::sync::Once;
use std::sync::atomic::{AtomicBool, AtomicU8, Ordering::*};
use std::time::{Duration, Instant};

use mb_cyberpunk_call::Inside;
use mb_vr_d3d12::config::VrConfig;
use mb_vr_d3d12::{Command, Log, Offer, Status};

use crate::save::{self, Check, No};
use crate::vr_api::VR;

/// Tempo para escolher outro save.
const WAIT: Duration = Duration::from_secs(5);
/// De quanto em quanto tempo perguntar ao jogo.
const EVERY: Duration = Duration::from_millis(250);
/// O jogo demora a aceitar o gancho enquanto abre.
const RETRY: Duration = Duration::from_millis(500);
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

thread_local! {
    /// Nunca é solto: guarda um objeto do jogo, e a thread dele só termina quando ele fecha.
    static CHECK: RefCell<ManuallyDrop<Check>> = RefCell::default();
}

pub fn in_world() -> bool {
    IN_WORLD.load(Acquire)
}

/// Já dá para abrir o VR? Com o headset conectado, abri-lo no primeiro instante do jogo o derrubava (Virtual Desktop).
pub fn ready() -> bool {
    READY.load(Acquire)
}

/// O arquivo mudou. Só passa a perguntar ao jogo se ele pede o VR: no monitor, nada disto existe.
pub fn configure(config: &VrConfig, log: &Log) {
    CONTINUE.store(
        config.enabled && config.start.continue_last && !config.start.only_world,
        Release,
    );
    static ONCE: Once = Once::new();
    if !config.enabled {
        return;
    }
    ONCE.call_once(|| {
        let log = Log::clone(log);
        let work = move || {
            while mb_cyberpunk_call::turn_on().is_err() {
                std::thread::sleep(RETRY);
            }
            let mut begin = Begin::new(log);
            mb_cyberpunk_call::every_frame(move |inside| begin.frame(inside));
        };
        let _ = std::thread::Builder::new()
            .name("mb-comeco".into())
            .spawn(work);
    });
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

struct Begin {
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
    fn new(log: Log) -> Self {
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

    fn frame(&mut self, inside: &Inside) {
        let now = Instant::now();
        if self.at == At::Done || self.asked.is_some_and(|t| now - t < EVERY) {
            return;
        }
        self.asked = Some(now);
        if self.entered(inside, now) {
            self.at = At::Done;
            READY.store(true, Release);
            IN_WORLD.store(true, Release);
            if let Some(vr) = VR.get() {
                vr.offer(None);
                vr.command(Command::Settle);
            }
            self.log.line("a pessoa entrou na partida");
            return;
        }
        if !ready() && save::at_main_menu(inside).unwrap_or(false) {
            let ready = now - *self.opened.get_or_insert(now) >= SETTLED;
            READY.store(ready, Release);
        }
        self.pass(inside, now);
        match self.at {
            At::Menu => self.menu(inside),
            At::Asked => self.answered(inside),
            At::Loading | At::Done => {}
        }
    }

    /// Há um jogador num mundo, sem o menu principal nem a tela de carregamento, há algum tempo.
    fn entered(&mut self, inside: &Inside, now: Instant) -> bool {
        let there = inside.player().is_some()
            && !save::at_main_menu(inside).unwrap_or(true)
            && save::reasons(inside)
                .is_ok_and(|r| !r.iter().any(|r| r == "LoadingScreen" || r == "MainMenu"));
        if !there {
            self.world = None;
            return false;
        }
        now - *self.world.get_or_insert(now) >= SURE
    }

    /// Nos vídeos de abertura e no carregamento (o jogo trata os dois como a tela de carregamento), aperta A de vez em quando. No
    /// menu, nunca: lá a escolha é da pessoa.
    fn pass(&mut self, inside: &Inside, now: Instant) {
        let showing = VR.get().is_some_and(|vr| vr.status() == Status::Showing);
        if !showing || self.at == At::Asked || self.passed.is_some_and(|t| now - t < PASS) {
            return;
        }
        if save::reasons(inside).is_ok_and(|r| r.iter().any(|r| r == "LoadingScreen")) {
            self.passed = Some(now);
            mb_cyberpunk_hands::pass_screen();
        }
    }

    fn menu(&mut self, inside: &Inside) {
        let Some(vr) = VR.get().filter(|vr| vr.status() == Status::Showing) else {
            return;
        };
        if !CONTINUE.load(Acquire) || !save::at_main_menu(inside).unwrap_or(false) {
            return;
        }
        match CHECK.with_borrow_mut(|check| check.step(inside)) {
            Ok(save) => {
                self.log
                    .line(format!("continuando de {} em {WAIT:?}", save.name));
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

    fn answered(&mut self, inside: &Inside) {
        // Escolheu no menu pelo teclado, sem responder.
        if !save::at_main_menu(inside).unwrap_or(false) {
            if let Some(vr) = VR.get() {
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
        if let Err(e) = save::open_last(inside) {
            self.log.line(format!("não abri o último save: {e}"));
        }
    }
}
