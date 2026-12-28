//! Só para testes: um controle simulado, a foto da tela e a leitura de objetos, pedidos por arquivo. O jogo roda numa área de trabalho
//! isolada, sem teclado, mouse nem foco.

use std::fmt::Write as _;
use std::path::Path;
use std::sync::atomic::{AtomicU64, AtomicUsize, Ordering::*};
use std::sync::{Mutex, PoisonError};
use std::time::Duration;

use mb_loader::filelog::FileLog;
use mb_loader::hooks::InlineHook;
use mb_loader::memory::{Memory, ProcessMemory, module_base};
use windows_sys::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryW};
use windows_sys::Win32::UI::WindowsAndMessaging::{PostMessageW, WM_CHAR, WM_KEYDOWN, WM_KEYUP};

use crate::flags::{self, Flags};
use crate::orders::Orders;
use crate::{objects, pad, session, world};

static ORDERS: Mutex<Option<Orders>> = Mutex::new(None);

static WINDOW: AtomicUsize = AtomicUsize::new(0);
static SHOT: Mutex<Option<String>> = Mutex::new(None);
static SHOTS: AtomicU64 = AtomicU64::new(0);

unsafe extern "system" fn foreground() -> usize {
    WINDOW.load(Acquire)
}

/// Mudar a resolução do monitor atingiria quem usa o computador.
unsafe extern "system" fn change_display(
    _: *const u16,
    _: *const u8,
    _: usize,
    _: u32,
    _: usize,
) -> i32 {
    0
}

fn replace(library: &str, function: *const u8, detour: usize) -> Result<(), String> {
    let name: Vec<u16> = library.encode_utf16().chain([0]).collect();
    // SAFETY: nomes válidos; a função é do sistema e o desvio tem a assinatura dela.
    unsafe {
        let module = LoadLibraryW(name.as_ptr());
        let at = GetProcAddress(module, function).ok_or("função não achada")?;
        let mut hook = InlineHook::new(at as usize, detour).map_err(|e| e.to_string())?;
        hook.install().map_err(|e| e.to_string())?;
        std::mem::forget(hook);
    }
    Ok(())
}

pub fn start(log: &FileLog, dir: &Path) {
    let all = [
        (
            "user32.dll",
            c"GetForegroundWindow".as_ptr().cast(),
            foreground as *const () as usize,
        ),
        (
            "user32.dll",
            c"ChangeDisplaySettingsExW".as_ptr().cast(),
            change_display as *const () as usize,
        ),
    ];
    for (library, function, detour) in all {
        if let Err(e) = replace(library, function, detour) {
            log.line(format!("teste: {library}: {e}"));
        }
    }
    if let Err(e) = mb_d3d11::present::watch(Box::new(on_present)) {
        log.line(format!("teste: {e}"));
    }
    let (log, dir) = (log.clone(), dir.to_path_buf());
    std::thread::spawn(move || {
        let (ask, answer) = (dir.join("chamar.txt"), dir.join("respostas.txt"));
        log.line("teste: esperando pedidos");
        loop {
            std::thread::sleep(Duration::from_millis(30));
            let Ok(text) = std::fs::read_to_string(&ask) else {
                continue;
            };
            let _ = std::fs::remove_file(&ask);
            let said = text.lines().map(run).collect::<Vec<_>>().join("\n");
            let _ = std::fs::write(&answer, said);
        }
    });
}

/// 0 = nada, 1 = pôr os ganchos e guardar o próximo quadro, 2 = guardando, 3 = pronto.
static TRACE: AtomicUsize = AtomicUsize::new(0);
static PASSES: Mutex<Vec<mb_d3d11::trace::Pass>> = Mutex::new(Vec::new());
static HOOKED: std::sync::Once = std::sync::Once::new();
/// Texturas a copiar no fim do quadro, e onde gravar.
static RAWS: Mutex<Vec<(usize, String)>> = Mutex::new(Vec::new());

fn follow_trace() {
    use mb_d3d11::trace;
    match TRACE.load(Acquire) {
        1 => {
            HOOKED.call_once(|| {
                if let Err(e) = trace::install() {
                    tracing::error!("rastreio: {e}");
                }
            });
            trace::start();
            TRACE.store(2, Release);
        }
        2 => {
            *PASSES.lock().unwrap_or_else(PoisonError::into_inner) = trace::stop();
            TRACE.store(3, Release);
        }
        _ => {}
    }
    for (texture, path) in RAWS
        .lock()
        .unwrap_or_else(PoisonError::into_inner)
        .drain(..)
    {
        // SAFETY: só imagens do quadro guardado, que o jogo mantém enquanto não muda de resolução.
        if let Some(Ok(r)) = unsafe { mb_d3d11::picture::raw_of(texture) } {
            let head = [r.width, r.height, r.format as u32, r.pitch].map(u32::to_le_bytes);
            let _ = std::fs::write(path, [head.concat(), r.bytes].concat());
        }
    }
}

