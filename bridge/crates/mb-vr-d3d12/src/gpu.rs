//! Peças de Direct3D 12 usadas pela captura e pelo desenho.

use std::mem::{ManuallyDrop, transmute_copy};

use windows::Win32::Foundation::{CloseHandle, WAIT_OBJECT_0};
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::{DXGI_FORMAT, DXGI_SAMPLE_DESC};
use windows::Win32::System::Threading::{CreateEventW, WaitForSingleObject};
use windows::core::{Error, Interface, Result};

/// Espera a fence chegar a `value`, até `ms`. Um device perdido conta como pronto: a GPU não vai mais usar nada.
pub fn wait(fence: &ID3D12Fence, value: u64, ms: u32) -> bool {
    // SAFETY: fence viva; o evento é criado e fechado aqui. Se o tempo esgotar, o D3D12 guarda uma referência própria
    // do evento, e fechá-lo é permitido.
    unsafe {
        if fence.GetCompletedValue() >= value {
            return true;
        }
        let Ok(event) = CreateEventW(None, false, false, None) else {
            return false;
        };
        let done = fence.SetEventOnCompletion(value, event).is_ok()
            && WaitForSingleObject(event, ms) == WAIT_OBJECT_0;
        let _ = CloseHandle(event);
        done
    }
}

/// Grava uma troca de estado do recurso inteiro.
///
/// # Safety
/// `list` está gravando, e `resource` vive até a GPU terminar com ela.
pub unsafe fn transition(
    list: &ID3D12GraphicsCommandList,
    resource: &ID3D12Resource,
    before: D3D12_RESOURCE_STATES,
    after: D3D12_RESOURCE_STATES,
) {
    let transition = D3D12_RESOURCE_TRANSITION_BARRIER {
        // SAFETY: mesma representação; o `ManuallyDrop` não solta a referência, que continua sendo de quem chamou.
        pResource: unsafe {
            transmute_copy::<ID3D12Resource, ManuallyDrop<Option<ID3D12Resource>>>(resource)
        },
        Subresource: D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES,
        StateBefore: before,
        StateAfter: after,
    };
    // SAFETY: garantido por quem chama.
    unsafe {
        list.ResourceBarrier(&[D3D12_RESOURCE_BARRIER {
            Type: D3D12_RESOURCE_BARRIER_TYPE_TRANSITION,
            Flags: D3D12_RESOURCE_BARRIER_FLAG_NONE,
            Anonymous: D3D12_RESOURCE_BARRIER_0 {
                Transition: ManuallyDrop::new(transition),
            },
        }]);
    }
}

/// A subimagem 0 de uma textura, para `CopyTextureRegion`. Empresta a referência, como em [`transition`].
pub fn first_subresource(texture: &ID3D12Resource) -> D3D12_TEXTURE_COPY_LOCATION {
    D3D12_TEXTURE_COPY_LOCATION {
        // SAFETY: mesma representação; o `ManuallyDrop` não solta a referência.
        pResource: unsafe {
            transmute_copy::<ID3D12Resource, ManuallyDrop<Option<ID3D12Resource>>>(texture)
        },
        Type: D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX,
        Anonymous: D3D12_TEXTURE_COPY_LOCATION_0 {
            SubresourceIndex: 0,
        },
    }
}

/// Device a que uma fila pertence.
pub fn queue_device(queue: &ID3D12CommandQueue) -> Option<ID3D12Device> {
    let mut device = None;
    // SAFETY: fila viva; `device` é um destino válido.
    unsafe { queue.GetDevice(&mut device) }.ok()?;
    device
}

/// Mesmo objeto? Compara a identidade COM (`IUnknown`), a única que o COM garante.
pub fn same(a: &impl Interface, b: &impl Interface) -> bool {
    match (
        a.cast::<windows::core::IUnknown>(),
        b.cast::<windows::core::IUnknown>(),
    ) {
        (Ok(a), Ok(b)) => a.as_raw() == b.as_raw(),
        _ => false,
    }
}

