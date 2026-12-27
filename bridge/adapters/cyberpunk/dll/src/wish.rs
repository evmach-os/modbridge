//! A geração de quadros do menu do jogo, como está escolhida agora. O jogo só a aplica ao reiniciar; os nossos quadros
//! intermediários obedecem na hora.

use std::sync::Once;
use std::sync::atomic::{AtomicBool, AtomicU32, Ordering::*};
use std::time::{Duration, Instant};

use mb_cyberpunk_call::{Arg, Inside, every_frame, turn_on};

const EVERY: Duration = Duration::from_millis(500);

static WATCHING: AtomicBool = AtomicBool::new(false);
static CHOSEN: AtomicU32 = AtomicU32::new(UNKNOWN);
/// Só para testes: 0 = o menu decide.
static FORCED: AtomicU32 = AtomicU32::new(UNKNOWN);
const UNKNOWN: u32 = 0;
const NO: u32 = 1;
const YES: u32 = 2;

/// Passa a ler a escolha duas vezes por segundo. Repetir não faz mal.
pub fn watch() -> Result<(), String> {
    static ONCE: Once = Once::new();
    turn_on()?;
    ONCE.call_once(|| {
        let mut last: Option<Instant> = None;
        every_frame(move |inside| {
            if !WATCHING.load(Acquire) || last.is_some_and(|l| l.elapsed() < EVERY) {
                return;
            }
            last = Some(Instant::now());
            let chosen = match read(inside) {
                Ok(true) => YES,
                Ok(false) => NO,
                Err(_) => UNKNOWN,
            };
            CHOSEN.store(chosen, Release);
        });
    });
    WATCHING.store(true, SeqCst);
    Ok(())
}

pub fn stop() {
    WATCHING.store(false, SeqCst);
}

/// Só atômicos. Sem a leitura, vale o que o jogo pede às bibliotecas.
pub fn more_frames() -> bool {
    let forced = FORCED.load(Acquire);
    let chosen = CHOSEN.load(Acquire);
    match if forced == UNKNOWN { chosen } else { forced } {
        UNKNOWN => mb_framegen::game_wants(),
        chosen => chosen == YES,
    }
}

/// Liga ou desliga sem mexer nas opções do jogo. `None` = o menu decide.
#[cfg(debug_assertions)]
pub fn force(on: Option<bool>) {
    let value = on.map_or(UNKNOWN, |on| if on { YES } else { NO });
    FORCED.store(value, Release);
}

/// O primeiro item da lista é "Off".
fn read(inside: &Inside) -> Result<bool, String> {
    const MISSING: &str = "sem as opções do jogo";
    let settings = inside.call_static("ScriptGameInstance", "GetSettingsSystem", &[])?;
    let settings = settings.value()?;
    let name = [Arg::Text("/graphics/presets"), Arg::Text("FrameGeneration")];
    let option = inside
        .call(settings.object().ok_or(MISSING)?, "GetVar", &name)?
        .value()?;
    let index = inside.call(option.object().ok_or(MISSING)?, "GetIndex", &[])?;
    Ok(index.value()?.int() > 0)
}
