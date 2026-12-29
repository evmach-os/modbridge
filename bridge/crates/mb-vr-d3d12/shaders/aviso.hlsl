// Põe uma folha dos avisos ou da vida dos amigos (notice.rs) sobre o pedaço da imagem do jogo que ela ocupa, já copiado para `trecho`.
// O mesmo programa serve ao DirectX 11 e ao 12. A mistura é em luz. Os pontos são lidos e escritos como um número só: assim vale para
// qualquer ordem de cores, e onde a folha não tem nada o ponto do jogo fica igual, bit a bit.
//
// Os .cso ao lado são este arquivo compilado. Depois de mudar (fxc do Windows SDK, nesta pasta):
//   fxc /nologo /O3 /Qstrip_debug /T cs_5_0 /E main /Fo aviso_cs11.cso aviso.hlsl
//   fxc /nologo /O3 /Qstrip_debug /T cs_5_1 /E main /D DX12 /Fo aviso_cs12.cso aviso.hlsl

ByteAddressBuffer folha : register(t0);   // por ponto: vermelho, verde, azul e quanto cobre, 8 bits cada; e o contorno do nome, de 0 a 255
RWTexture2D<uint> trecho : register(u0);

// `Mix`, em notice.rs.
cbuffer Mistura : register(b0)
{
    uint2 tamanho;
    uint ordem;     // 0 = RGBA8, 1 = BGRA8, 2 = RGB10A2
    float branco;   // 0 = imagem comum; em HDR, onde fica o branco das letras
    uint comeco;    // a primeira linha de pontos do primeiro amigo
    uint linha;     // quantas cada um ocupa; 0 = uma força só
    uint2 barra;    // onde a de vida começa, dentro da altura de cada um, e a altura dela
    uint2 lado;     // onde ela começa, da esquerda, e a largura
    uint2 sobra;
    float4 forca[5];
    uint4 vida[5];  // a cor da barra, 8 bits cada, e quanto dela está cheio
};

float3 luz(float3 c)
{
    return c <= 0.04045 ? c / 12.92 : pow(abs(c + 0.055) / 1.055, 2.4);
}

float3 guardada(float3 c)
{
    return c <= 0.0031308 ? c * 12.92 : 1.055 * pow(abs(c), 1 / 2.4) - 0.055;
}

// O HDR10 (ST 2084).
static const float M1 = 0.1593017578125, M2 = 78.84375, C1 = 0.8359375, C2 = 18.8515625, C3 = 18.6875;

float3 luz_hdr(float3 c)
{
    float3 p = pow(abs(c), 1 / M2);
    return pow(abs(max(p - C1, 0) / (C2 - C3 * p)), 1 / M1);
}

float3 guardada_hdr(float3 c)
{
    float3 p = pow(abs(c), M1);
    return pow(abs((C1 + C2 * p) / (1 + C3 * p)), M2);
}

// Quanto a barra de vida cobre deste ponto. As pontas são redondas.
float barra_em(uint2 p, uint i)
{
    float2 q = float2(p) + 0.5 - float2(lado.x, comeco + i * linha + barra.x);
    float cheia = vida[i / 4][i % 4] >> 24;
    // Enquanto há algo, aparece algo.
    float2 meio = float2(max(round(lado.y * cheia / 255), barra.y), barra.y) / 2;
    float2 fora = max(abs(q - meio) - meio + meio.y, 0);
    return cheia > 0 ? 0.85 * saturate(meio.y + 0.5 - length(fora)) : 0;
}

#ifdef DX12
[RootSignature("RootConstants(num32BitConstants=52, b0), SRV(t0), DescriptorTable(UAV(u0))")]
#endif
[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint2 p = id.xy;
    if (any(p >= tamanho))
        return;
    uint2 folhas = folha.Load2((p.y * tamanho.x + p.x) * 8);
    uint s = folhas.x;
    uint i = linha ? min((p.y - min(p.y, comeco)) / linha, 19) : 0;
    float folha_cobre = (s >> 24) / 255.0;
    float barra_cobre = linha ? barra_em(p, i) : 0;
    float tudo = barra_cobre + folha_cobre * (1 - barra_cobre);
    float f = forca[i / 4][i % 4];
    float cobre = tudo * f;
    if (cobre <= 0)
        return;
    float3 cor = (uint3(s, s >> 8, s >> 16) & 255) / 255.0;
    uint v = vida[i / 4][i % 4];
    float3 cor_da_barra = (uint3(v, v >> 8, v >> 16) & 255) / 255.0;

    uint tem = trecho[p];
    uint3 vai = ordem == 0 ? uint3(0, 8, 16) : ordem == 1 ? uint3(16, 8, 0) : uint3(0, 10, 20);
    uint cheio = ordem == 2 ? 1023 : 255;
    float3 antes = ((tem >> vai) & cheio) / float(cheio);

    // Num fundo quase branco o nome apagado sumiria: o contorno dele não apaga junto com a letra. Nos outros fundos nada muda.
    float claro = dot(antes, 1.0 / 3) / (branco > 0 ? branco : 1);
    float contorno = folhas.y / 255.0 * (1 - f) * smoothstep(0.5, 0.7, claro);

    // A barra fica por cima da sombra dela.
    float parte = barra_cobre / tudo;
    float3 fica = branco > 0
        ? guardada_hdr(lerp(luz_hdr(antes) * (1 - contorno), lerp(luz_hdr(cor * branco), luz_hdr(cor_da_barra * branco), parte), cobre))
        : guardada(lerp(luz(antes) * (1 - contorno), lerp(luz(cor), luz(cor_da_barra), parte), cobre));
    uint3 n = uint3(saturate(fica) * cheio + 0.5) << vai;
    uint alfa = ordem == 2 ? 0xC0000000 : 0xFF000000;
    trecho[p] = n.r | n.g | n.b | (tem & alfa);
}
