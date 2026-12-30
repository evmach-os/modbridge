//! Guarda a profundidade de cada quadro na hora em que o jogo a entrega, até a imagem dele ser mostrada.
//!
//! O jogo avisa no meio do desenho, com a lista de comandos aberta. Só ali sabemos em que estado a textura dele está, então a
//! cópia entra nessa mesma lista. No `Present` procuramos a cópia pelo número do quadro.

use std::ffi::c_void;
use std::sync::{Mutex, MutexGuard, PoisonError};

use mb_dlss::later::{self, Later, Uses};
use windows::Win32::Graphics::Direct3D12::*;
use windows::core::{GUID, Interface, Result};

use crate::capture::DepthShape;
use crate::gpu;

/// Mais do que um jogo desenha adiantado.
const KEPT: usize = 5;

/// Uma cópia, para quem a usa não depender do `windows`.
pub type Texture = ID3D12Resource;

struct Copy {
    texture: ID3D12Resource,
    /// O número do quadro e a parte usada.
    frame: Option<(usize, [u32; 4])>,
    /// Só a primeira metade chegou, deste quadro.
    half: Option<usize>,
}

struct Kept {
    shape: DepthShape,
    device: usize,
    copies: Vec<Copy>,
    next: usize,
    /// As listas do jogo que escreveram nas cópias. As nossas, que as leem, seguram cada uma até a cerca delas.
    uses: Uses,
}

#[derive(Default)]
struct Inner {
    kept: Option<Kept>,
    /// O que falta criar, fora da thread do jogo.
    wanted: Option<(ID3D12Device, DepthShape)>,
}

/// As últimas profundidades, ou as últimas imagens de um HUD.
pub struct DepthCopies(
    Mutex<Inner>,
    fn(&ID3D12Resource, [u32; 4]) -> Option<DepthShape>,
);

impl Default for DepthCopies {
    fn default() -> Self {
        Self::new()
    }
}

impl DepthCopies {
    pub const fn new() -> Self {
        Self::with(DepthShape::of)
    }

    /// Para cor de 8 bits com alfa. As cópias são `R8G8B8A8_TYPELESS`: leia com o formato que a cor do jogo tem.
    pub const fn of_color() -> Self {
        Self::with(DepthShape::of_color)
    }

    /// Para vetores de movimento.
    pub const fn of_motion() -> Self {
        Self::with(DepthShape::of_motion)
    }

    const fn with(shape: fn(&ID3D12Resource, [u32; 4]) -> Option<DepthShape>) -> Self {
        let inner = Inner {
            kept: None,
            wanted: None,
        };
        Self(Mutex::new(inner), shape)
    }

