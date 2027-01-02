// Desenha a imagem do jogo na imagem do headset, convertendo a cor para sRGB linear.
// A saída é sempre linear: quem codifica em sRGB é o formato do alvo.
//
// Os .cso ao lado são este arquivo compilado. Depois de mudar (fxc do Windows SDK, nesta pasta):
//   fxc /nologo /O3 /Qstrip_debug /T vs_5_1 /E vs /Fo tela_vs.cso tela.hlsl
//   fxc /nologo /O3 /Qstrip_debug /T ps_5_1 /E ps /Fo tela_ps.cso tela.hlsl

#define RS "DescriptorTable(SRV(t0, numDescriptors=3))," \
           "RootConstants(num32BitConstants=63, b0)," \
           "StaticSampler(s0, filter=FILTER_MIN_MAG_LINEAR_MIP_POINT, addressU=TEXTURE_ADDRESS_CLAMP," \
           "addressV=TEXTURE_ADDRESS_CLAMP)"

Texture2D<float4> jogo : register(t0);
Texture2D<float4> camada : register(t1); // cor já multiplicada pelo alfa
Texture2D<float4> folha : register(t2);  // o que o ModBridge desenha para o mostrador, sem sair da camada; idem
SamplerState filtro : register(s0);

cbuffer Cor : register(b0)
{
    uint modo;    // InputColor, em color.rs
    float branco; // nits que viram o branco do headset
    float holograma; // 0 = relógio; 1 mais a hora, de 0 a 1 = holograma; 3 = a folha traz o próprio fundo
    uint dedo;       // onde a ponta do dedo está no mostrador, em 16 bits por eixo; 0 = longe
    // Over, em painter.rs. Direções em tangentes: x para a direita, y para cima.
    float4 lente; // esquerda, cima, e quanto anda por ponto
    float3 alvo;  // x, y, e se existe
    float vinheta;
    float3 ponta;
    float metade; // da camada: 0 = toda, 1 = a de cima, 2 = a de baixo
    float4 painel; // da direção para a camada: canto, e quanto anda por tangente. Zeros = sem camada
    float4 vidro;  // da luneta: x, y, metade da largura e zoom. Zoom 0 = sem luneta
    float3 mirado; // x, y, e quanto a ampliação aparece
    float achatado; // a altura do vidro pela largura
    float curva;    // quanto os lados do vidro descem. 0 = elipse
    float ponto;    // quanto a marca do tiro aparece
    float2 raiz;    // onde o pulso fica no mostrador: dali nasce o holograma
    float4 relogio[3];  // da direção para o mostrador do pulso. a: quanto ele aparece; b: 1 = os pedaços dele saem da tela; w: o que começa na esquerda, de 1 em diante, e 16 vezes os que ficam apagados, um por bit
    uint4 pedacos[4];   // dois por linha: de onde, na camada, e para onde, no mostrador; canto e tamanho em 8 bits
    float2 usado;       // do mostrador: até onde há algo, e quanto o pedaço da esquerda anda
    uint escondido;     // o que some da camada; canto e tamanho em 8 bits. 0 = nada
};

float4 em_oito(uint v)
{
    return float4(v & 255, v >> 8 & 255, v >> 16 & 255, v >> 24) / 255;
}

uint2 pedaco(uint i)
{
    uint4 par = pedacos[i >> 1];
    return i & 1 ? par.zw : par.xy;
}

bool dentro(float2 p, float4 r)
{
    return all(p >= r.xy) && all(p <= r.xy + r.zw);
}

struct Ponto
{
    float4 posicao : SV_Position;
    float2 uv : TEXCOORD0;
};

// O alfa e a cor da camada num ponto; zero fora da parte que vale.
float4 da_camada(float2 uv, float altura)
{
    float2 vale = metade == 0 ? float2(0, 1) : metade == 1 ? float2(0, 0.5) : float2(0.5, 1);
    float dentro = uv.x >= 0 && uv.x <= 1 && uv.y >= vale.x && uv.y <= vale.y;
    // Sem misturar com a primeira linha da outra metade.
    uv.y = clamp(uv.y, vale.x + 0.5 / altura, vale.y - 0.5 / altura);
    return camada.SampleLevel(filtro, uv, 0) * dentro;
}

