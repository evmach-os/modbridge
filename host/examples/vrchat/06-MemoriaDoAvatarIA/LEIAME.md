# VRChat 06 — Memória do avatar (com IA)

O assistente com **memória persistente** da [versão sem IA](../06-MemoriaDoAvatar/LEIAME.md) — o mesmo diário de
**nome**, **preferências**, **sessões**, **tempo jogado**, **emotes**, **humor**, **lugares**, **momentos** e
**rotinas**, entre sessões e entre mundos —, agora com um **cérebro**: ele **responde no chatbox** com o que lembra de
você e **anota sozinho** o que for importante, com as **ferramentas de memória** da IA local.

```text
(você, pela ação conversar) meu nome é Pedro e eu adoro dançar no clube às sextas
(chatbox)                   Prazer, Pedro! Já anotei: sexta é dia de dançar no clube.
... no dia seguinte ...
(chatbox)                   Que bom te ver de volta, Pedro! Ontem foram 40 min, e hoje é sexta: clube?
```

Exemplo complexo que usa todas as pastas, inclusive `Cerebros/`. **Só abre na galeria com a IA ativa**
(`"requiresAi": true` no manifesto): abra o motor-llm antes (Studio → **IA e modelos**).

| Arquivo | Papel |
| --- | --- |
| `Cerebros/Assistente.cs` | `[Brain("assistente", EveryMs = 0, WakeOn = ["entity.parameters_changed"])]`: memória no contexto, ferramentas de memória + emote, fala no chatbox; frases prontas sem motor. |
| `Conexoes/SessionKeeper.cs` | Abre a sessão (ou continua, num hot reload) e pede as boas-vindas ao cérebro (`Inbox` + `ctx.Brains.Wake`). Ao parar: fecha, se despede e grava. |
| `Acoes/Sincronas/Talk.cs` | `[Action("conversar")]`: argumento `mensagem` → lembrança "conversa" + o cérebro responde. |
| `Acoes/Assincronas/WhatDoYouRemember.cs` | `[Action("o-que-voce-lembra")]`: pedido avulso com `.WithMemory(...)` e a ferramenta `lembrar`; argumento opcional `busca`. |
| `Acoes/Assincronas/CompactMemory.cs` | `[Action("resumir-memoria")]`: `CompactAsync` — as lembranças antigas viram um resumo feito pela IA. |
| `Compartilhado/Inbox.cs` | O que espera resposta: as boas-vindas e as mensagens do dono (o cérebro tira tudo de uma vez). |
| `Eventos/entity.parameters_changed/AvatarWatcher.cs` | Anota AFK, emotes, humor e momentos (sem falar: quem comenta é o cérebro); `MB_Lembrar` → `o-que-voce-lembra`. |
| `Principal/MemoryClock.cs` | O pulso de 15 s do diário (AFK, humor, tempo jogado, "visto agora") e `Chatbox.Flush`. |
| `Acoes/Sincronas/SetName.cs`, `SetPreference.cs`, `MarkPlace.cs`, `AddRoutine.cs` | `meu-nome`, `preferencia`, `marcar-lugar`, `anotar-rotina` — iguais aos da versão sem IA. |
| `Acoes/Assincronas/SaveMemory.cs` | `salvar-memoria`: `SaveAsync` agora. |
| `Compartilhado/Memories.cs`, `Diary.cs`, `Greetings.cs`, `Avatar.cs`, `Chatbox.cs` | Iguais aos da versão sem IA: as duas memórias, o diário, as frases prontas, o avatar e o chatbox em fila. |

## O cérebro

Ele **não tem ritmo fixo** (`EveryMs = 0`): só pensa quando há o que dizer.

| Gatilho | De onde | O que a IA faz |
| --- | --- | --- |
| Boas-vindas | `SessionKeeper` abriu uma sessão nova | Cumprimenta lembrando algo seu (nome, última sessão, rotina de hoje). |
| Mensagem | ação `conversar` | Responde e, se você contou algo sobre você, **guarda antes** (`guardar_fato`, `anotar`). |
| O avatar | `entity.parameters_changed`, filtrado em `ShouldWake` | Voltou do AFK, mudou `MB_Humor`, ligou `MB_Marcar`: um comentário curto (ou fica quieto, `-`). |

A cada ciclo (`Perceive`), a IA vê:

- a **memória global** do dono — `owner.Describe(sobre: "dono", consulta: o que foi dito)`: resumo, fatos (nome,
  preferências, sessões...), a relação com o dono e as lembranças que **combinam com a mensagem**;
- a **memória deste mundo** (lugares, momentos, visitas);
- o **agora** (dia, hora, sessão, minutos, humor, AFK) e o pedido.

É o mesmo bloco que `.WithMemory(memoria, sobre)` põe num pedido avulso — a ação `o-que-voce-lembra` usa assim:

