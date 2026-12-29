//! Um jogo em DirectX 9 de mentira, com uma janela que nunca aparece, e o programa da imagem de verdade ao lado dele.
#![cfg(all(windows, target_arch = "x86_64", debug_assertions))]

use std::time::{Duration, Instant};

use mb_d3d9::device::{self, Options};
use mb_d3d9::send;
use windows::Win32::Foundation::HWND;
use windows::Win32::Graphics::Direct3D9::*;
use windows::Win32::UI::WindowsAndMessaging::{
    CreateWindowExW, WINDOW_EX_STYLE, WS_OVERLAPPEDWINDOW,
};
use windows::core::w;

/// O resumo sai a cada dez segundos.
const LASTS: Duration = Duration::from_secs(12);

#[test]
fn every_picture_arrives_whole_and_in_order() {
    let dir = std::env::temp_dir().join(format!("mb-imagem-{}", std::process::id()));
    std::fs::create_dir_all(&dir).unwrap();
    // SAFETY: antes de qualquer outra thread; janela e vídeo do teste, usados só aqui.
    unsafe {
        std::env::set_var("MODBRIDGE_PROVA", "1");
        let first = Direct3DCreate9(D3D_SDK_VERSION).unwrap();
        device::start(Options {
            borderless: false,
            own_pace: false,
            log: Box::new(|line| println!("{line}")),
            frame: Box::new(|device| send::frame(device).unwrap()),
        })
        .unwrap();
        drop(first);
        let window: HWND = CreateWindowExW(
            WINDOW_EX_STYLE(0),
            w!("STATIC"),
            w!("teste"),
            WS_OVERLAPPEDWINDOW,
            0,
            0,
            1280,
            720,
            None,
            None,
            None,
            None,
        )
        .unwrap();
        let mut wanted = D3DPRESENT_PARAMETERS {
            BackBufferWidth: 1280,
            BackBufferHeight: 720,
            BackBufferFormat: D3DFMT_X8R8G8B8,
            BackBufferCount: 1,
            SwapEffect: D3DSWAPEFFECT_DISCARD,
            Windowed: true.into(),
            hDeviceWindow: window,
            PresentationInterval: D3DPRESENT_INTERVAL_IMMEDIATE as u32,
            ..Default::default()
        };
        let mut made = None;
        let flags = D3DCREATE_HARDWARE_VERTEXPROCESSING as u32;
        let d3d = Direct3DCreate9(D3D_SDK_VERSION).unwrap();
        let result = d3d.CreateDevice(0, D3DDEVTYPE_HAL, window, flags, &mut wanted, &mut made);
        let Some(game) = made else {
            println!("sem placa de vídeo para o DirectX 9: {result:?}");
            return;
        };
        send::start(send::Options {
            program: env!("CARGO_BIN_EXE_modbridge-imagem").into(),
            choices: dir.clone(),
            look: || None,
            metre: 1.0,
            number: true,
        })
        .unwrap();
        let from = Instant::now();
        let mut next = from;
        while from.elapsed() < LASTS {
            let red = (from.elapsed().as_millis() / 8 % 256) as u32;
            let all = D3DCLEAR_TARGET as u32;
            game.Clear(0, std::ptr::null(), all, red << 16, 1.0, 0)
                .unwrap();
            let all = std::ptr::null();
            game.Present(all, all, HWND::default(), std::ptr::null())
                .unwrap();
            next += Duration::from_micros(16_667);
            std::thread::sleep(next.saturating_duration_since(Instant::now()));
        }
    }
    let (frames, [_, copy, wait], worst) = send::cost();
    println!("{frames} quadros: cópia {copy:.3} ms, espera {wait:.3} ms, pior {worst:.3} ms");
    let log = std::fs::read_to_string(dir.join("modbridge.log")).unwrap();
    println!("{log}");
    assert!(frames > 500);
    assert!(log.contains("trocadas 0, fora de ordem 0"));
    assert!(!log.contains("parou") && !log.contains("pararam"));
}
