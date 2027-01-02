//! A sobreposição da Steam (Shift+Tab) e os nossos ganchos no DXGI.

use super::*;
use windows::Win32::Foundation::HMODULE;
use windows::Win32::System::LibraryLoader::*;
use windows::core::PCWSTR;

/// Imita a da Steam: entra na função que achar na tabela quando nasce uma swapchain, e só lembra da última.
mod falsa {
    use super::*;
    use std::cell::Cell;
    use std::sync::Mutex;
    use std::sync::atomic::AtomicBool;
    use windows::Win32::Graphics::Direct3D12::*;

    static CRIAR: AtomicUsize = AtomicUsize::new(0);
    static MOSTRAR: AtomicUsize = AtomicUsize::new(0);
    static PRESA: Mutex<Vec<InlineHook>> = Mutex::new(Vec::new());
    /// Quantas imagens da janela do jogo passaram por ela.
    pub static VISTAS: AtomicU64 = AtomicU64::new(0);
    pub static LACOS: AtomicU64 = AtomicU64::new(0);

    /// O medidor da Steam: um retângulo na imagem do jogo, na fila dele, já dentro do `Present`.
    pub static MEDIDOR: AtomicBool = AtomicBool::new(false);
    pub const COR: [f32; 4] = [1.0, 0.0, 1.0, 1.0];
    /// Esquerda, alto, direita e baixo.
    pub const ONDE: [i32; 4] = [10, 6, 200, 20];

    fn medir(s: &IDXGISwapChain1) {
        let Some(fila) = jogo::FILA.lock().unwrap().clone() else {
            return;
        };
        let [left, top, right, bottom] = ONDE;
        let onde = windows::Win32::Foundation::RECT {
            left,
            top,
            right,
            bottom,
        };
        let alvo = D3D12_RESOURCE_STATE_RENDER_TARGET;
        // SAFETY: a imagem está em `PRESENT`; a placa termina antes de os objetos daqui serem soltos.
        unsafe {
            let s: IDXGISwapChain3 = s.cast().unwrap();
            let device: ID3D12Device = s.GetDevice().unwrap();
            let imagem: ID3D12Resource = s.GetBuffer(s.GetCurrentBackBufferIndex()).unwrap();
            let vistas: ID3D12DescriptorHeap = device
                .CreateDescriptorHeap(&D3D12_DESCRIPTOR_HEAP_DESC {
                    Type: D3D12_DESCRIPTOR_HEAP_TYPE_RTV,
                    NumDescriptors: 1,
                    ..Default::default()
                })
                .unwrap();
            let vista = vistas.GetCPUDescriptorHandleForHeapStart();
            device.CreateRenderTargetView(&imagem, None, vista);
            let tipo = D3D12_COMMAND_LIST_TYPE_DIRECT;
            let alocador: ID3D12CommandAllocator = device.CreateCommandAllocator(tipo).unwrap();
            let lista: ID3D12GraphicsCommandList =
                device.CreateCommandList(0, tipo, &alocador, None).unwrap();
            gpu::transicao(&lista, &imagem, D3D12_RESOURCE_STATE_PRESENT, alvo);
            lista.ClearRenderTargetView(vista, &COR, Some(&[onde]));
            gpu::transicao(&lista, &imagem, alvo, D3D12_RESOURCE_STATE_PRESENT);
            lista.Close().unwrap();
            fila.ExecuteCommandLists(&[Some(lista.cast().unwrap())]);
            let fence: ID3D12Fence = device.CreateFence(0, D3D12_FENCE_FLAG_NONE).unwrap();
            fila.Signal(&fence, 1).unwrap();
            fence.SetEventOnCompletion(1, Default::default()).unwrap();
        }
    }

    thread_local!(static FUNDO: Cell<u32> = const { Cell::new(0) });

    unsafe extern "system" fn mostrar(s: *mut c_void, sync: u32, flags: u32) -> HRESULT {
        let fundo = FUNDO.replace(FUNDO.get() + 1);
        if fundo == 0 {
            // SAFETY: a swapchain desta chamada, viva.
            let dela = unsafe { IDXGISwapChain1::from_raw_borrowed(&s).unwrap() };
            // SAFETY: idem.
            let janela = unsafe { dela.GetHwnd() };
            if janela.is_ok() && MEDIDOR.load(SeqCst) {
                medir(dela);
            }
            VISTAS.fetch_add(janela.is_ok() as u64, SeqCst);
        }
        let r = if fundo > 4 {
            LACOS.fetch_add(1, SeqCst);
            HRESULT(0)
        } else {
            // SAFETY: guardada antes de o gancho entrar; mesma assinatura.
            unsafe {
                let f: unsafe extern "system" fn(*mut c_void, u32, u32) -> HRESULT =
                    std::mem::transmute(MOSTRAR.load(SeqCst));
                f(s, sync, flags)
            }
        };
        FUNDO.set(fundo);
        r
    }

