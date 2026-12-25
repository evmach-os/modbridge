# 01 — Olá, mundo

O primeiro projeto: só uma **ação principal** (`Principal/HelloWorld.cs`).

O que mostra:

- o ciclo de vida de uma ação principal: `OnStart`, `OnTick`, `OnEvent` e `OnStop`;
- `ctx.State` (contador de inícios que sobrevive ao hot reload);
- `ctx.Time.Every(...)` para fazer algo de tempos em tempos sem travar o tick;
- conferir uma capacidade antes de usar (`ctx.Session.Capabilities.Has(CapabilityNames.PlayerChat)`) e tratar
  `ModBridgeException` sem derrubar o projeto.

Capacidades: nenhuma obrigatória. Usa `player.chat` (falar no chat) e `events.entity` (receber `player.chat`)
se existirem.

Como testar: rode contra o mock (`modbridge-bridge --mock`) e abra o projeto no Studio, ou
`ModBridge.Host --project host/examples/geral/01-OlaMundo`. Mude a saudação e salve para ver o hot reload.
