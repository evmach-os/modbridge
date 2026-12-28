//! Copia a imagem do headset para a memória sem esperar a placa: quem fotografa ou mede não pode mudar o ritmo do que está medindo.

use std::mem::ManuallyDrop;
use std::sync::{Mutex, PoisonError};

use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::core::{Error, Interface, Result};

use crate::{Rgba, gpu};

/// Uma cópia a caminho, ou pronta. Quem a larga não precisa esperar: as peças voltam para [`FREE`] e só servem de novo, ou são
/// soltas, depois que a placa termina. Soltar a memória ou o alocador antes disso derruba o driver.
pub struct Tap(ManuallyDrop<Parts>);

struct Parts {
    /// A imagem copiada: quem a fez pode soltá-la com a cópia ainda na fila.
    image: Option<ID3D12Resource>,
    buffer: ID3D12Resource,
    allocator: ID3D12CommandAllocator,
    list: ID3D12GraphicsCommandList,
    fence: ID3D12Fence,
    value: u64,
    place: D3D12_PLACED_SUBRESOURCE_FOOTPRINT,
}

// SAFETY: os objetos do D3D12 podem ser usados de qualquer thread, e cada cópia tem um dono só.
unsafe impl Send for Parts {}

/// As largadas. Algumas a placa ainda usa.
static FREE: Mutex<Vec<Parts>> = Mutex::new(Vec::new());

fn free() -> std::sync::MutexGuard<'static, Vec<Parts>> {
    FREE.lock().unwrap_or_else(PoisonError::into_inner)
}

/// Antes de soltar a sessão: as cópias são do device dela. As que a placa ainda usa ficam para a próxima vez.
pub fn clear() {
    free().retain(|p| !p.is_ready());
}

impl Drop for Tap {
    fn drop(&mut self) {
        // SAFETY: só aqui, e ninguém mais usa `self`.
        let mut parts = unsafe { ManuallyDrop::take(&mut self.0) };
        if parts.is_ready() {
            parts.image = None;
        }
        free().push(parts);
    }
}

fn footprint(
    device: &ID3D12Device,
    image: &ID3D12Resource,
) -> (D3D12_PLACED_SUBRESOURCE_FOOTPRINT, u64) {
    let (mut place, mut total) = (Default::default(), 0);
    // SAFETY: textura viva; destinos válidos.
    unsafe {
        let desc = image.GetDesc();
        device.GetCopyableFootprints(
            &desc,
            0,
            1,
            0,
            Some(&mut place),
            None,
            None,
            Some(&mut total),
        );
    }
    if place.Footprint.Format == DXGI_FORMAT_R8G8B8A8_TYPELESS {
        place.Footprint.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    }
    (place, total)
}

/// Um pedaço da imagem, em partes dela: esquerda, topo, direita e fundo.
pub type Part = [f32; 4];

/// O lugar de só um pedaço, e o pedaço em pontos.
fn part_of(
    (mut place, _): (D3D12_PLACED_SUBRESOURCE_FOOTPRINT, u64),
    part: Part,
) -> (D3D12_PLACED_SUBRESOURCE_FOOTPRINT, u64, D3D12_BOX) {
    let f = &mut place.Footprint;
    let at = |size: u32, part: f32| (size as f32 * part.clamp(0.0, 1.0)) as u32;
    let area = D3D12_BOX {
        left: at(f.Width, part[0]),
        top: at(f.Height, part[1]),
        front: 0,
        right: at(f.Width, part[2]),
        bottom: at(f.Height, part[3]),
        back: 1,
    };
    (f.Width, f.Height) = (area.right - area.left, area.bottom - area.top);
    f.RowPitch = (f.Width * 4).next_multiple_of(D3D12_TEXTURE_DATA_PITCH_ALIGNMENT);
    let total = u64::from(f.RowPitch) * u64::from(f.Height);
    (place, total, area)
}

