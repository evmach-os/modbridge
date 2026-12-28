// Leva uma imagem do jogo para outro instante: o olho onde ele está agora, e o que se mexe um pouco mais adiante.
//
// Para cada ponto da imagem nova, procura o ponto da antiga que cai ali. O movimento de cada um tem duas partes:
//   - a do olho, que sai da profundidade e das posições de verdade: nada é adivinhado, nem quando a cabeça inverte;
//   - a do resto (personagens, andar com o controle), que é o vetor de movimento do jogo menos o que a cabeça explica.
// Só a segunda é continuada para a frente, ou levada para trás. Girar é com o runtime do headset; `gira` serve a quem precisa da
// imagem vista de outra direção.
//
// Os .cso ao lado são este arquivo compilado. Depois de mudar (fxc do Windows SDK, nesta pasta):
//   fxc /nologo /O3 /Qstrip_debug /T vs_5_1 /E vs /Fo adiante_vs.cso adiante.hlsl
//   fxc /nologo /O3 /Qstrip_debug /T ps_5_1 /E ps /Fo adiante_ps.cso adiante.hlsl
//   fxc /nologo /O3 /Qstrip_debug /T cs_5_1 /E cs /Fo adiante_cs.cso adiante.hlsl

#define RS "DescriptorTable(SRV(t0, numDescriptors=3), UAV(u0, numDescriptors=2))," \
           "RootConstants(num32BitConstants=56, b0)," \
           "StaticSampler(s0, filter=FILTER_MIN_MAG_LINEAR_MIP_POINT, addressU=TEXTURE_ADDRESS_CLAMP," \
           "addressV=TEXTURE_ADDRESS_CLAMP)"

Texture2D<float4> cor : register(t0);
Texture2D<float> profundidade : register(t1);
Texture2D<float2> movimento : register(t2);
SamplerState filtro : register(s0);

// Constants, em ahead.rs.
cbuffer Vista : register(b0)
{
    float4 janela;   // a parte da imagem deste olho: canto e tamanho, de 0 a 1
    float4 lente;    // tangentes: esquerda, cima, e quanto anda pela janela inteira
    float3 agora;    // quanto o olho andou desde a imagem, nos eixos dela, em metros
    float adiante;   // quanto continuar o movimento do resto: 1 = o intervalo entre as duas últimas imagens
    float4 antes[3]; // dos eixos desta imagem para os da anterior, pela cabeça
    float2 mundo;    // profundidade -> 1/metros: x * p + y
    float2 mao;      // o mesmo, para a mão de quem joga
    float limite;    // daqui para perto é ela (2 = não há)
    float mexe;      // 1 = há vetores de movimento
    float2 escala;   // vetor -> parte da janela, desta imagem para a anterior
    float4 fundo;    // a parte da profundidade deste olho, em pontos: canto e tamanho
    float4 vetores;  // e a dos vetores
    float4 saida;    // e a da imagem nova
    float4 gira[3];  // dos eixos desta imagem para os da nova
};

static const float NADA = 1e-6;
static const float PERTO = 8;
static const float BRACO = 1.1;        // 1/m: daqui para perto pode ser a mão de quem joga
static const float MAIOR_PASSO = 0.06; // e o mais que ela anda para a frente, em tangentes: 3 m/s a 120 Hz
static const float LONGE_DEMAIS = 0.35; // um vetor maior que isto, em tangentes, é corte de cena ou lixo

struct Ponto
{
    float4 posicao : SV_Position;
    float2 uv : TEXCOORD0;
};

struct Saida
{
    float4 cor : SV_Target0;
    float inverso : SV_Target1; // 1/metros, para quem reconstrói o outro olho
};

