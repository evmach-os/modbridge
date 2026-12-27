//! Direct3D 12 mínimo: device, fila, comandos por quadro e leitura de textura.

use std::mem::ManuallyDrop;

use windows::Win32::Foundation::{CloseHandle, HANDLE, LUID};
use windows::Win32::Graphics::Direct3D::D3D_FEATURE_LEVEL_12_0;
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Dxgi::*;
use windows::Win32::System::Threading::{CreateEventW, INFINITE, WaitForSingleObject};
use windows::core::{Interface, Result};

/// Quadros que podem estar na GPU ao mesmo tempo.
const EM_VOO: usize = 3;

/// Quantos seguram o objeto.
#[allow(dead_code)] // só os testes
pub fn donos(o: &impl Interface) -> u32 {
    let o = o.as_raw();
    // SAFETY: objeto vivo: a contagem sobe e volta.
    unsafe {
        let unknown = windows::core::IUnknown::from_raw_borrowed(&o).unwrap();
        let table = unknown.vtable();
        (table.AddRef)(o);
        (table.Release)(o)
    }
}

pub struct Gpu {
    pub device: ID3D12Device,
    pub queue: ID3D12CommandQueue,
    #[allow(dead_code)] // o teste do crate também usa este arquivo
    pub nome: String,
    alocadores: [(ID3D12CommandAllocator, u64); EM_VOO],
    lista: ID3D12GraphicsCommandList,
    fence: ID3D12Fence,
    evento: HANDLE,
    valor: u64,
    avisos: Option<ID3D12InfoQueue>,
}