[RootSignature(RS)]
Ponto vs(uint i : SV_VertexID)
{
    Ponto p;
    p.uv = float2((i << 1) & 2, i & 2);
    p.posicao = float4(p.uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return p;
}

float3 de_srgb(float3 c)
{
    return c <= 0.04045 ? c / 12.92 : pow(abs(c + 0.055) / 1.055, 2.4);
}

// SMPTE ST 2084 → nits.
float3 de_pq(float3 c)
{
    float3 p = pow(saturate(c), 1.0 / 78.84375);
    return 10000.0 * pow(max(p - 0.8359375, 0) / (18.8515625 - 18.6875 * p), 1.0 / 0.1593017578125);
}

static const float3x3 bt2020_para_709 = {
     1.660491, -0.587641, -0.072850,
    -0.124550,  1.132900, -0.008349,
    -0.018151, -0.100579,  1.118730,
};

// Até 80% do branco nada muda; daí em diante o brilho se acomoda sem estourar nem trocar a cor.
float3 acomodar(float3 c)
{
    c = max(c, 0);
    float m = max(c.r, max(c.g, c.b));
    if (m > 0.8)
        c *= (0.8 + 0.2 * (1 - exp((0.8 - m) / 0.2))) / m;
    return c;
}

// Um anel claro com contorno escuro, visível em qualquer fundo. `dentro` = 0 faz um disco.
float3 marcar(float3 c, float2 onde, float3 marca, float dentro, float fora)
{
    float d = distance(onde, marca.xy);
    float borda = 1.5 * abs(lente.z);
    float contorno = 0.004;
    float escuro = smoothstep(dentro - contorno - borda, dentro - contorno, d)
                 * (1 - smoothstep(fora + contorno, fora + contorno + borda, d));
    float claro = smoothstep(dentro - borda, dentro, d) * (1 - smoothstep(fora, fora + borda, d));
    return lerp(lerp(c, 0, escuro * marca.z), 0.8, claro * marca.z);
}

// Fora do painel, um fundo que chega à beira continua: o escurecido do celular cobre a vista toda, e não um retângulo.
// Só quando ele ocupa a beira inteira: um marcador, ou uma faixa encostada num canto dela, não vira um risco.
float4 alem_da_beira(float2 uv, float2 tamanho)
{
    float2 vale = metade == 0 ? float2(0, 1) : metade == 1 ? float2(0, 0.5) : float2(0.5, 1);
    float2 meio = 0.5 / tamanho;
    float2 de = float2(0, vale.x) + meio;
    float2 ate = float2(1, vale.y) - meio;
    float2 eixo = uv.x < 0 || uv.x > 1 ? float2(0, vale.y - vale.x) : float2(1, 0);
    float2 beira = clamp(uv, de, ate);
    float4 menor = float4(0, 0, 0, 2);
    [unroll] for (int i = 0; i < 4; i++)
    {
        float4 aqui = camada.SampleLevel(filtro, clamp(beira + eixo * (i - 1.5) * 0.06, de, ate), 0);
        if (aqui.a < menor.a)
            menor = aqui;
    }
    float2 inteira = ate - de;
    [unroll] for (int k = 0; k < 8; k++)
    {
        float2 ali = eixo.x > 0 ? float2(de.x + inteira.x * (k + 0.5) / 8, beira.y) : float2(beira.x, de.y + inteira.y * (k + 0.5) / 8);
        if (camada.SampleLevel(filtro, ali, 0).a < 0.004)
            menor = 0;
    }
    return float4(pow(abs(menor.rgb), 1 / 2.2), menor.a);
}

// Num painel a camada tem mais pontos que a imagem do olho: quatro amostras por ponto, para letra fina não sumir. Ponto a
// ponto, uma só: mais do que isso borra. A cor sai na escala em que foi gravada.
float4 ler_camada(float2 onde)
{
    float2 tamanho;
    camada.GetDimensions(tamanho.x, tamanho.y);
    float2 centro = painel.xy + onde * painel.zw;
    float cima = metade == 2 ? 0.5 : 0;
    float baixo = metade == 1 ? 0.5 : 1;
    float4 soma = 0;
    [branch] if (centro.x < 0 || centro.x > 1 || centro.y < cima || centro.y > baixo)
    {
        soma = alem_da_beira(centro, tamanho);
    }
    else
    {
        float2 passo = abs(lente.zw * painel.zw) * tamanho;
        float abre = max(passo.x, passo.y) > 1.05 ? 0.5 : 0;
        [unroll] for (int i = 0; i < 4; i++)
        {
            float2 canto = (float2(i & 1, i >> 1) - 0.5) * abre;
            float4 aqui = da_camada(centro + canto * lente.zw * painel.zw, tamanho.y);
            soma += float4(pow(abs(aqui.rgb), 1 / 2.2), aqui.a) / 4;
        }
    }
    return soma;
}

// Mistura como os jogos fazem, na escala em que o olho vê: em luz linear, letra meio transparente some num fundo claro.
float3 cobrir(float3 c, float4 cima)
{
    return pow(saturate(pow(abs(c), 1 / 2.2) * (1 - cima.a) + cima.rgb), 2.2);
}

// Escurece só em volta das letras e dos traços, para eles aparecerem em qualquer fundo.
float sombra(float2 onde, float aqui)
{
    float a = 0;
    float2 tamanho;
    camada.GetDimensions(tamanho.x, tamanho.y);
    [unroll] for (int i = 0; i < 8; i++)
    {
        float2 lado;
        sincos(i * 0.785398, lado.y, lado.x);
        float2 uv = painel.xy + (onde + lado * (i & 1 ? 0.0012 : 0.0026)) * painel.zw;
        a += da_camada(uv, tamanho.y).a / 8;
    }
    return saturate(2 * (a - aqui));
}

// Cinco amostras no lugar de uma: ampliada, a imagem fica mais nítida que com a média simples dos vizinhos.
float3 ler_ampliado(float2 uv)
{
    float2 tamanho;
    jogo.GetDimensions(tamanho.x, tamanho.y);
    float2 ponto = uv * tamanho;
    float2 meio = floor(ponto - 0.5) + 0.5;
    float2 f = ponto - meio;
    float2 w0 = f * (-0.5 + f * (1 - 0.5 * f));
    float2 w1 = 1 + f * f * (-2.5 + 1.5 * f);
    float2 w2 = f * (0.5 + f * (2 - 1.5 * f));
    float2 w3 = f * f * (-0.5 + 0.5 * f);
    float2 w12 = w1 + w2;
    float2 a = (meio - 1) / tamanho, b = (meio + w2 / w12) / tamanho, d = (meio + 2) / tamanho;
    float4 soma = float4(jogo.SampleLevel(filtro, b, 0).rgb, 1) * w12.x * w12.y;
    soma += float4(jogo.SampleLevel(filtro, float2(b.x, a.y), 0).rgb, 1) * w12.x * w0.y;
    soma += float4(jogo.SampleLevel(filtro, float2(a.x, b.y), 0).rgb, 1) * w0.x * w12.y;
    soma += float4(jogo.SampleLevel(filtro, float2(d.x, b.y), 0).rgb, 1) * w3.x * w12.y;
    soma += float4(jogo.SampleLevel(filtro, float2(b.x, d.y), 0).rgb, 1) * w12.x * w3.y;
    return max(soma.rgb / soma.a, 0);
}

// Quanto falta deste ponto até a beira do vidro. Negativo = fora. A mesma conta de `Scope::reach`, em scope.rs.
float dentro_do_vidro(float2 onde)
{
    float baixo = vidro.z * max(achatado, 0.1);
    float2 p = (onde - vidro.xy) / float2(vidro.z, baixo);
    p.y += curva * p.x * p.x;
    float2 q = p * p;
    float longe = sqrt(q.x + q.y);
    if (curva > 0)
        longe = sqrt(sqrt(q.x * q.x + q.y * q.y));
    return baixo * (1 - longe);
}

// Dentro do vidro, cada ponto mostra o que está mais perto do ponto mirado, que não sai do lugar.
float3 pela_luneta(float3 c, float2 uv, float2 por_ponto, float2 onde)
{
    float borda = dentro_do_vidro(onde);
    float2 anda = (mirado.xy - onde) * (1 - 1 / vidro.w) / lente.zw;
    float3 perto = ler_ampliado(uv + anda * por_ponto);
    // Um aro fino e escuro separa as duas escalas.
    float aro = saturate(borda / (0.03 * vidro.z));
    return lerp(c, perto * aro, mirado.z * saturate(borda / abs(lente.z)));
}

// Este ponto da camada foi para o pulso, ou o jogo o quer escondido?
float saiu(float2 uv)
{
    if (metade > 0)
        uv.y = uv.y * 2 - (metade - 1);
    float foi = 0;
    [unroll] for (uint i = 0; i < 8; i++)
        foi = max(foi, dentro(uv, em_oito(pedaco(i).x)));
    return max(foi * relogio[1].w, escondido != 0 && dentro(uv, em_oito(escondido)));
}

// Os pedaços do HUD num ponto do mostrador, na escala em que foram gravados.
float4 os_pedacos(float2 uv, float2 por_x, float2 por_y)
{
    float2 tamanho;
    camada.GetDimensions(tamanho.x, tamanho.y);
    float4 tudo = 0;
    [loop] for (uint i = 0; i < 8; i++)
    {
        uint2 qual = pedaco(i);
        float4 de = em_oito(qual.x), para = em_oito(qual.y);
        if (qual.y == 0 || !dentro(uv, para))
            continue;
        // Sem lugar na camada, o pedaço é a folha inteira.
        bool nosso = de.z == 0;
        if (nosso)
            de = float4(0, 0, 1, 1);
        float2 escala = de.zw / para.zw;
        float2 fonte = de.xy + (uv - para.xy) * escala;
        if (i + 1 == ((uint)relogio[2].w & 15))
            fonte.x += usado.y;
        if (fonte.x > de.x + de.z)
            continue;
        float4 soma = 0;
        [unroll] for (int k = 0; k < 4; k++)
        {
            float2 s = fonte + ((k & 1) - 0.5) * 0.5 * por_x * escala + ((k >> 1) - 0.5) * 0.5 * por_y * escala;
            if (metade > 0 && !nosso)
                s.y = (s.y + metade - 1) / 2;
            float4 aqui = nosso ? folha.SampleLevel(filtro, s, 0) : da_camada(s, tamanho.y);
            soma += float4(pow(abs(aqui.rgb), 1 / 2.2), aqui.a) / 4;
        }
        // Não responde agora: a mão que tocaria está ocupada.
        if ((uint)relogio[2].w >> (4 + i) & 1)
            soma *= 0.4;
        tudo = float4(soma.rgb + tudo.rgb * (1 - soma.a), soma.a + tudo.a * (1 - soma.a));
    }
    return tudo;
}

// Um anel de luz onde o dedo está.
float toque(float2 uv, float fino)
{
    float d = distance(uv, float2(dedo & 65535, dedo >> 16) / 65535.0);
    float brilho = saturate(1 - (abs(d - 0.035) - 0.004) / fino) * 0.8 + saturate(1 - d / 0.035) * 0.25;
    return dedo ? brilho : 0;
}

// Um quadro de luz fina que nasce de um facho no pulso. O fundo escurece a cena, para as letras aparecerem de dia; de noite, quase
// não se nota.
float3 no_holograma(float3 c, float2 uv, float2 por_x, float2 por_y)
{
    static const float3 luz = float3(0.20, 0.85, 1.0);
    float fim = min(usado.x + 0.03, 1), hora = holograma - 1;
    float fino = max(length(por_x), length(por_y));
    // As linhas somem quando ficam mais finas que um ponto.
    float linhas = 1 - 0.16 * saturate(0.35 - 30 * fino * 0.35) * (1 + cos(6.28318 * (uv.y * 60 - hora * 2)));
    float2 meio = float2(0.5, fim / 2);
    float2 longe = abs(uv - meio) - meio;
    float fora = max(longe.x, longe.y);
    float4 cima = 0;
    [branch] if (fora < fino)
    {
        float dentro_ = saturate(-fora / fino);
        float traco = saturate((fora + 0.005) / fino + 1) * dentro_;
        // A beira brilha mais nos quatro cantos.
        float2 ao_canto = (abs(uv - meio) - meio) * -1;
        float canto = 1 - smoothstep(0.08, 0.13, max(ao_canto.x, ao_canto.y));
        float4 soma = os_pedacos(uv, por_x, por_y);
        float claro = dot(soma.rgb, float3(0.3, 0.6, 0.1));
        float3 letra = lerp(soma.rgb, claro * float3(0.55, 1.05, 1.15), 0.35) * linhas * 1.1;
        float fundo = 0.05 + 0.08 * (1 - uv.y / fim);
        cima.rgb = luz * (fundo * linhas + traco * lerp(0.25, 0.9, canto)) * dentro_ * (1 - soma.a) + letra;
        cima.a = max(0.72 * dentro_, soma.a);
        cima.rgb += float3(0.6, 1, 1) * toque(uv, fino) * dentro_;
    }
    else
    {
        // O facho: deste ponto, seguindo para longe do pulso, chega-se ao quadro?
        float2 anda = uv - raiz;
        anda = abs(anda) < 1e-5 ? 1e-5 : anda;
        float2 a = (0 - raiz) / anda, b = (float2(1, fim) - raiz) / anda;
        float2 perto = min(a, b), ate = max(a, b);
        float entra = max(perto.x, perto.y), sai = min(ate.x, ate.y);
        if (entra > 1 && sai > entra)
        {
            float beira = saturate((sai - entra) * 4);
            float parte = 1 / entra;
            cima.rgb = luz * beira * lerp(0.34, 0.05, parte) * (0.85 + 0.15 * cos(6.28318 * (parte * 14 - hora * 2)));
            cima.a = 0;
        }
    }
    return cobrir(c, cima * relogio[0].w);
}

// O mostrador: vidro escuro com uma beira clara, e os pedaços do HUD nos lugares deles.
float3 no_pulso(float3 c, float2 uv, float2 por_x, float2 por_y)
{
    float2 meio = float2(0.5, min(usado.x + 0.03, 1) / 2);
    float2 canto = abs(uv - meio) - (meio - 0.045);
    float fora = length(max(canto, 0)) + min(max(canto.x, canto.y), 0) - 0.045;
    float fino = max(length(por_x), length(por_y));
    float vidro_ = saturate(-fora / fino);
    float beira = vidro_ * saturate(1 - (-fora - 0.004) / fino);
    float4 cima = float4(float3(0.10, 0.75, 0.85) * beira * 0.6, lerp(0.35, 0.8, beira) * vidro_);
    float4 soma = os_pedacos(uv, por_x, por_y);
    cima = float4(soma.rgb + cima.rgb * (1 - soma.a), soma.a + cima.a * (1 - soma.a));
    cima.rgb += float3(0.5, 0.95, 1) * toque(uv, fino) * vidro_;
    return cobrir(c, cima * relogio[0].w);
}

// A folha de um jogo com estilo próprio: o fundo e a moldura já vêm nela.
float3 na_placa(float3 c, float2 uv, float2 por_x, float2 por_y)
{
    float4 cima = os_pedacos(uv, por_x, por_y);
    cima.rgb += float3(1, 0.85, 0.55) * toque(uv, max(length(por_x), length(por_y))) * cima.a;
    return cobrir(c, cima * relogio[0].w);
}

float4 ps(Ponto p) : SV_Target
{
    float3 c = jogo.Sample(filtro, p.uv).rgb;
    float2 onde = lente.xy + p.posicao.xy * lente.zw;
    float2 por_ponto = float2(ddx(p.uv.x), ddy(p.uv.y));
    [branch] if (vidro.w > 1 && dentro_do_vidro(onde) > 0)
        c = pela_luneta(c, p.uv, por_ponto, onde);
    if (modo == 1)
        c = de_srgb(c);
    else if (modo == 2)
        c = acomodar(mul(bt2020_para_709, de_pq(c)) / branco);
    else if (modo == 3)
        c = acomodar(c * 80 / branco);
    // Onde o tiro cai: um ponto vermelho com contorno escuro, por dentro do vidro. Sem luneta, `vidro.z` é o tamanho dele.
    [branch] if (ponto > 0)
    {
        float d = distance(onde, mirado.xy);
        float fino = abs(lente.z);
        float raio = vidro.w > 1 ? 0.0018 : vidro.z;
        c = lerp(c, 0, 0.7 * ponto * (1 - smoothstep(raio + 0.0012, raio + 0.0012 + fino, d)));
        c = lerp(c, float3(1, 0.05, 0.02), ponto * (1 - smoothstep(raio, raio + fino, d)));
    }
    if (vinheta > 0)
    {
        // Pelo ângulo, e não pela imagem: a borda fica no mesmo lugar para os dois olhos.
        float comeco = lerp(1.3, 0.45, vinheta);
        c *= 1 - saturate(vinheta * 1.5) * smoothstep(comeco, comeco + 0.4, length(onde));
    }
    if (painel.z != 0)
    {
        float4 cima = ler_camada(onde);
        float fica = 1 - saiu(painel.xy + onde * painel.zw);
        c = cobrir(c * (1 - 0.85 * fica * sombra(onde, cima.a)), cima * fica);
    }
    [branch] if (relogio[0].w > 0)
    {
        float3 raio = float3(onde, 1);
        float3 q = float3(dot(relogio[0].xyz, raio), dot(relogio[1].xyz, raio), dot(relogio[2].xyz, raio));
        float2 uv = q.xy / q.z;
        // Quanto o mostrador anda por ponto da imagem.
        float2 por_x = (float2(relogio[0].x, relogio[1].x) - uv * relogio[2].x) * lente.z / q.z;
        float2 por_y = (float2(relogio[0].y, relogio[1].y) - uv * relogio[2].y) * lente.w / q.z;
        if (q.z > 0 && usado.x > 0 && (holograma > 0 || dentro(uv, float4(0, 0, 1, 1))))
        {
            [branch] if (holograma > 2.5)
                c = na_placa(c, uv, por_x, por_y);
            else [branch] if (holograma > 0)
                c = no_holograma(c, uv, por_x, por_y);
            else
                c = no_pulso(c, uv, por_x, por_y);
        }
    }
    c = marcar(c, onde, alvo, 0.022, 0.028);
    c = marcar(c, onde, ponta, -1, 0.009);
    return float4(c, 1);
}
