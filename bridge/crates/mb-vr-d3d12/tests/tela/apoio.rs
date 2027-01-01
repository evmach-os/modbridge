//! Ligar o VR contra o runtime falso e olhar o que chegou ao headset.

use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, AtomicU32, Ordering::*};
use std::sync::{Arc, Mutex, MutexGuard};
use std::time::{Duration, Instant};

use mb_vr::VrError;
use mb_vr::head::FOLLOWING;
use mb_vr::openxr::OpenXrRuntime;
use mb_vr_d3d12::config::StereoMode;
use mb_vr_d3d12::stereo::{Depth, Overlay};
use mb_vr_d3d12::{Active, Log, Options, Status, Vr};

use windows::Win32::Graphics::Direct3D12::ID3D12Resource;

use crate::gpu::Gpu;
use crate::jogo::{FEITA, Jogo, ROTEIRO};
use crate::runtime::{self, estado, zerar};

/// O runtime falso e os ganchos são do processo inteiro: um teste por vez.
static UM_POR_VEZ: Mutex<()> = Mutex::new(());

type Imagem = (ID3D12Resource, (u32, u32));

/// Prende o jogo dentro do `Present`, com a captura na mão dele, até [`Preso`] ser solto.
#[derive(Default)]
pub struct Trava(AtomicU32);

const LIVRE: u32 = 0;
const PEDIDA: u32 = 1;
const PRESA: u32 = 2;

impl Trava {
    /// Só volta com o jogo lá dentro.
    pub fn prender(&self) -> Preso<'_> {
        self.0.store(PEDIDA, SeqCst);
        let preso = Preso(self);
        ate("o jogo parar no `Present`", || self.0.load(SeqCst) == PRESA);
        preso
    }

    fn no_present(&self) {
        let pedida = self.0.compare_exchange(PEDIDA, PRESA, SeqCst, SeqCst);
        while pedida.is_ok() && self.0.load(SeqCst) == PRESA {
            std::thread::sleep(Duration::from_millis(1));
        }
    }
}

/// Solta também se o teste falhar no meio.
pub struct Preso<'a>(&'a Trava);

impl Drop for Preso<'_> {
    fn drop(&mut self) {
        self.0.0.store(LIVRE, SeqCst);
    }
}

pub struct Mesa {
    /// O olhar que o jogo diz ter usado na imagem.
    pub olhar: Arc<Mutex<Option<mb_vr::math::Pose>>>,
    /// Para ler as imagens. `None` solta o device deste lado.
    pub gpu: Option<Gpu>,
    pub conexoes: Arc<AtomicU32>,
    pub linhas: Arc<Mutex<Vec<String>>>,
    pub avisos: Arc<Mutex<Vec<Active>>>,
    /// Quanto o jogo demora para trocar o 3D, em ms. Enquanto isso ele não sabe com que câmera fez a imagem.
    pub demora: Arc<AtomicU32>,
    pub trava: Arc<Trava>,
    /// Modos de 3D pedidos ao jogo, e o que ele recusa.
    pub modos: Arc<Mutex<Vec<StereoMode>>>,
    pub recusa: Arc<Mutex<Option<StereoMode>>>,
    /// O modo desligado por segurança, e o que apareceu na tela.
    pub travado: Arc<Mutex<Option<StereoMode>>>,
    pub na_tela: Arc<Mutex<Vec<String>>>,
    /// O modo de quem não escreveu nenhum no arquivo.
    pub padrao: StereoMode,
    pub profundidade: Arc<Mutex<Option<Depth>>>,
    pub camada: Arc<Mutex<Option<Overlay>>>,
    /// Quadros entre os do jogo.
    pub mais: Arc<AtomicBool>,
    /// O jogo leva a pessoa para a frente, a 4 m/s.
    pub andando: Arc<AtomicBool>,
    /// A pessoa está dentro da partida.
    pub na_partida: Arc<AtomicBool>,
    /// O jogo terminou de abrir.
    pub abriu: Arc<AtomicBool>,
    /// As imagens de um jogo que não é em DirectX 12.
    pub entrega: Option<Arc<dyn mb_vr_d3d12::flat::Feed>>,
    pub arquivo: PathBuf,
    _vez: MutexGuard<'static, ()>,
}