impl Gpu {
    /// `luid`: a placa do headset; sem ele, a mais rápida. `depurar` liga a camada de
    /// depuração do D3D12, se o Windows tiver.
    pub fn nova(luid: Option<(u32, i32)>, depurar: bool) -> Result<Self> {
        // SAFETY: criação comum de objetos do D3D12; cada um é conferido antes do uso.
        unsafe {
            if depurar {
                let mut camada: Option<ID3D12Debug> = None;
                match D3D12GetDebugInterface(&mut camada) {
                    Ok(()) => {
                        if let Some(c) = &camada {
                            c.EnableDebugLayer();
                            // `MB_VR_DEPURAR=2`: confere também o que os shaders leem, e a ordem entre as filas. Bem mais lento.
                            if std::env::var("MB_VR_DEPURAR").is_ok_and(|v| v == "2") {
                                let c: ID3D12Debug1 = c.cast()?;
                                c.SetEnableGPUBasedValidation(true);
                                c.SetEnableSynchronizedCommandQueueValidation(true);
                            }
                        }
                    }
                    Err(e) => println!("Camada de depuração do D3D12 indisponível: {e}"),
                }
            }
            let fabrica: IDXGIFactory6 = CreateDXGIFactory2(DXGI_CREATE_FACTORY_FLAGS(0))?;
            let placa: IDXGIAdapter1 = match luid {
                Some((baixo, alto)) => fabrica.EnumAdapterByLuid(LUID {
                    LowPart: baixo,
                    HighPart: alto,
                })?,
                // A placa por software do Windows: um shader com erro não derruba a de verdade.
                None if std::env::var_os("MB_VR_WARP").is_some() => fabrica.EnumWarpAdapter()?,
                None => {
                    fabrica.EnumAdapterByGpuPreference(0, DXGI_GPU_PREFERENCE_HIGH_PERFORMANCE)?
                }
            };
            let nome = placa.GetDesc1()?.Description;
            let mut device: Option<ID3D12Device> = None;
            D3D12CreateDevice(&placa, D3D_FEATURE_LEVEL_12_0, &mut device)?;
            let device = device.ok_or_else(windows::core::Error::empty)?;
            if let Ok(fila) = device.cast::<ID3D12InfoQueue>() {
                // O aviso de que a conferência na placa está ligada não é erro de ninguém.
                fila.ClearStoredMessages();
            }
            let queue = device.CreateCommandQueue(&D3D12_COMMAND_QUEUE_DESC {
                Type: D3D12_COMMAND_LIST_TYPE_DIRECT,
                ..Default::default()
            })?;
            let alocador = || device.CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT);
            let alocadores: [(ID3D12CommandAllocator, u64); EM_VOO] =
                [(alocador()?, 0), (alocador()?, 0), (alocador()?, 0)];
            let lista: ID3D12GraphicsCommandList = device.CreateCommandList(
                0,
                D3D12_COMMAND_LIST_TYPE_DIRECT,
                &alocadores[0].0,
                None,
            )?;
            lista.Close()?;
            Ok(Self {
                fence: device.CreateFence(0, D3D12_FENCE_FLAG_NONE)?,
                evento: CreateEventW(None, false, false, None)?,
                nome: String::from_utf16_lossy(&nome)
                    .trim_end_matches('\0')
                    .to_string(),
                avisos: device.cast().ok(),
                device,
                queue,
                alocadores,
                lista,
                valor: 0,
            })
        }
    }

    fn esperar_ate(&self, valor: u64) -> Result<()> {
        // SAFETY: fence e evento são deste objeto; o valor já foi pedido à fila.
        unsafe {
            if self.fence.GetCompletedValue() < valor {
                self.fence.SetEventOnCompletion(valor, self.evento)?;
                WaitForSingleObject(self.evento, INFINITE);
            }
        }
        Ok(())
    }

    /// Espera tudo o que já foi enviado.
    pub fn esperar(&self) -> Result<()> {
        self.esperar_ate(self.valor)
    }

    /// Grava os comandos e envia para a fila.
    pub fn enviar(&mut self, gravar: impl FnOnce(&ID3D12GraphicsCommandList)) -> Result<()> {
        let i = self.valor as usize % EM_VOO;
        self.esperar_ate(self.alocadores[i].1)?;
        // SAFETY: a GPU já terminou com este alocador; a lista está fechada desde o último envio.
        unsafe {
            self.alocadores[i].0.Reset()?;
            self.lista.Reset(&self.alocadores[i].0, None)?;
            gravar(&self.lista);
            self.lista.Close()?;
            self.queue.ExecuteCommandLists(&[Some(self.lista.cast()?)]);
            self.valor += 1;
            self.queue.Signal(&self.fence, self.valor)?;
        }
        self.alocadores[i].1 = self.valor;
        Ok(())
    }

    pub fn textura(
        &self,
        (width, height): (u32, u32),
        formato: DXGI_FORMAT,
        uso: D3D12_RESOURCE_FLAGS,
        estado: D3D12_RESOURCE_STATES,
        limpo: Option<D3D12_CLEAR_VALUE>,
    ) -> Result<ID3D12Resource> {
        let desc = D3D12_RESOURCE_DESC {
            Dimension: D3D12_RESOURCE_DIMENSION_TEXTURE2D,
            Width: width as u64,
            Height: height,
            DepthOrArraySize: 1,
            MipLevels: 1,
            Format: formato,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            Flags: uso,
            ..Default::default()
        };
        self.recurso(D3D12_HEAP_TYPE_DEFAULT, &desc, estado, limpo)
    }

    fn recurso(
        &self,
        memoria: D3D12_HEAP_TYPE,
        desc: &D3D12_RESOURCE_DESC,
        estado: D3D12_RESOURCE_STATES,
        limpo: Option<D3D12_CLEAR_VALUE>,
    ) -> Result<ID3D12Resource> {
        let mut r = None;
        // SAFETY: as estruturas vivem até o fim da chamada.
        unsafe {
            self.device.CreateCommittedResource(
                &D3D12_HEAP_PROPERTIES {
                    Type: memoria,
                    ..Default::default()
                },
                D3D12_HEAP_FLAG_NONE,
                desc,
                estado,
                limpo.as_ref().map(|l| l as *const _),
                &mut r,
            )?;
        }
        r.ok_or_else(windows::core::Error::empty)
    }

    pub fn descritores(
        &self,
        tipo: D3D12_DESCRIPTOR_HEAP_TYPE,
        quantos: u32,
    ) -> Result<ID3D12DescriptorHeap> {
        // SAFETY: estrutura completa.
        unsafe {
            self.device
                .CreateDescriptorHeap(&D3D12_DESCRIPTOR_HEAP_DESC {
                    Type: tipo,
                    NumDescriptors: quantos,
                    ..Default::default()
                })
        }
    }

    /// Lê uma textura RGBA ou BGRA de 8 bits que está em `RENDER_TARGET`. Devolve RGBA, sem
    /// espaço entre as linhas.
    pub fn ler(&mut self, textura: &ID3D12Resource, bgra: bool) -> Result<Vec<u8>> {
        // SAFETY: textura viva; as estruturas vivem até o fim das chamadas.
        let (mut local, total, desc) = unsafe {
            let desc = textura.GetDesc();
            let mut local = D3D12_PLACED_SUBRESOURCE_FOOTPRINT::default();
            let mut total = 0;
            self.device.GetCopyableFootprints(
                &desc,
                0,
                1,
                0,
                Some(&mut local),
                None,
                None,
                Some(&mut total),
            );
            (local, total, desc)
        };
        if local.Footprint.Format == DXGI_FORMAT_R8G8B8A8_TYPELESS {
            local.Footprint.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        }
        let destino = self.recurso(
            D3D12_HEAP_TYPE_READBACK,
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
        )?;
        self.enviar(|l| {
            let mut de = D3D12_TEXTURE_COPY_LOCATION {
                pResource: ManuallyDrop::new(Some(textura.clone())),
                Type: D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX,
                Anonymous: D3D12_TEXTURE_COPY_LOCATION_0 {
                    SubresourceIndex: 0,
                },
            };
            let mut para = D3D12_TEXTURE_COPY_LOCATION {
                pResource: ManuallyDrop::new(Some(destino.clone())),
                Type: D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT,
                Anonymous: D3D12_TEXTURE_COPY_LOCATION_0 {
                    PlacedFootprint: local,
                },
            };
            let (alvo, copia) = (
                D3D12_RESOURCE_STATE_RENDER_TARGET,
                D3D12_RESOURCE_STATE_COPY_SOURCE,
            );
            transicao(l, textura, alvo, copia);
            // SAFETY: origem e destino vivos até `esperar`, abaixo; as referências extras das
            // estruturas são soltas logo depois da gravação.
            unsafe {
                l.CopyTextureRegion(&para, 0, 0, 0, &de, None);
                ManuallyDrop::drop(&mut de.pResource);
                ManuallyDrop::drop(&mut para.pResource);
            }
            transicao(l, textura, copia, alvo);
        })?;
        self.esperar()?;
        let (largura, altura) = (desc.Width as usize, desc.Height as usize);
        let passo = local.Footprint.RowPitch as usize;
        let mut rgba = Vec::with_capacity(largura * altura * 4);
        // SAFETY: a cópia terminou; o mapa tem `total` bytes, e a última linha pode ser curta,
        // por isso cada linha é lida só até a largura.
        unsafe {
            let mut dados = std::ptr::null_mut();
            destino.Map(0, None, Some(&mut dados))?;
            for y in 0..altura {
                let linha = dados.cast::<u8>().add(y * passo);
                rgba.extend_from_slice(std::slice::from_raw_parts(linha, largura * 4));
            }
            destino.Unmap(0, None);
        }
        if bgra {
            rgba.as_chunks_mut::<4>()
                .0
                .iter_mut()
                .for_each(|p| p.swap(0, 2));
        }
        Ok(rgba)
    }

    /// Avisos da camada de depuração desde a última chamada.
    #[allow(dead_code)] // o teste do crate também usa este arquivo
    pub fn avisos(&self) -> Vec<String> {
        let Some(fila) = &self.avisos else {
            return Vec::new();
        };
        let mut saida = Vec::new();
        // SAFETY: a primeira chamada diz o tamanho; o buffer é alinhado para a estrutura.
        unsafe {
            for i in 0..fila.GetNumStoredMessages() {
                let mut tamanho = 0;
                if fila.GetMessage(i, None, &mut tamanho).is_err() {
                    continue;
                }
                let mut buffer = vec![0u64; tamanho.div_ceil(8)];
                let msg = buffer.as_mut_ptr().cast::<D3D12_MESSAGE>();
                if fila.GetMessage(i, Some(msg), &mut tamanho).is_ok() {
                    // Informação não é defeito, e limpar com outra cor só é mais lento.
                    if (*msg).Severity == D3D12_MESSAGE_SEVERITY_INFO
                        || matches!(
                            (*msg).ID,
                            D3D12_MESSAGE_ID_CLEARRENDERTARGETVIEW_MISMATCHINGCLEARVALUE
                                | D3D12_MESSAGE_ID_CLEARDEPTHSTENCILVIEW_MISMATCHINGCLEARVALUE
                        )
                    {
                        continue;
                    }
                    let texto = std::slice::from_raw_parts(
                        (*msg).pDescription.cast::<u8>(),
                        (*msg).DescriptionByteLength.saturating_sub(1),
                    );
                    saida.push(format!(
                        "{}: {}",
                        (*msg).ID.0,
                        String::from_utf8_lossy(texto)
                    ));
                }
            }
            fila.ClearStoredMessages();
        }
        saida
    }
}

