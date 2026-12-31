//! Uma cena de traços finos, em metade do tamanho, tem de sair mais perto da cheia do que esticada.
//!
//! Precisa de uma placa RTX e de `MB_DLSS_PASTA` com a pasta de `nvngx_dlss.dll`: `cargo test -p mb-dlss -- --ignored`.

use std::path::PathBuf;

use mb_dlss::{D3d11, D3d12, Frame, Mode, Runtime, Setup, jitter};
use windows::Win32::Foundation::{HANDLE, HMODULE};
use windows::Win32::Graphics::Direct3D::{
    D3D_DRIVER_TYPE_HARDWARE, D3D_FEATURE_LEVEL_11_0, D3D_FEATURE_LEVEL_12_0,
};
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Dxgi::{
    CreateDXGIFactory1, DXGI_GPU_PREFERENCE_HIGH_PERFORMANCE, IDXGIAdapter1, IDXGIFactory6,
};
use windows::core::Interface;

const OUT: [u32; 2] = [1280, 720];
const FRAMES: u64 = 64;

/// O brilho da cena num ponto, de 0 a 1 em cada eixo.
fn scene(x: f32, y: f32) -> f32 {
    let (px, py) = (x * OUT[0] as f32, y * OUT[1] as f32);
    let line = |v: f32, step: f32, width: f32| f32::from(v.rem_euclid(step) < width);
    let slanted = line(px + py * 0.35, 23.0, 2.0);
    let circle = ((px - 640.0).hypot(py - 360.0)).rem_euclid(31.0);
    (0.15 + 0.7 * slanted.max(f32::from(circle < 2.5))).min(1.0)
}

fn pixels(size: [u32; 2], at: impl Fn(f32, f32) -> f32) -> Vec<u8> {
    let mut out = Vec::with_capacity((size[0] * size[1] * 4) as usize);
    for y in 0..size[1] {
        for x in 0..size[0] {
            let v = (at(x as f32, y as f32) * 255.0).round() as u8;
            out.extend([v, v, v, 255]);
        }
    }
    out
}

fn small(input: [u32; 2], j: [f32; 2]) -> Vec<u8> {
    pixels(input, |x, y| {
        scene(
            (x + 0.5 + j[0]) / input[0] as f32,
            (y + 0.5 + j[1]) / input[1] as f32,
        )
    })
}

/// A cena cheia, com 16 amostras por ponto.
fn reference() -> Vec<u8> {
    pixels(OUT, |x, y| {
        let part = |i: u32| (i as f32 + 0.5) / 4.0;
        (0..16)
            .map(|i| {
                scene(
                    (x + part(i % 4)) / OUT[0] as f32,
                    (y + part(i / 4)) / OUT[1] as f32,
                )
            })
            .sum::<f32>()
            / 16.0
    })
}

fn stretched(small: &[u8], input: [u32; 2]) -> Vec<u8> {
    let at = |x: i32, y: i32| {
        let x = x.clamp(0, input[0] as i32 - 1) as u32;
        let y = y.clamp(0, input[1] as i32 - 1) as u32;
        f32::from(small[((y * input[0] + x) * 4) as usize]) / 255.0
    };
    pixels(OUT, |x, y| {
        let u = (x + 0.5) * input[0] as f32 / OUT[0] as f32 - 0.5;
        let v = (y + 0.5) * input[1] as f32 / OUT[1] as f32 - 0.5;
        let (i, j, a, b) = (
            u.floor() as i32,
            v.floor() as i32,
            u - u.floor(),
            v - v.floor(),
        );
        (at(i, j) * (1.0 - a) + at(i + 1, j) * a) * (1.0 - b)
            + (at(i, j + 1) * (1.0 - a) + at(i + 1, j + 1) * a) * b
    })
}

/// Erro médio, sem a borda.
fn error(a: &[u8], b: &[u8]) -> f64 {
    let (mut sum, mut count) = (0.0, 0u32);
    for y in 16..OUT[1] - 16 {
        for x in 16..OUT[0] - 16 {
            let i = ((y * OUT[0] + x) * 4) as usize;
            sum += (f64::from(a[i]) - f64::from(b[i])).powi(2);
            count += 1;
        }
    }
    (sum / f64::from(count)).sqrt()
}

fn folder() -> PathBuf {
    PathBuf::from(std::env::var("MB_DLSS_PASTA").expect("diga em MB_DLSS_PASTA onde está o DLSS"))
}

fn setup(mode: Mode) -> Setup {
    Setup {
        mode,
        input: mode.input(OUT),
        output: OUT,
        hdr: false,
        depth_reversed: true,
        noise: Default::default(),
    }
}

/// Quanto sobra do erro da imagem só esticada.
fn judge(mode: Mode, output: &[u8]) -> f64 {
    let input = mode.input(OUT);
    let full = reference();
    let plain = error(&stretched(&small(input, [0.0; 2]), input), &full);
    let ours = error(output, &full);
    println!("{mode:?}: esticada {plain:.1}, DLSS {ours:.1}");
    ours / plain
}

struct Eleven {
    device: ID3D11Device,
    context: ID3D11DeviceContext,
}

