# O estado de cada item

Feito por `tools/abertura.py documento` em 31/12/2026 21:12. Não edite à mão: mude na ferramenta.

- **trava:** 29 feito, falta testar; 4 falta fazer; 30 não se sabe; 3 provado
- **visivel:** 1 recusado; 2 corrigido, falta testar; 150 feito, falta testar; 6 não se sabe; 21 provado
- **acabamento:** 26 feito, falta testar; 1 falta fazer; 1 provado

## Co-op

### Corrigido, falta testar (1)

| Item | O quê | Família | Peso | Tentativas | Prova, causa ou lugar |
| --- | --- | --- | --- | --- | --- |
| co-pecas-tiro | rochas, paredes, moinho e quadros que se quebram com tiro (doze tipos, sem a barreira): um quebra, some para os dois | pecas | visivel | recusado 1 vez | a barreira so mudava de passo: quem a quebra a vista e onBreak, e ela ficava de pe e matava o carro (../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/coop/things.rs:114) |

### Feito, falta testar (35)

| Item | O quê | Família | Peso | Tentativas | Prova, causa ou lugar |
| --- | --- | --- | --- | --- | --- |
| armario | o aldeão do armário sai quando sai no jogo do amigo |  | visivel | já foi provado, e o código mudou depois | v-r3d/roteiro.txt (leitura do jogo; a foto nao mostra o aldeao) |
| janela | o Leon e o amigo pulam a janela |  | visivel | já foi provado, e o código mudou depois | v-r3d/junta.png: de dentro para o telhado; a amiga chega ao mesmo lugar |
| adiante | quem tem save adiante volta ao capítulo do amigo |  | visivel | recusado 1 vez; 3 aberturas perdidas; 2 só para medir; já foi provado, e o código mudou depois | rodada/provas/adiante-2251.txt e .png: do 2_1 ao 1_1, anda 2,3 m e a tela fica clara por 25 s |
| golpes | o chute do Leon no corpo do amigo | Co-op: golpes | visivel | recusado 1 vez; 3 aberturas perdidas; 1 só para medir; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/chute-0050.png: chute giratorio (1000.900, IsFatalRoundKick verdadeiro) no Leon e no corpo do amigo em 100% dos quadros, maos a 8 e 6 cm, cabeca a 4 cm; numeros em chute-0050.txt |
| co-agarrada | o amigo e agarrado, se solta, e o outro ajuda | Co-op: corpo do amigo | visivel | 5 aberturas perdidas; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/casa-0308.txt |
| co-pega | o amigo pega a chave do chao e a usa no buraco da porta | Co-op: corpo do amigo | visivel | já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/r5b-1252.txt |
| co-frente | atirar, recarregar, trocar de arma e faca, vistos de frente | Co-op: corpo do amigo | visivel | 4 aberturas perdidas; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/frente-0324.txt |
| co-parado | corpo do amigo parado longe da câmera segue em até 2 s | Co-op: corpo do amigo | visivel | recusado 1 vez; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/parado-0038.txt (registro do mod): a 35 m, 13 s parado e de costas para a camera, o corpo seguiu as 3 mudancas; no lugar certo em ate 1,4 s em duas e ate 2,3 s em uma (o registro sai a cada 2 s). A leitura do roteiro pegou outra pessoa e nao vale |
| co-porta-solta | o portao 537658119 aberto e solto por 15 s, sem tremer (a porta 537658099 ja foi provada em 30/12) | Co-op: portas e peças | visivel | 1 abertura perdida; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/botao-0327.txt |
| co-porta-inimigo | porta aberta por inimigo ou por cena vale para os dois | Co-op: portas e peças | visivel | 2 aberturas perdidas; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/porta-0318.txt |
| co-torre | o item da torre continua ao alcance do amigo depois que o piso cai (D9) | Co-op: portas e peças | trava | já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/botao-0327.txt |
| co-agua | o amigo anda perto da água sem ser levado de volta (D13) | Co-op: portas e peças | trava | recusado 1 vez; 1 abertura perdida; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/lago-0113.txt: convidado, a 49 m de quem hospeda, andou 33 m no cais em 32 s, 358 leituras, nenhum salto |
| co-dupla | a peça que o Leon faz em dupla com a Ashley (GmDoubleInteract) fica feita nos dois jogos | Co-op: portas e peças | trava | 3 aberturas perdidas; 2 só para medir; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/dupla-0451.txt |
| co-barco | os dois no barco: um dirige, o outro atira o arpão (D17) | Co-op: veículos e armas fixas | trava | 2 aberturas perdidas; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/barco-0119.png: ele dirige 32,9 m com ela a 2 m; ela dirige 37 m e o barco dele segue 1,5 m atras (pior 2,7), a zero ao parar; sem o leme ele ergue e atira o arpao (0.105 a 0.125). Aberta com o bilhete anterior, depois de a ferramenta recusar. A luta com o Del Lago nao foi vista |
| co-jetski | jet ski com os dois | Co-op: veículos e armas fixas | trava | 3 aberturas perdidas; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/jetski-0446.txt |
| co-vagonete | no vagonete em movimento, os dois andam juntos no mesmo ritmo | Co-op: veículos e armas fixas | trava | 5 aberturas perdidas; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/vagonete-2344.txt: de 8 m a frente para 3,0 m, e de 7,5 m atras para 2,8 m, em 5,5 s, sem salto; foto dos dois em vagonete-dois.png |
| co-fixas | o canhão ocupado por um só | Co-op: veículos e armas fixas | visivel | 6 aberturas perdidas; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/canhao-0523.txt |
| co-ashley | a Ashley levada, carregada e socorrida igual nos dois jogos | Co-op: companheiros | trava | recusado 1 vez; 3 aberturas perdidas; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/ashley-0227.txt |
| co-luis | o Luis igual nos dois jogos | Co-op: companheiros | visivel | 1 abertura perdida; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/luis-0314.txt |
| co-dois-pcs | duas pessoas de verdade, em dois computadores | Co-op: só a pessoa testa | trava |  | ../modbridge-conectores/conectores/residentevil4remake/rust/dll/src/link.rs:1 |
| co-longe | o inimigo que nasce longe vai para onde o outro jogador o tem | Co-op: inimigos | visivel | recusado 1 vez; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/r7b-0159.txt: nasceu a 62,9 m e estava no lugar de quem hospeda em 0,8 s; outro foi 20,6 m em 0,3 s e ficou 4 s la (12 leituras a 7 cm). A volta nao valeu: o inimigo estava emprestado ao Leon (fita: 26 ms no lugar novo) |
| vr-em-obras | a tela Jogar mostra o VR do RE4 como em desenvolvimento, desligado no começo | Lançamento | visivel | já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/vr-em-obras-1245.png: ModBridge.exe 0.10.0, Monitor escolhido no começo, VR (em desenvolvimento) ao lado |
| co-chao | o golpe no inimigo caido, no corpo do amigo | Co-op: golpes | visivel | recusado 1 vez; 4 aberturas perdidas; já foi provado, e o código mudou depois | ../modbridge-testes/rodada/provas/r15a-2/roteiro.txt |
| co-final | o golpe final com a faca, no corpo do amigo | Co-op: golpes | visivel | recusado 1 vez; 1 abertura perdida; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/golpes-assiste.png e .txt: o amigo faz a facada e o golpe final, vistos pelo Leon; junto com o Leon fica a 1 a 11 cm (v-e23-0027) |
| co-esquiva | a esquiva no corpo do amigo | Co-op: golpes | visivel | 1 abertura perdida; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/golpes-assiste.png e .txt: o amigo desvia, visto pelo Leon |
| co-botao | o amigo puxa alavanca ou aperta botao, e vale para os dois | Co-op: portas e peças | visivel | 1 abertura perdida; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/botao-0327.txt |
| co-socorro | a Ashley caida: o convidado a ve no chao e a socorre, e ela levanta nos dois jogos | aliada | visivel | recusado 1 vez; 1 abertura perdida; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/socorro-0237.png e .txt |
| co-ashley-colo | a Ashley no colo do inimigo que a leva: a pose dela e a dele, vista pelo convidado | co-ashley | visivel | 1 abertura perdida | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/ashley-colo-0530.txt |
| co-metralhadora-inimigo | com um dos dois na metralhadora, o inimigo não a toma; e a que o inimigo usa vale para os dois | Co-op: portas e peças | visivel | 2 aberturas perdidas; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/inimigo-arma-0359.txt |
| co-regiao | no elevador para o cais da fuga, quem desceu e quem ficou em cima continuam na mesma sala (areas 59 e 69) | Co-op: lugares | visivel | já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/jetski-0446.txt |
| co-veiculo-fica | ninguem e tirado do veiculo pela sala (barco, jet ski, vagonete) | veiculos | trava | 2 aberturas perdidas; 1 só para medir; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/vagonete-0752.txt |
| co-agulha | a agulha do trilho do vagonete: um atira, muda para os dois | veiculos | trava | 3 aberturas perdidas; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/vagonete-0752.txt |
| co-dellago-convidado | Del Lago, como convidado: o chefe nasce, nada como no de la, e a vida e uma so | chefes | trava | recusado 1 vez; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/dellago-convidado-0838.txt |
| co-barril | o barril vermelho estourado por um some para os dois (no trilho do vagonete, quem nao o tira morre) | pecas | trava | 1 abertura perdida; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/vagonete-0752.txt |
| co-barreira | a barreira do trilho do vagonete, quebrada por um, quebra para os dois | pecas | trava | já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/vagonete-0752.txt |