```csharp
var text = await ctx.Ai()
    .Prompt("Conte ao dono o que você lembra dele.")
    .WithSystem(Role)
    .WithMemory(owner, Memories.OwnerKey)                                   // a memória no contexto
    .WithGameTools(GameToolset.Empty(ctx.Session).WithMemory(owner).Only("lembrar"))   // e a ferramenta de busca
    .AskOrDefaultAsync(resumoPronto, ct);
```

**Ferramentas** (`Tools`): `GameToolset.Empty(ctx.Session).WithMemory(owner)` — as ferramentas de memória sobre a
memória global — mais um `emote` próprio (`Add<EmoteArgs>`):

| Ferramenta | Para quê |
| --- | --- |
| `lembrar(consulta, sobre?)` | Procura nas lembranças (o `Recall`). |
| `anotar(texto, importancia?, sobre?)` | Guarda um acontecimento (o `Remember`). |
| `guardar_fato(chave, valor)` | Guarda um dado fixo: `dono` = o nome, `pref.<assunto>` = uma preferência (as mesmas chaves das ações). |
| `opiniao(quem, mudanca, motivo)` | Muda a afinidade com alguém (de -0,3 a +0,3 por vez). |
| `emote(numero)` | Toca um emote do avatar (1 acenar, 2 aplaudir, 3 apontar, 4 comemorar, 5 dançar). |

**Sem `Conversation()`**: cada ciclo é independente e a continuidade vem da **memória** — as suas mensagens e as
respostas dele viram lembranças `conversa`, que sobrevivem a parar o projeto (a conversa do motor, não).

**Ciclo interrompido** (um evento novo chegou enquanto a IA pensava): as boas-vindas e as mensagens ficam guardadas no
cérebro e entram no ciclo seguinte; só saem depois de respondidas.

## A memória

