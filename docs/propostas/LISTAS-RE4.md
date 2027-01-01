# Resident Evil 4 remake em VR: o que falta

Só os itens que ainda não têm solução. Os 166 que já têm código e os 17 vistos no jogo saíram em 01/01/2027, e estão no histórico do git com a tabela de toda a campanha. O co-op está no
[plano](PLANO-UNIFICADO.md).

### As regras

- **R0**: a que já existe: olhos no personagem, mãos livres, braços da animação nos golpes, escadas e portas.
- **R1, veículo**: olhos em quem está sentado; o que o veículo anda e vira leva a pessoa junto; o balanço da animação não; a cabeça e a mira são dela.
- **R2, peça que prende o corpo**: ação `Jacked`; os braços são os da animação e a vista fica no tronco. `ACTING` já a tem (`get_IsJacked`); falta ver no jogo.
- **R3, arma fixa**: a arma segue a mira da pessoa; as mãos ficam nela.
- **R4, câmera de peça (3, 4, 5)**: a mesma regra do veículo: quem a pessoa controla tem a vista nos olhos do corpo. Se a câmera do jogo mostra algo que os olhos não veriam, ele aparece numa tela, sem tirar a pessoa do VR.
- **R5, botões**: cada botão que o jogo pede tem gesto ou botão.
- **RC, corpo colado nos olhos**: amigo ou acompanhante some, nos dois olhos, enquanto a cabeça da pessoa está dentro do corpo dele. Inimigo que agarra e quem aparece numa cena não somem.
- **R6, cenas**: a escolha da pessoa (em volta ou em tela).
- **R7, telas**: tela grande, com laser.
- **R8, Ashley**: o mesmo código, sem armas.

### Ordem de conserto

1. O que pode impedir de avançar: R5 e R4 (lasers, guindaste, canhão, enigmas) e o arpão.
2. O que põe a vista fora dos olhos: R1, R2, R3 e R4.
3. Acabamento: telas, tutoriais, mãos.

O código começa por R1, R2 e R3, como foi pedido.

### Errado (1)

| Item | O quê | Família | Peso | Tentativas | Prova, causa ou lugar |
| --- | --- | --- | --- | --- | --- |
| vr-112 | Del Lago | Chefes e lutas com ação própria | visivel | recusado 1 vez | R1 |

### Não se sabe (36)