impl Eleven {
    fn new() -> Self {
        let (mut device, mut context) = (None, None);
        // SAFETY: saídas válidas.
        unsafe {
            D3D11CreateDevice(
                None,
                D3D_DRIVER_TYPE_HARDWARE,
                HMODULE::default(),
                D3D11_CREATE_DEVICE_FLAG(0),
                Some(&[D3D_FEATURE_LEVEL_11_0]),
                D3D11_SDK_VERSION,
                Some(&mut device),
                None,
                Some(&mut context),
            )
            .unwrap();
        }
        Self {
            device: device.unwrap(),
            context: context.unwrap(),
        }
    }

    fn texture(
        &self,
        size: [u32; 2],
        format: DXGI_FORMAT,
        data: Option<&[u8]>,
        bind: D3D11_BIND_FLAG,
        read: bool,
    ) -> ID3D11Texture2D {
        let desc = D3D11_TEXTURE2D_DESC {
            Width: size[0],
            Height: size[1],
            MipLevels: 1,
            ArraySize: 1,
            Format: format,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            Usage: if read {
                D3D11_USAGE_STAGING
            } else {
                D3D11_USAGE_DEFAULT
            },
            BindFlags: bind.0 as u32,
            CPUAccessFlags: if read {
                D3D11_CPU_ACCESS_READ.0 as u32
            } else {
                0
            },
            MiscFlags: 0,
        };
        let first = data.map(|d| D3D11_SUBRESOURCE_DATA {
            pSysMem: d.as_ptr().cast(),
            SysMemPitch: d.len() as u32 / size[1],
            SysMemSlicePitch: 0,
        });
        let mut t = None;
        // SAFETY: a descrição e os dados têm o mesmo tamanho.
        unsafe {
            (self.device)
                .CreateTexture2D(&desc, first.as_ref().map(|f| f as *const _), Some(&mut t))
                .unwrap();
        }
        t.unwrap()
    }

    fn read(&self, from: &ID3D11Texture2D) -> Vec<u8> {
        let to = self.texture(
            OUT,
            DXGI_FORMAT_R8G8B8A8_UNORM,
            None,
            D3D11_BIND_FLAG(0),
            true,
        );
        let mut map = D3D11_MAPPED_SUBRESOURCE::default();
        // SAFETY: texturas iguais; a leitura fica dentro de cada linha.
        unsafe {
            self.context.CopyResource(&to, from);
            self.context
                .Map(&to, 0, D3D11_MAP_READ, 0, Some(&mut map))
                .unwrap();
            let out = (0..OUT[1])
                .flat_map(|y| {
                    let line = map.pData.cast::<u8>().add((y * map.RowPitch) as usize);
                    std::slice::from_raw_parts(line, OUT[0] as usize * 4).to_vec()
                })
                .collect();
            self.context.Unmap(&to, 0);
            out
        }
    }
}

/// O movimento, em meios números: nada anda.
fn still(input: [u32; 2]) -> Vec<u8> {
    vec![0; (input[0] * input[1] * 4) as usize]
}

fn flat_depth(input: [u32; 2]) -> Vec<u8> {
    let points = (input[0] * input[1]) as usize;
    (std::iter::repeat_n(0.5f32.to_le_bytes(), points).flatten()).collect()
}

fn frame<R>(textures: [&R; 4], jitter: [f32; 2], reset: bool) -> Frame<'_, R> {
    let [color, depth, motion, output] = textures;
    Frame {
        color,
        color_from: [0; 2],
        depth,
        depth_from: [0; 2],
        motion,
        motion_from: [0; 2],
        motion_scale: [1.0; 2],
        output,
        output_from: [0; 2],
        jitter,
        camera: Default::default(),
        guides: &[],
        reset,
    }
}

const MODES: [Mode; 2] = [Mode::Quality, Mode::Performance];

#[test]
#[ignore = "precisa de uma placa RTX e de nvngx_dlss.dll"]
fn direct3d_11_beats_stretching() {
    let gpu = Eleven::new();
    let runtime = Runtime::<D3d11>::open(&gpu.device, &[&folder()], &std::env::temp_dir()).unwrap();
    for mode in MODES {
        let setup = setup(mode);
        let mut dlss = runtime.upscaler(&gpu.context, setup).unwrap();
        let shader = D3D11_BIND_SHADER_RESOURCE;
        let input = |format, data: &[u8]| {
            let t = gpu.texture(setup.input, format, Some(data), shader, false);
            t.cast::<ID3D11Resource>().unwrap()
        };
        let depth = input(DXGI_FORMAT_R32_FLOAT, &flat_depth(setup.input));
        let motion = input(DXGI_FORMAT_R16G16_FLOAT, &still(setup.input));
        let output = gpu.texture(
            OUT,
            DXGI_FORMAT_R8G8B8A8_UNORM,
            None,
            shader | D3D11_BIND_UNORDERED_ACCESS,
            false,
        );
        let to: ID3D11Resource = output.cast().unwrap();
        for i in 0..FRAMES {
            let j = jitter(i, setup.input, OUT);
            let color = input(DXGI_FORMAT_R8G8B8A8_UNORM, &small(setup.input, j));
            // SAFETY: texturas deste device, vivas até o fim do teste.
            unsafe {
                dlss.draw(
                    &gpu.context,
                    &frame([&color, &depth, &motion, &to], j, i == 0),
                )
                .unwrap();
            }
        }
        assert!(judge(mode, &gpu.read(&output)) < 0.6);
    }
}

