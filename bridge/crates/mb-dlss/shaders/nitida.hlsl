// Dá nitidez à imagem que o DLSS fez. Afasta cada ponto da média dos quatro vizinhos, sem passar do que cabe entre eles: não faz halo nem
// estoura o branco. A ideia é a do RCAS, do FidelityFX (AMD, licença MIT).
//
// Os .cso ao lado são este arquivo compilado. Depois de mudar (fxc do Windows SDK, nesta pasta):
//   fxc /nologo /O3 /Qstrip_debug /T cs_5_0 /E nitida /Fo nitida_11.cso nitida.hlsl
//   fxc /nologo /O3 /Qstrip_debug /T cs_5_0 /E nitida /D DOZE=1 /Fo nitida_12.cso nitida.hlsl

Texture2D<float4> pronta : register(t0);
RWTexture2D<float4> saida : register(u0);

// Numbers, em crisp.rs.
cbuffer Ajuste : register(b0)
{
    uint2 de;       // o canto da parte lida
    uint2 para;     // e o da escrita
    uint2 tamanho;  // de uma imagem: a do olho ao lado fica de fora
    float nitidez;  // 0 a 1
    uint hdr;       // 1 = luz linear, sem limite
};

float claro(float3 c)
{
    return dot(c, float3(0.25, 0.5, 0.25));
}

float3 ler(int2 p)
{
    return pronta[de + uint2(clamp(p, 0, int2(tamanho) - 1))].rgb;
}

#ifdef DOZE
[RootSignature("RootConstants(num32BitConstants=8, b0), DescriptorTable(SRV(t0), UAV(u0))")]
#endif
[numthreads(8, 8, 1)]
void nitida(uint3 id : SV_DispatchThreadID)
{
    int2 p = id.xy;
    if (any(id.xy >= tamanho))
        return;
    float4 inteiro = pronta[de + id.xy];
    float3 meio = inteiro.rgb;
    float3 a = ler(p + int2(0, -1));
    float3 b = ler(p + int2(-1, 0));
    float3 c = ler(p + int2(1, 0));
    float3 d = ler(p + int2(0, 1));
    float escala = 1;
    if (hdr)
    {
        // Pela luz em volta, e não pela da cena: a mesma nitidez no escuro e no claro. A raiz aproxima do que o olho vê.
        float3 topo = max(meio, max(max(a, b), max(c, d)));
        float maximo = max(topo.r, max(topo.g, topo.b));
        // Nada a fazer num ponto todo preto, e um que não é número passa como veio.
        if (!(maximo > 1e-6 && maximo < 1e6))
        {
            saida[para + id.xy] = inteiro;
            return;
        }
        escala = 2 * maximo;
        meio = sqrt(max(meio, 0) / escala);
        a = sqrt(max(a, 0) / escala);
        b = sqrt(max(b, 0) / escala);
        c = sqrt(max(c, 0) / escala);
        d = sqrt(max(d, 0) / escala);
    }
    float3 menor = min(min(a, b), min(c, d));
    float3 maior = max(max(a, b), max(c, d));
    // O peso (negativo) dos vizinhos que leva o resultado até 0 ou até 1.
    float3 baixo = min(menor, meio) / max(4 * maior, 1e-4);
    float3 alto = (1 - max(maior, meio)) / min(4 * menor - 4, -1e-4);
    float3 cada = max(-baixo, alto);
    float peso = clamp(max(cada.r, max(cada.g, cada.b)), -0.1875, 0) * nitidez;
    // Um ponto solto é ruído, e não detalhe: metade.
    float4 v = float4(claro(a), claro(b), claro(c), claro(d));
    float m = claro(meio);
    float faixa = max(m, max(max(v.x, v.y), max(v.z, v.w))) - min(m, min(min(v.x, v.y), min(v.z, v.w)));
    peso *= 1 - 0.5 * saturate(abs(dot(v, 0.25) - m) / max(faixa, 1e-4));
    float3 cor = (peso * (a + b + c + d) + meio) / (4 * peso + 1);
    if (hdr)
    {
        cor = max(cor, 0);
        cor = cor * cor * escala;
    }
    saida[para + id.xy] = float4(cor, inteiro.a);
}
