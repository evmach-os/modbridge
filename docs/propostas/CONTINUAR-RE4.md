# Resident Evil 4 remake: onde o trabalho parou (30/12, 17:15)

Para continuar em qualquer computador. O plano inteiro está em [PLANO-UNIFICADO.md](PLANO-UNIFICADO.md); as regras, no [AGENTS.md](../../AGENTS.md) (7 e 8). A segunda pessoa
dos testes é sempre simulada: duas pessoas de verdade ainda não jogaram.

## Visto no jogo nas últimas aberturas (não repetir, a não ser que o código mude)

- Os dois no 1_1; ninguém some com quem hospeda caído; onda nova, Dr. Salvador e sino com quem hospeda caído.
- O amigo abre a porta da Insígnia com a pessoa parada; o aviso "O lugar não carregou" aparece uma vez só.
- Guarda com a faca e facada: o corpo do amigo acompanha. A mão ainda fica de 15 a 30 cm fora em alguns momentos; não segura a versão.
- VR: capítulo 16 e o rosto do Luis nos dois olhos.
- Quem cai e volta à vida.
- O inimigo que sobra sai do mundo e volta com a mesma vida (0,3 s); com quem hospeda caído, todos voltam; a morte sem golpe registrado chega ao outro jogo (0,9 s).
- O aldeão do armário sai nos dois jogos (0,3 s) e morre junto. Visto na leitura do jogo; a foto não mostra o aldeão.
- O Leon pula a janela da casa, de dentro para o telhado, e o amigo chega ao mesmo lugar. Do telhado para dentro o jogo não ofereceu o pulo: sem prova de que ofereça.

## A ordem agora (decidido pelo usuário em 30/12)

**v0.10.0 = co-op completo. v0.10.1 = VR. v0.10.2 = o que era da v0.10.1.** O trabalho do VR para até a v0.10.0 sair; só a conferência de que o co-op funciona com alguém em VR continua.
A situação de cada item, hoje, está em [ESTADO-RE4.md](ESTADO-RE4.md); o que segue é de 30/12, 17:15.

## Falta no co-op

1. Aldeões atrás do amigo no telhado: falhou duas vezes. Causa vista na gravação: o mod escolhia pela menor distância em linha reta, e a volta até a escada passa
   mais perto do Leon. **Consertado e testado no código** (`mb-coop`, `prey`); falta ver no jogo.
2. Chute, golpe no chão, golpe final e esquiva.
3. Quem tem save adiante voltar ao capítulo do amigo.

## Falta no VR (v0.10.1)

De 218 itens: 17 provados, 32 vistos antes, 1 errado, 168 sem prova. A regra das câmeras 3, 4 e 5, metralhadora, canhão, lasers e binóculo está escrita e testada, sem ter sido
vista. Trocar para o DLSS do
mod em Quality com o jogo aberto deixava a imagem em Performance. O primeiro conserto é suspeito de ter parado a placa de vídeo na única vez em que o VR completo foi
ligado com o jogo aberto (17:18): o jogo travou, e o Windows não conseguiu encerrar o processo. O novo só avisa o motor depois de 60 imagens no tamanho errado, com a tela
parada: **testado no código, sem ser visto no jogo**. É a primeira coisa a conferir.

O headset simulado não aparece quando o jogo abre como administrador: o OpenXR ignora `XR_RUNTIME_JSON` nesse nível. `tools/janela-isolada.ps1` agora abre sempre em nível normal.

## Falta para a v0.10.0

- Testes inteiros do ramo em 30/12, 18:40: C# com 2387 passando e nenhuma falha. Rust: as duas falhas do código (Skyrim e Minecraft sem o `coop.menu`) foram corrigidas; 41 testes
  que abrem janela falharam porque ninguém tinha entrado no Windows: **falta repetir esses** com a conta aberta.
- Mover os conectores para o repositório deles, PR, `main`, publicar, instalar de verdade e só então a tag.

## Onde ficam as peças raras (lido do jogo em 31/12)

Pela árvore de cenas: `Environments/stNN_NNN/gimmick_stNN_NNN`. Vale para o salto de capítulo mais `leva` até o lugar.

| Peça | Ambiente | Lugar |
| --- | --- | --- |
| Jet ski (`GmJetSki`) | st59_900 | -304; 23; -186 |
| Peça em dupla (`GmDoubleInteract`) | st52_202 | 122; 24; 16 |
| Barcos do lago (`GmBoat`) | st46_900 | 286; -8; 134 e 232; -8; 57 |
| Vagonetes (`GmRailCar`) | st55_900 | 448; -33; -314 e outros 35 |

## Mods que servem de guia (nunca de dependência)

| Mod | O que se sabe | Serve para |
| --- | --- | --- |
| [REFramework](https://github.com/praydog/REFramework) (MIT) | Já é o nosso guia do sistema de tipos e do segundo olho | Motor e VR |
| [Multiplayer Mod, de claybtv](https://www.nexusmods.com/residentevil42023/mods/6539) | Co-op da campanha para dois. Notícias falam em inimigo que trava, inventário que pausa o jogo do outro e Del Lago instável. Código, licença e o que ele exige: não conferidos, a página recusa leitura automática | Comparar o que é difícil no co-op |
