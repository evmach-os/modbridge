# Minecraft 05 — Ação e reação

> Versão completa (com IA): [05-PlayerIA](../05-PlayerIA/LEIAME.md) — o mesmo protagonista jogando sozinho atrás de um objetivo, com estes reflexos promovidos a nível 1 que aprende.

**Reflexos** do protagonista, integrados entre si: **combate pela distância** — arco de longe (mirando um pouco
acima, pela queda da flecha), espada e aproximação no meio, espada + **escudo** de perto (golpe com recarga e escudo
erguido enquanto a espada recarrega; escudo virado para o esqueleto que mira de longe) —, **esquiva** (ou escudo)
ao levar dano, **comer** a comida da barra quando dá fome ou a vida está baixa, **reforço** do companheiro no mesmo
alvo, **rotina noturna** e **modo construtor** ligado pelo chat (pausa o combate). O foco é a coordenação: o que é
ação **síncrona** × **assíncrona**, qual `ActionConcurrency` cada uma usa — e como todas dividem **as mãos** (um
slot e um botão de "usar" para golpear, atirar, erguer o escudo, comer e trocar de item). O porquê de cada escolha
está no topo de cada arquivo.

| Arquivo | Tipo | Concorrência | Por quê |
| --- | --- | --- | --- |
| `Acoes/Sincronas/Strike.cs` — `atacar` | síncrona | `Skip` | Reflexo: sai no mesmo tick; golpe repetido no mesmo instante é descartado. Pega as mãos sem esperar (ocupadas → ignora) e ergue o escudo até a espada recarregar. |
| `Acoes/Sincronas/CallBackup.cs` — `chamar-reforco` | síncrona | `Replace` (= fila, em síncronas) | Ordem instantânea; pedidos simultâneos rodam em ordem e o segundo vê que o alvo já é o mesmo. |
| `Acoes/Sincronas/ToggleBuilder.cs` — `modo-construtor` | síncrona | `Replace` | Alternar um modo é instantâneo; efeitos saem com `ctx.Fire` / `Cancel` / `Run`. |
| `Acoes/Assincronas/Equip.cs` — `equipar` | assíncrona | `Replace` | Trocar de item é ida e volta ao jogo (e esperar a troca de mãos); vale o pedido mais novo (pediu o arco, o inimigo chegou: espada). No primeiro combate, leva o escudo da barra para a mão secundária. |
| `Acoes/Assincronas/ShootBow.cs` — `atirar` | assíncrona | `Skip` | Arco na mão, mira suave, puxa ~1 s e re-mira com a queda; pedidos durante o tiro são ignorados. |
| `Acoes/Assincronas/RaiseShield.cs` — `erguer-escudo` | assíncrona | `Skip` | Vira para a ameaça e segura o escudo ~1,2 s; com um já erguido, os pedidos são ignorados. |
| `Acoes/Assincronas/Dodge.cs` — `esquivar` | assíncrona | `Skip` | Sequência no tempo; golpes seguidos não empilham esquivas. |
| `Acoes/Assincronas/EatFood.cs` — `comer` | assíncrona | `Skip` | Comida da barra, segura "usar" ~1,8 s e volta ao slot anterior; pedidos repetidos são ignorados. |
| `Acoes/Assincronas/Announce.cs` — `anunciar` | assíncrona | `Queue` | Mensagens de vários lugares saem em ordem, espaçadas, sem perder nenhuma. |

| Outros arquivos | Papel |
| --- | --- |
| `Principal/Reflexes.cs` | O laço: inventário (1 s), sentir e defender (250 ms), comer (1 s), noite (5 s), companheiro (15 s). |
| `Eventos/entity.damaged/OnHurt.cs` | Golpe recebido → escudo (se há e as mãos estão livres) ou esquiva; atacante NPC vira ameaça e alvo do reforço. |
| `Eventos/player.chat/OnChatCommand.cs` | `!construir`, `!amanhecer`, `!status` — só do próprio jogador. |
| `Conexoes/ReflexLink.cs` | Diz o que fica de fora nesta sessão (um aviso só, com o combate "de antes" sem inventário); solta as teclas ao parar. |
| `Compartilhado/Reflex.cs` | Estado compartilhado, **todos os números** (distâncias, fome, tempos), o uso das mãos, o inventário e chamadas "seguras" para `ctx.Fire`. |

## Como decide

A cada 250 ms, pela distância do hostil mais próximo (até 16 m; 20 m à noite):

| Situação | O que faz |
| --- | --- |
| Primeiro combate, escudo na barra e não na mão secundária | `equipar`: seleciona o slot do escudo, troca as mãos (tecla F) — o que estava na secundária vai para aquele slot (avisa no log) — e volta para a espada. Uma vez por sessão. |
| Atirador (esqueleto, errante, saqueador...) puxando o arco contra você, ninguém a 4 m | `erguer-escudo` virado para ele. |
| ≥ 8 m, com arco na barra e flechas | `equipar arma=arco` e um tiro (`atirar`) a cada 1,5 s. |
| Entre 4 e 8 m (ou longe sem arco/flechas) | Espada na mão (`equipar`); entre 4 e 8 m, um passo curto na direção dele a cada 250 ms (longe: só fica de olho). |
| Até 4 m | Espada + escudo: golpe quando a recarga deixa (`atacar`), escudo erguido entre um golpe e outro; companheiro no mesmo alvo. |

