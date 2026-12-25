# Guia do ModBridge {{versao}}

> Gerado pelo ModBridge Studio. Não edite: este arquivo é recriado quando o ModBridge atualiza. Suas regras vão na seção "Suas instruções" do AGENTS.md.

Como criar e alterar um mod do ModBridge do zero, dentro desta pasta de projeto, na versão instalada do ModBridge.

## Índice

0. Como usar este guia (arquivos e ferramentas)
1. O que é um projeto ModBridge
2. Ciclo de vida e recarga a quente
3. O contexto (`ctx`)
4. Sessão, fachadas e capacidades
5. Ações síncronas e assíncronas
6. Eventos
7. Cérebros (IA local)
8. Reflexos (aprendizado)
9. Memória de personagem
10. Opções sem código e nativos
11. Conexões
12. Compartilhado e estado entre arquivos
13. Studio e como verificar/rodar sem ele
14. Diagnósticos MB0001–MB0010 (e MB0020)
15. Armadilhas
16. Checklist "antes de dizer que terminou"

## 0. Como usar este guia

Você tem esta pasta de projeto, não o código-fonte do ModBridge. O que precisa está nestes arquivos:

| Arquivo | O que tem |
| --- | --- |
| `GUIA.md` (este) | Conceitos, regras, exemplos, diagnósticos e armadilhas. Leia antes de escrever código |
| [REFERENCIA-API.md](REFERENCIA-API.md) | Todos os tipos e membros públicos do SDK, do Scripting (inclusive reflexos), da IA e da memória, com assinatura e documentação. Confira antes de usar qualquer membro |
| [JOGO.md](JOGO.md) | Guia do jogo do projeto, catálogo de eventos (origem, alvo e dados de cada um) e capacidades |
| `receitas/` | Passo a passo: [novo-evento](receitas/novo-evento.md), [nova-acao](receitas/nova-acao.md), [novo-cerebro](receitas/novo-cerebro.md), [novo-reflexo](receitas/novo-reflexo.md), [memoria](receitas/memoria.md), [opcoes](receitas/opcoes.md), [testar-projeto](receitas/testar-projeto.md), [criar-mod-do-zero](receitas/criar-mod-do-zero.md) |

Regra de ouro: **não invente API**. O que não está na `REFERENCIA-API.md` não existe nesta versão. Os nomes deste guia
existem; assinaturas exatas (parâmetros, valores padrão) estão na referência.

Servidor MCP `modbridge` (quando a sua ferramenta estiver ligada a ele):

| Ferramenta | Para quê |
| --- | --- |
| `info_projeto` | Versão, jogo, componentes por pasta, se o projeto já roda (Studio ou segundo plano) |
| `verificar_projeto` | Compila e devolve os diagnósticos MB e C# com arquivo:linha:coluna e como resolver |
| `buscar_documentacao(consulta)` | Busca neste guia, na referência, no `JOGO.md` e nas receitas |
| `listar_eventos(jogo?)`, `listar_capacidades()` | Catálogo de eventos e capacidades (e os do jogo conectado, com o bridge rodando) |
| `rodar_projeto(segundos = 30, mock = false)` | Roda no jogo conectado (ou no simulado com `mock = true`) e devolve logs, erros e eventos vistos |
| `parar_projeto`, `ler_logs(ultimas = 200)` | Para a execução do MCP; lê o log (inclusive de uma execução pelo Studio) |
| `estado_do_jogo` | Jogador (posição, vida, mão), entidades perto, parceiros |
| `enviar_chat(texto)` | Manda uma mensagem como o jogador (para testar comandos como `!seguir`) |
| `ler_memoria(personagem?)`, `resumo_aprendizado(reflexo?)` | Memória dos personagens e o que os reflexos aprenderam (só leitura) |

Sem o MCP, peça ao usuário para rodar pelo Studio (seção 13) e colar o que aparecer em Console e Problemas.

## 1. O que é um projeto ModBridge

Uma pasta com o manifesto `modbridge.project.json`. O ModBridge compila **todos os `.cs` juntos num só assembly**
(recursivo, exceto `bin/`, `obj/`, `.state/` e `.studio/`), então qualquer arquivo enxerga as classes dos outros. Não
há `.csproj` nem NuGet: só o .NET e as bibliotecas do ModBridge. C# na versão mais nova, nullable ligado.

Usings globais (não escreva de novo): `System`, `System.Collections.Generic`, `System.Linq`, `System.Threading`,
`System.Threading.Tasks`, `ModBridge.Protocol.V1`, `ModBridge.Sdk`, `ModBridge.Scripting`, `ModBridge.Llm`,
`ModBridge.Ai`, `ModBridge.Memory`. O pacote do Minecraft para reflexos pede `using ModBridge.Scripting.Minecraft;`.

**Recarga a quente:** com o projeto rodando, salvar recompila e troca o código na hora. Erro de compilação em qualquer
arquivo **não derruba nada**: a versão anterior continua rodando e os erros aparecem nos diagnósticos.

### 1.1 Manifesto

```json
{
  "formatVersion": 1,
  "name": "Meu mod",
  "description": "O que ele faz, em uma frase.",
  "sdkVersion": "0.1",
  "tickMs": 50,
  "session": ""
}
```

| Chave | O que é |
| --- | --- |
| `formatVersion`, `sdkVersion` | Sempre `1` e `"0.1"` |
| `name`, `description` | Nome e descrição |
| `tickMs` | Intervalo do tick em ms (padrão 50) |
| `session` | Sessão de jogo; vazio = a única conectada |
| `ai` | (opcional) Perfis de IA local (seção 7.4) |
| `memory` | (opcional) Formato e gravação da memória de personagem (seção 9) |
| `options`, `optionValues` | (opcional) Opções sem código e valores escolhidos (seção 10) |
| `learning` | (opcional) Ajustes dos reflexos feitos no Studio (seção 8) |
| `nativeRef`, `nativeOrigin` | (opcional) Usa um nativo / veio de um nativo (seção 10) |
| `game`, `aiFiles` | (opcional) Jogo do projeto e `false` para desligar estes arquivos de IA |

Chaves desconhecidas são preservadas quando o Studio grava. Mantenha o JSON válido: manifesto inválido não carrega.

### 1.2 Pastas-padrão

| Pasta | O que vai nela | Forma da classe |
| --- | --- | --- |
| `Principal/` | Lógica que roda o tempo todo: preparar o mundo, laço por tick | `IModScript` ou `ModScript` |
| `Eventos/<tipo>/` | Uma subpasta por tipo de evento, com os handlers dele | `[OnEvent("<tipo>")]` + `IEventHandler` |
| `Acoes/Sincronas/` | Ações instantâneas com nome: decidem e disparam, sem esperar o jogo | `[Action("nome")]` + `ISyncAction` |
| `Acoes/Assincronas/` | Ações com nome que esperam o jogo e duram vários ticks; canceláveis | `[Action("nome")]` + `IAsyncAction` |
| `Cerebros/` | Cérebros de IA local: percebem, pedem uma decisão ao motor-llm e agem | `[Brain("nome")]` + `Brain<T>` ou `Brain` |
| `Reflexos/` | Cérebro reativo: decide em milissegundos, sem IA, e aprende | `[Reflex("nome")]` + `ReflexBrain<TSense>` |
| `Conexoes/` | O que fazer quando a sessão do jogo conecta ou cai | `IConnectionHandler` |
| `Compartilhado/` | Helpers, constantes, tipos e estado compartilhado | Classes comuns |

- **Curinga na pasta de evento:** o Windows não aceita `*` em nome de pasta; use `todos`. `Eventos/entity.todos/` ↔
  `[OnEvent("entity.*")]`; `Eventos/todos/` ↔ `[OnEvent("*")]`. O atributo continua com `*`.
- O runtime acha os componentes pelos tipos e atributos, mas o Studio valida as pastas (seção 14): respeite-as.
- Componente = classe `public`, não abstrata, com construtor público sem parâmetros. Use `public sealed class`, um
  componente por arquivo com o nome da classe. Nomes de ação, cérebro e reflexo em minúsculas com hífen.
- `.state/` guarda o que o projeto grava ao rodar (`state.json`, memória, aprendizado): local, fora do controle de
  versão, não edite com o projeto rodando. `.studio/` é do Studio. `.modbridge/ai/` são estes arquivos gerados.

## 2. Ciclo de vida e recarga a quente

```csharp
// Principal/Andarilho.cs
public sealed class Andarilho : ModScript                         // ou implemente IModScript
{
    public override Task OnStart(ScriptContext ctx)               // ao carregar (e depois de cada recarga)
    {
        ctx.Log.Info($"oi, {ctx.Session.Game}! versão nº {ctx.Version}");
        return Task.CompletedTask;
    }

    public override async Task OnTick(ScriptContext ctx)          // a cada tick (tickMs)
    {
        if (!ctx.Time.Every("contar", TimeSpan.FromSeconds(5))) return;
        var n = ctx.State.Increment("contagens");                 // sobrevive à recarga
        var npcs = await ctx.Session.Npcs.ListAsync(ct: ctx.CancellationToken);
        ctx.Log.Info($"#{n}: {npcs.Count} NPCs");
    }

    public override Task OnEvent(ScriptContext ctx, GameEvent e) => Task.CompletedTask;   // TODOS os eventos
    public override Task OnStop(ScriptContext ctx) => Task.CompletedTask;                 // recarga ou parada
}
```

