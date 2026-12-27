//! Os três modos: sessão no headset, abrir e fechar várias vezes, e sem headset.

use std::error::Error;
use std::path::{Path, PathBuf};
use std::process::ExitCode;
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::{Duration, Instant};

use mb_vr::fake::quest3_fov;
use mb_vr::gesture::{Hold, HoldEvent, Zone, ZoneEvent, ZoneTracker, body_from_head};
use mb_vr::math::{Pose, Quat, Vec3};
use mb_vr::openxr::OpenXrRuntime;
use mb_vr::origin::Posture;
use mb_vr::runtime::Grip;
use mb_vr::*;
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::System::Console::SetConsoleCtrlHandler;

use crate::cena::{Caixa, Cena, MARCADORES, maos, mundo};
use crate::gpu::Gpu;

const AJUDA: &str = "\
Teste de VR do ModBridge

  vr-teste                 cena no headset até apertar Ctrl+C ou segurar o botão de menu
  vr-teste --ciclos 20     abre e fecha a sessão 20 vezes
  vr-teste --sem-headset   desenha os dois olhos sem OpenXR e grava em PNG

Opções:
  --segundos N   fecha sozinho depois de N segundos (nos ciclos, o tempo de cada um; padrão 3)
  --png PASTA    grava os dois olhos em PNG (no headset, aos 5 segundos ou no fim)
  --em-pe        começa em pé, com o chão real (padrão: sentado)
  --depurar      liga a camada de depuração do Direct3D 12

No headset: A recentraliza, X troca sentado e em pé, gatilho vibra, menu (segurar) sai.
As mãos ficam verdes perto do quadril.";

/// Altura dos olhos sentado, para pôr o chão da cena no lugar.
const OLHOS_SENTADO: f32 = 1.2;
const HUD: (u32, u32) = (640, 360);

static PARAR: AtomicBool = AtomicBool::new(false);

pub type Resultado<T> = Result<T, Box<dyn Error>>;

#[derive(Default)]
pub struct Opcoes {
    pub sem_headset: bool,
    pub ciclos: Option<u32>,
    pub segundos: Option<f32>,
    pub png: Option<PathBuf>,
    pub em_pe: bool,
    pub depurar: bool,
}

fn ler_opcoes() -> Resultado<Option<Opcoes>> {
    let mut o = Opcoes::default();
    let mut args = std::env::args().skip(1);
    while let Some(a) = args.next() {
        let mut valor = || args.next().ok_or(format!("falta o valor de {a}"));
        match a.as_str() {
            "--sem-headset" => o.sem_headset = true,
            "--ciclos" => o.ciclos = Some(valor()?.parse()?),
            "--segundos" => o.segundos = Some(valor()?.parse()?),
            "--png" => o.png = Some(valor()?.into()),
            "--em-pe" => o.em_pe = true,
            "--depurar" => o.depurar = true,
            "--ajuda" | "--help" | "-h" => return Ok(None),
            _ => return Err(format!("opção desconhecida: {a} (veja --ajuda)").into()),
        }
    }
    Ok(Some(o))
}

pub fn main() -> ExitCode {
    tracing_subscriber::fmt()
        .with_target(false)
        .without_time()
        .init();
    unsafe extern "system" fn ao_parar(_: u32) -> windows::core::BOOL {
        PARAR.store(true, Ordering::Relaxed);
        true.into()
    }
    // SAFETY: a função só escreve num atômico.
    let _ = unsafe { SetConsoleCtrlHandler(Some(ao_parar), true) };
    let r = ler_opcoes().and_then(|o| match o {
        None => {
            println!("{AJUDA}");
            Ok(())
        }
        Some(o) if o.sem_headset => sem_headset(&o),
        Some(o) => no_headset(&o),
    });
    match r {
        Ok(()) => ExitCode::SUCCESS,
        Err(e) => {
            eprintln!("\nNão deu: {e}.");
            ExitCode::FAILURE
        }
    }
}

// ---------------------------------------------------------------- no headset