### Falta fazer (1)

| Item | O quê | Família | Peso | Tentativas | Prova, causa ou lugar |
| --- | --- | --- | --- | --- | --- |
| co-fim-direto | fim de jogo pedido direto pelo jogo (trilho errado, engolido pelo Del Lago, tempo esgotado): o que acontece com a sala | morte | trava |  |  |

### Provado (6)

| Item | O quê | Família | Peso | Tentativas | Prova, causa ou lugar |
| --- | --- | --- | --- | --- | --- |
| sobra | o inimigo que sobra sai do mundo e volta com a mesma vida |  | visivel | 1 abertura perdida | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/sobra-1304.txt e a fita fita-1798732945007.jsonl: saiu do mundo em 1,8 s, de perto continuou fora, voltou com 432 de 828 (a amiga anunciou 720 de 1380, os mesmos 52%), e morreu junto em 0,3 s |
| morte | a morte sem golpe registrado chega ao outro jogo |  | visivel |  | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/sobra-1302.txt: 4 de 4 cairam no jogo dela em 0,9 s, 7 e 7 no fim, 0 diferencas |
| co-sino | quem hospeda volta depois do sino, com os inimigos certos | Co-op: história | trava | 2 aberturas perdidas | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/sino-1302.txt: caiu, assistiu, o sino tocou, a cena acabou, e ele voltou vivo ao lado da amiga e andou. Dois aldeoes de outra area, a 90 m, ficam so no jogo simulado |
| co-mercador | os pedidos do mercador valem para os dois | Co-op: história | visivel | 1 abertura perdida | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/vagonete-2339.txt: nos dois sentidos, de novo com o codigo final |
| co-dellago | Del Lago, hospedando: os dois no barco, e a vida do chefe e uma so | Co-op: chefes e golpes | trava | recusado 1 vez; 2 aberturas perdidas; 1 só para medir | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/dellago-0655.txt |
| co-dellago-fim | Del Lago, hospedando: a luta acaba com o golpe da amiga e o jogo chega ao fim do capitulo | chefes | trava |  | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/dellago-fim-0814.txt |