- Métodos com implementação padrão: implemente só o que precisar.
- Os métodos de um mesmo componente rodam **um de cada vez**, nunca em paralelo; cada componente tem a sua fila. Ticks
  atrasados são agrupados. Mais de 1024 eventos pendentes num componente: o excesso é descartado com aviso.
- `ctx.StopReason`: `ScriptStopReason.Reload`, `Removed` ou `Shutdown`.

**Ao iniciar (ou recarregar):** compila (falhou: nada muda) → cria cada componente com o seu `ctx` (o `ctx.State` vem
da versão anterior) → `OnStart` dos principais e `OnConnectedAsync` das conexões; handlers passam a receber eventos e o
`OnTick` passa a rodar → depois que **todos** começaram, começam os cérebros e os reflexos.

**Ao parar:** reflexos → cérebros (`OnStopAsync`) → ações em andamento canceladas → `OnDisconnectedAsync` das conexões
e `OnStop` dos principais (o token ainda não está cancelado; passou do tempo limite, é cancelado) → o `ctx.State` é
guardado (e gravado em `.state/state.json` ao parar de vez) → o código antigo é descarregado.

Se a sessão cair, as conexões recebem `OnDisconnectedAsync(ctx, DisconnectReasons.SessionClosed)`; quando o jogo volta
(`session.opened`), o projeto reinicia com a sessão nova (`OnStart` de novo).

| Na recarga, isto... | Sobrevive? |
| --- | --- |
| `ctx.State` (um por componente, pelo nome completo da classe, em JSON; volta também na próxima execução) | Sim |
| `ctx.Memory("nome")` e o aprendizado dos reflexos (vivem no host) | Sim |
| Conversas com a IA por nome (ficam no motor-llm enquanto ele estiver aberto) | Sim |
| Entidades criadas no jogo (guarde o ID no `ctx.State` e reaproveite) | Sim |
| `ctx.Options` | Relidas (mudar uma opção já causa recarga) |
| Campos e campos `static` (inclusive do `Compartilhado/`) | **Não** |
| Comportamentos de `ctx.Commands` (recrie no `OnStart`) e ações assíncronas em andamento (canceladas) | **Não** |

Padrão para reaproveitar uma entidade depois da recarga: guarde o ID no `ctx.State`, procure-o de novo com
`TryGetAsync` (ou na lista, pelo nome) e só crie outra se não achar. Exemplo completo na seção 12.

## 3. O contexto (`ctx`)

Todo componente recebe um `ScriptContext` próprio (estado e log dele).

| Membro | Para quê |
| --- | --- |
| `Session` | A sessão de jogo (`GameSession`): `Player`, `World`, `Npcs`, `Companions`, `Perception`, `Capabilities`, `Game` |
| `Client` | Cliente do bridge: `Input` (teclado, mouse, controle), `Media` (tela e áudio), `Events`, `Raw` |
| `State` | Estado em JSON que sobrevive à recarga: `Get<T>(chave, padrão)`, `TryGet`, `Set`, `GetOrAdd`, `Increment`, `Remove`, `Clear`, `ContainsKey`, `Keys` |
| `Log` | `Debug`, `Info`, `Warn`, `Error` (Console do Studio e `ler_logs`) |
| `Time` | `TickCount`, `Elapsed`, `Delta`, `StartedAt`, `Now`, `Every(chave, intervalo)`, `ResetEvery(chave)` |
| `CancellationToken` | Cancelado quando esta versão termina: passe para toda chamada ao SDK e todo `Task.Delay` |
| `Commands` | Comportamentos por tick: `GoTo`, `GoToEntity`, `Patrol`, `FollowPlayer`, `ReactToSound`, `Move`, `Turn`, `Wait`, `WaitUntil`, `Do`, `Sequence`, `All`, `Repeat`; `Run(comportamento, slot)`, `Cancel(slot)`, `CancelAll()`, `IsRunning(slot)` |
| `Actions` | Ações do projeto: `Run`, `RunAsync`, `IsRunning`, `Cancel`, `Contains`, `List` (seção 5) |
| `Fire(chamada, descrição?)` | Dispara uma chamada assíncrona **sem esperar**; erro vai para o log; cancelamento é ignorado |
| `Brains` | Cérebros: `List`, `Start`, `Stop`, `Wake`, `SetDryRun`, `IsRunning` (seção 7) |
| `Reflexes` | Reflexos: `Reward`, `IsActive`, `Start`, `Stop`, `Training`, `Reset`, `SnapshotAsync` (seção 8) |
| `Options` | Opções sem código: `Get<T>(chave)`, `Get(chave, reserva)`, `TryGet`, `Has`, `IsSet`, `Keys`, `Definitions` (seção 10) |
| `Memory(nome, global = false)` | Memória persistente de um personagem (`CharacterMemory`, seção 9). É um **método** |
| `Ai(perfil?)`, `AiMemory()`, `Llm()` | IA local (`AiClient`, seção 7); memória de eventos recentes (`Note("fato")`); cliente cru do motor-llm |
| `Version`, `StopReason`, `IsStopping`, `ScriptName`, `FilePath` | Versão carregada (1, 2, 3...), motivo da parada, identificação |
| `ReportError(fase, exceção)` | Reporta um erro ao host (log + conta como erro de script) |

```csharp
if (ctx.Time.Every("vigiar", TimeSpan.FromSeconds(2)))            // a cada 2 s, sem travar o tick
    ctx.Log.Info($"volta {ctx.State.Increment("voltas")}");

var c = ctx.Commands;                                              // avança sozinho a cada tick
c.Run(c.Repeat(() => c.Sequence(c.Move(forward: 1, duration: TimeSpan.FromSeconds(2)), c.Turn(90))), slot: "andar");
```

Um slot novo em `Commands.Run` cancela o comportamento anterior do mesmo slot. Os comportamentos conferem as
capacidades que usam e terminam com aviso se faltar alguma.

## 4. Sessão, fachadas e capacidades

Tudo passa pelo SDK. `ctx.Session` (`GameSession`) tem `Id`, `Game` (ex.: `"minecraft"`, `"mock"`), `GameVersion`,
`Capabilities` e as fachadas:

| Fachada | Exemplos (lista completa na `REFERENCIA-API.md`) |
| --- | --- |
| `Player` | `GetLocalAsync`, `GetPlayersAsync`, `SetMovementAsync`, `TurnAsync`, `LookAtEntityAsync`, `JumpAsync`, `AttackAsync`, `UseItemAsync`, `ChatAsync`, `GetInventoryAsync` |
| `World` | `GetAsync`, `GetBlocksAsync` (ler blocos de uma região), `SetTimeAsync`, `SetWeatherAsync`, `SetBlockAsync`, `SpawnEntityAsync`, `DespawnAsync` |
| `Npcs` | `ListAsync(near, radius, ...)`, `GetAsync`, `TryGetAsync`, `MoveToAsync`, `FollowAsync`, `AttackAsync`, `PlayAnimationAsync`, `SayAsync` |
| `Companions` | `SpawnAsync`, `ListAsync`, `TryGetAsync`, `DespawnAsync`, `FollowAsync`, `MoveToAsync`, `AttackAsync`, `SayAsync`, `GiveAsync`, `GetInventoryAsync`, `EquipAsync`, `BreakBlockAsync`, `WalkAsync`, `CraftAsync`, `PlaceAsync` (com posição e face), `RenameAsync`, `ExpressAsync`, `SetSkinAsync` |
| `Perception` | `GetAsync(observador)`, `CanSeeAsync`, `SetParamsAsync` |

Também `ctx.Session.FindEntityAsync(id)` e `ctx.Session.SubscribeAsync(filtro, ct)` (seção 6.4). Ajudantes: `Vec3`
(`new Vec3(x, y, z)`, operadores, `DistanceTo`), `EntityState` (`Id`, `Type`, `Name`, `Position`, `Health`,
`MaxHealth`, `HealthFraction`, `IsPlayer`, `IsNpc`, `IsCompanion`, `IsShutDown`, `Skin`, `HasTag`, `DistanceTo`,
`Describe()`), `InventoryState` e as constantes de `ItemKinds`, `EquipSlots`, `PlaceFaces`,
`CompanionFaces`, `CompanionSkins` (cores do corpo: `SetSkinAsync(id, CompanionSkins.Vermelho)`; `FromText("preto")`
→ `grafite`), `WeatherKinds`, `EntityTags`.

Ações do companheiro no jogo (`BreakBlockAsync`, `WalkAsync`, `CraftAsync`, `PlaceAsync`) **só confirmam o começo**:
o andamento chega em `companion.task_progress` e o fim em `companion.action_finished`.

### 4.0 Mundo de blocos: quem decide é o host (protocolo 1.8)

O jogo é só a API: ler blocos (`World.GetBlocksAsync`), quebrar UM bloco (`BreakBlockAsync`), pôr UM bloco
(`PlaceAsync` com posição e face), andar por pontos sem procurar caminho (`WalkAsync`), fabricar. **Onde ir, por onde,
qual bloco e em que formato cavar** fica no host, na biblioteca `ModBridge.Voxels` (já no `using` dos scripts):

