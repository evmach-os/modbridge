//! A tela virtual inteira, com um jogo D3D12 de mentira de um lado e um runtime OpenXR falso do outro.
//!
//! `MB_VR_PNG=<pasta>` grava o que o headset recebeu. `-- --nocapture` mostra o log.
#![cfg(windows)]

mod apoio;
mod entrega;
#[path = "../../../mb-vr/examples/vr-teste/gpu.rs"]
#[allow(dead_code)]
mod gpu;
mod hud;
mod jogo;
mod parada;
mod queda;
#[path = "../../../mb-vr/tests/openxr_c/runtime.rs"]
#[allow(dead_code)]
mod runtime;
mod steam;

use std::ffi::c_void;
use std::sync::Arc;
use std::sync::atomic::{AtomicU64, AtomicUsize, Ordering::*};
use std::time::{Duration, Instant};

use apoio::{Mesa, Seguindo, ate, prazo};
use jogo::{CORES, Cena, Jogo, PQ, Pedido, ROTEIRO, Video};
use mb_loader::hooks::{InlineHook, VtableHook};
use mb_vr::hands::HANDS;
use mb_vr::head::{EYES, FOLLOWING, SLOT};
use mb_vr::math::{Fov, Pose, Quat, Vec3};
use mb_vr::{Eye, View, VrError};
use mb_vr_d3d12::config::StereoMode;
use mb_vr_d3d12::stereo::{Depth, Overlay, Place, Shot};
use mb_vr_d3d12::{Active, Command, Status, Vr, hooks};
use openxr::sys::SessionState;
use runtime::{CABECA, MAOS, avisar, estado};
use windows::Win32::Graphics::Direct3D12::{D3D12_RESOURCE_STATE_COMMON, ID3D12Device};
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Dxgi::*;
use windows::core::{HRESULT, IUnknown_Vtbl, Interface};

const LIGADO: &str = "enabled = true\n";
const DESLIGADO: &str = "enabled = false\n";
/// [`CORES`] como o headset deve receber: a mesma imagem.
const CORES_8: [[u8; 3]; 4] = [[255, 0, 0], [0, 255, 0], [0, 0, 255], [128, 64, 191]];

/// Referências ao device do jogo. Dentro de um quadro o número oscila: vale o menor de alguns, com o jogo já estável.
fn referencias(jogo: &Jogo) -> u32 {
    jogo.andar(10);
    let raw = jogo.device.as_raw();
    let ler = |_| {
        std::thread::sleep(Duration::from_millis(1));
        // SAFETY: objeto COM vivo; soma e tira uma referência.
        unsafe {
            let t = *raw.cast::<*const IUnknown_Vtbl>();
            ((*t).AddRef)(raw);
            ((*t).Release)(raw)
        }
    };
    (0..20).map(ler).min().unwrap()
}

/// Uma swapchain qualquer do D3D12 e a tabela dela, com a posição do `Present`.
fn outra_swapchain(d: &ID3D12Device) -> IDXGISwapChain1 {
    use windows::Win32::Graphics::Direct3D12::*;
    // SAFETY: criação comum, sem janela.
    unsafe {
        let fila: ID3D12CommandQueue = d
            .CreateCommandQueue(&D3D12_COMMAND_QUEUE_DESC::default())
            .unwrap();
        let f: IDXGIFactory2 = CreateDXGIFactory2(DXGI_CREATE_FACTORY_FLAGS(0)).unwrap();
        let desc = DXGI_SWAP_CHAIN_DESC1 {
            Width: 32,
            Height: 32,
            Format: DXGI_FORMAT_R8G8B8A8_UNORM,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            BufferUsage: DXGI_USAGE_RENDER_TARGET_OUTPUT,
            BufferCount: 2,
            SwapEffect: DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL,
            ..Default::default()
        };
        f.CreateSwapChainForComposition(&fila, &desc, None::<&IDXGIOutput>)
            .unwrap()
    }
}

const PRESENT: usize = 8;

fn tabela(s: &IDXGISwapChain1) -> Vec<usize> {
    // SAFETY: a tabela do `IDXGISwapChain4` tem 41 funções.
    unsafe { std::slice::from_raw_parts(*s.as_raw().cast::<*const usize>(), 41) }.to_vec()
}

#[test]
fn desligado_nao_toca_em_nada() {
    let mesa = Mesa::nova("desligado");
    let jogo = Jogo::abrir(Video::default());
    let exemplo = outra_swapchain(&jogo.device);
    let antes = tabela(&exemplo);
    let refs = referencias(&jogo);
    let vr = mesa.iniciar();
    for texto in [
        None,
        Some(DESLIGADO),
        Some("isto não é toml"),
        Some("enabled = \"true\""),
    ] {
        texto.into_iter().for_each(|t| mesa.configurar(t));
        std::thread::sleep(Duration::from_millis(60));
        assert_eq!(vr.status(), Status::Off);
        assert_eq!(
            mesa.conexoes.load(SeqCst),
            0,
            "o OpenXR não pode ser tocado"
        );
        assert_eq!(tabela(&exemplo), antes);
        // A menos pode: são sobras do teste anterior, no mesmo device.
        let agora = referencias(&jogo);
        assert!(agora <= refs, "{refs} antes, {agora} depois");
    }
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}

#[test]
fn entrando_depois_da_swapchain() {
    let mut mesa = Mesa::nova("depois");
    let jogo = Jogo::abrir(Video::default());
    let refs = referencias(&jogo);
    let exemplo = outra_swapchain(&jogo.device);
    let antes = tabela(&exemplo);
    drop(exemplo);
    mesa.configurar(LIGADO);
    let vr = mesa.iniciar();
    mesa.mostrando(&vr, &jogo);
    assert!(mesa.disse("fila achada na swapchain"));
    let foto = mesa.foto();
    foto.gravar("1-depois.png");
    foto.conferir((640, 360), CORES_8, 0);
    // Tela plana, na proporção do jogo, 2,4 m à frente da cabeça.
    let (w, h, _) = estado().quad.unwrap();
    assert!((w - 3.2).abs() < 1e-4 && (h - 1.8).abs() < 1e-4);
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
    assert_eq!(
        tabela(&outra_swapchain(&jogo.device)),
        antes,
        "a tabela do DXGI voltou ao original"
    );
    // Uma a mais é a da primeira vez no processo: ver `liga_e_desliga_50_vezes`.
    ate("o device sem referências nossas", || {
        referencias(&jogo) <= refs + 1
    });
}

#[test]
fn fechar_o_jogo_encerra_o_vr() {
    let mesa = Mesa::nova("fechar");
    let jogo = Jogo::abrir(Video::default());
    mesa.configurar(LIGADO);
    let vr = mesa.iniciar();
    mesa.mostrando(&vr, &jogo);
    drop(jogo);
    ate("o VR encerrar com a janela", || vr.status() == Status::Off);
    assert!(mesa.disse("a janela do jogo fechou"));
    // Não volta sozinho enquanto o processo termina.
    std::thread::sleep(std::time::Duration::from_millis(300));
    assert_eq!(vr.status(), Status::Off);
    drop(vr);
}

#[test]
fn entrando_antes_da_swapchain() {
    let mut mesa = Mesa::nova("antes");
    mesa.configurar(LIGADO);
    let vr = mesa.iniciar();
    ate("os ganchos", || hooks::installed() > 0);
    let video = Video {
        formato: DXGI_FORMAT_B8G8R8A8_UNORM,
        ..Default::default()
    };
    let jogo = Jogo::abrir(video);
    mesa.mostrando(&vr, &jogo);
    assert!(mesa.disse("fila vista na criação"));
    let foto = mesa.foto();
    foto.gravar("2-antes-bgra.png");
    foto.conferir((640, 360), CORES_8, 0);
    // O jogo fecha com o VR ligado.
    drop(jogo);
    drop(vr);
    mesa.conferir_limpo();
}

#[test]
fn mudar_resolucao_e_recriar_a_swapchain() {
    let mut mesa = Mesa::nova("resolucao");
    let jogo = Jogo::abrir(Video::default());
    mesa.configurar(LIGADO);
    let vr = mesa.iniciar();
    mesa.mostrando(&vr, &jogo);
    for i in 0..12u32 {
        let v = Video {
            tamanho: (320 + 64 * (i % 5), 200 + 40 * (i % 7)),
            cena: std::array::from_fn(|n| CORES[(n + i as usize) % 4]),
            ..Default::default()
        };
        jogo.pedir(match i % 3 {
            0 => Pedido::Mudar(v),
            1 => Pedido::Mudar1(v),
            _ => Pedido::Recriar(v),
        });
        if i % 4 == 0 {
            continue; // trocas seguidas, sem dar tempo ao headset
        }
        mesa.mostrando(&vr, &jogo);
        let foto = mesa.foto();
        let cores = std::array::from_fn(|n| CORES_8[(n + i as usize) % 4]);
        foto.gravar(&format!("3-resolucao-{i}.png"));
        foto.conferir(v.tamanho, cores, 0);
    }
    assert_eq!(
        mesa.conexoes.load(SeqCst),
        1,
        "a sessão não pode reabrir por causa disso"
    );
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}

/// Nits → valor PQ (SMPTE ST 2084), escrito à parte do shader.
fn pq(nits: f64) -> f32 {
    let y = (nits / 10000.0).powf(2610.0 / 16384.0);
    let v = (3424.0 / 4096.0 + 2413.0 / 128.0 * y) / (1.0 + 2392.0 / 128.0 * y);
    v.powf(2523.0 / 32.0) as f32
}

#[test]
fn hdr_e_10_bits_chegam_com_a_cor_certa() {
    let mut mesa = Mesa::nova("hdr");
    let jogo = Jogo::abrir(Video::default());
    mesa.configurar(LIGADO);
    let vr = mesa.iniciar();
    mesa.mostrando(&vr, &jogo);
    // Vermelho puro do sRGB, a 100 nits, nas cores do BT.2020 (Rec. ITU-R BT.2087).
    let vermelho = [0.627404, 0.069097, 0.016391].map(|c| pq(c * 100.0));
    // O branco do headset é 200 nits: 100 → metade da luz (188 em sRGB), 20 → um décimo (89), 10.000 → 255.
    let hdr = [[188; 3], [188, 0, 0], [89; 3], [255; 3]];
    let r10 = DXGI_FORMAT_R10G10B10A2_UNORM;
    let casos = [
        (
            "4-hdr10.png",
            r10,
            Some(PQ),
            [[pq(100.0); 3], vermelho, [pq(20.0); 3], [pq(10000.0); 3]],
            hdr,
        ),
        (
            "5-scrgb.png",
            DXGI_FORMAT_R16G16B16A16_FLOAT,
            Some(DXGI_COLOR_SPACE_RGB_FULL_G10_NONE_P709),
            [[1.25; 3], [1.25, 0.0, 0.0], [0.25; 3], [125.0; 3]],
            hdr,
        ),
        (
            "6-sdr-10-bits.png",
            r10,
            Some(DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709),
            CORES,
            CORES_8,
        ),
    ];
    for (nome, formato, cor, cena, certo) in casos {
        jogo.pedir(Pedido::Mudar(Video {
            formato,
            cor,
            cena,
            ..Default::default()
        }));
        mesa.mostrando(&vr, &jogo);
        let foto = mesa.foto();
        foto.gravar(nome);
        foto.conferir((640, 360), certo, 0);
    }
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}

