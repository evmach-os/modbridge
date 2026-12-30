// O que outro programa desenhou na imagem do jogo depois da nossa cópia (o medidor e os avisos da Steam): só os pontos que mudaram, com a
// cor exata, para pôr por cima de cada imagem nossa.
//
// Os .cso ao lado são este arquivo compilado. Depois de mudar (fxc do Windows SDK, nesta pasta):
//   fxc /nologo /O3 /Qstrip_debug /T vs_5_1 /E vs /Fo visita_vs.cso visita.hlsl
//   fxc /nologo /O3 /Qstrip_debug /T ps_5_1 /E achar /Fo visita_achar.cso visita.hlsl
//   fxc /nologo /O3 /Qstrip_debug /T ps_5_1 /E pousar /Fo visita_pousar.cso visita.hlsl

#define RS "DescriptorTable(SRV(t0, numDescriptors=2))"

Texture2D<float4> um : register(t0);
Texture2D<float4> outro : register(t1);

[RootSignature(RS)]
float4 vs(uint i : SV_VertexID) : SV_Position
{
    float2 uv = float2(i << 1 & 2, i & 2);
    return float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
}

// um: antes; outro: depois.
[RootSignature(RS)]
float4 achar(float4 p : SV_Position) : SV_Target
{
    float3 antes = um.Load(int3(p.xy, 0)).rgb;
    float3 depois = outro.Load(int3(p.xy, 0)).rgb;
    if (all(antes == depois))
        discard;
    return float4(depois, 1);
}

[RootSignature(RS)]
float4 pousar(float4 p : SV_Position) : SV_Target
{
    float4 cor = um.Load(int3(p.xy, 0));
    if (cor.a == 0)
        discard;
    return cor;
}