#[test]
#[ignore = "precisa de uma placa RTX e de nvngx_dlss.dll"]
fn direct3d_12_beats_stretching() {
    let mut gpu = Twelve::new();
    let runtime = Runtime::<D3d12>::open(&gpu.device, &[&folder()], &std::env::temp_dir()).unwrap();
    for mode in MODES {
        let setup = setup(mode);
        let mut dlss = gpu.run(|list| runtime.upscaler(list, setup)).unwrap();
        let read = D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
        let depth = gpu.upload(
            setup.input,
            DXGI_FORMAT_R32_FLOAT,
            &flat_depth(setup.input),
            read,
        );
        let motion = gpu.upload(
            setup.input,
            DXGI_FORMAT_R16G16_FLOAT,
            &still(setup.input),
            read,
        );
        let output = gpu.texture(
            OUT,
            DXGI_FORMAT_R8G8B8A8_UNORM,
            D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS,
            D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
        );
        for i in 0..FRAMES {
            let j = jitter(i, setup.input, OUT);
            let data = small(setup.input, j);
            let color = gpu.upload(setup.input, DXGI_FORMAT_R8G8B8A8_UNORM, &data, read);
            // SAFETY: texturas deste device, no estado pedido; `run` espera a placa.
            gpu.run(|list| unsafe {
                dlss.draw(list, &frame([&color, &depth, &motion, &output], j, i == 0))
            })
            .unwrap();
        }
        assert!(judge(mode, &gpu.read(&output)) < 0.6);
    }
}

/// Quanto o quadrado anda por quadro, e onde começa.
const STEP: f32 = 48.0;
const BOX: [f32; 4] = [200.0, 260.0, 200.0, 200.0];
/// Os dois olhos, lado a lado.
const EYE: [u32; 2] = [OUT[0] / 2, OUT[1]];

/// O olho de um ponto, e onde ele cai no quadrado do quadro `t`. Num olho o quadrado vai para a direita, no outro volta.
fn in_box(x: f32, y: f32, t: f32) -> Option<[f32; 2]> {
    let eye = EYE[0] as f32;
    let right = x >= eye;
    let (x, way) = if right { (x - eye, -t) } else { (x, t) };
    let at = [x - BOX[0] - STEP * way, y - BOX[1]];
    ((0.0..BOX[2]).contains(&at[0]) && (0.0..BOX[3]).contains(&at[1])).then_some(at)
}

/// Um quadrado com desenho próprio andando na frente da cena parada.
fn moving(t: f32) -> Vec<u8> {
    pixels(OUT, |x, y| match in_box(x, y, t) {
        Some([u, v]) => 0.35 + 0.5 * f32::from(((u / 25.0) as i32 + (v / 25.0) as i32) % 2 == 0),
        None => scene(x / OUT[0] as f32, y / OUT[1] as f32),
    })
}

fn bytes(at: impl Fn(f32, f32) -> [u8; 4]) -> Vec<u8> {
    let points = (0..OUT[1]).flat_map(|y| (0..OUT[0]).map(move |x| (x as f32, y as f32)));
    points.flat_map(|(x, y)| at(x, y)).collect()
}