#[test]
fn liga_e_desliga_50_vezes() {
    let mut mesa = Mesa::nova("50");
    let jogo = Jogo::abrir(Video::default());
    let mut refs = referencias(&jogo);
    let vr = mesa.iniciar();
    let mut piores = 0;
    for ciclo in 0..50 {
        mesa.configurar(LIGADO);
        ate("a imagem no headset", || vr.status() == Status::Showing);
        // Em alguns ciclos o jogo muda de resolução bem na hora de desligar.
        if ciclo % 5 == 4 {
            let tamanho = (640 - 8 * ciclo, 360);
            jogo.pedir(Pedido::Mudar(Video {
                tamanho,
                ..Default::default()
            }));
        }
        if ciclo == 49 {
            jogo.pedir(Pedido::Mudar(Video::default()));
            mesa.mostrando(&vr, &jogo);
            mesa.foto().conferir((640, 360), CORES_8, 0);
        }
        mesa.configurar(DESLIGADO);
        ate("desligar", || vr.status() == Status::Off);
        mesa.conferir_limpo();
        if ciclo == 0 {
            // Num processo novo, a primeira vez deixa uma referência, e só ela: daí em diante a conta não pode subir.
            let depois = referencias(&jogo);
            assert!(depois <= refs + 1, "{refs} antes, {depois} depois");
            refs = depois;
        }
        piores = piores.max(jogo.pior.swap(0, SeqCst));
    }
    println!(
        "maior intervalo entre quadros do jogo nos 50 ciclos: {:.1} ms",
        piores as f64 / 1000.0
    );
    assert_eq!(mesa.conexoes.load(SeqCst), 50);
    ate("o device sem referências nossas", || {
        referencias(&jogo) <= refs
    });
    jogo.conferir();
}

#[test]
fn sem_runtime_ou_em_outra_placa_o_jogo_segue() {
    let mesa = Mesa::nova("sem-runtime");
    let jogo = Jogo::abrir(Video::default());
    mesa.configurar(LIGADO);
    let vr = mesa.iniciar_com(|| Err(VrError::RuntimeMissing("teste".into())));
    ate("desistir", || matches!(vr.status(), Status::Failed(_)));
    std::thread::sleep(Duration::from_millis(200));
    assert_eq!(mesa.conexoes.load(SeqCst), 1, "não insiste sozinho");
    assert!(mesa.disse("nenhum runtime OpenXR ativo"));
    mesa.conferir_limpo();
    drop(vr);

    runtime::zerar((1, 2));
    let vr = mesa.iniciar();
    ate("desistir", || matches!(vr.status(), Status::Failed(_)));
    assert!(mesa.disse("outra placa de vídeo"));
    mesa.conferir_limpo();
    // Desligar e ligar tenta de novo.
    mesa.configurar(DESLIGADO);
    ate("desligar", || vr.status() == Status::Off);
    // SAFETY: device vivo.
    let luid = unsafe { jogo.device.GetAdapterLuid() };
    runtime::zerar((luid.LowPart, luid.HighPart));
    // Com a validação na placa o teste demora, e um botão preso viraria o pedido de sair.
    estado().soltos = true;
    mesa.configurar(LIGADO);
    mesa.mostrando(&vr, &jogo);
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}

#[test]
fn sem_headset_espera_por_ele() {
    let mesa = Mesa::nova("sem-headset");
    let jogo = Jogo::abrir(Video::default());
    estado().sem_headset = true;
    mesa.configurar(LIGADO);
    let vr = mesa.iniciar();
    ate("esperar", || matches!(vr.status(), Status::Waiting(_)));
    ate("tentar de novo", || mesa.conexoes.load(SeqCst) > 5);
    assert_eq!(hooks::installed(), 0, "sem headset o jogo não é tocado");
    let avisos = mesa
        .linhas
        .lock()
        .unwrap()
        .iter()
        .filter(|l| l.contains("não encontrou o headset"))
        .count();
    assert_eq!(avisos, 1, "o mesmo aviso não se repete no log");
    estado().sem_headset = false;
    mesa.mostrando(&vr, &jogo);
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}

#[test]
fn headset_fora_da_cabeca_dormindo_e_travado() {
    let mut mesa = Mesa::nova("dormindo");
    let jogo = Jogo::abrir(Video::default());
    mesa.configurar(LIGADO);
    let vr = mesa.iniciar();
    mesa.mostrando(&vr, &jogo);

    // Fora da cabeça: a sessão continua, sem camadas e sem cópias.
    estado().sem_render = true;
    ate("parar de mostrar", || vr.status() == Status::Asleep);
    jogo.andar(20);
    estado().sem_render = false;
    mesa.mostrando(&vr, &jogo);

    // Sem foco (menu do headset aberto): continua mostrando.
    avisar(SessionState::VISIBLE);
    mesa.mostrando(&vr, &jogo);

    // Dormindo: o runtime encerra a sessão e depois a recomeça.
    avisar(SessionState::STOPPING);
    ate("dormir", || vr.status() == Status::Asleep);
    jogo.andar(20);
    avisar(SessionState::READY);
    mesa.mostrando(&vr, &jogo);
    mesa.foto().conferir((640, 360), CORES_8, 0);

    // Jogo parado (carregamento): a última imagem continua, na taxa do headset.
    jogo.pedir(Pedido::Pausar(true));
    let q = estado().quadros_com_camada;
    ate("a tela continuar", || estado().quadros_com_camada > q + 20);
    jogo.pedir(Pedido::Pausar(false));

    // Runtime travado no `xrWaitFrame`: o jogo não sente, e desligar tira os ganchos na hora.
    estado().espera_presa = true;
    std::thread::sleep(Duration::from_millis(50));
    jogo.pior.store(0, SeqCst);
    jogo.andar(100);
    let pior = jogo.pior.load(SeqCst);
    println!(
        "com o runtime travado, maior intervalo do jogo: {:.1} ms",
        pior as f64 / 1000.0
    );
    assert!(pior < 250_000, "{pior} us");
    mesa.configurar(DESLIGADO);
    ate("tirar os ganchos", || hooks::installed() == 0);
    ate("desistir da sessão", || vr.status() == Status::Off);
    assert!(mesa.disse("o runtime não respondeu"));
    // Ligar com a sessão antiga ainda presa não abre outra.
    mesa.configurar(LIGADO);
    ate("avisar", || mesa.disse("ainda não encerrou"));
    assert_eq!(mesa.conexoes.load(SeqCst), 1);
    estado().espera_presa = false;
    mesa.mostrando(&vr, &jogo);
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}

#[test]
fn sessao_perdida_volta_e_saida_pelo_headset_nao() {
    let mesa = Mesa::nova("perdida");
    let jogo = Jogo::abrir(Video::default());
    mesa.configurar(LIGADO);
    let vr = mesa.iniciar();
    mesa.mostrando(&vr, &jogo);
    estado().perder_sessao = true;
    ate("perceber", || matches!(vr.status(), Status::Waiting(_)));
    estado().perder_sessao = false;
    mesa.mostrando(&vr, &jogo);
    assert!(mesa.conexoes.load(SeqCst) >= 2);
    avisar(SessionState::EXITING);
    ate("sair", || matches!(vr.status(), Status::Failed(_)));
    assert!(mesa.disse("encerrada pelo headset"));
    assert_eq!(hooks::installed(), 0);
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}

#[test]
fn tela_muda_com_o_arquivo_e_recentraliza() {
    let mut mesa = Mesa::nova("tela");
    estado().cilindro = true;
    let jogo = Jogo::abrir(Video::default());
    mesa.configurar("enabled = true\n[screen]\nwidth = 2\ndistance = 3\nheight = 0.5\n");
    let vr = mesa.iniciar();
    mesa.mostrando(&vr, &jogo);
    // A cabeça do runtime falso fica em (1; 1,5; 2), virada 0,8 rad para a esquerda.
    let cabeca = Pose::new(Vec3::new(1.0, 1.5, 2.0), Quat::from_yaw(0.8));
    let onde = |z| (cabeca * Pose::new(Vec3::new(0.0, 0.5, z), Quat::IDENTITY)).position;
    let perto = |p: Vec3| {
        estado()
            .pose_da_camada
            .is_some_and(|q| q.position.distance(p) < 1e-3)
    };
    assert!(perto(onde(-3.0)), "{:?}", estado().pose_da_camada);

    // Curva: o centro do cilindro fica atrás da cabeça, e o meio da tela na mesma distância.
    mesa.configurar("enabled = true\n[screen]\nwidth = 2\ndistance = 3\nheight = 0.5\ncurvature = 0.5\nrecenter = 1\n");
    ate("a tela curva", || estado().curva.is_some());
    let (raio, angulo, proporcao) = estado().curva.unwrap();
    assert!((raio - 6.0).abs() < 1e-4 && (angulo - 1.0 / 3.0).abs() < 1e-4);
    assert!((proporcao - 640.0 / 360.0).abs() < 1e-4);
    ate("a tela no lugar", || perto(onde(3.0)));

    // Imagem maior que o limite é reduzida na mesma proporção.
    mesa.configurar("enabled = true\n[image]\nmax_width = 640\n");
    jogo.pedir(Pedido::Mudar(Video {
        tamanho: (1280, 720),
        ..Default::default()
    }));
    ate("a imagem menor", || {
        runtime::ultima_imagem().is_some_and(|(_, t)| t == (640, 360))
    });
    mesa.mostrando(&vr, &jogo);
    let foto = mesa.foto();
    foto.gravar("7-reduzida.png");
    foto.conferir((640, 360), CORES_8, 1);
    assert_eq!(mesa.conexoes.load(SeqCst), 1);
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}