**As mãos** são um recurso só (`Reflex.TryTakeHands` / `TakeHandsAsync`): quem vai golpear, atirar, erguer o
escudo, comer ou trocar de item pega o "uso das mãos" com um prazo. A ação síncrona (`atacar`) não espera: mãos
ocupadas → ignora, e o prazo vence sozinho no fim da recarga. As assíncronas esperam até 0,4 s e devolvem no fim
(`using`), também quando canceladas. O Principal não decide nada enquanto as mãos estão ocupadas — só a troca de item
pode mudar de ideia no meio (`Replace`) — e, com um inimigo a 4 m, **cancela** a refeição ou o tiro em andamento
(`ctx.Actions.Cancel`; o `finally` da refeição volta ao slot anterior). Comer e atirar nunca acontecem junto com um
golpe.

**Comer** (a cada 1 s, depois de sentir): fome ≤ 14 de 20, nenhum hostil a 16 m e sem levar dano há 5 s — ou vida
abaixo de 40 % com a fome não cheia e ninguém a menos de 8 m. Seleciona a comida da barra, segura "usar" ~1,8 s e
volta ao slot de antes. No modo construtor, só come com a vida baixa (a barra é sua).

Todos os limites (8 m, 4 m, 16 m, 14/20, 5 s, puxada de 1,1 s, 1,5 s entre tiros, compensação de 5 cm/m...) são
constantes em `Compartilhado/Reflex.cs`.

Capacidades: nenhuma é obrigatória — cada reflexo confere a sua e o projeto avisa uma vez o que fica de fora.
Combate: `player.query` + `npc.query` + `player.attack` (`player.look` para mirar, `player.movement` para se
aproximar). Arco, escudo e comida da barra: `player.inventory` + `player.equip` (protocolo 1.3) + `player.use_item`.
Esquiva: `player.movement` (+ `player.jump`). Dano e chat: `events.entity`. Noite: `world.query` (+ `world.time` para
pular a noite). Reforço: `companion.spawn` + `companion.control`. Anúncios: `player.chat`.
**Sem `player.inventory`/`player.equip`** (jogo ou shim antigo, outro jogo): o combate é o de antes — golpe a até 4 m
com o que estiver na mão, de olho em quem chega, sem arco nem escudo — e come o que estiver na **mão secundária**
quando a vida está baixa.

## Como rodar

- **Singleplayer:** bridge sem `--mock`, `gradlew runClient`, um mundo em **sobrevivência** (com comandos, para
  `/summon minecraft:zombie ~6 ~ ~`, `/summon minecraft:skeleton ~14 ~ ~`, `/time set night` e
  `/effect give @s minecraft:hunger 20 50` para dar fome). Na **barra (1–9)**: espada, arco, escudo e comida; as
  **flechas** podem estar em qualquer lugar do inventário. Não precisa mais de comida na mão secundária — no primeiro
  combate o escudo vai para lá (e o que estava lá vai para o slot do escudo). Rode o projeto e:
  - deixe um esqueleto longe — arco, tiros com a mira um pouco acima; quando ele puxa o arco, escudo virado para ele;
  - deixe um zumbi chegar — espada, passos na direção dele, golpes com recarga e escudo entre os golpes; leve um golpe
    sem o escudo pronto — esquiva;
  - fique com fome longe dos mobs — come da barra e volta à espada;
  - diga `!construir` no chat — combate pausado; de novo para voltar;
  - à noite, diga `!amanhecer`; `!status` resume tudo (inclusive o que está nas mãos e a fome).
  Para ter **reforço**, rode junto o [04-SegundoPlayer](../04-SegundoPlayer/LEIAME.md) (num segundo host) ou
  qualquer projeto que chame um companheiro seu.
- **Servidor com o ModBridge:** golpear, mirar, andar, comer, atirar e **ler/trocar o item da mão** são do lado
  cliente (sempre permitidos); ver inimigos e sentir dano chegam pelo relé. Pular a noite exige o grupo `world`
  (normalmente só operadores): sem ele, à noite os reflexos ficam mais atentos (raio maior, companheiro colado) e
  `!amanhecer` só avisa. Os anúncios vão para o chat **público**.
- **Mock:** roda igual. O jogador do mock tem espada (slot 1), arco (2), carne ×8 (3), escudo (4) e flechas ×32 na
  mochila, com **fome 14 de 20**: logo ao começar ele come a carne (seleciona o slot 3, segura "usar", volta ao slot 1)
  e a fome vai a 20. O zumbi do mock é hostil e vagueia a ~20 m (perto de x 18, z 14): chegue perto dele para ver o
  primeiro combate (escudo para a mão secundária), o arco a partir de 8 m, a aproximação e, a até 4 m, espada +
  escudo. A noite do mock segue a mesma fração do dia.

Compatível com outros jogos: sim, com ressalvas (só usa a API genérica — inclusive as categorias `sword`, `bow`,
`arrow`, `shield` e `food` do inventário; os números — alcances, recarga de 0,65 s, arco de 1 s, comer 1,8 s, fome 14
de 20 (proporcional à escala do jogo), noite entre 13 000 e 23 000 ticks — são do Minecraft e ficam em `Reflex`; os
atiradores são reconhecidos pelos tipos do Minecraft ou por arco/besta na mão; sem `player.inventory`/`player.equip`,
o combate volta ao de antes).
