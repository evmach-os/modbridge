// O que a geração e o DLSS precisam de um quadro do jogo.
//
//   visto   a profundidade num formato comum e de onde cada ponto veio, no tamanho em que o jogo desenha
//   camada  o HUD à parte, no tamanho em que a imagem é mostrada
//   sobra   o que do HUD foi para a outra imagem, por cima do que a camada já tem
//   estica  a imagem no tamanho em que é mostrada, quando não há o que ampliar (menus)
//
// O movimento sai da câmera e da profundidade. O que se mexe sozinho vem marcado pelo jogo, e segue o personagem mais próximo.
//
// Os .cso ao lado são este arquivo compilado. Depois de mudar (fxc do Windows SDK, nesta pasta), para cada um dos quatro:
//   fxc /nologo /O3 /Qstrip_debug /T cs_5_0 /E visto /Fo visto_cs.cso entrega.hlsl

Texture2D<float> fundo : register(t0);
Texture2D<float4> marca : register(t1);   // alfa = 1 onde há um personagem
Texture2D<float4> pronta : register(t2);  // a imagem com o HUD
Texture2D<float4> limpa : register(t3);   // e antes dele
RWTexture2D<float> profundidade : register(u0);
RWTexture2D<float2> movimento : register(u1);
RWTexture2D<unorm float4> saida : register(u2);

struct Corpo
{
    float4 lugar;    // o meio dele, nos eixos da câmera, e o raio
    float4 antes[3]; // dos eixos desta câmera para os da anterior, junto com ele
};

// Constants, em feed.rs.
cbuffer Quadro : register(b0)
{
    float2 lente;     // tangentes: metade da largura e da altura
    float2 metros;    // profundidade -> 1/metros: x * p + y
    float4 antes[3];  // dos eixos desta câmera para os da anterior
    uint2 tamanho;    // do jogo
    uint corpos;
    uint partes;      // 1 = há marca
    Corpo corpo[16];
};

static const float DIFERENTE = 1.5 / 255;

[numthreads(8, 8, 1)]
void visto(uint3 id : SV_DispatchThreadID)
{
    uint2 p = id.xy;
    if (any(p >= tamanho))
        return;
    float d = fundo[p];
    bool alguem = (partes & 1) && marca[p].a > 0.5;
    // O último bit diz se é um personagem: não muda a distância, e quem refaz o outro olho sabe o que é corpo e o que é cenário.
    profundidade[p] = (partes & 1) ? asfloat((asuint(d) & ~1u) | (alguem ? 1 : 0)) : d;

    float2 uv = (p + 0.5) / tamanho;
    float longe = 1 / max(metros.x * d + metros.y, 1e-5);
    float3 aqui = float3((uv.x * 2 - 1) * lente.x, (1 - uv.y * 2) * lente.y, -1) * longe;
    float4 a = float4(aqui, 1);
    float3 la = float3(dot(antes[0], a), dot(antes[1], a), dot(antes[2], a));
    if (alguem)
    {
        float melhor = 1;
        for (uint i = 0; i < corpos; i++)
        {
            float perto = distance(aqui, corpo[i].lugar.xyz) / corpo[i].lugar.w;
            if (perto < melhor)
            {
                melhor = perto;
                la = float3(dot(corpo[i].antes[0], a), dot(corpo[i].antes[1], a), dot(corpo[i].antes[2], a));
            }
        }
    }
    float2 veio = uv;
    if (la.z < -1e-3)
        veio = float2(la.x / -la.z / lente.x, -(la.y / -la.z) / lente.y) * 0.5 + 0.5;
    movimento[p] = veio - uv;
}

// Onde está, na imagem lida, o ponto `p` da mostrada.
float2 lugar(uint2 p, out uint2 de, out bool dentro)
{
    uint2 para;
    saida.GetDimensions(para.x, para.y);
    pronta.GetDimensions(de.x, de.y);
    dentro = all(p < para);
    return (p + 0.5) / para * de;
}

[numthreads(8, 8, 1)]
void camada(uint3 id : SV_DispatchThreadID)
{
    uint2 de;
    bool dentro;
    int3 p = int3(lugar(id.xy, de, dentro), 0);
    if (!dentro)
        return;
    float3 cor = pronta.Load(p).rgb;
    float3 muda = abs(cor - limpa.Load(p).rgb);
    saida[id.xy] = max(muda.r, max(muda.g, muda.b)) > DIFERENTE ? float4(cor, 1) : 0;
}

[numthreads(8, 8, 1)]
void sobra(uint3 id : SV_DispatchThreadID)
{
    uint2 de;
    bool dentro;
    int3 p = int3(lugar(id.xy, de, dentro), 0);
    if (!dentro)
        return;
    float3 cor = pronta.Load(p).rgb;
    float3 muda = abs(cor - limpa.Load(p).rgb);
    if (max(muda.r, max(muda.g, muda.b)) > DIFERENTE)
        saida[id.xy] = float4(cor, 1);
}

[numthreads(8, 8, 1)]
void estica(uint3 id : SV_DispatchThreadID)
{
    uint2 de;
    bool dentro;
    float2 p = lugar(id.xy, de, dentro) - 0.5;
    if (!dentro)
        return;
    int2 canto = floor(p);
    float2 parte = p - canto;
    float4 cor[2];
    for (int y = 0; y < 2; y++)
    {
        float4 a = pronta[clamp(canto + int2(0, y), 0, int2(de) - 1)];
        float4 b = pronta[clamp(canto + int2(1, y), 0, int2(de) - 1)];
        cor[y] = lerp(a, b, parte.x);
    }
    saida[id.xy] = float4(lerp(cor[0], cor[1], parte.y).rgb, 1);
}