| Tipo | Para quê |
| --- | --- |
| `VoxelWorker` | Os comportamentos: `GoToAsync` (pathfinder próprio, cava/faz ponte), `ComeToAsync` ("vem até mim"), `BreakAtAsync`, `TunnelAsync` (ex.: 3x3), `StaircaseAsync`, `GatherAsync` ("pega 20 pedras" como um jogador), `ObtainAsync` (ferramenta + busca + volta), `ExploreAsync` |
| `VoxelJobs` | Roda um trabalho em segundo plano (um por corpo); o fim chega como evento `host.work_finished` (`action`, `success`, `reason`, `message`, `count`) e o andamento como `host.work_progress` |
| `VoxelGame` | O que o host sabe do jogo: `Vocabulary` ("pedra" = `minecraft:stone|minecraft:cobblestone`, sem diorito/andesito — troque com `Define`), níveis de ferramenta e como fabricá-las |
| `VoxelMap`, `VoxelPathfinder`, `VoxelScanner`, `DigPatterns`, `BlockMatcher` | As peças: cache de blocos, A*, busca de blocos/cavernas/ravinas, formatos de escavação, padrões de id/tag |

```csharp
// "Lia, pega 20 pedras" — túnel 3x3 para a frente se não houver pedra à vista.
_ = VoxelJobs.Start(ctx.Session, liaId, "gather",
    (w, ct) => w.GatherAsync("pedra", 20, new GatherOptions { Width = 3, Height = 3 }, ct));

[OnEvent("host.work_finished")]
public async Task OnWorkAsync(GameEvent e, CancellationToken ct) =>
    await ctx.Session.Companions.SayAsync(liaId, e.GetString("message") ?? "terminei", ct: ct);
```

Os comandos `mine`, `explore`, `obtain` e `staircase` do companheiro e o `scan` do jogador **saíram do jogo** (o bridge
responde `UNIMPLEMENTED`): use o `VoxelWorker`. O `follow` do jogo só usa a navegação do jogo (não cava nem constrói):
para "vem até mim" use `ComeToAsync`.

### 4.1 Capacidades: confira antes de usar

Cada jogo declara o que sabe fazer. O projeto deve rodar no jogo simulado (mock) e em outros jogos: confira e degrade
com aviso, sem erro.

```csharp
if (ctx.Session.Capabilities.Has(CapabilityNames.CompanionSpawn))
    await ctx.Session.Companions.SpawnAsync(name: "Bia", ct: ctx.CancellationToken);
else
    ctx.Log.Warn("este jogo não tem companheiro; seguindo sem ele.");
```

- `Has`, `HasAll`, `HasAny`, `Require` (lança se faltar), `RequireAll`, `GetParam(capacidade, parâmetro)`, `Names`.
- Constantes em `CapabilityNames` (`PlayerQuery`, `PlayerMovement`, `WorldTime`, `NpcQuery`, `NpcSay`,
  `CompanionSpawn`, `CompanionControl`, `CompanionDig`, `WorldBlocks`, `EventsEntity`, `EventsCompanion`,
  `MediaScreen`...). As deste jogo: `JOGO.md` ou `listar_capacidades()`.
- Um **evento** só chega se a sessão tiver a capacidade dele (ex.: `entity.*` precisa de `events.entity`).
- Nomes de um jogo só (`minecraft:villager`, animações, números) ficam dentro de `if (ctx.Session.Game == "minecraft")`
  ou em opções, nunca no caminho principal.

### 4.2 Erros do jogo (todos herdam `ModBridgeException`)

| Exceção | Quando | O que fazer |
| --- | --- | --- |
| `CapabilityMissingException` | O jogo não tem a capacidade | Conferir antes com `Capabilities.Has` |
| `ModBridgeUnavailableException` | A capacidade existe mas o lado que atende não está pronto (fora de um mundo; companheiro desligado) | Avisar no log e tentar depois |
| `ModBridgeNotFoundException` | Entidade ou sessão inexistente (morreu, sumiu) | `TryGetAsync`; esquecer o ID guardado |
| `ModBridgeTimeoutException` | O jogo não respondeu a tempo (pausado, travado) | Tentar mais tarde |
| `ModBridgeInvalidArgumentException` | Argumento inválido | Corrigir a chamada |
| `ModBridgeFailedPreconditionException` | `session` vazio com 0 ou várias sessões | Um jogo só, ou preencher `session` |

Capture `ModBridgeException` em volta de comandos que podem falhar e registre com `ctx.Log.Warn`.

## 5. Ações síncronas e assíncronas

Ações são operações **com nome**, chamáveis de qualquer componente (`ctx.Actions`), de cérebros, de comandos de chat e
do botão "Executar ação" do Studio.

| | Síncrona (`ISyncAction`) | Assíncrona (`IAsyncAction`) |
| --- | --- | --- |
| Assinatura | `void Run(ScriptContext ctx, ActionArgs args)` | `Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)` |
| Duração | Roda **inteira na hora**, dentro do tick de quem chamou | Vários ticks, em segundo plano |
| Espera o jogo? | **Não.** Comandos saem com `ctx.Fire(...)` | **Sim.** `await` no jogo, em `Task.Delay`, em eventos |
| Cancelamento | Não se aplica | Pelo `ct` (`ctx.Actions.Cancel`, recarga, parada, `Replace`) |
| Use para | Alternar modos, ajustar estado, disparar um comando | Sequências: andar até um ponto **e depois** falar, patrulhar |
| Pasta | `Acoes/Sincronas/` | `Acoes/Assincronas/` |

```csharp
// Acoes/Sincronas/VirarDia.cs
[Action("virar-dia", Description = "Ajusta a hora do dia")]
public sealed class VirarDia : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.WorldTime)) return;
        var ms = args.Get("ms", 0L);
        ctx.State.Set("ultima_hora", ms);
        ctx.Fire(() => ctx.Session.World.SetTimeAsync(ms), "virar-dia");   // sem await
    }
}

// Acoes/Assincronas/Patrulha.cs
[Action("patrulha", Description = "Leva um NPC por uma rota até ser cancelada", Concurrency = ActionConcurrency.Replace)]
public sealed class Patrulha : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var npcId = args.Get<string>("npc");
        if (string.IsNullOrEmpty(npcId)) { ctx.Log.Warn("patrulha: falta o argumento \"npc\"."); return; }
        var inicio = (await ctx.Session.Npcs.GetAsync(npcId, ct)).Position;
        Vec3[] rota = [inicio + new Vec3(5, 0, 0), inicio + new Vec3(5, 0, 5), inicio];
        while (!ct.IsCancellationRequested)
            foreach (var ponto in rota)
            {
                await ctx.Session.Npcs.MoveToAsync(npcId, ponto, ct: ct);
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
            }
    }
}
```

Chamando:

```csharp
ctx.Actions.Run("virar-dia", ActionArgs.Of(("ms", 6000L)));              // síncrona: roda agora
ctx.Actions.Run("patrulha", ActionArgs.Of(("npc", id)));                 // assíncrona: começa em segundo plano
await ctx.Actions.RunAsync("patrulha", ActionArgs.Of(("npc", id)), ct);  // assíncrona: espera terminar
if (ctx.Actions.IsRunning("patrulha")) ctx.Actions.Cancel("patrulha");
```

- `Run` não espera; `RunAsync` devolve a tarefa. Nome inexistente: `KeyNotFoundException` (`ctx.Actions.Contains`).
- `ActionArgs.Of((chave, valor), ...)`, `ActionArgs.Empty`, `args.Get("chave", padrão)` (converte números, textos,
  bools, enums), `args.TryGet`, `args.With`. Dê padrões razoáveis: o botão do Studio pode chamar sem argumentos.
- `Concurrency` (chamada de novo enquanto roda): `Replace` (padrão; assíncrona cancela a anterior, síncrona espera),
  `Queue` (fila), `Parallel` (junto; cuidado com estado), `Skip` (ignora).
- Cancelamento (`Replace`, `Cancel`, recarga, parada) **não** é erro: deixe a `OperationCanceledException` subir.
- Numa ação síncrona, `ctx.Fire(async () => { ... })` com lambda `async` é permitido: o corpo roda depois, fora do tick.

## 6. Eventos

### 6.1 Handler de evento

```csharp
// Eventos/entity.died/ContarQuedas.cs
[OnEvent("entity.died")]
public sealed class ContarQuedas : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var total = ctx.State.Increment("mortes");
        ctx.Log.Info($"{e.SourceId} morreu ({e.GetString("cause")}); total: {total}");
        return Task.CompletedTask;
    }
}
```

- Pasta `Eventos/<tipo exato>/`, igual ao tipo do atributo (MB0001). Curingas: `"entity.*"` na pasta
  `Eventos/entity.todos/`; `"*"` na pasta `Eventos/todos/`.
- Vários `[OnEvent]` na mesma classe são permitidos. Filtro por entidade: `[OnEvent("companion.interact", EntityId =
  "id")]` (casa com origem ou alvo). Constantes de `EventTypes` valem no atributo: `[OnEvent(EventTypes.EntityDied)]`.
- Cada classe tem a sua fila (um evento de cada vez). Erro vai para o log e não derruba nada.
- O `OnEvent` dos principais recebe **todos** os eventos; o handler, só os que casam.
- Tipos válidos e os dados de cada um: `JOGO.md` ou `listar_eventos()`. Tipo desconhecido = MB0002.

### 6.2 `GameEvent`

