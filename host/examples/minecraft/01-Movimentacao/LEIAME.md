# Minecraft 01 — Movimentação do protagonista

O protagonista **percorre uma rota de pontos** relativa à posição em que estava quando a volta começou: olha
para cada ponto e anda até ele, corre em alguns trechos, **detecta quando travou** (pula; se não adiantar, dá um
passo de lado) e **volta ao ponto de partida**. No fim, manda um resumo no chat.

| Arquivo | Papel |
| --- | --- |
| `Principal/RouteWalker.cs` | Confere as capacidades, dispara a volta no início e aceita `!rota` / `!parar` no chat. |
| `Acoes/Assincronas/WalkRoute.cs` | `[Action("percorrer", Concurrency = Replace)]`: olhar + andar ponto a ponto, travamento → pulo/passo de lado, resumo. |
| `Compartilhado/RoutePlan.cs` | A rota (pontos relativos ao início) e as contas no plano do chão. |

O que mostra:

- `Player.LookAtAsync` + `Player.SetMovementAsync` (movimento curto e renovado: se o script parar, o jogador
  para sozinho);
- detecção de travamento pela **diferença de posição** em 1 s → `Player.JumpAsync`, depois strafe;
- ação assíncrona longa e cancelável, com `finally` que sempre solta as teclas;
- comandos pelo chat (`player.chat`) só do próprio jogador;
- recorde de tempo e número de voltas no `ctx.State` (sobrevivem ao hot reload).

Capacidades: `player.query`, `player.movement` e `player.look` (obrigatórias); `player.jump` (destravar),
`player.chat` (resumo no chat) e `events.entity` (comandos `!rota`/`!parar`) são opcionais — sem elas, o exemplo
avisa uma vez e segue sem a parte correspondente.

## Como rodar

- **Singleplayer:** bridge sem `--mock`, `gradlew runClient`, entre num mundo (de preferência plano, sem
  obstáculos altos) e rode o projeto no Studio (sessão `minecraft-1`) ou
  `dotnet run --project host/src/ModBridge.Host -- --project host/examples/minecraft/01-Movimentacao`.
  Feche o menu do jogo (com o jogo pausado os comandos expiram; F3 + P evita pausar ao perder o foco).
- **Servidor:** num servidor com o ModBridge, rode o seu `ModBridge.exe` com o **seu** cliente: movimento e
  câmera são do lado cliente (sempre permitidos, grupo `self`) e a posição vem pelo relé. Num servidor **sem** o
  mod não há `player.query`: o exemplo avisa e fica parado.
- **Mock:** roda igual (o jogador do mock anda pela rota).

Experimente: mude `RoutePlan.Points` (mais pontos, trechos corridos) e salve; diga `!rota` no chat.

Compatível com outros jogos: sim (só usa a API genérica e o eixo vertical declarado em `world.query`; os
deslocamentos estão em metros, então a rota pode precisar de outra escala — argumento `escala` da ação).
