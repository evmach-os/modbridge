// Reconstrói a imagem do outro olho com a do olho principal e a profundidade.
//
// Os dois olhos olham em paralelo, então cada ponto só anda na horizontal: `passo / distância`, em pontos do mapa.
//   1. limpar:   apaga o mapa;
//   2. espalhar: leva cada ponto da profundidade para o lugar dele no outro olho; onde caem dois, vale o mais perto;
//   3. ps_fundo: o fundo sem a mão: o que se vê agora e, no resto, o que já se viu ali;
//   4. juntar e encher: o mesmo fundo borrado, sem buracos;
//   5. ps:       pinta. Onde nada caiu (o olho principal não vê ali), vale o fundo.
//
// Os .cso ao lado são este arquivo compilado. Depois de mudar (fxc do Windows SDK, nesta pasta):
//   fxc /nologo /O3 /Qstrip_debug /T cs_5_1 /E limpar /Fo olho_limpar.cso olho.hlsl
//   fxc /nologo /O3 /Qstrip_debug /T cs_5_1 /E espalhar /Fo olho_espalhar.cso olho.hlsl
//   fxc /nologo /O3 /Qstrip_debug /T vs_5_1 /E vs /Fo olho_vs.cso olho.hlsl
//   fxc /nologo /O3 /Qstrip_debug /T ps_5_1 /E ps /Fo olho_ps.cso olho.hlsl
//   fxc /nologo /O3 /Qstrip_debug /T ps_5_1 /E ps_fundo /Fo olho_fundo.cso olho.hlsl
//   fxc /nologo /O3 /Qstrip_debug /T cs_5_1 /E juntar /Fo olho_juntar.cso olho.hlsl
//   fxc /nologo /O3 /Qstrip_debug /T cs_5_1 /E encher /Fo olho_encher.cso olho.hlsl

#define RS "DescriptorTable(SRV(t0, numDescriptors=4), UAV(u0, numDescriptors=3))," \
           "RootConstants(num32BitConstants=33, b0)," \
           "StaticSampler(s0, filter=FILTER_MIN_MAG_LINEAR_MIP_POINT, addressU=TEXTURE_ADDRESS_CLAMP," \
           "addressV=TEXTURE_ADDRESS_CLAMP)"

Texture2D<float4> cor : register(t0);
Texture2D<float> profundidade : register(t1);
// Um sobre a distância, em 1/metros, como os bits do número: entre positivos, a ordem é a mesma. Zero = buraco.
RWTexture2D<uint> mapa : register(u0);
// O mesmo sem o que está ao alcance do braço: por baixo da mão também há fundo.
RWTexture2D<uint> mapa_fundo : register(u1);
// O fundo deste olho, sem a mão: a cor e 1/metros, com zero onde ninguém sabe. Negativo = duvidoso: visto rente à mão, onde
// partes translúcidas dela não têm profundidade e parecem fundo. O segundo número é há quantos segundos não é visto.
// Antes do passo 3, o da imagem anterior.
Texture2D<float4> fundo_cor : register(t2);
Texture2D<float2> fundo_inverso : register(t3);
// O fundo borrado e sem buracos, em níveis: cada um tem metade do tamanho do anterior. Depois, igual, a mudança de brilho.
RWStructuredBuffer<float4> borrado : register(u2);
SamplerState filtro : register(s0);

cbuffer Vista : register(b0)
{
    uint2 origem;  // a parte usada da profundidade
    int2 tamanho;  // e do mapa
    float2 mundo;  // profundidade -> 1/metros: x * p + y
    float passo;   // quanto anda um ponto a 1 m, em pontos do mapa
    float limite;  // daqui para perto é a mão de quem joga, com projeção própria (2 = não há)
    float2 mao;    // o mesmo que `mundo`, para ela
    float braco;   // 1/metros: daqui para perto pode ser a mão, com ou sem projeção própria. Ver `meu`
    uint nivel;    // do fundo borrado
    int2 chapa;    // tamanho do fundo guardado
    float lembra;  // 1 = há fundo guardado
    float passou;  // segundos desde a imagem anterior
    float4 lente;    // tangentes: esquerda, cima, e quanto anda pela imagem inteira
    float4 antes[3]; // dos eixos deste olho para os dele na imagem anterior
    uint marcada;    // 1 = o último bit da profundidade diz se é um personagem
};