| Membro | O que é |
| --- | --- |
| `Type`, `Session`, `Timestamp` | Tipo, sessão e hora |
| `Source`, `Target`, `SourceId`, `TargetId` | Origem e alvo (o sentido muda por evento: veja o catálogo) |
| `Is(padrão)` | Casa com tipo ou curinga (`e.Is("entity.*")`) |
| `GetString`, `GetDouble`, `GetLong`, `GetBool`, `GetVec3`, `GetStringList`, `Get`, `Data` | Dados do evento (nulo se não houver) |
| `Entity`, `Perception`, `ToHeardSound()` | Estado da entidade (`entity.spawned`/`entity.updated`), relatório de percepção, atalho de `sound.played` |

Exemplos (confira no `JOGO.md`): `entity.died` → origem = quem morreu, alvo = quem matou, `cause`; `entity.damaged` →
origem = atingido, alvo = atacante, `amount` e `cause`; `player.chat` → origem = quem falou, `message`;
`companion.interact` → origem = jogador, alvo = companheiro.

```csharp
// Eventos/player.chat/ComandosDoChat.cs — Posto.GuardaId é estado compartilhado (seção 12)
[OnEvent("player.chat")]
public sealed class ComandosDoChat : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var texto = (e.GetString("message") ?? "").Trim();
        if (texto.Equals("!patrulha", StringComparison.OrdinalIgnoreCase) && Posto.GuardaId is { } guarda)
            ctx.Actions.Run("patrulha", ActionArgs.Of(("npc", guarda)));
        return Task.CompletedTask;
    }
}
```

### 6.3 Handlers idempotentes

Eventos podem se perder (fila cheia, assinante lento) e o código pode recarregar no meio de uma sequência. Escreva
handlers que possam rodar de novo sem estragar nada: confira o estado do jogo antes de agir e guarde marcos em
`ctx.State`.

### 6.4 `entity.updated` (opt-in)

`entity.updated` é volumoso (um por entidade alterada a cada tick) e **não chega** aos handlers do projeto: a
assinatura do projeto não o pede. Para acompanhar uma entidade, consulte de tempos em tempos no `OnTick`
(`ctx.Time.Every` + `TryGetAsync`) ou abra uma assinatura própria numa ação assíncrona:

```csharp
var filtro = new EventFilter { Types = [EventTypes.EntityUpdated], EntityIds = [id], IncludeEntityUpdates = true };
await foreach (var e in ctx.Session.SubscribeAsync(filtro, ct))
    if (e.Entity is { } estado) ctx.State.Set("ultima_vida", estado.Health);
```

## 7. Cérebros (IA local)

A IA local roda no **motor-llm** (app separado, nesta máquina). Ele é **opcional**: sem ele o projeto tem que rodar
igual, degradando (frase pronta, regra simples, `Fallback`). A falta do motor nunca pode quebrar o mod.

### 7.1 O cérebro

A cada ciclo o cérebro **percebe** o jogo, pede uma **decisão** à IA e **age**. Fica em `Cerebros/`.

```csharp
// Cerebros/Guarda.cs — Posto.GuardaId vem do Compartilhado/ (seção 12)
[Brain("guarda", EveryMs = 3000, WakeOn = ["player.chat", "entity.damaged"], Description = "Guarda do portão")]
public sealed class Guarda : Brain<Guarda.Decisao>
{
    public enum Acao { Vigiar, Alertar, Perseguir }
    public sealed record Decisao(Acao Acao, string? Fala);

    protected override string SystemPrompt => "Você é o guarda do portão. Decida a próxima ação.";

    protected override bool ShouldThink(ScriptContext ctx, BrainCycle cycle) => Posto.GuardaId is not null;

    protected override void Perceive(Perception p, BrainCycle cycle) =>
        p.Context(GameContext.Default, o => o.ObserverId = Posto.GuardaId).Prompt("O que fazer agora?");

    protected override async Task ActAsync(Decisao d, ScriptContext ctx, BrainCycle cycle, CancellationToken ct)
    {
        if (d.Fala is { Length: > 0 } fala && Posto.GuardaId is { } id)
            await ctx.Session.Npcs.SayAsync(id, fala, ct: ct);
    }

    // Sem IA (motor fechado, erro, tempo esgotado): decisão reserva. Nulo = não age neste ciclo.
    protected override Decisao? Fallback(ScriptContext ctx, BrainCycle cycle, Exception? error) => new(Acao.Vigiar, null);
}
```

`[Brain("nome", ...)]`: `Profile` (perfil do manifesto; nulo = o padrão), `EveryMs` (3000; 0 = só por evento ou à
mão), `WakeOn` (eventos que disparam um ciclo na hora; aceita curinga), `MaxCallsPerMinute` (30), `StartEnabled`
(true), `DryRun` (false; "só registrar": decide sem agir), `Description`.

A classe deriva de `Brain<TDecisao>` (decisão tipada por JSON: `record`, enum...) ou de `Brain` (= `Brain<string>`,
texto livre ou só ferramentas). Os nomes dos campos da decisão vão ao modelo: escreva-os em português.

| Membro | Quando |
| --- | --- |
| `Perceive(p, cycle)` (obrigatório, **síncrono**) | Monta o pedido: `p.Prompt`, `Screen`, `Context`, `Note`, `Facts`, `Image`, `Conversation`, `Profile`, `Vote`, `Skip`; `p.Ctx` é o contexto |
| `ActAsync(decisão, ctx, cycle, ct)` (obrigatório) | Age com a decisão (não roda em `DryRun`) |
| `SystemPrompt` | System do cérebro, somado ao do perfil. Não crie um membro chamado `System` |
| `Tools(ctx)` | Ferramentas de jogo para a IA. **Só em `Brain` (texto)**; com decisão tipada são ignoradas (MB0010) |
| `ShouldThink(ctx, cycle)` | `false` pula o ciclo (ex.: o personagem ainda não existe) |
| `ShouldWake(ctx, e)` | Filtra os eventos de `WakeOn`. Roda na thread dos eventos: rápido, sem chamar o jogo |
| `Fallback(ctx, cycle, erro)` | Decisão quando a IA falha; nulo = não age. Sem sobrescrever, não age sem IA |
| `OnStartAsync` / `OnStopAsync`, `Context` | Preparar e desmontar; o `ScriptContext` do cérebro (só depois que ele começa) |

- **Gatilhos:** começo (`start`), `EveryMs` (`timer`), evento de `WakeOn` (`event`), `ctx.Brains.Wake(nome, motivo)`
  (`manual`). No ciclo: `cycle.Trigger.Kind` (constantes `BrainTriggerKinds`), `cycle.Trigger.Event`, `cycle.Number`.
- **Sem fila:** o que chega durante um ciclo vira "pendente" (um só) e roda logo depois. Evento de `WakeOn` que chega
  **enquanto a IA pensa** cancela essa chamada. `ActAsync` nunca é cancelado por estímulo, só pela parada.
- Erro em `Perceive`/`ActAsync` vai para o log; erros seguidos aumentam o intervalo até um ciclo dar certo.
- `p.Conversation()` mantém o histórico entre ciclos (no motor, por nome); sem ele cada ciclo é independente.
- Controle: `ctx.Brains.List()`, `Start`, `Stop`, `Wake`, `SetDryRun(nome, ligado)`, `IsRunning`. Resultados dos ciclos
  (Studio): constantes de `BrainOutcomes` (`acted`, `fallback`, `skipped`, `error`...).

### 7.2 Cérebro com ferramentas de jogo

Com ferramentas, a IA **age**: o modelo pede uma ação (`andar_ate`, `falar`...), o ModBridge executa pelo SDK e devolve
o resultado ao modelo. Só entram as ferramentas cujas capacidades a sessão tem.

```csharp
// Cerebros/Lia.cs — LiaInfo é uma classe sua em Compartilhado/ com o ID da companheira (como Posto, seção 12)
[Brain("lia", EveryMs = 5000, WakeOn = ["player.chat", "companion.interact"])]
public sealed class Lia : Brain
{
    protected override string SystemPrompt => "Você é Lia, companheira do jogador. Fale em português, curto. "
        + "Quando pedirem uma ação, CHAME a ferramenta certa. Sem nada a dizer, responda apenas \"-\".";

    protected override GameToolset? Tools(ScriptContext ctx) =>
        LiaInfo.Id is { } id ? GameToolset.ForCompanion(ctx.Session, id).WithMemory(ctx.Memory("Lia")) : null;

    protected override bool ShouldThink(ScriptContext ctx, BrainCycle cycle) => LiaInfo.Id is not null;

    protected override void Perceive(Perception p, BrainCycle cycle) =>
        p.Context(GameContext.Default).Conversation().Prompt(cycle.Trigger.Event?.GetString("message") is { } fala
            ? $"O jogador disse: \"{fala}\"." : "Se algo importante mudou, aja ou comente; senão responda \"-\".");

    protected override async Task ActAsync(string fala, ScriptContext ctx, BrainCycle cycle, CancellationToken ct)
    {
        fala = fala.Trim();
        if (fala is "" or "-" || LiaInfo.Id is not { } id) return;
        await ctx.Session.Companions.SayAsync(id, fala, ct: ct);
    }

    protected override string? Fallback(ScriptContext ctx, BrainCycle cycle, Exception? error) =>
        cycle.Trigger.Kind == BrainTriggerKinds.Event ? "Tô aqui com você!" : null;
}
```

`GameToolset`: `ForCompanion(sessão, id)`, `ForNpc(sessão, id)`, `ForPlayer(sessão, id?)`, `Empty(sessão)`; filtros
`Only(...)`/`Except(...)`; `Add<TArgs>(nome, descrição, executar)` para uma ferramenta sua; `WithMemory(memória)` soma
as ferramentas da memória (`lembrar`, `anotar`, `guardar_fato`, `opiniao`); `DryRun = true` simula; `Names` lista as
que ficaram. Os nomes das ferramentas de cada conjunto estão na referência.

