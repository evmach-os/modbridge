//! Os atalhos com teclas de verdade: abre uma janelinha, põe ela na frente e aperta F8 + T, um toque no F8 e o F8 segurado.
//!
//! Mexe no teclado do PC, então só roda pedindo: `cargo test -p mb-vr-d3d12 --test teclas -- --ignored`.
#![cfg(windows)]

use std::cell::Cell;
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

use mb_vr_d3d12::{Log, Options};
use windows::Win32::Foundation::{HWND, LPARAM, LRESULT, WPARAM};
use windows::Win32::UI::Input::KeyboardAndMouse::*;
use windows::Win32::UI::Input::*;
use windows::Win32::UI::WindowsAndMessaging::*;
use windows::core::w;

thread_local! {
    static T_NO_JOGO: Cell<u32> = const { Cell::new(0) };
    static W_NO_JOGO: Cell<u32> = const { Cell::new(0) };
}

unsafe extern "system" fn janela(h: HWND, msg: u32, w: WPARAM, l: LPARAM) -> LRESULT {
    if msg == WM_INPUT {
        let mut dados = RAWINPUT::default();
        let mut n = size_of::<RAWINPUT>() as u32;
        unsafe {
            GetRawInputData(
                HRAWINPUT(l.0 as *mut _),
                RID_INPUT,
                Some((&raw mut dados).cast()),
                &mut n,
                size_of::<RAWINPUTHEADER>() as u32,
            );
            let tecla = dados.data.keyboard;
            if tecla.Message == WM_KEYDOWN {
                match tecla.VKey {
                    0x54 => T_NO_JOGO.set(T_NO_JOGO.get() + 1),
                    0x57 => W_NO_JOGO.set(W_NO_JOGO.get() + 1),
                    _ => {}
                }
            }
        }
    }
    unsafe { DefWindowProcW(h, msg, w, l) }
}

fn andar(ms: u64) {
    let fim = Instant::now() + Duration::from_millis(ms);
    while Instant::now() < fim {
        let mut m = MSG::default();
        unsafe {
            while PeekMessageW(&mut m, None, 0, 0, PM_REMOVE).as_bool() {
                DispatchMessageW(&m);
            }
        }
        std::thread::sleep(Duration::from_millis(2));
    }
}

fn tecla(codigo: VIRTUAL_KEY, sobe: bool) {
    let i = INPUT {
        r#type: INPUT_KEYBOARD,
        Anonymous: INPUT_0 {
            ki: KEYBDINPUT {
                wVk: codigo,
                dwFlags: if sobe {
                    KEYEVENTF_KEYUP
                } else {
                    KEYBD_EVENT_FLAGS(0)
                },
                ..Default::default()
            },
        },
    };
    unsafe { SendInput(&[i], size_of::<INPUT>() as i32) };
    andar(60);
}

#[test]
#[ignore = "mexe no teclado e na janela da frente"]
fn o_f8_de_verdade_e_o_que_o_jogo_ve() {
    let h = unsafe {
        let classe = WNDCLASSW {
            lpfnWndProc: Some(janela),
            lpszClassName: w!("mb-teclas"),
            ..Default::default()
        };
        RegisterClassW(&classe);
        CreateWindowExW(
            WS_EX_TOPMOST,
            w!("mb-teclas"),
            w!("Teste de atalhos do ModBridge"),
            WS_OVERLAPPEDWINDOW | WS_VISIBLE,
            200,
            200,
            400,
            120,
            None,
            None,
            None,
            None,
        )
        .unwrap()
    };
    // O Windows só deixa quem recebeu a última tecla ir para a frente. F24 não faz nada em programa nenhum.
    tecla(VK_F24, false);
    tecla(VK_F24, true);
    // Como os jogos: leitura direta do teclado, sem as mensagens comuns.
    let direto = RAWINPUTDEVICE {
        usUsagePage: 1,
        usUsage: 6,
        dwFlags: RIDEV_NOLEGACY,
        hwndTarget: h,
    };
    unsafe { RegisterRawInputDevices(&[direto], size_of::<RAWINPUTDEVICE>() as u32) }.unwrap();
    let _ = unsafe { SetForegroundWindow(h) };
    andar(300);
    // Sem o foco, as teclas iriam para outro programa.
    if unsafe { GetForegroundWindow() } != h {
        panic!("a janela de teste não ficou na frente; nada foi digitado");
    }
    let linhas: Arc<Mutex<Vec<String>>> = Arc::default();
    let l = linhas.clone();
    let mut o = Options::new(
        "Teste",
        std::env::temp_dir().join("mb-teclas-sem-arquivo.toml"),
        Log::new(move |t| l.lock().unwrap().push(t.into())),
    );
    o.sounds = false;
    o.connect = Arc::new(|| Err(mb_vr::VrError::SessionLost));
    let vr = mb_vr_d3d12::start(o).unwrap();
    andar(200);
    for c in [VK_T, VK_W] {
        tecla(c, false);
        tecla(c, true);
    }
    assert_eq!((T_NO_JOGO.get(), W_NO_JOGO.get()), (1, 1), "sem o F8");
    tecla(VK_F8, false);
    for c in [VK_T, VK_W] {
        tecla(c, false);
        tecla(c, true);
    }
    tecla(VK_F8, true);
    andar(200);
    let pedidos = |s: &str| linhas.lock().unwrap().iter().filter(|l| *l == s).count();
    assert_eq!(T_NO_JOGO.get(), 1, "o jogo viu o T do atalho");
    assert_eq!(W_NO_JOGO.get(), 2, "as outras teclas passam");
    assert_eq!(pedidos("atalho: ligar a tela"), 1);
    // Depois do atalho, o T volta a ser do jogo.
    tecla(VK_T, false);
    tecla(VK_T, true);
    assert_eq!(T_NO_JOGO.get(), 2);
    assert!(!mb_menu::is_open(), "com uma letra, o F8 não abre o menu");

    // Um toque abre o menu, e o teclado é dele até fechar.
    let toca = |c| {
        tecla(c, false);
        tecla(c, true);
    };
    let w = W_NO_JOGO.get();
    toca(VK_F8);
    andar(100);
    assert!(mb_menu::is_open(), "o toque abre");
    toca(VK_W);
    toca(VK_DOWN);
    // SAFETY: consulta sem ponteiros.
    let segurada = || unsafe { GetAsyncKeyState(i32::from(VK_W.0)) } < 0;
    tecla(VK_W, false);
    assert!(!segurada(), "nem perguntando o jogo vê a tecla");
    tecla(VK_W, true);
    assert_eq!(W_NO_JOGO.get(), w, "o menu está aberto");
    toca(VK_ESCAPE);
    andar(400);
    assert!(!mb_menu::is_open(), "Esc fecha");
    toca(VK_W);
    assert_eq!(W_NO_JOGO.get(), w + 1, "o teclado voltou para o jogo");

    // Solto antes da hora, nada; até o fim, a troca, uma vez só.
    let segura = |ms| {
        tecla(VK_F8, false);
        andar(ms);
        tecla(VK_F8, true);
        andar(200);
    };
    let trocas = || pedidos("atalho: ligar o VR");
    segura(1500);
    assert!(!mb_menu::is_open() && trocas() == 0, "soltar antes cancela");
    segura(4500);
    assert_eq!(trocas(), 1);
    drop(vr);
}
