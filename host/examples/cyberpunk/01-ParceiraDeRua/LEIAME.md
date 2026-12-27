# 01 — Parceira de rua

Uma ação principal só: a base de um companheiro no Cyberpunk.

- `Principal/StreetPartner.cs`: cria a Judy ao lado do jogador, faz ela seguir e cumprimentar. A cada 3 s confere se ela
  ainda está por perto; se o jogador foi longe demais ou carregou outro save, chama de novo. Ao parar o projeto, remove.

O que mostra:

- criar um personagem pelo **registro** do jogo (`world.spawn` com `Character.Judy`);
- mandar seguir e falar (`npc.follow`, `npc.say`: a fala sai na legenda do jogo);
- tentar de novo quando o jogo recusa (menu aberto, cena, carregando).

## Como rodar

- **Cyberpunk 2077 (2.51):** com o mod instalado e um save carregado, a pé, rode o projeto na sessão `cyberpunk-1`.
- **Mock:** roda igual (`--mock`); o tipo `Character.Judy` é só um nome.

O personagem é do ModBridge: ele some quando o projeto para, quando o bridge fecha e quando outro save é carregado. Muitos
personagens da história, como a Judy, não sabem lutar.

Compatível com outros jogos: sim (troque `Kind` por um tipo do outro jogo, como `minecraft:villager`; no Minecraft, some no
eixo Z em vez do Y).