/// Nunca mais solta este objeto. Para quando a placa não terminou a tempo: soltar o que ela ainda usa derruba o driver, e vazar não. O VR
/// desliga em seguida: ver [`mb_vr::openxr::LEAKED`].
pub fn leak(object: &impl Interface) {
    std::mem::forget(object.clone());
    mb_vr::openxr::LEAKED.store(true, std::sync::atomic::Ordering::Release);
}

/// Lista de comandos já fechada, com o alocador dela.
pub fn command_list(
    device: &ID3D12Device,
) -> Result<(ID3D12CommandAllocator, ID3D12GraphicsCommandList)> {
    command_list_for(device, D3D12_COMMAND_LIST_TYPE_DIRECT)
}

/// Idem, para uma fila do tipo `kind`.
pub fn command_list_for(
    device: &ID3D12Device,
    kind: D3D12_COMMAND_LIST_TYPE,
) -> Result<(ID3D12CommandAllocator, ID3D12GraphicsCommandList)> {
    // SAFETY: device vivo; criação comum.
    unsafe {
        let allocator: ID3D12CommandAllocator = device.CreateCommandAllocator(kind)?;
        let list: ID3D12GraphicsCommandList =
            device.CreateCommandList(0, kind, &allocator, None)?;
        list.Close()?;
        Ok((allocator, list))
    }
}

pub const ONE_SAMPLE: DXGI_SAMPLE_DESC = DXGI_SAMPLE_DESC {
    Count: 1,
    Quality: 0,
};

/// Um recurso só dele, na memória `kind`.
pub fn resource(
    device: &ID3D12Device,
    kind: D3D12_HEAP_TYPE,
    desc: &D3D12_RESOURCE_DESC,
    state: D3D12_RESOURCE_STATES,
) -> Result<ID3D12Resource> {
    let heap = D3D12_HEAP_PROPERTIES {
        Type: kind,
        ..Default::default()
    };
    let mut made = None;
    // SAFETY: device vivo; as estruturas vivem até o fim da chamada.
    unsafe {
        device.CreateCommittedResource(
            &heap,
            D3D12_HEAP_FLAG_NONE,
            desc,
            state,
            None,
            &mut made,
        )?;
    }
    made.ok_or_else(Error::empty)
}

/// Uma fila de cálculo: roda junto com o desenho do jogo, em vez de parar no meio dele.
pub fn compute_queue(device: &ID3D12Device) -> Result<ID3D12CommandQueue> {
    // SAFETY: device vivo; estrutura completa.
    unsafe {
        device.CreateCommandQueue(&D3D12_COMMAND_QUEUE_DESC {
            Type: D3D12_COMMAND_LIST_TYPE_COMPUTE,
            Priority: D3D12_COMMAND_QUEUE_PRIORITY_HIGH.0,
            ..Default::default()
        })
    }
}

/// Uma textura para desenhar, em `COMMON`.
pub fn target(
    device: &ID3D12Device,
    size: (u32, u32),
    format: DXGI_FORMAT,
) -> Result<ID3D12Resource> {
    texture(
        device,
        size,
        format,
        D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET,
    )
}

/// O cálculo escreve direto neste formato?
pub fn writable(device: &ID3D12Device, format: DXGI_FORMAT) -> bool {
    let mut support = D3D12_FEATURE_DATA_FORMAT_SUPPORT {
        Format: format,
        ..Default::default()
    };
    // SAFETY: device vivo; a estrutura é a desta pergunta, com o tamanho dela.
    let asked = unsafe {
        device.CheckFeatureSupport(
            D3D12_FEATURE_FORMAT_SUPPORT,
            std::ptr::from_mut(&mut support).cast(),
            size_of_val(&support) as u32,
        )
    };
    asked.is_ok()
        && support
            .Support1
            .contains(D3D12_FORMAT_SUPPORT1_TYPED_UNORDERED_ACCESS_VIEW)
        && support
            .Support2
            .contains(D3D12_FORMAT_SUPPORT2_UAV_TYPED_STORE)
}

