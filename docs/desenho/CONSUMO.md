# Consumo: os limites e como se mede

**Situação em 01/01/2027:** a 0.10.4 está dentro dos limites do programa ([medida](../benchmarks/2027-01-01-modbridge-0104.md)).

## Programa e bridge

| Situação | Processador | Memória |
| --- | --- | --- |
| **Modo ModBridge**, com ou sem jogo aberto, com a janela aberta ou na bandeja | até **2%** | menos de **256 MB** |
| **Studio** | sem limite fixo | sem limite fixo, mas medida |

- **2% é do processador inteiro**, como no Gerenciador de Tarefas, e o limite vale num computador de **8 núcleos lógicos**: até 0,16 de um núcleo.
- **A conta soma todos os processos do ModBridge**: programa, bridge e as páginas da tela (WebView2). Memória é a que só eles usam (bytes privados).
- **Fora da conta, mostrados à parte:** a DLL dentro do jogo e o motor da IA, que só roda se a pessoa ligar.

## Resposta

**Ideal: 99,9% abaixo de 5 ms. Teto: 8 ms.** Vale para o caminho do ModBridge, do pedido até a resposta. Não entram o passo do jogo, a internet entre jogadores e a IA.

## Dentro do jogo

8 ms por quadro aqui seria demais: a 120 quadros por segundo, o quadro inteiro tem 8,3 ms. Por isso o conector tem um limite próprio, muito menor.

| O que | Limite **(proposta)** |
| --- | --- |
| Processador, por quadro, sem VR e sem recursos ligados | até 0,5 ms em média, 2 ms no pior |
| Placa de vídeo, com tudo desligado | até 0,1 ms por quadro |
| Memória e memória de vídeo a mais no jogo | medidas por conector, comparadas com a versão anterior |
| VR, DLSS, quadros gerados | sem limite único: cada recurso mostra o próprio custo e o que devolve |
| Mod instalado com tudo desligado | sem diferença de quadros por segundo além da variação normal |

## Meta do jogo em VR

**Requisito do usuário (29/12): sempre abaixo de 16 ms por quadro, no total**, somando jogo, conector e ModBridge.

| Condição da medida | Valor |
| --- | --- |
| Imagem | **uma tela do headset (um olho)**, na resolução que ele pede; sem essa informação, 2064 x 2208 |
| Upscaler | desligado: resolução nativa |
| Quadros gerados | desligados |
| Tempo | do começo de um quadro ao começo do próximo, sem limite de quadros nem espera do headset |

- **Passa se** o **0,1% low** ficar abaixo de 16 ms (acima de 62,5 quadros por segundo), numa gravação de pelo menos 5 minutos com combate. O pior quadro e quantos passaram
  de 16 ms aparecem sempre, mesmo quando passa.
- **0,1% low** é a média dos quadros mais lentos, 1 em cada 1.000. O 1% low é o mesmo com 1 em cada 100. Os dois aparecem em ms e em quadros por segundo, e com o
  número de quadros usados: com menos de 10.000, o resultado avisa que é pouco.
- O tempo depende do jogo, da placa e da qualidade escolhida. A medida anota os três, e só se comparam gravações iguais neles.
- Não passou? O resultado mostra quanto é do jogo sozinho e quanto é nosso. Se o jogo sozinho já passa, levar ao usuário a qualidade em que cabe.
- **Os dois olhos são medidos à parte**, porque é o que a pessoa joga: o tempo do par e o limite do headset (11,1 ms a 90 Hz).

## Medir

`modbridge medir --segundos 60`, a tela **Desempenho** e o registro dos quadros lentos. A medida vai para `docs/benchmarks/`. Meça de novo quando mudar algo que pesa: a janela, a sala, ou o que
roda de tempos em tempos.

Uma chamada do Windows que demora alguns milissegundos (placas de rede, lista de processos) não roda com uma trava na mão nem nas threads que levam os pacotes.