#[test]
#[ignore = "precisa de uma placa RTX 40 e de nvngx_dlssg.dll"]
fn the_frame_between_shows_things_halfway_in_each_eye() {
    use mb_dlss::middle::{IDENTITY, Lens, Next, Shape};
    let mut gpu = Twelve::new();
    let runtime = Runtime::<D3d12>::open(&gpu.device, &[&folder()], &std::env::temp_dir()).unwrap();
    let shape = Shape {
        size: EYE,
        format: DXGI_FORMAT_R8G8B8A8_UNORM,
        guides: EYE,
        hdr: false,
        depth_reversed: true,
    };
    let (near, fov, aspect) = (0.1f32, 1.0f32, EYE[0] as f32 / EYE[1] as f32);
    let f = 1.0 / (fov / 2.0).tan();
    let mut to = [[0.0; 4]; 4];
    (to[0][0], to[1][1], to[2][3], to[3][2]) = (f / aspect, f, 1.0, near);
    let mut back = [[0.0; 4]; 4];
    (back[0][0], back[1][1], back[2][3], back[3][2]) = (aspect / f, 1.0 / f, 1.0 / near, 1.0);
    let lens = Lens {
        view_to_clip: to,
        clip_to_view: back,
        clip_to_before: IDENTITY,
        before_to_clip: IDENTITY,
        at: [0.0; 3],
        up: [0.0, 1.0, 0.0],
        right: [1.0, 0.0, 0.0],
        ahead: [0.0, 0.0, 1.0],
        near,
        far: 10_000.0,
        fov,
        aspect,
    };
    let read = D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
    let outputs = [0, 1].map(|_| {
        gpu.texture(
            OUT,
            DXGI_FORMAT_R8G8B8A8_UNORM,
            D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS,
            D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
        )
    });
    let mut eyes = gpu
        .run(|list| [0, 1].map(|_| runtime.generator(list, shape)))
        .map(Result::unwrap);
    let mut last: Vec<Vec<u8>> = Vec::new();
    for i in 0..5 {
        let t = i as f32;
        let color = gpu.upload(OUT, shape.format, &moving(t), read);
        let depth = bytes(|x, y| {
            let near = in_box(x, y, t).is_some();
            if near { 0.05f32 } else { 0.005 }.to_le_bytes()
        });
        let depth = gpu.upload(OUT, DXGI_FORMAT_R32_FLOAT, &depth, read);
        // De onde veio: 48 pontos para trás, em meio número.
        let moves = bytes(|x, y| match in_box(x, y, t) {
            Some(_) if x < EYE[0] as f32 => [0x00, 0xD2, 0, 0],
            Some(_) => [0x00, 0x52, 0, 0],
            None => [0; 4],
        });
        let motion = gpu.upload(OUT, DXGI_FORMAT_R16G16_FLOAT, &moves, read);
        gpu.run(|list| {
            for (eye, made) in eyes.iter_mut().enumerate() {
                let from = [EYE[0] * eye as u32, 0];
                let next = Next {
                    color: &color,
                    color_from: from,
                    depth: &depth,
                    depth_from: from,
                    motion: &motion,
                    motion_from: from,
                    motion_scale: [1.0; 2],
                    output: &outputs[eye],
                    output_from: from,
                    lens: &lens,
                    reset: i == 0,
                };
                // SAFETY: texturas deste device, no estado pedido; `run` espera a placa.
                unsafe { made.draw(list, &next) }.unwrap();
            }
        });
        last = outputs.iter().map(|o| gpu.read(o)).collect();
    }
    for (eye, last) in last.iter().enumerate() {
        let [middle, before, after] = [3.5, 3.0, 4.0].map(|t| {
            let whole = moving(t);
            let row = (OUT[0] * 4) as usize;
            let part = eye * row / 2..(eye + 1) * row / 2;
            let sum: f64 = (last.chunks(row).zip(whole.chunks(row)))
                .flat_map(|(a, b)| a[part.clone()].iter().zip(&b[part.clone()]))
                .map(|(a, b)| (f64::from(*a) - f64::from(*b)).powi(2))
                .sum();
            (sum * 2.0 / last.len() as f64).sqrt()
        });
        println!("olho {eye}: longe do meio {middle:.1}, do antes {before:.1}, do novo {after:.1}");
        assert!(middle < before / 3.0 && middle < after / 3.0);
    }
}