## Monitor

### Corrigido, falta testar (1)

| Item | O quê | Família | Peso | Tentativas | Prova, causa ou lugar |
| --- | --- | --- | --- | --- | --- |
| dlss | trocar o tamanho do DLSS com o jogo aberto vale na hora |  | visivel | recusado 1 vez | campanha-vr/v-s12/saida.txt 17:18:03: a placa parou ao entrar no 3D |

### Feito, falta testar (1)

| Item | O quê | Família | Peso | Tentativas | Prova, causa ou lugar |
| --- | --- | --- | --- | --- | --- |
| painel | painel F8+S nos três níveis, no monitor |  | visivel | já foi provado, e o código mudou depois | trancas/painel-jogo.png |

## VR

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

### Provado (17)

| Item | O quê | Família | Peso | Tentativas | Prova, causa ou lugar |
| --- | --- | --- | --- | --- | --- |
| vr-178 | Vídeo (Movie): abertura | Cenas | acabamento |  | R7: em tela, igual nos dois olhos (foto v-s11) |
| vr-194 | Corpo da amiga em cima dos olhos (o pano azul) | Defeitos de imagem achados nas fotos | visivel |  | RC: some a 0 e 30 cm, aparece a 45, 60 e 61 cm, igual nos dois olhos (fotos v-s3); falta a travessia bem devagar, a sombra e a arma |
| vr-196 | O rosto do segundo olho com a pose antiga: Ashley | Defeitos de imagem achados nas fotos | visivel |  | certo parada, de perto e virando, com DLSS (fotos v-s9) |
| vr-197 | O mesmo: Luis falando | Defeitos de imagem achados nas fotos | visivel |  | certo nos dois olhos, com DLSS (fotos v-s10) |
| vr-200 | Capítulo Jogo novo, no Normal (chave 1) | Começo de cada capítulo, por salto (só a chegada, e não o capítulo) | visivel |  | R0: cena de abertura, vídeo e Leon andando, nos dois olhos (fotos v-s11); as cenas foram puladas depois de 25 s |
| vr-203 | Capítulo 1 (vila) (1_1) | Começo de cada capítulo, por salto (só a chegada, e não o capítulo) | visivel |  | R0 |
| vr-204 | Capítulo 2 (1_2) | Começo de cada capítulo, por salto (só a chegada, e não o capítulo) | visivel |  | R0 |
| vr-207 | Capítulo 5 (2_2) | Começo de cada capítulo, por salto (só a chegada, e não o capítulo) | visivel |  | R0 |
| vr-208 | Capítulo 6 (2_3) | Começo de cada capítulo, por salto (só a chegada, e não o capítulo) | visivel |  | R0 |
| vr-209 | Capítulo 7 (3_1) | Começo de cada capítulo, por salto (só a chegada, e não o capítulo) | visivel |  | R0 |
| vr-210 | Capítulo 8 (3_2) | Começo de cada capítulo, por salto (só a chegada, e não o capítulo) | visivel |  | R0 |
| vr-211 | Capítulo 9 (3_3) | Começo de cada capítulo, por salto (só a chegada, e não o capítulo) | visivel |  | R0 |
| vr-212 | Capítulo 10 (4_1) | Começo de cada capítulo, por salto (só a chegada, e não o capítulo) | visivel |  | R0 |
| vr-213 | Capítulo 11 (4_2) | Começo de cada capítulo, por salto (só a chegada, e não o capítulo) | visivel |  | R0 |
| vr-214 | Capítulo 12 (4_3) | Começo de cada capítulo, por salto (só a chegada, e não o capítulo) | visivel |  | R0 |
| vr-215 | Capítulo 13 (5_1) | Começo de cada capítulo, por salto (só a chegada, e não o capítulo) | visivel |  | R0 |
| vr-218 | Capítulo 16 (5_4) | Começo de cada capítulo, por salto (só a chegada, e não o capítulo) | visivel |  | R0: por salto direto (s10); a pausa da s8 e da s9 vinha de saltar no meio de uma cena |