fn no_headset(o: &Opcoes) -> Resultado<()> {
    let mut gpu = None;
    let Some(ciclos) = o.ciclos else {
        return uma_sessao(o, &mut gpu, o.segundos).map(drop);
    };
    for i in 1..=ciclos {
        let inicio = Instant::now();
        let quadros = uma_sessao(o, &mut gpu, Some(o.segundos.unwrap_or(3.0)))
            .map_err(|e| format!("falhou no ciclo {i} de {ciclos}: {e}"))?;
        if PARAR.load(Ordering::Relaxed) {
            println!("Parado no ciclo {i} de {ciclos}.");
            return Ok(());
        }
        if quadros == 0 {
            return Err(format!("ciclo {i}: nenhum quadro. O headset está na cabeça?").into());
        }
        println!(
            "Ciclo {i} de {ciclos}: {quadros} quadros, {:.1} s",
            inicio.elapsed().as_secs_f32()
        );
    }
    println!("Abriu e fechou {ciclos} vezes sem falha.");
    Ok(())
}

/// Conecta, desenha e encerra. Se a conexão cair, espera o headset voltar.
fn uma_sessao(o: &Opcoes, gpu: &mut Option<Gpu>, segundos: Option<f32>) -> Resultado<u32> {
    let mut quadros = 0;
    let mut caiu: Option<Instant> = None;
    loop {
        let r = OpenXrRuntime::connect("ModBridge VR Teste");
        let mut rt = match r {
            Ok(rt) => rt,
            // Depois de uma queda, o headset pode demorar a voltar.
            Err(e) if caiu.is_some_and(|c| c.elapsed().as_secs() < 60) => {
                if PARAR.load(Ordering::Relaxed) {
                    return Ok(quadros);
                }
                println!("Esperando o headset: {e}");
                std::thread::sleep(Duration::from_secs(3));
                continue;
            }
            Err(e) => return Err(e.into()),
        };
        // O device continua o mesmo entre as sessões, como num jogo.
        let gpu = match gpu {
            Some(g) => g,
            None => gpu.insert(Gpu::nova(Some(rt.adapter_luid()), o.depurar)?),
        };
        rt.set_graphics(&gpu.device, &gpu.queue);
        let mut vr = VrSession::open(
            &mut rt,
            SessionConfig {
                posture: if o.em_pe {
                    Posture::Standing
                } else {
                    Posture::Seated
                },
                ..Default::default()
            },
        )?;
        let (w, h) = vr.eye_size();
        println!(
            "{} | {} | {} | {w}x{h} por olho | formato {} | chão {}",
            vr.info().runtime,
            vr.info().headset,
            gpu.nome,
            vr.info().format,
            if vr.info().has_stage {
                "conhecido"
            } else {
                "estimado"
            },
        );
        let fim = rodar(o, gpu, &mut vr, segundos)?;
        quadros += fim.quadros;
        for a in gpu.avisos() {
            println!("Direct3D: {a}");
        }
        match vr.phase() {
            Phase::Ended(EndReason::SessionLost | EndReason::InstanceLost) => {
                println!("A sessão caiu. Tentando de novo por até 1 minuto (Ctrl+C para sair).");
                caiu = Some(Instant::now());
            }
            _ => {
                vr.close()?;
                return Ok(quadros);
            }
        }
    }
}

pub struct Fim {
    pub quadros: u32,
}

pub fn rodar(
    o: &Opcoes,
    gpu: &mut Gpu,
    vr: &mut VrSession,
    segundos: Option<f32>,
) -> Resultado<Fim> {
    let formato = DXGI_FORMAT(vr.info().format as i32);
    let cena = Cena::nova(gpu, vr.eye_size(), formato)?;
    let r = laco(o, gpu, vr, &cena, segundos);
    // A cena não pode sumir com a GPU ainda desenhando.
    gpu.esperar()?;
    r
}