static const float NADA = 1e-6; // o céu: longe, mas não é buraco
static const float PERTO = 8;   // 1/m: mais perto que isto os olhos não juntam as imagens
static const float RENTE = 1 / 0.9; // 1/m: daqui para perto, a borda da imagem corta o que o outro olho ainda vê
static const int BUSCA = 520;   // maior buraco, em pontos do mapa
// Todo laço tem um limite escrito aqui: um que não acaba trava a placa, e no headset seria tela preta.
static const float SOME = 0.04;  // parte da imagem em que some o que está perto e sai dela
static const float VELHO = 30;  // segundos sem ver um lugar até esquecer dele, nos últimos 10 aos poucos
static const uint NIVEIS = 14;  // do fundo borrado: imagens de até 32 mil pontos

float inverso(int2 p)
{
    p = clamp(p, 0, tamanho - 1);
    float d = profundidade.Load(int3(p + origem, 0));
    float2 conta = d > limite ? mao : mundo;
    float v = clamp(conta.x * d + conta.y, NADA, PERTO);
    return marcada ? asfloat((asuint(v) & ~1u) | (asuint(d) & 1)) : v;
}

// É o corpo de alguém, ao alcance do braço? O jogo que marca os personagens sabe; nos outros, vale só a distância. A marca pode
// pegar também um brilho no chão, e não pegar a arma: por isso a distância vale sempre. Ela vai
// no último bit de cada valor: não muda a ordem nem a distância.
bool meu(float v)
{
    return v >= braco && (marcada == 0 || (asuint(v) & 1));
}

// O que está na frente ganha um ponto a mais em volta: a borda da imagem, já misturada com o fundo, vai junto com ele.
float com_borda(int2 p)
{
    float v = 0;
    [unroll] for (int y = -1; y <= 1; y++)
        [unroll] for (int x = -1; x <= 1; x++)
            v = max(v, inverso(p + int2(x, y)));
    return v;
}

[RootSignature(RS)]
[numthreads(8, 8, 1)]
void limpar(int3 id : SV_DispatchThreadID)
{
    if (all(id.xy < tamanho))
        mapa[id.xy] = mapa_fundo[id.xy] = 0;
}

void por(int x, int y, float v, float de)
{
    if (x >= 0 && x < tamanho.x)
    {
        v = asfloat((asuint(v) & ~1u) | (asuint(de) & 1));
        InterlockedMax(mapa[int2(x, y)], asuint(v));
        if (!meu(v))
            InterlockedMax(mapa_fundo[int2(x, y)], asuint(v));
    }
}

[RootSignature(RS)]
[numthreads(8, 8, 1)]
void espalhar(int3 id : SV_DispatchThreadID)
{
    if (any(id.xy >= tamanho))
        return;
    float v0 = com_borda(id.xy);
    float v1 = com_borda(id.xy + int2(1, 0));
    float a = id.x - passo * v0;
    float b = id.x + 1 - passo * v1;
    por((int)round(a), id.y, v0, v0);
    // Vizinhos da mesma superfície cobrem tudo o que fica entre eles.
    if (b > a && b - a < 2.5)
        [unroll] for (int i = 0; i < 3; i++)
        {
            int x = (int)ceil(a) + i;
            if (x < b)
                por(x, id.y, lerp(v0, v1, (x - a) / (b - a)), x - a < b - x ? v0 : v1);
        }
}

struct Ponto
{
    float4 posicao : SV_Position;
    float2 uv : TEXCOORD0;
};

