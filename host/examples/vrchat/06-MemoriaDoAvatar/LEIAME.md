# VRChat 06 — Memória do avatar

Um **assistente com memória persistente**: ele lembra de você **entre sessões e entre mundos** — o seu **nome** e as
suas **preferências**, quantas **sessões** você fez (e quantas hoje), o **tempo jogado**, os **emotes** que você mais
usa, o seu **humor** ao longo do tempo (um parâmetro do avatar), os **lugares** e **momentos** que você marcou e as
suas **rotinas**. Ao entrar, cumprimenta no chatbox com o que lembra:

```text
Oi de novo, Pedro! 3ª sessão hoje.
Da última vez: 25 min, 4 emotes (mais: dançar), humor feliz.
Lembrete: karaokê no clube às sextas à noite
```

Exemplo complexo que usa todas as pastas. Tem uma versão **com IA**,
[06-MemoriaDoAvatarIA](../06-MemoriaDoAvatarIA/LEIAME.md): o mesmo diário, com um cérebro que conversa no chatbox e
anota sozinho o que for importante.

| Arquivo | Papel |
| --- | --- |
| `Principal/MemoryClock.cs` | Diz no log onde está cada memória; a cada 15 s, o pulso do diário (AFK, humor, tempo jogado, "visto agora"); a cada tick, `Chatbox.Flush`. |
| `Conexoes/SessionKeeper.cs` | Ao conectar: abre a sessão (ou continua, num hot reload), cumprimenta e toca o emote preferido. Ao parar: fecha a sessão, se despede e grava (`SaveAsync`). |
| `Eventos/entity.parameters_changed/AvatarWatcher.cs` | AFK (tempo fora não conta), `VRCEmote` (histórico de emotes), `MB_Humor`, `MB_Marcar` (momento) e `MB_Lembrar` (resumo). |
| `Acoes/Sincronas/SetName.cs` | `[Action("meu-nome")]`: argumento `nome` → fato `dono` (global). |
| `Acoes/Sincronas/SetPreference.cs` | `[Action("preferencia")]`: argumentos `chave` e `valor` → fato `pref.<chave>`; valor vazio apaga. |
| `Acoes/Sincronas/MarkPlace.cs` | `[Action("marcar-lugar")]`: argumentos `nome` e `nota` → lembrança "lugar" deste mundo. |
| `Acoes/Sincronas/AddRoutine.cs` | `[Action("anotar-rotina")]`: argumento `texto` → lembrança "rotina" (global), lembrada no dia. |
| `Acoes/Sincronas/WhatDoYouRemember.cs` | `[Action("o-que-voce-lembra")]`: o resumo no chatbox e `Describe()` no log; com `busca`, `Recall`. |
| `Acoes/Assincronas/SaveMemory.cs` | `[Action("salvar-memoria")]`: `SaveAsync` das duas memórias, agora. |
| `Compartilhado/Memories.cs` | As duas memórias (`ctx.Memory`), as chaves dos fatos (`Fact`) e ajudantes (contadores com `lock`). |
| `Compartilhado/Diary.cs` | O diário: abre/fecha sessões, soma o tempo, anota emotes, humor, momentos, lugares e rotinas. |
| `Compartilhado/Greetings.cs` | As frases montadas com a memória: boas-vindas e o resumo (só lê). |
| `Compartilhado/Avatar.cs` | Nomes dos parâmetros, dos emotes e dos humores; o emote do assistente (que não entra no seu histórico). |
| `Compartilhado/Chatbox.cs` | Fila de mensagens EM ORDEM, com tempo de leitura e o limite do VRChat (1 a cada 1,5 s, 144 caracteres). |

## A memória

São **duas memórias com o mesmo nome** (`Assistente`), em escopos diferentes — a escolha é do script:

| Escopo | Abre com | Guarda aqui |
| --- | --- | --- |
| **Global** (todos os mundos) | `ctx.Memory("Assistente", global: true)` | Quem é o dono: `dono` (nome), `pref.*` (preferências), `sessoes`, `hoje.*`, `segundosJogados`, `primeiraVez`, `ultimaVez`, `horarios`, `emotes`, `humor`, `humor.segundos`, `ultimaSessao`; lembranças de sessões, humor, rotinas; a relação com o `dono`. |
| **Deste mundo** | `ctx.Memory("Assistente")` | `visitas`, `ultimaVisita`, `segundosJogados` aqui, `lugares`, `momentos`; lembranças de lugares, momentos e visitas. |