| Item | O quê | Família | Peso | Tentativas | Prova, causa ou lugar |
| --- | --- | --- | --- | --- | --- |
| vr-36 | LegHoldTrap | Peças que o jogador opera por dentro (GimmickType) | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-51 | Virar de costas (QuickTurn) | Ações do jogador (Leon) | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-74 | Derrubar escada | Ações do jogador (Leon) | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-79 | Correr de algo (pedra, boi) | Ações do jogador (Leon) | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-81 | Esconder no armário | Leon com a Ashley | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-88 | Vista e cabeça escondida | Ashley sozinha (cap. 9) | visivel |  | a lista diz "o mesmo código, sem armas"; ninguém conferiu com a Ashley sozinha |
| vr-89 | Mãos sem arma (coldres vazios) | Ashley sozinha (cap. 9) | visivel |  | a lista diz "o mesmo código, sem armas"; ninguém conferiu com a Ashley sozinha |
| vr-90 | Lanterna azul que para armaduras (GmAshleyLantern) | Ashley sozinha (cap. 9) | visivel |  | a lista diz "o mesmo código, sem armas"; ninguém conferiu com a Ashley sozinha |
| vr-91 | Passar por baixo e esconder | Ashley sozinha (cap. 9) | visivel |  | a lista diz "o mesmo código, sem armas"; ninguém conferiu com a Ashley sozinha |
| vr-92 | Agarrada por armadura | Ashley sozinha (cap. 9) | visivel |  | a lista diz "o mesmo código, sem armas"; ninguém conferiu com a Ashley sozinha |
| vr-96 | Barco: arpão | Veículos | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-99 | Vagonete: inclinar, frear, pular | Veículos | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-107 | Guindaste com bola (GmIronBallCrane) | Armas fixas e máquinas | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-110 | Lasers (GmQTELaserTrap, 3 peças) | Armas fixas e máquinas | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-113 | El Gigante: subir e cravar | Chefes e lutas com ação própria | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-117 | Verdugo: chuveiros e desvio | Chefes e lutas com ação própria | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-122 | Saddler e o olho cravado | Chefes e lutas com ação própria | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-124 | Motosserra: aparar segurando | Chefes e lutas com ação própria | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-127 | GmDialLock e GmOneShotDialLock: discos | Enigmas com câmera ou corpo próprios | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-128 | GmCodePuzzle: esferas e símbolos | Enigmas com câmera ou corpo próprios | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-129 | GmHeptaPuzzle | Enigmas com câmera ou corpo próprios | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-130 | GmUnlockNumberPuzzle: senhas | Enigmas com câmera ou corpo próprios | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-131 | GmCommunicationPanel e GmCardKeyRewriteDevice: painel e cartão | Enigmas com câmera ou corpo próprios | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-132 | GmLetterpress: prensa | Enigmas com câmera ou corpo próprios | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-138 | GmWallClock: relógio | Enigmas com câmera ou corpo próprios | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-141 | GmCrank e GmToggleLever: manivela e alavanca | Enigmas com câmera ou corpo próprios | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-181 | Botão no meio da cena | Cenas | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-182 | Pular cena | Cenas | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-185 | Partner | Botões da interação (InputKeyType) e comandos sem gesto | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-186 | LadderKick | Botões da interação (InputKeyType) e comandos sem gesto | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-187 | Decide e Cancel | Botões da interação (InputKeyType) e comandos sem gesto | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-188 | TerrainAction | Botões da interação (InputKeyType) e comandos sem gesto | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-190 | StickAny, StickZP, ZM, XP, XM | Botões da interação (InputKeyType) e comandos sem gesto | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-192 | Segurar (HoldDown, HoldCustom) | Botões da interação (InputKeyType) e comandos sem gesto | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-193 | Atalhos do direcional | Botões da interação (InputKeyType) e comandos sem gesto | trava |  | a vista tem regra; ninguém conferiu se há botão ou gesto para o que o jogo pede |
| vr-199 | O cabelo granulado de perto | Defeitos de imagem achados nas fotos | visivel |  | falta comparar antes de saber se há o que consertar |

## Onde ficam as peças raras (lido do jogo em 31/12)

Pela árvore de cenas: `Environments/stNN_NNN/gimmick_stNN_NNN`. Vale para o salto de capítulo mais `leva` até o lugar.

| Peça | Ambiente | Lugar |
| --- | --- | --- |
| Jet ski (`GmJetSki`) | st59_900 | -304; 23; -186 |
| Peça em dupla (`GmDoubleInteract`) | st52_202 | 122; 24; 16 |
| Barcos do lago (`GmBoat`) | st46_900 | 286; -8; 134 e 232; -8; 57 |
| Vagonetes (`GmRailCar`) | st55_900 | 448; -33; -314 e outros 35 |

Outros lugares: Del Lago no capítulo 1_3, barco em 232; -8; 57 e chefe (código 4063232) nascendo em 279; -8; -16, a 86 m; canhão em -230; 2; 62, entrando por 50300; vagonete do
capítulo 4_2 em 198; -23; -167, entrando por 55202, com a barreira aos 915 m, os barris aos 1371 m e a chegada aos 2482 m.

**Lições do roteiro:** a ordem da lista de peças muda quando uma área carrega, então não se guarda o número da posição (o vagonete de quem joga vem de
`RailCarManager.getPlayerRailCar`); o inimigo da pessoa simulada só vale depois de anunciado com o tipo certo; o chefe do lago engole quem não dirige em uns 58 s.

## Mods que servem de guia (nunca de dependência)

| Mod | O que se sabe | Serve para |
| --- | --- | --- |
| [REFramework](https://github.com/praydog/REFramework) (MIT) | Já é o nosso guia do sistema de tipos e do segundo olho | Motor e VR |
| [Multiplayer Mod, de claybtv](https://www.nexusmods.com/residentevil42023/mods/6539) | Co-op da campanha para dois. Notícias falam em inimigo que trava, inventário que pausa o jogo do outro e Del Lago instável. Código, licença e o que ele exige: não conferidos, a página recusa leitura automática | Comparar o que é difícil no co-op |
