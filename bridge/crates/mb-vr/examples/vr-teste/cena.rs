//! A cena: chão quadriculado de 1 m, cubos de tamanho conhecido, régua, marcadores e mãos.

use mb_vr::math::{DepthRange, Mat4, Pose, Quat, Vec3};
use mb_vr::{Hand, InputState, View};
use windows::Win32::Foundation::RECT;
use windows::Win32::Graphics::Direct3D::Fxc::D3DCompile;
use windows::Win32::Graphics::Direct3D::{D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST, ID3DBlob};
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::core::{Error, PCSTR, Result, s};

use crate::gpu::Gpu;

/// Marcadores à frente dos olhos, para medir a paralaxe: distância em metros e cor pura.
pub const MARCADORES: [(f32, [f32; 3]); 3] = [
    (1.0, [1.0, 0.0, 0.0]),
    (2.0, [0.0, 1.0, 0.0]),
    (4.0, [0.0, 0.0, 1.0]),
];

const SHADER: &str = r#"
cbuffer Constantes : register(b0) {
    row_major float4x4 vista_projecao;
    row_major float4x4 mundo;
    float4 cor; // a: 0 = com luz, 1 = cor pura, 2 = chao
};
struct Ponto { float4 pos : SV_Position; float3 lugar : LUGAR; float3 normal : NORMAL; };

// Cubo de lado 1 sem buffer de vertices: 6 faces, 2 triangulos cada.
Ponto vs(uint id : SV_VertexID) {
    static const float2 canto[6] = {
        float2(-1, -1), float2(-1, 1), float2(1, 1), float2(-1, -1), float2(1, 1), float2(1, -1) };
    uint face = id / 6;
    float2 c = canto[id % 6] * 0.5;
    float lado = (face & 1) ? 0.5 : -0.5;
    uint eixo = face / 2;
    float3 p = eixo == 0 ? float3(lado, c) : eixo == 1 ? float3(c.x, lado, c.y) : float3(c, lado);
    float3 n = eixo == 0 ? float3(lado, 0, 0) : eixo == 1 ? float3(0, lado, 0) : float3(0, 0, lado);
    Ponto o;
    float4 m = mul(mundo, float4(p, 1));
    o.lugar = m.xyz;
    o.pos = mul(vista_projecao, m);
    // As caixas sao esticadas nos proprios eixos: dividir pela escala ao quadrado acerta a normal.
    float3 e2 = float3(dot(mundo._11_21_31, mundo._11_21_31), dot(mundo._12_22_32, mundo._12_22_32),
                       dot(mundo._13_23_33, mundo._13_23_33));
    o.normal = mul((float3x3)mundo, n / e2);
    return o;
}
float4 ps(Ponto i) : SV_Target {
    if (cor.a > 1.5) {
        float2 p = i.lugar.xz;
        float2 d = abs(frac(p - 0.5) - 0.5);
        float2 l = 1 - smoothstep(0.01, 0.01 + 1.5 * fwidth(p), d);
        float3 c = lerp(cor.rgb, 0.45, max(l.x, l.y));
        // A linha da frente (x = 0, z < 0) em amarelo.
        if (p.y < 0) c = lerp(c, float3(0.8, 0.6, 0.1), 1 - smoothstep(0.02, 0.02 + 1.5 * fwidth(p.x), abs(p.x)));
        return float4(lerp(c, float3(0.02, 0.03, 0.06), saturate(length(p) / 14)), 1);
    }
    if (cor.a > 0.5) return float4(cor.rgb, 1);
    float luz = 0.25 + 0.75 * saturate(dot(normalize(i.normal), normalize(float3(0.4, 1, 0.7))));
    return float4(cor.rgb * luz, 1);
}
"#;

pub struct Caixa {
    pose: Pose,
    tamanho: Vec3,
    cor: [f32; 4],
}

