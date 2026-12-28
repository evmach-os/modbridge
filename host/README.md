# ModBridge — host .NET

Camada C# do ModBridge: o **SDK** que fala com o bridge, o **host de scripts** com hot reload, o
**benchmark** de latência e os **testes de integração** contra o adaptador `mock`.

```
jogo (shim) ──Game Link──▶ bridge (Rust) ◀──Control API (gRPC)── host (C#) ── scripts/*.cs
```

O host nunca fala direto com o jogo: tudo passa pelo Control API do bridge (gRPC sobre named pipe
`\\.\pipe\modbridge-control`, com fallback TCP `127.0.0.1:47900`). Endereços, capacidades, eventos e layouts
de memória compartilhada estão em [`docs/CONTRACTS.md`](../docs/CONTRACTS.md).

## Estrutura

| Projeto | O que é |
| --- | --- |
| `src/ModBridge.Sdk` | Cliente gRPC (protos de `proto/modbridge/v1`), API tipada, exceções, leitores de memória compartilhada. Sem nenhum nome de jogo. |
| `src/ModBridge.Scripting` | Compilação Roslyn, `AssemblyLoadContext` coletável por versão, watcher, estado entre recargas, biblioteca de comandos e o **modo projeto** (`ScriptProject`, `ProjectHost`, ações, `EventCatalog`, `ProjectTemplates`). |
| `src/ModBridge.Host` | App de console que carrega `scripts/` (ou um projeto com `--project`), entrega ticks e eventos e recarrega ao salvar. |
| `src/ModBridge.AiFiles` | Arquivos de IA dos projetos (`AGENTS.md`, `CLAUDE.md`, ponteiros, configs MCP, `.modbridge/ai/` com guia, receitas, jogo e a referência da API gerada por reflexão + XML docs embutidos). Usado pelo Studio ([docs/STUDIO.md §11](../docs/STUDIO.md#11-arquivos-de-ia-e-abrir-com-ia)). |
| `tools/ModBridge.Bench` | Benchmark de Ping (p50/p95/p99) com relatório em `docs/benchmarks/`. |
| `tests/ModBridge.IntegrationTests` | xUnit v3: sobe o bridge real com `--mock` e testa SDK, scripts e hot reload. |
| `scripts/` | Scripts avulsos (modo antigo; os três exemplos rodam sem mudança no mock e no jogo). |
| `examples/` | Projetos de exemplo do modo projeto, abertos pela galeria do Studio: `geral/` (8 projetos só com a API genérica, rodam em qualquer jogo e no mock), uma pasta por jogo (`minecraft/`: 5 projetos; `vrchat/`; `cyberpunk/`; `darksouls3/`; `bg3/` e `witcher3/`: só o `LEIAME.md` até o shim existir) e `midia/` (ferramentas de mídia). Organização em `examples/LEIAME.md`. |

Requisitos: .NET SDK 10 (o `global.json` da raiz do repositório fixa 10.0.x e ativa o modo Microsoft Testing Platform do `dotnet test`). Versões de pacotes em `Directory.Packages.props`.

## Como rodar

```powershell
# compilar tudo
dotnet build host/ModBridge.sln

# 1) bridge (em outro terminal), com o jogo simulado:
bridge/target/debug/modbridge-bridge.exe --mock

# 2) host de scripts (procura host/scripts sozinho)
dotnet run --project host/src/ModBridge.Host
dotnet run --project host/src/ModBridge.Host -- --print-events           # Fase 1: imprime todos os eventos
dotnet run --project host/src/ModBridge.Host -- --session mock-1 --tick-ms 50
dotnet run --project host/src/ModBridge.Host -- --once 200               # 200 ticks e sai (código 1 se houve erro)
dotnet run --project host/src/ModBridge.Host -- --control tcp://127.0.0.1:47900

# 3) um projeto (modo projeto)
dotnet run --project host/src/ModBridge.Host -- --project host/examples/geral/08-ArenaDeOndas
dotnet run --project host/src/ModBridge.Host -- --project host/examples/geral/01-OlaMundo --once 100
dotnet run --project host/src/ModBridge.Host -- --project host/examples/minecraft/04-SegundoPlayer
```

Opções do host: `--project <pasta>`, `--scripts <pasta>`, `--session <id>`,
`--control <pipe://nome|tcp://host:porta>`, `--tick-ms <ms>`, `--print-events`, `--once [N]`, `--no-watch`,
`--no-state`, `--verbose`. Se `--scripts` apontar para uma pasta com `modbridge.project.json`, o host usa o
modo projeto (igual a `--project`). No modo projeto, `--session` e `--tick-ms` valem sobre `session` e
`tickMs` do manifesto.
Sem `--control`, vale `MODBRIDGE_CONTROL`; sem ela, o host tenta o pipe e depois o TCP. O host espera o
bridge e a sessão aparecerem (pode abrir antes do jogo). **Ctrl+C** encerra limpo: chama `OnStop` de cada
script e salva o estado em `scripts/.state/` (restaurado na próxima execução; apague a pasta para zerar).

### Benchmark

```powershell
dotnet run -c Release --project host/tools/ModBridge.Bench -- --label minecraft-pipe
dotnet run -c Release --project host/tools/ModBridge.Bench -- --count 5000 --control tcp://127.0.0.1:47900 --label tcp
```

Mede 2000 Pings (padrão, depois de 200 de aquecimento) **host → bridge** (sem sessão) e
**host → bridge → jogo** (com sessão: o bridge faz LinkPing respondido na thread de rede do jogo, então o
tempo não inclui a espera pelo tick). Imprime p50/p95/p99/max/média e grava
`docs/benchmarks/<data>-<rótulo>.md` com o ambiente (SO, .NET, transporte, jogo). Meta: **p95 < 5 ms**.

### Testes

```powershell
cargo build --manifest-path bridge/Cargo.toml        # gera bridge/target/debug/modbridge-bridge.exe
dotnet test --solution host/ModBridge.sln
```

A fixture sobe `modbridge-bridge --mock --no-prompt --no-media` com portas livres e um pipe único, espera
a linha `MODBRIDGE_READY` (até 30 s) e mata o processo no fim. O executável vem de `MODBRIDGE_BRIDGE_EXE` ou
de `bridge/target/{debug,release}/`; sem ele, os testes que precisam do bridge são **pulados** (os de
memória compartilhada, compilador e SDK rodam sempre). Cobertura: Ping com/sem sessão, sessões,
capacidades, movimento, NPCs, MoveTo, companheiro, percepção, eventos, erros (`NotFound`,
`CapabilityMissing`, `Unavailable`), os três scripts de exemplo rodando contra o mock, hot reload em menos de
1 s e 100 recargas com verificação de descarga dos `AssemblyLoadContext`s. Modo projeto
(`ProjectModeUnitTests`, `ProjectHostTests`): manifesto e pastas, modelos compilando juntos, catálogo de
eventos, `ActionArgs`, descoberta de componentes, erro de compilação mantendo a versão anterior, concorrência
das ações (`Replace`/`Queue`/`Parallel`/`Skip`), estado entre recargas e reinícios, descarga após 20 recargas,
handlers recebendo eventos do mock e todos os exemplos de `examples/` (descobertos na pasta: `geral/` e os de
jogo, como `minecraft/`) compilando sem erros e rodando contra o mock sem nenhum erro de script.

## SDK em 1 minuto

```csharp
await using var client = await ModBridgeClient.ConnectAsync();      // pipe → TCP
var session = await client.GetSessionAsync();                        // a única sessão (ou passe o ID)

if (session.Capabilities.Has(CapabilityNames.PlayerMovement))
    await session.Player.SetMovementAsync(forward: 1, duration: TimeSpan.FromSeconds(2));

var me = await session.Player.GetLocalAsync();
var npcs = await session.Npcs.ListAsync(near: me.Position, radius: 16);
var perto = npcs.OrderBy(n => n.DistanceTo(me)).FirstOrDefault();
if (perto is not null)
    await session.Npcs.MoveToAsync(perto.Id, me.Position, speed: 1.2);

await foreach (var e in session.SubscribeAsync(EventFilter.ForTypes("entity.*", "sound.played")))
    Console.WriteLine(e);
```

- Fachadas por sessão: `Player`, `World`, `Npcs`, `Companions`, `Perception`; no cliente: `Input`, `Media`,
  `Events`, `PingAsync`, e `Raw` (clientes gRPC gerados) com `InvokeAsync` para chamadas cruas.
- Erros gRPC viram exceções: `ModBridgeNotFoundException`, `ModBridgeUnavailableException`,
  `CapabilityMissingException` (`UNIMPLEMENTED`), `ModBridgeTimeoutException`,
  `ModBridgeInvalidArgumentException`, `ModBridgeFailedPreconditionException` (todas herdam
  `ModBridgeException`).
- Ajudantes: `Vec3` (operadores, `DistanceTo`, `Lerp`, `Format`), `EntityState` (`Id`, `IsPlayer`, `IsNpc`,
  `IsCompanion`, `DistanceTo`), `Value.From/AsString/AsDouble/AsVec3`, `GameEvent.GetString/GetVec3...`,
  `InventoryState` (`FindInHotbar`, `Has`, `CountOf`, `FoodFraction`) e `ItemKinds`.
- Protocolo 1.3: `Player.GetInventoryAsync`, `SelectSlotAsync`, `SwapHandsAsync` (`player.inventory`/`player.equip`) e
  `duration:` nos métodos de olhar (mira suave: nulo = automático, `TimeSpan.Zero` = instantâneo; o `await` termina
  quando a mira chega).
- Memória compartilhada (Windows): `FrameReader` (`Local\ModBridge.Frames`, leitura em seqlock,
  `TryReadLatest`, `WaitNextAsync`, reabre se `slot_size` mudar) e `AudioReader` (`Local\ModBridge.Audio`,
  `Read`/`ReadSamples`, trata overrun).

## Escrevendo um script

Crie um `.cs` em `host/scripts/` com uma classe pública que implementa `IModScript` (construtor sem
parâmetros). Implemente só o que precisar:

```csharp
public sealed class Andarilho : IModScript
{
    public Task OnStart(ScriptContext ctx)
    {
        ctx.Log.Info($"oi, {ctx.Session.Game}! versão {ctx.Version}");
        var c = ctx.Commands;
        c.Run(c.Repeat(() => c.Sequence(c.Move(forward: 1, duration: TimeSpan.FromSeconds(2)), c.Turn(90))));
        return Task.CompletedTask;
    }

    public async Task OnTick(ScriptContext ctx)                       // a cada --tick-ms (50 ms)
    {
        if (!ctx.Time.Every("contar", TimeSpan.FromSeconds(5))) return;
        var n = ctx.State.Increment("contagens");                      // sobrevive ao hot reload
        var npcs = await ctx.Session.Npcs.ListAsync(ct: ctx.CancellationToken);
        ctx.Log.Info($"#{n}: {npcs.Count} NPCs");
    }

    public Task OnEvent(ScriptContext ctx, GameEvent e)                // eventos da sessão
    {
        if (e.Is("companion.interact")) ctx.Log.Info($"clicaram no companheiro {e.TargetId}");
        return Task.CompletedTask;
    }

    public Task OnStop(ScriptContext ctx) => Task.CompletedTask;       // recarga, remoção ou Ctrl+C
}
```

`ScriptContext`:

| Membro | Para quê |
| --- | --- |
| `Client`, `Session` | Cliente do bridge e sessão de jogo (fachadas `Player`, `World`, `Npcs`, `Companions`, `Perception`). |
| `State` | Dicionário serializável em JSON que passa para a versão nova a cada recarga (`Get<T>`, `Set`, `Increment`, `GetOrAdd`). |
| `Log` | `Info`, `Warn`, `Error`, `Debug`. |
| `Commands` | Biblioteca de comandos por tick: `GoTo`, `GoToEntity`, `Patrol`, `FollowPlayer`, `ReactToSound`, `Move`, `Turn`, `Wait`, `WaitUntil`, `Do`, `Sequence`, `All`, `Repeat`; `Run(b, slot)` agenda (um slot cancela o comportamento anterior), `Cancel(slot)`, `CancelAll()`. |
| `Time` | `TickCount`, `Elapsed`, `Delta`, `Every(chave, intervalo)`. |
| `CancellationToken` | Cancelado quando esta versão termina. |
| `Version`, `StopReason` | Versão carregada; motivo da parada (`Reload`, `Removed`, `Shutdown`). |
| `Actions` | Ações nomeadas do projeto: `Run(nome, args)`, `await RunAsync(nome, args)`, `IsRunning`, `Cancel`, `List()`. Vazio no modo de scripts avulsos. |
| `Fire(() => chamada, "descrição")` | Dispara uma chamada assíncrona sem esperar (para ações síncronas); erro vai para o log. |

Os usings `System`, `System.Linq`, `System.Collections.Generic`, `System.Threading`, `System.Threading.Tasks`,
`ModBridge.Sdk`, `ModBridge.Scripting` e `ModBridge.Protocol.V1` são globais. Código compartilhado vai em
`scripts/_shared/` (ver o README de lá). Os comportamentos conferem as capacidades que usam: se o jogo não
tiver, terminam com aviso no log em vez de derrubar o script — por isso o mesmo script roda no `mock` e no
Minecraft sem mudança.

## Hot reload

- O host observa `scripts/*.cs` e `scripts/_shared/**/*.cs`. Depois do último evento do arquivo espera
  ~120 ms (editores salvam em rajadas), recompila só aquele script e, **se compilar**: termina o item atual,
  para os comandos, chama `OnStop` (com `StopReason = Reload`), serializa `ctx.State` em JSON, descarrega o
  `AssemblyLoadContext` antigo, carrega o novo e chama `OnStart` com o estado. O log mostra o tempo
  (`recarregado → v3 em 180 ms (compilação 140 ms; salvar→ativo 310 ms)`); a meta é < 1 s.
- **Erro de compilação** não derruba nada: os erros aparecem com arquivo, linha e coluna
  (`Probe.cs(12,9): error CS0103: ...`) e a versão anterior continua rodando.
- **Erro em execução** (exceção em `OnTick`, `OnEvent`...) vai para o log com a pilha (linhas do seu
  arquivo); repetições iguais em 5 s são agrupadas. Exceção em `OnStart` deixa o script parado até a
  próxima recarga.
- Cada script roda numa fila própria (um método por vez, nunca em paralelo); ticks atrasados são agrupados e
  eventos em excesso (> 1024 pendentes) são descartados com aviso.
- Para a versão antiga poder ser descarregada, nada do host guarda referências a tipos do script. Evite
  deixar tarefas soltas (`_ = Task.Run(...)`), timers ou eventos estáticos vivos depois do `OnStop`: eles
  seguram o assembly antigo na memória. O teste `HundredReloads_UnloadAllContexts_AndMemoryStaysBounded`
  confere isso com `WeakReference` + GC.

## Modo projeto

Um **projeto** é uma pasta com `modbridge.project.json`. Todos os `*.cs` dela (recursivo, exceto `bin/`, `obj/`,
`.state/` e `.studio/`) são compilados **juntos num só assembly** por versão, então ações, handlers e helpers se
enxergam. É o formato que o ModBridge Studio cria e abre; o contrato completo está em
[`docs/STUDIO-CONTRACTS.md`](../docs/STUDIO-CONTRACTS.md).

```
MeuProjeto/
├── modbridge.project.json      {"formatVersion":1,"name":"...","description":"","sdkVersion":"0.1","tickMs":50,"session":""}
├── Principal/                  IModScript / ModScript: OnStart, OnTick, OnEvent, OnStop
├── Eventos/
│   ├── companion.interact/     [OnEvent("companion.interact")] : IEventHandler
│   └── entity.todos/           [OnEvent("entity.*")]  (na pasta, "todos" no lugar de "*")
├── Acoes/
│   ├── Sincronas/              [Action("nome")] : ISyncAction   — roda na hora, sem await (use ctx.Fire)
│   └── Assincronas/            [Action("nome")] : IAsyncAction  — em segundo plano, cancelável
├── Conexoes/                   IConnectionHandler: OnConnectedAsync / OnDisconnectedAsync(reason)
└── Compartilhado/              helpers e estado comum
```

- As pastas são convenção (servem ao Studio); o runtime descobre os componentes pelos **tipos e atributos**.
  Só classes públicas, concretas e com construtor sem parâmetros contam; as outras aparecem como aviso
  `MB0006` na compilação.
- Cada componente tem seu `ScriptContext` e seu `ctx.State`, preservado entre recargas pelo nome completo da
  classe e salvo em `<projeto>/.state/state.json` ao parar (restaurado ao iniciar).
- **Eventos**: principais recebem todos; handlers, só os que casam com algum `[OnEvent]` (aceita `entity.*` e
  `*`; `EntityId = "..."` filtra por origem ou alvo). Cada componente tem fila própria (um item por vez, até
  1024 eventos pendentes).
- **Ações**: `ctx.Actions.Run("nome", ActionArgs.Of(("chave", valor)))` — síncrona roda na hora; assíncrona
  começa em segundo plano. `await ctx.Actions.RunAsync(...)` espera a assíncrona terminar. `Concurrency`:
  `Replace` (padrão: cancela a anterior), `Queue` (em ordem), `Parallel`, `Skip` (ignora se já roda). Ações
  assíncronas são canceladas ao parar ou recarregar. Erros dentro da ação vão para o log/`ScriptError`.
- **Conexão**: `OnConnectedAsync` quando a versão começa com a sessão conectada (também a cada hot reload e
  quando o jogo reconecta); `OnDisconnectedAsync(ctx, reason)` com `reason` = `reload`, `shutdown` ou
  `session-closed` (`DisconnectReasons`). Ao reconectar, o host troca a sessão e reinicia o projeto.
- **Hot reload**: qualquer `.cs` salvo recompila o projeto inteiro; se compilar e carregar, a versão antiga
  para (ações canceladas → `OnDisconnectedAsync` → comandos → `OnStop`), o estado passa adiante e a nova
  começa. Erro de compilação (`CSxxxx`) ou de carga (`MB0005` ações com nome repetido, `MB0100` construtor)
  mantém a versão anterior rodando.

Usando pelo código (é o que o Studio faz):

```csharp
var project = ScriptProject.Create(@"C:\Projetos\Arena", "Arena");          // pastas + manifesto
File.WriteAllText(Path.Combine(project.GetFolderPath("Principal"), "Juiz.cs"),
    ProjectTemplates.Create(ProjectTemplates.Main, "Juiz"));

await using var host = new ProjectHost(client, session, new ProjectHostOptions { ProjectDirectory = project.Directory });
host.Built += (_, b) => Console.WriteLine($"v{b.Version} ok={b.Success} ({b.Diagnostics.Count} diagnósticos)");
host.ScriptError += (_, e) => Console.WriteLine($"{e.Script} {e.Phase}: {e.Message}");
var build = await host.StartAsync();
var pump = host.PumpEventsAsync(ct);
var ticks = host.RunTickLoopAsync(TimeSpan.FromMilliseconds(project.Manifest.TickMs), ct: ct);
await host.RunActionAsync("iniciar-partida");                                // botão "Executar ação"
```

`EventCatalog` lista todos os tipos de evento (descrição, capacidade, `source`/`target`, chaves de `data`) e
`ProjectTemplates.Create(kind, className, eventType)` gera o arquivo inicial de cada tipo (`main`, `event`,
`sync-action`, `async-action`, `connection`, `shared`).

### Exemplos (`examples/`)

Organização (detalhes em [examples/LEIAME.md](examples/LEIAME.md)): `examples/geral/` tem os projetos que só usam o
SDK genérico (conferem as capacidades e degradam com aviso; rodam contra o mock sem mudança); `examples/<jogo>/` tem
os específicos de um jogo (IDs, animações e regras do jogo), que também rodam contra o mock sem erros. Cada exemplo
de jogo diz no `LEIAME.md` se serve a outros jogos (`Compatível com outros jogos: sim/não (motivo)`). Cada pasta tem
um `LEIAME.md`.

`geral/`:

| Projeto | Mostra |
| --- | --- |
| `01-OlaMundo` | Ação principal: ciclo de vida, `ctx.State`, `ctx.Time.Every`, chat. |
| `02-DiaENoite` | Principal + ações síncronas (`avancar-hora`, `trocar-clima`) com argumentos e `ctx.Fire`. |
| `03-OuvirSons` | Evento `sound.played`: distância, placar por categoria, reação a sons hostis. |
| `04-CompanheiroAmigo` | Companheiro que segue o jogador + evento `companion.interact`. |
| `05-ContadorDeQuedas` | Evento `entity.died` com placar persistente. |
| `06-GuardaPatrulha` | Conexão escolhe o guarda, ação assíncrona de patrulha, `perception.changed` soa o alarme (ação síncrona), compartilhado. |
| `07-AssistenteDeColeta` | Companheiro coleta e entrega itens; esperar `companion.action_finished` dentro de uma ação assíncrona; modos alternados por interação. |
| `08-ArenaDeOndas` | Todas as pastas: ondas de inimigos, clima/hora por onda, placar, recorde e fim de partida. |

`minecraft/` (singleplayer e servidor com o ModBridge; ver [docs/jogos/minecraft](../docs/jogos/minecraft/README.md#exemplos)):

| Projeto | Mostra |
| --- | --- |
| `01-Movimentacao` | Protagonista percorre uma rota (olhar + andar, corrida), destrava com pulo/passo de lado, volta ao início, resumo no chat. |
| `02-NpcGuarda` | Aldeão "Guarda" criado perto do jogador: ronda assíncrona, nota o jogador (visão/distância), saudação com tempo de espera, dispensado ao parar. |
| `03-PensarEReagir` | Máquina de estados calmo/alerta/fugindo/lutando movida por hostis, dano e sons; foge com vida baixa, luta encurralado. |
| `04-SegundoPlayer` | Companheiro "player 2": seguir, coletar e entregar, defender o dono, recuar, ocioso; modos por clique; só o próprio companheiro no multiplayer. |
| `05-AcaoReacao` | Reflexos integrados (autodefesa, esquiva, reforço do companheiro, noite, modo construtor pelo chat, comer) com síncrona × assíncrona e `ActionConcurrency` explicados. |
| `06-MemoriaDoParceiro` | O "player 2" com memória persistente (`ctx.Memory`): lembra o dono em qualquer mundo, lugares por mundo (`!marcar casa`, `!ir casa`), entregas, ameaças, quedas e o que sente por cada jogador; cumprimenta ao voltar e conta o que lembra (`!lembra`). Sem IA. |
| `06-MemoriaDoParceiroIA` | O mesmo, com um cérebro de IA que conversa lembrando (`WithMemory`), ferramentas de memória e resumo dos episódios antigos. Precisa da IA local. |
