//! Terceira pessoa: alguém corre na frente da câmera, que vai atrás dele, e troca de lado de repente. O quadro gerado é comparado
//! com o verdadeiro do mesmo instante, só em volta de quem corre.

use super::tests::{gravar_de, ler};
use super::*;
use crate::capture::TakenMotion;
use crate::color::Source;
use crate::gpu_de_teste::Gpu;
use crate::rebuild::tests::textura;
use mb_vr::math::Fov;

const COR: (u32, u32) = (640, 360);
/// Como com DLSS Qualidade: o jogo desenha menor.
const FUNDO: (u32, u32) = (428, 240);
const PERTO: f32 = 0.05;
/// Vetores de 16 bits com sinal: 1 = isto da imagem.
const VETOR: f32 = 0.25;
const CORRE: f32 = 4.5;
/// Quando troca de lado, e quanto demora.
const TROCA: f32 = 0.8;
const VIRA: f32 = 0.12;

fn lente() -> Fov {
    let (x, y) = (0.8f32.atan(), 0.45f32.atan());
    Fov {
        left: -x,
        right: x,
        up: y,
        down: -y,
    }
}

/// Onde ele está: corre para a direita e, em `TROCA`, para a esquerda; sempre um pouco para a frente.
fn anda(t: f32) -> Vec3 {
    let (a, b) = (TROCA - VIRA / 2.0, TROCA + VIRA / 2.0);
    let x = if t < a {
        CORRE * t
    } else if t < b {
        let s = t - a;
        CORRE * (a + s - s * s / VIRA)
    } else {
        CORRE * (a - (t - b))
    };
    Vec3::new(x, 0.0, -t)
}

/// A câmera, atrás e com um pouco de atraso, como a dos jogos.
pub(super) fn camera(t: f32) -> Pose {
    let atras = (0..8).fold(Vec3::ZERO, |s, i| s + anda(t - 0.03 * i as f32) * 0.125);
    Pose::new(atras + Vec3::new(0.35, 1.55, 2.4), Quat::IDENTITY)
}

/// Uma parte do corpo: o meio, as metades (comprimento em Y) e quanto ela balança.
type Parte = (Vec3, Vec3, f32);
const CORPO: [Parte; 6] = [
    (Vec3::new(0.0, 1.15, 0.0), Vec3::new(0.24, 0.36, 0.15), 0.0),
    (Vec3::new(0.0, 1.62, 0.0), Vec3::new(0.11, 0.14, 0.12), 0.0),
    (Vec3::new(-0.3, 1.1, 0.0), Vec3::new(0.07, 0.34, 0.08), 0.7),
    (Vec3::new(0.3, 1.1, 0.0), Vec3::new(0.07, 0.34, 0.08), -0.7),
    (Vec3::new(-0.13, 0.45, 0.0), Vec3::new(0.1, 0.45, 0.1), -0.6),
    (Vec3::new(0.13, 0.45, 0.0), Vec3::new(0.1, 0.45, 0.1), 0.6),
];

/// Onde a parte está no mundo: gira em volta da ponta de cima.
fn parte((meio, metade, balanca): Parte, t: f32) -> Pose {
    let angulo = balanca * (t * 9.0).sin();
    let giro = Quat::from_axis_angle(-Vec3::FORWARD, angulo);
    let topo = meio + Vec3::UP * metade.y;
    Pose::new(anda(t) + topo + giro.rotate(-Vec3::UP * metade.y), giro)
}

struct Ponto {
    cor: [f32; 3],
    longe: f32,
    era: Vec3,
    corpo: bool,
}

struct Instante {
    olho: Pose,
    agora: [Pose; 6],
    antes: [Pose; 6],
}

impl Instante {
    fn em(t: f32, antes: f32) -> Self {
        Self {
            olho: camera(t),
            agora: CORPO.map(|p| parte(p, t)),
            antes: CORPO.map(|p| parte(p, antes)),
        }
    }