/// O mundo parado. `chao`: altura do chão no espaço do jogo. `olhos`: altura dos marcadores.
pub fn mundo(chao: f32, olhos: f32) -> Vec<Caixa> {
    let caixa = |x: f32, y: f32, z: f32, lado: f32, cor: [f32; 3]| Caixa {
        pose: Pose::new(Vec3::new(x, chao + y, z), Quat::IDENTITY),
        tamanho: Vec3::new(lado, lado, lado),
        cor: [cor[0], cor[1], cor[2], 0.0],
    };
    let mut v = vec![
        Caixa {
            pose: Pose::new(Vec3::new(0.0, chao - 0.01, 0.0), Quat::IDENTITY),
            tamanho: Vec3::new(30.0, 0.02, 30.0),
            cor: [0.06, 0.07, 0.09, 2.0],
        },
        // Cubos de 1 m, 50 cm e 25 cm.
        caixa(-2.0, 0.5, -4.0, 1.0, [0.55, 0.35, 0.75]),
        caixa(-1.1, 0.25, -2.5, 0.5, [0.2, 0.55, 0.6]),
        caixa(1.4, 0.125, -2.0, 0.25, [0.75, 0.5, 0.2]),
        // Atrás do usuário, para conferir o giro completo.
        caixa(0.0, 0.5, 3.0, 1.0, [0.6, 0.2, 0.2]),
    ];
    // Régua de 1 m: dez cubos de 10 cm.
    v.extend((0..10).map(|i| {
        let cor = if i % 2 == 0 {
            [0.8, 0.8, 0.8]
        } else {
            [0.5, 0.05, 0.05]
        };
        caixa(0.7, 0.05 + 0.1 * i as f32, -1.8, 0.1, cor)
    }));
    // Finos, para a distância ser a da face; do mesmo tamanho aparente, um acima do outro.
    v.extend(MARCADORES.iter().enumerate().map(|(i, (dist, cor))| {
        let altura = olhos + (0.12 - 0.12 * i as f32) * dist;
        Caixa {
            pose: Pose::new(Vec3::new(0.0, altura, -dist), Quat::IDENTITY),
            tamanho: Vec3::new(0.05 * dist, 0.05 * dist, 0.0002),
            cor: [cor[0], cor[1], cor[2], 1.0],
        }
    }));
    v
}

/// Punho como caixa, com o raio de mira. A mão clareia com o gatilho e fica verde quando
/// `destaque` (numa zona).
pub fn maos(entrada: &InputState, destaque: [bool; 2]) -> Vec<Caixa> {
    let mut v = Vec::new();
    for mao in Hand::BOTH {
        let e = entrada.hand(mao);
        let base = match mao {
            _ if destaque[mao.index()] => [0.1, 0.7, 0.2],
            Hand::Left => [0.1, 0.25, 0.8],
            Hand::Right => [0.85, 0.35, 0.05],
        };
        let k = 0.5 + 0.5 * e.trigger;
        let cor = [base[0] * k, base[1] * k, base[2] * k, 0.0];
        if let Some(g) = e.grip {
            v.push(Caixa {
                pose: g.pose,
                tamanho: Vec3::new(0.05, 0.04 * (1.0 - 0.4 * e.squeeze), 0.11),
                cor,
            });
            // Polegar: mostra o lado de cima e o analógico.
            let polegar = Vec3::new(e.stick[0] * 0.02, 0.035, -0.02 - e.stick[1] * 0.02);
            v.push(Caixa {
                pose: g.pose * Pose::new(polegar, Quat::IDENTITY),
                tamanho: Vec3::new(0.015, 0.015, 0.015),
                cor: if e.primary || e.secondary || e.stick_click {
                    [1.0, 1.0, 0.0, 1.0]
                } else {
                    [0.8, 0.8, 0.8, 0.0]
                },
            });
        }
        if let Some(m) = e.aim {
            v.push(Caixa {
                pose: m * Pose::new(Vec3::new(0.0, 0.0, -1.5), Quat::IDENTITY),
                tamanho: Vec3::new(0.003, 0.003, 3.0),
                cor: [base[0], base[1], base[2], 1.0],
            });
        }
    }
    v
}

pub struct Cena {
    assinatura: ID3D12RootSignature,
    pipeline: ID3D12PipelineState,
    rtv: ID3D12DescriptorHeap,
    dsv: ID3D12DescriptorHeap,
    _profundidade: ID3D12Resource,
    tamanho: (u32, u32),
    formato: DXGI_FORMAT,
}

fn compilar(entrada: PCSTR, alvo: PCSTR) -> Result<ID3DBlob> {
    let (mut codigo, mut erros) = (None, None);
    // SAFETY: texto e nomes vivos durante a chamada.
    let r = unsafe {
        D3DCompile(
            SHADER.as_ptr().cast(),
            SHADER.len(),
            None,
            None,
            None,
            entrada,
            alvo,
            0,
            0,
            &mut codigo,
            Some(&mut erros),
        )
    };
    if let Err(e) = r {
        let texto = erros.map(|b| String::from_utf8_lossy(bytes(&b)).into_owned());
        return Err(Error::new(e.code(), texto.unwrap_or_default()));
    }
    codigo.ok_or_else(Error::empty)
}

