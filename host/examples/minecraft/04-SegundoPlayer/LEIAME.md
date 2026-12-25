# Minecraft 04 — Segundo player

Um companheiro **"player 2"** com um cérebro de verdade. Ele **segue** o dono (a uns 4–7 blocos, sem ficar colado),
**coleta itens** do chão e **entrega** ao dono, **defende o dono** atacando os mobs hostis que ele percebe por perto,
**recua** quando está com pouca vida e, **ocioso**, faz gestos (sem falar à toa). O dono troca o modo clicando nele. Ele tem **nome
próprio** — um "nome de IA" como *Nova*, *Kai* ou *Íris* — que o dono troca com `!nome` no chat; num mundo com mais
gente, o nome em cima dele mostra o dono: *Nova (Pedro)*. Funciona em **singleplayer** e, pelo relé, num **servidor
com o ModBridge** (só o seu companheiro, com as permissões que o servidor der).

| Arquivo | Papel |
| --- | --- |
| `Principal/PartnerBrain.cs` | A máquina de estados: a cada 0,4 s decide (recuar > defender > modo do dono), faz a transição e mantém o estado; a cada 3 s confere o rótulo em cima dele. Guarda o modo e o nome no `ctx.State`. Seguir: a uns 4–7 blocos (`FollowAsync(id, maxDistance: 24)`). Parceiro que some logo depois de chegar: o próximo chamado espera mais. |
| `Conexoes/PartnerLink.cs` | Ao conectar (e ao reconectar, e a cada recarga) reencontra o parceiro; ao parar o projeto, ele se despede e vai embora. |
| `Acoes/Assincronas/SummonPartner.cs` | `[Action("chamar-parceiro", Concurrency = Skip)]`: mesmo ID → o nome dele → qualquer outro companheiro seu (nunca dois) → cria um novo, já com o nome (reencontrado com outro rótulo, troca na hora). Com o dono morto, não chama: espera ele renascer. Trata "sem permissão" e "limite atingido". |
| `Acoes/Assincronas/CollectAndDeliver.cs` | `[Action("coletar-entregar", Concurrency = Skip)]`: pega o item mais próximo, espera o fim, entrega ao dono, espera de novo; comemora a cada 10 itens (sem "Aqui está!" a cada um). |
| `Acoes/Assincronas/DefendOwner.cs` | `[Action("defender", Concurrency = Replace)]`: ataca o alvo, acompanha até vencer/desistir, comemora. |
| `Acoes/Sincronas/CycleMode.cs` | `[Action("trocar-modo")]`: seguir → coletar → ocioso (ou o modo pedido), fala disparada com `ctx.Fire`. |
| `Eventos/companion.interact/OnPartnerClicked.cs` | Clique do dono troca o modo; agachado + clique com a mão vazia: relatório falado, com o nome dele (com um item na mão é passar o item — protocolo 1.4); clique de outro jogador só é registrado. |
| `Eventos/player.chat/OnChatCommand.cs` | `!nome` (ele diz como se chama) e `!nome <novo>` (o dono troca); atende pelo nome (`Nova, !nome Bia`) e acena quando chamam por ele. |
| `Eventos/companion.action_finished/OnPartnerActionFinished.cs` | Acorda quem espera o fim de uma ação e pede para seguir o dono de novo. |
| `Eventos/perception.changed/OnPartnerSight.cs` | O parceiro passou a ver um hostil → dica de prioridade para o cérebro. |
| `Eventos/entity.died/OnFoeDefeated.cs` | Placar de abates; se o parceiro caiu, marca como perdido (o cérebro chama outro). |
| `Compartilhado/Partner.cs` | Estado compartilhado (com `lock`): IDs, dono, nome e rótulo, nomes das ações, "é meu?" (`extra["owner"]`), espera pelo fim de ações. |
| `Compartilhado/PartnerNames.cs` | O nome próprio: a lista de "nomes de IA", a escolha pelo dono, as regras do `!nome`, o rótulo com o dono (`RenameAsync` só quando muda). |
| `Compartilhado/PartnerTalk.cs` | Falas, animações do companheiro do Minecraft e chamadas "seguras". |

O que mostra:

- máquina de estados com prioridades e histerese (recua a 35 %, só volta a 70 %);
- **todas as pastas**: principal, conexão, ações síncronas e assíncronas (`Skip` × `Replace`), cinco tipos de
  evento e compartilhado;
- esperar um evento do jogo dentro de uma ação assíncrona (`Partner.Expect` antes do comando);
- percepção do companheiro (`Perception.GetAsync(id)`: visto com linha de visada ou ouvido) cruzada com
  `Npcs.ListAsync` perto do dono (`IsHostile`);
- **multiplayer**: só o próprio companheiro (`extra["owner"]`), só o dono troca o modo, e "sem permissão"
  (`CapabilityMissingException`) ou "limite atingido" (`ModBridgeUnavailableException`) viram aviso e nova
  tentativa mais tarde, nunca erro;
- estado que sobrevive à recarga: o ID do parceiro (na ação `chamar-parceiro`), o modo escolhido e o nome (no
  principal);
- o nome próprio do companheiro (`Companions.RenameAsync`, protocolo 1.5) e um rótulo que muda com quem está no mundo.

## Quando ele fala

Ele não manda mensagem periódica só para mostrar que está ativo — isso já se vê (ele anda, segue, age) e enchia o
chat. Fala quando: chamam por ele no chat (*"Nova?"* → *"Me chamou? Tô aqui!"*, no máximo a cada 5 s por jogador) ou
usam `!nome`; o dono clica nele (troca de modo, relatório); vai defender o dono ou derrubou um monstro; está ferido e
recua; chega. Ocioso, só gestos (animação, olhar para o dono); coletando, comemora a cada 10 itens.

## O dono morreu: nada de parceiros acumulados

Com o dono **morto** (a tela de morte do Minecraft), um parceiro chamado naquela hora nascia e "sumia" (o Principal não
o achava) — e o Principal chamava outro a cada 5 s: 8 parceiros em 30 s. Agora:

- **dono morto, ninguém é chamado**: o `chamar-parceiro` confere o dono na lista de jogadores (`Partner.IsDead`: vida 0,
  `Alive` falso ou a pose `dying`; um jogo que não manda a vida conta como vivo). Morto: avisa **uma vez** (`o dono
  morreu; espero ele voltar (renascer) para chamar o parceiro.`) e não chama; quando ele renasce, chama;
- **sumiu logo depois de chegar** (menos de 3 s): o próximo chamado espera **5 s, 10 s, 20 s, 40 s... até 1 min**,
  dobrando a cada sumiço rápido seguido, com um aviso por sequência (`Partner.Lost` devolve a espera;
  `Partner.WarnQuickLoss` avisa);
- **nunca dois**: antes de criar, procura os companheiros **do dono** na lista — o mesmo ID, o nome dele, o nome antigo
  "Parceiro" e, por fim, qualquer outro companheiro dele, que é reaproveitado com o nome e o rótulo do parceiro.

## O nome do parceiro

- **Nome de IA**: ao chegar pela primeira vez, ele ganha um nome de uma lista pronta (*Nova, Kai, Íris, Theo, Luma,
  Órion, Zara, Ravi, Vega, Atlas, Nyx, Sol, Jade, Echo, Lyra, Bento...* — `PartnerNames.Pool`). A escolha vem do ID do
  dono (o mesmo jogador ganha sempre o mesmo nome) e pula os nomes que outros companheiros da sessão já usam: ninguém
  repete nome no mesmo mundo.
- **`!nome <novo>`** no chat (só o dono): de 1 a 20 letras, sem parênteses (eles são do rótulo). Ele fala o nome novo
  (*"Aurora? Gostei! Agora eu sou Aurora — pode me chamar assim no chat."*) e passa a atender por ele: `Aurora, !nome
  Bia` vale como `!nome Bia`, e *"Aurora?"* no chat faz ele acenar. `!nome` sozinho: ele diz como se chama.
- **Rótulo** (o nome em cima dele): sozinho no mundo, `Nova`; com mais jogadores (**LAN ou servidor**), `Nova (Pedro)`
  — todo mundo sabe de quem é cada parceiro. O Principal confere a cada 3 s e só chama `RenameAsync` quando o rótulo
  muda (alguém entrou ou saiu, ou o dono trocou o nome). Com um jogo/servidor de antes do ModBridge 0.3.5 (sem a ação
  `rename`), o exemplo avisa uma vez e segue: ele continua se chamando assim nas falas, só o rótulo não muda.