#[test]
fn a_pergunta_aparece_por_cima_e_se_responde_sozinha() {
    let mut mesa = Mesa::nova("pergunta");
    let jogo = Jogo::abrir(Video::default());
    mesa.configurar("enabled = true\nmode = \"screen\"\n");
    let vr = mesa.iniciar();
    let (disse, ouvi) = std::sync::mpsc::channel();
    vr.offer(Some(mb_vr_d3d12::Offer {
        title: "Continuando do último save".into(),
        text: "A entra agora. B escolhe outro.".into(),
        wait: Duration::from_secs(3),
        answer: Arc::new(move |sim| disse.send(sim).unwrap()),
    }));
    mesa.mostrando(&vr, &jogo);
    ate("a pergunta", || estado().por_cima.is_some());
    // Diante da cabeça, que no runtime falso fica em (1; 1,5; 2), virada 0,8 rad.
    let cabeca = Pose::new(Vec3::new(1.0, 1.5, 2.0), Quat::from_yaw(0.8));
    let (largura, altura, pose) = estado().por_cima.unwrap();
    let certo = (cabeca * Pose::new(Vec3::new(0.0, -0.06, -1.25), Quat::IDENTITY)).position;
    assert!(pose.position.distance(certo) < 1e-3, "{pose:?}");
    let foto = mesa.por_cima();
    foto.gravar("painel-pergunta.png");
    let (w, h) = foto.tamanho;
    assert!((largura / altura - w as f32 / h as f32).abs() < 1e-3);
    // A cor sai do desenho até o headset sem mudar.
    assert_eq!(foto.ponto(w - 10, 20), [0x1c, 0x1f, 0x24]);
    let sim = ouvi.recv_timeout(prazo(10)).unwrap();
    assert!(sim, "o silêncio aceita");
    ate("a pergunta sair", || estado().por_cima.is_none());
    assert!(ouvi.try_recv().is_err(), "uma resposta só");
    // Retirada antes da hora, não responde nada.
    let (disse, ouvi) = std::sync::mpsc::channel();
    vr.offer(Some(mb_vr_d3d12::Offer {
        title: "Outra".into(),
        text: String::new(),
        wait: Duration::from_secs(60),
        answer: Arc::new(move |sim| disse.send(sim).unwrap()),
    }));
    ate("a outra", || estado().por_cima.is_some());
    vr.offer(None);
    ate("a outra sair", || estado().por_cima.is_none());
    assert!(ouvi.try_recv().is_err());
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}

#[test]
fn o_painel_pede_e_o_arquivo_guarda() {
    let mesa = Mesa::nova("conforto");
    let jogo = Jogo::abrir(Video::default());
    mesa.configurar("enabled = true # meu\n");
    let vr = mesa.iniciar();
    mesa.mostrando(&vr, &jogo);
    let texto = || std::fs::read_to_string(&mesa.arquivo).unwrap_or_default();
    // Pelo menu, com o F8, na mesma folha que os controles abrem.
    use mb_menu::{Key, View};
    let anda = |rotulo: &str| {
        for _ in 0..20 {
            if let Some(View::Rows { rows, selected, .. }) = mb_menu::in_headset()
                && rows[selected].label == rotulo
            {
                return;
            }
            mb_menu::press(Key::Down);
        }
        panic!("sem {rotulo}: {:?}", mb_menu::in_headset());
    };
    mb_menu::toggle_by_hand();
    for (rotulo, tecla) in [
        ("Conforto em VR", Key::Enter),
        ("Giro", Key::Right),
        ("Posição", Key::Enter),
    ] {
        anda(rotulo);
        mb_menu::press(tecla);
    }
    mb_menu::close();
    ate("o arquivo novo", || {
        texto().contains("posture = \"seated\"")
    });
    assert!(texto().starts_with("enabled = true # meu\n[comfort]\n"));
    assert!(texto().contains("turn_step = 30\n"));
    // Gravar não liga nem desliga nada. Sair vale até alguém pedir de novo.
    vr.command(Command::Enter);
    mesa.mostrando(&vr, &jogo);
    vr.command(Command::Leave);
    ate("sair", || vr.status() == Status::Off);
    vr.command(Command::Leave);
    jogo.andar(10);
    assert_eq!(vr.status(), Status::Off);
    mesa.configurar(&(texto() + "[start]\nenter = 1\n"));
    mesa.mostrando(&vr, &jogo);
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}

#[test]
fn espera_o_jogo_abrir() {
    let mesa = Mesa::nova("abertura");
    let jogo = Jogo::abrir(Video::default());
    mesa.abriu.store(false, SeqCst);
    mesa.configurar("enabled = true\n");
    let vr = mesa.iniciar();
    jogo.andar(30);
    std::thread::sleep(Duration::from_millis(100));
    assert_eq!(vr.status(), Status::Off);
    assert_eq!(mesa.conexoes.load(SeqCst), 0, "nem procura o headset");
    mesa.abriu.store(true, SeqCst);
    mesa.mostrando(&vr, &jogo);
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}

#[test]
fn so_no_monitor_espera_a_partida() {
    let mesa = Mesa::nova("partida");
    let jogo = Jogo::abrir(Video::default());
    mesa.configurar("enabled = true\n[start]\nmenu = \"monitor\"\n");
    let vr = mesa.iniciar();
    jogo.andar(30);
    std::thread::sleep(Duration::from_millis(100));
    assert_eq!(vr.status(), Status::Off);
    assert_eq!(mesa.conexoes.load(SeqCst), 0, "nem procura o headset");
    mesa.na_partida.store(true, SeqCst);
    mesa.mostrando(&vr, &jogo);
    // Voltar ao menu não tira o headset.
    mesa.na_partida.store(false, SeqCst);
    jogo.andar(10);
    assert_eq!(vr.status(), Status::Showing);
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}

/// O F8 segurado: do monitor para o VR e de volta, com o jogo aberto. Sem headset, o motivo, e o monitor segue.
#[test]
fn segurar_o_f8_troca_nos_dois_sentidos() {
    let mesa = Mesa::nova("troca");
    let jogo = Jogo::abrir(Video::default());
    let antes = "enabled = false # meu\n";
    mesa.configurar(antes);
    let vr = mesa.iniciar();
    for _ in 0..2 {
        vr.command(Command::Swap);
        mesa.mostrando(&vr, &jogo);
        vr.command(Command::Swap);
        ate("voltar ao monitor", || vr.status() == Status::Off);
        jogo.andar(20);
    }
    estado().sem_headset = true;
    vr.command(Command::Swap);
    let disse = || mesa.na_tela.lock().unwrap().clone();
    ate("desistir", || {
        disse().iter().any(|l| l.starts_with("Sem VR: "))
    });
    ate("seguir no monitor", || vr.status() == Status::Off);
    jogo.andar(20);
    // O arquivo continua dizendo como o jogo abre.
    assert_eq!(std::fs::read_to_string(&mesa.arquivo).unwrap(), antes);
    estado().sem_headset = false;
    vr.command(Command::Swap);
    mesa.mostrando(&vr, &jogo);
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}

#[test]
fn atalhos_ligam_trocam_e_desligam() {
    let mesa = Mesa::nova("atalhos");
    let jogo = Jogo::abrir(Video::default());
    let vr = mesa.iniciar();
    let avisos = || mesa.avisos.lock().unwrap().clone();
    vr.command(Command::Recenter);
    vr.command(Command::Screen);
    mesa.mostrando(&vr, &jogo);
    ate("o aviso da tela", || avisos() == [Active::Screen]);
    // Trocar não reabre a sessão nem pisca, com a câmera seguindo a cabeça só no VR.
    let vazios = mesa.vazios();
    for _ in 0..3 {
        vr.command(Command::Vr);
        ate("os dois olhos", || {
            FOLLOWING.publish(Some(1.0));
            estado().olhos.is_some()
        });
        vr.command(Command::Screen);
        FOLLOWING.publish(None);
        ate("a tela", || estado().olhos.is_none());
    }
    ate("os avisos em ordem", || {
        avisos().len() % 2 == 1 && avisos().last() == Some(&Active::Screen)
    });
    mesa.avisos.lock().unwrap().truncate(1);
    vr.command(Command::Vr);
    ate("o aviso do VR", || avisos() == [Active::Screen, Active::Vr]);
    assert_eq!(mesa.vazios(), vazios, "piscou");
    assert_eq!(mesa.conexoes.load(SeqCst), 1);
    vr.command(Command::Vr);
    ate("desligar", || vr.status() == Status::Off);
    ate("o aviso de desligado", || {
        avisos() == [Active::Screen, Active::Vr, Active::Off]
    });
    assert_eq!(hooks::installed(), 0);
    // O arquivo também manda, e o atalho desliga o que ele ligou.
    mesa.configurar("enabled = true\nmode = \"screen\"\n");
    mesa.mostrando(&vr, &jogo);
    vr.command(Command::Screen);
    ate("desligar de novo", || vr.status() == Status::Off);
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}

/// A origem da sessão é a cabeça falsa, parada em (1, 1.5, 2) e virada 0,8 rad.
fn origem() -> Pose {
    Pose::new(Vec3::new(1.0, 1.5, 2.0), Quat::from_yaw(0.8))
}

#[track_caller]
fn conferir_vista(tem: View, certa: View) {
    let frente = |p: Pose| {
        (
            p.rotation.rotate(Vec3::FORWARD),
            p.rotation.rotate(Vec3::UP),
        )
    };
    let (a, b) = (frente(tem.pose), frente(certa.pose));
    assert!(
        tem.pose.position.distance(certa.pose.position) < 1e-4
            && a.0.distance(b.0) < 1e-4
            && a.1.distance(b.1) < 1e-4,
        "{:?}, esperada {:?}",
        tem.pose,
        certa.pose
    );
    let lados = |f: Fov| [f.left, f.right, f.up, f.down];
    for (a, b) in lados(tem.fov).into_iter().zip(lados(certa.fov)) {
        assert!(
            (a - b).abs() < 1e-5,
            "{:?}, esperado {:?}",
            tem.fov,
            certa.fov
        );
    }
}

