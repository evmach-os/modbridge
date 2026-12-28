// O que a geração precisa de um quadro do jogo: a profundidade num formato comum, de onde cada ponto veio e o HUD à parte.
//
// O movimento sai da câmera e da profundidade. O que se mexe sozinho vem marcado pelo jogo, e segue o personagem mais próximo.
//
// O .cso ao lado é este arquivo compilado. Depois de mudar (fxc do Windows SDK, nesta pasta):
//   fxc /nologo /O3 /Qstrip_debug /T cs_5_0 /E cs /Fo entrega_cs.cso entrega.hlsl

Texture2D<float> fundo : register(t0);
Texture2D<float4> marca : register(t1);   // alfa = 1 onde há um personagem
Texture2D<float4> pronta : register(t2);  // a imagem com o HUD
Texture2D<float4> limpa : register(t3);   // e antes dele
RWTexture2D<float> profundidade : register(u0);
RWTexture2D<float2> movimento : register(u1);
RWTexture2D<unorm float4> hud : register(u2);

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
    uint2 tamanho;
    uint corpos;
    uint partes;      // 1 = há marca, 2 = há imagem sem HUD
    Corpo corpo[16];
};

static const float DIFERENTE = 1.5 / 255;

[numthreads(8, 8, 1)]
void cs(uint3 id : SV_DispatchThreadID)
{
    uint2 p = id.xy;
    if (any(p >= tamanho))
        return;
    float d = fundo[p];
    profundidade[p] = d;

    float2 uv = (p + 0.5) / tamanho;
    float longe = 1 / max(metros.x * d + metros.y, 1e-5);
    float3 aqui = float3((uv.x * 2 - 1) * lente.x, (1 - uv.y * 2) * lente.y, -1) * longe;
    float4 a = float4(aqui, 1);
    float3 la = float3(dot(antes[0], a), dot(antes[1], a), dot(antes[2], a));
    if ((partes & 1) && marca[p].a > 0.5)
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

    float4 camada = 0;
    if (partes & 2)
    {
        float3 cor = pronta[p].rgb;
        float3 muda = abs(cor - limpa[p].rgb);
        if (max(muda.r, max(muda.g, muda.b)) > DIFERENTE)
            camada = float4(cor, 1);
    }
    hud[p] = camada;
}
