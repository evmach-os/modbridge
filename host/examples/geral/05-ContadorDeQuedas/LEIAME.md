# 05 — Contador de quedas

Uma **ação de evento** com **estado**: `Eventos/entity.died/CountFalls.cs` com `[OnEvent("entity.died")]`.

O que mostra:

- `e.SourceId` (quem morreu), `e.TargetId` (quem matou) e `e.GetString("cause")`;
- estado que sobrevive ao hot reload (`ctx.State.Increment`, dicionário por causa) e, com o estado salvo em
  `.state/` ao parar o projeto, a reinícios;
- campos (`_playerId`) valem só para a versão carregada — por isso são recalculados depois de cada recarga.

Capacidades: `events.entity` (sem ela o evento não chega). Opcional: `player.query` (reconhecer o jogador).

No mock: ataque um NPC com o jogador (`Player.Attack`) ou deixe o zumbi alcançar o jogador. Depois mude o texto
de um log e salve: o placar continua de onde estava.
