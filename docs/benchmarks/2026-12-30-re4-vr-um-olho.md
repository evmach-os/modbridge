# Resident Evil 4 em VR, um olho a 2064 x 2208

Meta neste computador (Xeon E5-2680 v4 e RTX 3080 Ti): 99,9% dos quadros abaixo de 20 ms, com um olho a 2064 x 2208, sem upscaler e sem quadros gerados. **Ainda não foi cumprida.**

`modbridge medir --segundos 190`, com o bridge e o conector em Release, headset simulado a 120 Hz, computador livre e a praça da vila em combate: os aldeões do jogo e mais 8, até
34 vivos. O tamanho da imagem e a falta de upscaler foram conferidos na foto e no motor. O tempo na tela de morte fica fora da conta.

| | Quadros | Média | Abaixo de 20 ms | 0,1% low | Pior | Conector, média e pior |
| --- | --- | --- | --- | --- | --- | --- |
| Só, cabeça aos saltos | 12.190 | 14,9 ms | 97,72% | 29,5 ms | 35,5 ms | 0,54 e 6,3 ms |
| Só, cabeça girando devagar | 12.587 | 15,2 ms | 97,04% | 28,7 ms | 36,2 ms | 0,55 e 5,9 ms |
| Com um amigo simulado, aos saltos | 11.248 | 15,7 ms | 94,63% | 29,5 ms | 35,4 ms | 1,86 e 12,3 ms |
| Com um amigo simulado, devagar | 11.773 | 16,1 ms | 93,47% | 31,4 ms | 41,2 ms | 1,86 e 12,2 ms |

- **Quem segura é o processador**, com a placa a 36-39%. Dos 14,6 ms da passada do motor, 4,2 são os scripts do jogo (`UpdateBehavior`), 1,8 é esperar o
  desenho, 1,1 são as animações e 1,0 é começar o desenho. O jogo usa 6,4 núcleos.
- **Só, o conector não é a causa:** dos 44 piores quadros que o registro guardou, nenhum ficaria abaixo de 20 ms sem ele.
- **O amigo custa 1,3 ms por quadro** e tira de 3 a 4 pontos dos quadros abaixo de 20 ms. Dos 44 piores, 9 ficariam abaixo sem o conector.
  Quase todo esse custo está no trecho `mods e co-op`, que chega a 10,9 ms num quadro.
- **O registro custa 0,0017 ms por quadro** na thread do jogo (0,0007 dele e 5,8 cronômetros de 0,00017; o pior, uma vez, 0,1 ms), contra o limite de 0,02. Foi medido por dentro: ligado e desligado por
  turnos, a diferença some na variação da luta (0,01 ms, com erro de 0,6).
- **Contra o jogo sem VR não dá para comparar:** no monitor ele ficou preso em 66 quadros por segundo.
- A baixa latência do ModBridge ligada ou desligada não mudou o resultado além da variação entre os turnos.

Falta: headset de verdade, um amigo de verdade e o computador principal.