fn laco(
    o: &Opcoes,
    gpu: &mut Gpu,
    vr: &mut VrSession,
    cena: &Cena,
    segundos: Option<f32>,
) -> Resultado<Fim> {
    let hud = vr.create_quad(HUD.0, HUD.1)?;
    let mut hud_pronto = false;
    let mut zonas = [ZoneTracker::default(), ZoneTracker::default()];
    let mut sair = Hold::new(600_000_000);
    let mut antes = InputState::default();
    let mut fase = None;
    let mut medida = Medida::default();
    let mut fim = Fim { quadros: 0 };
    let mut comeco: Option<Instant> = None;
    let mut png = o.png.clone();
    let mut parado = Instant::now();

    loop {
        let agora = vr.phase();
        if fase.replace(agora) != Some(agora) {
            println!("Estado: {}", nome_da_fase(agora));
        }
        let passou = comeco.map_or(0.0, |c| c.elapsed().as_secs_f32());
        let acabou = segundos.is_some_and(|s| passou >= s);
        if PARAR.load(Ordering::Relaxed) {
            return Ok(fim);
        }
        let Some(q) = vr.begin_frame()? else {
            if matches!(vr.phase(), Phase::Ended(_)) {
                return Ok(fim);
            }
            // Com tempo marcado, não espera para sempre alguém pôr o headset.
            if segundos.is_some() && parado.elapsed().as_secs() > 30 {
                return Ok(fim);
            }
            std::thread::sleep(Duration::from_millis(5));
            continue;
        };
        parado = Instant::now();
        let trabalho = Instant::now();
        let mut camadas = Vec::new();
        if let (true, Some(views)) = (q.should_render, q.views) {
            comeco.get_or_insert_with(Instant::now);
            fim.quadros += 1;
            let destaque = em_zona(&q, &mut zonas, vr)?;
            let (chao, olhos) = match vr.posture() {
                Posture::Seated => (-OLHOS_SENTADO, 0.0),
                Posture::Standing => (0.0, 1.6),
            };
            let caixas: Vec<Caixa> = mundo(chao, olhos)
                .into_iter()
                .chain(maos(&q.input, destaque))
                .collect();
            let gravar = png.is_some() && (passou > 5.0 || acabou);
            let mut fotos = Vec::new();
            for olho in Eye::BOTH {
                let alvo = vr.acquire_eye(olho)?;
                if let Some(t) = &alvo.texture {
                    cena.desenhar(gpu, t, &views[olho.index()], caixas.iter())?;
                    if gravar {
                        fotos.push(gpu.ler(t, matches!(vr.info().format, 87 | 91))?);
                    }
                }
                vr.release_eye(olho)?;
            }
            if gravar && let Some(pasta) = png.take() {
                gravar_olhos(&pasta, vr.eye_size(), &fotos)?;
            }
            if !std::mem::replace(&mut hud_pronto, true) {
                let alvo = vr.acquire_quad(hud)?;
                if let Some(t) = &alvo.texture {
                    cena.desenhar_hud(gpu, t, HUD)?;
                }
                vr.release_quad(hud)?;
            }
            camadas.push(Layer::Projection { views });
            // À esquerda, virado para o usuário: 80 x 45 cm.
            camadas.push(Layer::Quad {
                quad: hud,
                pose: Pose::new(Vec3::new(-0.9, olhos, -1.2), Quat::from_yaw(0.64)),
                size: (0.8, 0.45),
                space: QuadSpace::World,
                alpha: Alpha::Premultiplied,
            });
        }
        vr.end_frame(&camadas)?;
        let chao = match vr.posture() {
            Posture::Seated => -OLHOS_SENTADO,
            Posture::Standing => 0.0,
        };
        medida.quadro(&q, trabalho.elapsed(), chao);

        let (e, d) = (*q.input.hand(Hand::Left), *q.input.hand(Hand::Right));
        if d.primary && !antes.hand(Hand::Right).primary {
            vr.recenter();
            println!("Recentralizado.");
        }
        if e.primary && !antes.hand(Hand::Left).primary {
            let nova = match vr.posture() {
                Posture::Seated => Posture::Standing,
                Posture::Standing => Posture::Seated,
            };
            vr.set_posture(nova)?;
            println!("Postura: {nova:?}");
        }
        for mao in Hand::BOTH {
            let forca = q.input.hand(mao).trigger;
            if forca > 0.1 {
                vibrar(vr, mao, forca, 20)?;
            }
        }
        match sair.update(q.display_time_ns, e.menu || d.menu, false) {
            Some(HoldEvent::Progress(p)) => vibrar(vr, Hand::Left, p, 20)?,
            Some(HoldEvent::Activated) => return Ok(fim),
            _ => {}
        }
        antes = q.input;
        if acabou {
            return Ok(fim);
        }
    }
}

