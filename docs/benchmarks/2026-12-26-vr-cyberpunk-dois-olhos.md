# Dois olhos no Cyberpunk 2077 — 26/12/2026

Primeira vez com o jogo aberto. **Sem headset na cabeça de ninguém:** o jogo usou o headset simulado (`mb-vr-sim`), que
move a cabeça num roteiro e grava o que cada olho veria.

i7-13700KF, RTX 5090, jogo 2.51 em 2560x1440, path tracing, DLSS em Qualidade com Ray Reconstruction, 120 Hz.

## Resultado

- **Cada olho recebe a sua imagem**, de 1280x1440, desenhada pelo jogo numa só simulação. Luz, sombra e reflexo batem entre
  os dois na cena vista (rua de dia, a pé).
- **Desempenho:** 79 fps no jogo e 120 no headset, no minuto medido, com a placa em cerca de 85%. Antes, com uma imagem
  só, foram 79 a 86 fps. O lugar não era o mesmo, então não é ainda uma medida do custo.
- **Imagem dupla:** nenhuma nas imagens gravadas com a cabeça girando.
- **Pose:** erro de no máximo **0,01°** em 15 pares de imagens, com a cabeça a até 89°/s e invertendo de lado
  (`conferir`, do `mb-vr-sim`). Contraprova: dando a cada imagem a pose da anterior, a mesma conta acusa até 1,83°.
- **Ligar e desligar:** 21 trocas seguidas, uma a cada segundo e pouco, sem falha e sem reiniciar o jogo.
- **Menu de pausa:** chega como uma tela parada, legível.

## Qualidade e desempenho

No mesmo lugar da rua, trocando de modo a cada 10 s, duas vezes cada um. Sem quadros intermediários, sem fotos e sem ninguém
compilando:

| Modo | Parado | Andando | Placa por quadro (parado / andando) | Uso da placa |
| --- | --- | --- | --- | --- |
| Qualidade (`full`): o jogo desenha os dois olhos | 66 e 70 fps | 64 e 63 fps | 10,5 / 11,7 ms | 74 a 81% |
| Desempenho (`depth`): desenha um, o outro é reconstruído | 78 e 81 fps | 75 e 73 fps | 9,5 / 10,3 ms | 78 a 84% |

- **O `depth` rendeu 17% a mais**, parado e andando.
- **E tem mais pontos por olho.** O DLSS entrega 2560x1440 nos dois modos. No `full` cada olho fica com 1280x1440. No `depth` o
  olho principal usa cerca de 1595x1291 (conta pela lente), 12% a mais no total, e o outro sai dele. Eram 1843x1291 antes de a
  lente abrir para o lado do outro olho, que sem isso perdia o antebraço e o canto do teto do carro. Os fps não caíram.
- **Contra o jogo sem VR**, com a lente nova, no mesmo lugar, parado, duas vezes cada, contando os quadros do próprio jogo:
  sem VR 78 e 78 fps; `depth` 81 e 84; `full` 67 e 69.
- A placa não chega a 100% nem sem VR (75%): o limite é do jogo, no processador. A thread principal dele passa a maior parte do
  tempo esperando, num laço dele mesmo. Nosso código aparece em 1% ou menos das amostras das threads mais ocupadas.
- Reconstruir o outro olho custa 0,25 ms de placa, medido no jogo.
- **Trocar com F8 + D:** quatro trocas gravadas com a cabeça girando, nenhuma imagem sem relevo. A imagem fica parada por
  cerca de 50 ms, e por 350 ms na primeira ida para o `depth`.

## Quadros entre os do jogo

A última imagem do jogo é refeita, a cada quadro do headset, para onde a cabeça está: profundidade para a posição, vetores de
movimento para o que se mexe.

No jogo, com a cabeça balançando 15° para cada lado. Um minuto cada:

| Modo | Imagens diferentes por segundo, sem | com | Jogo, sem → com |
| --- | --- | --- | --- |
| `full` | 74 | **120** | 73 → 72 fps |
| `depth` | 91 | **120** | 84 → 85 fps |

- Custa 0,17 ms de placa por quadro. Ninguém compilava nesses minutos.
- **Ligar e desligar** pela opção do menu do jogo vale na hora, sem reiniciar.
- **Imagem dupla:** nenhuma, girando a 170°/s nem andando, nos dois modos.

Teste sintético: a cabeça vai e volta (1,5 Hz, 8 cm e 14° para cada lado), uma caixa anda a 1,5 m/s, o jogo faz 72 e o headset
120. Pontos errados em relação à cena de verdade, média de 40 quadros, com a inversão dentro:

| O que o olho vê | Média | Pior quadro |
| --- | --- | --- |
| A imagem parada até a próxima | 2,37% | 5,74% |
| Só a profundidade | 1,91% | 4,10% |
| **Profundidade e vetores** | **0,19%** | **0,49%** |

**Por que não os quadros da DLSS-G ou do FSR:** eles ficam entre duas imagens prontas, então a última espera e o atraso sobe em
cerca de uma imagem do jogo; a cabeça de cada um seria a de um instante que já passou; e sobem num ritmo que não é o do headset.
É uma conclusão pela forma como funcionam: esse caminho não foi medido.

## Defeitos

- **HUD:** sai no mesmo ponto das duas metades, e as lentes são diferentes: no headset ficaria duplicado.
- **Borda preta** ao virar rápido, de uns 3°. Corrigida: o jogo desenha 3° a mais por lado, e a
  borda não apareceu mais com a cabeça a 41°/s. A nitidez cai um pouco, porque os mesmos pontos cobrem mais ângulo.
- **Nitidez:** 1280x1440 por olho é menos do que o headset mostra.

## Corrigido no caminho

A busca de memória para um gancho levava de 0,3 a 2,7 s, e a preparação dos dois olhos chegava depois de o jogo criar o
vídeo. Agora leva 4 ms ao todo.

## Só o headset confirma

Conforto, escala, foco dos olhos, nitidez e o atraso de verdade.