impl Drop for Gpu {
    fn drop(&mut self) {
        // Outros também enviam por esta fila: o fim dela é um sinal novo.
        self.valor += 1;
        // SAFETY: fila e fence vivas.
        let _ = unsafe { self.queue.Signal(&self.fence, self.valor) };
        let _ = self.esperar();
        // SAFETY: o evento foi criado aqui e só é fechado uma vez.
        let _ = unsafe { CloseHandle(self.evento) };
    }
}

pub fn transicao(
    lista: &ID3D12GraphicsCommandList,
    recurso: &ID3D12Resource,
    antes: D3D12_RESOURCE_STATES,
    depois: D3D12_RESOURCE_STATES,
) {
    let mut t = ManuallyDrop::new(D3D12_RESOURCE_TRANSITION_BARRIER {
        pResource: ManuallyDrop::new(Some(recurso.clone())),
        Subresource: D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES,
        StateBefore: antes,
        StateAfter: depois,
    });
    // SAFETY: a lista está gravando. A barreira só empresta o recurso; a referência extra é
    // solta uma vez, depois da chamada.
    unsafe {
        let copia: D3D12_RESOURCE_TRANSITION_BARRIER = std::ptr::read(&*t);
        lista.ResourceBarrier(&[D3D12_RESOURCE_BARRIER {
            Type: D3D12_RESOURCE_BARRIER_TYPE_TRANSITION,
            Flags: D3D12_RESOURCE_BARRIER_FLAG_NONE,
            Anonymous: D3D12_RESOURCE_BARRIER_0 {
                Transition: ManuallyDrop::new(copia),
            },
        }]);
        ManuallyDrop::drop(&mut t.pResource);
    }
}
