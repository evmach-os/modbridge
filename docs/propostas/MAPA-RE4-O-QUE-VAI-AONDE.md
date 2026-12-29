# O que vai aonde — os dois Resident Evil 4

Complementa [PLANO-RE4-2005.md](PLANO-RE4-2005.md) e [PLANO-RE4-REMAKE.md](PLANO-RE4-REMAKE.md).

**Regra:** o que outro jogo pode usar fica no compartilhado (`bridge/crates`). No adaptador (`bridge/adapters/<jogo>`) fica só o que depende
daquele jogo: endereços, estruturas, nomes e a ligação de cada peça comum a eles. O compartilhado não cita jogo nenhum.

## Compartilhado

| Parte | O que ganha | Quem usa já | Etapa |
| --- | --- | --- | --- |
| `mb-loader` | **32 bits:** ganchos, cópia de instruções, desvio de saves e leitura de executáveis. O mesmo código e a mesma API dos 64 bits | 2005 | C0 |
| `mb-loader` | **Saves pela Steam:** quando quem grava é o programa da Steam, o desvio de arquivos não os vê | 2005; remake, se precisar | C0, R0 |
| `mb-proxy` | Compilar em 32 bits e imitar outras DLLs do sistema | os dois | C0, R0 |
| `mb-third-person` (novo) | Câmera livre sobre o ombro, andar em relação a ela, mira no retículo, passo rápido, teclado e mouse, pernas ao andar mirando e a regra dos inimigos adaptados. Só contas: recebe posições e comandos, devolve posições e comandos | 2005 | C1 a C4 |
| `mb-d3d9` (novo) | Acompanha a imagem de um jogo em DirectX 9 e a entrega em texturas compartilhadas | 2005 | I0, I1 |
| `mb-image-host` (novo) | O `modbridge-imagem.exe`, de 64 bits: recebe as texturas e aplica DLSS, quadros gerados, latência e nitidez com as partes que já existem | 2005 e qualquer jogo de 32 bits | I0 a I3 |
| `mb-re-types` (novo) | O sistema de tipos da RE Engine: achar classes, campos e funções pelo nome | remake e outros jogos da RE Engine | R1 |
| `mb-vr-hands` | **Recarga manual por arma**, aparar com a faca, golpes com a mão livre, faca e granada juntas no peito | remake; a recarga também no Cyberpunk | R5, R6 |
| `mb-vr`, `mb-vr-d3d12` | Câmera estável presa à cabeça durante uma animação; cena em 3D com a cabeça livre, ou em tela grande | remake | R4, R6 |
| `mb-dlss` | Ler a entrada do FSR 2 de um jogo e usá-la no DLSS | remake | R3 |
| `mb-dlss`, `mb-latency`, `mb-vr`, `mb-vr-d3d12` | No resto, usados como estão; correções que surgirem ficam neles | os dois | I2, I3, R2 a R4 |
| Studio e instaladores | Instalar jogo de 32 bits; o resto das telas de Jogar já é comum | os dois | F, R9 |

## Só do jogo

| Resident Evil 4 (2005): `adapters/re4-2005` | Resident Evil 4 (remake): `adapters/re4` |
| --- | --- |
| Conferir a versão e onde ela guarda os saves | O mesmo, depois que o jogo se abre na memória |
| Endereços: Leon, câmera, botões, mira, laser, colisão | Nomes das classes: jogador, câmera, armas, inimigos |
| Ligar `mb-third-person` à câmera e ao andar do jogo | Ligar `mb-vr-hands` às armas, portas e itens |
| Quais ossos são as pernas; faca; atalhos da maleta | Desenhar os dois olhos na RE Engine |
| Ritmo dos botões de reação a 60 quadros | Quais animações são golpes; veículos; Ashley |
| Onde estão velocidade e agressividade dos inimigos | Saber quando há uma cena |
| Onde estão profundidade, câmera e HUD na imagem | Em que ponto do quadro o FSR 2 roda |

## Como o jogo se liga aos 32 bits

O adaptador do jogo de 2005 compila para `i686-pc-windows-msvc` e chama as mesmas funções dos outros (`InlineHook::new`, `saves::redirect`...).
Quem escolhe entre 32 e 64 bits é o `mb-loader`, na compilação. O bridge, o Studio e o programa da imagem seguem só em 64 bits.
