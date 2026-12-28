//! O caminho inteiro numa placa de verdade (ou por software, com `MB_VR_WARP=1`), com um Streamline falso: o "DLSS" dele copia
//! a entrada para a saída, e anota o que recebeu.

use super::*;
use crate::gpu_de_teste::{Gpu, transicao};
use windows::Win32::Graphics::Dxgi::Common::*;

const INTEIRA: (u32, u32) = (256, 96);
const JOGO: u32 = 7;
const QUADRO: usize = 0x500;

#[derive(Default)]
struct Falso {
    tags: Vec<(u32, u32, Resource, [u32; 4])>,
    constantes: Vec<(u32, Constants)>,
    ray: Vec<(u32, RayOptions)>,
    avaliou: Vec<u32>,
    recusar: bool,
}

// SAFETY: um teste só, numa thread.
unsafe impl Send for Falso {}

static FALSO: Mutex<Falso> = Mutex::new(Falso {
    tags: Vec::new(),
    constantes: Vec::new(),
    ray: Vec::new(),
    avaliou: Vec::new(),
    recusar: false,
});

unsafe extern "system-unwind" fn set_tag(
    v: *const c_void,
    tags: *const c_void,
    n: u32,
    _: *mut c_void,
) -> i32 {
    // SAFETY: chamado só por este módulo.
    unsafe {
        let v = value(v).unwrap();
        for t in std::slice::from_raw_parts(tags.cast::<Tag>(), n as usize) {
            lock(&FALSO).tags.push((v, t.buffer, *t.resource, t.extent));
        }
    }
    OK
}

unsafe extern "C" fn set_constants(c: *const Constants, _: *const c_void, v: *const c_void) -> i32 {
    // SAFETY: idem.
    lock(&FALSO)
        .constantes
        .push(unsafe { (value(v).unwrap(), *c) });
    OK
}

unsafe extern "C" fn set_ray(v: *const c_void, o: *const c_void) -> i32 {
    // SAFETY: idem.
    lock(&FALSO)
        .ray
        .push(unsafe { (value(v).unwrap(), *o.cast()) });
    OK
}

unsafe extern "system-unwind" fn avaliar(
    _: u32,
    _: *const c_void,
    inputs: *const *const c_void,
    _: u32,
    commands: *mut c_void,
) -> i32 {
    let mut falso = lock(&FALSO);
    if falso.recusar {
        return 5;
    }
    // SAFETY: idem; a lista está aberta.
    unsafe {
        let v = value(*inputs).unwrap();
        falso.avaliou.push(v);
        let achar = |tipo| {
            let (.., r, area) = falso
                .tags
                .iter()
                .rev()
                .find(|t| (t.0, t.1) == (v, tipo))
                .unwrap();
            let t = ID3D12Resource::from_raw_borrowed(&r.native)
                .unwrap()
                .clone();
            (t, D3D12_RESOURCE_STATES(r.state as i32), *area)
        };
        let ((de, estado, a), (para, estado_b, b)) = (achar(INPUT_COLOR), achar(OUTPUT_COLOR));
        assert_eq!(estado_b, WRITE, "a saída chega pronta para escrever");
        let list = ID3D12GraphicsCommandList::from_raw_borrowed(&commands).unwrap();
        copies::run(
            list,
            &[Job {
                from: de,
                from_state: estado,
                to: para,
                to_state: estado_b,
                area: Some([a[1], a[0], a[2], a[3]]),
                at: [b[1], b[0]],
            }],
        );
    }
    OK
}

fn textura(gpu: &Gpu, formato: DXGI_FORMAT, uso: D3D12_RESOURCE_FLAGS) -> ID3D12Resource {
    gpu.textura(INTEIRA, formato, uso, D3D12_RESOURCE_STATE_COMMON, None)
        .unwrap()
}