- **Onde o nome fica**: no `ctx.State` do Principal, como o modo — sobrevive ao hot reload e, com o estado salvo em
  `.state/state.json`, a reinícios do projeto. O 04 não tem memória persistente: apagando o `.state/` (ou rodando o
  exemplo de outra pasta), ele ganha um nome da lista de novo. No
  [06-MemoriaDoParceiro](../06-MemoriaDoParceiro/LEIAME.md#o-nome-do-parceiro) o nome fica na **memória global** e
  vira lembrança, como o resto do que ele sabe.

Capacidades: `companion.spawn`, `companion.control` (inclusive `rename`, do protocolo 1.5) e `player.query`
(obrigatórias). Opcionais: `npc.query` (defesa), `perception.vision` (defender só o que ele percebe),
`events.companion` (clique e fim das ações), `events.perception` (dica de hostil avistado), `events.entity` (placar e
o chat do `!nome`).

## Como rodar

- **Singleplayer:** bridge sem `--mock`, `gradlew runClient`, entre num mundo (sobrevivência, para ter mobs e
  dano) e rode o projeto no Studio (sessão `minecraft-1`) ou
  `dotnet run --project host/src/ModBridge.Host -- --project host/examples/minecraft/04-SegundoPlayer`.
  Ele chega dizendo o nome (*"Cheguei! Eu sou Nova."*). Clique com o botão direito nele para trocar de modo; agachado
  (Shift) + clique **com a mão vazia** para o relatório; `!nome Aurora` no chat troca o nome. No modo "coletar", ele
  busca os itens soltos por perto e entrega a você (quebre blocos, deixe um mob derrubar algo ou use `/summon item`).
- **Servidor com o ModBridge:** entre com o seu cliente (com o mod) e rode o seu `ModBridge.exe`. A política
  padrão `owner` dá o grupo `companion`; os outros jogadores veem o seu parceiro — com o rótulo `Nova (Pedro)` —, mas
  não o controlam (nem você o deles), nem trocam o nome dele. Sem o grupo, ou com `maxCompanionsPerPlayer` atingido,
  o exemplo avisa e tenta de novo a cada 2 min. Num servidor **sem** o mod não há companheiro: o exemplo avisa e fica
  parado.
- **Mock:** roda igual (o companheiro do mock segue, coleta a maçã e o graveto e ataca o zumbi se ele chegar
  perto do jogador; o nome aparece no `ListCompanions`).

`Partner.DismissOnStop = false` mantém o parceiro no mundo quando o projeto para.

**Protocolo 1.4 (ModBridge 0.3.4): o parceiro tem equipamento.** O que muda para este exemplo, sem mudar o código
dele (só o relatório deixou de responder ao clique agachado com um item na mão):

- **agachado + clique com um item na mão** passa o item a ele, e **um item que você joga (Q) perto dele** ele pega
  sozinho: são presentes, não coleta — ele fica com eles e **equipa sozinho** a melhor arma (mão principal), escudo
  (mão secundária) e armadura; o resto vai para a mochila. Por isso o relatório agora é com a mão vazia;
- **pegar não põe o item na mão**: coletar uma maçã não tira a espada que ele está usando;
- **`give` sem item entrega o último item que ele pegou** (e ainda carrega), não o da mão — então "coletar e
  entregar" continua igual e nunca entrega a espada dele por engano;
- ao atacar, ele usa a melhor arma que carrega.

Minerar, entregar o que ele carrega, `!inventario` e defender só com arma estão no
[06-MemoriaDoParceiro](../06-MemoriaDoParceiro/LEIAME.md#equipamento-e-mineração-protocolo-14).

Compatível com outros jogos: sim, com ressalvas (a lógica usa só a API genérica de companheiro; as animações
`wave`/`dance`/`sit`/`celebrate` e o `extra["owner"]`/`extra["invulnerable"]` são do Minecraft — em outro jogo o
parceiro só não anima e todos os companheiros contam como seus).