### 7.3 IA avulsa (`ctx.Ai()`)

Fora de um cérebro (handler, ação assíncrona):

```csharp
// Compartilhado/Reacao.cs
public enum Escolha { Fugir, Lutar, Ignorar }
public sealed record Reacao(Escolha Escolha, string Motivo);

// num handler de entity.damaged
var reacao = await ctx.Ai()
    .Prompt($"Você levou {e.GetDouble("amount") ?? 0:0.#} de dano. Fugir, lutar ou ignorar?")
    .AppendSystem("Você decide como o jogador reage ao perigo.")
    .WithContext(GameContext.Player)
    .DecideOrDefaultAsync(new Reacao(Escolha.Ignorar, "sem IA"), ctx.CancellationToken);
```

| Para... | Use |
| --- | --- |
| Saber se o motor está no ar | `await ctx.Ai().IsAvailableAsync(ct)` |
| Pergunta simples | `ctx.Ai().AskAsync(prompt, system?, ct)` ou `AskOrDefaultAsync(prompt, reserva, system?, ct)` |
| Decisão tipada | `ctx.Ai().DecideAsync<T>(prompt, system?, ct)` ou `ctx.Ai().Prompt(p).DecideOrDefaultAsync(reserva, ct)` |
| Montar o pedido | `Prompt`, `WithSystem`, `AppendSystem`, `WithContext(partes, ajustes)`, `WithFacts`, `WithMemory(memória, sobre)`, `WithScreen`, `WithImage`, `InConversation(nome)`, `WithGameTools`, `MaxTokens`, `Temperature`, `Timeout`, `Profile`, `Tag` |
| Executar | `AskAsync`, `DecideAsync<T>`, `SendAsync` (`AiResult` com `Text` e `ToolCalls`), `AskOrDefaultAsync`, `DecideOrDefaultAsync`, `PreviewAsync` (texto sem enviar) |
| Olhar a tela | `ctx.Ai().LookAsync(prompt)` ou `.Prompt(p).WithScreen()` |
| Conversa com histórico | `ctx.Ai().Conversation("npc-" + id, "Você é um guarda.").Prompt(fala).AskOrDefaultAsync("Hm?", ct)` |
| Várias IAs | `.VoteAsync<T>(["visao", "rapido"], ct)` (maioria) e `.RouteAsync(classificador, rotas, ct)` |

Partes do contexto (`GameContext`): `Session`, `Player`, `World`, `Nearby`, `Companions`, `Perception`,
`RecentEvents`, `Notes`, `Default` e `All`; ajustes como `o => { o.ObserverId = npcId; o.NearbyRadius = 16; }`. Fato
para o contexto: `ctx.AiMemory().Note("O jogador pediu madeira.")`.

Erros (derivam de `AiException`): `AiUnavailableException` (motor fechado), `AiTimeoutException`,
`AiRateLimitedException`, `AiNotSupportedException` (nenhum perfil serve). As variantes `...OrDefault...` transformam
qualquer `AiException` no valor reserva (com aviso no log); `OperationCanceledException` sempre passa.

### 7.4 Perfis (`ai` no manifesto)

```json
"ai": {
  "defaultProfile": "visao",
  "profiles": {
    "visao":  { "model": "gemma-4-E2B-it", "preload": true, "maxTokens": 120, "imageTokens": 140 },
    "rapido": { "model": "Qwen3.5-0.8B", "maxTokens": 60, "temperature": 0, "fallback": ["visao"] }
  }
}
```

- O perfil `padrao` sempre existe (o modelo padrão do motor); sem a seção `ai`, é o único.
- Campos do perfil: `model` (vazio = padrão do motor), `device`, `preload`, `system`, `maxTokens`, `temperature`,
  `think`, `priority`, `imageTokens`, `contextTokens`, `conversationTokens`, `fallback`, `timeoutMs`,
  `maxCallsPerMinute`. Da seção: `defaultProfile`, `address`, `trace`.
- Use modelos que o motor do usuário tem (o diálogo "IA e modelos" do Studio lista). Perfil usado no código e ausente
  no manifesto = MB0008.
- Não assine eventos estáticos da camada de IA no script: seguram o código antigo depois da recarga.

## 8. Reflexos (aprendizado)

> A API dos reflexos está em evolução. Os conceitos e nomes abaixo existem nesta versão; confira as assinaturas na
> [REFERENCIA-API.md](REFERENCIA-API.md) e siga a receita [novo-reflexo](receitas/novo-reflexo.md).

| Nível | Quem | Quando | O que faz |
| --- | --- | --- | --- |
| 1. Reflexo | O componente `[Reflex]`, sem IA | A cada tique (padrão 150 ms) | Age na hora e **aprende pesos** por característica × ação, com crédito causal |
| 2. Escolher | Motor-llm (opcional, `r.Choose`) | Só quando a situação muda | Escolhe a tática dos próximos segundos entre as ações já válidas |
| 3. Deliberação | Os cérebros `[Brain]` | Conversa, planos, tarefas | Recebe na memória frases do que os níveis 1 e 2 aprenderam |

Sem o motor, só o nível 1 decide, e continua aprendendo.

### 8.1 Declarar

Classe em `Reflexos/` com `[Reflex("nome", TickMs = 150)]` derivada de `ReflexBrain<TSense>` (`TSense` = a classe com o
que a percepção lê num tique). Tudo é declarado em `Configure(ReflexBuilder<TSense> r, ScriptContext ctx)`, que roda ao
começar e a cada recarga; o declarado vira dados (o Studio mostra e ajusta). O nome é a chave do aprendizado gravado:
não troque à toa. `Task` (opcional) nomeia a tarefa no motor para o nível 2.

- **Percepção** — `Perception<TSense>.Create((ctx, ct) => ...)` lê o jogo e devolve o `TSense` (nulo = nada a perceber;
  não age). Características: `Category(nome, valor)` (texto), `Flag(nome, valor)` (`sim`/`nao`),
  `Buckets(nome, valor, faixas)` (número em faixas, ex.: `distancia=0-3`), `Cross(a, b)`. Também `Entities` (IDs
  envolvidos, para o crédito), `Describe` (trecho livre da frase da situação), `Critical` (perigo crítico: não
  explora), `Key` (o que, ao mudar, chama o nível 2), `Subject` (quem age), `Owner`, `Allies`, `Categorize` (tipo →
  categoria). Valor nulo = característica ausente. O `ReflexBuilder` tem os mesmos atalhos (`r.Category`...).
- **Ações** — `r.Action(nome, descrição)` com `.When(condição)`, `.Cooldown(t)`, `.Duration(t)` (quanto ocupa o corpo;
  padrão 600 ms), `.Interruptible(bool)`, `.Target(entidade)` e `.Run((c, s, ct) => ...)`. O executor **dispara e
  volta** (o tique não espera). `"nada"` existe sempre. Conjuntos: `ActionSet<TSense>.Create().Add(...)` + `r.Actions`.
- **Impactos** — `r.Impact(id, rótulo)`. Por evento: `.On(tipo)`, `.Victim(Who...)` (origem do evento),
  `.Attacker(Who...)` (alvo do evento), `.TargetCategory`, `.TargetType`, `.Where(e => ...)`, `.Value(v)` ou
  `.PerAmount(v)` (vezes o dado `amount`), `.Max`, `.Window` (10 s), `.HalfLife` (3 s), `.Causal`. Contínuo:
  `.While<TSense>(condição).PerSecond(v)`. Manual: `ctx.Reflexes.Reward(reflexo, valor, motivo, entityId?)`. `Who`:
  `Any`, `Self`, `Owner`, `Ally`, `Player`, `Other` (dependem de `Subject`, `Owner`, `Allies`). Conjuntos: `ImpactSet`.
- **Bom senso e travas** — `r.Prior("caracteristica=valor", ação, peso)`, `r.Bias(ação, peso)`,
  `r.Forbid(ação).When(...).Because("...")` (nunca), `r.Force(ação).When(...)` (emergência, por cima de tudo).
- **Nível 2** (opcional) — `r.Choose(c => c.Motor().OnChange(...).Deadline(t).MaxPerSecond(n).Tactic(t).Role("..."))`.
- **Outros** — `r.Enabled(bool)`, `r.Training(bool)` (explora mais, nunca em perigo crítico), `r.Character(nome)`
  (personagem cuja memória global recebe as frases do aprendizado; use o nome do `ctx.Memory` do cérebro principal).

### 8.2 Exemplo genérico