/// Pinta metades diferentes: 0,25 no vermelho à esquerda e 0,75 à direita, com listras.
fn pintar(gpu: &mut Gpu, t: &ID3D12Resource) {
    let alvo = gpu.descritores(D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1).unwrap();
    // SAFETY: recursos vivos até `esperar`.
    unsafe {
        let alvo = alvo.GetCPUDescriptorHandleForHeapStart();
        gpu.device.CreateRenderTargetView(t, None, alvo);
        gpu.enviar(|l| {
            transicao(
                l,
                t,
                D3D12_RESOURCE_STATE_COMMON,
                D3D12_RESOURCE_STATE_RENDER_TARGET,
            );
            for i in 0..8 {
                let faixa = windows::Win32::Foundation::RECT {
                    left: i * 32,
                    top: 0,
                    right: i * 32 + 32,
                    bottom: INTEIRA.1 as i32,
                };
                let cor = [if i < 4 { 0.25 } else { 0.75 }, i as f32 / 8.0, 0.0, 1.0];
                l.ClearRenderTargetView(alvo, &cor, Some(&[faixa]));
            }
            transicao(l, t, D3D12_RESOURCE_STATE_RENDER_TARGET, READ);
        })
        .unwrap();
    }
    gpu.esperar().unwrap();
}

