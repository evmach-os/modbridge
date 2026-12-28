// Põe a camada do quadro (o HUD) sobre a imagem que vai ao monitor. A mistura é a do alvo: a cor já vem multiplicada pelo alfa.
//
// Os .cso ao lado são este arquivo compilado. Depois de mudar (fxc do Windows SDK, nesta pasta):
//   fxc /nologo /O3 /Qstrip_debug /T vs_5_1 /E vs /Fo camada_vs.cso camada.hlsl
//   fxc /nologo /O3 /Qstrip_debug /T ps_5_1 /E ps /Fo camada_ps.cso camada.hlsl

#define RS "DescriptorTable(SRV(t0))," \
           "StaticSampler(s0, filter=FILTER_MIN_MAG_LINEAR_MIP_POINT, addressU=TEXTURE_ADDRESS_CLAMP," \
           "addressV=TEXTURE_ADDRESS_CLAMP)"

Texture2D<float4> camada : register(t0);
SamplerState filtro : register(s0);

struct Ponto
{
    float4 posicao : SV_Position;
    float2 uv : TEXCOORD0;
};

[RootSignature(RS)]
Ponto vs(uint i : SV_VertexID)
{
    Ponto p;
    p.uv = float2(i << 1 & 2, i & 2);
    p.posicao = float4(p.uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return p;
}

[RootSignature(RS)]
float4 ps(Ponto p) : SV_Target
{
    return camada.SampleLevel(filtro, p.uv, 0);
}
