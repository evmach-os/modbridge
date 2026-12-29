//! O HUD que o ModBridge desenha, do número do jogo até a imagem do headset.

use mb_vr_d3d12::Log;
use mb_vr_d3d12::wrist::{Layout, Look, STATUS, Slate, Status as Numeros};

use super::*;

static FOLHA: Slate = Slate::new();
static LUGARES: Layout = Layout {
    patches: &STATUS,
    look: Look::Hologram,
    tapped: |_| (),
    strip: None,
    hidden: || None,
};

/// Sem mão à vista, ele fica no painel diante da pessoa; a barra da vida muda com o número.
#[test]
fn o_nosso_hud_chega_ao_headset() {
    let mut mesa = Mesa::nova("hud");
    mesa.configurar("enabled = true\n");
    let jogo = Jogo::abrir(Video::default());
    let vr = mesa.iniciar();
    mesa.mostrando(&vr, &jogo);
    let linhas = mesa.linhas.clone();
    let log = Log::new(move |l| linhas.lock().unwrap().push(l.into()));
    FOLHA.start(log).unwrap();
    let mut vida = |life: f32| {
        FOLHA.write(Numeros {
            life,
            ..Numeros::default()
        });
        // O desenho é refeito em outra thread: só vale a foto da folha nova, demore o que demorar.
        let antes = mesa.camada.lock().unwrap().clone().map(|c| c.texture);
        ate("a folha nova", || {
            jogo.andar(1);
            FOLHA
                .overlay(&LUGARES)
                .is_some_and(|c| Some(c.texture) != antes)
        });
        *mesa.camada.lock().unwrap() = FOLHA.overlay(&LUGARES);
        for _ in 0..10 {
            jogo.andar(2);
        }
        let foto = mesa.foto();
        foto.gravar("hud.png");
        let [l, t, w, h] = STATUS[0].from;
        let (largura, altura) = foto.tamanho;
        let em = |parte: f32| {
            let x = (l + w * parte) * largura as f32;
            foto.ponto(x as u32, ((t + h / 2.0) * altura as f32) as u32)
        };
        [em(0.25), em(0.75)]
    };
    let [cheia, tambem] = vida(1.0);
    assert_eq!(cheia, tambem);
    let [_, vazia] = vida(0.6);
    assert_ne!(vazia, cheia, "a barra não andou");
    FOLHA.wipe();
    assert!(FOLHA.overlay(&LUGARES).is_none());
    drop(vr);
    *mesa.camada.lock().unwrap() = None;
    jogo.conferir();
}