fn bytes(b: &ID3DBlob) -> &[u8] {
    // SAFETY: o ponteiro e o tamanho são do próprio blob, que vive mais que a fatia.
    unsafe { std::slice::from_raw_parts(b.GetBufferPointer().cast(), b.GetBufferSize()) }
}

impl Cena {
    pub fn nova(gpu: &Gpu, tamanho: (u32, u32), formato: DXGI_FORMAT) -> Result<Self> {
        let (vs, ps) = (
            compilar(s!("vs"), s!("vs_5_0"))?,
            compilar(s!("ps"), s!("ps_5_0"))?,
        );
        // SAFETY: todas as estruturas e os blobs vivem até o fim das chamadas que os usam.
        unsafe {
            let parametro = D3D12_ROOT_PARAMETER {
                ParameterType: D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS,
                Anonymous: D3D12_ROOT_PARAMETER_0 {
                    Constants: D3D12_ROOT_CONSTANTS {
                        ShaderRegister: 0,
                        RegisterSpace: 0,
                        Num32BitValues: 36,
                    },
                },
                ShaderVisibility: D3D12_SHADER_VISIBILITY_ALL,
            };
            let mut blob = None;
            D3D12SerializeRootSignature(
                &D3D12_ROOT_SIGNATURE_DESC {
                    NumParameters: 1,
                    pParameters: &parametro,
                    ..Default::default()
                },
                D3D_ROOT_SIGNATURE_VERSION_1,
                &mut blob,
                None,
            )?;
            let blob = blob.ok_or_else(Error::empty)?;
            let assinatura: ID3D12RootSignature =
                gpu.device.CreateRootSignature(0, bytes(&blob))?;
            let codigo = |b: &ID3DBlob| D3D12_SHADER_BYTECODE {
                pShaderBytecode: b.GetBufferPointer(),
                BytecodeLength: b.GetBufferSize(),
            };
            let mut desc = D3D12_GRAPHICS_PIPELINE_STATE_DESC {
                pRootSignature: std::mem::ManuallyDrop::new(Some(assinatura.clone())),
                VS: codigo(&vs),
                PS: codigo(&ps),
                SampleMask: u32::MAX,
                RasterizerState: D3D12_RASTERIZER_DESC {
                    FillMode: D3D12_FILL_MODE_SOLID,
                    CullMode: D3D12_CULL_MODE_NONE,
                    DepthClipEnable: true.into(),
                    ..Default::default()
                },
                // Profundidade invertida: 0 é longe.
                DepthStencilState: D3D12_DEPTH_STENCIL_DESC {
                    DepthEnable: true.into(),
                    DepthWriteMask: D3D12_DEPTH_WRITE_MASK_ALL,
                    DepthFunc: D3D12_COMPARISON_FUNC_GREATER,
                    ..Default::default()
                },
                PrimitiveTopologyType: D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE,
                NumRenderTargets: 1,
                DSVFormat: DXGI_FORMAT_D32_FLOAT,
                SampleDesc: DXGI_SAMPLE_DESC {
                    Count: 1,
                    Quality: 0,
                },
                ..Default::default()
            };
            desc.RTVFormats[0] = formato;
            desc.BlendState.RenderTarget[0].RenderTargetWriteMask =
                D3D12_COLOR_WRITE_ENABLE_ALL.0 as u8;
            let pipeline = gpu.device.CreateGraphicsPipelineState(&desc);
            std::mem::ManuallyDrop::drop(&mut desc.pRootSignature);
            let profundidade = gpu.textura(
                tamanho,
                DXGI_FORMAT_D32_FLOAT,
                D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL,
                D3D12_RESOURCE_STATE_DEPTH_WRITE,
                Some(D3D12_CLEAR_VALUE {
                    Format: DXGI_FORMAT_D32_FLOAT,
                    ..Default::default()
                }),
            )?;
            let dsv = gpu.descritores(D3D12_DESCRIPTOR_HEAP_TYPE_DSV, 1)?;
            gpu.device.CreateDepthStencilView(
                &profundidade,
                None,
                dsv.GetCPUDescriptorHandleForHeapStart(),
            );
            Ok(Self {
                assinatura,
                pipeline: pipeline?,
                rtv: gpu.descritores(D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1)?,
                dsv,
                _profundidade: profundidade,
                tamanho,
                formato,
            })
        }
    }

