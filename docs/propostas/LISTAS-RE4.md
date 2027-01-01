# Resident Evil 4 remake em VR: o que falta

Só o VR. O co-op foi publicado, e o que falta dele está no [plano](PLANO-UNIFICADO.md). As fotos e os registros citados ficam no computador dos testes.

## A campanha do RE4 em VR: a lista inteira

Feita por `lista.py`, do banco de tipos e das chamadas lidas no jogo (`quem.py`). **O nome das peças e dos tipos foi lido do jogo. O capítulo, na maior parte, vem do conhecimento geral do jogo, e não foi conferido nele.**
"Visto antes" = visto em VR, com o headset simulado, por outra frente; vira "provado" com a foto dos dois olhos no passeio. "Errado" = visto, ou certo pelo nosso código. Nada aqui foi visto num headset de verdade. Nas peças com R4 e "sem prova", falta saber se cada uma usa as câmeras 3, 4 ou 5: se usar, está errada hoje.

As cenas da história têm nome no banco do jogo (`cenas.txt`, 480 linhas, com as das outras campanhas). Falta separar as de cada capítulo e contar quais têm foto; até lá contam pelo tipo.

| Parte | Itens | Provado | Visto antes | Errado | Sem prova |
| --- | --- | --- | --- | --- | --- |
| Câmeras (CameraControlType) | 16 | 0 | 5 | 0 | 11 |
| Estados da câmera do jogador que mudam a vista (os de andar, mirar e agachar contam na linha 0 Player) | 7 | 0 | 3 | 0 | 4 |
| Tipos de câmera de veículo (VehicleCameraController.TYPE) | 11 | 0 | 0 | 0 | 11 |
| Peças que o jogador opera por dentro (GimmickType) | 14 | 0 | 0 | 0 | 14 |
| Ações do jogador (Leon) | 31 | 0 | 15 | 0 | 16 |
| Leon com a Ashley | 8 | 0 | 1 | 0 | 7 |
| Ashley sozinha (cap. 9) | 6 | 0 | 0 | 0 | 6 |
| Veículos | 10 | 0 | 0 | 0 | 10 |
| Armas fixas e máquinas | 8 | 0 | 2 | 0 | 6 |
| Chefes e lutas com ação própria | 14 | 0 | 0 | 1 | 13 |
| Enigmas com câmera ou corpo próprios | 20 | 0 | 0 | 0 | 20 |
| Outras peças que prendem o corpo (MotionJackSupplier, da campanha) | 17 | 0 | 0 | 0 | 17 |
| Telas próprias | 13 | 0 | 3 | 0 | 10 |
| Cenas | 8 | 1 | 1 | 0 | 6 |
| Botões da interação (InputKeyType) e comandos sem gesto | 10 | 0 | 2 | 0 | 8 |
| Defeitos de imagem achados nas fotos | 6 | 3 | 0 | 0 | 3 |
| Começo de cada capítulo, por salto (só a chegada, e não o capítulo) | 19 | 13 | 0 | 0 | 6 |
| **Total** | **218** | **17** | **32** | **1** | **168** |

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

### Câmeras (CameraControlType)

| Nº | O quê | Onde | Em VR | Regra |
| --- | --- | --- | --- | --- |
| 1 | 0 Player | toda a campanha | visto antes | R0 |
| 2 | 1 Action | agarrões, golpe final, portão grande, morte, ações do vagonete, Krauser e do lago | sem prova | R0/R6: olhos no tronco só se a câmera é tipo 1; agarrão visto, os outros não |
| 3 | 2 Vehicle | barco (cap. 3, 4), vagonete (cap. 11), jet ski (cap. 16) | sem prova | R1: barco provado (s5); vagonete e jet ski usam a mesma regra, falta ver |
| 4 | 3 GimmickFix | umas 70 peças, todas pelo ClapperboardMediator, e os lasers | sem prova | R4: regra escrita e com teste; falta ver no jogo |
| 5 | 4 GimmickMotion | as mesmas peças | sem prova | R4: regra escrita e com teste; falta ver no jogo |
| 6 | 5 GimmickOperate | só o binóculo (GmViewPoint) | sem prova | R7: imagem aumentada, em tela; falta ver no jogo |
| 7 | 6 Merchant | mercador | sem prova | R7 |
| 8 | 7 PhotoMode | modo foto (menu) | sem prova | R7 |
| 9 | 8 Inventory | maleta | visto antes | R7 |
| 10 | 9 KeyTreasure | chaves e tesouros | sem prova | R7 |
| 11 | 10 Event | cenas da história | visto antes | R6 |
| 12 | 11 MainMenu | menu principal | visto antes | R7 |
| 13 | 12 ItemSearch | exame de item | sem prova | R7 |
| 14 | 13 GameOver | fim de jogo | sem prova | R7 |
| 15 | 14 ItemGet | item obtido | visto antes | R7 |
| 16 | 15 FigureWindow | bonecos (extras do menu) | sem prova | R7 |

### Estados da câmera do jogador que mudam a vista (os de andar, mirar e agachar contam na linha 0 Player)

| Nº | O quê | Onde | Em VR | Regra |
| --- | --- | --- | --- | --- |
| 17 | Hold e variantes de arma | toda | visto antes | R0 |
| 18 | OpticalScope | rifles | visto antes | R0 |
| 19 | Gimmick (GimmickType) | ver a parte de peças | sem prova | R2/R3 |
| 20 | Grappled | agarrões | visto antes | R0 |
| 21 | PartnerRescue | Ashley levada | sem prova | R0 |
| 22 | TerrainUpWithPartner (2 estados) | erguer a Ashley | sem prova | R2 |
| 23 | TerrainAction_2m e parentes | saltos e degraus | sem prova | R0 |

### Tipos de câmera de veículo (VehicleCameraController.TYPE)