fn trace_report() -> String {
    TRACE.store(1, Release);
    for _ in 0..100 {
        std::thread::sleep(Duration::from_millis(20));
        if TRACE.load(Acquire) == 3 {
            break;
        }
    }
    let show =
        |i: &mb_d3d11::trace::Image| format!("{:x}:{}x{}f{}", i.id, i.width, i.height, i.format);
    let all = PASSES.lock().unwrap_or_else(PoisonError::into_inner);
    let lines = all.iter().map(|p| {
        let targets: Vec<_> = p.targets.iter().map(show).collect();
        let depth = p.depth.as_ref().map(show).unwrap_or_default();
        format!(
            "{:x} [{}] z={depth} {}",
            p.context,
            targets.join(" "),
            p.draws
        )
    });
    lines.collect::<Vec<_>>().join("\n")
}

fn on_present(swapchain: &mb_d3d11::present::IDXGISwapChain) {
    follow_trace();
    if WINDOW.load(Relaxed) == 0 {
        // SAFETY: objeto do jogo, vivo durante a chamada.
        if let Ok(desc) = unsafe { swapchain.GetDesc() } {
            WINDOW.store(desc.OutputWindow.0 as usize, Release);
        }
    }
    let Some(path) = SHOT.lock().unwrap_or_else(PoisonError::into_inner).take() else {
        return;
    };
    if let Ok(p) = mb_d3d11::picture::take(swapchain) {
        let head = [p.width.to_le_bytes(), p.height.to_le_bytes()].concat();
        let _ = std::fs::write(path, [head, p.rgba].concat());
        SHOTS.fetch_add(1, Release);
    }
}

/// Uma mensagem só para a janela do jogo: nada passa pelo teclado de verdade.
fn post(message: u32, value: usize) {
    let window = WINDOW.load(Acquire);
    if window != 0 {
        // SAFETY: a janela é do próprio jogo; se já fechou, o Windows só recusa.
        unsafe {
            PostMessageW(
                std::ptr::with_exposed_provenance_mut(window),
                message,
                value,
                0,
            )
        };
    }
}

fn hex(text: &str) -> Option<u64> {
    u64::from_str_radix(text.trim_start_matches("0x"), 16).ok()
}

/// A classe do objeto em `at`, se for um objeto de C++ do jogo.
fn class_of(at: u64) -> Option<String> {
    let (m, base) = (ProcessMemory, module_base());
    let table = m.ptr(at)?;
    let inside = |p: u64| (base..base + 0x1000_0000).contains(&p);
    let locator = m.ptr(inside(table).then_some(table)? - 8)?;
    let described = m.u32(inside(locator).then_some(locator)? + 12)?;
    let name = m.block(base + u64::from(described) + 16, 80)?;
    let name = name.split(|b| *b == 0).next()?;
    let name = std::str::from_utf8(name).ok()?.strip_prefix(".?AV")?;
    Some(name.replace("@NS_SPRJ@@", ""))
}