impl Parts {
    fn is_ready(&self) -> bool {
        // SAFETY: fence viva.
        unsafe { self.fence.GetCompletedValue() >= self.value }
    }

    fn new(
        device: &ID3D12Device,
        (place, total): (D3D12_PLACED_SUBRESOURCE_FOOTPRINT, u64),
    ) -> Result<Self> {
        let mut buffer: Option<ID3D12Resource> = None;
        // SAFETY: device vivo; as estruturas vivem até o fim das chamadas.
        unsafe {
            device.CreateCommittedResource(
                &D3D12_HEAP_PROPERTIES {
                    Type: D3D12_HEAP_TYPE_READBACK,
                    ..Default::default()
                },
                D3D12_HEAP_FLAG_NONE,
                &D3D12_RESOURCE_DESC {
                    Dimension: D3D12_RESOURCE_DIMENSION_BUFFER,
                    Width: total,
                    Height: 1,
                    DepthOrArraySize: 1,
                    MipLevels: 1,
                    SampleDesc: DXGI_SAMPLE_DESC {
                        Count: 1,
                        Quality: 0,
                    },
                    Layout: D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
                    ..Default::default()
                },
                D3D12_RESOURCE_STATE_COPY_DEST,
                None,
                &mut buffer,
            )?;
            let kind = D3D12_COMMAND_LIST_TYPE_DIRECT;
            let allocator: ID3D12CommandAllocator = device.CreateCommandAllocator(kind)?;
            let list: ID3D12GraphicsCommandList =
                device.CreateCommandList(0, kind, &allocator, None)?;
            list.Close()?;
            Ok(Self {
                image: None,
                buffer: buffer.ok_or_else(Error::empty)?,
                allocator,
                list,
                fence: device.CreateFence(0, D3D12_FENCE_FLAG_NONE)?,
                value: 0,
                place,
            })
        }
    }
}

impl Tap {
    /// Deixa `count` lugares prontos, para criar memória fora da hora da foto.
    pub fn reserve(queue: &ID3D12CommandQueue, image: &ID3D12Resource, count: usize) -> Result<()> {
        let mut device: Option<ID3D12Device> = None;
        // SAFETY: fila viva; destino válido.
        unsafe { queue.GetDevice(&mut device) }?;
        let device = device.ok_or_else(Error::empty)?;
        let ready = || free().iter().filter(|p| p.is_ready()).count();
        while ready() < count {
            let new = Parts::new(&device, footprint(&device, image))?;
            free().push(new);
        }
        Ok(())
    }

    /// Entra na fila do aplicativo, depois do desenho desta imagem.
    pub fn take(queue: &ID3D12CommandQueue, image: &ID3D12Resource) -> Result<Self> {
        Self::take_part(queue, image, [0.0, 0.0, 1.0, 1.0])
    }

