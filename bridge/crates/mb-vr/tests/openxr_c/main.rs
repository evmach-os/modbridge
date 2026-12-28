//! O backend OpenXR de verdade contra um runtime falso escrito na interface C, com texturas
//! reais do D3D12. Pega o que o runtime falso em Rust não vê: estruturas mal preenchidas,
//! caminhos de botões inválidos, ordem de destruição e vazamentos.
#![cfg(windows)]

#[path = "../../examples/vr-teste/cena.rs"]
#[allow(dead_code)]
mod cena;
#[path = "../../examples/vr-teste/gpu.rs"]
mod gpu;
#[path = "../../examples/vr-teste/programa.rs"]
#[allow(dead_code)]
mod programa;
#[allow(dead_code)] // o mb-vr-d3d12 também usa este arquivo
mod runtime;

use std::sync::{Mutex, MutexGuard};

use gpu::Gpu;
use mb_vr::math::{Pose, Quat, Vec3};
use mb_vr::openxr::OpenXrRuntime;
use mb_vr::*;
use runtime::{estado, zerar};
use windows::Win32::Graphics::Dxgi::Common::DXGI_FORMAT;

/// O runtime falso é global, como o de verdade: um teste por vez.
static UM_POR_VEZ: Mutex<()> = Mutex::new(());

fn preparar() -> (MutexGuard<'static, ()>, Gpu) {
    let vez = UM_POR_VEZ.lock().unwrap_or_else(|e| e.into_inner());
    let gpu = Gpu::nova(None, false).unwrap();
    // SAFETY: device válido.
    let luid = unsafe { gpu.device.GetAdapterLuid() };
    zerar((luid.LowPart, luid.HighPart));
    (vez, gpu)
}

fn conectar() -> Result<OpenXrRuntime> {
    // SAFETY: o runtime falso segue a especificação no que este crate usa e vive para sempre.
    unsafe { OpenXrRuntime::connect_with("Teste", runtime::get_proc) }
}

fn abrir(gpu: &Gpu) -> VrSession {
    let mut rt = conectar().unwrap();
    rt.set_graphics(&gpu.device, &gpu.queue);
    VrSession::open(&mut rt, SessionConfig::default()).unwrap()
}

fn conferir_limpo() {
    let e = estado();
    assert!(e.violacoes.is_empty(), "{:#?}", e.violacoes);
    assert!(e.vivos.is_empty(), "sobraram objetos: {:?}", e.vivos);
}

#[test]
fn abre_desenha_e_fecha_20_vezes() {
    let (_vez, mut gpu) = preparar();
    for ciclo in 0..20 {
        let mut vr = abrir(&gpu);
        let formato = DXGI_FORMAT(vr.info().format as i32);
        let cena = cena::Cena::nova(&gpu, vr.eye_size(), formato).unwrap();
        let caixas = cena::mundo(-1.2, 0.0);
        let hud = vr.create_quad(64, 32).unwrap();
        let mut fotos = Vec::new();
        for n in 0..4 {
            let q = vr.begin_frame().unwrap().unwrap();
            let views = q.views.unwrap();
            for olho in Eye::BOTH {
                let alvo = vr.acquire_eye(olho).unwrap();
                let t = alvo.texture.unwrap();
                cena.desenhar(&mut gpu, &t, &views[olho.index()], caixas.iter())
                    .unwrap();
                if ciclo == 0 && n == 0 {
                    fotos.push(gpu.ler(&t, false).unwrap());
                }
                vr.release_eye(olho).unwrap();
            }
            if n == 0 {
                let alvo = vr.acquire_quad(hud).unwrap();
                cena.desenhar_hud(&mut gpu, &alvo.texture.unwrap(), (64, 32))
                    .unwrap();
                vr.release_quad(hud).unwrap();
            }
            vr.end_frame(&[
                Layer::Projection { views },
                Layer::Quad {
                    quad: hud,
                    pose: Pose::new(Vec3::new(0.0, 0.0, -2.0), Quat::IDENTITY),
                    size: (1.6, 0.9),
                    space: if n % 2 == 0 {
                        QuadSpace::World
                    } else {
                        QuadSpace::Head
                    },
                    alpha: Alpha::Straight,
                },
            ])
            .unwrap();
        }
        assert_eq!(vr.phase(), Phase::Focused);
        if ciclo == 0 {
            // Os dois olhos têm imagem, e não a mesma.
            assert!(
                fotos[0]
                    .as_chunks::<4>()
                    .0
                    .iter()
                    .any(|p| p[..3] == [255, 0, 0])
            );
            assert_ne!(fotos[0], fotos[1]);
            use ::openxr::CompositionLayerFlags as F;
            let reto = F::BLEND_TEXTURE_SOURCE_ALPHA | F::UNPREMULTIPLIED_ALPHA;
            assert_eq!(estado().camadas, 2);
            assert_eq!(estado().quad, Some((1.6, 0.9, reto)));
        }
        if ciclo % 2 == 0 {
            vr.close().unwrap();
        } else {
            drop(vr);
        }
        conferir_limpo();
    }
    assert_eq!(estado().quadros_com_camada, 80);
}

