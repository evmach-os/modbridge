//! A sessão contra o runtime falso.

use mb_vr::fake::FakeRuntime;
use mb_vr::math::{Pose, Quat, Vec3};
use mb_vr::origin::Posture;
use mb_vr::runtime::{BackendLayer, Grip, RuntimeEvent, SessionState};
use mb_vr::*;

fn abrir(rt: &FakeRuntime) -> VrSession {
    VrSession::open(&mut rt.clone(), SessionConfig::default()).unwrap()
}

fn desenhar(vr: &mut VrSession) -> Option<Frame> {
    let q = vr.begin_frame().unwrap()?;
    let mut camadas = Vec::new();
    if let (true, Some(views)) = (q.should_render, q.views) {
        for olho in Eye::BOTH {
            vr.acquire_eye(olho).unwrap();
            vr.release_eye(olho).unwrap();
        }
        camadas.push(Layer::Projection { views });
    }
    vr.end_frame(&camadas).unwrap();
    Some(q)
}

/// Sessões e swapchains que sobraram.
fn abertas(rt: &FakeRuntime) -> (u32, u32) {
    let e = rt.state();
    (e.open_sessions, e.live_swapchains)
}

fn sem_violacoes(rt: &FakeRuntime) {
    let e = rt.state();
    assert!(e.violations.is_empty(), "{:?}", e.violations);
}

fn perto(a: Vec3, b: Vec3) {
    assert!(a.distance(b) < 1e-4, "{a:?} != {b:?}");
}

#[test]
fn abre_e_fecha_20_vezes() {
    let rt = FakeRuntime::default();
    for i in 0..20 {
        let mut vr = abrir(&rt);
        for _ in 0..5 {
            assert!(desenhar(&mut vr).is_some());
        }
        assert_eq!(vr.phase(), Phase::Focused);
        // Metade fecha direito, metade é só descartada, uma delas no meio do quadro.
        if i % 2 == 0 {
            vr.close().unwrap();
        } else {
            if i == 7 {
                vr.begin_frame().unwrap();
                vr.acquire_eye(Eye::Left).unwrap();
            }
            drop(vr);
        }
        assert_eq!(abertas(&rt), (0, 0));
    }
    sem_violacoes(&rt);
}

/// Da sessão ao jogo: o corpo chega, sai aos poucos quando some ou é desligado, e uma falha dele não acaba com a sessão.
#[test]
fn o_corpo_chega_ao_jogo_e_sai_aos_poucos() {
    use mb_vr::body::{BodyInput, BodySlot, BodySupport};
    use mb_vr::fake::FakeBody;
    use mb_vr::head::{HeadSlot, HeadTracker};
    let rt = FakeRuntime::default();
    let head = rt.state().head.unwrap();
    let joints = FakeBody {
        head,
        yaw: 0.4,
        height: 1.7,
        hands: [Vec3::new(-0.2, 1.3, -0.3), Vec3::new(0.2, 1.3, -0.3)],
        elbows_out: 0.3,
        feet: [Vec3::ZERO; 2],
    }
    .joints();
    let seen = BodyInput {
        joints,
        ..Default::default()
    };
    {
        let mut e = rt.state();
        e.body = seen;
        (e.body_support.torso, e.body_support.legs) = (true, true);
    }
    let config = SessionConfig {
        posture: Posture::Standing,
        ..Default::default()
    };
    let mut vr = VrSession::open(&mut rt.clone(), config).unwrap();
    let (heads, slot) = (HeadSlot::new(), BodySlot::new());
    let mut tracker = HeadTracker::new(&heads).with_body(&slot);
    // O peso do tronco depois de tantos quadros a 120 Hz.
    let mut run = |tracker: &mut HeadTracker, frames: u32| {
        for _ in 0..frames {
            let frame = desenhar(&mut vr).unwrap();
            tracker.update(&vr, &frame);
        }
        slot.read().map_or(0.0, |b| b.torso.weight)
    };
    assert_eq!(run(&mut tracker, 60), 1.0);
    let body = slot.read().unwrap();
    assert!((body.yaw().unwrap().0 - 0.4).abs() < 1e-3);
    assert!(body.feet.iter().all(|f| f.weight == 1.0));

    // Sumiu no meio, e voltou.
    rt.state().body = BodyInput::default();
    let half = run(&mut tracker, 18);
    assert!((0.2..0.8).contains(&half), "{half}");
    assert_eq!(run(&mut tracker, 30), 0.0);
    assert_eq!(slot.read(), None);
    rt.state().body = seen;
    assert_eq!(run(&mut tracker, 60), 1.0);

    // Desligado, igual a não haver ninguém vendo.
    tracker.follow_body = false;
    let half = run(&mut tracker, 18);
    assert!((0.2..0.8).contains(&half), "{half}");
    assert_eq!(run(&mut tracker, 30), 0.0);
    tracker.follow_body = true;
    assert_eq!(run(&mut tracker, 60), 1.0);

    // Um erro só do corpo: ele sai e o resto continua.
    let erro = VrError::Misuse("teste");
    rt.state().fail_next = Some(("read_body", erro));
    assert_eq!(run(&mut tracker, 60), 0.0);
    assert!(heads.read().is_some());
    assert_eq!(vr.phase(), Phase::Focused);
    drop(vr);
    sem_violacoes(&rt);

    // Sem suporte, o corpo nem é pedido.
    let rt = FakeRuntime::default();
    rt.state().body = seen;
    assert_eq!(rt.state().body_support, BodySupport::default());
    let mut vr = abrir(&rt);
    desenhar(&mut vr);
    assert_eq!(desenhar(&mut vr).unwrap().body, BodyInput::default());
}

