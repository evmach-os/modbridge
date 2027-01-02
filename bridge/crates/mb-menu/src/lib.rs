//! # mb-menu
//!
//! O menu do ModBridge dentro do jogo, no F8, e a tecla dele. **Não conhece nenhum jogo nem o DirectX:** quem usa diz o que o jogo tem
//! ([`Catalog`]), cumpre os pedidos ([`Event`]) e põe a folha na imagem ([`draw`]).
//!
//! | Módulo | Conteúdo |
//! | --- | --- |
//! | [`tap`] | toque ou segurar: só as contas do tempo |
//! | [`menu`] | as páginas e o que cada linha faz |
//! | [`card`] | o que a placa e os arquivos baixados permitem |
//! | [`settings`] | as escolhas do `vr.toml`, e as do `manifest.json` do conector |
//! | [`pace`] | quantas imagens do jogo e geradas vão para a tela, por segundo |
//! | [`perf`] | o painel de desempenho, com F8 + S |
//! | [`room`] | a sala, como o ModBridge a conta |
//! | [`keys`] | teclado, mouse e controle enquanto o menu está aberto |
//! | [`draw`], [`canvas`] | a folha, com as letras do Windows |
//!
//! Há um menu só por processo. Fechado, custa a leitura de um número por quadro.

pub mod card;
pub mod code;
#[cfg(feature = "link")]
pub mod link;
pub mod menu;
pub mod pace;
pub mod perf;
pub mod room;
pub mod settings;
pub mod tap;

#[cfg(windows)]
pub mod canvas;
#[cfg(windows)]
pub mod draw;
#[cfg(all(windows, any(target_arch = "x86_64", target_arch = "x86")))]
pub mod keys;
#[cfg(windows)]
pub mod store;

use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, Ordering::*};
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::time::{Duration, Instant, SystemTime};

pub use code::Key as Code;
use menu::Menu;
pub use menu::{Catalog, Key, Order, Row, View};
pub use room::{Asks, Person, Room, Wish};

/// O que quem usa precisa fazer.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Event {
    /// A letra deste número, com a tecla do menu segurada.
    Letter(usize),
    Recenter,
    /// Entre o monitor e o VR.
    Swap,
    /// Entre o mundo em volta e a tela parada.
    Flat,
    /// O `vr.toml` mudou por aqui: vale já.
    File,
    /// Há algo novo para mostrar.
    Show,
}

type Tell = Arc<dyn Fn(Event) + Send + Sync>;

struct Shared {
    menu: Menu,
    file: PathBuf,
    /// A data e o tamanho do arquivo na última leitura.
    seen: Option<(SystemTime, u64)>,
    tell: Option<Tell>,
    /// Quem abriu foi a mão no headset: o teclado não o fecha por falta de foco.
    by_hand: bool,
    /// A pessoa vê o jogo no headset agora.
    worn: bool,
    /// O tamanho da última imagem em que a folha foi posta.
    screen: [u32; 2],
}

static SHARED: Mutex<Option<Shared>> = Mutex::new(None);
/// Algo aparece agora, e já apareceu alguma vez.
static SHOWING: AtomicBool = AtomicBool::new(false);
static WANTED: AtomicBool = AtomicBool::new(false);
static WORN: AtomicBool = AtomicBool::new(false);

fn lock() -> MutexGuard<'static, Option<Shared>> {
    SHARED.lock().unwrap_or_else(PoisonError::into_inner)
}

/// Muda o menu, e conta se há algo para ver. `None` = ninguém chamou [`setup`].
fn with<T>(change: impl FnOnce(&mut Shared) -> T) -> Option<T> {
    let mut shared = lock();
    let shared = shared.as_mut()?;
    let done = change(shared);
    let any = shared.menu.any(Instant::now());
    let was = SHOWING.swap(any, AcqRel);
    if any && !WORN.load(Acquire) {
        WANTED.store(true, Release);
    }
    if any
        && !was
        && let Some(tell) = &shared.tell
    {
        tell(Event::Show);
    }
    Some(done)
}

/// O que este jogo tem, onde ficam as escolhas, e quem cumpre os pedidos. `tell` roda em qualquer thread: não pode esperar nem voltar
/// a chamar este crate. As escolhas de vídeo que não funcionam nesta placa, ou que pedem um arquivo que não está na pasta de `file` nem na
/// do jogo, saem daqui.
pub fn setup(file: PathBuf, mut catalog: Catalog, tell: impl Fn(Event) + Send + Sync + 'static) {
    let can = card::here(file.parent().unwrap_or(&file));
    settings::limit(&mut catalog.monitor, can);
    settings::limit(&mut catalog.headset, can);
    setup_with_all(file, catalog, tell);
}