#[test]
fn controles_poses_e_vibracao() {
    let (_vez, gpu) = preparar();
    let mut vr = abrir(&gpu);
    for _ in 0..2 {
        vr.begin_frame().unwrap().unwrap();
        vr.end_frame(&[]).unwrap();
    }
    let q = vr.begin_frame().unwrap().unwrap();
    // O runtime falso põe a cabeça em (1, 1.5, 2) girada; recentralizado, vira a origem.
    assert!(q.head.unwrap().position.length() < 1e-4);
    assert!(q.head.unwrap().rotation.heading().abs() < 1e-4);
    let [e, d] = q.views.unwrap();
    let ipd = d.pose.position - e.pose.position;
    assert!(
        (ipd - Vec3::new(0.064, 0.0, 0.0)).length() < 1e-4,
        "{ipd:?}"
    );
    assert!(e.fov.left < -0.9 && e.fov.right > 0.6 && e.fov.up > 0.0 && e.fov.down < 0.0);

    let (l, r) = (*q.input.hand(Hand::Left), *q.input.hand(Hand::Right));
    assert_eq!((l.trigger, r.trigger), (0.25, 0.75));
    assert_eq!((l.squeeze, r.squeeze), (0.25, 0.75));
    assert_eq!(r.stick, [0.5, -0.5]);
    assert!(l.primary && !r.primary);
    assert!(l.menu && !r.menu);
    assert!(l.touch.trigger && l.touch.thumbrest);
    // A mão falsa fica 40 cm à frente da cabeça, 20 cm para o lado dela.
    let g = r.grip.unwrap();
    assert!(
        g.pose.position.distance(Vec3::new(0.2, 0.0, -0.4)) < 1e-4,
        "{g:?}"
    );
    assert_eq!(g.velocity, Some(Vec3::new(1.0, 2.0, 3.0)));
    assert_eq!(g.angular_velocity, None);
    assert!(r.aim.is_some());

    let v = Vibration {
        strength: 0.5,
        duration_ns: Some(10_000_000),
        frequency: None,
    };
    vr.vibrate(Hand::Right, v).unwrap();
    vr.vibrate(
        Hand::Left,
        Vibration {
            duration_ns: None,
            ..v
        },
    )
    .unwrap();
    vr.stop_vibration(Hand::Left).unwrap();
    assert_eq!(
        estado().vibracoes,
        [
            ("/user/hand/right".into(), 10_000_000, 0.5),
            ("/user/hand/left".into(), -1, 0.5)
        ]
    );
    vr.end_frame(&[]).unwrap();
    drop(vr);
    conferir_limpo();
}

#[test]
fn sem_headset_e_placa_errada_dao_mensagem() {
    let (_vez, gpu) = preparar();
    estado().sem_headset = true;
    let e = conectar().err().unwrap();
    assert!(
        matches!(&e, VrError::HeadsetMissing(r) if r.contains("Runtime C")),
        "{e:?}"
    );
    conferir_limpo();

    zerar((1, 2));
    let mut rt = conectar().unwrap();
    assert!(matches!(
        VrSession::open(&mut rt, SessionConfig::default()),
        Err(VrError::Misuse(_))
    ));
    rt.set_graphics(&gpu.device, &gpu.queue);
    let e = VrSession::open(&mut rt, SessionConfig::default())
        .err()
        .unwrap();
    assert!(e.to_string().contains("outra placa de vídeo"), "{e}");
    drop(rt);
    conferir_limpo();
}

