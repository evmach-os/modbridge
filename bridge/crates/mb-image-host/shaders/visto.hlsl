// De onde cada ponto da imagem veio, a partir da profundidade e da câmera, no tamanho em que o jogo desenha.
//
// Quem anda sozinho vem osso por osso: o que está perto de um osso se move com ele, e o resto é o cenário parado.
//
// O .cso ao lado é este arquivo compilado. Depois de mudar (fxc do Windows SDK, nesta pasta):
//   fxc /nologo /O3 /Qstrip_debug /T cs_5_0 /E visto /Fo visto_cs.cso visto.hlsl

Texture2D<float> fundo : register(t0);
RWTexture2D<float> profundidade : register(u0);
RWTexture2D<float2> movimento : register(u1);

// Limb, em see.rs.
struct Osso
{
    float4 de;       // o começo, nos eixos da câmera, e o raio
    float4 ate;      // o fim
    float4 antes[3]; // dos eixos desta câmera para os da anterior, junto com ele
};
StructuredBuffer<Osso> ossos : register(t1);

struct Corpo
{
    float4 meio;   // nos eixos da câmera, e o raio de tudo
    float chao;    // a altura do chão dele, a partir da câmera
    uint primeiro;
    uint quantos;
    uint _sobra;
};

// Constants, em see.rs.
cbuffer Quadro : register(b0)
{
    float2 lente;    // tangentes: metade da largura e da altura
    float2 metros;   // profundidade -> 1/metros: x * p + y
    float4 antes[3]; // dos eixos desta câmera para os da anterior
    float4 cima;     // o alto do mundo nos eixos da câmera
    uint2 tamanho;
    uint corpos;
    uint _sobra;
    Corpo corpo[32];
};

// O chão sob os pés não anda com o corpo.
static const float CHAO = 0.03;

// Quanto falta de `p` até a linha do osso, ao quadrado.
float longe_de(float3 p, Osso o)
{
    float3 linha = o.ate.xyz - o.de.xyz, desde = p - o.de.xyz;
    float3 falta = desde - linha * saturate(dot(desde, linha) / max(dot(linha, linha), 1e-8));
    return dot(falta, falta);
}

[numthreads(8, 8, 1)]
void visto(uint3 id : SV_DispatchThreadID)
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
    float4 anda[3] = {(float4)0, (float4)0, (float4)0};
    float peso = 0;
    float altura = dot(aqui, cima.xyz);
    for (uint i = 0; i < corpos; i++)
    {
        Corpo c = corpo[i];
        if (altura < c.chao + CHAO || distance(aqui, c.meio.xyz) > c.meio.w)
            continue;
        for (uint n = c.primeiro; n < c.primeiro + c.quantos; n++)
        {
            Osso o = ossos[n];
            float falta = longe_de(aqui, o);
            if (falta > o.de.w * o.de.w)
                continue;
            // O mais perto manda; entre dois, a pele passa de um para o outro.
            float vale = falta + 1e-4;
            vale = 1 / (vale * vale);
            for (uint l = 0; l < 3; l++)
                anda[l] += o.antes[l] * vale;
            peso += vale;
        }
    }
    if (peso > 0)
        la = float3(dot(anda[0], a), dot(anda[1], a), dot(anda[2], a)) / peso;
    float2 veio = uv;
    if (la.z < -1e-3)
        veio = float2(la.x / -la.z / lente.x, -(la.y / -la.z) / lente.y) * 0.5 + 0.5;
    movimento[p] = veio - uv;
}
