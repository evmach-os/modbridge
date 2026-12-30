//! Um jogo em DirectX 9 de mentira, com uma janela que nunca aparece. A troca vale para o processo inteiro: um teste só.
#![cfg(all(windows, any(target_arch = "x86_64", target_arch = "x86")))]

use std::sync::atomic::{AtomicU32, Ordering::SeqCst};

use mb_d3d9::device::{self, Options};
use mb_d3d9::picture;
use windows::Win32::Foundation::HWND;
use windows::Win32::Graphics::Direct3D9::*;
use windows::Win32::UI::WindowsAndMessaging::{
    CreateWindowExW, WINDOW_EX_STYLE, WS_OVERLAPPEDWINDOW,
};
use windows::core::{Interface, w};

static SEEN: AtomicU32 = AtomicU32::new(0);

#[test]
fn a_game_gets_the_newer_directx_without_noticing() {
    // SAFETY: janela e vídeo do teste, usados só aqui.
    unsafe {
        // Carrega o d3d9, como o jogo.
        let before = Direct3DCreate9(D3D_SDK_VERSION).unwrap();
        let modes = |d3d: &IDirect3D9| {
            let format = D3DFMT_X8R8G8B8;
            (0..d3d.GetAdapterModeCount(0, format))
                .map(|i| {
                    let mut mode = D3DDISPLAYMODE::default();
                    d3d.EnumAdapterModes(0, format, i, &mut mode).unwrap();
                    (mode.Width, mode.Height, mode.RefreshRate)
                })
                .collect::<Vec<_>>()
        };
        let modes_before = modes(&before);
        mb_menu::setup("sem-arquivo.toml".into(), Default::default(), |_| {});
        device::start(Options {
            borderless: true,
            own_pace: false,
            log: Box::new(|line| println!("{line}")),
            frame: Box::new(|device| {
                mb_d3d9::mark::cross(device, 0.01).unwrap();
                let shown = picture::take(device).unwrap();
                assert_eq!((shown.width, shown.height), (64, 48));
                assert_eq!(shown.bgra[..4], [0x33, 0x22, 0x11, 0xFF]);
                // O menu cobre só o lugar dele, sai sem deixar nada, e o jogo refaz o vídeo com ele aberto.
                let middle = (24 * 64 + 32) * 4;
                if SEEN.load(SeqCst).is_multiple_of(2) {
                    mb_menu::toggle_by_hand();
                }
                mb_d3d9::menu::draw(device).unwrap();
                let with = picture::take(device).unwrap();
                assert_eq!(with.bgra[..4], shown.bgra[..4]);
                assert_eq!(with.bgra != shown.bgra, mb_menu::any());
                assert_eq!(with.bgra[middle..] != shown.bgra[middle..], mb_menu::any());
                if SEEN.load(SeqCst) % 2 == 1 {
                    mb_menu::close();
                }
                SEEN.fetch_add(1, SeqCst);
            }),
        })
        .unwrap();
        let window: HWND = CreateWindowExW(
            WINDOW_EX_STYLE(0),
            w!("STATIC"),
            w!("teste"),
            WS_OVERLAPPEDWINDOW,
            0,
            0,
            200,
            200,
            None,
            None,
            None,
            None,
        )
        .unwrap();
        let d3d = Direct3DCreate9(D3D_SDK_VERSION).unwrap();
        assert_eq!(modes(&d3d), modes_before);
        drop(before);
        let mut wanted = D3DPRESENT_PARAMETERS {
            BackBufferWidth: 64,
            BackBufferHeight: 48,
            BackBufferFormat: D3DFMT_A8R8G8B8,
            BackBufferCount: 1,
            SwapEffect: D3DSWAPEFFECT_DISCARD,
            Windowed: true.into(),
            hDeviceWindow: window,
            ..Default::default()
        };
        let mut made = None;
        let flags = D3DCREATE_HARDWARE_VERTEXPROCESSING as u32;
        let result = d3d.CreateDevice(0, D3DDEVTYPE_HAL, window, flags, &mut wanted, &mut made);
        let Some(game) = made else {
            println!("sem placa de vídeo para o DirectX 9: {result:?}");
            return;
        };
        assert!(device::newer(&game).is_some());
        // O jogo, e a D3DX por ele, seguem vendo o 9.
        assert!(game.cast::<IDirect3DDevice9Ex>().is_err());

        // A memória gerenciada, que o 9Ex sozinho recusa, guarda o que o jogo escreveu.
        let mut texture = None;
        let (format, pool) = (D3DFMT_A8R8G8B8, D3DPOOL_MANAGED);
        let none = std::ptr::null_mut();
        game.CreateTexture(16, 16, 1, 0, format, pool, &mut texture, none)
            .unwrap();
        let texture = texture.unwrap();
        for write in [true, false] {
            let mut open = D3DLOCKED_RECT::default();
            texture.LockRect(0, &mut open, std::ptr::null(), 0).unwrap();
            let bits = open.pBits.cast::<u32>();
            if write {
                bits.write(0xA1B2_C3D4);
            }
            assert_eq!(bits.read(), 0xA1B2_C3D4);
            texture.UnlockRect(0).unwrap();
        }
        // E a resposta é a memória pedida, na textura e na parte dela.
        let mut desc = D3DSURFACE_DESC::default();
        texture.GetLevelDesc(0, &mut desc).unwrap();
        assert_eq!((desc.Pool, desc.Width), (pool, 16));
        let part = texture.GetSurfaceLevel(0).unwrap();
        part.GetDesc(&mut desc).unwrap();
        assert_eq!((desc.Pool, desc.Width), (pool, 16));
        let mut cube = None;
        game.CreateCubeTexture(16, 1, 0, format, pool, &mut cube, none)
            .unwrap();
        cube.unwrap().GetLevelDesc(0, &mut desc).unwrap();
        assert_eq!(desc.Pool, pool);
        let mut volume = None;
        game.CreateVolumeTexture(8, 8, 8, 1, 0, format, pool, &mut volume, none)
            .unwrap();
        let mut deep = D3DVOLUME_DESC::default();
        let volume = volume.unwrap();
        volume.GetLevelDesc(0, &mut deep).unwrap();
        assert_eq!((deep.Pool, deep.Depth), (pool, 8));
        let part = volume.GetVolumeLevel(0).unwrap();
        part.GetDesc(&mut deep).unwrap();
        assert_eq!((deep.Pool, deep.Depth), (pool, 8));
        let mut buffer = None;
        game.CreateVertexBuffer(256, 0, 0, pool, &mut buffer, none)
            .unwrap();
        let mut desc = D3DVERTEXBUFFER_DESC::default();
        buffer.unwrap().GetDesc(&mut desc).unwrap();
        assert_eq!((desc.Pool, desc.Size), (pool, 256));
        let mut buffer = None;
        game.CreateIndexBuffer(256, 0, D3DFMT_INDEX16, pool, &mut buffer, none)
            .unwrap();

        for _ in 0..2 {
            let all = D3DCLEAR_TARGET as u32;
            game.Clear(0, std::ptr::null(), all, 0xFF11_2233, 1.0, 0)
                .unwrap();
            let all = std::ptr::null();
            game.Present(all, all, HWND::default(), std::ptr::null())
                .unwrap();
            game.Reset(&mut wanted).unwrap();
        }
    }
    assert_eq!(SEEN.load(SeqCst), 2);
    assert_eq!(device::frames(), 2);
}
