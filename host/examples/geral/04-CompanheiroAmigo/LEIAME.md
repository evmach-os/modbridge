# 04 — Companheiro amigo

Ação principal + **ação de evento** `companion.interact`.

- `Principal/CallFriend.cs`: cria (ou reaproveita depois de um hot reload) o companheiro "Amigo" e usa
  `ctx.Commands.FollowPlayer(...)` para ele seguir o jogador. Ao parar o projeto, remove o companheiro.
- `Eventos/companion.interact/OnFriendInteract.cs`: quando o jogador interage com o companheiro, ele olha,
  responde (a fala muda a cada conversa) e acena se o jogador estiver agachado.

O que mostra:

- ler `e.SourceId`/`e.TargetId` e os dados do evento (`e.GetBool("sneaking")`, `e.GetString("item")`);
- estado por componente (o contador de conversas é do handler; o ID do companheiro é do principal);
- `ctx.StopReason` para diferenciar recarga de parada.

Capacidades: `companion.spawn` (obrigatória), `companion.control` (seguir, falar, olhar, animar) e
`events.companion` (receber `companion.interact`).

No mock, a interação acontece quando o jogador usa um item olhando para o companheiro (`Player.UseItem`).