    /// Só um pedaço: quem mede a cada quadro não pode pesar.
    pub fn take_part(
        queue: &ID3D12CommandQueue,
        image: &ID3D12Resource,
        part: Part,
    ) -> Result<Self> {
        let mut device: Option<ID3D12Device> = None;
        // SAFETY: fila viva; destino válido.
        unsafe { queue.GetDevice(&mut device) }?;
        let device = device.ok_or_else(Error::empty)?;
        let (place, total, area) = part_of(footprint(&device, image), part);
        let old = {
            let mut free = free();
            let at = free.iter().position(|p| p.place == place && p.is_ready());
            at.map(|i| free.swap_remove(i))
        };
        let new = match old {
            Some(p) => p,
            None => Parts::new(&device, (place, total))?,
        };
        // Já como `Tap`: um erro no meio também devolve as peças.
        let mut tap = Self(ManuallyDrop::new(new));
        let tap_parts = &mut *tap.0;
        tap_parts.image = Some(image.clone());
        let mut from = D3D12_TEXTURE_COPY_LOCATION {
            pResource: ManuallyDrop::new(Some(image.clone())),
            Type: D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX,
            Anonymous: D3D12_TEXTURE_COPY_LOCATION_0 {
                SubresourceIndex: 0,
            },
        };
        let mut to = D3D12_TEXTURE_COPY_LOCATION {
            pResource: ManuallyDrop::new(Some(tap_parts.buffer.clone())),
            Type: D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT,
            Anonymous: D3D12_TEXTURE_COPY_LOCATION_0 {
                PlacedFootprint: tap_parts.place,
            },
        };
        let (target, copy) = (
            D3D12_RESOURCE_STATE_RENDER_TARGET,
            D3D12_RESOURCE_STATE_COPY_SOURCE,
        );
        // SAFETY: só chega aqui uma cópia que a placa terminou; o aplicativo devolve a imagem em `RENDER_TARGET`, como manda o
        // OpenXR, e ela volta assim. As referências extras são soltas logo depois da gravação.
        unsafe {
            let Parts {
                allocator, list, ..
            } = &*tap_parts;
            allocator.Reset()?;
            list.Reset(allocator, None)?;
            gpu::transicao(list, image, target, copy);
            list.CopyTextureRegion(&to, 0, 0, 0, &from, Some(&area));
            ManuallyDrop::drop(&mut from.pResource);
            ManuallyDrop::drop(&mut to.pResource);
            gpu::transicao(list, image, copy, target);
            list.Close()?;
            queue.ExecuteCommandLists(&[Some(list.cast()?)]);
            tap_parts.value += 1;
            queue.Signal(&tap_parts.fence, tap_parts.value)?;
        }
        Ok(tap)
    }

    pub fn is_ready(&self) -> bool {
        self.0.is_ready()
    }

    /// Lê e devolve o lugar. `read` recebe os bytes, a distância entre as linhas e o tamanho. Só depois de [`Self::is_ready`].
    pub fn read<T>(self, read: impl FnOnce(&[u8], usize, (usize, usize)) -> T) -> Option<T> {
        let f = self.0.place.Footprint;
        let (width, height, row) = (f.Width as usize, f.Height as usize, f.RowPitch as usize);
        // SAFETY: a cópia terminou; o buffer tem todas as linhas, e a última só até a largura.
        let out = unsafe {
            let mut data = std::ptr::null_mut();
            self.0.buffer.Map(0, None, Some(&mut data)).ok()?;
            let bytes = std::slice::from_raw_parts(data.cast(), row * (height - 1) + width * 4);
            let out = read(bytes, row, (width, height));
            self.0.buffer.Unmap(0, None);
            out
        };
        Some(out)
    }

    pub fn image(self) -> Option<Rgba> {
        self.read(|bytes, row, (width, height)| Rgba {
            width,
            height,
            pixels: (0..height)
                .flat_map(|y| &bytes[y * row..][..width * 4])
                .copied()
                .collect(),
        })
    }

    /// Um ponto em cada 8 por 8, só o verde.
    pub fn sparse(self) -> Option<Vec<u8>> {
        self.read(|bytes, row, (width, height)| {
            (0..height / 8)
                .flat_map(|y| (0..width / 8).map(move |x| y * 8 * row + x * 32 + 1))
                .map(|i| bytes[i])
                .collect()
        })
    }
}

#[cfg(test)]
pub mod tests {
    use super::*;
    use crate::gpu::donos;

    #[test]
    fn um_pedaco_cabe_na_memoria_dele() {
        let mut whole = D3D12_PLACED_SUBRESOURCE_FOOTPRINT::default();
        (whole.Footprint.Width, whole.Footprint.Height) = (2064, 2208);
        let (place, total, area) = part_of((whole, 0), [0.25, 0.5, 0.75, 1.0]);
        let f = place.Footprint;
        assert_eq!((f.Width, f.Height, f.RowPitch), (1032, 1104, 4352));
        assert_eq!(
            (area.left, area.top, area.right, area.bottom),
            (516, 1104, 1548, 2208)
        );
        assert_eq!(total, 4352 * 1104);
    }