| Nº | O quê | Onde | Em VR | Regra |
| --- | --- | --- | --- | --- |
| 24 | CAMERA_1 | comum | sem prova | R1: a regra vale para todos; falta ver |
| 25 | CAMERA_10 | barco ou vagonete | sem prova | R1: a regra vale para todos; falta ver |
| 26 | CAMERA_11 | idem | sem prova | R1: a regra vale para todos; falta ver |
| 27 | CAMERA_12 | idem | sem prova | R1: a regra vale para todos; falta ver |
| 28 | CAMERA_20 | idem | sem prova | R1: a regra vale para todos; falta ver |
| 29 | CAMERA_21 | idem | sem prova | R1: a regra vale para todos; falta ver |
| 30 | CAMERA_22 | idem | sem prova | R1: a regra vale para todos; falta ver |
| 31 | CAMERA_24 | idem | sem prova | R1: a regra vale para todos; falta ver |
| 32 | CAMERA_25 | idem | sem prova | R1: a regra vale para todos; falta ver |
| 33 | CAMERA_50 | jet ski | sem prova | R1: a regra vale para todos; falta ver |
| 34 | CAMERA_51 | jet ski | sem prova | R1: a regra vale para todos; falta ver |

### Peças que o jogador opera por dentro (GimmickType)

| Nº | O quê | Onde | Em VR | Regra |
| --- | --- | --- | --- | --- |
| 35 | FallenShelf | estante caída, com a Ashley | sem prova | R2 |
| 36 | LegHoldTrap | armadilha de urso (cap. 1 em diante) | sem prova | R2 + R5 (apertar repetido) |
| 37 | BarricadeShelf | empurrar estante (cabana) | sem prova | R2 |
| 38 | ForwardCrawl | passar rastejando | sem prova | R2 |
| 39 | Crouch | passagem baixa | sem prova | R0 |
| 40 | InstalledMachineGun | metralhadora fixa (ilha) | sem prova | R3: a mira segue a mão e os braços são da animação; escrito, falta ver |
| 41 | RunSequence2 | corrida com câmera própria | sem prova | R2 |
| 42 | CorrelatedShutter | portão de enrolar a dois | sem prova | R2 |
| 43 | FloorBoard | tábua do chão | sem prova | R2 |
| 44 | GondolaL e GondolaR | teleférico (cap. 5) | sem prova | R2 |
| 45 | ElevatorTrouble | elevador da ilha | sem prova | R2 |
| 46 | DoorInAshleyHold | porta com a Ashley no colo | sem prova | R2 |
| 47 | StaggerWithCarriedPartner | carregar a Ashley (cap. 15) | sem prova | R2 |
| 48 | SteamAndValve | vapor e válvula | sem prova | R2 |

### Ações do jogador (Leon)

| Nº | O quê | Onde | Em VR | Regra |
| --- | --- | --- | --- | --- |
| 49 | Andar e correr | toda | visto antes | R0 |
| 50 | Agachar | toda | visto antes | R0 |
| 51 | Virar de costas (QuickTurn) | toda | sem prova | R5 |
| 52 | Mirar e atirar | toda | visto antes | R0 |
| 53 | Recarregar | toda | visto antes | R0 |
| 54 | Trocar de arma | toda | visto antes | R0 |
| 55 | Granada | toda | visto antes | R0 |
| 56 | Faca: golpe | toda | visto antes | R0 |
| 57 | Faca: aparar | toda | visto antes | R0 |
| 58 | Faca: cravada pelas costas | toda | visto antes | R0 |
| 59 | Faca: golpe final no caído | toda | sem prova | R0 |
| 60 | Desviar (Avoid) | chefes | sem prova | R0: agachar é o mesmo botão |
| 61 | Chute e golpe corporal | toda | visto antes | R0 |
| 62 | Quebrar caixa | toda | sem prova | R0 |
| 63 | Curar | toda | visto antes | R0 |
| 64 | Agarrado: soltar | toda | visto antes | R0 |
| 65 | Agarrado: ser solto por outro | co-op | sem prova | R0 |
| 66 | Dano e queda | toda | sem prova | R0 |
| 67 | Queimado, congelado, eletrocutado | castelo e ilha | sem prova | R0 |
| 68 | Morrer | toda | sem prova | R6 |
| 69 | Porta comum | toda | visto antes | R0 |
| 70 | Porta chutada | toda | sem prova | R2 |
| 71 | Porta trancada | toda | sem prova | R2 |
| 72 | Escada de mão | toda | visto antes | R0 |
| 73 | Escada: escorregar | toda | sem prova | R0 |
| 74 | Derrubar escada | toda | sem prova | R2 + R5 (LadderKick) |
| 75 | Saltar, descer e subir degrau | toda | sem prova | R0 |
| 76 | Pular janela | toda | sem prova | R0 |
| 77 | Pegar item | toda | visto antes | R0 |
| 78 | Baú e caixa | toda | sem prova | R2 |
| 79 | Correr de algo (pedra, boi) | cap. 3 e 11 | sem prova | R2 + R5 |

### Leon com a Ashley

| Nº | O quê | Onde | Em VR | Regra |
| --- | --- | --- | --- | --- |
| 80 | Ordem de perto e longe | cap. 5 em diante | visto antes | R0 |
| 81 | Esconder no armário | cap. 5 em diante | sem prova | R5: botão de ordem apontando |
| 82 | Erguer e receber a Ashley | cap. 5 em diante | sem prova | R2 |
| 83 | Socorrer a Ashley caída | cap. 5 em diante | sem prova | R2 |
| 84 | Tirar a Ashley de quem a leva | cap. 5 em diante | sem prova | R0 |
| 85 | Porta a dois (GmDoubleInteract) | castelo e ilha | sem prova | R2 |
| 86 | Carregar a Ashley no colo | cap. 15 e 16 | sem prova | R2 |
| 87 | Ajudar o Luis | cap. 11 | sem prova | R0 |

