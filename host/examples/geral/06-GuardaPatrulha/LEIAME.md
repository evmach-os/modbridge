# 06 — Guarda em patrulha

Projeto completo com **conexão**, **ação assíncrona**, **ação síncrona**, **ação de evento** e código
**compartilhado**:

| Arquivo | Papel |
| --- | --- |
| `Conexoes/GuardPost.cs` | Ao conectar: escolhe o guarda (NPC pacífico mais próximo do jogador), monta a ronda e roda `patrulhar`. Ao encerrar: manda o guarda para casa. |
| `Acoes/Assincronas/GuardPatrol.cs` | `[Action("patrulhar")]`: anda de ponto em ponto esperando o NPC chegar, até ser cancelada. |
| `Eventos/perception.changed/GuardSight.cs` | Se o guarda passou a ver o jogador, roda `soar-alarme`; se perdeu de vista, desliga. |
| `Acoes/Sincronas/RaiseAlarm.cs` | `[Action("soar-alarme")]`: cancela a ronda e dispara as reações com `ctx.Fire`; desligado, retoma a ronda. |
| `Compartilhado/Guard.cs` | Estado compartilhado (guarda, jogador, ronda, alarme) e ajudantes (eixo vertical, espera de chegada). |

O que mostra:

- ação assíncrona longa e cancelável (`Concurrency = Replace`, `ctx.Actions.Cancel(...)`);
- coordenação entre componentes pelo `Compartilhado/` (com `lock`, porque cada componente roda na sua fila);
- `IConnectionHandler` para preparar e desmontar a cena;
- coordenadas genéricas: o eixo vertical vem de `world.query` (`params["up_axis"]`).

Capacidades: `npc.query` + `npc.move_to` (obrigatórias). Opcionais: `player.query`, `events.perception`
(alarme), `npc.look_at`, `npc.say` e `npc.animation` (reações).

No mock, o guarda é o aldeão perto do jogador; ande com o jogador até ele (ou longe dele) para ver o alarme.
