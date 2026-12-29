// A profundidade do jogo, de uma textura que só o DirectX 9 lê, para um número por ponto que o DirectX 11 também enxerga.
//
// O .pso ao lado é este arquivo compilado. Depois de mudar (fxc do Windows SDK, nesta pasta):
//   fxc /nologo /O3 /Qstrip_debug /T ps_2_0 /E fundo /Fo fundo.pso fundo.hlsl

sampler2D profundidade : register(s0);

float4 fundo(float2 uv : TEXCOORD0) : COLOR0
{
    return tex2D(profundidade, uv).r;
}
