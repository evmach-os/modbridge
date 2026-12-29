//! O controle, como o jogo o recebe: pelo XInput, que ele importa por número.

use std::sync::OnceLock;
use std::sync::atomic::{AtomicUsize, Ordering::*};

use mb_loader::filelog::FileLog;
use mb_loader::imports::{Wanted, replace};

const LIBRARY: &str = "XINPUT1_3.dll";
const GET_STATE: u16 = 2;

/// `XINPUT_STATE`.
#[repr(C)]
#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct Pad {
    pub packet: u32,
    pub buttons: u16,
    pub triggers: [u8; 2],
    pub left: [i16; 2],
    pub right: [i16; 2],
}

static ORIGINAL: AtomicUsize = AtomicUsize::new(0);
static LOG: OnceLock<FileLog> = OnceLock::new();

pub fn start(log: &FileLog) -> Result<(), String> {
    let _ = LOG.set(log.clone());
    // SAFETY: mesma assinatura do XInput, e a DLL nunca sai da memória.
    unsafe {
        replace(
            LIBRARY,
            Wanted::Number(GET_STATE),
            state as *const () as usize,
            |original| ORIGINAL.store(original, Release),
        )
    }
}

unsafe extern "system" fn state(user: u32, out: *mut Pad) -> u32 {
    // SAFETY: os argumentos são os do jogo, e o original tem esta assinatura.
    let result = unsafe {
        std::mem::transmute::<usize, unsafe extern "system" fn(u32, *mut Pad) -> u32>(
            ORIGINAL.load(Acquire),
        )(user, out)
    };
    if user != 0 || out.is_null() {
        return result;
    }
    #[cfg(debug_assertions)]
    let result = script::now().map_or(result, |pad| {
        // SAFETY: `out` é o espaço que o jogo deu para a resposta.
        unsafe { out.write(pad) };
        0
    });
    // SAFETY: como acima, e já preenchido.
    crate::control::pad((result == 0).then(|| unsafe { &mut *out }));
    result
}

/// Nas provas: com `MODBRIDGE_ROTEIRO`, um arquivo diz o que apertar e quando. Cada linha: `ms botões esquerdo direito lx ly rx ry mx my ações tecla`,
/// com os botões em hexadecimal, os gatilhos de 0 a 255 os analógicos de -1 a 1 o que o mouse anda por quadro e as ações do teclado (os bits de `places::held`, em decimal) e uma tecla só nossa. As linhas contam a
/// partir da partida aberta; antes disso, os menus e as cenas são pulados. A última vale até o fim.
///
/// Uma vez por segundo, o registro diz como está a partida.
/// Nas provas, cada mudança das ações que o jogo juntou, com o aparelho em uso (0 teclado, 1 mouse, 2 controle) e a tela aberta.
#[cfg(debug_assertions)]
pub fn keys(raw: u32) {
    use mb_loader::memory::{Memory, ProcessMemory, module_base};
    static LAST: std::sync::Mutex<[u32; 3]> = std::sync::Mutex::new([0; 3]);
    let get = |at: u64| ProcessMemory.u32(module_base() + at).unwrap_or_default();
    let now = [raw, get(0x0080_6F44), get(crate::places::SCREEN)];
    static FRAME: std::sync::atomic::AtomicU32 = std::sync::atomic::AtomicU32::new(0);
    if FRAME
        .fetch_add(1, std::sync::atomic::Ordering::Relaxed)
        .is_multiple_of(120)
        && let Some(log) = LOG.get()
    {
        log.line(format!(
            "leituras do teclado (com resposta, sem): {:?}",
            mb_dinput::typed()
        ));
    }
    let mut last = LAST.lock().unwrap_or_else(|e| e.into_inner());
    if *last != now
        && let Some(log) = LOG.get()
    {
        *last = now;
        log.line(format!(
            "teclas: {raw:x}, aparelho {}, tela {}",
            now[1] as i32, now[2]
        ));
    }
}

#[cfg(debug_assertions)]
mod script {
    use super::{LOG, Pad};
    use std::sync::{Mutex, OnceLock};
    use std::time::Instant;

    struct Script {
        steps: Vec<(u128, Pad, [i32; 4], [i32; 4])>,
        begun: Instant,
        /// Quando a partida abriu: é daí que as linhas contam.
        playing: Option<Instant>,
        /// De onde as linhas se repetem: depois de uma que só diz `repete`.
        again: Option<(u128, u128)>,
        /// A última vez que a pessoa mandava no corpo ou na câmera.
        seen: Instant,
        told: u64,
        doing: [u8; 4],
    }

    static SCRIPT: OnceLock<Option<Mutex<Script>>> = OnceLock::new();

