// Os vetores de movimento de um olho, para um jogo que desenha um olho e depois o outro. O motor conta o movimento desde a última imagem
// que desenhou, que é a do outro olho; o histórico de cada olho quer desde a última dele.
//
//   novo = câmera deste olho antes - câmera de agora + o que o objeto andou sozinho
//
// O que o objeto andou sozinho sobra ao tirar a câmera do que o motor diz. No segundo olho o tempo não passou, e a sobra é a que o
// primeiro viu no mesmo lugar do mundo.
//
// O .cso ao lado é este arquivo compilado. Depois de mudar (fxc do Windows SDK, nesta pasta):
//   fxc /nologo /O3 /Qstrip_debug /T cs_5_0 /E entre /Fo entre.cso entre.hlsl

Texture2D<float2> movimento : register(t0);
Texture2D<float> fundo : register(t1);
Texture2D<float2> sobraDoOutro : register(t2);
RWTexture2D<float2> novo : register(u0);
RWTexture2D<float2> sobra : register(u1);

// Numbers, em between.rs. Vetores em linha; de um ponto da imagem de agora para o mesmo ponto do mundo em outra.
cbuffer Numeros : register(b0)
{
    row_major float4x4 paraMotor;   // a que o motor chama de anterior
    row_major float4x4 paraAntes;   // a anterior deste olho
    row_major float4x4 paraOutro;   // a do outro olho, no mesmo instante
    uint2 tamanho;
    uint segundo;                   // 1 = a sobra vem do outro olho
};

float2 onde(float2 uv, float z, float4x4 m)
{
    float4 p = mul(float4(uv.x * 2 - 1, 1 - uv.y * 2, z, 1), m);
    p.xy /= max(p.w, 1e-6);
    return float2(p.x * 0.5 + 0.5, 0.5 - p.y * 0.5);
}

[RootSignature("RootConstants(num32BitConstants=51, b0), DescriptorTable(SRV(t0, numDescriptors=3), UAV(u0, numDescriptors=2))")]
[numthreads(8, 8, 1)]
void entre(uint3 id : SV_DispatchThreadID)
{
    if (any(id.xy >= tamanho))
        return;
    float2 uv = (id.xy + 0.5) / tamanho;
    float z = fundo[id.xy];
    float2 resto = movimento[id.xy] - (onde(uv, z, paraMotor) - uv);
    // Menos que isto é só arredondamento.
    if (all(abs(resto * tamanho) < 0.1))
        resto = 0;
    sobra[id.xy] = resto;
    if (segundo)
    {
        float2 la = onde(uv, z, paraOutro);
        resto = all(la == saturate(la)) ? sobraDoOutro[min(uint2(la * tamanho), tamanho - 1)] : 0;
    }
    novo[id.xy] = onde(uv, z, paraAntes) - uv + resto;
}