/// Tudo o que o DLSS troca ao mudar de tamanho, com a fila atrasada 8 quadros: nada sai com a fila parada, e nada sobra no fim.
/// Com `MB_DLSS_DEPURAR` 1 ou 2, a camada de depuração do Direct3D 12 (2: com a validação na placa) não pode reclamar.
#[test]
#[ignore = "precisa de uma placa RTX e de nvngx_dlss.dll; rode sozinho"]
fn many_sizes_with_a_late_queue() {
    use mb_dlss::eyes::View;
    use mb_dlss::service::{self, Given, Part};
    use mb_dlss::{keep, later, seats::SEATS};
    const LATE: u64 = 8;
    const FRAMES: u64 = 240;

    let level = std::env::var("MB_DLSS_DEPURAR").ok();
    if let Some(level) = &level {
        let mut debug: Option<ID3D12Debug1> = None;
        // SAFETY: antes de criar o device.
        unsafe {
            D3D12GetDebugInterface(&mut debug).unwrap();
            let debug = debug.unwrap();
            debug.EnableDebugLayer();
            debug.SetEnableGPUBasedValidation(level == "2");
        }
    }
    service::configure(vec![folder()], |text| println!("{text}"));
    service::sharpen(0.5);
    let mut gpu = Twelve::new();
    let read = D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
    let write = D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
    let none = D3D12_RESOURCE_FLAG_NONE;
    let color = gpu.texture(OUT, DXGI_FORMAT_R16G16B16A16_FLOAT, none, read);
    let depth = gpu.texture(OUT, DXGI_FORMAT_R32_FLOAT, none, read);
    let motion = gpu.texture(OUT, DXGI_FORMAT_R16G16_FLOAT, none, read);
    let writable = D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
    let output = gpu.texture(OUT, DXGI_FORMAT_R16G16B16A16_FLOAT, writable, write);
    let draw = |list: &ID3D12GraphicsCommandList, input: [u32; 2]| {
        let part = |texture, state, [w, h]: [u32; 2]| Part {
            texture,
            state,
            area: [0, 0, w, h],
        };
        let view = View::default();
        let given = Given {
            list,
            color: part(&color, read, input),
            depth: part(&depth, read, input),
            motion: part(&motion, read, input),
            output: part(&output, write, OUT),
            views: &[view],
            hdr: true,
            depth_reversed: true,
            reset: false,
            noise: Default::default(),
            guides: &[],
        };
        // SAFETY: texturas deste device, vivas até o fim do teste.
        unsafe { service::draw(&given) }
    };
    let inputs = [[1280, 720], [960, 540], [853, 480], [640, 360], [742, 418]];
    keep::watch(&gpu.list).unwrap();
    // A biblioteca abre numa thread.
    let start = std::time::Instant::now();
    while !gpu.run(|list| draw(list, inputs[0])) {
        assert!(start.elapsed().as_secs() < 30, "{}", service::summary());
        std::thread::sleep(std::time::Duration::from_millis(20));
    }
    // Esta lista não é mais do quadro: limpa, não segura nada.
    gpu.run(|_| ());
    let kind = D3D12_COMMAND_LIST_TYPE_DIRECT;
    // SAFETY: device vivo.
    let lists: Vec<(ID3D12CommandAllocator, ID3D12GraphicsCommandList)> = (0..=LATE)
        .map(|_| unsafe {
            let allocator: ID3D12CommandAllocator =
                gpu.device.CreateCommandAllocator(kind).unwrap();
            let list: ID3D12GraphicsCommandList =
                (gpu.device.CreateCommandList(0, kind, &allocator, None)).unwrap();
            list.Close().unwrap();
            (allocator, list)
        })
        .collect();
    // SAFETY: device vivo.
    let [gate, done]: [ID3D12Fence; 2] =
        [(); 2].map(|()| unsafe { gpu.device.CreateFence(0, D3D12_FENCE_FLAG_NONE) }.unwrap());
    let (mut most, mut ours, mut slowest) = (0, 0, std::time::Duration::ZERO);
    let mut stuck = 0;
    for frame in 1..=FRAMES {
        let (allocator, list) = &lists[(frame % (LATE + 1)) as usize];
        let input = if frame > FRAMES - 30 {
            inputs[0]
        } else {
            inputs[(frame % 5) as usize]
        };
        // SAFETY: a placa terminou com esta lista, `LATE` quadros atrás.
        unsafe {
            allocator.Reset().unwrap();
            list.Reset(allocator, None).unwrap();
            let start = std::time::Instant::now();
            ours += u64::from(draw(list, input));
            slowest = slowest.max(start.elapsed());
            list.Close().unwrap();
            gpu.queue.Wait(&gate, frame).unwrap();
            (gpu.queue).ExecuteCommandLists(&[Some(list.cast().unwrap())]);
            gpu.queue.Signal(&done, frame).unwrap();
        }
        if frame == LATE {
            // A fila ainda não andou: cada troca de tamanho está esperando. Conferido no fim: falhar aqui deixaria a placa presa.
            stuck = later::waiting();
        }
        most = most.max(later::waiting());
        if frame > LATE {
            // SAFETY: a fila vai chegar lá.
            unsafe {
                gate.Signal(frame - LATE).unwrap();
                done.SetEventOnCompletion(frame - LATE, HANDLE::default())
                    .unwrap();
            }
        }
    }
    println!(
        "{ours} de {FRAMES} nossos; no máximo {most} esperando, {} no fim; gravar levou até {slowest:?}",
        later::waiting()
    );
    // SAFETY: idem.
    unsafe {
        gate.Signal(FRAMES).unwrap();
        done.SetEventOnCompletion(FRAMES, HANDLE::default())
            .unwrap();
        gpu.device.GetDeviceRemovedReason().unwrap();
    }
    assert!(stuck >= LATE as usize - SEATS, "{stuck}");
    assert_eq!((ours, later::waiting()), (FRAMES, 0));
    if level.is_some() {
        let all: ID3D12InfoQueue = gpu.device.cast().unwrap();
        // SAFETY: cada mensagem é lida para uma memória do tamanho que ela pede, alinhada em 8.
        let bad: Vec<_> = (0..unsafe { all.GetNumStoredMessages() })
            .filter_map(|i| unsafe {
                let mut size = 0;
                all.GetMessage(i, None, &mut size).ok()?;
                let mut room = vec![0u64; size.div_ceil(8)];
                let m = room.as_mut_ptr().cast::<D3D12_MESSAGE>();
                all.GetMessage(i, Some(m), &mut size).ok()?;
                let text = std::slice::from_raw_parts(
                    (*m).pDescription.cast::<u8>(),
                    (*m).DescriptionByteLength,
                );
                let bad = (*m).Severity.0 <= D3D12_MESSAGE_SEVERITY_WARNING.0;
                bad.then(|| ((*m).ID.0, String::from_utf8_lossy(text).into_owned()))
            })
            .collect();
        assert!(
            bad.is_empty(),
            "{} reclamações: {:#?}",
            bad.len(),
            &bad[..bad.len().min(4)]
        );
    }
}