    fn lock(&self) -> MutexGuard<'_, Inner> {
        self.0.lock().unwrap_or_else(PoisonError::into_inner)
    }

    /// Copia a profundidade do quadro `frame`. `area`: esquerda, topo, largura e altura usadas (zero = tudo). Não aloca nem
    /// espera: sem lugar pronto, este quadro fica sem.
    ///
    /// # Safety
    /// `commands` é a `ID3D12GraphicsCommandList` aberta do jogo, e `depth` a `ID3D12Resource` dele, que está em `state`
    /// neste ponto da lista.
    pub unsafe fn copy(
        &self,
        commands: *mut c_void,
        depth: *mut c_void,
        state: u32,
        area: [u32; 4],
        frame: usize,
    ) -> bool {
        // SAFETY: contrato desta função.
        unsafe { self.record(commands, depth, state, area, frame, None) }
    }

    /// Duas imagens do mesmo quadro numa textura só, do dobro da altura: `half` 0 em cima e 1 embaixo, nesta ordem. A cópia só
    /// vale com as duas. Aqui o lugar tem de existir: ver [`Self::expect_halves`]. Pode esperar outra thread por alguns µs.
    ///
    /// # Safety
    /// Como em [`Self::copy`].
    pub unsafe fn copy_half(
        &self,
        commands: *mut c_void,
        image: *mut c_void,
        state: u32,
        frame: usize,
        half: u32,
    ) -> bool {
        // SAFETY: contrato desta função.
        unsafe { self.record(commands, image, state, [0; 4], frame, Some(half.min(1))) }
    }

    /// Há lugar para as duas metades de `image`? Se não, [`Self::prepare`] vai criar.
    ///
    /// # Safety
    /// `image` é uma `ID3D12Resource` viva.
    pub unsafe fn expect_halves(&self, image: *mut c_void) -> bool {
        // SAFETY: contrato desta função.
        let Some(image) = (unsafe { ID3D12Resource::from_raw_borrowed(&image) }) else {
            return false;
        };
        // SAFETY: textura viva.
        let desc = unsafe { image.GetDesc() };
        let whole = [0, 0, desc.Width as u32, desc.Height];
        let Some(shape) = (self.1)(image, whole).map(DepthShape::doubled) else {
            return false;
        };
        let mut device: Option<ID3D12Device> = None;
        // SAFETY: textura viva; destino válido.
        let Some(device) = unsafe { image.GetDevice(&mut device) }.ok().and(device) else {
            return false;
        };
        let Ok(mut inner) = self.0.try_lock() else {
            return false;
        };
        let fits = |k: &Kept| k.shape == shape && k.device == device.as_raw() as usize;
        if inner.kept.as_ref().is_some_and(fits) {
            return true;
        }
        inner.wanted = Some((device, shape));
        false
    }

    /// # Safety
    /// Como em [`Self::copy`].
    unsafe fn record(
        &self,
        commands: *mut c_void,
        depth: *mut c_void,
        state: u32,
        area: [u32; 4],
        frame: usize,
        half: Option<u32>,
    ) -> bool {
        // SAFETY: contrato desta função; as referências são só emprestadas.
        let (list, depth) = unsafe {
            match (
                ID3D12GraphicsCommandList::from_raw_borrowed(&commands),
                ID3D12Resource::from_raw_borrowed(&depth),
            ) {
                (Some(l), Some(d)) => (l, d),
                _ => return false,
            }
        };
        // SAFETY: textura viva.
        let desc = unsafe { depth.GetDesc() };
        let area = match area {
            [_, _, 0, _] | [_, _, _, 0] => [0, 0, desc.Width as u32, desc.Height],
            a => a,
        };
        let Some(shape) = (self.1)(depth, area) else {
            return false;
        };
        let shape = if half.is_some() {
            shape.doubled()
        } else {
            shape
        };
        let mut inner = match (half, self.0.try_lock()) {
            (_, Ok(inner)) => inner,
            // O jogo já desenhou contando com esta cópia.
            (Some(_), Err(_)) => self.lock(),
            (None, Err(_)) => return false,
        };
        let Inner { kept, wanted } = &mut *inner;
        let mut device: Option<ID3D12Device> = None;
        // SAFETY: textura viva; destino válido.
        if unsafe { depth.GetDevice(&mut device) }.is_err() {
            return false;
        }
        let Some(device) = device else { return false };
        let fits = |k: &&mut Kept| k.shape == shape && k.device == device.as_raw() as usize;
        let Some(kept) = kept.as_mut().filter(fits) else {
            *wanted = Some((device, shape));
            return false;
        };
        if half != Some(1) {
            kept.next += 1;
        }
        let copy = &mut kept.copies[(kept.next + KEPT - 1) % KEPT];
        if half == Some(1) && copy.half != Some(frame) {
            return false;
        }
        let state = D3D12_RESOURCE_STATES(state as i32);
        let (from, to) = (
            D3D12_RESOURCE_STATE_COPY_SOURCE,
            D3D12_RESOURCE_STATE_COPY_DEST,
        );
        // SAFETY: a lista está aberta (contrato). A cópia mais velha já foi mostrada, e a GPU executa na ordem.
        unsafe {
            hold(list, &copy.texture, std::ptr::from_ref(self) as usize);
            // Um estado que já permite copiar não precisa mudar.
            let change = !state.contains(from);
            if change {
                gpu::transition(list, depth, state, from);
            }
            gpu::transition(list, &copy.texture, D3D12_RESOURCE_STATE_COMMON, to);
            list.CopyTextureRegion(
                &gpu::first_subresource(&copy.texture),
                0,
                half.unwrap_or(0) * desc.Height,
                0,
                &gpu::first_subresource(depth),
                None,
            );
            gpu::transition(list, &copy.texture, to, D3D12_RESOURCE_STATE_COMMON);
            if change {
                gpu::transition(list, depth, from, state);
            }
            kept.uses.add(Some(later::once(list)));
        }
        copy.half = (half == Some(0)).then_some(frame);
        copy.frame = (half != Some(0)).then_some((frame, area));
        true
    }

    /// A cópia inteira mais nova, de qualquer quadro.
    pub fn latest(&self) -> Option<ID3D12Resource> {
        let inner = self.0.try_lock().ok()?;
        let kept = inner.kept.as_ref()?;
        (1..=KEPT)
            .map(|back| &kept.copies[(kept.next + KEPT - back) % KEPT])
            .find(|c| c.frame.is_some())
            .map(|c| c.texture.clone())
    }

    /// A cópia do quadro `frame`, em `COMMON`, e a parte usada. Use um número que não se repita: por um
    /// endereço que o jogo reaproveita, um quadro sem a sua cópia receberia a de outro.
    pub fn of(&self, frame: usize) -> Option<(ID3D12Resource, [u32; 4])> {
        let inner = self.0.try_lock().ok()?;
        let kept = inner.kept.as_ref()?;
        (1..=KEPT)
            .map(|back| &kept.copies[(kept.next + KEPT - back) % KEPT])
            .find_map(|c| {
                c.frame
                    .filter(|(f, _)| *f == frame)
                    .map(|(_, area)| (c.texture.clone(), area))
            })
    }

    /// Cria as texturas que faltam. Chame de tempos em tempos, fora das threads do jogo.
    pub fn prepare(&self) -> Result<()> {
        later::forget_lost();
        let Some((device, shape)) = self.lock().wanted.take() else {
            return Ok(());
        };
        if later::too_many_left() {
            return Ok(());
        }
        later::prepare(&device);
        let copies = (0..KEPT)
            .map(|_| {
                Ok(Copy {
                    texture: shape.texture(&device)?,
                    frame: None,
                    half: None,
                })
            })
            .collect::<Result<Vec<_>>>()?;
        let new = Kept {
            shape,
            device: device.as_raw() as usize,
            copies,
            next: 0,
            uses: Uses::default(),
        };
        let old = self.lock().kept.replace(new);
        retire(old);
        Ok(())
    }

    /// Solta tudo, depois de a GPU terminar. Não espera.
    pub fn clear(&self) {
        later::forget_lost();
        let old = std::mem::take(&mut *self.lock());
        retire(old.kept);
    }
}

