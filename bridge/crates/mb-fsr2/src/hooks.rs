//! Os ganchos na tabela de funções do Direct3D 12. O código do jogo não muda.

use std::ffi::c_void;
use std::mem::offset_of;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::sync::atomic::{AtomicUsize, Ordering::*};
use std::sync::{Mutex, PoisonError};

use mb_dlss::keep;
use mb_loader::hooks::VtableHook;
use windows::Win32::Graphics::Direct3D::D3D_FEATURE_LEVEL_11_0;
use windows::Win32::Graphics::Direct3D12::*;
use windows::core::{GUID, HRESULT, Interface};

use crate::lack::{self, Lack};
use crate::uploads;
use crate::views::{self, Texture, View};
use crate::{feed, layout, programs};

const COUNT: usize = 12;
static ORIGINALS: [AtomicUsize; COUNT] = [const { AtomicUsize::new(0) }; COUNT];
static HOOKS: Mutex<Vec<VtableHook>> = Mutex::new(Vec::new());

const COMPUTE: usize = 0;
const HEAP: usize = 1;
const SIGNATURE: usize = 2;
const CONSTANTS: usize = 3;
const READ: usize = 4;
const WRITE: usize = 5;
const COPY: usize = 6;
const COPY_ONE: usize = 7;
const COMMITTED: usize = 8;
const PLACED: usize = 9;
const STREAM: usize = 10;
const DISPATCH: usize = 11;

type Cpu = D3D12_CPU_DESCRIPTOR_HANDLE;
type Compute = unsafe extern "system" fn(
    *mut c_void,
    *const D3D12_COMPUTE_PIPELINE_STATE_DESC,
    *const GUID,
    *mut *mut c_void,
) -> HRESULT;
type Stream = unsafe extern "system" fn(
    *mut c_void,
    *const D3D12_PIPELINE_STATE_STREAM_DESC,
    *const GUID,
    *mut *mut c_void,
) -> HRESULT;
type Heap = unsafe extern "system" fn(
    *mut c_void,
    *const D3D12_DESCRIPTOR_HEAP_DESC,
    *const GUID,
    *mut *mut c_void,
) -> HRESULT;
type Signature = unsafe extern "system" fn(
    *mut c_void,
    u32,
    *const c_void,
    usize,
    *const GUID,
    *mut *mut c_void,
) -> HRESULT;
type Constants =
    unsafe extern "system" fn(*mut c_void, *const D3D12_CONSTANT_BUFFER_VIEW_DESC, Cpu);
type Read = unsafe extern "system" fn(
    *mut c_void,
    *mut c_void,
    *const D3D12_SHADER_RESOURCE_VIEW_DESC,
    Cpu,
);
type Write = unsafe extern "system" fn(
    *mut c_void,
    *mut c_void,
    *mut c_void,
    *const D3D12_UNORDERED_ACCESS_VIEW_DESC,
    Cpu,
);
type Copy = unsafe extern "system" fn(
    *mut c_void,
    u32,
    *const Cpu,
    *const u32,
    u32,
    *const Cpu,
    *const u32,
    D3D12_DESCRIPTOR_HEAP_TYPE,
);
type CopyOne = unsafe extern "system" fn(*mut c_void, u32, Cpu, Cpu, D3D12_DESCRIPTOR_HEAP_TYPE);
type Committed = unsafe extern "system" fn(
    *mut c_void,
    *const D3D12_HEAP_PROPERTIES,
    D3D12_HEAP_FLAGS,
    *const D3D12_RESOURCE_DESC,
    D3D12_RESOURCE_STATES,
    *const D3D12_CLEAR_VALUE,
    *const GUID,
    *mut *mut c_void,
) -> HRESULT;
type Placed = unsafe extern "system" fn(
    *mut c_void,
    *mut c_void,
    u64,
    *const D3D12_RESOURCE_DESC,
    D3D12_RESOURCE_STATES,
    *const D3D12_CLEAR_VALUE,
    *const GUID,
    *mut *mut c_void,
) -> HRESULT;
type Dispatch = unsafe extern "system" fn(*mut c_void, u32, u32, u32);