#[test]
fn cada_olho_com_a_vista_dele_e_a_imagem_inteira_no_lugar() {
    let depurar = std::env::var_os("MB_VR_DEPURAR").is_some();
    let mut gpu = Gpu::nova(None, depurar).unwrap();
    let _ = crate::camera::FAKE.set(set_constants as *const () as usize);
    SET_RAY.put(set_ray as *const () as usize);
    let nada = D3D12_RESOURCE_FLAG_NONE;
    let cor = textura(
        &gpu,
        DXGI_FORMAT_R8G8B8A8_UNORM,
        D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET,
    );
    let saida = textura(
        &gpu,
        DXGI_FORMAT_R8G8B8A8_UNORM,
        D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS,
    );
    let fundo = textura(
        &gpu,
        DXGI_FORMAT_R32_TYPELESS,
        D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL,
    );
    let vetores = textura(&gpu, DXGI_FORMAT_R16G16_FLOAT, nada);
    pintar(&mut gpu, &cor);
    gpu.enviar(|l| {
        transicao(l, &saida, D3D12_RESOURCE_STATE_COMMON, WRITE);
        transicao(
            l,
            &fundo,
            D3D12_RESOURCE_STATE_COMMON,
            D3D12_RESOURCE_STATE_DEPTH_WRITE,
        );
        transicao(l, &vetores, D3D12_RESOURCE_STATE_COMMON, READ);
    })
    .unwrap();

    let (constantes, opcoes) = math::tests::game();
    let lentes = [
        Lens {
            aside: -0.03,
            tangents: [-1.3, 0.9, 1.1, -1.2],
        },
        Lens {
            aside: 0.03,
            tangents: [-0.9, 1.3, 1.1, -1.2],
        },
    ];
    // SAFETY: só números e ponteiros: zero é válido.
    let mut vista: Viewport = unsafe { std::mem::zeroed() };
    vista.value = JOGO;
    let vista = (&raw const vista).cast::<c_void>();
    let recursos = [
        (INPUT_COLOR, &cor, READ),
        (OUTPUT_COLOR, &saida, WRITE),
        (0, &fundo, D3D12_RESOURCE_STATE_DEPTH_WRITE),
        (1, &vetores, READ),
    ]
    .map(|(tipo, t, estado)| {
        // SAFETY: idem.
        let mut r: Resource = unsafe { std::mem::zeroed() };
        (r.native, r.state) = (t.as_raw(), estado.0 as u32);
        (tipo, r)
    });

    // Um quadro do jogo. `None` = ele mesmo tem de avaliar.
    let quadro = |gpu: &mut Gpu, escala: f32| {
        let mut c = constantes;
        c.motion_scale = [escala, 1.0];
        let frame = QUADRO as *const c_void;
        let mut feito = None;
        gpu.enviar(|l| {
            let tags = recursos.each_ref().map(|(tipo, r)| {
                // SAFETY: idem.
                let mut t: Tag = unsafe { std::mem::zeroed() };
                (t.resource, t.buffer) = (r, *tipo);
                t
            });
            // SAFETY: estruturas vivas até o fim da chamada.
            unsafe {
                assert!(on_constants((&raw const c).cast(), frame, vista).is_none());
                note_tags(vista, tags.as_ptr().cast(), 4, l.as_raw());
                let entradas = [vista];
                feito = evaluate(
                    RAY_RECONSTRUCTION,
                    frame,
                    entradas.as_ptr(),
                    1,
                    l.as_raw(),
                    (avaliar, set_tag),
                );
            }
        })
        .unwrap();
        gpu.esperar().unwrap();
        feito
    };

    set_eyes(Some(lentes));
    USED.store(true, SeqCst);
    assert_eq!(quadro(&mut gpu, 0.5), None, "desligado");
    ON.store(true, SeqCst);
    {
        let state = &mut *lock(&STATE);
        state.ray[0] = Some((JOGO, opcoes));
    }
    assert_eq!(quadro(&mut gpu, 0.5), None, "as cópias ainda não existem");
    assert_eq!(quadro(&mut gpu, 1.0), None, "uma imagem só não é dividida");
    let faltam = lock(&STATE).copies.take_wanted().make().unwrap();
    lock(&STATE).copies.put(faltam);
    assert!(
        lock(&FALSO).avaliou.is_empty(),
        "nada foi feito pela metade"
    );

    for i in 0..3 {
        assert_eq!(quadro(&mut gpu, 0.5), Some(OK), "{}", lock(&STATE).why);
        let mut f = lock(&FALSO);
        let vistas = OURS[1];
        assert_eq!(f.avaliou, vistas);
        let c: Vec<_> = f.constantes.iter().map(|(_, c)| c.flags[RESET]).collect();
        assert_eq!(
            c,
            [u8::from(i == 0); 2],
            "só o primeiro quadro esquece o passado"
        );
        assert!(
            f.constantes
                .iter()
                .all(|(_, c)| c.motion_scale == [1.0, 1.0])
        );
        assert!(
            f.ray
                .iter()
                .all(|(_, o)| o.output == [INTEIRA.0 / 2, INTEIRA.1])
        );
        for (v, tipo, _, area) in f
            .tags
            .iter()
            .filter(|t| t.1 != OUTPUT_COLOR || t.0 == vistas[1])
        {
            assert_eq!(*area, [0, 0, INTEIRA.0 / 2, INTEIRA.1], "{v:#x} {tipo}");
        }
        (f.avaliou, f.constantes, f.ray, f.tags) = Default::default();
    }

    let ler = |gpu: &mut Gpu, t: &ID3D12Resource, de| {
        let alvo = D3D12_RESOURCE_STATE_COPY_SOURCE;
        gpu.enviar(|l| transicao(l, t, de, D3D12_RESOURCE_STATE_COMMON))
            .unwrap();
        gpu.enviar(|l| transicao(l, t, D3D12_RESOURCE_STATE_COMMON, alvo))
            .unwrap();
        let _ = alvo;
        gpu.enviar(|l| transicao(l, t, alvo, D3D12_RESOURCE_STATE_RENDER_TARGET))
            .unwrap();
        gpu.ler(t, false).unwrap()
    };
    // A saída não serve de alvo de desenho: passa por outra.
    let vista_final = textura(
        &gpu,
        DXGI_FORMAT_R8G8B8A8_UNORM,
        D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET,
    );
    gpu.enviar(|l| {
        // SAFETY: texturas vivas; lista aberta.
        unsafe {
            copies::run(
                l,
                &[Job {
                    from: saida.clone(),
                    from_state: WRITE,
                    to: vista_final.clone(),
                    to_state: D3D12_RESOURCE_STATE_COPY_DEST,
                    area: None,
                    at: [0, 0],
                }],
            );
        }
    })
    .unwrap();
    let certa = ler(&mut gpu, &cor, READ);
    gpu.enviar(|l| transicao(l, &cor, D3D12_RESOURCE_STATE_RENDER_TARGET, READ))
        .unwrap();
    let feita = ler(&mut gpu, &vista_final, D3D12_RESOURCE_STATE_COPY_DEST);
    assert!(certa == feita, "os dois olhos juntos são a imagem do jogo");

    lock(&FALSO).recusar = true;
    for _ in 0..FAILURES {
        assert_eq!(quadro(&mut gpu, 0.5), None);
    }
    assert!(!is_on(), "três erros seguidos desligam");
    gpu.esperar().unwrap();
    let avisos = gpu.avisos();
    assert!(avisos.is_empty(), "{avisos:#?}");
}
