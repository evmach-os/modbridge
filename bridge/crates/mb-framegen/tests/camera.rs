//! A câmera de cada quadro, com um Streamline falso.
#![cfg(all(windows, target_arch = "x86_64"))]

mod falsa;

use falsa::*;
use mb_framegen::{presenting_camera, presenting_frame, stop_watching_cameras, watch_cameras};

type SetConstants = unsafe extern "C" fn(*const Values, usize, usize) -> i32;
type SetMarker = unsafe extern "C" fn(u32, usize) -> i32;

/// `sl::Constants` até o campo de visão, em palavras de 32 bits.
#[repr(align(8))]
struct Values([u32; 0x1B4 / 4]);

fn values(forward: [f32; 3]) -> Values {
    let mut v = [0; 0x1B4 / 4];
    v[2..6].copy_from_slice(&[0xDCD3_5AD7, 0x4BAD_4E4A, 0xC4E0_0CA9, 0xFE3A_B29E]);
    v[6] = 2;
    v[0x184 / 4..][..3].copy_from_slice(&[0f32, 0.0, 1.0].map(f32::to_bits)); // para cima
    v[0x19C / 4..][..3].copy_from_slice(&forward.map(f32::to_bits));
    Values(v)
}

/// `sl::FrameToken`, como o Streamline o cria.
#[repr(C)]
struct Quadro {
    tabela: *const extern "C" fn(&Quadro) -> u32,
    proximo: usize,
    tipo: [u32; 4],
    versao: usize,
    numero: u32,
}

static TABELA: [extern "C" fn(&Quadro) -> u32; 1] = [numero];

extern "C" fn numero(q: &Quadro) -> u32 {
    q.numero
}

/// O jogo a 60 quadros por segundo com dois endereços em rodízio, e as câmeras paradas por `travada` ms: cada quadro mostrado nesse
/// tempo está sem a sua. Devolve quantos deles receberam a de outro quadro e quantos ficaram sem.
unsafe fn com_travada(constants: SetConstants, marker: SetMarker, travada: u32) -> (u32, u32) {
    let mut rodizio = [0, 1].map(|_| Quadro {
        tabela: TABELA.as_ptr(),
        proximo: 0,
        tipo: [0x830A_0F35, 0x4171_DB84, 0xB259_04A8, 0x189B_4906],
        versao: 1,
        numero: 0,
    });
    let olhar = |n: u32| [(n as f32 * 0.03).cos(), (n as f32 * 0.03).sin(), 0.0];
    let presas = travada.div_ceil(16);
    let (mut trocadas, mut faltaram) = (0, 0);
    for n in 0..100 + presas {
        let q = &mut rodizio[n as usize % 2];
        q.numero = n;
        let q = &raw const *q as usize;
        let presa = (20..20 + presas).contains(&n);
        // SAFETY: as funções falsas só somam os argumentos, e o quadro está vivo.
        unsafe {
            if !presa {
                constants(&values(olhar(n)), q, 5);
            }
            marker(4, q);
        }
        assert_eq!(presenting_frame(), Some(n as usize + 1));
        match presenting_camera() {
            Some(c) if c.forward != olhar(n) => trocadas += 1,
            None => faltaram += 1,
            Some(_) => assert!(!presa),
        }
    }
    assert_eq!(trocadas + faltaram, presas);
    (trocadas, faltaram)
}

#[test]
fn a_camera_e_a_do_quadro_mostrado() {
    assert!(watch_cameras().unwrap_err().contains("Streamline"));
    let dll = Dll::load("camera", "dlss", "sl.interposer.dll");
    assert!(watch_cameras().is_err(), "ainda sem os marcadores");
    dll.call1("pronta", 1);
    let address = dll.address("slSetConstants");
    let clean = bytes(address);
    watch_cameras().unwrap();
    assert_ne!(bytes(address), clean);
    watch_cameras().unwrap();

    // SAFETY: as funções falsas, com as assinaturas de verdade.
    let (constants, marker) = unsafe {
        let mut f = 0usize;
        let get: unsafe extern "C" fn(u32, *const i8, *mut usize) -> i32 =
            std::mem::transmute(dll.address("slGetFeatureFunction"));
        assert_eq!(get(4, c"slPCLSetMarker".as_ptr().cast(), &mut f), 0);
        (
            std::mem::transmute::<usize, SetConstants>(address),
            std::mem::transmute::<usize, SetMarker>(f),
        )
    };
    // SAFETY: idem.
    unsafe {
        let (a, b) = (values([0.0, 1.0, 0.0]), values([1.0, 0.0, 0.0]));
        let sum = |v: &Values| v.0.iter().map(|w| i64::from(*w)).sum::<i64>();
        assert_eq!(constants(&a, 0x100, 5), 9, "a resposta é a do Streamline");
        assert_eq!(dll.sum(), sum(&a) + 5, "os argumentos chegam iguais");
        assert_eq!(constants(&b, 0x200, 5), 9);
        assert_eq!(presenting_camera(), None);
        // O quadro 0x200 já foi montado, mas o que aparece é o 0x100.
        assert_eq!(marker(4, 0x100), 7);
        let shown = presenting_camera().unwrap();
        assert_eq!(
            (shown.forward, shown.up),
            ([0.0, 1.0, 0.0], [0.0, 0.0, 1.0])
        );
        // Outros marcadores não contam.
        marker(0, 0x200);
        assert_eq!(presenting_camera().unwrap().forward, [0.0, 1.0, 0.0]);
        marker(4, 0x200);
        assert_eq!(presenting_camera().unwrap().forward, [1.0, 0.0, 0.0]);

        for travada in [50, 200, 1000] {
            let (trocadas, _) = com_travada(constants, marker, travada);
            assert_eq!(trocadas, 0, "{travada} ms: câmera de outro quadro");
        }

        stop_watching_cameras();
        assert_eq!(presenting_camera(), None);
        assert_eq!(constants(&a, 0x300, 5), 9);
        // Ligar de novo não traz nada de antes.
        watch_cameras().unwrap();
        marker(4, 0x300);
        assert_eq!(presenting_camera(), None);
    }
}