/// # Safety
/// `F` é o tipo da função em `slot`, que já foi enganchada.
unsafe fn original<F: std::marker::Copy>(slot: usize) -> F {
    const { assert!(size_of::<F>() == size_of::<usize>()) };
    let f = ORIGINALS[slot].load(Acquire);
    // SAFETY: contrato desta função.
    unsafe { std::mem::transmute_copy(&f) }
}

/// Um erro nosso nunca chega ao jogo.
fn quietly<T>(f: impl FnOnce() -> T) -> Option<T> {
    lack::or(catch_unwind(AssertUnwindSafe(f)).ok(), Lack::Mistake)
}

// SAFETY dos desvios: mesma assinatura da função trocada; os argumentos são os do jogo, repassados sem mudar, e os objetos dele
// vivem durante a chamada.

unsafe extern "system" fn on_compute(
    device: *mut c_void,
    desc: *const D3D12_COMPUTE_PIPELINE_STATE_DESC,
    kind: *const GUID,
    out: *mut *mut c_void,
) -> HRESULT {
    unsafe {
        let result = original::<Compute>(COMPUTE)(device, desc, kind, out);
        if result.is_ok() && !out.is_null() && !(*desc).CS.pShaderBytecode.is_null() {
            let code = (*desc).CS;
            let code =
                std::slice::from_raw_parts(code.pShaderBytecode.cast::<u8>(), code.BytecodeLength);
            quietly(|| programs::made(*out as usize, code));
        }
        result
    }
}

unsafe extern "system" fn on_stream(
    device: *mut c_void,
    desc: *const D3D12_PIPELINE_STATE_STREAM_DESC,
    kind: *const GUID,
    out: *mut *mut c_void,
) -> HRESULT {
    unsafe {
        let result = original::<Stream>(STREAM)(device, desc, kind, out);
        if result.is_ok() && !out.is_null() {
            let all = std::slice::from_raw_parts(
                (*desc).pPipelineStateSubobjectStream.cast::<u8>(),
                (*desc).SizeInBytes,
            );
            if let Some(code) = programs::compute_in(all) {
                let code = std::slice::from_raw_parts(
                    std::ptr::with_exposed_provenance::<u8>(code.0),
                    code.1,
                );
                quietly(|| programs::made(*out as usize, code));
            }
        }
        result
    }
}

unsafe extern "system" fn on_heap(
    device: *mut c_void,
    desc: *const D3D12_DESCRIPTOR_HEAP_DESC,
    kind: *const GUID,
    out: *mut *mut c_void,
) -> HRESULT {
    unsafe {
        let result = original::<Heap>(HEAP)(device, desc, kind, out);
        if result.is_ok()
            && !out.is_null()
            && (*desc).Type == D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV
            && let Some(heap) = ID3D12DescriptorHeap::from_raw_borrowed(&*out)
            && let Some(device) = ID3D12Device::from_raw_borrowed(&device)
        {
            let shown = (*desc)
                .Flags
                .contains(D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE);
            let gpu = if shown {
                heap.GetGPUDescriptorHandleForHeapStart().ptr
            } else {
                0
            };
            let step =
                device.GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
            let cpu = heap.GetCPUDescriptorHandleForHeapStart().ptr;
            quietly(|| views::heap(cpu, gpu, step as usize, (*desc).NumDescriptors as usize));
        }
        result
    }
}

unsafe extern "system" fn on_signature(
    device: *mut c_void,
    node: u32,
    blob: *const c_void,
    size: usize,
    kind: *const GUID,
    out: *mut *mut c_void,
) -> HRESULT {
    unsafe {
        let result = original::<Signature>(SIGNATURE)(device, node, blob, size, kind, out);
        if result.is_ok() && !out.is_null() {
            let blob = std::slice::from_raw_parts(blob.cast::<u8>(), size);
            quietly(|| layout::made(*out as usize, blob));
        }
        result
    }
}

