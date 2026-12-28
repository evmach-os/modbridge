# 02 — Estus na hora

Quando a sua vida cai abaixo de 35%, o personagem bebe sozinho. Deixe o frasco de Estus escolhido na barra rápida do jogo: o exemplo
usa o item que estiver nela.

- `Principal/EstusGuard.cs`: olha a vida cinco vezes por segundo e aperta "usar item". Espera a vida subir, ou 8 segundos, antes de
  tentar de novo. Mude `Danger` para beber mais cedo ou mais tarde.

Beber no meio de um ataque deixa você parado: o jogo não muda por causa do exemplo.

Capacidades: `player.query` e `player.use_item`.

Compatível com outros jogos: sim (usa o item da mão; num jogo em que ele não cura, troque o que `EstusGuard` faz).