/// Com a validação na placa (`MB_VR_DEPURAR=2`) tudo é muito mais lento.
pub fn prazo(segundos: u64) -> Duration {
    let lento = std::env::var("MB_VR_DEPURAR").is_ok_and(|v| v == "2");
    Duration::from_secs(if lento { 10 * segundos } else { segundos })
}

pub fn ate(o_que: &str, pronto: impl Fn() -> bool) {
    let prazo = Instant::now() + prazo(12);
    while !pronto() {
        assert!(Instant::now() < prazo, "não aconteceu: {o_que}");
        std::thread::sleep(Duration::from_millis(2));
    }
}

/// O jogo diz sempre que a câmera segue a cabeça, mesmo com o teste ocupado. Soltar para.
pub struct Seguindo {
    parar: Arc<AtomicBool>,
    thread: Option<std::thread::JoinHandle<()>>,
}

impl Seguindo {
    pub fn novo(fov: f32) -> Self {
        let parar = Arc::new(AtomicBool::new(false));
        let ate = parar.clone();
        let thread = std::thread::spawn(move || {
            while !ate.load(SeqCst) {
                FOLLOWING.publish(Some(fov));
                std::thread::sleep(Duration::from_millis(5));
            }
        });
        Self {
            parar,
            thread: Some(thread),
        }
    }
}

impl Drop for Seguindo {
    fn drop(&mut self) {
        self.parar.store(true, SeqCst);
        let _ = self.thread.take().map(|t| t.join());
        FOLLOWING.stop("fim do teste");
    }
}

impl Mesa {
    pub fn nova(nome: &str) -> Self {
        let vez = UM_POR_VEZ.lock().unwrap_or_else(|e| e.into_inner());
        let depurar = std::env::var_os("MB_VR_DEPURAR").is_some();
        let gpu = Gpu::nova(None, depurar).unwrap();
        // SAFETY: device vivo.
        let luid = unsafe { gpu.device.GetAdapterLuid() };
        zerar((luid.LowPart, luid.HighPart));
        // O aviso é do processo todo, e o do teste anterior ainda valeria.
        FOLLOWING.stop("teste novo");
        // Idem a cabeça: um teste que falhou não derruba os outros.
        *runtime::CABECA.lock().unwrap_or_else(|e| e.into_inner()) = None;
        estado().periodo = Duration::from_millis(5);
        estado().soltos = true;
        *ROTEIRO.lock().unwrap_or_else(|e| e.into_inner()) = None;
        *FEITA.lock().unwrap_or_else(|e| e.into_inner()) = None;
        let pasta = std::env::temp_dir().join(format!("mb-vr-d3d12-{}-{nome}", std::process::id()));
        std::fs::create_dir_all(&pasta).unwrap();
        Self {
            gpu: Some(gpu),
            olhar: Arc::default(),
            conexoes: Arc::default(),
            linhas: Arc::default(),
            avisos: Arc::default(),
            modos: Arc::default(),
            demora: Arc::default(),
            trava: Arc::default(),
            recusa: Arc::default(),
            travado: Arc::default(),
            na_tela: Arc::default(),
            padrao: StereoMode::Mono,
            profundidade: Arc::default(),
            camada: Arc::default(),
            mais: Arc::default(),
            andando: Arc::default(),
            na_partida: Arc::default(),
            abriu: Arc::new(AtomicBool::new(true)),
            entrega: None,
            arquivo: pasta.join("vr.toml"),
            _vez: vez,
        }
    }

    pub fn configurar(&self, texto: &str) {
        // Como o Studio deve gravar: arquivo novo e troca de nome, para ninguém ler pela metade.
        let novo = self.arquivo.with_extension("novo");
        std::fs::write(&novo, texto).unwrap();
        std::fs::rename(&novo, &self.arquivo).unwrap();
    }

    pub fn iniciar(&self) -> Vr {
        self.iniciar_com(|| {
            // SAFETY: o runtime falso segue a especificação no que usamos e vive para sempre.
            unsafe { OpenXrRuntime::connect_with("Teste", runtime::get_proc) }
        })
    }