/// O jogo desenha uma imagem por olho, uma em cada `Present`.
#[test]
fn cada_olho_recebe_a_imagem_dele() {
    const ESQUERDA: Cena = [[1.0, 0.0, 0.0], [0.0, 1.0, 0.0], [0.0, 0.0, 1.0], [1.0; 3]];
    const DIREITA: Cena = [[0.0, 1.0, 1.0], [1.0, 0.0, 1.0], [1.0, 1.0, 0.0], [0.0; 3]];
    const ESQUERDA_8: [[u8; 3]; 4] = [[255, 0, 0], [0, 255, 0], [0, 0, 255], [255; 3]];
    const DIREITA_8: [[u8; 3]; 4] = [[0, 255, 255], [255, 0, 255], [255, 255, 0], [0; 3]];
    // Câmeras diferentes em tudo, e tortas: nada pode ser trocado, corrigido nem arredondado no caminho.
    let vistas = |x: f32| {
        let pose = |lado: f32| {
            Pose::new(
                Vec3::new(x + lado * 0.03, 0.05, -0.2),
                Quat::from_yaw(0.4) * Quat::from_axis_angle(Vec3::RIGHT, 0.2 + lado * 0.01),
            )
        };
        let fov = |left, right| Fov {
            left,
            right,
            up: 0.7,
            down: -0.9,
        };
        [
            View {
                pose: pose(-1.0),
                fov: fov(-0.9, 0.6),
            },
            View {
                pose: pose(1.0),
                fov: fov(-0.65, 0.95),
            },
        ]
    };
    let metade = |pair, eye: Eye, vistas: [View; 2]| Shot::Half {
        pair,
        eye,
        view: vistas[eye.index()],
    };
    let par = move |n: u64| {
        // A ordem dos olhos também muda.
        let eye = Eye::BOTH[((n + n / 2) % 2) as usize];
        let cena = [ESQUERDA, DIREITA][eye.index()];
        (Some(metade(n / 2, eye, vistas(0.1))), cena)
    };
    let certa = |x: f32, i: usize| {
        let v = vistas(x)[i];
        View {
            pose: origem() * v.pose,
            ..v
        }
    };

    let mut mesa = Mesa::nova("olhos");
    mesa.configurar("enabled = true\n[stereo]\nmode = \"full\"\n");
    let jogo = Jogo::abrir(Video::default());
    *ROTEIRO.lock().unwrap() = Some(Box::new(par));
    let vr = mesa.iniciar();
    mesa.mostrando(&vr, &jogo);
    let dois = || {
        let e = estado();
        e.olhos.filter(|o| o[0].fov.left != o[1].fov.left)
    };
    let seguir = || FOLLOWING.publish(Some(1.0));
    ate("uma imagem por olho", || {
        seguir();
        dois().is_some()
    });
    let vazios = mesa.vazios();
    for i in 0..2 {
        conferir_vista(dois().unwrap()[i], certa(0.1, i));
    }
    seguir();
    let [esquerda, direita] = mesa.olhos();
    esquerda.gravar("8-esquerda.png");
    direita.gravar("8-direita.png");
    // O tamanho sugerido pelo headset é 320x352, menor que a imagem do jogo.
    esquerda.conferir((320, 352), ESQUERDA_8, 2);
    direita.conferir((320, 352), DIREITA_8, 2);

    // Só chega um olho, de um lugar novo: fica o par anterior, e a captura não entope.
    *ROTEIRO.lock().unwrap() = Some(Box::new(move |n| {
        (Some(metade(1000 + n, Eye::Left, vistas(5.0))), CORES)
    }));
    for _ in 0..20 {
        jogo.andar(2);
        seguir();
        for i in 0..2 {
            conferir_vista(dois().unwrap()[i], certa(0.1, i));
        }
    }
    let [esquerda, direita] = mesa.olhos();
    esquerda.conferir((320, 352), ESQUERDA_8, 2);
    direita.conferir((320, 352), DIREITA_8, 2);
    // Os pares voltam, de outro lugar.
    *ROTEIRO.lock().unwrap() = Some(Box::new(move |n| {
        let eye = Eye::BOTH[(n % 2) as usize];
        (Some(metade(5000 + n / 2, eye, vistas(0.3))), CORES)
    }));
    ate("o par novo", || {
        seguir();
        let o = dois().unwrap();
        o[0].pose.position.distance(certa(0.3, 0).pose.position) < 1e-4
    });
    conferir_vista(dois().unwrap()[1], certa(0.3, 1));

    // Metade da resolução, com o jogo aberto.
    mesa.configurar("enabled = true\n[stereo]\nmode = \"full\"\nscale = 0.5\n");
    ate("os olhos menores", || {
        seguir();
        (0..2).all(|i| runtime::imagem_do_olho(i).is_some_and(|(_, t)| t == (160, 176)))
    });
    // Uma cena do jogo: a tela parada, e os olhos de volta depois.
    for _ in 0..3 {
        FOLLOWING.publish(None);
        ate("a tela", || estado().olhos.is_none());
        ate("os olhos", || {
            seguir();
            dois().is_some()
        });
    }
    // Sem o segundo olho, a mesma imagem nos dois.
    mesa.configurar("enabled = true\n");
    ate("o modo mono", || {
        seguir();
        dois().is_none() && estado().olhos.is_some()
    });
    let mono = estado().olhos.unwrap();
    for v in mono {
        conferir_vista(v, certa(0.3, 0));
    }
    assert_eq!(mesa.vazios(), vazios, "piscou");
    assert_eq!(mesa.conexoes.load(SeqCst), 1);
    assert!(mesa.disse("uma imagem por olho: 640x360 do jogo, 320x352 no headset"));
    // Os dois olhos lado a lado na mesma imagem.
    *ROTEIRO.lock().unwrap() = Some(Box::new(move |_| {
        (Some(Shot::Both { views: vistas(0.7) }), ESQUERDA)
    }));
    mesa.configurar("enabled = true\n[stereo]\nmode = \"full\"\n");
    ate("os dois lados", || {
        seguir();
        dois().is_some_and(|o| o[0].pose.position.distance(certa(0.7, 0).pose.position) < 1e-4)
    });
    for i in 0..2 {
        conferir_vista(dois().unwrap()[i], certa(0.7, i));
    }
    seguir();
    let [esquerda, direita] = mesa.olhos();
    let [a, b, c, d] = ESQUERDA_8;
    esquerda.conferir((320, 352), [a, a, c, c], 2);
    direita.conferir((320, 352), [b, b, d, d], 2);
    *ROTEIRO.lock().unwrap() = Some(Box::new(par));
    // Desligar com pares a caminho.
    mesa.configurar("enabled = true\n[stereo]\nmode = \"full\"\n");
    ate("os pares de novo", || {
        seguir();
        dois().is_some()
    });
    drop(vr);
    FOLLOWING.publish(None);
    assert_eq!(EYES.read(), None);
    jogo.conferir();
    mesa.conferir_limpo();
}

/// Com o jogo parado, a imagem dele continua acompanhando a cabeça, nos dois olhos.
#[test]
fn entre_as_imagens_do_jogo_os_olhos_andam() {
    let mut mesa = Mesa::nova("entre");
    mesa.configurar("enabled = true\n[stereo]\nmode = \"full\"\n");
    let jogo = Jogo::abrir(Video::default());
    // Tudo a 1 m.
    *mesa.profundidade.lock().unwrap() = Some(Depth {
        texture: jogo::profundidade(&jogo.device, (300, 200), 0.02),
        state: D3D12_RESOURCE_STATE_COMMON,
        near: 0.02,
        far: None,
        reversed: true,
        area: [0, 0, 280, 190],
        hands: None,
        camera: None,
        motion: None,
    });
    let lente = Fov {
        left: -0.8,
        right: 0.7,
        up: 0.7,
        down: -0.7,
    };
    *ROTEIRO.lock().unwrap() = Some(Box::new(move |_| {
        let views = EYES.read().map(|e| {
            e.views.map(|v| View {
                pose: v.pose,
                fov: lente,
            })
        });
        (views.map(|views| Shot::Both { views }), CORES)
    }));
    let vr = mesa.iniciar();
    mesa.mostrando(&vr, &jogo);
    let _seguindo = Seguindo::novo(1.0);
    let olhos = || {
        estado()
            .olhos
            .filter(|o| o[0].pose.position != o[1].pose.position)
    };
    ate("os dois olhos", || olhos().is_some());
    jogo.andar(20);
    ate("os dois olhos de novo", || olhos().is_some());
    let antes = olhos().unwrap();
    let subir = |y: f32| {
        *CABECA.lock().unwrap() = Some(Pose::new(Vec3::new(1.0, y, 2.0), Quat::from_yaw(0.8)))
    };
    let andou = || {
        let o = olhos().unwrap();
        [0, 1].map(|i| o[i].pose.position.y - antes[i].pose.position.y)
    };
    let parar = |sim| {
        jogo.pedir(Pedido::Pausar(sim));
        for _ in 0..8 {
            olhos();
            std::thread::sleep(Duration::from_millis(10));
        }
    };
    // Desligado, a imagem fica onde foi feita.
    parar(true);
    subir(1.6);
    std::thread::sleep(Duration::from_millis(80));
    assert_eq!(andou(), [0.0; 2]);
    subir(1.5);
    parar(false);
    mesa.mais.store(true, SeqCst);
    mesa.configurar("enabled = true\n[stereo]\nmode = \"full\"\n[frames]\nratio = \"1:1\"\n");
    jogo.andar(6);
    ate("a imagem guardada", || {
        andou().iter().all(|a| a.abs() < 1e-4)
    });
    parar(true);
    // O jogo não mostra mais nada, e a cabeça sobe 10 cm.
    subir(1.6);
    ate("os olhos subiram", || {
        andou().iter().all(|a| (a - 0.1).abs() < 1e-4)
    });
    for _ in 0..10 {
        olhos();
        std::thread::sleep(Duration::from_millis(10));
    }
    let fotos = mesa.olhos();
    let [a, b, c, d] = CORES_8;
    for (foto, [cima, baixo]) in fotos.iter().zip([[a, c], [b, d]]) {
        foto.gravar("entre.png");
        let (w, h) = foto.tamanho;
        // A divisa estava no meio; vista 10 cm mais do alto, desce.
        let divisa = (h as f32 * (0.5 + 0.1 / (2.0 * 0.7f32.tan()))) as u32;
        for x in [3, w / 2, w - 4] {
            let certos = [
                (h / 4, cima),
                (divisa - 4, cima),
                (divisa + 4, baixo),
                (h - 4, baixo),
            ];
            for (y, certa) in certos {
                let p = foto.ponto(x, y);
                let ok = p.iter().zip(certa).all(|(a, b)| a.abs_diff(b) <= 2);
                assert!(
                    ok,
                    "({x}, {y}): {p:?}, esperado {certa:?}, divisa em {divisa}"
                );
            }
        }
    }
    // O HUD que já veio no lugar não anda com a reprojeção: o olho esquerdo vê a metade dele, o direito a outra.
    subir(1.5);
    parar(false);
    let branca = [[1.0; 4], [0.0; 4]];
    *mesa.camada.lock().unwrap() = Some(Overlay {
        texture: jogo::camada(&jogo.device, branca),
        place: Place::Image,
        wrist: None,
    });
    for _ in 0..20 {
        jogo.andar(2);
        olhos();
    }
    parar(true);
    subir(1.6);
    ate("os olhos subiram de novo", || {
        andou().iter().all(|a| (a - 0.1).abs() < 1e-4)
    });
    for _ in 0..10 {
        olhos();
        std::thread::sleep(Duration::from_millis(10));
    }
    let [esquerda, direita] = mesa.olhos();
    let (w, h) = esquerda.tamanho;
    for (x, y) in [(3, 3), (w - 4, h - 4), (w / 2, h / 2)] {
        assert_eq!(esquerda.ponto(x, y), [255; 3]);
        assert_ne!(direita.ponto(x, y), [255; 3]);
    }
    *mesa.camada.lock().unwrap() = None;
    // O jogo volta a andar.
    subir(1.5);
    parar(false);
    for _ in 0..20 {
        jogo.andar(2);
        olhos();
    }
    let voltou = olhos().unwrap();
    assert!(voltou[0].pose.position.distance(antes[0].pose.position) < 1e-4);
    drop(vr);
    FOLLOWING.publish(None);
    *CABECA.lock().unwrap() = None;
    *mesa.profundidade.lock().unwrap() = None;
    jogo.conferir();
    mesa.conferir_limpo();
}