**No VRChat, "deste mundo" é sempre `vrchat-padrao`.** O OSC não diz em que mundo você está (o VRChat não tem
`world.query`), então o host usa o mundo `vrchat-padrao` e avisa uma vez no log. Na prática, no VRChat as duas
memórias valem em qualquer mundo; para separar lugares por mundo, escreva o mundo na nota
(`{"nome": "Mesa do DJ", "nota": "no Clube Noturno"}`). No mock, o mundo é `mock-world`; num jogo com `world.query`
(o Minecraft, por exemplo), cada save ou servidor tem a sua.

Cada memória guarda três tipos de coisa:

- **fatos** (`SetFact`, `GetFact`, `HasFact`, `RemoveFact`): chave → valor — texto, número, data, lista ou dicionário
  (`emotes` = `{"dançar": 12, "acenar": 4}`);
- **episódios** (`Remember`, `Recent`, `Recall`): o que aconteceu, com hora, tipo (`sessao`, `humor`, `rotina`,
  `lugar`, `momento`, `visita`), sobre quem/o quê e importância (0 a 1). `Recall("clube")` acha pelas palavras (sem
  acento), pela recência e pela importância;
- **relações** (`Met`, `Adjust`, `About`): aqui só uma, o `dono` — os encontros são as sessões, e a afinidade (de -1 a
  1) sobe um pouco a cada sessão, conforme o tempo junto.

`Describe()` junta tudo num texto em português (resumo, fatos, relação, lembranças) — a ação `o-que-voce-lembra` mostra
no log; é o mesmo texto que a versão com IA entrega ao modelo.

### Onde ficam os arquivos (JSON × SQLite)

O formato é do projeto, na seção `"memory"` do `modbridge.project.json`:

```json
"memory": { "storage": "json", "autosaveSeconds": 3, "maxEpisodes": 300 }
```

- **JSON** (padrão; este exemplo): um arquivo legível por personagem e mundo, que dá para abrir e até editar (com o
  projeto parado — o projeto rodando sobrescreve):
  - `.state/memoria/_global/Assistente.json` — a memória global;
  - `.state/memoria/vrchat-padrao/Assistente.json` — a deste mundo no VRChat (no mock, `.state/memoria/mock-world/`).
- **SQLite** (`"storage": "sqlite"`): tudo num arquivo só, `.state/memoria.db` (tabelas de memórias, fatos, episódios
  e relações). Mesma API, mesmo comportamento; nada para instalar (o motor do SQLite vai dentro do ModBridge). A
  [versão com IA](../06-MemoriaDoAvatarIA/LEIAME.md) usa SQLite. Escolha o formato antes de juntar lembranças: cada
  um tem os seus arquivos, e o projeto só lê o do formato do manifesto.

A pasta `.state/` fica dentro do projeto (a cópia que o Studio abriu, ou a pasta do `--project`).

**Gravação:** automática, `autosaveSeconds` depois de cada mudança (agrupando várias), ao parar e a cada hot reload; a
ação `salvar-memoria` grava na hora (`SaveAsync`). O pulso de 15 s atualiza `ultimaVez`, então o arquivo é regravado
a cada ~15 s enquanto o projeto roda. Passou de `maxEpisodes` lembranças, as mais velhas e menos importantes saem (com
a IA ativa, viram um resumo — veja a versão com IA).

**Ver e apagar:** no Studio, painel **IA → Memória**: as memórias do projeto por mundo, com fatos, episódios,
relações e resumo; dá para apagar um item ou limpar uma memória. Para começar do zero, pare o projeto e apague
`.state/memoria/` (ou `.state/memoria.db`).

## Sessões

- Uma **sessão** vai de conectar ao jogo até parar o projeto (ou fechar o VRChat). A sessão aberta fica na própria
  memória (fatos `sessaoAtual.*`), e o pulso de 15 s marca `ultimaVez`.
- **Hot reload** e quedas rápidas (menos de 2 min sem sinal) **continuam** a mesma sessão — sem nova saudação.
- Se o ModBridge fechar sem encerrar (travou, faltou luz), a próxima abertura fecha a sessão antiga com a hora do
  último sinal e começa outra.
- Ao fechar, a sessão vira um resumo: fato `ultimaSessao`, uma lembrança `sessao` (global) e uma `visita` (deste
  mundo); a afinidade com o dono sobe até 0,1.
- **Tempo jogado** = tempo com o projeto rodando e o avatar **fora do AFK**, somado a cada pulso no total, na sessão,
  neste mundo e no humor atual (`humor.segundos`).

## Parâmetros do avatar (opcionais)

