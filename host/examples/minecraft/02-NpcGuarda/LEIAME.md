# Minecraft 02 — NPC guarda

Um **aldeão "Guarda"** aparece a uns 7 m do jogador, **faz a ronda** nos cantos do posto, **olha para o
jogador** quando ele chega perto (se o guarda o vê) e **cumprimenta** — sem repetir a saudação a cada passo.
Ao parar o projeto, o guarda é dispensado.

| Arquivo | Papel |
| --- | --- |
| `Conexoes/GuardSpawner.cs` | Reencontra o guarda de antes (ID no estado) ou cria um `minecraft:villager` persistente com nome visível; dispara a ronda. Ao parar o projeto, remove o guarda. |
| `Acoes/Assincronas/GuardRound.cs` | `[Action("patrulhar", Concurrency = Replace)]`: anda de canto em canto até ser cancelada; espera enquanto o jogador está sendo atendido. |
| `Principal/GuardWatch.cs` | A cada 0,5 s: distância + visão (`perception.vision`); jogador chegou → para, olha e roda `saudar`; afastou → despedida e ronda. |
| `Acoes/Sincronas/GreetPlayer.cs` | `[Action("saudar")]`: fala (`npc.say`) e animação (`npc.animation`) disparadas com `ctx.Fire`, com tempo de espera de 20 s no `ctx.State`. |
| `Compartilhado/GuardDuty.cs` | Estado compartilhado (guarda, posto, ronda, jogador perto), tipo da entidade e ajudantes. |

O que mostra:

- criar um NPC do Minecraft com `World.SpawnEntityAsync` e extras do jogo (`persistent`, `name_visible`);
- conexão que prepara e desmonta a cena, ação assíncrona longa e ação síncrona com tempo de espera;
- percepção (`Perception.CanSeeAsync`) com recuo para "só distância" quando não há visão;
- histerese (nota a 5 m, esquece a 7 m) para não ficar ligando e desligando;
- tratamento de "sem permissão"/"limite atingido" num servidor (`CapabilityMissingException`,
  `ModBridgeUnavailableException`) sem derrubar o projeto.

Capacidades: `player.query`, `npc.query` e `world.spawn` (criar o guarda); `npc.move_to` (ronda);
opcionais: `perception.vision`, `npc.look_at`, `npc.say`, `npc.animation`, `world.despawn` (dispensar ao parar).

Troque o guarda por um golem de ferro mudando `GuardDuty.EntityType` para `minecraft:iron_golem` (as
animações de aldeão, como `happy`, não aparecem no golem).

## Como rodar

- **Singleplayer:** bridge sem `--mock`, `gradlew runClient`, entre num mundo e rode o projeto (Studio, sessão
  `minecraft-1`, ou `dotnet run --project host/src/ModBridge.Host -- --project host/examples/minecraft/02-NpcGuarda`).
  Ande até o guarda pela frente dele para ser recebido; dê a volta por trás e ele não nota.
- **Servidor com o ModBridge:** criar e controlar NPCs próprios exige o grupo `npc.own` (padrão da política
  `owner`); o guarda fica marcado como seu e os outros jogadores o veem. Sem o grupo, ou com o limite
  `maxNpcsPerPlayer` atingido, o exemplo avisa e não cria nada. **Servidor dedicado** (o `ModBridge.exe` do dono):
  funciona como no singleplayer, mas o guarda só anda com algum jogador por perto.
- **Mock:** roda igual (o tipo `minecraft:villager` vira um NPC pacífico do mock).

Compatível com outros jogos: não (o tipo `minecraft:villager`, os extras `persistent`/`name_visible` e a
animação `happy` são do Minecraft; troque `GuardDuty.EntityType` e a animação para usar em outro jogo).