fn vibrar(vr: &mut VrSession, mao: Hand, strength: f32, ms: i64) -> mb_vr::Result<()> {
    vr.vibrate(
        mao,
        Vibration {
            strength,
            duration_ns: Some(ms * 1_000_000),
            frequency: None,
        },
    )
}

/// Duas zonas de exemplo no quadril: avisa com uma vibração leve ao entrar.
fn em_zona(q: &Frame, zonas: &mut [ZoneTracker; 2], vr: &mut VrSession) -> Resultado<[bool; 2]> {
    let quadril = |id, x| Zone {
        id,
        center: Vec3::new(x, -0.65, -0.05),
        enter_radius: 0.13,
        exit_radius: 0.18,
    };
    let lista = [quadril(1, 0.2), quadril(2, -0.2)];
    let mut dentro = [false; 2];
    for mao in Hand::BOTH {
        let ponto = q.head.zip(q.input.hand(mao).grip).map(|(cabeca, g)| {
            body_from_head(cabeca)
                .inverse()
                .transform_point(g.pose.position)
        });
        let z = &mut zonas[mao.index()];
        if let Some(ZoneEvent::Entered(_)) = z.update(&lista, ponto) {
            vibrar(vr, mao, 0.3, 30)?;
        }
        dentro[mao.index()] = z.active().is_some();
    }
    Ok(dentro)
}

fn nome_da_fase(f: Phase) -> &'static str {
    match f {
        Phase::Idle => "esperando o headset ser colocado",
        Phase::Synchronized => "sincronizado, ainda sem imagem",
        Phase::Visible => "aparece, mas sem foco (menu do headset aberto?)",
        Phase::Focused => "em uso",
        Phase::Ended(EndReason::Exit) => "encerrada",
        Phase::Ended(_) => "caiu",
    }
}

/// Resumo a cada 5 segundos.
#[derive(Default)]
struct Medida {
    inicio: Option<Instant>,
    quadros: u32,
    perdidos: i64,
    cpu: Duration,
    ultimo_ns: i64,
}

impl Medida {
    fn quadro(&mut self, q: &Frame, cpu: Duration, chao: f32) {
        if self.ultimo_ns > 0 && q.period_ns > 0 {
            let saltos = (q.display_time_ns - self.ultimo_ns + q.period_ns / 2) / q.period_ns;
            self.perdidos += (saltos - 1).max(0);
        }
        self.ultimo_ns = q.display_time_ns;
        self.quadros += 1;
        self.cpu += cpu;
        let inicio = *self.inicio.get_or_insert_with(Instant::now);
        let t = inicio.elapsed().as_secs_f32();
        if t >= 5.0 {
            let ipd = q.views.map_or(0.0, |[e, d]| {
                e.pose.position.distance(d.pose.position) * 1000.0
            });
            println!(
                "{:.0} fps de {:.0} Hz | {} perdidos | CPU {:.2} ms | IPD {ipd:.1} mm",
                self.quadros as f32 / t,
                1e9 / q.period_ns.max(1) as f32,
                self.perdidos,
                self.cpu.as_secs_f32() * 1000.0 / self.quadros as f32,
            );
            // Para comparar com uma trena: 0 é o chão da cena.
            let altura =
                |p: Option<Vec3>| p.map_or("?".to_string(), |p| format!("{:.2} m", p.y - chao));
            let mao = |m| q.input.hand(m).grip.map(|g| g.pose.position);
            println!(
                "    altura: olhos {}, controle esquerdo {}, direito {}",
                altura(q.head.map(|h| h.position)),
                altura(mao(Hand::Left)),
                altura(mao(Hand::Right)),
            );
            *self = Self {
                ultimo_ns: self.ultimo_ns,
                ..Default::default()
            };
        }
    }
}

// ---------------------------------------------------------------- sem headset