[RootSignature(RS)]
Ponto vs(uint i : SV_VertexID)
{
    Ponto p;
    p.uv = float2((i << 1) & 2, i & 2);
    p.posicao = float4(p.uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return p;
}

float ler(int2 p)
{
    return asfloat(mapa[clamp(p, 0, tamanho - 1)]);
}

bool juntos(float a, float b)
{
    return abs(a - b) * abs(passo) < 1.5;
}

float3 pintar(float x, float v)
{
    return cor.SampleLevel(filtro, float2((x + 0.5) / tamanho.x, v), 0).rgb;
}

// Continua o fundo dentro do buraco, espelhado a partir da borda: não repete a mesma cor em riscos.
float3 continuar(float x, int linha, float v, int borda, float fundo, float sentido)
{
    float longe = abs(x - borda);
    float inicio = borda + passo * fundo + sentido;
    float ida = longe;
    // Só espelha o que também é fundo.
    [loop] for (int k = 0; k < 4; k++)
    {
        float s = inicio + sentido * ida;
        if (s >= 0 && s < tamanho.x && juntos(inverso(int2(round(s), linha)), fundo))
            break;
        ida = k == 3 ? 0 : ida * 0.5;
    }
    float s = inicio + sentido * ida;
    // Cada linha tem a sua borda: longe dela, misturar as vizinhas evita riscos.
    float macio = min(longe * 0.12, 7);
    float3 c = pintar(s, v) * 2;
    [unroll] for (int m = 1; m <= 3; m++)
    {
        float de_lado = sentido * macio * 0.5 * m;
        c += (pintar(s + de_lado, v - m * macio / tamanho.y) + pintar(s + de_lado, v + m * macio / tamanho.y)) * (1 - 0.25 * m);
    }
    return c / 5;
}

float ler_fundo(int2 p)
{
    return asfloat(mapa_fundo[clamp(p, 0, tamanho - 1)]);
}

struct Chapa
{
    float4 cor : SV_Target0;
    float2 inverso : SV_Target1;
};

// Há algo ao alcance do braço em volta deste ponto da imagem?
bool rente(float x, int linha)
{
    // Com a marca sabemos onde o corpo acaba: só a beira dele, borrada pelo movimento, é duvidosa.
    float raio = max(tamanho.x / (marcada ? 90.0 : 18.0), 3);
    bool perto = false;
    [unroll] for (int i = 0; i < 8; i++)
    {
        float2 lado;
        sincos(i * 0.785398, lado.y, lado.x);
        [unroll] for (int k = 1; k <= 4; k++)
            perto = perto || meu(inverso((int2)round(float2(x, linha) + lado * raio * k / 4)));
    }
    return perto;
}

// O fundo guardado, sem misturar com o que ninguém sabe.
bool lembrar(float2 q, out float3 c)
{
    float2 p = q * chapa - 0.5;
    int2 canto = (int2)floor(p);
    float2 f = p - canto;
    float4 soma = 0;
    [unroll] for (int i = 0; i < 4; i++)
    {
        int2 o = int2(i & 1, i >> 1), a = clamp(canto + o, 0, chapa - 1);
        float v = fundo_inverso.Load(int3(a, 0)).x;
        float2 peso = o ? f : 1 - f;
        if (v != 0)
            soma += float4(fundo_cor.Load(int3(a, 0)).rgb, 1) * (peso.x * peso.y + 1e-4);
    }
    c = soma.rgb / max(soma.a, 1e-6);
    return soma.a > 0.3;
}

[RootSignature(RS)]
Chapa ps_fundo(Ponto p)
{
    Chapa r;
    r.cor = 0;
    r.inverso = 0;
    float x = p.uv.x * tamanho.x - 0.5;
    int linha = min((int)(p.uv.y * tamanho.y), tamanho.y - 1);
    int perto = clamp((int)round(x), 0, tamanho.x - 1);
    float v = ler_fundo(int2(perto, linha));
    if (v == 0)
    {
        // Uma fresta na mesma superfície.
        float a = ler_fundo(int2(perto - 1, linha)), b = ler_fundo(int2(perto + 1, linha));
        if (a > 0 && b > 0 && juntos(a, b))
            v = (a + b) / 2;
    }
    // Perto e sem marca: cenário, ou a arma, que o jogo não marca.
    bool solta = marcada && v >= braco;
    if (v > 0)
    {
        r.cor = float4(pintar(x + passo * v, p.uv.y), 1);
        r.inverso.x = v;
        if (rente(x + passo * v, linha))
            r.inverso.x = -v;
        else if (!solta)
            return r;
    }
    if (lembra == 0)
        return r;
    // O que estava aqui antes: acha a distância que, levada para a imagem anterior, dá nela mesma.
    float2 t = lente.xy + p.uv * lente.zw;
    float w = v > 0 ? v : 0.25, guardado = 0, idade = 0;
    float2 q = 0;
    bool achou = false;
    [loop] for (int i = 0; i < 6 && !(achou && i > 1); i++)
    {
        float4 d = float4(t, -1, w);
        float3 a = float3(dot(antes[0], d), dot(antes[1], d), dot(antes[2], d));
        q = (a.xy / max(-a.z, 0.1) - lente.xy) / lente.zw;
        if (a.z > -0.1 || any(q < 0) || any(q >= 1))
            return r;
        float2 la = fundo_inverso.Load(int3((int2)(q * chapa), 0));
        guardado = la.x;
        idade = la.y + passou;
        if (guardado == 0 || idade > VELHO)
            return r;
        float novo = abs(guardado) * -a.z;
        achou = juntos(novo, w);
        w = novo;
    }
    // O duvidoso de antes não vale mais que o de agora. E, à vista, só vale se ainda está na mesma distância.
    // Menos atrás do que está solto: se ali já se viu algo mais longe, é a arma que passou na frente, e o fundo continua lá.
    bool na_frente = solta && guardado > 0 && w < v && !juntos(v, w);
    if (!achou || (v > 0 && !na_frente && (guardado < 0 || r.inverso.x > 0 || !juntos(v, w))))
        return r;
    // O olho principal vê através dele: não está mais lá.
    float de = x + passo * w;
    if (de >= 0 && de < tamanho.x)
    {
        float visto = inverso(int2(round(de), linha));
        if (visto < w && !juntos(visto, w))
            return r;
    }
    float3 c;
    if (!lembrar(q, c))
        return r;
    r.cor = float4(c, 1);
    r.inverso = float2((marcada ? w : min(w, braco)) * sign(guardado), idade);
    return r;
}

int2 lado_do(uint n)
{
    return max((chapa + (1 << (n + 1)) - 1) >> (n + 1), 1);
}

uint comeco(uint n)
{
    uint soma = 0;
    [loop] for (uint i = 0; i < NIVEIS && i < n; i++)
    {
        int2 l = lado_do(i);
        soma += l.x * l.y;
    }
    return soma;
}

float4 no_nivel(uint inicio, int2 lado, int2 p)
{
    p = clamp(p, 0, lado - 1);
    return borrado[inicio + p.y * lado.x + p.x];
}

// São três partes: a cor; quanto dela é guardada, e não de agora; e o brilho de agora e o de antes, medidos rente à mão.
uint uma_parte()
{
    uint quantos, tamanho_de_um;
    borrado.GetDimensions(quantos, tamanho_de_um);
    return quantos / 3;
}

float4 borrar(uint n, float2 uv, uint parte)
{
    uint inicio = comeco(n) + parte;
    int2 lado = lado_do(n);
    float2 p = uv * lado - 0.5;
    int2 c = (int2)floor(p);
    float2 f = p - c;
    return lerp(lerp(no_nivel(inicio, lado, c), no_nivel(inicio, lado, c + int2(1, 0)), f.x),
                lerp(no_nivel(inicio, lado, c + int2(0, 1)), no_nivel(inicio, lado, c + int2(1, 1)), f.x), f.y);
}

// O mesmo lugar, guardado e agora. Diferença demais não é brilho: é outra coisa na frente.
float4 mudou(int2 p, float3 antes_era, float2 guardado)
{
    float4 r = 0;
    [branch] if (guardado.x > 0 && guardado.y > 0)
    {
        float2 uv = (p + 0.5) / chapa;
        float x = uv.x * tamanho.x - 0.5;
        float v = ler_fundo(int2(round(x), uv.y * tamanho.y));
        [branch] if (v > 0)
        {
            static const float3 LUZ = float3(0.3, 0.59, 0.11);
            // Os dois, e não a razão: a razão entre as médias não liga para um desenho um pouco fora do lugar.
            float agora = dot(pintar(x + passo * v, uv.y), LUZ) + 0.02, era = dot(antes_era, LUZ) + 0.02;
            if (agora > era * 0.4 && agora < era * 2.5)
                r = float4(agora, era, 0, 1);
        }
    }
    return r;
}

[RootSignature(RS)]
[numthreads(8, 8, 1)]
void juntar(int3 id : SV_DispatchThreadID)
{
    int2 lado = lado_do(nivel);
    if (any(id.xy >= lado))
        return;
    // `?:` faz os dois lados: sem o `max`, o nível zero viraria um laço de quatro bilhões de voltas.
    uint anterior = max(nivel, 1) - 1;
    int2 fino = nivel == 0 ? chapa : lado_do(anterior);
    uint inicio = comeco(anterior), parte = uma_parte();
    float4 soma = 0, velha = 0, brilho = 0;
    [unroll] for (int i = 0; i < 4; i++)
    {
        int2 p = id.xy * 2 + int2(i & 1, i >> 1);
        if (any(p >= fino))
            continue;
        float4 c, o, m;
        [branch] if (nivel == 0)
        {
            float2 v = fundo_inverso.Load(int3(p, 0));
            // Quase nenhum peso para o duvidoso e para o guardado, que pode ter outro brilho: o clarão de um golpe já passou.
            c = float4(fundo_cor.Load(int3(p, 0)).rgb, v.x > 0 && v.y <= 0 ? 1 : v.x != 0 ? 0.004 : 0);
            o = float4(v.y > 0, 0, 0, c.a);
            m = mudou(p, c.rgb, v);
        }
        else
        {
            uint onde = inicio + p.y * fino.x + p.x;
            c = borrado[onde];
            o = borrado[onde + parte];
            m = borrado[onde + 2 * parte];
        }
        soma += float4(c.rgb * c.a, c.a);
        velha += float4(o.rgb * o.a, o.a);
        brilho += float4(m.rgb * m.a, m.a);
    }
    uint aqui = comeco(nivel) + id.y * lado.x + id.x;
    borrado[aqui] = float4(soma.rgb / max(soma.a, 1e-5), min(soma.a, 1));
    borrado[aqui + parte] = float4(velha.rgb / max(velha.a, 1e-5), min(velha.a, 1));
    borrado[aqui + 2 * parte] = float4(brilho.rgb / max(brilho.a, 1e-5), min(brilho.a, 1));
}

void encher_parte(int2 id, int2 lado, uint parte)
{
    uint onde = comeco(nivel) + id.y * lado.x + id.x + parte;
    float4 c = borrado[onde];
    if (c.a >= 1)
        return;
    float4 maior = borrar(nivel + 1, (id + 0.5) / lado, parte);
    if (maior.a > 0)
        borrado[onde] = float4(lerp(maior.rgb / maior.a, c.rgb, c.a), 1);
}

[RootSignature(RS)]
[numthreads(8, 8, 1)]
void encher(int3 id : SV_DispatchThreadID)
{
    int2 lado = lado_do(nivel);
    if (any(id.xy >= lado))
        return;
    encher_parte(id.xy, lado, 0);
    encher_parte(id.xy, lado, uma_parte());
    encher_parte(id.xy, lado, 2 * uma_parte());
}

// Quanto o que está na borda do buraco é uma superfície grande, de 0 a 1. Uma coisa comprida e fina não é.
float superficie(int borda, int linha, float v, float sentido, float vao)
{
    static const float2 pontos[10] = { float2(0.3, -1.5), float2(0.3, 1.5), float2(1, -1.2), float2(1, 1.2), float2(0.5, 0),
                                       float2(1.2, 0), float2(2, 0), float2(2, -1), float2(2, 1), float2(0.3, 0) };
    float inicio = borda + passo * v + sentido, tamanho_do_vao = max(vao, tamanho.x / 24.0);
    float soma = 0;
    [unroll] for (int i = 0; i < 10; i++)
        soma += inverso((int2)round(float2(inicio, linha) + pontos[i] * float2(sentido, 1) * tamanho_do_vao)) > v * 0.4;
    return saturate((soma / 10 - 0.65) * 5);
}

// O fundo neste lugar, ao lado de algo que está em `atras`. `false` = não há nenhum: tudo está ao alcance do braço.
bool fundo_em(float2 uv, float atras, out float3 fundo)
{
    bool ha = true;
    fundo = 0;
    // O duvidoso não: o fundo borrado, que quase só usa o limpo, erra menos que uma cópia de um pedaço da arma.
    float2 la = fundo_inverso.Load(int3((int2)(uv * chapa), 0));
    float sabe = saturate((VELHO - la.y) / 10);
    if (!(la.x > 0 && (meu(atras) || la.x < atras * 1.3 + 0.05) && lembrar(uv, fundo)))
        sabe = 0;
    // Alguns níveis acima: o brilho de um lugar, e não o de cada grão do chão.
    float4 brilho = borrar(4, uv, 2 * uma_parte());
    float mudanca = brilho.g > 0 ? brilho.r / brilho.g : 1;
    if (la.y > 0)
        fundo *= mudanca;
    if (sabe < 1)
    {
        float4 longe = borrar(0, uv, 0);
        float velha = saturate(borrar(0, uv, uma_parte()).r);
        ha = longe.a > 0;
        fundo = lerp(longe.rgb / max(longe.a, 1e-5) * lerp(1, mudanca, velha), fundo, sabe);
    }
    return ha;
}

// O que sai pela borda da imagem do olho principal, perto demais para a lente cobrir: ninguém sabe como continua. Uma superfície
// grande some no escuro, e um braço some no fundo. Com a marca, o que não é corpo é cenário, e vale o que se sabe dele.
float3 fora_da_imagem(float2 uv, int borda, int linha, float v, float sentido)
{
    float3 fundo;
    bool ha = fundo_em(uv, v, fundo);
    return ha ? fundo * (marcada ? 1 : 1 - superficie(borda, linha, v, sentido, tamanho.x / 10.0)) : 0;
}

float4 ps(Ponto p) : SV_Target
{
    float x = p.uv.x * tamanho.x - 0.5;
    int linha = min((int)(p.uv.y * tamanho.y), tamanho.y - 1);
    int perto = clamp((int)round(x), 0, tamanho.x - 1);
    float v = ler(int2(perto, linha));
    if (v > 0)
    {
        // Entre dois pontos da mesma superfície, o valor do meio: sem degraus.
        int lado = x > perto ? 1 : -1;
        float w = ler(int2(perto + lado, linha));
        if (w > 0 && juntos(v, w))
            v = lerp(v, w, abs(x - perto));
        float s = x + passo * v;
        float3 c = pintar(s, p.uv.y);
        // O que está perto some aos poucos antes da borda, em vez de acabar num corte.
        float falta = min(s, tamanho.x - 1 - s) / (tamanho.x * SOME);
        if (v >= RENTE && falta < 1 && (s < tamanho.x / 2) == (passo < 0))
            c = lerp(fora_da_imagem(p.uv, perto, linha, v, passo < 0 ? 1 : -1), c, smoothstep(0, 1, falta));
        return float4(c, 1);
    }

    float esquerda = 0, direita = 0;
    int e = perto, d = perto;
    [loop] for (int i = 0; i < BUSCA && esquerda == 0 && e > 0; i++)
        esquerda = ler(int2(--e, linha));
    [loop] for (int j = 0; j < BUSCA && direita == 0 && d < tamanho.x - 1; j++)
        direita = ler(int2(++d, linha));
    if (esquerda == 0 && direita == 0)
        return float4(pintar(x, p.uv.y), 1);
    if (esquerda > 0 && direita > 0 && d - e <= 3 && juntos(esquerda, direita))
    {
        v = lerp(esquerda, direita, (x - e) / (d - e));
        return float4(pintar(x + passo * v, p.uv.y), 1);
    }

    bool pela_esquerda = direita == 0 || (esquerda > 0 && esquerda <= direita);
    float atras = pela_esquerda ? esquerda : direita;
    int borda = pela_esquerda ? e : d;
    float sentido = pela_esquerda ? -1 : 1;

    // Ao lado do que está longe vale o fundo. Ao lado do que está ao alcance do braço, depende: uma superfície grande (o teto
    // de um carro) continua, e um braço não.
    float continua = 0;
    float inicio = borda + passo * atras;
    bool cortado = (esquerda == 0 && inicio < 2) || (direita == 0 && inicio > tamanho.x - 3);
    if (atras >= RENTE && cortado)
        return float4(fora_da_imagem(p.uv, borda, linha, atras, sentido), 1);
    if (meu(atras))
        continua = (d - e < tamanho.x / 24.0 && esquerda > 0 && direita > 0) ? 1
                 : marcada ? 0 : superficie(borda, linha, atras, sentido, d - e);
    float3 fundo = 0;
    if (continua < 1)
    {
        if (!fundo_em(p.uv, atras, fundo))
            continua = 1;
    }
    if (continua <= 0)
        return float4(fundo, 1);

    // Fundo dos dois lados de algo fino: um passa para o outro aos poucos.
    float3 c;
    if (esquerda > 0 && direita > 0 && juntos(esquerda, direita))
        c = lerp(continuar(x, linha, p.uv.y, e, esquerda, -1), continuar(x, linha, p.uv.y, d, direita, 1),
                 smoothstep(e, d, x));
    else
        c = continuar(x, linha, p.uv.y, borda, atras, sentido);
    return float4(lerp(fundo, c, continua), 1);
}
