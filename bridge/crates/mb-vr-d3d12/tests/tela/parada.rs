//! O jogo trava dentro do `Present`, com a captura na mão: o headset segue no ritmo dele, com a última imagem.

use mb_vr_d3d12::stereo::Motion;

use super::*;

/// O headset recebe `n` quadros com o jogo preso. Sem relógio: se ele esperasse pelo jogo, eles não viriam nunca, por mais
/// rápida que fosse a máquina; o prazo só encerra essa espera.
fn recebe(n: u32) {
    let (antes, inicio) = (estado().quadros, Instant::now());
    while estado().quadros - antes < n {
        let veio = estado().quadros - antes;
        let prazo = apoio::prazo(60);
        assert!(inicio.elapsed() < prazo, "o headset parou: {veio} de {n}");
        std::thread::sleep(Duration::from_millis(1));
    }
}

#[test]
fn o_headset_nao_espera_o_jogo_travado() {
    let mesa = Mesa::nova("parada");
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
    let modos = mesa.modos.clone();
    *ROTEIRO.lock().unwrap() = Some(Box::new(move |_| {
        let modo = modos.lock().unwrap().last().copied();
        let shot = EYES.read().map(|e| match modo {
            Some(StereoMode::Depth) => Shot::One {
                main: e.main,
                image: e.views[e.main.index()],
                views: e.views,
            },
            _ => Shot::Both { views: e.views },
        });
        (shot, CORES)
    }));
    mesa.configurar("enabled = true\n[stereo]\nmode = \"full\"\n");
    let vr = mesa.iniciar();
    let _seguindo = Seguindo::novo(1.0);
    for modo in [StereoMode::Full, StereoMode::Depth] {
        if modo == StereoMode::Depth {
            vr.command(Command::Stereo);
            ate("a troca", || {
                mesa.modos.lock().unwrap().last() == Some(&modo)
            });
        }
        for gerando in [false, true] {
            mesa.mais.store(gerando, SeqCst);
            mesa.mostrando(&vr, &jogo);
            jogo.andar(30);
            for ms in [200, 1000, 3000] {
                let vazios = mesa.vazios();
                let preso = mesa.trava.prender();
                let (inicio, quadros) = (Instant::now(), jogo.quadros.load(SeqCst));
                while inicio.elapsed() < Duration::from_millis(ms) {
                    recebe(1);
                }
                // Os primeiros já podiam estar a caminho.
                recebe(10);
                assert_eq!(jogo.quadros.load(SeqCst), quadros, "o jogo não travou");
                assert_eq!(mesa.vazios(), vazios, "piscou");
                assert!(estado().olhos.is_some(), "saiu da volta da cabeça");
                drop(preso);
                jogo.andar(10);
            }
            // Trocar de tamanho logo depois: os lugares são refeitos com imagens por devolver.
            for tamanho in [(400, 240), Video::default().tamanho] {
                let preso = mesa.trava.prender();
                recebe(3);
                drop(preso);
                jogo.pedir(Pedido::Mudar(Video {
                    tamanho,
                    ..Video::default()
                }));
                jogo.andar(10);
            }
        }
    }
    let fechando = Instant::now();
    drop(vr);
    // Com a validação na placa são 0,6 s por quadro: o fechamento passa do prazo do VR e termina sozinho.
    if apoio::prazo(1) > Duration::from_secs(1) {
        ate("a sessão fechar", || estado().vivos.is_empty());
        println!("fechou em {:.1?}", fechando.elapsed());
    }
    *ROTEIRO.lock().unwrap() = None;
    *mesa.profundidade.lock().unwrap() = None;
    jogo.conferir();
    mesa.conferir_limpo();
}
