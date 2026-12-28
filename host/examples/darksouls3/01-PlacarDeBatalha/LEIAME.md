# 01 — Placar de batalha

Uma ação de evento com estado: `Eventos/entity.died/Scoreboard.cs`. Mostra no log quantos caíram por perto, quantas vezes você
caiu e a maior sequência sem cair. O placar continua depois de fechar o jogo.

O jogo não informa quem derrubou quem, então vale quem caiu por perto.

Capacidades: `events.entity`. Opcional: `player.query` (saber que quem caiu foi você).

Compatível com outros jogos: sim (só usa a API genérica).