/// O jogo recebe os olhos do headset, e o pedido do modo de 3D.
#[test]
fn o_jogo_recebe_os_olhos_e_o_modo_de_3d() {
    let mesa = Mesa::nova("modos");
    *mesa.recusa.lock().unwrap() = Some(StereoMode::Depth);
    mesa.configurar("enabled = true\nmode = \"screen\"\n[stereo]\nmode = \"full\"\n");
    let jogo = Jogo::abrir(Video::default());
    let vr = mesa.iniciar();
    mesa.mostrando(&vr, &jogo);
    let modos = || mesa.modos.lock().unwrap().clone();
    assert!(modos().is_empty(), "na tela não há 3D");
    let olhos = EYES.read().unwrap();
    assert_eq!(olhos.main, Eye::Right);
    for (i, lado) in [-0.032, 0.032].into_iter().enumerate() {
        let cabeca = origem() * Pose::new(Vec3::new(lado, 0.0, 0.0), Quat::IDENTITY);
        let v = olhos.views[i];
        conferir_vista(
            View {
                pose: origem() * v.pose,
                ..v
            },
            View {
                pose: cabeca,
                fov: mb_vr::fake::quest3_fov(i == 0),
            },
        );
    }
    use StereoMode::*;
    vr.command(Command::Vr);
    ate("o modo do arquivo", || modos() == [Full]);
    mesa.configurar(
        "enabled = true\nmode = \"screen\"\n[stereo]\nmode = \"depth\"\nmain_eye = \"left\"\n",
    );
    ate("voltar para mono", || modos() == [Full, Depth, Mono]);
    assert!(mesa.disse("o modo de 3D \"depth\" não está disponível agora"));
    ate("o olho principal", || {
        EYES.read().is_some_and(|o| o.main == Eye::Left)
    });
    mesa.configurar("enabled = true\nmode = \"screen\"\n[stereo]\nmode = \"full\"\n");
    ate("o modo de novo", || modos()[3..] == [Full]);
    vr.command(Command::Screen);
    ate("sem 3D na tela", || modos()[3..] == [Full, Mono]);
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}

/// Nem o arquivo nem o atalho ligam um modo desligado por segurança: o jogo nunca o recebe, e a tela diz o porquê.
#[test]
fn modo_travado_cai_no_padrao_com_aviso() {
    use StereoMode::*;
    let mut mesa = Mesa::nova("travado");
    mesa.padrao = Full;
    *mesa.travado.lock().unwrap() = Some(Depth);
    mesa.configurar("enabled = true\n[stereo]\nmode = \"depth\"\n");
    let jogo = Jogo::abrir(Video::default());
    let vr = mesa.iniciar();
    mesa.mostrando(&vr, &jogo);
    let modos = || mesa.modos.lock().unwrap().clone();
    let avisos = || {
        let tela = mesa.na_tela.lock().unwrap();
        tela.iter()
            .filter(|t| *t == "Modo Desempenho desligado por segurança")
            .count()
    };
    ate("o padrão no lugar", || modos() == [Full]);
    ate("o aviso do arquivo", || avisos() == 1);
    vr.command(Command::Stereo);
    ate("o aviso do atalho", || avisos() == 2);
    jogo.andar(6);
    assert_eq!((modos(), avisos()), (vec![Full], 2));
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}

/// Depois de um vazamento o VR sai, avisa e não volta sozinho: senão seria um por quadro.
#[test]
fn um_vazamento_desliga_o_vr_ate_a_pessoa_ligar() {
    let mesa = Mesa::nova("vazou");
    mesa.configurar(LIGADO);
    let jogo = Jogo::abrir(Video::default());
    let vr = mesa.iniciar();
    mesa.mostrando(&vr, &jogo);
    let sessoes = mesa.conexoes.load(SeqCst);
    mb_vr::openxr::LEAKED.store(true, SeqCst);
    ate("desligar", || matches!(vr.status(), Status::Failed(_)));
    assert!(mesa.disse("a placa de vídeo demorou demais"));
    assert_eq!(mesa.na_tela.lock().unwrap().len(), 1);
    std::thread::sleep(Duration::from_millis(300));
    assert_eq!(mesa.conexoes.load(SeqCst), sessoes, "voltou sozinho");
    assert_eq!(hooks::installed(), 0);
    vr.command(Command::Screen);
    mesa.mostrando(&vr, &jogo);
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}

/// Sem nada no arquivo vale o modo do jogo; F8 + D troca, e o arquivo volta a mandar quando muda.
#[test]
fn modo_de_3d_padrao_e_atalho() {
    use StereoMode::*;
    let mut mesa = Mesa::nova("atalho-3d");
    mesa.padrao = Full;
    let jogo = Jogo::abrir(Video::default());
    let vr = mesa.iniciar();
    let modos = || mesa.modos.lock().unwrap().clone();
    vr.command(Command::Screen);
    mesa.mostrando(&vr, &jogo);
    vr.command(Command::Stereo);
    ate("a recusa", || mesa.disse("só vale com o VR ligado"));
    assert!(modos().is_empty());
    vr.command(Command::Vr);
    ate("o padrão do jogo", || modos() == [Full]);
    vr.command(Command::Stereo);
    ate("desempenho", || modos() == [Full, Depth]);
    // Um arquivo que não fala do 3D não desfaz a escolha.
    mesa.configurar("[screen]\nwidth = 3\n");
    vr.command(Command::Stereo);
    ate("qualidade", || modos() == [Full, Depth, Full]);
    mesa.configurar("[stereo]\nmode = \"mono\"\n");
    ate("o arquivo vence", || modos() == [Full, Depth, Full, Mono]);
    vr.command(Command::Stereo);
    ate("o atalho vence", || modos()[4..] == [Full]);
    // O jogo recusa: a mesma imagem nos dois olhos, e o atalho ainda sai dela.
    *mesa.recusa.lock().unwrap() = Some(Depth);
    vr.command(Command::Stereo);
    ate("voltar para mono", || modos()[4..] == [Full, Depth, Mono]);
    assert!(mesa.disse("o modo de 3D \"depth\" não está disponível agora"));
    vr.command(Command::Stereo);
    ate("qualidade de novo", || modos()[7..] == [Full]);
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}