#[test]
fn sessao_perdida_e_reaberta() {
    let (_vez, gpu) = preparar();
    let mut vr = abrir(&gpu);
    vr.begin_frame().unwrap().unwrap();
    vr.end_frame(&[]).unwrap();
    estado().perder_sessao = true;
    assert!(vr.begin_frame().unwrap().is_none());
    assert_eq!(vr.phase(), Phase::Ended(EndReason::SessionLost));
    drop(vr);
    conferir_limpo();
    estado().perder_sessao = false;
    assert!(abrir(&gpu).begin_frame().unwrap().is_some());
    conferir_limpo();
}

#[test]
fn imagem_presa_no_compositor_nao_trava_nem_entra_em_panico() {
    let (_vez, gpu) = preparar();
    let mut vr = abrir(&gpu);
    vr.begin_frame().unwrap().unwrap();
    estado().espera_estoura = true;
    assert!(
        vr.acquire_eye(Eye::Left)
            .unwrap_err()
            .to_string()
            .contains("1 s")
    );
    vr.end_frame(&[]).unwrap();
    // Quando solta, vale a mesma imagem, sem pegar outra.
    estado().espera_estoura = false;
    vr.begin_frame().unwrap().unwrap();
    vr.acquire_eye(Eye::Left).unwrap();
    vr.release_eye(Eye::Left).unwrap();
    vr.end_frame(&[]).unwrap();
    drop(vr);
    conferir_limpo();
}

/// A tela curva só existe quando o runtime oferece a extensão.
#[test]
fn camada_curva_so_com_suporte() {
    for oferece in [false, true] {
        let (_vez, gpu) = preparar();
        estado().cilindro = oferece;
        let mut vr = abrir(&gpu);
        assert_eq!(vr.info().curved_layers, oferece);
        let quad = vr.create_quad(64, 32).unwrap();
        vr.begin_frame().unwrap().unwrap();
        vr.acquire_quad(quad).unwrap();
        vr.release_quad(quad).unwrap();
        vr.end_frame(&[Layer::Cylinder {
            quad,
            pose: Pose::IDENTITY,
            radius: 2.0,
            angle: 1.0,
            aspect: 2.0,
            space: QuadSpace::World,
            alpha: Alpha::Opaque,
        }])
        .unwrap();
        assert_eq!(estado().curva, oferece.then_some((2.0, 1.0, 2.0)));
        assert_eq!(estado().camadas, oferece as u32);
        drop(vr);
        conferir_limpo();
    }
}

/// Um quadro inteiro, devolvendo o que o runtime disse do corpo.
fn ver_corpo(vr: &mut VrSession) -> body::BodyInput {
    let q = vr.begin_frame().unwrap().unwrap();
    vr.end_frame(&[]).unwrap();
    q.body
}

fn corpo_de_teste() -> body::BodyInput {
    let cabeca = Pose::new(Vec3::new(1.0, 1.6, 2.0), Quat::from_yaw(0.8));
    *runtime::CABECA.lock().unwrap() = Some(cabeca);
    let mao = |x| cabeca.transform_point(Vec3::new(x, -0.4, -0.3));
    let modelo = mb_vr::fake::FakeBody {
        head: cabeca,
        yaw: 0.8,
        height: 1.6,
        hands: [mao(-0.2), mao(0.2)],
        elbows_out: 0.3,
        feet: [Vec3::ZERO; 2],
    };
    let mut corpo = body::BodyInput {
        joints: modelo.joints(),
        ..Default::default()
    };
    corpo.trackers[body::tracker::WAIST] =
        corpo.joints[body::joint::HIPS].map(|p| Pose::new(p, Quat::from_yaw(0.8)));
    *runtime::corpo() = runtime::Corpo {
        pontos: corpo,
        ativo: true,
        confianca: 0.8,
        medida: 1,
    };
    corpo
}