unsafe extern "system" fn on_constants(
    device: *mut c_void,
    desc: *const D3D12_CONSTANT_BUFFER_VIEW_DESC,
    to: Cpu,
) {
    unsafe {
        let view = desc.as_ref().map(|d| View::Constants {
            at: d.BufferLocation,
            size: d.SizeInBytes,
        });
        views::write(to.ptr, view);
        original::<Constants>(CONSTANTS)(device, desc, to);
    }
}

/// # Safety
/// `resource` é nulo ou uma textura viva.
unsafe fn texture(resource: *mut c_void, format: Option<i32>, write: bool) -> Option<View> {
    // SAFETY: contrato desta função.
    let desc = unsafe { ID3D12Resource::from_raw_borrowed(&resource)?.GetDesc() };
    if desc.Dimension != D3D12_RESOURCE_DIMENSION_TEXTURE2D || desc.DepthOrArraySize != 1 {
        return None;
    }
    Some(View::Texture {
        write,
        texture: Texture {
            resource: resource as usize,
            width: desc.Width.try_into().ok()?,
            height: desc.Height.try_into().ok()?,
            format: format.filter(|f| *f != 0).unwrap_or(desc.Format.0) as u16,
        },
    })
}

unsafe extern "system" fn on_read(
    device: *mut c_void,
    resource: *mut c_void,
    desc: *const D3D12_SHADER_RESOURCE_VIEW_DESC,
    to: Cpu,
) {
    unsafe {
        let format = desc.as_ref().map(|d| d.Format.0);
        views::write(to.ptr, texture(resource, format, false));
        original::<Read>(READ)(device, resource, desc, to);
    }
}

unsafe extern "system" fn on_write(
    device: *mut c_void,
    resource: *mut c_void,
    counter: *mut c_void,
    desc: *const D3D12_UNORDERED_ACCESS_VIEW_DESC,
    to: Cpu,
) {
    unsafe {
        let format = desc.as_ref().map(|d| d.Format.0);
        views::write(to.ptr, texture(resource, format, true));
        original::<Write>(WRITE)(device, resource, counter, desc, to);
    }
}

/// As faixas de uma cópia, uma a uma: as de destino e as de origem podem ter tamanhos diferentes.
unsafe fn ranges(
    starts: *const Cpu,
    sizes: *const u32,
    count: u32,
) -> impl Iterator<Item = (usize, usize)> {
    (0..count as usize).map(move |i| {
        // SAFETY: quem chama passa `count` faixas; sem tamanhos, cada uma tem um lugar.
        unsafe {
            let size = if sizes.is_null() {
                1
            } else {
                *sizes.add(i) as usize
            };
            ((*starts.add(i)).ptr, size)
        }
    })
}

unsafe extern "system" fn on_copy(
    device: *mut c_void,
    to_count: u32,
    to: *const Cpu,
    to_sizes: *const u32,
    from_count: u32,
    from: *const Cpu,
    from_sizes: *const u32,
    kind: D3D12_DESCRIPTOR_HEAP_TYPE,
) {
    unsafe {
        if kind == D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV {
            let step = STEP.load(Relaxed);
            let mut source = ranges(from, from_sizes, from_count);
            let (mut at, mut left) = (0, 0);
            for (mut to, mut size) in ranges(to, to_sizes, to_count) {
                while size > 0 {
                    if left == 0 {
                        match source.next() {
                            Some(next) => (at, left) = next,
                            None => break,
                        }
                        continue;
                    }
                    let n = size.min(left);
                    views::copy(to, at, n);
                    (to, at) = (to + n * step, at + n * step);
                    (size, left) = (size - n, left - n);
                }
            }
        }
        original::<Copy>(COPY)(
            device, to_count, to, to_sizes, from_count, from, from_sizes, kind,
        );
    }
}