/// O jogo desenha só o olho principal, diante de uma parede: o outro olho é a mesma imagem, deslocada na medida certa.
#[test]
fn o_outro_olho_sai_da_profundidade() {
    let mut mesa = Mesa::nova("desempenho");
    mesa.configurar("[stereo]\nmode = \"depth\"\nmain_eye = \"right\"\n");
    let jogo = Jogo::abrir(Video::default());
    // 45° para cada lado: a imagem tem 2 m de largura a 1 m. A 32 cm, 6,4 cm entre os olhos são 10% dela.
    let lente = Fov {
        left: -std::f32::consts::FRAC_PI_4,
        right: std::f32::consts::FRAC_PI_4,
        up: 0.7,
        down: -0.7,
    };
    *mesa.profundidade.lock().unwrap() = Some(Depth {
        texture: jogo::profundidade(&jogo.device, (300, 200), 0.02 / 0.32),
        state: D3D12_RESOURCE_STATE_COMMON,
        near: 0.02,
        far: None,
        reversed: true,
        area: [0, 0, 280, 190],
        hands: None,
        camera: None,
        motion: None,
    });
    *ROTEIRO.lock().unwrap() = Some(Box::new(move |_| {
        let shot = EYES.read().map(|e| {
            let views = [-0.032, 0.032].map(|x| View {
                pose: Pose::new(Vec3::new(x, 0.1, 0.0), Quat::from_yaw(0.3)),
                fov: lente,
            });
            let image = views[e.main.index()];
            // Os olhos ficam de lado em relação à cabeça, para onde ela estiver virada.
            let ao_lado = |x: f32| image.pose * Pose::new(Vec3::new(x, 0.0, 0.0), Quat::IDENTITY);
            let outro = if e.main == Eye::Right { -0.064 } else { 0.064 };
            let mut views = [image; 2];
            views[1 - e.main.index()].pose = ao_lado(outro);
            Shot::One {
                main: e.main,
                image,
                views,
            }
        });
        (shot, CORES)
    }));
    let vr = mesa.iniciar();
    vr.command(Command::Vr);
    mesa.mostrando(&vr, &jogo);
    let seguir = || FOLLOWING.publish(Some(1.0));
    let separados = || {
        estado()
            .olhos
            .is_some_and(|o| (o[0].pose.position.distance(o[1].pose.position) - 0.064).abs() < 1e-4)
    };
    ate("os dois olhos", || {
        seguir();
        separados()
    });
    // A divisa no meio da imagem original (160 de 320) aparece 32 pontos ao lado na outra.
    let conferir = |mesa: &mut Mesa, main: Eye| {
        // Alguns quadros depois da troca.
        for _ in 0..10 {
            seguir();
            jogo.andar(2);
        }
        let fotos = mesa.olhos();
        fotos[0].gravar(&format!("desempenho-{main:?}-esquerda.png"));
        fotos[1].gravar(&format!("desempenho-{main:?}-direita.png"));
        for (i, foto) in fotos.iter().enumerate() {
            let divisa = match (i == main.index(), main) {
                (true, _) => 160,
                (false, Eye::Right) => 192,
                (false, Eye::Left) => 128,
            };
            assert_eq!(foto.tamanho, (320, 352));
            for y in [40, 300] {
                let linha = &CORES_8[if y < 176 { 0..2 } else { 2..4 }];
                // A lente daqui não abre como a do jogo: nos últimos 32 pontos do outro olho não há imagem, e a parede, que
                // está ao alcance do braço, some no escuro antes deles.
                let sem_imagem = match divisa {
                    192 => Some(4),
                    128 => Some(315),
                    _ => None,
                };
                if let Some(x) = sem_imagem {
                    assert_eq!(foto.ponto(x, y), [0; 3], "{main:?}, olho {i}, ({x}, {y})");
                }
                let (primeiro, ultimo) = match divisa {
                    192 => (52, 315),
                    128 => (4, 267),
                    _ => (4, 315),
                };
                for (x, certa) in [(primeiro, 0), (divisa - 4, 0), (divisa + 4, 1), (ultimo, 1)] {
                    let p = foto.ponto(x, y);
                    let ok = p.iter().zip(linha[certa]).all(|(a, b)| a.abs_diff(b) <= 1);
                    assert!(
                        ok,
                        "{main:?}, olho {i}, ({x}, {y}): {p:?}, divisa em {divisa}"
                    );
                }
            }
        }
    };
    let vazios = mesa.vazios();
    conferir(&mut mesa, Eye::Right);
    // O HUD à parte, com 1 m de largura a 1 m: a divisa dele fica diante da cabeça, 32 mm para o lado de cada olho.
    *mesa.camada.lock().unwrap() = Some(Overlay {
        texture: jogo::camada(&jogo.device, [[1.0; 4], [0.0, 0.0, 0.0, 0.5]]),
        place: Place::Panel {
            distance: 1.0,
            width: 1.0,
        },
        wrist: None,
    });
    for _ in 0..20 {
        seguir();
        jogo.andar(2);
    }
    for (i, foto) in mesa.olhos().iter().enumerate() {
        foto.gravar(&format!("camada-{i}.png"));
        let (w, h) = foto.tamanho;
        let ponto = |x: f32, y: f32| {
            let x = x + [0.032, -0.032][i];
            let v = 0.5 - y / (2.0 * 0.7f32.tan());
            foto.ponto(((0.5 + x / 2.0) * w as f32) as u32, (v * h as f32) as u32)
        };
        for y in [-0.23, 0.0, 0.23] {
            assert_eq!(ponto(-0.48, y), [255; 3], "olho {i}, altura {y}");
            assert_eq!(ponto(-0.02, y), [255; 3], "olho {i}, altura {y}");
            assert_ne!(ponto(0.02, y), [255; 3], "olho {i}, altura {y}");
        }
        // Metade do verde para o olho. Um fundo que chega à beira continua fora do painel.
        for (x, y) in [(0.4, 0.2), (0.6, 0.2), (0.4, 0.3)] {
            let [r, g, b] = ponto(x, y);
            assert!(r == 0 && b == 0 && (126..=131).contains(&g), "{g}");
        }
        assert_eq!(ponto(-0.6, 0.2), [255; 3]);
    }
    // Na tela parada ele cobre a imagem toda.
    FOLLOWING.publish(None);
    ate("a tela", || estado().olhos.is_none());
    jogo.andar(20);
    let tela = mesa.foto();
    let (w, h) = tela.tamanho;
    assert_eq!(tela.ponto(2, 2), [255; 3]);
    assert_eq!(tela.ponto(w / 2 - 3, h - 3), [255; 3]);
    assert_ne!(tela.ponto(w / 2 + 3, h - 3), [255; 3]);
    *mesa.camada.lock().unwrap() = None;
    ate("os olhos de novo", || {
        seguir();
        separados()
    });
    conferir(&mut mesa, Eye::Right);
    // O olho principal muda com o jogo aberto.
    mesa.configurar("[stereo]\nmode = \"depth\"\nmain_eye = \"left\"\n");
    let principal = |eye| {
        ate("o olho principal", || {
            seguir();
            EYES.read().is_some_and(|e| e.main == eye)
        })
    };
    principal(Eye::Left);
    // O log diz cada troca, uma vez só, e não diz nada quando o olho fica o mesmo.
    let trocas = |mesa: &Mesa| -> Vec<String> {
        let linhas = mesa.linhas.lock().unwrap();
        let so_trocas = linhas.iter().filter(|l| l.contains("olho principal: "));
        so_trocas.cloned().collect()
    };
    let ditas = trocas(&mesa);
    assert!(
        ditas.len() == 1 && ditas[0].ends_with("olho principal: Left"),
        "{ditas:?}"
    );
    mesa.configurar("[stereo]\nmode = \"depth\"\nmain_eye = \"left\"\nscale = 0.9\n");
    std::thread::sleep(Duration::from_millis(1500));
    assert_eq!(trocas(&mesa).len(), 1);
    mesa.configurar("[stereo]\nmode = \"depth\"\nmain_eye = \"left\"\n");
    conferir(&mut mesa, Eye::Left);
    // O teste do olho: as duas opções, uma de cada vez, e a escolha gravada sem mexer no resto.
    // Primeiro a mira. A cabeça está parada na posição neutra, e o alvo em frente.
    let mirar = |olho: usize, vr: &mb_vr_d3d12::Vr| {
        let frente = Pose::new(Vec3::new([-0.032, 0.032][olho], 0.0, -0.5), Quat::IDENTITY);
        *MAOS.lock().unwrap() = [None, Some(origem() * frente)];
        ate("a mão", || {
            let mao = HANDS.read().and_then(|h| h.hands[1].aim);
            mao.is_some_and(|m| m.position.distance(frente.position) < 0.01)
        });
        vr.command(Command::Eye);
    };
    // Os pontos claros perto do alvo, que a imagem do jogo não tem.
    let claros = |mesa: &mut Mesa| {
        for _ in 0..10 {
            seguir();
            jogo.andar(2);
        }
        mesa.olhos().map(|f| {
            f.gravar("mira.png");
            let perto = (200..220).flat_map(|x| (165..187).map(move |y| (x, y)));
            perto
                .filter(|(x, y)| f.ponto(*x, *y).iter().all(|c| (215..240).contains(c)))
                .count()
        })
    };
    assert_eq!(claros(&mut mesa), [0; 2]);
    mirar(1, &vr);
    ate("a mira", || mesa.disse("cubra o anel"));
    assert!(claros(&mut mesa).iter().all(|n| *n > 5));
    // A foto parou a sessão, e onde estão a mão e os olhos venceu no meio.
    ate("a mão e os olhos de novo", || {
        seguir();
        HANDS.read().is_some() && EYES.read().is_some()
    });
    vr.command(Command::Eye);
    ate("a mira só sugere", || {
        mesa.disse("mira: Right, e fica o que já estava escolhido")
    });
    ate("a comparação", || mesa.disse("F8 + O alterna"));
    assert_eq!(claros(&mut mesa), [0; 2]);
    std::thread::sleep(Duration::from_millis(50));
    let primeira = EYES.read().unwrap().main;
    let outra = Eye::BOTH[1 - primeira.index()];
    vr.command(Command::Eye);
    principal(outra);
    vr.command(Command::Eye);
    principal(primeira);
    let antes = trocas(&mesa).len();
    vr.command(Command::Eye);
    principal(outra);
    let ditas = trocas(&mesa);
    assert_eq!(ditas.len(), antes + 1, "{ditas:?}");
    assert!(
        ditas[antes].ends_with(&format!("olho principal: {outra:?}")),
        "{ditas:?}"
    );
    vr.command(Command::PickEye);
    ate("a escolha", || mesa.disse("olho principal escolhido"));
    let nome = ["left", "right"][outra.index()];
    let texto = std::fs::read_to_string(&mesa.arquivo).unwrap();
    assert_eq!(
        texto,
        format!("[stereo]\nmode = \"depth\"\nmain_eye = \"{nome}\"\n")
    );
    conferir(&mut mesa, outra);
    // Sem nada escolhido, a mira vale até a comparação. F8 + P pula a mira.
    mesa.configurar("[stereo]\nmode = \"depth\"\n");
    principal(Eye::Right);
    mirar(0, &vr);
    vr.command(Command::Eye);
    ate("a sugestão", || {
        std::fs::read_to_string(&mesa.arquivo).is_ok_and(|t| t.contains("main_eye = \"left\""))
    });
    vr.command(Command::PickEye);
    std::thread::sleep(Duration::from_millis(50));
    let linhas = mesa.linhas.lock().unwrap().len();
    vr.command(Command::Eye);
    vr.command(Command::PickEye);
    ate("a mira pulada", || {
        mesa.linhas.lock().unwrap()[linhas..]
            .iter()
            .any(|l| l.contains("F8 + O alterna"))
    });
    vr.command(Command::PickEye);
    std::thread::sleep(Duration::from_millis(50));
    mesa.configurar(&format!(
        "[stereo]\nmode = \"depth\"\nmain_eye = \"{nome}\"\n"
    ));
    principal(outra);
    *MAOS.lock().unwrap() = [None; 2];
    // A vinheta: só andando, só nas bordas, e só para quem pediu.
    let brilho = |mesa: &mut Mesa| {
        for _ in 0..60 {
            seguir();
            jogo.andar(2);
        }
        // No canto que os dois olhos têm: a beira sem imagem é escura mesmo sem vinheta.
        let canto = if outra == Eye::Right { 316 } else { 3 };
        let claro = |p: [u8; 3]| p.into_iter().max().unwrap();
        mesa.olhos()
            .map(|f| [claro(f.ponto(canto, 3)), claro(f.ponto(150, 160))])
    };
    let parado = brilho(&mut mesa);
    mesa.andando.store(true, SeqCst);
    assert_eq!(brilho(&mut mesa), parado, "desligada por padrão");
    let com = |n| {
        format!("[stereo]\nmode = \"depth\"\nmain_eye = \"{nome}\"\n[comfort]\nvignette = {n}\n")
    };
    mesa.configurar(&com(1));
    let andando = brilho(&mut mesa);
    for (a, p) in andando.iter().zip(parado) {
        assert!(
            a[0] < 40 && p[0] > 200 && a[1] == p[1],
            "{andando:?} {parado:?}"
        );
    }
    mesa.andando.store(false, SeqCst);
    assert_eq!(brilho(&mut mesa), parado);
    // O jogo demora a trocar: a última imagem com 3D fica até a primeira do modo novo.
    mesa.demora.store(350, SeqCst);
    for _ in 0..2 {
        let trocas = mesa.modos.lock().unwrap().len();
        vr.command(Command::Stereo);
        let inicio = std::time::Instant::now();
        while inicio.elapsed() < Duration::from_millis(600) {
            seguir();
            // A lente do jogo, e não a do headset: a imagem ainda é uma com câmera conhecida.
            let do_jogo = |o: [View; 2]| (o[0].fov.left - lente.left).abs() < 1e-4;
            let certo = separados() && estado().olhos.is_some_and(do_jogo);
            assert!(certo, "piscou em {:?}", inicio.elapsed());
            std::thread::sleep(Duration::from_millis(3));
        }
        assert_eq!(mesa.modos.lock().unwrap().len(), trocas + 1);
    }
    mesa.demora.store(0, SeqCst);
    // Entre qualidade e desempenho, várias vezes; e sem a profundidade por um tempo.
    for _ in 0..4 {
        vr.command(Command::Stereo);
        jogo.andar(8);
        seguir();
    }
    let fundo = mesa.profundidade.lock().unwrap().take();
    ate("um olho só", || {
        seguir();
        estado().olhos.is_some() && !separados()
    });
    *mesa.profundidade.lock().unwrap() = fundo;
    ate("os dois de novo", || {
        seguir();
        separados()
    });
    conferir(&mut mesa, outra);
    assert_eq!(mesa.vazios(), vazios, "piscou");
    // Fora do modo, o teste avisa e não faz nada.
    vr.command(Command::Stereo);
    vr.command(Command::Eye);
    ate("o aviso", || mesa.disse("é do modo de 3D"));
    drop(vr);
    FOLLOWING.publish(None);
    *mesa.profundidade.lock().unwrap() = None;
    jogo.conferir();
    mesa.conferir_limpo();
}

