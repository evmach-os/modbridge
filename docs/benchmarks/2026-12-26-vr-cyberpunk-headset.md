# VR no Cyberpunk 2077: primeiro teste no headset

26/12/2026. Cyberpunk 2077 2.51, Meta Quest 3 pelo Virtual Desktop (VirtualDesktopXR 1.1.0, 120 Hz), RTX 5090,
i7-13700KF, imagem do jogo em 2560x1440. Sessão de uns 7 minutos, com o headset na cabeça em 5.

## Tela virtual (F8 + T)

| O quê | Resultado |
| --- | --- |
| Do atalho até a imagem no headset | 0,6 s |
| Nitidez, cores e tamanho | aprovados por quem testou |
| F8 sozinho centraliza | sim |
| Geração de quadros do DLSS | suspensa uns 4 s depois do atalho, com a opção ainda ligada no menu |
| Falhas no log | nenhuma |

| Minuto | Jogo | Headset | Quadros do jogo pulados |
| --- | --- | --- | --- |
| 1 | 71 fps | 119 fps | 0 |
| 2 | 78 fps | 119 fps | 4 |
| 3 (provavelmente no menu) | 152 fps | 120 fps | 1 |
| 4 | 82 fps | 119 fps | 3 |

Com o headset fora da cabeça, a imagem para de ser enviada e o jogo segue normal (72 fps).

## Câmera pela cabeça (F8 + V)

- A câmera do jogo acompanhou a cabeça: 3.648 quadros, 3.647 com a cabeça, nenhuma falha.
- A direção do personagem ficou parada enquanto a imagem girou cerca de 66° para cada lado.
- **Defeito visto:** a tela ficava parada no lugar enquanto a câmera girava. Corrigido depois deste teste; falta ver no
  headset.

## Fluidez

Quem testou achou a imagem sem travadas, mas pouco fluida. O jogo entregava de 70 a 80 imagens por segundo num headset de
120 Hz, então parte delas se repetia. As opções do jogo tinham path tracing ligado e DLSS em Qualidade. 

No segundo teste, sem path tracing e com ray tracing, o jogo ficou em 82 fps, quase igual. A placa de vídeo trabalhava a
27%, a thread principal do jogo a 87% de um núcleo e o jogo todo ocupava 15 dos 24 núcleos lógicos: **quem limita é o
processador**. As threads do ModBridge somavam cerca de 9% de um núcleo. O custo dos ganchos dentro das threads do jogo não
foi medido.

### O jogo sem o mod

Medido no monitor por quem testou, sem geração de quadros, em 2560x1440 com DLSS em Qualidade:

| Opções | fps | Processador | Placa de vídeo |
| --- | --- | --- | --- |
| Path tracing | 89 | 100% | 77% |
| Só ray tracing | 92 | 103% | 56% |
| Tudo desligado | 106 | 87% | 46% |
| Tudo desligado e multidão Média | 116 | 89% | 49% |

O processador limita também sem o mod. Com o VR ligado foram 82 fps contra 92 na mesma opção, mas o lugar pode não ter sido
o mesmo: a diferença ainda não é uma medida do custo do VR.

## Segundo teste da câmera pela cabeça

A tela passou a ir junto com a cabeça. Defeitos vistos, com enjoo leve:

- **Tela alta demais:** o eixo do headset aponta de 10 a 14° para cima de quem olha reto. Corrigido: o centro passa a ser o
  olhar na hora de ligar ou de tocar no F8.
- **Imagem dupla em movimento:** o tempo entre ler a cabeça e a imagem ficar pronta era uma estimativa fixa. Corrigido: a
  câmera de cada imagem vem do próprio jogo. Falta ver as duas correções no headset.

## Terceiro e quarto testes da câmera pela cabeça

Com path tracing, 79 a 86 fps no jogo e 116 a 119 no headset.

- **Altura da tela:** aprovada.
- **Pose de cada imagem:** o jogo a informou em cerca de 95% dos quadros da câmera, 18 a 20 ms depois de a cabeça ser lida.
- **Imagem dupla:** só ao mexer a cabeça, nunca pelo mouse, e pior ao inverter o lado. Quatro opções foram comparadas no
  headset: a pose informada, a de 1 e a de 2 quadros antes, e a de 1 quadro depois. **A informada foi a melhor**, com a
  mistura aparecendo pouco e só em alguns movimentos. A de 1 quadro antes foi a pior.
- **Mudança depois do teste:** uma imagem isolada sem a pose não é mais posta pela estimativa; a anterior fica. Falta ver
  no headset.

## Ainda não medido

- Custo por quadro, com e sem VR na mesma cena.
- Carro, conversas, cenas, câmeras de vigilância e modo foto com a câmera pela cabeça.
- Ligar e desligar várias vezes seguidas, e trocar de save com o VR ligado.