/// Uma pessoa em pé, com poses fixas: confere projeção, escala e paralaxe sem OpenXR.
fn sem_headset(o: &Opcoes) -> Resultado<()> {
    const TAMANHO: (u32, u32) = (1600, 1760);
    const IPD: f32 = 0.063;
    let mut gpu = Gpu::nova(None, o.depurar)?;
    println!("{} | {}x{} por olho", gpu.nome, TAMANHO.0, TAMANHO.1);
    let formato = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
    let cena = Cena::nova(&gpu, TAMANHO, formato)?;
    let cabeca = Pose::new(Vec3::new(0.0, 1.6, 0.0), Quat::IDENTITY);
    let mut entrada = InputState::default();
    for (mao, x) in [(0, -0.22), (1, 0.22)] {
        let pose = Pose::new(
            Vec3::new(x, 1.25, -0.45),
            Quat::from_yaw(-x) * Quat::from_axis_angle(Vec3::RIGHT, 0.2),
        );
        entrada.hands[mao] = HandInput {
            grip: Some(Grip {
                pose,
                ..Default::default()
            }),
            aim: Some(pose),
            trigger: 1.0,
            ..Default::default()
        };
    }
    let caixas: Vec<Caixa> = mundo(0.0, 1.6)
        .into_iter()
        .chain(maos(&entrada, [false; 2]))
        .collect();
    let mut fotos = Vec::new();
    for (i, lado) in [-0.5, 0.5].into_iter().enumerate() {
        let view = View {
            pose: cabeca * Pose::new(Vec3::new(lado * IPD, 0.0, 0.0), Quat::IDENTITY),
            fov: quest3_fov(i == 0),
        };
        let alvo = gpu.textura(
            TAMANHO,
            formato,
            D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET,
            D3D12_RESOURCE_STATE_RENDER_TARGET,
            Some(D3D12_CLEAR_VALUE {
                Format: formato,
                Anonymous: D3D12_CLEAR_VALUE_0 {
                    Color: [0.02, 0.03, 0.06, 1.0],
                },
            }),
        )?;
        cena.desenhar(&mut gpu, &alvo, &view, caixas.iter())?;
        fotos.push(gpu.ler(&alvo, false)?);
    }
    let pasta = o
        .png
        .clone()
        .unwrap_or_else(|| std::env::temp_dir().join("vr-teste-png"));
    gravar_olhos(&pasta, TAMANHO, &fotos)?;
    for a in gpu.avisos() {
        println!("Direct3D: {a}");
    }
    conferir_paralaxe(TAMANHO, &fotos, IPD)
}

/// Mede na imagem o deslocamento dos marcadores entre os olhos e compara com o esperado.
fn conferir_paralaxe((w, h): (u32, u32), fotos: &[Vec<u8>], ipd: f32) -> Resultado<()> {
    println!("Paralaxe (tangente do ângulo entre os olhos):");
    let mut ruim = false;
    for (dist, cor) in MARCADORES {
        let alvo = cor.map(|c| (c * 255.0) as u8);
        let mut x = [0.0; 2];
        for (i, foto) in fotos.iter().enumerate() {
            let achados: Vec<usize> = foto
                .as_chunks::<4>()
                .0
                .iter()
                .take((w * h) as usize)
                .enumerate()
                .filter(|(_, p)| p[..3] == alvo)
                .map(|(n, _)| n % w as usize)
                .collect();
            if achados.is_empty() {
                return Err(format!("marcador de {dist} m não aparece").into());
            }
            let centro = achados.iter().sum::<usize>() as f32 / achados.len() as f32 + 0.5;
            let f = quest3_fov(i == 0);
            x[i] = f.left.tan() + centro / w as f32 * (f.right.tan() - f.left.tan());
        }
        let (medido, esperado) = (x[0] - x[1], ipd / dist);
        // Um pixel, em tangente.
        let f = quest3_fov(true);
        let ok = (medido - esperado).abs() < (f.right.tan() - f.left.tan()) / w as f32;
        ruim |= !ok;
        println!(
            "  a {dist} m: medido {medido:.4}, esperado {esperado:.4} -> {}",
            if ok { "certo" } else { "ERRADO" }
        );
    }
    if ruim {
        Err("a paralaxe não bate".into())
    } else {
        Ok(())
    }
}

fn gravar_olhos(pasta: &Path, (w, h): (u32, u32), fotos: &[Vec<u8>]) -> Resultado<()> {
    std::fs::create_dir_all(pasta)?;
    for (nome, foto) in ["olho-esquerdo.png", "olho-direito.png"].iter().zip(fotos) {
        let destino = pasta.join(nome);
        png::write_rgb(&destino, w, h, foto)?;
        println!("Gravado: {}", std::path::absolute(&destino)?.display());
    }
    Ok(())
}