/// A câmera do jogo gira com a cabeça, com uma imagem só: ela vai para onde a pessoa olhava **quando foi feita**.
#[test]
fn seguindo_a_cabeca_a_imagem_fica_na_pose_dela() {
    let mut mesa = Mesa::nova("seguindo");
    let jogo = Jogo::abrir(Video::default());
    let olhar = Pose::new(
        Vec3::new(0.1, 0.05, -0.2),
        Quat::from_yaw(0.4) * Quat::from_axis_angle(Vec3::RIGHT, -0.3),
    );
    *mesa.olhar.lock().unwrap() = Some(olhar);
    let vr = mesa.iniciar();
    vr.command(Command::Vr);
    mesa.mostrando(&vr, &jogo);
    // Cada olho no lugar dele, virado para o olhar, e o ângulo da câmera do jogo: 1 rad de altura, em 16:9.
    let lado = (0.5f32.tan() * 16.0 / 9.0).atan();
    let certas = [-0.032, 0.032].map(|x| View {
        pose: origem() * olhar * Pose::new(Vec3::new(x, 0.0, 0.0), Quat::IDENTITY),
        fov: Fov {
            left: -lado,
            right: lado,
            up: 0.5,
            down: -0.5,
        },
    });
    ate("a imagem nos dois olhos", || {
        FOLLOWING.publish(Some(1.0));
        estado()
            .olhos
            .is_some_and(|o| o[0].pose.position.distance(certas[0].pose.position) < 1e-4)
    });
    let conferir = || {
        let olhos = estado().olhos.expect("a imagem nos olhos");
        for i in 0..2 {
            conferir_vista(olhos[i], certas[i]);
        }
    };
    conferir();
    for foto in mesa.olhos() {
        foto.conferir((640, 360), CORES_8, 0);
    }
    FOLLOWING.publish(Some(1.0));
    jogo.andar(6);
    // Uma imagem isolada sem a pose não mexe em nada.
    *mesa.olhar.lock().unwrap() = None;
    jogo.andar(2);
    FOLLOWING.publish(Some(1.0));
    conferir();
    *mesa.olhar.lock().unwrap() = Some(olhar);
    // Quando a câmera deixa de girar (cena, modo foto), a tela volta para o lugar dela, sempre na proporção do jogo: também com outro
    // tamanho, e de novo depois do 3D.
    let na_proporcao = || {
        estado()
            .quad
            .is_some_and(|(w, h, _)| (w / h - 16.0 / 9.0).abs() < 0.01)
    };
    for tamanho in [(640, 360), (1280, 720), (960, 540)] {
        FOLLOWING.publish(None);
        ate("a tela parada de novo", || estado().olhos.is_none());
        assert!(na_proporcao(), "{:?}", estado().quad);
        jogo.pedir(Pedido::Mudar(Video {
            tamanho,
            ..Video::default()
        }));
        jogo.andar(20);
        assert!(na_proporcao(), "{:?}", estado().quad);
        ate("o 3D de novo", || {
            FOLLOWING.publish(Some(1.0));
            estado().olhos.is_some()
        });
    }
    FOLLOWING.publish(None);
    ate("a tela parada, no fim", || estado().olhos.is_none());
    let tela = estado().pose_da_camada.unwrap();
    let frente = |p: Pose| p.rotation.rotate(Vec3::FORWARD);
    assert!(frente(tela).distance(frente(origem())) < 1e-3);
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}

/// Uma travada do jogo ou do runtime não derruba o 3D: a última imagem fica no lugar dela, e a cabeça continua valendo.
#[test]
fn uma_travada_nao_vira_tela_plana() {
    let mesa = Mesa::nova("travada");
    let jogo = Jogo::abrir(Video::default());
    let olhar = Pose::new(Vec3::new(0.1, 0.0, 0.0), Quat::from_yaw(0.4));
    *mesa.olhar.lock().unwrap() = Some(olhar);
    let vr = mesa.iniciar();
    vr.command(Command::Vr);
    mesa.mostrando(&vr, &jogo);
    let seguir = || FOLLOWING.publish(Some(1.0));
    // Quantas olhadas, uma a cada milissegundo, acharam a tela plana, e o jogo sem a cabeça há mais de 30 ms.
    let olhar_por = |ms: u64, jogo_vivo: bool| {
        let (inicio, mut planas, mut sem_cabeca) = (Instant::now(), 0, 0);
        let mut com_cabeca = inicio;
        while inicio.elapsed() < Duration::from_millis(ms) {
            if jogo_vivo {
                seguir();
            }
            planas += u32::from(estado().olhos.is_none());
            // Um quadro sem ela não aparece: a câmera a solta aos poucos.
            if SLOT.read().is_some() {
                com_cabeca = Instant::now();
            }
            sem_cabeca += u32::from(com_cabeca.elapsed() > Duration::from_millis(30));
            std::thread::sleep(Duration::from_millis(1));
        }
        (planas, sem_cabeca)
    };
    ate("a imagem nos dois olhos", || {
        seguir();
        estado().olhos.is_some()
    });
    olhar_por(100, true);
    let mut ruins = Vec::new();
    for ms in [200, 500, 1000] {
        // O jogo para, e volta com três imagens de que não se sabe a câmera.
        jogo.pedir(Pedido::Pausar(true));
        let parado = olhar_por(ms, false);
        *mesa.olhar.lock().unwrap() = None;
        jogo.pedir(Pedido::Pausar(false));
        jogo.andar(3);
        *mesa.olhar.lock().unwrap() = Some(olhar);
        let volta = olhar_por(300, true);
        // O runtime para: o jogo segue com a última cabeça.
        estado().espera_presa = true;
        let preso = olhar_por(ms, true);
        estado().espera_presa = false;
        let solto = olhar_por(300, true);
        println!(
            "{ms} ms: jogo parado {parado:?}, volta {volta:?}; runtime parado {preso:?}, volta {solto:?}"
        );
        ruins.extend(
            [parado, volta, preso, solto]
                .into_iter()
                .filter(|r| *r != (0, 0)),
        );
    }
    assert!(ruins.is_empty(), "{ruins:?}");
    // Parado de verdade: a última imagem não fica para sempre, e na volta o 3D é imediato.
    jogo.pedir(Pedido::Pausar(true));
    olhar_por(2500, false);
    let inicio = Instant::now();
    while inicio.elapsed() < Duration::from_millis(100) {
        assert!(estado().olhos.is_none(), "a última imagem ficou");
        std::thread::sleep(Duration::from_millis(1));
    }
    jogo.pedir(Pedido::Pausar(false));
    let inicio = Instant::now();
    ate("o 3D de volta", || {
        seguir();
        estado().olhos.is_some()
    });
    assert!(inicio.elapsed() < Duration::from_millis(100));
    // O jogo dizendo que não é outra coisa: a tela volta logo.
    let inicio = Instant::now();
    ate("a tela parada", || {
        FOLLOWING.publish(None);
        estado().olhos.is_none()
    });
    assert!(inicio.elapsed() < Duration::from_millis(400));
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}

static ORIGINAL: [AtomicUsize; 2] = [const { AtomicUsize::new(0) }; 2];
static CHAMADAS: AtomicU64 = AtomicU64::new(0);

/// O `Present` de outro programa: na função (0) ou na tabela (1).
unsafe extern "system" fn overlay<const N: usize>(
    s: *mut c_void,
    sync: u32,
    flags: u32,
) -> HRESULT {
    CHAMADAS.fetch_add(1, SeqCst);
    // SAFETY: função original guardada antes de o gancho entrar.
    unsafe {
        let f: unsafe extern "system" fn(*mut c_void, u32, u32) -> HRESULT =
            std::mem::transmute(ORIGINAL[N].load(SeqCst));
        f(s, sync, flags)
    }
}

/// Como a Steam: troca o começo da própria função. Antes ou depois de nós, tanto faz.
#[test]
fn convive_com_overlay_no_comeco_da_funcao() {
    let mut mesa = Mesa::nova("inline");
    let jogo = Jogo::abrir(Video::default());
    let present = tabela(&outra_swapchain(&jogo.device))[PRESENT];
    // SAFETY: `Present` da dxgi.dll, que não é descarregada; `overlay` tem a mesma assinatura.
    let mut outro =
        unsafe { InlineHook::new(present, overlay::<0> as *const () as usize) }.unwrap();
    ORIGINAL[0].store(outro.trampoline(), SeqCst);
    // SAFETY: original guardado acima.
    unsafe { outro.install() }.unwrap();
    mesa.configurar(LIGADO);
    let vr = mesa.iniciar();
    for _ in 0..3 {
        mesa.mostrando(&vr, &jogo);
        mesa.foto().conferir((640, 360), CORES_8, 0);
        let c = CHAMADAS.load(SeqCst);
        jogo.andar(5);
        assert!(
            CHAMADAS.load(SeqCst) >= c + 4,
            "o overlay continua recebendo os quadros"
        );
        // Entra e sai com o nosso no lugar. Se entrou antes de nós, a saída é recusada, e ele fica.
        // SAFETY: como acima.
        unsafe {
            let _ = outro.uninstall();
            jogo.andar(3);
            outro.install().unwrap();
        }
        mesa.configurar(DESLIGADO);
        ate("desligar", || vr.status() == Status::Off);
        mesa.conferir_limpo();
        mesa.configurar(LIGADO);
    }
    drop(vr);
    drop(outro);
    jogo.conferir();
    mesa.conferir_limpo();
}

/// Outro programa troca a posição da tabela depois de nós, e sai quando quer: a tabela não é nossa.
#[test]
fn convive_com_overlay_na_tabela() {
    let mut mesa = Mesa::nova("tabela");
    let jogo = Jogo::abrir(Video::default());
    let exemplo = outra_swapchain(&jogo.device);
    let antes = tabela(&exemplo);
    mesa.configurar(LIGADO);
    let vr = mesa.iniciar();
    mesa.mostrando(&vr, &jogo);
    // SAFETY: swapchain viva; `overlay` tem a assinatura do `Present`.
    let mut outro = unsafe {
        VtableHook::new(
            exemplo.as_raw(),
            PRESENT,
            overlay::<1> as *const () as usize,
        )
    }
    .unwrap();
    ORIGINAL[1].store(outro.original(), SeqCst);
    // SAFETY: original guardado acima.
    unsafe { outro.install() }.unwrap();

    mesa.configurar(DESLIGADO);
    ate("desligar", || vr.status() == Status::Off);
    mesa.conferir_limpo();
    jogo.conferir();
    // De novo ligado, com o dele no meio: sem laço infinito, imagem certa.
    mesa.configurar(LIGADO);
    mesa.mostrando(&vr, &jogo);
    mesa.foto().conferir((640, 360), CORES_8, 0);
    // SAFETY: tabela viva.
    unsafe { outro.uninstall() }.unwrap();
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
    assert_eq!(tabela(&exemplo), antes);
}

