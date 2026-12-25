# Minecraft 06 — Memória do parceiro (com IA)

> **Versão completa:** o nativo **Parceiro com IA** (`host/nativos/parceiro-ia`; no Studio, **Nativos…**) é este parceiro
> evoluído — pedidos em linguagem natural ("procura ferro"), tarefas do começo ao fim, autonomia, reflexos que aprendem,
> opções sem código. Este exemplo continua aqui para aprender. Desde o protocolo 1.6, a antena na cabeça dele fica acesa
> com o motor de IA no ar (apagada sem ele) e, com a vida em 0, ele **desliga** em vez de morrer: avisa uma vez, nenhum
> parceiro novo é chamado e ele não age até religar.

O mesmo parceiro do [06-MemoriaDoParceiro](../06-MemoriaDoParceiro/LEIAME.md) — segue, coleta, defende, vai aos
lugares marcados e **lembra** de tudo entre sessões e mundos —, agora com um **cérebro de IA** (`Cerebros/PartnerMind.cs`)
que **conversa no chat lembrando do que já aconteceu**: chama você pelo nome, cita o lugar que vocês marcaram, a
queda de anteontem, o pão que você deu. E a IA também **escreve** na memória: anota combinados ("amanhã a gente
volta pra mina"), guarda fatos e muda a **opinião** sobre quem é gentil ou grosseiro com ele.

Ele tem **nome próprio** (um "nome de IA" como *Nova*, lembrado na memória global — veja
[O nome do parceiro](../06-MemoriaDoParceiro/LEIAME.md#o-nome-do-parceiro)) e **atende por ele**: o cérebro acorda
quando alguém o chama pelo nome no chat (*"Nova, vem cá"*), e o dono troca o nome com `!nome Aurora` ou só pedindo —
*"agora você se chama Aurora"* (ferramenta `mudar_nome`). Num mundo com mais gente, o nome em cima dele mostra o dono:
*Nova (Pedro)*.

Pela conversa ele também usa o **equipamento** (protocolo 1.4): *"minera 5 de ferro"*, *"me dá 1 pão"*, *"dá os
itens pra Ana"*, *"usa a espada"*, *"o que você tem?"* — as ferramentas rodam as mesmas ações dos comandos `!minerar`,
`!me-da`, `!entregar` e `!equipar` da versão sem IA (que continuam valendo, com ou sem o motor).

Quando a IA **só promete** (*"Vou pra casa agora mesmo!"*, sem chamar a ferramenta), um **reconhecedor de ordens**
cumpre a ordem do dono do mesmo jeito — veja [Quando a IA só promete](#quando-a-ia-só-promete-o-reconhecedor-de-ordens).
E ele **não fala à toa**: só quando falam com ele, quando uma tarefa termina, quando ganha um item, com perigo perto de
você e no reencontro — veja [Quando ele fala](#quando-ele-fala).

Precisa da **IA local ativa** (motor-llm): na galeria do Studio, esta versão só abre com a IA pronta. Os comandos
`!...` e o corpo (máquina de estados) funcionam igual sem ela.

```csharp
// Pedido avulso com a memória (Compartilhado/PartnerVoice.cs): o cumprimento de quem volta.
var fala = await ctx.Ai("rapido")
    .Prompt($"{quem} acabou de chegar perto de você. Cumprimente {quem} pelo nome...")
    .WithMemory(PartnerMemory.World(ctx), about: quem)    // "Memória de Parceiro" = Describe(about, query: o prompt)
    .AskOrDefaultAsync(frasePronta, ct);

// No cérebro: ferramentas do parceiro + ferramentas de memória (lembrar, anotar, guardar_fato, opiniao).
protected override GameToolset? Tools(ScriptContext ctx) =>
    GameToolset.ForCompanion(ctx.Session, id).Except("andar_ate", "seguir", "entregar_item", ...)
        .Add<PlaceArgs>("ir_para_lugar", "...", ...)
        .Add<DeliverArgs>("entregar_itens", "...", (a, ct) => DeliverAsync(...))  // roda a ação "entregar-item" e espera
        .Add<MineArgs>("minerar", "...", ...)                                     // mesmo nome do GameToolset: substitui
        .WithMemory(PartnerMemory.World(ctx));
```

## Como a IA usa a memória

| Quando | Como | O que mostra |
| --- | --- | --- |
| Alguém fala com ele no chat | o cérebro acorda (`WakeOn = ["player.chat"]`, sem ritmo: `EveryMs = 0`; `ShouldWake`: o dono, sozinho no mundo, sempre — com mais jogadores, como os outros: chamando-o pelo nome ou de "parceiro"; ignora os `!...`, também com o nome na frente); `Perceive` põe o **Describe** da memória do mundo (sobre quem falou, com as lembranças que combinam com a mensagem) e o da global, que traz o fato `nome` | ler a memória no pedido |
| A IA quer lembrar de algo que não veio no texto | ferramenta `lembrar(consulta, sobre?)` → `Recall` | buscar na memória |
| Contaram algo que vale guardar | `anotar(texto, importancia?, sobre?)` → `Remember`; `guardar_fato(chave, valor)` → `SetFact` | escrever na memória |
| Foram gentis ou grosseiros com ele | `opiniao(quem, mudanca, motivo)` (de -0,3 a 0,3) → `Adjust` | a relação decidida pela IA |
| Cada conversa | `ActAsync` guarda *"Pedro disse "..."; respondi "..."."* como episódio sobre quem falou — se ele ficou quieto (a resposta foi o silêncio, `-`), nada: conversa sem conteúdo só encheria a memória | memória do que foi dito |
| Alguém volta depois de 2 min longe | a memória monta o cumprimento pronto e a IA o diz do jeito dela (`WithMemory`, perfil `rapido`) | pedido avulso com `WithMemory` |
| `!lembra` | a IA conta o que lembra (`WithMemory` + a global com `WithContext`); `!lembra zumbi` continua sendo `Recall` puro | resumir a memória em palavras |
| Passou de `maxEpisodes` (300) | o host pede ao motor-llm um **resumo** dos episódios mais velhos; ele entra no `Describe` daí em diante | memória longa sem crescer para sempre |

Os pedidos pedem ao modelo para **nunca inventar lembranças**: o que não está na memória, ele não "lembra". A
conversa do cérebro continua entre ciclos (`Conversation()`), mas quem dura é a memória: o histórico do motor some
quando ele fecha; os episódios, os fatos e as relações, não.

## O corpo pela conversa: ferramentas do parceiro

| Ferramenta | Pedido | O que faz |
| --- | --- | --- |
| `mudar_modo(modo)` | "vem comigo", "fica aí", "cata as coisas" | seguir, ficar ou coletar (o modo da máquina de estados) |
| `ir_para_lugar(lugar)` / `marcar_lugar(lugar)` | "vai pra casa", "marca aqui como mina" | a ação `ir-ate-lugar` / `marcar-lugar`. O nome é só a palavra; se o modelo mandar `"lugar:casa"` (a chave do fato que ele vê na memória), o prefixo e as aspas são tirados. Lugar desconhecido: o erro lista os lugares marcados |
| `entregar_itens(para?, item?, quantidade?)` | "me dá os itens", "me dá 1 pão", "dá os itens pra Ana" | a ação `entregar-item` (a do `!me-da`/`!entregar`): `para` vazio = quem pediu (ou um nome de jogador); `item` vazio = a mochila toda (nunca a arma da mão); a ferramenta **espera** o jogo avisar o fim (até 8 s) e devolve `ok: entreguei pão x1 a Pedro` ou o erro (`não tenho pão (tenho: ...)`) |
| `minerar(alvo, quantidade?, raio?)` | "minera 5 de ferro" | a ação `minerar` (a do `!minerar`): começa e volta na hora; quando terminar, o parceiro fala o resultado (*"Pronto! Minerei 5 blocos de minério de ferro: ferro bruto x5."*) ou a ferramenta que falta |
| `equipar(item?, slot?)` | "usa a espada", "pega a picareta" | põe na mão (ou no corpo) um item que ele carrega, pelo apelido (`espada`, `picareta`, `escudo`) ou ID |
| `inventario_parceiro()` | "o que você tem?" | a do `GameToolset` (só leitura); a nota **Agora** do pedido já traz o equipamento, a tarefa em andamento e "sem arma" |
| `mudar_nome(nome)` | "agora você se chama Aurora" | a mesma rotina do `!nome` (`PartnerNames.RenameAsync`): só o **dono** pede; valida (1 a 20 letras, sem parênteses, sem repetir o de outro companheiro), guarda no fato global `nome` com a lembrança *"Pedro me deu o nome Aurora (antes eu era Nova)."*, troca o rótulo em cima dele e devolve `ok: agora você se chama Aurora` — a IA fala o nome novo na resposta |

`minerar`, `equipar` e `mudar_nome` têm o mesmo nome das ferramentas do `GameToolset.ForCompanion` e as
**substituem** (`Add` com o mesmo nome — não use `Except` para tirar a do `GameToolset`: ele esconderia a daqui
também): as daqui passam pelas ações e rotinas do projeto — o corpo não briga com a máquina de estados (as tarefas
ficam em `Partner.Errands`), a memória conta o que ele minerou e entregou, e o nome novo vai para a memória e para o
rótulo (a `mudar_nome` do `GameToolset` só trocaria o nome no jogo). `pegar_item` e `entregar_item` "crus" ficam de
fora (`Except`). O system prompt traz um exemplo de pedido → ferramenta para cada uma (os modelos pequenos acertam mais
assim) e os apelidos de mineração. Receber itens (agachado + clique, ou jogados perto), a regra de ferramenta e a
defesa só com arma são da versão sem IA — veja o [LEIAME dela](../06-MemoriaDoParceiro/LEIAME.md#equipamento-e-mineração-protocolo-14).

## Quando a IA só promete: o reconhecedor de ordens

Os modelos pequenos às vezes **dizem** que vão fazer e **não chamam** a ferramenta. Visto com o `gemma-4-E2B-it` de
verdade: *"Parceiro, vai pra casa e me espera lá"* → *"Vou pra casa agora mesmo, não se preocupe."* — e ele ficou
parado. O system prompt já pede "CHAME a ferramenta — não basta dizer que vai fazer", com um exemplo por ferramenta;
não basta sempre. Então o cérebro confere:

1. cada ferramenta de **ação** do exemplo (`mudar_modo`, `ir_para_lugar`, `marcar_lugar`, `entregar_itens`, `minerar`,
   `equipar`, `mudar_nome`) marca o número do ciclo em que rodou (`Acted`, antes de rodar — uma entrega que ainda
   espera o jogo já conta);
2. no `ActAsync`, se o ciclo veio de uma mensagem do **dono**, nenhuma ferramenta de ação rodou e o
   **reconhecedor de ordens** (`Compartilhado/PartnerIntents.cs`) entende a frase, ele cumpre a ordem pela **mesma
   rotina** da ferramenta (`GoTo`, `ChangeMode`, `DeliverAsync`, `Mine`, `EquipAsync`, `ChangeNameAsync` — nada de
   lógica repetida) e registra no log:
   `a IA não chamou a ferramenta; executei a ordem reconhecida: ir_para_lugar(lugar: casa) → ok: indo até "casa"`;
3. a fala é a da IA, se ela combina com o que aconteceu (a ordem deu certo: *"Vou pra casa agora mesmo!"* virou
   verdade; num nome novo, só se a fala já traz o nome); senão uma confirmação curta (*"Indo pra casa!"*, a frase do
   modo, *"Vou minerar 5 de minério de ferro!"*, *"Entreguei pão x1 a Pedro."*) — e, se não deu, o motivo
   (*"Não deu: não há lugar "casa" marcado neste mundo (lugares: mina)."*), nunca a promessa falsa.

Sem o motor (o `Fallback`), vale o mesmo: a ordem é cumprida e ele confirma, em vez da frase pronta
(`a IA não respondeu; executei a ordem reconhecida: ...`). A IA continua sendo o caminho principal: o reconhecedor só
cobre a promessa vazia, e só para as ordens comuns.

**Conservador de propósito** — na dúvida, nenhuma ordem (fica tudo com a IA):

- a mensagem é comparada **sem acento e sem maiúsculas** (*"Vá até a CASA!"* = `va ate a casa`), **sem o nome dele**
  no começo ou no fim (*"Nova, vem comigo"*, *"vem comigo, parceiro"*), sem "por favor" e sem palavras de começo que
  não mudam a ordem ("agora", "então", "ok", "pode", "você pode");
- a frase tem de **começar com a ordem**, e o que sobra no fim só pode ser enfeite ("agora", "já", "rápido", "de novo",
  "e me espera lá"): *"vai pra casa e pega madeira"* (duas ordens) não é nenhuma; mais de 16 palavras, também não;
- **negação** ("não", "nem", "nunca") em qualquer lugar = nenhuma ordem;
- **lugar**: só um lugar marcado neste mundo (ou `casa` — se não estiver marcada, ele diz que não conhece); **jogador**:
  só um nome que ele já viu na lista de jogadores; **item** e **alvo de mineração**: só os apelidos da tabela
  (`PartnerGear.IsKnownItem`/`IsMineAlias`), nunca uma palavra solta;
- **nome novo**: as formas claras (*"vou te chamar de Aurora"*, *"seu nome agora é Aurora"*, *"você se chama Aurora"*)
  com até duas palavras; as ambíguas (*"seu nome é Aurora"*, *"agora você é Aurora"*) só com cara de nome — uma
  palavra escrita com maiúscula, ou um nome da lista —, nunca numa pergunta (*"seu nome é Nova?"*) nem com adjetivo
  (*"seu nome é lindo"*, *"vou te chamar de volta"*). Só o dono troca, como no `!nome`.

| O dono diz | Vira |
| --- | --- |
| "vai / vá / volta / corre / vamos pra / para / até (a) casa" (ou outro lugar marcado) | `ir_para_lugar(lugar: casa)` |
| "me segue", "vem comigo", "vem cá", "segue", "bora" | `mudar_modo(modo: seguir)` |
| "fica aí", "espera", "me espera aqui", "para aí", "fique" | `mudar_modo(modo: ficar)` |
| "coleta", "recolhe", "pega os itens do chão", "cata as coisas" | `mudar_modo(modo: coletar)` |
| "me dá os itens", "entrega tudo", "me passa o que você pegou" | `entregar_itens()` — a mochila toda, a quem pediu |
| "me dá 1 pão", "me passa a picareta", "joga o ferro pra mim" | `entregar_itens(item: pao, quantidade: 1)` |
| "dá os itens pra Ana", "entrega 2 pães pro Pedro" | `entregar_itens(para: Ana, ...)` |
| "minera 5 de ferro", "pega 3 pedras", "vai buscar madeira", "me arruma um pouco de carvão" | `minerar(alvo: ferro, quantidade: 5)` (sem número: 1 bloco) |
| "usa a espada", "equipa a picareta de ferro", "segura o escudo" | `equipar(item: espada)` |
| "vou te chamar de Aurora", "seu nome é Aurora", "agora você é Aurora" | `mudar_nome(nome: Aurora)` |
| "o que você tem?", "o que tem aí na mochila", "inventário" | só fala — *"Estou com: ..."* — e só se a IA não respondeu |

## Quando ele fala

Ele não manda mensagem periódica só para mostrar que "está on": que ele está ativo, já dá para ver (ele anda, segue,
age) — e essas falas enchiam o chat, o contexto da IA e a memória. Ele **fala** quando:

- **falam com ele** (o chat dirigido a ele: do dono, sozinho no mundo; dos outros — e do dono, com mais gente — chamando
  pelo nome ou de "parceiro"). O cérebro não tem ritmo (`EveryMs = 0`; antes, a cada minuto ele "comentava algo da
  memória"); acordado à mão no Studio, ainda pode comentar;
- **uma tarefa pedida termina ou falha** (minerar, entregar, ir até um lugar, marcar um lugar...);
- **recebe um item**;
- há **perigo para o dono** (vai defender, está sem arma, está ferido);
- **reencontra** alguém (o primeiro encontro e a volta do dono, uma vez; quem volta depois de 2 min longe).

Sem o motor, as frases prontas só respondem a quem falou com ele, em rodízio (nunca a mesma duas vezes seguidas), e
dizem a verdade ("me enrolei aqui... os comandos com ! sempre funcionam") — nada de "Tô aqui!". Ocioso, ele faz gestos
(animação, olhar para você), sem falar; coletando, entregar cada item já se vê — ele só comemora a cada 10. Resposta da
IA sem nenhuma letra nem número (`-`, `...`, `*`, só emoji) é silêncio (`PartnerVoice.Clean`), e silêncio não vira
lembrança.

O corpo (máquina de estados, da versão sem IA) segue a uns **4–7 blocos** de você, sem ficar colado, e nunca acumula
parceiros: com você **morto** (a tela de morte), ele não é chamado de novo até você renascer — veja
[O dono morreu](../06-MemoriaDoParceiro/LEIAME.md#o-dono-morreu-nada-de-parceiros-acumulados).

O resto — global × por mundo, fatos, episódios, relações, arquivos `.state/memoria/...`, `SaveAsync`, JSON ×
SQLite, o nome próprio e o rótulo — é igual à versão sem IA: veja o
[LEIAME dela](../06-MemoriaDoParceiro/LEIAME.md#a-memória-por-mundo--global).
Os arquivos ficam em `.state/memoria/<mundo>/Parceiro.json` e `.state/memoria/_global/Parceiro.json`; com
`"memory": { "storage": "sqlite" }`, em `.state/memoria.db`. O resumo feito pela IA aparece no campo de resumo da
memória (e no painel **IA → Memória** do Studio).

## Arquivos

Os mesmos da versão sem IA (ver a tabela de lá), mais:

| Arquivo | Papel |
| --- | --- |
| `Cerebros/PartnerMind.cs` | `[Brain("parceiro", EveryMs = 0, WakeOn = ["player.chat"])]`: a voz e a cabeça. O system prompt diz o nome dele ("Você é Nova..."); acorda só com o chat dirigido a ele (o dono, sozinho no mundo; quem o chama pelo nome). Memória no `Perceive`, ferramentas do parceiro (`mudar_modo`, `ir_para_lugar`, `marcar_lugar`, `entregar_itens`, `minerar`, `equipar`, `mudar_nome`, `inventario_parceiro`, `olhar_para`, `animacao`, `ver_arredores`) e de memória; as de ação marcam o ciclo em que rodaram. No `ActAsync`: a ordem que a IA só prometeu (reconhecida por `PartnerIntents`) é cumprida pela mesma rotina da ferramenta; a conversa vira lembrança (o silêncio, não). `Fallback` só para quem falou com ele, em rodízio. Sem ritmo: nada de comentário periódico. |
| `Compartilhado/PartnerIntents.cs` | O **reconhecedor de ordens**: a mensagem do dono (sem acento, sem maiúsculas, sem o nome dele) → ir a um lugar, modo, entregar, minerar, equipar, nome novo ou "o que você tem?" — conservador: a ordem no começo, só enfeite no fim, sem negação, só lugares, jogadores e apelidos conhecidos. `Describe()` dá a ordem no formato da ferramenta, para o log. |
| `Compartilhado/PartnerVoice.cs` | Pedidos avulsos com `WithMemory`: o cumprimento de quem volta e o `!lembra` contado pela IA, com a personalidade no nome atual dele; a nota "Agora" (modo, tarefa em andamento, equipamento, lugares, dia do jogo). |

E muda:

| Arquivo | O que muda |
| --- | --- |
| `Principal/PartnerBrain.cs` | O cumprimento do reencontro sai pela IA (`ctx.Fire(PartnerVoice.GreetAsync)`), sem parar a máquina de estados. |
| `Acoes/Sincronas/RecallMemories.cs` | `lembrar` sem `sobre`: a IA conta (`PartnerVoice.TellMemoriesAsync`); sem o motor, o resumo pronto. |
| `Eventos/player.chat/OnChatCommand.cs` | Só os `!...` (também `Nova, !seguir`); o resto do chat — inclusive quem chama pelo nome — é do cérebro. |
| `modbridge.project.json` | Os dois perfis com `"preload": true` (carregam ao iniciar o projeto, em segundo plano) e prazo maior: `visao` 30 s (um ciclo com ferramentas — uma entrega espera até 8 s — cabe no prazo), `rapido` 45 s (se o cumprimento chegar antes de o Qwen terminar de carregar, não estoura). |

O que mostra:

- `WithMemory(memória, about: quem)` em pedidos avulsos e a memória no `Perceive` de um cérebro;
- as **ferramentas de memória** ao lado das ferramentas do jogo e de ferramentas próprias (`Add<TArgs>`), com o
  corpo ficando com a máquina de estados (a IA muda o **modo**, não anda sozinha);
- a IA **escrevendo** na memória (anotar, guardar fato, opinião) e o **resumo automático** dos episódios antigos;
- tudo o que a versão sem IA mostra.

Perfis: **`visao`** (padrão, o do cérebro e do `!lembra`) = `gemma-4-E2B-it` na `gpu:0`, carregado ao iniciar, até
120 tokens de resposta (ele tem ferramentas), prazo de 30 s; **`rapido`** = `Qwen3.5-0.8B` na `gpu:1`, também
carregado ao iniciar, até 60 tokens, temperatura 0,7 (cumprimentos variados), prazo de 45 s (a pré-carga é em segundo
plano, um modelo de cada vez: o primeiro cumprimento pode chegar com o Qwen ainda carregando), reserva `visao`.

Capacidades: as da versão sem IA — `companion.spawn`, `companion.control` e `player.query` (obrigatórias);
`world.query`, `npc.query`, `perception.vision`, `events.companion`, `events.perception`, `events.entity`,
`companion.inventory`, `companion.dig` e `world.blocks` (opcionais; `events.entity` traz o chat que acorda o cérebro; sem
`companion.dig`/`companion.inventory`, as ferramentas `minerar`/`equipar`/`inventario_parceiro` nem aparecem para a
IA). Num servidor, minerar usa a permissão `companion.dig` (ligada por padrão para o dono do companheiro). O contexto do jogo no cérebro usa `player.query`,
`world.query` e `npc.query` quando houver.

Sem o motor-llm: o cérebro cai no `Fallback` (só para quem falou com ele: uma de três frases prontas com o nome de
quem falou, em rodízio — e, se o dono deu uma ordem que o reconhecedor entende, ela é cumprida e ele confirma no lugar
da frase pronta), o cumprimento sai pronto ("Bem-vindo de volta, Pedro! Faz 2 dias de jogo que você saiu.") e
`!lembra` fala o resumo pronto. Os comandos `!minerar`, `!pegar`, `!me-da`, `!entregar`, `!inventario`, `!equipar` e
`!nome` funcionam igual. A memória continua sendo lida e escrita pelo código (presentes, pancadas, ameaças,
lugares, conversas); sem IA, os episódios antigos são cortados em vez de resumidos.

## Como rodar

1. Abra o **EvMachMotorLLM.exe** (o `gemma-4-E2B-it` tem ferramentas; o `Qwen3.5-0.8B` faz os cumprimentos).
2. **Singleplayer:** bridge sem `--mock`, `gradlew runClient`, entre num mundo e rode o projeto (galeria →
   Minecraft → 06 → "com IA", ou
   `dotnet run --project host/src/ModBridge.Host -- --project host/examples/minecraft/06-MemoriaDoParceiroIA`).
   Converse: "oi, lembra de mim?", "marca aqui como casa", "vamos pra casa", "amanhã a gente volta na mina, tá?",
   "agora você se chama Aurora"; dê um pão a ele (agachado + clique com o pão na mão); pare, volte outro dia do jogo
   e pergunte "o que a gente combinou?" (e "qual é o seu nome?"). Equipamento: dê uma espada e uma picareta de pedra, chegue perto de uma encosta com ferro e diga
   "minera 2 de ferro"; depois "o que você tem?", "me dá o ferro", "usa a espada", "dá os itens pra Ana".
   Ordens que a IA às vezes só promete: "Parceiro, vai pra casa e me espera lá", "me segue", "fica aí" — se ela não
   chamar a ferramenta, o log mostra `a IA não chamou a ferramenta; executei a ordem reconhecida: ...` e ele vai do
   mesmo jeito. Morra de propósito (ex.: `/kill`): o log diz uma vez `o dono morreu; espero ele voltar` e nenhum
   parceiro novo aparece até você renascer.
3. **Servidor com o ModBridge:** como a versão sem IA (com o rótulo `Nova (Pedro)` em cima dele); os outros
   jogadores falam com ele chamando-o pelo nome (*"Nova, tudo bem?"*) ou de "parceiro" no chat, e cada um tem a sua
   relação. Com mais gente no mundo, **você também** o chama pelo nome (*"Nova, vem comigo"*): a sua conversa com os
   outros não é com ele. Só você troca o nome dele e dá ordens.
4. **Mock:** roda igual (mundo `mock-world`). Sem teclado, use **Executar ação** (`marcar-lugar`, `lembrar`,
   `ir-ate-lugar`) e o painel **IA → Cérebros** (acordar o cérebro, "só registrar").
5. No Studio, **IA → Chamadas** mostra cada pedido com as seções de memória ("Memória de Nova (este mundo)" no
   cérebro; "Memória de Parceiro" — a chave da memória — nos pedidos avulsos) e as ferramentas chamadas;
   **IA → Memória** mostra o que ficou guardado (e o resumo, quando houver).

Compatível com outros jogos: sim, com ressalvas (as do 06 sem IA — animações, extras do companheiro e os apelidos e
IDs de itens e blocos são do Minecraft —; o cérebro, a memória e as ferramentas são genéricos e se ajustam às
capacidades da sessão).