[RootSignature(RS)]
Ponto vs(uint i : SV_VertexID)
{
    Ponto p;
    p.uv = float2((i << 1) & 2, i & 2);
    p.posicao = float4(p.uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return p;
}

int2 celula(float2 q)
{
    return (int2)clamp(q * fundo.zw, 0, fundo.zw - 1);
}

float inverso(int2 p)
{
    p = clamp(p, 0, (int2)fundo.zw - 1);
    float d = profundidade.Load(int3(p + (int2)fundo.xy, 0));
    float2 conta = d > limite ? mao : mundo;
    return clamp(conta.x * d + conta.y, NADA, PERTO);
}

// Onde o ponto `q` da imagem antiga aparece na nova. O que está na frente leva junto a borda, já misturada com o fundo.
float2 destino(float2 q, out float w)
{
    static const int2 vizinhos[5] = { int2(0, 0), int2(1, 0), int2(-1, 0), int2(0, 1), int2(0, -1) };
    int2 c = celula(q), melhor = c;
    w = 0;
    [unroll] for (int i = 0; i < 5; i++)
    {
        float v = inverso(c + vizinhos[i]);
        if (v > w)
        {
            w = v;
            melhor = c + vizinhos[i];
        }
    }
    float2 t = lente.xy + q * lente.zw;
    float2 novo = (t - agora.xy * w) / max(1 + agora.z * w, 0.2);
    if (mexe > 0 && adiante != 0)
    {
        float2 onde = clamp((melhor + 0.5) / fundo.zw * vetores.zw, 0, vetores.zw - 1);
        float2 v = movimento.Load(int3((int2)(vetores.xy + onde), 0)) * escala;
        // Onde este ponto estaria na imagem anterior se só a cabeça tivesse se mexido, e onde estava de verdade.
        float4 p = float4(t, -1, w);
        float3 a = float3(dot(antes[0], p), dot(antes[1], p), dot(antes[2], p));
        float2 resto = a.xy / max(-a.z, 0.2) - (t + v * lente.zw);
        if (all(abs(resto) < LONGE_DEMAIS))
        {
            float2 anda = resto * adiante;
            // Um braço dobra enquanto anda: muito para a frente, cada pedaço iria para um lado.
            if (w > BRACO)
                anda *= min(1, MAIOR_PASSO / max(length(anda), 1e-4));
            novo += anda;
        }
    }
    float3 para = float3(novo, -1);
    para = float3(dot(gira[0].xyz, para), dot(gira[1].xyz, para), dot(gira[2].xyz, para));
    novo = para.xy / max(-para.z, 0.2);
    return (novo - lente.xy) / lente.zw;
}

// Procura, a partir de `s`, o ponto que vai parar em `q`. Devolve o erro, em pontos da profundidade.
float procurar(float2 q, inout float2 s, out float w)
{
    float erro = 1e9;
    w = 0;
    [loop] for (int i = 0; i < 5 && erro > 0.05; i++)
    {
        float2 falta = q - destino(s, w);
        erro = length(falta * fundo.zw);
        if (erro > 0.05)
            s += falta;
    }
    return erro;
}

// Interpolação cúbica (Catmull-Rom) em 9 leituras: a imagem não perde nitidez ao andar meio ponto.
float4 pintar(float2 q)
{
    float2 tamanho;
    cor.GetDimensions(tamanho.x, tamanho.y);
    // Nada da metade do outro olho.
    float2 menor = janela.xy * tamanho + 0.5, maior = (janela.xy + janela.zw) * tamanho - 0.5;
    float2 p = clamp((janela.xy + q * janela.zw) * tamanho, menor, maior);
    float2 meio = floor(p - 0.5) + 0.5, f = p - meio;
    float2 a = f * (-0.5 + f * (1 - 0.5 * f)), b = 1 + f * f * (-2.5 + 1.5 * f);
    float2 c = f * (0.5 + f * (2 - 1.5 * f)), d = f * f * (-0.5 + 0.5 * f);
    float2 bc = b + c;
    float2 pontos[3] = { meio - 1, meio + c / bc, meio + 2 };
    float2 pesos[3] = { a, bc, d };
    float4 soma = 0;
    [unroll] for (int y = 0; y < 3; y++)
        [unroll] for (int x = 0; x < 3; x++)
        {
            float2 onde = clamp(float2(pontos[x].x, pontos[y].y), menor, maior);
            soma += cor.SampleLevel(filtro, onde / tamanho, 0) * pesos[x].x * pesos[y].y;
        }
    return max(soma, 0);
}

Saida fazer(float2 q)
{
    float w, outro;
    float2 s = q;
    float erro = procurar(q, s, w);
    // O que está mais perto por aqui pode ter vindo para cima deste ponto.
    float2 passo = destino(q, outro) - q, maisPerto = q;
    float maior = outro, menor = outro;
    float2 ladoLonge = passo, ladoPerto = passo;
    float raio = clamp(length(passo * fundo.zw) + 3, 3, 24);
    [unroll] for (int i = 0; i < 8; i++)
    {
        float2 lado;
        sincos(i * 0.785398, lado.y, lado.x);
        float2 n = q + lado * raio / fundo.zw;
        float wn;
        float2 dn = destino(n, wn) - n;
        if (wn > maior) { maior = wn; maisPerto = n; ladoPerto = dn; }
        if (wn < menor) { menor = wn; ladoLonge = dn; }
    }
    [branch] if (maior > outro * 1.05 || erro > 1)
    {
        float2 s2 = q - ladoPerto;
        float w2, erro2 = procurar(q, s2, w2);
        if (erro2 < 1 && (erro > 1 || w2 > w))
        {
            s = s2;
            w = w2;
            erro = erro2;
        }
    }
    [branch] if (erro > 1)
    {
        // Ninguém cai aqui: é fundo que estava escondido. Continua o fundo do lado de lá.
        s = q - ladoLonge;
        float2 sentido = (ladoLonge - ladoPerto) * fundo.zw;
        sentido = length(sentido) > 0.01 ? normalize(sentido) / fundo.zw : 0;
        w = menor;
        [loop] for (int k = 0; k < 24 && inverso(celula(s)) > menor * 1.1 + 0.01; k++)
            s += sentido;
        s += sentido;
    }
    Saida r;
    r.cor = pintar(s);
    r.inverso = clamp(w / max(1 + agora.z * w, 0.2), NADA, PERTO);
    return r;
}

Saida ps(Ponto p)
{
    return fazer(p.uv);
}

RWTexture2D<float4> novaCor : register(u0);
RWTexture2D<float> novoInverso : register(u1);

// O mesmo na fila de cálculo, que não para o desenho do jogo.
[RootSignature(RS)]
[numthreads(8, 8, 1)]
void cs(uint2 p : SV_DispatchThreadID)
{
    if (any(p >= (uint2)saida.zw))
        return;
    Saida r = fazer((p + 0.5) / saida.zw);
    uint2 onde = p + (uint2)saida.xy;
    novaCor[onde] = r.cor;
    novoInverso[onde] = r.inverso;
}