```csharp
// Compartilhado/SentidoDoGuarda.cs
public sealed record SentidoDoGuarda(string GuardaId, double Vida, string? Inimigo, string? InimigoId, double? Distancia);

// Reflexos/ReflexoDoGuarda.cs
[Reflex("guarda-reflexo", TickMs = 200)]
public sealed class ReflexoDoGuarda : ReflexBrain<SentidoDoGuarda>
{
    protected override void Configure(ReflexBuilder<SentidoDoGuarda> r, ScriptContext ctx)
    {
        r.Perception(Perception<SentidoDoGuarda>.Create(LerAsync))
         .Category("inimigo", s => s.Inimigo, "inimigo")
         .Buckets("distancia", s => s.Distancia, [0, 3, 8, 16], "distância", "m")
         .Buckets("vida", s => s.Vida * 100, [0, 30, 60, 100], "minha vida", "%")
         .Subject(s => s.GuardaId)
         .Critical(s => s.Vida < 0.3);

        r.Action("atacar", "ataca o inimigo mais perto")
         .When(s => s.InimigoId is not null && s.Distancia < 8)
         .Cooldown(TimeSpan.FromMilliseconds(800))
         .Target(s => s.InimigoId)
         .Run((c, s, ct) => c.Session.Npcs.AttackAsync(s.GuardaId, s.InimigoId!, ct));

        r.Impact("levei_dano", "o guarda levou dano").On(EventTypes.EntityDamaged).Victim(Who.Self).PerAmount(-0.5);
        r.Impact("derrubei", "o guarda derrubou alguém").On(EventTypes.EntityDied).Attacker(Who.Self).Value(3);
        r.Prior("distancia=0-3", "atacar", 1);
        r.Forbid("atacar").When(s => s.Vida < 0.1).Because("quase sem vida: não se arrisca");
    }

    private static async Task<SentidoDoGuarda?> LerAsync(ScriptContext ctx, CancellationToken ct)
    {
        if (Posto.GuardaId is not { } id || !ctx.Session.Capabilities.Has(CapabilityNames.NpcQuery)) return null;
        var eu = await ctx.Session.Npcs.TryGetAsync(id, ct);
        if (eu is null) return null;
        var perto = await ctx.Session.Npcs.ListAsync(near: eu.Position, radius: 16, ct: ct);
        var alvo = perto.Where(n => n.Id != id && n.HasTag(EntityTags.Hostile)).MinBy(n => n.DistanceTo(eu));
        return new SentidoDoGuarda(id, eu.HealthFraction, alvo?.Type, alvo?.Id, alvo?.DistanceTo(eu));
    }
}
```

### 8.3 Pacote pronto do Minecraft

Para o parceiro (o companheiro do ModBridge) no Minecraft, o namespace `ModBridge.Scripting.Minecraft` traz:
`MinecraftCompanionReflex` (base com percepção, ações, impactos e bom senso; sobrescreva `Adjust`, e
`CompanionSelector`/`OwnerSelector` para escolher parceiro e dono), `MinecraftLearning` (`CombatPerception`,
`CreateCombatPerception`, `CompanionCombatActions`, `CompanionImpacts`, `UseDefaults`), o `TSense` `CompanionSense`
(`Self`, `Owner`, `Threat`, `World`, `Allies`...) e as constantes `CombatFeatures`, `CombatActions`, `CombatImpacts`.
Categorias de mob: `MobKinds` (`Hostil`, `Provocavel`, `Passivo`, `Jogador`, `Parceiro`).

```csharp
// Reflexos/ReflexoDeCombate.cs
using ModBridge.Scripting.Minecraft;

[Reflex("parceiro-combate")]
public sealed class ReflexoDeCombate : MinecraftCompanionReflex
{
    protected override void Adjust(ReflexBuilder<CompanionSense> r, ScriptContext ctx)
    {
        r.Enabled(ctx.Options.Get("reflexos", true));
        r.Prior("ameaca_tipo=spider", CombatActions.Attack, 1.5);
        r.Action("chamar_dono", "pede ajuda ao dono")
         .When(s => s.Threat is not null && s.Owner is { Distance: > 8 })
         .Cooldown(TimeSpan.FromSeconds(10))
         .Target(s => s.Owner?.Id)
         .Run((c, s, ct) => c.Session.Companions.SayAsync(s.Self.Id, "Socorro!", ct: ct));
    }
}
```

### 8.4 `ctx.Reflexes`, convivência e gravação

- `ctx.Reflexes.Reward(nome, valor, motivo, entityId?)`, `IsActive(nome?)`, `Start(nome)`, `Stop(nome)`,
  `Training(nome, ligado)` (grava no manifesto), `Reset(nome, includeMotor)`, `SnapshotAsync(nome, rótulo, ct)`.
- **Quem manda no corpo:** enquanto um reflexo age (ação diferente de "nada", e alguns segundos de calma depois),
  `ctx.Reflexes.IsActive(nome)` é verdadeiro. Nesse tempo, principal, ações e cérebros não mandam comandos de
  movimento ou combate ao mesmo personagem: `if (ctx.Reflexes.IsActive("parceiro-combate")) return;`.
- O aprendizado vive no host (sobrevive à recarga) e é gravado em `.state/aprendizado/` (JSON ou SQLite, como a memória
  do projeto). Ajustes do Studio (impactos, bom senso, travas, modo treino) ficam na seção `"learning"` do manifesto
  (`{ "<reflexo>": { "impacts": {...}, "priors": {...}, "locks": {...}, "training": false } }`) e valem por cima do
  `Configure`. Não edite essa seção sem necessidade.
- O que um reflexo aprendeu: `resumo_aprendizado(reflexo)` ou o painel do Studio.

## 9. Memória de personagem

`ctx.Memory("Lia")` devolve a memória **persistente** da Lia: fatos, lembranças, relações e um resumo. Vive no host (a
mesma instância antes e depois da recarga), é gravada sozinha logo depois de cada mudança, na recarga e ao parar, e
volta na próxima execução. Vale para o **mundo atual** (save ou servidor); `ctx.Memory("Lia", global: true)` vale para
todos os mundos.

```csharp
var lia = ctx.Memory("Lia");
var rel = lia.Met(quem);                                              // encontros + 1
if (rel.Meetings == 1) lia.Remember($"Conheci {quem}.", about: [quem], importance: 0.8);
lia.SetFact("conversas", lia.GetFact("conversas", 0) + 1);
lia.Adjust(quem, +0.05, "veio conversar");                            // afinidade de -1 a 1
var lembrancas = lia.Recall("bolo", about: quem);                     // busca sem acento/maiúsculas
```

| Grupo | Membros (`CharacterMemory`) |
| --- | --- |
| Fatos | `SetFact(chave, valor)`, `GetFact<T>(chave, reserva)`, `HasFact`, `RemoveFact`, `Facts` |
| Lembranças | `Remember(texto, kind, about, importance, source, gameDay)`, `Recent(max)`, `Recall(consulta, about, max)`, `Forget(id)`, `EpisodeCount` |
| Relações | `Met(quem)`, `Adjust(quem, delta, motivo)`, `About(quem)`, `Relationships`, `ForgetRelationship` (`Relationship`: `Who`, `Affinity`, `Meetings`, `Notes`...) |
| Resumo e outros | `Summary`, `Describe(about, query)` (texto para a IA), `CompactAsync`, `Name`, `World`, `IsGlobal`, `SaveAsync`, `Clear` |

Com a IA: `.WithMemory(lia, about: quem)` no pedido; `GameToolset.ForCompanion(...).WithMemory(lia)` deixa a IA
anotar; num cérebro, `p.Note("Memória de Lia", lia.Describe(about: dono, query: fala))`.

Manifesto (opcional; padrão JSON, 3 s, 300): `"memory": { "storage": "json", "autosaveSeconds": 3, "maxEpisodes": 300 }`.

- `storage`: `"json"` (`.state/memoria/<mundo>/<nome>.json`) ou `"sqlite"` (`.state/memoria.db`).
- Passou de `maxEpisodes`, as lembranças antigas viram um resumo (pela IA, se houver; sem IA, as mais velhas e menos
  importantes são cortadas).
- `ctx.State` é o estado técnico (IDs, marcos); a memória é o que o **personagem** sabe. Lembranças: frases curtas e
  completas com `about:`. Não chame `Remember` a cada tick: anote acontecimentos. Fatos viram JSON (um `record` serve).
- Conferir: `ler_memoria(personagem)` ou o painel IA → Memória do Studio.

## 10. Opções sem código e nativos

### 10.1 Opções

O projeto declara **opções** que o usuário ajusta no Studio (botão "Opções") sem mexer no código:

```json
"options": [
  { "key": "nome",    "label": "Nome do parceiro", "type": "string", "default": "Bia", "help": "Como ele se apresenta." },
  { "key": "raio",    "label": "Raio de busca",    "type": "int",    "default": 16, "min": 4, "max": 64 },
  { "key": "falante", "type": "bool",   "default": true },
  { "key": "humor",   "type": "choice", "default": "alegre", "choices": ["alegre", "sério", { "value": "bravo", "label": "Bravo" }] }
],
"optionValues": { "nome": "Lia", "raio": 24 }
```

- Tipos: `string`, `int`, `double`, `bool`, `choice`, `ai-model` (modelo de IA: `""` = o padrão do ModBridge; vira perfil
  com `ctx.Ai().ProfileForModel(valor)`), `ai-voice` (voz do motor-llm: `""` = a padrão; passe em
  `ctx.Voice.Speak(texto, voice: valor)`); `min`/`max` nos números; `help` no formulário; sem `label` vale a
  `key`. `"options"` declara; `"optionValues"` guarda a escolha do usuário (o Studio grava).

```csharp
var nome = ctx.Options.Get<string>("nome");      // salvo, senão o "default"; sem nenhum: KeyNotFoundException
var raio = ctx.Options.Get("raio", 16);          // com reserva: nunca lança
if (ctx.Options.TryGet<bool>("falante", out var falante) && falante) { /* ... */ }
```

- Mudou uma opção com o projeto rodando: o projeto **recarrega** e o `OnStart` novo já vê o valor novo.
- Prefira opção a constante quando o usuário pode querer ajustar (nomes, distâncias, liga/desliga).