    fn raio(&self, tx: f32, ty: f32) -> Ponto {
        let onda = |v: f32| 0.5 + 0.4 * v.sin();
        let (o, d) = (self.olho.position, Vec3::new(tx, ty, -1.0));
        let mut melhor: Option<Ponto> = None;
        for (i, (_, metade, _)) in CORPO.iter().enumerate() {
            let volta = self.agora[i].inverse();
            let (a, b) = (volta.transform_point(o), volta.rotation.rotate(d));
            let escala = |v: Vec3| Vec3::new(v.x / metade.x, v.y / metade.y, v.z / metade.z);
            let (e, f) = (escala(a), escala(b));
            let (qa, qb, qc) = (f.dot(f), e.dot(f), e.dot(e) - 1.0);
            let dentro = qb * qb - qa * qc;
            if dentro <= 0.0 {
                continue;
            }
            let s = (-qb - dentro.sqrt()) / qa;
            if s <= 0.0 || melhor.as_ref().is_some_and(|m| m.longe < s) {
                continue;
            }
            let p = a + b * s;
            melhor = Some(Ponto {
                cor: [0.75, 0.2 + 0.2 * onda(p.y * 40.0), 0.1],
                longe: s,
                era: self.antes[i].transform_point(p),
                corpo: true,
            });
        }
        if let Some(m) = melhor {
            return m;
        }
        let fixo = |cor, s: f32| Ponto {
            cor,
            longe: s,
            era: o + d * s,
            corpo: false,
        };
        // Colunas a 5 m, parede a 9 m e o chão.
        let s = o.z + 6.0;
        let p = o + d * s;
        if (p.x.rem_euclid(1.7)) < 0.35 && p.y > 0.0 {
            return fixo([0.2, 0.25, onda(p.y * 25.0)], s);
        }
        let parede = o.z + 10.0;
        let chao = if d.y < 0.0 { o.y / -d.y } else { f32::MAX };
        if chao < parede {
            let p = o + d * chao;
            return fixo([0.3, onda(p.x * 14.0) * onda(p.z * 14.0), 0.35], chao);
        }
        let p = o + d * parede;
        let claro = onda(p.x * 11.0) * onda(p.y * 13.0);
        fixo([claro, 0.2 + 0.7 * claro, 0.6], parede)
    }
}

/// Um ponto de cada vez, com a imagem repartida entre várias threads.
fn cada<T: Send>((w, h): (u32, u32), f: impl Fn(f32, f32) -> T + Sync) -> Vec<T> {
    let [l, u, dx, dy] = aim::tangents(lente(), (w, h));
    let linhas = |de: u32, ate: u32| -> Vec<T> {
        let ponto = |i: u32| ((i % w) as f32 + 0.5, (i / w) as f32 + 0.5);
        (de * w..ate * w)
            .map(ponto)
            .map(|(x, y)| f(l + x * dx, u + y * dy))
            .collect()
    };
    let (linhas, parte) = (&linhas, h.div_ceil(12));
    std::thread::scope(|s| {
        let todas: Vec<_> = (0..h.div_ceil(parte))
            .map(|n| s.spawn(move || linhas(n * parte, h.min((n + 1) * parte))))
            .collect();
        (todas.into_iter())
            .flat_map(|t| t.join().unwrap())
            .collect()
    })
}

/// A imagem, e onde ela mostra quem corre.
fn foto(t: f32) -> (Vec<u8>, Vec<bool>) {
    let [_, _, dx, dy] = aim::tangents(lente(), COR);
    let cena = Instante::em(t, t);
    let pontos = cada(COR, |x, y| {
        let (mut soma, mut corpo) = ([0.0; 3], false);
        for (a, b) in [(-0.25, -0.25), (0.25, -0.25), (-0.25, 0.25), (0.25, 0.25)] {
            let p = cena.raio(x + a * dx, y + b * dy);
            soma.iter_mut().zip(p.cor).for_each(|(s, c)| *s += c / 4.0);
            corpo |= p.corpo;
        }
        let cor = [soma[0], soma[1], soma[2], 1.0].map(|c| (c * 255.0).round() as u8);
        (cor, corpo)
    });
    (
        pontos.iter().flat_map(|(c, _)| *c).collect(),
        pontos.iter().map(|(_, c)| *c).collect(),
    )
}