### Ashley sozinha (cap. 9)

| Nº | O quê | Onde | Em VR | Regra |
| --- | --- | --- | --- | --- |
| 88 | Vista e cabeça escondida | biblioteca | sem prova | R8 |
| 89 | Mãos sem arma (coldres vazios) | biblioteca | sem prova | R8: conferir se o corpo mostra armas do Leon |
| 90 | Lanterna azul que para armaduras (GmAshleyLantern) | biblioteca | sem prova | R8 |
| 91 | Passar por baixo e esconder | biblioteca | sem prova | R8 |
| 92 | Agarrada por armadura | biblioteca | sem prova | R8 |
| 93 | Relógio, cubos e portas dela | biblioteca | sem prova | R4 |

### Veículos

| Nº | O quê | Onde | Em VR | Regra |
| --- | --- | --- | --- | --- |
| 94 | Barco: embarcar e sair | cap. 3 e 4 | sem prova | R2 |
| 95 | Barco: dirigir pelos controles do headset | cap. 3 e 4 | sem prova | a vista já está provada (v-s5) e não se repete; a regra das peças mudou depois os braços e os botões do headset no veículo |
| 96 | Barco: arpão | cap. 3 | sem prova | R1 + R5 |
| 97 | Vagonete: subir e descer | cap. 11 | sem prova | R2 |
| 98 | Vagonete: atirar | cap. 11 | sem prova | R1 |
| 99 | Vagonete: inclinar, frear, pular | cap. 11 | sem prova | R1 + R5 |
| 100 | Jet ski | cap. 16 | sem prova | R1: a mesma regra do barco |
| 101 | Teleférico | cap. 5 | sem prova | R0: anda dentro |
| 102 | Gôndola de carga | castelo e ilha | sem prova | R0 |
| 103 | Elevadores (GmElevator) | castelo e ilha | sem prova | R0 |

### Armas fixas e máquinas

| Nº | O quê | Onde | Em VR | Regra |
| --- | --- | --- | --- | --- |
| 104 | Metralhadora fixa (GmInstalledMachineGun) | ilha | sem prova | R3: escrito, falta ver |
| 105 | Canhão do castelo (GmCannonV2) | cap. 7 | sem prova | R4 + R3 |
| 106 | Elevador do canhão (GmCannonLift) | cap. 7 | sem prova | R2 |
| 107 | Guindaste com bola (GmIronBallCrane) | cap. 13 | sem prova | R4 + R5 |
| 108 | Torres automáticas do Krauser (GmMiniAutoTurret) | cap. 14 | visto antes | nada a operar |
| 109 | Catapultas | cap. 7 | visto antes | nada a operar |
| 110 | Lasers (GmQTELaserTrap, 3 peças) | cap. 13 e 14 | sem prova | R4 + R5: vista escrita, falta ver; o analógico na hora certa, sem prova |
| 111 | Interruptores com tempo | castelo | sem prova | R2 |

### Chefes e lutas com ação própria

| Nº | O quê | Onde | Em VR | Regra |
| --- | --- | --- | --- | --- |
| 112 | Del Lago | cap. 3 | **errado** | R1 |
| 113 | El Gigante: subir e cravar | cap. 4 e 10 | sem prova | R6 + R5 |
| 114 | Dois Gigantes e o alçapão | cap. 10 | sem prova | R2 |
| 115 | Méndez, duas formas | cap. 6 | sem prova | R0 |
| 116 | Garrador: cravada nas costas | cap. 7 e 9 | sem prova | R0 |
| 117 | Verdugo: chuveiros e desvio | cap. 10 | sem prova | R2 + R5 |
| 118 | Krauser: luta de faca | cap. 11 | sem prova | R0: aparar com ação própria (Slash 41 a 43) |
| 119 | Krauser transformado | cap. 14 | sem prova | R0 |
| 120 | Salazar | cap. 12 | sem prova | R0 |
| 121 | Regeneradores e luneta térmica | cap. 13 | sem prova | R0 |
| 122 | Saddler e o olho cravado | cap. 16 | sem prova | R6 + R5 |
| 123 | Saddler: último trecho e lança-foguetes | cap. 16 | sem prova | R0 |
| 124 | Motosserra: aparar segurando | cap. 1 | sem prova | R5 |
| 125 | Fuga com tempo | cap. 16 | sem prova | R0 |

### Enigmas com câmera ou corpo próprios

| Nº | O quê | Onde | Em VR | Regra |
| --- | --- | --- | --- | --- |
| 126 | GmChurchEmblemHolder: emblema da igreja | cap. 4 | sem prova | R4 |
| 127 | GmDialLock e GmOneShotDialLock: discos | cap. 1 a 4 | sem prova | R4 + R5 |
| 128 | GmCodePuzzle: esferas e símbolos | cap. 2 | sem prova | R4 + R5 |
| 129 | GmHeptaPuzzle | vila | sem prova | R4 + R5 |
| 130 | GmUnlockNumberPuzzle: senhas | ilha | sem prova | R4 + R5 |
| 131 | GmCommunicationPanel e GmCardKeyRewriteDevice: painel e cartão | ilha | sem prova | R4 + R5 |
| 132 | GmLetterpress: prensa | castelo | sem prova | R4 + R5 |
| 133 | GmShieldPuzzle: espadas e escudos | cap. 7 | sem prova | R4 |
| 134 | GmPuzzleBooks: livros | cap. 9 | sem prova | R4 |
| 135 | GmPuzzleChair2 e GmPuzzleLantern2 | cap. 9 | sem prova | R4 |
| 136 | GmMarkMatchingPuzzle e GmPictMatchingPuzzle | cap. 9 | sem prova | R4 |
| 137 | GmHoneyCombPuzzle | castelo | sem prova | R4 |
| 138 | GmWallClock: relógio | cap. 9 | sem prova | R4 + R5 |
| 139 | GmCubeCase: caixa quadrada | cap. 9 | sem prova | R4 |
| 140 | GmWeighingWeight: pesos | castelo | sem prova | R2 |
| 141 | GmCrank e GmToggleLever: manivela e alavanca | toda | sem prova | R2 + R5 |
| 142 | GmHandDrill | ilha | sem prova | R2 |
| 143 | GmKeyHole e GmPadlock: chaves | toda | sem prova | R2 |
| 144 | GmElectricDynamo e GmPowerSupplyLever: energia | ilha | sem prova | R2 |
| 145 | GmPainting e GmPeekThrough: olhar por | castelo | sem prova | R4 |