    unsafe extern "system" fn criar(
        f: *mut c_void,
        fila: *mut c_void,
        janela: *mut c_void,
        desc: *const c_void,
        cheia: *const c_void,
        saida: *mut c_void,
        feita: *mut *mut c_void,
    ) -> HRESULT {
        type Criar = unsafe extern "system" fn(
            *mut c_void,
            *mut c_void,
            *mut c_void,
            *const c_void,
            *const c_void,
            *mut c_void,
            *mut *mut c_void,
        ) -> HRESULT;
        // SAFETY: como em `mostrar`; com sucesso, `feita` é uma swapchain viva.
        unsafe {
            let original: Criar = std::mem::transmute(CRIAR.load(SeqCst));
            let r = original(f, fila, janela, desc, cheia, saida, feita);
            if r.is_ok() {
                prender(tabela(IDXGISwapChain1::from_raw_borrowed(&*feita).unwrap())[PRESENT]);
            }
            r
        }
    }

    fn prender(alvo: usize) {
        let mut presa = PRESA.lock().unwrap();
        if presa.iter().any(|h| h.target() == alvo) {
            return;
        }
        // SAFETY: `Present` de uma DLL que não sai da memória, ou o desvio de alguém, nesta mesma.
        unsafe {
            let mut h = InlineHook::new(alvo, mostrar as *const () as usize).unwrap();
            MOSTRAR.store(h.trampoline(), SeqCst);
            h.install().unwrap();
            presa.push(h);
        }
    }

    /// Entra no processo, para sempre, como a de verdade.
    pub fn entrar() {
        if CRIAR.load(SeqCst) != 0 {
            return;
        }
        // SAFETY: fábrica viva; a posição é a da `CreateSwapChainForHwnd`, com a assinatura de `criar`.
        unsafe {
            let f: IDXGIFactory2 = CreateDXGIFactory2(DXGI_CREATE_FACTORY_FLAGS(0)).unwrap();
            let alvo = *(*f.as_raw().cast::<*const usize>()).add(15);
            let mut h = InlineHook::new(alvo, criar as *const () as usize).unwrap();
            CRIAR.store(h.trampoline(), SeqCst);
            h.install().unwrap();
            std::mem::forget(h);
        }
    }
}

/// Em toda situação ela vê cada imagem que o jogo mostra: ligando e desligando cada escolha, com a swapchain nascida antes, durante e
/// depois.
#[test]
fn a_sobreposicao_ve_todas_as_imagens_do_jogo() {
    let mesa = Mesa::nova("steam");
    falsa::entrar();
    let monitor = |quadros| format!("enabled = false\n[monitor]\nframes = \"{quadros}\"\n");
    let casos = [
        DESLIGADO.to_string(),
        monitor("reprojection"),
        monitor("nvidia"),
        LIGADO.to_string(),
    ];
    for primeiro in &casos {
        mesa.configurar(primeiro);
        let vr = mesa.iniciar();
        if primeiro != DESLIGADO {
            ate("os ganchos", || hooks::installed() > 0);
        }
        let jogo = Jogo::abrir(Video::default());
        for caso in casos.iter().chain([primeiro]) {
            mesa.configurar(caso);
            let ligado = caso != DESLIGADO;
            ate("a troca", || (hooks::installed() > 0) == ligado);
            for refeita in [false, true] {
                if refeita {
                    jogo.pedir(Pedido::Recriar(Video::default()));
                }
                let vistas = falsa::VISTAS.load(SeqCst);
                jogo.andar(30);
                let vistas = falsa::VISTAS.load(SeqCst) - vistas;
                assert!(
                    vistas >= 29,
                    "{vistas} de 30; {primeiro:?} {caso:?} {refeita}"
                );
                assert_eq!(falsa::LACOS.load(SeqCst), 0);
                // Nada volta a entrar depois da troca.
                assert_eq!(hooks::installed() > 0, ligado, "{primeiro:?} {caso:?}");
            }
            if caso == LIGADO {
                // Um recado que só o headset mostrou não prende os ganchos depois de o VR desligar.
                mb_menu::note("só no headset");
            }
        }
        drop(vr);
        jogo.conferir();
        mesa.conferir_limpo();
    }
}