Igual à versão sem IA (veja [lá](../06-MemoriaDoAvatar/LEIAME.md#a-memória) os fatos, episódios e relações): duas
memórias `Assistente`, a **global** (`ctx.Memory("Assistente", global: true)`) e a **deste mundo**
(`ctx.Memory("Assistente")`). **No VRChat, "deste mundo" é sempre `vrchat-padrao`**: o OSC não diz em que mundo você
está (não há `world.query`), então o host usa `vrchat-padrao` e avisa uma vez no log. No mock, `mock-world`.

A IA **lê, escreve e resume**:

- **lê**: a memória entra no contexto de cada pedido (acima);
- **escreve**: com as ferramentas `anotar`, `guardar_fato` e `opiniao` — o que ela guarda aparece na aba Memória como
  qualquer outra lembrança, e o script lê do mesmo jeito (o `dono` que a IA guardou é o nome das boas-vindas);
- **resume**: passou de `maxEpisodes` (300), as lembranças mais velhas viram um **resumo** curto escrito pelo
  motor-llm (junto com o resumo anterior); só as mais novas ficam inteiras, e o resumo entra no `Describe`. Sem o
  motor, as mais velhas e menos importantes são cortadas. A ação `resumir-memoria` faz isso na hora.

### Onde ficam os arquivos (SQLite × JSON)

Esta versão usa **SQLite**, na seção `"memory"` do manifesto:

```json
"memory": { "storage": "sqlite", "autosaveSeconds": 3, "maxEpisodes": 300 }
```

- **SQLite**: tudo num arquivo só, `.state/memoria.db` (tabelas de memórias, fatos, episódios e relações; chave =
  mundo + nome). Bom quando a memória cresce (a IA anota muito). Nada para instalar: o motor do SQLite vai dentro do
  ModBridge. Para olhar, use o painel **IA → Memória** do Studio (ou qualquer leitor de SQLite, com o projeto parado).
- **JSON** (`"storage": "json"`, o padrão — a versão sem IA usa): um arquivo legível por personagem e mundo,
  `.state/memoria/_global/Assistente.json` e `.state/memoria/vrchat-padrao/Assistente.json` (no mock,
  `.state/memoria/mock-world/`). Dá para abrir e editar com o projeto parado.

A API é a mesma nos dois; cada formato tem os seus arquivos, e o projeto só lê o do manifesto. A pasta `.state/` fica
dentro do projeto. Gravação: automática (`autosaveSeconds` depois de cada mudança), ao parar e a cada hot reload;
`salvar-memoria` grava na hora. Ver e apagar (um item ou a memória inteira): Studio, painel **IA → Memória**.

## Parâmetros do avatar e ações

Os mesmos da versão sem IA (`AFK`, `VRCEmote`, `MB_Humor` 0–4, `MB_Marcar`, `MB_Lembrar` — veja a
[tabela](../06-MemoriaDoAvatar/LEIAME.md#parâmetros-do-avatar-opcionais)), mais:

| Ação | Argumentos | Exemplo |
| --- | --- | --- |
| `conversar` | `mensagem` | `{"mensagem": "meu nome é Pedro e eu adoro dançar no clube às sextas"}` |
| `o-que-voce-lembra` | `busca` (opcional) | `{"busca": "clube"}` — agora respondida pela IA |
| `resumir-memoria` | — | compacta a memória (resumo pela IA) |
| `meu-nome`, `preferencia`, `marcar-lugar`, `anotar-rotina`, `salvar-memoria` | como na versão sem IA | `{"nome": "Pedro"}`... |

O VRChat não manda para apps externos o que você digita no chatbox (o OSC só deixa **escrever** nele): a conversa
entra pela ação `conversar` do Studio.

O que mostra:

- um **cérebro com memória**: `Perceive` com `Describe(sobre, consulta)` das duas memórias, `Tools` com
  `GameToolset.Empty(...).WithMemory(memoria)` + uma ferramenta própria (`Add<T>`), `ShouldWake` filtrando mudanças
  de verdade, `p.Skip()` quando não há o que dizer, `Fallback` com frases prontas;
- **`AiRequest.WithMemory`** num pedido avulso, com só a ferramenta `lembrar` (`Only`);
- a IA **escrevendo** na memória (`guardar_fato` com as mesmas chaves que o script usa) e **resumindo** (`CompactAsync`,
  `Summary`);
- memória em **SQLite**, com a mesma API da versão em JSON;
- tudo da versão sem IA: sessões que sobrevivem ao hot reload, contadores em fatos, emotes, humor, lugares e rotinas.

Perfis: **`visao`** (padrão, o do cérebro e do `o-que-voce-lembra`) = `gemma-4-E2B-it` na `gpu:0`, carregado ao
iniciar, até 120 tokens de resposta (as falas cabem em 144 caracteres; a folga é para as chamadas de ferramenta);
**`rapido`** = `Qwen3.5-0.8B` na `gpu:1`, reserva `visao` — não usado aqui: o contexto com a memória é longo, e o Qwen
lê prompts devagar.

Capacidades: nenhuma é obrigatória. `player.chat` (as falas; sem ela, só no log), `entity.parameters` (emotes, humor,
`MB_Marcar`, `MB_Lembrar`, AFK pelo evento, o emote das boas-vindas e a ferramenta `emote`) e `player.query` (AFK e
humor a cada pulso). O que faltar, o exemplo avisa ao começar e segue sem.

Sem o motor-llm: o assistente funciona igual à versão sem IA — boas-vindas e resumo com as frases montadas da memória
(`Greetings`), e às mensagens responde com frases prontas em rodízio ("Anotado, Pedro!"); "meu nome é X" ainda vira o
fato `dono`. A memória continua gravando tudo; o resumo das lembranças antigas vira corte dos mais velhos.

## Como rodar no VRChat

1. Abra o **EvMachMotorLLM.exe** (o `gemma-4-E2B-it` chama ferramentas) e confira em **IA e modelos** que a IA está
   ativa — sem isso, a galeria não deixa abrir este exemplo.
2. **Ative o OSC** no VRChat: Menu de Ação (tecla **R** no desktop) → **Opções** → **OSC** → **Ativado**. Veja o
   [guia do VRChat](../../../../docs/jogos/vrchat/README.md).
3. Rode o projeto no Studio (sessão `vrchat-1`) ou
   `dotnet run --project host/src/ModBridge.Host -- --project host/examples/vrchat/06-MemoriaDoAvatarIA`.
   Na primeira vez, ele se apresenta e pergunta o seu nome.
4. Converse: **Executar ação** → `conversar`, `{"mensagem": "meu nome é Pedro e eu adoro dançar no clube às sextas"}`.
   No painel **IA → Chamadas** do Studio, veja a memória no contexto e as ferramentas que ele chamou
   (`guardar_fato dono = Pedro`, `anotar ...`); em **IA → Memória**, o que ficou guardado.
5. **Pare e rode de novo**: as boas-vindas usam o que ele lembra. Mude `MB_Humor` ou ligue `MB_Marcar` no avatar
   para ver os comentários; ligue `MB_Lembrar` (ou rode `o-que-voce-lembra`) para o resumo.

**Mock:** roda igual — a memória deste mundo fica em `mock-world`, as falas viram eventos `player.chat` no mock; o
cérebro acorda pelas ações (`conversar`) e pelas boas-vindas; os comentários do avatar só quando alguém muda os
parâmetros no mock (ex.: `World.SetEntityParameters` de outro script).

Compatível com outros jogos: sim (só a API genérica, a memória e as ferramentas de memória; `AFK`, `VRCEmote` e os
`MB_*` são nomes do VRChat — em outro jogo, troque as constantes de `Avatar.cs`. Num jogo com `world.query`, a memória
"deste mundo" passa a ser uma por save/servidor sem mudar nada no código; num jogo com chat de verdade, troque a ação
`conversar` por um `WakeOn = ["player.chat"]`).
