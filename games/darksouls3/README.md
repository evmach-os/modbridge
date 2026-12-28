# ModBridge — Dark Souls III

> Para jogar: [guia do Dark Souls III](../../docs/jogos/darksouls3/README.md).

Só uma DLL nossa, em Rust, sem outros mods. Conhece a versão 1.15.2 (Steam). O código fica em `bridge/adapters/darksouls3`
(o lado do bridge) e `bridge/adapters/darksouls3/dll` (dentro do jogo).

## Como entra no jogo

1. O jogo carrega a `dinput8.dll` da pasta `Game`, que é a nossa proxy (`mb-proxy`) e repassa tudo à do Windows.
2. A proxy carrega a `modbridge_darksouls3.dll`.
3. A primeira coisa que ela faz é **fechar a internet para o jogo** (`mb-loader::offline`). Sem essa garantia, ou numa versão
   desconhecida, ela se desliga sem tocar em nada.

Compilar as duas (de `bridge`):

```powershell
$env:MODBRIDGE_PROXY_DLL = 'dinput8.dll'; $env:MODBRIDGE_PROXY_PAYLOAD = 'modbridge_darksouls3.dll'
cargo build --release -p mb-proxy -p mb-darksouls3-dll
```

O `tools/publish.ps1` faz isso e põe as duas em `mods/darksouls3/Game/` do pacote.

## O que é do jogo e o que é comum

| Parte | Onde |
| --- | --- |
| Endereços, estruturas, textos e câmera do jogo | `adapters/darksouls3/dll` |
| DLSS, quadros gerados e baixa latência em DirectX 11, janela sem bordas | `mb-d3d11`, `mb-dlss`, `mb-latency` |
| Ligação com o bridge, eventos a partir de duas leituras | `mb-shim` |
| Proxy, leitura do executável e bloqueio da internet | `mb-proxy`, `mb-loader` |

## Capacidades

| Capacidade | O que faz neste jogo |
| --- | --- |
| `player.query` | Posição, giro, vida, nível, almas, foco e vigor |
| `player.inventory` | Itens com os nomes do jogo e o que está equipado |
| `player.movement`, `player.jump` | Andar, correr e pular, pelo controle do jogo |
| `player.attack` | Um golpe com a mão direita |
| `player.use_item` | `main` = o item da barra rápida; `off` = a mão esquerda (escudo) |
| `player.teleport` | Só dentro da área carregada |
| `npc.query` | Quem está por perto: posição, vida e modelo |
| `world.query` | Área, nome do lugar, tempo de jogo e nome do personagem |
| `entity.parameters` | Muda `health`, `focus` e `souls` |
| `events.entity` | Surgiu, sumiu, levou dano, morreu e mudou de número. O jogo não diz quem causou |

Fora, por enquanto: hora e clima (o jogo não tem), criar personagens e VR.
