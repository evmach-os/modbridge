# Minecraft 06 — Memória do parceiro

> **Versão completa:** o nativo **Parceiro sem IA** (`host/nativos/parceiro`; no Studio, **Nativos…**) é este parceiro
> evoluído — obter, procurar, fabricar, cavar escada, reflexos que aprendem, opções sem código. Este exemplo continua
> aqui para aprender. Desde o protocolo 1.6, com a vida em 0 ele **desliga** em vez de morrer: avisa uma vez, nenhum
> parceiro novo é chamado e ele volta ao que fazia ao religar.

O companheiro **"player 2"** do [04-SegundoPlayer](../04-SegundoPlayer/LEIAME.md) — segue, coleta e entrega,
defende o dono, recua, fica ocioso — agora com **memória persistente**: ele lembra das coisas **depois de parar o
projeto, fechar o jogo ou reiniciar o PC**. Lembra o **nome do dono** (em qualquer mundo), os **lugares** que você
marcou pelo chat (`!marcar casa` → `!ir casa`), **quantos itens** entregou, **o que minerou**, as **ameaças** que
viu, as **vitórias** e as **quedas** (com o dia do jogo), e o que **sente por cada jogador** (presentes sobem a
afinidade, pancadas descem). Quando você volta, ele cumprimenta pelo nome — *"Bem-vindo de volta, Pedro! Faz 2 dias
de jogo que você saiu."* — e `!lembra` conta o que ele sabe.

