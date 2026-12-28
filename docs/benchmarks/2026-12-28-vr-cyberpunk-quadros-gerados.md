# VR no Cyberpunk 2077: quadros gerados

28/12/2026. Cyberpunk 2077 2.51, RTX 5090, i7-13700KF, headset simulado a 120 Hz, os dois olhos em 4128x2208, path tracing, DLSS e
baixa latência do ModBridge. Duas sessões, 6 segundos por medida, parado na mesma rua.

| | Desligados | NVIDIA | Reprojeção 1:1 |
| --- | --- | --- | --- |
| Imagens no headset, por segundo | 58 | 120 | 120 |
| Quadros reais do jogo, por segundo | 58 | 52 | 54 |
| Entre quadros do jogo | 17,3 ms | 19,1 e 19,6 ms | 19,1 e 18,3 ms |
| Placa de vídeo por quadro | 16,2 e 15,7 ms | 18,3 e 17,7 ms | 17,6 e 16,7 ms |
| Processador por quadro | 19,5 e 21,7 ms | 18,0 e 19,3 ms | 18,1 e 19,6 ms |
| Idade da imagem ao aparecer | 33,3 e 33,4 ms | 34,0 e 37,3 ms | 35,9 e 37,9 ms |

- A idade da NVIDIA não conta a espera da imagem nova enquanto a do meio aparece: some um quadro do headset, 8,3 ms.
- Cada quadro do jogo teve exatamente uma imagem do meio (364 em 7 segundos).
- A geração roda na fila de cálculo da placa. Na fila de desenho, o jogo caía para 44 quadros reais por segundo, com 21 ms de placa.

Falta: headset de verdade, outras placas e uma cena com luta.