## Conectores

### Falta fazer (3)

| Item | O quê | Família | Peso | Tentativas | Prova, causa ou lugar |
| --- | --- | --- | --- | --- | --- |
| con-mudar | os 7 conectores mudam para o modbridge-conectores | Lançamento | trava |  | procurei a pasta conectores/ de lá está vazia e o repositório não tem commit, 30/12; o script mudanca.py existe e foi ensaiado às 11h, antes das mudanças da tarde |
| con-publicar | modbridge-conectores no GitHub, com a versão dos 7 jogos e o catálogo no ar | Lançamento | trava |  | procurei sem commit nem endereço no git do repositório, 30/12 |
| con-instalar | baixar do repositório publicado e instalar de verdade, antes da tag v0.10.0 | Lançamento | trava |  | procurei depende de con-publicar; o ensaio com repositório de mentira passou em 30/12, 11h (../modbridge-conectores/conectores/RELATO.md) |

## co-op

### Feito, falta testar (3)

| Item | O quê | Família | Peso | Tentativas | Prova, causa ou lugar |
| --- | --- | --- | --- | --- | --- |
| co-metralhadora | a metralhadora fixa ocupada por um só dos dois jogadores |  | visivel | 1 abertura perdida; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/metralhadora-0338.txt |
| co-vagonete-sobe | subir no vagonete com o Luis, como quem joga, e a chegada |  | trava | recusado 2 vezes; 1 conserto não resolveu; 8 aberturas perdidas; já foi provado, e o código mudou depois | D:/Repositorios/EvMach-Vertentes/modbridge-testes/rodada/provas/vagonete-0752.txt |
| co-agarrao-queda | o agarrao de um inimigo no amigo nao derruba o jogo de quem hospeda | agarrao | trava | recusado 1 vez; 1 só para medir; já foi provado, e o código mudou depois | ../modbridge-testes/rodada/provas/r15a-2/roteiro.txt |

### Falta fazer (1)

| Item | O quê | Família | Peso | Tentativas | Prova, causa ou lugar |
| --- | --- | --- | --- | --- | --- |
| co-alvo-nota | o inimigo escolhe quem ataca por nota (perto, dano, frente, cansaco), com a peca do Kit |  | acabamento |  | procurei coop.rs:964 usa mb_coop::prey, so distancia; a peca aim.rs esta na sessao do Dark Souls, sem commit |

### Provado (2)

| Item | O quê | Família | Peso | Tentativas | Prova, causa ou lugar |
| --- | --- | --- | --- | --- | --- |
| co-portao-vila | o portao grande da entrada da vila (GmBigDoor), aberto por um, fica aberto para os dois | portas | visivel | recusado 1 vez; 3 aberturas perdidas | ../modbridge-testes/rodada/provas/r15d-1/folha.jpg |
| co-cena-original | nas cenas aparecem os personagens originais, e nao o policial | cenas | visivel | recusado 1 vez; 1 abertura perdida | ../modbridge-testes/rodada/provas/r15e-1/folha.jpg |