#[test]
fn fechar_antes_de_o_headset_ficar_pronto() {
    let rt = FakeRuntime::default();
    abrir(&rt).close().unwrap();
    sem_violacoes(&rt);
}

#[test]
fn runtime_ou_headset_ausente_da_erro_legivel() {
    let mut rt = FakeRuntime::default();
    for (erro, trecho) in [
        (
            VrError::RuntimeMissing("teste".into()),
            "nenhum runtime OpenXR ativo",
        ),
        (
            VrError::HeadsetMissing("Teste".into()),
            "não encontrou o headset",
        ),
    ] {
        rt.state().open_error = Some(erro);
        let e = VrSession::open(&mut rt, SessionConfig::default())
            .err()
            .unwrap();
        assert!(e.to_string().contains(trecho), "{e}");
    }
    // Depois de resolvido, abre.
    rt.state().open_error = None;
    assert!(desenhar(&mut abrir(&rt)).is_some());
}

#[test]
fn falha_ao_abrir_nao_deixa_nada_para_tras() {
    let rt = FakeRuntime::default();
    rt.state().fail_next = Some((
        "create_swapchain",
        VrError::Runtime {
            call: "xrCreateSwapchain",
            detail: "teste".into(),
        },
    ));
    assert!(VrSession::open(&mut rt.clone(), SessionConfig::default()).is_err());
    assert_eq!(abertas(&rt), (0, 0));
}

#[test]
fn perda_de_sessao_em_qualquer_chamada() {
    for chamada in [
        "poll_event",
        "wait_frame",
        "begin_frame",
        "locate_head",
        "locate_views",
        "read_input",
        "acquire",
        "release",
        "end_frame",
    ] {
        for (erro, motivo) in [
            (VrError::SessionLost, EndReason::SessionLost),
            (VrError::InstanceLost, EndReason::InstanceLost),
        ] {
            let rt = FakeRuntime::default();
            let mut vr = abrir(&rt);
            desenhar(&mut vr);
            desenhar(&mut vr);
            rt.state().fail_next = Some((chamada, erro));
            let mut erros = 0;
            if vr.begin_frame().unwrap().is_some() {
                erros += vr.acquire_eye(Eye::Left).is_err() as u32;
                erros += vr.release_eye(Eye::Left).is_err() as u32;
                erros += vr.end_frame(&[]).is_err() as u32;
                assert!(erros > 0, "{chamada}");
            }
            assert_eq!(vr.phase(), Phase::Ended(motivo), "{chamada}");
            // Usar depois de perdida não quebra nada.
            assert!(vr.begin_frame().unwrap().is_none());
            assert!(vr.acquire_eye(Eye::Left).unwrap_err().is_lost());
            assert!(vr.end_frame(&[]).unwrap_err().is_lost());
            drop(vr);
            // E outra sessão abre no lugar.
            assert!(desenhar(&mut abrir(&rt)).is_some(), "{chamada}");
        }
    }
}