### 10.2 Nativos

**Nativos** são projetos prontos que vêm com o ModBridge (ex.: o parceiro com e sem IA) e atualizam junto com ele.

- **Projeto vinculado** (`"nativeRef": "<id>"`): roda o código do nativo. **Esta pasta não tem os `.cs`**: o código é
  do nativo, só leitura, na pasta do app; estado e memória ficam na pasta de dados do ModBridge. Herda do nativo
  `tickMs` e as seções `ai`/`memory` que o projeto não tiver.
  - Sem tornar seu, dá para ajustar `"optionValues"`, `"ai"` e `"learning"` no manifesto deste projeto.
  - Para mudar o **código**, o usuário clica em **"Tornar este projeto seu"** no Studio (ele também pergunta na
    primeira tecla numa aba do nativo). Não crie `.cs` num projeto vinculado: peça isso ao usuário antes.
- **Depois de tornar seu:** arquivos e estado são copiados para cá, `nativeRef` vira
  `"nativeOrigin": { "id": "...", "version": "..." }` e o projeto vira comum, editável, e **não atualiza mais** com o
  ModBridge.

## 11. Conexões

```csharp
// Conexoes/Conexao.cs
public sealed class Conexao : IConnectionHandler
{
    public Task OnConnectedAsync(ScriptContext ctx)
    {
        ctx.Log.Info($"conectado a {ctx.Session.Game} ({ctx.Session.Capabilities.Count} capacidades)");
        return Task.CompletedTask;
    }

    public Task OnDisconnectedAsync(ScriptContext ctx, string reason)
    {
        if (reason == DisconnectReasons.SessionClosed) ctx.Log.Warn("o jogo fechou ou caiu.");
        return Task.CompletedTask;
    }
}
```

- `OnConnectedAsync` roda quando o projeto começa com a sessão conectada (também a cada recarga e quando o jogo
  reconecta): prepare o mundo (achar ou criar o companheiro, escolher o NPC), guarde IDs no `ctx.State` e no estado
  compartilhado.
- `OnDisconnectedAsync(ctx, reason)` roda quando a versão para ou a sessão cai; as ações já foram canceladas. Motivos
  em `DisconnectReasons`: `Reload`, `Shutdown`, `SessionClosed`. Numa recarga não destrua o que está no mundo (a versão
  nova reaproveita); limpe só em `Shutdown`, com `try/catch` (o jogo pode já ter fechado).

## 12. Compartilhado e estado entre arquivos

- `Compartilhado/` tem helpers, constantes, `record`s e enums; há **uma** cópia desse código para o projeto inteiro.
- O `ctx.State` é **por componente**: um handler não vê o `ctx.State` do principal. Para compartilhar:
  - **em memória:** classe `static` em `Compartilhado/` protegida por `lock` (componentes rodam em filas diferentes e
    ações assíncronas em segundo plano). Ela é **zerada a cada recarga**: reconstrua a partir do `ctx.State` de um
    componente dono (normalmente a conexão ou o principal) no `OnConnectedAsync`/`OnStart`;
  - **dados duráveis do personagem:** `ctx.Memory(nome)` (a mesma instância para todos);
  - **pedir algo a outro componente:** chame uma ação com `ActionArgs`.

```csharp
// Compartilhado/Posto.cs — quem é o guarda (definido pela conexão; zerado a cada recarga)
public static class Posto
{
    private static readonly object Sync = new();
    private static string? _guardaId;
    public static string? GuardaId { get { lock (Sync) return _guardaId; } set { lock (Sync) _guardaId = value; } }
}

// Conexoes/PostoDoGuarda.cs — escolhe o guarda e guarda o ID no próprio ctx.State (sobrevive à recarga)
public sealed class PostoDoGuarda : IConnectionHandler
{
    public async Task OnConnectedAsync(ScriptContext ctx)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.NpcQuery)) { ctx.Log.Warn("sem NPCs neste jogo."); return; }
        var salvo = ctx.State.Get<string?>("guarda", null);
        var npc = salvo is null ? null : await ctx.Session.Npcs.TryGetAsync(salvo, ctx.CancellationToken);
        npc ??= (await ctx.Session.Npcs.ListAsync(limit: 1, ct: ctx.CancellationToken)).FirstOrDefault();
        Posto.GuardaId = npc?.Id;
        if (npc is not null) ctx.State.Set("guarda", npc.Id);
    }

    public Task OnDisconnectedAsync(ScriptContext ctx, string reason) => Task.CompletedTask;
}
```

## 13. Studio e como verificar/rodar sem ele

**No Studio:** F5 executa (compila, carrega, chama `OnStart`/`OnConnectedAsync`), Shift+F5 para, Ctrl+Shift+F5
recompila na hora; com o projeto rodando, salvar (Ctrl+S) recarrega o código. Os painéis mostram o **Console**
(`ctx.Log`, compilação, erros com arquivo:linha), os **Eventos** ao vivo, os **Problemas** (C# e MB enquanto se
digita) e a **IA** (chamadas ao motor, cérebros, memória), além do aprendizado dos reflexos; "Executar ação" roda uma
ação isolada e "Opções" abre o formulário. O Studio também mantém um **projeto ativo em segundo plano**: com a janela
fechada (bandeja), roda sozinho quando um jogo conecta; uma execução pelo F5 pausa esse modo até parar.

**Sem o Studio, pelo MCP:**

1. `verificar_projeto` — corrija todos os erros (CS e MB) e os avisos MB.
2. `rodar_projeto(segundos: 30, mock: true)` — **jogo simulado**, sem o jogo aberto. Confira: nenhum erro de script, os
   logs esperados, os eventos vistos. O que é específico de um jogo não tem efeito no mock (e não deve dar erro).
3. `rodar_projeto(segundos: 60)` — com o jogo conectado (`estado_do_jogo` confirma). Teste comandos com `enviar_chat` e
   veja o efeito com `estado_do_jogo`.
4. `ler_logs(ultimas: 200)` depois de rodar. Se `rodar_projeto` recusar porque o projeto já roda no Studio ou em
   segundo plano, não force: salve os arquivos (a recarga é automática) e use `ler_logs`.
5. `parar_projeto` ao terminar uma execução longa.

## 14. Diagnósticos MB0001–MB0010 (e MB0020)

Além dos erros C# (`CSxxxx`), o Studio e o `verificar_projeto` aplicam estas regras. Os textos entre aspas são as
mensagens reais (com os seus nomes no lugar de `X`, `x` e `<tipo>`).

**MB0001 (aviso) — pasta de evento e atributo não batem.** `"Classe 'X' está em Eventos/<pasta>/ mas não tem
[OnEvent("<tipo>")]."` ou `"[OnEvent("<tipo>")] não corresponde à pasta Eventos/<pasta>/."`

```csharp
// Eventos/entity.died/Contar.cs
[OnEvent("entity.damaged")]            // MB0001: a pasta diz entity.died
```

Corrigir: deixe o tipo do atributo igual ao nome da pasta ou mova o arquivo para `Eventos/<tipo>/`. Curinga: pasta
`entity.todos` ↔ `"entity.*"`, pasta `todos` ↔ `"*"`.

**MB0002 (aviso) — tipo de evento desconhecido.** `"Tipo de evento desconhecido: "x" (fora do catálogo de eventos e
sem curinga que case com algum)."` Ex.: `[OnEvent("entity.death")]` (o certo é `"entity.died"`). Corrigir: use um tipo
do catálogo (`JOGO.md`, `listar_eventos()`) ou as constantes de `EventTypes`. Erros comuns: `chat` (é `player.chat`),
`entity.hurt` (é `entity.damaged`). Handler com tipo errado nunca roda.

**MB0003 (aviso) — ação na pasta errada.** `"Ação síncrona 'X' (ISyncAction) fora de Acoes/Sincronas/."` ou
`"Ação assíncrona 'X' (IAsyncAction) fora de Acoes/Assincronas/."` Corrigir: mova o arquivo para a pasta do tipo dele
(se trocou a interface, mova também).

**MB0004 (aviso) — ação síncrona que espera.** `"Ação síncrona não pode esperar o jogo: 'await' bloqueia o tick.
Dispare com ctx.Fire(...) ou use uma IAsyncAction."` (também para `.Result`, `.Wait()`, `GetAwaiter().GetResult()`,
`await foreach`, `await using`).

```csharp
public void Run(ScriptContext ctx, ActionArgs args) => ctx.Session.World.SetTimeAsync(6000).Wait();   // MB0004
```

Corrigir: `ctx.Fire(() => ctx.Session.World.SetTimeAsync(6000), "amanhecer");` ou, se precisa da resposta ou de uma
sequência, transforme em `IAsyncAction` e mova para `Acoes/Assincronas/`.

**MB0005 (erro) — nome repetido.** `"Ação "x" declarada mais de uma vez no projeto (também em ...)."`, e o mesmo para
`"Cérebro "x" declarado..."` e `"Reflexo "x" declarado..."`. Corrigir: nome único para cada `[Action]`, `[Brain]` e
`[Reflex]`. Nomes de reflexo não diferenciam maiúsculas; renomear um reflexo perde o aprendizado gravado.

