//! A camada do quadro (o HUD) sobre a imagem que vai ao monitor. Gerar um quadro a partir de uma imagem com o HUD já nela entorta as
//! letras: ele fica parado enquanto o fundo anda.

use std::mem::ManuallyDrop;

use windows::Win32::Foundation::RECT;
use windows::Win32::Graphics::Direct3D::D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST;
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::core::Result;

static VERTEX: &[u8] = include_bytes!("../shaders/camada_vs.cso");
static PIXEL: &[u8] = include_bytes!("../shaders/camada_ps.cso");

pub struct Layer {
    device: ID3D12Device,
    root: ID3D12RootSignature,
    pipeline: ID3D12PipelineState,
    format: DXGI_FORMAT,
    sources: ID3D12DescriptorHeap,
    targets: ID3D12DescriptorHeap,
}

/// Com que formato escrever para a mistura ser feita em luz, como no headset. `None` = a imagem não é sRGB de 8 bits, e as cores da
/// camada sairiam erradas.
pub fn blended(format: DXGI_FORMAT) -> Option<DXGI_FORMAT> {
    match format {
        DXGI_FORMAT_R8G8B8A8_UNORM => Some(DXGI_FORMAT_R8G8B8A8_UNORM_SRGB),
        DXGI_FORMAT_B8G8R8A8_UNORM => Some(DXGI_FORMAT_B8G8R8A8_UNORM_SRGB),
        _ => None,
    }
}