fn run(line: &str) -> String {
    // Um comando do protocolo, como o bridge manda.
    if let Some(command) = line.strip_prefix("pede ") {
        let command = match mb_shim::json::from_json(command, "comando") {
            Ok(c) => c,
            Err(e) => return e,
        };
        let beings = session::beings();
        let now: Vec<_> = beings.iter().map(world::state).collect();
        let mut orders = ORDERS.lock().unwrap_or_else(PoisonError::into_inner);
        let orders = orders.get_or_insert_with(|| {
            // As ordens daqui também precisam de quem as continue.
            std::thread::spawn(|| {
                loop {
                    std::thread::sleep(Duration::from_millis(50));
                    let mut orders = ORDERS.lock().unwrap_or_else(PoisonError::into_inner);
                    if let Some(orders) = orders.as_mut() {
                        for said in orders.tick(&session::beings()) {
                            tracing::info!("teste: {}", mb_shim::json::to_json(&said));
                        }
                    }
                }
            });
            Orders::default()
        });
        let said = orders.answer(&command, &beings, &now);
        return said.map_or_else(|| "em andamento".into(), |s| mb_shim::json::to_json(&s));
    }
    let words: Vec<&str> = line.split_whitespace().collect();
    match words[..] {
        // Botões em hexadecimal, analógicos de -1 a 1, e por quanto tempo.
        ["pad", buttons, a, b, c, d, ms] => {
            let sticks = [a, b, c, d].map(|s| s.parse::<f32>().unwrap_or(0.0));
            let time = Duration::from_millis(ms.parse().unwrap_or(100));
            pad::press(hex(buttons).unwrap_or(0) as u16, Some(sticks), time);
            "apertado".into()
        }
        // Uma marca de evento: lê, liga ou desliga.
        ["marca", id, ref on @ ..] => {
            let m = &ProcessMemory;
            let [man, field] =
                [objects::FLAGS, objects::FIELD].map(|w| objects::get(w).unwrap_or(0));
            let flags = Flags::open(m, man, field);
            let Some((flags, id)) = flags.zip(id.parse().ok()) else {
                return "sem partida".into();
            };
            if let ([on], Some(spot)) = (on, flags.find(id)) {
                // SAFETY: achada agora, neste processo.
                unsafe { flags::set(spot, *on == "1") };
            }
            format!("{:?} em {:x?}", flags.get(id), flags.find(id))
        }
        // Guia um personagem por um tempo: quem, o rumo, a força dele e por quanto tempo.
        ["guia", id, x, z, ms] => {
            let number = |t: &str| t.parse::<f32>().unwrap_or(0.0);
            let (x, z) = (number(x), number(z));
            let until = std::time::Instant::now() + Duration::from_millis(number(ms) as u64);
            let Some(table) = objects::mover() else {
                return "sem quem move".into();
            };
            let _ = crate::walk::start(table);
            let mut path = String::new();
            while std::time::Instant::now() < until {
                let all = session::beings();
                let who = all.iter().find(|b| Some(b.handle.into()) == hex(id));
                let Some((b, mover)) = who.and_then(|b| Some((b, b.mover?))) else {
                    return "sumiu".into();
                };
                let yaw = (-x).atan2(-z);
                let turn = yaw - b.yaw;
                let course = crate::walk::Course {
                    ahead: [x, z],
                    yaw,
                    turn: turn.sin().atan2(turn.cos()),
                    calm: true,
                };
                crate::walk::steer(mover, course);
                let _ = write!(path, "{:.2},{:.2} ", b.position[0], b.position[2]);
                std::thread::sleep(Duration::from_millis(100));
            }
            path
        }
        // Uma função do jogo, chamada dentro de um quadro: o lugar no executável e os argumentos.
        ["chama", at, ref with @ ..] => {
            let at = module_base() + hex(at).unwrap_or(0);
            let with: Vec<u64> = with.iter().filter_map(|w| hex(w)).collect();
            let arg = move |i: usize| with.get(i).copied().unwrap_or(0);
            let Some(table) = objects::creator() else {
                return "sem quem cria personagens".into();
            };
            let done = crate::frame::run(table, move || {
                type Any = unsafe extern "system" fn(u64, u64, u64, u64) -> u64;
                // SAFETY: só nos testes, com o endereço conferido por quem pede.
                unsafe {
                    let f = std::mem::transmute::<usize, Any>(at as usize);
                    f(arg(0), arg(1), arg(2), arg(3))
                }
            });
            format!("{done:x?}")
        }
        ["quadro"] => trace_report(),
        // O que chegou à tela num segundo.
        ["etapas"] => mb_d3d11::feed::look_inside(),
        ["ritmo"] => {
            let count = || {
                let shown = mb_vr_d3d12::flat::SHOWN.each_ref().map(|n| n.load(Relaxed));
                (mb_d3d11::present::frames(), shown)
            };
            let (from, began) = (count(), std::time::Instant::now());
            let _ = mb_d3d11::feed::given();
            std::thread::sleep(Duration::from_secs(3));
            let (to, s) = (count(), began.elapsed().as_secs_f64());
            let rate = |a: f64, b: f64| (b - a) / s;
            format!(
                "jogo {:.1}/s, mostrados {:.1} reais + {:.1} gerados, [entregues, sem lugar] {:?}\n{}",
                rate(from.0 as f64, to.0 as f64),
                rate(from.1[0].into(), to.1[0].into()),
                rate(from.1[1].into(), to.1[1].into()),
                mb_d3d11::feed::given(),
                mb_latency::service::summary()
            )
        }
        // Trabalho a mais para a placa em cada quadro, para ver a fila encher.
        ["carga", copies] => {
            mb_d3d11::probe::LOAD.store(copies.parse().unwrap_or(0), Release);
            "carregada".into()
        }
        // Do comando até a imagem.
        ["atraso", times] => {
            let game = mb_d3d11::probe::Game {
                look: || {
                    let ahead = mb_vr::math::Vec3::FORWARD;
                    let v = crate::scene::look()?.camera.rotation.rotate(ahead);
                    Some([v.x, v.y, v.z])
                },
                turn: |right, time| {
                    let side = if right { 0.8 } else { -0.8 };
                    pad::press(0, Some([0.0, 0.0, side, 0.0]), time);
                },
            };
            match mb_d3d11::probe::run(game, times.parse().unwrap_or(20)) {
                Ok(text) => text,
                Err(e) => format!("ERRO {e}"),
            }
        }
        ["fita", count, path] => {
            let patience = Duration::from_secs(8);
            let count = count.parse().unwrap_or(8);
            match mb_vr_d3d12::tape::record(path.into(), count, 1, patience) {
                Ok(text) => format!("gravado: {text}"),
                Err(e) => format!("ERRO {e}"),
            }
        }
        ["crua", id, path] => {
            let texture = hex(id).unwrap_or(0) as usize;
            let known = PASSES.lock().unwrap_or_else(PoisonError::into_inner);
            let known = known
                .iter()
                .any(|p| p.targets.iter().chain(&p.depth).any(|i| i.id == texture));
            if !known {
                return "não está no quadro".into();
            }
            (RAWS.lock().unwrap_or_else(PoisonError::into_inner)).push((texture, path.into()));
            std::thread::sleep(Duration::from_millis(400));
            "pedida".into()
        }
        ["texto", text] => {
            for letter in text.encode_utf16() {
                post(WM_CHAR, letter.into());
                std::thread::sleep(Duration::from_millis(60));
            }
            "escrito".into()
        }
        // Código virtual da tecla, em hexadecimal.
        ["tecla", key] => {
            let key = hex(key).unwrap_or(0) as usize;
            post(WM_KEYDOWN, key);
            std::thread::sleep(Duration::from_millis(80));
            post(WM_KEYUP, key);
            "apertada".into()
        }
        ["foto", path] => {
            let before = SHOTS.load(Acquire);
            *SHOT.lock().unwrap_or_else(PoisonError::into_inner) = Some(path.into());
            for _ in 0..200 {
                std::thread::sleep(Duration::from_millis(10));
                if SHOTS.load(Acquire) != before {
                    return "gravada".into();
                }
            }
            "sem foto".into()
        }
        ["estado"] => format!(
            "{} quadros, {} conversas recusadas, objetos {:x?}",
            mb_d3d11::present::frames(),
            mb_loader::offline::refused(),
            [0, 1, 2, 3, 4, 5].map(objects::get)
        ),
        ["saves"] => format!("{} caminhos trocados", mb_loader::saves::moved()),
        ["quem"] => session::beings()
            .iter()
            .map(|b| {
                let s = world::state(b);
                let at = b.position;
                format!(
                    "{:x} {} {:?} {at:.1?} {}/{}",
                    b.handle, s.r#type, s.name, s.health, s.max_health
                )
            })
            .collect::<Vec<_>>()
            .join("\n"),
        // Cada palavra de um objeto, com a classe do que ela aponta.
        ["ver", at, len] => {
            let (Some(at), Some(len)) = (hex(at), hex(len)) else {
                return "ver ENDEREÇO TAMANHO".into();
            };
            let mut text = String::new();
            for off in (0..len).step_by(8) {
                let Some(bytes) = ProcessMemory.array::<8>(at + off) else {
                    break;
                };
                let word = u64::from_le_bytes(bytes);
                if word == 0 {
                    continue;
                }
                let [a, b] = [0, 4].map(|i| {
                    let half: [u8; 4] = bytes[i..i + 4].try_into().unwrap_or_default();
                    (i32::from_le_bytes(half), f32::from_le_bytes(half))
                });
                let _ = write!(
                    text,
                    "{off:x} {word:x} {} {:.3} {} {:.3}",
                    a.0, a.1, b.0, b.1
                );
                let _ = writeln!(text, " {}", class_of(word).unwrap_or_default());
            }
            text
        }
        _ => "não conheço".into(),
    }
}