/// Como [`setup`], sem olhar a placa nem os arquivos: para testes, que rodam em qualquer computador.
#[doc(hidden)]
pub fn setup_with_all(
    file: PathBuf,
    catalog: Catalog,
    tell: impl Fn(Event) + Send + Sync + 'static,
) {
    *lock() = Some(Shared {
        menu: Menu::new(catalog),
        file,
        seen: None,
        tell: Some(Arc::new(tell)),
        by_hand: false,
        worn: false,
        screen: [1920, 1080],
    });
    SHOWING.store(false, Release);
    WANTED.store(false, Release);
    reread();
}

/// Relê as escolhas, se o arquivo mudou.
pub fn reread() {
    with(|s| {
        let now = std::fs::metadata(&s.file).and_then(|m| Ok((m.modified()?, m.len())));
        let now = now.ok();
        if now.is_some() && now == s.seen {
            return;
        }
        // Preso por quem está gravando: fica o de antes, e a próxima volta tenta.
        match std::fs::read_to_string(&s.file) {
            Ok(text) => (s.menu.file, s.seen) = (settings::table(&text), now),
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => s.menu.file = Default::default(),
            Err(_) => {}
        }
        perf::reread(&s.menu.file, &s.menu.catalog.monitor);
    });
}

/// Algo do menu aparece agora no monitor. Custa quase nada.
pub fn any() -> bool {
    SHOWING.load(Acquire) && !WORN.load(Acquire)
}

/// O menu já apareceu no monitor alguma vez: vale acompanhar a imagem do jogo.
pub fn wanted() -> bool {
    WANTED.load(Acquire)
}

/// O que desenhar no monitor, numa imagem deste tamanho. `None` = nada, ou está no headset.
pub fn on_monitor(screen: [u32; 2]) -> Option<View> {
    if !any() {
        return None;
    }
    with(|s| {
        s.screen = screen;
        s.menu.view(Instant::now())
    })?
}

/// O que desenhar no headset.
pub fn in_headset() -> Option<View> {
    if !SHOWING.load(Acquire) {
        return None;
    }
    with(|s| s.menu.view(Instant::now()))?
}

/// Um recado curto, por alguns segundos.
pub fn note(text: &str) {
    with(|s| s.menu.note(text, Instant::now()));
}

/// A sala, como o ModBridge a contou. `None` = ele não está ligado.
pub fn set_room(room: Option<Room>) {
    with(|s| s.menu.room = room);
}

/// Onde o jogo está: em VR, na tela parada, e se a pessoa está vendo o headset.
pub fn place(vr: bool, flat: bool, worn: bool) {
    let was = WORN.swap(vr && worn, AcqRel);
    with(|s| {
        if was && !(vr && worn) {
            // O recado era de quem estava no headset.
            s.menu.unnote();
        }
        if s.menu.vr != vr && s.menu.is_open() {
            // As páginas de um não são as do outro.
            s.menu.close();
        }
        (s.menu.vr, s.menu.flat, s.worn) = (vr, flat, worn);
    });
}

pub fn is_open() -> bool {
    SHOWING.load(Acquire) && with(|s| s.menu.is_open()).unwrap_or(false)
}

/// Pelo controle do headset: abre ou fecha.
pub fn toggle_by_hand() {
    with(|s| {
        s.menu.toggle();
        s.by_hand = s.menu.is_open();
    });
}

pub fn close() {
    with(|s| s.menu.close());
}

/// Um passo no menu, e o que ele pede já é cumprido.
pub fn press(key: Key) {
    if let Some(order) = with(|s| s.menu.key(key)).flatten() {
        carry(order);
    }
}

/// Aponta para uma linha das que estão à vista.
pub fn point(row: usize) {
    with(|s| s.menu.point(row));
}

fn carry(order: Order) {
    let Some((tell, file, vr)) = with(|s| (s.tell.clone(), s.file.clone(), s.menu.catalog.vr))
    else {
        return;
    };
    let tell = |event| {
        if let Some(tell) = &tell {
            tell(event);
        }
    };
    match order {
        Order::Set(section, writes) => {
            let change = |text: &str| {
                let put = |text: String, (key, value): &(String, String)| {
                    settings::with_value(&text, &section, key, value)
                };
                writes.iter().fold(text.to_string(), put)
            };
            if settings::rewrite(&file, change).is_err() {
                return note("Não consegui guardar a escolha");
            }
            with(|s| s.seen = None);
            reread();
            tell(Event::File);
        }
        Order::Room(wish) => {
            if !room::ask(&wish) {
                note("Abra o ModBridge para usar a sala");
            }
        }
        Order::Recenter => tell(Event::Recenter),
        Order::Flat => tell(Event::Flat),
        Order::Swap if vr => tell(Event::Swap),
        Order::Swap => note("Este jogo não tem VR"),
    }
}

