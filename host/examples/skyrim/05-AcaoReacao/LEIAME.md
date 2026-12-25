# Skyrim 05 — Ação e reação (jogador, sem IA)

Reflexos do **próprio jogador**, só com o SDK do jogador (`player.*`) e o **`activate`** do protocolo 1.9 ("apertar
E" no Skyrim): **vira e revida** quando apanha, **bebe uma poção** com a vida baixa, **abre a porta ou o baú** à frente
(`!ativar`), **anda até um ponto** (`!ir x y z`) e conta o resultado de cada tarefa. Sem IA — a versão com IA é o
`05-PlayerIA`.

| Arquivo | Papel |
| --- | --- |
| `Principal/Reflexes.cs` | A cada 0,5 s: vida abaixo de 35 % → poção (`Player.EatAsync`), no máximo a cada 10 s. |
| `Eventos/entity.damaged/OnHurt.cs` | Apanhou: olha para quem bateu e revida (`LookAtEntityAsync` + `AttackAsync`). |
| `Eventos/player.task_finished/OnTaskFinished.cs` | O fim do `activate`/`path`/`eat`: tipo, estado, motivo. |
| `Eventos/player.chat/OnCommand.cs` | `!ativar [id]`, `!ir x y z`. |
| `Acoes/Sincronas/ActivateInSight.cs` | `[Action("ativar")]`: sem argumentos, o que está na mira. |
| `Compartilhado/Hero.cs` | Os números dos reflexos e o `ActivateAsync`. |

O que mostra:

- `Player.ActivateAsync(entityId, position)` (protocolo 1.9): responde na hora (`accepted`) e termina em
  `player.task_finished` com `action = "activate"`; **não anda sozinho** — chegue perto antes (`PathAsync`);
- reflexos rápidos sem IA, com intervalo mínimo entre cada um (`ctx.Time.Every`).

Capacidades: `player.query` e `player.autopilot` (poção, `activate`, `path`); `player.attack` e `player.look`
(revide) e `events.entity` (pancadas) são opcionais.

## Como rodar

- **Skyrim:** o shim faz o "E" no que você mira e bebe a poção que o jogo escolher.
- **Mock:** `!ir -3 64 2` e depois `!ativar mock:door` (a porta fica a até 4,5 m); longe, o fim diz `too_far`.

Compatível com outros jogos: sim (no Minecraft o `activate` é o clique direito no bloco/entidade e o "beber" é comer).
