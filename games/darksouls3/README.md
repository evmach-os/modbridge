# ModBridge — Dark Souls III

> Para jogar: [guia do Dark Souls III](../../docs/jogos/darksouls3/README.md).

Só uma DLL nossa, em Rust, sem outros mods. Conhece a versão 1.15.2 (Steam). O código fica em `bridge/adapters/darksouls3`
(o lado do bridge) e `bridge/adapters/darksouls3/dll` (dentro do jogo).

## Como entra no jogo

1. O jogo carrega a `dinput8.dll` da pasta `Game`, que é a nossa proxy (`mb-proxy`) e repassa tudo à do Windows.
2. A proxy carrega a `modbridge_darksouls3.dll`.
3. A primeira coisa que ela faz é **fechar a internet para o jogo** (`mb-loader::offline`). Sem essa garantia, ou numa versão
   desconhecida, ela se desliga sem tocar em nada.
4. Depois, ela lê em `Game\modbridge-dados.txt` onde fica a **pasta de dados** do ModBridge (`mb-loader::home`). Quem escreve esse arquivo
   é o ModBridge, ao instalar e ao abrir o jogo. Sem ele, ou se a pasta não existir, ela se desliga: não há pasta reserva.
5. Por fim, ela **separa os saves** (`mb-loader::saves`). Se não conseguir, também se desliga.

Na pasta de dados: `saves\darksouls3` tem os saves, e `darksouls3` tem a configuração, o log e os arquivos da NVIDIA.

Compilar as duas (de `bridge`):

```powershell
$env:MODBRIDGE_PROXY_DLL = 'dinput8.dll'; $env:MODBRIDGE_PROXY_PAYLOAD = 'modbridge_darksouls3.dll'
cargo build --release -p mb-proxy -p mb-darksouls3-dll
```

O `tools/publish.ps1` faz isso e põe as duas em `mods/darksouls3/Game/` do pacote.

## Saves separados

Com o mod, o jogo usa `<pasta de dados>\saves\darksouls3`, com o mesmo conteúdo de `%APPDATA%\DarkSoulsIII`. A pasta normal só é lida: um save que o mod alterou não vai parar no online.

- **Primeira vez**: sem nenhum `.sl2` na pasta nova, copia tudo da normal e confere. Uma cópia que parou no meio é refeita. Depois, as
  duas seguem separadas: o que se joga em uma não aparece na outra.
- **Como**: o caminho é trocado nas funções de arquivo do `ntdll`, por onde passa tudo o que o jogo abre, grava, lista, move ou apaga.
- **Quando desliga o mod**: não deu para copiar ou desviar, o save já estava aberto, ou o jogo já o tinha lido. O motivo fica em
  `modbridge.log`, e o jogo segue sem o mod, com o save normal e sem internet até fechar.
- **Medido na 1.15.2**: o desvio liga uns 2 segundos antes de o jogo tocar na pasta e uns 18 antes de ler o save.

## O que é do jogo e o que é comum

| Parte | Onde |
| --- | --- |
| Endereços, estruturas, textos e câmera do jogo | `adapters/darksouls3/dll` |
| DLSS, quadros gerados e baixa latência em DirectX 11, janela sem bordas, avisos na tela | `mb-d3d11`, `mb-dlss`, `mb-latency` |
| Co-op: corpos dos amigos, vida dos inimigos e progresso, sem nada do jogo (testável fora dele) | `adapters/darksouls3/coop` |
| Ligação com o bridge, eventos a partir de duas leituras | `mb-shim` |
| Proxy, leitura do executável, bloqueio da internet e saves separados | `mb-proxy`, `mb-loader` |

## Capacidades

| Capacidade | O que faz neste jogo |
| --- | --- |
| `player.query` | Posição, giro, vida, nível, almas, foco e vigor |
| `player.inventory` | Itens com os nomes do jogo e o que está equipado. A barra tem as armas: 0 a 2 da mão direita, 3 a 5 da esquerda |
| `player.equip` | Troca a arma pelo lugar na barra. Passar a arma de uma mão para a outra não existe no jogo |
| `player.look` | Vira a câmera, pelo controle: ângulo, giro a mais, lugar ou personagem. Responde quando chega |
| `player.chat` | Um aviso na tela, só para quem joga. Não há comandos com `/` |
| `player.movement`, `player.jump` | Andar, correr e pular, pelo controle do jogo |
| `player.attack` | Um golpe com a mão direita |
| `player.use_item` | `main` = o item da barra rápida; `off` = a mão esquerda (escudo) |
| `player.teleport` | Só dentro da área carregada. Recusa quando o jogo devolve quem foi: dentro de uma parede ou longe demais |
| `npc.query` | Quem está por perto: posição, vida, modelo e nome, para quem o jogo dá nome. `extra.active` falso = corpo do cenário |
| `npc.move_to`, `npc.follow` | Em linha reta, sem desviar: para depois de 4 segundos preso, e pode cair de um penhasco. Só quem está ativo e por perto; o jogo congela os outros |
| `npc.attack` | Vai até o alvo e golpeia. O dano é o do jogo |
| `npc.look_at` | Vira o corpo e segura por 3 segundos; depois, o jogo decide. Recusa quem cumpre outra ordem |
| `npc.animation` | Pelo número do jogo, como `3000` (o primeiro golpe). Uma vez, sem repetir |
| `npc.say` | O nome dele e o texto, num aviso na tela, se estiver a até 30 m |
| `world.query` | Área, nome do lugar, tempo de jogo e nome do personagem |
| `entity.parameters` | Muda `health`, `focus` e `souls` |
| `events.entity` | Surgiu, sumiu, levou dano, morreu e mudou de número. O jogo não diz quem causou |
| `events.quest` | `quest.updated` com `state = completed`: chefe derrotado (`boss:<marca>`) e fogueira acesa (`bonfire:<marca>`) |
| `events.location` | `location.changed`: mudou de área (`m40_00`), sentou numa fogueira (`bonfire:<marca>`) ou levantou |
| `coop.pose`, `coop.puppet` | O amigo aparece com o rosto, a roupa e as armas dele, e rola, defende, dá parry, golpeia, atira e usa magia. Os inimigos o veem como veem a pessoa. Se algo impedir, vem o corpo de um cavaleiro |
| `coop.combat` | A vida e a morte dos inimigos são as do host. As almas vão para todos que lutaram, uma vez para cada um; o que um inimigo comum larga é de cada jogo |
| `coop.progress` | Chefes, fogueiras, portas, escadas, paredes falsas e alavancas passam a valer no save de cada um; o ponto da história dos personagens, também, a partir do próximo carregamento. Elevadores e pontes que giram seguem quem mexeu por último. A vitória do amigo vale como a da pessoa: o item, as almas (uma vez por chefe) e as marcas que a história espera, também em saves antigos. O item do chão, de baú ou item-chave que um pega, cada um recebe uma vez. Quem entra recebe o que o host já fez. Uma porta aberta pelo amigo só aparece aberta quando a área carrega de novo. Missões de NPCs não são divididas |

Os avisos e a vida dos amigos somem nas cenas, no carregamento e com o HUD do jogo desligado. O aviso que chega nessas horas aparece depois.

As marcas do jogo (chefes, fogueiras e portas), para o co-op: [docs/MARCAS.md](docs/MARCAS.md).

Fora, por enquanto: hora e clima (o jogo não tem), criar personagens pelos scripts (só o co-op cria) e VR.