### Outras peças que prendem o corpo (MotionJackSupplier, da campanha)

| Nº | O quê | Onde | Em VR | Regra |
| --- | --- | --- | --- | --- |
| 146 | GmInterstice (4 peças): frestas | toda | sem prova | R2 |
| 147 | GmPushMove: empurrar | toda | sem prova | R2 |
| 148 | GmFallingFloor (4 peças) e GmDrawbridge: chão que cede | castelo e ilha | sem prova | R2 |
| 149 | GmRollingStone: pedra | cap. 3 | sem prova | R2 |
| 150 | GmRunSequence (2 e 3) | castelo | sem prova | R2 |
| 151 | GmWindow, GmKickDoor, GmMotionDoor, GmLatchDoorLock, GmDoorBar, GmBigDoor | toda | sem prova | R2 |
| 152 | GmCoopMoveUp | cap. 5 em diante | sem prova | R2 |
| 153 | GmHidingLocker | cap. 5 em diante | sem prova | R2 |
| 154 | GmHoldHandle, GmLeverKeep | ilha | sem prova | R2 |
| 155 | GmChandelier | castelo | sem prova | R2 |
| 156 | GmTentacleAvoid | cap. 16 | sem prova | R2 |
| 157 | GmBlastFurnace (3 peças) | cap. 10 | sem prova | R2 |
| 158 | GmGrabbedCrane, GmLiftActing | ilha | sem prova | R2 |
| 159 | GmSensorBomb: desarmar | toda | sem prova | R2 |
| 160 | GmPrincessCatchForce (3 peças) | cap. 12 e 15 | sem prova | R2 |
| 161 | GmLoopMotion, GmSimpleMotion, GmPlayerMoveMotion: cenas curtas | toda | sem prova | R2 |
| 162 | GmThrone, GmChair: sentar | castelo | sem prova | R2 |

### Telas próprias

| Nº | O quê | Onde | Em VR | Regra |
| --- | --- | --- | --- | --- |
| 163 | Maleta | toda | visto antes | R7 |
| 164 | Mapa | toda | sem prova | R7 |
| 165 | Mercador: comprar, vender, melhorar, trocar | toda | sem prova | R7 |
| 166 | Máquina de escrever (GmSavePoint) | toda | sem prova | R2 + R7 |
| 167 | Tiro ao alvo | cap. 3 em diante | sem prova | R0 + R7 |
| 168 | Exame de item e encaixe de pedras | toda | sem prova | R7 |
| 169 | Leitura de arquivo | toda | sem prova | R7 |
| 170 | Binóculo (GmViewPoint) | cap. 1 a 5 | sem prova | R4 + R7 |
| 171 | Fim de capítulo | 16 vezes | sem prova | R7 |
| 172 | Fim de jogo e continuar | toda | sem prova | R7 |
| 173 | Pausa e opções | toda | visto antes | R7 |
| 174 | Tutoriais | cap. 1 a 5 | sem prova | R7 |
| 175 | Aviso de item obtido | toda | visto antes | R7 |

### Cenas

| Nº | O quê | Onde | Em VR | Regra |
| --- | --- | --- | --- | --- |
| 176 | Cena da história (Event/Timeline) | toda | visto antes | R6 |
| 177 | Cena curta de peça (Gimmick/Portrayal) | toda | sem prova | R6 ou R4 |
| 178 | Vídeo (Movie): abertura | jogo novo | provado | R7: em tela, igual nos dois olhos (foto v-s11) |
| 179 | Vídeo (Movie): final | fim | sem prova | R7 |
| 180 | Olhar para um ponto (LookAt, GmCamera1Shot) | toda | sem prova | R6: a pessoa não gira |
| 181 | Botão no meio da cena | cap. 1, 11, 16 | sem prova | R5 |
| 182 | Pular cena | toda | sem prova | R5 |
| 183 | Créditos | fim | sem prova | R7 |

### Botões da interação (InputKeyType) e comandos sem gesto

| Nº | O quê | Onde | Em VR | Regra |
| --- | --- | --- | --- | --- |
| 184 | Interact | toda | visto antes | R0 |
| 185 | Partner | com a Ashley | sem prova | R5 |
| 186 | LadderKick | escadas | sem prova | R5 |
| 187 | Decide e Cancel | enigmas | sem prova | R5 |
| 188 | TerrainAction | saltos | sem prova | R5 |
| 189 | Shot | arma fixa | sem prova | R3 |
| 190 | StickAny, StickZP, ZM, XP, XM | lasers, válvulas | sem prova | R5 |
| 191 | Repetir (ButtonRapid) | armadilha, agarrão | visto antes | R0: sacudir |
| 192 | Segurar (HoldDown, HoldCustom) | manivelas | sem prova | R5 |
| 193 | Atalhos do direcional | toda | sem prova | R5: menu segurado + analógico |

### Defeitos de imagem achados nas fotos

