//! A sequência que derrubou o driver, com o headset simulado de verdade (`mb-vr-sim`) no lugar do runtime falso.
//!
//! `XR_RUNTIME_JSON` aponta para o simulador, e `MODBRIDGE_SIM_DIR` para uma pasta vazia. Primeiro por software (`MB_VR_WARP=1`), com
//! `MB_VR_DEPURAR=2`.

use std::path::PathBuf;
use std::sync::Arc;

use mb_vr::openxr::OpenXrRuntime;
use mb_vr_d3d12::stereo::Motion;

use super::*;

#[test]
#[ignore = "precisa do headset simulado"]
fn qualidade_gerando_desempenho_e_a_mao_medindo_o_atraso() {
    let pasta = PathBuf::from(std::env::var_os("MODBRIDGE_SIM_DIR").unwrap());
    let _ = std::fs::remove_file(pasta.join("atraso.csv"));
    let mesa = Mesa::nova("queda");
    mesa.configurar("enabled = true\n[stereo]\nmode = \"full\"\n");
    let jogo = Jogo::abrir(Video::default());
    let estado_d3d = D3D12_RESOURCE_STATE_COMMON;
    let area = [0, 0, 280, 190];
    *mesa.profundidade.lock().unwrap() = Some(Depth {
        texture: jogo::profundidade(&jogo.device, (300, 200), 0.02),
        state: estado_d3d,
        near: 0.02,
        far: None,
        reversed: true,
        area,
        hands: None,
        camera: None,
        motion: Some(Motion {
            texture: jogo::vetores(&jogo.device, (300, 200)),
            state: estado_d3d,
            area,
            scale: [0.01; 2],
        }),
    });
    *mesa.camada.lock().unwrap() = Some(Overlay {
        texture: jogo::camada(&jogo.device, [[0.2; 4], [0.0; 4]]),
        place: Place::Panel {
            distance: 1.0,
            width: 1.0,
        },
        wrist: None,
    });
    let modos = mesa.modos.clone();
    let modo = Arc::new(move || modos.lock().unwrap().last().copied());
    let agora = modo.clone();
    *ROTEIRO.lock().unwrap() = Some(Box::new(move |_| {
        let shot = EYES.read().map(|e| match agora() {
            Some(StereoMode::Depth) => Shot::One {
                main: e.main,
                image: e.views[e.main.index()],
                views: e.views,
            },
            _ => Shot::Both { views: e.views },
        });
        // A mão muda a imagem: é o que a medida do atraso espera ver.
        let alta =
            (HANDS.read()).is_some_and(|h| h.hands[1].aim.is_some_and(|m| m.position.y > 1.45));
        let [a, b, c, d] = CORES;
        (shot, if alta { [d, c, b, a] } else { CORES })
    }));
    // SAFETY: o simulador segue a especificação no que usamos.
    let vr = mesa.iniciar_com(|| OpenXrRuntime::connect("Teste"));
    let _seguindo = Seguindo::novo(1.0);
    let mandar = |linhas: &str| {
        let arquivo = pasta.join("comando.txt");
        ate("o comando anterior", || !arquivo.exists());
        std::fs::write(pasta.join("comando.tmp"), linhas).unwrap();
        std::fs::rename(pasta.join("comando.tmp"), arquivo).unwrap();
    };
    let ir_para = |certo: StereoMode| {
        for _ in 0..3 {
            if modo() == Some(certo) {
                break;
            }
            let antes = mesa.modos.lock().unwrap().len();
            vr.command(Command::Stereo);
            ate("a troca", || mesa.modos.lock().unwrap().len() > antes);
        }
        assert_eq!(modo(), Some(certo));
    };
    let conferir = |passo: &str| {
        // Tão devagar, uma pausa de segundos pode não ter quadro nenhum.
        jogo.andar(20);
        let avisos = mesa.gpu.as_ref().unwrap().avisos();
        println!(
            "{passo}: {} avisos, {} imagens do jogo",
            avisos.len(),
            jogo.quadros.load(SeqCst)
        );
        assert!(avisos.is_empty(), "{passo}: {avisos:#?}");
    };
    ate("o VR", || {
        vr.status() == Status::Showing || EYES.read().is_some()
    });
    ir_para(StereoMode::Full);
    mesa.mais.store(true, SeqCst);
    mandar("cabeca 0 1.7 0 0 0\nbalanco 40 0.3\n");
    std::thread::sleep(Duration::from_secs(5));
    conferir("full gerando");
    ir_para(StereoMode::Depth);
    std::thread::sleep(Duration::from_secs(5));
    conferir("depth gerando");
    mesa.mais.store(false, SeqCst);
    for i in 0..15 {
        let y = if i % 2 == 0 { 1.55 } else { 1.35 };
        mandar(&format!("mao d 0.15 {y} -0.35 0 0 900\n"));
        std::thread::sleep(Duration::from_secs(1));
    }
    conferir("depth com a mão mexendo");
    // Três medidas inteiras, e uma cortada pela seguinte. Com a validação na placa são 2 quadros por segundo: uma vez cada.
    let vezes = if apoio::prazo(1) > Duration::from_secs(1) {
        1
    } else {
        4
    };
    let linhas =
        || std::fs::read_to_string(pasta.join("atraso.csv")).map_or(0, |t| t.lines().count());
    mandar("parado\nmao d 0.15 1.55 -0.35 0 0\n");
    for n in 1..=3 {
        mandar(&format!("atraso 0.15 1.3 -0.2 0 -60 {vezes}\n"));
        let prazo = Instant::now() + apoio::prazo(120);
        while linhas() < n * vezes {
            assert!(Instant::now() < prazo, "{} medidas", linhas());
            std::thread::sleep(Duration::from_millis(50));
        }
        conferir("atraso medido");
    }
    mandar("atraso 0.15 1.3 -0.2 0 -60 4\n");
    std::thread::sleep(Duration::from_secs(1));
    mandar("atraso 0.15 1.3 -0.2 0 -60 4\ngravar 6\n");
    std::thread::sleep(Duration::from_secs(1));
    // Ligar, desligar e trocar de modo com a geração ligada, sem esperar assentar.
    for i in 0..6 {
        mesa.mais.store(i % 2 == 0, SeqCst);
        ir_para([StereoMode::Full, StereoMode::Depth][i % 2]);
        std::thread::sleep(Duration::from_millis(300));
    }
    conferir("trocas");
    for _ in 0..2 {
        mesa.configurar("enabled = false\n");
        ate("desligar", || vr.status() == Status::Off);
        mesa.configurar("enabled = true\n[stereo]\nmode = \"depth\"\n");
        ate("religar", || vr.status() == Status::Showing);
        std::thread::sleep(Duration::from_secs(1));
    }
    conferir("desligar e religar");
    jogo.pedir(Pedido::Mudar(Video {
        tamanho: (400, 240),
        ..Video::default()
    }));
    std::thread::sleep(Duration::from_secs(1));
    conferir("outro tamanho");
    drop(vr);
    println!(
        "{}",
        std::fs::read_to_string(pasta.join("atraso.csv")).unwrap()
    );
    *ROTEIRO.lock().unwrap() = None;
    *mesa.camada.lock().unwrap() = None;
    *mesa.profundidade.lock().unwrap() = None;
    jogo.conferir();
    conferir("fim");
}