    /// As cópias largadas são de todos os testes.
    static UM_POR_VEZ: Mutex<()> = Mutex::new(());

    /// `largar` solta uma cópia que a placa ainda nem começou: tudo dela tem de continuar vivo até o fim.
    pub fn a_placa_termina_antes(largar: impl Fn(Tap)) {
        let _vez = UM_POR_VEZ.lock().unwrap_or_else(PoisonError::into_inner);
        let depurar = std::env::var_os("MB_VR_DEPURAR").is_some();
        let g = gpu::Gpu::nova(None, depurar).unwrap();
        let imagem = g
            .textura(
                (100, 40),
                DXGI_FORMAT_R8G8B8A8_UNORM,
                D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET,
                D3D12_RESOURCE_STATE_RENDER_TARGET,
                None,
            )
            .unwrap();
        // SAFETY: device e fila vivos.
        let presa: ID3D12Fence = unsafe {
            let presa = g.device.CreateFence(0, D3D12_FENCE_FLAG_NONE).unwrap();
            g.queue.Wait(&presa, 1).unwrap();
            presa
        };
        let copia = Tap::take(&g.queue, &imagem).unwrap();
        let (memoria, alocador) = (copia.0.buffer.clone(), copia.0.allocator.clone());
        let nosso = donos(&imagem);
        largar(copia);
        let vivos = donos(&memoria) > 1 && donos(&alocador) > 1;
        let outra = Tap::take(&g.queue, &imagem).unwrap();
        let repetida = outra.0.buffer == memoria;
        // SAFETY: fence viva.
        unsafe { presa.Signal(1) }.unwrap();
        g.esperar().unwrap();
        assert!(vivos, "solta com a placa usando");
        assert!(!repetida, "usada de novo com a placa usando");
        assert!(nosso > 1, "a imagem pode sumir antes da cópia");
        while !outra.is_ready() {
            std::thread::yield_now();
        }
        drop(outra);
        clear();
        assert!(free().is_empty(), "nada fica para sempre");
    }

    #[test]
    fn soltar_ou_limpar_espera_a_placa() {
        a_placa_termina_antes(drop);
        a_placa_termina_antes(|copia| {
            drop(copia);
            clear();
        });
    }

    #[test]
    fn copia_sem_esperar_e_reaproveita_a_memoria() {
        let _vez = UM_POR_VEZ.lock().unwrap_or_else(PoisonError::into_inner);
        clear();
        let mut g = gpu::Gpu::nova(None, false).unwrap();
        let estado = D3D12_RESOURCE_STATE_RENDER_TARGET;
        let imagem = g
            .textura(
                (100, 40),
                DXGI_FORMAT_R8G8B8A8_UNORM,
                D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET,
                estado,
                None,
            )
            .unwrap();
        let lugar = g.descritores(D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1).unwrap();
        let canto = windows::Win32::Foundation::RECT {
            left: 30,
            top: 10,
            right: 77,
            bottom: 25,
        };
        let device = g.device.clone();
        // SAFETY: device, textura e descritor vivos; a lista está aberta.
        g.enviar(|l| unsafe {
            let onde = lugar.GetCPUDescriptorHandleForHeapStart();
            device.CreateRenderTargetView(&imagem, None, onde);
            l.ClearRenderTargetView(onde, &[1.0, 0.0, 0.0, 1.0], None);
            l.ClearRenderTargetView(onde, &[0.0, 1.0, 0.5, 1.0], Some(&[canto]));
        })
        .unwrap();
        let cor = g.ler(&imagem, false).unwrap();
        for _ in 0..3 {
            let copia = Tap::take(&g.queue, &imagem).unwrap();
            g.esperar().unwrap();
            while !copia.is_ready() {
                std::thread::yield_now();
            }
            let lida = copia.image().unwrap();
            assert_eq!((lida.width, lida.height), (100, 40));
            assert!(lida.pixels == cor);
        }
        assert_eq!(free().len(), 1);
        clear();
    }
}