/// Cada combinação que um runtime pode oferecer: a sessão usa o que há e nunca falha por causa do corpo.
#[test]
fn o_corpo_vem_de_onde_o_runtime_oferece() {
    use body::joint;
    for (corpo, rastreadores) in [
        (None, false),
        (Some(false), false),
        (Some(true), false),
        (None, true),
        (Some(true), true),
    ] {
        let (_vez, gpu) = preparar();
        let certo = corpo_de_teste();
        (estado().corpo, estado().rastreadores) = (corpo, rastreadores);
        let mut vr = abrir(&gpu);
        let suporte = vr.info().body;
        assert_eq!(suporte.torso, corpo.is_some());
        assert_eq!(suporte.legs, corpo == Some(true));
        assert_eq!(suporte.trackers, rastreadores);
        assert_eq!(estado().fidelidade.is_some(), corpo == Some(true));
        ver_corpo(&mut vr);
        let visto = ver_corpo(&mut vr);
        for (i, (visto, certo)) in visto.joints.iter().zip(certo.joints).enumerate() {
            let deve = corpo == Some(true) || corpo.is_some() && i < joint::THIGH;
            assert_eq!(visto.is_some(), deve, "{corpo:?} {i}");
            if let Some(p) = visto {
                let certo = vr
                    .origin()
                    .from_base(Pose::new(certo.unwrap(), Quat::IDENTITY));
                assert!(p.distance(certo.position) < 1e-3, "{i}: {p:?}");
            }
        }
        let presos = visto.trackers.map(|t| t.is_some());
        assert_eq!(presos[0], rastreadores);
        assert!(!presos[1..].contains(&true));
        // Escondidos, sem confiança ou com a medida errada: nada.
        for (ativo, confianca, medida) in [
            (false, 1.0, 1),
            (true, 0.0, 1),
            (true, f32::NAN, 1),
            (true, 1.0, 3),
        ] {
            let mut c = runtime::corpo();
            (c.ativo, c.confianca, c.medida) = (ativo, confianca, medida);
            drop(c);
            let nada = ver_corpo(&mut vr).joints.iter().all(Option::is_none);
            assert!(nada || medida == 3 && corpo == Some(false));
        }
        drop(vr);
        conferir_limpo();
    }
    *runtime::CABECA.lock().unwrap() = None;
}

/// O runtime diz que tem e não tem: a sessão abre igual, sem o corpo.
#[test]
fn um_corpo_recusado_nao_impede_o_vr() {
    for sem_suporte in [true, false] {
        let (_vez, gpu) = preparar();
        {
            let mut e = estado();
            (e.corpo, e.rastreadores) = (Some(true), !sem_suporte);
            (e.corpo_sem_suporte, e.recusa_o_corpo) = (sem_suporte, !sem_suporte);
        }
        let mut vr = abrir(&gpu);
        assert!(!vr.info().body.any());
        assert_eq!(ver_corpo(&mut vr), body::BodyInput::default());
        drop(vr);
        conferir_limpo();
    }
}

/// O laço do programa de teste inteiro: cena, HUD, mãos, PNG e a troca de postura. O runtime
/// falso mantém o botão de menu apertado, e segurar 0,6 s é o gesto de sair.
#[test]
fn programa_de_teste_roda_e_sai_segurando_o_menu() {
    let (_vez, mut gpu) = preparar();
    let mut vr = abrir(&gpu);
    let pasta = std::env::temp_dir().join(format!("mb-vr-teste-{}", std::process::id()));
    let opcoes = programa::Opcoes {
        png: Some(pasta.clone()),
        ..Default::default()
    };
    // Tempo zero: grava os PNGs e termina no primeiro quadro.
    let fim = programa::rodar(&opcoes, &mut gpu, &mut vr, Some(0.0)).unwrap();
    assert_eq!(fim.quadros, 1);
    // O botão X também está sempre apertado: cada chamada troca a postura uma vez.
    assert_eq!(vr.posture(), mb_vr::origin::Posture::Standing);
    for nome in ["olho-esquerdo.png", "olho-direito.png"] {
        assert!(std::fs::metadata(pasta.join(nome)).unwrap().len() > 1000);
    }
    std::fs::remove_dir_all(&pasta).unwrap();

    let fim = programa::rodar(&Default::default(), &mut gpu, &mut vr, None).unwrap();
    assert!((50..70).contains(&fim.quadros), "{}", fim.quadros);
    assert_eq!(vr.posture(), mb_vr::origin::Posture::Seated);
    assert!(!estado().vibracoes.is_empty());
    vr.close().unwrap();
    conferir_limpo();
}