/// O jogo desenha duas vistas em cada quadro, de tamanhos diferentes: um DLSS para cada uma, feito uma vez só.
#[test]
#[ignore = "precisa de uma placa RTX e de nvngx_dlss.dll; rode sozinho"]
fn two_views_in_turns_make_one_dlss_each() {
    use mb_dlss::eyes::View;
    use mb_dlss::service::{self, Given, Part};
    use std::sync::atomic::{AtomicUsize, Ordering::*};
    use std::time::{Duration, Instant};
    static MADE: AtomicUsize = AtomicUsize::new(0);

    service::configure(vec![folder()], |text| {
        MADE.fetch_add(text.contains("imagem(ns)").into(), Relaxed);
    });
    service::sharpen(0.5);
    let mut gpu = Twelve::new();
    let read = D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
    let write = D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
    let none = D3D12_RESOURCE_FLAG_NONE;
    let views = [([1706, 960], [2560, 1440]), ([682, 682], [1024, 1024])].map(|(small, big)| {
        let color = gpu.texture(small, DXGI_FORMAT_R16G16B16A16_FLOAT, none, read);
        let depth = gpu.texture(small, DXGI_FORMAT_R32_FLOAT, none, read);
        let motion = gpu.texture(small, DXGI_FORMAT_R16G16_FLOAT, none, read);
        let writable = D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
        let output = gpu.texture(big, DXGI_FORMAT_R16G16B16A16_FLOAT, writable, write);
        (small, big, color, depth, motion, output)
    });
    let start = Instant::now();
    let (mut pairs, mut slowest) = (0, Duration::ZERO);
    while pairs < 300 {
        gpu.run(|list| {
            for (small, big, color, depth, motion, output) in &views {
                let part = |texture, state, [w, h]: [u32; 2]| Part {
                    texture,
                    state,
                    area: [0, 0, w, h],
                };
                let given = Given {
                    list,
                    color: part(color, read, *small),
                    depth: part(depth, read, *small),
                    motion: part(motion, read, *small),
                    output: part(output, write, *big),
                    views: &[View::default()],
                    hdr: true,
                    depth_reversed: true,
                    reset: false,
                    noise: Default::default(),
                    guides: &[],
                };
                let before = Instant::now();
                // SAFETY: texturas deste device, vivas até o fim do teste, e `run` espera a placa.
                let done = unsafe { service::draw(&given) };
                if pairs > 0 {
                    assert!(done, "{}", service::summary());
                    slowest = slowest.max(before.elapsed());
                }
                pairs += usize::from(done && *small == views[1].0);
            }
        });
        assert!(
            pairs > 0 || start.elapsed().as_secs() < 30,
            "{}",
            service::summary()
        );
    }
    let made = MADE.load(Relaxed);
    println!(
        "{made} feitos em {pairs} pares; depois do primeiro par, gravar levou até {slowest:?}"
    );
    assert_eq!(made, 2);
}

/// Quanto a thread do jogo gasta por quadro, com e sem troca de tamanho, a 60 por segundo. Os números, com `--nocapture`.
#[test]
#[ignore = "mede: precisa de uma placa RTX e de nvngx_dlss.dll; rode sozinho"]
fn what_a_new_size_costs() {
    use mb_dlss::eyes::View;
    use mb_dlss::service::{self, Given, Part};
    use std::time::{Duration, Instant};
    const BIG: [u32; 2] = [2560, 1440];
    const LISTS: u64 = 3;

    service::configure(vec![folder()], |_| ());
    service::sharpen(0.5);
    let gpu = Twelve::new();
    let read = D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
    let write = D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
    let none = D3D12_RESOURCE_FLAG_NONE;
    let color = gpu.texture(BIG, DXGI_FORMAT_R16G16B16A16_FLOAT, none, read);
    let depth = gpu.texture(BIG, DXGI_FORMAT_R32_FLOAT, none, read);
    let motion = gpu.texture(BIG, DXGI_FORMAT_R16G16_FLOAT, none, read);
    let writable = D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
    let output = gpu.texture(BIG, DXGI_FORMAT_R16G16B16A16_FLOAT, writable, write);
    let kind = D3D12_COMMAND_LIST_TYPE_DIRECT;
    // SAFETY: device vivo.
    let lists: Vec<(ID3D12CommandAllocator, ID3D12GraphicsCommandList)> = (0..LISTS)
        .map(|_| unsafe {
            let allocator: ID3D12CommandAllocator =
                gpu.device.CreateCommandAllocator(kind).unwrap();
            let list: ID3D12GraphicsCommandList =
                (gpu.device.CreateCommandList(0, kind, &allocator, None)).unwrap();
            list.Close().unwrap();
            (allocator, list)
        })
        .collect();
    let inputs = [[1706, 960], [1484, 836], [1280, 720], [854, 480]];
    // [sem troca, com troca]
    let mut spent = [Vec::new(), Vec::new()];
    let (mut frame, mut ours) = (0u64, 0u64);
    while ours < 1200 {
        frame += 1;
        let start = Instant::now();
        let (allocator, list) = &lists[(frame % LISTS) as usize];
        // Troca a cada 20 quadros.
        let input = inputs[(ours / 20 % 4) as usize];
        let part = |texture, state, [w, h]: [u32; 2]| Part {
            texture,
            state,
            area: [0, 0, w, h],
        };
        let given = Given {
            list,
            color: part(&color, read, input),
            depth: part(&depth, read, input),
            motion: part(&motion, read, input),
            output: part(&output, write, BIG),
            views: &[View::default()],
            hdr: true,
            depth_reversed: true,
            reset: false,
            noise: Default::default(),
            guides: &[],
        };
        // SAFETY: a placa terminou com esta lista há `LISTS` quadros, e as texturas vivem até o fim.
        unsafe {
            if frame > LISTS {
                (gpu.fence)
                    .SetEventOnCompletion(frame - LISTS, HANDLE::default())
                    .unwrap();
            }
            allocator.Reset().unwrap();
            list.Reset(allocator, None).unwrap();
            let start = Instant::now();
            let done = service::draw(&given);
            let time = start.elapsed();
            list.Close().unwrap();
            (gpu.queue).ExecuteCommandLists(&[Some(list.cast().unwrap())]);
            gpu.queue.Signal(&gpu.fence, frame).unwrap();
            if done {
                spent[usize::from(ours % 20 == 0)].push(time);
                ours += 1;
            }
        }
        assert!(ours > 0 || frame < 3000, "{}", service::summary());
        std::thread::sleep(Duration::from_millis(16).saturating_sub(start.elapsed()));
    }
    for (name, mut all) in ["sem troca", "com troca"].into_iter().zip(spent) {
        all.sort();
        let at = |part: f64| all[(all.len() as f64 * part) as usize];
        let last = all[all.len() - 1];
        println!(
            "{name}: {} quadros, mediana {:?}, 99% {:?}, pior {last:?}",
            all.len(),
            at(0.5),
            at(0.99)
        );
    }
    // SAFETY: a fila vai chegar lá.
    unsafe { gpu.fence.SetEventOnCompletion(frame, HANDLE::default()) }.unwrap();
}