/// Algo que não deu certo aqui, para o registro de quem usa.
static TROUBLE: Mutex<Option<String>> = Mutex::new(None);

#[cfg_attr(not(windows), allow(dead_code))]
fn cannot(why: &str) {
    *TROUBLE.lock().unwrap_or_else(PoisonError::into_inner) = Some(why.into());
}

/// O que não deu certo desde a última pergunta.
pub fn trouble() -> Option<String> {
    TROUBLE
        .lock()
        .unwrap_or_else(PoisonError::into_inner)
        .take()
}

/// De quanto em quanto tempo ver se o arquivo mudou por fora.
pub(crate) const LOOK: Duration = Duration::from_millis(500);

/// Um teste que usa o menu do processo por vez.
#[cfg(test)]
pub(crate) fn one_at_a_time() -> MutexGuard<'static, ()> {
    static ONE: Mutex<()> = Mutex::new(());
    ONE.lock().unwrap_or_else(PoisonError::into_inner)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::settings::Image;

    #[test]
    fn the_letter_walks_the_panel_and_keeps_the_choice() {
        let _one = one_at_a_time();
        let file = std::env::temp_dir().join(format!("mb-painel-{}.toml", std::process::id()));
        std::fs::write(&file, "").unwrap();
        let image = |panel| Image {
            panel,
            ..Image::default()
        };
        let start = |panel| {
            let catalog = Catalog {
                monitor: settings::monitor(image(panel)),
                ..Catalog::default()
            };
            setup(file.clone(), catalog, |_| {});
        };
        start(true);
        assert!(!perf::on() && perf::on_monitor([1920, 1080]).is_none());
        perf::next();
        assert!(perf::on() && !any(), "aparece sem abrir o menu");
        assert_eq!(perf::on_monitor([1920, 1080]).unwrap().head, "Medindo");
        place(true, false, true);
        assert!(!perf::on_screen() && perf::in_headset().is_some());
        place(false, false, false);
        // Fechar e abrir o jogo não o desliga.
        start(true);
        assert!(perf::on());
        (0..3).for_each(|_| perf::next());
        assert!(!perf::on());
        let text = std::fs::read_to_string(&file).unwrap();
        assert!(
            text.contains("[panel]") && text.contains("level = \"off\""),
            "{text}"
        );
        // Quem não o desenha não o liga, mesmo com o arquivo pedindo.
        std::fs::write(&file, "[panel]\nlevel = \"all\"\n").unwrap();
        start(false);
        perf::next();
        assert!(!perf::on());
        let _ = std::fs::remove_file(&file);
        *lock() = None;
    }

    #[test]
    fn a_choice_goes_to_the_file_and_keeps_the_rest() {
        let _one = one_at_a_time();
        let file = std::env::temp_dir().join(format!("mb-menu-{}.toml", std::process::id()));
        std::fs::write(&file, "enabled = false # meu\n[keys]\nhold = \"F9\"\n").unwrap();
        let told: Arc<Mutex<Vec<Event>>> = Arc::default();
        let to = told.clone();
        let image = Image {
            dlss: true,
            ..Image::default()
        };
        let catalog = Catalog {
            monitor: settings::monitor(image),
            room: true,
            ..Catalog::default()
        };
        setup_with_all(file.clone(), catalog, move |e| to.lock().unwrap().push(e));
        assert!(!any() && on_monitor([1920, 1080]).is_none());
        toggle_by_hand();
        assert!(any() && wanted() && is_open());
        for key in [Key::Down, Key::Enter, Key::Enter] {
            press(key);
        }
        let text = std::fs::read_to_string(&file).unwrap();
        assert!(
            text.starts_with("enabled = false # meu\n[keys]\nhold = \"F9\"\n"),
            "{text}"
        );
        assert!(text.contains("dlss = \"dlaa\"") && text.contains("dlss_from = \"mod\""));
        assert_eq!(*told.lock().unwrap(), [Event::Show, Event::File]);
        // Vista já com a escolha nova, e só num lugar por vez.
        let Some(View::Rows { rows, .. }) = on_monitor([1280, 720]) else {
            panic!()
        };
        assert_eq!(
            (rows[0].value.as_str(), rows[1].label.as_str()),
            ("DLAA, o mais nítido", "Nitidez")
        );
        place(true, false, true);
        assert!(!is_open(), "trocar de lugar fecha");
        toggle_by_hand();
        assert!(on_monitor([1280, 720]).is_none() && in_headset().is_some());
        place(false, false, false);
        // Trocar num jogo sem VR diz o motivo.
        carry(Order::Swap);
        assert_eq!(
            on_monitor([1280, 720]),
            Some(View::Note("Este jogo não tem VR".into()))
        );
        let _ = std::fs::remove_file(&file);
        *lock() = None;
        SHOWING.store(false, Release);
    }
}