unsafe extern "system" fn on_copy_one(
    device: *mut c_void,
    count: u32,
    to: Cpu,
    from: Cpu,
    kind: D3D12_DESCRIPTOR_HEAP_TYPE,
) {
    unsafe {
        if kind == D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV {
            views::copy(to.ptr, from.ptr, count as usize);
        }
        original::<CopyOne>(COPY_ONE)(device, count, to, from, kind);
    }
}

unsafe extern "system" fn on_committed(
    device: *mut c_void,
    heap: *const D3D12_HEAP_PROPERTIES,
    flags: D3D12_HEAP_FLAGS,
    desc: *const D3D12_RESOURCE_DESC,
    state: D3D12_RESOURCE_STATES,
    clear: *const D3D12_CLEAR_VALUE,
    kind: *const GUID,
    out: *mut *mut c_void,
) -> HRESULT {
    unsafe {
        let result =
            original::<Committed>(COMMITTED)(device, heap, flags, desc, state, clear, kind, out);
        if result.is_ok() && !out.is_null() && (*heap).Type == D3D12_HEAP_TYPE_UPLOAD {
            quietly(|| uploads::made(*out));
        }
        result
    }
}

unsafe extern "system" fn on_placed(
    device: *mut c_void,
    heap: *mut c_void,
    offset: u64,
    desc: *const D3D12_RESOURCE_DESC,
    state: D3D12_RESOURCE_STATES,
    clear: *const D3D12_CLEAR_VALUE,
    kind: *const GUID,
    out: *mut *mut c_void,
) -> HRESULT {
    unsafe {
        let result =
            original::<Placed>(PLACED)(device, heap, offset, desc, state, clear, kind, out);
        if result.is_ok()
            && !out.is_null()
            && (*desc).Dimension == D3D12_RESOURCE_DIMENSION_BUFFER
            && let Some(heap) = ID3D12Heap::from_raw_borrowed(&heap)
            && heap.GetDesc().Properties.Type == D3D12_HEAP_TYPE_UPLOAD
        {
            quietly(|| uploads::made(*out));
        }
        result
    }
}

unsafe extern "system" fn on_dispatch(list: *mut c_void, x: u32, y: u32, z: u32) {
    unsafe {
        let skip = !keep::is_ours()
            && quietly(|| {
                let list = ID3D12GraphicsCommandList::from_raw_borrowed(&list)?;
                Some(feed::dispatch(list, [x, y, z]))
            })
            .flatten()
            .unwrap_or(false);
        if !skip {
            original::<Dispatch>(DISPATCH)(list, x, y, z);
        }
        #[cfg(debug_assertions)]
        if let Some(list) = ID3D12GraphicsCommandList::from_raw_borrowed(&list) {
            crate::proof::after(list);
        }
    }
}

/// Referências de um device que só nós usamos: a nossa, e as da lista e da memória dela.
const ALONE: u32 = 3;

/// O tamanho de um descritor.
static STEP: AtomicUsize = AtomicUsize::new(32);

macro_rules! index {
    ($table:ty, $function:ident) => {
        offset_of!($table, $function) / size_of::<usize>()
    };
}