struct Twelve {
    device: ID3D12Device,
    queue: ID3D12CommandQueue,
    allocator: ID3D12CommandAllocator,
    list: ID3D12GraphicsCommandList,
    fence: ID3D12Fence,
    value: u64,
}

impl Twelve {
    fn new() -> Self {
        // SAFETY: criação comum; cada objeto é conferido.
        unsafe {
            // A mais rápida: a primeira da lista é a do monitor, e pode não ter o DLSS.
            let factory: IDXGIFactory6 = CreateDXGIFactory1().unwrap();
            let best = DXGI_GPU_PREFERENCE_HIGH_PERFORMANCE;
            let adapter: IDXGIAdapter1 = factory.EnumAdapterByGpuPreference(0, best).unwrap();
            let name = adapter.GetDesc1().unwrap().Description;
            println!(
                "placa: {}",
                String::from_utf16_lossy(&name).trim_end_matches('\0')
            );
            let mut device: Option<ID3D12Device> = None;
            D3D12CreateDevice(&adapter, D3D_FEATURE_LEVEL_12_0, &mut device).unwrap();
            let device = device.unwrap();
            let kind = D3D12_COMMAND_LIST_TYPE_DIRECT;
            let allocator: ID3D12CommandAllocator = device.CreateCommandAllocator(kind).unwrap();
            let list: ID3D12GraphicsCommandList =
                device.CreateCommandList(0, kind, &allocator, None).unwrap();
            list.Close().unwrap();
            Self {
                queue: device
                    .CreateCommandQueue(&D3D12_COMMAND_QUEUE_DESC {
                        Type: kind,
                        ..Default::default()
                    })
                    .unwrap(),
                fence: device.CreateFence(0, D3D12_FENCE_FLAG_NONE).unwrap(),
                device,
                allocator,
                list,
                value: 0,
            }
        }
    }

    /// Grava, envia e espera.
    fn run<T>(&mut self, record: impl FnOnce(&ID3D12GraphicsCommandList) -> T) -> T {
        self.value += 1;
        // SAFETY: a placa terminou tudo o que veio antes.
        unsafe {
            self.allocator.Reset().unwrap();
            self.list.Reset(&self.allocator, None).unwrap();
            let out = record(&self.list);
            self.list.Close().unwrap();
            self.queue
                .ExecuteCommandLists(&[Some(self.list.cast().unwrap())]);
            self.queue.Signal(&self.fence, self.value).unwrap();
            // Sem evento, espera até chegar ao valor.
            self.fence
                .SetEventOnCompletion(self.value, HANDLE::default())
                .unwrap();
            out
        }
    }