impl Layer {
    /// `format`: o de [`blended`]. `frames`: quantos desenhos podem estar na placa ao mesmo tempo.
    pub fn new(device: &ID3D12Device, format: DXGI_FORMAT, frames: usize) -> Result<Self> {
        let heap = |kind, flags| {
            // SAFETY: device vivo; estrutura completa.
            unsafe {
                device.CreateDescriptorHeap(&D3D12_DESCRIPTOR_HEAP_DESC {
                    Type: kind,
                    NumDescriptors: frames as u32,
                    Flags: flags,
                    NodeMask: 0,
                })
            }
        };
        let code = |c: &'static [u8]| D3D12_SHADER_BYTECODE {
            pShaderBytecode: c.as_ptr().cast(),
            BytecodeLength: c.len(),
        };
        // SAFETY: device vivo; os shaders são os do crate e contêm a assinatura.
        unsafe {
            let root: ID3D12RootSignature = device.CreateRootSignature(0, VERTEX)?;
            let mut desc = D3D12_GRAPHICS_PIPELINE_STATE_DESC {
                pRootSignature: ManuallyDrop::new(Some(root.clone())),
                VS: code(VERTEX),
                PS: code(PIXEL),
                SampleMask: u32::MAX,
                RasterizerState: D3D12_RASTERIZER_DESC {
                    FillMode: D3D12_FILL_MODE_SOLID,
                    CullMode: D3D12_CULL_MODE_NONE,
                    ..Default::default()
                },
                PrimitiveTopologyType: D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE,
                NumRenderTargets: 1,
                SampleDesc: crate::gpu::ONE_SAMPLE,
                ..Default::default()
            };
            desc.RTVFormats[0] = format;
            desc.BlendState.RenderTarget[0] = D3D12_RENDER_TARGET_BLEND_DESC {
                BlendEnable: true.into(),
                SrcBlend: D3D12_BLEND_ONE,
                DestBlend: D3D12_BLEND_INV_SRC_ALPHA,
                BlendOp: D3D12_BLEND_OP_ADD,
                SrcBlendAlpha: D3D12_BLEND_ONE,
                DestBlendAlpha: D3D12_BLEND_INV_SRC_ALPHA,
                BlendOpAlpha: D3D12_BLEND_OP_ADD,
                RenderTargetWriteMask: D3D12_COLOR_WRITE_ENABLE_ALL.0 as u8,
                ..Default::default()
            };
            let pipeline = device.CreateGraphicsPipelineState(&desc);
            ManuallyDrop::drop(&mut desc.pRootSignature);
            Ok(Self {
                root,
                pipeline: pipeline?,
                format,
                sources: heap(
                    D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV,
                    D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE,
                )?,
                targets: heap(
                    D3D12_DESCRIPTOR_HEAP_TYPE_RTV,
                    D3D12_DESCRIPTOR_HEAP_FLAG_NONE,
                )?,
                device: device.clone(),
            })
        }
    }

    /// Grava o desenho de `layer`, em `COMMON`, sobre `target` inteiro, em `RENDER_TARGET`.
    ///
    /// # Safety
    /// Lista aberta; tudo do mesmo device e vivo até a placa terminar; ela já terminou com o desenho anterior de número `i`.
    pub unsafe fn draw(
        &self,
        list: &ID3D12GraphicsCommandList,
        i: usize,
        layer: &ID3D12Resource,
        target: &ID3D12Resource,
        (width, height): (u32, u32),
    ) {
        // SAFETY: contrato desta função; `i` é menor que o tamanho das duas listas de descritores.
        unsafe {
            let step = |kind| self.device.GetDescriptorHandleIncrementSize(kind) as usize * i;
            let skip = step(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
            let mut source = self.sources.GetCPUDescriptorHandleForHeapStart();
            source.ptr += skip;
            let mut source_gpu = self.sources.GetGPUDescriptorHandleForHeapStart();
            source_gpu.ptr += skip as u64;
            let mut output = self.targets.GetCPUDescriptorHandleForHeapStart();
            output.ptr += step(D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
            self.device.CreateShaderResourceView(
                layer,
                Some(&D3D12_SHADER_RESOURCE_VIEW_DESC {
                    Format: DXGI_FORMAT_R8G8B8A8_UNORM_SRGB,
                    ViewDimension: D3D12_SRV_DIMENSION_TEXTURE2D,
                    Shader4ComponentMapping: D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING,
                    Anonymous: D3D12_SHADER_RESOURCE_VIEW_DESC_0 {
                        Texture2D: D3D12_TEX2D_SRV {
                            MipLevels: 1,
                            ..Default::default()
                        },
                    },
                }),
                source,
            );
            self.device.CreateRenderTargetView(
                target,
                Some(&D3D12_RENDER_TARGET_VIEW_DESC {
                    Format: self.format,
                    ViewDimension: D3D12_RTV_DIMENSION_TEXTURE2D,
                    ..Default::default()
                }),
                output,
            );
            list.SetPipelineState(&self.pipeline);
            list.SetGraphicsRootSignature(&self.root);
            list.SetDescriptorHeaps(&[Some(self.sources.clone())]);
            list.SetGraphicsRootDescriptorTable(0, source_gpu);
            list.RSSetViewports(&[D3D12_VIEWPORT {
                Width: width as f32,
                Height: height as f32,
                MaxDepth: 1.0,
                ..Default::default()
            }]);
            list.RSSetScissorRects(&[RECT {
                left: 0,
                top: 0,
                right: width as i32,
                bottom: height as i32,
            }]);
            list.OMSetRenderTargets(1, Some(&output), false, None);
            list.IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            list.DrawInstanced(3, 1, 0, 0);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::gpu_de_teste::{Gpu, transicao};

    const ALVO: D3D12_RESOURCE_STATES = D3D12_RESOURCE_STATE_RENDER_TARGET;

    fn textura(gpu: &mut Gpu, cor: [f32; 4], depois: D3D12_RESOURCE_STATES) -> ID3D12Resource {
        let marcas = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        let textura = gpu
            .textura(
                (64, 64),
                DXGI_FORMAT_R8G8B8A8_UNORM_SRGB,
                marcas,
                ALVO,
                None,
            )
            .unwrap();
        let vistas = gpu.descritores(D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1).unwrap();
        // SAFETY: objetos vivos até `esperar`.
        unsafe {
            let vista = vistas.GetCPUDescriptorHandleForHeapStart();
            gpu.device.CreateRenderTargetView(&textura, None, vista);
            gpu.enviar(|l| {
                l.ClearRenderTargetView(vista, &cor, None);
                if depois != ALVO {
                    transicao(l, &textura, ALVO, depois);
                }
            })
            .unwrap();
        }
        gpu.esperar().unwrap();
        textura
    }

    #[test]
    fn the_layer_covers_as_much_as_its_alpha() {
        let _vez = crate::um_por_vez();
        let mut gpu = Gpu::nova(None, false).unwrap();
        let formato = blended(DXGI_FORMAT_R8G8B8A8_UNORM).unwrap();
        let layer = Layer::new(&gpu.device, formato, 3).unwrap();
        for (i, alpha, certa) in [
            (0, 0.0, [0, 0, 255]),
            (1, 1.0, [255, 0, 0]),
            (2, 0.5, [188, 0, 188]),
        ] {
            let alvo = textura(&mut gpu, [0.0, 0.0, 1.0, 1.0], ALVO);
            // Vermelho, já multiplicado pelo alfa.
            let camada = textura(
                &mut gpu,
                [alpha, 0.0, 0.0, alpha],
                D3D12_RESOURCE_STATE_COMMON,
            );
            // SAFETY: tudo vivo até `esperar`.
            gpu.enviar(|l| unsafe { layer.draw(l, i, &camada, &alvo, (64, 64)) })
                .unwrap();
            gpu.esperar().unwrap();
            let rgba = gpu.ler(&alvo, false).unwrap();
            let meio = (32 * 64 + 32) * 4;
            for (tem, quer) in rgba[meio..meio + 3].iter().zip(certa) {
                assert!(
                    tem.abs_diff(quer) <= 1,
                    "alfa {alpha}: {:?}",
                    &rgba[meio..meio + 3]
                );
            }
        }
    }

    #[test]
    fn only_eight_bit_images_take_the_layer() {
        assert!(blended(DXGI_FORMAT_R10G10B10A2_UNORM).is_none());
        assert!(blended(DXGI_FORMAT_R16G16B16A16_FLOAT).is_none());
    }
}