/// O que o jogo entrega no instante `t`, com a imagem anterior em `antes`.
fn captura(gpu: &mut Gpu, t: f32, antes: f32, inicio: Instant) -> Taken {
    let cor = textura(gpu, COR, DXGI_FORMAT_R8G8B8A8_UNORM, &foto(t).0);
    let (cena, velho) = (Instante::em(t, antes), camera(antes));
    let [_, _, dx, dy] = aim::tangents(lente(), (1, 1));
    let pontos = cada(FUNDO, |x, y| {
        let p = cena.raio(x, y);
        let [a, b] = aim::seen_from(velho, p.era).unwrap_or([x, y]);
        ((PERTO / p.longe), [(a - x) / dx, (b - y) / dy])
    });
    let fundo: Vec<u8> = pontos.iter().flat_map(|(d, _)| d.to_le_bytes()).collect();
    let mexe: Vec<u8> = (pontos.iter())
        .flat_map(|(_, v)| {
            let n = |v: f32| ((v / VETOR * 32767.0).round() as i16).to_le_bytes();
            [n(v[0]), n(v[1])].concat()
        })
        .collect();
    let depth = textura(gpu, FUNDO, DXGI_FORMAT_R32_FLOAT, &fundo);
    let motion = textura(gpu, FUNDO, DXGI_FORMAT_R16G16_SNORM, &mexe);
    let image = Image {
        width: COR.0,
        height: COR.1,
        format: DXGI_FORMAT_R8G8B8A8_UNORM,
    };
    let color = Source {
        format: image.format,
        declared: None,
        hdr_output: false,
    };
    let mut taken = Taken::de_teste(&gpu.device, cor, image, color);
    let quando = |t: f32| inicio + Duration::from_secs_f32(t);
    taken.shot = Some(vista(camera(t)));
    taken.at = quando(t);
    taken.before = Some((vista(velho), quando(antes)));
    let area = [0, 0, FUNDO.0, FUNDO.1];
    taken.depth = Some(TakenDepth {
        marked: false,
        texture: depth,
        format: DXGI_FORMAT_R32_FLOAT,
        near: PERTO,
        far: None,
        reversed: true,
        area,
        hands: None,
        camera: Some(camera(t)),
        motion: Some(TakenMotion {
            texture: motion,
            format: DXGI_FORMAT_R16G16_SNORM,
            area,
            scale: [VETOR; 2],
        }),
    });
    taken
}

pub(super) fn vista(pose: Pose) -> Shot {
    Shot::Same {
        views: [View { pose, fov: lente() }; 2],
    }
}

/// Em volta de quem corre: o fundo a até `RAIO` pontos dele, e ele mesmo.
const RAIO: i32 = 24;

/// Quanto por cento do fundo em volta, e de quem corre, está visivelmente errado.
fn erros(feita: &[u8], certa: &[u8], corpo: &[bool]) -> [f32; 2] {
    let (w, h) = (COR.0 as i32, COR.1 as i32);
    let em = |x: i32, y: i32| corpo[(y * w + x) as usize];
    let (mut ruins, mut todos) = ([0u32; 2], [0u32; 2]);
    for y in 0..h {
        for x in 0..w {
            let dele = em(x, y);
            let perto = || {
                (1..=RAIO).step_by(3).any(|r| {
                    [(r, 0), (-r, 0), (0, r), (0, -r)].iter().any(|(a, b)| {
                        (0..w).contains(&(x + a)) && (0..h).contains(&(y + b)) && em(x + a, y + b)
                    })
                })
            };
            if !dele && !perto() {
                continue;
            }
            let i = (y * w + x) as usize * 4;
            let ruim = (0..3).any(|c| feita[i + c].abs_diff(certa[i + c]) > 24);
            todos[usize::from(dele)] += 1;
            ruins[usize::from(dele)] += u32::from(ruim);
        }
    }
    [0, 1].map(|i| 100.0 * ruins[i] as f32 / todos[i].max(1) as f32)
}

/// Quanto por cento da beirada dos lados, por onde o cenário entra e sai, está visivelmente errado.
fn beirada(feita: &[u8], certa: &[u8], corpo: &[bool]) -> f32 {
    let (w, h) = (COR.0 as usize, COR.1 as usize);
    let (mut ruins, mut todos) = (0u32, 0u32);
    for i in 0..w * h {
        let x = i % w;
        if corpo[i] || (w / 32..w - w / 32).contains(&x) {
            continue;
        }
        let ruim = (0..3).any(|c| feita[i * 4 + c].abs_diff(certa[i * 4 + c]) > 24);
        todos += 1;
        ruins += u32::from(ruim);
    }
    100.0 * ruins as f32 / todos.max(1) as f32
}