    /// A vista só é lida na gravação do comando: uma vaga serve para todas as imagens.
    fn alvo(&self, gpu: &ID3D12Device, imagem: &ID3D12Resource) -> D3D12_CPU_DESCRIPTOR_HANDLE {
        let desc = D3D12_RENDER_TARGET_VIEW_DESC {
            Format: self.formato,
            ViewDimension: D3D12_RTV_DIMENSION_TEXTURE2D,
            ..Default::default()
        };
        // SAFETY: imagem viva, criada para ser alvo de desenho com este formato.
        unsafe {
            let vaga = self.rtv.GetCPUDescriptorHandleForHeapStart();
            gpu.CreateRenderTargetView(imagem, Some(&desc), vaga);
            vaga
        }
    }

    pub fn desenhar<'a>(
        &self,
        gpu: &mut Gpu,
        imagem: &ID3D12Resource,
        view: &View,
        caixas: impl Iterator<Item = &'a Caixa>,
    ) -> Result<()> {
        let alvo = self.alvo(&gpu.device, imagem);
        let vp = view.fov.projection(DepthRange::default()) * view.pose.to_view_matrix();
        let (w, h) = self.tamanho;
        gpu.enviar(|l| {
            // SAFETY: a imagem está em RENDER_TARGET (contrato da swapchain) e tudo o que a
            // lista usa vive em `self` até a GPU terminar.
            unsafe {
                let dsv = self.dsv.GetCPUDescriptorHandleForHeapStart();
                l.OMSetRenderTargets(1, Some(&alvo), false, Some(&dsv));
                l.ClearRenderTargetView(alvo, &[0.02, 0.03, 0.06, 1.0], None);
                l.ClearDepthStencilView(dsv, D3D12_CLEAR_FLAG_DEPTH, 0.0, 0, None);
                l.RSSetViewports(&[D3D12_VIEWPORT {
                    Width: w as f32,
                    Height: h as f32,
                    MaxDepth: 1.0,
                    ..Default::default()
                }]);
                l.RSSetScissorRects(&[retangulo(0, 0, w, h)]);
                l.SetGraphicsRootSignature(&self.assinatura);
                l.SetPipelineState(&self.pipeline);
                l.IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
                l.SetGraphicsRoot32BitConstants(0, 16, (&raw const vp).cast(), 0);
                for c in caixas {
                    let mundo = c.pose.to_matrix() * Mat4::scale(c.tamanho);
                    l.SetGraphicsRoot32BitConstants(0, 16, (&raw const mundo).cast(), 16);
                    l.SetGraphicsRoot32BitConstants(0, 4, (&raw const c.cor).cast(), 32);
                    l.DrawInstanced(36, 1, 0, 0);
                }
            }
        })
    }

    /// HUD de teste: fundo meio transparente, borda branca e um canto de cada cor
    /// (em cima: vermelho e verde; embaixo: azul e amarelo).
    pub fn desenhar_hud(
        &self,
        gpu: &mut Gpu,
        imagem: &ID3D12Resource,
        (w, h): (u32, u32),
    ) -> Result<()> {
        let alvo = self.alvo(&gpu.device, imagem);
        let (b, c) = (h / 40, h / 5);
        gpu.enviar(|l| {
            let pintar = |cor: [f32; 4], r: Option<&[RECT]>| {
                // SAFETY: imagem em RENDER_TARGET; retângulos dentro dela.
                unsafe { l.ClearRenderTargetView(alvo, &cor, r) }
            };
            pintar([1.0; 4], None);
            pintar(
                [0.0, 0.05, 0.1, 0.5],
                Some(&[retangulo(b, b, w - b, h - b)]),
            );
            pintar([1.0, 0.0, 0.0, 1.0], Some(&[retangulo(0, 0, c, c)]));
            pintar([0.0, 1.0, 0.0, 1.0], Some(&[retangulo(w - c, 0, w, c)]));
            pintar([0.0, 0.0, 1.0, 1.0], Some(&[retangulo(0, h - c, c, h)]));
            pintar([1.0, 1.0, 0.0, 1.0], Some(&[retangulo(w - c, h - c, w, h)]));
        })
    }
}

fn retangulo(x0: u32, y0: u32, x1: u32, y1: u32) -> RECT {
    RECT {
        left: x0 as i32,
        top: y0 as i32,
        right: x1 as i32,
        bottom: y1 as i32,
    }
}