Ele tem **nome próprio**, que também lembra: um "nome de IA" da lista (*Nova*, *Kai*, *Íris*...), trocado com
`!nome Aurora` no chat — e num mundo com mais gente o nome em cima dele mostra o dono: *Nova (Pedro)*. Veja
[O nome do parceiro](#o-nome-do-parceiro).

E ele tem **equipamento** (protocolo 1.4): você **dá itens** a ele (agachado + clique com o item na mão, ou jogando o
item perto), ele **equipa sozinho** a melhor arma e armadura, **minera** (`!minerar ferro 3`: o que está à vista,
senão cava procurando), te
**entrega** o que carrega (`!me-da pão`) e só enfrenta monstros **com arma** — sem arma, fica colado em você e pede
uma.

Ele segue a uns **4–7 blocos** de você (o padrão do `FollowAsync`, 4,5 m, com a histerese do jogo: para ao chegar e só
volta a andar quando você se afasta mais 2,5 m) — não fica colado; só recuando ferido ou sem arma com monstro perto
ele cola em você de propósito. E **não fala à toa**: fala quando falam com ele (comandos, o nome dele no chat), quando
uma tarefa termina ou falha, quando ganha um item, com perigo perto de você e no reencontro — ocioso, ele faz gestos,
sem frases periódicas; coletando, comemora só a cada 10 itens.

Esta é a versão **sem IA**: tudo sai de regras e frases prontas. A versão **com IA**,
[06-MemoriaDoParceiroIA](../06-MemoriaDoParceiroIA/LEIAME.md), é o mesmo parceiro com um cérebro que conversa
lembrando do que já aconteceu.

## A memória: por mundo × global

```csharp
var mundo  = ctx.Memory("Parceiro");               // só deste mundo (o save do singleplayer, ou o servidor)
var global = ctx.Memory("Parceiro", global: true); // vale em todos os mundos
// "Parceiro" é a CHAVE da memória (Partner.MemoryName): não muda quando ele troca de nome próprio.
```

| Onde | O que guarda | Por quê |
| --- | --- | --- |
| **Global** (`_global`) | fatos `dono` (o seu nome), `nome` (o nome próprio dele), `itensEntreguesTotal`, `mundos` (por onde ele já passou); um episódio a cada mundo novo e a cada nome | É **você** — e ele: em outro save ele ainda sabe quem você é e como se chama |
| **Por mundo** (o `save_id` do mundo) | fatos `lugar:casa`, `lugar:mina`... (os lugares), `itensEntregues`, `ameacas`, `vitorias`, `quedas`, `ultimoDiaComDono`, `blocosMinerados`, `minerados` (item → quantidade) e `equipamento` (o que ele carrega, em palavras); episódios com o dia do jogo; as **relações** com cada jogador | "Casa" em um save é outro lugar (ou nenhum) em outro; num servidor, as pessoas são as daquele servidor — e o que ele carrega é do parceiro daquele mundo |

Crie um mundo novo e chame o parceiro: *"Mundo novo, Pedro? De você eu lembro, mas daqui ainda não conheço nada."*
— a global sabe o seu nome, a do mundo começa vazia. Volte ao mundo antigo: os lugares e as lembranças estão lá.

Os três tipos de coisa da memória, todos usados aqui:

- **Fatos** (`SetFact`/`GetFact`/`RemoveFact`/`Facts`): chave → valor em JSON. Contadores, o nome do dono e o dele, e cada
  lugar como um fato `lugar:<nome>` com `{ x, y, z, dia }` — um lugar por fato, para dar para ver e apagar um de
  cada vez (no Studio ou com `!esquecer`).
- **Episódios** (`Remember`): *"Vi Zumbi perto de Pedro."*, *"Pedro me deu espada de ferro e equipei (na mão)."*,
  *"Minerei 3 blocos de minério de ferro para Pedro (ferro bruto x3)."*, *"Caí em combate (causa: lava)."*, cada um
  com tipo (`ameaca`, `presente`, `mineracao`, `queda`...), de quem se trata (`about`), importância (uma queda vale
  0,9; uma ameaça, 0,3) e o **dia do jogo** (`gameDay`, do `world.query`: dia 1 = o primeiro dia do mundo).
  `Recent` dá os mais novos; `Recall("zumbi")` procura pelas palavras (sem acento nem maiúsculas), preferindo os
  novos e importantes.
- **Relações** (`About`/`Adjust`/`Met`): afinidade de -1 a 1 (presente de comida ou equipamento +0,10, flor +0,05,
  outro item +0,03, pancada -0,15, com o motivo guardado como nota — *"me deu pão"*), número de encontros e quando viu
  a pessoa pela última vez. O tom das falas muda com ela.

`Describe(about, query)` monta o texto com tudo isso (resumo, fatos, relação com `about`, lembranças que combinam
com `query` e as recentes) — é o que uma IA receberia. Aqui não há IA: `!lembra` escreve esse texto no log para
você ver o que o parceiro "sabe".

**Gravação.** Cada mudança fica na memória do host e é gravada sozinha uns segundos depois (agrupando várias), ao
parar e a cada recarga. Para o que não pode se perder, `SaveAsync()` grava na hora — `marcar-lugar` usa. A memória
vive no **host**, não no script: depois de um hot reload, `ctx.Memory("Parceiro")` devolve a mesma.

**Onde ficam os arquivos** (formato `json`, o padrão — `"memory": { "storage": "json" }` no manifesto):

```
<projeto>/.state/memoria/<mundo>/Parceiro.json      ← por mundo (no mock: mock-world)
<projeto>/.state/memoria/_global/Parceiro.json      ← global
```

Dá para abrir, ler e até editar com o projeto parado (renomear um lugar, zerar um contador). No Studio, o painel
**IA → Memória** lista as memórias por mundo e mostra fatos, relações e episódios, com botões para apagar um item ou
limpar tudo.

**Trocar para SQLite.** Mude o manifesto para `"memory": { "storage": "sqlite" }`: a mesma API passa a gravar tudo
num arquivo só, `.state/memoria.db` (tabelas `memories`, `facts`, `episodes`, `relationships`). Nada para instalar
— o motor do SQLite vai dentro do ModBridge. JSON é melhor para ler e editar à mão; SQLite, para memórias grandes
ou muitos personagens. A troca não converte o que já foi gravado no outro formato. Outras opções da seção:
`"autosaveSeconds"` (padrão 3) e `"maxEpisodes"` (padrão 300; passou disso, os episódios mais velhos e menos
importantes são cortados — na versão com IA, viram um resumo).

## O nome do parceiro

- **Nome de IA**: na primeira vez, ele ganha um nome de uma lista pronta (*Nova, Kai, Íris, Theo, Luma, Órion, Zara,
  Ravi, Vega, Atlas, Nyx, Sol, Jade, Echo, Lyra, Bento...* — `PartnerNames.Pool`). A escolha vem do ID do dono (o
  mesmo jogador ganha sempre o mesmo nome) e pula os nomes que outros companheiros da sessão já usam: ninguém repete
  nome no mesmo mundo.
- **Ele lembra**: o nome fica no fato global `nome` (vale em **todos os mundos**; um parceiro novo, depois de uma
  queda, volta com o mesmo nome) e cada troca vira lembrança na memória global — *"Pedro me deu o nome Aurora (antes
  eu era Nova)."*. A **chave** da memória continua `Parceiro` (`ctx.Memory("Parceiro")`, os arquivos
  `Parceiro.json`): trocar o nome não apaga nada do que ele sabe.