/// Quanto o `Present` do jogo paga pela cópia. Só mede e imprime; pesa um pouco na placa.
#[test]
#[ignore = "medida, não teste"]
fn custo_no_jogo() {
    let mesa = Mesa::nova("custo");
    let jogo = Jogo::abrir(Video {
        tamanho: (3840, 2160),
        ..Default::default()
    });
    let vr = mesa.iniciar();
    let media = || {
        let (q, t) = (jogo.quadros.load(SeqCst), Instant::now());
        jogo.andar(100);
        t.elapsed().as_secs_f64() * 1000.0 / (jogo.quadros.load(SeqCst) - q) as f64
    };
    let sem = media();
    mesa.configurar(LIGADO);
    mesa.mostrando(&vr, &jogo);
    let com = media();
    println!("quadro do jogo em 4K (inclui 4 ms de pausa): {sem:.2} ms sem VR, {com:.2} ms com VR");
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}

/// O jogo no monitor com a Reprojeção ligada e a câmera andando.
fn andando(mesa: &Mesa, jogo: &Jogo) -> Vr {
    mesa.configurar("enabled = false\n[monitor]\nframes = \"reprojection\"\n");
    *mesa.profundidade.lock().unwrap() = Some(Depth {
        texture: jogo::profundidade(&jogo.device, (300, 200), 0.02),
        state: Default::default(),
        near: 0.02,
        far: None,
        reversed: true,
        area: [0, 0, 300, 200],
        hands: None,
        camera: None,
        motion: None,
    });
    let fov = Fov {
        left: -0.8,
        right: 0.8,
        up: 0.7,
        down: -0.7,
    };
    *ROTEIRO.lock().unwrap() = Some(Box::new(move |n| {
        let at = Vec3::new(n as f32 * 0.01, 1.7, 0.0);
        let pose = Pose::new(at, Quat::from_yaw(0.0));
        let views = [View { pose, fov }; 2];
        (Some(Shot::Same { views }), CORES)
    }));
    mesa.iniciar()
}

/// Sem headset, a nossa saída cobre a janela do jogo com os quadros dele e os da Reprojeção, e some quando é desligada.
#[test]
fn sem_vr_aparece_um_quadro_nosso_para_cada_um_do_jogo() {
    let mesa = Mesa::nova("monitor");
    let jogo = Jogo::abrir(Video::default());
    let vr = andando(&mesa, &jogo);
    let vistos = || [0, 1].map(|i| mb_vr_d3d12::flat::SHOWN[i].load(SeqCst));
    let antes = vistos();
    ate("os quadros gerados", || vistos()[1] > antes[1] + 30);
    let [reais, nossos] = [0, 1].map(|i| vistos()[i] - antes[i]);
    assert!(
        reais >= nossos && reais < 3 * nossos + 30,
        "{reais} e {nossos}"
    );
    // A nossa saída não pode ser tomada pela do jogo.
    let imagens = |l: &Vec<String>| l.iter().filter(|l| l.contains("imagem do jogo:")).count();
    assert_eq!(imagens(&mesa.linhas.lock().unwrap()), 1);
    // O jogo muda de tamanho no meio, e a saída acompanha.
    let maior = Video {
        tamanho: (800, 450),
        ..Video::default()
    };
    jogo.pedir(Pedido::Mudar(maior));
    let antes = vistos();
    ate("de novo, no tamanho novo", || vistos()[1] > antes[1] + 30);
    // A sobreposição da Steam desenha na imagem do jogo: enquanto está aberta, a nossa não a cobre. Depois volta.
    // É sempre a mesma saída: na prova no jogo, a de verdade piscava quando a nossa nascia e morria.
    let nascidas = mb_vr_d3d12::flat::BORN.load(SeqCst);
    mb_menu::store::PRETEND.store(true, SeqCst);
    ate("a nossa saída sair da frente", || {
        !mb_vr_d3d12::flat::covers()
    });
    let parados = vistos();
    jogo.andar(20);
    assert_eq!(vistos(), parados);
    mb_menu::store::PRETEND.store(false, SeqCst);
    ate("os quadros gerados voltarem", || {
        vistos()[1] > parados[1] + 30
    });
    assert!(mb_vr_d3d12::flat::covers());
    assert_eq!(mb_vr_d3d12::flat::BORN.load(SeqCst), nascidas);
    mesa.configurar("enabled = false\n");
    ate("os ganchos saírem", || {
        mb_vr_d3d12::hooks::installed() == 0
    });
    let depois = vistos();
    jogo.andar(20);
    assert_eq!(vistos(), depois);
    let falhas = mesa.linhas.lock().unwrap();
    assert!(!falhas.iter().any(|l| l.contains("pararam")), "{falhas:?}");
    drop(falhas);
    drop(vr);
    *mesa.profundidade.lock().unwrap() = None;
}

/// Num monitor de 240 Hz, o jogo pode passar de 120: cada quadro dele ainda ganha um nosso.
#[test]
#[ignore = "medida: depende da frequência da tela, que segura quantas imagens por segundo aparecem"]
fn acima_de_120_cada_quadro_do_jogo_ainda_ganha_um() {
    let mesa = Mesa::nova("rapido");
    let jogo = Jogo::abrir(Video {
        tamanho: (2560, 1440),
        ..Video::default()
    });
    let vr = andando(&mesa, &jogo);
    let vistos = || [0, 1].map(|i| mb_vr_d3d12::flat::SHOWN[i].load(SeqCst));
    let antes = vistos();
    ate("os quadros gerados", || vistos()[1] > antes[1] + 30);
    let mut ruins = Vec::new();
    for fps in [60, 100, 120, 144, 165, 200, 240] {
        jogo::RITMO.store(1_000_000 / fps, SeqCst);
        std::thread::sleep(Duration::from_millis(500));
        let conta = || (vistos(), jogo.quadros.load(SeqCst));
        let (antes, inicio) = (conta(), Instant::now());
        std::thread::sleep(Duration::from_secs(2));
        let (depois, foi) = (conta(), inicio.elapsed().as_secs_f32());
        let feitos = (depois.1 - antes.1) as f32;
        let [reais, nossos] = [0, 1].map(|i| (depois.0[i] - antes.0[i]) as f32);
        println!(
            "{fps}: o jogo fez {:.0}, na tela {:.0} dele e {:.0} gerados",
            feitos / foi,
            reais / foi,
            nossos / foi
        );
        if nossos < feitos * 0.9 || reais < feitos * 0.9 {
            ruins.push(fps);
        }
    }
    jogo::RITMO.store(0, SeqCst);
    drop(vr);
    *mesa.profundidade.lock().unwrap() = None;
    assert!(ruins.is_empty(), "{ruins:?}");
}

/// Sem headset e sem quadros gerados: quem joga junto e os avisos aparecem na imagem do jogo, sem mudar o resto dela.
#[cfg(debug_assertions)]
#[test]
fn os_amigos_aparecem_por_cima_da_imagem_do_jogo() {
    use mb_vr_d3d12::notice::{self, Mate};
    let mesa = Mesa::nova("amigos");
    mesa.configurar(DESLIGADO);
    let jogo = Jogo::abrir(Video {
        tamanho: (1280, 720),
        ..Video::default()
    });
    let vr = mesa.iniciar();
    let pasta = mesa.arquivo.with_file_name("fita");
    let guardar = std::env::var_os("MB_VR_PNG").map(std::path::PathBuf::from);
    let gravar = |nome: &str| -> Vec<u8> {
        let para = guardar.as_ref().unwrap_or(&pasta).join(nome);
        mb_vr_d3d12::tape::record(para.clone(), 1, 1, prazo(20)).unwrap();
        let mut feitos: Vec<_> = (std::fs::read_dir(&para).unwrap())
            .map(|f| f.unwrap().path())
            .filter(|f| f.extension().is_some_and(|e| e == "bin"))
            .collect();
        feitos.sort();
        std::fs::read(&feitos[0]).unwrap()
    };
    let amigos = |vida| {
        notice::mates(vec![Mate {
            name: "Ana".into(),
            life: vida,
        }])
    };
    amigos(0.6);
    ate("os ganchos", || hooks::installed() > 0);
    jogo.andar(60);
    let vivo = gravar("vivo");
    amigos(0.0);
    jogo.andar(10);
    let caido = gravar("caido");
    assert!(vivo != caido);
    // Fora da caixa, a imagem é a do jogo, ponto a ponto.
    for imagem in [&vivo, &caido] {
        for (x, y, certa) in [
            (5, 5, CORES_8[0]),
            (1270, 5, CORES_8[1]),
            (5, 710, CORES_8[2]),
        ] {
            assert_eq!(imagem[(y * 1280 + x) * 4..][..3], certa);
        }
    }
    amigos(1.0);
    jogo.andar(200);
    notice::close();
    ate("os ganchos saírem", || hooks::installed() == 0);
    assert!(!mesa.disse("sem avisos por cima"));
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}

/// Na tela virtual os avisos vão com a imagem do jogo, e são os mesmos do monitor.
#[test]
fn os_amigos_aparecem_na_tela_virtual() {
    use mb_vr_d3d12::notice::{self, Mate};
    let mut mesa = Mesa::nova("amigos-tela");
    let video = Video {
        tamanho: (1280, 720),
        ..Video::default()
    };
    let jogo = Jogo::abrir(video);
    mesa.configurar("enabled = true\nmode = \"screen\"\n");
    let vr = mesa.iniciar();
    mesa.mostrando(&vr, &jogo);
    notice::mates(vec![Mate {
        name: "Ana".into(),
        life: 0.6,
    }]);
    jogo.andar(60);
    let foto = mesa.foto();
    foto.gravar("amigos-tela.png");
    // Sem caixa: a barra é verde até onde há vida, e entre o nome e a borda da imagem é o jogo.
    let barra = foto.ponto(40, 234);
    assert!(barra[1] > 0xA0 && barra[1] > barra[0], "{barra:?}");
    assert_eq!(foto.ponto(5, 234), CORES_8[0]);
    assert_eq!(foto.ponto(5, 5), CORES_8[0]);
    notice::close();
    jogo.andar(60);
    mesa.foto().conferir((1280, 720), CORES_8, 1);
    drop(vr);
    jogo.conferir();
    mesa.conferir_limpo();
}
