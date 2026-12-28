# VR no Cyberpunk: DLSS, Reprojeção e Reflex

RTX 5090, path tracing, 4128×2208 para os dois olhos, headset simulado a 120 Hz, na mesma cena parada. Uma rodada de uns 5 s por
linha, e 9 saltos da mão. Sem a transmissão de um headset de verdade, que soma atraso. "Mão" é do salto do controle até a imagem mudar,
pelo meio das amostras; "idade", de quando o jogo leu a cabeça até a imagem aparecer.

| Modo | Reflex | Reais/s | Imagens/s | Processador | Placa | Idade | Mão |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Nativa | desligado | 29 | 29 | 47 ms | 32 ms | 127 ms | 167 ms |
| Nativa | do mod | 28 | 28 | 21 ms | 32 ms | 54 ms | 83 ms |
| DLSS do jogo | do jogo | 58 | 58 | 21 ms | 16 ms | 34 ms | 58 ms |
| DLSS do mod | desligado | 59 | 59 | 28 ms | 16 ms | 63 ms | 83 ms |
| DLSS do mod | do mod | 60 | 60 | 20 ms | 15 ms | 32 ms | 50 ms |
| DLSS do mod e Reprojeção | do mod | 57 | 120 | 19 ms | 16 ms | 34 ms | 50 ms |

Sem Reflex, o tempo de processador inclui ele parado, com a fila da placa cheia.

## Qual espera, no modo desempenho com Reprojeção

| Espera | Reais/s | Uso da placa | Idade | Mão |
| --- | --- | --- | --- | --- |
| nenhuma | 57 | 98% | 64 ms | 92 ms |
| do driver (do mod ou do jogo) | 43 | 78% | 27 ms | 50 a 58 ms |
| do ModBridge | 56 | 98% | 34 ms | 54 a 58 ms |

O driver conta também o segundo olho e os quadros gerados, e segura demais. Com dois olhos do jogo as duas empatam. Por isso o modo
desempenho usa a do ModBridge, e o de qualidade, a do driver.

## Como não medir

O medidor da mão copiava o olho inteiro 120 vezes por segundo, na fila do jogo, e derrubava os quadros do que estava medindo. Agora
copia só onde a mão passa, e descarta o salto em que ela não aparece.
