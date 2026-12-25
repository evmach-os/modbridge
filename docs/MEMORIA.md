# ModBridge — Memória persistente de personagem

Um personagem do seu mod pode **lembrar** de uma execução para a outra: o que aconteceu, o que sabe, o que acha de
cada pessoa. `ctx.Memory("Lia")` devolve a memória da Lia — **fatos**, **lembranças** (episódios), **relações** e um
**resumo** das lembranças antigas —, guardada na pasta do projeto e lida de volta na próxima vez que o projeto rodar.
Funciona **sem IA**; com a IA local, ela entra no contexto dos pedidos, a IA anota sozinha e resume o que é antigo
([IA.md §6.1](IA.md#61-memória-do-personagem)).

- Scripts e projetos em geral: [SCRIPTS.md](SCRIPTS.md).
- IA local (motor-llm): [IA.md](IA.md).

## Sumário

1. [Começo rápido](#1-começo-rápido)
2. [Por mundo ou global](#2-por-mundo-ou-global)
3. [Referência da API](#3-referência-da-api)
4. [Gravação](#4-gravação)
5. [Formatos: JSON e SQLite](#5-formatos-json-e-sqlite)
6. [O manifesto (`"memory"`)](#6-o-manifesto-memory)
7. [Compactação e resumo](#7-compactação-e-resumo)
8. [Com a IA](#8-com-a-ia)
9. [No Studio](#9-no-studio)
10. [Hot reload e boas práticas](#10-hot-reload-e-boas-práticas)
11. [Exemplos](#11-exemplos)
12. [Solução de problemas](#12-solução-de-problemas)

## 1. Começo rápido

```csharp
[OnEvent("companion.interact")]
public sealed class FalarComALia : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var lia = ctx.Memory("Lia");                 // a mesma memória a cada chamada (e depois do hot reload)
        var quem = string.IsNullOrEmpty(e.SourceId) ? "alguém" : e.SourceId; // quem interagiu (nome ou ID)

        var conversa = lia.Met(quem);                // conta o encontro e guarda quando foi
        if (conversa.Meetings == 1)
        {
            lia.Remember($"Conheci {quem}.", kind: "encontro", about: [quem], importance: 0.8);
        }

        var vezes = lia.GetFact("conversas", 0) + 1; // fato: chave → valor (qualquer coisa serializável em JSON)
        lia.SetFact("conversas", vezes);
        lia.Adjust(quem, +0.05, "veio conversar");   // afinidade de -1 a 1; o motivo vira nota da relação

        ctx.Log.Info($"Lia já falou com {quem} {conversa.Meetings} vez(es); afinidade {lia.About(quem).Affinity:+0.00;-0.00}.");
        return Task.CompletedTask;
    }
}
```

Pare o projeto, rode de novo (ou feche o jogo e volte no mesmo mundo): a Lia continua sabendo. Nada para configurar —
a memória fica em `<projeto>/.state/memoria/` e é gravada sozinha.

| Para... | Use |
| --- | --- |
| abrir a memória | `ctx.Memory("Lia")` (mundo atual) · `ctx.Memory("Lia", global: true)` (todos os mundos) |
| guardar / ler um fato | `SetFact("cor favorita", "azul")` · `GetFact("cor favorita", "nenhuma")` · `HasFact` · `RemoveFact` |
| lembrar de algo | `Remember("Steve me deu um bolo", kind: "presente", about: ["Steve"], importance: 0.8)` |
| buscar lembranças | `Recall("bolo")` · `Recall(about: "Steve")` · `Recent(5)` |
| relação com alguém | `Met("Steve")` · `Adjust("Steve", +0.1, "me ajudou")` · `About("Steve")` |
| texto para a IA | `Describe(about: "Steve", query: fala)` |
| gravar agora | `await lia.SaveAsync(ct)` (normalmente não precisa) |

## 2. Por mundo ou global

| | `ctx.Memory("Lia")` | `ctx.Memory("Lia", global: true)` |
| --- | --- | --- |
| Vale para | o mundo atual | todos os mundos |
| Minecraft singleplayer | o save (pasta do save + semente) | qualquer save ou servidor |
| Minecraft servidor | o mundo do servidor (nome + semente) | idem |
| VRChat | `vrchat-padrao` (o VRChat não informa o mundo) | idem |
| Mock | `mock-world` | idem |

- O **mundo atual** vem do jogo: o host pergunta `WorldState.save_id` (capacidade `world.query`) quando o projeto
  começa e quando a sessão muda (o jogo reconectou, ou as capacidades mudaram, ex.: o cliente do Minecraft entrou num
  servidor). Sem essa informação, o mundo é `<jogo>-padrao` (ex.: `vrchat-padrao`) e o host avisa **uma vez** no log.
- O mundo em uso aparece em `ProjectHost.MemoryWorld` e na aba **Memória** do Studio. As globais ficam no mundo
  `_global` (`MemoryStore.GlobalWorld`).
- Use **global** para o que é do personagem em qualquer lugar (nome, personalidade, gostos, amizade com o jogador) e
  **por mundo** para o que só faz sentido num save (onde fica a casa, o que foi construído, quem mora na vila).
- `ctx.Memory` é barato (um dicionário): chame sempre que precisar, em vez de guardar a memória num campo — assim a
  troca de mundo no meio do jogo é vista na hora.

## 3. Referência da API

Namespace `ModBridge.Memory` (já é `using` global nos scripts). Tudo é **thread-safe**: pode usar a mesma memória em
ações assíncronas, cérebros e handlers ao mesmo tempo.

### `CharacterMemory`

| Membro | O que faz |
| --- | --- |
| `Name`, `World`, `IsGlobal` | Nome (como foi escrito na primeira vez), mundo (`_global` nas globais) |
| `UpdatedAt` | Última mudança (`DateTimeOffset?`) |
| **Fatos** | |
| `SetFact(chave, valor)` | Grava (troca) um fato. Valor: número, texto, bool, lista, dicionário, record, `Vec3`... — vira JSON **na hora** (mudar o objeto depois não muda o fato). `null` grava JSON nulo. Chave sem diferenciar maiúsculas. `ArgumentException` se o valor não serializa |
| `GetFact<T>(chave, reserva = default)` | Lê no tipo pedido; `reserva` se não existe ou não converte (ex.: texto lido como `int`) |
| `HasFact(chave)`, `RemoveFact(chave)` | Existe? / apaga (falso se não existia) |
| `Facts` | Cópia: `IReadOnlyDictionary<string, JsonElement>` |
| **Lembranças (episódios)** | |
| `Remember(texto, kind?, about?, importance = 0.5, source?, gameDay?)` | Guarda e devolve o `MemoryEpisode` (ID crescente, nunca reaproveitado). `about`: nomes/IDs de quem ou do que fala. `importance` de 0 a 1. Texto até 4000 caracteres |
| `Recent(max = 10)` | As mais novas, da mais nova para a mais antiga |
| `Recall(query?, about?, max = 8)` | Busca (ver abaixo), da mais relevante para a menos |
| `Forget(id)` | Esquece uma lembrança |
| `EpisodeCount` | Quantas há agora |
| **Relações** | |
| `About(quem)` | A relação (`Relationship`): afinidade, encontros, primeiro/último encontro, notas. Sem relação: afinidade 0, nenhum encontro (não cria nada) |
| `Adjust(quem, delta, motivo?)` | Soma `delta` à afinidade (limitada a **-1..1**); o motivo vira nota (ficam as **5** últimas) |
| `Met(quem)` | Encontros + 1, visto agora (e primeiro encontro, se for o caso) |
| `ForgetRelationship(quem)`, `Relationships` | Apaga uma / lista todas (por nome) |
| **Resumo** | |
| `Summary` | Resumo das lembranças antigas (feito na compactação; nulo se ainda não há) |
| `CompactAsync(ct)` | Compacta agora ([§7](#7-compactação-e-resumo)) |
| **Tudo** | |
| `Describe(about?, query?, maxEpisodes = 8)` | Texto pt-BR para o contexto da IA ([abaixo](#describe)) |
| `Clear()` | Apaga tudo (a memória continua existindo, vazia) |
| `SaveAsync(ct)` | Grava agora, se mudou (`IOException` se não der) |
| `Snapshot()` | Cópia completa (`MemorySnapshot`) |

Nomes de personagem e de quem (`about`, relações) não diferenciam maiúsculas: `"Steve"` e `"steve"` são o mesmo.

**A busca (`Recall`).** Com `query`, valem as lembranças que têm as palavras da consulta — sem diferenciar acento nem
maiúsculas (`"espáda"` acha `"ESPADA"`), ignorando palavras vazias do português (`o`, `de`, `que`, `você`,
`lembra`...) e aceitando a mesma raiz (`"pedra"` acha `"pedras"`, `"construir"` acha `"construiu"`). A ordem soma a
relevância, a **importância** e a **recência**. Sem `query` (ou só com palavras vazias): as mais importantes e
recentes. `about` filtra as que falam de alguém — marcadas com `about:` ou com o nome no texto.

<a id="describe"></a>**O texto para a IA (`Describe`).** Curto e em português, com datas curtas no fuso do computador:

```
Resumo: Lia conheceu Steve na vila e combinou de construir uma ponte.
Fatos: conversas = 3; cor favorita = azul; tem casa = sim.
Relação com Steve: gosta (afinidade +0,40), 3 encontros, visto por último em 20/12 14:30. Notas: me deu pão; ajudou na mina.
Lembranças relevantes:
- [20/12 14:30 · dia 12] Steve me deu pão quentinho (sobre Steve)
Lembranças recentes:
- [20/12 15:30] Choveu muito na vila
```

Com `about`, mostra a relação com essa pessoa (ou "nenhuma ainda") e lembranças sobre ela; sem `about`, as principais
relações. Com `query`, as lembranças ligadas ao assunto; o resto das `maxEpisodes` vai para as recentes. Memória
vazia: `Nenhuma lembrança ainda.`

### `MemoryStore` (host e Studio)

Os scripts não precisam dele: o host cria um por projeto em execução (`ProjectHost.Memory`, `ScriptHost.Memory`).

| Membro | O que faz |
| --- | --- |
| `new MemoryStore(MemoryOptions)` | Abre (nada é lido até a primeira memória ser pedida) |
| `Get(nome, mundo)` | A memória (a mesma instância para o mesmo mundo e nome) |
| `ListAsync()` | `MemoryInfo[]`: as do disco (mesmo as não abertas) e as abertas com conteúdo ou mudança por gravar |
| `GetSnapshotAsync(mundo, nome)` | Cópia completa, ou nulo se não existe |
| `DeleteAsync(mundo, nome)` | Apaga a memória inteira (quem a segurava passa a vê-la vazia) |
| `FlushAsync()` | Grava todas as alteradas |
| `DisposeAsync()` | Para a gravação automática, cancela compactações e grava o que falta |
| `Options`, `Location` | Opções; a pasta (JSON) ou o arquivo `memoria.db` (SQLite) |

`MemoryOptions`: `Directory` (obrigatório; `<projeto>/.state/memoria`), `Storage` (`Json`/`Sqlite`), `AutosaveDelay`
(3 s; zero desliga), `MaxEpisodes` (300), `KeepAfterCompaction` (150), `TimeProvider`, `Summarizer` (pode trocar com
o store aberto), `Log` (avisos), `DatabasePath` (calculado). Para abrir a memória de um projeto parado no formato do
manifesto: `await using var store = new MemoryStore(project.CreateMemoryOptions());`.

## 4. Gravação

- Tudo fica **em memória** durante a execução (rápido, sem disco a cada mudança).
- **Gravação automática**: alguns segundos depois da primeira mudança (`autosaveSeconds`, padrão 3) o host grava
  tudo o que mudou nesse intervalo, junto.
- **Sempre** ao parar o projeto, a cada **recarga** (hot reload) e quando o host fecha.
- `await lia.SaveAsync(ct)` grava na hora (ex.: antes de algo arriscado). Raramente necessário.
- Uma memória só vai para o disco quando **muda**: abrir e só ler não cria arquivo.
- Se a gravação falhar (disco cheio, arquivo travado), o aviso vai para o log e a memória continua marcada como
  alterada: grava na próxima vez.

## 5. Formatos: JSON e SQLite

| | JSON (padrão) | SQLite (opcional) |
| --- | --- | --- |
| Onde | `.state/memoria/<mundo>/<nome>.json` | `.state/memoria.db` |
| Bom para | ver e editar à mão, poucos personagens | muitos personagens ou muitas lembranças |
| Instalar algo? | não | não (o motor SQLite vai dentro do ModBridge.exe) |
| Ligar | nada | `"memory": { "storage": "sqlite" }` no manifesto |

**JSON.** Um arquivo por memória, indentado e com acentos legíveis:

```json
{
  "formatVersion": 1,
  "world": "Novo Mundo-8423419",
  "name": "Lia",
  "updatedAt": "2026-12-20T15:30:00+00:00",
  "summary": null,
  "facts": {
    "cor favorita": "azul",
    "casa": { "X": 10, "Y": 64, "Z": -3 }
  },
  "relationships": [
    { "who": "Steve", "affinity": 0.4, "meetings": 3, "firstSeen": "...", "lastSeen": "...", "notes": [ "me deu pão" ] }
  ],
  "episodes": [
    { "id": 1, "time": "2026-12-20T14:30:00+00:00", "text": "Steve me deu pão quentinho", "about": [ "Steve" ], "importance": 0.5, "gameDay": 12 }
  ],
  "nextEpisodeId": 2
}
```

- Nomes de pasta e arquivo são **saneados** (minúsculas; caracteres que o Windows não aceita viram `_`, com um
  sufixo curto para não misturar nomes parecidos); o arquivo guarda o nome e o mundo originais.
- Gravação **atômica** (`<arquivo>.tmp` e troca): um travamento no meio não estraga o arquivo.
- Pode **editar à mão** com o projeto parado: comentários e vírgula sobrando são aceitos; episódio sem `id` ganha um;
  campos ausentes ficam no padrão. Um arquivo que não é JSON válido é guardado de lado
  (`<nome>.json.corrompido-<data>`), com aviso no log, e a memória começa vazia.

**SQLite.** Um banco por projeto, `.state/memoria.db`, tabelas `memories`, `facts`, `episodes` e `relationships`
(chave mundo + nome, em minúsculas). Cada gravação troca a memória inteira numa transação; nada fica aberto entre as
operações (dá para copiar ou apagar o arquivo com o projeto parado).

Trocar o formato no manifesto **não converte** as memórias que já existem: o projeto passa a usar o outro
armazenamento (o antigo fica lá, intacto).

## 6. O manifesto (`"memory"`)

Seção opcional do `modbridge.project.json` (sem ela: JSON, 3 s, 300):

```json
{
  "name": "MeuMod",
  "memory": {
    "storage": "sqlite",
    "autosaveSeconds": 3,
    "maxEpisodes": 300
  }
}
```

| Campo | Valores | Padrão |
| --- | --- | --- |
| `storage` | `"json"` \| `"sqlite"` | `"json"` |
| `autosaveSeconds` | 0 a 3600 (0 = só ao parar/recarregar e no `SaveAsync`) | 3 |
| `maxEpisodes` | 1 a 100000 lembranças por memória antes de compactar (ficam as `maxEpisodes / 2` mais novas) | 300 |

Valor inválido = o manifesto não carrega (mensagem dizendo o campo). Mudou a seção com o projeto rodando: na próxima
recarga o host grava, fecha e reabre a memória com as configurações novas.

## 7. Compactação e resumo

Passou de `maxEpisodes`, a memória **compacta em segundo plano** (quem chamou `Remember` não espera):

- **Com a IA** no projeto (o host liga sozinho): as lembranças antigas viram um **resumo** curto feito pelo
  motor-llm (`Summary`, junto com o resumo anterior) e saem; ficam inteiras as `maxEpisodes / 2` mais novas.
- **Sem o motor** (ou se ele não respondeu): saem as lembranças **mais velhas e menos importantes** — a metade mais
  nova sempre fica, e do resto ficam as de maior `importance`. Use `importance: 1` para o que não pode ser esquecido.

`await lia.CompactAsync(ct)` compacta na hora (o que passa de `maxEpisodes / 2`).

## 8. Com a IA

A memória funciona sozinha; com a IA local ela fica mais esperta ([IA.md §6.1](IA.md#61-memória-do-personagem)):

```csharp
var lia = ctx.Memory("Lia");
lia.Met(quem);
var fala = await ctx.Ai().Conversation("lia", "Você é a Lia, uma aldeã simpática.")
    .Prompt($"{quem} disse: \"{texto}\"")
    .WithMemory(lia, about: quem)                         // o Describe entra no contexto do pedido
    .WithGameTools(GameToolset.Empty(ctx.Session).WithMemory(lia)) // lembrar, anotar, guardar_fato, opiniao
    .AskOrDefaultAsync("Hm?", ct);
```

- `WithMemory(memória, about)`: o bloco `[Memória de Lia]` com `Describe(about, query: <o pedido>)`.
- `GameToolset....WithMemory(memória)`: a IA busca (`lembrar`), anota (`anotar`), guarda fatos (`guardar_fato`) e muda
  de opinião (`opiniao`, ±0,3 por vez) sozinha.
- O resumo da compactação usa o perfil padrão do projeto.

## 9. No Studio

Painel **IA** → aba **Memória**: as memórias do projeto aberto, por mundo (o atual em destaque) e globais. No detalhe:
resumo, fatos, relações e lembranças, com botões para **apagar um item** (fato, lembrança, relação) ou **limpar** a
memória. Com o projeto rodando, mostra a memória viva (o que o script acabou de lembrar); parado, lê do disco no
formato do manifesto. Os exemplos que usam IA só abrem na galeria com a IA local ativa.

## 10. Hot reload e boas práticas

- A memória vive no **host**, não no script: um hot reload não perde nada, e `ctx.Memory("Lia")` devolve **a mesma**
  memória antes e depois. O host grava a cada recarga.
- Valores de fatos viram JSON na hora: dá para guardar records do próprio script (`lia.SetFact("casa", new Casa(...))`
  e `lia.GetFact<Casa>("casa")` na versão nova) sem segurar o código antigo na memória.
- Lembranças são **texto**: escreva frases curtas e completas ("Steve me deu um bolo na vila"), com `about:` de quem
  participou. A busca e a IA usam essas palavras.
- Guarde **fatos** para o que se consulta direto (contadores, coordenadas, preferências) e **lembranças** para o que
  aconteceu.
- `ctx.State` continua sendo o lugar do estado técnico do script (marcos, IDs de entidades); a memória é o que o
  **personagem** sabe.
- Não chame `Remember` a cada tick: anote acontecimentos (um encontro, um presente, uma briga), não o estado contínuo.
- `.state/` é local: o `.gitignore` de um projeto novo já o ignora (e o do repositório ignora o dos exemplos).

**Modo antigo (scripts soltos).** `ctx.Memory` também funciona: a memória fica em `<pasta dos scripts>/.state/memoria`
(JSON). Num contexto avulso (`ScriptContext.CreateStandalone`), fica em `.state/memoria` da pasta atual, com o mundo
`<jogo>-padrao`; chame `SaveAsync` antes de fechar o app.

## 11. Exemplos

Em cada jogo, o exemplo **06** mostra a memória em duas versões — a galeria do Studio junta as duas num cartão:

| Exemplo | O que mostra |
| --- | --- |
| `minecraft/06-MemoriaDoParceiro` | Companheiro que lembra de você entre sessões: encontros, presentes, afinidade, fatos (sem IA) |
| `minecraft/06-MemoriaDoParceiroIA` | O mesmo com a IA: fala usando a memória e anota sozinho (precisa da IA local) |
| `vrchat/06-...` e `vrchat/06-...IA` | A mesma ideia no VRChat, com o que o OSC permite |
| `ia/02-NpcQueConversa`, `ia/04-CompanheiroComCerebro` | NPC e cérebro que lembram das conversas |

## 12. Solução de problemas

| Sintoma | O que fazer |
| --- | --- |
| "memória por mundo: ... usando `<jogo>-padrao`" no log | O jogo não informou o mundo (VRChat, ou um mod antigo). As memórias por mundo ficam todas no mesmo `<jogo>-padrao`; atualize o mod ou use `global: true` |
| A memória "sumiu" ao trocar de save | É por mundo: cada save tem a sua. Use `global: true` para o que vale em todos |
| "não foi possível gravar a memória" | Disco cheio ou arquivo aberto em outro programa; feche e salve um `.cs` (a recarga grava de novo) |
| `<nome>.json.corrompido-...` apareceu | O arquivo tinha JSON inválido (edição à mão?); corrija-o e renomeie de volta com o projeto parado |
| Troquei para `"sqlite"` e as memórias sumiram | Trocar o formato não converte: as antigas continuam em `.state/memoria/` |
| `ArgumentException` no `SetFact` | O valor não serializa em JSON (delegates, ciclos, objetos do SDK vivos): guarde números, textos, records simples |