/// O que comparar.
#[derive(Clone, Copy, PartialEq)]
enum Jeito {
    /// A imagem do jogo, repetida.
    Repetida,
    /// A última levada para a frente, como na tela.
    Adiante,
}

/// O fundo errado e o corpo errado, em média: correndo, e em volta da troca de lado.
fn corrida(por_segundo: f32, jeito: Jeito) -> [[f32; 2]; 2] {
    let mut gpu = Gpu::nova(None, false).unwrap();
    let mut ahead = Ahead::new(&gpu.device, &gpu.queue).unwrap();
    let (inicio, passo) = (Instant::now(), 1.0 / por_segundo);
    let mut soma = [[0.0f32; 2]; 2];
    let mut quantos = [0.0f32; 2];
    let mut lados = 0.0;
    // Meio segundo correndo antes de medir: o que ele tapa agora já foi visto antes de ele chegar.
    for q in (0.08 / passo) as u32..((TROCA + 0.2) / passo) as u32 {
        let t = q as f32 * passo;
        let taken = captura(&mut gpu, t, t - passo, inicio);
        let (old, new) = (vista(camera(t - passo)), vista(camera(t)));
        let (to, quanto) = (crate::flat::later(old, new, 0.5).unwrap(), 0.5);
        let nova = ahead.seen_from(&taken, to, quanto).unwrap().unwrap();
        // A 90 por segundo, uma sim e uma não: já se vê o mesmo.
        if t < 0.6 || (por_segundo > 80.0 && q % 2 == 1) {
            continue;
        }
        let feita = match jeito {
            Jeito::Repetida => foto(t).0,
            _ => ler(&mut gpu, &nova.texture),
        };
        let quando = t + passo * quanto;
        let (certa, corpo) = foto(quando);
        let e = erros(&feita, &certa, &corpo);
        // Na troca, o que vem é imprevisível: conta à parte.
        let troca = usize::from((quando - TROCA).abs() < VIRA / 2.0 + passo);
        (0..2).for_each(|i| soma[troca][i] += e[i]);
        quantos[troca] += 1.0;
        lados += beirada(&feita, &certa, &corpo);
        let nome = |o: &str| format!("corrida-{por_segundo:.0}-{q:03}-{o}.png");
        if jeito == Jeito::Adiante {
            gravar_de(COR, &nome("gerada"), &feita);
            gravar_de(COR, &nome("certa"), &certa);
        }
    }
    let media = [0, 1].map(|i| soma[i].map(|s| s / quantos[i].max(1.0)));
    let nome = match jeito {
        Jeito::Repetida => "imagem repetida",
        Jeito::Adiante => "adiante",
    };
    println!(
        "{por_segundo:.0} por segundo, {nome}: correndo, fundo {:.1}% e corpo {:.1}%; na troca, fundo {:.1}% e corpo {:.1}%; beirada {:.1}%; {:.2} ms de GPU",
        media[0][0],
        media[0][1],
        media[1][0],
        media[1][1],
        lados / (quantos[0] + quantos[1]),
        ahead.spent().unwrap_or_default()
    );
    media
}

#[test]
fn quem_corre_nao_deixa_rastro() {
    let _vez = crate::um_por_vez();
    let repetida = corrida(60.0, Jeito::Repetida);
    let gerada = corrida(60.0, Jeito::Adiante);
    assert!(gerada[0][0] < repetida[0][0] * 0.5 && gerada[1][0] < repetida[1][0] * 0.5);
}

/// A tabela inteira, com os outros jeitos de fazer o quadro. `MB_VR_BASE`: só uma quantidade de imagens por segundo.
#[test]
#[ignore = "mede"]
fn a_tabela_da_cena() {
    let _vez = crate::um_por_vez();
    let uma = std::env::var("MB_VR_BASE")
        .ok()
        .and_then(|n| n.parse().ok());
    for por_segundo in uma.map_or(vec![30.0, 60.0, 90.0], |n: f32| vec![n]) {
        for jeito in [Jeito::Repetida, Jeito::Adiante] {
            corrida(por_segundo, jeito);
        }
    }
}