    fn resource(
        &self,
        heap: D3D12_HEAP_TYPE,
        desc: &D3D12_RESOURCE_DESC,
        state: D3D12_RESOURCE_STATES,
    ) -> ID3D12Resource {
        let heap = D3D12_HEAP_PROPERTIES {
            Type: heap,
            ..Default::default()
        };
        let mut out = None;
        // SAFETY: descrição completa e saída válida.
        unsafe {
            (self.device)
                .CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, desc, state, None, &mut out)
                .unwrap();
        }
        out.unwrap()
    }

    fn texture(
        &self,
        size: [u32; 2],
        format: DXGI_FORMAT,
        flags: D3D12_RESOURCE_FLAGS,
        state: D3D12_RESOURCE_STATES,
    ) -> ID3D12Resource {
        let desc = D3D12_RESOURCE_DESC {
            Dimension: D3D12_RESOURCE_DIMENSION_TEXTURE2D,
            Width: size[0].into(),
            Height: size[1],
            DepthOrArraySize: 1,
            MipLevels: 1,
            Format: format,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            Flags: flags,
            ..Default::default()
        };
        self.resource(D3D12_HEAP_TYPE_DEFAULT, &desc, state)
    }

    /// Uma área de memória em que as linhas de uma textura cabem, e o tamanho de cada linha. Quatro bytes por ponto.
    fn lines(&self, size: [u32; 2], heap: D3D12_HEAP_TYPE) -> (ID3D12Resource, u32) {
        let pitch = (size[0] * 4).next_multiple_of(D3D12_TEXTURE_DATA_PITCH_ALIGNMENT);
        let desc = D3D12_RESOURCE_DESC {
            Dimension: D3D12_RESOURCE_DIMENSION_BUFFER,
            Width: u64::from(pitch * size[1]),
            Height: 1,
            DepthOrArraySize: 1,
            MipLevels: 1,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            Layout: D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
            ..Default::default()
        };
        let state = if heap == D3D12_HEAP_TYPE_UPLOAD {
            D3D12_RESOURCE_STATE_GENERIC_READ
        } else {
            D3D12_RESOURCE_STATE_COPY_DEST
        };
        (self.resource(heap, &desc, state), pitch)
    }

    fn upload(
        &mut self,
        size: [u32; 2],
        format: DXGI_FORMAT,
        data: &[u8],
        state: D3D12_RESOURCE_STATES,
    ) -> ID3D12Resource {
        let to = self.texture(
            size,
            format,
            D3D12_RESOURCE_FLAG_NONE,
            D3D12_RESOURCE_STATE_COPY_DEST,
        );
        let (from, pitch) = self.lines(size, D3D12_HEAP_TYPE_UPLOAD);
        let line = size[0] as usize * 4;
        // SAFETY: a área tem `pitch` bytes por linha, e `data` tem todas as linhas.
        unsafe {
            let mut map = std::ptr::null_mut();
            from.Map(0, None, Some(&mut map)).unwrap();
            for (y, l) in data.chunks_exact(line).enumerate() {
                let at = map.cast::<u8>().add(y * pitch as usize);
                std::ptr::copy_nonoverlapping(l.as_ptr(), at, line);
            }
            from.Unmap(0, None);
        }
        self.run(|list| {
            copy(
                list,
                &place(&to, None),
                &place(&from, Some((size, format, pitch))),
            );
            turn(list, &to, D3D12_RESOURCE_STATE_COPY_DEST, state);
        });
        to
    }

    fn read(&mut self, from: &ID3D12Resource) -> Vec<u8> {
        let (to, pitch) = self.lines(OUT, D3D12_HEAP_TYPE_READBACK);
        let (written, source) = (
            D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
            D3D12_RESOURCE_STATE_COPY_SOURCE,
        );
        self.run(|list| {
            turn(list, from, written, source);
            let lines = Some((OUT, DXGI_FORMAT_R8G8B8A8_UNORM, pitch));
            copy(list, &place(&to, lines), &place(from, None));
            turn(list, from, source, written);
        });
        // SAFETY: a placa terminou, e a leitura fica dentro de cada linha.
        unsafe {
            let mut map = std::ptr::null_mut();
            to.Map(0, None, Some(&mut map)).unwrap();
            let line = |y: u32| map.cast::<u8>().add((y * pitch) as usize);
            (0..OUT[1])
                .flat_map(|y| std::slice::from_raw_parts(line(y), OUT[0] as usize * 4).to_vec())
                .collect()
        }
    }
}

/// Uma textura inteira ou, com `lines`, uma área de memória com as linhas dela. Quem a cria a mantém viva.
fn place(
    r: &ID3D12Resource,
    lines: Option<([u32; 2], DXGI_FORMAT, u32)>,
) -> D3D12_TEXTURE_COPY_LOCATION {
    // SAFETY: só um empréstimo, sem mudar a contagem: `ManuallyDrop` não solta.
    let borrowed = unsafe { std::mem::transmute_copy(r) };
    match lines {
        None => D3D12_TEXTURE_COPY_LOCATION {
            pResource: borrowed,
            Type: D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX,
            Anonymous: D3D12_TEXTURE_COPY_LOCATION_0 {
                SubresourceIndex: 0,
            },
        },
        Some((size, format, pitch)) => D3D12_TEXTURE_COPY_LOCATION {
            pResource: borrowed,
            Type: D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT,
            Anonymous: D3D12_TEXTURE_COPY_LOCATION_0 {
                PlacedFootprint: D3D12_PLACED_SUBRESOURCE_FOOTPRINT {
                    Offset: 0,
                    Footprint: D3D12_SUBRESOURCE_FOOTPRINT {
                        Format: format,
                        Width: size[0],
                        Height: size[1],
                        Depth: 1,
                        RowPitch: pitch,
                    },
                },
            },
        },
    }
}

fn copy(
    list: &ID3D12GraphicsCommandList,
    to: &D3D12_TEXTURE_COPY_LOCATION,
    from: &D3D12_TEXTURE_COPY_LOCATION,
) {
    // SAFETY: lista aberta; os dois lugares têm o mesmo tamanho.
    unsafe { list.CopyTextureRegion(to, 0, 0, 0, from, None) }
}

fn turn(
    list: &ID3D12GraphicsCommandList,
    r: &ID3D12Resource,
    from: D3D12_RESOURCE_STATES,
    to: D3D12_RESOURCE_STATES,
) {
    let barrier = D3D12_RESOURCE_BARRIER {
        Type: D3D12_RESOURCE_BARRIER_TYPE_TRANSITION,
        Flags: D3D12_RESOURCE_BARRIER_FLAG_NONE,
        Anonymous: D3D12_RESOURCE_BARRIER_0 {
            Transition: std::mem::ManuallyDrop::new(D3D12_RESOURCE_TRANSITION_BARRIER {
                // SAFETY: como em `place`.
                pResource: unsafe { std::mem::transmute_copy(r) },
                Subresource: 0,
                StateBefore: from,
                StateAfter: to,
            }),
        },
    };
    // SAFETY: lista aberta, e a textura está em `from`.
    unsafe { list.ResourceBarrier(&[barrier]) }
}