/// O medidor e os avisos da Steam saem em toda imagem que vai à tela, também nas geradas, sem piscar e sem a nossa saída sair da frente.
#[cfg(debug_assertions)]
#[test]
fn o_medidor_da_steam_sai_em_toda_imagem() {
    // Os ganchos dos dois ficam para sempre: cada ordem de entrada pede um processo só dela.
    const ORDEM: &str = "MB_TELA_ORDEM";
    let Some(ordem) = std::env::var_os(ORDEM) else {
        for ordem in ["ela", "nos"] {
            let feito = std::process::Command::new(std::env::current_exe().unwrap())
                .args(["steam::o_medidor_da_steam_sai_em_toda_imagem", "--exact"])
                .arg("--nocapture")
                .env(ORDEM, ordem)
                .output()
                .unwrap();
            let disse = String::from_utf8_lossy(&feito.stdout);
            let erros = String::from_utf8_lossy(&feito.stderr);
            assert!(feito.status.success(), "primeiro {ordem}: {disse}{erros}");
            assert!(disse.contains("1 passed"), "{disse}");
        }
        return;
    };
    let mesa = Mesa::nova("medidor");
    // Se ela entrou antes, desenha depois da nossa cópia, e o medidor sai parado. Se entrou depois, ele já vem na cópia, e na imagem gerada
    // anda com o jogo: alguns pontos.
    let antes = ordem == "ela";
    let folga = if antes { 0 } else { 6 };
    if antes {
        falsa::entrar();
    } else {
        mesa.configurar("enabled = false\n[monitor]\nframes = \"reprojection\"\n");
        let jogo = Jogo::abrir(Video::default());
        let vr = mesa.iniciar();
        ate("os ganchos", || hooks::installed() > 0);
        falsa::entrar();
        drop(vr);
        jogo.conferir();
    }
    let video = Video {
        tamanho: (640, 360),
        ..Video::default()
    };
    let jogo = Jogo::abrir(video);
    let vr = andando(&mesa, &jogo);
    let pasta = mesa.arquivo.with_file_name("fita");
    let gravar = |nome: &str| -> Vec<Vec<u8>> {
        let para = pasta.join(nome);
        mb_vr_d3d12::tape::record(para.clone(), 40, 1, prazo(20)).unwrap();
        let mut feitas: Vec<_> = (std::fs::read_dir(&para).unwrap())
            .map(|f| f.unwrap().path())
            .filter(|f| f.extension().is_some_and(|e| e == "bin"))
            .collect();
        feitas.sort();
        feitas.iter().map(|f| std::fs::read(f).unwrap()).collect()
    };
    let ponto = |imagem: &[u8], x: i32, y: i32| -> [u8; 3] {
        imagem[((y * 640 + x) * 4) as usize..][..3]
            .try_into()
            .unwrap()
    };
    let vistos = || [0, 1].map(|i| mb_vr_d3d12::flat::SHOWN[i].load(SeqCst));
    ate("os quadros gerados", || vistos()[1] > 30);
    let nascidas = mb_vr_d3d12::flat::BORN.load(SeqCst);
    for ligado in [false, true, false, true] {
        falsa::MEDIDOR.store(ligado, SeqCst);
        jogo.andar(30);
        let antes = vistos();
        let imagens = gravar(if ligado { "com" } else { "sem" });
        let feitas = [0, 1].map(|i| vistos()[i] - antes[i]);
        assert!(feitas[0] > 5 && feitas[1] > 5, "{feitas:?}");
        assert_eq!(imagens.len(), 40);
        let [left, top, right, bottom] = falsa::ONDE;
        for (n, imagem) in imagens.iter().enumerate() {
            for (x, y) in [
                (left + folga, top),
                (right - 1 - folga, bottom - 1),
                (100, 12),
            ] {
                let tem = ponto(imagem, x, y) == [255, 0, 255];
                assert_eq!(tem, ligado, "imagem {n}, em {x} {y}");
            }
            // Em volta dele, só o jogo.
            for (x, y) in [
                (left - 1 - folga, top),
                (right + folga, top),
                (100, bottom),
                (100, 100),
            ] {
                assert_ne!(ponto(imagem, x, y), [255, 0, 255], "imagem {n}, em {x} {y}");
            }
        }
    }
    assert!(mb_vr_d3d12::flat::covers());
    assert_eq!(mb_vr_d3d12::flat::BORN.load(SeqCst), nascidas);
    // Trocar de tamanho e fechar com ele na tela.
    jogo.pedir(Pedido::Mudar(Video {
        tamanho: (800, 450),
        ..video
    }));
    let antes = vistos();
    ate("de novo, no tamanho novo", || vistos()[1] > antes[1] + 30);
    falsa::MEDIDOR.store(false, SeqCst);
    drop(vr);
    *mesa.profundidade.lock().unwrap() = None;
    jogo.conferir();
    mesa.conferir_limpo();
}