    pub fn iniciar_com(
        &self,
        conectar: impl Fn() -> Result<OpenXrRuntime, VrError> + Send + Sync + 'static,
    ) -> Vr {
        let (linhas, conexoes) = (self.linhas.clone(), self.conexoes.clone());
        let log = Log::new(move |l| {
            println!("  [log] {l}");
            linhas.lock().unwrap().push(l.to_string());
        });
        let mut o = Options::new("Teste", self.arquivo.clone(), log);
        o.connect = Arc::new(move || {
            conexoes.fetch_add(1, SeqCst);
            conectar()
        });
        o.poll = Duration::from_millis(5);
        o.retry = Duration::from_millis(50);
        o.hotkeys = false;
        o.feed = self.entrega.clone();
        o.sounds = false;
        let avisos = self.avisos.clone();
        let olhar = self.olhar.clone();
        o.image_head = Arc::new(move || *olhar.lock().unwrap());
        let trocando = Arc::new(AtomicBool::new(false));
        let sem = trocando.clone();
        let trava = self.trava.clone();
        o.image_shot = Arc::new(move || {
            trava.no_present();
            let shot = *FEITA.lock().unwrap();
            shot.filter(|_| !sem.load(SeqCst))
        });
        let profundidade = self.profundidade.clone();
        o.image_depth = Arc::new(move || profundidade.lock().unwrap().clone());
        let camada = self.camada.clone();
        o.image_overlay = Arc::new(move || camada.lock().unwrap().clone());
        let mais = self.mais.clone();
        o.more_frames = Arc::new(move || mais.load(SeqCst));
        let (andando, inicio) = (self.andando.clone(), Instant::now());
        o.ground = Arc::new(move || {
            let passo = if andando.load(SeqCst) { 4.0 } else { 0.0 };
            let z = passo * inicio.elapsed().as_secs_f32();
            Some(mb_vr::math::Pose::new(
                mb_vr::math::Vec3::new(0.0, 0.0, z),
                Default::default(),
            ))
        });
        let na_partida = self.na_partida.clone();
        o.in_world = Arc::new(move || na_partida.load(SeqCst));
        let abriu = self.abriu.clone();
        o.ready = Arc::new(move || abriu.load(SeqCst));
        o.default_stereo = self.padrao;
        let travado = self.travado.clone();
        o.stereo_locked = Arc::new(move |m| Some(m) == *travado.lock().unwrap());
        let na_tela = self.na_tela.clone();
        o.notice = Arc::new(move |t| na_tela.lock().unwrap().push(t.into()));
        let (modos, recusa) = (self.modos.clone(), self.recusa.clone());
        let demora = self.demora.clone();
        o.on_stereo = Arc::new(move |m| {
            modos.lock().unwrap().push(m);
            let ms = demora.load(SeqCst);
            trocando.store(ms > 0, SeqCst);
            std::thread::sleep(Duration::from_millis(ms.into()));
            trocando.store(false, SeqCst);
            Some(m) != *recusa.lock().unwrap()
        });
        o.on_change = Arc::new(move |a| avisos.lock().unwrap().push(a));
        mb_vr_d3d12::start(o).unwrap()
    }

    pub fn disse(&self, trecho: &str) -> bool {
        self.linhas
            .lock()
            .unwrap()
            .iter()
            .any(|l| l.contains(trecho))
    }

    /// Espera a tela aparecer e mais alguns quadros, para a imagem ser a atual.
    pub fn mostrando(&self, vr: &Vr, jogo: &Jogo) {
        ate("a imagem no headset", || vr.status() == Status::Showing);
        jogo.andar(6);
        let q = estado().quadros;
        ate("mais quadros no headset", || estado().quadros > q + 6);
    }

    /// A imagem da camada, lida com o compositor parado.
    pub fn foto(&mut self) -> Foto {
        let [foto] = self.fotografar([runtime::ultima_imagem]);
        foto
    }

