# 08 — Arena de ondas

O exemplo mais completo: **usa todas as pastas**. Ondas de inimigos aparecem em volta do jogador; o clima e a
hora mudam a cada onda; há placar, recorde e fim de partida (vitória ou derrota).

| Pasta / arquivo | Papel |
| --- | --- |
| `Conexoes/ArenaSetup.cs` | Monta a arena (centro = jogador, tipo de inimigo = o de um NPC hostil do próprio jogo) e roda `iniciar-partida`. Ao desconectar, remove os inimigos. |
| `Principal/Arena.cs` | O juiz: troca de fase a cada tick, chama as ondas, mostra o placar e (opcional) faz o jogador lutar sozinho. |
| `Acoes/Sincronas/StartMatch.cs` | `[Action("iniciar-partida")]`: zera o placar, chuva e anoitecer com `ctx.Fire`. |
| `Acoes/Sincronas/EndMatch.cs` | `[Action("encerrar-partida")]`: placar final, recorde no `ctx.State`, limpeza e amanhecer. |
| `Acoes/Assincronas/NextWave.cs` | `[Action("proxima-onda", Concurrency = Skip)]`: clima/hora da onda e criação dos inimigos, um a um. |
| `Eventos/entity.died/EnemyDown.cs` | Pontos por abate; derrota se o jogador cair. |
| `Eventos/entity.removed/EnemyGone.cs` | Tira da onda quem sumiu do mundo (para a onda não travar). |
| `Compartilhado/Match.cs` | Estado da partida (fase, onda, placar, inimigos) com `lock`, e ajudantes de posição e limpeza. |
| `Compartilhado/Atmosphere.cs` | Clima e hora por onda (frações do dia ajustáveis por jogo). |

O que mostra:

- uma máquina de estados simples dividida entre componentes (quem muda cada fase está no topo de `Match.cs`);
- ações síncronas chamando outras ações síncronas, e o principal disparando a assíncrona;
- `Concurrency = Skip` para não criar duas ondas;
- limpeza garantida na desconexão (inclusive a cada hot reload);
- estado de longo prazo (recorde e número de partidas) no `ctx.State` das ações.

Capacidades: `player.query`, `world.spawn`, `world.despawn` e `events.entity` (obrigatórias). Opcionais:
`npc.query` (descobrir o tipo de inimigo), `world.weather`, `world.query` + `world.time`, `player.chat`,
`player.look`, `player.movement` e `player.attack` (combate assistido).

Para jogar de novo depois do fim, use "Executar ação" → `iniciar-partida` no Studio.