/// O arquivo da DLL em que este endereço está. Vazio = memória avulsa.
fn modulo(endereco: usize) -> String {
    let mut m = HMODULE::default();
    let como =
        GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT;
    let mut nome = [0u16; 260];
    // SAFETY: com esta opção o endereço só é comparado, e o destino tem o tamanho informado.
    let n = unsafe {
        if GetModuleHandleExW(como, PCWSTR(endereco as *const u16), &mut m).is_err() {
            return String::new();
        }
        GetModuleFileNameW(Some(m), &mut nome)
    };
    let nome = String::from_utf16_lossy(&nome[..n as usize]);
    nome.rsplit('\\').next().unwrap_or_default().to_string()
}

/// Por onde passa uma chamada a esta função, seguindo os saltos do começo de cada trecho. No nosso desvio, segue pelo que ele chama.
fn caminho(mut onde: usize) -> Vec<String> {
    let nosso = modulo(caminho as *const () as usize);
    let (mut passos, mut antes) = (Vec::new(), 0);
    for _ in 0..12 {
        let nome = modulo(onde);
        passos.push(nome.clone());
        if nome == nosso {
            // A página do salto leva também o começo copiado da função, logo depois dele.
            onde = antes + 16;
        }
        antes = onde;
        // SAFETY: começo de uma função ou de um trampolim, com mais de 14 bytes de código.
        let b = unsafe { std::slice::from_raw_parts(onde as *const u8, 14) };
        let longe = |i: usize| i32::from_le_bytes(b[i..i + 4].try_into().unwrap()) as isize;
        onde = match (b[0], b[1]) {
            (0xE9, _) => onde.wrapping_add_signed(5 + longe(1)),
            // SAFETY: o salto lê o destino deste lugar.
            (0xFF, 0x25) => unsafe {
                std::ptr::read_unaligned(onde.wrapping_add_signed(6 + longe(2)) as *const usize)
            },
            _ => {
                passos.push(format!("{:02x?}", &b[..8]));
                break;
            }
        };
    }
    passos
}

/// A de verdade continua no caminho das imagens, e a tabela é a do Windows.
fn conferir(quando: &str, jogo: &Jogo) {
    let t = tabela(&outra_swapchain(&jogo.device));
    for i in [PRESENT, 13, 22] {
        let c = caminho(t[i]);
        println!("{quando}, função {i}: {c:?}");
        assert_eq!(c[0], "dxgi.dll");
        assert!(c.iter().any(|p| p == "GameOverlayRenderer64.dll"));
    }
}

/// Com a sobreposição de verdade, de `MB_STEAM_OVERLAY`. `MB_ORDEM`: `steam` = nós por último; `nos` = ela por último.
#[test]
#[ignore = "pede a GameOverlayRenderer64.dll da Steam instalada, e um processo só dela"]
fn com_a_sobreposicao_de_verdade() {
    let dll = std::env::var("MB_STEAM_OVERLAY").unwrap();
    let mesa = Mesa::nova("steam-de-verdade");
    // SAFETY: a DLL da Steam, como ela mesma faz nos jogos.
    let carregar = || unsafe { LoadLibraryW(&windows::core::HSTRING::from(&dll)) }.unwrap();
    let ordem = std::env::var("MB_ORDEM").unwrap_or_default();
    let antes = ordem != "steam";
    if ordem != "nos" {
        carregar();
    }
    let monitor = "enabled = false\n[monitor]\nframes = \"reprojection\"\n";
    let mut vr = None;
    if antes {
        mesa.configurar(monitor);
        vr = Some(mesa.iniciar());
        ate("os ganchos", || hooks::installed() > 0);
        if ordem == "nos" {
            carregar();
        }
    }
    let jogo = Jogo::abrir(Video::default());
    jogo.andar(50);
    conferir("jogo aberto", &jogo);
    let vr = vr.unwrap_or_else(|| mesa.iniciar());
    for i in 0..2 {
        mesa.configurar(monitor);
        ate("os ganchos", || hooks::installed() > 0);
        jogo.andar(100);
        conferir(&format!("ligado {i}"), &jogo);
        jogo.pedir(Pedido::Recriar(Video::default()));
        jogo.andar(50);
        conferir(&format!("swapchain refeita {i}"), &jogo);
        mesa.configurar(DESLIGADO);
        ate("desligar", || hooks::installed() == 0);
        jogo.andar(50);
        conferir(&format!("desligado {i}"), &jogo);
    }
    drop(vr);
    jogo.conferir();
}