    fn read() -> Option<Mutex<Script>> {
        let text = std::fs::read_to_string(std::env::var_os("MODBRIDGE_ROTEIRO")?).ok()?;
        let mut at = 0;
        let mut again = None;
        let steps: Vec<_> = text
            .lines()
            .filter_map(|line| {
                if line.trim() == "repete" {
                    again = Some(at);
                    return None;
                }
                let mut words = line.split('#').next()?.split_whitespace();
                let begin = at;
                at += words.next()?.parse::<u128>().ok()?;
                let buttons = u16::from_str_radix(words.next().unwrap_or("0"), 16).ok()?;
                let numbers: Vec<f32> = words.filter_map(|w| w.parse().ok()).collect();
                let n = |i: usize| numbers.get(i).copied().unwrap_or(0.0);
                let axis = |i: usize| (n(i).clamp(-1.0, 1.0) * 32767.0) as i16;
                let pad = Pad {
                    packet: 0,
                    buttons,
                    triggers: [n(0) as u8, n(1) as u8],
                    left: [axis(2), axis(3)],
                    right: [axis(4), axis(5)],
                };
                Some((
                    begin,
                    pad,
                    [n(6) as i32, n(7) as i32, n(8) as i32, n(9) as i32],
                    [n(10) as i32, n(11) as i32, n(12) as i32, n(13) as i32],
                ))
            })
            .collect();
        let again = again.map(|from| (from, at));
        Some(Mutex::new(Script {
            steps,
            again,
            seen: Instant::now(),
            begun: Instant::now(),
            playing: None,
            told: 0,
            doing: [0; 4],
        }))
    }

    pub fn now() -> Option<Pad> {
        let script = SCRIPT.get_or_init(read).as_ref()?;
        let mut script = script.lock().unwrap_or_else(|e| e.into_inner());
        let ms = script.begun.elapsed().as_millis();
        // Um estado por segundo no registro: é o que diz se o personagem andou.
        let second = (ms / 1000) as u64 + 1;
        if second > script.told {
            script.told = second;
            if let Some(log) = LOG.get() {
                let body = crate::game::body();
                let camera = crate::game::camera();
                log.line(format!(
                    "{second}s {body:.1?} câmera {camera:.0?} {} {}",
                    crate::control::told(),
                    body.map_or(String::new(), |b| crate::foes::told(b.position))
                ));
            }
        }
        // Cada mudança do que o corpo faz, menos a do último número, que é só a parte do movimento.
        if let (Some(log), Some(body)) = (LOG.get(), crate::game::body())
            && script.playing.is_some()
            && body.doing[..3] != script.doing[..3]
        {
            script.doing = body.doing;
            log.line(format!("faz {:?} em {:.0?}", body.doing, body.position));
        }
        if script.playing.is_none()
            && crate::game::body().is_some_and(|b| b.free() && b.position != [0.0; 3])
        {
            script.playing = Some(Instant::now());
        }
        let Some(playing) = script.playing else {
            // Com `MODBRIDGE_CENAS`, depois desses segundos nada mais é apertado: a cena de abertura passa inteira.
            let watch = std::env::var("MODBRIDGE_CENAS")
                .ok()
                .and_then(|v| v.parse::<u128>().ok());
            if watch.is_some_and(|from| ms > from * 1000) {
                return Some(Pad {
                    packet: ms as u32,
                    ..Pad::default()
                });
            }
            // Menus e cenas: avançar, pular, voltar.
            let buttons = [0x1000, 0x0010, 0x1000, 0x0020][(ms / 700 % 4) as usize];
            return Some(Pad {
                packet: ms as u32,
                buttons: if ms % 700 < 200 { buttons } else { 0 },
                ..Pad::default()
            });
        };
        let mut since = playing.elapsed().as_millis();
        if let Some((from, end)) = script.again
            && since >= from
            && end > from
        {
            since = from + (since - from) % (end - from);
            // Numa cena, ou numa tela que se abriu, pular e fechar.
            if crate::control::playing() {
                script.seen = Instant::now();
            } else if script.seen.elapsed().as_millis() > 3000 {
                let buttons =
                    [0x0010, 0x1000, 0x2000, 1, 0x1000, 1, 0x1000, 0x20][(ms / 500 % 8) as usize];
                crate::control::pretend([0; 4]);
                return Some(Pad {
                    packet: ms as u32,
                    buttons: if ms % 500 < 150 { buttons } else { 0 },
                    ..Pad::default()
                });
            }
        }
        let step = script
            .steps
            .iter()
            .rev()
            .find(|(begin, ..)| *begin <= since)?;
        crate::control::pretend(step.2);
        // Depois da tecla, o mouse como o jogo o lê: anda x, anda y e botões; e uma tecla (`DIK_*`).
        let [x, y, buttons, typed] = step.3;
        mb_dinput::pretend(([x, y, buttons] != [0; 3]).then_some([x, y, buttons]));
        mb_dinput::pretend_key(typed as u8);
        Some(Pad {
            packet: ms as u32,
            ..step.1
        })
    }
}

const _: () = assert!(size_of::<Pad>() == 16);