/// Faz a lista segurar `texture` até receber outra cópia, ou acabar. `owner` separa quem guarda coisas diferentes na mesma lista.
///
/// # Safety
/// `list` viva.
unsafe fn hold(list: &ID3D12GraphicsCommandList, texture: &ID3D12Resource, owner: usize) {
    let id = GUID::from_u128(0x6d6f_6462_7269_6467_0000_0000_0000_0000 | owner as u128);
    // SAFETY: contrato; a lista soma a referência dela. Sem isso, vale só a marca.
    let _ = unsafe { list.SetPrivateDataInterface(&id, texture) };
}

fn retire(old: Option<Kept>) {
    if let Some(old) = old {
        // Solto com ela dentro, espera numa thread que a placa a largue.
        let textures: Vec<_> = old.copies.into_iter().map(|c| c.texture).collect();
        Later::new(1).put(textures, old.uses);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::gpu_de_teste::{Gpu, donos};
    use windows::Win32::Graphics::Dxgi::Common::*;

    #[test]
    fn guarda_as_ultimas_pelo_nome_do_quadro() {
        let _vez = crate::um_por_vez();
        let mut gpu = Gpu::nova(None, false).unwrap();
        let estado = D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE
            | D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
        let jogo = gpu
            .textura(
                (64, 32),
                DXGI_FORMAT_R32_TYPELESS,
                D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL,
                estado,
                None,
            )
            .unwrap();
        let copias = DepthCopies::new();
        let mut copiar = |quadro: usize, area| {
            let mut foi = false;
            // SAFETY: lista aberta e textura viva, no estado certo.
            gpu.enviar(|l| unsafe {
                foi = copias.copy(l.as_raw(), jogo.as_raw(), estado.0 as u32, area, quadro);
            })
            .unwrap();
            foi
        };
        assert!(!copiar(1, [0; 4]), "ainda sem lugar");
        copias.prepare().unwrap();
        assert!(copiar(2, [0; 4]));
        assert!(copias.of(1).is_none());
        assert_eq!(copias.of(2).unwrap().1, [0, 0, 64, 32]);
        for i in 0..20 {
            assert!(copiar(100 + i % 4, [0, 0, 40 + i as u32, 30]));
        }
        assert!(copias.of(2).is_none(), "já saiu");
        assert_eq!(copias.of(103).unwrap().1, [0, 0, 59, 30], "a mais nova");
        assert!(!copiar(1, [0, 0, 65, 32]), "parte maior que a textura");
        gpu.esperar().unwrap();
        copias.clear();
        assert!(copias.of(103).is_none());
    }

    #[test]
    fn numa_travada_nenhum_quadro_recebe_a_copia_de_outro() {
        let _vez = crate::um_por_vez();
        let mut gpu = Gpu::nova(None, false).unwrap();
        let estado = D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE
            | D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
        let marcas = D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL;
        let jogo = gpu
            .textura((256, 32), DXGI_FORMAT_R32_TYPELESS, marcas, estado, None)
            .unwrap();
        // A 60 quadros por segundo, com as cópias paradas por `travada` ms. A largura diz de que quadro é a cópia.
        let mut trocadas = |travada: usize, nome: fn(usize) -> usize| {
            let copias = DepthCopies::new();
            let presas = 10..10 + travada.div_ceil(16);
            let mut copiar = |n: usize| {
                // SAFETY: lista aberta e textura viva, no estado certo.
                gpu.enviar(|l| unsafe {
                    let area = [0, 0, 1 + n as u32, 32];
                    copias.copy(l.as_raw(), jogo.as_raw(), estado.0 as u32, area, nome(n));
                })
                .unwrap();
            };
            copiar(0);
            copias.prepare().unwrap();
            let mut erradas = 0;
            for n in 0..presas.end + 10 {
                if !presas.contains(&n) {
                    copiar(n);
                }
                let achada = copias.of(nome(n)).map(|(_, area)| area[2] as usize - 1);
                assert_eq!(achada == Some(n), !presas.contains(&n));
                erradas += usize::from(achada.is_some_and(|a| a != n));
            }
            gpu.esperar().unwrap();
            erradas
        };
        for (travada, quadros) in [(50, 4), (200, 13), (1000, 63)] {
            assert_eq!(trocadas(travada, |n| 100 + n % 2), quadros, "por endereço");
            assert_eq!(trocadas(travada, |n| 100 + n), 0, "por número");
        }
    }

    /// O jogo grava a cópia, para de repente, e o modo é trocado antes de ele mandar a lista. Com a lista enviada e a placa atrasada, o
    /// teste é outro, num processo só dele: `tests/fila_parada.rs`.
    #[test]
    fn a_lista_ainda_nao_enviada_segura_a_copia() {
        let _vez = crate::um_por_vez();
        let mut gpu = Gpu::nova(None, false).unwrap();
        let estado = D3D12_RESOURCE_STATE_COMMON;
        let marcas = D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL;
        let jogo = gpu
            .textura((64, 32), DXGI_FORMAT_R32_TYPELESS, marcas, estado, None)
            .unwrap();
        let copias = DepthCopies::new();
        let copiar = |l: &ID3D12GraphicsCommandList, quadro| {
            // SAFETY: lista aberta e textura viva, no estado certo.
            unsafe { copias.copy(l.as_raw(), jogo.as_raw(), estado.0 as u32, [0; 4], quadro) }
        };
        gpu.enviar(|l| assert!(!copiar(l, 1))).unwrap();
        copias.prepare().unwrap();
        let (mut vivas, mut memoria) = (0, None);
        gpu.enviar(|l| {
            assert!(copiar(l, 2));
            let (textura, _) = copias.of(2).unwrap();
            copias.clear();
            std::thread::sleep(std::time::Duration::from_millis(500));
            vivas = donos(&textura);
            memoria = Some(textura);
        })
        .unwrap();
        gpu.esperar().unwrap();
        assert!(vivas > 1, "só o teste ainda a segurava");
    }

    #[test]
    fn guarda_a_cor_de_um_hud() {
        let _vez = crate::um_por_vez();
        let mut gpu = Gpu::nova(None, false).unwrap();
        let hud = |formato| {
            let marcas = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
            let estado = D3D12_RESOURCE_STATE_RENDER_TARGET;
            gpu.textura((64, 32), formato, marcas, estado, None)
                .unwrap()
        };
        let (certo, outro) = (
            hud(DXGI_FORMAT_R8G8B8A8_UNORM_SRGB),
            hud(DXGI_FORMAT_R32_FLOAT),
        );
        let copias = DepthCopies::of_color();
        let mut copiar = |de: &ID3D12Resource, quadro| {
            let mut foi = false;
            let estado = D3D12_RESOURCE_STATE_RENDER_TARGET.0 as u32;
            // SAFETY: lista aberta e textura viva, no estado certo.
            gpu.enviar(|l| unsafe {
                foi = copias.copy(l.as_raw(), de.as_raw(), estado, [0; 4], quadro);
            })
            .unwrap();
            foi
        };
        assert!(!copiar(&certo, 1));
        copias.prepare().unwrap();
        assert!(copiar(&certo, 2));
        assert!(!copiar(&outro, 3), "não é cor de 8 bits");
        assert_eq!(copias.of(2).unwrap().1, [0, 0, 64, 32]);
        gpu.esperar().unwrap();
    }

    #[test]
    fn os_dois_olhos_do_hud_ficam_um_embaixo_do_outro() {
        let _vez = crate::um_por_vez();
        let mut gpu = Gpu::nova(None, false).unwrap();
        let marcas = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        let estado = D3D12_RESOURCE_STATE_RENDER_TARGET;
        let hud = gpu
            .textura(
                (64, 32),
                DXGI_FORMAT_R8G8B8A8_UNORM_SRGB,
                marcas,
                estado,
                None,
            )
            .unwrap();
        let copias = DepthCopies::of_color();
        // SAFETY: textura viva.
        assert!(!unsafe { copias.expect_halves(hud.as_raw()) });
        copias.prepare().unwrap();
        // SAFETY: idem.
        assert!(unsafe { copias.expect_halves(hud.as_raw()) });
        let mut copiar = |quadro, metade| {
            let mut foi = false;
            // SAFETY: lista aberta e textura viva, no estado certo.
            gpu.enviar(|l| unsafe {
                foi = copias.copy_half(l.as_raw(), hud.as_raw(), estado.0 as u32, quadro, metade);
            })
            .unwrap();
            foi
        };
        assert!(!copiar(7, 1), "a segunda sem a primeira");
        assert!(copiar(7, 0));
        assert!(
            copias.of(7).is_none() && copias.latest().is_none(),
            "falta um olho"
        );
        assert!(copiar(7, 1));
        let (textura, _) = copias.of(7).unwrap();
        // SAFETY: textura viva.
        let desc = unsafe { textura.GetDesc() };
        assert_eq!((desc.Width, desc.Height), (64, 64));
        assert!(copiar(8, 0));
        assert!(copias.latest().is_some(), "o 7 continua valendo");
        gpu.esperar().unwrap();
    }

    /// `cargo test --release -p mb-vr-d3d12 --lib -- --ignored --nocapture custo_da_copia`, com o jogo fechado.
    #[test]
    #[ignore = "mede a placa"]
    fn custo_da_copia_do_hud() {
        let _vez = crate::um_por_vez();
        let mut gpu = Gpu::nova(None, false).unwrap();
        let estado = D3D12_RESOURCE_STATE_COMMON;
        // Sem repetição: a placa comprime o que é liso, e a cópia sairia mais barata do que é.
        let mut x = 1u32;
        let ruido: Vec<u8> = std::iter::repeat_with(|| {
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            x.to_le_bytes()
        })
        .take(2560 * 1440)
        .flatten()
        .collect();
        let formato = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
        let hud = crate::rebuild::tests::textura(&mut gpu, (2560, 1440), formato, &ruido);
        let copias = DepthCopies::of_color();
        // SAFETY: textura viva.
        unsafe { copias.expect_halves(hud.as_raw()) };
        copias.prepare().unwrap();
        let mut tempos: Option<ID3D12QueryHeap> = None;
        let mut leitura: Option<ID3D12Resource> = None;
        // SAFETY: device vivo; estruturas completas.
        let por_segundo = unsafe {
            let desc = D3D12_QUERY_HEAP_DESC {
                Type: D3D12_QUERY_HEAP_TYPE_TIMESTAMP,
                Count: 2,
                NodeMask: 0,
            };
            gpu.device.CreateQueryHeap(&desc, &mut tempos).unwrap();
            let heap = D3D12_HEAP_PROPERTIES {
                Type: D3D12_HEAP_TYPE_READBACK,
                ..Default::default()
            };
            let desc = D3D12_RESOURCE_DESC {
                Dimension: D3D12_RESOURCE_DIMENSION_BUFFER,
                Width: 16,
                Height: 1,
                DepthOrArraySize: 1,
                MipLevels: 1,
                SampleDesc: DXGI_SAMPLE_DESC {
                    Count: 1,
                    Quality: 0,
                },
                Layout: D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
                ..Default::default()
            };
            let (livre, destino) = (D3D12_HEAP_FLAG_NONE, D3D12_RESOURCE_STATE_COPY_DEST);
            gpu.device
                .CreateCommittedResource(&heap, livre, &desc, destino, None, &mut leitura)
                .unwrap();
            gpu.queue.GetTimestampFrequency().unwrap() as f64
        };
        let (tempos, leitura) = (tempos.unwrap(), leitura.unwrap());
        let (mut placa, mut processador) = (Vec::new(), Vec::new());
        for quadro in 0..300 {
            // SAFETY: lista aberta e objetos vivos, nos estados certos.
            gpu.enviar(|l| unsafe {
                l.EndQuery(&tempos, D3D12_QUERY_TYPE_TIMESTAMP, 0);
                let inicio = std::time::Instant::now();
                for metade in [0, 1] {
                    let estado = estado.0 as u32;
                    assert!(copias.copy_half(l.as_raw(), hud.as_raw(), estado, quadro, metade));
                }
                processador.push(inicio.elapsed().as_secs_f64() * 1e6);
                l.EndQuery(&tempos, D3D12_QUERY_TYPE_TIMESTAMP, 1);
                l.ResolveQueryData(&tempos, D3D12_QUERY_TYPE_TIMESTAMP, 0, 2, &leitura, 0);
            })
            .unwrap();
            gpu.esperar().unwrap();
            let mut onde = std::ptr::null_mut();
            // SAFETY: a GPU já escreveu os dois números.
            let [de, ate] = unsafe {
                leitura.Map(0, None, Some(&mut onde)).unwrap();
                let lido = onde.cast::<[u64; 2]>().read();
                leitura.Unmap(0, None);
                lido
            };
            placa.push((ate - de) as f64 / por_segundo * 1e6);
        }
        for (nome, mut v) in [("placa", placa), ("processador", processador)] {
            v.sort_by(f64::total_cmp);
            println!(
                "{nome}: mediana {:.1} µs, 95% abaixo de {:.1} µs (dois olhos)",
                v[v.len() / 2],
                v[v.len() * 95 / 100]
            );
        }
    }
}
