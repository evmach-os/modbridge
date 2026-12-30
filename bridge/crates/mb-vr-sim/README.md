# mb-vr-sim

Headset simulado: um runtime OpenXR que um jogo carrega no lugar do headset de verdade, para testar o VR sem ninguém com
o headset na cabeça. **Só para testes: não entra no pacote do ModBridge.**

- Escolhido só no processo do teste, por variável de ambiente. Não muda o runtime do Windows.
- Move a cabeça por comandos e grava em PNG o que cada olho veria.
- Não mede conforto, atraso real nem a compressão da imagem. Isso continua sendo só no headset.

## Uso

1. Compilar: `cargo build --release -p mb-vr-sim`.
2. Criar `runtime.json` com o caminho da DLL:
   `{"file_format_version":"1.0.0","runtime":{"library_path":"C:\\...\\mb_vr_sim.dll"}}`
3. Abrir o jogo com `XR_RUNTIME_JSON` apontando para ele e `MODBRIDGE_SIM_DIR` para uma pasta vazia.
   Para ele ver o corpo, `MODBRIDGE_SIM_CORPO`: `tronco` e `inteiro` (como o Virtual Desktop), `rastreadores` (como o SteamVR,
   com cintura e pés) ou `tudo`. Sem ela, só a cabeça e as mãos.
4. Escrever `comando.txt` nessa pasta. Ele é lido e apagado.

| Comando (um por linha) | Efeito |
| --- | --- |
| `cabeca X Y Z GIRO INCLINACAO [MS]` | Metros e graus. Giro positivo = esquerda; inclinação positiva = cima. Com MS, vai até ali nesse tempo, sem salto |
| `balanco GRAUS HZ` | Gira a cabeça de um lado para o outro |
| `parado` | Para o balanço |
| `mao e\|d X Y Z GIRO INCLINACAO [MS]` | Leva a mão até ali em MS (sem MS, na hora). Só `mao d`: volta para a frente da cabeça. A velocidade que o jogo recebe sai do movimento; na hora = sem velocidade |
| `botao e\|d NOME VALOR [MS]` | Aperta por MS (sem MS, até soltar). Nomes: `trigger`, `squeeze`, `primary`, `secondary`, `menu`, `stick_click`; só encostar: `trigger_touch`, `primary_touch`, `secondary_touch`, `stick_touch`, `thumbrest_touch` |
| `analogico e\|d X Y [MS]` | De -1 a 1; cima e direita positivos |
| `soltar` | Solta todos os botões |
| `corpo inteiro\|tronco\|perdido\|invalido` | O que ele vê do corpo a partir de agora: tudo, sem as pernas, nada, ou números sem sentido |
| `tronco GRAUS` | Vira o tronco em relação à cabeça; positivo = esquerda |
| `cotovelos 0..1` | 0 = para baixo, 1 = abertos |
| `pe e\|d DIREITA CIMA FRENTE` | Tira o pé de baixo do quadril, em metros. Para agachar, desça a cabeça com `cabeca` |
| `atraso X Y Z GIRO INCLINACAO VEZES` | A mão direita salta entre onde está e ali; `atraso.csv` traz, por salto: se foi visto, ms até a imagem mudar, quanto mudou, o ruído de antes, o maior intervalo entre dois quadros do headset e o maior tempo com a imagem igual |
| `gravar N [PULO]` | Grava N quadros, um a cada `PULO`, sem segurar o headset. Começa uns 0,4 s depois; acima de 24 a memória é criada na hora e pode atrasar |
| `gravar N PULO 1` | Um filme: cada olho pela metade do tamanho, sem comprimir (`NNNN-filme-e\|d-LxA.rgb`, 3 bytes por ponto), com a hora de cada quadro em `filme.csv`. Aguenta 15 quadros por segundo |
| `travar MS` | O headset para uma vez por esse tempo |

Saídas: `estado.txt` (a cada segundo, com as últimas vibrações), `NNNN-olhos.png` (os dois olhos, como no headset, com 900 pontos
cada; com `MODBRIDGE_SIM_INTEIRO=1`, no tamanho que o jogo entregou), `NNNN-imagem-e.png` e
`-d.png` (o que o jogo entregou) e `quadros.csv` (a pose da cabeça e a da imagem em cada quadro gravado).