| Parâmetro | Tipo | De quem | O que faz |
| --- | --- | --- | --- |
| `AFK` | bool | VRChat (só leitura) | O tempo ausente não conta; na volta (1 min ou mais fora), "De volta!". |
| `VRCEmote` | int | VRChat | Seus emotes do Menu de Ação entram no histórico `emotes` (a cada 10 do mesmo, um comentário). |
| `MB_Humor` | int 0–4 | **seu** | Humor: 0 neutro, 1 feliz, 2 triste, 3 cansado, 4 animado. Muda → fato `humor` + lembrança. |
| `MB_Marcar` | bool | **seu** | Ligou → "Momento nº 3 guardado!" (lembrança `momento` deste mundo). |
| `MB_Lembrar` | bool | **seu** | Ligou → `o-que-voce-lembra` (o resumo no chatbox). |

Os parâmetros **seus** você cria no avatar (Unity, VRChat SDK: Expression Parameters + Expression Menu) — ou troque as
constantes de `Avatar.cs` pelos nomes de parâmetros que o avatar já tenha. Sem eles, o resto funciona.

## Ações (Studio → Executar ação)

| Ação | Argumentos | Exemplo |
| --- | --- | --- |
| `meu-nome` | `nome` | `{"nome": "Pedro"}` |
| `preferencia` | `chave`, `valor` (vazio apaga) | `{"chave": "cumprimento", "valor": "dançar"}` — o emote das boas-vindas |
| `marcar-lugar` | `nome`, `nota` | `{"nome": "Mesa do DJ", "nota": "no Clube Noturno, perto do palco"}` |
| `anotar-rotina` | `texto` | `{"texto": "karaokê no clube às sextas à noite"}` |
| `o-que-voce-lembra` | `busca` (opcional) | `{"busca": "clube"}` |
| `salvar-memoria` | — | grava agora |

Sem argumentos, `meu-nome`, `preferencia`, `marcar-lugar` e `anotar-rotina` só mostram o que já está guardado.

O que mostra:

- **memória persistente de personagem**: `ctx.Memory(nome)` (por mundo) e `ctx.Memory(nome, global: true)`, com
  fatos, episódios e relações, `Recall`, `Describe` e `SaveAsync`;
- a mesma memória **depois de um hot reload** (ela vive no host) e entre execuções do projeto;
- contadores e dicionários em fatos, com `lock` para o "ler, somar e gravar" de componentes em filas diferentes;
- sessões que sobrevivem a recargas e se recuperam de quedas (o "sinal" `ultimaVez`);
- histórico vindo de **eventos** (`entity.parameters_changed`), de **sondagem** (`player.query`) e de **ações** do
  Studio — e um emote do próprio script que não entra no histórico;
- chatbox com **fila em ordem** e tempo de leitura (as boas-vindas têm várias linhas).

Capacidades: nenhuma é obrigatória (a memória não depende do jogo). `player.chat` (boas-vindas e respostas no
chatbox; sem ela, só no log), `entity.parameters` (emotes, humor, `MB_Marcar`, `MB_Lembrar`, AFK pelo evento e o emote
de boas-vindas) e `player.query` (AFK e humor lidos a cada pulso). O que faltar, o exemplo avisa ao começar e segue
sem.

## Como rodar no VRChat

1. **Ative o OSC**: Menu de Ação (tecla **R** no desktop) → **Opções** → **OSC** → **Ativado**. Veja o
   [guia do VRChat](../../../../docs/jogos/vrchat/README.md).
2. Rode o projeto no Studio (sessão `vrchat-1`) ou
   `dotnet run --project host/src/ModBridge.Host -- --project host/examples/vrchat/06-MemoriaDoAvatar`.
   Na primeira vez: "Oi! Sou seu assistente e vou lembrar de você. Qual é o seu nome?".
3. Diga seu nome: **Executar ação** → `meu-nome`, argumentos `{"nome": "Pedro"}`. Anote uma rotina e um lugar
   (tabela acima); toque alguns emotes pelo Menu de Ação; mude `MB_Humor` se o avatar tiver.
4. **Pare e rode de novo** (ou feche e abra o VRChat): "Oi de novo, Pedro! 2ª sessão hoje." e "Da última vez: ...".
   Volte outro dia: "Que bom te ver de volta, Pedro! Desde ontem!".
5. Abra `.state/memoria/_global/Assistente.json` (ou o painel **IA → Memória** do Studio) para ver tudo o que ele
   guardou.

**Mock:** roda igual — a memória deste mundo fica em `mock-world`, as falas viram eventos `player.chat` no mock; emotes,
humor e os toggles só chegam quando alguém muda os parâmetros no mock (ex.: `World.SetEntityParameters` de outro
script).

Compatível com outros jogos: sim (só a API genérica e a memória; `AFK`, `VRCEmote` e os `MB_*` são nomes do VRChat —
em outro jogo, troque as constantes de `Avatar.cs`. Num jogo com `world.query`, a memória "deste mundo" passa a ser
uma por save/servidor sem mudar nada no código).