- **`!nome <novo>`** no chat (só o dono): de 1 a 20 letras, sem parênteses (eles são do rótulo); um nome que outro
  companheiro da sessão já usa é recusado. Ele fala o nome novo (*"Aurora? Gostei, Pedro! Agora eu sou Aurora — pode
  me chamar assim no chat."*) e passa a atender por ele: `Aurora, !seguir` vale como `!seguir`, e *"Aurora, vem cá"*
  (ou *"parceiro?"*) faz ele acenar e responder. `!nome` sozinho: ele diz como se chama (para qualquer jogador).
- **Rótulo** (o nome em cima dele): sozinho no mundo, `Nova`; com mais jogadores (**LAN ou servidor**), `Nova (Pedro)`
  — todo mundo sabe de quem é cada parceiro. O Principal confere a cada 5 s (junto com os encontros) e só chama
  `Companions.RenameAsync` (protocolo 1.5) quando o rótulo muda: alguém entrou ou saiu, ou o dono trocou o nome. Com um
  jogo/servidor de antes do ModBridge 0.3.5 (sem a ação `rename`), o exemplo avisa uma vez e segue: ele continua se
  chamando assim nas falas e na memória, só o rótulo não muda.
- As falas usam o nome: *"Prazer, Ana! Eu sou Nova e ando com Pedro."*, o relatório (agachado + clique com a mão
  vazia) começa com *"Eu sou Nova."* e os logs dizem `Nova #3: seguir → defender o dono`.

## Equipamento e mineração (protocolo 1.4)

**Dar um item a ele** — dois jeitos, de qualquer jogador:

- **agachado (Shift) + clique direito nele com o item na mão** (com a mão vazia, o mesmo gesto é o relatório);
- **jogar o item (Q) perto dele**: ele pega sozinho.

O jogo guarda o item onde faz sentido, sozinho: a **melhor arma** (maior dano: espada, machado, maça, tridente) vai
para a **mão principal** (a anterior vai para a mochila), **armadura** melhor para o corpo, **escudo** para a mão
secundária, e o resto — ferramentas, comida, blocos — para a **mochila**. Pegar uma maçã do chão não tira a espada da
mão. O jogo avisa com o evento `companion.item_received` (`item`, `count`, `from`, `source` = `click`/`thrown`,
`slot`, `equipped`): ele agradece (*"Espada de ferro na mão! Agora sim eu te defendo, Pedro."*), a afinidade com quem
deu sobe e vira lembrança.

**Minerar** (`!minerar <alvo> [quantidade]`, ação `minerar`): ele junta os blocos como um jogador — primeiro os **à
vista** (o mais perto, seguindo o veio); sem nada à vista, **cava procurando** (túnel 3x3 para a frente, ou escada para
baixo se na frente só tem terra) — e recolhe o que cair. Desde o protocolo 1.8, quem decide é o **host** (a biblioteca
`ModBridge.Voxels`: `VoxelJobs.Start` com `VoxelWorker.GatherAsync`); o mod do jogo só lê os blocos (`world.blocks`),
quebra um bloco e anda pelos pontos (`companion.dig`). Apelidos:

| Você diz | Vai para o host (o vocabulário do `VoxelGame`) |
| --- | --- |
| `ferro`, `carvão`, `cobre`, `ouro`, `diamante`, `redstone`, `lápis`, `esmeralda` | os minérios (com os de ardósia) |
| `pedra`, `madeira`, `terra`, `areia`, `cascalho` | `pedra` = pedra e pedregulho (nunca diorito/andesito/granito); `madeira` = troncos... |
| `minério` / `qualquer` | qualquer minério / qualquer bloco sólido |
| `minecraft:iron_ore`, `#minecraft:logs`, `obsidian` | o ID ou a tag direto |

**Regra de ferramenta = a do jogador**: sem a ferramenta certa o bloco não dá nada, então ele **não quebra** e avisa o
que falta — *"Me falta a ferramenta certa para minério de ferro."* (o trabalho do host termina com `reason =
missing_tool`). Ele usa a melhor ferramenta que carrega (na mochila), gasta a durabilidade, quebra no tempo
do jogador (dureza × ferramenta) e, no fim, volta à arma. Pedra e carvão pedem qualquer picareta; ferro, cobre e
lápis, picareta de pedra; ouro, diamante, redstone e esmeralda, picareta de ferro (madeira, terra e areia saem sem
ferramenta). O resultado vai para a memória: blocos
(`blocosMinerados`) e o que rendeu por item (`minerados`); `!lembra` conta.

**Defesa só com arma**: sem nenhuma arma (na mão ou na mochila), um hostil perto do dono faz ele **ficar colado em
você** (estado "ficar perto do dono (sem arma)") em vez de atacar, e avisa — no máximo uma vez por minuto.

**Num servidor** com o ModBridge, minerar usa a permissão **`companion.dig`** do `config/modbridge-server.json`:
ligada por padrão para o dono do companheiro (o admin pode desligar; aí `!minerar` responde que o servidor não
deixa). Em singleplayer/LAN do dono, sempre pode.

## O dono morreu: nada de parceiros acumulados

Com você **morto** (a tela de morte do Minecraft), um parceiro chamado naquela hora nascia e "sumia" (o Principal não
o achava) — e o Principal chamava outro a cada 5 s: 8 parceiros em 30 s. Agora:

- **dono morto, ninguém é chamado**: antes de chamar, o `chamar-parceiro` confere o dono na lista de jogadores
  (`Player.GetLocalAsync` → `Partner.IsDead`: vida 0, `Alive` falso ou a pose `dying`; um jogo que não manda a vida
  conta como vivo). Morto: avisa **uma vez** no log (`o dono morreu; espero ele voltar (renascer) para chamar o
  parceiro.`) e não chama; o Principal confere de novo a cada 5 s e, quando você renasce, `o dono voltou; chamando o
  parceiro.`;
- **sumiu logo depois de chegar** (menos de 3 s — `Partner.Lost` devolve a espera): o próximo chamado não é na hora:
  espera **5 s, 10 s, 20 s, 40 s... até 1 min**, dobrando a cada sumiço rápido seguido, e avisa **uma vez** por
  sequência (`... sumiu logo depois de chegar: não chamo outro na hora...`). Um parceiro que fica mais que isso zera a
  conta;
- **nunca dois**: antes de criar um, o `chamar-parceiro` procura os companheiros **seus** na lista (`extra["owner"]`):
  o mesmo ID, o nome dele, o nome antigo "Parceiro" — e, se não achar nenhum desses, **qualquer outro companheiro
  seu** é reaproveitado (ganha o nome e o rótulo do parceiro). Só cria um novo se você não tem nenhum.

## Arquivos

| Arquivo | Papel |
| --- | --- |
| `Compartilhado/PartnerMemory.cs` | **A memória**: as duas (`World`/`Global`), os nomes dos fatos, encontros (`Encounter`: cumprimento + `Met`), presentes e pancadas (`Adjust`), ameaças, vitórias, quedas, entregas, lugares (fatos `lugar:*`), o resumo de `!lembra` (`Recent`), `Recall`, `Describe` e `SaveAsync`. |
| `Principal/PartnerBrain.cs` | A máquina de estados do 04 (recuar > defender > modo escolhido, agora com "ir até um lugar") e, a cada 5 s, os **encontros** (dia do jogo, quem voltou depois de 2 min longe → cumprimento pelo nome) e o **rótulo** em cima dele (`Nova` ou `Nova (Pedro)`). Seguir: a uns 4–7 blocos (`FollowAsync(id, maxDistance: 24)`). Parceiro que some logo depois de chegar: o próximo chamado espera mais. |
| `Conexoes/PartnerLink.cs` | Reencontra o parceiro ao conectar; quando a sessão cai ou o projeto para, guarda a despedida e o dia do jogo (é dele que sai o "faz 2 dias"). |
| `Acoes/Sincronas/MarkPlace.cs` | `[Action("marcar-lugar")]` (argumento `nome`, padrão `casa`): a posição do dono vira o fato `lugar:<nome>`; grava na hora com `SaveAsync`. |
| `Acoes/Sincronas/RecallMemories.cs` | `[Action("lembrar")]` (argumentos `sobre` e `quem`): o resumo ou o `Recall` falado, e o `Describe` no log. |
| `Acoes/Sincronas/CycleMode.cs` | `[Action("trocar-modo")]`: seguir → coletar → ocioso (ou o modo pedido). |
| `Acoes/Assincronas/GoToPlace.cs` | `[Action("ir-ate-lugar", Concurrency = Replace)]` (argumento `lugar`): escolhe o modo "ir até" e, rodando pelo cérebro, anda até o lugar da memória e espera lá. |
| `Acoes/Assincronas/SummonPartner.cs` | `[Action("chamar-parceiro")]`: reencontra (pelo ID salvo, pelo nome que a memória lembra ou qualquer companheiro seu — nunca dois) ou chama o parceiro, já com o nome e o rótulo, e guarda o dono. Com o dono morto, não chama: espera ele renascer. Se o jogo demorar mais que o prazo da chamada (logo que o mundo abre), é Info e nova tentativa, não erro. |
| `Acoes/Assincronas/CollectAndDeliver.cs` | `[Action("coletar-entregar")]`: pega e entrega (o `give` sem item entrega o último que ele pegou — nunca a espada da mão); conta na memória do mundo e na global e comemora a cada 10 (sem "Aqui está!" a cada item). |
| `Acoes/Assincronas/MineBlocks.cs` | `[Action("minerar", Concurrency = Skip)]` (argumentos `alvo`, `quantidade`, `raio`): um trabalho do host (`VoxelJobs.Start` → `VoxelWorker.GatherAsync`), espera o `WorkResult`, conta o que entrou no inventário, guarda na memória e fala o resultado. |
| `Acoes/Assincronas/PickUpItem.cs` | `[Action("pegar-item", Concurrency = Skip)]` (argumento `item`): pega do chão e fica com ele; conta onde o jogo guardou. |
| `Acoes/Assincronas/HandOver.cs` | `[Action("entregar-item", Concurrency = Skip)]` (argumentos `para`, `item`, `quantidade`): entrega a você (ou a outro jogador) um item que ele carrega, ou a mochila toda; deixa o resultado em `Partner.Report`. |
| `Acoes/Assincronas/DefendOwner.cs` | `[Action("defender")]`: ataca o hostil; a vitória vira lembrança com o nome do inimigo. |
| `Eventos/player.chat/OnChatCommand.cs` | Os comandos do chat (abaixo), também com o nome na frente (`Nova, !seguir`); chamado pelo nome sem comando, acena e responde. |
| `Eventos/companion.interact/OnPartnerClicked.cs` | Clique do dono = troca o modo; agachado com a mão vazia = relatório (com o equipamento); agachado com um item = passar o item (quem cuida é o `OnItemReceived`). |
| `Eventos/companion.item_received/OnItemReceived.cs` | Ganhou um item: agradece, afinidade com quem deu sobe, lembrança e o fato `equipamento`. |
| `Eventos/entity.damaged/OnPartnerHurt.cs` | Um jogador bateu no parceiro: afinidade desce e ele reclama. |
| `Eventos/perception.changed/OnPartnerSight.cs` | Hostil avistado: dica para a defesa e lembrança "Vi Zumbi perto de Pedro." |
| `Eventos/entity.died/OnFoeDefeated.cs` | O parceiro caiu: lembrança importante com a causa e o dia. |
| `Eventos/companion.action_finished/OnPartnerActionFinished.cs` | Acorda quem espera o fim de uma ação do jogo (pegar, entregar, andar até), com o evento. |
| `Compartilhado/Partner.cs` | Estado desta execução (com `lock`): IDs, dono, dia do jogo, o nome dele e o rótulo, nomes dos jogadores, modo e destino, o último inventário (`Gear`, `Armed`), as tarefas (`Errands`), achar um jogador pelo nome, espera pelo fim das ações. |
| `Compartilhado/PartnerNames.cs` | O nome próprio: a lista de "nomes de IA", a escolha pelo dono (`Settle`, com a memória), as regras e a troca (`RenameAsync`: `!nome`), o rótulo com o dono (`KeepLabelAsync`: `RenameAsync` do jogo só quando muda) e "me chamou?" no chat. |
| `Compartilhado/PartnerGear.cs` | O equipamento: apelidos em português (itens e alvos de mineração), nomes falados (*"espada de ferro"*), ler o inventário (`GetInventoryAsync`), equipar (`EquipAsync`), "tem arma?", o resultado da mineração (`MineResult`). |
| `Compartilhado/PartnerTalk.cs` | Falas: humor pela afinidade, agradecimentos, mineração, "sem arma", tempos ("2 dias", "3 horas"), animações e chamadas "seguras". |

## Comandos do chat

| Comando | Quem | O que faz |
| --- | --- | --- |
| `!marcar <lugar>` | dono | Guarda a sua posição como um lugar **deste mundo** (sem nome: `casa`). Marcar de novo substitui. |
| `!lugares` | todos | Lista os lugares marcados neste mundo. |
| `!ir <lugar>` | dono | O parceiro vai até lá e espera (até você trocar o modo: clique, `!seguir`...). |
| `!esquecer <lugar>` | dono | Apaga o lugar da memória. |
| `!lembra` | todos | O resumo: números deste mundo e de todos, lugares, o que ele sente por **quem perguntou**, a lembrança mais nova. |
| `!lembra <palavra>` | todos | As lembranças deste mundo com a palavra: `!lembra zumbi`, `!lembra casa`, `!lembra Ana`. |
| `!seguir`, `!coletar`, `!ficar` | dono | Troca o modo. |
| `!nome` | todos | Ele diz como se chama. |
| `!nome <novo>` | dono | Troca o nome dele (1 a 20 letras, sem parênteses): `!nome Aurora`. Vira lembrança e o rótulo muda na hora. |
| `!minerar <alvo> [quantidade]` | dono | Junta blocos (à vista primeiro, senão cava): `!minerar ferro 3`, `!minerar 5 de pedra`, `!minerar madeira`. |
| `!pegar [item]` | dono | Pega um item do chão e fica com ele (`!pegar pão`; vazio = o mais próximo). |
| `!me-da [item] [quantidade]` | dono | Te entrega um item que ele carrega: `!me-da pão 2`, `!me-da ferro`, `!me-da espada`; sem item = a mochila toda. |
| `!entregar <jogador> [item] [quantidade]` | dono | O mesmo, para outro jogador: `!entregar Ana pão 2`, `!entregar Ana` (a mochila toda). |
| `!inventario` | todos | O que ele carrega: mãos, armadura e mochila. |
| `!equipar [item]` | dono | Põe na mão (ou no corpo) um item que ele carrega: `!equipar picareta`, `!equipar espada`; vazio = o melhor de tudo. |
| `!ajuda` | todos | A lista. |

Todos valem com o nome dele na frente: `Nova, !seguir`, `parceiro: !lembra`.

**Presentes** são itens de verdade: agachado + clique nele com o item na mão (ou jogue perto, com Q). Comida e
equipamento sobem a afinidade 0,10; flor, 0,05; outra coisa, 0,03. Clique normal (com qualquer coisa na mão) troca
o modo, como no 04; agachado com a mão vazia dá o relatório — vida, o que está fazendo, modo e equipamento.

O que mostra:

- `ctx.Memory(nome)` × `ctx.Memory(nome, global: true)` e o que faz sentido em cada uma — e um nome próprio que muda
  sem mudar a chave da memória;
- fatos, episódios (com `about`, importância e dia do jogo) e relações — e a memória mudando o comportamento
  (cumprimento, tom das falas, lugares para onde ele sabe ir);
- `Recent`, `Recall` e `Describe` para "lembrar"; `SaveAsync` para gravar na hora;
- memória que sobrevive ao **hot reload** (vive no host), à **parada** e à troca de **mundo**;
- equipamento (protocolo 1.4): `GetInventoryAsync` e `EquipAsync`; mineração decidida pelo host (protocolo 1.8:
  `ModBridge.Voxels`, `VoxelJobs`); o evento `companion.item_received` e o
  `companion.action_finished` com dados (`PendingAction.Finished`), "tarefas" por cima do modo sem brigar com a
  máquina de estados, e a memória do que ele minerou e de quem lhe deu o quê;
- tudo o que o 04 mostra (máquina de estados, ações síncronas e assíncronas, os tipos de evento, multiplayer, o
  nome com o rótulo do dono — aqui lembrado na memória global, não no `ctx.State`).

Capacidades: `companion.spawn`, `companion.control` (inclusive `rename`, do protocolo 1.5: o nome em cima dele) e
`player.query` (obrigatórias). Opcionais: `world.query` (o
dia do jogo e a identidade do mundo — sem ela, a memória "por mundo" usa `minecraft-padrao` e as lembranças ficam sem
dia), `npc.query` (defesa e ameaças), `perception.vision`, `events.companion` (clique, presentes, itens recebidos e fim
das ações), `events.perception` (ameaças avistadas), `events.entity` (chat, pancadas e quedas), **`companion.inventory`**
(receber itens, `!inventario`, `!equipar`, "tem arma?"; sem ela, ele defende sempre, como antes) e
**`companion.dig`** + **`world.blocks`** (`!minerar`, protocolo 1.8). Todas do lado servidor do Minecraft (num
servidor, pelo relé, com a permissão `companion.dig` para minerar).

## Como rodar

- **Singleplayer:** bridge sem `--mock`, `gradlew runClient`, entre num mundo e rode o projeto no Studio (sessão
  `minecraft-1`) ou
  `dotnet run --project host/src/ModBridge.Host -- --project host/examples/minecraft/06-MemoriaDoParceiro`.
  Escreva `!ajuda` no chat. Teste: `!marcar casa`, ande um pouco, `!ir casa`; dê um pão a ele (agachado + clique com
  o pão na mão); `!nome Aurora`; pare o projeto, feche o jogo, volte no dia seguinte do jogo — ele lembra (e ainda se
  chama Aurora). Abra `.state/memoria/` para ver os arquivos.
  Equipamento: com um monstro por perto ele só fica do seu lado; dê uma espada de ferro (agachado + clique) e ele
  passa a defender. Dê uma picareta de pedra, ache uma encosta com ferro à vista e `!minerar ferro 2`; `!inventario`
  mostra o ferro bruto na mochila e `!me-da ferro` entrega. `!minerar diamante` sem picareta de ferro: ele avisa o
  que falta. O roteiro `parceiro` de `host/tools/ModBridge.E2E` testa tudo isso no jogo real.
  Morra de propósito (`/kill`) e fique na tela de morte: o log diz uma vez `o dono morreu; espero ele voltar...` e
  nenhum parceiro novo aparece; renasça e ele volta (o mesmo, se ainda estiver no mundo).
- **Servidor com o ModBridge:** como o 04 (o seu parceiro, pelo relé, com as permissões do servidor). A memória
  "por mundo" é a do servidor (nome do mundo + semente); os outros jogadores veem o rótulo `Nova (Pedro)` e, quando
  chegam perto, viram relações (*"Prazer, Ana! Eu sou Nova e ando com Pedro."*), podem dar presentes e usar `!lembra`.
- **Mock:** roda igual, com o mundo `mock-world` (`.state/memoria/mock-world/Parceiro.json`). Sem teclado, use
  **Executar ação**: `marcar-lugar` (marca `casa` onde o jogador do mock está), `lembrar` (com ou sem `sobre`),
  `ir-ate-lugar`, `minerar` (`{"alvo": "pedra", "quantidade": 2}`), `pegar-item` e `entregar-item`.

`Partner.DismissOnStop = false` mantém o parceiro no mundo quando o projeto para (a memória é gravada do mesmo jeito).

Compatível com outros jogos: sim, com ressalvas (a memória e os comandos de chat são genéricos; o que é do Minecraft
é o mesmo do 04 — animações, `extra["owner"]`/`extra["invulnerable"]` — e os apelidos e nomes de itens e blocos em
`PartnerGear` — IDs `minecraft:...`, tags de minério; num jogo sem `world.query` tudo fica num mundo padrão por jogo;
sem `companion.inventory`/`companion.dig`, ele não recebe itens nem minera e defende sempre).