    /// O que está por cima do jogo.
    pub fn por_cima(&mut self) -> Foto {
        let [foto] = self.fotografar([runtime::imagem_por_cima]);
        foto
    }

    /// As imagens dos dois olhos, do mesmo quadro.
    pub fn olhos(&mut self) -> [Foto; 2] {
        self.fotografar([|| runtime::imagem_do_olho(0), || runtime::imagem_do_olho(1)])
    }

    fn fotografar<const N: usize>(&mut self, imagens: [fn() -> Option<Imagem>; N]) -> [Foto; N] {
        // Com a máquina cheia a leitura demora segundos, e o aviso do jogo venceria no meio.
        let seguindo = FOLLOWING.read();
        let manter = || {
            if seguindo.is_some() {
                FOLLOWING.publish(seguindo);
            }
        };
        estado().espera_presa = true;
        ate("a sessão parar", || estado().parada);
        runtime::esperar_a_fila().unwrap();
        manter();
        let gpu = self.gpu.as_mut().expect("sem device");
        let fotos = imagens.map(|imagem| {
            let (textura, tamanho) = imagem().expect("sem imagem no headset");
            let rgba = gpu.ler(&textura, false).unwrap();
            manter();
            Foto { tamanho, rgba }
        });
        estado().espera_presa = false;
        fotos
    }

    /// Quadros entregues sem nenhuma imagem: cada um é uma piscada.
    pub fn vazios(&self) -> u32 {
        let e = estado();
        e.quadros - e.quadros_com_camada
    }

    /// Nada sobrou no runtime nem na tabela do DXGI.
    pub fn conferir_limpo(&self) {
        assert_eq!(mb_vr_d3d12::hooks::installed(), 0, "ganchos que ficaram");
        let e = estado();
        assert!(e.violacoes.is_empty(), "{:#?}", e.violacoes);
        assert!(e.vivos.is_empty(), "sobraram objetos: {:?}", e.vivos);
        // Com `MB_VR_DEPURAR=1` e as Ferramentas Gráficas do Windows.
        let avisos = self.gpu.as_ref().map(Gpu::avisos).unwrap_or_default();
        assert!(avisos.is_empty(), "{avisos:#?}");
    }
}

impl Drop for Mesa {
    fn drop(&mut self) {
        if let Some(p) = self.arquivo.parent() {
            let _ = std::fs::remove_dir_all(p);
        }
    }
}

pub struct Foto {
    pub tamanho: (u32, u32),
    pub rgba: Vec<u8>,
}

impl Foto {
    pub fn ponto(&self, x: u32, y: u32) -> [u8; 3] {
        let i = (y * self.tamanho.0 + x) as usize * 4;
        [self.rgba[i], self.rgba[i + 1], self.rgba[i + 2]]
    }

    /// Confere **todos** os pixels de cada quadrante (menos `borda` pixels na divisa), com 1 de tolerância.
    #[track_caller]
    pub fn conferir(&self, tamanho: (u32, u32), cores: [[u8; 3]; 4], borda: u32) {
        assert_eq!(self.tamanho, tamanho);
        let (w, h) = tamanho;
        for y in 0..h {
            for x in 0..w {
                if x.abs_diff(w / 2) < borda || y.abs_diff(h / 2) < borda {
                    continue;
                }
                let certa = cores[(x >= w / 2) as usize + 2 * (y >= h / 2) as usize];
                let p = self.ponto(x, y);
                let ok = p.iter().zip(certa).all(|(a, b)| a.abs_diff(b) <= 1);
                assert!(ok, "pixel ({x}, {y}): {p:?}, esperado {certa:?}");
            }
        }
    }

    /// Grava o PNG se `MB_VR_PNG` apontar uma pasta.
    pub fn gravar(&self, nome: &str) {
        if let Some(pasta) = std::env::var_os("MB_VR_PNG") {
            let pasta = PathBuf::from(pasta);
            std::fs::create_dir_all(&pasta).unwrap();
            mb_vr::png::write_rgb(
                &pasta.join(nome),
                self.tamanho.0,
                self.tamanho.1,
                &self.rgba,
            )
            .unwrap();
        }
    }
}