/// Passa a anotar. Antes de o jogo criar as coisas dele: o que já existe não é visto. Repetir não faz mal.
pub fn install() -> Result<bool, String> {
    let mut hooks = HOOKS.lock().unwrap_or_else(PoisonError::into_inner);
    if !hooks.is_empty() {
        return Ok(true);
    }
    let error = |e: windows::core::Error| e.to_string();
    // SAFETY: criação comum, só para achar as tabelas de funções; as saídas são conferidas.
    let (device, list) = unsafe {
        let mut device: Option<ID3D12Device> = None;
        D3D12CreateDevice(None, D3D_FEATURE_LEVEL_11_0, &mut device).map_err(error)?;
        let device = device.ok_or("sem placa com Direct3D 12")?;
        let kind = D3D12_COMMAND_LIST_TYPE_DIRECT;
        let allocator: ID3D12CommandAllocator =
            device.CreateCommandAllocator(kind).map_err(error)?;
        let list: ID3D12GraphicsCommandList =
            (device.CreateCommandList(0, kind, &allocator, None)).map_err(error)?;
        list.Close().map_err(error)?;
        (device, list)
    };
    // O Direct3D devolve o mesmo device a quem pede duas vezes na mesma placa.
    // SAFETY: device vivo; a referência a mais é devolvida.
    let alone = || unsafe {
        let v = &device.vtable().base__.base__;
        (v.AddRef)(device.as_raw());
        (v.Release)(device.as_raw()) <= ALONE
    };
    let first = alone();
    // SAFETY: device vivo.
    let step =
        unsafe { device.GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV) };
    STEP.store(step as usize, Relaxed);
    device
        .cast::<ID3D12Device2>()
        .map_err(|_| "o Direct3D 12 deste Windows é antigo demais".to_string())?;
    keep::watch(&list)?;
    let d = device.as_raw();
    let all = [
        (
            COMPUTE,
            index!(ID3D12Device_Vtbl, CreateComputePipelineState),
            on_compute as *const () as usize,
        ),
        (
            HEAP,
            index!(ID3D12Device_Vtbl, CreateDescriptorHeap),
            on_heap as *const () as usize,
        ),
        (
            SIGNATURE,
            index!(ID3D12Device_Vtbl, CreateRootSignature),
            on_signature as *const () as usize,
        ),
        (
            CONSTANTS,
            index!(ID3D12Device_Vtbl, CreateConstantBufferView),
            on_constants as *const () as usize,
        ),
        (
            READ,
            index!(ID3D12Device_Vtbl, CreateShaderResourceView),
            on_read as *const () as usize,
        ),
        (
            WRITE,
            index!(ID3D12Device_Vtbl, CreateUnorderedAccessView),
            on_write as *const () as usize,
        ),
        (
            COPY,
            index!(ID3D12Device_Vtbl, CopyDescriptors),
            on_copy as *const () as usize,
        ),
        (
            COPY_ONE,
            index!(ID3D12Device_Vtbl, CopyDescriptorsSimple),
            on_copy_one as *const () as usize,
        ),
        (
            COMMITTED,
            index!(ID3D12Device_Vtbl, CreateCommittedResource),
            on_committed as *const () as usize,
        ),
        (
            PLACED,
            index!(ID3D12Device_Vtbl, CreatePlacedResource),
            on_placed as *const () as usize,
        ),
        (
            STREAM,
            index!(ID3D12Device2_Vtbl, CreatePipelineState),
            on_stream as *const () as usize,
        ),
    ];
    let mut made = Vec::with_capacity(COUNT);
    let dispatch = (
        DISPATCH,
        index!(ID3D12GraphicsCommandList_Vtbl, Dispatch),
        on_dispatch as *const () as usize,
    );
    let all = all.map(|one| (d, one)).into_iter();
    for (object, (slot, index, detour)) in all.chain([(list.as_raw(), dispatch)]) {
        // SAFETY: os objetos têm estas tabelas, da biblioteca do Direct3D, que fica até o processo fechar.
        let hook = unsafe { VtableHook::new(object, index, detour) }.map_err(|e| e.to_string())?;
        ORIGINALS[slot].store(hook.original(), Release);
        made.push(hook);
    }
    for hook in &mut made {
        // SAFETY: como acima; a original já está guardada. Se um falhar, soltar `made` desfaz os outros.
        unsafe { hook.install() }.map_err(|e| e.to_string())?;
    }
    // O jogo também pode ter chegado enquanto os ganchos entravam: o que ele criou nesse meio não foi visto.
    let first = first && alone();
    // A tabela fica viva enquanto a biblioteca estiver no processo; o device do jogo é outro objeto, ou este mesmo.
    std::mem::forget((device, list));
    *hooks = made;
    Ok(first)
}