| Nº | O quê | Onde | Em VR | Regra |
| --- | --- | --- | --- | --- |
| 194 | Corpo da amiga em cima dos olhos (o pano azul) | qualquer lugar do co-op | provado | RC: some a 0 e 30 cm, aparece a 45, 60 e 61 cm, igual nos dois olhos (fotos v-s3); falta a travessia bem devagar, a sombra e a arma |
| 195 | O mesmo com a Ashley e o Luis colados na câmera | cap. 5 em diante | sem prova | RC: falta ver no jogo |
| 196 | O rosto do segundo olho com a pose antiga: Ashley | 3_1, jogando | provado | certo parada, de perto e virando, com DLSS (fotos v-s9) |
| 197 | O mesmo: Luis falando | 4_2 | provado | certo nos dois olhos, com DLSS (fotos v-s10) |
| 198 | O mesmo: Leon, mercador e inimigos com rosto | toda | sem prova | o mesmo conserto; falta foto de cada um com luz |
| 199 | O cabelo granulado de perto | 3_1, Ashley | sem prova | a nitidez do mod aumenta o grão; falta comparar com ela andando, em VR e no monitor |

### Começo de cada capítulo, por salto (só a chegada, e não o capítulo)

| Nº | O quê | Onde | Em VR | Regra |
| --- | --- | --- | --- | --- |
| 200 | Capítulo Jogo novo, no Normal (chave 1) | começo | provado | R0: cena de abertura, vídeo e Leon andando, nos dois olhos (fotos v-s11); as cenas foram puladas depois de 25 s |
| 201 | Capítulo Prólogo (0_1) | começo | sem prova | R0: sem ficha de início; o jogo novo não passa por ele, começa no 1_1 |
| 202 | Capítulo 1, começo (1_0) | começo | sem prova | R0: sem ficha de início, não aceita salto |
| 203 | Capítulo 1 (vila) (1_1) | começo | provado | R0 |
| 204 | Capítulo 2 (1_2) | começo | provado | R0 |
| 205 | Capítulo 3 (1_3) | começo | sem prova | R0: chegou, mas a foto não saiu |
| 206 | Capítulo 4 (2_1) | começo | sem prova | R0: o rosto errado no olho direito foi consertado; falta repetir aqui |
| 207 | Capítulo 5 (2_2) | começo | provado | R0 |
| 208 | Capítulo 6 (2_3) | começo | provado | R0 |
| 209 | Capítulo 7 (3_1) | começo | provado | R0 |
| 210 | Capítulo 8 (3_2) | começo | provado | R0 |
| 211 | Capítulo 9 (3_3) | começo | provado | R0 |
| 212 | Capítulo 10 (4_1) | começo | provado | R0 |
| 213 | Capítulo 11 (4_2) | começo | provado | R0 |
| 214 | Capítulo 12 (4_3) | começo | provado | R0 |
| 215 | Capítulo 13 (5_1) | começo | provado | R0 |
| 216 | Capítulo 14 (5_2) | começo | sem prova | R0 |
| 217 | Capítulo 15 (5_3) | começo | sem prova | R0 |
| 218 | Capítulo 16 (5_4) | começo | provado | R0: por salto direto (s10); a pausa da s8 e da s9 vinha de saltar no meio de uma cena |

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

## A situação de cada item em 31/12/2026

Vale sobre as tabelas acima. Os 17 já vistos no jogo saíram da lista.

### Recusado (1)

| Item | O quê | Família | Peso | Tentativas | Prova, causa ou lugar |
| --- | --- | --- | --- | --- | --- |
| vr-112 | Del Lago | Chefes e lutas com ação própria | visivel | recusado 1 vez | R1 |

### Feito, falta testar (166)