pub fn texture(
    device: &ID3D12Device,
    (width, height): (u32, u32),
    format: DXGI_FORMAT,
    flags: D3D12_RESOURCE_FLAGS,
) -> Result<ID3D12Resource> {
    let desc = D3D12_RESOURCE_DESC {
        Dimension: D3D12_RESOURCE_DIMENSION_TEXTURE2D,
        Width: u64::from(width),
        Height: height,
        DepthOrArraySize: 1,
        MipLevels: 1,
        Format: format,
        SampleDesc: ONE_SAMPLE,
        Flags: flags,
        ..Default::default()
    };
    let rest = D3D12_RESOURCE_STATE_COMMON;
    resource(device, D3D12_HEAP_TYPE_DEFAULT, &desc, rest)
}

/// Quanto tempo de GPU um desenho leva, para o log.
pub struct Clock {
    queries: ID3D12QueryHeap,
    times: ID3D12Resource,
    /// Pulsos por segundo.
    rate: u64,
    /// Soma, em ms, e quantos.
    spent: (f64, u32),
}

impl Clock {
    /// `places`: desenhos que podem estar na GPU ao mesmo tempo.
    pub fn new(device: &ID3D12Device, queue: &ID3D12CommandQueue, places: usize) -> Result<Self> {
        let mut queries = None;
        // SAFETY: device e fila vivos; estruturas completas.
        let rate = unsafe {
            device.CreateQueryHeap(
                &D3D12_QUERY_HEAP_DESC {
                    Type: D3D12_QUERY_HEAP_TYPE_TIMESTAMP,
                    Count: 2 * places as u32,
                    NodeMask: 0,
                },
                &mut queries,
            )?;
            queue.GetTimestampFrequency()?
        };
        let desc = D3D12_RESOURCE_DESC {
            Dimension: D3D12_RESOURCE_DIMENSION_BUFFER,
            Width: 16 * places as u64,
            Height: 1,
            DepthOrArraySize: 1,
            MipLevels: 1,
            SampleDesc: ONE_SAMPLE,
            Layout: D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
            ..Default::default()
        };
        let state = D3D12_RESOURCE_STATE_COPY_DEST;
        Ok(Self {
            queries: queries.ok_or_else(Error::empty)?,
            times: resource(device, D3D12_HEAP_TYPE_READBACK, &desc, state)?,
            rate,
            spent: (0.0, 0),
        })
    }

    /// # Safety
    /// `list` está gravando, e a GPU já terminou com o lugar `i`.
    pub unsafe fn start(&self, list: &ID3D12GraphicsCommandList, i: usize) {
        // SAFETY: contrato; os objetos vivem tanto quanto quem desenha.
        unsafe { list.EndQuery(&self.queries, D3D12_QUERY_TYPE_TIMESTAMP, 2 * i as u32) };
    }

    /// # Safety
    /// Idem, depois de [`Clock::start`] na mesma lista.
    pub unsafe fn end(&self, list: &ID3D12GraphicsCommandList, i: usize) {
        let (kind, first) = (D3D12_QUERY_TYPE_TIMESTAMP, 2 * i as u32);
        // SAFETY: contrato.
        unsafe {
            list.EndQuery(&self.queries, kind, first + 1);
            list.ResolveQueryData(&self.queries, kind, first, 2, &self.times, 16 * i as u64);
        }
    }

    /// Ver [`leak`].
    pub fn leak(&self) {
        leak(&self.queries);
        leak(&self.times);
    }

    /// Soma o tempo do lugar `i`, que a GPU já terminou.
    pub fn read(&mut self, i: usize) {
        let range = D3D12_RANGE {
            Begin: 16 * i,
            End: 16 * (i + 1),
        };
        let mut data = std::ptr::null_mut();
        // SAFETY: a GPU terminou de escrever neste trecho; o ponteiro é o começo do buffer e vale até o `Unmap`.
        unsafe {
            if self.times.Map(0, Some(&range), Some(&mut data)).is_err() {
                return;
            }
            let [start, end] = data.cast::<[u64; 2]>().add(i).read();
            self.times.Unmap(0, Some(&D3D12_RANGE::default()));
            if end > start && self.rate > 0 {
                self.spent.0 += (end - start) as f64 * 1000.0 / self.rate as f64;
                self.spent.1 += 1;
            }
        }
    }

    /// A média desde a última pergunta, em ms.
    pub fn mean(&mut self) -> Option<f64> {
        let (total, count) = std::mem::take(&mut self.spent);
        (count > 0).then(|| total / f64::from(count))
    }
}