#[test]
fn perda_avisada_pelo_runtime() {
    let rt = FakeRuntime::default();
    let mut vr = abrir(&rt);
    desenhar(&mut vr);
    rt.push_state(SessionState::LossPending);
    assert!(vr.begin_frame().unwrap().is_none());
    assert_eq!(vr.phase(), Phase::Ended(EndReason::SessionLost));
    vr.close().unwrap();
    sem_violacoes(&rt);
}

#[test]
fn sem_foco_desenha_mas_nao_recebe_controles() {
    let rt = FakeRuntime::default();
    rt.state().input.hands[1].trigger = 1.0;
    rt.state().input.hands[1].grip = Some(Grip::default());
    let mut vr = abrir(&rt);
    let q = desenhar(&mut vr).unwrap();
    assert_eq!(q.input.hand(Hand::Right).trigger, 1.0);

    rt.push_state(SessionState::Visible);
    let q = desenhar(&mut vr).unwrap();
    assert_eq!(vr.phase(), Phase::Visible);
    assert_eq!(q.input, InputState::default());
    assert!(q.views.is_some());
    assert_eq!(rt.state().last_layers.len(), 1);
    let v = Vibration {
        strength: 1.0,
        duration_ns: None,
        frequency: None,
    };
    vr.vibrate(Hand::Left, v).unwrap();
    assert!(rt.state().vibrations.is_empty());

    rt.push_state(SessionState::Focused);
    assert_eq!(
        desenhar(&mut vr).unwrap().input.hand(Hand::Right).trigger,
        1.0
    );
    vr.vibrate(Hand::Left, Vibration { strength: 7.0, ..v })
        .unwrap();
    assert_eq!(rt.state().vibrations, [(Hand::Left, v)]);
    sem_violacoes(&rt);
}

#[test]
fn tirar_e_recolocar_o_headset() {
    let rt = FakeRuntime::default();
    let mut vr = abrir(&rt);
    desenhar(&mut vr);
    rt.state().should_render = false;
    desenhar(&mut vr);
    assert!(rt.state().last_layers.is_empty());
    rt.push_state(SessionState::Stopping);
    assert!(vr.begin_frame().unwrap().is_none());
    assert_eq!(vr.phase(), Phase::Idle);
    assert!(vr.begin_frame().unwrap().is_none());

    rt.state().should_render = true;
    rt.push_state(SessionState::Ready);
    assert!(desenhar(&mut vr).is_some());
    assert_eq!(vr.phase(), Phase::Focused);
    vr.close().unwrap();
    sem_violacoes(&rt);
}

#[test]
fn sem_rastreamento_nao_ha_olhos_e_recentraliza_ao_voltar() {
    let rt = FakeRuntime::default();
    rt.state().head = None;
    let mut vr = abrir(&rt);
    let q = desenhar(&mut vr).unwrap();
    assert!(q.views.is_none() && q.head.is_none());
    rt.state().head = Some(Pose::new(Vec3::new(1.0, 1.2, 2.0), Quat::from_yaw(1.0)));
    let q = desenhar(&mut vr).unwrap();
    perto(q.head.unwrap().position, Vec3::ZERO);
}

#[test]
fn recentralizar_e_trocar_de_postura() {
    let rt = FakeRuntime::default();
    let mut vr = abrir(&rt);
    desenhar(&mut vr);
    let de_lado = Pose::new(Vec3::new(0.5, 1.4, -0.3), Quat::from_yaw(1.2));
    rt.state().head = Some(de_lado);
    // Sem pedir, o movimento aparece no jogo.
    let q = desenhar(&mut vr).unwrap();
    perto(q.head.unwrap().position, Vec3::new(0.5, -0.3, -0.3));

    vr.recenter();
    let q = desenhar(&mut vr).unwrap();
    perto(q.head.unwrap().position, Vec3::ZERO);
    assert!(q.head.unwrap().rotation.heading().abs() < 1e-4);
    let [e, d] = q.views.unwrap();
    perto(
        d.pose.position - e.pose.position,
        Vec3::new(0.063, 0.0, 0.0),
    );

    vr.set_posture(Posture::Standing).unwrap();
    let q = desenhar(&mut vr).unwrap();
    perto(q.head.unwrap().position, Vec3::new(0.0, 1.4, 0.0));
    sem_violacoes(&rt);
}