/// Uma linha de `fita.csv` (ver `tape`): quadro, largura, altura, formato e os números do texto.
type Linha = (String, u32, u32, DXGI_FORMAT, Vec<f32>);

/// Uma janela de jogo de mentira e a saída da Intel sobre ela.
struct DaIntel {
    over: crate::over::Over,
    janela: windows::Win32::Foundation::HWND,
    ultima: Option<Instant>,
    mostradas: u32,
    entregas: u32,
}

impl DaIntel {
    fn nova(gpu: &Gpu, pasta: std::ffi::OsString, taken: &Taken) -> Self {
        use windows::Win32::UI::HiDpi::*;
        use windows::Win32::UI::WindowsAndMessaging::*;
        mb_dlss::service::configure(vec![pasta.into()], |_| {});
        let (w, h) = (taken.image.width as i32, taken.image.height as i32);
        let (diga, ouve) = std::sync::mpsc::channel();
        std::thread::spawn(move || {
            // SAFETY: a janela é desta thread, que só acaba com o teste.
            unsafe {
                SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
                let (class, name) = (windows::core::w!("Static"), windows::core::w!("fita"));
                let (more, how) = (WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, WS_POPUP);
                let janela =
                    CreateWindowExW(more, class, name, how, 0, 0, w, h, None, None, None, None);
                let janela = janela.unwrap();
                let _ = ShowWindow(janela, SW_SHOWNOACTIVATE);
                diga.send(janela.0 as usize).unwrap();
                let mut m = MSG::default();
                while GetMessageW(&mut m, None, 0, 0).0 > 0 {
                    DispatchMessageW(&m);
                }
            }
        });
        let janela = windows::Win32::Foundation::HWND(ouve.recv().unwrap() as *mut _);
        // SAFETY: a da Intel nasce com a mesma escala da do jogo.
        unsafe { SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2) }
            .unwrap();
        let over =
            crate::over::Over::new(&gpu.device, janela, taken.image, taken.color, Some(taken));
        Self {
            over: over.unwrap(),
            janela,
            ultima: None,
            mostradas: 0,
            entregas: 0,
        }
    }

    /// Entrega uma imagem como o jogo entregaria, e devolve a foto do que ficou na janela: a gerada, se houve.
    fn entrega(&mut self, taken: &mut Taken) -> Option<Vec<u8>> {
        mb_latency::service::begin();
        mb_latency::service::before_present();
        taken.at = Instant::now();
        let segue = self.ultima.replace(taken.at).is_some();
        let n = self.over.show_with_made(taken, None, segue).unwrap();
        if n == 0 {
            // A primeira só liga a baixa latência dela.
            self.ultima = None;
            return self.entrega(taken);
        }
        self.mostradas += n;
        self.entregas += 1;
        let intel = self.over.intel().unwrap();
        // As duas primeiras entregas são no modo normal: a imagem do jogo sozinha, e depois ela e a gerada.
        let normal = self.entregas <= 2;
        assert!(!normal || n == self.entregas, "foram {n} para a tela");
        let gerou = intel.status().result == 0;
        std::thread::sleep(Duration::from_millis(60));
        let tamanho = (taken.image.width, taken.image.height);
        let foto = foto_da_janela(intel.only_made(!normal), tamanho);
        intel.only_made(self.entregas >= 2);
        (!segue || gerou && !normal).then_some(foto)
    }
}

