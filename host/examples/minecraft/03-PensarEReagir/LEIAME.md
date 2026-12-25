# Minecraft 03 — Pensar e reagir

O protagonista ganha uma **mente simples**: uma máquina de estados **calmo → alerta → fugindo → lutando**,
movida pelo que ele percebe — **mobs hostis** por perto (marcador `hostile`), **golpes recebidos**
(`entity.damaged`) e **sons** (`sound.played`). Com vida baixa ele foge; **encurralado**, luta. Cada troca de
estado vira um "pensamento" no log, com o motivo:

```
pensamento #3: alerta → fugindo — vida em 35 % e Zombie a 6,2 m: melhor fugir.
pensamento #4: fugindo → lutando — encurralado por Zombie — não dá para fugir, vou lutar.
```

| Arquivo | Papel |
| --- | --- |
| `Principal/ThinkLoop.cs` | A cada 250 ms: percebe (jogador, hostis, visão), decide (`Mind.Decide`) e age (olhar, fugir correndo, golpear com recarga). |
| `Compartilhado/Mind.cs` | Estados, estímulos (golpe, som) e a **regra de decisão** — uma função pura, fácil de ajustar. |
| `Eventos/entity.damaged/FeelPain.cs` | Golpe no jogador → estímulo (e quem bateu vira ameaça). |
| `Eventos/sound.played/HearSomething.cs` | Som perto → olha para lá (se calmo/alerta); som `hostile` → estímulo de perigo. |

O que mostra:

- separar **perceber → pensar → agir**, com a decisão numa função pura no `Compartilhado/`;
- juntar estímulos de vários componentes (principal + dois handlers) com estado compartilhado e `lock`;
- `Npcs.ListAsync(near, radius)` + `EntityState.IsHostile` + `Perception.GetAsync(jogador)` (linha de visada);
- histerese de estados (não troca a cada tick) e tempo de recarga do golpe;
- o estado e os contadores no `ctx.State` (sobrevivem ao hot reload);
- degradar com aviso único: sem as capacidades de agir, o protagonista continua "pensando" no log.

Capacidades: `player.query` (obrigatória). Perceber: `npc.query`, `perception.vision`, `events.entity`
(golpes), `perception.hearing` (sons). Agir: `player.look`, `player.movement`, `player.jump`, `player.attack`.

## Como rodar

- **Singleplayer:** bridge sem `--mock`, `gradlew runClient`, um mundo em **sobrevivência** (no criativo não
  há dano) e de noite, ou invoque mobs (`/summon minecraft:zombie ~5 ~ ~` num mundo com comandos). Rode o
  projeto e acompanhe os pensamentos no Console do Studio (ou
  `dotnet run --project host/src/ModBridge.Host -- --project host/examples/minecraft/03-PensarEReagir`).
- **Servidor com o ModBridge:** agir (olhar, andar, golpear) é do lado cliente e sempre permitido; perceber vem
  pelo relé, limitado ao que o servidor já mostra a você (`readScope: tracked`). A visão do próprio jogador é
  permitida. Num servidor **sem** o mod não há `player.query`: o exemplo avisa e fica parado.
- **Mock:** roda igual (o zumbi do mock é hostil; chegue perto dele para ver alerta e luta).

Compatível com outros jogos: sim (só usa a API genérica: marcador `hostile`, eventos e percepção; os números —
alcance de 3 m, recarga de 0,65 s — são do Minecraft e podem ser ajustados em `Mind`/`ThinkLoop`).