**MB0006 (informação) — o runtime ignora esta classe.** Variantes e correção:
- `"'X' é abstrata ou não pública: ..."` → torne `public` e concreta (base abstrata sua, de propósito, tudo bem).
- `"'X' implementa IEventHandler mas não tem [OnEvent("tipo")]: ..."` → acrescente o `[OnEvent]`.
- `"'X' implementa ISyncAction mas não tem [Action("nome")]: ..."` (ou `IAsyncAction`) → acrescente o `[Action]`.
- `"'X' deriva de Brain<T> mas não tem [Brain("nome")]: ..."` → acrescente o `[Brain]`.
- `"'X' tem [Brain] mas não deriva de Brain<T> (ou Brain): ..."` → derive de `Brain<T>` ou tire o atributo.
- Reflexos: `"'X' tem [Reflex] mas não é um reflexo (não deriva da classe base dos reflexos): ..."` → derive de
  `ReflexBrain<TSense>` (ou de `MinecraftCompanionReflex`); `"'X' é um reflexo mas não tem [Reflex("nome")]: ..."` →
  acrescente o `[Reflex]`.

**MB0007 (aviso) — cérebro ou reflexo fora da pasta.** `"Cérebro 'X' (Brain<T>) fora de Cerebros/."` ou
`"Reflexo 'X' fora de Reflexos/."` Corrigir: mova para `Cerebros/` ou `Reflexos/` (subpastas valem).

**MB0008 (aviso) — perfil de IA desconhecido.** `"Perfil de IA desconhecido: "x" (perfis do manifesto: ...)."` Vale
para `[Brain(Profile = "x")]`, `ctx.Ai("x")`, `.Profile("x")` e `p.Vote("a", "b")`. Ex.: `ctx.Ai("rapidão")` sem esse
perfil. Corrigir: use um perfil de `ai.profiles` (ou `padrao`) ou acrescente o perfil ao manifesto (seção 7.4). Sem
corrigir, a chamada lança `AiException` ao rodar.

**MB0009 (aviso) — evento desconhecido em `WakeOn`.** `"WakeOn com tipo de evento desconhecido: "x" (fora do catálogo
de eventos e sem curinga que case com algum)."` Ex.: `[Brain("vigia", WakeOn = ["chat"])]` (o certo é
`"player.chat"`). Corrigir como no MB0002. A mesma regra vale para uma lista de eventos no `[Reflex]` (mensagem
começando com `"Events com tipo de evento desconhecido"`), se a sua versão tiver essa propriedade (veja a referência).

**MB0010 (aviso) — ferramentas ignoradas.** `"'X' tem decisão tipada (T): as ferramentas de Tools são ignoradas. Use
Brain (decisão em texto) para a IA usar ferramentas."` Corrigir: ou derive de `Brain` e mantenha `Tools`, ou mantenha
`Brain<T>`, apague `Tools` e execute a decisão no `ActAsync`.

**MB0020 (erro, ao compilar/rodar) — nativo não encontrado.** O projeto usa um nativo (`"nativeRef"`) que esta
instalação não tem: nada compila. Corrigir: o usuário atualiza o ModBridge ou troca/deixa de usar o nativo no Studio.
Não tente resolver criando `.cs`.

| Erro C# comum | Causa provável | Correção |
| --- | --- | --- |
| `CS0246` (tipo não encontrado) | Nome errado ou falta `using ModBridge.Scripting.Minecraft;` | Confira o nome na referência |
| `CS0115`/`CS0534` (override) | Assinatura de `Perceive`/`ActAsync`/`Configure`/`Fallback` diferente da base | Copie a assinatura da referência |
| `CS1061` (membro não existe) | Método inventado ou de outra versão | `buscar_documentacao` e a referência |
| `CS8600`–`CS8625` (nullable) | Nulo possível (nullable ligado) | Trate o nulo (`?`, `is { } x`, `??`) |
| `CS4014` (tarefa não aguardada) | `...Async` sem `await` | `await` (ou `ctx.Fire` numa ação síncrona) |

## 15. Armadilhas

1. **Esperar dentro de ação síncrona** (`await`, `.Result`, `.Wait()`): MB0004. Use `ctx.Fire` ou `IAsyncAction`.
2. **Bloquear a thread** (`Thread.Sleep`, `Task.Wait`, `.Result`, `GetAwaiter().GetResult()`) no `OnTick`, em handlers
   ou no `Perceive`: segura a fila do componente. `Thread.Sleep` não gera MB0004, mas trava igual. Use
   `await Task.Delay(t, ct)`, `ctx.Time.Every`, `ctx.Commands.Wait`/`WaitUntil`.
3. **Esquecer a capacidade:** chamada sem ela lança `CapabilityMissingException`; evento sem ela não chega.
4. **`*` no nome da pasta de evento:** o Windows não aceita. Pasta `Eventos/entity.todos/`, atributo `"entity.*"`.
5. **Estado em campo ou `static` some na recarga:** use `ctx.State` e reconstrua o compartilhado no `OnStart`.
6. **`ctx.State` não é compartilhado** entre classes: cada componente tem o seu (seção 12).
7. **Objetos do SDK no estado:** `ctx.State` vira JSON; guarde IDs e números (`Set` lança se não serializa).
8. **IDs de entidade mudam ou somem** (morte, remoção, mundo recarregado, companheiro criado de novo): `TryGetAsync`,
   trate `ModBridgeNotFoundException`, procure de novo (por nome ou tipo) e atualize o ID salvo.
9. **Chamar o jogo fora do lugar:** nada de SDK no construtor, em inicializador `static`, no `ShouldWake` (thread dos
   eventos) ou no `Perceive` (síncrono). Chame em `OnStart`/`OnTick`/handlers/ações/`ActAsync`/executores de reflexo,
   sempre com o token.
10. **Trabalho solto entre versões:** nada de `_ = Task.Run(...)`, timers ou eventos `static` vivos depois do `OnStop`
    (seguram o código antigo). Use `ctx.Fire`, ações assíncronas ou `ctx.Commands`.
11. **Exceções engolidas:** `catch { }` esconde o problema. Capture o específico (`ModBridgeException`, `AiException`)
    e registre com `ctx.Log.Warn`. **Nunca** engula `OperationCanceledException`: é a parada normal.
12. **Não passar o token** (`ctx.CancellationToken` ou o `ct`): recarga e parada esperam e estouram o tempo limite.
13. **Log a cada tick:** inunda o Console. Use `ctx.Time.Every`.
14. **Esperar o fim de uma ação longa do companheiro na resposta:** `BreakBlockAsync`, `WalkAsync`, `CraftAsync` só
    confirmam o começo (o fim chega em `companion.action_finished`); os trabalhos do host (`VoxelJobs.Start`) terminam
    em `host.work_finished` — ou aguarde a `Task<WorkResult>` que `Start` devolve.
15. **Companheiro desligado:** depois de `companion.shutdown`, todo comando dá `ModBridgeUnavailableException` até
    `companion.rebooted`.
16. **`entity.updated` não chega aos handlers** (seção 6.4).
17. **Disputa pelo corpo:** cérebro, principal e reflexo comandando o mesmo personagem. Respeite
    `ctx.Reflexes.IsActive` e use slots de `ctx.Commands`.
18. **Motor-llm ausente:** use `...OrDefault...`, `Fallback` e `IsAvailableAsync`; o mod funciona sem IA.
19. **Ferramentas num cérebro tipado:** ignoradas (MB0010).
20. **`Perception` tem vários sentidos:** `Perception` (sem genérico) é a do cérebro; `Perception<TSense>`, a do
    reflexo; `ctx.Session.Perception`, a fachada do jogo; `GameContext.Perception`, uma parte do contexto da IA.
21. **Executor de reflexo demorado:** deve disparar e voltar; tique que demora demais é cancelado.
22. **Projeto vinculado a nativo:** não crie `.cs` aqui; peça "Tornar este projeto seu" (seção 10.2).
23. **Arquivos gerados ou de estado:** não edite `.modbridge/ai/` nem `.state/`. Regras do usuário vão em "Suas
    instruções" do `AGENTS.md`.
24. **Nomes de um jogo só no caminho principal:** `minecraft:zombie` e afins só sob `if (ctx.Session.Game == ...)` ou
    em opções.
25. **Pacotes externos:** não há NuGet nem `.csproj`; só o .NET e as bibliotecas do ModBridge.

## 16. Checklist "antes de dizer que terminou"

- [ ] Conferi na `REFERENCIA-API.md` cada membro que usei (nada inventado).
- [ ] Cada arquivo está na pasta certa, com o atributo certo, `public sealed`, um componente por arquivo.
- [ ] `verificar_projeto` sem **nenhum erro** (CS e MB) e sem avisos MB pendentes.
- [ ] O que depende de capacidade confere antes e degrada com aviso; o que usa IA tem reserva (`OrDefault`/`Fallback`).
- [ ] Estado durável em `ctx.State` ou na memória; estado compartilhado reconstruído na recarga.
- [ ] `rodar_projeto(mock: true)` sem erro de script, com os logs esperados.
- [ ] Com o jogo conectado: `rodar_projeto()` (ou F5 no Studio), testes com `enviar_chat`/`estado_do_jogo`, e
      `ler_logs` sem erros.
- [ ] Memória e aprendizado, se usados, conferidos com `ler_memoria` / `resumo_aprendizado`.
- [ ] Manifesto continua JSON válido; opções novas têm `default` e `help`.
- [ ] Não mexi em `.modbridge/ai/`, `.state/` nem no código de um nativo vinculado.
- [ ] Contei ao usuário o que foi testado (mock, jogo), o que ficou sem testar e como ele testa no Studio (F5).