| Item | O quê | Família | Peso | Tentativas | Prova, causa ou lugar |
| --- | --- | --- | --- | --- | --- |
| vr-pecas-12 | VR: bola do 1_2, segurar, papel, armadilha, canhão e binóculo do 3_1 |  | visivel | 1 abertura perdida | campanha-vr/v-s12/saida.txt 17:18:03: a placa parou ao entrar no 3D |
| vr-placa | entrar no VR completo e ficar 45 s sem a placa parar |  | visivel | já foi provado, e o código mudou depois | trancas/v-r3f: VR 48 s em 2064x2208 entrando com o jogo já andando; desde o título não foi visto |
| vr-1 | 0 Player | Câmeras (CameraControlType) | visivel | visto numa versão anterior | R0 |
| vr-2 | 1 Action | Câmeras (CameraControlType) | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-3 | 2 Vehicle | Câmeras (CameraControlType) | visivel |  | regra geral R1, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:323 |
| vr-4 | 3 GimmickFix | Câmeras (CameraControlType) | trava |  | regra geral R4, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:316 |
| vr-5 | 4 GimmickMotion | Câmeras (CameraControlType) | trava |  | regra geral R4, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:316 |
| vr-6 | 5 GimmickOperate | Câmeras (CameraControlType) | acabamento |  | regra geral R7, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/menus.rs:62 |
| vr-7 | 6 Merchant | Câmeras (CameraControlType) | acabamento |  | regra geral R7, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/menus.rs:62 |
| vr-8 | 7 PhotoMode | Câmeras (CameraControlType) | acabamento |  | regra geral R7, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/menus.rs:62 |
| vr-9 | 8 Inventory | Câmeras (CameraControlType) | acabamento | visto numa versão anterior | R7 |
| vr-10 | 9 KeyTreasure | Câmeras (CameraControlType) | acabamento |  | regra geral R7, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/menus.rs:62 |
| vr-11 | 10 Event | Câmeras (CameraControlType) | acabamento | visto numa versão anterior | R6 |
| vr-12 | 11 MainMenu | Câmeras (CameraControlType) | acabamento | visto numa versão anterior | R7 |
| vr-13 | 12 ItemSearch | Câmeras (CameraControlType) | acabamento |  | regra geral R7, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/menus.rs:62 |
| vr-14 | 13 GameOver | Câmeras (CameraControlType) | acabamento |  | regra geral R7, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/menus.rs:62 |
| vr-15 | 14 ItemGet | Câmeras (CameraControlType) | acabamento | visto numa versão anterior | R7 |
| vr-16 | 15 FigureWindow | Câmeras (CameraControlType) | acabamento |  | regra geral R7, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/menus.rs:62 |
| vr-17 | Hold e variantes de arma | Estados da câmera do jogador que mudam a vista (os de andar, mirar e agachar contam na linha 0 Player) | visivel | visto numa versão anterior | R0 |
| vr-18 | OpticalScope | Estados da câmera do jogador que mudam a vista (os de andar, mirar e agachar contam na linha 0 Player) | visivel | visto numa versão anterior | R0 |
| vr-19 | Gimmick (GimmickType) | Estados da câmera do jogador que mudam a vista (os de andar, mirar e agachar contam na linha 0 Player) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-20 | Grappled | Estados da câmera do jogador que mudam a vista (os de andar, mirar e agachar contam na linha 0 Player) | visivel | visto numa versão anterior | R0 |
| vr-21 | PartnerRescue | Estados da câmera do jogador que mudam a vista (os de andar, mirar e agachar contam na linha 0 Player) | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-22 | TerrainUpWithPartner (2 estados) | Estados da câmera do jogador que mudam a vista (os de andar, mirar e agachar contam na linha 0 Player) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-23 | TerrainAction_2m e parentes | Estados da câmera do jogador que mudam a vista (os de andar, mirar e agachar contam na linha 0 Player) | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-24 | CAMERA_1 | Tipos de câmera de veículo (VehicleCameraController.TYPE) | visivel |  | regra geral R1, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:323 |
| vr-25 | CAMERA_10 | Tipos de câmera de veículo (VehicleCameraController.TYPE) | visivel |  | regra geral R1, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:323 |
| vr-26 | CAMERA_11 | Tipos de câmera de veículo (VehicleCameraController.TYPE) | visivel |  | regra geral R1, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:323 |
| vr-27 | CAMERA_12 | Tipos de câmera de veículo (VehicleCameraController.TYPE) | visivel |  | regra geral R1, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:323 |
| vr-28 | CAMERA_20 | Tipos de câmera de veículo (VehicleCameraController.TYPE) | visivel |  | regra geral R1, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:323 |
| vr-29 | CAMERA_21 | Tipos de câmera de veículo (VehicleCameraController.TYPE) | visivel |  | regra geral R1, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:323 |
| vr-30 | CAMERA_22 | Tipos de câmera de veículo (VehicleCameraController.TYPE) | visivel |  | regra geral R1, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:323 |
| vr-31 | CAMERA_24 | Tipos de câmera de veículo (VehicleCameraController.TYPE) | visivel |  | regra geral R1, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:323 |
| vr-32 | CAMERA_25 | Tipos de câmera de veículo (VehicleCameraController.TYPE) | visivel |  | regra geral R1, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:323 |
| vr-33 | CAMERA_50 | Tipos de câmera de veículo (VehicleCameraController.TYPE) | visivel |  | regra geral R1, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:323 |
| vr-34 | CAMERA_51 | Tipos de câmera de veículo (VehicleCameraController.TYPE) | visivel |  | regra geral R1, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:323 |
| vr-35 | FallenShelf | Peças que o jogador opera por dentro (GimmickType) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-37 | BarricadeShelf | Peças que o jogador opera por dentro (GimmickType) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-38 | ForwardCrawl | Peças que o jogador opera por dentro (GimmickType) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-39 | Crouch | Peças que o jogador opera por dentro (GimmickType) | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-40 | InstalledMachineGun | Peças que o jogador opera por dentro (GimmickType) | visivel |  | regra geral R3, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:320 |
| vr-41 | RunSequence2 | Peças que o jogador opera por dentro (GimmickType) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-42 | CorrelatedShutter | Peças que o jogador opera por dentro (GimmickType) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-43 | FloorBoard | Peças que o jogador opera por dentro (GimmickType) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-44 | GondolaL e GondolaR | Peças que o jogador opera por dentro (GimmickType) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-45 | ElevatorTrouble | Peças que o jogador opera por dentro (GimmickType) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-46 | DoorInAshleyHold | Peças que o jogador opera por dentro (GimmickType) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-47 | StaggerWithCarriedPartner | Peças que o jogador opera por dentro (GimmickType) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-48 | SteamAndValve | Peças que o jogador opera por dentro (GimmickType) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-49 | Andar e correr | Ações do jogador (Leon) | visivel | visto numa versão anterior | R0 |
| vr-50 | Agachar | Ações do jogador (Leon) | visivel | visto numa versão anterior | R0 |
| vr-52 | Mirar e atirar | Ações do jogador (Leon) | visivel | visto numa versão anterior | R0 |
| vr-53 | Recarregar | Ações do jogador (Leon) | visivel | visto numa versão anterior | R0 |
| vr-54 | Trocar de arma | Ações do jogador (Leon) | visivel | visto numa versão anterior | R0 |
| vr-55 | Granada | Ações do jogador (Leon) | visivel | visto numa versão anterior | R0 |
| vr-56 | Faca: golpe | Ações do jogador (Leon) | visivel | visto numa versão anterior | R0 |
| vr-57 | Faca: aparar | Ações do jogador (Leon) | visivel | visto numa versão anterior | R0 |
| vr-58 | Faca: cravada pelas costas | Ações do jogador (Leon) | visivel | visto numa versão anterior | R0 |
| vr-59 | Faca: golpe final no caído | Ações do jogador (Leon) | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-60 | Desviar (Avoid) | Ações do jogador (Leon) | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-61 | Chute e golpe corporal | Ações do jogador (Leon) | visivel | visto numa versão anterior | R0 |
| vr-62 | Quebrar caixa | Ações do jogador (Leon) | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-63 | Curar | Ações do jogador (Leon) | visivel | visto numa versão anterior | R0 |
| vr-64 | Agarrado: soltar | Ações do jogador (Leon) | visivel | visto numa versão anterior | R0 |
| vr-65 | Agarrado: ser solto por outro | Ações do jogador (Leon) | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-66 | Dano e queda | Ações do jogador (Leon) | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-67 | Queimado, congelado, eletrocutado | Ações do jogador (Leon) | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-68 | Morrer | Ações do jogador (Leon) | acabamento |  | regra geral R6, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/scenes.rs:28 |
| vr-69 | Porta comum | Ações do jogador (Leon) | visivel | visto numa versão anterior | R0 |
| vr-70 | Porta chutada | Ações do jogador (Leon) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-71 | Porta trancada | Ações do jogador (Leon) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-72 | Escada de mão | Ações do jogador (Leon) | visivel | visto numa versão anterior | R0 |
| vr-73 | Escada: escorregar | Ações do jogador (Leon) | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-75 | Saltar, descer e subir degrau | Ações do jogador (Leon) | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-76 | Pular janela | Ações do jogador (Leon) | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-77 | Pegar item | Ações do jogador (Leon) | visivel | visto numa versão anterior | R0 |
| vr-78 | Baú e caixa | Ações do jogador (Leon) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-80 | Ordem de perto e longe | Leon com a Ashley | visivel | visto numa versão anterior | R0 |
| vr-82 | Erguer e receber a Ashley | Leon com a Ashley | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-83 | Socorrer a Ashley caída | Leon com a Ashley | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-84 | Tirar a Ashley de quem a leva | Leon com a Ashley | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-85 | Porta a dois (GmDoubleInteract) | Leon com a Ashley | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-86 | Carregar a Ashley no colo | Leon com a Ashley | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-87 | Ajudar o Luis | Leon com a Ashley | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-93 | Relógio, cubos e portas dela | Ashley sozinha (cap. 9) | trava |  | regra geral R4, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:316 |
| vr-94 | Barco: embarcar e sair | Veículos | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-95 | Barco: dirigir pelos controles do headset | Veículos | visivel |  | ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:323 (a vista foi vista em v-s5) |
| vr-97 | Vagonete: subir e descer | Veículos | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-98 | Vagonete: atirar | Veículos | visivel |  | regra geral R1, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:323 |
| vr-100 | Jet ski | Veículos | visivel |  | regra geral R1, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:323 |
| vr-101 | Teleférico | Veículos | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-102 | Gôndola de carga | Veículos | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-103 | Elevadores (GmElevator) | Veículos | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-104 | Metralhadora fixa (GmInstalledMachineGun) | Armas fixas e máquinas | visivel |  | regra geral R3, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:320 |
| vr-105 | Canhão do castelo (GmCannonV2) | Armas fixas e máquinas | trava |  | regra geral R4, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:316 |
| vr-106 | Elevador do canhão (GmCannonLift) | Armas fixas e máquinas | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-108 | Torres automáticas do Krauser (GmMiniAutoTurret) | Armas fixas e máquinas | visivel | visto numa versão anterior | nada a operar |
| vr-109 | Catapultas | Armas fixas e máquinas | visivel | visto numa versão anterior | nada a operar |
| vr-111 | Interruptores com tempo | Armas fixas e máquinas | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-114 | Dois Gigantes e o alçapão | Chefes e lutas com ação própria | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-115 | Méndez, duas formas | Chefes e lutas com ação própria | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-116 | Garrador: cravada nas costas | Chefes e lutas com ação própria | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-118 | Krauser: luta de faca | Chefes e lutas com ação própria | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-119 | Krauser transformado | Chefes e lutas com ação própria | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-120 | Salazar | Chefes e lutas com ação própria | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-121 | Regeneradores e luneta térmica | Chefes e lutas com ação própria | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-123 | Saddler: último trecho e lança-foguetes | Chefes e lutas com ação própria | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-125 | Fuga com tempo | Chefes e lutas com ação própria | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-126 | GmChurchEmblemHolder: emblema da igreja | Enigmas com câmera ou corpo próprios | trava |  | regra geral R4, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:316 |
| vr-133 | GmShieldPuzzle: espadas e escudos | Enigmas com câmera ou corpo próprios | trava |  | regra geral R4, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:316 |
| vr-134 | GmPuzzleBooks: livros | Enigmas com câmera ou corpo próprios | trava |  | regra geral R4, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:316 |
| vr-135 | GmPuzzleChair2 e GmPuzzleLantern2 | Enigmas com câmera ou corpo próprios | trava |  | regra geral R4, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:316 |
| vr-136 | GmMarkMatchingPuzzle e GmPictMatchingPuzzle | Enigmas com câmera ou corpo próprios | trava |  | regra geral R4, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:316 |
| vr-137 | GmHoneyCombPuzzle | Enigmas com câmera ou corpo próprios | trava |  | regra geral R4, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:316 |
| vr-139 | GmCubeCase: caixa quadrada | Enigmas com câmera ou corpo próprios | trava |  | regra geral R4, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:316 |
| vr-140 | GmWeighingWeight: pesos | Enigmas com câmera ou corpo próprios | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-142 | GmHandDrill | Enigmas com câmera ou corpo próprios | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-143 | GmKeyHole e GmPadlock: chaves | Enigmas com câmera ou corpo próprios | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-144 | GmElectricDynamo e GmPowerSupplyLever: energia | Enigmas com câmera ou corpo próprios | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-145 | GmPainting e GmPeekThrough: olhar por | Enigmas com câmera ou corpo próprios | trava |  | regra geral R4, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:316 |
| vr-146 | GmInterstice (4 peças): frestas | Outras peças que prendem o corpo (MotionJackSupplier, da campanha) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-147 | GmPushMove: empurrar | Outras peças que prendem o corpo (MotionJackSupplier, da campanha) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-148 | GmFallingFloor (4 peças) e GmDrawbridge: chão que cede | Outras peças que prendem o corpo (MotionJackSupplier, da campanha) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-149 | GmRollingStone: pedra | Outras peças que prendem o corpo (MotionJackSupplier, da campanha) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-150 | GmRunSequence (2 e 3) | Outras peças que prendem o corpo (MotionJackSupplier, da campanha) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-151 | GmWindow, GmKickDoor, GmMotionDoor, GmLatchDoorLock, GmDoorBar, GmBigDoor | Outras peças que prendem o corpo (MotionJackSupplier, da campanha) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-152 | GmCoopMoveUp | Outras peças que prendem o corpo (MotionJackSupplier, da campanha) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-153 | GmHidingLocker | Outras peças que prendem o corpo (MotionJackSupplier, da campanha) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-154 | GmHoldHandle, GmLeverKeep | Outras peças que prendem o corpo (MotionJackSupplier, da campanha) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-155 | GmChandelier | Outras peças que prendem o corpo (MotionJackSupplier, da campanha) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-156 | GmTentacleAvoid | Outras peças que prendem o corpo (MotionJackSupplier, da campanha) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-157 | GmBlastFurnace (3 peças) | Outras peças que prendem o corpo (MotionJackSupplier, da campanha) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-158 | GmGrabbedCrane, GmLiftActing | Outras peças que prendem o corpo (MotionJackSupplier, da campanha) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-159 | GmSensorBomb: desarmar | Outras peças que prendem o corpo (MotionJackSupplier, da campanha) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-160 | GmPrincessCatchForce (3 peças) | Outras peças que prendem o corpo (MotionJackSupplier, da campanha) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-161 | GmLoopMotion, GmSimpleMotion, GmPlayerMoveMotion: cenas curtas | Outras peças que prendem o corpo (MotionJackSupplier, da campanha) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-162 | GmThrone, GmChair: sentar | Outras peças que prendem o corpo (MotionJackSupplier, da campanha) | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-163 | Maleta | Telas próprias | acabamento | visto numa versão anterior | R7 |
| vr-164 | Mapa | Telas próprias | acabamento |  | regra geral R7, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/menus.rs:62 |
| vr-165 | Mercador: comprar, vender, melhorar, trocar | Telas próprias | acabamento |  | regra geral R7, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/menus.rs:62 |
| vr-166 | Máquina de escrever (GmSavePoint) | Telas próprias | visivel |  | regra geral R2, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:345 |
| vr-167 | Tiro ao alvo | Telas próprias | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-168 | Exame de item e encaixe de pedras | Telas próprias | acabamento |  | regra geral R7, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/menus.rs:62 |
| vr-169 | Leitura de arquivo | Telas próprias | acabamento |  | regra geral R7, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/menus.rs:62 |
| vr-170 | Binóculo (GmViewPoint) | Telas próprias | trava |  | regra geral R4, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:316 |
| vr-171 | Fim de capítulo | Telas próprias | acabamento |  | regra geral R7, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/menus.rs:62 |
| vr-172 | Fim de jogo e continuar | Telas próprias | acabamento |  | regra geral R7, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/menus.rs:62 |
| vr-173 | Pausa e opções | Telas próprias | acabamento | visto numa versão anterior | R7 |
| vr-174 | Tutoriais | Telas próprias | acabamento |  | regra geral R7, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/menus.rs:62 |
| vr-175 | Aviso de item obtido | Telas próprias | acabamento | visto numa versão anterior | R7 |
| vr-176 | Cena da história (Event/Timeline) | Cenas | acabamento | visto numa versão anterior | R6 |
| vr-177 | Cena curta de peça (Gimmick/Portrayal) | Cenas | trava |  | regra geral R6, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/scenes.rs:28 |
| vr-179 | Vídeo (Movie): final | Cenas | acabamento |  | regra geral R7, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/menus.rs:62 |
| vr-180 | Olhar para um ponto (LookAt, GmCamera1Shot) | Cenas | acabamento |  | regra geral R6, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/scenes.rs:28 |
| vr-183 | Créditos | Cenas | acabamento |  | regra geral R7, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/menus.rs:62 |
| vr-184 | Interact | Botões da interação (InputKeyType) e comandos sem gesto | visivel | visto numa versão anterior | R0 |
| vr-189 | Shot | Botões da interação (InputKeyType) e comandos sem gesto | visivel |  | regra geral R3, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/player.rs:320 |
| vr-191 | Repetir (ButtonRapid) | Botões da interação (InputKeyType) e comandos sem gesto | visivel | visto numa versão anterior | R0: sacudir |
| vr-195 | O mesmo com a Ashley e o Luis colados na câmera | Defeitos de imagem achados nas fotos | visivel |  | regra geral RC, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/others.rs:78 |
| vr-198 | O mesmo: Leon, mercador e inimigos com rosto | Defeitos de imagem achados nas fotos | visivel |  | ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:630 (o mesmo conserto da Ashley e do Luis) |
| vr-201 | Capítulo Prólogo (0_1) | Começo de cada capítulo, por salto (só a chegada, e não o capítulo) | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-202 | Capítulo 1, começo (1_0) | Começo de cada capítulo, por salto (só a chegada, e não o capítulo) | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-205 | Capítulo 3 (1_3) | Começo de cada capítulo, por salto (só a chegada, e não o capítulo) | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-206 | Capítulo 4 (2_1) | Começo de cada capítulo, por salto (só a chegada, e não o capítulo) | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-216 | Capítulo 14 (5_2) | Começo de cada capítulo, por salto (só a chegada, e não o capítulo) | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |
| vr-217 | Capítulo 15 (5_3) | Começo de cada capítulo, por salto (só a chegada, e não o capítulo) | visivel |  | regra geral R0, ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/camera.rs:1 |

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