/// O que a janela mostra, em RGBA, mesmo com o computador bloqueado.
fn foto_da_janela(janela: windows::Win32::Foundation::HWND, (w, h): (u32, u32)) -> Vec<u8> {
    use windows::Win32::Graphics::Gdi::*;
    use windows::Win32::Storage::Xps::{PRINT_WINDOW_FLAGS, PrintWindow};
    let info = BITMAPINFO {
        bmiHeader: BITMAPINFOHEADER {
            biSize: size_of::<BITMAPINFOHEADER>() as u32,
            biWidth: w as i32,
            biHeight: -(h as i32),
            biPlanes: 1,
            biBitCount: 32,
            ..Default::default()
        },
        ..Default::default()
    };
    // SAFETY: a memória da imagem vive até `DeleteObject`, e é copiada antes.
    let mut tudo = unsafe {
        let dc = CreateCompatibleDC(None);
        let mut bits = std::ptr::null_mut();
        let mapa = CreateDIBSection(Some(dc), &info, DIB_RGB_COLORS, &mut bits, None, 0).unwrap();
        let velho = SelectObject(dc, mapa.into());
        // 2 = também o que a placa desenhou.
        assert!(PrintWindow(janela, dc, PRINT_WINDOW_FLAGS(2)).as_bool());
        let tudo = std::slice::from_raw_parts(bits.cast::<u8>(), (w * h * 4) as usize).to_vec();
        SelectObject(dc, velho);
        let _ = DeleteObject(mapa.into());
        let _ = DeleteDC(dc);
        tudo
    };
    tudo.as_chunks_mut::<4>()
        .0
        .iter_mut()
        .for_each(|p| p.swap(0, 2));
    tudo
}

