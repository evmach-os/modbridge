# O ModBridge parado e com uma sala aberta

Limites: 2% do processador, também num de 8 núcleos lógicos, e menos de 256 MB de memória privada, somando programa, bridge e WebView2. **O limite de 256 MB vale só para o modo ModBridge**; o Studio carrega o editor e fica como está.

`modbridge medir --segundos 60`, depois de 30 s de espera, em Release, com 28 núcleos lógicos (Xeon E5-2680 v4), sem jogo ligado, pasta de dados nova e a sala aberta por
este computador, sem amigos. Uma rodada por linha, com outros programas abertos no computador. Falta a sala com amigos e com um jogo ligado.

| Modo e janela | Sala | Processador | Num de 8 núcleos | Memória, média e pior | Resposta, 99,9% e pior |
| --- | --- | --- | --- | --- | --- |
| ModBridge, aberta | não | 0,16% | 0,57% | 193 e 203 MB | 0,73 e 0,73 ms |
| ModBridge, aberta | sim | 0,15% | 0,54% | 186 e 205 MB | 6,8 e 6,8 ms |
| ModBridge, na bandeja | não | 0,02% | 0,07% | 51 e 53 MB | 0,88 e 0,88 ms |
| ModBridge, na bandeja | sim | 0,04% | 0,14% | 50 e 51 MB | 6,1 e 6,1 ms |
| Studio, aberta | não | 0,14% | 0,50% | **314 e 318 MB** | 0,94 e 0,94 ms |
| Studio, aberta | sim | 0,06% | 0,21% | **323 e 327 MB** | 3,5 e 3,5 ms |
| Studio, na bandeja | não | 0,05% | 0,17% | **305 e 309 MB** | 0,77 e 0,77 ms |
| Studio, na bandeja | sim | 0,05% | 0,19% | **323 e 324 MB** | 8,4 e 8,4 ms |

- **O que passava:** no modo ModBridge, a janela aberta usava 302 MB, e 308 com a sala. Desses, 112 a 121 MB eram do processo de placa de vídeo do WebView2, só para desenhar a
  tela. Sem a placa (`--disable-gpu`), a mesma tela usa uns 95 MB a menos. Trocando de tela e rolando sem parar por 15 s, o processador foi de 1,33% para 1,19%.
- **O Studio usa mais que 256 MB, e o limite não vale para ele**, com a placa ligada por causa do editor. Na bandeja ele mantém as abas abertas, e por isso não solta o WebView2.
- **Com a sala aberta**, 1 em cada 100 respostas leva uns 3 ms, contra 0,6 ms sem ela. A causa não foi procurada.