#[test]
fn recentralizar_pelo_headset_espera_a_hora_certa() {
    let rt = FakeRuntime::default();
    let mut vr = abrir(&rt);
    desenhar(&mut vr);
    rt.state().head = Some(Pose::new(Vec3::new(0.0, 1.7, 1.0), Quat::IDENTITY));
    rt.push(RuntimeEvent::RecenterPending {
        at_ns: rt.now_ns() + 20_000_000,
    });
    let z: Vec<f32> = (0..4)
        .map(|_| desenhar(&mut vr).unwrap().head.unwrap().position.z.round())
        .collect();
    assert_eq!(z, [1.0, 1.0, 0.0, 0.0]);
}

#[test]
fn velocidade_da_mao_e_calculada_quando_o_runtime_nao_informa() {
    let rt = FakeRuntime::default();
    let mut vr = abrir(&rt);
    let mut ultima = None;
    for i in 0..10 {
        rt.state().input.hands[0].grip = Some(Grip {
            pose: Pose::new(Vec3::new(i as f32 * 0.01, 1.0, 0.0), Quat::IDENTITY),
            ..Default::default()
        });
        ultima = desenhar(&mut vr);
    }
    let v = ultima
        .unwrap()
        .input
        .hand(Hand::Left)
        .grip
        .unwrap()
        .velocity
        .unwrap();
    assert!((v.x - 1.2).abs() < 1e-2 && v.y.abs() < 1e-3, "{v:?}");
}

#[test]
fn camada_quad() {
    let rt = FakeRuntime::default();
    let mut vr = abrir(&rt);
    let hud = vr.create_quad(640, 360).unwrap();
    let camada = Layer::Quad {
        quad: hud,
        pose: Pose::new(Vec3::new(0.0, 0.0, -2.0), Quat::IDENTITY),
        size: (1.6, 0.9),
        space: QuadSpace::World,
        alpha: Alpha::Premultiplied,
    };
    // Nunca desenhado: o runtime recusaria, então não vai.
    vr.begin_frame().unwrap();
    vr.end_frame(&[camada]).unwrap();
    assert!(rt.state().last_layers.is_empty());

    vr.begin_frame().unwrap();
    vr.acquire_quad(hud).unwrap();
    vr.release_quad(hud).unwrap();
    vr.end_frame(&[camada]).unwrap();
    // Sem desenhar de novo, continua aparecendo.
    vr.begin_frame().unwrap();
    vr.end_frame(&[camada]).unwrap();
    assert!(matches!(
        rt.state().last_layers[..],
        [BackendLayer::Quad {
            size: (1.6, 0.9),
            ..
        }]
    ));

    vr.destroy_quad(hud);
    vr.begin_frame().unwrap();
    assert!(vr.acquire_quad(hud).is_err());
    vr.end_frame(&[camada]).unwrap();
    assert!(rt.state().last_layers.is_empty());
    sem_violacoes(&rt);
}

#[test]
fn uso_errado_da_erro_e_o_quadro_continua() {
    let rt = FakeRuntime::default();
    let mut vr = abrir(&rt);
    assert!(matches!(vr.end_frame(&[]), Err(VrError::Misuse(_))));
    assert!(matches!(vr.acquire_eye(Eye::Left), Err(VrError::Misuse(_))));
    vr.begin_frame().unwrap();
    vr.acquire_eye(Eye::Left).unwrap();
    assert!(matches!(vr.acquire_eye(Eye::Left), Err(VrError::Misuse(_))));
    // Esqueceu de devolver a imagem e de terminar o quadro.
    assert!(vr.begin_frame().unwrap().is_some());
    vr.end_frame(&[]).unwrap();
    assert!(desenhar(&mut vr).is_some());
    sem_violacoes(&rt);
}