/// Os quadros gerados a partir de uma gravação do jogo no monitor. `MB_VR_FITA` é a pasta. Para cada imagem seguida de outra sai
/// `gerada-NN.bin`: o instante da seguinte, para comparar com ela, e `meio-NN.bin`: o que iria para a tela. `MB_VR_NOME` vai na frente
/// do nome.
///
/// Com `MB_XESS`, a pasta dos arquivos da Intel, quem gera é ela, pela mesma saída do jogo: uma imagem sim, outra não é entregue, e
/// `gerada-NN.bin` é a que faltou.
#[test]
#[ignore = "precisa de uma gravação do jogo"]
fn de_uma_fita() {
    let pasta = std::path::PathBuf::from(std::env::var_os("MB_VR_FITA").unwrap());
    let nome = std::env::var("MB_VR_NOME").unwrap_or_default();
    let texto = std::fs::read_to_string(pasta.join("fita.csv")).unwrap();
    let linhas = |tipo: &str| -> Vec<(usize, Linha)> {
        (texto.lines())
            .map(|l| l.splitn(9, ';').collect::<Vec<_>>())
            .filter(|c| c[0] == tipo && c[8] != "gerada")
            .map(|c| {
                let n = |i: usize| c[i].parse::<u32>().unwrap();
                let numeros = c[8].split_whitespace().filter_map(|t| t.parse().ok());
                let formato = DXGI_FORMAT(n(7) as i32);
                let linha = (c[2].to_string(), n(5), n(6), formato, numeros.collect());
                (n(1) as usize, linha)
            })
            .collect()
    };
    let (mostradas, fundos, vetores) = (linhas("mostrada"), linhas("fundo"), linhas("vetores"));
    let _vez = crate::um_por_vez();
    let mut gpu = Gpu::nova(None, false).unwrap();
    let mut ahead = Ahead::new(&gpu.device, &gpu.queue).unwrap();
    let vista = |n: &[f32]| View {
        pose: Pose::new(
            Vec3::new(n[2], n[3], n[4]),
            Quat {
                x: n[5],
                y: n[6],
                z: n[7],
                w: n[8],
            },
        ),
        fov: Fov {
            left: n[9],
            right: n[10],
            up: n[11],
            down: n[12],
        },
    };
    let ler_arquivo =
        |tipo: &str, n: usize| std::fs::read(pasta.join(format!("{tipo}-{n:02}.bin"))).unwrap();
    let de =
        |quadro: &str, todas: &[(usize, Linha)]| todas.iter().find(|(_, l)| l.0 == quadro).cloned();
    let (inicio, passo) = (Instant::now(), Duration::from_millis(16));
    let pasta_intel = std::env::var_os("MB_XESS");
    let mut intel: Option<DaIntel> = None;
    let mut antes: Option<View> = None;
    for (i, (n, m)) in mostradas.iter().enumerate() {
        let (Some((f, fundo)), Some((v, vetor))) = (de(&m.0, &fundos), de(&m.0, &vetores)) else {
            antes = None;
            continue;
        };
        let numeros = &fundo.4;
        let agora = vista(numeros);
        let Some(velha) = antes.replace(agora) else {
            continue;
        };
        if pasta_intel.is_some() && i % 2 == 1 {
            continue;
        }
        let cor = textura(&mut gpu, (m.1, m.2), m.3, &ler_arquivo("mostrada", *n));
        let tamanho = (fundo.1, fundo.2);
        let dados = ler_arquivo("fundo", f);
        let depth = textura(&mut gpu, tamanho, DXGI_FORMAT_R32_FLOAT, &dados);
        let dados = ler_arquivo("vetores", v);
        let motion = textura(&mut gpu, (vetor.1, vetor.2), vetor.3, &dados);
        let image = Image {
            width: m.1,
            height: m.2,
            format: m.3,
        };
        let color = Source {
            format: m.3,
            declared: None,
            hdr_output: false,
        };
        let mut taken = Taken::de_teste(&gpu.device, cor, image, color);
        let shot = |view| Shot::Same { views: [view; 2] };
        let area = [0, 0, numeros[0] as u32, numeros[1] as u32];
        taken.shot = Some(shot(agora));
        taken.at = inicio + passo * (i as u32 + 1);
        taken.before = Some((shot(velha), inicio + passo * i as u32));
        taken.depth = Some(TakenDepth {
            marked: false,
            texture: depth,
            format: DXGI_FORMAT_R32_FLOAT,
            near: numeros[13],
            far: (numeros[14] > 0.0).then_some(numeros[14]),
            reversed: true,
            area,
            hands: None,
            camera: Some(agora.pose),
            motion: Some(TakenMotion {
                texture: motion,
                format: vetor.3,
                area,
                scale: [1.0; 2],
            }),
        });
        if let Some(pasta_intel) = &pasta_intel {
            // Os vetores vão só até a que faltou: o dobro leva até a entregue antes, se ninguém mudou de passo.
            let vetores = taken.depth.as_mut().and_then(|d| d.motion.as_mut());
            vetores.unwrap().scale = [2.0; 2];
            let da_intel =
                intel.get_or_insert_with(|| DaIntel::nova(&gpu, pasta_intel.clone(), &taken));
            let primeira = da_intel.ultima.is_none();
            let foto = da_intel.entrega(&mut taken);
            if primeira {
                // A própria imagem do jogo tem de chegar igual à janela.
                let (foto, certa) = (foto.unwrap(), ler_arquivo("mostrada", *n));
                let fora = |(i, (a, b)): (usize, (&u8, &u8))| i % 4 != 3 && a.abs_diff(*b) > 2;
                let erradas = foto
                    .iter()
                    .zip(&certa)
                    .enumerate()
                    .filter(|&p| fora(p))
                    .count();
                println!(
                    "a do jogo na janela: {erradas} valores diferentes de {}",
                    foto.len()
                );
            } else if let Some(foto) = foto {
                let (antes, _) = &mostradas[i - 2];
                std::fs::write(pasta.join(format!("{nome}gerada-{antes:02}.bin")), foto).unwrap();
            }
            continue;
        }
        let to = crate::flat::later(shot(velha), shot(agora), 0.5).unwrap();
        let meio = ahead.seen_from(&taken, to, 0.5).unwrap().unwrap();
        let meio = ler(&mut gpu, &meio.texture);
        std::fs::write(pasta.join(format!("{nome}meio-{n:02}.bin")), meio).unwrap();
        let seguinte = mostradas.get(i + 1).and_then(|(_, m)| de(&m.0, &fundos));
        if let Some((_, l)) = seguinte {
            let nova = ahead.seen_from(&taken, shot(vista(&l.4)), 1.0).unwrap();
            let nova = ler(&mut gpu, &nova.unwrap().texture);
            std::fs::write(pasta.join(format!("{nome}gerada-{n:02}.bin")), nova).unwrap();
        }
    }
    if let Some(da_intel) = intel {
        let avisos = mb_xess::said();
        println!("a Intel mostrou {}; avisos: {avisos:?}", da_intel.mostradas);
        drop(da_intel.over);
        let _ = da_intel.janela;
        return;
    }
    println!("{:.3} ms de GPU", ahead.spent().unwrap_or_default());
}
